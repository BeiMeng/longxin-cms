"""通过原生安装流程初始化本地 SQLite；凭据仅写入被忽略的运行目录。"""
import argparse
import json
import secrets
from pathlib import Path
from urllib.request import Request, urlopen


def request(base, route, body=None):
    req = Request(base + '/api/admin/install' + route,
                  data=json.dumps(body).encode() if body is not None else None,
                  headers={'Content-Type': 'application/json'})
    with urlopen(req, timeout=60) as response:
        return json.load(response)


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--url', default='http://127.0.0.1:5080')
    parser.add_argument('--runtime', type=Path, default=Path('artifacts/longxin-runtime'))
    args = parser.parse_args()
    status = request(args.url, '')
    if status.get('forbidden'):
        print('CMS 已安装，无需重复初始化。')
    else:
        credentials = args.runtime / 'local-admin.json'
        values = json.loads(credentials.read_text()) if credentials.exists() else {
            'userName': 'longxin_admin', 'adminPassword': secrets.token_urlsafe(24),
            'databaseType': 'SQLite', 'email': '', 'mobile': ''}
        credentials.write_text(json.dumps(values, indent=2), encoding='utf-8')
        prepared = request(args.url, '/actions/prepare', values)
        result = request(args.url, '/actions/install', {**values, 'securityKey': prepared['value']})
        if result.get('value') is not True:
            raise RuntimeError('初始化失败，请检查本地 CMS 日志')
        print('SQLite 初始化成功；管理员凭据保存在运行目录 local-admin.json。')
