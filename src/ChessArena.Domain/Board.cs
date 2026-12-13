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

        int color = idx >= 6 ? 1 : 0;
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
        var bb = Bitboards;
        var occ = Occupancies;
        var mb = Mailbox;
        var pieceKeys = Zobrist.PieceKeys;

        int from = move.From;
        int to = move.To;
        MoveFlags flags = move.Flags;
        Color us = SideToMove;
        Color them = us == Color.White ? Color.Black : Color.White;
        int usInt = (int)us;
        int themInt = (int)them;

        byte movingIdx = mb[from];
        PieceType movingType = (PieceType)(movingIdx >= 6 ? movingIdx - 6 : movingIdx);
        byte capturedIdx = mb[to];
        ulong hash = Hash;

        undo = new UndoState(capturedIdx, Castling, EnPassantSquare, HalfmoveClock, hash);

        ulong fromBit = 1UL << from;
        ulong toBit = 1UL << to;

        if (!move.IsPromotion)
        {
            if (flags == MoveFlags.EnPassant)
            {
                int epCapSq = us == Color.White ? to - 8 : to + 8;
                byte epIdx = mb[epCapSq];
                ulong epMask = ~(1UL << epCapSq);
                bb[epIdx] &= epMask;
                occ[themInt] &= epMask;
                occ[2] &= epMask;
                mb[epCapSq] = Empty;
                hash ^= pieceKeys[epIdx * 64 + epCapSq];
            }
            else if (capturedIdx != Empty)
            {
                ulong toMask = ~toBit;
                bb[capturedIdx] &= toMask;
                occ[themInt] &= toMask;
                occ[2] &= toMask;
                hash ^= pieceKeys[capturedIdx * 64 + to];
            }

            // 3 XORs clear 'from' and set 'to' in one step (to is guaranteed clear in occ[2]).
            ulong fromTo = fromBit | toBit;
            bb[movingIdx] ^= fromTo;
            occ[usInt] ^= fromTo;
            occ[2] ^= fromTo;
            mb[from] = Empty;
            mb[to] = movingIdx;
            hash ^= pieceKeys[movingIdx * 64 + from] ^ pieceKeys[movingIdx * 64 + to];

            if (flags == MoveFlags.KingCastle)
            {
                int rookIdx = usInt * 6 + (int)PieceType.Rook;
                int rFrom = us == Color.White ? (int)Square.H1 : (int)Square.H8;
                int rTo = us == Color.White ? (int)Square.F1 : (int)Square.F8;
                ulong rookFromTo = (1UL << rFrom) | (1UL << rTo);
                bb[rookIdx] ^= rookFromTo;
                occ[usInt] ^= rookFromTo;
                occ[2] ^= rookFromTo;
                mb[rFrom] = Empty;
                mb[rTo] = (byte)rookIdx;
                hash ^= pieceKeys[rookIdx * 64 + rFrom] ^ pieceKeys[rookIdx * 64 + rTo];
            }
            else if (flags == MoveFlags.QueenCastle)
            {
                int rookIdx = usInt * 6 + (int)PieceType.Rook;
                int rFrom = us == Color.White ? (int)Square.A1 : (int)Square.A8;
                int rTo = us == Color.White ? (int)Square.D1 : (int)Square.D8;
                ulong rookFromTo = (1UL << rFrom) | (1UL << rTo);
                bb[rookIdx] ^= rookFromTo;
                occ[usInt] ^= rookFromTo;
                occ[2] ^= rookFromTo;
                mb[rFrom] = Empty;
                mb[rTo] = (byte)rookIdx;
                hash ^= pieceKeys[rookIdx * 64 + rFrom] ^ pieceKeys[rookIdx * 64 + rTo];
            }
        }
        else
        {
            ulong fromMask = ~fromBit;
            bb[movingIdx] &= fromMask;
            occ[usInt] &= fromMask;
            occ[2] &= fromMask;
            mb[from] = Empty;
            hash ^= pieceKeys[movingIdx * 64 + from];

            if (capturedIdx != Empty)
            {
                ulong toMask = ~toBit;
                bb[capturedIdx] &= toMask;
                occ[themInt] &= toMask;
                occ[2] &= toMask;
                hash ^= pieceKeys[capturedIdx * 64 + to];
            }

            int placedIdx = usInt * 6 + (((int)flags & 3) + 1);
            bb[placedIdx] |= toBit;
            occ[usInt] |= toBit;
            occ[2] |= toBit;
            mb[to] = (byte)placedIdx;
            hash ^= pieceKeys[placedIdx * 64 + to];
        }

        CastlingRights oldCastling = Castling;
        CastlingRights newCastling = oldCastling & CastlingMask[from] & CastlingMask[to];
        if (newCastling != oldCastling)
        {
            hash ^= Zobrist.CastlingKeys[(int)oldCastling] ^ Zobrist.CastlingKeys[(int)newCastling];
            Castling = newCastling;
        }

        int oldEp = EnPassantSquare;
        if (oldEp != -1)
            hash ^= Zobrist.EnPassantFileKeys[oldEp & 7];
        int newEp =
            flags == MoveFlags.DoublePawnPush ? (us == Color.White ? from + 8 : from - 8) : -1;
        EnPassantSquare = newEp;
        if (newEp != -1)
            hash ^= Zobrist.EnPassantFileKeys[newEp & 7];

        Hash = hash ^ Zobrist.SideKey;

        HalfmoveClock = (movingType == PieceType.Pawn || move.IsCapture) ? 0 : HalfmoveClock + 1;
        if (us == Color.Black)
            FullmoveNumber++;
        SideToMove = them;

        int kingSq = BitOperations.TrailingZeroCount(bb[usInt * 6 + (int)PieceType.King]);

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
        var bb = Bitboards;
        var occ = Occupancies;
        var mb = Mailbox;

        Color them = SideToMove;
        Color us = them == Color.White ? Color.Black : Color.White;
        int usInt = (int)us;
        int themInt = (int)them;
        int from = move.From;
        int to = move.To;
        MoveFlags flags = move.Flags;

        SideToMove = us;
        if (us == Color.Black)
            FullmoveNumber--;

        Castling = undo.Castling;
        EnPassantSquare = undo.EnPassantSquare;
        HalfmoveClock = undo.HalfmoveClock;

        ulong fromBit = 1UL << from;
        ulong toBit = 1UL << to;

        if (!move.IsPromotion)
        {
            byte movingIdx = mb[to];
            ulong fromTo = fromBit | toBit;
            bb[movingIdx] ^= fromTo;
            occ[usInt] ^= fromTo;
            occ[2] ^= fromTo;
            mb[to] = Empty;
            mb[from] = movingIdx;

            if (flags == MoveFlags.EnPassant)
            {
                int epCapSq = us == Color.White ? to - 8 : to + 8;
                int pawnIdx = themInt * 6 + (int)PieceType.Pawn;
                ulong epBit = 1UL << epCapSq;
                bb[pawnIdx] |= epBit;
                occ[themInt] |= epBit;
                occ[2] |= epBit;
                mb[epCapSq] = (byte)pawnIdx;
            }
            else if (undo.CapturedPieces != Empty)
            {
                byte cap = undo.CapturedPieces;
                bb[cap] |= toBit;
                occ[themInt] |= toBit;
                occ[2] |= toBit;
                mb[to] = cap;
            }
            else if (flags == MoveFlags.KingCastle)
            {
                int rookIdx = usInt * 6 + (int)PieceType.Rook;
                int rFrom = us == Color.White ? (int)Square.H1 : (int)Square.H8;
                int rTo = us == Color.White ? (int)Square.F1 : (int)Square.F8;
                ulong rookFromTo = (1UL << rFrom) | (1UL << rTo);
                bb[rookIdx] ^= rookFromTo;
                occ[usInt] ^= rookFromTo;
                occ[2] ^= rookFromTo;
                mb[rTo] = Empty;
                mb[rFrom] = (byte)rookIdx;
            }
            else if (flags == MoveFlags.QueenCastle)
            {
                int rookIdx = usInt * 6 + (int)PieceType.Rook;
                int rFrom = us == Color.White ? (int)Square.A1 : (int)Square.A8;
                int rTo = us == Color.White ? (int)Square.D1 : (int)Square.D8;
                ulong rookFromTo = (1UL << rFrom) | (1UL << rTo);
                bb[rookIdx] ^= rookFromTo;
                occ[usInt] ^= rookFromTo;
                occ[2] ^= rookFromTo;
                mb[rTo] = Empty;
                mb[rFrom] = (byte)rookIdx;
            }
        }
        else
        {
            byte promoIdx = mb[to];
            ulong toMask = ~toBit;
            bb[promoIdx] &= toMask;
            occ[usInt] &= toMask;
            occ[2] &= toMask;
            mb[to] = Empty;

            int pawnIdx = usInt * 6 + (int)PieceType.Pawn;
            bb[pawnIdx] |= fromBit;
            occ[usInt] |= fromBit;
            occ[2] |= fromBit;
            mb[from] = (byte)pawnIdx;

            if (undo.CapturedPieces != Empty)
            {
                byte cap = undo.CapturedPieces;
                bb[cap] |= toBit;
                occ[themInt] |= toBit;
                occ[2] |= toBit;
                mb[to] = cap;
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
