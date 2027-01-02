import { useEffect, useRef } from 'react';
import { showToast } from '@hentai-park/design-system';
import { api } from '../api.js';
import { useSharedSelector } from '../native.js';
import { errorMessage } from '../page-ui.js';

// Record an actual detail view once. Fetches for previews, preloading and menus have no side effects.
export function useWorkVisit(source: string, workId: string, epoch?: string) {
  const incognito = useSharedSelector(state => state.incognito);
  const visited = useRef(false);
  useEffect(() => {
    if (incognito) visited.current = true;
    if (visited.current || incognito !== false || !epoch) return;
    const record = () => {
      if (document.hidden || visited.current) return;
      visited.current = true;
      void api.recordWorkVisit(source, workId, epoch).catch(error => showToast(errorMessage(error), 'danger'));
    };
    if (!document.hidden) return record();
    document.addEventListener('visibilitychange', record);
    return () => document.removeEventListener('visibilitychange', record);
  }, [incognito, epoch, source, workId]);
}
