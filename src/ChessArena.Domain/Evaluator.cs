namespace ChessArena.Domain;

using System.Numerics;
using System.Runtime.CompilerServices;

public static class Evaluator
{
    public static readonly int[] PieceValues = [100, 320, 330, 500, 900, 20000]; // P, N, B, R, Q, K

    // Same values duplicated for raw mailbox indices 0..11 so ScoreMove avoids >= 6 branching.
    internal static readonly int[] PieceValuesByIndex =
    [
        100, 320, 330, 500, 900, 20000,
        100, 320, 330, 500, 900, 20000,
    ];

    // Visual orientation: row 0 = Rank 8 (White promo / Black home), row 7 = Rank 1 (White home / Black promo).
    // White indexes [sq ^ 56], Black indexes [sq].
    private static readonly int[][] Pst =
    [
        // Pawn
        [
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            50,
            50,
            50,
            50,
            50,
            50,
            50,
            50,
            10,
            10,
            20,
            30,
            30,
            20,
            10,
            10,
            5,
            5,
            10,
            25,
            25,
            10,
            5,
            5,
            0,
            0,
            0,
            20,
            20,
            0,
            0,
            0,
            5,
            -5,
            -10,
            0,
            0,
            -10,
            -5,
            5,
            5,
            10,
            10,
            -20,
            -20,
            10,
            10,
            5,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
        ],
        // Knight
        [
            -50,
            -40,
            -30,
            -30,
            -30,
            -30,
            -40,
            -50,
            -40,
            -20,
            0,
            0,
            0,
            0,
            -20,
            -40,
            -30,
            0,
            10,
            15,
            15,
            10,
            0,
            -30,
            -30,
            5,
            15,
            20,
            20,
            15,
            5,
            -30,
            -30,
            0,
            15,
            20,
            20,
            15,
            0,
            -30,
            -30,
            5,
            10,
            15,
            15,
            10,
            5,
            -30,
            -40,
            -20,
            0,
            5,
            5,
            0,
            -20,
            -40,
            -50,
            -40,
            -30,
            -30,
            -30,
            -30,
            -40,
            -50,
        ],
        // Bishop
        [
            -20,
            -10,
            -10,
            -10,
            -10,
            -10,
            -10,
            -20,
            -10,
            0,
            0,
            0,
            0,
            0,
            0,
            -10,
            -10,
            0,
            5,
            10,
            10,
            5,
            0,
            -10,
            -10,
            5,
            5,
            10,
            10,
            5,
            5,
            -10,
            -10,
            0,
            10,
            10,
            10,
            10,
            0,
            -10,
            -10,
            10,
            10,
            10,
            10,
            10,
            10,
            -10,
            -10,
            5,
            0,
            0,
            0,
            0,
            5,
            -10,
            -20,
            -10,
            -10,
            -10,
            -10,
            -10,
            -10,
            -20,
        ],
        // Rook
        [
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            5,
            10,
            10,
            10,
            10,
            10,
            10,
            5,
            -5,
            0,
            0,
            0,
            0,
            0,
            0,
            -5,
            -5,
            0,
            0,
            0,
            0,
            0,
            0,
            -5,
            -5,
            0,
            0,
            0,
            0,
            0,
            0,
            -5,
            -5,
            0,
            0,
            0,
            0,
            0,
            0,
            -5,
            -5,
            0,
            0,
            0,
            0,
            0,
            0,
            -5,
            0,
            0,
            0,
            5,
            5,
            0,
            0,
            0,
        ],
        // Queen
        [
            -20,
            -10,
            -10,
            -5,
            -5,
            -10,
            -10,
            -20,
            -10,
            0,
            0,
            0,
            0,
            0,
            0,
            -10,
            -10,
            0,
            5,
            5,
            5,
            5,
            0,
            -10,
            -5,
            0,
            5,
            5,
            5,
            5,
            0,
            -5,
            0,
            0,
            5,
            5,
            5,
            5,
            0,
            -5,
            -10,
            5,
            5,
            5,
            5,
            5,
            0,
            -10,
            -10,
            0,
            5,
            0,
            0,
            0,
            0,
            -10,
            -20,
            -10,
            -10,
            -5,
            -5,
            -10,
            -10,
            -20,
        ],
        // King (middlegame: prefer castled corners, stay off center)
        [
            -30,
            -40,
            -40,
            -50,
            -50,
            -40,
            -40,
            -30,
            -30,
            -40,
            -40,
            -50,
            -50,
            -40,
            -40,
            -30,
            -30,
            -40,
            -40,
            -50,
            -50,
            -40,
            -40,
            -30,
            -30,
            -40,
            -40,
            -50,
            -50,
            -40,
            -40,
            -30,
            -20,
            -30,
            -30,
            -40,
            -40,
            -30,
            -30,
            -20,
            -10,
            -20,
            -20,
            -20,
            -20,
            -20,
            -20,
            -10,
            20,
            20,
            0,
            0,
            0,
            0,
            20,
            20,
            20,
            30,
            10,
            0,
            0,
            10,
            30,
            20,
        ],
    ];

    // Material + piece-square value precombined per (pieceIndex 0..11, square), with White
    // positive (mirrored) and Black pre-negated. SignedValue is then one branchless load.
    private static readonly int[] SignedValues = new int[12 * 64];

    static Evaluator()
    {
        for (int type = 0; type < 6; type++)
        {
            int material = PieceValues[type];
            int[] squares = Pst[type];
            int whiteOffset = type * 64;
            int blackOffset = (type + 6) * 64;
            for (int sq = 0; sq < 64; sq++)
            {
                SignedValues[whiteOffset + sq] = material + squares[sq ^ 56];
                SignedValues[blackOffset + sq] = -(material + squares[sq]);
            }
        }
    }

    // White-positive material + PST value of a mailbox piece index (0..11) on a square.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int SignedValue(byte pieceIndex, int sq) =>
        SignedValues[pieceIndex * 64 + sq];

    // White-positive score of the whole board. The search seeds its running score with this
    // once and then applies MoveDelta per make, so leaves never pay for a full-board walk.
    internal static int WhiteScore(Board board)
    {
        ulong[] bitboards = board.Bitboards;
        int[] values = SignedValues;
        int score = 0;

        for (int piece = 0; piece < 12; piece++)
        {
            int offset = piece * 64;
            ulong bb = bitboards[piece];
            while (bb != 0)
            {
                int sq = BitOperations.TrailingZeroCount(bb);
                bb &= bb - 1;
                score += values[offset + sq];
            }
        }

        return score;
    }

    public static int Evaluate(Board board)
    {
        int score = WhiteScore(board);
        return board.SideToMove == Color.White ? score : -score;
    }

    // White-positive material+PST change of playing `move` on `board` (call before MakeMove).
    // Mirrors Board.MakeMove's piece changes without making move generation pay for evaluation.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int MoveDelta(Board board, Move move)
    {
        byte[] mailbox = board.Mailbox;
        int[] values = SignedValues;
        int from = move.From;
        int to = move.To;
        byte movingIdx = mailbox[from];
        int movingOffset = movingIdx * 64;
        MoveFlags flags = move.Flags;

        if (flags == MoveFlags.Quiet)
            return values[movingOffset + to] - values[movingOffset + from];

        if (flags == MoveFlags.Capture)
            return values[movingOffset + to]
                - values[movingOffset + from]
                - values[mailbox[to] * 64 + to];

        if (move.IsPromotion)
        {
            int placedIdx = (movingIdx >= 6 ? 6 : 0) + (((int)flags & 3) + 1);
            int delta = values[placedIdx * 64 + to] - values[movingOffset + from];
            if (move.IsCapture)
                delta -= values[mailbox[to] * 64 + to];
            return delta;
        }

        int eval = values[movingOffset + to] - values[movingOffset + from];

        if (flags == MoveFlags.EnPassant)
        {
            int capturedSq = movingIdx >= 6 ? to + 8 : to - 8;
            eval -= values[mailbox[capturedSq] * 64 + capturedSq];
        }
        else if (flags == MoveFlags.KingCastle || flags == MoveFlags.QueenCastle)
        {
            int white = movingIdx < 6 ? 0 : 1;
            int rookOffset = (white * 6 + (int)PieceType.Rook) * 64;
            int rookFrom =
                (flags == MoveFlags.KingCastle ? (int)Square.H1 : (int)Square.A1) + white * 56;
            int rookTo =
                (flags == MoveFlags.KingCastle ? (int)Square.F1 : (int)Square.D1) + white * 56;
            eval += values[rookOffset + rookTo] - values[rookOffset + rookFrom];
        }

        return eval;
    }
}
