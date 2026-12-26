"""用临时 SQLite 副本验证正式容器入口、重启和两种宽度的站点页面。"""
import json
import os
import secrets
import sqlite3
import subprocess
import tempfile
import time
from contextlib import closing
from pathlib import Path
from urllib.parse import urlsplit
from urllib.request import ProxyHandler, build_opener

from playwright.sync_api import sync_playwright

from native_news_check import ART, copy_runtime

OUT = ART / 'native-container-report'
IMAGE = 'longxin-cms:v13-check'


def docker(*args, env=None):
    return subprocess.check_output(['docker', *args], env=env, timeout=120,
                                   encoding='utf8', errors='replace').strip()


def ready(container):
    port = docker('port', container, '8080/tcp').split(':')[-1]
    base = f'http://127.0.0.1:{int(port)}'
    opener = build_opener(ProxyHandler({}))
    for _ in range(360):
        if docker('inspect', '--format', '{{.State.Running}}', container) != 'true':
            raise RuntimeError('容器提前退出')
        try:
            with opener.open(base + '/news.html', timeout=3) as response:
                if response.status == 200:
                    return base
        except OSError:
            time.sleep(1)
    raise TimeoutError('容器未就绪')


def browse(base, pages):
    results = []
    with sync_playwright() as pw:
        browser = pw.chromium.launch()
        for width in (375, 1440):
            context = browser.new_context(viewport=dict(width=width, height=900))
            context.route('**/*', lambda r: r.continue_() if r.request.url.startswith(base + '/') else r.abort())
            page = context.new_page()
            errors = []
            page.on('pageerror', lambda e: errors.append(type(e).__name__))
            page.on('response', lambda r: errors.append([r.status, urlsplit(r.url).path])
                    if r.status >= 400 and r.url.startswith(base + '/') else None)
            for name in pages:
                errors.clear()
                response = page.goto(base + '/' + name, wait_until='networkidle', timeout=60000)
                count = page.locator('header [data-model-id]').count()
                overflow = page.evaluate('document.documentElement.scrollWidth - innerWidth')
                broken = page.evaluate("""() => Array.from(document.images)
                    .filter(i => i.currentSrc && i.complete && !i.naturalWidth && i.currentSrc.startsWith(location.origin))
                    .map(i => new URL(i.currentSrc).pathname)""")
                expected = 0 if name == 'reference-6860776e5611.html' else 88
                row = dict(page=name, width=width, status=response.status, menu=count,
                           overflow=overflow, broken=broken, errors=list(errors))
                row['ok'] = response.status == 200 and count == expected and overflow <= 1 and not broken and not errors
                results.append(row)
                if not row['ok']:
                    print(row, flush=True)
                if name == 'blog.html':
                    pagination = page.locator('.lx-pagination')
                    assert '1 / 8' in pagination.inner_text()
                    pagination.get_by_text('Next', exact=True).click()
                    assert '2 / 8' in pagination.inner_text()
            context.close()
            print(width, len(pages), '页完成', flush=True)
        browser.close()
    return results


def main():
    if not __debug__:
        raise RuntimeError('请启用断言')
    OUT.mkdir(exist_ok=True)
    report = OUT / 'result.json'
    report.unlink(missing_ok=True)
    with tempfile.TemporaryDirectory(dir=ART, prefix='container-') as folder:
        runtime = copy_runtime(Path(folder))
        www = runtime / 'wwwroot'
        dbfile = www / 'sitefiles/database.sqlite'
        if dbfile.exists():
            raise FileExistsError('副本已包含容器数据库，请核对样本站')
        (runtime / 'database.sqlite').rename(dbfile)
        with closing(sqlite3.connect(dbfile)) as db:
            db.execute('delete from siteserver_FormData')
            db.commit()
            table, = db.execute('select TableName from siteserver_Site where Id=1').fetchone()
            assert table.isidentifier()
            details = [f'longxin-{item}.html' for item, in db.execute(
                f"select Id from {table} where SiteId=1 and Checked=1 and trim(coalesce(Body,''))<>'' order by Id")]
        assert len(details) == 4
        # 使用一次性配置，绝不将原站的密钥传给测试容器。
        key = secrets.token_hex(16) + '.' + secrets.token_hex(16)
        config = runtime / 'sscms.json'
        config.write_text(json.dumps(dict(SecurityKey=key, IsDisablePlugins=True)), encoding='utf8')
        cid = docker('run', '-d', '--pull=never', '-p', '127.0.0.1::8080',
                     '--mount', f'type=bind,source={www},target=/app/wwwroot',
                     '--mount', f'type=bind,source={config},target=/app/sscms.json',
                     '-e', 'SSCMS_DATABASE_TYPE=SQLite', '-e', 'SSCMS_SECURITY_KEY', IMAGE,
                     env=dict(os.environ, SSCMS_SECURITY_KEY=key))
        try:
            ready(cid)
            assert (www / 'sitefiles/plugins/Longxin.Publishing/Longxin.Publishing.dll').is_file()
            with closing(sqlite3.connect(dbfile)) as db:
                assert db.execute('select count(*) from siteserver_Channel where SiteId=1').fetchone() == (6,)
                product, = db.execute("select Id from siteserver_Channel where IndexName='lx-business-product'").fetchone()
            paths = sorted((www / 'Template').glob('longxin-*.html'))
            assert len(paths) == 26
            pages = [p.name[8:] for p in paths] + details
            stamps = [(www / name).stat().st_mtime_ns for name in pages]
            print('容器首次启动完成', flush=True)
            docker('restart', cid)
            base = ready(cid)
            assert stamps == [(www / name).stat().st_mtime_ns for name in pages]
            print(f'容器重启后 {len(pages)} 个文件时间戳一致', flush=True)
            # 模拟发布期间进程中断，验证下次容器启动会重建未完成的分类页。
            docker('stop', cid)
            pending = www / 'sitefiles/.longxin-publishing/1.pending'
            pending.write_text(json.dumps([dict(ChannelId=product, ContentId=0)]), encoding='utf8')
            tube = www / 'tube-metal-laser-cutting-machine.html'
            tube.unlink()
            docker('start', cid)
            base = ready(cid)
            for _ in range(240):
                if not pending.exists():
                    break
                time.sleep(.5)
            assert not pending.exists() and 'LX-F16' in tube.read_text(encoding='utf8')
            print('容器重启补生成通过', flush=True)
            results = browse(base, pages)
        finally:
            docker('rm', '-f', cid)
        with closing(sqlite3.connect(dbfile)) as db:
            assert db.execute('pragma integrity_check').fetchone() == ('ok',)
            state, = db.execute('select ExtendValues from siteserver_Site where Id=1').fetchone()
            version = {k.lower(): v for k, v in json.loads(state).items()}['longxintemplateversion']
            assert int(version) == 13
        report.write_text(json.dumps(results, ensure_ascii=False, indent=2), encoding='utf8')
        assert all(row['ok'] for row in results), '请检查容器页面报告'


if __name__ == '__main__':
    main()
