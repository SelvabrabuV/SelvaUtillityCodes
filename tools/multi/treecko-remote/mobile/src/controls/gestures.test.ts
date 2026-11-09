import { beforeEach, describe, expect, it } from 'vitest';
import { accelerate, defaultGestureOptions, GestureRecognizer, scrollToWheel, type Gesture, type GestureOptions } from './gestures';

/** Manual timers so long-press is deterministic. */
function fakeTimers() {
  let id = 0;
  const pending = new Map<number, { at: number; fn: () => void }>();
  let now = 0;
  return {
    set: ((fn: () => void, ms: number) => {
      pending.set(++id, { at: now + ms, fn });
      return id;
    }) as unknown as typeof setTimeout,
    clear: ((h: number) => pending.delete(h)) as unknown as typeof clearTimeout,
    advance(ms: number) {
      now += ms;
      for (const [k, v] of [...pending]) if (v.at <= now) { pending.delete(k); v.fn(); }
    },
  };
}

function setup(opts: Partial<GestureOptions> = {}, zoomed = false) {
  const out: Gesture[] = [];
  const timers = fakeTimers();
  const r = new GestureRecognizer((g) => out.push(g), { ...defaultGestureOptions, ...opts }, () => zoomed, timers);
  return { r, out, timers };
}


/** Two fingers moving together, delivered as small interleaved per-finger events like a real touchscreen. */
function swipe(r: GestureRecognizer, dx: number, dy: number, steps = 10) {
  r.down({ id: 1, x: 100, y: 300, t: 0 });
  r.down({ id: 2, x: 200, y: 300, t: 5 });
  for (let i = 1; i <= steps; i++) {
    r.move({ id: 1, x: 100 + (dx * i) / steps, y: 300 + (dy * i) / steps, t: 10 + i * 16 });
    r.move({ id: 2, x: 200 + (dx * i) / steps, y: 300 + (dy * i) / steps, t: 11 + i * 16 });
  }
}

describe('direct mode', () => {
  let s: ReturnType<typeof setup>;
  beforeEach(() => (s = setup()));

  it('single tap emits one click at the finger', () => {
    s.r.down({ id: 1, x: 100, y: 100, t: 0 });
    s.r.up({ id: 1, x: 102, y: 101, t: 80 });
    expect(s.out).toEqual([{ kind: 'tap', x: 100, y: 100, count: 1 }]);
  });

  it('double tap snaps the second click to the first tap', () => {
    s.r.down({ id: 1, x: 100, y: 100, t: 0 });
    s.r.up({ id: 1, x: 100, y: 100, t: 60 });
    s.r.down({ id: 2, x: 110, y: 108, t: 200 });
    s.r.up({ id: 2, x: 110, y: 108, t: 260 });
    expect(s.out.map((g) => g.kind)).toEqual(['tap', 'tap']);
    expect(s.out[1]).toEqual({ kind: 'tap', x: 100, y: 100, count: 2 });
  });

  it('two slow taps are two single taps', () => {
    s.r.down({ id: 1, x: 100, y: 100, t: 0 });
    s.r.up({ id: 1, x: 100, y: 100, t: 60 });
    s.r.down({ id: 2, x: 100, y: 100, t: 900 });
    s.r.up({ id: 2, x: 100, y: 100, t: 960 });
    expect(s.out.every((g) => g.kind === 'tap' && g.count === 1)).toBe(true);
  });

  it('long press emits a right-click gesture and no tap', () => {
    s.r.down({ id: 1, x: 50, y: 60, t: 0 });
    s.timers.advance(600);
    s.r.up({ id: 1, x: 50, y: 60, t: 650 });
    expect(s.out).toEqual([{ kind: 'longPress', x: 50, y: 60 }]);
  });

  it('dragging becomes a mouse drag and never a click', () => {
    s.r.down({ id: 1, x: 10, y: 10, t: 0 });
    s.r.move({ id: 1, x: 40, y: 10, t: 30 });
    s.r.move({ id: 1, x: 80, y: 20, t: 60 });
    s.r.up({ id: 1, x: 80, y: 20, t: 90 });
    expect(s.out.map((g) => g.kind)).toEqual(['dragStart', 'dragMove', 'dragMove', 'dragEnd']);
    expect(s.out[0]).toMatchObject({ x: 10, y: 10 });
  });

  it('small jitter under the slop is still a tap', () => {
    s.r.down({ id: 1, x: 10, y: 10, t: 0 });
    s.r.move({ id: 1, x: 15, y: 13, t: 20 });
    s.r.up({ id: 1, x: 15, y: 13, t: 60 });
    expect(s.out.map((g) => g.kind)).toEqual(['tap']);
  });

  it('two-finger vertical move scrolls and sends no click when fingers lift', () => {
    s.r.down({ id: 1, x: 100, y: 300, t: 0 });
    s.r.down({ id: 2, x: 200, y: 300, t: 10 });
    s.r.move({ id: 1, x: 100, y: 260, t: 30 });
    s.r.move({ id: 2, x: 200, y: 260, t: 31 });
    s.r.move({ id: 1, x: 100, y: 220, t: 60 });
    s.r.up({ id: 1, x: 100, y: 220, t: 80 });
    s.r.up({ id: 2, x: 200, y: 260, t: 90 });
    const kinds = s.out.map((g) => g.kind);
    expect(kinds).toContain('scroll');
    expect(kinds).not.toContain('tap');
    expect(kinds).not.toContain('dragStart');
  });

  it('pinch zooms instead of scrolling', () => {
    s.r.down({ id: 1, x: 100, y: 300, t: 0 });
    s.r.down({ id: 2, x: 200, y: 300, t: 10 });
    s.r.move({ id: 2, x: 260, y: 300, t: 40 });
    s.r.move({ id: 2, x: 300, y: 300, t: 60 });
    const pinches = s.out.filter((g) => g.kind === 'pinch');
    expect(pinches.length).toBeGreaterThan(0);
    expect(s.out.some((g) => g.kind === 'scroll')).toBe(false);
  });

  it('a second finger during a drag ends the drag cleanly', () => {
    s.r.down({ id: 1, x: 10, y: 10, t: 0 });
    s.r.move({ id: 1, x: 60, y: 10, t: 30 });
    s.r.down({ id: 2, x: 200, y: 200, t: 40 });
    expect(s.out.map((g) => g.kind)).toEqual(['dragStart', 'dragMove', 'dragEnd']);
  });

  it('pointer cancel during a drag releases the button', () => {
    s.r.down({ id: 1, x: 10, y: 10, t: 0 });
    s.r.move({ id: 1, x: 60, y: 10, t: 30 });
    s.r.cancel(1);
    expect(s.out.map((g) => g.kind)).toEqual(['dragStart', 'dragMove', 'dragEnd', 'cancel']);
  });
});

describe('two-finger drag while zoomed', () => {
  it('pans the view by default', () => {
    const s = setup({}, true);
    swipe(s.r, 40, 0);
    expect(s.out.some((g) => g.kind === 'pan')).toBe(true);
    expect(s.out.some((g) => g.kind === 'scroll')).toBe(false);
  });

  it('scrolls when the preference says so', () => {
    const s = setup({ twoFingerWhenZoomed: 'scroll' }, true);
    swipe(s.r, 0, -50);
    expect(s.out.some((g) => g.kind === 'scroll')).toBe(true);
  });
});

describe('touchpad mode', () => {
  it('one-finger move is relative movement, not a drag', () => {
    const s = setup({ mode: 'touchpad' });
    s.r.down({ id: 1, x: 10, y: 10, t: 0 });
    s.r.move({ id: 1, x: 30, y: 15, t: 20 });
    s.r.move({ id: 1, x: 35, y: 15, t: 40 });
    s.r.up({ id: 1, x: 35, y: 15, t: 60 });
    expect(s.out.map((g) => g.kind)).toEqual(['move', 'move']);
    expect(s.out[1]).toEqual({ kind: 'move', dx: 5, dy: 0 });
  });

  it('two-finger tap is a right click', () => {
    const s = setup({ mode: 'touchpad' });
    s.r.down({ id: 1, x: 100, y: 100, t: 0 });
    s.r.down({ id: 2, x: 150, y: 100, t: 10 });
    s.r.up({ id: 1, x: 100, y: 100, t: 80 });
    s.r.up({ id: 2, x: 150, y: 100, t: 90 });
    expect(s.out.map((g) => g.kind)).toEqual(['twoFingerTap']);
  });

  it('hold then move drags with the button held', () => {
    const s = setup({ mode: 'touchpad' });
    s.r.down({ id: 1, x: 10, y: 10, t: 0 });
    s.timers.advance(600);
    s.r.move({ id: 1, x: 40, y: 10, t: 700 });
    s.r.up({ id: 1, x: 40, y: 10, t: 800 });
    expect(s.out.map((g) => g.kind)).toEqual(['longPress', 'dragStart', 'move', 'dragEnd']);
  });
});

describe('scroll and acceleration helpers', () => {
  it('finger up scrolls the page down (negative wheel)', () => {
    expect(scrollToWheel(0, -80).dy).toBe(-2);
    expect(scrollToWheel(0, -80, true).dy).toBe(2);
  });

  it('acceleration preserves direction and grows with speed', () => {
    expect(accelerate(-2, 1)).toBeLessThan(0);
    expect(Math.abs(accelerate(30, 1)) / 30).toBeGreaterThan(Math.abs(accelerate(2, 1)) / 2);
  });
});
