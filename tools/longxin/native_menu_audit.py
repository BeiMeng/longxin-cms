"""在临时副本验证版本 13 发布插件、菜单与旧网址清理。可另选官方程序集对照。"""
import argparse
import shutil
import sqlite3
import tempfile
import uuid
from contextlib import closing
from pathlib import Path

from bs4 import BeautifulSoup
from playwright.sync_api import sync_playwright

from native_capability_audit import prepare_official, TUBE
from native_editor_audit import BUILD, migrate, OUT as EDITOR_OUT, wait_for_generation
from native_news_check import ART, BASE, copy_runtime, server

OUT = ART / 'native-menu-report'
DETAIL = 'products-lx-f16.html'


RETIRED = [DETAIL, 'news-lonx-global-tour-metalex-2026.html',
           'reduce-dross-inside-laser-cut-tubes.html',
           'customer-case-oval-tube-laser-cutting-furniture-lx-k12max.html']


def check_pages(db, www):
    files = db.execute("select CreatedFileFullName from siteserver_Template "
                       "where SiteId=1 and TemplateType='FileTemplate'").fetchall()
    fixed, lists = [], []
    for name, in files:
        name = name.lstrip('@/')
        if 'reference-' in name:
            continue
        html = (www / 'Template' / ('longxin-' + name)).read_text(encoding='utf8')
        (fixed if 'id="lx-source"' in html else lists).append(name)
    assert len(files) == 20 and len(fixed) == 12 and len(lists) == 7
    assert db.execute("select count(*) from siteserver_Channel where SiteId=1").fetchone() == (6,)
    for name in RETIRED:
        assert not (www / 'include/longxin-business/pages' / name).exists()
        assert not (www / 'include/longxin/pages' / name).exists()
        assert not (www / name).exists() and not (www / 'Template' / ('longxin-' + name)).exists()
    assert not any(b'<!--longxin-metalex-alias-->' in p.read_bytes()
                   for p in www.glob('longxin-*.html'))
    return fixed, lists


def main():
    if not __debug__:
        raise RuntimeError('请启用断言')
    parser = argparse.ArgumentParser()
    parser.add_argument('--official', action='store_true', help='在官方对照程序集验证原生发布')
    official = parser.parse_args().official
    OUT.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=ART, prefix='p43-') as tmp:
        if official:
            runtime, build = prepare_official(Path(tmp), OUT)
        else:
            runtime = copy_runtime(Path(tmp))
            build = BUILD
            EDITOR_OUT.mkdir(exist_ok=True)
            migrate(runtime, '--auto-upgrade')
            migrate(runtime, '--auto-upgrade')
        for name in ('SSCMS.Core.dll', 'SSCMS.Web.dll', 'SSCMS.dll', 'Datory.dll'):
            shutil.copy2(build / name, runtime / name)
        www = runtime / 'wwwroot'
        with closing(sqlite3.connect(runtime / 'database.sqlite')) as db:
            # 官方对照版不提供本项目的私有表单限制，启动前清空临时库内的询盘。
            db.execute('delete from siteserver_FormData')
            db.commit()
            pages = check_pages(db, www)
            with server(runtime, BUILD, 'official' if official else 'current', OUT) as api:
                product, = db.execute("select Id from siteserver_Channel where SiteId=1 "
                                      "and IndexName='lx-business-product'").fetchone()
                editor = f'cms/editor?siteId=1&channelId={product}&contentId='
                if official:
                    token = api(editor + '0')['csrfToken']
                    assert api('cms/create/createPage/all', dict(siteId=1), token)['value']
                    wait_for_generation(api)
                verify(api, db, www, pages, editor, product)
            assert db.execute('pragma integrity_check').fetchone() == ('ok',)


def menu(www):
    doc = BeautifulSoup((www / 'product.html').read_text(encoding='utf8'), 'html.parser')
    rows = [[a['data-model-id'], a.get_text(strip=True), a['href']] for a in
            doc.select('header [data-model-id]')]
    assert rows and rows[:len(rows)//2] == rows[len(rows)//2:]
    return rows


def visit(page, path, rows):
    response = page.goto(BASE + '/' + path, wait_until='networkidle')
    assert response.status == 200, path
    actual = page.locator('header [data-model-id]').evaluate_all(
        "links => links.map(a => [a.dataset.modelId, a.textContent.trim(), a.getAttribute('href')])")
    assert actual == rows, (path, len(actual), len(rows))
    assert page.locator('header .alpha-mega__tab').count() == 10


def editor_update(api, editor, item, title, checked, body, category=None):
    data = api(editor + str(item))
    content = data['content']
    if category:
        content['longxinCategory'] = category
    content.update(title=title, checked=checked, body=body,
                   checkedLevel=data['site']['checkContentLevel'] if checked else -1)
    result = api('cms/editor/actions/update', dict(
        siteId=1, channelId=content['channelId'], contentId=item, content=content,
        linkTo=data['linkTo'], translates=[], isScheduled=False), data['csrfToken'])
    assert result['value']
    wait_for_generation(api)


def verify(api, db, www, pages, editor, product):
    fixed, lists = pages
    table, = db.execute('select TableName from siteserver_Site where Id=1').fetchone()
    assert table.isidentifier()
    source = 'business-product-56a006b2a588ee04'
    item, = db.execute(f'select Id from "{table}" where ChannelId=? and Source=?',
                       (product, source)).fetchone()
    other = next(p for p in www.glob('longxin-*.html') if p.name != f'longxin-{item}.html'
                 and 'lx-source' in p.read_text(encoding='utf8'))

    def history():
        return {p.name: p.stat().st_mtime_ns for p in www.glob('longxin-*.html')
                if p.name != f'longxin-{item}.html'}

    stable = history()
    assert stable
    print('跟踪其余详情文件', len(stable), flush=True)
    marker = 'P43-' + uuid.uuid4().hex
    with sync_playwright() as pw:
        browser = pw.chromium.launch()
        page = browser.new_page(viewport={'width': 1440, 'height': 900})
        errors = []
        requests = []
        page.on('pageerror', lambda e: errors.append(str(e)[:100]))
        page.on('request', lambda r: requests.append(r.method)
                if '/api/stl/actions/dynamic' in r.url else None)
        page.route('**/*', lambda r: r.continue_()
                   if r.request.url.startswith(BASE + '/') else r.abort())
        rows = menu(www)
        assert len(rows) == 88
        for name in fixed + lists + [other.name]:
            visit(page, name, rows)
        assert requests == ['POST'] * (len(fixed) + 1), len(requests)
        assert not errors, errors
        print('初始菜单一致，12 个固定页和历史详情各发一次动态请求', flush=True)
        page.set_viewport_size({'width': 375, 'height': 900})
        contact = f'contact.html?product={item}#fluentform_3'
        original = api(editor + str(item))['content']['body']
        assert original
        sheet = 'sheet-metal-laser-cutting-machine.html'
        for category, present, absent in [('sheet', sheet, TUBE), ('tube', TUBE, sheet)]:
            editor_update(api, editor, item, marker, True, '', category)
            for path in (present, absent):
                doc = BeautifulSoup((www / path).read_bytes(), 'html.parser')
                assert len(doc.select(f'main #lx-model-{item}')) == int(path == present)
            assert [url for key, _, url in menu(www) if key == str(item)] == [
                f'{present}#lx-model-{item}'] * 2
        print('产品双向换分类通过', flush=True)
        for step in ('edit', 'empty', 'offline', 'again'):
            title = marker + step
            checked = step != 'offline'
            body = '' if step == 'empty' else original
            editor_update(api, editor, item, title, checked, body)
            assert history() == stable
            rows = menu(www)
            assert len(rows) == (88 if checked else 86)
            assert [t for key, t, _ in rows if key == str(item)] == ([title]*2 if checked else [])
            if checked:
                href = f'longxin-{item}.html' if body else f'{TUBE}#lx-model-{item}'
                assert all(url == href for key, _, url in rows if key == str(item))
            for name in [other.name, TUBE, contact]:
                visit(page, name, rows)
            field = page.locator('main #fluentform_3 textarea[name="message"]')
            assert field.input_value() == (f'Please send me a quote for {title}.' if checked else '')
            for name in lists:
                text = (www / name).read_text(encoding='utf8')
                assert (marker in text) == checked
            tube = BeautifulSoup((www / TUBE).read_text(encoding='utf8'), 'html.parser')
            card = tube.select_one(f'main #lx-model-{item}')
            if checked:
                assert card and title in card.get_text()
            else:
                assert card is None
            assert (www / f'longxin-{item}.html').exists() == checked
            if checked and body:
                name = f'longxin-{item}.html'
                response = page.goto(BASE + '/' + name, wait_until='networkidle')
                assert response.status == 200 and title in page.locator('main h1').inner_text()
                assert page.locator('link[rel=canonical]').get_attribute('href') == name
            for old in RETIRED:
                assert page.request.get(BASE + '/' + old).status == 404, old
            print(step, '通过', flush=True)
        assert not errors, errors
        page.route('**/api/stl/actions/dynamic*', lambda r: r.abort())
        page.goto(BASE + '/' + contact, wait_until='networkidle')
        assert page.locator('header .lx-fallback[href="product.html"]').count() == 2
        assert page.locator('header .alpha-mega__tab').count() == 10
        assert page.locator('main #fluentform_3 textarea[name="message"]').input_value() == ''
        print('模拟动态请求失败，保留静态链接，未误填产品', flush=True)
        for width in (375, 1440):
            static = browser.new_page(java_script_enabled=False, viewport={'width':width, 'height':900})
            static.route('**/*', lambda r: r.continue_()
                         if r.request.url.startswith(BASE + '/') else r.abort())
            static.goto(BASE + '/' + other.name, wait_until='domcontentloaded')
            assert static.locator('noscript a[href="product.html"]').first.is_visible()
            assert static.locator('header [data-model-id]').count() == 0
            static.goto(BASE + '/' + TUBE, wait_until='domcontentloaded')
            assert title in static.locator(f'main #lx-model-{item}').inner_text()
            static.close()
        print('无脚本分类入口及管材卡片通过', flush=True)
        browser.close()


if __name__ == '__main__':
    main()
