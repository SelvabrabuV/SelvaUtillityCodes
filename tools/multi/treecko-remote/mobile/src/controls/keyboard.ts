/**
 * Keyboard helpers.
 *
 * Android soft keyboards rarely send usable keydown events (keyCode 229) and edit text with
 * composition and autocorrect. So the hidden text field is diffed instead: whatever changed
 * between the previous and current value becomes backspaces plus inserted text. The field is
 * reset to a one-space sentinel so Backspace on an "empty" field still produces an edit.
 */

export const SENTINEL = ' ';

export interface TextDiff {
  backspaces: number;
  text: string;
}

/** Edit needed to turn prev into next, assuming edits happen at the end (true for IME input). */
export function diffInput(prev: string, next: string): TextDiff {
  let i = 0;
  const max = Math.min(prev.length, next.length);
  while (i < max && prev.charCodeAt(i) === next.charCodeAt(i)) i++;
  // Do not split a surrogate pair.
  if (i > 0 && i < prev.length && isHighSurrogate(prev.charCodeAt(i - 1))) i--;
  return { backspaces: countCodePoints(prev.slice(i)), text: next.slice(i) };
}

function isHighSurrogate(c: number): boolean {
  return c >= 0xd800 && c <= 0xdbff;
}

function countCodePoints(s: string): number {
  let n = 0;
  for (const _ of s) n++;
  return n;
}

export type Modifier = 'Control' | 'Alt' | 'Shift' | 'Meta';

export interface ModifierState {
  latched: Set<Modifier>;
  locked: Set<Modifier>;
}

export function emptyModifiers(): ModifierState {
  return { latched: new Set(), locked: new Set() };
}

/** Tap a modifier: off → latched (one key) → locked → off. */
export function toggleModifier(s: ModifierState, m: Modifier): ModifierState {
  const latched = new Set(s.latched);
  const locked = new Set(s.locked);
  if (locked.has(m)) locked.delete(m);
  else if (latched.has(m)) {
    latched.delete(m);
    locked.add(m);
  } else latched.add(m);
  return { latched, locked };
}

export function activeModifiers(s: ModifierState): Modifier[] {
  const order: Modifier[] = ['Control', 'Alt', 'Shift', 'Meta'];
  return order.filter((m) => s.latched.has(m) || s.locked.has(m));
}

/** After a key is sent, latched modifiers release; locked ones stay. */
export function consumeModifiers(s: ModifierState): ModifierState {
  return { latched: new Set(), locked: new Set(s.locked) };
}

/** What to send for one typed character given active modifiers. */
export type KeyAction =
  | { t: 'text'; s: string }
  | { t: 'key'; k: string; a: 'press' }
  | { t: 'combo'; keys: string[] };

export function actionForText(text: string, mods: Modifier[]): KeyAction[] {
  if (mods.length === 0) return [{ t: 'text', s: text }];
  // Shift alone: the soft keyboard already produced the right character; just upper-case letters.
  if (mods.length === 1 && mods[0] === 'Shift') return [{ t: 'text', s: text.replace(/[a-z]/g, (c) => c.toUpperCase()) }];
  // Ctrl/Alt/Win (+Shift): each character becomes a shortcut, e.g. Ctrl latched + "c" → Ctrl+C.
  const actions: KeyAction[] = [];
  for (const ch of text) {
    const key = ch === ' ' ? 'Space' : /[a-z]/i.test(ch) ? ch.toUpperCase() : ch;
    actions.push({ t: 'combo', keys: [...mods, key] });
  }
  return actions;
}

/** Physical (Bluetooth) keyboard: keys we forward as key presses rather than text. */
const SPECIAL_KEYS = new Set([
  'Enter', 'Backspace', 'Tab', 'Escape', 'Delete', 'Insert', 'Home', 'End', 'PageUp', 'PageDown',
  'ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'PrintScreen', 'ContextMenu', 'CapsLock',
  'F1', 'F2', 'F3', 'F4', 'F5', 'F6', 'F7', 'F8', 'F9', 'F10', 'F11', 'F12',
]);

export interface KeyLike {
  key: string;
  ctrlKey: boolean;
  altKey: boolean;
  metaKey: boolean;
  shiftKey: boolean;
}

/**
 * Maps a hardware keydown to an action, or null when the text field should handle it
 * (plain printable characters arrive through the input/diff path).
 */
export function actionForKeyDown(e: KeyLike): KeyAction | null {
  if (e.key === 'Unidentified' || e.key === 'Process' || e.key === 'Dead') return null;
  const mods: string[] = [];
  if (e.ctrlKey) mods.push('Control');
  if (e.altKey) mods.push('Alt');
  if (e.metaKey) mods.push('Meta');
  const isModifierKey = ['Control', 'Alt', 'Shift', 'Meta', 'OS'].includes(e.key);
  if (isModifierKey) return null;
  if (mods.length > 0) {
    if (e.shiftKey) mods.push('Shift');
    const key = e.key.length === 1 ? (e.key === ' ' ? 'Space' : e.key.toUpperCase()) : e.key;
    return { t: 'combo', keys: [...mods, key] };
  }
  if (SPECIAL_KEYS.has(e.key)) {
    if (e.shiftKey && e.key !== 'Shift') return { t: 'combo', keys: ['Shift', e.key] };
    return { t: 'key', k: e.key, a: 'press' };
  }
  return null;
}

/** Shortcut buttons on the toolbar. */
export const SHORTCUTS: { label: string; keys: string[] }[] = [
  { label: 'Ctrl+C', keys: ['Control', 'C'] },
  { label: 'Ctrl+V', keys: ['Control', 'V'] },
  { label: 'Ctrl+X', keys: ['Control', 'X'] },
  { label: 'Ctrl+A', keys: ['Control', 'A'] },
  { label: 'Ctrl+Z', keys: ['Control', 'Z'] },
  { label: 'Ctrl+S', keys: ['Control', 'S'] },
  { label: 'Alt+Tab', keys: ['Alt', 'Tab'] },
  { label: 'Win', keys: ['Meta'] },
  { label: 'Win+D', keys: ['Meta', 'D'] },
  { label: 'Win+E', keys: ['Meta', 'E'] },
  { label: 'Alt+F4', keys: ['Alt', 'F4'] },
  { label: 'Ctrl+Shift+Esc', keys: ['Control', 'Shift', 'Escape'] },
];

export const SPECIAL_KEY_ROW = ['Escape', 'Tab', 'ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'Delete', 'Home', 'End', 'PageUp', 'PageDown'];
