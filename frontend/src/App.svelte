<script lang="ts">
  import { onMount } from 'svelte';
  import type { HubConnection } from '@microsoft/signalr';
  import type { Color, Key } from 'chessground/types';
  import ChessBoard from './lib/ChessBoard.svelte';
  import EvalBar from './lib/EvalBar.svelte';
  import { playMoveSound, playSanSound, speakGameStarted } from './lib/sounds';
  import { formatSecs, parseClockSecs, tickingRemaining } from './lib/clocks';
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
  let movesEl = $state<HTMLDivElement | null>(null);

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
    const nextWhiteSecs = parseClockSecs(snap.whiteRemaining);
    const nextBlackSecs = parseClockSecs(snap.blackRemaining);
    const sameTurn =
      snap.sideToMove === (turnColor === 'white' ? 'White' : 'Black') &&
      nextWhiteSecs === whiteSecs &&
      nextBlackSecs === blackSecs;
    whiteSecs = nextWhiteSecs;
    blackSecs = nextBlackSecs;
    readyWhite = snap.readyWhite ?? true;
    readyBlack = snap.readyBlack ?? true;
    bothReady = readyWhite && readyBlack;
    drawOfferBy = normColor(snap.drawOfferBy);
    takebackBy = normColor(snap.takebackBy);
    haveSnapshot = true;
    // Tick from the SERVER's snapshot time (all windows agree regardless of receipt
    // time); only fall back to preserving the old base for legacy snapshots.
    if (snap.serverNowMs) clockAtMs = snap.serverNowMs;
    else if (!sameTurn) clockAtMs = Date.now();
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

  async function copyInviteLink() {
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
      noticeMsg = 'Invite link copied!';
      if (inviteCopiedTimer) clearTimeout(inviteCopiedTimer);
      inviteCopiedTimer = setTimeout(() => (inviteCopied = false), 2000);
    } else {
      window.prompt('Copy this invite link:', url);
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
    }, 2500);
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
      clockAtMs = ev.serverNowMs ?? Date.now();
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

  // Keep the newest move in view in the history table.
  $effect(() => {
    void moves.length;
    if (movesEl) movesEl.scrollTop = movesEl.scrollHeight;
  });
</script>

<svelte:window onkeydown={handleWindowKeydown} />

<header class="topbar">
  <button class="brand" onclick={() => void goHome()} title="Go to home">
    <h1>ChessArena</h1>
    {#if hubStatus !== 'connected'}
      <span class="badge">{hubStatus === 'connecting' ? 'Reconnecting…' : 'Offline'}</span>
    {/if}
  </button>
  <div class="auth-bar">
    <button onclick={toggleSound} title="Toggle move sounds">{soundOn ? '🔊' : '🔇'}</button>
    {#if auth}
      <span class="user-pill">Signed in as <strong>{auth.name}</strong></span>
      <button onclick={() => (showBotModal = true)}>Register Bot</button>
      <button onclick={handleLogout}>Logout</button>
    {:else if guest}
      <span class="user-pill">Guest <strong>{guest.name}</strong> (unrated)</span>
      <button onclick={() => (showBotModal = true)}>Register Bot</button>
      <button onclick={handleLeaveGuest}>Leave guest</button>
    {:else}
      <form onsubmit={handleAuthSubmit} class="auth-form">
        <input placeholder="Username" bind:value={authName} required />
        <input type="password" placeholder="Password" bind:value={authPass} required minlength="4" />
        <button type="submit" class="primary">{authMode === 'login' ? 'Login' : 'Register'}</button>
        <button type="button" onclick={() => (authMode = authMode === 'login' ? 'register' : 'login')}>
          {authMode === 'login' ? 'Need account?' : 'Have account?'}
        </button>
      </form>
      <button onclick={() => (showBotModal = true)}>Register Bot</button>
    {/if}
  </div>
</header>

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
      {#if myActiveMatch}
        <section class="panel wide resume-banner">
          <strong>Game in progress</strong>
          <span class="muted">
            {myActiveMatch.whiteName} vs {myActiveMatch.blackName} · {myActiveMatch.category} ·
            {myActiveMatch.moves.length} plies — your clock is running.
          </span>
          <button class="primary" onclick={() => void joinOrSpectate(myActiveMatch!.matchId)}>
            Resume Game
          </button>
        </section>
      {/if}

      <section class="panel wide mm-card">
        <h2>Quick Match — Ranked</h2>
        <p class="muted">
          Paired by time control and rating — the Elo window widens while you wait. Accounts only;
          guests play unrated via Invite Link below.
        </p>
        <div class="tabs">
          {#each TIME_PRESETS as preset, idx}
            <button class:active={presetIndex === idx} onclick={() => (presetIndex = idx)}>
              {preset.label}
            </button>
          {/each}
        </div>
        {#if mmSearching}
          <div class="searching-row">
            <span class="spinner" aria-hidden="true"></span>
            <span>Searching for opponent… {mmElapsed}s</span>
            <button onclick={handleCancelMatchmaking}>Cancel</button>
          </div>
        {:else}
          <button class="primary big-play" onclick={handleFindMatch}>▶ Find Match</button>
        {/if}
      </section>

      <section class="panel wide">
        <h2>Play vs Bot</h2>
        <p class="muted">
          You against a bot — rated only if you're logged in (guest games are unrated).
          Humans meet via Quick Match (ranked) above or an Invite Link below;
          there's deliberately no "pick any player" launcher.
        </p>
        {#if !auth}
          {#if guest}
            <div class="info-row">
              <span class="pill">👤 {guest.name} (guest — unrated games)</span>
              <button onclick={handleLeaveGuest}>Leave guest</button>
            </div>
          {:else}
            <div class="field">
              <button onclick={handlePlayAsGuest}>Play as Guest (unrated)</button>
              <span class="muted">No account needed. You get a temporary guest identity for this browser.</span>
            </div>
          {/if}
        {/if}
        <div class="field">
          <label for="bot-opponent">Opponent bot</label>
          <select id="bot-opponent" bind:value={botOpponentId}>
            {#each players.filter((p) => p.isbot) as p}
              <option value={p.id}>{p.name} 🤖</option>
            {/each}
          </select>
        </div>

        <div class="field">
          <label for="play-as">You play</label>
          <select id="play-as" bind:value={playAs}>
            <option value="white">White</option>
            <option value="black">Black</option>
          </select>
          <label class="inline">
            Bot depth <input type="number" min="1" max="6" bind:value={botDepth} />
          </label>
        </div>

        <div class="field">
          <label for="tc">Time Control</label>
          <select id="tc" bind:value={presetIndex}>
            {#each TIME_PRESETS as preset, idx}
              <option value={idx}>{preset.label}</option>
            {/each}
          </select>
        </div>

        <button class="primary" onclick={handleStartVsBot}>Start Match vs Bot</button>
        {#if players.filter((p) => p.isbot).length === 0}
          <p class="muted">
            No bots yet — the Built-in Engine appears after the API's first start, or register your own in the Bots tab.
          </p>
        {/if}

        <hr />

        <h2>Friendly Match (Invite Link)</h2>
        <p class="muted">
          Unranked 1v1 in two browsers. You get a link; whoever opens it claims the other colour —
          as their account, or anonymously as a guest.
        </p>
        <div class="field">
          <label for="friendly-tc">Time Control</label>
          <select id="friendly-tc" bind:value={friendlyPresetIndex} disabled={inviteBusy}>
            {#each TIME_PRESETS as preset, idx}
              <option value={idx}>{preset.label}</option>
            {/each}
          </select>
        </div>
        <div class="field">
          <label for="friendly-color">Play as</label>
          <select id="friendly-color" bind:value={friendlyColor} disabled={inviteBusy}>
            <option value="white">White</option>
            <option value="black">Black</option>
            <option value="random">Random</option>
          </select>
        </div>
        <button class="primary" onclick={handleCreateInvite} disabled={inviteBusy}>
          {inviteBusy ? 'Creating…' : 'Create Invite Link'}
        </button>
      </section>
    {:else if homeTab === 'leaderboard'}
      <section class="panel wide">
        <div class="row-between">
          <h2>Leaderboard</h2>
          <button onclick={() => void refreshAll()}>Refresh</button>
        </div>
        <div class="tabs">
          {#each CATEGORIES as cat}
            <button class:active={selectedCategory === cat} onclick={() => (selectedCategory = cat)}>
              {cat}
            </button>
          {/each}
        </div>
        <label class="inline">
          <input type="checkbox" bind:checked={botsOnly} />
          Bots only
        </label>

        <table>
          <thead>
            <tr>
              <th>#</th>
              <th>Player</th>
              <th>Elo</th>
              <th>Win%</th>
            </tr>
          </thead>
          <tbody>
            {#if leaderboard.length === 0}
              <tr><td colspan="4" class="muted">No completed {selectedCategory} games yet.</td></tr>
            {:else}
              {#each leaderboard as row}
                <tr>
                  <td>{row.rank}</td>
                  <td>{row.name}{row.isBot ? ' 🤖' : ''}</td>
                  <td><strong>{row.elo}</strong></td>
                  <td>{Math.round(row.winRate * 100)}%</td>
                </tr>
              {/each}
            {/if}
          </tbody>
        </table>
      </section>
    {:else if homeTab === 'live'}
      <section class="panel wide">
        <div class="row-between">
          <h2>Live Matches</h2>
          <button onclick={() => void refreshAll()}>Refresh</button>
        </div>
        {#if liveMatches.length === 0}
          <p class="muted">No active matches right now.</p>
        {:else}
          <div class="stack">
            {#each liveMatches as m}
              <button class="live-card" onclick={() => void joinOrSpectate(m.matchId)}>
                <strong>{m.whiteName} vs {m.blackName}</strong>
                <span class="muted">{m.category} · {m.moves.length} plies</span>
              </button>
            {/each}
          </div>
        {/if}
      </section>
    {:else if homeTab === 'history'}
      <section class="panel wide">
        <div class="row-between">
          <h2>Match History</h2>
          <button onclick={() => void loadHistory()} disabled={historyLoading}>
            {historyLoading ? 'Loading…' : 'Refresh'}
          </button>
        </div>
        <div class="history-filters">
          <div class="row-actions">
            <button
              class:primary={historyScope === 'all'}
              onclick={() => (historyScope = 'all')}
            >
              All Matches
            </button>
            {#if session}
              <button
                class:primary={historyScope === 'mine'}
                onclick={() => (historyScope = 'mine')}
              >
                My Games ({session.name})
              </button>
            {/if}
          </div>
          <div class="history-filter-row">
            <select bind:value={historyCategory} aria-label="Filter by category">
              <option value="">All categories</option>
              {#each CATEGORIES as cat}
                <option value={cat}>{cat}</option>
              {/each}
            </select>
            <input
              type="search"
              placeholder="Filter by player name…"
              bind:value={historySearch}
            />
          </div>
        </div>
        {#if historyLoading && historyMatches.length === 0}
          <p class="muted">Loading finished matches…</p>
        {:else if historyMatches.length === 0}
          <p class="muted">No completed matches match these filters yet.</p>
        {:else}
          <div class="stack">
            {#each historyMatches as m}
              <button class="live-card" onclick={() => void joinOrSpectate(m.id)}>
                <div>
                  <strong>{m.whiteName} vs {m.blackName}</strong>
                  <div class="muted">
                    {m.category} · {m.moveCount} plies · {m.isRanked ? 'Ranked' : 'Unrated'}
                  </div>
                </div>
                <span class="pill">{m.outcome}</span>
              </button>
            {/each}
          </div>
        {/if}
      </section>
    {:else}
      <section class="panel wide">
        <div class="row-between">
          <h2>Bots</h2>
          <button class="primary" onclick={() => (showBotModal = true)}>Register Bot</button>
        </div>
        {#if players.filter((p) => p.isbot).length === 0}
          <p class="muted">No bots registered yet.</p>
        {:else}
          <div class="stack">
            {#each players.filter((p) => p.isbot) as p}
              <div class="bot-row">
                <div>
                  <strong>{p.name} 🤖</strong>
                  {#if p.description}<div class="muted">{p.description}</div>{/if}
                </div>
                <span class="muted">
                  {p.dockerImageTag ? `Docker: ${p.dockerImageTag}` : 'Built-in C# engine'}
                </span>
              </div>
            {/each}
          </div>
        {/if}
      </section>
    {/if}
  </main>
{:else}
  <!-- Match view: only this match — board on the left, info + move table on the right. -->
  <main class="match-layout">
    <section class="board-col">
      <div class="clock-bar">
        <span>{boardOrientation === 'white' ? activeBlackName : activeWhiteName}{#if (boardOrientation === 'white' ? -materialDiff : materialDiff) > 0}<span class="material">+{boardOrientation === 'white' ? -materialDiff : materialDiff}</span>{/if}</span>
        <span class="clock" class:active-turn={topIsTurn} class:low-time={topLow}>{boardOrientation === 'white' ? blackClockDisplay : whiteClockDisplay}</span>
      </div>

      <div class="board-stage">
        {#if showEvalBar}
          <EvalBar {evalData} loading={evalLoading} orientation={boardOrientation} />
        {/if}
        {#key `${activeMatchId}-${myColor}`}
          <ChessBoard
            fen={displayedFen}
            lastMove={displayedLastMove}
            orientation={boardOrientation}
            {turnColor}
            myColor={isReviewing ? 'none' : myColor}
            legalDests={isReviewing ? {} : legalDests}
            inCheck={isReviewing ? false : inCheck}
            ready={bothReady}
            onMove={handleHumanMove}
          />
        {/key}
      </div>

      <div class="clock-bar">
        <span>{boardOrientation === 'white' ? activeWhiteName : activeBlackName}{#if (boardOrientation === 'white' ? materialDiff : -materialDiff) > 0}<span class="material">+{boardOrientation === 'white' ? materialDiff : -materialDiff}</span>{/if}</span>
        <span class="clock" class:active-turn={bottomIsTurn} class:low-time={bottomLow}>{boardOrientation === 'white' ? whiteClockDisplay : blackClockDisplay}</span>
      </div>
    </section>

    <aside class="panel match-panel">
      <h2>Match</h2>
      {#if pendingSummary?.state === 'WaitingForOpponent'}
        <div class="invite-box">
          {#if session?.id === pendingSummary.creatorPlayerId}
            <strong>Waiting for your opponent…</strong>
            <span class="muted">Share the invite link — the game starts when they claim the open seat.</span>
            <input
              readonly
              value={window.location.href}
              onfocus={(e) => e.currentTarget.select()}
              aria-label="Invite link"
            />
            {#if !myReadyClicked}
              <button class="primary" onclick={handleReady}>I'm Ready</button>
            {:else}
              <span class="muted">You're ready — waiting for opponent…</span>
            {/if}
            <button onclick={copyInviteLink}>
              {inviteCopied ? '✓ Copied!' : 'Copy Invite Link'}
            </button>
          {:else}
            <strong>You've been invited to a friendly game</strong>
            <span class="muted">
              {pendingSummary.whiteName} vs {pendingSummary.blackName} · claim the open seat to play
              (unrated{#if !auth}, anonymously as a guest{/if}).
            </span>
            <button class="primary" onclick={handleClaimInvite} disabled={inviteBusy}>
              {inviteBusy ? 'Joining…' : 'Join Match'}
            </button>
          {/if}
        </div>
      {/if}
      {#if haveSnapshot && myColor !== 'none' && !myReadySide && !myReadyClicked}
        <button class="primary" onclick={handleReady}>I'm Ready</button>
      {:else if haveSnapshot && myColor !== 'none' && myReadyClicked && !myReadySide}
        <div class="info-row muted">You're ready — waiting for opponent…</div>
      {/if}
      <div class="info-row">
        <span class="pill">
          {statusText}
          {#if myColor !== 'none'} · You are <strong>{myColor}</strong>{:else if activeMatchId} · Spectating{/if}
        </span>
      </div>
      <div class="info-row muted">
        {tcLabel} · {moves.length} plies · {turnColor} to move
        {#if inCheck}<span class="check-badge">Check!</span>{/if}
      </div>
      {#if statusText.startsWith('Live') && !bothReady}
        <div class="info-row muted">Waiting for opponent to connect… clocks start when both players are in.</div>
      {/if}
      <div class="info-row">
        <span>⚪ {activeWhiteName}{#if materialDiff > 0}<span class="material">+{materialDiff}</span>{/if} — <span
          class="clock-inline"
          class:active-turn={isLiveMatch && turnColor === 'white'}
          class:low-time={isLiveMatch && turnColor === 'white' && whiteDisplaySecs < 10}
        >{whiteClockDisplay}</span>
        <span class="elo">Elo {eloById[activeWhiteId ?? ''] ?? '—'}</span>{#if eloDelta(activeWhiteId) !== null}<span class="elo-delta" class:pos={(eloDelta(activeWhiteId) ?? 0) > 0} class:neg={(eloDelta(activeWhiteId) ?? 0) < 0}>{(eloDelta(activeWhiteId) ?? 0) > 0 ? '+' : ''}{eloDelta(activeWhiteId)}</span>{/if}</span>
      </div>
      <div class="info-row">
        <span>⚫ {activeBlackName}{#if materialDiff < 0}<span class="material">+{-materialDiff}</span>{/if} — <span
          class="clock-inline"
          class:active-turn={isLiveMatch && turnColor === 'black'}
          class:low-time={isLiveMatch && turnColor === 'black' && blackDisplaySecs < 10}
        >{blackClockDisplay}</span>
        <span class="elo">Elo {eloById[activeBlackId ?? ''] ?? '—'}</span>{#if eloDelta(activeBlackId) !== null}<span class="elo-delta" class:pos={(eloDelta(activeBlackId) ?? 0) > 0} class:neg={(eloDelta(activeBlackId) ?? 0) < 0}>{(eloDelta(activeBlackId) ?? 0) > 0 ? '+' : ''}{eloDelta(activeBlackId)}</span>{/if}</span>
      </div>
      {#if myColor !== 'none' && activeMatchId && statusText.startsWith('Live')}
        <div class="row-actions">
          {#if confirmAction === 'resign'}
            <span>Resign this game?</span>
            <button class="danger" onclick={handleResign}>Yes, resign</button>
            <button onclick={() => (confirmAction = null)}>Cancel</button>
          {:else}
            <button onclick={() => (confirmAction = 'resign')}>Resign</button>
          {/if}

          {#if !opponentIsBot}
            {#if drawOfferBy === myColor}
              <span class="pill">Draw offered — waiting…</span>
            {:else if drawOfferBy && drawOfferBy !== myColor}
              <span>Opponent offers a draw</span>
              <button class="primary" onclick={handleAcceptDraw}>Accept</button>
              <button onclick={handleDeclineDraw}>Decline</button>
            {:else if confirmAction === 'offer'}
              <span>Offer a draw?</span>
              <button class="primary" onclick={handleOfferDraw}>Send offer</button>
              <button onclick={() => (confirmAction = null)}>Cancel</button>
            {:else}
              <button
                onclick={() => (confirmAction = 'offer')}
                disabled={turnColor !== myColor}
                title={turnColor !== myColor ? 'Draw offers are made on your turn' : 'Offer a draw'}
              >
                Offer Draw
              </button>
            {/if}

            {#if takebackBy === myColor}
              <span class="pill">Takeback offered — waiting…</span>
            {:else if takebackBy && takebackBy !== myColor}
              <span>Opponent offers a takeback</span>
              <button class="primary" onclick={handleAcceptTakeback}>Accept</button>
              <button onclick={handleDeclineTakeback}>Decline</button>
            {:else if lastMover === myColor}
              <button onclick={handleOfferTakeback} title="Offer to undo the last move(s)">Takeback</button>
            {/if}
          {/if}
        </div>
      {/if}
      <div class="row-actions">
        {#if activeMatchId && !isFinishedMatch}
          <button onclick={copyInviteLink}>
            {inviteCopied ? '✓ Copied!' : 'Copy Invite Link'}
          </button>
        {/if}
        {#if isFinishedMatch || myColor === 'none'}
          <button onclick={() => (boardFlipped = !boardFlipped)}>Flip Board</button>
        {/if}
        <button onclick={() => void goHome()}>← Home</button>
      </div>

      {#if showEvalBar && evalData}
        <div class="info-row muted">
          Engine (d{evalData.depth}):
          <strong>
            {evalData.mateIn !== null
              ? evalData.mateIn === 0
                ? 'Checkmate'
                : `${evalData.mateIn > 0 ? 'White' : 'Black'} M${Math.abs(evalData.mateIn)}`
              : `${evalData.scoreCp >= 0 ? '+' : ''}${(evalData.scoreCp / 100).toFixed(2)}`}
          </strong>
          {#if evalData.bestMoveSan} · Best: <code>{evalData.bestMoveSan}</code>{/if}
        </div>
      {/if}

      <hr />

      <div class="row-between">
        <h3>Moves</h3>
        {#if isReviewing}
          <div class="replay-controls">
            <button onclick={() => stepReplay(0)} disabled={(replayPly ?? 0) <= 0} title="Start (Home)">|&lt;</button>
            <button onclick={() => stepReplay((replayPly ?? replayFens.length - 1) - 1)} disabled={(replayPly ?? 0) <= 0} title="Previous (←)">&lt;</button>
            <span class="muted">{replayPly ?? moves.length}/{moves.length}</span>
            <button onclick={() => stepReplay((replayPly ?? 0) + 1)} disabled={(replayPly ?? replayFens.length - 1) >= replayFens.length - 1} title="Next (→)">&gt;</button>
            <button onclick={() => stepReplay(replayFens.length - 1)} disabled={(replayPly ?? replayFens.length - 1) >= replayFens.length - 1} title="End (End)">&gt;|</button>
          </div>
        {/if}
      </div>
      <div class="moves-table-wrap" bind:this={movesEl}>
        {#if moveRows.length === 0}
          <p class="muted">No moves yet.</p>
        {:else}
          <table class="moves-table">
            <thead>
              <tr>
                <th>#</th>
                <th>White</th>
                <th>Black</th>
              </tr>
            </thead>
            <tbody>
              {#each moveRows as [whiteMove, blackMove], i}
                <tr class:last={!isReviewing && i === moveRows.length - 1}>
                  <td class="muted">{i + 1}.</td>
                  <td>
                    {#if isReviewing}
                      <button
                        class="move-btn"
                        class:active={replayPly === i * 2 + 1}
                        onclick={() => stepReplay(i * 2 + 1)}
                      >
                        {whiteMove}
                      </button>
                    {:else}
                      {whiteMove}
                    {/if}
                  </td>
                  <td>
                    {#if isReviewing && blackMove}
                      <button
                        class="move-btn"
                        class:active={replayPly === i * 2 + 2}
                        onclick={() => stepReplay(i * 2 + 2)}
                      >
                        {blackMove}
                      </button>
                    {:else}
                      {blackMove}
                    {/if}
                  </td>
                </tr>
              {/each}
            </tbody>
          </table>
        {/if}
      </div>
    </aside>
  </main>
{/if}

{#if showBotModal}
  <div
    class="modal-backdrop"
    role="presentation"
    onclick={(e) => {
      if (e.target === e.currentTarget && !botBusy) showBotModal = false;
    }}
    onkeydown={(e) => {
      if (e.key === 'Escape' && !botBusy) showBotModal = false;
    }}
  >
    <form class="modal panel" onsubmit={handleCreateBot}>
      <div class="row-between">
        <h2>Register Your Bot</h2>
        <button type="button" disabled={botBusy} onclick={() => (showBotModal = false)}>✕</button>
      </div>

      <label class="inline">
        <input type="radio" bind:group={botMode} value="builtin" disabled={botBusy} />
        Built-in C# engine
      </label>
      <label class="inline">
        <input type="radio" bind:group={botMode} value="docker" disabled={botBusy} />
        Existing Docker image tag
      </label>
      <label class="inline">
        <input type="radio" bind:group={botMode} value="paste" disabled={botBusy} />
        Paste UCI source code — built into a Docker image for you
      </label>

      <input placeholder="Bot name (e.g. StockBot)" bind:value={botName} required disabled={botBusy} />
      <input
        placeholder="Description (shown in the Bots tab)"
        bind:value={botDescription}
        disabled={botBusy}
      />

      {#if botMode === 'docker'}
        <input
          placeholder="Docker image tag (e.g. my-bot:latest)"
          bind:value={botDockerTag}
          required
          disabled={botBusy}
        />
      {:else if botMode === 'paste'}
        <label for="bot-lang">Language</label>
        <select id="bot-lang" bind:value={botLanguage} disabled={botBusy}>
          <option value="python">Python (single .py file)</option>
          <option value="cpp">C++ (single .cpp file)</option>
          <option value="csharp">C# (single Program.cs)</option>
          <option value="javascript">JavaScript (single .js file)</option>
          <option value="go">Go (single .go file)</option>
        </select>
        <textarea
          class="code-input"
          placeholder="Paste your single-file UCI engine source here (must speak UCI: uci/isready/position/go)…"
          bind:value={botSource}
          rows="12"
          spellcheck="false"
          disabled={botBusy}
        ></textarea>
        <p class="muted">
          We build it into a locked-down Docker image (no network at runtime) and register it as a
          public bot. The build can take a minute on first use while the base image downloads.
        </p>
      {/if}

      <button type="submit" class="primary" disabled={botBusy}>
        {botBusy ? 'Building Docker image… (first build may pull a base image)' : 'Add Public Bot'}
      </button>
    </form>
  </div>
{/if}

<style>
  .topbar {
    display: flex;
    flex-wrap: wrap;
    justify-content: space-between;
    align-items: center;
    gap: 12px;
    padding: 12px 24px;
    background: var(--panel);
    border-bottom: 1px solid var(--border);
  }
  .brand, .auth-bar, .auth-form {
    display: flex;
    align-items: center;
    gap: 10px;
    flex-wrap: wrap;
  }
  .brand {
    background: none;
    border: none;
    padding: 0;
    cursor: pointer;
    color: var(--text);
  }
  .brand:hover h1 {
    text-decoration: underline;
  }
  .topbar h1 {
    font-size: 1.25rem;
    margin: 0;
  }
  .badge {
    font-size: 0.78rem;
    padding: 4px 10px;
    border-radius: 999px;
    background: #5c2b29;
  }
  .user-pill {
    font-size: 0.88rem;
    color: var(--muted);
  }
  .error-banner {
    background: #6b2020;
    padding: 10px 24px;
    font-size: 0.9rem;
  }
  .notice-banner {
    background: #2e4a1f;
    padding: 10px 24px;
    font-size: 0.9rem;
  }
  .home-tabs {
    display: flex;
    gap: 6px;
    justify-content: center;
    padding: 14px 20px 0;
    max-width: 100%;
    overflow-x: auto;
  }
  .home-tabs button {
    flex: 0 0 auto;
    white-space: nowrap;
  }
  @media (max-width: 560px) {
    .topbar {
      padding: 10px 12px;
    }
    .home-layout,
    .match-layout {
      padding: 12px;
    }
    .panel {
      padding: 12px;
    }
    .home-tabs {
      justify-content: flex-start;
      padding: 12px 12px 0;
    }
  }
  .home-tabs button.active {
    background: var(--accent);
    border-color: var(--accent);
    font-weight: 600;
  }
  .home-layout {
    display: flex;
    flex-direction: column;
    align-items: center;
    gap: 20px;
    padding: 20px;
  }
  .mm-card {
    text-align: center;
    align-items: stretch;
  }
  .resume-banner {
    border-color: var(--accent);
    align-items: flex-start;
  }
  .big-play {
    font-size: 1.15rem;
    padding: 14px 20px;
  }
  .searching-row {
    display: flex;
    align-items: center;
    justify-content: center;
    gap: 12px;
    padding: 10px 0;
  }
  .spinner {
    width: 18px;
    height: 18px;
    border-radius: 50%;
    border: 3px solid var(--border);
    border-top-color: var(--accent);
    animation: mm-spin 0.8s linear infinite;
  }
  @keyframes mm-spin {
    to {
      transform: rotate(360deg);
    }
  }
  .panel.wide {
    width: 100%;
    max-width: 640px;
  }
  .match-layout {
    display: grid;
    grid-template-columns: minmax(300px, 520px) 320px;
    gap: 20px;
    justify-content: center;
    align-items: start;
    padding: 20px;
  }
  @media (max-width: 900px) {
    .match-layout {
      grid-template-columns: 1fr;
      max-width: 560px;
      margin: 0 auto;
    }
  }
  .panel {
    background: var(--panel);
    border: 1px solid var(--border);
    border-radius: 8px;
    padding: 16px;
    display: flex;
    flex-direction: column;
    gap: 10px;
    height: fit-content;
  }
  .match-panel {
    max-height: calc(100vh - 140px);
  }
  .row-between {
    display: flex;
    justify-content: space-between;
    align-items: center;
  }
  .row-actions {
    display: flex;
    align-items: center;
    gap: 8px;
    flex-wrap: wrap;
  }
  .info-row {
    display: flex;
    align-items: center;
    gap: 8px;
    font-size: 0.9rem;
  }
  .live-card {
    display: flex;
    flex-direction: column;
    align-items: flex-start;
    gap: 2px;
    text-align: left;
  }
  .bot-row {
    display: flex;
    justify-content: space-between;
    gap: 8px;
    padding: 6px 0;
    border-bottom: 1px solid var(--border);
  }
  .board-col {
    display: flex;
    flex-direction: column;
    gap: 10px;
    align-items: center;
  }
  .clock-bar {
    width: 100%;
    max-width: 520px;
    display: flex;
    justify-content: space-between;
    align-items: center;
    background: var(--panel);
    padding: 8px 14px;
    border-radius: 6px;
    border: 1px solid var(--border);
  }
  .clock {
    font-family: ui-monospace, monospace;
    font-size: 1.1rem;
    font-weight: 700;
  }
  /* Side-to-move clock digits only: green outline; red pulsing outline + digits when low (<10s) on their turn. */
  .clock,
  .clock-inline {
    border-radius: 6px;
    padding: 2px 8px;
  }
  .clock.active-turn,
  .clock-inline.active-turn {
    outline: 2px solid var(--accent);
    outline-offset: -1px;
  }
  .clock.low-time,
  .clock-inline.low-time {
    outline-color: #dc2626;
    color: #f87171;
    font-weight: 700;
    animation: clock-pulse 0.8s ease-in-out infinite;
  }
  .clock-inline {
    font-family: ui-monospace, monospace;
    font-weight: 700;
  }
  .material {
    color: var(--muted);
    font-size: 0.85rem;
    margin-left: 6px;
  }
  .elo {
    color: var(--muted);
    font-size: 0.82rem;
    margin-left: 6px;
  }
  .elo-delta {
    font-size: 0.82rem;
    font-weight: 700;
    margin-left: 4px;
  }
  .elo-delta.pos {
    color: #4ade80;
  }
  .elo-delta.neg {
    color: #f87171;
  }
  @keyframes clock-pulse {
    0%,
    100% {
      opacity: 1;
    }
    50% {
      opacity: 0.55;
    }
  }
  .pill {
    background: var(--panel-alt);
    padding: 4px 10px;
    border-radius: 6px;
    font-size: 0.85rem;
  }
  .check-badge {
    color: #fca5a5;
    font-weight: 700;
  }
  .invite-box {
    display: flex;
    flex-direction: column;
    gap: 8px;
    background: var(--panel-alt);
    border: 1px solid var(--border);
    border-radius: 6px;
    padding: 12px;
  }
  .moves-table-wrap {
    overflow-y: auto;
    min-height: 120px;
  }
  .moves-table td:nth-child(2),
  .moves-table td:nth-child(3) {
    font-family: ui-monospace, monospace;
    font-size: 0.88rem;
  }
  .moves-table tr.last td {
    background: var(--panel-alt);
    font-weight: 700;
  }
  .field, .stack {
    display: flex;
    flex-direction: column;
    gap: 6px;
  }
  .inline {
    display: flex;
    align-items: center;
    gap: 8px;
    font-size: 0.85rem;
    color: var(--muted);
  }
  input, select, button, textarea {
    background: var(--panel-alt);
    color: var(--text);
    border: 1px solid var(--border);
    border-radius: 6px;
    padding: 7px 10px;
    font-size: 0.88rem;
  }
  button {
    cursor: pointer;
  }
  button.primary {
    background: var(--accent);
    border-color: var(--accent);
    font-weight: 600;
  }
  button.danger {
    background: #b91c1c;
    border-color: #b91c1c;
    color: #fff;
    font-weight: 600;
  }
  button.danger:hover {
    background: #dc2626;
  }
  button:disabled {
    opacity: 0.45;
    cursor: not-allowed;
  }
  button.primary:hover {
    background: var(--accent-hover);
  }
  hr {
    border: none;
    border-top: 1px solid var(--border);
    margin: 6px 0;
  }
  .tabs {
    display: grid;
    grid-template-columns: repeat(4, 1fr);
    gap: 4px;
  }
  .tabs button {
    padding: 6px 4px;
    font-size: 0.78rem;
  }
  .tabs button.active {
    background: var(--accent);
    border-color: var(--accent);
  }
  table {
    width: 100%;
    border-collapse: collapse;
    font-size: 0.88rem;
  }
  th, td {
    text-align: left;
    padding: 6px 4px;
    border-bottom: 1px solid var(--border);
  }
  .muted {
    color: var(--muted);
    font-size: 0.85rem;
  }
  .modal-backdrop {
    position: fixed;
    inset: 0;
    background: rgba(0, 0, 0, 0.6);
    display: flex;
    align-items: center;
    justify-content: center;
    z-index: 50;
    padding: 16px;
  }
  .modal {
    width: 100%;
    max-width: 520px;
    max-height: 90vh;
    overflow-y: auto;
  }
  .code-input {
    font-family: ui-monospace, monospace;
    resize: vertical;
  }
  .board-stage {
    display: flex;
    align-items: stretch;
    gap: 10px;
    width: 100%;
  }
  .board-stage > :global(.board-wrap) {
    flex: 1 1 0%;
    min-width: 0;
  }
  .history-filters {
    display: flex;
    flex-direction: column;
    gap: 8px;
  }
  .history-filter-row {
    display: flex;
    gap: 8px;
    flex-wrap: wrap;
  }
  .history-filter-row input {
    flex: 1 1 180px;
  }
  .replay-controls {
    display: flex;
    align-items: center;
    gap: 4px;
  }
  .replay-controls button {
    padding: 3px 8px;
    font-size: 0.8rem;
  }
  .move-btn {
    background: none;
    border: 1px solid transparent;
    padding: 2px 6px;
    border-radius: 4px;
    font: inherit;
    color: inherit;
  }
  .move-btn:hover {
    background: rgba(255, 255, 255, 0.08);
  }
  .move-btn.active {
    background: var(--accent);
    color: #fff;
    font-weight: 600;
  }
</style>
