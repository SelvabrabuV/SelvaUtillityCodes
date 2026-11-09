import { describe, expect, it } from 'vitest';
import { clampView, fitView, fromNormalized, panBy, relayout, toNormalized, zoomAt, type Layout } from './viewport';

const portrait: Layout = { container: { width: 400, height: 800 }, content: { width: 1920, height: 1080 } };
const landscape: Layout = { container: { width: 800, height: 400 }, content: { width: 1920, height: 1080 } };

describe('viewport mapping', () => {
  it('letterboxes a 16:9 desktop in portrait and maps the picture corners to 0 and 1', () => {
    const v = fitView(portrait);
    expect(v.zoom).toBe(1);
    const h = 400 * (1080 / 1920); // 225
    expect(v.offsetY).toBeCloseTo((800 - h) / 2);
    expect(toNormalized(portrait, v, 0, v.offsetY)).toEqual({ x: 0, y: 0 });
    const br = toNormalized(portrait, v, 400, v.offsetY + h)!;
    expect(br.x).toBeCloseTo(1);
    expect(br.y).toBeCloseTo(1);
  });

  it('ignores taps in the letterbox but clamps drags into the picture', () => {
    const v = fitView(portrait);
    expect(toNormalized(portrait, v, 200, 10)).toBeNull();
    expect(toNormalized(portrait, v, 200, 10, true)).toEqual({ x: 0.5, y: 0 });
  });

  it('pillarboxes in landscape', () => {
    const v = fitView(landscape);
    const w = 400 * (1920 / 1080);
    expect(v.offsetX).toBeCloseTo((800 - w) / 2);
    expect(toNormalized(landscape, v, 400, 200)).toEqual({ x: 0.5, y: 0.5 });
  });

  it('keeps the point under the fingers fixed while zooming', () => {
    const v0 = fitView(landscape);
    const before = toNormalized(landscape, v0, 500, 150)!;
    const v1 = zoomAt(landscape, v0, 3, 500, 150);
    const after = toNormalized(landscape, v1, 500, 150)!;
    expect(after.x).toBeCloseTo(before.x, 6);
    expect(after.y).toBeCloseTo(before.y, 6);
    expect(v1.zoom).toBe(3);
  });

  it('maps correctly after zoom and pan', () => {
    let v = zoomAt(portrait, fitView(portrait), 4, 200, 400);
    v = panBy(portrait, v, -100, 0);
    const p = toNormalized(portrait, v, 123, 456)!;
    const back = fromNormalized(portrait, v, p.x, p.y);
    expect(back.x).toBeCloseTo(123);
    expect(back.y).toBeCloseTo(456);
  });

  it('clamps pan so zoomed content always covers the screen', () => {
    const v = zoomAt(landscape, fitView(landscape), 2, 400, 200);
    const far = panBy(landscape, v, 10_000, 10_000);
    expect(far.offsetX).toBe(0);
    expect(far.offsetY).toBe(0);
    const farOther = panBy(landscape, v, -10_000, -10_000);
    const w = (400 * 1920) / 1080 * 2;
    expect(farOther.offsetX).toBeCloseTo(800 - w);
    expect(farOther.offsetY).toBeCloseTo(400 - 800);
  });

  it('limits zoom to 1..6', () => {
    expect(clampView(landscape, { zoom: 0.2, offsetX: 0, offsetY: 0 }).zoom).toBe(1);
    expect(zoomAt(landscape, fitView(landscape), 50, 0, 0).zoom).toBe(6);
  });

  it('keeps the same spot centred when the phone rotates', () => {
    let v = zoomAt(portrait, fitView(portrait), 3, 300, 420);
    const centreBefore = toNormalized(portrait, v, 200, 400, true)!;
    v = relayout(portrait, v, landscape);
    const centreAfter = toNormalized(landscape, v, 400, 200, true)!;
    expect(centreAfter.x).toBeCloseTo(centreBefore.x, 2);
    expect(v.zoom).toBe(3);
  });

  it('refits when not zoomed and the stream resolution changes', () => {
    const v = relayout(portrait, fitView(portrait), { ...portrait, content: { width: 1280, height: 1024 } });
    expect(v.zoom).toBe(1);
    expect(toNormalized({ ...portrait, content: { width: 1280, height: 1024 } }, v, 200, 400)).toEqual({ x: 0.5, y: 0.5 });
  });
});
