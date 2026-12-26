"""在临时副本验证原生字段升级、重复执行及五类内容的审核发布。"""
import argparse
import json
import re
import shutil
import sqlite3
import subprocess
import tempfile
import time
import uuid
from contextlib import closing
from pathlib import Path

from bs4 import BeautifulSoup

from native_news_check import ART, CMS, copy_runtime, server

OUT = ART / 'native-editor-report'
MIGRATOR = CMS / 'tools/longxin/migrator/bin/Release/net8.0/Longxin.Migrator.dll'
BUILD = CMS / 'tools/longxin/admin-check/bin/Release/net8.0'
PAGES = dict(news='news.html', blog='blog.html', case='customer-cases.html',
             download='download-center.html', product='tube-metal-laser-cutting-machine.html')


CARDS = dict(news='.news-card', blog='.fr-article-card-alpha',
             case='.product-customer-case-card', download='.download-tab-card',
             product='.lx-card')


def migrate(runtime, *args):
    with (OUT / 'migration.log').open('ab') as log:
        subprocess.run(['dotnet', MIGRATOR, *args], cwd=runtime,
                       stdout=log, stderr=subprocess.STDOUT, check=True, timeout=180)


def fields(api, channels):
    return {kind: [(s['attributeName'], s['displayName'], s['inputType'])
                   for s in api(f'cms/editor?siteId=1&channelId={channel}&contentId=0')['styles']]
            for kind, channel in channels.items()}


def wait_for_generation(api):
    for _ in range(240):
        tasks = api('cms/create/createStatus?siteId=1')['value']['tasks']
        for task in tasks:
            if not task['isPending'] and not task['isSuccess']:
                raise AssertionError((task['name'], task['errorMessage']))
        if not any(task['isPending'] for task in tasks):
            return
        time.sleep(.5)
    raise TimeoutError('静态生成队列在两分钟内未清空')


LISTS = {**PAGES, 'product': 'product.html'}
LINKS = dict(product=['home', 'news', 'blog', 'case', 'download'], news=['home'],
             blog=['home'], case=['product'], download=[])


def verify_bindings(db, channels):
    ids = dict(channels, home=1)
    rows = db.execute("select Id,TemplateType,RelatedFileName,CreatedFileFullName,DefaultTemplate "
                      "from siteserver_Template where SiteId=1 order by Id").fetchall()
    assert sum(t[1] == 'FileTemplate' for t in rows) == 13
    home, = [t for t in rows if t[1] == 'IndexPageTemplate' and t[4]]
    assert home[2:4] == ('Template/longxin-index.html', '@/index.html')
    displays = dict(db.execute("select c.Id,c.FilePath from siteserver_Channel c "
                               "join siteserver_Template t on c.ChannelTemplateId=t.Id "
                               "where c.SiteId=1 and c.IndexName like 'lonx-display-%' "
                               "and t.TemplateType='ChannelTemplate' and t.RelatedFileName='longxin-'||c.FilePath"))
    assert len(displays) == len(set(displays.values())) == 7
    assert PAGES['product'] in displays.values()
    settings = {}
    for kind, page in LISTS.items():
        path, template, raw = db.execute(
            'select FilePath,ChannelTemplateId,ExtendValues from siteserver_Channel where Id=?',
            (ids[kind],)).fetchone()
        assert path == page and (template, 'ChannelTemplate', 'longxin-' + page) in [
            t[:3] for t in rows]
        cfg = json.loads(raw)
        assert cfg['isCreateChannelIfContentChanged']
        linked = cfg.get('createChannelIdsIfContentChanged') or ''
        targets = set(map(int, filter(None, linked.split(','))))
        assert targets - displays.keys() == {ids[k] for k in LINKS[kind]}
        if kind == 'product':
            assert displays.keys() <= targets
        settings[kind] = (path, template, linked)
    return rows, settings


def exercise(api, db, table, channel, kind, www, rapid):
    page = www / LISTS[kind]
    marker = 'TEST-' + uuid.uuid4().hex
    image, = db.execute(f'select ImageUrl from "{table}" where ImageUrl<>? limit 1',
                        ('',)).fetchone()
    file_url, = db.execute(f'select FileUrl from "{table}" where FileUrl<>? limit 1',
                           ('',)).fetchone()
    item = 0
    for step, checked in [('insert', True), ('edit', True), ('offline', False), ('again', True)]:
        data = api(f'cms/editor?siteId=1&channelId={channel}&contentId={item}')
        content = data['content']
        title = marker + '-' + step
        content.update(title=title, summary=title, imageUrl=image, fileUrl=file_url,
                       checked=checked,
                       checkedLevel=data['site']['checkContentLevel'] if checked else -1)
        if kind != 'download':
            content['body'] = '<p>' + title + ' BODY</p>'
        if kind in ('product', 'download'):
            content['longxinCategory'] = 'tube' if kind == 'product' else 'catalog'
        action = 'update' if item else 'insert'
        linked = [www / ('index.html' if k == 'home' else LISTS[k]) for k in [kind, *LINKS[kind]]]
        if kind == 'product':
            linked.append(www / PAGES['product'])
        previous = {p: p.stat().st_mtime_ns for p in linked}
        result = api('cms/editor/actions/' + action, {
            'siteId': 1, 'channelId': channel, 'contentId': item, 'content': content,
            'linkTo': data['linkTo'], 'translates': [], 'isScheduled': False
        }, data['csrfToken'])
        assert result['value']
        row = db.execute(f'select Id,Checked from "{table}" where ChannelId=? and Title=?',
                         (channel, title)).fetchone()
        assert row and bool(row[1]) == checked and (not item or item == row[0])
        item = row[0]
        detail = www / f'longxin-{item}.html'
        if not rapid:
            wait_for_generation(api)
        html = ''
        for _ in range(240):
            try:
                html = page.read_text(encoding='utf8')
                if not checked:
                    if marker not in html and not detail.exists():
                        break
                elif title in html:
                    cards = BeautifulSoup(html, 'html.parser').select(CARDS[kind])
                    matches = [card for card in cards if title in card.get_text()]
                    if len(matches) == 1:
                        card = matches[0]
                        links = [node.get('href') for node in [card, *card.select('a')]]
                        if kind == 'download':
                            if not detail.exists() and file_url.removeprefix('@') in links:
                                break
                        elif detail.name in links and title + ' BODY' in detail.read_text(
                                encoding='utf8'):
                            break
            except (FileNotFoundError, PermissionError):
                pass
            time.sleep(.25)
        else:
            raise AssertionError((kind, step, title in html, detail.exists()))
        if not rapid:
            for target in linked:
                assert target.stat().st_mtime_ns > previous[target], (kind, step, target.name)
                if kind == 'product':
                    text = target.read_text(encoding='utf8')
                    assert (marker in text) == checked and (not checked or title in text), target
        if kind == 'product' and not rapid:
            tube = BeautifulSoup((www / PAGES[kind]).read_bytes(), 'html.parser')
            card = tube.select_one(f'main #lx-model-{item}')
            assert (card is not None) == checked and (not checked or title in card.get_text())
        print(kind, step, '通过', flush=True)


def main():
    if not __debug__:
        raise RuntimeError('请启用断言')
    parser = argparse.ArgumentParser()
    parser.add_argument('--rapid', action='store_true', help='页面出现后立即继续编辑，不等全部任务完成')
    rapid = parser.parse_args().rapid
    OUT.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=ART, prefix='editor-') as tmp:
        runtime = copy_runtime(Path(tmp))
        with closing(sqlite3.connect(runtime / 'database.sqlite')) as db:
            table, = db.execute('select TableName from siteserver_Site where Id=1').fetchone()
            assert re.fullmatch(r'\w+', table)
            channels = {key.removeprefix('lx-business-'): value for key, value in db.execute(
                "select IndexName,Id from siteserver_Channel where SiteId=1 and IndexName like 'lx-business-%'")}
            assert set(channels) == set(PAGES)
            with server(runtime, BUILD, 'baseline', OUT) as api:
                expected = fields(api, channels)

            def styles():
                return db.execute('select Id,DisplayName,* from siteserver_TableStyle '
                                  'order by Id').fetchall()

            def contents():
                return db.execute(f'select * from "{table}" order by Id').fetchall()

            original, records = styles(), contents()
            args = ('--upgrade-editor-fields', '--site=1')
            migrate(runtime, *args, '--preview')
            assert original == styles() and records == contents()
            migrate(runtime, '--auto-upgrade')
            bindings = verify_bindings(db, channels)
            upgraded = styles()
            assert upgraded[:len(original)] == original
            assert all(row[1] in ('', None) for row in upgraded[len(original):])
            migrate(runtime, *args)
            migrate(runtime, '--auto-upgrade')
            assert bindings == verify_bindings(db, channels)
            assert upgraded == styles() and records == contents()
            print('新增字段配置', len(upgraded) - len(original), flush=True)
            for name in ('SSCMS.Core.dll', 'SSCMS.Web.dll'):
                shutil.copy2(BUILD / name, runtime / name)
            with server(runtime, BUILD, 'native', OUT) as api:
                actual = fields(api, channels)
                assert actual == expected, (actual, expected)
                assert {k: len(v) for k, v in actual.items()} == dict(
                    product=10, news=6, blog=7, case=6, download=5)
                for kind in ('product', 'download', 'news', 'case', 'blog'):
                    exercise(api, db, table, channels[kind], kind, runtime / 'wwwroot', rapid)
            assert db.execute('pragma integrity_check').fetchone() == ('ok',)
            (OUT / 'fields.json').write_text(json.dumps(actual, ensure_ascii=False, indent=2),
                                             encoding='utf8')


if __name__ == '__main__':
    main()
