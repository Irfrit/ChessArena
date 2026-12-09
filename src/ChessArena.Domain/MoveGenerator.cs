using System.Numerics;

namespace ChessArena.Domain;

public static class MoveGenerator
{
    // "Super-piece" check: pretend each piece type stands on sq, get the bitboard of squares it
    // reaches, and AND (&) with byColor's actual piece bitboard — any overlapping bit means attack.
    // Pawns are asymmetric (White attacks up, Black down), so we look up the opposite color's table.
    public static bool IsSquareAttacked(Board board, int sq, Color byColor)
    {
        int colorOffset = (int)byColor * 6;
        ulong occ = board.Occupancies[2];

        // Pawns (flipped color because pawn attacks are one-way)
        if (
            (
                Attacks.GetPawnAttacks(byColor == Color.White ? Color.Black : Color.White, sq)
                & board.Bitboards[colorOffset + (int)PieceType.Pawn]
            ) != 0
        )
            return true;

        if ((Attacks.Knight[sq] & board.Bitboards[colorOffset + (int)PieceType.Knight]) != 0)
            return true;

        if ((Attacks.King[sq] & board.Bitboards[colorOffset + (int)PieceType.King]) != 0)
            return true;

        // Orthogonal sliders (rooks + queens share one lookup)
        if (
            (
                SliderAttacks.GetRookAttacks(sq, occ)
                & (
                    board.Bitboards[colorOffset + (int)PieceType.Rook]
                    | board.Bitboards[colorOffset + (int)PieceType.Queen]
                )
            ) != 0
        )
            return true;

        // Diagonal sliders (bishops + queens share one lookup)
        if (
            (
                SliderAttacks.GetBishopAttacks(sq, occ)
                & (
                    board.Bitboards[colorOffset + (int)PieceType.Bishop]
                    | board.Bitboards[colorOffset + (int)PieceType.Queen]
                )
            ) != 0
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
        int offset = (int)us * 6;

        ulong knights = board.Bitboards[offset + (int)PieceType.Knight];
        while (knights != 0)
        {
            int from = BitOperations.TrailingZeroCount(knights);
            knights &= knights - 1;
            AddMoves(from, Attacks.Knight[from] & ~own, enemy, moves, ref count);
        }

        ulong bishops = board.Bitboards[offset + (int)PieceType.Bishop];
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

        ulong rooks = board.Bitboards[offset + (int)PieceType.Rook];
        while (rooks != 0)
        {
            int from = BitOperations.TrailingZeroCount(rooks);
            rooks &= rooks - 1;
            AddMoves(from, SliderAttacks.GetRookAttacks(from, all) & ~own, enemy, moves, ref count);
        }

        ulong queens = board.Bitboards[offset + (int)PieceType.Queen];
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

        ulong kings = board.Bitboards[offset + (int)PieceType.King];
        while (kings != 0)
        {
            int from = BitOperations.TrailingZeroCount(kings);
            kings &= kings - 1;
            AddMoves(from, Attacks.King[from] & ~own, enemy, moves, ref count);
        }

        GeneratePawnMoves(board, us, enemy, all, moves, ref count);

        // Castling
        GenerateCastlingMoves(board, us, them, all, moves, ref count);
        return count;
    }

    private static void GeneratePawnMoves(
        Board board,
        Color us,
        ulong enemy,
        ulong all,
        Span<Move> moves,
        ref int count
    )
    {
        int push = us == Color.White ? 8 : -8;
        int startRank = us == Color.White ? 1 : 6;
        int promoRank = us == Color.White ? 7 : 0;
        int offset = (int)us * 6;

        ulong pawns = board.Bitboards[offset + (int)PieceType.Pawn];
        while (pawns != 0)
        {
            int from = BitOperations.TrailingZeroCount(pawns);
            pawns &= pawns - 1;
            int oneStep = from + push;

            if (((1UL << oneStep) & all) == 0)
            {
                if (oneStep / 8 == promoRank)
                {
                    moves[count++] = new Move(from, oneStep, MoveFlags.QueenPromo);

                    moves[count++] = new Move(from, oneStep, MoveFlags.RookPromo);

                    moves[count++] = new Move(from, oneStep, MoveFlags.BishopPromo);

                    moves[count++] = new Move(from, oneStep, MoveFlags.KnightPromo);
                }
                else
                {
                    moves[count++] = new Move(from, oneStep, MoveFlags.Quiet);
                    if (from / 8 == startRank && ((1UL << (from + push * 2)) & all) == 0)
                    {
                        moves[count++] = new Move(from, oneStep + push, MoveFlags.DoublePawnPush);
                    }
                }
            }

            // diagonal Captures;
            ulong captures = Attacks.GetPawnAttacks(us, from) & enemy;
            while (captures != 0)
            {
                int to = BitOperations.TrailingZeroCount(captures);
                captures &= captures - 1;

                if (to / 8 == promoRank)
                {
                    moves[count++] = new Move(from, to, MoveFlags.QueenPromoCapture);

                    moves[count++] = new Move(from, to, MoveFlags.RookPromoCapture);

                    moves[count++] = new Move(from, to, MoveFlags.BishopPromoCapture);

                    moves[count++] = new Move(from, to, MoveFlags.KnightPromoCapture);
                }
                else
                {
                    moves[count++] = new Move(from, to, MoveFlags.Capture);
                }
            }

            // En passant
            if (
                board.EnPassantSquare != -1
                && (Attacks.GetPawnAttacks(us, from) & (1UL << board.EnPassantSquare)) != 0
            )
            {
                moves[count++] = new Move(from, board.EnPassantSquare, MoveFlags.EnPassant);
            }
        }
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
        if (us == Color.White)
        {
            if (
                (board.Castling & CastlingRights.WhiteKing) != 0
                && (all & ((1UL << (int)Square.F1) | (1UL << (int)Square.G1))) == 0
                && !IsSquareAttacked(board, (int)Square.E1, them)
                && !IsSquareAttacked(board, (int)Square.F1, them)
                && !IsSquareAttacked(board, (int)Square.G1, them)
            )
            {
                moves[count++] = new Move((int)Square.E1, (int)Square.G1, MoveFlags.KingCastle);
            }

            if (
                (board.Castling & CastlingRights.WhiteQueen) != 0
                && (
                    all
                    & ((1UL << (int)Square.D1) | (1UL << (int)Square.C1) | (1UL << (int)Square.B1))
                ) == 0
                && !IsSquareAttacked(board, (int)Square.E1, them)
                && !IsSquareAttacked(board, (int)Square.D1, them)
                && !IsSquareAttacked(board, (int)Square.C1, them)
            )
            {
                moves[count++] = new Move((int)Square.E1, (int)Square.C1, MoveFlags.QueenCastle);
            }
        }
        else
        {
            if (
                (board.Castling & CastlingRights.BlackKing) != 0
                && (all & ((1UL << (int)Square.F8) | (1UL << (int)Square.G8))) == 0
                && !IsSquareAttacked(board, (int)Square.E8, them)
                && !IsSquareAttacked(board, (int)Square.F8, them)
                && !IsSquareAttacked(board, (int)Square.G8, them)
            )
            {
                moves[count++] = new Move((int)Square.E8, (int)Square.G8, MoveFlags.KingCastle);
            }

            if (
                (board.Castling & CastlingRights.BlackQueen) != 0
                && (
                    all
                    & ((1UL << (int)Square.D8) | (1UL << (int)Square.C8) | 1UL << (int)Square.B8)
                ) == 0
                && !IsSquareAttacked(board, (int)Square.E8, them)
                && !IsSquareAttacked(board, (int)Square.D8, them)
                && !IsSquareAttacked(board, (int)Square.C8, them)
            )
            {
                moves[count++] = new Move((int)Square.E8, (int)Square.C8, MoveFlags.QueenCastle);
            }
        }
    }

    // Appends each destination bit from attacks into moves[count++] (ref count avoids copying the int).
    private static void AddMoves(
        int from,
        ulong attacks,
        ulong enemy,
        Span<Move> moves,
        ref int count
    )
    {
        while (attacks != 0)
        {
            int to = BitOperations.TrailingZeroCount(attacks);
            attacks &= attacks - 1;
            MoveFlags flag = ((1UL << to) & enemy) != 0 ? MoveFlags.Capture : MoveFlags.Quiet;
            moves[count++] = new Move(from, to, flag);
        }
    }

    public static ulong Perft(Board board, int depth)
    {
        if (depth == 0)
            return 1;

        Span<Move> moves = stackalloc Move[256];

        int count = GeneratePseudoLegalMoves(board, moves);

        ulong nodes = 0;

        for (int i = 0; i < count; i++)
        {
            if (board.MakeMove(moves[i], out UndoState undo))
            {
                nodes += Perft(board, depth - 1);
                board.UnmakeMove(moves[i], in undo);
            }
        }
        return nodes;
    }
}
