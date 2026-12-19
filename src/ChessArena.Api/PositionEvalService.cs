using System.Collections.Concurrent;
using ChessArena.Domain;
using ChessArena.Infrastructure;

namespace ChessArena.Api;

public sealed record PositionEvalResponse(
    int ScoreCp,
    int? MateIn,
    string? BestMoveUci,
    string? BestMoveSan,
    int Depth
);

public sealed record MatchHistoryItem(
    Guid Id,
    Guid WhitePlayerId,
    Guid BlackPlayerId,
    string WhiteName,
    string BlackName,
    string Category,
    string Outcome,
    bool IsRanked,
    int InitialSecond,
    int IncrementSeconds,
    int MoveCount,
    DateTimeOffset? CompletedAt
);

// Runs bounded-depth engine evaluations off the request thread with a small concurrency cap
// and an in-memory FEN cache so live spectators and game replays stay fast without starving matches.
public sealed class PositionEvalService
{
    private const int MaxCacheEntries = 4096;
    private static readonly TimeSpan EvalBudget = TimeSpan.FromMilliseconds(150);

    private readonly ConcurrentDictionary<string, PositionEvalResponse> _cache = new(
        StringComparer.Ordinal
    );
    private readonly SemaphoreSlim _slots = new(2, 2);

    public async Task<PositionEvalResponse> EvaluateAsync(
        string fen,
        int depth = 5,
        CancellationToken ct = default
    )
    {
        if (string.IsNullOrWhiteSpace(fen))
            throw new ArgumentException("FEN is required.");

        int clampedDepth = Math.Clamp(depth, 1, 6);
        string trimmedFen = fen.Trim();
        string cacheKey = $"{clampedDepth}|{trimmedFen}";

        if (_cache.TryGetValue(cacheKey, out var cached))
            return cached;

        // Parse eagerly on the caller thread so invalid FENs fail fast with 400 before acquiring a slot.
        Board board;
        try
        {
            board = Board.FromFen(trimmedFen);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or IndexOutOfRangeException)
        {
            throw new ArgumentException($"Invalid FEN: {ex.Message}");
        }

        await _slots.WaitAsync(ct);
        try
        {
            if (_cache.TryGetValue(cacheKey, out cached))
                return cached;

            var result = await Task.Run(
                () =>
                {
                    var engine = new BuiltInEnginePlayer(maxDepth: clampedDepth, ttSizePowerOfTwo: 15);
                    EngineEval eval = engine.EvaluatePosition(
                        board,
                        maxDepth: clampedDepth,
                        timeLimit: EvalBudget,
                        ct: ct
                    );
                    string? uci = eval.BestMove.Raw != 0 ? UciProtocol.ToUci(eval.BestMove) : null;
                    string? san = eval.BestMove.Raw != 0 ? SanNotation.Format(board, eval.BestMove) : null;
                    return new PositionEvalResponse(eval.ScoreCp, eval.MateIn, uci, san, eval.Depth);
                },
                ct
            );

            if (_cache.Count >= MaxCacheEntries)
                _cache.Clear();
            _cache[cacheKey] = result;
            return result;
        }
        finally
        {
            _slots.Release();
        }
    }
}
