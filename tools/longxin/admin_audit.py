"""通过本地已授权账号检查实际后台栏目、列表及编辑表单。"""
import json
import re
import subprocess
from pathlib import Path
from playwright.sync_api import sync_playwright

CMS = Path(__file__).resolve().parents[2]
RUNTIME = CMS/'artifacts/longxin-runtime'
OUTPUT = CMS/'artifacts/longxin-business-admin'


if __name__ == '__main__':
    subprocess.run(['dotnet','run','--project',str(CMS/'tools/longxin/admin-check/AdminCheck.csproj'),
                    '-c','Release','--',str(RUNTIME)],cwd=CMS,check=True,capture_output=True)
    session = RUNTIME/'.admin-check-session.json'
    token = json.loads(session.read_text())['token']
    OUTPUT.mkdir(parents=True,exist_ok=True)
    try:
        with sync_playwright() as p:
            browser = p.chromium.launch()
            context = browser.new_context(viewport={'width':1440,'height':1000})
            context.add_init_script('sessionStorage.setItem("ss_admin_access_token",'+json.dumps(token)+')')
            page = context.new_page()
            errors=[]
            page.on('pageerror',lambda error:errors.append(str(error)))
            page.goto('http://127.0.0.1:5080/ss-admin/cms/contents?siteId=1')
            page.wait_for_function('window.$vue && $vue.root && $vue.root[0].children.length === 5')
            categories=page.evaluate('$vue.root[0].children.map(x=>x.label)')
            assert categories == ['产品','新闻','博客','客户案例','下载资料']
            assert '首页管理' not in categories and '公共设置' not in categories
            page.get_by_text(re.compile(r'^产品(?:\s*\(\d+\))?$')).first.click()
            page.wait_for_function('$vue.total===44 && $vue.pageContents[0].title.indexOf("LX-")===0')
            page.screenshot(path=str(OUTPUT/'products.png'))
            product=page.evaluate('$vue.pageContents[0]')
            page.get_by_text(re.compile(r'^博客(?:\s*\(\d+\))?$')).first.click()
            page.wait_for_function('$vue.total===90')
            page.screenshot(path=str(OUTPUT/'blogs.png'))
            for label, expected, filename in [('新闻',12,'news'),('客户案例',12,'cases'),('下载资料',5,'downloads')]:
                page.get_by_text(re.compile('^'+label+r'(?:\s*\(\d+\))?$')).first.click()
                page.wait_for_function('(expected)=>$vue.total===expected',arg=expected)
                page.screenshot(path=str(OUTPUT/(filename+'-admin.png')))
            page.goto('http://127.0.0.1:5080/ss-admin/cms/editor?siteId=1&channelId='+str(product['channelId'])+'&contentId='+str(product['id']))
            page.wait_for_function('window.$vue && $vue.pageLoad')
            page.wait_for_timeout(500)
            labels=page.locator('.el-form-item__label').all_text_contents()
            assert '产品型号' in labels and '产品图片' in labels and '产品详情' in labels
            assert 'Text' not in labels and '显示文案' not in labels and '详情正文' not in labels
            page.screenshot(path=str(OUTPUT/'product-editor.png'),full_page=True)
            assert not errors,errors
            (OUTPUT/'report.json').write_text(json.dumps({'categories':categories,'products':44,
                'news':12,'cases':12,'downloads':5,'blogs':90,'editorLabels':labels,'errors':errors},ensure_ascii=False,indent=2),encoding='utf-8')
            browser.close()
        print('后台验收通过：产品44、新闻12、博客90、客户案例12、下载资料5及产品编辑表单。')
    finally:
        session.unlink(missing_ok=True)
