"""发布、初始化并运行本地站点。已有数据库和内容不会被默认覆盖。"""
import json
import secrets
import subprocess
import sys
import time
from pathlib import Path
from urllib.request import urlopen

CMS = Path(__file__).resolve().parents[2]
RUNTIME = CMS/'artifacts/longxin-runtime'
MIGRATOR = CMS/'artifacts/longxin-migrator'


def execute(*args, cwd=CMS):
    subprocess.run(args, cwd=cwd, check=True)


if __name__ == '__main__':
    try:
        with urlopen('http://127.0.0.1:5080/api/admin/install', timeout=2):
            print('本地服务已运行：http://127.0.0.1:5080/；后台：/ss-admin/')
            sys.exit(0)
    except OSError:
        pass
    execute('dotnet','publish','src/SSCMS.Web/SSCMS.Web.csproj','-c','Release','-o',str(RUNTIME),'-v','quiet')
    execute('dotnet','publish','tools/longxin/migrator/Longxin.Migrator.csproj','-c','Release','-o',str(MIGRATOR),'-v','quiet')
    execute(sys.executable,str(CMS/'tools/longxin/build.py'))
    config = RUNTIME/'sscms.json'
    if not config.exists():
        config.write_text(json.dumps({'SecurityKey':secrets.token_hex(16)+'.'+secrets.token_hex(16),
            'Database':{'Type':'SQLite','ConnectionString':'Data Source=~/database.sqlite;Version=3;'},
            'Redis':{'ConnectionString':''},'IsDisablePlugins':True},indent=2),encoding='utf-8')
    log = open(RUNTIME/'web.out.log','a',encoding='utf-8')
    service = subprocess.Popen(['dotnet','SSCMS.Web.dll','--urls','http://127.0.0.1:5080'],
                               cwd=RUNTIME,stdout=log,stderr=subprocess.STDOUT)
    try:
        for _ in range(60):
            if service.poll() is not None:
                raise RuntimeError('CMS 启动失败，请查看 artifacts/longxin-runtime/web.out.log')
            try:
                with urlopen('http://127.0.0.1:5080/api/admin/install',timeout=1):
                    break
            except OSError:
                time.sleep(.5)
        else:
            raise RuntimeError('CMS 启动超时，请查看本地日志')
        execute(sys.executable,str(CMS/'tools/longxin/setup.py'))
    finally:
        service.terminate()
        service.wait(timeout=20)
    execute('dotnet',str(MIGRATOR/'Longxin.Migrator.dll'),
            '--manifest='+str(CMS/'artifacts/longxin/manifest.json'),cwd=RUNTIME)
    print('前台：http://127.0.0.1:5080/\n后台：http://127.0.0.1:5080/ss-admin/\n凭据：artifacts/longxin-runtime/local-admin.json\n按 Ctrl+C 停止服务。',flush=True)
    try:
        subprocess.run(['dotnet','SSCMS.Web.dll','--urls','http://127.0.0.1:5080'],cwd=RUNTIME,stdout=log,stderr=subprocess.STDOUT)
    except KeyboardInterrupt:
        pass
