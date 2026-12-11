namespace ChessArena.Infrastructure;

using ChessArena.Domain;

// Converts between our 2-byte Move and UCI strings ("e2e4", "e7e8q").
// ParseUci matches against legal moves so castling/EP/capture MoveFlags come back for free.
public static class UciProtocol
{
    public static string SquareToAlgebraic(int sq)
    {
        char file = (char)('a' + (sq % 8));
        char rank = (char)('1' + (sq / 8));
        return $"{file}{rank}";
    }

    public static int ParseSquare(ReadOnlySpan<char> s)
    {
        if (s.Length != 2)
        {
            throw new ArgumentException("Invalid square format");
        }

        int file = s[0] - 'a';
        int rank = s[1] - '1';

        if (file < 0 || file > 7 || rank < 0 || rank > 7)
        {
            throw new ArgumentException("Invalid square format");
        }
        return rank * 8 + file;
    }

    public static string ToUci(Move move)
    {
        string coords = SquareToAlgebraic(move.From) + SquareToAlgebraic(move.To);
        if (!move.IsPromotion)
        {
            return coords;
        }
        return coords + "nbrq"[(int)move.Flags & 3];
    }

    public static Move? ParseUci(string uci, Board board)
    {
        if (uci.Length < 4 || uci.Length > 5)
        {
            return null;
        }

        int from = ParseSquare(uci.AsSpan(0, 2));
        int to = ParseSquare(uci.AsSpan(2, 2));

        if (to == -1 || from == -1)
        {
            return null;
        }

        char? promo = uci.Length == 5 ? char.ToLower(uci[4]) : null;

        Span<Move> legal = stackalloc Move[256];

        int count = GameRules.GenerateLegalMoves(board, legal);

        for (int i = 0; i < count; i++)
        {
            if (legal[i].From == from && legal[i].To == to)
            {
                if (promo.HasValue)
                {
                    if (!legal[i].IsPromotion)
                    {
                        continue;
                    }
                    char promoChar = "nbrq"[(int)legal[i].Flags & 3];
                    if (promoChar != promo.Value)
                    {
                        continue;
                    }
                }
                else if (legal[i].IsPromotion)
                {
                    continue;
                }
                return legal[i];
            }
        }
        return null;
    }

    public static string? ParseBestMoveLine(string Line)
    {
        {
            string line = Line.Trim();
            if (!line.StartsWith("bestmove "))
            {
                return null;
            }

            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || parts[1] == "(none)" || parts[1] == "0000")
            {
                return null;
            }
            return parts[1];
        }
    }
}
