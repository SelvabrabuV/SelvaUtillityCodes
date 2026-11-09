import { describe, expect, it } from 'vitest';
import {
  actionForKeyDown, actionForText, activeModifiers, consumeModifiers, diffInput, emptyModifiers, SENTINEL, toggleModifier,
} from './keyboard';

describe('soft keyboard diffing', () => {
  it('typing appends text', () => {
    expect(diffInput(SENTINEL, SENTINEL + 'h')).toEqual({ backspaces: 0, text: 'h' });
  });

  it('backspace on the sentinel produces one backspace', () => {
    expect(diffInput(SENTINEL, '')).toEqual({ backspaces: 1, text: '' });
  });

  it('autocorrect replacing a word becomes backspaces plus the new word', () => {
    expect(diffInput(' teh', ' the ')).toEqual({ backspaces: 2, text: 'he ' });
  });

  it('emoji surrogate pairs count as one backspace', () => {
    expect(diffInput(' a😀', ' a')).toEqual({ backspaces: 1, text: '' });
    expect(diffInput(' a', ' a😀')).toEqual({ backspaces: 0, text: '😀' });
  });

  it('symbols, digits, and non-Latin text pass through as text', () => {
    expect(diffInput(' ', ' 1250 + 875 = ₹ ü 日本')).toEqual({ backspaces: 0, text: '1250 + 875 = ₹ ü 日本' });
  });
});

describe('sticky modifiers', () => {
  it('tap latches, second tap locks, third tap clears', () => {
    let s = toggleModifier(emptyModifiers(), 'Control');
    expect(s.latched.has('Control')).toBe(true);
    s = toggleModifier(s, 'Control');
    expect(s.locked.has('Control')).toBe(true);
    s = toggleModifier(s, 'Control');
    expect(activeModifiers(s)).toEqual([]);
  });

  it('latched modifiers release after one key, locked ones stay', () => {
    let s = toggleModifier(emptyModifiers(), 'Control');
    s = toggleModifier(toggleModifier(s, 'Alt'), 'Alt');
    s = consumeModifiers(s);
    expect(activeModifiers(s)).toEqual(['Alt']);
  });

  it('Ctrl latched + typed c becomes Ctrl+C', () => {
    expect(actionForText('c', ['Control'])).toEqual([{ t: 'combo', keys: ['Control', 'C'] }]);
  });

  it('Shift alone upper-cases letters as text', () => {
    expect(actionForText('a1', ['Shift'])).toEqual([{ t: 'text', s: 'A1' }]);
  });

  it('no modifiers sends plain text', () => {
    expect(actionForText('Hello from Treecko', [])).toEqual([{ t: 'text', s: 'Hello from Treecko' }]);
  });
});

describe('hardware keyboard', () => {
  const k = (key: string, m: Partial<{ ctrlKey: boolean; altKey: boolean; metaKey: boolean; shiftKey: boolean }> = {}) => ({
    key, ctrlKey: false, altKey: false, metaKey: false, shiftKey: false, ...m,
  });

  it('shortcuts become combos', () => {
    expect(actionForKeyDown(k('a', { ctrlKey: true }))).toEqual({ t: 'combo', keys: ['Control', 'A'] });
    expect(actionForKeyDown(k('Tab', { altKey: true }))).toEqual({ t: 'combo', keys: ['Alt', 'Tab'] });
    expect(actionForKeyDown(k('z', { ctrlKey: true, shiftKey: true }))).toEqual({ t: 'combo', keys: ['Control', 'Shift', 'Z'] });
  });

  it('navigation keys are key presses', () => {
    expect(actionForKeyDown(k('ArrowLeft'))).toEqual({ t: 'key', k: 'ArrowLeft', a: 'press' });
    expect(actionForKeyDown(k('Escape'))).toEqual({ t: 'key', k: 'Escape', a: 'press' });
    expect(actionForKeyDown(k('Tab', { shiftKey: true }))).toEqual({ t: 'combo', keys: ['Shift', 'Tab'] });
  });

  it('printable characters and IME placeholders are left to the text path', () => {
    expect(actionForKeyDown(k('a'))).toBeNull();
    expect(actionForKeyDown(k('Unidentified'))).toBeNull();
    expect(actionForKeyDown(k('Shift', { shiftKey: true }))).toBeNull();
  });
});
