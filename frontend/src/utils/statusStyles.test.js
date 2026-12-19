import { describe, it, expect } from 'vitest';
import {
  canExpireAt,
  isEventExpired,
  isShowExpired,
  isTierExpired
} from './statusStyles';

describe('statusStyles expiration helpers', () => {
  it('enforces current time >= show/event end time to allow expiration', () => {
    const endIso = '2026-12-20T20:00:00.000Z';
    const endMs = new Date(endIso).getTime();

    expect(canExpireAt(endIso, null, endMs - 1000)).toBe(false);
    expect(canExpireAt(endIso, null, endMs)).toBe(true);
    expect(canExpireAt(endIso, null, endMs + 1000)).toBe(true);
  });

  it('detects expired events, shows, and cascaded ticket tiers', () => {
    const future = '2026-12-25T20:00:00.000Z';
    const past = '2026-12-10T20:00:00.000Z';
    const nowMs = new Date('2026-12-19T12:00:00.000Z').getTime();

    expect(isEventExpired({ status: 'Expired', endDateUtc: future }, nowMs)).toBe(true);
    expect(isEventExpired({ status: 'Live', endDateUtc: future }, nowMs)).toBe(false);

    expect(isShowExpired({ isExpired: true, endTimeUtc: future }, nowMs)).toBe(true);
    expect(isShowExpired({ isExpired: false, endTimeUtc: past }, nowMs)).toBe(true);

    expect(
      isTierExpired(
        { status: 'Available' },
        { isExpired: true, endTimeUtc: future },
        { status: 'Live', endDateUtc: future },
        nowMs
      )
    ).toBe(true);
  });
});
