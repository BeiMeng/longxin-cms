"""将本地快照转换为可重复导入的 CMS 内容清单，不修改源站。"""
import argparse
import hashlib
import json
import re
import shutil
from pathlib import Path
from bs4 import BeautifulSoup, NavigableString, Comment

ROOT = Path(__file__).resolve().parents[3]
CARD = '.slider-product-card, .related-product__card, .product-customer-case-card, .news-card, .fr-article-card-alpha, .fr-article-card-india, .download-tab-card, .ap-card'
SKIP = {'script', 'style', 'noscript', 'svg', 'path', 'title', 'option', 'textarea'}


def digest(value):
    return hashlib.sha256(value.encode()).hexdigest()[:20]


def build(source, output):
    output.mkdir(parents=True, exist_ok=True)
    pages, records, forms, missing, lists = [], {}, {}, [], {}
    details = {
        'products-lx-f16.html': 'LX-F16',
        'reduce-dross-inside-laser-cut-tubes.html': 'Why Does Dross Build Up Inside',
        'news-lonx-global-tour-metalex-2026.html': 'METALEX 2026',
        'customer-case-oval-tube-laser-cutting-furniture-lx-k12max.html': 'Oval Tube',
        'industry-tube-laser-furniture.html': 'Furniture',
    }
    blog_text = (source / 'sg-assets/sg-scripts/sg-blog-index.js').read_text(encoding='utf-8')
    blogs = json.loads(blog_text[blog_text.index('{'):blog_text.rfind('}') + 1])['en-US']

    def component(node, group, kind='block', stable=None):
        raw = str(node)
        key = stable or digest(group + raw)
        if key in records:
            node.replace_with(NavigableString('@@LX:' + key + '@@'))
            return key
        values, schema = {}, []
        counters = {}

        def field(value, prefix, label, input_type='TextArea'):
            counters[prefix] = counters.get(prefix, 0) + 1
            name = prefix if counters[prefix] == 1 else prefix + str(counters[prefix])
            values[name] = value
            schema.append({'name': name, 'label': label, 'type': input_type})
            return '{{lx:' + name + '}}'

        # 保留原有 DOM 和样式；可编辑字段只替换文字和资源属性。
        for child in list(node.descendants):
            if not isinstance(child, NavigableString) or isinstance(child, Comment):
                continue
            if not child.strip() or any(p.name in SKIP for p in child.parents):
                continue
            value = str(child)
            token = field(value, 'Title' if not counters.get('Title') else 'Text',
                          value.strip()[:55])
            child.replace_with(NavigableString(token))
        for el in [node] + list(node.find_all(True)):
            for attr in ['src', 'data-src', 'srcset', 'data-srcset', 'poster', 'data-cover', 'data-video', 'href']:
                value = el.get(attr)
                if not value or value.startswith(('#', 'javascript:')):
                    continue
                prefix = 'LinkUrl' if attr == 'href' else ('ImageUrl' if attr in ['src', 'data-src'] and el.name == 'img' else 'Media')
                el[attr] = field(value, prefix, attr + ': ' + value[:65],
                                 'Image' if prefix == 'ImageUrl' else 'TextArea')
        title = BeautifulSoup(raw, 'html.parser').get_text(' ', strip=True)[:120]
        records[key] = {'key': key, 'group': group, 'kind': kind,
                        'title': title or kind, 'markup': str(node), 'values': values, 'schema': schema}
        node.replace_with(NavigableString('@@LX:' + key + '@@'))
        return key

    for file in sorted(source.glob('*.html')):
        soup = BeautifulSoup(file.read_text(encoding='utf-8'), 'html.parser')
        if file.name.startswith('reference-'):
            soup = BeautifulSoup('<!doctype html><html lang="en-US"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Video unavailable</title></head><body><main><h1>Video unavailable</h1><p>The original video address is not included in this local archive.</p><a href="index.html">Home</a> · <a href="contact.html">Contact us</a></main></body></html>', 'html.parser')
        soup.html['lang'] = 'en-US'
        for el in list(soup.select('.trp-language-switcher, #tp-language, [data-sg-lang], script[src*="trp-"], link[href*="trp-"]')):
            el.decompose()
        for script in soup.select('script[src*="sg-local.js"]'):
            script.attrs.pop('data-sg-chat', None)
        for script in soup.select('script[src*="sg-blog-index.js"], script[src*="sg-blog-filters.js"]'):
            script.decompose()
        # 删除快照中无后端可执行的过滤器，交给本地脚本处理。
        for el in soup.select('a[href]'):
            href, text = el['href'].split('?')[0], el.get_text(' ', strip=True)
            if href in details and not re.search(re.escape(details[href]), text, re.I):
                # 只有明确对应详情的标题、型号及通用导航才可链接详情。
                generic = not text or text.lower() in {'view details', 'read more', 'learn more', 'view more', 'details'}
                parent_text = el.parent.get_text(' ', strip=True) if generic else text
                if not re.search(re.escape(details[href]), parent_text, re.I):
                    missing.append({'page': file.name, 'title': text or parent_text[:120], 'oldLink': el['href']})
                    del el['href']
                    el['data-lx-incomplete'] = 'true'
                    el['aria-disabled'] = 'true'
        for n, form in enumerate(soup.select('form')):
            if form.get('method', '').lower() != 'post':
                continue
            old = form.get('data-form_id') or ('contact' if form.select_one('textarea') else 'subscribe')
            form_key = 'Longxin-' + old
            form['data-lx-form'] = form_key
            # 相同弹窗可能多次出现，事件处理使用元素本身而不依赖重复 ID。
            fields = []
            for el in form.select('input[name],select[name],textarea[name]'):
                name = el['name']
                if name.startswith('_') or name.startswith('item_') or name.startswith('user_'):
                    continue
                if el.get('type') in ['hidden', 'submit']:
                    continue
                label = form.find('label', attrs={'for': el.get('id')})
                fields.append({'name': name, 'label': label.get_text(' ', strip=True) if label else name,
                               'required': el.has_attr('required') or el.get('aria-required') == 'true',
                               'type': el.get('type', 'text'),
                               'options': [o.get('value', o.text) for o in el.select('option') if o.get('value', o.text)]})
            form_names = {
                'Longxin-3': ('通用联系咨询', '网站通用联系弹窗中的咨询留言'),
                'Longxin-6': ('产品目录申请', '申请产品目录并提交意向机型及联系方式'),
                'Longxin-11': ('需求咨询', 'Tell Us What You Need 弹窗中的需求留言'),
                'Longxin-9': ('激光焊接机询价', '提交焊接材料、厚度及设备询价需求'),
                'Longxin-7': ('管材切割机选型询价', '按管材材质、直径和长度提交选型询价需求'),
                'Longxin-contact': ('常见问题咨询', 'FAQ 页面中的进一步咨询留言'),
                'Longxin-subscribe': ('博客邮件订阅', '博客文章页面的邮件订阅意向'),
                'Longxin-12': ('板材切割机选型询价', '按板材材质、厚度和工作幅面提交选型询价需求'),
            }
            title, description = form_names.get(form_key, (form_key, ''))
            existing = forms.setdefault(form_key, {'key': form_key, 'title': title,
                                                    'description': description, 'fields': []})
            for item in fields:
                if not any(x['name'] == item['name'] for x in existing['fields']):
                    existing['fields'].append(item)
        # 卡片优先作为结构化记录，其他正文按语义元素拆分。
        parents = {}
        for card in list(soup.select(CARD)):
            if card.parent is not None and not card.find_parent(class_=lambda c: c and any(x in c for x in ['slider-product-card', 'news-card'])):
                parent = card.parent
                parent_key = str(id(parent))
                if parent_key not in parents:
                    parents[parent_key] = {'parent': parent, 'group': file.stem + '--list-' + str(len(parents) + 1), 'keys': []}
                group = parents[parent_key]
                group['keys'].append(component(card, group['group'], 'card'))
        for group in parents.values():
            if len(group['keys']) < 2:
                continue
            lists[group['group']] = group['keys']
            parent = group['parent']
            first = True
            for text in list(parent.children):
                if isinstance(text, NavigableString) and str(text).startswith('@@LX:'):
                    if first:
                        text.replace_with(NavigableString('@@LIST:' + group['group'] + '@@'))
                        first = False
                    else:
                        text.extract()
        for el in list(soup.select('h1,h2,h3,h4,p,li,th,td,figcaption,.brxe-text-basic,.brxe-text')):
            if el.parent is None or el.find_parent(['script', 'style', 'svg', 'noscript', 'form']):
                continue
            if '@@LX:' in str(el) or not el.get_text(strip=True):
                continue
            # 包含复杂嵌套的容器由更小的元素负责，避免破坏布局。
            if el.select_one('h1,h2,h3,p,li,table,form'):
                continue
            common = el.find_parent(['header', 'footer'])
            component(el, 'shared' if common else file.stem, 'text')
        for el in list(soup.select('img,video,source,a[href],button,.youtube-lite-video')):
            if el.parent is None or el.find_parent(['script','svg','noscript','form']):
                continue
            if '@@LX:' in str(el):
                continue
            if el.name in ['a','button'] and (el.select_one('div,section,ul,svg') or not el.get_text(strip=True)):
                continue
            common = el.find_parent(['header', 'footer'])
            component(el, 'shared' if common else file.stem, 'media' if el.name in ['img','video','source'] else 'link')
        # 共享页头页脚由模板包含，内容记录也共享。
        for tag in ['header', 'footer']:
            el = soup.find(tag)
            if el:
                name = tag + '-' + digest(str(el)) + '.html'
                include = output / 'includes' / name
                include.parent.mkdir(exist_ok=True)
                include.write_text(str(el), encoding='utf-8')
                el.replace_with(NavigableString('@@INCLUDE:' + name + '@@'))
        extra = soup.new_tag('script', src='sg-assets/longxin.js', defer='')
        soup.body.append(extra)
        css = soup.new_tag('link', rel='stylesheet', href='sg-assets/longxin.css')
        soup.head.append(css)
        page = str(soup)
        (output / 'pages').mkdir(exist_ok=True)
        (output / 'pages' / file.name).write_text(page, encoding='utf-8')
        title = soup.title.get_text() if soup.title else file.stem
        pages.append({'file': file.name, 'title': title})
        description = soup.find('meta', attrs={'name':'description'})
        keywords = soup.find('meta', attrs={'name':'keywords'})
        records['seo-'+file.stem] = {'key':'seo-'+file.stem, 'group':'seo', 'kind':'seo',
            'title':title, 'markup':'', 'schema':[], 'values':{'Title':title,
            'Summary':description.get('content','') if description else '',
            'LongxinKeywords':keywords.get('content','') if keywords else ''}}
    for i, blog in enumerate(blogs):
        complete = blog['title'].startswith('Why Does Dross')
        key = 'blog-' + digest(blog['title'])
        records[key] = {'key': key, 'group': 'blog-catalog', 'kind': 'blog', 'title': blog['title'],
                        'markup': '', 'schema': [], 'values': {'Title': blog['title'], 'ImageUrl': blog.get('image', ''),
                        'LinkUrl': blog['href'] if complete else '', 'Summary': '', 'LongxinHasDetail': complete,
                        'LongxinTags': ','.join(blog.get('tags', []))}}
    manifest = {'version': 1, 'source': str(source.resolve()), 'pages': pages, 'records': list(records.values()),
                'forms': list(forms.values()), 'missingDetails': missing, 'lists': lists,
                'assets': [{'path': str(p.relative_to(source)).replace('\\','/'), 'bytes': p.stat().st_size}
                           for p in sorted((source/'sg-assets').rglob('*')) if p.is_file()]}
    (output/'manifest.json').write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding='utf-8')
    print(json.dumps({'pages': len(pages), 'records': len(records), 'forms': len(forms),
                      'assets': len(manifest['assets']), 'incompleteLinks': len(missing)}, ensure_ascii=False))


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--source', type=Path, default=ROOT/'sg-longxin-html-en-only')
    parser.add_argument('--output', type=Path, default=ROOT/'cms/artifacts/longxin')
    args = parser.parse_args()
    from business import build_business
    build_business(args.source, args.output, build)
