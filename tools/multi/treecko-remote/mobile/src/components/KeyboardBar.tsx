import { useEffect, useRef, useState } from 'react';
import type { InputEvent } from '../contracts/protocol';
import {
  actionForKeyDown, actionForText, activeModifiers, consumeModifiers, diffInput, emptyModifiers, SENTINEL, SHORTCUTS,
  SPECIAL_KEY_ROW, toggleModifier, type KeyAction, type Modifier, type ModifierState,
} from '../controls/keyboard';

interface Props {
  send: (e: InputEvent) => void;
  open: boolean;
  onClose: () => void;
}

const KEY_LABELS: Record<string, string> = {
  Escape: 'Esc', Tab: 'Tab', ArrowUp: '↑', ArrowDown: '↓', ArrowLeft: '←', ArrowRight: '→', Delete: 'Del',
  Home: 'Home', End: 'End', PageUp: 'PgUp', PageDown: 'PgDn',
};

const MODIFIERS: { m: Modifier; label: string }[] = [
  { m: 'Control', label: 'Ctrl' },
  { m: 'Alt', label: 'Alt' },
  { m: 'Shift', label: 'Shift' },
  { m: 'Meta', label: 'Win' },
];

/**
 * Remote keyboard: a hidden text field raises the Android keyboard; edits are diffed into
 * text and backspaces. Sticky modifiers (tap = next key, tap twice = lock), special keys,
 * and common shortcuts sit in scrollable rows above the soft keyboard.
 */
export function KeyboardBar({ send, open, onClose }: Props) {
  const inputRef = useRef<HTMLTextAreaElement>(null);
  const prev = useRef(SENTINEL);
  const composing = useRef(false);
  const [mods, setMods] = useState<ModifierState>(emptyModifiers());
  const [showF, setShowF] = useState(false);
  const modsRef = useRef(mods);
  modsRef.current = mods;

  useEffect(() => {
    if (open) {
      reset();
      inputRef.current?.focus();
    } else inputRef.current?.blur();
  }, [open]);

  function reset() {
    if (inputRef.current) inputRef.current.value = SENTINEL;
    prev.current = SENTINEL;
  }

  function run(actions: KeyAction[]) {
    for (const a of actions) {
      if (a.t === 'text') send({ t: 'text', s: a.s });
      else if (a.t === 'key') send({ t: 'key', k: a.k, a: 'press' });
      else send({ t: 'combo', keys: a.keys });
    }
  }

  function pressKey(key: string) {
    const active = activeModifiers(modsRef.current);
    if (active.length > 0) send({ t: 'combo', keys: [...active, key] });
    else send({ t: 'key', k: key, a: 'press' });
    setMods(consumeModifiers(modsRef.current));
    inputRef.current?.focus();
  }

  function onInput() {
    const el = inputRef.current!;
    if (composing.current) return; // wait for compositionend; avoids sending half-composed words
    const next = el.value;
    const d = diffInput(prev.current, next);
    for (let i = 0; i < d.backspaces; i++) send({ t: 'key', k: 'Backspace', a: 'press' });
    if (d.text) {
      const parts = d.text.split('\n');
      parts.forEach((part, i) => {
        if (part) run(actionForText(part, activeModifiers(modsRef.current)));
        if (i < parts.length - 1) send({ t: 'key', k: 'Enter', a: 'press' });
      });
      if (activeModifiers(modsRef.current).length > 0) setMods(consumeModifiers(modsRef.current));
    }
    prev.current = next;
    // Keep the field short; long buffers make Android IMEs sluggish.
    if (next.length > 40 || next.length === 0 || next.endsWith('\n')) reset();
  }

  if (!open) return null;
  const active = new Set(activeModifiers(mods));
  return (
    <div className="keyboard-bar">
      <textarea
        ref={inputRef}
        className="hidden-input"
        autoCapitalize="off"
        autoComplete="off"
        autoCorrect="off"
        spellCheck={false}
        enterKeyHint="enter"
        defaultValue={SENTINEL}
        onInput={onInput}
        onCompositionStart={() => (composing.current = true)}
        onCompositionEnd={() => {
          composing.current = false;
          onInput();
        }}
        onKeyDown={(e) => {
          const a = actionForKeyDown(e);
          if (a) {
            e.preventDefault();
            run([a]);
          }
        }}
        onBlur={() => {
          // Keep focus while the bar is open (tapping our own buttons blurs briefly).
          setTimeout(() => {
            if (open && document.activeElement !== inputRef.current) inputRef.current?.focus({ preventScroll: true });
          }, 0);
        }}
      />
      <div className="key-row">
        {MODIFIERS.map(({ m, label }) => (
          <button
            key={m}
            className={`key ${active.has(m) ? (mods.locked.has(m) ? 'locked' : 'latched') : ''}`}
            onPointerDown={(e) => e.preventDefault()}
            onClick={() => setMods(toggleModifier(mods, m))}
          >
            {label}
          </button>
        ))}
        {SPECIAL_KEY_ROW.map((k) => (
          <button key={k} className="key" onPointerDown={(e) => e.preventDefault()} onClick={() => pressKey(k)}>
            {KEY_LABELS[k] ?? k}
          </button>
        ))}
        <button className="key" onPointerDown={(e) => e.preventDefault()} onClick={() => setShowF(!showF)}>
          F1–12
        </button>
        <button className="key close" onPointerDown={(e) => e.preventDefault()} onClick={onClose} aria-label="Hide keyboard">
          ⌄
        </button>
      </div>
      {showF && (
        <div className="key-row">
          {Array.from({ length: 12 }, (_, i) => `F${i + 1}`).map((k) => (
            <button key={k} className="key" onPointerDown={(e) => e.preventDefault()} onClick={() => pressKey(k)}>
              {k}
            </button>
          ))}
        </div>
      )}
      <div className="key-row">
        {SHORTCUTS.map((s) => (
          <button
            key={s.label}
            className="key shortcut"
            onPointerDown={(e) => e.preventDefault()}
            onClick={() => send(s.keys.length === 1 ? { t: 'key', k: s.keys[0], a: 'press' } : { t: 'combo', keys: s.keys })}
          >
            {s.label}
          </button>
        ))}
      </div>
    </div>
  );
}
