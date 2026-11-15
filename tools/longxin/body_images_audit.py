"""检查实际后台正文图片，不保存内容或修改业务数据。"""
import argparse
import json
from pathlib import Path
import sqlite3
import subprocess

from playwright.sync_api import sync_playwright


CMS = Path(__file__).resolve().parents[2]
RUNTIME = CMS / 'artifacts/longxin-runtime'


def audit(phase, runtime=RUNTIME, base='http://127.0.0.1:5080'):
    output = CMS / 'artifacts/longxin-body-images' / phase
    output.mkdir(parents=True, exist_ok=True)
    subprocess.run([
        'dotnet', 'run', '--project', str(CMS / 'tools/longxin/admin-check/AdminCheck.csproj'),
        '-c', 'Release', '--', str(runtime),
    ], cwd=CMS, check=True, capture_output=True)
    session = runtime / '.admin-check-session.json'
    try:
        token = json.loads(session.read_text(encoding='utf8'))['token']
        with sqlite3.connect('file:' + (runtime / 'database.sqlite').as_posix() + '?mode=ro',
                             uri=True) as db:
            table = db.execute('select TableName from siteserver_Site limit 1').fetchone()[0]
            rows = db.execute('select Id,ChannelId,Title from "' + table.replace('"', '""') +
                              '" where Body like ?', ('%<img%',)).fetchall()
        results = []
        with sync_playwright() as p:
            browser = p.chromium.launch()
            context = browser.new_context(viewport={'width': 1440, 'height': 1000})
            context.add_init_script('sessionStorage.setItem("ss_admin_access_token",' +
                                    json.dumps(token) + ')')
            for id, channel, title in rows:
                page = context.new_page()
                failed = []
                page.on('response', lambda response: failed.append(response.url)
                        if response.status >= 400 and '/sg-assets/' in response.url else None)
                page.goto(f'{base}/ss-admin/cms/editor?siteId=1&channelId={channel}&contentId={id}')
                page.wait_for_function('window.UE && Object.values(UE.instants).some(x=>x.isReady)')
                page.wait_for_timeout(1200)
                images = page.evaluate('''() => {
                    const editor=Object.values(UE.instants).find(x=>x.isReady);
                    return [...editor.document.images].map(img=>({
                        src:img.src, complete:img.complete, width:img.naturalWidth
                    }));
                }''')
                assert images, (id, '正文图片未被编辑器加载')
                broken = [img for img in images if not img['complete'] or not img['width']]
                page.screenshot(path=str(output / f'editor-{id}.png'), full_page=True)
                results.append({'id': id, 'title': title, 'images': images,
                                'broken': len(broken), 'failedRequests': sorted(set(failed))})
                page.close()
            browser.close()
        report = {'contents': results, 'broken': sum(x['broken'] for x in results)}
        (output / 'report.json').write_text(json.dumps(report, ensure_ascii=False, indent=2),
                                          encoding='utf8')
        print(json.dumps({'records': len(results), 'images': sum(len(x['images']) for x in results),
                          'broken': report['broken']}, ensure_ascii=False))
        return report['broken'] == 0
    finally:
        session.unlink(missing_ok=True)


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--phase', default='after')
    parser.add_argument('--runtime', type=Path, default=RUNTIME)
    parser.add_argument('--url', default='http://127.0.0.1:5080')
    args = parser.parse_args()
    raise SystemExit(0 if audit(args.phase, args.runtime.resolve(), args.url.rstrip('/')) else 1)
