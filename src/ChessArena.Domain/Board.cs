namespace ChessArena.Domain;

public sealed class Board
{
    public const byte Empty = 255;
    public const string StartFen = "rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1";

    public readonly ulong[] Bitboards = new ulong[12]; // index = (int)color * 6 + (int)type;
    public readonly ulong[] Occupancies = new ulong[3]; // white, black, all;
    public readonly byte[] Mailbox = new byte[64];

    public Color SideToMove { get; set; }
    public CastlingRights Castling { get; set; }
    public int EnPassantSquare { get; set; } = -1; // -1 if none
    public int HalfmoveClock { get; set; }
    public int FullmoveNumber { get; set; }

    public Board()
    {
        Array.Fill(Mailbox, Empty);
    }

    public void PutPiece(Color color, PieceType type, int sq)
    {
        ulong bit = 1UL << sq; //
        int idx = (int)color * 6 + (int)type;
        Bitboards[idx] |= bit;
        Occupancies[(int)color] |= bit;
        Occupancies[2] |= bit;
        Mailbox[sq] = (byte)idx;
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

        return board;
    }
}
