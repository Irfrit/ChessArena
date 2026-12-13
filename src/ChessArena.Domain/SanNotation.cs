namespace ChessArena.Domain;

public static class SanNotation
{
    // Formats a move in SAN before it is played on the board.
    public static string Format(Board board, Move move)
    {
        Span<Move> legal = stackalloc Move[256];
        int count = GameRules.GenerateLegalMoves(board, legal);
        return FormatWithoutSuffix(board, move, legal[..count]) + Suffix(board, move);
    }

    // Same format without the check/mate suffix. Callers that play the move immediately can
    // derive "+"/"#" from the resulting position and skip this method's extra make/unmake.
    public static string FormatWithoutSuffix(Board board, Move move, ReadOnlySpan<Move> legalMoves)
    {
        int from = move.From;
        int to = move.To;
        string san;

        if (move.Flags == MoveFlags.KingCastle)
            san = "O-O";
        else if (move.Flags == MoveFlags.QueenCastle)
            san = "O-O-O";
        else
        {
            var pieceType = (PieceType)(board.Mailbox[from] % 6);
            bool isCapture = move.IsCapture || board.Mailbox[to] != Board.Empty;

            if (pieceType == PieceType.Pawn)
            {
                san = isCapture ? $"{(char)('a' + from % 8)}x{Algebraic(to)}" : Algebraic(to);
                if (move.IsPromotion)
                    san += "=" + PieceLetter(PromotedType(move.Flags));
            }
            else
            {
                san =
                    PieceLetter(pieceType)
                    + Disambiguation(board, move, pieceType, legalMoves)
                    + (isCapture ? "x" : "")
                    + Algebraic(to);
            }
        }

        return san;
    }

    public static List<string> FormatGame(IReadOnlyList<Move> moves)
    {
        var board = Board.FromFen();
        var result = new List<string>(moves.Count);
        foreach (Move move in moves)
        {
            result.Add(Format(board, move));
            if (!board.MakeMove(move, out _))
                break;
        }
        return result;
    }

    // Temporarily plays the move to check whether the opponent ends up in check or checkmate.
    private static string Suffix(Board board, Move move)
    {
        if (!board.MakeMove(move, out UndoState undo))
            return "";

        string suffix = "";
        if (GameRules.IsInCheck(board, board.SideToMove))
        {
            Span<Move> legal = stackalloc Move[256];
            suffix = GameRules.GenerateLegalMoves(board, legal) == 0 ? "#" : "+";
        }

        board.UnmakeMove(move, in undo);
        return suffix;
    }

    private static PieceType PromotedType(MoveFlags flags) => (PieceType)(((int)flags & 3) + 1); // low 2 bits + 1 = Knight..Queen

    private static char PieceLetter(PieceType type) =>
        type switch
        {
            PieceType.Knight => 'N',
            PieceType.Bishop => 'B',
            PieceType.Rook => 'R',
            PieceType.Queen => 'Q',
            PieceType.King => 'K',
            _ => '?',
        };

    private static string Algebraic(int sq) => $"{(char)('a' + sq % 8)}{(char)('1' + sq / 8)}";

    private static string Disambiguation(
        Board board,
        Move move,
        PieceType pieceType,
        ReadOnlySpan<Move> legalMoves
    )
    {
        bool anyOther = false;
        bool othersShareFile = false;
        bool othersShareRank = false;

        for (int i = 0; i < legalMoves.Length; i++)
        {
            Move other = legalMoves[i];
            if (other.To != move.To || other.From == move.From)
                continue;
            if ((PieceType)(board.Mailbox[other.From] % 6) != pieceType)
                continue;

            anyOther = true;
            if (other.From % 8 == move.From % 8)
                othersShareFile = true;
            if (other.From / 8 == move.From / 8)
                othersShareRank = true;
        }

        if (!anyOther)
            return "";
        if (!othersShareFile)
            return ((char)('a' + move.From % 8)).ToString();
        if (!othersShareRank)
            return ((char)('1' + move.From / 8)).ToString();
        return Algebraic(move.From);
    }
}
