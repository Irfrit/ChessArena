namespace ChessArena.Infrastructure;

using ChessArena.Domain;

// Converts between our 2-byte Move and UCI strings ("e2e4", "e7e8q").
// ParseUci matches against legal moves so castling/EP/capture MoveFlags come back for free.
public static class UciProtocol
{
    // Square names are fixed for the life of the process: share them instead of allocating
    // a fresh "e4" for every move in every snapshot sent to every spectator.
    private static readonly string[] SquareNames = CreateSquareNames();

    private static string[] CreateSquareNames()
    {
        var names = new string[64];
        for (int sq = 0; sq < 64; sq++)
        {
            names[sq] = string.Create(
                2,
                sq,
                static (span, value) =>
                {
                    span[0] = (char)('a' + (value & 7));
                    span[1] = (char)('1' + (value >> 3));
                }
            );
        }
        return names;
    }

    public static string SquareToAlgebraic(int sq) => SquareNames[sq];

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
        int from = move.From;
        int to = move.To;
        bool promotion = move.IsPromotion;
        Span<char> chars = stackalloc char[promotion ? 5 : 4];
        chars[0] = (char)('a' + (from & 7));
        chars[1] = (char)('1' + (from >> 3));
        chars[2] = (char)('a' + (to & 7));
        chars[3] = (char)('1' + (to >> 3));
        if (promotion)
            chars[4] = "nbrq"[(int)move.Flags & 3];
        return new string(chars);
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
