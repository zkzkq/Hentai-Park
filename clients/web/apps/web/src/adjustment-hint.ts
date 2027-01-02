import { useCallback, useEffect, useRef, useState } from 'react';

export function useAdjustmentHint() {
  const [message, setMessage] = useState('');
  const timer = useRef<number | undefined>(undefined);
  const show = useCallback((text: string) => {
    window.clearTimeout(timer.current);
    setMessage(text);
    if (text) timer.current = window.setTimeout(() => setMessage(''), 1100);
  }, []);
  useEffect(() => {
    const clear = () => show('');
    window.addEventListener('hp:app-locked', clear);
    window.addEventListener('blur', clear);
    return () => {
      window.clearTimeout(timer.current);
      window.removeEventListener('hp:app-locked', clear);
      window.removeEventListener('blur', clear);
    };
  }, [show]);
  return [message, show] as const;
}
