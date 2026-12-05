namespace ChessArena.Domain;

public enum Color : byte
{
    white = 0,
    black = 1,
}

public enum PieceType : byte
{
    Pawn = 0,
    Knight = 1,
    Bishop = 2,
    Rook = 3,
    Queen = 4,
    King = 5,
    None = 6,
}

[Flags]
public enum CastlingRights : byte
{
    None = 0,
    WhiteKing = 1,
    WhiteQueen = 2,
    BlackKing = 4,
    BlackQueen = 8,
}
