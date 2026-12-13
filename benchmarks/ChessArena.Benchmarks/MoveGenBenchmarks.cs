using BenchmarkDotNet.Attributes;
using ChessArena.Domain;

namespace ChessArena.Benchmarks;

// Naive Piece[8,8]-style array board vs. the real bitboard move generator on Kiwipete.
// The naive counter generates pseudo-legal moves the slow way (per-square loops, slider
// stepping, make/unmake + "is my king attacked?" scanning) and filters to legal moves;
// GameRules.GenerateLegalMoves does the same filtering on bitboards. On Kiwipete both
// legal counts agree (48) and Perft(3) agrees (97_862): there are no pinned-piece
// pseudo-illegal moves in this position, so counts are directly comparable. The setup
// asserts both equalities so a broken naive board fails loudly instead of benching garbage.
[MemoryDiagnoser]
public class MoveGenBenchmarks
{
    private const string KiwipeteFen =
        "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1";

    private Board _board = null!;
    private NaiveBoard _naive = null!;

    [GlobalSetup]
    public void Setup()
    {
        _board = Board.FromFen(KiwipeteFen);
        _naive = NaiveBoard.FromFen(KiwipeteFen);

        Span<Move> legal = stackalloc Move[256];
        int bitboardLegal = GameRules.GenerateLegalMoves(_board, legal);
        int naiveLegal = _naive.CountLegalMoves();
        ulong bitboardPerft = MoveGenerator.Perft(_board, depth: 3);
        ulong naivePerft = _naive.Perft(depth: 3);

        if (bitboardLegal != 48 || naiveLegal != 48)
            throw new InvalidOperationException(
                $"Kiwipete legal count mismatch: bitboard={bitboardLegal}, naive={naiveLegal} (expected 48)"
            );
        if (bitboardPerft != 97_862UL || naivePerft != 97_862UL)
            throw new InvalidOperationException(
                $"Kiwipete Perft(3) mismatch: bitboard={bitboardPerft}, naive={naivePerft} (expected 97862)"
            );
    }

    [Benchmark(OperationsPerInvoke = 1024)]
    public int LegalMoveCount_Naive()
    {
        int acc = 0;
        for (int i = 0; i < 1024; i++)
            acc += _naive.CountLegalMoves();
        return acc;
    }

    [Benchmark(OperationsPerInvoke = 1024)]
    public int LegalMoveCount_Bitboard()
    {
        Span<Move> legal = stackalloc Move[256];
        int acc = 0;
        for (int i = 0; i < 1024; i++)
            acc += GameRules.GenerateLegalMoves(_board, legal);
        return acc;
    }

    [Benchmark]
    public ulong Perft3_Naive() => _naive.Perft(depth: 3);

    [Benchmark]
    public ulong Perft3_Bitboard() => MoveGenerator.Perft(_board, depth: 3);
}

// --- Self-contained naive board (benchmarks project only; Domain is not modified) ---

internal enum NaivePiece : byte
{
    Empty = 0,
    WhitePawn = 1,
    WhiteKnight = 2,
    WhiteBishop = 3,
    WhiteRook = 4,
    WhiteQueen = 5,
    WhiteKing = 6,
    BlackPawn = 7,
    BlackKnight = 8,
    BlackBishop = 9,
    BlackRook = 10,
    BlackQueen = 11,
    BlackKing = 12,
}

internal readonly struct NaiveMove
{
    public const int Quiet = 0;
    public const int DoublePush = 1;
    public const int KingCastle = 2;
    public const int QueenCastle = 3;
    public const int EnPassant = 4;

    public readonly int FromRank;
    public readonly int FromFile;
    public readonly int ToRank;
    public readonly int ToFile;
    public readonly NaivePiece Promotion; // Empty when not a promotion
    public readonly int Kind;

    public NaiveMove(int fromRank, int fromFile, int toRank, int toFile, int kind = Quiet, NaivePiece promotion = NaivePiece.Empty)
    {
        FromRank = fromRank;
        FromFile = fromFile;
        ToRank = toRank;
        ToFile = toFile;
        Kind = kind;
        Promotion = promotion;
    }
}

internal struct NaiveUndo
{
    public NaivePiece Captured;
    public NaivePiece EnPassantCaptured;
    public bool WK, WQ, BK, BQ;
    public bool WhiteToMove;
    public int EpRank;
    public int EpFile;
}

// Naive mailbox board: Squares[rank, file], rank 0 = rank 1, file 0 = file a.
// Everything is plain loops / bounds checks — no bitboards, no precomputed attacks.
internal sealed class NaiveBoard
{
    public readonly NaivePiece[,] Squares = new NaivePiece[8, 8];
    public bool WhiteToMove;
    public bool WK, WQ, BK, BQ; // castling rights
    public int EpRank = -1;
    public int EpFile = -1;

    private static readonly (int dr, int df)[] KnightOffsets =
        { (1, 2), (2, 1), (2, -1), (1, -2), (-1, -2), (-2, -1), (-2, 1), (-1, 2) };
    private static readonly (int dr, int df)[] KingOffsets =
        { (1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1) };
    private static readonly (int dr, int df)[] OrthoDirs = { (1, 0), (-1, 0), (0, 1), (0, -1) };
    private static readonly (int dr, int df)[] DiagDirs = { (1, 1), (1, -1), (-1, 1), (-1, -1) };

    public static NaiveBoard FromFen(string fen)
    {
        var board = new NaiveBoard();
        var parts = fen.Split(' ');

        var ranks = parts[0].Split('/');
        for (int i = 0; i < 8; i++)
        {
            int rank = 7 - i;
            int file = 0;
            foreach (char c in ranks[i])
            {
                if (char.IsDigit(c))
                {
                    file += c - '0';
                }
                else
                {
                    board.Squares[rank, file] = char.IsUpper(c)
                        ? char.ToLower(c) switch
                        {
                            'p' => NaivePiece.WhitePawn,
                            'n' => NaivePiece.WhiteKnight,
                            'b' => NaivePiece.WhiteBishop,
                            'r' => NaivePiece.WhiteRook,
                            'q' => NaivePiece.WhiteQueen,
                            'k' => NaivePiece.WhiteKing,
                            _ => throw new ArgumentException($"Invalid FEN piece: {c}"),
                        }
                        : c switch
                        {
                            'p' => NaivePiece.BlackPawn,
                            'n' => NaivePiece.BlackKnight,
                            'b' => NaivePiece.BlackBishop,
                            'r' => NaivePiece.BlackRook,
                            'q' => NaivePiece.BlackQueen,
                            'k' => NaivePiece.BlackKing,
                            _ => throw new ArgumentException($"Invalid FEN piece: {c}"),
                        };
                    file++;
                }
            }
        }

        board.WhiteToMove = parts[1] == "w";
        board.WK = parts[2].Contains('K');
        board.WQ = parts[2].Contains('Q');
        board.BK = parts[2].Contains('k');
        board.BQ = parts[2].Contains('q');
        if (parts[3] != "-")
        {
            board.EpFile = parts[3][0] - 'a';
            board.EpRank = parts[3][1] - '1';
        }
        return board;
    }

    private static bool IsWhite(NaivePiece p) => p is >= NaivePiece.WhitePawn and <= NaivePiece.WhiteKing;
    private static bool IsBlack(NaivePiece p) => p is >= NaivePiece.BlackPawn and <= NaivePiece.BlackKing;
    private static int TypeOf(NaivePiece p) => ((int)p - 1) % 6; // 0 pawn, 1 knight, 2 bishop, 3 rook, 4 queen, 5 king
    private static bool Inside(int r, int f) => (uint)r < 8 && (uint)f < 8;

    public bool IsSquareAttacked(int rank, int file, bool byWhite)
    {
        // Pawns: a white attacker sits one rank below the target, a black attacker one above.
        int pawnRank = byWhite ? rank - 1 : rank + 1;
        NaivePiece pawn = byWhite ? NaivePiece.WhitePawn : NaivePiece.BlackPawn;
        for (int df = -1; df <= 1; df += 2)
        {
            if (Inside(pawnRank, file + df) && Squares[pawnRank, file + df] == pawn)
                return true;
        }

        NaivePiece knight = byWhite ? NaivePiece.WhiteKnight : NaivePiece.BlackKnight;
        foreach (var (dr, df) in KnightOffsets)
        {
            int r = rank + dr, f = file + df;
            if (Inside(r, f) && Squares[r, f] == knight)
                return true;
        }

        NaivePiece king = byWhite ? NaivePiece.WhiteKing : NaivePiece.BlackKing;
        foreach (var (dr, df) in KingOffsets)
        {
            int r = rank + dr, f = file + df;
            if (Inside(r, f) && Squares[r, f] == king)
                return true;
        }

        foreach (var (dr, df) in OrthoDirs)
        {
            int r = rank + dr, f = file + df;
            while (Inside(r, f))
            {
                var p = Squares[r, f];
                if (p != NaivePiece.Empty)
                {
                    if ((byWhite ? IsWhite(p) : IsBlack(p)) && TypeOf(p) is 3 or 4)
                        return true;
                    break;
                }
                r += dr;
                f += df;
            }
        }

        foreach (var (dr, df) in DiagDirs)
        {
            int r = rank + dr, f = file + df;
            while (Inside(r, f))
            {
                var p = Squares[r, f];
                if (p != NaivePiece.Empty)
                {
                    if ((byWhite ? IsWhite(p) : IsBlack(p)) && TypeOf(p) is 2 or 4)
                        return true;
                    break;
                }
                r += dr;
                f += df;
            }
        }

        return false;
    }

    private (int rank, int file) FindKing(bool white)
    {
        NaivePiece king = white ? NaivePiece.WhiteKing : NaivePiece.BlackKing;
        for (int r = 0; r < 8; r++)
            for (int f = 0; f < 8; f++)
                if (Squares[r, f] == king)
                    return (r, f);
        throw new InvalidOperationException("King not found");
    }

    // Pseudo-legal generation: every move a piece could make ignoring whether the
    // moving side's own king is left in check (castling transit squares are checked here).
    public int GeneratePseudoLegalMoves(Span<NaiveMove> moves)
    {
        int count = 0;
        bool white = WhiteToMove;

        for (int r = 0; r < 8; r++)
        {
            for (int f = 0; f < 8; f++)
            {
                var piece = Squares[r, f];
                if (piece == NaivePiece.Empty || IsWhite(piece) != white)
                    continue;

                switch (TypeOf(piece))
                {
                    case 0:
                        count = AddPawnMoves(r, f, white, moves, count);
                        break;
                    case 1:
                        count = AddStepMoves(r, f, white, KnightOffsets, moves, count);
                        break;
                    case 2:
                        count = AddSliderMoves(r, f, white, DiagDirs, moves, count);
                        break;
                    case 3:
                        count = AddSliderMoves(r, f, white, OrthoDirs, moves, count);
                        break;
                    case 4:
                        count = AddSliderMoves(r, f, white, OrthoDirs, moves, count);
                        count = AddSliderMoves(r, f, white, DiagDirs, moves, count);
                        break;
                    case 5:
                        count = AddStepMoves(r, f, white, KingOffsets, moves, count);
                        count = AddCastlingMoves(r, f, white, moves, count);
                        break;
                }
            }
        }
        return count;
    }

    private int AddPawnMoves(int r, int f, bool white, Span<NaiveMove> moves, int count)
    {
        int dir = white ? 1 : -1;
        int startRank = white ? 1 : 6;
        int promoRank = white ? 7 : 0;

        int oneRank = r + dir;
        if (Inside(oneRank, f) && Squares[oneRank, f] == NaivePiece.Empty)
        {
            if (oneRank == promoRank)
            {
                count = AddPromotions(r, f, oneRank, f, moves, count);
            }
            else
            {
                moves[count++] = new NaiveMove(r, f, oneRank, f);
                int twoRank = r + 2 * dir;
                if (r == startRank && Squares[twoRank, f] == NaivePiece.Empty)
                    moves[count++] = new NaiveMove(r, f, twoRank, f, NaiveMove.DoublePush);
            }
        }

        for (int df = -1; df <= 1; df += 2)
        {
            int nr = r + dir, nf = f + df;
            if (!Inside(nr, nf))
                continue;
            var target = Squares[nr, nf];
            if (target != NaivePiece.Empty && IsWhite(target) != white)
            {
                if (nr == promoRank)
                    count = AddPromotions(r, f, nr, nf, moves, count);
                else
                    moves[count++] = new NaiveMove(r, f, nr, nf);
            }
            else if (target == NaivePiece.Empty && nr == EpRank && nf == EpFile)
            {
                moves[count++] = new NaiveMove(r, f, nr, nf, NaiveMove.EnPassant);
            }
        }
        return count;
    }

    private static int AddPromotions(int fr, int ff, int tr, int tf, Span<NaiveMove> moves, int count)
    {
        // Piece values chosen by caller color below via the moved pawn's row in MakeMove;
        // here use placeholders resolved by promo type offsets relative to Empty handled in Make.
        // Simpler: encode promotion type in Kind-adjacent field via dedicated values:
        // Queen/Rook/Bishop/Knight of the pawn's color are set by AddPawnMoves callers' color —
        // we instead store the white/black piece based on the pawn's starting rank side.
        // (fr is the pawn rank: white pawns come from rank 6, black from rank 1.)
        bool white = fr == 6;
        moves[count++] = new NaiveMove(fr, ff, tr, tf, NaiveMove.Quiet, white ? NaivePiece.WhiteQueen : NaivePiece.BlackQueen);
        moves[count++] = new NaiveMove(fr, ff, tr, tf, NaiveMove.Quiet, white ? NaivePiece.WhiteRook : NaivePiece.BlackRook);
        moves[count++] = new NaiveMove(fr, ff, tr, tf, NaiveMove.Quiet, white ? NaivePiece.WhiteBishop : NaivePiece.BlackBishop);
        moves[count++] = new NaiveMove(fr, ff, tr, tf, NaiveMove.Quiet, white ? NaivePiece.WhiteKnight : NaivePiece.BlackKnight);
        return count;
    }

    private int AddStepMoves(int r, int f, bool white, (int dr, int df)[] offsets, Span<NaiveMove> moves, int count)
    {
        foreach (var (dr, df) in offsets)
        {
            int nr = r + dr, nf = f + df;
            if (!Inside(nr, nf))
                continue;
            var target = Squares[nr, nf];
            if (target == NaivePiece.Empty || IsWhite(target) != white)
                moves[count++] = new NaiveMove(r, f, nr, nf);
        }
        return count;
    }

    private int AddSliderMoves(int r, int f, bool white, (int dr, int df)[] dirs, Span<NaiveMove> moves, int count)
    {
        foreach (var (dr, df) in dirs)
        {
            int nr = r + dr, nf = f + df;
            while (Inside(nr, nf))
            {
                var target = Squares[nr, nf];
                if (target == NaivePiece.Empty)
                {
                    moves[count++] = new NaiveMove(r, f, nr, nf);
                }
                else
                {
                    if (IsWhite(target) != white)
                        moves[count++] = new NaiveMove(r, f, nr, nf);
                    break;
                }
                nr += dr;
                nf += df;
            }
        }
        return count;
    }

    private int AddCastlingMoves(int r, int f, bool white, Span<NaiveMove> moves, int count)
    {
        int home = white ? 0 : 7;
        if (r != home || f != 4)
            return count;
        bool enemyIsWhite = !white;
        NaivePiece rook = white ? NaivePiece.WhiteRook : NaivePiece.BlackRook;

        bool kingSide = white ? WK : BK;
        if (kingSide
            && Squares[home, 7] == rook
            && Squares[home, 5] == NaivePiece.Empty
            && Squares[home, 6] == NaivePiece.Empty
            && !IsSquareAttacked(home, 4, enemyIsWhite)
            && !IsSquareAttacked(home, 5, enemyIsWhite)
            && !IsSquareAttacked(home, 6, enemyIsWhite))
        {
            moves[count++] = new NaiveMove(r, f, home, 6, NaiveMove.KingCastle);
        }

        bool queenSide = white ? WQ : BQ;
        if (queenSide
            && Squares[home, 0] == rook
            && Squares[home, 3] == NaivePiece.Empty
            && Squares[home, 2] == NaivePiece.Empty
            && Squares[home, 1] == NaivePiece.Empty
            && !IsSquareAttacked(home, 4, enemyIsWhite)
            && !IsSquareAttacked(home, 3, enemyIsWhite)
            && !IsSquareAttacked(home, 2, enemyIsWhite))
        {
            moves[count++] = new NaiveMove(r, f, home, 2, NaiveMove.QueenCastle);
        }
        return count;
    }

    public void MakeMove(in NaiveMove move, out NaiveUndo undo)
    {
        undo = new NaiveUndo
        {
            Captured = Squares[move.ToRank, move.ToFile],
            WK = WK,
            WQ = WQ,
            BK = BK,
            BQ = BQ,
            WhiteToMove = WhiteToMove,
            EpRank = EpRank,
            EpFile = EpFile,
        };

        var piece = Squares[move.FromRank, move.FromFile];
        bool white = IsWhite(piece);

        if (move.Kind == NaiveMove.EnPassant)
        {
            undo.EnPassantCaptured = white ? NaivePiece.BlackPawn : NaivePiece.WhitePawn;
            Squares[move.FromRank, move.ToFile] = NaivePiece.Empty;
            undo.Captured = NaivePiece.Empty;
        }

        Squares[move.FromRank, move.FromFile] = NaivePiece.Empty;
        Squares[move.ToRank, move.ToFile] =
            move.Promotion != NaivePiece.Empty ? move.Promotion : piece;

        if (move.Kind == NaiveMove.KingCastle)
        {
            Squares[move.FromRank, 5] = Squares[move.FromRank, 7];
            Squares[move.FromRank, 7] = NaivePiece.Empty;
        }
        else if (move.Kind == NaiveMove.QueenCastle)
        {
            Squares[move.FromRank, 3] = Squares[move.FromRank, 0];
            Squares[move.FromRank, 0] = NaivePiece.Empty;
        }

        if (piece == NaivePiece.WhiteKing)
        {
            WK = false;
            WQ = false;
        }
        else if (piece == NaivePiece.BlackKing)
        {
            BK = false;
            BQ = false;
        }
        StripCastlingForSquare(move.FromRank, move.FromFile);
        StripCastlingForSquare(move.ToRank, move.ToFile);

        if (move.Kind == NaiveMove.DoublePush)
        {
            EpRank = (move.FromRank + move.ToRank) / 2;
            EpFile = move.FromFile;
        }
        else
        {
            EpRank = -1;
            EpFile = -1;
        }

        WhiteToMove = !WhiteToMove;
    }

    private void StripCastlingForSquare(int rank, int file)
    {
        if (rank == 0 && file == 0) WQ = false;
        else if (rank == 0 && file == 7) WK = false;
        else if (rank == 7 && file == 0) BQ = false;
        else if (rank == 7 && file == 7) BK = false;
    }

    public void UnmakeMove(in NaiveMove move, in NaiveUndo undo)
    {
        WhiteToMove = undo.WhiteToMove;
        WK = undo.WK;
        WQ = undo.WQ;
        BK = undo.BK;
        BQ = undo.BQ;
        EpRank = undo.EpRank;
        EpFile = undo.EpFile;

        if (move.Kind == NaiveMove.KingCastle)
        {
            Squares[move.FromRank, 7] = Squares[move.FromRank, 5];
            Squares[move.FromRank, 5] = NaivePiece.Empty;
        }
        else if (move.Kind == NaiveMove.QueenCastle)
        {
            Squares[move.FromRank, 0] = Squares[move.FromRank, 3];
            Squares[move.FromRank, 3] = NaivePiece.Empty;
        }

        var placed = Squares[move.ToRank, move.ToFile];
        Squares[move.ToRank, move.ToFile] = NaivePiece.Empty;
        // Undo a promotion by putting the pawn back; otherwise the placed piece returns as-is.
        Squares[move.FromRank, move.FromFile] = move.Promotion != NaivePiece.Empty
            ? (IsWhite(placed) ? NaivePiece.WhitePawn : NaivePiece.BlackPawn)
            : placed;

        if (move.Kind == NaiveMove.EnPassant)
        {
            Squares[move.FromRank, move.ToFile] = undo.EnPassantCaptured;
        }
        else if (undo.Captured != NaivePiece.Empty)
        {
            Squares[move.ToRank, move.ToFile] = undo.Captured;
        }
    }

    private bool LeavesKingAttacked(bool moverWhite)
    {
        var (rank, file) = FindKing(moverWhite);
        return IsSquareAttacked(rank, file, byWhite: !moverWhite);
    }

    public int CountLegalMoves()
    {
        Span<NaiveMove> moves = stackalloc NaiveMove[256];
        int pseudo = GeneratePseudoLegalMoves(moves);
        bool moverWhite = WhiteToMove;
        int legal = 0;
        for (int i = 0; i < pseudo; i++)
        {
            MakeMove(in moves[i], out var undo);
            bool ok = !LeavesKingAttacked(moverWhite);
            UnmakeMove(in moves[i], in undo);
            if (ok)
                legal++;
        }
        return legal;
    }

    public ulong Perft(int depth)
    {
        if (depth == 0)
            return 1UL;

        Span<NaiveMove> moves = stackalloc NaiveMove[256];
        int pseudo = GeneratePseudoLegalMoves(moves);
        bool moverWhite = WhiteToMove;
        ulong nodes = 0;
        for (int i = 0; i < pseudo; i++)
        {
            MakeMove(in moves[i], out var undo);
            if (!LeavesKingAttacked(moverWhite))
                nodes += Perft(depth - 1);
            UnmakeMove(in moves[i], in undo);
        }
        return nodes;
    }
}
