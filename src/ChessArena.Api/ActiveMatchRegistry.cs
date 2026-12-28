using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.InteropServices;
using ChessArena.Application;
using ChessArena.Domain;
using ChessArena.Infrastructure;

namespace ChessArena.Api;

// In-memory state for a running match: enables live spectating and human move submission.
public sealed class ActiveMatch(
    Guid matchId,
    Guid whitePlayerId,
    Guid blackPlayerId,
    string whiteName,
    string blackName,
    GameSession session,
    HumanMoveProvider? whiteHuman,
    HumanMoveProvider? blackHuman
)
{
    public Guid MatchId { get; } = matchId;
    public Guid WhitePlayerId { get; } = whitePlayerId;
    public Guid BlackPlayerId { get; } = blackPlayerId;
    public string WhiteName { get; } = whiteName;
    public string BlackName { get; } = blackName;
    public GameSession Session { get; } = session;
    public HumanMoveProvider? WhiteHuman { get; } = whiteHuman;
    public HumanMoveProvider? BlackHuman { get; } = blackHuman;

    // Builds chessground-compatible legal destination map: { "e2": ["e3", "e4"], ... }
    public Dictionary<string, List<string>> GetLegalDests()
    {
        ReadOnlySpan<Move> legal = Session.CurrentLegalMoves;
        var dests = new Dictionary<string, List<string>>();

        for (int i = 0; i < legal.Length; i++)
        {
            string from = UciProtocol.SquareToAlgebraic(legal[i].From);
            string to = UciProtocol.SquareToAlgebraic(legal[i].To);
            ref List<string>? list = ref CollectionsMarshal.GetValueRefOrAddDefault(
                dests,
                from,
                out _
            );
            list ??= [];
            if (!list.Contains(to))
                list.Add(to);
        }

        return dests;
    }

    private volatile MatchSnapshot? _cachedSnapshot;
    private ImmutableList<string> _cachedMoves = ImmutableList<string>.Empty;
    private ImmutableList<string> _cachedMovesSan = ImmutableList<string>.Empty;
    private int _cachedMoveCount;

    public MatchSnapshot? GetCachedSnapshot() => _cachedSnapshot;

    // Projects the cached snapshot's remaining time to UtcNow without touching the live Board,
    // so late joiners and spectators receive accurate mid-turn clocks without wall-clock skew.
    public MatchSnapshot? GetLiveSnapshot()
    {
        MatchSnapshot? snap = _cachedSnapshot;
        if (snap is null)
            return null;

        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (snap.Status != nameof(GameStatus.InProgress) || !snap.ReadyWhite || !snap.ReadyBlack)
            return snap with { ServerNowMs = nowMs };

        long elapsedMs = Math.Max(0, nowMs - snap.ServerNowMs);
        TimeSpan elapsed = TimeSpan.FromMilliseconds(elapsedMs);
        TimeSpan white =
            snap.SideToMove == nameof(Color.White)
                ? (snap.WhiteRemaining > elapsed ? snap.WhiteRemaining - elapsed : TimeSpan.Zero)
                : snap.WhiteRemaining;
        TimeSpan black =
            snap.SideToMove == nameof(Color.Black)
                ? (snap.BlackRemaining > elapsed ? snap.BlackRemaining - elapsed : TimeSpan.Zero)
                : snap.BlackRemaining;

        return snap with
        {
            WhiteRemaining = white,
            BlackRemaining = black,
            ServerNowMs = nowMs,
        };
    }

    // Rebuilds the cached snapshot from the live board. Call only under GameSession.BoardLock;
    // hub threads read GetCachedSnapshot instead so they never race board make/unmake.
    public void RefreshSnapshot() => _cachedSnapshot = BuildSnapshot();

    // Appends only newly played moves and drops taken-back plies, so snapshots share an
    // immutable history instead of re-converting every prior move to UCI and SAN on each ply.
    private void SyncMoveHistory()
    {
        int count = Session.Moves.Count;
        if (count == _cachedMoveCount)
            return;

        if (count < _cachedMoveCount)
        {
            int removed = _cachedMoveCount - count;
            _cachedMoves = _cachedMoves.RemoveRange(count, removed);
            _cachedMovesSan = _cachedMovesSan.RemoveRange(count, removed);
        }
        else
        {
            for (int i = _cachedMoveCount; i < count; i++)
            {
                _cachedMoves = _cachedMoves.Add(UciProtocol.ToUci(Session.Moves[i]));
                _cachedMovesSan = _cachedMovesSan.Add(Session.MovesSan[i]);
            }
        }
        _cachedMoveCount = count;
    }

    public MatchSnapshot BuildSnapshot()
    {
        SyncMoveHistory();
        string? checkSquare = GetCheckSquare();
        return new MatchSnapshot(
            MatchId,
            WhitePlayerId,
            BlackPlayerId,
            WhiteName,
            BlackName,
            Session.Board.ToFen(),
            Session.Board.SideToMove.ToString(),
            Session.WhiteRemainingNow,
            Session.BlackRemainingNow,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Session.Status.ToString(),
            Session.TimeControl.Category.ToString(),
            _cachedMoves,
            _cachedMovesSan,
            GetLegalDests(),
            checkSquare is not null,
            checkSquare,
            Session.DrawOfferBy?.ToString(),
            Session.TakebackBy?.ToString(),
            WhiteHuman is null || WhiteHuman.IsReady,
            BlackHuman is null || BlackHuman.IsReady
        );
    }

    // Projects the per-move push from the snapshot just refreshed under the board lock, so
    // legal destinations, check state and FEN are computed once per move instead of twice.
    public MovePlayedPayload BuildMovePlayed(MovePlayedEvent e)
    {
        MatchSnapshot snapshot = _cachedSnapshot ?? BuildSnapshot();
        return new MovePlayedPayload(
            e.GameId,
            UciProtocol.ToUci(e.Move),
            e.San,
            e.Side.ToString(),
            snapshot.SideToMove,
            e.WhiteRemaining,
            e.BlackRemaining,
            e.Ply,
            snapshot.Fen,
            snapshot.LegalDests,
            snapshot.InCheck,
            snapshot.CheckSquare,
            snapshot.DrawOfferBy,
            snapshot.TakebackBy,
            snapshot.ServerNowMs
        );
    }

    // Algebraic square of the side-to-move king when in check, otherwise null.
    public string? GetCheckSquare()
    {
        Board board = Session.Board;
        if (!GameRules.IsInCheck(board, board.SideToMove))
            return null;

        int kingSq = BitOperations.TrailingZeroCount(
            board.Bitboards[(int)board.SideToMove * 6 + (int)PieceType.King]
        );
        return UciProtocol.SquareToAlgebraic(kingSq);
    }
}

// Wire shapes sent over HTTP and SignalR. Typed records keep camelCase JSON identical while
// letting System.Text.Json and SignalR use source-generated metadata instead of reflection.
public sealed record MatchSnapshot(
    Guid MatchId,
    Guid WhitePlayerId,
    Guid BlackPlayerId,
    string WhiteName,
    string BlackName,
    string Fen,
    string SideToMove,
    TimeSpan WhiteRemaining,
    TimeSpan BlackRemaining,
    long ServerNowMs,
    string Status,
    string Category,
    ImmutableList<string> Moves,
    ImmutableList<string> MovesSan,
    Dictionary<string, List<string>> LegalDests,
    bool InCheck,
    string? CheckSquare,
    string? DrawOfferBy,
    string? TakebackBy,
    bool ReadyWhite,
    bool ReadyBlack
);

public sealed record MovePlayedPayload(
    Guid GameId,
    string Uci,
    string San,
    string Side,
    string SideToMove,
    TimeSpan WhiteRemaining,
    TimeSpan BlackRemaining,
    int Ply,
    string Fen,
    Dictionary<string, List<string>> LegalDests,
    bool InCheck,
    string? CheckSquare,
    string? DrawOfferBy,
    string? TakebackBy,
    long ServerNowMs
);

public sealed class ActiveMatchRegistry
{
    private readonly ConcurrentDictionary<Guid, ActiveMatch> _matches = new();
    private readonly object _waitersGate = new();
    private readonly Dictionary<Guid, List<TaskCompletionSource<ActiveMatch>>> _waiters = new();

    public bool TryAdd(ActiveMatch match)
    {
        if (!_matches.TryAdd(match.MatchId, match))
            return false;

        List<TaskCompletionSource<ActiveMatch>>? waiters;
        lock (_waitersGate)
        {
            _waiters.Remove(match.MatchId, out waiters);
        }
        if (waiters is not null)
        {
            foreach (var waiter in waiters)
                waiter.TrySetResult(match);
        }
        return true;
    }

    public async Task<ActiveMatch> WaitForMatchAsync(Guid matchId, CancellationToken ct)
    {
        if (_matches.TryGetValue(matchId, out var existing))
            return existing;

        var waiter = new TaskCompletionSource<ActiveMatch>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        lock (_waitersGate)
        {
            if (_matches.TryGetValue(matchId, out existing))
                return existing;
            if (!_waiters.TryGetValue(matchId, out var list))
            {
                list = [];
                _waiters[matchId] = list;
            }
            list.Add(waiter);
        }

        try
        {
            return await waiter.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            lock (_waitersGate)
            {
                if (_waiters.TryGetValue(matchId, out var list))
                {
                    list.Remove(waiter);
                    if (list.Count == 0)
                        _waiters.Remove(matchId);
                }
            }
        }
    }

    public bool TryGet(Guid matchId, out ActiveMatch? match) =>
        _matches.TryGetValue(matchId, out match);

    public bool TryRemove(Guid matchId) => _matches.TryRemove(matchId, out _);

    public IReadOnlyList<ActiveMatch> ListAll() => [.. _matches.Values];
}
