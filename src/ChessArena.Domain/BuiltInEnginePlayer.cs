using System.Diagnostics;

namespace ChessArena.Domain;

// Built-in C# chess engine: Iterative Deepening + Negamax + Alpha-Beta + MVV-LVA + Quiescence + Transposition Table.
public sealed class BuiltInEnginePlayer : IMoveProvider
{
    private const int Infinity = 100_000;
    private const int MateScore = 50_000;
    private const int MateThreshold = 49_000;
    private const int MaxPly = 128;

    private enum TtFlag : byte
    {
        None = 0,
        Exact = 1,
        LowerBound = 2, // beta cutoff (fail-high)
        UpperBound = 3, // failed to beat alpha (fail-low)
    }

    // Field order packs into exactly 16 bytes (8 + 4 + 2 + 1 + 1), so the default 2^18 table
    // is 4 MiB instead of 6 MiB and twice as many probes stay cache-resident.
    private struct TtEntry
    {
        public ulong Hash;
        public int Score;
        public Move BestMove;
        public byte Depth;
        public TtFlag Flag;
    }

    private readonly TtEntry[] _tt;
    private readonly ulong _ttMask;
    private readonly int _maxDepth;
    private readonly ulong[] _hashStack = new ulong[1024];

    private int _historyCount;
    private int _eval; // White-positive material+PST, updated incrementally along the search path
    private long _nodes;
    private long _deadlineTicks;
    private bool _aborted;
    private CancellationToken _ct;

    public BuiltInEnginePlayer(int maxDepth = 64, int ttSizePowerOfTwo = 18)
    {
        _maxDepth = maxDepth;
        int ttSize = 1 << ttSizePowerOfTwo; // default: 262,144 entries (4 MiB)
        _tt = new TtEntry[ttSize];
        _ttMask = (ulong)(ttSize - 1);
    }

    // Drops all cached positions, e.g. between games on a long-lived engine instance.
    public void ResetTranspositionTable() => Array.Clear(_tt);

    public Task<Move> GetBestMoveAsync(
        Board board,
        ReadOnlyMemory<ulong> positionHistory,
        TimeSpan remainingTime,
        TimeSpan increment,
        CancellationToken ct = default
    )
    {
        TimeSpan budget = ComputeTimeBudget(remainingTime, increment);
        Move best = SearchBestMove(board, positionHistory.Span, _maxDepth, budget, ct);
        return Task.FromResult(best);
    }

    public Move SearchBestMove(
        Board board,
        ReadOnlySpan<ulong> positionHistory = default,
        int maxDepth = 6,
        TimeSpan? timeLimit = null,
        CancellationToken ct = default
    )
    {
        _nodes = 0;
        _aborted = false;
        _ct = ct;
        _eval = Evaluator.WhiteScore(board);
        _deadlineTicks = timeLimit is TimeSpan limit
            ? Stopwatch.GetTimestamp() + (long)(limit.TotalSeconds * Stopwatch.Frequency)
            : long.MaxValue;

        // Copy game history into flat stack for O(HalfmoveClock) repetition checks
        _historyCount = Math.Min(positionHistory.Length, _hashStack.Length - MaxPly);
        for (int i = 0; i < _historyCount; i++)
            _hashStack[i] = positionHistory[i];
        if (_historyCount == 0 || _hashStack[_historyCount - 1] != board.Hash)
            _hashStack[_historyCount++] = board.Hash;

        Move bestMove = default;
        int depthLimit = Math.Min(maxDepth, _maxDepth);

        // Iterative deepening: search depth 1, 2, 3... reusing TT best move from depth d-1 first
        for (int depth = 1; depth <= depthLimit; depth++)
        {
            int score = Negamax(board, depth, -Infinity, Infinity, ply: 0, out Move iterationBest);
            if (_aborted)
                break;

            if (iterationBest.Raw != 0)
                bestMove = iterationBest;

            // Stop early if a forced checkmate was found
            if (Math.Abs(score) >= MateThreshold)
                break;
        }

        // Fallback if time expired before depth 1 completed: pick first legal move
        if (bestMove.Raw == 0)
        {
            Span<Move> legal = stackalloc Move[256];
            if (GameRules.GenerateLegalMoves(board, legal) > 0)
                bestMove = legal[0];
        }

        return bestMove;
    }

    private int Negamax(Board board, int depth, int alpha, int beta, int ply, out Move bestMove)
    {
        bestMove = default;

        if ((++_nodes & 2047) == 0 && CheckTimeUp())
            return 0;

        // Draw detection inside search (not at root ply 0, where we still need to return a move)
        if (ply > 0)
        {
            if (board.HalfmoveClock >= 100 || IsRepetition(board))
                return 0;
        }

        if (depth <= 0 || ply >= MaxPly - 1)
            return Quiesce(board, alpha, beta);

        int alphaOrig = alpha;
        Move ttMove = default;

        // Probe Transposition Table
        ref TtEntry entry = ref _tt[board.Hash & _ttMask];
        if (entry.Hash == board.Hash && entry.Flag != TtFlag.None)
        {
            ttMove = entry.BestMove;
            if (ply > 0 && entry.Depth >= depth)
            {
                int ttScore = FromTtScore(entry.Score, ply);
                if (entry.Flag == TtFlag.Exact)
                    return ttScore;
                if (entry.Flag == TtFlag.LowerBound && ttScore >= beta)
                    return ttScore;
                if (entry.Flag == TtFlag.UpperBound && ttScore <= alpha)
                    return ttScore;
            }
        }

        Span<Move> moves = stackalloc Move[256];
        int count = MoveGenerator.GeneratePseudoLegalMoves(board, moves);
        // Size the score buffer to the actual move count (~35 typical, 256 worst case)
        // instead of always reserving 1 KiB of stack per ply.
        Span<int> scores = stackalloc int[count];

        for (int i = 0; i < count; i++)
            scores[i] = ScoreMove(board, moves[i], ttMove);

        int bestScore = -Infinity;
        int legalMoves = 0;

        for (int i = 0; i < count; i++)
        {
            PickNextMove(moves, scores, i, count);
            Move move = moves[i];
            int evalBefore = _eval;
            int evalDelta = Evaluator.MoveDelta(board, move);

            if (!board.MakeMove(move, out UndoState undo))
                continue;

            _eval += evalDelta;
            legalMoves++;
            _hashStack[_historyCount++] = board.Hash;

            int score = -Negamax(board, depth - 1, -beta, -alpha, ply + 1, out _);

            _historyCount--;
            board.UnmakeMove(move, in undo);
            _eval = evalBefore;

            if (_aborted)
                return 0;

            if (score > bestScore)
            {
                bestScore = score;
                bestMove = move;
                if (score > alpha)
                {
                    alpha = score;
                    if (alpha >= beta)
                        break; // beta cutoff: opponent already had a better line earlier
                }
            }
        }

        if (legalMoves == 0)
            return GameRules.IsInCheck(board, board.SideToMove) ? -(MateScore - ply) : 0;

        // Store result in Transposition Table
        TtFlag flag =
            bestScore <= alphaOrig ? TtFlag.UpperBound
            : bestScore >= beta ? TtFlag.LowerBound
            : TtFlag.Exact;

        entry = new TtEntry
        {
            Hash = board.Hash,
            BestMove = bestMove,
            Score = ToTtScore(bestScore, ply),
            Depth = (byte)depth,
            Flag = flag,
        };

        return bestScore;
    }

    // Capture-only Alpha-Beta at depth 0 to eliminate the horizon effect.
    private int Quiesce(Board board, int alpha, int beta)
    {
        if ((++_nodes & 2047) == 0 && CheckTimeUp())
            return 0;

        int standPat = board.SideToMove == Color.White ? _eval : -_eval;
        if (standPat >= beta)
            return beta;
        if (standPat > alpha)
            alpha = standPat;

        Span<Move> moves = stackalloc Move[128];
        int captureCount = MoveGenerator.GeneratePseudoLegalCaptures(board, moves);
        if (captureCount == 0)
            return alpha;

        Span<int> scores = stackalloc int[128];
        for (int i = 0; i < captureCount; i++)
            scores[i] = ScoreMove(board, moves[i], default);

        for (int i = 0; i < captureCount; i++)
        {
            PickNextMove(moves, scores, i, captureCount);
            Move move = moves[i];
            int evalBefore = _eval;
            int evalDelta = Evaluator.MoveDelta(board, move);

            if (!board.MakeMove(move, out UndoState undo))
                continue;

            _eval += evalDelta;

            int score = -Quiesce(board, -beta, -alpha);
            board.UnmakeMove(move, in undo);
            _eval = evalBefore;

            if (_aborted)
                return 0;

            if (score >= beta)
                return beta;
            if (score > alpha)
                alpha = score;
        }

        return alpha;
    }

    // MVV-LVA move ordering: TT move first, then high-value victims captured by low-value attackers.
    private static int ScoreMove(Board board, Move move, Move ttMove)
    {
        if (move.Raw == ttMove.Raw && ttMove.Raw != 0)
            return 1_000_000;

        if (move.IsCapture)
        {
            byte[] mailbox = board.Mailbox;
            int[] values = Evaluator.PieceValues;

            // Piece indices are 0..11; subtract 6 for Black instead of a modulo per move.
            byte victimPiece =
                move.Flags == MoveFlags.EnPassant ? (byte)PieceType.Pawn : mailbox[move.To];
            byte attackerPiece = mailbox[move.From];
            int victim = victimPiece >= 6 ? victimPiece - 6 : victimPiece;
            int attacker = attackerPiece >= 6 ? attackerPiece - 6 : attackerPiece;

            return 100_000 + values[victim] * 10 - values[attacker];
        }

        if (move.IsPromotion)
            return 90_000;

        return 0;
    }

    // Incremental selection sort: only finds the best move for the current slot (skips sorting pruned moves).
    private static void PickNextMove(Span<Move> moves, Span<int> scores, int start, int count)
    {
        int bestIdx = start;
        int bestScore = scores[start];
        for (int i = start + 1; i < count; i++)
        {
            if (scores[i] > bestScore)
            {
                bestScore = scores[i];
                bestIdx = i;
            }
        }

        if (bestIdx != start)
        {
            (moves[start], moves[bestIdx]) = (moves[bestIdx], moves[start]);
            (scores[start], scores[bestIdx]) = (scores[bestIdx], scores[start]);
        }
    }

    // Scans backwards at most HalfmoveClock plies in steps of -2 (same side to move).
    private bool IsRepetition(Board board)
    {
        int minIdx = Math.Max(0, _historyCount - 1 - board.HalfmoveClock);
        for (int i = _historyCount - 3; i >= minIdx; i -= 2)
        {
            if (_hashStack[i] == board.Hash)
                return true;
        }
        return false;
    }

    private bool CheckTimeUp()
    {
        if (_ct.IsCancellationRequested || Stopwatch.GetTimestamp() >= _deadlineTicks)
        {
            _aborted = true;
            return true;
        }
        return false;
    }

    // Adjust mate scores to be distance-from-node rather than distance-from-root when stored in TT.
    private static int ToTtScore(int score, int ply)
    {
        if (score >= MateThreshold)
            return score + ply;
        if (score <= -MateThreshold)
            return score - ply;
        return score;
    }

    private static int FromTtScore(int score, int ply)
    {
        if (score >= MateThreshold)
            return score - ply;
        if (score <= -MateThreshold)
            return score + ply;
        return score;
    }

    private static TimeSpan ComputeTimeBudget(TimeSpan remaining, TimeSpan increment)
    {
        if (remaining <= TimeSpan.Zero)
            return TimeSpan.FromMilliseconds(100);

        double ms = remaining.TotalMilliseconds / 25.0 + increment.TotalMilliseconds * 0.5;
        ms = Math.Clamp(ms, 50.0, remaining.TotalMilliseconds / 3.0);
        return TimeSpan.FromMilliseconds(ms);
    }
}
