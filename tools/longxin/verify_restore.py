"""核对独立恢复库的业务结构、表单隔离及固定页面文本。"""
import json
import sqlite3
from pathlib import Path
from bs4 import BeautifulSoup

CMS=Path(__file__).resolve().parents[2]
RUNTIME=CMS/'artifacts/longxin-unified-details/restore-runtime'
LIVE=CMS/'artifacts/longxin-runtime'

if __name__=='__main__':
    db=sqlite3.connect(RUNTIME/'database.sqlite')
    table=db.execute('select TableName from siteserver_Site').fetchone()[0]
    channels=db.execute("select Id,ChannelName from siteserver_Channel where IndexName like 'lx-business-%' order by Taxis").fetchall()
    assert [name for _,name in channels]==['产品','新闻','博客','客户案例','下载资料']
    counts=[db.execute(f'select count(*) from "{table}" where ChannelId=? and Source like ?', (id,'business-%')).fetchone()[0] for id,_ in channels]
    assert counts==[44,12,90,12,5],counts
    assert db.execute('select count(*) from siteserver_Form').fetchone()[0]==8
    assert db.execute('select count(*) from siteserver_FormData').fetchone()[0]==0
    manifest=json.loads((CMS/'artifacts/longxin/manifest.json').read_text(encoding='utf8'))
    for page in manifest['pages']:
        file=page['file']
        bodies=[]
        for root in [LIVE,RUNTIME]:
            soup=BeautifulSoup((root/'wwwroot'/file).read_text(encoding='utf8'),'html.parser')
            for script in soup.select('script,style'):script.decompose()
            bodies.append(soup.select_one('main').get_text(' ',strip=True))
        assert bodies[0]==bodies[1],file
    print('恢复验证通过：5 类、163 条业务内容、8 类空表单及 30 页正文与主站一致。')
