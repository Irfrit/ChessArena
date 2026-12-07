using System.Numerics;

namespace ChessArena.Domain;

public static class MoveGenerator
{
    public static bool IsSquareAttacked(Board board, int sq, Color byColor)
    {
        int colorOffset = (int)byColor * 6;
        ulong occ = board.Occupancies[2];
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
        // orthonagol slidrs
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
        // diagonal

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

        return count;
    }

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
}
