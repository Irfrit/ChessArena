namespace ChessArena.Domain;

public enum MoveFlags : byte
{
    Quiet = 0, // 0b0000
    DoublePawnPush = 1, // 0b0001
    KingCastle = 2, // 0b0010
    QueenCastle = 3, // 0b0011
    Capture = 4, // 0b0100
    EnPassant = 5, // 0b0101
    KnightPromo = 8, // 0b1000
    BishopPromo = 9, // 0b1001
    RookPromo = 10, // 0b1010
    QueenPromo = 11, // 0b1011
    KnightPromoCapture = 12, // 0b1100
    BishopPromoCapture = 13, // 0b1101
    RookPromoCapture = 14, // 0b1110
    QueenPromoCapture = 15, // 0b1111
}

public readonly record struct Move(ushort Raw)
{
    public Move(int from, int to, MoveFlags flags = MoveFlags.Quiet)
        : this((ushort)(((int)flags << 12) | (to << 6) | from)) { }

    public int From => Raw & 0b111111;
    public int To => (Raw >> 6) & 0b111111;
    public MoveFlags Flags => (MoveFlags)(Raw >> 12);

    public bool IsCapture => ((int)Flags & 0b0100) != 0;
    public bool IsPromotion => ((int)Flags & 0b1000) != 0;
}
