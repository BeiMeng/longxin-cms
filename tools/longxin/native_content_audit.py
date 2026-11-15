"""仅在独立副本验证原生上传、添加、编辑和发布；禁止对业务站点执行。"""
import json
import re
from pathlib import Path
import sqlite3
import subprocess
import time

from playwright.sync_api import sync_playwright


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


def audit():
    assert RUNTIME.resolve() != (CMS / 'artifacts/longxin-runtime').resolve()
    subprocess.run([
        'dotnet', 'run', '--project', str(CMS / 'tools/longxin/admin-check/AdminCheck.csproj'),
        '-c', 'Release', '--', str(RUNTIME),
    ], cwd=CMS, check=True, capture_output=True)
    session = RUNTIME / '.admin-check-session.json'
    try:
        token = json.loads(session.read_text(encoding='utf8'))['token']
        db = sqlite3.connect(RUNTIME / 'database.sqlite')
        table = db.execute('select TableName from siteserver_Site').fetchone()[0]
        channels = {index.removeprefix('lx-business-'): id for id, index in db.execute(
            "select Id,IndexName from siteserver_Channel where IndexName like 'lx-business-%'")}
        results = []
        with sync_playwright() as p:
            browser = p.chromium.launch()
            context = browser.new_context(viewport={'width': 1440, 'height': 1000})
            context.add_init_script('sessionStorage.setItem("ss_admin_access_token",' +
                                    json.dumps(token) + ')')
            request = context.request
            headers = {'Authorization': 'Bearer ' + token}

            def api(route, data=None, csrf=None):
                options = {'headers': {**headers, **({'X-CSRF-TOKEN': csrf} if csrf else {})}}
                response = request.get(BASE + '/api/admin/' + route, **options) if data is None else \
                    request.post(BASE + '/api/admin/' + route, data=data, **options)
                assert response.ok, (route, response.status, response.text()[:250])
                return response.json()

            # 清理此前中断验收留下的已发布测试记录；目标始终是独立副本。
            for old_id, old_channel in db.execute('select Id,ChannelId from "' + table +
                                                   '" where Title like ?', ('NATIVE AUDIT %',)).fetchall():
                old = api(f'cms/editor?siteId=1&channelId={old_channel}&contentId={old_id}')
                old['content'].update(checked=False, checkedLevel=-1)
                api('cms/editor/actions/update', {'siteId': 1, 'channelId': old_channel,
                    'contentId': old_id, 'content': old['content'], 'linkTo': old['linkTo'],
                    'translates': [], 'isScheduled': False}, old['csrfToken'])

            fixtures = [file for file in (RUNTIME / 'wwwroot/sg-assets').rglob('*.jpg')
                        if file.stat().st_size > 50000][:2]
            uploaded = []
            for fixture in fixtures:
                response = request.post(BASE + '/api/admin/common/editor/actions/uploadImage?siteId=1',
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
                page.goto(f'{BASE}/ss-admin/cms/editor?siteId=1&channelId={channel}&contentId={id}')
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
                page.close()
                return db.execute('select Id from "' + table + '" where Title=?', (title,)).fetchone()[0]

            def check_detail(id, marker, image):
                file = RUNTIME / f'wwwroot/longxin-{id}.html'
                wait_for(lambda: file.exists() and marker in file.read_text(encoding='utf8'))
                page = context.new_page()
                errors = []
                page.on('pageerror', lambda error: errors.append(str(error)))
                response = page.goto(BASE + f'/longxin-{id}.html', wait_until='networkidle')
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
                page.screenshot(path=str(OUTPUT / f'native-detail-{id}.png'), full_page=True)
                page.close()

            for kind, list_file in [('product', 'tube-metal-laser-cutting-machine.html'),
                                    ('news', 'news.html'), ('blog', 'blog.html'),
                                    ('case', 'customer-cases.html')]:
                marker = 'NATIVE AUDIT ' + kind.upper() + ' ' + str(time.time_ns())[-6:]
                id = edit_in_browser(channels[kind], marker, uploaded[0])
                source, body = db.execute('select Source,Body from "' + table + '" where Id=?', (id,)).fetchone()
                assert not source
                assert 'src="@' in body or "src='@" in body
                check_detail(id, marker, uploaded[0])
                list_path = RUNTIME / 'wwwroot' / list_file
                wait_for(lambda: marker in list_path.read_text(encoding='utf8'))
                edit_in_browser(channels[kind], marker + ' UPDATED', uploaded[1], id)
                check_detail(id, marker + ' UPDATED', uploaded[1])
                result = api(f'cms/editor?siteId=1&channelId={channels[kind]}&contentId={id}')
                assert uploaded[1] in result['content']['body']
                result['content'].update(checked=False, checkedLevel=-1)
                assert api('cms/editor/actions/update', {'siteId': 1, 'channelId': channels[kind],
                    'contentId': id, 'content': result['content'], 'linkTo': result['linkTo'],
                    'translates': [], 'isScheduled': False}, result['csrfToken'])['value']
                wait_for(lambda: not (RUNTIME / f'wwwroot/longxin-{id}.html').exists())
                wait_for(lambda: marker not in list_path.read_text(encoding='utf8'))
                results.append({'kind': kind, 'id': id, 'nativeAdd': True, 'nativeUpload': True,
                    'nativeBodyStorage': True, 'nativeTemplate': True, 'editedImage': True,
                    'publishedImages': True, 'unpublished': True})

            pdf = min((RUNTIME / 'wwwroot/sg-assets').rglob('*.pdf'), key=lambda x: x.stat().st_size)
            files = []
            for _ in range(2):
                response = request.post(BASE + '/api/admin/common/editor/actions/uploadFile?siteId=1',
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
            id = db.execute('select Id from "' + table + '" where Title=?', (marker,)).fetchone()[0]
            listing = RUNTIME / 'wwwroot/download-center.html'
            wait_for(lambda: marker in listing.read_text(encoding='utf8'))
            assert files[0] in listing.read_text(encoding='utf8')
            assert request.get(BASE + files[0]).ok
            result = api(f'cms/editor?siteId=1&channelId={channel}&contentId={id}')
            result['content'].update(title=marker + ' UPDATED', fileUrl=files[1],
                checkedLevel=result['site']['checkContentLevel'])
            assert save_fields(result, id)['value']
            wait_for(lambda: marker + ' UPDATED' in listing.read_text(encoding='utf8'))
            assert files[1] in listing.read_text(encoding='utf8')
            result = api(f'cms/editor?siteId=1&channelId={channel}&contentId={id}')
            result['content'].update(checked=False, checkedLevel=-1)
            assert save_fields(result, id)['value']
            wait_for(lambda: marker not in listing.read_text(encoding='utf8'))
            results.append({'kind': 'download', 'id': id, 'nativeAdd': True,
                'nativeFileUpload': True, 'fileDownload': True, 'editedFile': True,
                'unpublished': True})
            browser.close()
        db.close()
        (OUTPUT / 'native-content-report.json').write_text(
            json.dumps(results, ensure_ascii=False, indent=2), encoding='utf8')
        print(json.dumps(results, ensure_ascii=False))
    finally:
        session.unlink(missing_ok=True)


if __name__ == '__main__':
    audit()
