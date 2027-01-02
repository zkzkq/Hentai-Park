(function inspectConfirmation(conf, target, submitted = false, mode = 'submit') {
  try {
    if (window !== window.top || location.protocol !== 'https:' ||
        location.username || location.password || location.origin !== new URL(target).origin) return 'ERROR';
    if (document.readyState && document.readyState !== 'complete') return 'LOADING';
    if (document.contentType !== 'text/html') {
      return submitted && conf.auto?.birthDate && document.contentType === 'application/json' ? 'RECEIPT' : 'ERROR';
    }
    const sameOrigin = address => {
      const url = new URL(address, document.baseURI);
      return url.origin === location.origin && !url.username && !url.password;
    };
    const safeHref = raw => {
      if (!raw) return true;
      const trimmed = String(raw).trim();
      if (/^javascript:\s*(?:void\s*\(\s*0\s*\)|[A-Za-z_$][\w$]*\s*\(\s*\)\s*;?)\s*$/i.test(trimmed)) return true;
      return sameOrigin(trimmed);
    };
    const isVisible = el => {
      if (!el || !el.isConnected || el.closest('[hidden]')) return false;
      const view = el.ownerDocument && el.ownerDocument.defaultView;
      if (view && typeof view.getComputedStyle === 'function') {
        for (let node = el; node; node = node.parentElement) {
          const style = view.getComputedStyle(node);
          if (style.display === 'none' || style.visibility === 'hidden' || Number(style.opacity) === 0) return false;
        }
      }
      if (typeof el.getClientRects === 'function' && view) {
        const rects = el.getClientRects();
        if (rects && rects.length === 0) return false;
      }
      return true;
    };
    const validSubmit = (form, button, allowDisabled = false) => {
      if (!button || (!allowDisabled && disabled(button)) || button.form !== form ||
          typeof form.action !== 'string' || !sameOrigin(form.action)) return false;
      return (!form.target || form.target === '_self') && !document.querySelector('base[target]') &&
        !button.matches('[formaction],[formtarget],[formmethod],[formenctype]');
    };
    const disabled = el => el.matches(':disabled,[aria-disabled="true"]');
    const auto = conf.auto || {};
    const norm = s => String(s || '').replace(/\s+/g, ' ').trim();
    const gateNodes = conf.selector ? [...document.querySelectorAll(conf.selector)] : [];
    const visible = gateNodes.filter(isVisible);
    const gate = visible[0];
    const ready = conf.readySelector ? document.querySelector(conf.readySelector) : null;
    if (!gate && ((!gateNodes.length && !conf.readySelector) || ready)) {
      // WebKit may recreate an isolated script world between polls of the same document.
      const marker = performance.timeOrigin || (window.__parkConfirmationDocument ||= Array.from(crypto.getRandomValues(new Uint32Array(4))).join('-'));
      return 'READY:' + marker;
    }
    if (!gateNodes.length) return 'NO_GATE';
    if (!gate || submitted || window.__parkConfirmationSubmitted) return 'WAITING';
    if (visible.length !== 1) return 'NOT_MATCHED';
    const qOne = (root, sel) => {
      if (!sel) return null;
      try {
        const list = [...root.querySelectorAll(sel)].filter(el => gate.contains(el) && isVisible(el));
        return list.length === 1 ? list[0] : null;
      } catch (_) { return null; }
    };
    // 预检只返回已核对的原生表单目标。Web 由宿主点击原元素，其余端在当前文档执行。
    const submit = button => {
      if (!gate.contains(button) || !isVisible(button) || disabled(button) ||
          (button.form && !validSubmit(button.form, button))) return 'NOT_MATCHED';
      window.__parkConfirmationSubmitted = true;
      if (mode === 'prepare') return button;
      button.click();
      return 'SUBMITTED';
    };
    if (mode === 'action' && (!auto.birthDate || auto.questionnaire)) return 'NOT_MATCHED';

    const quest = auto.questionnaire;
    if (quest && quest.rowSelector) {
      let rows = [];
      try { rows = [...document.querySelectorAll(quest.rowSelector)].filter(el => gate.contains(el) && isVisible(el)); } catch (_) { return 'NOT_MATCHED'; }
      if (rows.length > 0) {
        if (rows.length > 32) return 'NOT_MATCHED';
        const form = rows[0].closest('form');
        if (!form || !rows.every(r => r.closest('form') === form)) return 'NOT_MATCHED';
        const submitBtn = qOne(form, quest.submitSelector);
        if (!validSubmit(form, submitBtn, true)) return 'NOT_MATCHED';
        const answers = Array.isArray(quest.answers) ? quest.answers : [];
        const planned = [];
        for (const row of rows) {
          const inputs = [...row.querySelectorAll('input[type="radio"],input[type="checkbox"]')].filter(inp => !inp.disabled && isVisible(inp));
          if (!inputs.length) return 'NOT_MATCHED';
          const candidateTexts = new Set();
          try {
            const range = document.createRange();
            range.setStart(row, 0);
            range.setEndBefore(inputs[0]);
            const beforeFirst = norm(range.toString());
            if (beforeFirst) candidateTexts.add(beforeFirst);
          } catch (_) {}
          row.querySelectorAll('*').forEach(el => {
            if (!el.closest('label') && !el.querySelector('input,select')) {
              const t = norm(el.textContent);
              if (t) candidateTexts.add(t);
            }
          });
          let rowMinusLabels = '';
          row.childNodes.forEach(n => {
            if (n.nodeType === 3) rowMinusLabels += ' ' + n.textContent;
            else if (n.nodeType === 1 && !n.matches('label,select,input,button')) rowMinusLabels += ' ' + n.textContent;
          });
          const stripped = norm(rowMinusLabels);
          if (stripped) candidateTexts.add(stripped);
          const matched = answers.filter(a => {
            const q = norm(a && a.question);
            return q && (candidateTexts.has(q) || norm(row.textContent).startsWith(q));
          });
          if (matched.length !== 1) return 'NOT_MATCHED';
          const targetAns = norm(matched[0].answer);
          const options = inputs.filter(inp => {
            const lbl = inp.closest('label') || (inp.id ? row.querySelector('label[for="' + CSS.escape(inp.id) + '"]') : null);
            const candidates = [];
            if (lbl) candidates.push(norm(lbl.textContent));
            if (inp.nextSibling && inp.nextSibling.textContent) candidates.push(norm(inp.nextSibling.textContent));
            if (!lbl && !(inp.nextSibling && norm(inp.nextSibling.textContent)) && inp.parentElement) {
              candidates.push(norm(inp.parentElement.textContent));
            }
            return candidates.some(text => text === targetAns);
          });
          if (options.length !== 1 || options[0].form !== form) return 'NOT_MATCHED';
          planned.push(options[0]);
        }
        planned.forEach(opt => { if (!opt.checked) opt.click(); });
        if (planned.some(opt => !opt.checked || opt.form !== form)) return 'NOT_MATCHED';
        return submit(submitBtn);
      }
    }

    if (auto.birthDate) {
      const bd = auto.birthDate;
      const spec = bd.dateSelector ? [[bd.dateSelector, '1999-12-31']] :
        [[bd.yearSelector, '1999'], [bd.monthSelector, '12'], [bd.daySelector, '31']];
      const fields = spec.map(([sel]) => qOne(document, sel));
      const btn = qOne(document, auto.clickSelector);
      const form = btn?.form;
      if (!form || !gate.contains(form) || !validSubmit(form, btn, !!auto.checkSelector) || btn.type !== 'submit' ||
          new Set(fields).size !== fields.length || fields.some(f => !f || disabled(f) || f.form !== form ||
            !f.matches('select,input[type=date],input[type=text],input[type=number],input:not([type])'))) return 'NOT_MATCHED';
      const chk = auto.checkSelector ? qOne(document, auto.checkSelector) : null;
      if (auto.checkSelector && (!chk || chk.form !== form || chk.type !== 'checkbox' || disabled(chk))) return 'NOT_MATCHED';
      const allowedSet = new Set([...fields, ...(chk ? [chk] : []), btn]);
      const unexpected = () => [...form.elements].some(el =>
        !allowedSet.has(el) && el.matches('input,select,textarea') && el.type !== 'hidden' && el.type !== 'submit' && el.type !== 'button'
      );
      if (unexpected()) return 'NOT_MATCHED';
      const action = form.action;
      if (form.method !== 'post' || form.enctype !== 'application/x-www-form-urlencoded' || action.includes('#')) return 'NOT_MATCHED';
      const values = fields.map((el, index) => {
        const val = spec[index][1];
        if (el.tagName !== 'SELECT') return val;
        const matches = s => s === val || (/^\d+$/.test(s) && Number(s) === Number(val));
        const options = [...el.options].filter(o => !disabled(o));
        const exact = options.filter(o => matches(o.value));
        const choices = exact.length ? exact : options.filter(o => matches(norm(o.text)));
        return choices.length === 1 ? choices[0].value : null;
      });
      if (values.some(v => !v)) return 'NOT_MATCHED';
      if (mode === 'action') return 'ACTION:' + action;
      fields.forEach((el, i) => {
        const proto = el.tagName === 'SELECT' ? HTMLSelectElement.prototype : HTMLInputElement.prototype;
        Object.getOwnPropertyDescriptor(proto, 'value').set.call(el, values[i]);
        el.dispatchEvent(new Event('input', {bubbles: true}));
        el.dispatchEvent(new Event('change', {bubbles: true}));
      });
      if (chk && !chk.checked) chk.click();
      if (unexpected() || form.action !== action || form.method !== 'post' || form.enctype !== 'application/x-www-form-urlencoded' ||
          btn.form !== form || (chk && (!chk.checked || chk.form !== form)) ||
          fields.some((f, i) => f.form !== form || disabled(f) || f.value !== values[i])) return 'NOT_MATCHED';
      return submit(btn);
    }

    if (auto.clickSelector) {
      let btn = qOne(document, auto.clickSelector);
      if (!btn) return 'NOT_MATCHED';
      if (btn.form && !validSubmit(btn.form, btn, !!auto.checkSelector)) return 'NOT_MATCHED';
      if (btn.href && !safeHref(btn.getAttribute ? btn.getAttribute('href') : btn.href)) return 'NOT_MATCHED';
      if (auto.checkSelector) {
        const chk = qOne(document, auto.checkSelector);
        if (!chk || disabled(chk) || chk.type !== 'checkbox') return 'NOT_MATCHED';
        if (btn.form && chk.form && chk.form !== btn.form) return 'NOT_MATCHED';
        if (!chk.checked) chk.click();
        if (!chk.checked) return 'NOT_MATCHED';
        btn = qOne(document, auto.clickSelector);
      }
      if (!btn || disabled(btn) || (btn.form && !validSubmit(btn.form, btn)) ||
          (btn.href && !safeHref(btn.getAttribute('href') || btn.href))) return 'NOT_MATCHED';
      return submit(btn);
    }
    return 'NOT_MATCHED';
  } catch (_) {
    return 'ERROR';
  }
})
