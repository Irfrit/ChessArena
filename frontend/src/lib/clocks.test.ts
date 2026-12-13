import { describe, expect, it } from 'vitest';
import { formatSecs, parseClockSecs, tickingRemaining } from './clocks';

describe('parseClockSecs', () => {
  it('parses hh:mm:ss server spans', () => {
    expect(parseClockSecs('00:03:00.1234567')).toBeCloseTo(180.1234567);
    expect(parseClockSecs('00:10:00')).toBe(600);
    expect(parseClockSecs('01:02:03')).toBe(3723);
  });

  it('includes fractional seconds (so 02:59.999 displays as 03:00 until a full second passes)', () => {
    expect(parseClockSecs('00:00:05.5')).toBeCloseTo(5.5);
    expect(formatSecs(parseClockSecs('00:02:59.9999999'))).toBe('03:00');
    expect(formatSecs(parseClockSecs('00:03:00.0000000'))).toBe('03:00');
  });

  it('returns 0 for unparseable input', () => {
    expect(parseClockSecs('garbage')).toBe(0);
    expect(parseClockSecs('')).toBe(0);
  });
});

describe('formatSecs', () => {
  it('formats minutes:seconds with padding', () => {
    expect(formatSecs(180)).toBe('03:00');
    expect(formatSecs(61)).toBe('01:01');
    expect(formatSecs(5)).toBe('00:05');
  });

  it('shows total minutes beyond 59 (classical clocks)', () => {
    expect(formatSecs(3661)).toBe('61:01');
  });

  it('ceilings so a live clock does not flash 00:00 early', () => {
    expect(formatSecs(0.2)).toBe('00:01');
    expect(formatSecs(59.1)).toBe('01:00');
  });

  it('clamps negatives to zero', () => {
    expect(formatSecs(-3)).toBe('00:00');
    expect(formatSecs(0)).toBe('00:00');
  });
});

describe('tickingRemaining', () => {
  it('ticks down only the side to move in a live game', () => {
    expect(tickingRemaining(180, true, true, 5000)).toBe(175);
    expect(tickingRemaining(180, false, true, 5000)).toBe(180);
  });

  it('does not tick when the game is not live', () => {
    expect(tickingRemaining(180, true, false, 60000)).toBe(180);
  });

  it('never goes below zero', () => {
    expect(tickingRemaining(3, true, true, 10000)).toBe(0);
  });
});
