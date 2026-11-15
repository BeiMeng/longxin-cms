"""在浏览器中逐条核对主列表与博客分页，不提交表单或修改业务数据。"""
import json
from pathlib import Path
import re
from bs4 import BeautifulSoup
from playwright.sync_api import sync_playwright

CMS=Path(__file__).resolve().parents[2]
SOURCE=CMS.parent/'sg-longxin-html-en-only'


def normalize(value):
    return re.sub(r'\s+','',value or '').lower()


if __name__=='__main__':
    checks=[]
    with sync_playwright() as p:
        browser=p.chromium.launch()
        for width in [375,1440]:
            for file,selector in [('news.html','.news-card'),('customer-cases.html','.product-customer-case-card'),
                                  ('blog.html','.fr-article-card-alpha'),('download-center.html','.download-tab-card')]:
                source=BeautifulSoup((SOURCE/file).read_text(encoding='utf8'),'html.parser')
                expected=[normalize(node.get_text()) for node in source.select('main '+selector)]
                page=browser.new_page(viewport={'width':width,'height':900})
                errors=[]
                page.on('pageerror',lambda error:errors.append(str(error)))
                response=page.goto('http://127.0.0.1:5080/'+file,wait_until='networkidle')
                actual=page.locator('main '+selector).evaluate_all('''els=>els.map(node=>{
                    const copy=node.cloneNode(true);
                    copy.querySelectorAll('noscript').forEach(x=>x.remove());
                    return copy.textContent;
                })''')
                if file=='news.html':
                    assert list(map(normalize,actual[:len(expected)]))==expected,(file,width,actual)
                    assert len(actual)==len(expected)+1
                    assert 'metalex2026' in normalize(actual[-1])
                else:
                    assert list(map(normalize,actual))==expected,(file,width,actual)
                assert response.status==200 and not errors
                assert page.evaluate('document.documentElement.scrollWidth-innerWidth')<=1
                if file=='blog.html':
                    assert '1 / 8' in page.locator('.lx-pagination').inner_text()
                    page.locator('.lx-pagination').get_by_text('Next',exact=True).click()
                    text=(SOURCE/'sg-assets/sg-scripts/sg-blog-index.js').read_text(encoding='utf8')
                    catalog=json.loads(text[text.index('{'):text.rfind('}')+1])['en-US']
                    assert len(catalog)==90
                    titles=page.locator('main .fr-article-card-alpha__title').all_text_contents()
                    assert list(map(normalize,titles))==[normalize(x['title']) for x in catalog[12:24]]
                if file in ['news.html','customer-cases.html']:
                    page.screenshot(path=str(CMS/f'artifacts/longxin-business-admin/scope-{file[:-5]}-{width}.png'),full_page=True)
                checks.append({'file':file,'width':width,'cards':len(actual),'matchesOriginalOrder':True,'errors':errors})
                page.close()
        browser.close()
    (CMS/'artifacts/longxin-business-admin/scope-browser-report.json').write_text(
        json.dumps(checks,ensure_ascii=False,indent=2),encoding='utf8')
    print('四类主列表手机与桌面逐条顺序检查、博客90条索引与分页检查均通过。')
