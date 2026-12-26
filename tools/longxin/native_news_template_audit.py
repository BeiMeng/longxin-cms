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

from native_editor_audit import BUILD, MIGRATOR, wait_for_generation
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


def check_blog_and_quote():
    with sync_playwright() as pw:
        browser = pw.chromium.launch()
        page = browser.new_page()
        page.route('**/*', lambda route: route.continue_()
                   if route.request.url.startswith(BASE + '/') else route.abort())
        page.goto(BASE + '/blog.html', wait_until='networkidle')
        items = json.loads(page.locator('#longxin-data').text_content())['blogs']
        assert len(items) == 90 and all(item['image'] for item in items)
        headings = page.locator('main .fr-article-card-alpha__title')
        normalize = lambda title: ' '.join(title.split())
        titles = lambda: list(map(normalize, headings.all_text_contents()))
        expected = [normalize(x['title']) for x in items]
        assert titles() == expected[:12]
        page.locator('.lx-pagination button').last.click()
        assert titles() == expected[12:24]
        search = page.locator('.brxe-filter-search input').first
        search.fill('Dross')
        assert titles() == [t for t in expected if 'dross' in t.lower()][:12]
        search.fill('')
        radio = page.locator('.blog-tag-filter input[value="applications"]').first
        radio.evaluate('(el) => el.click()')
        assert titles() == [normalize(x['title']) for x in items if 'applications' in x['tags']][:12]
        model = page.locator('header [data-model-id]').first
        product = model.get_attribute('data-model-id')
        label = model.locator('.alpha-mega__name').text_content().strip()
        page.goto(BASE + f'/contact.html?product={product}#fluentform_3', wait_until='networkidle')
        field = page.locator('main #fluentform_3 textarea[name="message"]')
        assert field.input_value() == f'Please send me a quote for {label}.'
        browser.close()


def other_lists(www):
    def document(name):
        return BeautifulSoup((www / name).read_text(encoding='utf8'), 'html.parser')

    result = {}
    for name, selector in [('customer-cases.html', '.product-customer-case-card'),
                           ('download-center.html', '.download-tab-card')]:
        result[name] = [(' '.join(c.get_text(' ', strip=True).split()),
                         (c.select_one('a') or c).get('href'), c.img['src'],
                         [img['src'] for img in c.select('.country-flag-div > img')])
                        for c in document(name).select('main ' + selector)]
    blog = document('blog.html')
    data = json.loads(blog.select_one('#longxin-data').string)
    if 'blogs' in data:
        result['blog'] = [(' '.join(x['title'].split()), x['href'], x['image'], x['tags'])
                          for x in data['blogs']]
    else:
        result['blog'] = [(' '.join(c.h2.get_text().split()), c.get('href', ''), c.img['src'],
                           [x.strip() for x in c.select_one('.lx-blog-tags').text.split(',') if x.strip()])
                          for c in blog.select('main .fr-article-card-alpha')]
    return result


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
        assert detail.exists() == checked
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


def catalog_snapshot(www, templates):
    result = {}
    for template in templates:
        name = template.name[len('longxin-'):]
        page = BeautifulSoup((www / name).read_text(encoding='utf8'), 'html.parser')
        menu = [(a['data-model-id'], a['href'], a.get_text(strip=True))
                for a in page.select('header [data-model-id]')]
        if page.select_one('#lx-source'):
            assert not menu and len(page.select('header .lx-fallback')) == 2
            # 动态页由 native_menu_audit.py 在浏览器中逐项核对型号。
            menu = None
        else:
            assert menu or name == 'reference-6860776e5611.html', name
        products = [(n.get('id'), ' '.join(n.get_text(' ', strip=True).split()),
                     n.img['src'] if n.img else '', [a.get('href') for a in n.select('a')])
                    for n in page.select('main .lx-card')]
        result[name] = menu, products
    return result


def main():
    if not __debug__:
        raise RuntimeError('请启用断言')
    OUT.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=ART, prefix='news-template-') as tmp:
        runtime = copy_runtime(Path(tmp))
        www = runtime / 'wwwroot'
        templates = [www / 'Template' / f'longxin-{page}.html'
                     for page in ('news', 'blog', 'download-center', 'customer-cases')]
        all_templates = list((www / 'Template').glob('longxin-*.html'))
        retired = [p for p in all_templates if p.read_text(encoding='utf8').lstrip().startswith('<stl:contents')]
        all_templates = [p for p in all_templates if p not in retired]
        catalog = catalog_snapshot(www, all_templates)
        files = all_templates + [www / 'Template/Content/longxin-detail.html']
        original = {t: t.read_bytes() for t in files}
        baseline = snapshot(www)
        others = other_lists(www)
        assert len(baseline) == 12
        with server(runtime, BUILD, 'before', OUT):
            capture('baseline', len(baseline), OUT)
        for name in ('SSCMS.Core.dll', 'SSCMS.Web.dll'):
            shutil.copy2(BUILD / name, runtime / name)
        with closing(sqlite3.connect(runtime / 'database.sqlite')) as db:
            def revisions():
                return db.execute('select count(*) from siteserver_TemplateLog').fetchone()[0]

            before = revisions()
            for attempt in range(2):
                subprocess.run(['dotnet', MIGRATOR, '--auto-upgrade'],
                               cwd=runtime, check=True, timeout=180)
                current = {t: t.read_bytes() for t in files}
                if not attempt:
                    first = current
                    changed = sum(current[t] != original[t] for t in files)
                assert current == first and revisions() == before + changed + len(retired)
                assert all(not p.exists() for p in retired)
                for template in files:
                    text = template.read_text(encoding='utf8')
                    if template.name != 'longxin-reference-6860776e5611.html':
                        assert 'product-menu.html' in text
                    assert '<stl:longxin' not in text
                    if template in templates:
                        assert '<stl:contents' in text
                    assert '@@BUSINESS:' not in text and '__FILTER__' not in text
                assert snapshot(www) == baseline
                assert other_lists(www) == others
                updated = catalog_snapshot(www, all_templates)
                assert sum(menu is None for menu, _ in updated.values()) == 12
                for name, (menu, cards) in updated.items():
                    assert cards == catalog[name][1]
                    if menu is not None:
                        assert menu == catalog[name][0]
            with server(runtime, BUILD, 'after', OUT) as api:
                capture('restored', len(baseline), OUT)
                check_blog_and_quote()
                exercise(api, db, www, baseline)
            assert db.execute('pragma integrity_check').fetchone() == ('ok',)


if __name__ == '__main__':
    main()
