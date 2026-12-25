"""P4.1 只在一次性 SQLite 副本上验证官方发布与表单配置。"""
import json
import shutil
import sqlite3
import subprocess
import tempfile
import uuid
import zipfile
from contextlib import closing
from pathlib import Path
from urllib.error import HTTPError
from urllib.request import ProxyHandler, Request, build_opener

from native_editor_audit import BUILD, CLI, wait_for_generation
from native_news_check import ART, BASE, UPSTREAM, copy_runtime, server

OUT = ART / 'p41-report'
TUBE = 'tube-metal-laser-cutting-machine.html'


def forms(db):
    # 副本只保留表单定义，关闭通知，测试数据全部使用虚构值。
    db.execute('delete from siteserver_FormData')
    rows = db.execute('select Id,ExtendValues from siteserver_Form where SiteId=1 order by Id').fetchall()
    assert len(rows) == 8
    for key, raw in rows:
        cfg = json.loads(raw)
        assert cfg['isPrivate']
        cfg.update(isAdministratorSmsNotify=False, isAdministratorMailNotify=False,
                   isUserSmsNotify=False, isSms=False, isClosed=False, isTimeout=False)
        db.execute('update siteserver_Form set ExtendValues=?, TotalCount=0 where Id=?',
                   (json.dumps(cfg), key))
    db.commit()
    return rows[0][0]


def check_forms(key, db, native):
    url = BASE + f'/api/v1/forms?siteId=1&formId={key}'
    client = build_opener(ProxyHandler({}))
    marker = 'P41-' + uuid.uuid4().hex
    data = dict(requestId=str(uuid.uuid4()), message=marker, email='test@example.invalid',
                input_text='P41', product='P41')

    def call(body=None):
        req = Request(url, data=json.dumps(body).encode() if body else None,
                      headers={'Content-Type': 'application/json'})
        try:
            with client.open(req, timeout=15) as response:
                return response.status, response.read()
        except HTTPError as exc:
            return exc.code, b''

    first, response = call(data)
    repeated, _ = call(data)
    status, result = call()
    count = db.execute('select count(*) from siteserver_FormData where FormId=?', (key,)).fetchone()[0]
    print('表单', first, repeated, '存储条数', count, '回显测试值', marker.encode() in response,
          '匿名读取', status, '含测试值', marker.encode() in result, flush=True)
    assert first == repeated == 200
    if native:
        assert count == 2 and marker.encode() in response
        assert status == 200 and marker.encode() in result
    else:
        assert count == 1 and marker.encode() not in response and status == 403


def configure(db, www):
    # 用独立输出路径模拟将管材页和首页改绑为栏目、首页模板，保留原文件页作对照。
    product, news = [db.execute('select Id from siteserver_Channel where SiteId=1 and IndexName=?',
                                ('lx-business-' + k,)).fetchone()[0] for k in ('product', 'news')]
    db.execute("update siteserver_Channel set FilePath='p41-tube.html' where Id=?", (product,))
    cursor = db.execute(
        "insert into siteserver_Template (Guid,SiteId,TemplateName,TemplateType,RelatedFileName,"
        "CreatedFileFullName,CreatedFileExtName,DefaultTemplate) "
        "select ?,SiteId,'P41 News',TemplateType,'longxin-news.html',CreatedFileFullName,"
        "CreatedFileExtName,0 from siteserver_Template where TemplateType='ChannelTemplate' "
        "and SiteId=1 and DefaultTemplate=1", (str(uuid.uuid4()),))
    db.execute("update siteserver_Channel set FilePath='p41-news.html',ChannelTemplateId=? "
               "where Id=?", (cursor.lastrowid, news))
    db.execute("update siteserver_Template set RelatedFileName='longxin-' || ? "
               "where TemplateType='ChannelTemplate' and SiteId=1 and DefaultTemplate=1", (TUBE,))
    shutil.copy2(www / 'Template/longxin-index.html', www / 'p41-index-template.html')
    db.execute("update siteserver_Template set RelatedFileName='p41-index-template.html', "
               "CreatedFileFullName='@/p41-home.html' where SiteId=1 and TemplateType='IndexPageTemplate'")
    db.commit()
    return product, news


def publish(api, db, www, product, news):
    editor = f'cms/editor?siteId=1&channelId={product}&contentId='
    api('cms/settings/settingsCreateTrigger/actions/edit', dict(
        siteId=1, channelId=product, isCreateChannelIfContentChanged=True,
        createChannelIdsIfContentChanged=[news, 1]), api(editor+'0')['csrfToken'])
    marker = 'P41-' + uuid.uuid4().hex
    table, = db.execute('select TableName from siteserver_Site where Id=1').fetchone()
    assert table.isidentifier()
    item = 0
    existing = next(p for p in www.glob('longxin-*.html') if 'data-model-id=' in
                    p.read_text(encoding='utf8'))
    previous = existing.read_bytes()

    def contains(name, value):
        f = www / name
        return f.exists() and value in f.read_text(encoding='utf8')

    for step in ('insert', 'edit', 'empty', 'offline', 'again'):
        data = api(editor + str(item))
        content = data['content']
        checked = step != 'offline'
        title = marker + step
        content.update(title=title, summary=title, longxinCategory='tube', checked=checked,
                       body='' if step == 'empty' else '<p>' + title + '</p>',
                       checkedLevel=data['site']['checkContentLevel'] if checked else -1)
        action = 'update' if item else 'insert'
        saved = api('cms/editor/actions/' + action, dict(
            siteId=1, channelId=product, contentId=item, content=content, linkTo=data['linkTo'],
            translates=[], isScheduled=False), data['csrfToken'])
        assert saved['value']
        wait_for_generation(api)
        item, = db.execute(f'select Id from "{table}" where Title=?', (title,)).fetchone()
        detail = www / f'longxin-{item}.html'
        pages = ['p41-tube.html', 'p41-news.html', 'p41-home.html', TUBE, 'news.html']
        print(step, '详情存在', detail.exists(), '含当前标题',
              [name for name in pages if contains(name, title)], flush=True)
        assert all((www / name).exists() and contains(name, marker) == checked for name in pages[:3])
        assert not checked or all(contains(name, title) for name in pages[:3])
        assert not any(contains(name, marker) for name in pages[3:])
        assert detail.exists() == checked
        assert existing.read_bytes() == previous
        if checked and step != 'empty':
            assert contains(detail.name, title)
        if step == 'empty':
            assert f'#lx-model-{item}' in (www / pages[0]).read_text(encoding='utf8')
        if step == 'again':
            ids = [db.execute("select Id from siteserver_Template where SiteId=1 "
                              "and TemplateType='FileTemplate' and RelatedFileName=?",
                              ('longxin-' + name,)).fetchone()[0] for name in pages[3:]]
            print('选中模板', ids, flush=True)
            result = api('cms/create/createFile', dict(siteId=1, templateIds=ids),
                         api(editor + str(item))['csrfToken'])
            assert result['value']
            wait_for_generation(api)
            print('文件页结果', [contains(name, title) for name in pages[3:]], flush=True)
            assert all(contains(name, title) for name in pages[3:])
            print('手动生成两个文件页成功', flush=True)


def main():
    if not __debug__:
        raise RuntimeError('请启用断言')
    OUT.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=ART, prefix='p41-') as temp:
        root = Path(temp)
        archive = root / 'official.zip'
        subprocess.run(['git', '-C', ART / 'upstream', 'archive', '--format=zip',
                        '-o', archive, UPSTREAM, 'src'], check=True)
        with zipfile.ZipFile(archive) as source:
            source.extractall(root)
        project = root / 'src/SSCMS.Web'
        with (OUT / 'build.log').open('w') as log:
            subprocess.run(['dotnet', 'build', project / 'SSCMS.Web.csproj', '-c', 'Release',
                            '-v', 'quiet'], stdout=log, stderr=subprocess.STDOUT,
                           check=True, timeout=300)
        runtime = copy_runtime(root)
        with (OUT / 'migration.log').open('w') as log:
            subprocess.run(['dotnet', CLI, 'longxin', 'import', '--auto-upgrade'], cwd=runtime,
                           check=True, stdout=log, stderr=subprocess.STDOUT, timeout=240)
        for name in ('SSCMS.Core.dll', 'SSCMS.Web.dll', 'SSCMS.dll', 'Datory.dll'):
            shutil.copy2(BUILD / name, runtime / name)
        with closing(sqlite3.connect(runtime / 'database.sqlite')) as db:
            key = forms(db)
            with server(runtime, BUILD, 'current', OUT):
                check_forms(key, db, False)
        official = project / 'bin/Release/net8.0'
        for name in ('SSCMS.Core.dll', 'SSCMS.Web.dll', 'SSCMS.dll', 'Datory.dll'):
            shutil.copy2(official / name, runtime / name)
        with closing(sqlite3.connect(runtime / 'database.sqlite')) as db:
            key = forms(db)
            www = runtime / 'wwwroot'
            channels = configure(db, www)
            with server(runtime, BUILD, 'official', OUT) as api:
                check_forms(key, db, True)
                publish(api, db, www, *channels)
            assert db.execute('pragma integrity_check').fetchone() == ('ok',)


if __name__ == '__main__':
    main()
