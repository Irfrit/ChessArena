using System.Collections.Concurrent;
using System.Numerics;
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
        Span<Move> legal = stackalloc Move[256];
        int count = GameRules.GenerateLegalMoves(Session.Board, legal);
        var dests = new Dictionary<string, List<string>>();

        for (int i = 0; i < count; i++)
        {
            string from = UciProtocol.SquareToAlgebraic(legal[i].From);
            string to = UciProtocol.SquareToAlgebraic(legal[i].To);
            if (!dests.TryGetValue(from, out var list))
            {
                list = [];
                dests[from] = list;
            }
            if (!list.Contains(to))
                list.Add(to);
        }

        return dests;
    }

    private volatile object? _cachedSnapshot;

    public object? GetCachedSnapshot() => _cachedSnapshot;

    // Rebuilds the cached snapshot from the live board. Call only under GameSession.BoardLock;
    // hub threads read GetCachedSnapshot instead so they never race board make/unmake.
    public void RefreshSnapshot() => _cachedSnapshot = BuildSnapshot();

    public object BuildSnapshot()
    {
        string? checkSquare = GetCheckSquare();
        return new
        {
            MatchId,
            WhitePlayerId,
            BlackPlayerId,
            WhiteName,
            BlackName,
            Fen = Session.Board.ToFen(),
            SideToMove = Session.Board.SideToMove.ToString(),
            WhiteRemaining = Session.WhiteRemainingNow,
            BlackRemaining = Session.BlackRemainingNow,
            ServerNowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Status = Session.Status.ToString(),
            Category = Session.TimeControl.Category.ToString(),
            Moves = Session.Moves.Select(UciProtocol.ToUci).ToList(),
            MovesSan = Session.MovesSan.ToList(),
            LegalDests = GetLegalDests(),
            InCheck = checkSquare is not null,
            CheckSquare = checkSquare,
            DrawOfferBy = Session.DrawOfferBy?.ToString(),
            TakebackBy = Session.TakebackBy?.ToString(),
            ReadyWhite = WhiteHuman is null || WhiteHuman.IsReady,
            ReadyBlack = BlackHuman is null || BlackHuman.IsReady,
        };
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

public sealed class ActiveMatchRegistry
{
    private readonly ConcurrentDictionary<Guid, ActiveMatch> _matches = new();

    public bool TryAdd(ActiveMatch match) => _matches.TryAdd(match.MatchId, match);

    public bool TryGet(Guid matchId, out ActiveMatch? match) =>
        _matches.TryGetValue(matchId, out match);

    public bool TryRemove(Guid matchId) => _matches.TryRemove(matchId, out _);

    public IReadOnlyList<ActiveMatch> ListAll() => [.. _matches.Values];
}
