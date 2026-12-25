"""对照旧版新闻页，在一次性副本验证原生模板升级和后台发布。"""
import json
import re
import shutil
import sqlite3
import subprocess
import tempfile
import uuid
from contextlib import closing
from pathlib import Path

from bs4 import BeautifulSoup
from playwright.sync_api import sync_playwright

from native_editor_audit import BUILD, CLI, wait_for_generation
from native_news_check import ART, BASE, capture, copy_runtime, server

OUT = ART / 'native-news-template-report'


def cards(www):
    page = BeautifulSoup((www / 'news.html').read_text(encoding='utf8'), 'html.parser')
    assert json.loads(page.select_one('#longxin-data').string)['siteId'] == 1
    return page.select('main .news-card')


def snapshot(www):
    return [(' '.join(c.h2.get_text().split()), c.get('href'), c.img['src'] if c.img else '',
             c.select_one('.news-date').text if c.select_one('.news-date') else '')
            for c in cards(www)]


def check_pagination(marker):
    with sync_playwright() as pw:
        browser = pw.chromium.launch()
        page = browser.new_page(viewport={'width': 375, 'height': 900})
        page.route('**/*', lambda route: route.continue_()
                   if route.request.url.startswith(BASE + '/') else route.abort())
        page.goto(BASE + '/news.html', wait_until='networkidle')
        news = page.locator('main .news-card').filter(has_text=marker)
        assert news.count() == 1 and not news.is_visible()
        page.locator('.lx-pagination button').last.click()
        assert news.is_visible()
        page.locator('.lx-pagination button').first.click()
        assert not news.is_visible()
        browser.close()


def exercise(api, db, www, baseline):
    table, = db.execute('select TableName from siteserver_Site where Id=1').fetchone()
    assert re.fullmatch(r'\w+', table)
    channel, = db.execute("select Id from siteserver_Channel where SiteId=1 and "
                          "IndexName='lx-business-news'").fetchone()
    cover, = db.execute(f'select ImageUrl from "{table}" where ChannelId=? and ImageUrl<>? limit 1',
                        (channel, '')).fetchone()
    marker = 'NEWS-' + uuid.uuid4().hex
    item = 0
    for stage in ('empty', 'full', 'clear', 'offline', 'again'):
        data = api(f'cms/editor?siteId=1&channelId={channel}&contentId={item}')
        content = data['content']
        checked = stage != 'offline'
        body = stage in ('full', 'again')
        title = marker + ' ' + stage
        content.update(title=title, imageUrl=cover if body else '',
                       body='<p>' + title + ' BODY</p>' if body else '',
                       checked=checked, checkedLevel=data['site']['checkContentLevel'] if checked else -1)
        action = 'update' if item else 'insert'
        result = api('cms/editor/actions/' + action, {
            'siteId': 1, 'channelId': channel, 'contentId': item, 'content': content,
            'linkTo': data['linkTo'], 'translates': [], 'isScheduled': False
        }, data['csrfToken'])
        assert result['value']
        wait_for_generation(api)
        item, = db.execute(f'select Id from "{table}" where Title=?', (title,)).fetchone()
        detail = www / f'longxin-{item}.html'
        current = snapshot(www)
        assert current[:len(baseline)] == baseline
        assert len(current) == len(baseline) + int(checked)
        assert detail.exists() == body
        if checked:
            card = cards(www)[-1]
            assert card.h2.get_text(strip=True) == title
            if body:
                assert card['href'] == detail.name and card.img['src']
                assert title + ' BODY' in detail.read_text(encoding='utf8')
            else:
                assert card.get('href') is None and card.img is None
                assert card.get('aria-disabled') == 'true'
        if stage == 'empty':
            check_pagination(marker)
        print(stage, '通过', flush=True)


def main():
    if not __debug__:
        raise RuntimeError('请启用断言')
    OUT.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=ART, prefix='news-template-') as tmp:
        runtime = copy_runtime(Path(tmp))
        www = runtime / 'wwwroot'
        template = www / 'Template/longxin-news.html'
        baseline = snapshot(www)
        assert len(baseline) == 12
        with server(runtime, BUILD, 'before', OUT):
            capture('baseline', len(baseline), OUT)
        for name in ('SSCMS.Core.dll', 'SSCMS.Web.dll'):
            shutil.copy2(BUILD / name, runtime / name)
        with closing(sqlite3.connect(runtime / 'database.sqlite')) as db:
            def revisions():
                return db.execute('select count(*) from siteserver_TemplateLog').fetchone()[0]

            before = revisions()
            legacy = '<stl:longxin' in template.read_text(encoding='utf8')
            for _ in range(2):
                subprocess.run(['dotnet', CLI, 'longxin', 'import', '--auto-upgrade'],
                               cwd=runtime, check=True, timeout=180)
                assert revisions() == before + int(legacy)
                text = template.read_text(encoding='utf8')
                assert '<stl:contents' in text and '<stl:longxin' not in text
                assert snapshot(www) == baseline
            with server(runtime, BUILD, 'after', OUT) as api:
                capture('restored', len(baseline), OUT)
                exercise(api, db, www, baseline)
            assert db.execute('pragma integrity_check').fetchone() == ('ok',)


if __name__ == '__main__':
    main()
