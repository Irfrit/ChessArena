<script lang="ts">
  import { onMount } from 'svelte';
  import type { HubConnection } from '@microsoft/signalr';
  import type { Color, Key } from 'chessground/types';
  import { playMoveSound, playSanSound, speakGameStarted } from './lib/sounds';
  import { formatSecs, parseClockSecs, tickingRemaining } from './lib/clocks';
  import AppHeader from './lib/AppHeader.svelte';
  import PlayTab from './lib/PlayTab.svelte';
  import LeaderboardTab from './lib/LeaderboardTab.svelte';
  import LiveTab from './lib/LiveTab.svelte';
  import HistoryTab from './lib/HistoryTab.svelte';
  import BotsTab from './lib/BotsTab.svelte';
  import MatchView from './lib/MatchView.svelte';
  import BotModal from './lib/BotModal.svelte';
  import {
    createBot,
    createGameHub,
    createGuest,
    cancelMatchmaking,
    createInvite,
    enqueueMatchmaking,
    evaluatePosition,
    getLeaderboard,
    getLiveMatches,
    getMatchHistory,
    getMatchSummary,
    getPlayers,
    joinInvite,
    login,
    pollMatchmaking,
    register,
    startMatch,
    type AuthSession,
    type LeaderboardEntryDto,
    type LiveMatchSnapshot,
    type MatchHistoryItemDto,
    type MatchSummaryDto,
    type MovePlayedPayload,
    type PlayerDto,
    type PositionEvalDto,
    type TimeControlCategory,
  } from './lib/api';

  const START_FEN = 'rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1';
  const AUTH_STORAGE_KEY = 'chessarena_auth';
  const SOUND_STORAGE_KEY = 'chessarena_sound';
  const GUEST_STORAGE_KEY = 'chessarena_guest';
  const TIME_PRESETS = [
    { label: '1+0 Bullet', initial: 60, inc: 0 },
    { label: '3+2 Blitz', initial: 180, inc: 2 },
    { label: '10+0 Rapid', initial: 600, inc: 0 },
    { label: '30+0 Classical', initial: 1800, inc: 0 },
  ];
  const CATEGORIES: TimeControlCategory[] = ['Bullet', 'Blitz', 'Rapid', 'Classical'];

  // Views: home (play/launcher, leaderboard, live, history, bots) vs a single match.
  let view = $state<'home' | 'match'>('home');
  let homeTab = $state<'play' | 'leaderboard' | 'live' | 'history' | 'bots'>('play');

  // Finished match history filters & list
  let historyMatches = $state<MatchHistoryItemDto[]>([]);
  let historyLoading = $state(false);
  let historyScope = $state<'all' | 'mine'>('all');
  let historyCategory = $state<TimeControlCategory | ''>('');
  let historySearch = $state('');

  // Finished match replay & spectator/review eval bar state
  let replayFens = $state<string[]>([]);
  let replayPly = $state<number | null>(null);
  let boardFlipped = $state(false);
  let evalData = $state<PositionEvalDto | null>(null);
  let evalLoading = $state(false);
  const evalCache = new Map<string, PositionEvalDto>();

  // Auth state: a real account, or a guest session (temp player, unrated games only)
  let auth = $state<AuthSession | null>(null);
  let guest = $state<AuthSession | null>(null);
  let session = $derived(auth ?? guest);
  let authMode = $state<'login' | 'register'>('login');
  let authName = $state('');
  let authPass = $state('');

  // Roster & live matches & leaderboard
  let players = $state<PlayerDto[]>([]);
  let liveMatches = $state<LiveMatchSnapshot[]>([]);
  let leaderboard = $state<LeaderboardEntryDto[]>([]);
  let selectedCategory = $state<TimeControlCategory>('Blitz');
  let botsOnly = $state(false);

  // Register-bot modal
  let showBotModal = $state(false);
  let botMode = $state<'builtin' | 'docker' | 'paste'>('builtin');
  let botName = $state('');
  let botDockerTag = $state('');
  let botSource = $state('');
  let botLanguage = $state<'python' | 'cpp' | 'csharp' | 'javascript' | 'go'>('python');
  let botDescription = $state('');
  let botBusy = $state(false);

  // Ranked matchmaking (quick queue) state
  let mmSearching = $state(false);
  let mmElapsed = $state(0);
  let mmQueueId = $state<string | null>(null);
  let mmPoll: ReturnType<typeof setInterval> | null = null;
  let mmTimer: ReturnType<typeof setInterval> | null = null;

  // Friendly invite-link state
  let friendlyColor = $state<'white' | 'black' | 'random'>('random');
  let friendlyPresetIndex = $state(0); // friendly defaults to 1+0, independent of matchmaking/vs-bot
  let pendingSummary = $state<MatchSummaryDto | null>(null);
  let inviteBusy = $state(false);
  let invitePoll: ReturnType<typeof setInterval> | null = null;

  // Vs-bot launcher form (Play tab) — humans meet only via matchmaking or invite links
  let botOpponentId = $state('');
  let playAs = $state<'white' | 'black'>('white');
  let botDepth = $state(3);

  // Match launcher form (Play tab)
  let whiteId = $state('');
  let blackId = $state('');
  let presetIndex = $state(1);
  let whiteDepth = $state(3);
  let blackDepth = $state(3);

  // Active board state
  let activeMatchId = $state<string | null>(null);
  let activeWhiteId = $state<string | null>(null);
  let activeBlackId = $state<string | null>(null);
  let activeWhiteName = $state('White');
  let activeBlackName = $state('Black');
  let activeCategory = $state<string>('Blitz');
  let bothReady = $state(false);
  let drawOfferBy = $state<string | null>(null);
  let takebackBy = $state<string | null>(null);

  // Backend sends colours capitalized ("White"); normalize for comparison with myColor.
  function normColor(v?: string | null): string | null {
    return v ? v.toLowerCase() : null;
  }
  let confirmAction = $state<'resign' | 'offer' | null>(null);
  let readyWhite = $state(false);
  let readyBlack = $state(false);
  let haveSnapshot = $state(false);
  let myReadyClicked = $state(false);
  let activeInitialSecs = $state<number | null>(null);
  let activeIncrementSecs = $state<number | null>(null);
  let eloById = $state<Record<string, number>>({});
  let eloBaseline = $state<Record<string, number>>({});
  let baselineMatchId = $state<string | null>(null);
  let tcLabel = $derived(
    activeInitialSecs !== null
      ? `${activeInitialSecs % 60 === 0 ? activeInitialSecs / 60 : `${activeInitialSecs}s`}+${activeIncrementSecs ?? 0} ${activeCategory}`
      : activeCategory
  );

  async function loadElos(captureBaseline: boolean) {
    try {
      const lb = await getLeaderboard(activeCategory as TimeControlCategory, false);
      const map: Record<string, number> = {};
      for (const row of lb) map[row.playerId] = row.elo;
      eloById = map;
      if (captureBaseline && activeMatchId && baselineMatchId !== activeMatchId) {
        const base: Record<string, number> = {};
        if (activeWhiteId && map[activeWhiteId] !== undefined) base[activeWhiteId] = map[activeWhiteId];
        if (activeBlackId && map[activeBlackId] !== undefined) base[activeBlackId] = map[activeBlackId];
        eloBaseline = base;
        baselineMatchId = activeMatchId;
      }
    } catch {
      /* Elo display is best-effort (leaderboard is top-15 only) */
    }
  }

  function eloDelta(id: string | null): number | null {
    if (!id || !statusText.startsWith('Finished')) return null;
    const before = eloBaseline[id];
    const now = eloById[id];
    if (before === undefined || now === undefined) return null;
    const delta = now - before;
    return delta === 0 ? null : delta; // unrated games (bots/guests/friendly) show no delta
  }

  $effect(() => {
    if (activeMatchId && activeCategory) {
      void loadElos(baselineMatchId !== activeMatchId);
    }
  });

  let lastLowTickSec = 99;
  $effect(() => {
    const mySecs = myColor === 'white' ? whiteDisplaySecs : myColor === 'black' ? blackDisplaySecs : 99;
    const myTurn = myColor !== 'none' && turnColor === myColor;
    if (isLiveMatch && myTurn && soundOn && mySecs > 0 && mySecs <= 10) {
      const s = Math.ceil(mySecs);
      if (s !== lastLowTickSec) {
        lastLowTickSec = s;
        playMoveSound('tick');
      }
    } else {
      lastLowTickSec = 99;
    }
  });
  let fen = $state(START_FEN);
  let lastMove = $state<[Key, Key] | undefined>(undefined);
  let turnColor = $state<Color>('white');
  let inCheck = $state(false);
  let legalDests = $state<Record<string, string[]>>({});
  let moves = $state<string[]>([]); // UCI, for the board's last-move highlight
  let sans = $state<string[]>([]); // SAN, for display in the move table
  let whiteSecs = $state(180);
  let blackSecs = $state(180);
  let clockAtMs = $state(Date.now());
  let nowMs = $state(Date.now());
  let statusText = $state('Idle — launch or spectate a match');
  let errorMsg = $state<string | null>(null);
  let noticeMsg = $state<string | null>(null);
  let soundOn = $state(localStorage.getItem(SOUND_STORAGE_KEY) !== 'off');

  function toggleSound() {
    soundOn = !soundOn;
    localStorage.setItem(SOUND_STORAGE_KEY, soundOn ? 'on' : 'off');
    if (soundOn) playMoveSound('move');
  }

  function playGameStarted() {
    if (!soundOn) return;
    playMoveSound('start');
    speakGameStarted();
  }
  let hubStatus = $state<'connecting' | 'connected' | 'error'>('connecting');

  let myColor = $derived<Color | 'none'>(
    !session
      ? 'none'
      : session.id === activeWhiteId
        ? 'white'
        : session.id === activeBlackId
          ? 'black'
          : 'none'
  );
  let orientation = $derived<Color>(myColor === 'black' ? 'black' : 'white');
  let lastMover = $derived<string | null>(
    moves.length === 0 ? null : moves.length % 2 === 1 ? 'white' : 'black'
  );
  let myReadySide = $derived(
    myColor === 'white' ? readyWhite : myColor === 'black' ? readyBlack : false
  );

  // The one match this identity is currently playing in (if any) — used to block
  // starting a second game and to offer Resume after a crash/refresh/navigation.
  let myActiveMatch = $derived(
    session
      ? (liveMatches.find(
          (m) => m.whitePlayerId === session!.id || m.blackPlayerId === session!.id
        ) ?? null)
      : null
  );

  function blockIfInGame(): boolean {
    if (!myActiveMatch) return false;
    errorMsg = 'You already have a game in progress — resume it from the banner above, or let it finish first.';
    noticeMsg = null;
    return true;
  }

  // Move history as table rows: [white move, black move] (SAN when the backend provides it)
  let displayMoves = $derived(sans.length > 0 ? sans : moves);
  let moveRows = $derived.by(() => {
    const rows: [string, string][] = [];
    for (let i = 0; i < displayMoves.length; i += 2)
      rows.push([displayMoves[i], displayMoves[i + 1] ?? '']);
    return rows;
  });

  let hub: HubConnection | null = null;

  let isLiveMatch = $derived(statusText.startsWith('Live') && bothReady);
  let isFinishedMatch = $derived(statusText.startsWith('Finished'));
  let isReviewing = $derived(isFinishedMatch && replayFens.length > 0);
  let boardOrientation = $derived<Color>(
    boardFlipped ? (orientation === 'white' ? 'black' : 'white') : orientation
  );
  let displayedFen = $derived(
    isReviewing && replayPly !== null ? (replayFens[replayPly] ?? fen) : fen
  );
  let displayedLastMove = $derived.by<[Key, Key] | undefined>(() => {
    if (!isReviewing || replayPly === null) return lastMove;
    if (replayPly <= 0) return undefined;
    const uci = moves[replayPly - 1];
    return uci && uci.length >= 4 ? [uci.slice(0, 2) as Key, uci.slice(2, 4) as Key] : undefined;
  });
  let displayedTurnColor = $derived<Color>(
    isReviewing ? (displayedFen.split(' ')[1] === 'b' ? 'black' : 'white') : turnColor
  );
  let displayedLastSan = $derived(
    isReviewing && replayPly !== null && replayPly > 0
      ? (sans[replayPly - 1] ?? '')
      : (sans.at(-1) ?? '')
  );
  let displayedCheckmate = $derived(
    isReviewing
      ? displayedLastSan.endsWith('#') ||
          (replayPly === replayFens.length - 1 && statusText.includes('Checkmate'))
      : isFinishedMatch && statusText.includes('Checkmate')
  );
  let displayedInCheck = $derived(
    isReviewing ? displayedCheckmate || displayedLastSan.endsWith('+') : inCheck || displayedCheckmate
  );
  // Never show the engine eval bar to an active player during a live game.
  let showEvalBar = $derived(
    view === 'match' && activeMatchId !== null && (isFinishedMatch || myColor === 'none')
  );

  async function loadHistory() {
    historyLoading = true;
    try {
      historyMatches = await getMatchHistory({
        category: historyCategory,
        playerId: historyScope === 'mine' && session ? session.id : undefined,
        search: historySearch,
        limit: 40,
      });
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : String(err);
    } finally {
      historyLoading = false;
    }
  }

  function stepReplay(ply: number) {
    if (!isReviewing) return;
    replayPly = Math.max(0, Math.min(replayFens.length - 1, ply));
  }

  function handleWindowKeydown(e: KeyboardEvent) {
    if (view !== 'match' || !isReviewing) return;
    const tag = (e.target as HTMLElement | null)?.tagName;
    if (tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT') return;
    const cur = replayPly ?? replayFens.length - 1;
    if (e.key === 'ArrowLeft') {
      e.preventDefault();
      stepReplay(cur - 1);
    } else if (e.key === 'ArrowRight') {
      e.preventDefault();
      stepReplay(cur + 1);
    } else if (e.key === 'Home') {
      e.preventDefault();
      stepReplay(0);
    } else if (e.key === 'End') {
      e.preventDefault();
      stepReplay(replayFens.length - 1);
    }
  }

  $effect(() => {
    if (view === 'home' && homeTab === 'history') {
      // Track reactive filter dependencies so changes automatically refresh.
      void historyScope;
      void historyCategory;
      void historySearch;
      void session?.id;
      void loadHistory();
    }
  });

  $effect(() => {
    if (!showEvalBar || !displayedFen) {
      evalData = null;
      evalLoading = false;
      return;
    }
    const targetFen = displayedFen;
    const cached = evalCache.get(targetFen);
    if (cached) {
      evalData = cached;
      evalLoading = false;
      return;
    }
    const ac = new AbortController();
    evalLoading = true;
    evaluatePosition(targetFen, 5, ac.signal)
      .then((res) => {
        if (ac.signal.aborted) return;
        if (evalCache.size >= 512) evalCache.clear();
        evalCache.set(targetFen, res);
        evalData = res;
        evalLoading = false;
      })
      .catch(() => {
        if (!ac.signal.aborted) evalLoading = false;
      });
    return () => ac.abort();
  });

  let opponentIsBot = $derived.by(() => {
    const oppId = myColor === 'white' ? activeBlackId : myColor === 'black' ? activeWhiteId : null;
    return oppId ? (players.find((p) => p.id === oppId)?.isbot ?? false) : false;
  });
  let whiteDisplaySecs = $derived(
    tickingRemaining(whiteSecs, turnColor === 'white', isLiveMatch, nowMs - clockAtMs)
  );
  let blackDisplaySecs = $derived(
    tickingRemaining(blackSecs, turnColor === 'black', isLiveMatch, nowMs - clockAtMs)
  );
  let materialDiff = $derived.by(() => {
    const vals: Record<string, number> = { p: 1, n: 3, b: 3, r: 5, q: 9, P: 1, N: 3, B: 3, R: 5, Q: 9 };
    let d = 0;
    for (const ch of fen.split(' ')[0] ?? '') {
      const v = vals[ch];
      if (v) d += ch === ch.toUpperCase() ? v : -v;
    }
    return d;
  });
  let whiteClockDisplay = $derived(formatSecs(whiteDisplaySecs));
  let blackClockDisplay = $derived(formatSecs(blackDisplaySecs));
  // Board-bar turn/low state follows orientation (top = opponent, bottom = you).
  let topIsTurn = $derived(
    isLiveMatch &&
      ((orientation === 'white' && turnColor === 'black') ||
        (orientation === 'black' && turnColor === 'white'))
  );
  let bottomIsTurn = $derived(
    isLiveMatch &&
      ((orientation === 'white' && turnColor === 'white') ||
        (orientation === 'black' && turnColor === 'black'))
  );
  let topLow = $derived(
    topIsTurn && (orientation === 'white' ? blackDisplaySecs : whiteDisplaySecs) < 10
  );
  let bottomLow = $derived(
    bottomIsTurn && (orientation === 'white' ? whiteDisplaySecs : blackDisplaySecs) < 10
  );

  function applySnapshot(snap: LiveMatchSnapshot) {
    activeMatchId = snap.matchId;
    activeWhiteId = snap.whitePlayerId;
    activeBlackId = snap.blackPlayerId;
    activeWhiteName = snap.whiteName;
    activeBlackName = snap.blackName;
    activeCategory = snap.category;
    fen = snap.fen;
    turnColor = snap.sideToMove === 'White' ? 'white' : 'black';
    inCheck = snap.inCheck ?? false;
    legalDests = snap.legalDests ?? {};
    moves = snap.moves ?? [];
    sans = snap.movesSan ?? [];
    whiteSecs = parseClockSecs(snap.whiteRemaining);
    blackSecs = parseClockSecs(snap.blackRemaining);
    readyWhite = snap.readyWhite ?? true;
    readyBlack = snap.readyBlack ?? true;
    bothReady = readyWhite && readyBlack;
    drawOfferBy = normColor(snap.drawOfferBy);
    takebackBy = normColor(snap.takebackBy);
    haveSnapshot = true;
    // The server projects remaining time to its own UtcNow on every snapshot/event, so
    // anchoring to local Date.now() avoids wall-clock skew between server and client PCs.
    const now = Date.now();
    clockAtMs = now;
    nowMs = now;
    const last = moves.at(-1);
    lastMove = last && last.length >= 4 ? [last.slice(0, 2) as Key, last.slice(2, 4) as Key] : undefined;
    statusText = snap.status === 'InProgress' ? `Live (${snap.category})` : `Finished: ${snap.status}`;
  }

  async function refreshAll() {
    const [p, live, lb] = await Promise.all([
      getPlayers(),
      getLiveMatches(),
      getLeaderboard(selectedCategory, botsOnly),
    ]);
    players = p;
    liveMatches = live;
    leaderboard = lb;
    if (!botOpponentId)
      botOpponentId = p.find((x) => x.name === 'Built-in Engine')?.id ?? p.find((x) => x.isbot)?.id ?? '';
    if (!whiteId && p.length > 0) whiteId = session?.id ?? p[0].id;
    if (!blackId && p.length > 1) blackId = p.find((x) => x.id !== whiteId)?.id ?? p[1].id;
  }

  async function handleAuthSubmit(e: SubmitEvent) {
    e.preventDefault();
    errorMsg = null;
    try {
      const session =
        authMode === 'register'
          ? await register(authName.trim(), authPass)
          : await login(authName.trim(), authPass);
      auth = session;
      localStorage.setItem(AUTH_STORAGE_KEY, JSON.stringify(session));
      authName = '';
      authPass = '';
      whiteId = session.id;
      await refreshAll();
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : String(err);
    }
  }

  function handleLogout() {
    auth = null;
    localStorage.removeItem(AUTH_STORAGE_KEY);
  }

  async function handlePlayAsGuest() {
    errorMsg = null;
    try {
      const g = await createGuest();
      guest = g;
      localStorage.setItem(GUEST_STORAGE_KEY, JSON.stringify(g));
      whiteId = g.id;
      await refreshAll();
      noticeMsg = `Playing as ${g.name} — guest games are unrated.`;
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : String(err);
    }
  }

  function handleLeaveGuest() {
    guest = null;
    localStorage.removeItem(GUEST_STORAGE_KEY);
  }

  async function handleCreateBot(e: SubmitEvent) {
    e.preventDefault();
    errorMsg = null;
    noticeMsg = null;
    if (!auth) {
      errorMsg = 'Log in first to register a bot.';
      return;
    }
    if (botMode === 'paste' && !botSource.trim()) {
      errorMsg = 'Paste your UCI source code first.';
      return;
    }
    botBusy = true;
    try {
      await createBot({
        name: botName.trim(),
        dockerImageTag: botMode === 'docker' ? botDockerTag : undefined,
        sourceCode: botMode === 'paste' ? botSource : undefined,
        language: botMode === 'paste' ? botLanguage : undefined,
        description: botDescription || undefined,
        token: auth.token,
      });
      botName = '';
      botDockerTag = '';
      botSource = '';
      botDescription = '';
      showBotModal = false;
      noticeMsg = 'Bot registered — find it in the Bots tab and challenge from Play.';
      await refreshAll();
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : String(err);
    } finally {
      botBusy = false;
    }
  }

  async function leaveActiveMatch() {
    if (activeMatchId && hub) {
      try {
        await hub.invoke('LeaveMatch', activeMatchId);
      } catch {
        /* hub may already be disconnected; leaving is best-effort */
      }
    }
  }

  function stopMatchmaking() {
    if (mmPoll) {
      clearInterval(mmPoll);
      mmPoll = null;
    }
    if (mmTimer) {
      clearInterval(mmTimer);
      mmTimer = null;
    }
    mmSearching = false;
    mmQueueId = null;
    mmElapsed = 0;
  }

  async function handleFindMatch() {
    errorMsg = null;
    noticeMsg = null;
    if (blockIfInGame()) return;
    if (!auth) {
      errorMsg = 'Ranked matchmaking needs an account — log in or register above. (Guests can use Invite Link or vs Bot.)';
      return;
    }
    const preset = TIME_PRESETS[presetIndex];
    try {
      const res = await enqueueMatchmaking({
        initialSeconds: preset.initial,
        incrementSeconds: preset.inc,
        token: auth.token,
      });
      if (res.status === 'matched' && res.matchId) {
        noticeMsg = 'Match found — good luck!';
        await joinOrSpectate(res.matchId);
        return;
      }
      if (res.status === 'waiting' && res.queueId) {
        mmSearching = true;
        mmQueueId = res.queueId;
        mmElapsed = 0;
        mmTimer = setInterval(() => mmElapsed++, 1000);
        mmPoll = setInterval(() => {
          void (async () => {
            try {
              const poll = await pollMatchmaking(res.queueId!, auth!.token);
              if (poll.status === 'matched' && poll.matchId) {
                const foundId = poll.matchId;
                stopMatchmaking();
                noticeMsg = 'Match found — good luck!';
                await joinOrSpectate(foundId);
              } else if (poll.status === 'unknown') {
                stopMatchmaking();
                errorMsg = 'Matchmaking expired — please search again.';
              }
            } catch {
              /* transient poll failure; keep searching */
            }
          })();
        }, 2000);
      }
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : String(err);
    }
  }

  async function handleCancelMatchmaking() {
    const queueId = mmQueueId;
    stopMatchmaking();
    if (queueId && auth) {
      try {
        await cancelMatchmaking(queueId, auth.token);
      } catch {
        /* best-effort */
      }
    }
  }

  let inviteCopied = $state(false);
  let inviteCopiedTimer: ReturnType<typeof setTimeout> | null = null;

  async function copyMatchLink(kind: 'invite' | 'spectate' = 'invite') {
    const url = window.location.href;
    let copied = false;
    try {
      await navigator.clipboard.writeText(url);
      copied = true;
    } catch {
      /* clipboard API unavailable (permissions/insecure context) — fall through to legacy copy */
    }
    if (!copied) {
      const ta = document.createElement('textarea');
      ta.value = url;
      document.body.appendChild(ta);
      ta.select();
      try {
        copied = document.execCommand('copy');
      } catch {
        copied = false;
      }
      ta.remove();
    }
    if (copied) {
      inviteCopied = true;
      noticeMsg = kind === 'invite' ? 'Invite link copied!' : 'Spectate link copied!';
      if (inviteCopiedTimer) clearTimeout(inviteCopiedTimer);
      inviteCopiedTimer = setTimeout(() => (inviteCopied = false), 2000);
    } else {
      window.prompt(
        kind === 'invite' ? 'Copy this invite link:' : 'Copy this spectate link:',
        url
      );
    }
  }

  function stopInvitePoll() {
    if (invitePoll) {
      clearInterval(invitePoll);
      invitePoll = null;
    }
  }

  function startWaitingPoll(matchId: string) {
    stopInvitePoll();
    invitePoll = setInterval(() => {
      void (async () => {
        try {
          const summary = await getMatchSummary(matchId);
          if (activeMatchId !== matchId) return;
          pendingSummary = summary;
          if (summary.state === 'Aborted') {
            stopInvitePoll();
            pendingSummary = null;
            statusText = 'Invite expired — nobody claimed the seat within 10 minutes';
            errorMsg = 'This invite expired. Create a new one from the Play tab.';
          } else if (summary.state !== 'WaitingForOpponent') {
            stopInvitePoll();
            pendingSummary = null;
            playGameStarted();
            await joinOrSpectate(matchId);
          }
        } catch {
          /* keep polling; transient errors surface on the next manual action */
        }
      })();
    }, 1000);
  }

  function enterInviteMatch(summary: MatchSummaryDto) {
    activeMatchId = summary.id;
    activeWhiteId = summary.whitePlayerId;
    activeBlackId = summary.blackPlayerId;
    activeWhiteName = summary.whiteName;
    activeBlackName = summary.blackName;
    activeCategory = summary.category;
    pendingSummary = summary;
    const url = new URL(window.location.href);
    url.searchParams.set('match', summary.id);
    window.history.replaceState({}, '', url);
    view = 'match';
  }

  // The invite create/join endpoints resolve the submitted token to a real
  // player; if it is expired or the player no longer exists (stale entry in
  // localStorage after a DB reset) they mint a fresh guest and return its
  // token. `session` is `auth ?? guest`, so a stale `auth` would shadow that
  // freshly issued guest and the assigned seat would never match `session`
  // (myColor stays 'none' and the board is view-only). Reconcile by identity:
  // if the current session already is the assigned player, keep it untouched
  // (preserving a valid logged-in account); otherwise drop the stale auth
  // and make the assigned player the guest session, with the returned token.
  function syncSessionToAssignedPlayer(
    assignedId: string | null | undefined,
    assignedName: string,
    token: string | undefined
  ) {
    if (!assignedId || !token) return;
    if (session?.id === assignedId) {
      // Already playing as the assigned identity — only refresh its token.
      if (auth?.id === assignedId && auth.token !== token) {
        auth = { ...auth, token };
        localStorage.setItem(AUTH_STORAGE_KEY, JSON.stringify(auth));
      } else if (!auth && guest?.id === assignedId && guest.token !== token) {
        guest = { ...guest, token };
        localStorage.setItem(GUEST_STORAGE_KEY, JSON.stringify(guest));
      }
      return;
    }
    auth = null;
    localStorage.removeItem(AUTH_STORAGE_KEY);
    guest = { id: assignedId, name: assignedName, token };
    localStorage.setItem(GUEST_STORAGE_KEY, JSON.stringify(guest));
  }

  function parseStoredSession(raw: string | null, storageKey: string): AuthSession | null {
    if (!raw) return null;
    try {
      const parsed = JSON.parse(raw) as Partial<AuthSession>;
      if (
        typeof parsed.id === 'string' &&
        parsed.id &&
        typeof parsed.name === 'string' &&
        parsed.name &&
        typeof parsed.token === 'string' &&
        parsed.token
      ) {
        return parsed as AuthSession;
      }
    } catch {
      /* fall through to discarding the malformed entry */
    }
    localStorage.removeItem(storageKey);
    return null;
  }

  async function handleCreateInvite() {
    errorMsg = null;
    noticeMsg = null;
    if (blockIfInGame()) return;
    inviteBusy = true;
    try {
      let sess = session;
      if (!sess) {
        sess = await createGuest();
        guest = sess;
        localStorage.setItem(GUEST_STORAGE_KEY, JSON.stringify(sess));
      }
      const preset = TIME_PRESETS[friendlyPresetIndex];
      const created = await createInvite({
        colorChoice: friendlyColor,
        initialSeconds: preset.initial,
        incrementSeconds: preset.inc,
        token: sess.token,
      });
      const summary = await getMatchSummary(created.matchId);
      if (summary.creatorPlayerId) {
        // Sync our session with the player the backend actually made the creator.
        // This replaces a stale auth/guest identity with the fresh guest the
        // backend minted (and its token), while leaving a valid account intact.
        const creatorName =
          summary.creatorPlayerId === summary.whitePlayerId
            ? summary.whiteName
            : summary.blackName;
        syncSessionToAssignedPlayer(summary.creatorPlayerId, creatorName, created.token);
      }
      enterInviteMatch(summary);
      statusText = 'Waiting for opponent — share the invite link';
      noticeMsg = `Invite created: you play ${created.color}. Share the link with your opponent using the Copy Invite Link button.`;
      startWaitingPoll(created.matchId);
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : String(err);
    } finally {
      inviteBusy = false;
    }
  }

  $effect(() => {
    if (haveSnapshot && myReadyClicked && !myReadySide && session && activeMatchId && hub) {
      void hub.invoke('JoinMatch', activeMatchId, session.token).catch(() => {});
    }
  });

  async function handleReady() {
    if (!hub || !activeMatchId || !session) return;
    myReadyClicked = true;
    try {
      await hub.invoke('JoinMatch', activeMatchId, session.token);
    } catch (err) {
      myReadyClicked = false;
      errorMsg = err instanceof Error ? err.message : String(err);
    }
  }

  async function handleClaimInvite() {
    if (!pendingSummary) return;
    if (myActiveMatch && myActiveMatch.matchId !== pendingSummary.id) {
      errorMsg = 'Finish your current game first before joining another one.';
      return;
    }
    errorMsg = null;
    inviteBusy = true;
    try {
      const joined = await joinInvite(pendingSummary.id, session?.token);
      const summary = await getMatchSummary(pendingSummary.id);
      // We claimed the open seat: resolve our player id/name from the seat the
      // backend assigned (joined.color) in the refreshed summary, and sync the
      // session to it with the returned token. Identity-based sync (not
      // `if (!auth)`) so a stale stored auth — which the backend rejected and
      // replaced with a fresh guest — is cleared instead of shadowing the new
      // guest via `auth ?? guest`; a valid logged-in joiner already matches
      // the assigned opponent and is preserved as-is.
      const myId = joined.color === 'White' ? summary.whitePlayerId : summary.blackPlayerId;
      const myName = joined.color === 'White' ? summary.whiteName : summary.blackName;
      syncSessionToAssignedPlayer(myId, myName, joined.token);
      stopInvitePoll();
      pendingSummary = null;
      // Apply the post-join summary immediately (correct names/colors even before the snapshot arrives).
      activeWhiteId = summary.whitePlayerId;
      activeBlackId = summary.blackPlayerId;
      activeWhiteName = summary.whiteName;
      activeBlackName = summary.blackName;
      noticeMsg = `You joined as ${joined.color} — good game!`;
      playGameStarted();
      await joinOrSpectate(joined.matchId);
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : String(err);
    } finally {
      inviteBusy = false;
    }
  }

  async function openInviteLink(matchId: string) {
    let summary: MatchSummaryDto;
    try {
      summary = await getMatchSummary(matchId);
    } catch {
      // Stale link (e.g. server DB reset): drop the param instead of erroring on every refresh.
      const url = new URL(window.location.href);
      url.searchParams.delete('match');
      window.history.replaceState({}, '', url);
      noticeMsg = 'That match link no longer exists (the server database may have been reset).';
      return;
    }
    if (summary.state === 'WaitingForOpponent') {
      enterInviteMatch(summary);
      if (session?.id === summary.creatorPlayerId) {
        statusText = 'Waiting for opponent — share the invite link';
        startWaitingPoll(matchId);
      } else {
        statusText = 'Invite match — claim your seat to play';
      }
      return;
    }
    await joinOrSpectate(matchId);
  }

  async function goHome() {
    stopInvitePoll();
    stopMatchmaking();
    pendingSummary = null;
    drawOfferBy = null;
    takebackBy = null;
    confirmAction = null;
    const leavingMatchId = activeMatchId;
    // Switch views synchronously first — leaving the hub group / refreshing
    // happens after, so a slow invoke can never strand the user on the match.
    activeMatchId = null;
    activeWhiteId = null;
    activeBlackId = null;
    fen = START_FEN;
    lastMove = undefined;
    inCheck = false;
    whiteSecs = 180;
    blackSecs = 180;
    clockAtMs = Date.now();
    legalDests = {};
    moves = [];
    sans = [];
    statusText = 'Idle — launch or spectate a match';
    const url = new URL(window.location.href);
    url.searchParams.delete('match');
    window.history.replaceState({}, '', url);
    view = 'home';
    if (leavingMatchId && hub) {
      try {
        await hub.invoke('LeaveMatch', leavingMatchId);
      } catch {
        /* best-effort */
      }
    }
    await refreshAll();
  }

  async function joinOrSpectate(matchId: string) {
    errorMsg = null;
    try {
      const switching = activeMatchId !== matchId;
      if (activeMatchId && switching) await leaveActiveMatch();
      activeMatchId = matchId;
      view = 'match';
      if (switching) {
        // Don't show the previous match's board while this one loads.
        readyWhite = false;
        readyBlack = false;
        haveSnapshot = false;
        myReadyClicked = false;
        fen = START_FEN;
        lastMove = undefined;
        inCheck = false;
        legalDests = {};
        moves = [];
        sans = [];
        drawOfferBy = null;
        takebackBy = null;
        confirmAction = null;
        replayFens = [];
        replayPly = null;
        boardFlipped = false;
        evalData = null;
        statusText = 'Loading match…';
      }
      const url = new URL(window.location.href);
      url.searchParams.set('match', matchId);
      window.history.replaceState({}, '', url);
      // Summary first: finished matches left the registry, so the hub would wait
      // out its full timeout for a snapshot that will never come.
      try {
        const summary = await getMatchSummary(matchId);
        if (activeMatchId === matchId) {
          activeInitialSecs = summary.initialSecond;
          activeIncrementSecs = summary.incrementSeconds;
          if (summary.state === 'Completed') {
            activeWhiteId = summary.whitePlayerId;
            activeBlackId = summary.blackPlayerId;
            activeWhiteName = summary.whiteName;
            activeBlackName = summary.blackName;
            activeCategory = summary.category;
            statusText = `Finished: ${summary.outcome}`;
            moves = summary.moves ?? [];
            sans = summary.movesSan ?? [];
            replayFens = summary.fens ?? [];
            replayPly = replayFens.length > 0 ? replayFens.length - 1 : null;
            if (summary.fen) fen = summary.fen;
            // Final remainders aren't persisted yet — show the starting clocks rather than a stale default.
            whiteSecs = summary.initialSecond;
            blackSecs = summary.initialSecond;
            clockAtMs = Date.now();
            return;
          }
        }
      } catch {
        /* live matches fall through to the hub snapshot below */
      }
      // Join without a token first: readiness is explicit via the I'm Ready button,
      // so clocks don't start just because your tab loaded the match view.
      await hub?.invoke('JoinMatch', matchId, null);
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : String(err);
    }
  }

  async function handleStartVsBot() {
    errorMsg = null;
    if (blockIfInGame()) return;
    let sess = session;
    try {
      if (!sess) {
        sess = await createGuest();
        guest = sess;
        localStorage.setItem(GUEST_STORAGE_KEY, JSON.stringify(sess));
        await refreshAll();
      }
      const me = players.find((p) => p.id === sess!.id);
      if (!me) {
        errorMsg = 'Your saved session is not on this server — click Logout and sign in again.';
        return;
      }
      const bot = players.find((p) => p.id === botOpponentId && p.isbot);
      if (!bot) {
        errorMsg = 'Pick a bot opponent (register one in the Bots tab if the list is empty).';
        return;
      }
      const whitePlayer = playAs === 'white' ? me : bot;
      const blackPlayer = playAs === 'white' ? bot : me;
      await startMatchBetween(
        whitePlayer,
        blackPlayer,
        playAs === 'white' ? 3 : botDepth,
        playAs === 'white' ? botDepth : 3
      );
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : String(err);
    }
  }

  async function startMatchBetween(
    whitePlayer: PlayerDto,
    blackPlayer: PlayerDto,
    wDepth: number,
    bDepth: number
  ) {
    const preset = TIME_PRESETS[presetIndex];
    try {
      await leaveActiveMatch();
      const activeToken = session?.token;
      if (!activeToken) {
        errorMsg = 'Sign in or play as guest to start a match.';
        return;
      }
      const created = await startMatch({
        whitePlayer,
        blackPlayer,
        initialSeconds: preset.initial,
        incrementSeconds: preset.inc,
        whiteDepth: wDepth,
        blackDepth: bDepth,
        token: activeToken,
      });

      selectedCategory = created.category;
      activeCategory = created.category;
      activeInitialSecs = preset.initial;
      activeIncrementSecs = preset.inc;
      activeMatchId = created.id;
      activeWhiteId = whitePlayer.id;
      activeBlackId = blackPlayer.id;
      activeWhiteName = whitePlayer.name;
      activeBlackName = blackPlayer.name;
      fen = START_FEN;
      lastMove = undefined;
      inCheck = false;
      whiteSecs = preset.initial;
      blackSecs = preset.initial;
      clockAtMs = Date.now();
      moves = [];
      sans = [];
      statusText = `Live (${created.category})`;
      view = 'match';
      playGameStarted();

      await new Promise((r) => setTimeout(r, 80));
      await joinOrSpectate(created.id);
      liveMatches = await getLiveMatches();
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : String(err);
    }
  }

  async function handleResign() {
    if (!hub || !activeMatchId || !session) return;
    confirmAction = null;
    try {
      const ok = await hub.invoke<boolean>('Resign', activeMatchId, session.token);
      if (!ok) errorMsg = 'Resign was rejected by the server.';
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : String(err);
    }
  }

  async function handleOfferDraw() {
    if (!hub || !activeMatchId || !session) return;
    confirmAction = null;
    try {
      const ok = await hub.invoke<boolean>('OfferDraw', activeMatchId, session.token);
      if (ok) drawOfferBy = myColor;
      else errorMsg = 'Draw offer was rejected (offers are made on your turn).';
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : String(err);
    }
  }

  async function handleAcceptDraw() {
    if (!hub || !activeMatchId || !session) return;
    try {
      const ok = await hub.invoke<boolean>('AcceptDraw', activeMatchId, session.token);
      if (!ok) errorMsg = 'Accepting the draw was rejected by the server.';
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : String(err);
    }
  }

  async function handleDeclineDraw() {
    if (!hub || !activeMatchId || !session) return;
    try {
      await hub.invoke<boolean>('DeclineDraw', activeMatchId, session.token);
      drawOfferBy = null;
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : String(err);
    }
  }

  async function handleOfferTakeback() {
    if (!hub || !activeMatchId || !session) return;
    try {
      const ok = await hub.invoke<boolean>('OfferTakeback', activeMatchId, session.token);
      if (ok) takebackBy = myColor;
      else errorMsg = 'Takeback offer was rejected by the server.';
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : String(err);
    }
  }

  async function handleAcceptTakeback() {
    if (!hub || !activeMatchId || !session) return;
    try {
      const ok = await hub.invoke<boolean>('AcceptTakeback', activeMatchId, session.token);
      if (!ok) errorMsg = 'Accepting the takeback was rejected by the server.';
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : String(err);
    }
  }

  async function handleDeclineTakeback() {
    if (!hub || !activeMatchId || !session) return;
    try {
      await hub.invoke<boolean>('DeclineTakeback', activeMatchId, session.token);
      takebackBy = null;
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : String(err);
    }
  }

  async function handleHumanMove(uci: string) {
    if (!hub || !activeMatchId || !session) return;
    try {
      const accepted = await hub.invoke<boolean>('SubmitMove', activeMatchId, uci, session.token);
      if (!accepted) {
        const expectedId = turnColor === 'white' ? activeWhiteId : activeBlackId;
        errorMsg = `Move ${uci} was rejected by the server (your id ${session.id.slice(0, 8)} vs ${turnColor} player ${expectedId?.slice(0, 8) ?? '?'}) — resyncing board.`;
        console.warn('[ChessArena] SubmitMove rejected', { uci, sessionId: session.id, expectedId, turnColor });
        await hub.invoke('JoinMatch', activeMatchId, session.token);
      }
    } catch (err) {
      errorMsg = err instanceof Error ? err.message : String(err);
    }
  }

  onMount(() => {
    auth = parseStoredSession(localStorage.getItem(AUTH_STORAGE_KEY), AUTH_STORAGE_KEY);
    guest = parseStoredSession(localStorage.getItem(GUEST_STORAGE_KEY), GUEST_STORAGE_KEY);

    hub = createGameHub();

    hub.on('MatchState', (snap: LiveMatchSnapshot) => {
      if (activeMatchId && snap.matchId !== activeMatchId) return; // stale match event
      applySnapshot(snap);
    });

    hub.on('MovePlayed', (ev: MovePlayedPayload) => {
      if (ev.gameId !== activeMatchId) return; // stale match event
      if (ev.ply <= moves.length) return; // duplicate delivery (e.g. after resync)
      if (ev.ply > moves.length + 1) {
        void hub?.invoke('JoinMatch', activeMatchId, session?.token ?? null).catch(() => {}); // gap: resync via snapshot
        return;
      }
      fen = ev.fen;
      turnColor = ev.sideToMove === 'White' ? 'white' : 'black';
      inCheck = ev.inCheck ?? false;
      legalDests = ev.legalDests ?? {};
      if (ev.uci.length >= 4) {
        lastMove = [ev.uci.slice(0, 2) as Key, ev.uci.slice(2, 4) as Key];
      }
      moves = [...moves, ev.uci];
      sans = [...sans, ev.san ?? ev.uci];
      if (soundOn && ev.san) playSanSound(ev.san);
      whiteSecs = parseClockSecs(ev.whiteRemaining);
      blackSecs = parseClockSecs(ev.blackRemaining);
      const now = Date.now();
      clockAtMs = now;
      nowMs = now;
      drawOfferBy = normColor(ev.drawOfferBy); // server lapses offers on any move
      takebackBy = normColor(ev.takebackBy);
    });

    hub.on('DrawOffered', (ev: { matchId: string; by: string }) => {
      if (ev.matchId !== activeMatchId) return;
      drawOfferBy = normColor(ev.by);
      noticeMsg = drawOfferBy === myColor ? 'Draw offered — waiting for opponent…' : 'Opponent offers a draw.';
    });

    hub.on('DrawOfferDeclined', (ev: { matchId: string; by: string }) => {
      if (ev.matchId !== activeMatchId) return;
      drawOfferBy = null;
      noticeMsg = 'Draw offer declined.';
    });

    hub.on('TakebackOffered', (ev: { matchId: string; by: string }) => {
      if (ev.matchId !== activeMatchId) return;
      takebackBy = normColor(ev.by);
      noticeMsg =
        takebackBy === myColor ? 'Takeback offered — waiting…' : 'Opponent offers a takeback.';
    });

    hub.on('TakebackDeclined', (ev: { matchId: string; by: string }) => {
      if (ev.matchId !== activeMatchId) return;
      takebackBy = null;
      noticeMsg = 'Takeback declined.';
    });

    hub.on('GameEnded', (ev: { matchId: string; outcome: string }) => {
      if (ev.matchId !== activeMatchId) return; // stale match event
      statusText = `Finished: ${ev.outcome}`;
      legalDests = {};
      drawOfferBy = null;
      takebackBy = null;
      confirmAction = null;
      if (soundOn) playMoveSound('end');
      void refreshAll();
      void loadElos(false); // refresh current Elos so +/- deltas vs baseline render
      // Fetch persisted FENs so the player/spectator can immediately scrub through the finished game.
      const finishedId = ev.matchId;
      void getMatchSummary(finishedId)
        .then((summary) => {
          if (activeMatchId !== finishedId || !summary.fens?.length) return;
          replayFens = summary.fens;
          replayPly = summary.fens.length - 1;
        })
        .catch(() => {});
    });

    hub.onreconnecting(() => {
      hubStatus = 'connecting';
    });
    hub.onreconnected(() => {
      hubStatus = 'connected';
      // Automatic reconnect gets a new connection id — server group membership is gone,
      // so re-join the active match to resume receiving moves.
      if (activeMatchId) void joinOrSpectate(activeMatchId);
    });
    hub.onclose(() => {
      hubStatus = 'error';
    });

    const clockTimer = setInterval(() => (nowMs = Date.now()), 250);
    const onFocus = () => (nowMs = Date.now());
    window.addEventListener('focus', onFocus);

    void (async () => {
      try {
        await hub!.start();
        hubStatus = 'connected';
      } catch (err) {
        hubStatus = 'error';
        errorMsg = err instanceof Error ? err.message : String(err);
      }
      // REST data loads independently of the hub: a SignalR failure shouldn't blank the page.
      try {
        await refreshAll();
        const inviteId = new URLSearchParams(window.location.search).get('match');
        if (inviteId) {
          await openInviteLink(inviteId);
        }
      } catch (err) {
        if (!errorMsg) errorMsg = err instanceof Error ? err.message : String(err);
      }
    })();

    return () => {
      clearInterval(clockTimer);
      window.removeEventListener('focus', onFocus);
      stopInvitePoll();
      stopMatchmaking();
      void hub?.stop();
    };
  });

  $effect(() => {
    void selectedCategory;
    void botsOnly;
    if (hubStatus === 'connected') {
      void getLeaderboard(selectedCategory, botsOnly).then((lb) => (leaderboard = lb));
    }
  });
</script>
<svelte:window onkeydown={handleWindowKeydown} />

<AppHeader
  {hubStatus}
  {soundOn}
  {auth}
  {guest}
  bind:authMode
  bind:authName
  bind:authPass
  onHome={() => void goHome()}
  onToggleSound={toggleSound}
  onShowBotModal={() => (showBotModal = true)}
  onLogout={handleLogout}
  onLeaveGuest={handleLeaveGuest}
  onAuthSubmit={handleAuthSubmit}
/>

{#if errorMsg}
  <div class="error-banner">{errorMsg}</div>
{/if}
{#if noticeMsg}
  <div class="notice-banner">{noticeMsg}</div>
{/if}

{#if view === 'home'}
  <nav class="home-tabs">
    <button class:active={homeTab === 'play'} onclick={() => (homeTab = 'play')}>Play</button>
    <button class:active={homeTab === 'leaderboard'} onclick={() => (homeTab = 'leaderboard')}>Leaderboard</button>
    <button class:active={homeTab === 'live'} onclick={() => (homeTab = 'live')}>Live Matches</button>
    <button class:active={homeTab === 'history'} onclick={() => (homeTab = 'history')}>History</button>
    <button class:active={homeTab === 'bots'} onclick={() => (homeTab = 'bots')}>Bots</button>
  </nav>

  <main class="home-layout">
    {#if homeTab === 'play'}
      <PlayTab
        {myActiveMatch}
        onResume={(id) => void joinOrSpectate(id)}
        timePresets={TIME_PRESETS}
        bind:presetIndex
        {mmSearching}
        {mmElapsed}
        onCancelMatchmaking={handleCancelMatchmaking}
        onFindMatch={handleFindMatch}
        {auth}
        {guest}
        onLeaveGuest={handleLeaveGuest}
        onPlayAsGuest={handlePlayAsGuest}
        {players}
        bind:botOpponentId
        bind:playAs
        bind:botDepth
        onStartVsBot={handleStartVsBot}
        bind:friendlyPresetIndex
        bind:friendlyColor
        {inviteBusy}
        onCreateInvite={handleCreateInvite}
      />
    {:else if homeTab === 'leaderboard'}
      <LeaderboardTab
        categories={CATEGORIES}
        bind:selectedCategory
        bind:botsOnly
        {leaderboard}
        onRefresh={() => void refreshAll()}
      />
    {:else if homeTab === 'live'}
      <LiveTab
        {liveMatches}
        onRefresh={() => void refreshAll()}
        onSpectate={(id) => void joinOrSpectate(id)}
      />
    {:else if homeTab === 'history'}
      <HistoryTab
        categories={CATEGORIES}
        {historyMatches}
        {historyLoading}
        bind:historyScope
        bind:historyCategory
        bind:historySearch
        {session}
        onLoadHistory={() => void loadHistory()}
        onSpectate={(id) => void joinOrSpectate(id)}
      />
    {:else}
      <BotsTab {players} onShowBotModal={() => (showBotModal = true)} />
    {/if}
  </main>
{:else}
  <MatchView
    {boardOrientation}
    {activeBlackName}
    {activeWhiteName}
    {materialDiff}
    {topIsTurn}
    {topLow}
    {blackClockDisplay}
    {whiteClockDisplay}
    {showEvalBar}
    {evalData}
    {evalLoading}
    {activeMatchId}
    {myColor}
    {displayedFen}
    {displayedLastMove}
    turnColor={displayedTurnColor}
    {isReviewing}
    {legalDests}
    inCheck={displayedInCheck}
    checkmate={displayedCheckmate}
    {bothReady}
    {handleHumanMove}
    bind:confirmAction
    {bottomIsTurn}
    {bottomLow}
    {pendingSummary}
    {session}
    {auth}
    {myReadyClicked}
    {haveSnapshot}
    {myReadySide}
    {handleReady}
    {copyMatchLink}
    {inviteCopied}
    {handleClaimInvite}
    {inviteBusy}
    {statusText}
    {tcLabel}
    {moves}
    {moveRows}
    {opponentIsBot}
    {handleResign}
    {drawOfferBy}
    {handleAcceptDraw}
    {handleDeclineDraw}
    {handleOfferDraw}
    {takebackBy}
    {handleAcceptTakeback}
    {handleDeclineTakeback}
    {lastMover}
    {handleOfferTakeback}
    {isFinishedMatch}
    bind:boardFlipped
    {goHome}
    {eloById}
    {eloDelta}
    {activeWhiteId}
    {activeBlackId}
    {whiteDisplaySecs}
    {blackDisplaySecs}
    {isLiveMatch}
    {replayPly}
    {replayFens}
    {stepReplay}
  />
{/if}

{#if showBotModal}
  <BotModal
    {botBusy}
    bind:botMode
    bind:botName
    bind:botDescription
    bind:botDockerTag
    bind:botSource
    bind:botLanguage
    onClose={() => (showBotModal = false)}
    onSubmit={handleCreateBot}
  />
{/if}
