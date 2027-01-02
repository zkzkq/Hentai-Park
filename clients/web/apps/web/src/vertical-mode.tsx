import {CommentsPanel} from './content-controls.js';
import {useEffect, useRef, useState} from 'react';
import {t} from './i18n.js';
import {usePreferences} from './preferences.js';

export function VerticalModePrompt({cancel}: {cancel: () => void}) {
  const {save, busy, error, ready} = usePreferences();
  const dialog = useRef<HTMLDialogElement>(null);
  useEffect(() => {
    const element = dialog.current!;
    element.showModal();
    return () => element.close();
  }, []);
  return <dialog ref={dialog} className="vertical-prompt" aria-labelledby="vertical-title"
    onCancel={event => { event.preventDefault(); if (!busy) cancel(); }}>
    <h2 id="vertical-title">{t('竖屏播放模式')}</h2>
    <p>{t('标准模式保留原有布局，沉浸模式以画面为主，操作靠右。稍后可在设置中更改。')}</p>
    {error && <p role="alert">{error}</p>}
    <div className="action-row">
      <button className="chip" disabled={busy} onClick={cancel}>{t('返回')}</button>
      {['standard', 'immersive'].map(mode =>
        <button key={mode} className="chip" disabled={!ready || busy} onClick={() => void save({verticalPlaybackMode:mode})}>
          {t(mode === 'standard' ? '标准模式' : '沉浸模式')}
        </button>)}
    </div>
  </dialog>;
}

export function VerticalComments({source, workId, url}: {source:string; workId:string; url?:string}) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [open, setOpen] = useState(false);
  return <>
    <button className="chip" onClick={() => { setOpen(true); dialog.current?.showModal(); }}>{t('评论')}</button>
    <dialog ref={dialog} className="vertical-prompt" aria-label={t('评论')} onClose={() => setOpen(false)}>
      <button className="chip" onClick={() => dialog.current?.close()}>{t('关闭')}</button>
      {open && <CommentsPanel source={source} workId={workId} context={url && /^https?:\/\//.test(url) ? {url} : {}} />}
    </dialog>
  </>;
}
