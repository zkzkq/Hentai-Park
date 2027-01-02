import { useEffect, useId, useLayoutEffect, useRef, useState, type ReactNode } from 'react';
import { AdaptiveSheet, showToast } from '@hentai-park/design-system';
import { DiscoveryTitle } from '../discovery-translation.js';
import { t, useLanguage } from '../i18n.js';
import { useBackDismissable } from '../native.js';

export function WorkHeading({ source, title, subtitle, children }: { source: string; title: string; subtitle?: string; children: ReactNode }) {
  const id = useId();
  const language = useLanguage();
  const heading = useRef<HTMLDivElement>(null);
  const [clipped, setClipped] = useState(false);
  const [expanded, setExpanded] = useState(false);
  const [open, setOpen] = useState(false);
  const hold = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
  const origin = useRef({ x: 0, y: 0 });
  const cancel = () => clearTimeout(hold.current);
  useEffect(() => cancel, [title]);
  const previousHeight = useRef(0);
  useLayoutEffect(() => {
    const root = heading.current!;
    if (previousHeight.current && !matchMedia('(prefers-reduced-motion: reduce)').matches) {
      root.animate([
        { height: previousHeight.current + 'px', overflow: 'clip' },
        { height: root.offsetHeight + 'px', overflow: 'clip' },
      ], { duration: 180, easing: 'ease-out' });
    }
    previousHeight.current = 0;
  }, [expanded]);
  useLayoutEffect(() => {
    const root = heading.current!;
    const primary = root.querySelector<HTMLElement>('.work-title-text')!;
    const secondary = root.querySelector<HTMLElement>('.work-subtitle');
    // scrollHeight includes the lines hidden by line-clamp, even while folded.
    const exceeds = (node: HTMLElement, lines: number) =>
      node.scrollHeight > parseFloat(getComputedStyle(node).lineHeight) * lines + 1;
    const measure = () => {
      if (!root.clientWidth) return;
      root.removeAttribute('data-long');
      root.toggleAttribute('data-long', exceeds(primary, 2));
      const overflow = exceeds(primary, 4) || (!!secondary && exceeds(secondary, 2));
      setClipped(overflow);
      if (!overflow) setExpanded(false);
    };
    measure();
    const resize = new ResizeObserver(measure);
    resize.observe(primary);
    if (secondary) resize.observe(secondary);
    // A translation can change the full text without changing the clamped height.
    const changes = new MutationObserver(measure);
    changes.observe(root, { childList: true, subtree: true, characterData: true });
    document.fonts?.addEventListener('loadingdone', measure);
    return () => {
      changes.disconnect();
      resize.disconnect();
      document.fonts?.removeEventListener('loadingdone', measure);
    };
  }, [title, subtitle, language]);
  const toggle = () => {
    previousHeight.current = heading.current?.offsetHeight ?? 0;
    setExpanded(value => !value);
  };
  useBackDismissable(open, () => setOpen(false));

  const secondary = subtitle?.trim() && subtitle !== title ? subtitle : undefined;
  const full = secondary ? title + '\n' + secondary : title;
  const canCopy = typeof navigator !== 'undefined' && !!navigator.clipboard;
  const copyTitle = async () => {
    if (!canCopy) return;
    try {
      await navigator.clipboard.writeText(full);
      showToast(t('已复制'), 'success');
      setOpen(false);
    } catch {
      showToast(t('复制失败，请重试'), 'danger');
    }
  };
  return (
    <div className="work-heading">
      <div className="work-title" id={id} ref={heading} title={full} data-expanded={expanded}
        onPointerDown={event => {
          if (event.pointerType === 'mouse' || !event.isPrimary) return;
          cancel();
          origin.current = { x: event.clientX, y: event.clientY };
          hold.current = setTimeout(() => setOpen(true), 500);
        }}
        onPointerMove={event => {
          if (Math.hypot(event.clientX - origin.current.x, event.clientY - origin.current.y) > 10) cancel();
        }}
        onPointerCancel={cancel} onPointerUp={cancel} onPointerLeave={cancel}>
        <h1>
          <button type="button" className="work-title-button" aria-haspopup={clipped ? undefined : 'dialog'}
            aria-expanded={clipped ? expanded : undefined}
            onClick={() => {
              if (!open && window.getSelection()?.isCollapsed !== false) {
                if (clipped) toggle();
                else setOpen(true);
              }
            }}>
            <span className="work-title-text"><DiscoveryTitle source={source} text={title} /></span>
          </button>
        </h1>
        {secondary && <p className="work-subtitle"
          onClick={() => { if (clipped && !open && window.getSelection()?.isCollapsed !== false) toggle(); }}>{secondary}</p>}
      </div>
      {clipped && (
        <button className="work-title-toggle" type="button" aria-controls={id}
          aria-expanded={expanded} onClick={toggle}>{t(expanded ? '收起' : '展开')}</button>
      )}
      {children}
      <AdaptiveSheet
        open={open}
        title={t('标题')}
        closeLabel={t('关闭')}
        onClose={() => setOpen(false)}
        footer={canCopy ? <button type="button" className="primary-link" onClick={() => void copyTitle()}>{t('复制')}</button> : undefined}
      >
        <p className="work-title-full-copy">{full}</p>
      </AdaptiveSheet>
    </div>
  );
}
