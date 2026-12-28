using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace ChessArena.Domain;

public readonly record struct EngineEval(Move BestMove, int ScoreCp, int? MateIn, int Depth);

// Built-in C# chess engine: Iterative Deepening + Negamax + Alpha-Beta + MVV-LVA + Quiescence + Transposition Table.
public sealed class BuiltInEnginePlayer : IMoveProvider
{
    private const int Infinity = 100_000;
    private const int MateScore = 50_000;
    private const int MateThreshold = 49_000;
    private const int MaxPly = 128;
    private const int DeltaMargin = 200;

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
    private int _maxDepth;
    // Search mutates positions via MakeMove/UnmakeMove; keep those changes off the caller's live board.
    private readonly Board _searchBoard = new();
    private readonly ulong[] _hashStack = new ulong[1024];
    // Flat L1-resident move/score stacks indexed by moveStart across plies: avoids .NET's
    // per-call localsinit zero-filling of 768-1,024 B stackalloc buffers on every Negamax/Quiesce.
    private readonly Move[] _moveStack = new Move[8192];
    private readonly int[] _scoreStack = new int[8192];
    // Two killer slots per ply: quiet moves that last caused a beta cutoff at that depth.
    private readonly Move[] _killers = new Move[MaxPly * 2];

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

    public void Configure(int maxDepth) => _maxDepth = maxDepth;

    // Drops all cached positions and move-ordering hints, e.g. between games on a long-lived instance.
    public void ResetTranspositionTable()
    {
        Array.Clear(_tt);
        Array.Clear(_killers);
    }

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
    ) => EvaluatePosition(board, positionHistory, maxDepth, timeLimit, ct).BestMove;

    // Runs iterative deepening and returns a White-positive centipawn score (or forced mate-in-N).
    public EngineEval EvaluatePosition(
        Board board,
        ReadOnlySpan<ulong> positionHistory = default,
        int maxDepth = 6,
        TimeSpan? timeLimit = null,
        CancellationToken ct = default
    )
    {
        _searchBoard.CopyFrom(board);
        board = _searchBoard;

        Span<Move> rootLegal = stackalloc Move[256];
        int legalCount = GameRules.GenerateLegalMoves(board, rootLegal);
        if (legalCount == 0)
        {
            if (GameRules.IsInCheck(board, board.SideToMove))
            {
                int mateWhite = board.SideToMove == Color.White ? -MateScore : MateScore;
                return new EngineEval(default, mateWhite, MateIn: 0, Depth: 0);
            }
            return new EngineEval(default, ScoreCp: 0, MateIn: null, Depth: 0);
        }

        _nodes = 0;
        _aborted = false;
        _ct = ct;
        _eval = Evaluator.WhiteScore(board);
        Array.Clear(_killers); // ply-indexed hints are search-local; don't leak across game turns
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
        int lastScore = board.SideToMove == Color.White ? _eval : -_eval;
        int completedDepth = 0;
        int depthLimit = Math.Min(maxDepth, _maxDepth);

        // Iterative deepening: search depth 1, 2, 3... reusing TT best move from depth d-1 first
        for (int depth = 1; depth <= depthLimit; depth++)
        {
            int score = Negamax(
                board,
                depth,
                -Infinity,
                Infinity,
                ply: 0,
                moveStart: 0,
                out Move iterationBest
            );
            if (_aborted)
                break;

            if (iterationBest.Raw != 0)
                bestMove = iterationBest;
            lastScore = score;
            completedDepth = depth;

            // Stop early if a forced checkmate was found
            if (Math.Abs(score) >= MateThreshold)
                break;
        }

        // Fallback if time expired before depth 1 completed: pick first legal move
        if (bestMove.Raw == 0)
            bestMove = rootLegal[0];

        int whiteScore = board.SideToMove == Color.White ? lastScore : -lastScore;
        int? mateIn = null;
        if (Math.Abs(whiteScore) >= MateThreshold)
        {
            int plies = Math.Max(1, MateScore - Math.Abs(whiteScore));
            int movesToMate = (plies + 1) / 2;
            mateIn = whiteScore > 0 ? movesToMate : -movesToMate;
        }

        return new EngineEval(bestMove, whiteScore, mateIn, completedDepth);
    }

    private int Negamax(
        Board board,
        int depth,
        int alpha,
        int beta,
        int ply,
        int moveStart,
        out Move bestMove
    )
    {
        bestMove = default;

        if ((++_nodes & 2047) == 0 && CheckTimeUp())
            return 0;

        // Draw detection inside search (not at root ply 0, where we still need to return a move).
        // A position cannot repeat in fewer than 4 halfmoves.
        if (ply > 0 && board.HalfmoveClock >= 4)
        {
            if (board.HalfmoveClock >= 100 || IsRepetition(board))
                return 0;
        }

        if (depth <= 0 || ply >= MaxPly - 1 || moveStart + 256 > _moveStack.Length)
            return Quiesce(board, alpha, beta, moveStart);

        int alphaOrig = alpha;
        Move ttMove = default;

        // Probe Transposition Table using an integer index so no GC-tracked byref stays live
        // across the recursive Negamax calls.
        int ttIndex = (int)(board.Hash & _ttMask);
        TtEntry entry = _tt[ttIndex];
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

        int bestScore = -Infinity;
        int legalMoves = 0;
        bool ttTried = false;
        ushort ttRaw = ttMove.Raw;

        // Try the TT best move before generating all pseudo-legal moves: ~85% of cut-nodes
        // fail high immediately and skip move generation + scoring completely.
        if (ttRaw != 0 && MoveGenerator.IsPseudoLegal(board, ttMove))
        {
            ttTried = true;
            int evalBefore = _eval;
            int evalDelta = Evaluator.MoveDelta(board, ttMove);

            if (board.MakeMove(ttMove, out UndoState ttUndo))
            {
                _eval += evalDelta;
                legalMoves = 1;
                _hashStack[_historyCount++] = board.Hash;

                int score = -Negamax(board, depth - 1, -beta, -alpha, ply + 1, moveStart, out _);

                _historyCount--;
                board.UnmakeMove(ttMove, in ttUndo);
                _eval = evalBefore;

                if (_aborted)
                    return 0;

                bestScore = score;
                bestMove = ttMove;
                if (score > alpha)
                {
                    alpha = score;
                    if (alpha >= beta)
                    {
                        RecordKiller(ply, ttMove);
                        _tt[ttIndex] = new TtEntry
                        {
                            Hash = board.Hash,
                            BestMove = ttMove,
                            Score = ToTtScore(score, ply),
                            Depth = (byte)depth,
                            Flag = TtFlag.LowerBound,
                        };
                        return score;
                    }
                }
            }
        }

        Span<Move> moves = _moveStack.AsSpan(moveStart, 256);
        int count = MoveGenerator.GeneratePseudoLegalMoves(board, moves);
        bool inCheck = depth >= 3 && GameRules.IsInCheck(board, board.SideToMove);
        // Partition positive-scored moves (captures, promotions) into [0..scoredCount)
        // so PickNextMove only sorts those ~4-6 moves and skips O(n^2) scans over quiet moves.
        Span<int> scores = _scoreStack.AsSpan(moveStart, 256);
        int scoredCount = 0;
        byte[] mailbox = board.Mailbox;
        int[] values = Evaluator.PieceValuesByIndex;
        ushort killer1 = _killers[ply * 2].Raw;
        ushort killer2 = _killers[ply * 2 + 1].Raw;

        for (int i = 0; i < count; )
        {
            Move m = moves[i];
            if (ttTried && m.Raw == ttRaw)
            {
                moves[i] = moves[--count];
                continue;
            }

            // Bits 14 (capture) and 15 (promotion): single mask fast-rejects ~85% quiet moves.
            if ((m.Raw & 0xC000) != 0)
            {
                int s = ScoreCapture(mailbox, values, m);
                if (i != scoredCount)
                    (moves[scoredCount], moves[i]) = (moves[i], moves[scoredCount]);
                scores[scoredCount++] = s;
            }
            else if (m.Raw == killer1 || m.Raw == killer2)
            {
                // Slot killers right after captures (below capture/promo scores, above quiets).
                int s = m.Raw == killer1 ? 60_000 : 50_000;
                if (i != scoredCount)
                    (moves[scoredCount], moves[i]) = (moves[i], moves[scoredCount]);
                scores[scoredCount++] = s;
            }
            i++;
        }

        int childMoveStart = moveStart + count;
        for (int i = 0; i < count; i++)
        {
            if (i < scoredCount)
                PickNextMove(moves, scores, i, scoredCount);
            Move move = moves[i];
            int evalBefore = _eval;
            int evalDelta = Evaluator.MoveDelta(board, move);

            if (!board.MakeMove(move, out UndoState undo))
                continue;

            _eval += evalDelta;
            legalMoves++;
            _hashStack[_historyCount++] = board.Hash;

            bool isFirstLegal = legalMoves == 1;
            int score;
            if (isFirstLegal)
            {
                score = -Negamax(board, depth - 1, -beta, -alpha, ply + 1, childMoveStart, out _);
            }
            else
            {
                // Late move reduction: quiet moves after the first few rarely become the PV.
                int reduction =
                    depth >= 3 && legalMoves >= 4 && !inCheck && (move.Raw & 0xC000) == 0
                        ? 1
                        : 0;

                // Principal variation search: probe later moves with a null window first.
                score = -Negamax(
                    board,
                    depth - 1 - reduction,
                    -alpha - 1,
                    -alpha,
                    ply + 1,
                    childMoveStart,
                    out _
                );
                if (score > alpha && reduction > 0)
                {
                    score = -Negamax(
                        board,
                        depth - 1,
                        -alpha - 1,
                        -alpha,
                        ply + 1,
                        childMoveStart,
                        out _
                    );
                }
                if (score > alpha && score < beta)
                {
                    score = -Negamax(
                        board,
                        depth - 1,
                        -beta,
                        -alpha,
                        ply + 1,
                        childMoveStart,
                        out _
                    );
                }
            }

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
                    {
                        RecordKiller(ply, move);
                        break; // beta cutoff: opponent already had a better line earlier
                    }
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

        _tt[ttIndex] = new TtEntry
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
    private int Quiesce(Board board, int alpha, int beta, int moveStart)
    {
        if ((++_nodes & 2047) == 0 && CheckTimeUp())
            return 0;

        int standPat = board.SideToMove == Color.White ? _eval : -_eval;
        if (standPat >= beta)
            return beta;
        if (standPat > alpha)
            alpha = standPat;

        if (moveStart + 128 > _moveStack.Length)
            return alpha;

        Span<Move> moves = _moveStack.AsSpan(moveStart, 128);
        int captureCount = MoveGenerator.GeneratePseudoLegalCaptures(board, moves);
        if (captureCount == 0)
            return alpha;

        Span<int> scores = _scoreStack.AsSpan(moveStart, captureCount);
        if (captureCount > 1)
        {
            byte[] mailbox = board.Mailbox;
            int[] values = Evaluator.PieceValuesByIndex;
            for (int i = 0; i < captureCount; i++)
                scores[i] = ScoreCapture(mailbox, values, moves[i]);
        }

        int childMoveStart = moveStart + captureCount;
        for (int i = 0; i < captureCount; i++)
        {
            if (captureCount > 1)
                PickNextMove(moves, scores, i, captureCount);
            Move move = moves[i];
            // Even winning the captured piece cannot raise alpha: save the recursive search.
            // Promotions and mate searches are never pruned.
            if (!move.IsPromotion && alpha < MateThreshold)
            {
                int capturedValue = move.Flags == MoveFlags.EnPassant
                    ? Evaluator.PieceValues[(int)PieceType.Pawn]
                    : Evaluator.PieceValuesByIndex[board.Mailbox[move.To]];
                if (standPat + capturedValue + DeltaMargin <= alpha)
                    continue;
            }

            int evalBefore = _eval;
            int evalDelta = Evaluator.MoveDelta(board, move);

            if (!board.MakeMove(move, out UndoState undo))
                continue;

            _eval += evalDelta;

            int score = -Quiesce(board, -beta, -alpha, childMoveStart);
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void RecordKiller(int ply, Move move)
    {
        if ((move.Raw & 0xC000) != 0)
            return;

        int slot = ply * 2;
        if (_killers[slot].Raw != move.Raw)
        {
            _killers[slot + 1] = _killers[slot];
            _killers[slot] = move;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ScoreCapture(byte[] mailbox, int[] values, Move move)
    {
        if (move.IsCapture)
        {
            byte victimPiece =
                move.Flags == MoveFlags.EnPassant ? (byte)PieceType.Pawn : mailbox[move.To];
            return 100_000 + values[victimPiece] * 10 - values[mailbox[move.From]];
        }

        return 90_000;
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

    // Scans backwards at most HalfmoveClock plies in steps of -2 (same side to move),
    // starting 4 plies back (a 2-ply repetition is impossible).
    private bool IsRepetition(Board board)
    {
        ulong hash = board.Hash;
        ulong[] stack = _hashStack;
        int minIdx = Math.Max(0, _historyCount - 1 - board.HalfmoveClock);
        for (int i = _historyCount - 5; i >= minIdx; i -= 2)
        {
            if (stack[i] == hash)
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
