import { describe, expect, it } from "vitest";
import { clock, mergeLines } from "./format";
import { actionFor, SHORTCUTS } from "./shortcuts";
import type { Line } from "./types";

const line = (id: number, timestamp: string, x: Partial<Line> = {}) => ({ id, timestamp, sequence: id, ingest_no: id, revision: 0, text: `t${id}`, ...x }) as Line;

describe("transcript order", () => {
  it("sorts late lines into place and replaces by id", () => {
    const a = mergeLines([line(1, "10:00"), line(3, "10:02")], [line(2, "10:01"), line(3, "10:02", { text: "final" })]);
    expect(a.map((l) => l.id)).toEqual([1, 2, 3]);
    expect(a[2].text).toBe("final");
  });
  it("ignores an older revision that arrives late", () => {
    expect(mergeLines([line(1, "10:00", { revision: 2, text: "new" })], [line(1, "10:00", { revision: 1, text: "old" })])[0].text).toBe("new");
  });
});
describe("clock", () => {
  it("formats", () => { expect([clock(0), clock(65), clock(3725)]).toEqual(["0:00", "1:05", "1:02:05"]); });
});
describe("shortcuts", () => {
  const ev = (code: string, m = {}) => ({ altKey: true, ctrlKey: false, metaKey: false, code, ...m });
  it("needs Alt alone, so AltGr typing is safe", () => {
    expect(actionFor(ev("KeyH"))).toBe("harder");
    expect(actionFor(ev("KeyH", { altKey: false }))).toBeNull();
    expect(actionFor(ev("KeyH", { ctrlKey: true }))).toBeNull();
    expect(actionFor(ev("BracketLeft"))).toBe("left");
  });
  it("has no duplicate keys", () => { expect(new Set(SHORTCUTS.map((s) => s.key)).size).toBe(SHORTCUTS.length); });
});
