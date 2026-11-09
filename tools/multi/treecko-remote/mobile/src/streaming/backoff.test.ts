import { describe, expect, it } from 'vitest';
import { backoffDelay, CloseCodes, onClose } from './backoff';

describe('reconnect backoff', () => {
  it('grows exponentially and is capped', () => {
    const mid = () => 0.5;
    expect(backoffDelay(0, 1000, 15000, mid)).toBe(750);
    expect(backoffDelay(1, 1000, 15000, mid)).toBe(1500);
    expect(backoffDelay(3, 1000, 15000, mid)).toBe(6000);
    expect(backoffDelay(10, 1000, 15000, () => 1)).toBe(15000);
  });

  it('never drops below half the current ceiling', () => {
    expect(backoffDelay(2, 1000, 15000, () => 0)).toBe(2000);
  });
});

describe('close handling', () => {
  it('re-authenticates on 4401', () => {
    expect(onClose(CloseCodes.Unauthorized, '')).toEqual({ retry: true, reauth: true, slow: false });
  });

  it('stops when remote access is off', () => {
    expect(onClose(CloseCodes.Forbidden, 'Remote access is turned off on the PC.')).toEqual({ retry: false, reason: 'Remote access is turned off on the PC.' });
  });

  it('backs off slowly when another device is in control', () => {
    expect(onClose(CloseCodes.Busy, 'busy')).toMatchObject({ retry: true, slow: true });
  });

  it('retries normal network drops', () => {
    expect(onClose(1006, '')).toEqual({ retry: true, reauth: false, slow: false });
  });
});
