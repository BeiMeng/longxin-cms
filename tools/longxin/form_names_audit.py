"""核对中文表单名称、稳定提交标识及改名后的提交校验。"""
import json
import sqlite3
import subprocess
import uuid
from pathlib import Path
from playwright.sync_api import sync_playwright

CMS=Path(__file__).resolve().parents[2]
RUNTIME=CMS/'artifacts/longxin-runtime'
OUTPUT=CMS/'artifacts/longxin-business-admin'
BASE='http://127.0.0.1:5080'

if __name__=='__main__':
    definitions=json.loads((CMS/'artifacts/longxin/manifest.json').read_text(encoding='utf8'))['forms']
    before=json.loads((OUTPUT/'forms-before.json').read_text(encoding='utf8'))
    db=sqlite3.connect(RUNTIME/'database.sqlite')
    current=db.execute('select Id,Title,TotalCount,ExtendValues from siteserver_Form order by Id').fetchall()
    assert len(current)==8 and [x[0] for x in current]==[x[0] for x in before]
    assert [x[2] for x in current]==[x[2] for x in before]
    by_title={x[1]:x[0] for x in current}
    assert set(by_title)=={x['title'] for x in definitions}
    ids=[];report=[]
    try:
        with sync_playwright() as p:
            browser=p.chromium.launch()
            context=browser.new_context(viewport={'width':1440,'height':1000})
            for definition in definitions:
                endpoint=BASE+'/api/v1/forms?siteId=1&formName='+definition['key']
                invalid=context.request.post(endpoint,data={'RequestId':str(uuid.uuid4())})
                assert invalid.status==400,definition['key']
                data={'RequestId':str(uuid.uuid4()),'SourcePage':'/form-name-audit','Product':'FORM-NAME-AUDIT'}
                for field in definition['fields']:
                    data[field['name']]='form-name-audit@example.invalid' if field['type']=='email' else (
                        field['options'][0] if field['options'] else 'Form name audit')
                sent=context.request.post(endpoint,data=data)
                assert sent.status==200,definition['key']
                id=sent.json()['id'];ids.append(id)
                repeated=context.request.post(endpoint,data=data)
                assert repeated.json()['id']==id
                assert context.request.get(endpoint).status==403
                assert context.request.get(BASE+'/api/v1/forms',params={'siteId':1,'formName':definition['title']}).status==403
                actual=db.execute('select FormId from siteserver_FormData where Id=?',(id,)).fetchone()[0]
                assert actual==by_title[definition['title']]
                report.append({'key':definition['key'],'title':definition['title'],'formId':actual,
                    'submit':200,'required':400,'privateRead':403,'duplicateReceipt':True})
            subprocess.run(['dotnet','run','--project',str(CMS/'tools/longxin/admin-check/AdminCheck.csproj'),
                '-c','Release','--',str(RUNTIME)],cwd=CMS,check=True,capture_output=True)
            session=RUNTIME/'.admin-check-session.json'
            token=json.loads(session.read_text())['token']
            context.add_init_script('sessionStorage.setItem("ss_admin_access_token",'+json.dumps(token)+')')
            page=context.new_page()
            page.goto(BASE+'/ss-admin/cms/formList?siteId=1')
            for definition in definitions:
                page.get_by_text(definition['title'],exact=True).first.wait_for()
            page.screenshot(path=str(OUTPUT/'forms.png'),full_page=True)
            browser.close()
        (OUTPUT/'forms-report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf8')
        print('八类中文表单名称、原 ID、原提交标识、入库归属、必填校验和隐私隔离检查通过。')
    finally:
        # 只清理当前验收创建的、带专用来源标记的回执。
        for id in ids:
            row=db.execute('select FormId,ExtendValues from siteserver_FormData where Id=?',(id,)).fetchone()
            if row and '/form-name-audit' in row[1]:
                db.execute('delete from siteserver_FormData where Id=?',(id,))
                db.execute('update siteserver_Form set TotalCount=(select count(*) from siteserver_FormData where FormId=?) where Id=?',(row[0],row[0]))
        db.commit();db.close()
        (RUNTIME/'.admin-check-session.json').unlink(missing_ok=True)
