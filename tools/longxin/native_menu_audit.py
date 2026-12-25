"""P4.3 临时实验。在官方对照版验证动态菜单、独立文件和旧地址，不改动运行站点。"""
import json
import re
import shutil
import sqlite3
import tempfile
import uuid
from contextlib import closing
from pathlib import Path

from bs4 import BeautifulSoup
from playwright.sync_api import sync_playwright

from native_capability_audit import prepare_official, TUBE
from native_editor_audit import BUILD, wait_for_generation
from native_news_check import ART, BASE, server

OUT = ART / 'native-menu-report'
MENU = '<stl:include file="@/include/longxin-business/product-menu.html"></stl:include>'
DETAIL = 'products-lx-f16.html'


def dynamic_menu(html):
    # 仅实验副本使用。原生动态包含请求一次，桌面及移动导航共用，分类链接保持静态。
    assert html.count(MENU) == 2
    html = html.replace(MENU, '<a class="lx-fallback" href="product.html">All Products</a>')
    block = """
<script>
function installProducts() {
  const source = document.getElementById('lx-source');
  const nodes = source.querySelectorAll('.alpha-mega__panel');
  if (nodes.length !== 5) return;
  for (const slot of document.querySelectorAll('header .alpha-mega__panels')) {
    slot.replaceChildren(...Array.from(nodes, node => node.cloneNode(true)));
  }
  source.remove();
  document.dispatchEvent(new Event('lx-products'));
}
</script>
<div hidden id="lx-source"><stl:dynamic onBeforeSend="var $ = window.jQuery;" onComplete="installProducts()">
""" + MENU + """
</stl:dynamic></div>
"""
    if 'Please send me a quote for' in html:
        start = html.index('(() => {', html.index('<style>#fluentform_3'))
        end = html.index('</script>', start)
        html = (html[:start] + "document.addEventListener('lx-products', () => {" +
                html[start:end] + "}, {once:true});" + html[end:])
    html = html.replace('</header>', '</header><noscript><a href="product.html">All Products</a></noscript>')
    return html.replace('</body>', block + '</body>')


def configure(db, www):
    # 不改五个业务栏目的内容。临时增加展示栏目以测量全静态联动的代价。
    files = db.execute("select Id,RelatedFileName,CreatedFileFullName from siteserver_Template "
                       "where SiteId=1 and TemplateType='FileTemplate'").fetchall()
    assert len(files) == 24
    linked = {}
    fixed, aliases, lists = [], [], []
    for template, source, page in files:
        path = www / 'Template' / source
        html = path.read_text(encoding='utf8')
        if MENU not in html:
            assert 'Video unavailable' in html
            continue
        kinds = set(re.findall(r'<stl:contents channelIndex="lx-business-(\w+)"', html))
        if not kinds:
            fixed.append(page)
            path.write_text(dynamic_menu(html), encoding='utf8')
            continue
        group = aliases if html.lstrip().startswith('<stl:contents') else lists
        group.append(page)
        db.execute("update siteserver_Template set TemplateType='ChannelTemplate', "
                   "CreatedFileFullName='index.html' where Id=?", (template,))
        row = db.execute(
            "insert into siteserver_Channel (Guid,SiteId,ChannelName,ParentId,ParentsPath,"
            "ParentsCount,ChildrenCount,IndexName,Taxis,FilePath,LinkType,ChannelTemplateId,"
            "ContentTemplateId,ExtendValues) "
            "select ?,SiteId,?,ParentId,ParentsPath,ParentsCount,0,?,?,?,'None',?,"
            "ContentTemplateId,'{}' from siteserver_Channel where SiteId=1 and "
            "IndexName='lx-business-product'",
            (str(uuid.uuid4()), page, f'page-{template}', 50 + template, page, template))
        for kind in kinds | {'product'}:
            linked.setdefault(kind, []).append(row.lastrowid)
    assert (len(fixed), len(lists), len(aliases)) == (12, 7, 4)
    db.execute('update siteserver_Channel set ChildrenCount=ChildrenCount+11 where Id=1')
    for kind, ids in linked.items():
        cid, raw = db.execute('select Id,ExtendValues from siteserver_Channel where SiteId=1 '
                              'and IndexName=?', ('lx-business-' + kind,)).fetchone()
        cfg = json.loads(raw)
        existing = cfg.get('createChannelIdsIfContentChanged') or ''
        cfg['createChannelIdsIfContentChanged'] = ','.join(filter(None, [existing, *map(str, ids)]))
        db.execute('update siteserver_Channel set ExtendValues=? where Id=?', (json.dumps(cfg), cid))
    path = www / 'Template/Content/longxin-detail.html'
    path.write_text(dynamic_menu(path.read_text(encoding='utf8')), encoding='utf8')
    db.commit()
    print('展示栏目', lists, '旧地址', aliases, '固定页', len(fixed), flush=True)
    return fixed, lists, aliases


def main():
    if not __debug__:
        raise RuntimeError('请启用断言')
    OUT.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=ART, prefix='p43-') as tmp:
        runtime, official = prepare_official(Path(tmp), OUT)
        for name in ('SSCMS.Core.dll', 'SSCMS.Web.dll', 'SSCMS.dll', 'Datory.dll'):
            shutil.copy2(official / name, runtime / name)
        www = runtime / 'wwwroot'
        with closing(sqlite3.connect(runtime / 'database.sqlite')) as db:
            # 官方对照版不提供本项目的私有表单限制，启动前清空临时库内的询盘。
            db.execute('delete from siteserver_FormData')
            pages = configure(db, www)
            with server(runtime, BUILD, 'official', OUT) as api:
                product, = db.execute("select Id from siteserver_Channel where SiteId=1 "
                                      "and IndexName='lx-business-product'").fetchone()
                editor = f'cms/editor?siteId=1&channelId={product}&contentId='
                token = api(editor + '0')['csrfToken']
                assert api('cms/create/createPage/all', dict(siteId=1), token)['value']
                wait_for_generation(api)
                print('官方整站生成完成', flush=True)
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


def editor_update(api, editor, item, title, checked, body):
    data = api(editor + str(item))
    content = data['content']
    content.update(title=title, checked=checked, body=body,
                   checkedLevel=data['site']['checkContentLevel'] if checked else -1)
    result = api('cms/editor/actions/update', dict(
        siteId=1, channelId=content['channelId'], contentId=item, content=content,
        linkTo=data['linkTo'], translates=[], isScheduled=False), data['csrfToken'])
    assert result['value']
    wait_for_generation(api)


def verify(api, db, www, pages, editor, product):
    fixed, lists, aliases = pages
    table, = db.execute('select TableName from siteserver_Site where Id=1').fetchone()
    assert table.isidentifier()
    source = re.search(r"Source = '([^']+)'", (
        www / 'Template' / ('longxin-' + DETAIL)).read_text(encoding='utf8'))[1]
    item, = db.execute(f'select Id from "{table}" where ChannelId=? and Source=?',
                       (product, source)).fetchone()
    other = next(p for p in www.glob('longxin-*.html') if p.name != f'longxin-{item}.html'
                 and 'lx-source' in p.read_text(encoding='utf8'))
    stable = {p: p.read_bytes() for p in [other, *(www / f for f in fixed)]}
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
        for name in fixed + lists + aliases + [other.name]:
            visit(page, name, rows)
        assert requests == ['POST'] * (len(fixed) + 1), len(requests)
        assert not errors, errors
        print('初始菜单一致，12 个固定页和历史详情各发一次动态请求', flush=True)
        page.set_viewport_size({'width': 375, 'height': 900})
        contact = f'contact.html?product={item}#fluentform_3'
        original = api(editor + str(item))['content']['body']
        assert original
        for step in ('edit', 'empty', 'offline', 'again'):
            title = marker + step
            checked = step != 'offline'
            body = '' if step == 'empty' else original
            editor_update(api, editor, item, title, checked, body)
            assert all(path.read_bytes() == data for path, data in stable.items())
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
            response = page.goto(BASE + '/' + DETAIL, wait_until='networkidle')
            if checked and body:
                assert response.status == 200 and title in page.locator('main h1').inner_text()
            else:
                assert marker not in page.content()
                print(step, '旧网址响应', response.status, '正文长度',
                      len(page.locator('body').inner_text()), flush=True)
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
