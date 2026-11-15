/* CMS 交互适配：不依赖原 WordPress 后端。 */
(() => {
  'use strict';
  const config = JSON.parse(document.getElementById('longxin-data')?.textContent || '{}');
  const formStatus = (form, text, error = false) => {
    let node = form.querySelector('.lx-form-status');
    if (!node) {
      node = document.createElement('p');
      node.className = 'lx-form-status';
      node.setAttribute('role', 'status');
      form.append(node);
    }
    node.dataset.error = String(error);
    node.textContent = text;
  };
  document.addEventListener('click', event => {
    const trigger = event.target.closest('a,button');
    if (!trigger || !/quote|inquiry/i.test(trigger.textContent)) return;
    const card = trigger.closest('.slider-product-card,.related-product__card,.product-customer-case-card');
    const product = card?.textContent.match(/LX-[A-Z0-9-]+/i)?.[0];
    if (product) document.querySelectorAll('form[data-lx-form]').forEach(form => { form.dataset.product = product; });
  }, true);
  // 捕获阶段拦截旧表单事件，禁止旧后端请求。
  window.addEventListener('submit', async event => {
    const form = event.target.closest('form[data-lx-form]');
    if (!form) return;
    event.preventDefault();
    event.stopImmediatePropagation();
    if (form.dataset.submitting) return;
    const required = [...form.querySelectorAll('[required],[aria-required="true"]')]
      .find(field => !field.disabled && !field.value?.trim());
    if (required) {
      formStatus(form, 'Please complete the required fields.', true);
      const step = required.closest('.fluentform-step');
      if (step) {
        form.querySelectorAll('.fluentform-step').forEach(el => { el.style.display = el === step ? 'block' : 'none'; });
      }
      required.focus();
      return;
    }
    if (!form.reportValidity()) return;
    const fields = {};
    for (const [name, value] of new FormData(form)) {
      if (typeof value !== 'string' || /^_|^item_|^user_|initial_query_string/.test(name)) continue;
      fields[name] = value;
    }
    fields.SourcePage = location.pathname;
    fields.Product = form.dataset.product || document.querySelector('h1')?.textContent.trim() || '';
    fields.RequestId = form.dataset.requestId ||= crypto.randomUUID();
    fields.Website = '';
    form.dataset.submitting = 'true';
    const buttons = [...form.querySelectorAll('[type="submit"]')];
    buttons.forEach(button => { button.disabled = true; });
    formStatus(form, 'Sending…');
    try {
      const response = await fetch('/api/v1/forms?siteId=' + config.siteId + '&formName=' + encodeURIComponent(form.dataset.lxForm), {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(fields)
      });
      const result = await response.json();
      if (!response.ok) throw new Error(result.message || result.error || 'Could not send your request. Please try again.');
      formStatus(form, 'Thank you. Your request has been received.');
      form.reset();
      delete form.dataset.requestId;
    } catch (error) {
      formStatus(form, error.message, true);
    } finally {
      delete form.dataset.submitting;
      buttons.forEach(button => { button.disabled = false; });
    }
  }, true);

  // 多步骤按钮使用原 DOM，在没有 Fluent Forms 后端时也可用。
  document.addEventListener('click', event => {
    const button = event.target.closest('form[data-lx-form] [data-action]');
    if (!button) return;
    const form = button.closest('form');
    const steps = [...form.querySelectorAll('.fluentform-step')];
    const current = button.closest('.fluentform-step');
    const index = steps.indexOf(current);
    if (index < 0) return;
    event.preventDefault();
    event.stopImmediatePropagation();
    const next = button.dataset.action === 'next';
    if (next) {
      const invalid = [...current.querySelectorAll('input,select,textarea')]
        .find(el => !el.checkValidity() || (el.getAttribute('aria-required') === 'true' && !el.value.trim()));
      if (invalid) { invalid.reportValidity(); invalid.focus(); return; }
    }
    const target = steps[Math.max(0, Math.min(steps.length - 1, index + (next ? 1 : -1)))];
    steps.forEach(el => { el.style.display = el === target ? 'block' : 'none'; });
  }, true);

  // 离线快照未提供后续页，页码以当前数据库中实际拥有的卡片为准。
  if (/\/(news|customer-cases)\.html$/.test(location.pathname)) {
    document.querySelectorAll('.brxe-pagination').forEach(el => { el.hidden = true; });
    const cards = [...document.querySelectorAll('main .news-card,main .product-customer-case-card')];
    if (cards.length > 12) {
      let current = 1;
      const pager = document.createElement('nav');
      pager.className = 'lx-pagination';
      cards.at(-1).parentElement.after(pager);
      const update = () => {
        const pages = Math.ceil(cards.length / 12);
        cards.forEach((card, i) => { card.hidden = i < (current-1)*12 || i >= current*12; });
        pager.replaceChildren();
        for (const [label, target] of [['Previous', current-1], ['Next', current+1]]) {
          const button = document.createElement('button');
          button.textContent = label;
          button.disabled = target < 1 || target > pages;
          button.addEventListener('click', () => { current = target; update(); });
          pager.append(button);
        }
      };
      update();
    }
  }
  if (!location.pathname.endsWith('blog.html')) return;
  const first = document.querySelector('a.fr-article-card-alpha');
  if (!first || !config.blogs) return;
  const grid = first.parentElement;
  const template = first.cloneNode(true);
  grid.querySelectorAll('a.fr-article-card-alpha').forEach(el => el.remove());
  const search = document.querySelector('.brxe-filter-search input');
  const tags = document.querySelector('.blog-tag-filter');
  const oldPagination = document.querySelector('.product-pagination');
  if (oldPagination) oldPagination.hidden = true;
  const pager = document.createElement('nav');
  pager.className = 'lx-pagination';
  pager.setAttribute('aria-label', 'Blog pages');
  grid.after(pager);
  let page = 1;
  const render = () => {
    const query = (search?.value || '').trim().toLowerCase();
    const tag = tags?.querySelector(':checked')?.value || '';
    const items = config.blogs.filter(item => item.title.toLowerCase().includes(query) && (!tag || item.tags.includes(tag)));
    const pages = Math.max(1, Math.ceil(items.length / 12));
    page = Math.min(page, pages);
    grid.replaceChildren();
    for (const item of items.slice((page - 1) * 12, page * 12)) {
      const card = template.cloneNode(true);
      card.removeAttribute('data-brx-loop-start');
      card.querySelectorAll('[id]').forEach(el => el.removeAttribute('id'));
      card.querySelector('noscript')?.remove();
      const image = card.querySelector('img');
      if (image) {
        ['srcset', 'data-src', 'data-srcset', 'data-sizes'].forEach(attr => image.removeAttribute(attr));
        image.classList.remove('perfmatters-lazy');
        image.src = item.image || '';
        image.alt = item.title;
        image.loading = 'lazy';
      }
      card.querySelector('.fr-article-card-alpha__title').textContent = item.title;
      if (item.href) { card.href = item.href; card.removeAttribute('aria-disabled'); }
      else { card.removeAttribute('href'); card.setAttribute('aria-disabled', 'true'); }
      grid.append(card);
    }
    if (!items.length) {
      const empty = document.createElement('p');
      empty.textContent = 'No results found.';
      grid.append(empty);
    }
    pager.replaceChildren();
    for (const [label, target, disabled] of [['Previous', page - 1, page === 1], ['Next', page + 1, page === pages]]) {
      const button = document.createElement('button');
      button.type = 'button'; button.textContent = label; button.disabled = disabled;
      button.addEventListener('click', () => { page = target; render(); });
      pager.append(button);
      if (label === 'Previous') pager.append(document.createTextNode(` ${page} / ${pages} `));
    }
  };
  const update = event => { event?.preventDefault(); page = 1; render(); };
  search?.addEventListener('input', update);
  search?.addEventListener('keydown', event => { if (event.key === 'Enter') update(event); });
  tags?.addEventListener('change', update);
  document.querySelector('.brxe-filter-submit')?.addEventListener('click', update);
  const params = new URLSearchParams(location.search);
  if (search) search.value = params.get('_bolgtitle') || '';
  render();
})();
