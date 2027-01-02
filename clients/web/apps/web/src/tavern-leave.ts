import { useLayoutEffect, useRef } from 'react';
import { confirmAction } from '@hentai-park/design-system';
import { t } from './i18n.js';

type Check = () => 'block' | 'confirm' | 'allow';
const checks = new Map<Check, 'editor' | 'chat'>();
let confirming = false;

// A resource can have both an editor and an active chat. Ask once, after
// checking both, and never resume a stale action after the owner unmounts.
export function useTavernLeaveCheck(owner: 'editor' | 'chat', check: Check) {
  const current = useRef(check);
  useLayoutEffect(() => { current.current = check; });
  useLayoutEffect(() => {
    const run = () => current.current();
    checks.set(run, owner);
    return () => { checks.delete(run); };
  }, [owner]);
}

export function requestTavernLeave(proceed: () => void, editorOnly = false) {
  if (confirming) return;
  const owners = [...checks].filter(([, kind]) => !editorOnly || kind === 'editor');
  const dirty = [];
  for (const [check, kind] of owners) {
    const status = check();
    if (status === 'block') return;
    if (status === 'confirm') dirty.push(kind);
  }
  if (!dirty.length) return proceed();
  confirming = true;
  void confirmAction({
    title: t(dirty.includes('chat') ? '切换会话将丢弃未保存的内容，继续？' : '丢弃编辑草稿？'),
    danger: true,
  }).then((ok) => {
    if (ok && owners.every(([check]) => checks.has(check) && check() !== 'block')) proceed();
  }).finally(() => { confirming = false; });
}
