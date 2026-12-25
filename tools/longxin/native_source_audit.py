"""按 Git 对象核对源码差异，在临时目录检查迁移工具对官方 Core 的依赖。"""
import json
import re
import shutil
import subprocess
import tempfile
import zipfile
from pathlib import Path

from native_news_check import ART, CMS, UPSTREAM

OUT = ART / 'p6-report'


def tree(repo, ref):
    rows = subprocess.check_output(['git', '-C', repo, 'ls-tree', '-r', ref, '--', 'src'],
                                   encoding='utf8')
    return {line.split('\t', 1)[1]: line.split()[2] for line in rows.splitlines()}


def main():
    OUT.mkdir(exist_ok=True)
    repo = ART / 'upstream'
    base = tree(repo, UPSTREAM)
    local = tree(CMS, 'HEAD')
    report = dict(upstream=UPSTREAM, head=subprocess.check_output(
        ['git', '-C', CMS, 'rev-parse', 'HEAD'], encoding='utf8').strip(),
        added=sorted(local.keys() - base.keys()), removed=sorted(base.keys() - local.keys()),
        modified=sorted(p for p in base.keys() & local.keys() if base[p] != local[p]))
    with tempfile.TemporaryDirectory(dir=ART, prefix='p6-core-') as temp:
        root = Path(temp)
        archive = root / 'src.zip'
        subprocess.run(['git', '-C', repo, 'archive', '--format=zip', '-o', archive,
                        UPSTREAM, 'src'], check=True)
        with zipfile.ZipFile(archive) as files:
            files.extractall(root)
        folder = root / 'tools/longxin'
        folder.mkdir(parents=True)
        for pattern in ('Native*.cs', 'longxin.css', 'longxin.js', 'templates/*.html',
                        'migrator/*.cs', 'migrator/*.csproj'):
            for source in (CMS / 'tools/longxin').glob(pattern):
                dest = root / source.relative_to(CMS)
                dest.parent.mkdir(exist_ok=True)
                shutil.copy2(source, dest)

        def compile_tool(name):
            build = subprocess.run(['dotnet', 'build', folder / 'migrator/Longxin.Migrator.csproj',
                                    '-c', 'Release', '-v', 'quiet'], cwd=root, timeout=300,
                                   capture_output=True, encoding='utf8', errors='replace')
            log = build.stdout + build.stderr
            (OUT / (name + '.log')).write_text(log, encoding='utf8')
            errors = sorted(set(re.findall(r'error (CS[0-9]+)', log)))
            if build.returncode and not errors:
                raise RuntimeError('构建环境异常，请检查 ' + name + '.log')
            return dict(compiled=build.returncode == 0, errors=errors)

        report['official'] = compile_tool('core-build')
        # 仅复制到临时工具项目，不写入官方源码目录。
        for name in ('Business', 'ContentMigration', 'Navigation', 'ProductMenu',
                     'ProductPages', 'Publishing'):
            shutil.copy2(CMS / f'src/SSCMS.Core/Utils/Longxin{name}.cs', folder / 'migrator')
        report['withHelpers'] = compile_tool('with-helpers')
    (OUT / 'source.json').write_text(json.dumps(report, indent=2), encoding='utf8')
    print('新增、修改、缺失', len(report['added']), len(report['modified']), len(report['removed']))
    print('官方 Core 编译', report['official'], report['withHelpers'])


if __name__ == '__main__':
    main()
