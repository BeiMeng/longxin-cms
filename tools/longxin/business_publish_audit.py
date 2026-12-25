"""在独立的模板恢复环境中，经原生后台 API 验证新增、编辑和下线发布。"""
import http.cookiejar
import json
import subprocess
import time
from pathlib import Path
from urllib.request import Request, build_opener, HTTPCookieProcessor

CMS = Path(__file__).resolve().parents[2]
RUNTIME = CMS/'artifacts/longxin-business-restore'
BASE = 'http://127.0.0.1:5082'


def wait_for(check):
    for _ in range(100):
        if check():
            return
        time.sleep(.3)
    raise AssertionError('后台保存后未按预期完成静态发布')


if __name__ == '__main__':
    subprocess.run(['dotnet','run','--project',str(CMS/'tools/longxin/admin-check/AdminCheck.csproj'),
                    '-c','Release','--',str(RUNTIME)],cwd=CMS,check=True,capture_output=True)
    session = RUNTIME/'.admin-check-session.json'
    token = json.loads(session.read_text())['token']
    opener = build_opener(HTTPCookieProcessor(http.cookiejar.CookieJar()))

    def api(route, data=None, csrf=None):
        headers={'Authorization':'Bearer '+token,'Content-Type':'application/json'}
        if csrf:
            headers['X-CSRF-TOKEN']=csrf
        req=Request(BASE+'/api/admin/'+route,headers=headers,
                    data=json.dumps(data).encode() if data is not None else None)
        with opener.open(req,timeout=30) as response:
            return json.load(response)

    def editor(channel, content=0):
        return api(f'cms/editor?siteId=1&channelId={channel}&contentId={content}')

    def save(channel, result, action='insert'):
        content=result['content']
        if content.get('checked'):
            content['checkedLevel']=result['site']['checkContentLevel']
        return api('cms/editor/actions/'+action, {'siteId':1,'channelId':channel,
            'contentId':content.get('id',0),'content':content,'linkTo':result['linkTo'],
            'translates':[],'isScheduled':False},result['csrfToken'])

    def text(file):
        return (RUNTIME/'wwwroot'/file).read_text(encoding='utf8')

    try:
        tree=api('cms/contents/contents/actions/tree',{'siteId':1,'reload':False})
        # 恢复库的栏目 ID 由原生导入重新分配，按索引取实际 ID。
        import sqlite3
        db=sqlite3.connect(RUNTIME/'database.sqlite')
        channels={index.removeprefix('lx-business-'):id for id,index in db.execute(
            "select Id,IndexName from siteserver_Channel where IndexName like 'lx-business-%'")}
        table=db.execute('select TableName from siteserver_Site').fetchone()[0]
        image=db.execute(f'select ImageUrl from "{table}" where ImageUrl <> ? limit 1',('',)).fetchone()[0]
        file_url=db.execute(f'select FileUrl from "{table}" where ChannelId=? limit 1',(channels['download'],)).fetchone()[0]
        reports=[]
        for kind,file in [('product','product.html'),('news','news.html'),
                          ('blog','blog.html'),('case','customer-cases.html'),('download','download-center.html')]:
            channel=channels[kind];result=editor(channel)
            marker='BUSINESS AUDIT '+kind.upper()
            result['content'].update(title=marker,body='<p>'+marker+' BODY</p>',imageUrl=image,
                summary=marker+' SUMMARY',checkedLevel=result['site']['checkContentLevel'],
                longxinCategory='tube' if kind=='product' else 'catalog',fileUrl=file_url)
            assert save(channel,result)['value']
            id=db.execute(f'select Id from "{table}" where Title=?',(marker,)).fetchone()[0]
            wait_for(lambda:marker in text(file))
            if kind!='download':
                wait_for(lambda:(RUNTIME/f'wwwroot/longxin-{id}.html').exists())
                assert marker+' BODY' in text(f'longxin-{id}.html')
                assert f'longxin-{id}.html' in text(file)
            else:
                assert file_url in text(file)
            result=editor(channel,id)
            result['content']['title']=marker+' UPDATED'
            assert save(channel,result,'update')['value']
            wait_for(lambda:marker+' UPDATED' in text(file))
            result=editor(channel,id)
            result['content'].update(checked=False,checkedLevel=-1)
            assert save(channel,result,'update')['value']
            wait_for(lambda:marker+' UPDATED' not in text(file))
            if kind!='download':
                wait_for(lambda:not (RUNTIME/f'wwwroot/longxin-{id}.html').exists())
            reports.append({'kind':kind,'insert':True,'update':True,'unpublish':True})
        product_id=db.execute(f'select Id from "{table}" where Source=?',('business-product-56a006b2a588ee04',)).fetchone()[0]
        def generate_files():
            names = ['tube-metal-laser-cutting-machine.html', 'sheet-metal-laser-cutting-machine.html',
                     'products-lx-f16.html']
            ids = [db.execute("select Id from siteserver_Template where SiteId=1 "
                              "and TemplateType='FileTemplate' and RelatedFileName=?",
                              ('longxin-' + name,)).fetchone()[0] for name in names]
            csrf = editor(channels['product'])['csrfToken']
            assert api('cms/create/createFile', dict(siteId=1, templateIds=ids), csrf)['value']
            wait_for(lambda: not any(t['isPending'] for t in
                                     api('cms/create/createStatus?siteId=1')['value']['tasks']))

        original=editor(channels['product'],product_id)
        changed=json.loads(json.dumps(original))
        changed['content'].update(title='LX-AUDIT-F16',imageUrl=image,
            body=original['content']['body']+'<p>ORIGINAL DETAIL AUDIT</p>')
        try:
            assert save(channels['product'],changed,'update')['value']
            generate_files()
            wait_for(lambda:'LX-AUDIT-F16' in text('tube-metal-laser-cutting-machine.html'))
            wait_for(lambda:'ORIGINAL DETAIL AUDIT' in text('products-lx-f16.html'))
            from bs4 import BeautifulSoup
            soup=BeautifulSoup(text('tube-metal-laser-cutting-machine.html'),'html.parser')
            card=next(x for x in soup.select('.lx-card') if 'LX-AUDIT-F16' in x.get_text())
            assert card.img['src'].lstrip('/')==image.removeprefix('@/').lstrip('/')
            assert not card.img.get('srcset')
            changed=editor(channels['product'],product_id)
            changed['content']['longxinCategory']='sheet'
            assert save(channels['product'],changed,'update')['value']
            generate_files()
            def listed(file):
                return any('LX-AUDIT-F16' in x.get_text() for x in
                           BeautifulSoup(text(file),'html.parser').select('.lx-card'))
            wait_for(lambda:not listed('tube-metal-laser-cutting-machine.html'))
            wait_for(lambda:listed('sheet-metal-laser-cutting-machine.html'))
            reports.append({'existingProduct':True,'sharedTitleAndImage':True,'originalDetailBody':True,'categoryMove':True})
        finally:
            original['csrfToken']=editor(channels['product'],product_id)['csrfToken']
            assert save(channels['product'],original,'update')['value']
            generate_files()
        db.close()
        out=CMS/'artifacts/longxin-business-admin/publish-report.json'
        out.write_text(json.dumps(reports,ensure_ascii=False,indent=2),encoding='utf8')
        print('五类业务内容的新增、修改、下线及自动静态发布验证通过。')
    finally:
        session.unlink(missing_ok=True)
