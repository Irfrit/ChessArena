namespace ChessArena.Domain;

public static class Zobrist
{
    public static readonly ulong[] PieceKeys = new ulong[12 * 64];
    public static readonly ulong[] CastlingKeys = new ulong[16];
    public static readonly ulong[] EnPassantFileKeys = new ulong[8];
    public static readonly ulong SideKey;

    private static ulong NextU64(Random rng)
    {
        Span<byte> buf = stackalloc byte[8];
        rng.NextBytes(buf);
        return BitConverter.ToUInt64(buf);
    }

    static Zobrist()
    {
        var rng = new Random(123456);
        for (int i = 0; i < PieceKeys.Length; i++)
            PieceKeys[i] = NextU64(rng);
        for (int i = 0; i < CastlingKeys.Length; i++)
            CastlingKeys[i] = NextU64(rng);
        for (int i = 0; i < EnPassantFileKeys.Length; i++)
            EnPassantFileKeys[i] = NextU64(rng);
        SideKey = NextU64(rng);
    }

    public static ulong ComputeHash(Board board)
    {
        ulong hash = 0;
        for (int sq = 0; sq < 64; sq++)
        {
            byte piece = board.Mailbox[sq];
            if (piece != Board.Empty)
            {
                hash ^= PieceKeys[piece * 64 + sq];
            }
        }

        hash ^= CastlingKeys[(int)board.Castling];
        if (board.EnPassantSquare != -1)
            hash ^= EnPassantFileKeys[board.EnPassantSquare % 8];

        if (board.SideToMove == Color.Black)
            hash ^= SideKey;

        return hash;
    }
}
