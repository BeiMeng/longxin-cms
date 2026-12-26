"""只在版本 12 的一次性副本测试升级保护、发布竞态、排序、删除和重启补偿。"""
import sqlite3
import subprocess
import tempfile
import time
from contextlib import closing
from pathlib import Path

from bs4 import BeautifulSoup
from native_editor_audit import BUILD, MIGRATOR, PAGES, verify_bindings, wait_for_generation
from native_menu_audit import check_pages, menu
from native_news_check import ART, copy_runtime, server


def run():
    if not __debug__:
        raise RuntimeError('请启用断言')
    with tempfile.TemporaryDirectory(dir=ART, prefix='plugin-') as folder:
        root = Path(folder)
        runtime = copy_runtime(root, ART / 'longxin-v12/runtime')
        www = runtime / 'wwwroot'
        marker = www / 'sitefiles/.longxin-publishing/1.pending'
        command = ['dotnet', MIGRATOR, '--auto-upgrade']
        with closing(sqlite3.connect(runtime / 'database.sqlite')) as db:
            table, = db.execute('select TableName from siteserver_Site where Id=1').fetchone()
            assert table.isidentifier()
            channels = {key[12:]: cid for key, cid in db.execute(
                "select IndexName,Id from siteserver_Channel where IndexName like 'lx-business-%'")}
            product = channels['product']
            display, = db.execute("select Id from siteserver_Channel where IndexName='lonx-display-tube'").fetchone()
            item, = db.execute(f"select Id from {table} where Title='LX-F16'").fetchone()
            for target in (display, -display):
                db.execute(f'update {table} set ChannelId=? where Id=?', (target, item))
                db.commit()
                failed = subprocess.run(command, cwd=runtime, capture_output=True, timeout=60)
                assert failed.returncode and '回收站记录' in failed.stderr.decode('utf8'), failed.stderr
                assert db.execute("select count(*) from siteserver_Channel where IndexName like 'lonx-display-%'").fetchone() == (7,)
            db.execute(f'update {table} set ChannelId=? where Id=?', (product, item))
            db.commit()
            rows = db.execute(f'select * from {table} order by Id').fetchall()
            for _ in range(2):
                subprocess.run(command, cwd=runtime, check=True, timeout=240)
                verify_bindings(db, channels)
                check_pages(db, www)
                assert rows == db.execute(f'select * from {table} order by Id').fetchall()
            print('版本 12 升级、重复执行、内容和回收站保护通过', flush=True)
            editor = f'cms/editor?siteId=1&channelId={product}&contentId={item}'
            detail = www / f'longxin-{item}.html'
            tube = www / PAGES['product']

            def save(api, title, checked):
                data = api(editor)
                content = data['content']
                content.update(title=title, checked=checked,
                               checkedLevel=data['site']['checkContentLevel'] if checked else -1)
                assert api('cms/editor/actions/update', dict(siteId=1, channelId=product,
                           contentId=item, content=content, linkTo=data['linkTo'], translates=[],
                           isScheduled=False), data['csrfToken'])['value']

            def visible(title):
                for path in (tube, www / 'product.html'):
                    card = BeautifulSoup(path.read_bytes(), 'html.parser').select_one(f'main #lx-model-{item}')
                    assert (title in card.get_text()) if title else card is None
                assert [x[1] for x in menu(www) if x[0] == str(item)] == ([title]*2 if title else [])
                assert not marker.exists()
                assert detail.exists() == bool(title)
                if title:
                    assert title in detail.read_text(encoding='utf8')

            with server(runtime, BUILD, 'first', root) as api:
                save(api, 'F16-A', True)
                time.sleep(.6)
                save(api, 'F16-B', True)
                save(api, 'F16-C', False)
                wait_for_generation(api)
                visible(None)
                save(api, 'F16-D', True)
                assert marker.is_file()
            with server(runtime, BUILD, 'second', root) as api:
                wait_for_generation(api)
                visible('F16-D')
                print('连续改名下线、复审中断及重启恢复通过', flush=True)
                before = menu(www)
                assert api('cms/contents/contents/actions/order', dict(siteId=1, channelId=product,
                           contentId=item, isUp=True, rows=1), api(editor)['csrfToken'])['value']
                wait_for_generation(api)
                assert menu(www) != before
                visible('F16-D')
                template = www / 'Template' / ('longxin-' + tube.name)
                backup = template.read_bytes()
                template.write_bytes(b'')
                save(api, 'F16-Retry', True)
                for _ in range(240):
                    if '次失败' in (root / 'second.log').read_text(encoding='utf8', errors='replace'):
                        break
                    time.sleep(.25)
                else:
                    raise AssertionError('没有记录生成失败')
                template.write_bytes(backup)
                wait_for_generation(api)
                visible('F16-Retry')
                name = api('cms/contents/contents/actions/saveIds', dict(siteId=1,
                           channelContentIds=[dict(channelId=product, id=item)]), api(editor)['csrfToken'])['value']
                assert api('cms/contents/contentsLayerDelete', dict(siteId=1,
                           fileName=name, isRetainFiles=False), api(editor)['csrfToken'])['value']
                wait_for_generation(api)
                visible(None)
                print('排序、临时模板故障重试、删除通过', flush=True)


if __name__ == '__main__':
    run()
