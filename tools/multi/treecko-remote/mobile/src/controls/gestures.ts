/**
 * Touch gesture recognizer. Pure logic: feed it pointer samples with timestamps and it emits
 * high-level gestures. No DOM access, so it is unit tested with synthetic events.
 *
 * Direct mode (touch maps to the desktop point under the finger):
 *   tap → click, second tap within doubleTapMs near the first → click at the first tap's point
 *   (Windows turns two quick clicks into a double-click), long press → right click,
 *   one-finger drag → mouse drag, two fingers → scroll, pinch → zoom (and pan when zoomed).
 *
 * Touchpad mode (phone is a trackpad for the remote cursor):
 *   one-finger move → relative pointer move, tap → click at the cursor, two-finger tap → right click,
 *   press-and-hold then move → drag, two fingers → scroll, pinch → zoom.
 *
 * Accidental-click protection: a tap only fires when exactly one finger touched, it moved less
 * than the slop, and no second finger arrived. After any multi-finger gesture, nothing fires until
 * every finger has lifted.
 */

export type MouseMode = 'direct' | 'touchpad';

export interface GestureOptions {
  mode: MouseMode;
  tapSlop: number;
  doubleTapMs: number;
  doubleTapSlop: number;
  longPressMs: number;
  /** Relative movement fraction of distance change that makes a two-finger gesture a pinch. */
  pinchThreshold: number;
  /** Two-finger drag while zoomed: pan the local view or scroll the desktop. */
  twoFingerWhenZoomed: 'pan' | 'scroll';
}

export const defaultGestureOptions: GestureOptions = {
  mode: 'direct',
  tapSlop: 12,
  doubleTapMs: 320,
  doubleTapSlop: 30,
  longPressMs: 550,
  pinchThreshold: 0.08,
  twoFingerWhenZoomed: 'pan',
};

export type Gesture =
  | { kind: 'tap'; x: number; y: number; count: 1 | 2 }
  | { kind: 'longPress'; x: number; y: number }
  | { kind: 'twoFingerTap'; x: number; y: number }
  | { kind: 'dragStart'; x: number; y: number }
  | { kind: 'dragMove'; x: number; y: number }
  | { kind: 'dragEnd'; x: number; y: number }
  | { kind: 'move'; dx: number; dy: number }
  | { kind: 'scroll'; dx: number; dy: number; x: number; y: number }
  | { kind: 'pinch'; scale: number; centerX: number; centerY: number; panX: number; panY: number }
  | { kind: 'pan'; dx: number; dy: number }
  | { kind: 'cancel' };

export interface PointerSample {
  id: number;
  x: number;
  y: number;
  t: number;
}

interface Track {
  startX: number;
  startY: number;
  x: number;
  y: number;
  startT: number;
}

type Phase = 'idle' | 'pending' | 'drag' | 'move' | 'holdDrag' | 'longPressed' | 'two' | 'pinch' | 'scroll' | 'pan' | 'done';

export class GestureRecognizer {
  private tracks = new Map<number, Track>();
  private phase: Phase = 'idle';
  private longPressTimer: ReturnType<typeof setTimeout> | null = null;
  private lastTap: { x: number; y: number; t: number } | null = null;
  private twoStart: { dist: number; cx: number; cy: number } | null = null;
  private twoLast: { dist: number; cx: number; cy: number } | null = null;
  private maxFingers = 0;
  private twoStartT = 0;

  constructor(
    private readonly emit: (g: Gesture) => void,
    public options: GestureOptions = defaultGestureOptions,
    /** Returns true when the local view is zoomed in. */
    private readonly isZoomed: () => boolean = () => false,
    private readonly timers: { set: typeof setTimeout; clear: typeof clearTimeout } = { set: setTimeout, clear: clearTimeout },
  ) {}

  down(p: PointerSample): void {
    this.tracks.set(p.id, { startX: p.x, startY: p.y, x: p.x, y: p.y, startT: p.t });
    this.maxFingers = Math.max(this.maxFingers, this.tracks.size);
    if (this.tracks.size === 1) {
      this.phase = 'pending';
      this.startLongPress(p);
    } else if (this.tracks.size === 2) {
      this.clearLongPress();
      if (this.phase === 'drag') this.emitDragEnd();
      if (this.phase === 'holdDrag') this.emitDragEnd();
      this.phase = 'two';
      this.twoStart = this.twoGeometry();
      this.twoLast = this.twoStart;
      this.twoStartT = p.t;
    } else {
      // Three or more fingers: abandon whatever was happening.
      this.clearLongPress();
      if (this.phase === 'drag' || this.phase === 'holdDrag') this.emitDragEnd();
      this.phase = 'done';
      this.emit({ kind: 'cancel' });
    }
  }

  move(p: PointerSample): void {
    const tr = this.tracks.get(p.id);
    if (!tr) return;
    const prevX = tr.x;
    const prevY = tr.y;
    tr.x = p.x;
    tr.y = p.y;
    const o = this.options;

    if (this.tracks.size === 1) {
      const moved = Math.hypot(p.x - tr.startX, p.y - tr.startY) > o.tapSlop;
      switch (this.phase) {
        case 'pending':
          if (!moved) return;
          this.clearLongPress();
          if (o.mode === 'direct') {
            this.phase = 'drag';
            this.emit({ kind: 'dragStart', x: tr.startX, y: tr.startY });
            this.emit({ kind: 'dragMove', x: p.x, y: p.y });
          } else {
            this.phase = 'move';
            this.emit({ kind: 'move', dx: p.x - tr.startX, dy: p.y - tr.startY });
          }
          return;
        case 'drag':
          this.emit({ kind: 'dragMove', x: p.x, y: p.y });
          return;
        case 'move':
          this.emit({ kind: 'move', dx: p.x - prevX, dy: p.y - prevY });
          return;
        case 'longPressed':
          // Touchpad: hold, then move = drag with the button held.
          if (o.mode === 'touchpad' && moved) {
            this.phase = 'holdDrag';
            this.emit({ kind: 'dragStart', x: tr.startX, y: tr.startY });
          }
          if (this.phase === 'holdDrag') this.emit({ kind: 'move', dx: p.x - prevX, dy: p.y - prevY });
          return;
        case 'holdDrag':
          this.emit({ kind: 'move', dx: p.x - prevX, dy: p.y - prevY });
          return;
        default:
          return;
      }
    }

    if (this.tracks.size === 2 && this.twoStart && this.twoLast) {
      const g = this.twoGeometry();
      const dCx = g.cx - this.twoLast.cx;
      const dCy = g.cy - this.twoLast.cy;
      if (this.phase === 'two') {
        const distChange = Math.abs(g.dist - this.twoStart.dist) / Math.max(1, this.twoStart.dist);
        const centroidMove = Math.hypot(g.cx - this.twoStart.cx, g.cy - this.twoStart.cy);
        if (distChange > o.pinchThreshold) this.phase = 'pinch';
        else if (centroidMove > o.tapSlop) this.phase = this.isZoomed() && o.twoFingerWhenZoomed === 'pan' ? 'pan' : 'scroll';
        else return;
      }
      if (this.phase === 'pinch') {
        this.emit({ kind: 'pinch', scale: g.dist / Math.max(1, this.twoLast.dist), centerX: g.cx, centerY: g.cy, panX: dCx, panY: dCy });
      } else if (this.phase === 'scroll') {
        if (dCx !== 0 || dCy !== 0) this.emit({ kind: 'scroll', dx: dCx, dy: dCy, x: g.cx, y: g.cy });
      } else if (this.phase === 'pan') {
        if (dCx !== 0 || dCy !== 0) this.emit({ kind: 'pan', dx: dCx, dy: dCy });
      }
      this.twoLast = g;
    }
  }

  up(p: PointerSample): void {
    const tr = this.tracks.get(p.id);
    if (!tr) return;
    this.tracks.delete(p.id);
    this.clearLongPress();
    const o = this.options;

    if (this.tracks.size === 0) {
      switch (this.phase) {
        case 'pending':
          if (this.maxFingers === 1) this.emitTap(tr.startX, tr.startY, p.t, tr);
          break;
        case 'drag':
          this.emit({ kind: 'dragEnd', x: p.x, y: p.y });
          break;
        case 'holdDrag':
          this.emit({ kind: 'dragEnd', x: p.x, y: p.y });
          break;
        case 'two':
          // Two fingers down and up without moving: a two-finger tap (right click in touchpad mode).
          if (this.maxFingers === 2 && p.t - this.twoStartT < 400 && o.mode === 'touchpad') {
            this.emit({ kind: 'twoFingerTap', x: tr.x, y: tr.y });
          }
          break;
      }
      this.phase = 'idle';
      this.maxFingers = 0;
      this.twoStart = this.twoLast = null;
      return;
    }
    // One finger of a two-finger gesture lifted: stop that gesture, ignore the remaining finger.
    if (this.phase === 'two' || this.phase === 'pinch' || this.phase === 'scroll' || this.phase === 'pan') {
      if (this.phase === 'two' && this.maxFingers === 2 && o.mode === 'touchpad' && p.t - this.twoStartT < 400) {
        this.emit({ kind: 'twoFingerTap', x: tr.x, y: tr.y });
      }
      this.phase = 'done';
    }
  }

  cancel(id: number): void {
    if (!this.tracks.has(id)) return;
    this.tracks.delete(id);
    this.clearLongPress();
    if (this.phase === 'drag' || this.phase === 'holdDrag') this.emitDragEnd();
    this.emit({ kind: 'cancel' });
    this.phase = this.tracks.size === 0 ? 'idle' : 'done';
    if (this.tracks.size === 0) this.maxFingers = 0;
  }

  /** Abandons everything, e.g. when the connection drops. */
  reset(): void {
    this.clearLongPress();
    if (this.phase === 'drag' || this.phase === 'holdDrag') this.emitDragEnd();
    this.tracks.clear();
    this.phase = 'idle';
    this.maxFingers = 0;
    this.lastTap = null;
  }

  private emitTap(x: number, y: number, t: number, _tr: Track): void {
    const o = this.options;
    const last = this.lastTap;
    if (last && t - last.t <= o.doubleTapMs && Math.hypot(x - last.x, y - last.y) <= o.doubleTapSlop) {
      // Snap to the first tap so Windows sees two clicks at the same spot.
      this.emit({ kind: 'tap', x: last.x, y: last.y, count: 2 });
      this.lastTap = null;
      return;
    }
    this.emit({ kind: 'tap', x, y, count: 1 });
    this.lastTap = { x, y, t };
  }

  private emitDragEnd(): void {
    const first = this.tracks.values().next().value as Track | undefined;
    this.emit({ kind: 'dragEnd', x: first?.x ?? 0, y: first?.y ?? 0 });
  }

  private startLongPress(p: PointerSample): void {
    this.clearLongPress();
    this.longPressTimer = this.timers.set(() => {
      this.longPressTimer = null;
      if (this.phase !== 'pending' || this.tracks.size !== 1) return;
      this.phase = 'longPressed';
      this.lastTap = null;
      this.emit({ kind: 'longPress', x: p.x, y: p.y });
    }, this.options.longPressMs);
  }

  private clearLongPress(): void {
    if (this.longPressTimer !== null) {
      this.timers.clear(this.longPressTimer);
      this.longPressTimer = null;
    }
  }

  private twoGeometry(): { dist: number; cx: number; cy: number } {
    const [a, b] = [...this.tracks.values()];
    return { dist: Math.hypot(a.x - b.x, a.y - b.y), cx: (a.x + b.x) / 2, cy: (a.y + b.y) / 2 };
  }
}

/** Pixels of finger travel per wheel notch. Fractional notches are sent for smooth scrolling. */
export const PIXELS_PER_NOTCH = 40;

/**
 * Finger scroll delta → wheel notches. Natural scrolling: moving the finger up scrolls the
 * page down, which is a negative wheel delta in Windows.
 */
export function scrollToWheel(dxPx: number, dyPx: number, invert = false): { dx: number; dy: number } {
  const sign = invert ? -1 : 1;
  return { dx: (-dxPx / PIXELS_PER_NOTCH) * sign, dy: (dyPx / PIXELS_PER_NOTCH) * sign };
}

/** Touchpad acceleration: slow movements stay precise, fast flicks cover the screen. */
export function accelerate(d: number, sensitivity: number): number {
  const speed = Math.abs(d);
  const gain = sensitivity * (1 + Math.min(2.5, speed / 12));
  return d * gain;
}
