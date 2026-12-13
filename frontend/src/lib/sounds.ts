// Tiny synthesized chess sounds (WebAudio, no audio assets).
// A "knock" approximates a wooden piece hitting the board: pitch-dropping sine + noise click.

export type MoveSound = 'move' | 'capture' | 'castle' | 'promote' | 'check' | 'end' | 'start' | 'tick';

let ctx: AudioContext | null = null;
let noiseBuf: AudioBuffer | null = null;

function ac(): AudioContext {
  ctx ??= new AudioContext();
  if (ctx.state === 'suspended') void ctx.resume();
  return ctx;
}

function noiseBuffer(c: AudioContext): AudioBuffer {
  if (!noiseBuf) {
    noiseBuf = c.createBuffer(1, c.sampleRate * 0.2, c.sampleRate);
    const data = noiseBuf.getChannelData(0);
    for (let i = 0; i < data.length; i++) data[i] = Math.random() * 2 - 1;
  }
  return noiseBuf;
}

function knock(freq: number, endFreq: number, gain: number, dur: number, delay = 0) {
  const c = ac();
  const t = c.currentTime + delay;

  const osc = c.createOscillator();
  const g = c.createGain();
  osc.type = 'sine';
  osc.frequency.setValueAtTime(freq, t);
  osc.frequency.exponentialRampToValueAtTime(Math.max(endFreq, 1), t + dur);
  g.gain.setValueAtTime(gain, t);
  g.gain.exponentialRampToValueAtTime(0.001, t + dur);
  osc.connect(g).connect(c.destination);
  osc.start(t);
  osc.stop(t + dur + 0.02);

  const src = c.createBufferSource();
  src.buffer = noiseBuffer(c);
  const bp = c.createBiquadFilter();
  bp.type = 'bandpass';
  bp.frequency.value = freq * 4;
  bp.Q.value = 0.8;
  const ng = c.createGain();
  ng.gain.setValueAtTime(gain * 0.6, t);
  ng.gain.exponentialRampToValueAtTime(0.001, t + dur * 0.5);
  src.connect(bp).connect(ng).connect(c.destination);
  src.start(t);
  src.stop(t + dur * 0.5 + 0.02);
}

function tone(freq: number, gain: number, dur: number, delay = 0) {
  const c = ac();
  const t = c.currentTime + delay;
  const osc = c.createOscillator();
  const g = c.createGain();
  osc.type = 'sine';
  osc.frequency.value = freq;
  g.gain.setValueAtTime(gain, t);
  g.gain.exponentialRampToValueAtTime(0.001, t + dur);
  osc.connect(g).connect(c.destination);
  osc.start(t);
  osc.stop(t + dur + 0.02);
}

export function playMoveSound(kind: MoveSound) {
  try {
    switch (kind) {
      case 'move':
        knock(220, 90, 0.35, 0.1);
        break;
      case 'capture':
        knock(160, 60, 0.6, 0.16);
        knock(320, 140, 0.3, 0.07, 0.03);
        break;
      case 'castle':
        knock(220, 90, 0.35, 0.1);
        knock(220, 90, 0.35, 0.1, 0.09);
        break;
      case 'promote':
        knock(220, 90, 0.35, 0.1);
        tone(660, 0.15, 0.12, 0.07);
        tone(880, 0.15, 0.16, 0.15);
        break;
      case 'check':
        knock(220, 90, 0.3, 0.1);
        tone(880, 0.18, 0.15, 0.02);
        tone(1174, 0.18, 0.2, 0.11);
        break;
      case 'end':
        tone(523, 0.2, 0.18);
        tone(440, 0.2, 0.18, 0.16);
        tone(349, 0.22, 0.3, 0.32);
        break;
      case 'tick':
        tone(1050, 0.1, 0.05);
        break;
      case 'start':
        tone(523, 0.16, 0.14);
        tone(659, 0.16, 0.14, 0.1);
        tone(784, 0.18, 0.22, 0.2);
        knock(220, 90, 0.3, 0.1);
        break;
    }
  } catch {
    /* audio unavailable (autoplay policy etc.) — sounds are best-effort */
  }
}

// SAN -> sound kind. Priority: check/mate > promotion > castling > capture > quiet move.
// Mate maps to 'check' here — the GameEnded handler owns the 'end' sound (avoids double-play).
export function soundForSan(san: string): MoveSound {
  if (san.includes('#')) return 'check';
  if (san.includes('+')) return 'check';
  if (san.includes('=')) return 'promote';
  if (san.startsWith('O-O')) return 'castle';
  if (san.includes('x')) return 'capture';
  return 'move';
}

export function playSanSound(san: string) {
  playMoveSound(soundForSan(san));
}

// Spoken "Game started" announcement (best-effort: silently no-ops where TTS is unavailable).
export function speakGameStarted() {
  try {
    const u = new SpeechSynthesisUtterance('Game started');
    u.rate = 1.05;
    speechSynthesis.speak(u);
  } catch {
    /* TTS unavailable — the start tone still plays */
  }
}
