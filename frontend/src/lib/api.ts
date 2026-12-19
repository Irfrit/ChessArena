import * as signalR from '@microsoft/signalr';

export const API_BASE = import.meta.env.VITE_API_URL ?? 'http://localhost:5125';

export type TimeControlCategory = 'Bullet' | 'Blitz' | 'Rapid' | 'Classical';

export interface AuthSession {
  id: string;
  name: string;
  token: string;
}

export interface PlayerDto {
  id: string;
  name: string;
  isbot: boolean;
  dockerImageTag: string | null;
  description?: string | null;
  botLanguage?: string | null;
  hasSourceCode?: boolean;
}

export type BotLanguage = 'python' | 'cpp' | 'csharp' | 'javascript' | 'go';

export interface MatchSummaryDto {
  id: string;
  state: string;
  outcome: string;
  category: TimeControlCategory;
  isRanked: boolean;
  creatorPlayerId: string | null;
  whitePlayerId: string;
  blackPlayerId: string;
  whiteName: string;
  blackName: string;
  initialSecond: number;
  incrementSeconds: number;
  moves: string[];
  movesSan?: string[];
  fen?: string;
  fens?: string[];
}

export interface MatchHistoryItemDto {
  id: string;
  whitePlayerId: string;
  blackPlayerId: string;
  whiteName: string;
  blackName: string;
  category: TimeControlCategory;
  outcome: string;
  isRanked: boolean;
  initialSecond: number;
  incrementSeconds: number;
  moveCount: number;
  completedAt: string | null;
}

export interface PositionEvalDto {
  scoreCp: number;
  mateIn: number | null;
  bestMoveUci: string | null;
  bestMoveSan: string | null;
  depth: number;
}

export interface InviteCreatedDto {
  matchId: string;
  token: string;
  color: 'White' | 'Black';
  isRanked: boolean;
  state: string;
  category: TimeControlCategory;
}

export interface InviteJoinedDto {
  matchId: string;
  token: string;
  color: 'White' | 'Black';
  isRanked: boolean;
}

export interface MatchmakingResultDto {
  status: 'waiting' | 'matched' | 'unknown' | 'cancelled';
  matchId?: string;
  queueId?: string;
}

export interface LeaderboardEntryDto {
  rank: number;
  playerId: string;
  name: string;
  isBot: boolean;
  elo: number;
  gamesPlayed: number;
  winRate: number;
}

export interface LiveMatchSnapshot {
  matchId: string;
  whitePlayerId: string;
  blackPlayerId: string;
  whiteName: string;
  blackName: string;
  fen: string;
  sideToMove: 'White' | 'Black';
  whiteRemaining: string;
  blackRemaining: string;
  status: string;
  category: TimeControlCategory;
  moves: string[];
  movesSan: string[];
  legalDests: Record<string, string[]>;
  inCheck: boolean;
  checkSquare: string | null;
  serverNowMs: number;
  readyWhite?: boolean;
  readyBlack?: boolean;
  drawOfferBy?: string | null;
  takebackBy?: string | null;
}

export interface MovePlayedPayload {
  gameId: string;
  uci: string;
  san: string;
  side: 'White' | 'Black';
  sideToMove: 'White' | 'Black';
  whiteRemaining: string;
  blackRemaining: string;
  ply: number;
  fen: string;
  legalDests: Record<string, string[]>;
  inCheck: boolean;
  checkSquare: string | null;
  serverNowMs: number;
  drawOfferBy?: string | null;
  takebackBy?: string | null;
}

async function readError(res: Response, fallback: string): Promise<string> {
  try {
    const body = await res.json();
    return body.detail || body.title || fallback;
  } catch {
    return `${fallback} (${res.status})`;
  }
}

export async function register(name: string, password: string): Promise<AuthSession> {
  const res = await fetch(`${API_BASE}/api/auth/register`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ name, password }),
  });
  if (!res.ok) throw new Error(await readError(res, 'Registration failed'));
  return res.json();
}

export async function createGuest(): Promise<AuthSession> {
  const res = await fetch(`${API_BASE}/api/auth/guest`, { method: 'POST' });
  if (!res.ok) throw new Error(await readError(res, 'Failed to create guest session'));
  return res.json();
}

export async function login(name: string, password: string): Promise<AuthSession> {
  const res = await fetch(`${API_BASE}/api/auth/login`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ name, password }),
  });
  if (!res.ok) throw new Error(await readError(res, 'Login failed'));
  return res.json();
}

export async function createBot(params: {
  name: string;
  dockerImageTag?: string;
  sourceCode?: string;
  language?: BotLanguage;
  description?: string;
  token: string;
}): Promise<PlayerDto> {
  const res = await fetch(`${API_BASE}/api/bots`, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${params.token}`,
    },
    body: JSON.stringify({
      name: params.name,
      dockerImageTag: params.dockerImageTag?.trim() || null,
      sourceCode: params.sourceCode?.trim() || null,
      language: params.language ?? null,
      description: params.description?.trim() || null,
    }),
  });
  if (!res.ok) throw new Error(await readError(res, 'Failed to register bot'));
  return res.json();
}

export async function getPlayers(): Promise<PlayerDto[]> {
  const res = await fetch(`${API_BASE}/api/players`);
  if (!res.ok) throw new Error(await readError(res, 'Failed to load players'));
  return res.json();
}

export async function createInvite(params: {
  colorChoice: 'white' | 'black' | 'random';
  initialSeconds: number;
  incrementSeconds: number;
  token?: string;
}): Promise<InviteCreatedDto> {
  const res = await fetch(`${API_BASE}/api/matches/invite`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(params),
  });
  if (!res.ok) throw new Error(await readError(res, 'Failed to create invite'));
  return res.json();
}

export async function joinInvite(
  matchId: string,
  token?: string
): Promise<InviteJoinedDto> {
  const res = await fetch(`${API_BASE}/api/matches/${matchId}/join`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ token: token ?? null }),
  });
  if (!res.ok) throw new Error(await readError(res, 'Failed to join match'));
  return res.json();
}

export async function getMatchSummary(matchId: string): Promise<MatchSummaryDto> {
  const res = await fetch(`${API_BASE}/api/matches/${matchId}`);
  if (!res.ok) throw new Error(await readError(res, 'Failed to load match'));
  return res.json();
}

export async function getLiveMatches(): Promise<LiveMatchSnapshot[]> {
  const res = await fetch(`${API_BASE}/api/matches/live`);
  if (!res.ok) throw new Error(await readError(res, 'Failed to load live matches'));
  return res.json();
}

export async function getMatchHistory(params?: {
  category?: TimeControlCategory | '';
  playerId?: string;
  search?: string;
  limit?: number;
}): Promise<MatchHistoryItemDto[]> {
  const qs = new URLSearchParams();
  if (params?.category) qs.set('category', params.category);
  if (params?.playerId) qs.set('playerId', params.playerId);
  if (params?.search?.trim()) qs.set('search', params.search.trim());
  if (params?.limit) qs.set('limit', String(params.limit));
  const query = qs.toString();
  const res = await fetch(`${API_BASE}/api/matches${query ? `?${query}` : ''}`);
  if (!res.ok) throw new Error(await readError(res, 'Failed to load match history'));
  return res.json();
}

export async function evaluatePosition(
  fen: string,
  depth = 5,
  signal?: AbortSignal
): Promise<PositionEvalDto> {
  const qs = new URLSearchParams({ fen, depth: String(depth) });
  const res = await fetch(`${API_BASE}/api/eval?${qs}`, { signal });
  if (!res.ok) throw new Error(await readError(res, 'Failed to evaluate position'));
  return res.json();
}

export async function startMatch(params: {
  whitePlayer: PlayerDto;
  blackPlayer: PlayerDto;
  initialSeconds: number;
  incrementSeconds: number;
  whiteDepth: number;
  blackDepth: number;
  token: string;
}): Promise<{ id: string; category: TimeControlCategory }> {
  const makeSpec = (p: PlayerDto, depth: number) => {
    if (!p.isbot) return { kind: 2, dockerImageTag: null, maxDepth: depth }; // PlayerKind.Human = 2
    if (p.dockerImageTag) return { kind: 1, dockerImageTag: p.dockerImageTag, maxDepth: depth }; // DockerBot = 1
    return { kind: 0, dockerImageTag: null, maxDepth: depth }; // BuiltInEngine = 0
  };

  const res = await fetch(`${API_BASE}/api/matches`, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${params.token}`,
    },
    body: JSON.stringify({
      whitePlayerId: params.whitePlayer.id,
      blackPlayerId: params.blackPlayer.id,
      initialSeconds: params.initialSeconds,
      incrementSeconds: params.incrementSeconds,
      white: makeSpec(params.whitePlayer, params.whiteDepth),
      black: makeSpec(params.blackPlayer, params.blackDepth),
    }),
  });
  if (!res.ok) throw new Error(await readError(res, 'Failed to start match'));
  return res.json();
}

export async function enqueueMatchmaking(params: {
  initialSeconds: number;
  incrementSeconds: number;
  token: string;
}): Promise<MatchmakingResultDto> {
  const res = await fetch(`${API_BASE}/api/matchmaking`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(params),
  });
  if (!res.ok) throw new Error(await readError(res, 'Failed to join matchmaking queue'));
  return res.json();
}

export async function pollMatchmaking(queueId: string, token: string): Promise<MatchmakingResultDto> {
  const res = await fetch(`${API_BASE}/api/matchmaking/${queueId}`, {
    headers: { Authorization: `Bearer ${token}` },
  });
  if (!res.ok) throw new Error(await readError(res, 'Failed to poll matchmaking'));
  return res.json();
}

export async function cancelMatchmaking(queueId: string, token: string): Promise<void> {
  const res = await fetch(`${API_BASE}/api/matchmaking/${queueId}/cancel`, {
    method: 'POST',
    headers: { Authorization: `Bearer ${token}` },
  });
  if (!res.ok) throw new Error(await readError(res, 'Failed to cancel matchmaking'));
}

export async function getLeaderboard(
  category: TimeControlCategory,
  botsOnly: boolean
): Promise<LeaderboardEntryDto[]> {
  const qs = botsOnly ? '?top=15&botsOnly=true' : '?top=15';
  const res = await fetch(`${API_BASE}/api/leaderboard/${category}${qs}`);
  if (!res.ok) throw new Error(await readError(res, 'Failed to load leaderboard'));
  return res.json();
}

export function createGameHub(): signalR.HubConnection {
  return new signalR.HubConnectionBuilder()
    .withUrl(`${API_BASE}/hubs/game`)
    .withAutomaticReconnect()
    .build();
}
