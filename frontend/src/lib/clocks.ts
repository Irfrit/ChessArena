// Pure clock helpers (unit-tested): parse server TimeSpan strings, tick the side-to-move
// clock down locally between server events, and format for display.

export function parseClockSecs(ts: string): number {
  const m = ts.match(/(\d+):(\d+):(\d+)(?:\.(\d+))?/);
  if (!m) return 0;
  const frac = m[4] ? Number(m[4]) / 10 ** m[4].length : 0;
  return Number(m[1]) * 3600 + Number(m[2]) * 60 + Number(m[3]) + frac;
}

export function formatSecs(totalSecs: number): string {
  const secs = Math.max(0, Math.ceil(totalSecs));
  const mins = Math.floor(secs / 60);
  return `${String(mins).padStart(2, '0')}:${String(secs % 60).padStart(2, '0')}`;
}

export function tickingRemaining(
  baseSecs: number,
  isTurn: boolean,
  isLive: boolean,
  elapsedMs: number
): number {
  if (!isLive || !isTurn) return Math.max(0, baseSecs);
  return Math.max(0, baseSecs - elapsedMs / 1000);
}
