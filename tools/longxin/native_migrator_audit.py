"""仅在临时目录和 SQLite 副本上验证独立迁移工具的输入边界。"""
import json
import sqlite3
import subprocess
import tempfile
from contextlib import closing
from pathlib import Path

from native_editor_audit import MIGRATOR
from native_news_check import ART, copy_runtime


def check(cwd, code, *args, message=None):
    result = subprocess.run(['dotnet', MIGRATOR, *args], cwd=cwd, capture_output=True,
                            encoding='utf-8', timeout=240)
    if result.returncode != code or (message and message not in result.stderr):
        raise AssertionError(f'{args[0]} 返回 {result.returncode}，预期 {code}，请核对拒绝原因')


def main():
    if not MIGRATOR.is_file():
        raise FileNotFoundError('请先构建 Release 版独立迁移工具')
    deps = MIGRATOR.with_suffix('.deps.json').read_text(encoding='utf-8-sig')
    if 'SSCMS.Cli/' in deps:
        raise AssertionError('迁移工具仍依赖 SSCMS.Cli')
    with tempfile.TemporaryDirectory(dir=ART, prefix='migrator-') as folder:
        root = Path(folder)
        check(root, 0, '--help')
        check(root, 1, '--auto-upgrade', message='站点运行目录')
        check(root, 2, '--auto-upgrade', '--preview', message='仅适用于')
        check(root, 2, '--auto-upgrade', '--upgrade-editor-fields', message='一种操作')
        check(root, 2, '--upgrade-detail-images', '--site=0', message='正整数')
        check(root, 2, '--template=.', message='站点元数据')
        manifest = root / 'manifest.json'
        manifest.write_text(json.dumps({'version': 1}), encoding='utf-8')
        (root / 'export.zip').touch()
        check(root, 2, '--manifest=manifest.json', '--package=export', message='同名 ZIP')
        check(root, 1, '--manifest=manifest.json', '--package=new', message='站点运行目录')
        template = root / 'template'
        for name in ('Template/Content/longxin-detail.html', 'SiteTemplateMetadata/Template.xml'):
            (template / name).parent.mkdir(parents=True)
            (template / name).touch()
        (template / 'SiteTemplateMetadata/SiteContent').mkdir()
        runtime = copy_runtime(root)
        with closing(sqlite3.connect(runtime / 'database.sqlite')) as db:
            before = list(db.iterdump())
            check(runtime, 1, '--template', template, '--site=1', message='非空站点')
            check(runtime, 2, '--manifest', manifest, message='版本 2')
            (root / 'sg-assets').mkdir()
            (root / 'sg-assets/sg-local.js').touch()
            (root / 'business-pages').mkdir()
            (root / 'business-pages/unknown.html').touch()
            (root / 'business.json').write_text('{}', encoding='utf8')
            manifest.write_text(json.dumps(dict(version=2, unifiedDetails=True, source=str(root),
                pages=[dict(file='unknown.html')], forms=[{}], records=[{}], legacyKeys=[])), encoding='utf8')
            check(runtime, 2, '--manifest', manifest, message='来源绑定')
            check(runtime, 2, '--upgrade-editor-fields', '--site=2147483647', message='受管')
            check(runtime, 0, 'longxin', 'import', '--upgrade-editor-fields', '--site=1', '--preview')
            if list(db.iterdump()) != before:
                raise AssertionError('参数拒绝或字段预览改变了数据库')
            check(runtime, 0, '--auto-upgrade')
            page = runtime / 'wwwroot/Template/longxin-index.html'
            original = page.read_bytes()
            page.write_bytes(original + b'<STL:Longxin />')
            check(runtime, 1, '--auto-upgrade', message='stl:longxin')
            check(runtime, 1, '--upgrade-detail-images', '--site=1', message='stl:longxin')
            if page.read_bytes() != original + b'<STL:Longxin />':
                raise AssertionError('未知旧标签被静默覆盖')
            page.write_bytes(original)
            check(runtime, 0, '--auto-upgrade')
            check(runtime, 0, '--upgrade-detail-images', '--site=1')
            if db.execute('pragma integrity_check').fetchone() != ('ok',):
                raise AssertionError('详情图升级后数据库完整性检查失败')
    print('独立依赖、参数拒绝、兼容前缀、预览只读、旧标签拦截及详情图升级验证通过')


if __name__ == '__main__':
    main()
