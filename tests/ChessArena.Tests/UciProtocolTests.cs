namespace ChessArena.Tests;

using ChessArena.Domain;
using ChessArena.Infrastructure;

public class UciProtocolTests
{
    [Fact]
    public void ParseUci_ResolvesCastlingEnPassantPromotionsAndRejectsIllegal()
    {
        // Double pawn push from startpos
        var start = Board.FromFen();
        Move? e2e4 = UciProtocol.ParseUci("e2e4", start);
        Assert.NotNull(e2e4);
        Assert.Equal(MoveFlags.DoublePawnPush, e2e4.Value.Flags);
        Assert.Equal("e2e4", UciProtocol.ToUci(e2e4.Value));

        // Illegal teleport rejected
        Assert.Null(UciProtocol.ParseUci("e1e8", start));

        // Castling recovers KingCastle flag
        var kiwipete = Board.FromFen(
            "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1"
        );
        Move? castle = UciProtocol.ParseUci("e1g1", kiwipete);
        Assert.NotNull(castle);
        Assert.Equal(MoveFlags.KingCastle, castle.Value.Flags);

        // En passant recovers EnPassant flag
        var epBoard = Board.FromFen("8/8/8/3pP3/8/8/8/4K2k w - d6 0 1");
        Move? ep = UciProtocol.ParseUci("e5d6", epBoard);
        Assert.NotNull(ep);
        Assert.Equal(MoveFlags.EnPassant, ep.Value.Flags);

        // Promotion requires 5th char and recovers exact piece flag
        var promoBoard = Board.FromFen("1r5k/P7/8/8/8/8/8/4K3 w - - 0 1");
        Assert.Null(UciProtocol.ParseUci("a7b8", promoBoard));
        Move? promo = UciProtocol.ParseUci("a7b8q", promoBoard);
        Assert.NotNull(promo);
        Assert.Equal(MoveFlags.QueenPromoCapture, promo.Value.Flags);
        Assert.Equal("a7b8q", UciProtocol.ToUci(promo.Value));
    }

    [Fact]
    public void ParseUci_MalformedInputReturnsNull_InsteadOfThrowing()
    {
        var start = Board.FromFen();
        Assert.Null(UciProtocol.ParseUci("zzzz", start));
        Assert.Null(UciProtocol.ParseUci("e2e9", start));
        Assert.Null(UciProtocol.ParseUci("e2", start));
        Assert.Null(UciProtocol.ParseUci("e2e4q", start));
        Assert.Null(UciProtocol.ParseUci("e2e4zz", start));
        Assert.Equal(-1, UciProtocol.ParseSquare("z9"));
    }

    [Fact]
    public void ParseBestMoveLine_ExtractsMoveAndIgnoresInfoOrNone()
    {
        Assert.Null(UciProtocol.ParseBestMoveLine("info depth 12 score cp 35 pv e2e4 e7e5"));
        Assert.Null(UciProtocol.ParseBestMoveLine("bestmove (none)"));
        Assert.Null(UciProtocol.ParseBestMoveLine("bestmove 0000"));
        Assert.Equal("e2e4", UciProtocol.ParseBestMoveLine("bestmove e2e4 ponder e7e5"));
        Assert.Equal("e7e8q", UciProtocol.ParseBestMoveLine("  bestmove e7e8q  "));
    }

    [Fact]
    public async Task UciDockerBotPlayer_DrainsLargeStderrStream()
    {
        var psi = new System.Diagnostics.ProcessStartInfo("bash")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("head -c 200000 /dev/zero | tr '\\0' 'x' >&2");
        using var process = System.Diagnostics.Process.Start(psi)!;

        await UciDockerBotPlayer.DrainAsync(process.StandardError).WaitAsync(TimeSpan.FromSeconds(5));
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, process.ExitCode);
    }

    [Fact]
    public async Task DockerUciBotFactory_CreatesDisposablePlayer()
    {
        var factory = new DockerUciBotFactory();
        var provider = factory.Create("chessarena-bot:v1");

        var dockerBot = Assert.IsType<UciDockerBotPlayer>(provider);
        await dockerBot.DisposeAsync();
    }
}
