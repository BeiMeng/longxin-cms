"""在本地临时 SQLite 空站验证新站导入、重复导入和模板包恢复。"""
import json
import os
import re
import secrets
import shutil
import socket
import sqlite3
import subprocess
import sys
import tempfile
import time
import zipfile
from contextlib import closing
from pathlib import Path
from urllib.request import ProxyHandler, build_opener

from bs4 import BeautifulSoup

from native_editor_audit import verify_bindings
from native_menu_audit import check_pages
from native_news_check import ART, CMS
from native_news_template_audit import catalog_snapshot, other_lists, snapshot

OUT = ART / 'native-restore-report'
MIGRATOR = ART / 'longxin-migrator/Longxin.Migrator.dll'
BASE = 'http://127.0.0.1:5091'


def run(log, *args, cwd=CMS):
    subprocess.run(args, cwd=cwd, stdout=log, stderr=subprocess.STDOUT, check=True, timeout=420)


def initialize(runtime, log):
    run(log, 'dotnet', 'publish', 'src/SSCMS.Web/SSCMS.Web.csproj', '-c', 'Release',
        '--no-restore', '-o', runtime, '-v', 'quiet')
    config = dict(SecurityKey=secrets.token_hex(16) + '.' + secrets.token_hex(16),
                  Database=dict(Type='SQLite', ConnectionString='Data Source=~/database.sqlite;Version=3;'),
                  Redis=dict(ConnectionString=''), IsDisablePlugins=True)
    (runtime / 'sscms.json').write_text(json.dumps(config), encoding='utf8')
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 5091))
    opener = build_opener(ProxyHandler({}))
    process = subprocess.Popen(['dotnet', 'SSCMS.Web.dll', '--urls', BASE],
                               cwd=runtime, stdout=log, stderr=subprocess.STDOUT)
    try:
        for _ in range(120):
            if process.poll() is not None:
                raise RuntimeError('临时空站未启动')
            try:
                with opener.open(BASE + '/api/admin/install', timeout=2) as response:
                    if response.status == 200:
                        break
            except OSError:
                time.sleep(.25)
        else:
            raise TimeoutError('安装接口未就绪')
        run(log, sys.executable, 'tools/longxin/setup.py', '--url', BASE, '--runtime', runtime)
    finally:
        process.terminate()
        process.wait(timeout=30)


def inspect_site(path):
    with closing(sqlite3.connect(path / 'database.sqlite')) as db:
        assert db.execute('pragma integrity_check').fetchone() == ('ok',)
        channels = {key[12:]: cid for key, cid in db.execute(
            "select IndexName,Id from siteserver_Channel where SiteId=1 and IndexName like 'lx-business-%'")}
        verify_bindings(db, channels)
        check_pages(db, path / "wwwroot")
        table, = db.execute('select TableName from siteserver_Site where Id=1').fetchone()
        assert table.isidentifier()
        counts = {kind: db.execute(f'select count(*) from "{table}" where ChannelId=? and Checked=1',
                                   (cid,)).fetchone()[0] for kind, cid in channels.items()}
        assert counts == dict(product=44, blog=90, news=12, case=12, download=5), counts
        assert db.execute(f'select count(*),count(distinct Source) from "{table}" where SiteId=1').fetchone() == (163, 163)
        sources = dict(db.execute(f'select Id,Source from "{table}" where SiteId=1'))
        details = db.execute(f"select Id,Source,Title from {table} where SiteId=1 and Checked=1 "
                             "and trim(coalesce(Body,''))<>''").fetchall()
    www = path / 'wwwroot'
    for item, source, title in details:
        doc = BeautifulSoup((www / f'longxin-{item}.html').read_text(encoding='utf8'), 'html.parser')
        assert [x['href'] for x in doc.select('link[rel=canonical]')] == [f'longxin-{item}.html']
        heading = doc.select_one('main h1')
        assert heading and heading.get_text(' ', strip=True).split() == title.split(), source
    templates = sorted((www / 'Template').glob('longxin-*.html'))
    assert len(templates) == 26
    for template in templates + [www / 'Template/Content/longxin-detail.html']:
        assert '<stl:longxin' not in template.read_text(encoding='utf8').lower()
    catalog = catalog_snapshot(www, templates)
    assert sum(rows is None for rows, _ in catalog.values()) == 12
    return counts, *normalize(sources, catalog, snapshot(www), other_lists(www)), {
        source: ' '.join(title.split()) for _, source, title in details}


def normalize(sources, catalog, news, lists):
    # 原生恢复会重新分配内容 ID，逐一核对菜单和卡片指向的来源标识。
    def link(value):
        if not value:
            return value
        return re.sub(r'(longxin-|lx-model-|[?&]product=)(\d+)(?=\.html|#|&|$)',
                      lambda match: match[1] + sources[int(match[2])], value)

    pages = {}
    for page, (menu, cards) in catalog.items():
        rows = None if menu is None else [(sources[int(i)], link(url), title) for i, url, title in menu]
        pages[page] = rows, [(link(i), text, image, list(map(link, links)))
                             for i, text, image, links in cards]

    def items(rows):
        return [(title, link(href), *rest) for title, href, *rest in rows]

    return pages, items(news), {key: items(rows) for key, rows in lists.items()}


def compare_legacy(expected, actual):
    # 旧包可能保留运营人员补写的正文。仅允许同一张案例卡片增加指向该正文的链接。
    assert actual[:3] == expected[:3]
    assert expected[4].items() <= actual[4].items()
    added = actual[4].keys() - expected[4].keys()
    lists = dict(expected[3])
    cases = list(lists['customer-cases.html'])
    for source in added:
        assert source.startswith('business-case-'), source
        title = actual[4][source]
        index, = [i for i, row in enumerate(cases) if row[0] == title and not row[1]]
        cases[index] = (title, f'longxin-{source}.html', *cases[index][2:])
    lists['customer-cases.html'] = cases
    assert actual[3] == lists, '旧包恢复后的链接或卡片与来源不符'
    return sorted(added)


def main():
    if not __debug__ or any(k.upper().startswith(('SSCMS_', 'DATABASE__', 'REDIS__')) for k in os.environ):
        raise RuntimeError('请启用断言并移除覆盖测试连接的环境变量')
    manifest = ART / 'longxin/manifest.json'
    old = ART / 'longxin-unified-details/template'
    if not manifest.is_file() or not MIGRATOR.is_file():
        raise FileNotFoundError('请先构建静态清单并发布独立迁移工具')
    OUT.mkdir(exist_ok=True)
    result = OUT / 'result.json'
    result.unlink(missing_ok=True)
    with tempfile.TemporaryDirectory(dir=ART, prefix='restore-') as folder, (OUT / 'run.log').open('wb') as log:
        root = Path(folder)
        empty = root / 'empty'
        initialize(empty, log)
        runtime = root / 'import'
        shutil.copytree(empty, runtime)
        package = root / 'package'
        run(log, 'dotnet', MIGRATOR, '--manifest', manifest, '--package', package, cwd=runtime)
        expected = inspect_site(runtime)
        print('空站导入通过', expected[0], flush=True)
        run(log, 'dotnet', MIGRATOR, '--manifest', manifest, cwd=runtime)
        assert inspect_site(runtime) == expected, '重复导入后页面或数据发生变化'
        print('重复导入通过', flush=True)
        extracted = root / 'extracted'
        with zipfile.ZipFile(package.with_suffix('.zip')) as archive:
            assert not any(Path(n).name.lower() in {'sscms.json', 'local-admin.json', 'database.sqlite'}
                           for n in archive.namelist())
            archive.extractall(extracted)
        restored = []
        added = []
        packages = [('export', extracted)]
        if old.is_dir():
            packages.append(('legacy', old))
        for label, source in packages:
            target = root / label
            shutil.copytree(empty, target)
            run(log, 'dotnet', MIGRATOR, '--template', source, cwd=target)
            actual = inspect_site(target)
            if label == 'legacy':
                added = compare_legacy(expected, actual)
                print('旧包额外正文来源', added, flush=True)
            else:
                assert actual == expected, '导出包恢复后列表或菜单快照不一致'
            restored.append(label)
            print(label, '恢复通过', flush=True)
        result.write_text(json.dumps(dict(counts=expected[0], pages=len(expected[1]),
                                          reimport=True, restored=restored, legacyExtraDetails=added), indent=2), encoding='utf8')


if __name__ == '__main__':
    main()
