/**
 * Device identity. Each phone has one ECDSA P-256 key pair per paired PC, generated with
 * WebCrypto as non-extractable: script can sign with it but never read the private key.
 * The CryptoKey objects are stored in IndexedDB (structured clone keeps them non-extractable).
 */

const DB = 'treecko-remote';
const STORE = 'keys';

function openDb(): Promise<IDBDatabase> {
  return new Promise((resolve, reject) => {
    const req = indexedDB.open(DB, 1);
    req.onupgradeneeded = () => req.result.createObjectStore(STORE);
    req.onsuccess = () => resolve(req.result);
    req.onerror = () => reject(req.error);
  });
}

async function tx<T>(mode: IDBTransactionMode, fn: (s: IDBObjectStore) => IDBRequest<T>): Promise<T> {
  const db = await openDb();
  try {
    return await new Promise<T>((resolve, reject) => {
      const t = db.transaction(STORE, mode);
      const r = fn(t.objectStore(STORE));
      r.onsuccess = () => resolve(r.result);
      r.onerror = () => reject(r.error);
    });
  } finally {
    db.close();
  }
}

export function isSecureContextAvailable(): boolean {
  return typeof window !== 'undefined' && window.isSecureContext && !!crypto?.subtle && typeof indexedDB !== 'undefined';
}

/** Creates a fresh key pair for a desktop and returns the public key as base64 SPKI. */
export async function createKeyPair(keyId: string): Promise<string> {
  const pair = await crypto.subtle.generateKey({ name: 'ECDSA', namedCurve: 'P-256' }, false, ['sign', 'verify']);
  await tx('readwrite', (s) => s.put(pair, keyId));
  const spki = await crypto.subtle.exportKey('spki', pair.publicKey);
  return toBase64(new Uint8Array(spki));
}

export async function hasKeyPair(keyId: string): Promise<boolean> {
  return (await tx<CryptoKeyPair | undefined>('readonly', (s) => s.get(keyId))) !== undefined;
}

export async function deleteKeyPair(keyId: string): Promise<void> {
  await tx('readwrite', (s) => s.delete(keyId));
}

/** Signs the challenge payload. WebCrypto returns IEEE P1363 (r||s), which the agent expects. */
export async function sign(keyId: string, payload: string): Promise<string> {
  const pair = await tx<CryptoKeyPair | undefined>('readonly', (s) => s.get(keyId));
  if (!pair) throw new Error('This phone has no key for that PC. Pair again.');
  const sig = await crypto.subtle.sign({ name: 'ECDSA', hash: 'SHA-256' }, pair.privateKey, new TextEncoder().encode(payload));
  return toBase64(new Uint8Array(sig));
}

export function toBase64(bytes: Uint8Array): string {
  let s = '';
  for (const b of bytes) s += String.fromCharCode(b);
  return btoa(s);
}

/** Must match AuthService.BuildPayload in the agent. */
export function challengePayload(deviceId: string, challengeId: string, nonce: string): string {
  return `treecko-remote-auth-v1|${deviceId}|${challengeId}|${nonce}`;
}
