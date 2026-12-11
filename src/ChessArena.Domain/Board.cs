using System.Numerics;
using System.Text;

namespace ChessArena.Domain;

// Stack-only snapshot of the 4 fields irreversibly overwritten by MakeMove.
public readonly record struct UndoState(
    byte CapturedPieces,
    CastlingRights Castling,
    int EnPassantSquare,
    int HalfmoveClock,
    ulong Hash
);

public sealed class Board
{
    public const byte Empty = 255;
    public const string StartFen = "rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1";

    // Flat 12-entry piece bitboards (2 L1 cache lines, no jagged-array pointer chasing).
    public readonly ulong[] Bitboards = new ulong[12]; // index = (int)color * 6 + (int)type
    public readonly ulong[] Occupancies = new ulong[3]; // 0 = White, 1 = Black, 2 = All
    public readonly byte[] Mailbox = new byte[64]; // O(1) square -> piece index (or Empty)

    public Color SideToMove { get; set; }
    public CastlingRights Castling { get; set; }
    public int EnPassantSquare { get; set; } = -1; // -1 if none
    public int HalfmoveClock { get; set; }
    public int FullmoveNumber { get; set; }

    public ulong Hash { get; set; }

    private static readonly CastlingRights[] CastlingMask = new CastlingRights[64];

    public Board()
    {
        Array.Fill(Mailbox, Empty);
        Hash = Zobrist.CastlingKeys[0];
    }

    public void PutPiece(Color color, PieceType type, int sq)
    {
        ulong bit = 1UL << sq;
        int idx = (int)color * 6 + (int)type;
        Bitboards[idx] |= bit;
        Occupancies[(int)color] |= bit;
        Occupancies[2] |= bit;
        Mailbox[sq] = (byte)idx;

        Hash ^= Zobrist.PieceKeys[idx * 64 + sq];
    }

    public void RemovePiece(int sq)
    {
        byte idx = Mailbox[sq];

        if (idx == Empty)
            return;

        int color = idx / 6;
        ulong mask = ~(1UL << sq);
        Bitboards[idx] &= mask;
        Occupancies[color] &= mask;
        Occupancies[2] &= mask;
        Mailbox[sq] = Empty;

        Hash ^= Zobrist.PieceKeys[idx * 64 + sq];
    }

    public static Board FromFen(string fen = StartFen)
    {
        var board = new Board();
        var parts = fen.Split(' ');

        int rank = 7;
        int file = 0;
        foreach (char c in parts[0])
        {
            if (c == '/')
            {
                rank--;
                file = 0;
            }
            else if (char.IsDigit(c))
            {
                file += c - '0';
            }
            else
            {
                Color color = char.IsUpper(c) ? Color.White : Color.Black;
                PieceType type = char.ToLower(c) switch
                {
                    'p' => PieceType.Pawn,
                    'n' => PieceType.Knight,
                    'b' => PieceType.Bishop,
                    'r' => PieceType.Rook,
                    'q' => PieceType.Queen,
                    'k' => PieceType.King,
                    _ => throw new ArgumentException($"Invalid FEN piece: {c}"),
                };
                board.PutPiece(color, type, rank * 8 + file);
                file++;
            }
        }

        board.SideToMove = parts[1] == "w" ? Color.White : Color.Black;

        if (parts[2].Contains('K'))
            board.Castling |= CastlingRights.WhiteKing;
        if (parts[2].Contains('Q'))
            board.Castling |= CastlingRights.WhiteQueen;
        if (parts[2].Contains('k'))
            board.Castling |= CastlingRights.BlackKing;
        if (parts[2].Contains('q'))
            board.Castling |= CastlingRights.BlackQueen;

        if (parts[3] != "-")
            board.EnPassantSquare = (parts[3][1] - '1') * 8 + (parts[3][0] - 'a');

        if (parts.Length > 4)
            board.HalfmoveClock = int.Parse(parts[4]);

        if (parts.Length > 5)
            board.FullmoveNumber = int.Parse(parts[5]);

        board.Hash = Zobrist.ComputeHash(board);

        return board;
    }

    static Board()
    {
        // Branchless castling-rights mask (64 B = 1 L1 cache line): AND with [from] & [to] to strip rights on king/rook moves or corner captures.
        Array.Fill(CastlingMask, CastlingRights.All);

        CastlingMask[(int)Square.A1] &= ~CastlingRights.WhiteQueen;
        CastlingMask[(int)Square.E1] &= ~(CastlingRights.WhiteKing | CastlingRights.WhiteQueen);
        CastlingMask[(int)Square.H1] &= ~CastlingRights.WhiteKing;

        CastlingMask[(int)Square.A8] &= ~CastlingRights.BlackQueen;
        CastlingMask[(int)Square.E8] &= ~(CastlingRights.BlackKing | CastlingRights.BlackQueen);
        CastlingMask[(int)Square.H8] &= ~CastlingRights.BlackKing;
    }

    // Mutates board in place; returns false (and auto-unmakes) if the move leaves our own king in check.
    public bool MakeMove(Move move, out UndoState undo)
    {
        int from = move.From;
        int to = move.To;
        MoveFlags flags = move.Flags;
        Color us = SideToMove;
        Color them = us == Color.White ? Color.Black : Color.White;
        PieceType movingType = (PieceType)(Mailbox[from] % 6);
        byte capturedIdx = Mailbox[to];

        undo = new UndoState(capturedIdx, Castling, EnPassantSquare, HalfmoveClock, Hash);

        RemovePiece(from);

        if (flags == MoveFlags.EnPassant)
        {
            RemovePiece(us == Color.White ? to - 8 : to + 8);
        }
        else if (capturedIdx != Empty)
        {
            RemovePiece(to);
        }

        PieceType placedType = move.IsPromotion ? (PieceType)(((int)flags & 3) + 1) : movingType;
        PutPiece(us, placedType, to);

        if (flags == MoveFlags.KingCastle)
        {
            if (us == Color.White)
            {
                RemovePiece((int)Square.H1);
                PutPiece(us, PieceType.Rook, (int)Square.F1);
            }
            else
            {
                RemovePiece((int)Square.H8);
                PutPiece(us, PieceType.Rook, (int)Square.F8);
            }
        }
        if (flags == MoveFlags.QueenCastle)
        {
            if (us == Color.White)
            {
                RemovePiece((int)Square.A1);
                PutPiece(us, PieceType.Rook, (int)Square.D1);
            }
            else
            {
                RemovePiece((int)Square.A8);
                PutPiece(us, PieceType.Rook, (int)Square.D8);
            }
        }

        Hash ^= Zobrist.CastlingKeys[(int)Castling];
        Castling &= CastlingMask[from] & CastlingMask[to];
        Hash ^= Zobrist.CastlingKeys[(int)Castling];

        if (EnPassantSquare != -1)
            Hash ^= Zobrist.EnPassantFileKeys[EnPassantSquare % 8];
        EnPassantSquare =
            flags == MoveFlags.DoublePawnPush ? (us == Color.White ? from + 8 : from - 8) : -1;
        if (EnPassantSquare != -1)
            Hash ^= Zobrist.EnPassantFileKeys[EnPassantSquare % 8];

        Hash ^= Zobrist.SideKey;

        HalfmoveClock = (movingType == PieceType.Pawn || move.IsCapture) ? 0 : HalfmoveClock + 1;
        if (us == Color.Black)
            FullmoveNumber++;
        SideToMove = them;

        int kingSq = BitOperations.TrailingZeroCount(Bitboards[(int)us * 6 + (int)PieceType.King]);

        if (MoveGenerator.IsSquareAttacked(this, kingSq, them))
        {
            UnmakeMove(move, in undo);
            return false;
        }
        return true;
    }

    // Exact inverse of MakeMove using the saved UndoState snapshot.
    public void UnmakeMove(Move move, in UndoState undo)
    {
        Color them = SideToMove;
        Color us = them == Color.White ? Color.Black : Color.White;
        int from = move.From;
        int to = move.To;
        MoveFlags flags = move.Flags;
        SideToMove = us;
        if (us == Color.Black)
            FullmoveNumber--;

        Castling = undo.Castling;
        EnPassantSquare = undo.EnPassantSquare;
        HalfmoveClock = undo.HalfmoveClock;

        PieceType originalType = move.IsPromotion ? PieceType.Pawn : (PieceType)(Mailbox[to] % 6);

        RemovePiece(to);
        PutPiece(us, originalType, from);

        if (flags == MoveFlags.EnPassant)
        {
            PutPiece(them, PieceType.Pawn, us == Color.White ? to - 8 : to + 8);
        }
        else if (undo.CapturedPieces != Empty)
        {
            PutPiece(them, (PieceType)(undo.CapturedPieces % 6), to);
        }

        if (flags == MoveFlags.KingCastle)
        {
            if (us == Color.White)
            {
                RemovePiece((int)Square.F1);
                PutPiece(us, PieceType.Rook, (int)Square.H1);
            }
            else
            {
                RemovePiece((int)Square.F8);
                PutPiece(us, PieceType.Rook, (int)Square.H8);
            }
        }
        if (flags == MoveFlags.QueenCastle)
        {
            if (us == Color.White)
            {
                RemovePiece((int)Square.D1);
                PutPiece(us, PieceType.Rook, (int)Square.A1);
            }
            else
            {
                RemovePiece((int)Square.D8);
                PutPiece(us, PieceType.Rook, (int)Square.A8);
            }
        }
        Hash = undo.Hash;
    }

    public string ToFen()
    {
        var sb = new StringBuilder(80);
        for (int rank = 7; rank >= 0; rank--)
        {
            int empty = 0;
            for (int file = 0; file < 8; file++)
            {
                int sq = rank * 8 + file;
                byte idx = Mailbox[sq];
                if (idx == Empty)
                {
                    empty++;
                }
                else
                {
                    if (empty > 0)
                    {
                        sb.Append(empty);
                        empty = 0;
                    }
                    char pieceChar = (char)("PNBRQKpnbrqk"[(int)idx]);
                    sb.Append(pieceChar);
                }
            }
            if (empty > 0)
            {
                sb.Append(empty);
            }
            if (rank > 0)
            {
                sb.Append('/');
            }
        }

        sb.Append(SideToMove == Color.White ? " w " : " b ");

        if (Castling == CastlingRights.None)
        {
            sb.Append('-');
        }
        else
        {
            if ((Castling & CastlingRights.WhiteKing) != 0)
                sb.Append('K');
            if ((Castling & CastlingRights.WhiteQueen) != 0)
                sb.Append('Q');
            if ((Castling & CastlingRights.BlackKing) != 0)
                sb.Append('k');
            if ((Castling & CastlingRights.BlackQueen) != 0)
                sb.Append('q');
        }

        sb.Append(' ');
        sb.Append(
            EnPassantSquare == -1
                ? "-"
                : $"{(char)('a' + (EnPassantSquare % 8))}{(char)('1' + (EnPassantSquare / 8))}"
        );

        sb.Append($" {HalfmoveClock} {FullmoveNumber}");

        return sb.ToString();
    }
}
