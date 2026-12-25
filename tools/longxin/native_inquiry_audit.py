"""P4.4 用临时 SQLite 副本和虚构留言核对现有保护及官方配置，禁止指定外部站点。"""
import json
import shutil
import sqlite3
import tempfile
import uuid
from contextlib import closing
from pathlib import Path
from urllib.error import HTTPError
from urllib.parse import urlencode
from urllib.request import ProxyHandler, Request, build_opener

from native_capability_audit import forms, prepare_official
from native_editor_audit import BUILD
from native_news_check import ART, BASE, server

OUT = ART / 'native-inquiry-report'
CLIENT = build_opener(ProxyHandler({}))
PUBLIC = '/api/v1/forms'


def call(query, body=None, path=PUBLIC):
    request = Request(BASE + path + '?' + urlencode(dict(siteId=1, **query)),
                      data=None if body is None else json.dumps(body).encode(),
                      headers={'Content-Type': 'application/json'})
    try:
        with CLIENT.open(request, timeout=15) as response:
            return response.status, response.read()
    except HTTPError as error:
        return error.code, b''


def sample(fields):
    token = uuid.uuid4().hex
    payload = dict(requestId=str(uuid.uuid4()), product='TEST-' + token, sourcePage='/test')
    for field in fields:
        choices = field.get('options')
        payload[field['name']] = (choices[0] if choices else
                                  token + '@example.invalid' if field['type'] == 'email' else 'TEST')
    return payload, token.encode()


def definitions(db):
    for key, title, raw in db.execute('select Id,Title,ExtendValues from siteserver_Form '
                                      'where SiteId=1 order by Id'):
        cfg = json.loads(raw)
        yield key, title, cfg['longxinFormKey'], json.loads(cfg['longxinFields'])


def verify(db, admin, native):
    definitions_by_id = list(definitions(db))
    assert len(definitions_by_id) == 8
    for key, title, name, fields in definitions_by_id:
        query = dict(formId=key)
        alias = dict(formName=name)
        payload, token = sample(fields)
        if key == definitions_by_id[0][0]:
            first = query, payload
        # 已有前台使用迁移标识。官方对照版另用 ID 验证，分离名称解析和业务行为。
        status, receipt = call(alias, payload)
        if native:
            assert status >= 400, (key, status)
            status, receipt = call(query, payload)
        assert status == 200 and (token in receipt) == native
        again, repeated = call(query, payload)
        assert again == 200
        assert (json.loads(repeated)['id'] == json.loads(receipt)['id']) != native
        count, = db.execute('select count(*) from siteserver_FormData where FormId=?', (key,)).fetchone()
        assert count == (2 if native else 1)
        route = 'cms/forms/formData'
        admin_query = dict(formId=key, page=1)
        result = admin(route + '?' + urlencode(dict(siteId=1, **admin_query)))
        assert result['total'] == count and token in json.dumps(result).encode()
        assert call(admin_query, path='/api/admin/' + route)[0] in (401, 403)
        for selector in [query, dict(formName=title)] + ([] if native else [alias]):
            code, response = call(selector)
            assert code == (200 if native else 403) and (token in response) == native
        assert call(query, {'requestId': str(uuid.uuid4())})[0] == (200 if native else 400)
        print('官方' if native else '项目', name, '归属、回执、重复、必填、读取、后台通过', flush=True)

    if not native:
        key, _, _, fields = definitions_by_id[0]
        query = dict(formId=key)
        for changes in (dict(email='bad'), dict(website='filled'), dict(message='X' * 4001)):
            assert call(query, dict(sample(fields)[0], **changes))[0] == 400
        # 前面同一回环地址已有 8 次有效写入，重复提交不消耗新回执名额。
        for _ in range(12):
            assert call(query, sample(fields)[0])[0] == 200
        assert call(query, sample(fields)[0])[0] == 429
        assert db.execute('select count(*) from siteserver_FormData').fetchone() == (20,)
        print('字段校验通过，同一地址跨表单第 21 次新提交返回 429', flush=True)
    return first


def native_filters(runtime, db, key):
    # 使用一条虚构记录分别核对未回复、已回复时的显示策略。
    forms(db)
    raw, = db.execute('select ExtendValues from siteserver_Form where Id=?', (key,)).fetchone()
    cfg = json.loads(raw)
    cfg.update(isReplyListAll=False, listAttributeNames='Id')
    db.execute('update siteserver_Form set IsReply=1, ExtendValues=? where Id=?',
               (json.dumps(cfg), key))
    db.commit()
    query = dict(formId=key)
    payload, token = sample(next(definitions(db))[3])
    with server(runtime, BUILD, 'unreplied', OUT):
        assert call(query, payload)[0] == 200
        status, data = call(query)
        assert status == 200 and not json.loads(data)['items'] and token not in data
    db.execute('update siteserver_FormData set IsReplied=1 where FormId=?', (key,))
    cfg['isClosed'] = True
    db.execute('update siteserver_Form set ExtendValues=? where Id=?', (json.dumps(cfg), key))
    db.commit()
    with server(runtime, BUILD, 'replied', OUT):
        status, data = call(query)
        assert status == 200 and token in data
        assert call(query, payload)[0] == 400
    print('只显示已回复、仅列 ID、关闭提交的对照完成', flush=True)


def main():
    if not __debug__:
        raise RuntimeError('请启用断言')
    OUT.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=ART, prefix='p44-inquiry-') as temp:
        runtime, official = prepare_official(Path(temp), OUT)
        with closing(sqlite3.connect(runtime / 'database.sqlite')) as db:
            for native, build in [(False, BUILD), (True, official)]:
                key = forms(db)
                for name in ('SSCMS.Core.dll', 'SSCMS.Web.dll', 'SSCMS.dll', 'Datory.dll'):
                    shutil.copy2(build / name, runtime / name)
                with server(runtime, BUILD, 'official' if native else 'current', OUT) as admin:
                    query, payload = verify(db, admin, native)
                if not native:
                    with server(runtime, BUILD, 'restart', OUT):
                        assert call(query, payload)[0] == 200
                        assert db.execute('select count(*) from siteserver_FormData').fetchone() == (21,)
                        print('本地无 Redis 副本重启后相同请求产生新记录', flush=True)
            native_filters(runtime, db, key)
            assert db.execute('pragma integrity_check').fetchone() == ('ok',)


if __name__ == '__main__':
    main()
