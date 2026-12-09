namespace ChessArena.Domain;

// 4-bit move flags (bits 12..15 of Move): bit 2 = capture, bit 3 = promotion.
// For promotions, low 2 bits (0..3) + 1 map directly to Knight..Queen in PieceType.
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

// 2-byte stack-allocated move: From (0..5), To (6..11), Flags (12..15).
// Fits 32 moves per 64-byte L1 cache line with zero heap allocations.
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
