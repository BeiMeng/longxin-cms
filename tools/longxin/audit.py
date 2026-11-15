"""逐页检查本地发布站点；截图、结果及测试回执保存在 artifacts。"""
import argparse
import asyncio
import json
import uuid
from pathlib import Path
from playwright.async_api import async_playwright


async def audit(base, bundle, output):
    manifest = json.loads((bundle/'manifest.json').read_text(encoding='utf-8'))
    output.mkdir(parents=True, exist_ok=True)
    results, receipts = [], []
    async with async_playwright() as p:
        browser = await p.chromium.launch(headless=True)
        semaphore = asyncio.Semaphore(3)

        async def check(file, width):
            async with semaphore:
                page = await browser.new_page(viewport={'width': width, 'height': 900})
                errors, missing = [], []
                page.on('pageerror', lambda error: errors.append(str(error)))
                page.on('response', lambda response: missing.append(response.url) if response.status >= 400 and response.url.startswith(base) else None)
                response = await page.goto(base + '/' + file, wait_until='load')
                for y in range(0, min(45000, await page.locator('body').evaluate('(el)=>el.scrollHeight')), 700):
                    await page.evaluate('(y)=>window.scrollTo(0,y)', y)
                    await page.wait_for_timeout(45)
                await page.wait_for_timeout(200)
                await page.evaluate("document.documentElement.style.scrollBehavior='auto';window.scrollTo({top:0,behavior:'instant'})")
                await page.wait_for_timeout(350)
                state = await page.evaluate('''() => ({
                  lang:document.documentElement.lang,
                  h1:document.querySelector('h1')?.textContent.trim(),
                  overflow:document.documentElement.scrollWidth-innerWidth,
                  chat:document.querySelectorAll('.sg-chat').length,
                  language:document.querySelectorAll('.trp-language-switcher').length,
                  tokens:/@@(?:LX|LIST|BUSINESS|BODY|NEWPRODUCTS):/.test(document.body.innerHTML),
                  broken:[...document.images].filter(x=>x.getClientRects().length && x.complete && !x.naturalWidth).map(x=>x.src)
                })''')
                if file in ['index.html', 'products-lx-f16.html', 'blog.html', 'contact.html']:
                    await page.screenshot(path=str(output/(file[:-5]+'-'+str(width)+'.png')), full_page=True)
                result = {'file': file, 'width': width, 'status': response.status, **state, 'errors': errors, 'missing': sorted(set(missing))}
                results.append(result)
                print(json.dumps({'file': file, 'width': width, 'errors': len(errors), 'overflow': state['overflow'], 'missing': len(missing)}), flush=True)
                await page.close()

        await asyncio.gather(*(check(page['file'], width) for page in manifest['pages'] for width in [375,768,1440]))
        # 每一种表单都实际提交，核对必填校验、回执和匿名读取隔离。
        context = await browser.new_context()
        request = context.request
        for form in manifest['forms']:
            endpoint = base + '/api/v1/forms?siteId=1&formName=' + form['key']
            invalid = await request.post(endpoint, data={'RequestId':str(uuid.uuid4())})
            data = {'RequestId':str(uuid.uuid4()), 'SourcePage':'/migration-audit', 'Product':'MIGRATION-AUDIT'}
            for field in form['fields']:
                data[field['name']] = ('migration-audit@example.invalid' if field['type']=='email' else
                                       (field['options'][0] if field['options'] else 'Migration audit'))
            sent = await request.post(endpoint, data=data)
            body = await sent.json()
            repeated = await request.post(endpoint, data=data)
            read = await request.get(endpoint)
            receipts.append({'form':form['key'], 'invalidStatus':invalid.status,
                             'status':sent.status, 'id':body.get('id'), 'repeatId':(await repeated.json()).get('id'), 'readStatus':read.status})
        await browser.close()
    report = {'pages':results,'forms':receipts}
    (output/'report.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
    failed=[r for r in results if r['status']!=200 or r['lang']!='en-US' or not r['h1'] or r['errors'] or r['missing'] or r['tokens'] or r['chat'] or r['language'] or r['overflow']>1 or r['broken']]
    invalid_forms=[r for r in receipts if r['status']!=200 or r['invalidStatus']!=400 or r['readStatus']!=403 or not r['id'] or r['id']!=r['repeatId']]
    print(json.dumps({'checks':len(results),'pageFailures':len(failed),'forms':receipts},ensure_ascii=False),flush=True)
    if failed or invalid_forms:
        raise SystemExit(1)


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('--url',default='http://127.0.0.1:5080')
    parser.add_argument('--bundle',type=Path,default=Path('artifacts/longxin'))
    parser.add_argument('--output',type=Path,default=Path('artifacts/longxin-audit'))
    args=parser.parse_args()
    asyncio.run(audit(args.url,args.bundle,args.output))
