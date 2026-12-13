import { describe, expect, it } from 'vitest';
import { soundForSan } from './sounds';

describe('soundForSan', () => {
  it('quiet pawn/knight moves play the move knock', () => {
    expect(soundForSan('e4')).toBe('move');
    expect(soundForSan('Nf3')).toBe('move');
  });

  it('captures play the capture sound', () => {
    expect(soundForSan('exd5')).toBe('capture');
    expect(soundForSan('Qxf7')).toBe('capture');
  });

  it('castling plays the double knock', () => {
    expect(soundForSan('O-O')).toBe('castle');
    expect(soundForSan('O-O-O')).toBe('castle');
  });

  it('promotions play the promote sound (checked promotions checked first is a later concern)', () => {
    expect(soundForSan('e8=Q')).toBe('promote');
    expect(soundForSan('exd8=N')).toBe('promote');
  });

  it('checks play the check sound', () => {
    expect(soundForSan('Qe2+')).toBe('check');
    expect(soundForSan('Nxe5+')).toBe('check');
  });

  it('mate maps to check here — GameEnded owns the end sound (no double-play)', () => {
    expect(soundForSan('Qxf7#')).toBe('check');
  });
});
