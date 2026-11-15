"""业务内容入库，固定页面文字与布局编译为普通 HTML 模板。"""
import html
import json
import re
import sqlite3
from pathlib import Path
from bs4 import BeautifulSoup, NavigableString


def normalized(value):
    return re.sub(r'\s+', '', value or '').lower()


def build_business(source, output, legacy_build):
    legacy = output/'legacy-source'
    legacy_build(source, legacy)
    old = json.loads((legacy/'manifest.json').read_text(encoding='utf-8'))
    records = {r['key']:r for r in old['records']}
    existing_business = {}
    # 首次收敛时保留后台已经修改过的文案；后续运行不重新创建旧配置记录。
    database = output.parent/'longxin-runtime/database.sqlite'
    if database.exists():
        db = sqlite3.connect('file:'+database.resolve().as_posix()+'?mode=ro', uri=True)
        db.row_factory = sqlite3.Row
        site = db.execute('select TableName from siteserver_Site limit 1').fetchone()
        if site:
            for row in db.execute('select * from "'+site['TableName'].replace('"','""')+'"'):
                if (row['Source'] or '').startswith('business-'):
                    existing_business[row['Source']] = {k.lower():v for k,v in
                        {**dict(row), **json.loads(row['ExtendValues'] or '{}')}.items()}
                r = records.get(row['Source'])
                if not r: continue
                values = {**dict(row), **json.loads(row['ExtendValues'] or '{}')}
                lower = {k.lower():v for k,v in values.items()}
                for key in r['values']:
                    if key.lower() in lower: r['values'][key] = lower[key.lower()]
                r['legacyId'] = row['Id']
                r['existingDetail'] = lower.get('longxindetail','')
        db.close()

    def render(r):
        return re.sub(r'\{\{lx:(\w+)\}\}', lambda m:html.escape(str(r['values'].get(m[1]) or ''),quote=True),r['markup'])

    frozen = {}
    for page in old['pages']:
        text = (legacy/'pages'/page['file']).read_text(encoding='utf-8')
        text = re.sub(r'@@INCLUDE:([\w-]+\.html)@@',lambda m:(legacy/'includes'/m[1]).read_text(encoding='utf-8'),text)
        text = re.sub(r'@@LIST:([\w-]+)@@',lambda m:''.join(render(r) for r in records.values() if r['group']==m[1]),text)
        text = re.sub(r'@@LX:([\w-]+)@@',lambda m:render(records[m[1]]),text)
        frozen[page['file']] = BeautifulSoup(text,'html.parser')

    entities, aliases, slots = {}, {}, {}
    kinds = ['product','news','blog','case','download']
    def add(kind, identity, values, legacy_record=None):
        from hashlib import sha256
        key = 'business-'+kind+'-'+sha256(identity.encode()).hexdigest()[:16]
        if key not in entities:
            entities[key] = {'key':key,'group':kind,'kind':kind,'title':values.get('Title',''),
                             'markup':values.get('Body',''),'values':values}
            if legacy_record and legacy_record.get('legacyId'):entities[key]['legacyId']=legacy_record['legacyId']
        return key

    # 产品按型号合并。先读取真实产品卡片，再补充板材、焊接等页面中的产品。
    model_re = re.compile(r'^LX-[A-Za-z0-9]+(?:[-/][A-Za-z0-9]+)*$')
    product_pages = ['tube-metal-laser-cutting-machine.html','sheet-metal-laser-cutting-machine.html',
                     'sheet-and-tube-laser-cutting-machine.html','handheld-laser-welding-machine.html',
                     'category-tube-metal-laser-cutting-machine-profile-laser-cutting-machines.html',
                     '3d-tube-laser-cutting-machine.html','product.html','products-lx-f16.html']
    product_nodes = []
    for page in product_pages:
        main = frozen[page].select_one('main')
        for el in list(main.select('h2,h3,h4,.brxe-text-basic')):
            model = el.get_text(' ',strip=True)
            if not model_re.fullmatch(model):continue
            preferred=el.find_parent(class_='slider-product-card') or el.find_parent(class_='related-product__card')
            candidate = preferred or el
            for parent in ([] if preferred else el.parents):
                if parent==main:break
                codes = set(model_re.findall(parent.get_text(' ',strip=True)))
                text = parent.get_text(' ',strip=True)
                found = set(re.findall(r'LX-[A-Za-z0-9]+(?:[-/][A-Za-z0-9]+)*',text))
                if parent.select_one('img') and len(found)==1 and len(text)<1600:
                    candidate = parent
                    break
            image = candidate.select_one('img')
            image_url = image.get('data-src',image.get('src','')) if image else ''
            ranges = [x.get_text(' ',strip=True) for x in candidate.select('.product-grid__text')]
            category = ('sheet' if page.startswith('sheet-metal') else 'combined' if page.startswith('sheet-and') else
                        'welding' if page.startswith('handheld') else 'profile' if page.startswith('category-') else 'tube')
            if model in ['LX-A12PROMAX','LX-V3','LX-C30','LX-S6MAX']:category='sheet'
            if model in ['LX-H100','LX-H45','LX-H65','LX-K51']:category='profile'
            if model in ['LX-G3T6','LX-G4T6','LX-G6ProT6','LX-G6T6']:category='combined'
            title = candidate.select_one('.product-grid__model')
            values = {'Title':model,'ImageUrl':image_url,'Body':'','Summary':'',
                      'LongxinRange':ranges[0] if ranges else '', 'LongxinRange2':ranges[1] if len(ranges)>1 else '',
                      'LongxinCategory':category, 'LongxinDetailFile':'', 'VideoUrl':'','FileUrl':''}
            legacy_record = next((r for r in records.values() if r['values'].get('Title','').strip()==model and r['kind']=='card'),None)
            key = add('product',model.lower(),values,legacy_record)
            if category!='tube':entities[key]['values']['LongxinCategory']=category
            aliases[normalized(model)] = key
            if candidate!=el and image:product_nodes.append((page,candidate,key))

    # 新闻、案例和博客各保存一条业务记录，重复展示通过模板引用。
    for r in records.values():
        kind = ('blog' if r['group']=='blog-catalog' else 'news' if 'news-card' in r['markup'] else
                'case' if 'product-customer-case-card' in r['markup'] else None)
        if not kind:continue
        title = r['values'].get('Title',r['title']).strip()
        date=r['values'].get('Text','') if kind=='news' else ''
        summary=date if date and not re.match(r'^\d{1,4}[-/]\d{1,2}[-/]\d{1,4}$',date.strip()) else ''
        if summary:date=''
        key = add(kind,normalized(title),{'Title':title,'ImageUrl':r['values'].get('ImageUrl',''),
                  'Summary':summary,'Body':r.get('existingDetail',''),'LongxinDetailFile':'',
                  'LongxinTags':r['values'].get('LongxinTags',''),'AddDate':date},r)
        aliases[normalized(title)] = key

    # 后台只保留原新闻、案例主列表；其他页面独有的推荐内容固化为 HTML。
    fixed_entities = {}
    metalex_title = frozen['news-lonx-global-tour-metalex-2026.html'].select_one('main h1').get_text(' ', strip=True)
    for kind, page, selector in [('news','news.html','.news-card'),
                                  ('case','customer-cases.html','.product-customer-case-card')]:
        primary_titles = set()
        for card in frozen[page].select('main '+selector):
            heading = card.select_one('h2,h3,h4,.news-card__title')
            primary_titles.add(normalized(heading.get_text(' ',strip=True) if heading else card.get_text(' ',strip=True)))
        if kind == 'news':primary_titles.add(normalized(metalex_title))
        for key, entity in list(entities.items()):
            if entity['kind']==kind and normalized(entity['values']['Title']) not in primary_titles:
                fixed_entities[key]=entities.pop(key)
    # 固化时保留这些记录已经通过后台修改过的文字和图片。
    for soup in frozen.values():
        for card in soup.select('main .news-card,main .product-customer-case-card'):
            heading=card.select_one('h2,h3,h4,.news-card__title')
            title=heading.get_text(' ',strip=True) if heading else card.get_text(' ',strip=True)
            key=aliases.get(normalized(title))
            if key not in fixed_entities or key not in existing_business:continue
            baseline=fixed_entities[key]['values'];current=existing_business[key]
            if current.get('title') and current['title']!=baseline['Title']:
                for text in list(card.find_all(string=True)):
                    if normalized(str(text))==normalized(baseline['Title']):text.replace_with(current['title'])
            if current.get('imageurl','')!=baseline.get('ImageUrl',''):
                for image in card.select('img'):
                    image['src']=(current.get('imageurl') or '').removeprefix('@/')
                    if image.has_attr('data-src'):image['data-src']=image['src']
                    image.attrs.pop('srcset',None);image.attrs.pop('data-srcset',None)

    # 收集原有完整详情；固定页头、CTA、推荐布局留在模板中。
    details = [
        ('product','products-lx-f16.html','lx-f16','.product-details-section .brxe-uugmhj'),
        ('blog','reduce-dross-inside-laser-cut-tubes.html','', '.brxe-post-content'),
        ('news','news-lonx-global-tour-metalex-2026.html','', '.brxe-post-content'),
        ('case','customer-case-oval-tube-laser-cutting-furniture-lx-k12max.html','', '.brxe-post-content')]
    detail_keys = {}
    for kind,page,identity,selector in details:
        soup=frozen[page];heading=soup.select_one('main h1');node=soup.select_one('main '+selector)
        if not heading or not node:continue
        key=aliases.get(normalized(identity or heading.get_text(' ',strip=True)))
        if key in fixed_entities:
            current=existing_business.get(key,{})
            if current.get('body'):
                node.clear();node.append(BeautifulSoup(current['body'],'html.parser'))
            if current.get('title') and current['title']!=fixed_entities[key]['values']['Title']:
                heading.string=current['title']
            continue
        if not key:
            key=add(kind,normalized(heading.get_text(' ',strip=True)),{'Title':heading.get_text(' ',strip=True),
                    'ImageUrl':'','Body':'','Summary':'','LongxinDetailFile':''})
            aliases[normalized(heading.get_text(' ',strip=True))]=key
        entity=entities[key]
        entity['values']['Body']=entity['values'].get('Body') or node.decode_contents()
        entity['markup']=entity['values']['Body']
        entity['values']['LongxinDetailFile']=page
        if kind=='product':
            entity['values']['SubTitle']=heading.get_text(' ',strip=True)
            video=soup.select_one('video[src]');entity['values']['VideoUrl']=video['src'] if video else ''
            attachment=soup.select_one('main a[href$=".pdf"]')
            if attachment:entity['values']['FileUrl']=attachment['href']
        node.clear();node.append(NavigableString('@@BODY:'+key+'@@'))
        detail_keys[page]=key

    # 原来仅在首页固定推荐中出现的完整新闻也作为普通内容管理，并进入新闻主列表。
    from copy import deepcopy
    news_cards = frozen['news.html'].select('main .news-card')
    if news_cards:
        card = deepcopy(news_cards[-1])
        heading = card.select_one('h2,h3,h4,.news-card__title')
        heading.clear();heading.append(metalex_title)
        key = aliases[normalized(metalex_title)]
        image = card.select_one('img')
        if image:
            image['src'] = entities[key]['values']['ImageUrl']
            image.attrs.pop('srcset',None);image.attrs.pop('data-srcset',None)
            if image.has_attr('data-src'):image['data-src']=image['src']
        news_cards[-1].insert_after(card)

    for r in records.values():
        if 'download-tab-card' not in r['markup']:continue
        file=next((v for v in r['values'].values() if isinstance(v,str) and v.endswith('.pdf')),'')
        if not file:continue
        key=add('download',file,{'Title':r['values'].get('Title','').strip(),'ImageUrl':r['values'].get('ImageUrl',''),
                 'FileUrl':file,'Summary':'','Body':'','LongxinCategory':'sheet' if r['group'].endswith('list-1') else 'catalog'},r)
        aliases[file]=key
    # 资源目录中的 PDF 不等于下载中心条目。只导入原下载卡片，文件仍完整复制。
    from hashlib import sha256
    excluded_downloads=['business-download-'+sha256(file.relative_to(source).as_posix().encode()).hexdigest()[:16]
                        for file in sorted((source/'sg-assets').rglob('*.pdf'))
                        if file.relative_to(source).as_posix() not in aliases]

    def slot(node,key,mode='entry',kind=None,category='',keys=None,primary=False):
        from hashlib import sha256
        original=str(node)
        name=sha256((original+mode+str(len(slots))).encode()).hexdigest()[:16]
        preview=BeautifulSoup(original,'html.parser');image=preview.select_one('img');images=[]
        if image:
            for attr in ['src','data-src','srcset','data-srcset']:
                images.extend(v.strip().split()[0] for v in image.get(attr,'').split(',') if v.strip())
        slots[name]={'html':original,'key':key,'kind':kind or entities[key]['kind'],'images':images,'page':page,
                     'baseline':dict(entities[key]['values']),'mode':mode,'category':category,
                     'keys':keys or [key],'primary':primary}
        node.replace_with(NavigableString('@@BUSINESS:'+name+'@@'))
        return name

    # 先绑定全部业务卡片，正文段落、公司信息、导航、页脚已成为普通固定 HTML。
    from collections import defaultdict
    for page,soup in frozen.items():
        main=soup.select_one('main')
        if not main:continue
        selectors=[('.news-card','news'),('.product-customer-case-card','case'),
                   ('.fr-article-card-alpha','blog'),('.fr-article-card-india','blog'),('.download-tab-card','download')]
        for selector,kind in selectors:
            grouped=defaultdict(list)
            for node in list(main.select(selector)):
                heading=node.select_one('h2,h3,h4,.news-card__title,.fr-article-card-alpha__title,.fr-article-card-india__heading,.download-tab-card__title')
                title=heading.get_text(' ',strip=True) if heading else node.get_text(' ',strip=True)
                key=aliases.get(normalized(title))
                if kind=='download':
                    link=node.select_one('a[href$=".pdf"]');key=aliases.get(link['href']) if link else None
                if not key or key not in entities:continue
                if page=='index.html' and kind=='news':
                    slot(node,key);continue
                # 轮播项目保留 slide 外壳，列表项目可直接由相同模板循环。
                if 'splide__slide' in node.parent.get('class',[]):
                    slot(node,key);continue
                grouped[id(node.parent)].append((node,key))
            for items in grouped.values():
                keys=[k for _,k in items]
                primary=(page=='news.html' and len(items)>2 or page=='customer-cases.html' or page=='blog.html' or kind=='download')
                category=entities[keys[0]]['values'].get('LongxinCategory','') if kind=='download' else ''
                variants={}
                for node,key in items:
                    image=node.select_one('img');images=[]
                    if image:
                        for attr in ['src','data-src','srcset','data-srcset']:
                            images.extend(v.strip().split()[0] for v in image.get(attr,'').split(',') if v.strip())
                    variants[key]={'html':str(node),'key':key,'kind':kind,'images':images,
                                   'baseline':dict(entities[key]['values'])}
                name=slot(items[0][0],keys[0],'list',kind,category,keys,primary)
                slots[name]['variants']=variants
                for node,_ in items[1:]:node.extract()
        # 产品卡片按型号共用数据库记录，图片和参数在一处维护。
        for product_page,node,key in product_nodes:
            if product_page==page and node.parent is not None:
                slot(node,key)
        if page=='tube-metal-laser-cutting-machine.html':
            target=main.select_one('.product-card-slider .splide__list')
            if target:target.append(NavigableString('@@NEWPRODUCTS:tube@@'))
        elif page=='product.html':
            main.append(NavigableString('@@NEWPRODUCTS:all@@'))
        else:
            extra={'sheet-metal-laser-cutting-machine.html':'sheet','sheet-and-tube-laser-cutting-machine.html':'combined',
                   'handheld-laser-welding-machine.html':'welding',
                   'category-tube-metal-laser-cutting-machine-profile-laser-cutting-machines.html':'profile'}.get(page)
            if extra:main.append(NavigableString('@@NEWPRODUCTS:'+extra+'@@'))
        # 其他页面重复出现的已知产品卡片。
        for node in list(main.select('.slider-product-card,.related-product__card')):
            model=re.search(r'LX-[A-Za-z0-9]+(?:[-/][A-Za-z0-9]+)*',node.get_text(' ',strip=True))
            if model and normalized(model[0]) in aliases:slot(node,aliases[normalized(model[0])])

    output.mkdir(exist_ok=True,parents=True);(output/'business-pages').mkdir(exist_ok=True)
    for page,soup in frozen.items():
        text=str(soup)
        assert '@@LX:' not in text and '@@LIST:' not in text
        (output/'business-pages'/page).write_text(text,encoding='utf-8')
    manifest={**{k:old[k] for k in ['source','pages','forms','assets','missingDetails']},'version':2,
              'unifiedDetails':True,
              'records':list(entities.values()),'slots':slots,'details':detail_keys,
              'baseline':{key:dict(e['values']) for key,e in entities.items()},'legacyKeys':list(records),
              'excludedDownloads':excluded_downloads,'fixedRecommendations':list(fixed_entities)}
    # 发布目录只保存模板绑定，不重复保存导入数据、数据库迁移标识或完整正文。
    for binding in slots.values():
        binding['baseline'].pop('Body',None)
        for variant in binding.get('variants',{}).values():variant['baseline'].pop('Body',None)
    runtime={'version':2,'slots':slots,'details':detail_keys,
             'baseline':{key:{k:v for k,v in e['values'].items() if k!='Body'} for key,e in entities.items()}}
    (output/'business.json').write_text(json.dumps(runtime,ensure_ascii=False,indent=2),encoding='utf-8')
    (output/'manifest.json').write_text(json.dumps(manifest,ensure_ascii=False,indent=2),encoding='utf-8')
    print(json.dumps({'version':2,'businessRecords':{k:sum(e['kind']==k for e in entities.values()) for k in kinds},
                      'fixedPages':len(frozen),'databaseFragments':0},ensure_ascii=False))
