using BenchmarkDotNet.Attributes;
using ChessArena.Domain;

namespace ChessArena.Benchmarks;

// Search hot path: leaf evaluation and cold-transposition-table fixed-depth searches.
// Each search clears the 4 MiB TT inside the benchmark body so every invocation (even when
// BDN runs multiple invokes per iteration) searches from scratch rather than replaying a warm TT.
[MemoryDiagnoser]
public class EngineBenchmarks
{
    private const string KiwipeteFen =
        "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1";

    // Dense middlegame with all pieces still on the board (more work per Evaluate call).
    private const string MiddlegameFen =
        "r1bq1rk1/pp2bppp/2n1pn2/2pp4/3P1B2/2PBPN2/PP1N1PPP/R2Q1RK1 w - - 0 1";

    // Tactical rook + pawn endgame (Perft Position 3) with promotion threats and open lines.
    private const string EndgameFen =
        "8/2p5/3p4/KP5r/1R3p1k/8/4P1P1/8 w - - 0 1";

    private Board _kiwipete = null!;
    private Board _middlegame = null!;
    private Board _startPos = null!;
    private Board _endgame = null!;
    private BuiltInEnginePlayer _engine = null!;

    [GlobalSetup]
    public void Setup()
    {
        _kiwipete = Board.FromFen(KiwipeteFen);
        _middlegame = Board.FromFen(MiddlegameFen);
        _startPos = Board.FromFen();
        _endgame = Board.FromFen(EndgameFen);
        _engine = new BuiltInEnginePlayer(maxDepth: 8);
    }

    [Benchmark(OperationsPerInvoke = 1024)]
    public int Evaluate_Kiwipete()
    {
        int acc = 0;
        for (int i = 0; i < 1024; i++)
            acc += Evaluator.Evaluate(_kiwipete);
        return acc;
    }

    [Benchmark(OperationsPerInvoke = 1024)]
    public int Evaluate_Middlegame()
    {
        int acc = 0;
        for (int i = 0; i < 1024; i++)
            acc += Evaluator.Evaluate(_middlegame);
        return acc;
    }

    [Benchmark]
    public int Search_Depth4_Kiwipete()
    {
        _engine.ResetTranspositionTable();
        return _engine.SearchBestMove(_kiwipete, maxDepth: 4).Raw;
    }

    [Benchmark]
    public int Search_Depth5_StartPos()
    {
        _engine.ResetTranspositionTable();
        return _engine.SearchBestMove(_startPos, maxDepth: 5).Raw;
    }

    [Benchmark]
    public int Search_Depth4_Middlegame()
    {
        _engine.ResetTranspositionTable();
        return _engine.SearchBestMove(_middlegame, maxDepth: 4).Raw;
    }

    [Benchmark]
    public int Search_Depth5_Endgame()
    {
        _engine.ResetTranspositionTable();
        return _engine.SearchBestMove(_endgame, maxDepth: 5).Raw;
    }
}
