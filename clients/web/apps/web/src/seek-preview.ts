import { useEffect, useRef, useState, type CSSProperties, type ChangeEvent, type PointerEvent } from 'react';

/** Only pointer drags preview. Keyboard and assistive inputs commit each change. */
export function useSeekPreview(owner: unknown, commit: (value: number) => void) {
  const drag = useRef<{ id: number; value?: number; cancelled?: boolean } | null>(null);
  const [preview, setPreview] = useState<number | null>(null);
  const cancel = () => {
    const ended = drag.current;
    if (ended?.cancelled) {
      // Firefox may send one last range input on mouseup, after lostpointercapture.
      window.setTimeout(() => { if (drag.current === ended) drag.current = null; }, 0);
    } else drag.current = null;
    setPreview(null);
  };
  useEffect(() => {
    window.addEventListener('blur', cancel);
    window.addEventListener('hp:app-locked', cancel);
    document.addEventListener('visibilitychange', cancel);
    return () => {
      cancel();
      window.removeEventListener('blur', cancel);
      window.removeEventListener('hp:app-locked', cancel);
      document.removeEventListener('visibilitychange', cancel);
    };
  }, [owner]);

  return {
    preview,
    cancelDrag() {
      // Consume the rest of this pointer stream so it cannot look like a keyboard seek.
      if (drag.current) drag.current = { id: drag.current.id, cancelled: true };
      setPreview(null);
    },
    handlers: {
      onKeyDown() {
        if (drag.current?.cancelled) drag.current = null;
      },
      onPointerDown(event: PointerEvent<HTMLInputElement>) {
        if (!event.isPrimary || event.button !== 0) return;
        event.currentTarget.setPointerCapture(event.pointerId);
        drag.current = { id: event.pointerId };
      },
      onChange(event: ChangeEvent<HTMLInputElement>) {
        const value = event.currentTarget.valueAsNumber;
        if (!drag.current) return commit(value);
        if (drag.current.cancelled) return;
        drag.current.value = value;
        setPreview(value);
      },
      onPointerUp(event: PointerEvent<HTMLInputElement>) {
        if (drag.current?.id !== event.pointerId) return;
        const { value } = drag.current;
        cancel();
        if (value !== undefined) commit(value);
      },
      onPointerCancel: cancel,
      onLostPointerCapture: cancel,
      onBlur: cancel,
    },
  };
}

export function timelineStyle(position: number, duration: number): CSSProperties {
  const fraction = duration > 0 ? Math.max(0, Math.min(1, position / duration)) : 0;
  return { '--played': fraction * 100 + '%' } as CSSProperties;
}

export function playbackTime(value: number): string {
  const seconds = Number.isFinite(value) ? Math.max(0, Math.floor(value)) : 0;
  const minutes = Math.floor(seconds / 60);
  const pad = (n: number) => String(n).padStart(2, '0');
  const prefix = minutes >= 60 ? Math.floor(minutes / 60) + ':' + pad(minutes % 60) : String(minutes);
  return prefix + ':' + pad(seconds % 60);
}
