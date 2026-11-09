/**
 * Maps between the phone screen and the streamed monitor.
 *
 * The stream is fitted into the container with letterboxing (aspect ratio preserved),
 * then zoomed and panned locally. Everything sent to the agent is normalized 0..1 within
 * the monitor, so the agent never needs to know the phone's size, zoom, pan, or orientation.
 */

export interface Size {
  width: number;
  height: number;
}

export interface ViewState {
  /** 1 = fit to screen. */
  zoom: number;
  /** Top-left of the zoomed content, in container CSS pixels. */
  offsetX: number;
  offsetY: number;
}

export interface Layout {
  container: Size;
  /** Stream (monitor) size in pixels; only the aspect ratio matters. */
  content: Size;
}

export const MIN_ZOOM = 1;
export const MAX_ZOOM = 6;

/** Size of the content at zoom 1 (fitted into the container). */
export function baseSize(l: Layout): Size {
  const { container: c, content: v } = l;
  if (v.width <= 0 || v.height <= 0 || c.width <= 0 || c.height <= 0) return { width: 0, height: 0 };
  const s = Math.min(c.width / v.width, c.height / v.height);
  return { width: v.width * s, height: v.height * s };
}

/** Fit-to-screen view, centred (letterboxed). */
export function fitView(l: Layout): ViewState {
  const b = baseSize(l);
  return { zoom: 1, offsetX: (l.container.width - b.width) / 2, offsetY: (l.container.height - b.height) / 2 };
}

/** Rectangle where the (zoomed) content is drawn, in container pixels. */
export function contentRect(l: Layout, v: ViewState): { x: number; y: number; width: number; height: number } {
  const b = baseSize(l);
  return { x: v.offsetX, y: v.offsetY, width: b.width * v.zoom, height: b.height * v.zoom };
}

/**
 * Container point → normalized monitor coordinate. Returns null when the point is in the
 * letterbox (outside the picture) unless clamp is true, which is what drags want.
 */
export function toNormalized(l: Layout, v: ViewState, x: number, y: number, clamp = false): { x: number; y: number } | null {
  const r = contentRect(l, v);
  if (r.width <= 0 || r.height <= 0) return null;
  let nx = (x - r.x) / r.width;
  let ny = (y - r.y) / r.height;
  if (clamp) {
    nx = Math.min(1, Math.max(0, nx));
    ny = Math.min(1, Math.max(0, ny));
    return { x: nx, y: ny };
  }
  if (nx < 0 || nx > 1 || ny < 0 || ny > 1) return null;
  return { x: nx, y: ny };
}

/** Normalized monitor coordinate → container point (inverse of toNormalized). */
export function fromNormalized(l: Layout, v: ViewState, nx: number, ny: number): { x: number; y: number } {
  const r = contentRect(l, v);
  return { x: r.x + nx * r.width, y: r.y + ny * r.height };
}

/**
 * Keeps the content on screen: when it is larger than the container it must cover it,
 * when smaller it is centred.
 */
export function clampView(l: Layout, v: ViewState): ViewState {
  const b = baseSize(l);
  const zoom = Math.min(MAX_ZOOM, Math.max(MIN_ZOOM, v.zoom));
  const w = b.width * zoom;
  const h = b.height * zoom;
  const cw = l.container.width;
  const ch = l.container.height;
  const offsetX = w <= cw ? (cw - w) / 2 : Math.min(0, Math.max(cw - w, v.offsetX));
  const offsetY = h <= ch ? (ch - h) / 2 : Math.min(0, Math.max(ch - h, v.offsetY));
  return { zoom, offsetX, offsetY };
}

/** Zooms around a focus point so the pixel under the finger stays put. */
export function zoomAt(l: Layout, v: ViewState, newZoom: number, focusX: number, focusY: number): ViewState {
  const z = Math.min(MAX_ZOOM, Math.max(MIN_ZOOM, newZoom));
  const u = (focusX - v.offsetX) / v.zoom;
  const w = (focusY - v.offsetY) / v.zoom;
  return clampView(l, { zoom: z, offsetX: focusX - u * z, offsetY: focusY - w * z });
}

export function panBy(l: Layout, v: ViewState, dx: number, dy: number): ViewState {
  return clampView(l, { ...v, offsetX: v.offsetX + dx, offsetY: v.offsetY + dy });
}

/**
 * Re-applies a view after the container or stream size changed (rotation, keyboard opening,
 * resolution change), keeping the same normalized point in the centre.
 */
export function relayout(prev: Layout, v: ViewState, next: Layout): ViewState {
  if (v.zoom <= 1.001) return fitView(next);
  const centre = toNormalized(prev, v, prev.container.width / 2, prev.container.height / 2, true) ?? { x: 0.5, y: 0.5 };
  const b = baseSize(next);
  const w = b.width * v.zoom;
  const h = b.height * v.zoom;
  return clampView(next, {
    zoom: v.zoom,
    offsetX: next.container.width / 2 - centre.x * w,
    offsetY: next.container.height / 2 - centre.y * h,
  });
}

/** Pans just enough to keep a normalized point (e.g. the cursor in touchpad mode) visible. */
export function ensureVisible(l: Layout, v: ViewState, nx: number, ny: number, margin = 48): ViewState {
  if (v.zoom <= 1.001) return v;
  const p = fromNormalized(l, v, nx, ny);
  let dx = 0;
  let dy = 0;
  if (p.x < margin) dx = margin - p.x;
  else if (p.x > l.container.width - margin) dx = l.container.width - margin - p.x;
  if (p.y < margin) dy = margin - p.y;
  else if (p.y > l.container.height - margin) dy = l.container.height - margin - p.y;
  return dx === 0 && dy === 0 ? v : panBy(l, v, dx, dy);
}
