import {useCallback, useEffect, useRef, useState} from 'react';
import {t} from './i18n.js';

export function useReaderFullscreen() {
  const owner = useRef(false);
  const generation = useRef(0);
  const leave = useCallback(() => {
    generation.current++;
    if (owner.current && document.fullscreenElement === document.documentElement) {
      void document.exitFullscreen().catch(() => {});
    }
    owner.current = false;
  }, []);
  useEffect(() => {
    const changed = () => { if (!document.fullscreenElement) owner.current = false; };
    document.addEventListener('fullscreenchange', changed);
    return () => {
      document.removeEventListener('fullscreenchange', changed);
      leave();
    };
  }, [leave]);
  const enter = async () => {
    if (document.fullscreenElement) return;
    const request = generation.current;
    await document.documentElement.requestFullscreen();
    owner.current = true;
    if (request !== generation.current) {
      leave();
      throw new Error();
    }
  };
  return {enter, leave};
}

export function ReaderOrientation({value}:{value:unknown}) {
  const [error,setError] = useState('');
  const {enter, leave} = useReaderFullscreen();
  useEffect(() => {
    setError('');
    return () => {
      leave();
      try { screen.orientation?.unlock?.(); } catch { /* A detached document cannot unlock. */ }
    };
  }, [value, leave]);
  if (value === 'auto') return null;
  const apply = async () => {
    try {
      const orientation = screen.orientation as ScreenOrientation & {lock?:(value:string)=>Promise<void>};
      if (!orientation?.lock) throw Error();
      await enter();
      await orientation.lock(String(value));
      setError('');
    } catch {
      leave();
      setError(t('浏览器不支持锁定屏幕方向，请使用设备的方向锁定。'));
    }
  };
  return <><button className="chip" onClick={()=>void apply()}>{t('应用屏幕方向')}</button>{error?<span role="status">{error}</span>:null}</>;
}
