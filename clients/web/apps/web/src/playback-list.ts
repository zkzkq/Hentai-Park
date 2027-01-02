import {createContext} from 'react';
import type {api, ApiWork} from './api.js';

export const PlaybackList = createContext<readonly ApiWork[]>([]);
export type PlaybackSearch = Parameters<typeof api.search>[0];
export type PlaybackFeed = {
  feed?: string; filters?: string; cursor?: string | null; preview?: boolean;
  search?: PlaybackSearch; from?: string; to?: string; hidePreviews?: boolean;
};
export const PlaybackOrigin = createContext<PlaybackFeed | ((source: string) => PlaybackFeed | undefined) | undefined>(undefined);
export type PlaybackRow = Pick<ApiWork, 'source' | 'workId' | 'category' | 'blocked' | 'presentation'>;
type Queue = {rows: PlaybackRow[]; origin?: PlaybackFeed; siteList: boolean};

// History holds only an opaque handle. Never serialize search results or card data.
const lists = new Map<string, Queue>();
for (const event of ['hp:session-rotated', 'hp:app-locked', 'hp:unauthorized', 'hp:browse-invalidated']) {
  window.addEventListener(event, () => lists.clear());
}

export function openFromList(work: PlaybackRow, rows: readonly PlaybackRow[], href: string, navigate: (href:string)=>void, origin?: PlaybackFeed) {
  const siteList = location.pathname === '/source/' + encodeURIComponent(work.source);
  const before = location.href;
  navigate(href);
  if (before === location.href || !['shortvideo', 'aiDrama'].includes(work.category)) return;
  const seen = new Set<string>();
  const queue = rows.filter(item => {
    if (item.source !== work.source || item.category !== work.category || item.presentation === 'post' ||
        item.blocked || !item.workId || seen.has(item.workId)) return false;
    seen.add(item.workId);
    return true;
  });
  if (!seen.has(work.workId)) return;
  const serial = crypto.getRandomValues(new Uint32Array(3)).join('-');
  lists.set(serial, {rows: queue, origin, siteList});
  if (lists.size > 12) lists.delete(lists.keys().next().value!);
  history.replaceState({...history.state, playbackList: serial}, '');
}

export function playbackList(source: string, id: string | undefined, category: string) {
  const entry = lists.get(history.state?.playbackList);
  return entry?.rows.some(row => row.source === source && row.category === category && row.workId === id) ? entry : undefined;
}
