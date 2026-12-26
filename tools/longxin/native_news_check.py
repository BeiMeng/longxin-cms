"""在一次性副本中对照官方编辑器，验证新闻字段与静态发布。"""
import http.cookiejar
import json
import os
import re
import shutil
import socket
import sqlite3
import subprocess
import tempfile
import time
import uuid
from contextlib import closing, contextmanager
from pathlib import Path
from urllib.request import HTTPCookieProcessor, ProxyHandler, Request, build_opener

from playwright.sync_api import sync_playwright

from business_publish_audit import CMS, wait_for

ART = CMS / 'artifacts'
SOURCE = ART / 'longxin-runtime'
UPSTREAM = '09ab59b9dd422782d9e1fe54f05088645f7c93e7'
BASE = 'http://127.0.0.1:5090'
OUT = ART / 'native-news-report'


def prepare(root):
    runtime = copy_runtime(root)
    src = root / 'src-copy'
    subprocess.run(['git', 'clone', '--quiet', '--local', str(CMS), str(src)], check=True)
    subprocess.run(['git', '-C', src, 'checkout', '--quiet', '--detach',
                    '847e4233fc693843a12fceb1e6a8b990df2e5f6e'], check=True)
    for action in ('Get', 'Insert'):
        path = f'src/SSCMS.Web/Controllers/Admin/Cms/Editor/EditorController.{action}.cs'
        (src / path).write_bytes(subprocess.check_output(
            ['git', '-C', ART / 'upstream', 'show', f'{UPSTREAM}:{path}']))
    project = src / 'tools/longxin/admin-check'
    with (OUT / 'build.log').open('w') as log:
        subprocess.run(['dotnet', 'build', project / 'AdminCheck.csproj', '-c', 'Release',
                        '-v', 'quiet'], check=True, stdout=log, stderr=subprocess.STDOUT)
    return runtime, project / 'bin/Release/net8.0'


def copy_runtime(root, source=SOURCE):
    config = json.loads((source / 'sscms.json').read_text(encoding='utf-8-sig'))
    if any(k.upper().startswith(('SSCMS_', 'DATABASE__', 'REDIS__')) for k in os.environ):
        raise ValueError('请移除可能覆盖本地数据库的环境变量后重试')
    if (config['Database']['ConnectionString'] != 'Data Source=~/database.sqlite;Version=3;'
            or config['Redis']['ConnectionString']):
        raise ValueError('仅支持本地独立 SQLite 配置')
    runtime = root / 'runtime'
    shutil.copytree(source, runtime, ignore=shutil.ignore_patterns(
        'database.sqlite*', '*.log', 'backups', '.admin-check-session.json'))
    with closing(sqlite3.connect((source / 'database.sqlite').as_uri() + '?mode=ro',
                                 uri=True)) as origin, closing(sqlite3.connect(
                                     runtime / 'database.sqlite')) as db:
        origin.backup(db)
        assert db.execute('pragma integrity_check').fetchone() == ('ok',)
    return runtime


@contextmanager
def server(runtime, build, phase, output=OUT):
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 5090))
    session = runtime / '.admin-check-session.json'
    subprocess.run(['dotnet', build / 'AdminCheck.dll', runtime], check=True)
    token = json.loads(session.read_text(encoding='utf8'))['token']
    session.unlink()
    opener = build_opener(ProxyHandler({}), HTTPCookieProcessor(http.cookiejar.CookieJar()))

    def api(route, data=None, csrf=None):
        headers = {'Authorization': 'Bearer ' + token, 'Content-Type': 'application/json'}
        if csrf:
            headers['X-CSRF-TOKEN'] = csrf
        req = Request(BASE + '/api/admin/' + route, headers=headers,
                      data=json.dumps(data).encode() if data is not None else None)
        with opener.open(req, timeout=30) as response:
            return json.load(response)

    with (output / (phase + '.log')).open('w') as log:
        process = subprocess.Popen(['dotnet', 'SSCMS.Web.dll', '--urls', BASE], cwd=runtime,
                                   stdout=log, stderr=subprocess.STDOUT)
        try:
            for _ in range(80):
                if process.poll() is not None:
                    raise RuntimeError('副本启动失败，请检查本地日志')
                try:
                    with opener.open(BASE + '/news.html', timeout=2):
                        break
                except OSError:
                    time.sleep(.25)
            else:
                raise TimeoutError('副本启动超时')
            yield api
        finally:
            process.terminate()
            process.wait(timeout=20)


def capture(phase, count, output=OUT):
    with sync_playwright() as pw:
        browser = pw.chromium.launch()
        for width in (375, 1440):
            page = browser.new_page(viewport={'width': width, 'height': 900})
            page.route('**/*', lambda route: route.continue_()
                       if route.request.url.startswith(BASE + '/') else route.abort())
            page.goto(BASE + '/news.html', wait_until='networkidle')
            assert page.locator('main .news-card').count() == count
            # 滚动触发折叠区域图片的延迟加载，等新闻封面解码后再截图。
            for y in range(0, page.evaluate('document.documentElement.scrollHeight'), 500):
                page.evaluate('(y) => scrollTo({top:y,behavior:"instant"})', y)
                page.wait_for_timeout(100)
            page.wait_for_function('''() => [...document.querySelectorAll('main .news-card img')]
                .every(img => img.complete && img.naturalWidth > 0)''')
            page.evaluate('scrollTo({top:0,behavior:"instant"})')
            page.wait_for_timeout(500)
            page.screenshot(path=output / f'{phase}-{width}.png', full_page=True,
                            animations='disabled')
            if phase == 'restored':
                assert (output / f'baseline-{width}.png').read_bytes() == (
                    output / f'restored-{width}.png').read_bytes(), f'{width} 新闻列表截图有差异'
            page.close()
        browser.close()


def configure(db, table, channels, baseline, raw):
    # 仅在临时副本补充默认字段的空显示名，不覆盖任何已配置的样式。
    for kind, channel in channels.items():
        for name in set(raw[kind]) - set(baseline[kind]):
            if name not in {'Author', 'SubTitle', 'Source', 'VideoUrl', 'Body'}:
                raise ValueError(name)
            db.execute("""insert into siteserver_TableStyle
                (Guid,RelatedIdentity,TableName,AttributeName,DisplayName,InputType,
                 Taxis,List,Horizontal,CreatedDate,LastModifiedDate)
                select ?,?,?,?,'','Text',0,0,0,datetime('now'),datetime('now')
                where not exists(select 1 from siteserver_TableStyle
                where RelatedIdentity=? and TableName=? and AttributeName=?)""",
                (str(uuid.uuid4()), channel, table, name, channel, table, name))
    db.commit()


def exercise(api, db, table, channel, www, count):
    marker = 'NEWS-' + uuid.uuid4().hex
    cover, = db.execute(
        f'select ImageUrl from "{table}" where ChannelId=? and Checked=1 and ImageUrl<>? limit 1',
        (channel, '')).fetchone()

    def save(item, title, checked):
        result = api(f'cms/editor?siteId=1&channelId={channel}&contentId={item}')
        content = result['content']
        level = result['site']['checkContentLevel'] if checked else -1
        content.update(title=title, imageUrl=cover, body='<p>' + title + ' BODY</p>',
                       checked=checked, checkedLevel=level)
        action = 'update' if item else 'insert'
        response = api('cms/editor/actions/' + action, {
            'siteId': 1, 'channelId': channel, 'contentId': item, 'content': content,
            'linkTo': result['linkTo'], 'translates': [], 'isScheduled': False
        }, result['csrfToken'])
        assert response['value']

    def listed(title):
        return title in (www / 'news.html').read_text(encoding='utf8')

    save(0, marker, True)
    item = db.execute(f'select Id from "{table}" where Title=?', (marker,)).fetchone()[0]
    detail = www / f'longxin-{item}.html'
    for suffix, checked in [('', True), (' EDIT', True), (' EDIT', False), (' AGAIN', True)]:
        title = marker + suffix
        if suffix:
            save(item, title, checked)
        if checked:
            wait_for(lambda: listed(title) and detail.exists()
                     and title + ' BODY' in detail.read_text(encoding='utf8'))
        else:
            wait_for(lambda: not listed(marker) and not detail.exists())
            capture('restored', count)
        print('新闻发布验证通过', suffix or '新增', checked, flush=True)


def main():
    if not __debug__:
        raise RuntimeError('请在启用断言的情况下运行')
    OUT.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=ART, prefix='news-') as tmp:
        runtime, build = prepare(Path(tmp))
        with closing(sqlite3.connect(runtime / 'database.sqlite')) as db:
            table, = db.execute('select TableName from siteserver_Site where Id=1').fetchone()
            assert re.fullmatch(r'\w+', table)
            channels = {key.removeprefix('lx-business-'): value for key, value in db.execute(
                "select IndexName,Id from siteserver_Channel where IndexName like 'lx-business-%'")}
            assert set(channels) == {'news', 'product', 'case', 'blog', 'download'}
            count, = db.execute(f'select count(*) from "{table}" where ChannelId=? and Checked=1',
                                (channels['news'],)).fetchone()
            fields = {}
            for phase in ('baseline', 'raw', 'pilot'):
                if phase == 'raw':
                    shutil.copy2(build / 'SSCMS.Web.dll', runtime / 'SSCMS.Web.dll')
                if phase == 'pilot':
                    configure(db, table, channels, fields['baseline'], fields['raw'])
                with server(runtime, build, phase) as api:
                    fields[phase] = {kind: [s['attributeName'] for s in api(
                        f'cms/editor?siteId=1&channelId={channel}&contentId=0')['styles']]
                        for kind, channel in channels.items()}
                    (OUT / 'fields.json').write_text(json.dumps(fields, indent=2), encoding='utf8')
                    if phase == 'baseline':
                        capture(phase, count)
                    if phase == 'pilot':
                        assert fields[phase] == fields['baseline']
                        exercise(api, db, table, channels['news'], runtime / 'wwwroot', count)
                        capture(phase, count + 1)


if __name__ == '__main__':
    main()
