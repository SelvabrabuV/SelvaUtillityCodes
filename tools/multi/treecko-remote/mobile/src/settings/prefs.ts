import type { Quality } from '../contracts/protocol';
import type { MouseMode } from '../controls/gestures';

/** A paired PC. The private key lives in IndexedDB under keyId; nothing secret is stored here. */
export interface DesktopEntry {
  baseUrl: string;
  desktopId: string;
  desktopName: string;
  deviceId: string;
  keyId: string;
  pairedAt: string;
}

export interface Prefs {
  quality: Quality;
  mouseMode: MouseMode;
  touchpadSensitivity: number;
  longPressMs: number;
  twoFingerWhenZoomed: 'pan' | 'scroll';
  invertScroll: boolean;
  forceRelay: boolean;
  showStats: boolean;
  haptics: boolean;
  deviceName: string;
}

export const defaultPrefs: Prefs = {
  quality: 'auto',
  mouseMode: 'direct',
  touchpadSensitivity: 1.6,
  longPressMs: 550,
  twoFingerWhenZoomed: 'pan',
  invertScroll: false,
  forceRelay: false,
  showStats: false,
  haptics: true,
  deviceName: guessDeviceName(),
};

function guessDeviceName(): string {
  if (typeof navigator === 'undefined') return 'Phone';
  const ua = navigator.userAgent;
  const m = /Android [\d.]+; ([^;)]+)/.exec(ua);
  if (m) return m[1].replace(/ Build.*/, '').trim();
  if (/Android/.test(ua)) return 'Android phone';
  return 'Browser';
}

const PREFS_KEY = 'treecko.prefs.v1';
const DESKTOPS_KEY = 'treecko.desktops.v1';

function read<T>(key: string, fallback: T): T {
  try {
    const raw = localStorage.getItem(key);
    return raw ? (JSON.parse(raw) as T) : fallback;
  } catch {
    return fallback;
  }
}

function write(key: string, value: unknown): void {
  try {
    localStorage.setItem(key, JSON.stringify(value));
  } catch {
    /* storage may be unavailable (private mode); the app still works for this session */
  }
}

export function loadPrefs(): Prefs {
  return { ...defaultPrefs, ...read<Partial<Prefs>>(PREFS_KEY, {}) };
}

export function savePrefs(p: Prefs): void {
  write(PREFS_KEY, p);
}

export function loadDesktops(): DesktopEntry[] {
  return read<DesktopEntry[]>(DESKTOPS_KEY, []);
}

export function saveDesktops(list: DesktopEntry[]): void {
  write(DESKTOPS_KEY, list);
}

export function upsertDesktop(entry: DesktopEntry): DesktopEntry[] {
  const list = loadDesktops().filter((d) => !(d.baseUrl === entry.baseUrl && d.desktopId === entry.desktopId));
  list.unshift(entry);
  saveDesktops(list);
  return list;
}

export function removeDesktop(entry: DesktopEntry): DesktopEntry[] {
  const list = loadDesktops().filter((d) => d !== entry && !(d.baseUrl === entry.baseUrl && d.desktopId === entry.desktopId));
  saveDesktops(list);
  return list;
}

/** The agent that served this page. */
export function currentOrigin(): string {
  return typeof location === 'undefined' ? '' : location.origin;
}
