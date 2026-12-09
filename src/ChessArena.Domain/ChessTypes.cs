namespace ChessArena.Domain;

public enum Color : byte
{
    White = 0,
    Black = 1,
}

// Piece indices 0..5; combined as (int)color * 6 + (int)type for Board.Bitboards and Board.Mailbox.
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

// 4-bit castling rights mask (1 byte, matches Board's 64-byte CastlingMask).
[Flags]
public enum CastlingRights : byte
{
    None = 0,
    WhiteKing = 1,
    WhiteQueen = 2,
    BlackKing = 4,
    BlackQueen = 8,
    All = WhiteKing | WhiteQueen | BlackKing | BlackQueen,
}

// Little-Endian Rank-File (LERF): A1 = 0, H1 = 7, A8 = 56, H8 = 63 (rank = sq / 8, file = sq % 8).
public enum Square : byte
{
    A1,
    B1,
    C1,
    D1,
    E1,
    F1,
    G1,
    H1,
    A2,
    B2,
    C2,
    D2,
    E2,
    F2,
    G2,
    H2,
    A3,
    B3,
    C3,
    D3,
    E3,
    F3,
    G3,
    H3,
    A4,
    B4,
    C4,
    D4,
    E4,
    F4,
    G4,
    H4,
    A5,
    B5,
    C5,
    D5,
    E5,
    F5,
    G5,
    H5,
    A6,
    B6,
    C6,
    D6,
    E6,
    F6,
    G6,
    H6,
    A7,
    B7,
    C7,
    D7,
    E7,
    F7,
    G7,
    H7,
    A8,
    B8,
    C8,
    D8,
    E8,
    F8,
    G8,
    H8,
}
