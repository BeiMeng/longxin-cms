"""仅在独立副本验证原生上传、添加、编辑和发布；禁止对业务站点执行。"""
import argparse
import json
import shutil
import tempfile
import re
from pathlib import Path
import sqlite3
import subprocess
import time

from playwright.sync_api import sync_playwright

from native_editor_audit import BUILD, MIGRATOR, wait_for_generation


CMS = Path(__file__).resolve().parents[2]
RUNTIME = CMS / 'artifacts/longxin-native-review/runtime'
OUTPUT = CMS / 'artifacts/longxin-native-review'
BASE = 'http://127.0.0.1:5084'


def wait_for(check):
    for _ in range(100):
        try:
            if check():
                return
        except (FileNotFoundError, PermissionError):
            # Windows 发布任务短暂独占文件时，等本次写入完成再读。
            pass
        time.sleep(.2)
    raise AssertionError('原生后台发布后未生成预期内容')


def audit(runtime=RUNTIME, base=BASE, output=OUTPUT):
    root = runtime.resolve().parent
    if (runtime.resolve() != RUNTIME.resolve() or base != BASE) and not (
            root.parent == (CMS / 'artifacts').resolve() and root.name.startswith('content-')
            and runtime.resolve() == root / 'runtime' and base == 'http://127.0.0.1:5090'):
        raise ValueError('仅允许在独立验收目录执行')
    if runtime.resolve() == (CMS / 'artifacts/longxin-runtime').resolve():
        raise ValueError('禁止写入原站')
    db = None
    command = (['dotnet', BUILD / 'AdminCheck.dll', runtime] if base != BASE else [
        'dotnet', 'run', '--project', str(CMS / 'tools/longxin/admin-check/AdminCheck.csproj'),
        '-c', 'Release', '--', str(runtime)])
    subprocess.run(command, cwd=CMS, check=True, capture_output=True)
    session = runtime / '.admin-check-session.json'
    try:
        token = json.loads(session.read_text(encoding='utf8'))['token']
        db = sqlite3.connect(runtime / 'database.sqlite')
        table = db.execute('select TableName from siteserver_Site').fetchone()[0]
        channels = {index.removeprefix('lx-business-'): id for id, index in db.execute(
            "select Id,IndexName from siteserver_Channel where IndexName like 'lx-business-%'")}
        results = []
        with sync_playwright() as p:
            browser = p.chromium.launch()
            context = browser.new_context(viewport={'width': 1440, 'height': 1000})
            context.add_init_script('sessionStorage.setItem("ss_admin_access_token",' +
                                    json.dumps(token) + ')')
            context.route('**/*', lambda r: r.continue_()
                          if r.request.url.startswith(base + '/') else r.abort())
            request = context.request
            headers = {'Authorization': 'Bearer ' + token}

            def api(route, data=None, csrf=None):
                options = {'headers': {**headers, **({'X-CSRF-TOKEN': csrf} if csrf else {})}}
                response = request.get(base + '/api/admin/' + route, **options) if data is None else \
                    request.post(base + '/api/admin/' + route, data=data, **options)
                assert response.ok, (route, response.status, response.text()[:250])
                return response.json()

            if base != BASE:
                page = context.new_page()
                page.goto(base + '/ss-admin/cms/contents?siteId=1')
                page.wait_for_function('window.$vue && $vue.root && $vue.root[0].children.length === 12')
                for label, kind, count in [('产品', 'product', 44), ('新闻', 'news', 12),
                                           ('博客', 'blog', 90), ('客户案例', 'case', 12),
                                           ('下载资料', 'download', 5)]:
                    page.locator('.el-tree').get_by_text(re.compile('^' + label + r'\s*\(\d+\)$')).first.click()
                    page.wait_for_function('([id,n]) => $vue.channelId===id && $vue.total===n',
                                           arg=[channels[kind], count])
                page.close()
                print('后台五类栏目及数量通过', flush=True)

            # 清理此前中断验收留下的已发布测试记录；目标始终是独立副本。
            for old_id, old_channel in db.execute('select Id,ChannelId from "' + table +
                                                   '" where Title like ?', ('NATIVE AUDIT %',)).fetchall():
                old = api(f'cms/editor?siteId=1&channelId={old_channel}&contentId={old_id}')
                old['content'].update(checked=False, checkedLevel=-1)
                api('cms/editor/actions/update', {'siteId': 1, 'channelId': old_channel,
                    'contentId': old_id, 'content': old['content'], 'linkTo': old['linkTo'],
                    'translates': [], 'isScheduled': False}, old['csrfToken'])

            fixtures = [file for file in (runtime / 'wwwroot/sg-assets').rglob('*.jpg')
                        if file.stat().st_size > 50000][:2]
            uploaded = []
            for fixture in fixtures:
                response = request.post(base + '/api/admin/common/editor/actions/uploadImage?siteId=1',
                    headers=headers, multipart={'file': {
                        'name': fixture.name, 'mimeType': 'image/jpeg', 'buffer': fixture.read_bytes(),
                    }})
                assert response.ok, response.text()[:250]
                data = response.json()
                assert data['state'] == 'SUCCESS', data
                uploaded.append(data['url'])
            assert len(uploaded) == 2

            def edit_in_browser(channel, title, image, id=0):
                page = context.new_page()
                page.goto(f'{base}/ss-admin/cms/editor?siteId=1&channelId={channel}&contentId={id}')
                page.wait_for_function('window.UE && Object.values(UE.instants).some(x=>x.isReady)')
                page.locator('input.el-input__inner').first.fill(title)
                page.evaluate('''({title,image}) => {
                    $vue.form.checkedLevel=$vue.site.checkContentLevel;
                    $vue.form.imageUrl=image;
                    const editor=Object.values(UE.instants).find(x=>x.isReady);
                    editor.setContent('<p>'+title+' 正文</p>');
                    editor.execCommand('insertimage',{src:image,alt:title});
                }''', {'title': title, 'image': image})
                page.wait_for_timeout(200)
                page.get_by_role('button', name=re.compile(r'^发\s*布$')).click()
                wait_for(lambda: db.execute('select count(*) from "' + table + '" where Title=?',
                                            (title,)).fetchone()[0] == 1)
                wait_for_generation(api)
                page.close()
                return db.execute('select Id from "' + table + '" where Title=?', (title,)).fetchone()[0]

            def check_detail(id, marker, image):
                file = runtime / f'wwwroot/longxin-{id}.html'
                wait_for(lambda: file.exists() and marker in file.read_text(encoding='utf8'))
                page = context.new_page()
                errors = []
                page.on('pageerror', lambda error: errors.append(str(error)))
                response = page.goto(base + f'/longxin-{id}.html', wait_until='networkidle')
                assert response.status == 200
                assert marker in page.locator('main h1').inner_text()
                assert '正文' in page.locator('main .post-content').inner_text()
                assert not page.locator('stl\\:content,stl\\:if').count()
                assert page.locator('main .post-content img').count() == 1
                page.wait_for_function('''() => [...document.querySelectorAll('main img')]
                    .every(x=>x.complete && x.naturalWidth>0)''')
                assert page.locator('main .post-content img').get_attribute('src') == image
                assert json.loads(page.locator('#longxin-data').inner_text())['siteId'] == 1
                assert not errors, errors
                page.screenshot(path=str(output / f'native-detail-{id}.png'), full_page=True)
                page.close()

            for kind, list_file in [('product', 'product.html'),
                                    ('news', 'news.html'), ('blog', 'blog.html'),
                                    ('case', 'customer-cases.html')]:
                marker = 'NATIVE AUDIT ' + kind.upper() + ' ' + str(time.time_ns())[-6:]
                id = edit_in_browser(channels[kind], marker, uploaded[0])
                source, body = db.execute('select Source,Body from "' + table + '" where Id=?', (id,)).fetchone()
                assert not source
                assert 'src="@' in body or "src='@" in body
                check_detail(id, marker, uploaded[0])
                list_path = runtime / 'wwwroot' / list_file
                wait_for(lambda: marker in list_path.read_text(encoding='utf8'))
                edit_in_browser(channels[kind], marker + ' UPDATED', uploaded[1], id)
                check_detail(id, marker + ' UPDATED', uploaded[1])
                result = api(f'cms/editor?siteId=1&channelId={channels[kind]}&contentId={id}')
                assert uploaded[1] in result['content']['body']
                result['content'].update(checked=False, checkedLevel=-1)
                assert api('cms/editor/actions/update', {'siteId': 1, 'channelId': channels[kind],
                    'contentId': id, 'content': result['content'], 'linkTo': result['linkTo'],
                    'translates': [], 'isScheduled': False}, result['csrfToken'])['value']
                wait_for_generation(api)
                wait_for(lambda: not (runtime / f'wwwroot/longxin-{id}.html').exists())
                wait_for(lambda: marker not in list_path.read_text(encoding='utf8'))
                print(kind, '添加、修改、下线通过', flush=True)
                results.append({'kind': kind, 'id': id, 'nativeAdd': True, 'nativeUpload': True,
                    'nativeBodyStorage': True, 'nativeTemplate': True, 'editedImage': True,
                    'publishedImages': True, 'unpublished': True})

            pdf = min((runtime / 'wwwroot/sg-assets').rglob('*.pdf'), key=lambda x: x.stat().st_size)
            files = []
            for _ in range(2):
                response = request.post(base + '/api/admin/common/editor/actions/uploadFile?siteId=1',
                    headers=headers, multipart={'file': {
                        'name': pdf.name, 'mimeType': 'application/pdf', 'buffer': pdf.read_bytes(),
                    }})
                assert response.ok, response.text()[:250]
                data = response.json()
                assert data['state'] == 'SUCCESS', data
                files.append(data['url'])
            channel = channels['download']
            result = api(f'cms/editor?siteId=1&channelId={channel}')
            marker = 'NATIVE AUDIT DOWNLOAD ' + str(time.time_ns())[-6:]
            result['content'].update(title=marker, fileUrl=files[0], imageUrl=uploaded[0],
                longxinCategory='catalog', checkedLevel=result['site']['checkContentLevel'])

            def save_fields(result, id=0):
                return api('cms/editor/actions/' + ('update' if id else 'insert'), {
                    'siteId': 1, 'channelId': channel, 'contentId': id,
                    'content': result['content'], 'linkTo': result['linkTo'],
                    'translates': [], 'isScheduled': False}, result['csrfToken'])

            assert save_fields(result)['value']
            wait_for_generation(api)
            id = db.execute('select Id from "' + table + '" where Title=?', (marker,)).fetchone()[0]
            listing = runtime / 'wwwroot/download-center.html'
            wait_for(lambda: marker in listing.read_text(encoding='utf8'))
            assert files[0] in listing.read_text(encoding='utf8')
            assert request.get(base + files[0]).ok
            result = api(f'cms/editor?siteId=1&channelId={channel}&contentId={id}')
            result['content'].update(title=marker + ' UPDATED', fileUrl=files[1],
                checkedLevel=result['site']['checkContentLevel'])
            assert save_fields(result, id)['value']
            wait_for_generation(api)
            wait_for(lambda: marker + ' UPDATED' in listing.read_text(encoding='utf8'))
            assert files[1] in listing.read_text(encoding='utf8')
            result = api(f'cms/editor?siteId=1&channelId={channel}&contentId={id}')
            result['content'].update(checked=False, checkedLevel=-1)
            assert save_fields(result, id)['value']
            wait_for_generation(api)
            wait_for(lambda: marker not in listing.read_text(encoding='utf8'))
            results.append({'kind': 'download', 'id': id, 'nativeAdd': True,
                'nativeFileUpload': True, 'fileDownload': True, 'editedFile': True,
                'unpublished': True})
            browser.close()
        (output / 'native-content-report.json').write_text(
            json.dumps(results, ensure_ascii=False, indent=2), encoding='utf8')
        print(json.dumps(results, ensure_ascii=False))
    finally:
        if db is not None:
            db.close()
        session.unlink(missing_ok=True)


def temporary_audit():
    from native_news_check import ART, BASE as url, copy_runtime, server

    output = ART / 'native-content-report'
    output.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=ART, prefix='content-') as folder:
        runtime = copy_runtime(Path(folder))
        subprocess.run(['dotnet', MIGRATOR, '--auto-upgrade'], cwd=runtime, check=True, timeout=420)
        for name in ('SSCMS.Core.dll', 'SSCMS.Web.dll', 'SSCMS.dll', 'Datory.dll'):
            shutil.copy2(BUILD / name, runtime / name)
        js = Path('wwwroot/sitefiles/assets/js/admin/cms/contents.js')
        shutil.copy2(CMS / 'src/SSCMS.Web' / js, runtime / js)
        with server(runtime, BUILD, 'content', output):
            audit(runtime, url, output)


if __name__ == '__main__':
    if not __debug__:
        raise RuntimeError('请启用断言')
    parser = argparse.ArgumentParser()
    parser.add_argument('--temporary', action='store_true', help='自动创建并启动一次性站点副本')
    if parser.parse_args().temporary:
        temporary_audit()
    else:
        audit()
