import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import type { InputEvent } from '../contracts/protocol';
import { accelerate, GestureRecognizer, scrollToWheel, type Gesture, type MouseMode } from '../controls/gestures';
import {
  clampView, contentRect, fitView, panBy, relayout, toNormalized, zoomAt, type Layout, type Size, type ViewState,
} from '../controls/viewport';
import type { Prefs } from '../settings/prefs';

interface Props {
  send: (e: InputEvent) => void;
  contentSize: Size;
  transport: 'webrtc' | 'websocket' | 'none';
  prefs: Prefs;
  mouseMode: MouseMode;
  onReady: (video: HTMLVideoElement, canvas: HTMLCanvasElement) => void;
  onZoom?: (zoom: number) => void;
  /** Bumped by the toolbar to reset zoom. */
  resetZoomSignal: number;
}

/**
 * The remote desktop picture plus the touch layer. Converts gestures into input events using
 * the viewport mapping (letterbox, zoom, pan, orientation are all handled locally).
 */
export function RemoteSurface({ send, contentSize, transport, prefs, mouseMode, onReady, onZoom, resetZoomSignal }: Props) {
  const containerRef = useRef<HTMLDivElement>(null);
  const videoRef = useRef<HTMLVideoElement>(null);
  const canvasRef = useRef<HTMLCanvasElement>(null);
  const [container, setContainer] = useState<Size>({ width: 0, height: 0 });
  const [view, setView] = useState<ViewState>({ zoom: 1, offsetX: 0, offsetY: 0 });

  // Mutable mirrors so the recognizer callback always sees current values.
  const layoutRef = useRef<Layout>({ container, content: contentSize });
  const viewRef = useRef(view);
  const prefsRef = useRef(prefs);
  const modeRef = useRef(mouseMode);
  const sendRef = useRef(send);
  prefsRef.current = prefs;
  modeRef.current = mouseMode;
  sendRef.current = send;

  // Coalesce pointer moves to one event per animation frame.
  const pendingAbs = useRef<{ x: number; y: number } | null>(null);
  const pendingRel = useRef<{ dx: number; dy: number }>({ dx: 0, dy: 0 });
  const raf = useRef<number | null>(null);
  const dragging = useRef(false);

  const flush = () => {
    raf.current = null;
    if (pendingAbs.current) {
      sendRef.current({ t: 'mm', ...pendingAbs.current });
      pendingAbs.current = null;
    }
    const r = pendingRel.current;
    if (Math.abs(r.dx) >= 1 || Math.abs(r.dy) >= 1) {
      const dx = Math.trunc(r.dx);
      const dy = Math.trunc(r.dy);
      sendRef.current({ t: 'mr', dx, dy });
      pendingRel.current = { dx: r.dx - dx, dy: r.dy - dy };
    }
  };
  const schedule = () => {
    if (raf.current === null) raf.current = requestAnimationFrame(flush);
  };
  const flushNow = () => {
    if (raf.current !== null) cancelAnimationFrame(raf.current);
    flush();
  };

  const applyView = (v: ViewState) => {
    viewRef.current = v;
    setView(v);
    onZoom?.(v.zoom);
  };

  const recognizer = useRef<GestureRecognizer | null>(null);
  if (!recognizer.current) {
    recognizer.current = new GestureRecognizer(
      (g) => handleGesture(g),
      undefined,
      () => viewRef.current.zoom > 1.05,
    );
  }

  function norm(x: number, y: number, clamp = false) {
    return toNormalized(layoutRef.current, viewRef.current, x, y, clamp);
  }

  function vibrate(ms: number) {
    if (prefsRef.current.haptics) navigator.vibrate?.(ms);
  }

  function handleGesture(g: Gesture) {
    const s = sendRef.current;
    const direct = modeRef.current === 'direct';
    switch (g.kind) {
      case 'tap': {
        if (direct) {
          const p = norm(g.x, g.y);
          if (!p) return; // tap in the letterbox
          flushNow();
          s({ t: 'click', b: 'left', n: 1, x: p.x, y: p.y });
        } else {
          flushNow();
          s({ t: 'click', b: 'left', n: 1 });
        }
        return;
      }
      case 'longPress': {
        vibrate(25);
        if (direct) {
          const p = norm(g.x, g.y);
          if (!p) return;
          s({ t: 'click', b: 'right', n: 1, x: p.x, y: p.y });
        }
        // Touchpad: long press arms a drag; dragStart follows if the finger moves.
        return;
      }
      case 'twoFingerTap':
        vibrate(15);
        s({ t: 'click', b: 'right', n: 1 });
        return;
      case 'dragStart': {
        dragging.current = true;
        if (direct) {
          const p = norm(g.x, g.y, true)!;
          s({ t: 'md', b: 'left', x: p.x, y: p.y });
        } else {
          vibrate(15);
          s({ t: 'md', b: 'left' });
        }
        return;
      }
      case 'dragMove': {
        const p = norm(g.x, g.y, true);
        if (p) {
          pendingAbs.current = p;
          schedule();
        }
        return;
      }
      case 'dragEnd': {
        flushNow();
        dragging.current = false;
        if (direct) {
          const p = norm(g.x, g.y, true)!;
          s({ t: 'mu', b: 'left', x: p.x, y: p.y });
        } else s({ t: 'mu', b: 'left' });
        return;
      }
      case 'move': {
        const sens = prefsRef.current.touchpadSensitivity;
        // Scale by zoom so precision improves when zoomed in.
        const z = viewRef.current.zoom;
        pendingRel.current.dx += accelerate(g.dx, sens) / z;
        pendingRel.current.dy += accelerate(g.dy, sens) / z;
        schedule();
        return;
      }
      case 'scroll': {
        if (direct) {
          const p = norm(g.x, g.y, true);
          if (p) pendingAbs.current = p;
          flushNow();
        }
        const w = scrollToWheel(g.dx, g.dy, prefsRef.current.invertScroll);
        s({ t: 'wheel', dx: w.dx, dy: w.dy });
        return;
      }
      case 'pinch': {
        const l = layoutRef.current;
        let v = zoomAt(l, viewRef.current, viewRef.current.zoom * g.scale, g.centerX, g.centerY);
        v = panBy(l, v, g.panX, g.panY);
        applyView(v);
        return;
      }
      case 'pan':
        applyView(panBy(layoutRef.current, viewRef.current, g.dx, g.dy));
        return;
      case 'cancel':
        if (dragging.current) {
          dragging.current = false;
          s({ t: 'mu', b: 'left' });
        }
        return;
    }
  }

  // Keep the recognizer options in sync with preferences.
  useEffect(() => {
    if (recognizer.current) {
      recognizer.current.options = {
        ...recognizer.current.options,
        mode: mouseMode,
        longPressMs: prefs.longPressMs,
        twoFingerWhenZoomed: prefs.twoFingerWhenZoomed,
      };
      recognizer.current.reset();
    }
  }, [mouseMode, prefs.longPressMs, prefs.twoFingerWhenZoomed]);

  useEffect(() => {
    if (videoRef.current && canvasRef.current) onReady(videoRef.current, canvasRef.current);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // Container size (rotation, soft keyboard, window resize).
  useLayoutEffect(() => {
    const el = containerRef.current;
    if (!el) return;
    const ro = new ResizeObserver(() => {
      const r = el.getBoundingClientRect();
      setContainer({ width: r.width, height: r.height });
    });
    ro.observe(el);
    return () => ro.disconnect();
  }, []);

  // Re-fit when the container or stream size changes, keeping the zoomed spot centred.
  useLayoutEffect(() => {
    const next: Layout = { container, content: contentSize };
    const prev = layoutRef.current;
    const v = prev.container.width > 0 && prev.content.width > 0 ? relayout(prev, viewRef.current, next) : fitView(next);
    layoutRef.current = next;
    applyView(clampView(next, v));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [container.width, container.height, contentSize.width, contentSize.height]);

  useEffect(() => {
    if (resetZoomSignal > 0) applyView(fitView(layoutRef.current));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [resetZoomSignal]);

  useEffect(() => () => recognizer.current?.reset(), []);

  const rect = contentRect({ container, content: contentSize }, view);
  const point = (e: React.PointerEvent) => {
    const r = containerRef.current!.getBoundingClientRect();
    return { id: e.pointerId, x: e.clientX - r.left, y: e.clientY - r.top, t: e.timeStamp };
  };

  return (
    <div
      ref={containerRef}
      className="surface"
      onPointerDown={(e) => {
        (e.target as Element).setPointerCapture?.(e.pointerId);
        recognizer.current!.down(point(e));
      }}
      onPointerMove={(e) => recognizer.current!.move(point(e))}
      onPointerUp={(e) => recognizer.current!.up(point(e))}
      onPointerCancel={(e) => recognizer.current!.cancel(e.pointerId)}
      onContextMenu={(e) => e.preventDefault()}
    >
      <div className="stage" style={{ left: rect.x, top: rect.y, width: rect.width, height: rect.height }}>
        <video ref={videoRef} muted playsInline autoPlay disablePictureInPicture style={{ display: transport === 'websocket' ? 'none' : 'block' }} />
        <canvas ref={canvasRef} style={{ display: transport === 'websocket' ? 'block' : 'none' }} />
      </div>
    </div>
  );
}
