"""核对四个旧详情与原生详情；写入回归仅允许独立验证副本。"""
import argparse
import copy
import json
from pathlib import Path
import re
import sqlite3
import subprocess
import time

from playwright.sync_api import sync_playwright


CMS = Path(__file__).resolve().parents[2]
PRIMARY = CMS / 'artifacts/longxin-runtime'
VALIDATION = CMS / 'artifacts/longxin-unified-details/runtime'


def wait_for(check):
    for _ in range(150):
        try:
            if check():
                return
        except (FileNotFoundError, PermissionError):
            pass
        time.sleep(.2)
    raise AssertionError('详情发布未按预期完成')


def audit(runtime, base, output, exercise):
    if exercise and runtime.resolve() != VALIDATION.resolve():
        raise ValueError('写入回归仅允许独立的 unified-details 验证副本')
    output.mkdir(parents=True, exist_ok=True)
    db = sqlite3.connect('file:' + (runtime / 'database.sqlite').as_posix() + '?mode=ro', uri=True)
    db.row_factory = sqlite3.Row
    table = db.execute('select TableName from siteserver_Site limit 1').fetchone()[0]
    manifest = json.loads((CMS / 'artifacts/longxin/manifest.json').read_text(encoding='utf8'))
    by_source = {row['Source']: dict(row) for row in db.execute('select * from "' + table + '"')}
    details = [(file, by_source[key]) for file, key in manifest['details'].items()]
    assert len(details) == 4
    results = []
    session = runtime / '.admin-check-session.json'
    try:
        with sync_playwright() as p:
            browser = p.chromium.launch()
            context = browser.new_context(viewport={'width': 1440, 'height': 900})

            def inspect(file, width=1440, screenshot=False):
                page = context.new_page()
                page.set_viewport_size({'width': width, 'height': 900})
                errors = []
                page.on('pageerror', lambda error: errors.append(str(error)))
                response = page.goto(base + '/' + file, wait_until='networkidle')
                assert response.status == 200, file
                assert page.locator('main article.longxin-detail-article').count() == 1, file
                for y in range(0, page.locator('main').evaluate('(x)=>x.scrollHeight'), 600):
                    page.evaluate('(y)=>scrollTo(0,y)', y)
                    page.wait_for_timeout(30)
                page.wait_for_function('''() => [...document.querySelectorAll('main img')]
                    .every(x=>x.complete && x.naturalWidth>0)''')
                assert not page.locator('main iframe[src*="reference-"]').count(), file
                assert not errors, (file, errors)
                assert page.evaluate('document.documentElement.scrollWidth-innerWidth') <= 1, file
                data = page.locator('main').evaluate('''main=>({
                    title:main.querySelector('h1').textContent.replace(/\\s+/g,' ').trim(),
                    text:main.querySelector('.post-content').textContent.replace(/\\s+/g,' ').trim(),
                    covers:main.querySelectorAll('article.longxin-detail-article > img, .lx-intro > img').length,
                    images:[...main.querySelectorAll('img')].map(x=>x.getAttribute('src')),
                    videos:[...main.querySelectorAll('video,video source')].map(x=>x.getAttribute('src')).filter(Boolean),
                    files:[...main.querySelectorAll('a')].filter(x=>/Download product information/.test(x.textContent)).map(x=>x.getAttribute('href'))
                })''')
                if screenshot:
                    page.evaluate("scrollTo({top:0,behavior:'instant'})")
                    page.screenshot(path=str(output / (file[:-5] + '-' + str(width) + '.png')), full_page=True)
                page.close()
                return data

            for file, record in details:
                canonical = 'longxin-' + str(record['Id']) + '.html'
                for width in [375, 1440]:
                    old = inspect(file, width, screenshot=True)
                    new = inspect(canonical, width)
                    expected = int(record['Source'].startswith('business-product-') and bool(record['ImageUrl']))
                    assert old['covers'] == expected, (file, old['covers'], expected)
                    assert old == new, (file, old, new)
                    results.append({'alias': file, 'canonical': canonical, 'width': width,
                                    'sameContentAndMedia': True, 'images': len(old['images']),
                                    'videos': len(old['videos']), 'files': len(old['files'])})

            if exercise:
                subprocess.run(['dotnet', 'run', '--project', str(CMS / 'tools/longxin/admin-check/AdminCheck.csproj'),
                    '-c', 'Release', '--', str(runtime)], cwd=CMS, check=True, capture_output=True)
                token = json.loads(session.read_text(encoding='utf8'))['token']
                headers = {'Authorization': 'Bearer ' + token}

                def editor(record):
                    response = context.request.get(base + '/api/admin/cms/editor', params={
                        'siteId': record['SiteId'], 'channelId': record['ChannelId'], 'contentId': record['Id']},
                        headers=headers)
                    assert response.ok
                    return response.json()

                def save(record, value):
                    value['content']['checkedLevel'] = value['site']['checkContentLevel']
                    response = context.request.post(base + '/api/admin/cms/editor/actions/update',
                        headers={**headers, 'X-CSRF-TOKEN': value['csrfToken']}, data={
                            'siteId': record['SiteId'], 'channelId': record['ChannelId'], 'contentId': record['Id'],
                            'content': value['content'], 'linkTo': value['linkTo'], 'translates': [], 'isScheduled': False})
                    assert response.ok and response.json()['value']

                def generate_alias(record, file):
                    site = record['SiteId']
                    template, = db.execute("select Id from siteserver_Template where SiteId=? "
                                           "and TemplateType='FileTemplate' and RelatedFileName=?",
                                           (site, 'longxin-' + file)).fetchone()
                    response = context.request.post(base + '/api/admin/cms/create/createFile',
                        headers={**headers, 'X-CSRF-TOKEN': editor(record)['csrfToken']},
                        data={'siteId': site, 'templateIds': [template]})
                    assert response.ok and response.json()['value']

                video = next(row['VideoUrl'] for row in by_source.values() if row['VideoUrl'])
                if video.startswith('@/'):
                    video = '/' + video[2:]
                for file, record in details:
                    original = editor(record)
                    assert {'Body', 'VideoUrl', 'FileUrl'} <= {x['attributeName'] for x in original['styles']}
                    changed = copy.deepcopy(original)
                    marker = 'UNIFIED-DETAIL-AUDIT-' + str(record['Id'])
                    changed['content']['body'] += '<p>' + marker + '</p>'
                    changed['content']['videoUrl'] = video
                    try:
                        save(record, changed)
                        generate_alias(record, file)
                        for path in [file, 'longxin-' + str(record['Id']) + '.html']:
                            wait_for(lambda: marker in (runtime / 'wwwroot' / path).read_text(encoding='utf8'))
                        old = inspect(file)
                        new = inspect('longxin-' + str(record['Id']) + '.html')
                        assert old == new and marker in old['text'] and video in old['videos']
                    finally:
                        restored = editor(record)
                        restored['content'] = original['content']
                        save(record, restored)
                        generate_alias(record, file)
                        for path in [file, 'longxin-' + str(record['Id']) + '.html']:
                            wait_for(lambda: marker not in (runtime / 'wwwroot' / path).read_text(encoding='utf8'))
                    results.append({'alias': file, 'manualGenerationUpdatesAlias': True, 'videoControlledByField': True})
            browser.close()
        (output / 'report.json').write_text(json.dumps(results, ensure_ascii=False, indent=2), encoding='utf8')
        print(json.dumps({'details': len(details), 'checks': len(results), 'exercise': exercise,
                          'sameNativeTemplate': True}, ensure_ascii=False))
    finally:
        if exercise:
            session.unlink(missing_ok=True)
        db.close()


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--runtime', type=Path, default=PRIMARY)
    parser.add_argument('--url', default='http://127.0.0.1:5080')
    parser.add_argument('--output', type=Path, default=CMS / 'artifacts/longxin-unified-details/primary')
    parser.add_argument('--exercise', action='store_true')
    args = parser.parse_args()
    audit(args.runtime.resolve(), args.url.rstrip('/'), args.output, args.exercise)
