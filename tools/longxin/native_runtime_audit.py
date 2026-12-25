"""对照官方与项目运行程序集，验证版本 11 的五类栏目配置。"""
import argparse
import json
import re
import shutil
import sqlite3
import subprocess
import tempfile
import uuid
from collections import Counter
from contextlib import closing
from pathlib import Path

from bs4 import BeautifulSoup
from playwright.sync_api import sync_playwright

from native_capability_audit import prepare_official
from native_editor_audit import BUILD, LISTS, MIGRATOR, PAGES, fields, verify_bindings, wait_for_generation
from native_menu_audit import DETAIL, editor_update, menu, visit
from native_news_check import ART, BASE, CMS, UPSTREAM, copy_runtime, server
from native_news_template_audit import catalog_snapshot, other_lists, snapshot

OUT = ART / 'p6-report'
CURRENT = ART / 'native-runtime-current'


def verify(runtime, build, output):
    current = build == BUILD
    root = runtime.parent.resolve()
    if (root.parent != ART.resolve() or not root.name.startswith('p6-')
            or runtime.resolve() != root / 'runtime' or
            (not current and not build.resolve().is_relative_to(root / 'src'))):
        raise ValueError('只允许操作本次核对创建的临时站点和官方构建目录')
    www = runtime / 'wwwroot'
    templates = sorted((www / 'Template').glob('longxin-*.html'))
    assert len(templates) == 30
    pages = [p.name[8:] for p in templates]
    baseline = catalog_snapshot(www, templates)
    news, others = snapshot(www), other_lists(www)
    fixed = [name for name, (rows, _) in baseline.items() if rows is None]
    assert len(fixed) == 12
    before = {p.name for p in www.glob('longxin-*.html')}
    for name in ('SSCMS.Core.dll', 'SSCMS.Web.dll', 'SSCMS.dll', 'Datory.dll'):
        shutil.copy2(build / name, runtime / name)
    js = Path('wwwroot/sitefiles/assets/js/admin/cms/contents.js')
    web = CMS / 'src/SSCMS.Web' if current else build.parents[2]
    shutil.copy2(web / js, runtime / js)
    phase = 'current' if current else 'official'
    report = dict(upstream=UPSTREAM, phase=phase)
    with closing(sqlite3.connect(runtime / 'database.sqlite')) as db:
        db.execute('delete from siteserver_FormData')
        db.commit()
        table, = db.execute('select TableName from siteserver_Site where Id=1').fetchone()
        assert table.isidentifier()
        channels = {key[12:]: value for key, value in db.execute(
            "select IndexName,Id from siteserver_Channel where SiteId=1 and IndexName like 'lx-business-%'")}
        assert set(channels) == set(PAGES)
        verify_bindings(db, channels)
        product = channels['product']
        editor = f'cms/editor?siteId=1&channelId={product}&contentId='
        with server(runtime, BUILD, phase, output) as api:
            token = api(editor + '0')['csrfToken']
            report['fields'] = {k: len(v) for k, v in fields(api, channels).items()}
            tree = api('cms/contents/contents/actions/tree', dict(siteId=1, reload=False), token)
            report['defaultProduct'] = tree.get('defaultChannelId') == product
            print('后台', report, flush=True)
            # 启动探针已访问 news.html，此后移除副本的旧输出，防止复用缓存文件。
            for name in pages + sorted(before):
                (www / name).unlink()
            assert api('cms/create/createPage/all', dict(siteId=1), api(editor + '0')['csrfToken'])['value']
            wait_for_generation(api)
            after = {p.name for p in www.glob('longxin-*.html')}
            report['missingPages'] = [p for p in pages if not (www / p).is_file()]
            report['details'] = dict(before=len(before), after=len(after),
                                     missing=sorted(before - after), extra=sorted(after - before))
            contents = db.execute(f"select ChannelId,Id,Body from {table} where SiteId=1 and Checked=1")
            kinds = {v: k for k, v in channels.items()}
            report['emptyBodyExtras'] = dict(Counter(
                kinds[channel] for channel, item, body in contents
                if channel in kinds and not (body or '').strip()
                and f'longxin-{item}.html' in after - before))
            print('整站生成', report['missingPages'], len(before), len(after), flush=True)
            actual = catalog_snapshot(www, templates)
            report['catalogDifferences'] = [p for p in pages if baseline[p] != actual[p]]
            report['newsEqual'] = snapshot(www) == news
            report['otherListsEqual'] = other_lists(www) == others
            with sync_playwright() as pw:
                browser = pw.chromium.launch()
                page = browser.new_page()
                page.route('**/*', lambda r: r.continue_()
                           if r.request.url.startswith(BASE + '/') else r.abort())
                rows = menu(www)
                assert len(rows) == 88
                detail = next(p for p in sorted(before & after)
                              if 'lx-source' in (www / p).read_text(encoding='utf8'))
                for name in fixed + [detail]:
                    visit(page, name, rows)
                browser.close()
                report['dynamicMenus'] = len(fixed) + 1
            print('列表与动态菜单', report['catalogDifferences'], report['newsEqual'],
                  report['otherListsEqual'], report['dynamicMenus'], flush=True)
            report['publish'] = publish(api, db, table, channels, www, editor)
        assert db.execute('pragma integrity_check').fetchone() == ('ok',)
    (output / 'result.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf8')


def publish(api, db, table, channels, www, editor):
    results = {}
    marker = 'P6-' + uuid.uuid4().hex
    for kind, channel in channels.items():
        item = 0
        results[kind] = {}
        for step in ('insert', 'edit', 'offline', 'again'):
            data = api(f'cms/editor?siteId=1&channelId={channel}&contentId={item}')
            content = data['content']
            title = marker + kind + step
            checked = step != 'offline'
            content.update(title=title, summary=title, checked=checked,
                           checkedLevel=data['site']['checkContentLevel'] if checked else -1,
                           body='' if kind == 'download' else f'<p>{title}</p>')
            if kind in ('product', 'download'):
                content['longxinCategory'] = 'tube' if kind == 'product' else 'catalog'
            action = 'update' if item else 'insert'
            assert api('cms/editor/actions/' + action, dict(
                siteId=1, channelId=channel, contentId=item, content=content,
                linkTo=data['linkTo'], translates=[], isScheduled=False), data['csrfToken'])['value']
            wait_for_generation(api)
            item, = db.execute(f'select Id from "{table}" where ChannelId=? and Title=?',
                               (channel, title)).fetchone()
            def matches(name, main=False):
                text = (www / name).read_text(encoding='utf8')
                if main:
                    text = BeautifulSoup(text, 'html.parser').select_one('main').get_text()
                return title in text if checked else marker + kind not in text

            detail = www / f'longxin-{item}.html'
            row = dict(listOk=matches(LISTS[kind], main=True), detailExists=detail.exists(),
                       bodyCurrent=detail.exists() and matches(detail.name))
            if kind == 'product':
                row['tubeOk'] = matches(PAGES[kind], main=True)
                row['homeOk'] = matches('index.html')
            results[kind][step] = row
        print(kind, results[kind], flush=True)

    source = re.search(r"Source = '([^']+)'", (
        www / 'Template' / ('longxin-' + DETAIL)).read_text(encoding='utf8'))[1]
    item, = db.execute(f'select Id from "{table}" where ChannelId=? and Source=?',
                       (channels['product'], source)).fetchone()
    detail = www / f'longxin-{item}.html'
    alias = www / DETAIL
    ids = [db.execute("select Id from siteserver_Template where SiteId=1 "
                      "and TemplateType='FileTemplate' and RelatedFileName=?",
                      ('longxin-' + name,)).fetchone()[0] for name in (DETAIL, PAGES['product'])]
    tube = www / PAGES['product']
    for step in ('edit', 'empty', 'offline'):
        title = marker + step
        editor_update(api, editor, item, title, step != 'offline',
                      '' if step == 'empty' else f'<p>{title}</p>')
        results[step] = dict(aliasExists=alias.exists(), detailExists=detail.exists(),
                             aliasCurrent=alias.exists() and title in alias.read_text(encoding='utf8'))
        row = results[step]
        row['tubeCurrent'] = title in tube.read_text(encoding='utf8')
        row['aliasHasOldTitle'] = alias.exists() and marker + 'edit' in alias.read_text(encoding='utf8')
        if step in ('edit', 'offline'):
            token = api(editor + '0')['csrfToken']
            assert api('cms/create/createFile', dict(siteId=1, templateIds=ids), token)['value']
            wait_for_generation(api)
            row['manualAliasExists'] = alias.exists()
            row['manualAliasCurrent'] = alias.exists() and title in alias.read_text(encoding='utf8')
            row['manualAliasBytes'] = alias.stat().st_size if alias.exists() else 0
            row['manualTubeCurrent'] = title in tube.read_text(encoding='utf8')
        print(step, row, flush=True)
    return results


def compare():
    def load(folder):
        result = json.loads((folder / 'result.json').read_text(encoding='utf8'))
        # 升级前后可能保留不同的历史文件。比较清空输出后整站重建的结果。
        result['generated'] = result.pop('details')['after']
        result.pop('emptyBodyExtras')
        result.pop('phase', None)
        for step in ('edit', 'offline'):
            row = result['publish'][step]
            row['manualAliasEmpty'] = row.pop('manualAliasBytes') == 0
        return result

    official, current = load(OUT), load(CURRENT)
    differences = [k for k in official.keys() | current.keys() if official.get(k) != current.get(k)]
    if differences:
        raise AssertionError('与官方对照结果不符的项目为 ' + ', '.join(sorted(differences)))
    print('两份报告的栏目、页面、生成数量、动态菜单与发布结果一致')


def main():
    if not __debug__:
        raise RuntimeError('请启用断言')
    parser = argparse.ArgumentParser()
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument('--compare', action='store_true', help='只比较已有的两份报告')
    mode.add_argument('--current', action='store_true', help='检查本地构建的项目版')
    args = parser.parse_args()
    if args.compare:
        return compare()
    current = args.current
    output = CURRENT if current else OUT
    output.mkdir(exist_ok=True)
    (output / 'result.json').unlink(missing_ok=True)
    with tempfile.TemporaryDirectory(dir=ART, prefix='p6-') as tmp:
        if current:
            runtime = copy_runtime(Path(tmp))
            subprocess.run(['dotnet', MIGRATOR, '--auto-upgrade'], cwd=runtime,
                           check=True, timeout=240)
            verify(runtime, BUILD, output)
        else:
            verify(*prepare_official(Path(tmp), output), output)


if __name__ == '__main__':
    main()
