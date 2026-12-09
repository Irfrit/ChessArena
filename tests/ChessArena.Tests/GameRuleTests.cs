namespace ChessArena.Tests;

using ChessArena.Domain;

public class GameRulesTests
{
    [Fact]
    public void GetStatus_FoolsMate_BlackWinsByCheckmate()
    {
        var board = Board.FromFen("rnb1kbnr/pppp1ppp/8/4p3/6Pq/5P2/PPPPP2P/RNBQKBNR w KQkq - 1 3");
        Assert.Equal(GameStatus.BlackWinsByCheckmate, GameRules.GetStatus(board));
    }

    [Fact]
    public void GetStatus_Stalemate_ReturnsDrawByStalemate()
    {
        var board = Board.FromFen("7k/5Q2/6K1/8/8/8/8/8 b - - 0 1");
        Assert.Equal(GameStatus.DrawByStalemate, GameRules.GetStatus(board));
    }

    [Fact]
    public void GetStatus_FiftyMoveRule_AndCheckmateOverridesIt()
    {
        var drawBoard = Board.FromFen("8/8/8/8/8/2k5/8/2K1R3 w - - 100 60");
        Assert.Equal(GameStatus.DrawByFiftyMoveRule, GameRules.GetStatus(drawBoard));

        // Checkmate delivered at HalfmoveClock == 100 is still checkmate, not a draw
        var mateBoard = Board.FromFen(
            "rnb1kbnr/pppp1ppp/8/4p3/6Pq/5P2/PPPPP2P/RNBQKBNR w KQkq - 100 55"
        );
        Assert.Equal(GameStatus.BlackWinsByCheckmate, GameRules.GetStatus(mateBoard));
    }

    [Fact]
    public void GetStatus_ThreefoldRepetition_DetectsDraw()
    {
        var board = Board.FromFen();
        ulong[] twoReps = [board.Hash, 123UL, board.Hash];
        ulong[] threeReps = [board.Hash, 123UL, board.Hash, 456UL, board.Hash];

        Assert.Equal(GameStatus.InProgress, GameRules.GetStatus(board, twoReps));
        Assert.Equal(GameStatus.DrawByThreefoldRepetition, GameRules.GetStatus(board, threeReps));
    }

    [Fact]
    public void GetStatus_InsufficientMaterial_DetectsDraw()
    {
        var knVsK = Board.FromFen("8/8/8/4k3/8/8/4N3/4K3 w - - 0 1");
        var kpVsK = Board.FromFen("8/8/8/4k3/8/8/4P3/4K3 w - - 0 1");

        Assert.Equal(GameStatus.DrawByInsufficientMaterial, GameRules.GetStatus(knVsK));
        Assert.Equal(GameStatus.InProgress, GameRules.GetStatus(kpVsK));
    }
}
