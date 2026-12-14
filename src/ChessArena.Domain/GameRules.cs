using System.Numerics;

namespace ChessArena.Domain;

public enum GameStatus : byte
{
    InProgress,
    WhiteWinsByCheckmate,
    BlackWinsByCheckmate,
    Draw,
    DrawByStalemate,
    DrawByFiftyMoveRule,
    DrawByThreefoldRepetition,
    DrawByInsufficientMaterial,
    DrawByAgreement,
    WhiteWinsByTimeout,
    BlackWinsByTimeout,
    WhiteWinsByResignation,
    BlackWinsByResignation,
    WhiteWinsByIllegalMove,
    BlackWinsByIllegalMove,
}

public static class GameRules
{
    // Generates pseudo-legal moves directly into legalMoves and compacts legal ones in place
    // (avoiding a second 512-byte zero-initialized stackalloc buffer per call).
    public static int GenerateLegalMoves(Board board, Span<Move> legalMoves)
    {
        int pseudoCount = MoveGenerator.GeneratePseudoLegalMoves(board, legalMoves);
        int legalCount = 0;

        for (int i = 0; i < pseudoCount; i++)
        {
            Move move = legalMoves[i];
            if (board.MakeMove(move, out UndoState undo))
            {
                board.UnmakeMove(move, in undo);
                legalMoves[legalCount++] = move;
            }
        }

        return legalCount;
    }

    public static bool IsInCheck(Board board, Color side)
    {
        int kingSq = BitOperations.TrailingZeroCount(
            board.Bitboards[(int)side * 6 + (int)PieceType.King]
        );

        Color opp = side == Color.White ? Color.Black : Color.White;

        return MoveGenerator.IsSquareAttacked(board, kingSq, opp);
    }

    public static bool IsInsufficientMaterial(Board board)
    {
        ulong heavyOrPawns =
            board.Bitboards[(int)PieceType.Pawn]
            | board.Bitboards[(int)PieceType.Rook]
            | board.Bitboards[(int)PieceType.Queen]
            | board.Bitboards[6 + (int)PieceType.Pawn]
            | board.Bitboards[6 + (int)PieceType.Rook]
            | board.Bitboards[6 + (int)PieceType.Queen];

        if (heavyOrPawns != 0)
            return false;

        ulong minors =
            board.Bitboards[(int)PieceType.Knight]
            | board.Bitboards[(int)PieceType.Bishop]
            | board.Bitboards[6 + (int)PieceType.Knight]
            | board.Bitboards[6 + (int)PieceType.Bishop];

        return BitOperations.PopCount(minors) <= 1;
    }

    public static GameStatus GetStatus(Board board, ReadOnlySpan<ulong> positionHistory = default)
    {
        Span<Move> legal = stackalloc Move[256];
        int count = GenerateLegalMoves(board, legal);
        return GetStatus(board, positionHistory, legal[..count]);
    }

    // Overload for callers that already generated the legal moves (e.g. a game loop that
    // needs the same list for SAN disambiguation and checkmate detection).
    public static GameStatus GetStatus(
        Board board,
        ReadOnlySpan<ulong> positionHistory,
        ReadOnlySpan<Move> legalMoves
    )
    {
        if (legalMoves.Length == 0)
        {
            if (IsInCheck(board, board.SideToMove))
            {
                return board.SideToMove == Color.White
                    ? GameStatus.BlackWinsByCheckmate
                    : GameStatus.WhiteWinsByCheckmate;
            }
            else
            {
                return GameStatus.DrawByStalemate;
            }
        }

        if (board.HalfmoveClock >= 100)
            return GameStatus.DrawByFiftyMoveRule;

        int repetitions = 0;
        foreach (ulong h in positionHistory)
        {
            if (h == board.Hash && ++repetitions >= 3)
                return GameStatus.DrawByThreefoldRepetition;
        }

        if (IsInsufficientMaterial(board))
            return GameStatus.DrawByInsufficientMaterial;

        return GameStatus.InProgress;
    }
}
