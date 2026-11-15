"""独立核对原站业务来源与各页面展示范围，防止推荐内容误入主列表。"""
import argparse
from collections import Counter
from hashlib import sha256
import json
from pathlib import Path
import re
import sqlite3
from bs4 import BeautifulSoup

CMS=Path(__file__).resolve().parents[2]
SOURCE=CMS.parent/'sg-longxin-html-en-only'


def normalize(value):
    return re.sub(r'\s+','',value or '').lower()


def card_titles(soup, selector):
    main=soup.select_one('main')
    result=[]
    for node in main.select(selector) if main else []:
        heading=node.select_one('h2,h3,h4,.news-card__title,.download-tab-card__title')
        result.append(heading.get_text(' ',strip=True) if heading else node.get_text(' ',strip=True))
    return result


def product_titles(soup):
    main=soup.select_one('main')
    return [node.get_text(' ',strip=True) for node in main.select('h2,h3,h4,.brxe-text-basic')
        if re.fullmatch(r'LX-[A-Za-z0-9]+(?:[-/][A-Za-z0-9]+)*',node.get_text(' ',strip=True))] if main else []


def check(runtime, output):
    pages={p.name:BeautifulSoup(p.read_text(encoding='utf8'),'html.parser') for p in SOURCE.glob('*.html')}
    expected={}
    detail_selectors={
        'products-lx-f16.html':'.product-details-section .brxe-uugmhj',
        'reduce-dross-inside-laser-cut-tubes.html':'.brxe-post-content',
        'customer-case-oval-tube-laser-cutting-furniture-lx-k12max.html':'.brxe-post-content',
        'news-lonx-global-tour-metalex-2026.html':'.brxe-post-content'}
    metalex_title=pages['news-lonx-global-tour-metalex-2026.html'].select_one('main h1').get_text(' ',strip=True)

    def add(kind, title, page, identity=None):
        identity=identity if identity is not None else normalize(title)
        key='business-'+kind+'-'+sha256(identity.encode()).hexdigest()[:16]
        item=expected.setdefault(key,{'kind':kind,'title':title,'origins':[]})
        if page not in item['origins']:item['origins'].append(page)

    product_pages=['tube-metal-laser-cutting-machine.html','sheet-metal-laser-cutting-machine.html',
        'sheet-and-tube-laser-cutting-machine.html','handheld-laser-welding-machine.html',
        'category-tube-metal-laser-cutting-machine-profile-laser-cutting-machines.html',
        '3d-tube-laser-cutting-machine.html','product.html','products-lx-f16.html']
    for page in product_pages:
        for title in product_titles(pages[page]):add('product',title,page,title.lower())
    fixed_recommendations={}
    for kind,selector,primary in [('news','.news-card','news.html'),('case','.product-customer-case-card','customer-cases.html')]:
        primary_titles={normalize(title) for title in card_titles(pages[primary],selector)}
        if kind=='news':primary_titles.add(normalize(metalex_title))
        for page,soup in pages.items():
            for title in card_titles(soup,selector):
                if normalize(title) in primary_titles:add(kind,title,page)
                else:
                    key='business-'+kind+'-'+sha256(normalize(title).encode()).hexdigest()[:16]
                    fixed_recommendations.setdefault(key,{'kind':kind,'title':title,'origins':[]})['origins'].append(page)
    text=(SOURCE/'sg-assets/sg-scripts/sg-blog-index.js').read_text(encoding='utf8')
    blogs=json.loads(text[text.index('{'):text.rfind('}')+1])['en-US']
    for blog in blogs:add('blog',blog['title'],'sg-assets/sg-scripts/sg-blog-index.js')
    for card in pages['download-center.html'].select('main .download-tab-card'):
        heading=card.select_one('h2,h3,h4,.download-tab-card__title')
        add('download',heading.get_text(' ',strip=True),'download-center.html',card.select_one('a[href$=".pdf"]')['href'])

    db=sqlite3.connect(runtime/'database.sqlite');db.row_factory=sqlite3.Row
    table=db.execute('select TableName from siteserver_Site').fetchone()[0]
    channels={row['Id']:json.loads(row['ExtendValues'] or '{}') for row in db.execute('select Id,ExtendValues from siteserver_Channel')}
    channel_kinds={id:next((v for k,v in fields.items() if k.lower()=='longxinbusinesskind'),'') for id,fields in channels.items()}
    rows=[dict(row) for row in db.execute('select Id,ChannelId,Source,Title from "'+table+'"')]
    db.close()
    imported=[row for row in rows if (row['Source'] or '').startswith('business-')]
    actual_keys={row['Source'] for row in imported}
    errors=[]
    if actual_keys != set(expected):errors.append({'missing':sorted(set(expected)-actual_keys),'extra':sorted(actual_keys-set(expected))})
    duplicate_keys=[key for key,count in Counter(row['Source'] for row in imported).items() if count>1]
    if duplicate_keys:errors.append({'duplicateKeys':duplicate_keys})
    for row in imported:
        if row['Source'] in expected and channel_kinds[row['ChannelId']]!=expected[row['Source']]['kind']:
            errors.append({'wrongChannel':row['Id']})

    comparisons=[]
    main_text_checks=[]
    selectors={'news':'.news-card','case':'.product-customer-case-card','download':'.download-tab-card'}
    for page,original in pages.items():
        current=BeautifulSoup((runtime/'wwwroot'/page).read_text(encoding='utf8'),'html.parser')
        # 旧详情与新增详情统一为原生文章；核对正文而非已移除的旧推荐、横幅和占位视频。
        if page in detail_selectors:
            before=original.select_one(detail_selectors[page]);after=current.select_one('main .post-content')
            texts=[]
            for node in [before,after]:
                soup=BeautifulSoup(str(node),'html.parser')
                for extra in soup.select('script,style'):extra.decompose()
                texts.append(normalize(soup.get_text()))
            match=before is not None and after is not None and texts[0]==texts[1]
            main_text_checks.append({'page':page,'bodyMatches':match,'nativeTemplate':after is not None})
            if not match:errors.append({'page':page,'detailBodyMismatch':True})
            continue
        for kind,selector in selectors.items():
            before=card_titles(original,selector);after=card_titles(current,selector)
            if page=='news.html' and kind=='news':before.append(metalex_title)
            if before or after:
                match=list(map(normalize,before))==list(map(normalize,after))
                comparisons.append({'page':page,'kind':kind,'original':len(before),'current':len(after),'matches':match})
                if not match:errors.append({'page':page,'kind':kind,'originalTitles':before,'currentTitles':after})
        before=product_titles(original);after=product_titles(current)
        if before or after:
            match=list(map(normalize,before))==list(map(normalize,after))
            comparisons.append({'page':page,'kind':'product','original':len(before),'current':len(after),'matches':match})
            if not match:errors.append({'page':page,'kind':'product','originalTitles':before,'currentTitles':after})
        # 博客在浏览器中按完整索引分页；视频兼容说明是迁移时明确替换的说明页。
        if page!='blog.html' and not page.startswith('reference-'):
            texts=[]
            text_current=BeautifulSoup(str(current),'html.parser')
            if page=='news.html':
                for card in text_current.select('main .news-card'):
                    if normalize(metalex_title) in normalize(card.get_text()):card.decompose()
            for soup in [original,text_current]:
                main=BeautifulSoup(str(soup.select_one('main')),'html.parser')
                for node in main.select('script,style'):node.decompose()
                texts.append(normalize(main.get_text()))
            match=texts[0]==texts[1]
            main_text_checks.append({'page':page,'matches':match})
            if not match:errors.append({'page':page,'mainTextMismatch':True})
    report={'sourceRecords':dict(Counter(x['kind'] for x in expected.values())),
        'databaseRecords':dict(Counter(channel_kinds[x['ChannelId']] for x in imported)),
        'originalMainLists':{'news':len(card_titles(pages['news.html'],'.news-card')),
            'case':len(card_titles(pages['customer-cases.html'],'.product-customer-case-card')),
            'download':len(card_titles(pages['download-center.html'],'.download-tab-card')),
            'blogIndex':len(blogs),'blogFirstPage':len(card_titles(pages['blog.html'],'.fr-article-card-alpha'))},
        'manualRecords':len(rows)-len(imported),'provenance':expected,'fixedRecommendations':fixed_recommendations,'comparisons':comparisons,
        'mainTextChecks':main_text_checks,'errors':errors}
    output.parent.mkdir(parents=True,exist_ok=True)
    output.write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf8')
    print(json.dumps({'sourceRecords':report['sourceRecords'],'comparisons':len(comparisons),'errors':len(errors)},ensure_ascii=False))
    return not errors


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('--runtime',type=Path,default=CMS/'artifacts/longxin-runtime')
    parser.add_argument('--output',type=Path,default=CMS/'artifacts/longxin-business-admin/scope-report.json')
    args=parser.parse_args()
    raise SystemExit(0 if check(args.runtime,args.output) else 1)
