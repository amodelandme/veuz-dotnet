import {
  useCallback,
  useEffect,
  useRef,
  useState,
  type KeyboardEvent as ReactKeyboardEvent,
  type PointerEvent as ReactPointerEvent,
} from 'react';

export const DEFAULT_DRAWER_VH = 42;
export const MIN_DRAWER_VH = 25;
export const MAX_DRAWER_VH = 75;
const KEYBOARD_STEP_VH = 5;

function clampDrawerVh(value: number): number {
  return Math.round(Math.min(MAX_DRAWER_VH, Math.max(MIN_DRAWER_VH, value)));
}

/**
 * Manages pointer-drag and keyboard resizing for the bottom Agent Drawer, ensuring all
 * window listeners and dragging state are cleaned up on cancel, close, or unmount.
 */
export function useDrawerResize(active: boolean) {
  const [heightVh, setHeightVh] = useState(DEFAULT_DRAWER_VH);
  const [isDragging, setIsDragging] = useState(false);
  const [announcement, setAnnouncement] = useState('');
  const dragCleanupRef = useRef<(() => void) | null>(null);

  const cancelDrag = useCallback(() => {
    dragCleanupRef.current?.();
    dragCleanupRef.current = null;
  }, []);

  // Automatically tear down an in-progress drag if the drawer closes (e.g. via Esc) or unmounts.
  useEffect(() => {
    if (!active) {
      cancelDrag();
    }
    return cancelDrag;
  }, [active, cancelDrag]);

  const handlePointerDown = useCallback(
    (event: ReactPointerEvent<HTMLButtonElement>) => {
      if (event.button !== 0) {
        return;
      }

      event.preventDefault();
      cancelDrag();

      const startY = event.clientY;
      const startHeightVh = heightVh;
      const pointerId = event.pointerId;
      const handleElement = event.currentTarget;

      try {
        handleElement.setPointerCapture?.(pointerId);
      } catch {
        // Synthetic pointer events in JSDOM or some browsers may not support pointer capture.
      }

      setIsDragging(true);

      const handlePointerMove = (moveEvent: PointerEvent) => {
        if (moveEvent.pointerId !== pointerId) {
          return;
        }
        const viewportHeight = Math.max(window.innerHeight || 0, 1);
        const deltaVh = ((startY - moveEvent.clientY) / viewportHeight) * 100;
        setHeightVh(clampDrawerVh(startHeightVh + deltaVh));
      };

      const cleanup = () => {
        setIsDragging(false);
        try {
          if (handleElement.hasPointerCapture?.(pointerId)) {
            handleElement.releasePointerCapture?.(pointerId);
          }
        } catch {
          // Ignore if pointer capture is unavailable.
        }
        window.removeEventListener('pointermove', handlePointerMove);
        window.removeEventListener('pointerup', handlePointerEnd);
        window.removeEventListener('pointercancel', handlePointerEnd);
        dragCleanupRef.current = null;
      };

      const handlePointerEnd = (endEvent: PointerEvent) => {
        if (endEvent.pointerId !== pointerId) {
          return;
        }
        cleanup();
      };

      window.addEventListener('pointermove', handlePointerMove);
      window.addEventListener('pointerup', handlePointerEnd);
      window.addEventListener('pointercancel', handlePointerEnd);
      dragCleanupRef.current = cleanup;
    },
    [cancelDrag, heightVh],
  );

  const handleKeyDown = useCallback(
    (event: ReactKeyboardEvent<HTMLButtonElement>) => {
      let nextHeight: number | null = null;
      if (event.key === 'ArrowUp') {
        nextHeight = clampDrawerVh(heightVh + KEYBOARD_STEP_VH);
      } else if (event.key === 'ArrowDown') {
        nextHeight = clampDrawerVh(heightVh - KEYBOARD_STEP_VH);
      } else if (event.key === 'Home') {
        nextHeight = MAX_DRAWER_VH;
      } else if (event.key === 'End') {
        nextHeight = DEFAULT_DRAWER_VH;
      }

      if (nextHeight !== null) {
        event.preventDefault();
        setHeightVh(nextHeight);
        setAnnouncement(`Agent Drawer height ${nextHeight}% of viewport.`);
      }
    },
    [heightVh],
  );

  return {
    heightVh,
    isDragging,
    announcement,
    handlePointerDown,
    handleKeyDown,
  };
}
