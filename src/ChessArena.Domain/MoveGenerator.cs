using System.Numerics;

namespace ChessArena.Domain;

public static class MoveGenerator
{
    // "Super-piece" check: pretend each piece type stands on sq, get the bitboard of squares it
    // reaches, and AND (&) with byColor's actual piece bitboard — any overlapping bit means attack.
    // Pawns are asymmetric (White attacks up, Black down), so we look up the opposite color's table.
    public static bool IsSquareAttacked(Board board, int sq, Color byColor)
    {
        int s = sq & 63;
        // Slicing once proves bb.Length == 6 so the JIT drops all 6 inner bounds checks.
        ReadOnlySpan<ulong> bb = board.Bitboards.AsSpan((int)byColor * 6, 6);
        ulong occ = board.Occupancies[2];

        // Combine pawn, knight, and king checks into one branch: 3 independent L1 loads execute
        // in parallel on modern superscalar cores and avoid 2 mispredictable/taken-path checks.
        int oppPawnOffset = ((int)byColor ^ 1) * 64;
        if (
            (
                (Attacks.Pawn[oppPawnOffset + s] & bb[(int)PieceType.Pawn])
                | (Attacks.Knight[s] & bb[(int)PieceType.Knight])
                | (Attacks.King[s] & bb[(int)PieceType.King])
            ) != 0
        )
            return true;

        ulong queens = bb[(int)PieceType.Queen];

        // Orthogonal sliders: L1-resident empty-board ray pre-filter skips the 841 KiB PEXT table
        // whenever no enemy rook/queen shares a rank or file with sq (~80% of MakeMove checks).
        ulong rq = bb[(int)PieceType.Rook] | queens;
        if ((Attacks.RookPseudo[s] & rq) != 0 && (SliderAttacks.GetRookAttacks(s, occ) & rq) != 0)
            return true;

        // Diagonal sliders: same L1 pre-filter on diagonals.
        ulong bq = bb[(int)PieceType.Bishop] | queens;
        if (
            (Attacks.BishopPseudo[s] & bq) != 0
            && (SliderAttacks.GetBishopAttacks(s, occ) & bq) != 0
        )
            return true;

        return false;
    }

    // Generates all pseudo-legal moves (ignores pins/self-check; MakeMove filters legality lazily)
    // into a caller-provided stack buffer (Span<Move>) and returns the number of moves written.
    public static int GeneratePseudoLegalMoves(Board board, Span<Move> moves)
    {
        int count = 0;
        Color us = board.SideToMove;
        Color them = us == Color.White ? Color.Black : Color.White;
        ulong own = board.Occupancies[(int)us];
        ulong enemy = board.Occupancies[(int)them];
        ulong all = board.Occupancies[2];
        ReadOnlySpan<ulong> bb = board.Bitboards.AsSpan((int)us * 6, 6);

        ulong knights = bb[(int)PieceType.Knight];
        while (knights != 0)
        {
            int from = BitOperations.TrailingZeroCount(knights);
            knights &= knights - 1;
            AddMoves(from, Attacks.Knight[from] & ~own, enemy, moves, ref count);
        }

        ulong bishops = bb[(int)PieceType.Bishop];
        while (bishops != 0)
        {
            int from = BitOperations.TrailingZeroCount(bishops);
            bishops &= bishops - 1;
            AddMoves(
                from,
                SliderAttacks.GetBishopAttacks(from, all) & ~own,
                enemy,
                moves,
                ref count
            );
        }

        ulong rooks = bb[(int)PieceType.Rook];
        while (rooks != 0)
        {
            int from = BitOperations.TrailingZeroCount(rooks);
            rooks &= rooks - 1;
            AddMoves(from, SliderAttacks.GetRookAttacks(from, all) & ~own, enemy, moves, ref count);
        }

        ulong queens = bb[(int)PieceType.Queen];
        while (queens != 0)
        {
            int from = BitOperations.TrailingZeroCount(queens);
            queens &= queens - 1;
            AddMoves(
                from,
                SliderAttacks.GetQueenAttacks(from, all) & ~own,
                enemy,
                moves,
                ref count
            );
        }

        ulong kings = bb[(int)PieceType.King];
        while (kings != 0)
        {
            int from = BitOperations.TrailingZeroCount(kings);
            kings &= kings - 1;
            AddMoves(from, Attacks.King[from] & ~own, enemy, moves, ref count);
        }

        GeneratePawnMoves(bb[(int)PieceType.Pawn], board.EnPassantSquare, us, enemy, all, moves, ref count);

        // Castling
        if (board.Castling != CastlingRights.None)
            GenerateCastlingMoves(board, us, them, all, moves, ref count);
        return count;
    }

    // Generates only pseudo-legal captures and promotions (for quiescence search).
    // Skips all quiet moves and castling (avoiding IsSquareAttacked checks in leaf nodes).
    public static int GeneratePseudoLegalCaptures(Board board, Span<Move> moves)
    {
        int count = 0;
        Color us = board.SideToMove;
        Color them = us == Color.White ? Color.Black : Color.White;
        ulong enemy = board.Occupancies[(int)them];
        ulong all = board.Occupancies[2];
        ReadOnlySpan<ulong> bb = board.Bitboards.AsSpan((int)us * 6, 6);

        ulong knights = bb[(int)PieceType.Knight];
        while (knights != 0)
        {
            int from = BitOperations.TrailingZeroCount(knights);
            knights &= knights - 1;
            AddCaptures(from, Attacks.Knight[from] & enemy, moves, ref count);
        }

        ulong bishops = bb[(int)PieceType.Bishop];
        while (bishops != 0)
        {
            int from = BitOperations.TrailingZeroCount(bishops);
            bishops &= bishops - 1;
            AddCaptures(
                from,
                SliderAttacks.GetBishopAttacks(from, all) & enemy,
                moves,
                ref count
            );
        }

        ulong rooks = bb[(int)PieceType.Rook];
        while (rooks != 0)
        {
            int from = BitOperations.TrailingZeroCount(rooks);
            rooks &= rooks - 1;
            AddCaptures(
                from,
                SliderAttacks.GetRookAttacks(from, all) & enemy,
                moves,
                ref count
            );
        }

        ulong queens = bb[(int)PieceType.Queen];
        while (queens != 0)
        {
            int from = BitOperations.TrailingZeroCount(queens);
            queens &= queens - 1;
            AddCaptures(
                from,
                SliderAttacks.GetQueenAttacks(from, all) & enemy,
                moves,
                ref count
            );
        }

        ulong kings = bb[(int)PieceType.King];
        while (kings != 0)
        {
            int from = BitOperations.TrailingZeroCount(kings);
            kings &= kings - 1;
            AddCaptures(from, Attacks.King[from] & enemy, moves, ref count);
        }

        GeneratePawnCapturesAndPromotions(
            bb[(int)PieceType.Pawn],
            board.EnPassantSquare,
            us,
            them,
            enemy,
            all,
            moves,
            ref count
        );
        return count;
    }

    private static void AddCaptures(int from, ulong captures, Span<Move> moves, ref int count)
    {
        int c = count;
        while (captures != 0)
        {
            int to = BitOperations.TrailingZeroCount(captures);
            captures &= captures - 1;
            moves[c++] = new Move(from, to, MoveFlags.Capture);
        }
        count = c;
    }

    private const ulong NotAFile = ~0x0101010101010101UL;
    private const ulong NotHFile = ~0x8080808080808080UL;
    private const ulong Rank7 = 0x00FF000000000000UL;
    private const ulong Rank2 = 0x000000000000FF00UL;

    // Bitboard-shift pawn captures & promotions: skips looping over every pawn when none can
    // capture or promote (common in quiescence).
    private static void GeneratePawnCapturesAndPromotions(
        ulong pawns,
        int epSq,
        Color us,
        Color them,
        ulong enemy,
        ulong all,
        Span<Move> moves,
        ref int count
    )
    {
        if (pawns == 0)
            return;

        int c = count;
        if (us == Color.White)
        {
            ulong promoPush = ((pawns & Rank7) << 8) & ~all;
            while (promoPush != 0)
            {
                int to = BitOperations.TrailingZeroCount(promoPush);
                promoPush &= promoPush - 1;
                int from = to - 8;
                moves[c++] = new Move(from, to, MoveFlags.QueenPromo);
                moves[c++] = new Move(from, to, MoveFlags.RookPromo);
                moves[c++] = new Move(from, to, MoveFlags.BishopPromo);
                moves[c++] = new Move(from, to, MoveFlags.KnightPromo);
            }

            ulong leftCap = ((pawns & NotAFile) << 7) & enemy;
            while (leftCap != 0)
            {
                int to = BitOperations.TrailingZeroCount(leftCap);
                leftCap &= leftCap - 1;
                int from = to - 7;
                if (to >= 56)
                {
                    moves[c++] = new Move(from, to, MoveFlags.QueenPromoCapture);
                    moves[c++] = new Move(from, to, MoveFlags.RookPromoCapture);
                    moves[c++] = new Move(from, to, MoveFlags.BishopPromoCapture);
                    moves[c++] = new Move(from, to, MoveFlags.KnightPromoCapture);
                }
                else
                {
                    moves[c++] = new Move(from, to, MoveFlags.Capture);
                }
            }

            ulong rightCap = ((pawns & NotHFile) << 9) & enemy;
            while (rightCap != 0)
            {
                int to = BitOperations.TrailingZeroCount(rightCap);
                rightCap &= rightCap - 1;
                int from = to - 9;
                if (to >= 56)
                {
                    moves[c++] = new Move(from, to, MoveFlags.QueenPromoCapture);
                    moves[c++] = new Move(from, to, MoveFlags.RookPromoCapture);
                    moves[c++] = new Move(from, to, MoveFlags.BishopPromoCapture);
                    moves[c++] = new Move(from, to, MoveFlags.KnightPromoCapture);
                }
                else
                {
                    moves[c++] = new Move(from, to, MoveFlags.Capture);
                }
            }
        }
        else
        {
            ulong promoPush = ((pawns & Rank2) >> 8) & ~all;
            while (promoPush != 0)
            {
                int to = BitOperations.TrailingZeroCount(promoPush);
                promoPush &= promoPush - 1;
                int from = to + 8;
                moves[c++] = new Move(from, to, MoveFlags.QueenPromo);
                moves[c++] = new Move(from, to, MoveFlags.RookPromo);
                moves[c++] = new Move(from, to, MoveFlags.BishopPromo);
                moves[c++] = new Move(from, to, MoveFlags.KnightPromo);
            }

            ulong leftCap = ((pawns & NotAFile) >> 9) & enemy;
            while (leftCap != 0)
            {
                int to = BitOperations.TrailingZeroCount(leftCap);
                leftCap &= leftCap - 1;
                int from = to + 9;
                if (to < 8)
                {
                    moves[c++] = new Move(from, to, MoveFlags.QueenPromoCapture);
                    moves[c++] = new Move(from, to, MoveFlags.RookPromoCapture);
                    moves[c++] = new Move(from, to, MoveFlags.BishopPromoCapture);
                    moves[c++] = new Move(from, to, MoveFlags.KnightPromoCapture);
                }
                else
                {
                    moves[c++] = new Move(from, to, MoveFlags.Capture);
                }
            }

            ulong rightCap = ((pawns & NotHFile) >> 7) & enemy;
            while (rightCap != 0)
            {
                int to = BitOperations.TrailingZeroCount(rightCap);
                rightCap &= rightCap - 1;
                int from = to + 7;
                if (to < 8)
                {
                    moves[c++] = new Move(from, to, MoveFlags.QueenPromoCapture);
                    moves[c++] = new Move(from, to, MoveFlags.RookPromoCapture);
                    moves[c++] = new Move(from, to, MoveFlags.BishopPromoCapture);
                    moves[c++] = new Move(from, to, MoveFlags.KnightPromoCapture);
                }
                else
                {
                    moves[c++] = new Move(from, to, MoveFlags.Capture);
                }
            }
        }

        if (epSq != -1)
        {
            ulong epAttackers = Attacks.GetPawnAttacks(them, epSq) & pawns;
            while (epAttackers != 0)
            {
                int from = BitOperations.TrailingZeroCount(epAttackers);
                epAttackers &= epAttackers - 1;
                moves[c++] = new Move(from, epSq, MoveFlags.EnPassant);
            }
        }

        count = c;
    }

    private static void GeneratePawnMoves(
        ulong pawns,
        int epSq,
        Color us,
        ulong enemy,
        ulong all,
        Span<Move> moves,
        ref int count
    )
    {
        int c = count;
        int push = us == Color.White ? 8 : -8;
        int startRank = us == Color.White ? 1 : 6;
        int promoRank = us == Color.White ? 7 : 0;
        ulong pawnsAll = pawns;

        while (pawns != 0)
        {
            int from = BitOperations.TrailingZeroCount(pawns);
            pawns &= pawns - 1;
            int oneStep = from + push;

            if (((1UL << oneStep) & all) == 0)
            {
                if ((oneStep >> 3) == promoRank)
                {
                    moves[c++] = new Move(from, oneStep, MoveFlags.QueenPromo);
                    moves[c++] = new Move(from, oneStep, MoveFlags.RookPromo);
                    moves[c++] = new Move(from, oneStep, MoveFlags.BishopPromo);
                    moves[c++] = new Move(from, oneStep, MoveFlags.KnightPromo);
                }
                else
                {
                    moves[c++] = new Move(from, oneStep, MoveFlags.Quiet);
                    if ((from >> 3) == startRank && ((1UL << (from + push * 2)) & all) == 0)
                    {
                        moves[c++] = new Move(from, oneStep + push, MoveFlags.DoublePawnPush);
                    }
                }
            }

            // Diagonal captures
            ulong captures = Attacks.GetPawnAttacks(us, from) & enemy;
            while (captures != 0)
            {
                int to = BitOperations.TrailingZeroCount(captures);
                captures &= captures - 1;

                if ((to >> 3) == promoRank)
                {
                    moves[c++] = new Move(from, to, MoveFlags.QueenPromoCapture);
                    moves[c++] = new Move(from, to, MoveFlags.RookPromoCapture);
                    moves[c++] = new Move(from, to, MoveFlags.BishopPromoCapture);
                    moves[c++] = new Move(from, to, MoveFlags.KnightPromoCapture);
                }
                else
                {
                    moves[c++] = new Move(from, to, MoveFlags.Capture);
                }
            }
        }

        // En passant (checked once per position instead of once per pawn)
        if (epSq != -1)
        {
            Color them = us == Color.White ? Color.Black : Color.White;
            ulong epAttackers = Attacks.GetPawnAttacks(them, epSq) & pawnsAll;
            while (epAttackers != 0)
            {
                int from = BitOperations.TrailingZeroCount(epAttackers);
                epAttackers &= epAttackers - 1;
                moves[c++] = new Move(from, epSq, MoveFlags.EnPassant);
            }
        }
        count = c;
    }

    private static void GenerateCastlingMoves(
        Board board,
        Color us,
        Color them,
        ulong all,
        Span<Move> moves,
        ref int count
    )
    {
        CastlingRights castling = board.Castling;
        if (us == Color.White)
        {
            bool canKing =
                (castling & CastlingRights.WhiteKing) != 0
                && (all & ((1UL << (int)Square.F1) | (1UL << (int)Square.G1))) == 0;
            bool canQueen =
                (castling & CastlingRights.WhiteQueen) != 0
                && (
                    all
                    & ((1UL << (int)Square.D1) | (1UL << (int)Square.C1) | (1UL << (int)Square.B1))
                ) == 0;

            if (!canKing && !canQueen)
                return;
            if (IsSquareAttacked(board, (int)Square.E1, them))
                return;

            if (
                canKing
                && !IsSquareAttacked(board, (int)Square.F1, them)
                && !IsSquareAttacked(board, (int)Square.G1, them)
            )
            {
                moves[count++] = new Move((int)Square.E1, (int)Square.G1, MoveFlags.KingCastle);
            }

            if (
                canQueen
                && !IsSquareAttacked(board, (int)Square.D1, them)
                && !IsSquareAttacked(board, (int)Square.C1, them)
            )
            {
                moves[count++] = new Move((int)Square.E1, (int)Square.C1, MoveFlags.QueenCastle);
            }
        }
        else
        {
            bool canKing =
                (castling & CastlingRights.BlackKing) != 0
                && (all & ((1UL << (int)Square.F8) | (1UL << (int)Square.G8))) == 0;
            bool canQueen =
                (castling & CastlingRights.BlackQueen) != 0
                && (
                    all
                    & ((1UL << (int)Square.D8) | (1UL << (int)Square.C8) | (1UL << (int)Square.B8))
                ) == 0;

            if (!canKing && !canQueen)
                return;
            if (IsSquareAttacked(board, (int)Square.E8, them))
                return;

            if (
                canKing
                && !IsSquareAttacked(board, (int)Square.F8, them)
                && !IsSquareAttacked(board, (int)Square.G8, them)
            )
            {
                moves[count++] = new Move((int)Square.E8, (int)Square.G8, MoveFlags.KingCastle);
            }

            if (
                canQueen
                && !IsSquareAttacked(board, (int)Square.D8, them)
                && !IsSquareAttacked(board, (int)Square.C8, them)
            )
            {
                moves[count++] = new Move((int)Square.E8, (int)Square.C8, MoveFlags.QueenCastle);
            }
        }
    }

    // Appends each destination bit from attacks into moves[count++].
    // Copying ref count into a local keeps it in a register; splitting quiet/captures avoids per-move branching.
    private static void AddMoves(
        int from,
        ulong attacks,
        ulong enemy,
        Span<Move> moves,
        ref int count
    )
    {
        int c = count;
        ulong quiet = attacks & ~enemy;
        while (quiet != 0)
        {
            int to = BitOperations.TrailingZeroCount(quiet);
            quiet &= quiet - 1;
            moves[c++] = new Move(from, to, MoveFlags.Quiet);
        }

        ulong captures = attacks & enemy;
        while (captures != 0)
        {
            int to = BitOperations.TrailingZeroCount(captures);
            captures &= captures - 1;
            moves[c++] = new Move(from, to, MoveFlags.Capture);
        }
        count = c;
    }

    // Verifies that a cached transposition-table move is pseudo-legal on the current board
    // (guards against 64-bit Zobrist hash collisions before skipping full move generation).
    public static bool IsPseudoLegal(Board board, Move move)
    {
        if (move.Raw == 0)
            return false;

        int from = move.From;
        int to = move.To;
        MoveFlags flags = move.Flags;
        Color us = board.SideToMove;
        int usInt = (int)us;
        int usPawnIdx = usInt * 6;
        byte[] mb = board.Mailbox;

        byte movingIdx = mb[from];
        int pieceType = movingIdx - usPawnIdx;
        if ((uint)pieceType >= 6)
            return false;

        ulong toBit = 1UL << to;
        if ((board.Occupancies[usInt] & toBit) != 0)
            return false;

        byte targetIdx = mb[to];
        if (flags == MoveFlags.EnPassant)
        {
            if (pieceType != (int)PieceType.Pawn || to != board.EnPassantSquare || targetIdx != Board.Empty)
                return false;
            if ((Attacks.GetPawnAttacks(us, from) & toBit) == 0)
                return false;
            int epCapSq = to + (usInt << 4) - 8;
            int enemyPawnIdx = (usInt ^ 1) * 6;
            return mb[epCapSq] == enemyPawnIdx;
        }

        if (move.IsCapture)
        {
            if (targetIdx == Board.Empty)
                return false;
        }
        else if (targetIdx != Board.Empty)
        {
            return false;
        }

        if (move.IsPromotion)
        {
            int promoRank = us == Color.White ? 7 : 0;
            if (pieceType != (int)PieceType.Pawn || (to >> 3) != promoRank)
                return false;
            if (move.IsCapture)
                return (Attacks.GetPawnAttacks(us, from) & toBit) != 0;
            int push = us == Color.White ? 8 : -8;
            return to == from + push;
        }

        ulong all = board.Occupancies[2];
        switch ((PieceType)pieceType)
        {
            case PieceType.Pawn:
            {
                int promoRank = us == Color.White ? 7 : 0;
                if ((to >> 3) == promoRank)
                    return false;
                if (flags == MoveFlags.Capture)
                    return (Attacks.GetPawnAttacks(us, from) & toBit) != 0;
                int push = us == Color.White ? 8 : -8;
                if (flags == MoveFlags.Quiet)
                    return to == from + push;
                if (flags == MoveFlags.DoublePawnPush)
                {
                    int startRank = us == Color.White ? 1 : 6;
                    return (from >> 3) == startRank
                        && to == from + push * 2
                        && mb[from + push] == Board.Empty;
                }
                return false;
            }
            case PieceType.Knight:
                return (flags == MoveFlags.Quiet || flags == MoveFlags.Capture)
                    && (Attacks.Knight[from] & toBit) != 0;
            case PieceType.Bishop:
                return (flags == MoveFlags.Quiet || flags == MoveFlags.Capture)
                    && (SliderAttacks.GetBishopAttacks(from, all) & toBit) != 0;
            case PieceType.Rook:
                return (flags == MoveFlags.Quiet || flags == MoveFlags.Capture)
                    && (SliderAttacks.GetRookAttacks(from, all) & toBit) != 0;
            case PieceType.Queen:
                return (flags == MoveFlags.Quiet || flags == MoveFlags.Capture)
                    && (SliderAttacks.GetQueenAttacks(from, all) & toBit) != 0;
            case PieceType.King:
            {
                if (flags == MoveFlags.Quiet || flags == MoveFlags.Capture)
                    return (Attacks.King[from] & toBit) != 0;

                Color them = us == Color.White ? Color.Black : Color.White;
                if (flags == MoveFlags.KingCastle)
                {
                    if (us == Color.White)
                        return from == (int)Square.E1
                            && to == (int)Square.G1
                            && (board.Castling & CastlingRights.WhiteKing) != 0
                            && (all & ((1UL << (int)Square.F1) | (1UL << (int)Square.G1))) == 0
                            && !IsSquareAttacked(board, (int)Square.E1, them)
                            && !IsSquareAttacked(board, (int)Square.F1, them)
                            && !IsSquareAttacked(board, (int)Square.G1, them);
                    return from == (int)Square.E8
                        && to == (int)Square.G8
                        && (board.Castling & CastlingRights.BlackKing) != 0
                        && (all & ((1UL << (int)Square.F8) | (1UL << (int)Square.G8))) == 0
                        && !IsSquareAttacked(board, (int)Square.E8, them)
                        && !IsSquareAttacked(board, (int)Square.F8, them)
                        && !IsSquareAttacked(board, (int)Square.G8, them);
                }
                if (flags == MoveFlags.QueenCastle)
                {
                    if (us == Color.White)
                        return from == (int)Square.E1
                            && to == (int)Square.C1
                            && (board.Castling & CastlingRights.WhiteQueen) != 0
                            && (
                                all
                                & (
                                    (1UL << (int)Square.D1)
                                    | (1UL << (int)Square.C1)
                                    | (1UL << (int)Square.B1)
                                )
                            ) == 0
                            && !IsSquareAttacked(board, (int)Square.E1, them)
                            && !IsSquareAttacked(board, (int)Square.D1, them)
                            && !IsSquareAttacked(board, (int)Square.C1, them);
                    return from == (int)Square.E8
                        && to == (int)Square.C8
                        && (board.Castling & CastlingRights.BlackQueen) != 0
                        && (
                            all
                            & (
                                (1UL << (int)Square.D8)
                                | (1UL << (int)Square.C8)
                                | (1UL << (int)Square.B8)
                            )
                        ) == 0
                        && !IsSquareAttacked(board, (int)Square.E8, them)
                        && !IsSquareAttacked(board, (int)Square.D8, them)
                        && !IsSquareAttacked(board, (int)Square.C8, them);
                }
                return false;
            }
            default:
                return false;
        }
    }

    // Splits depth == 0 out so leaf calls never enter a stackalloc prologue (which otherwise
    // zero-initializes 512 B per leaf node under .NET's localsinit). Still executes full
    // MakeMove/UnmakeMove legality checks on every leaf move.
    public static ulong Perft(Board board, int depth) =>
        depth <= 0 ? 1UL : PerftCore(board, depth);

    private static ulong PerftCore(Board board, int depth)
    {
        Span<Move> moves = stackalloc Move[256];
        int count = GeneratePseudoLegalMoves(board, moves);

        ulong nodes = 0;
        if (depth == 1)
        {
            for (int i = 0; i < count; i++)
            {
                if (board.MakeMove(moves[i], out UndoState undo))
                {
                    nodes++;
                    board.UnmakeMove(moves[i], in undo);
                }
            }
            return nodes;
        }

        for (int i = 0; i < count; i++)
        {
            if (board.MakeMove(moves[i], out UndoState undo))
            {
                nodes += PerftCore(board, depth - 1);
                board.UnmakeMove(moves[i], in undo);
            }
        }
        return nodes;
    }
}
