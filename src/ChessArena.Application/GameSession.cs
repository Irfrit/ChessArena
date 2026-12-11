namespace ChessArena.Application;

using System.Diagnostics;
using System.Runtime.InteropServices;
using ChessArena.Domain;

public readonly record struct MovePlayedEvent(
    Guid GameId,
    Move Move,
    Color Side,
    TimeSpan WhiteRemaining,
    TimeSpan BlackRemaining,
    int Ply
);

// Runs a match between any two IMoveProvider implementations (built-in engine, Docker bot, or human).
// Enforces clocks with Stopwatch, rejects illegal bot moves, and notifies SignalR/tests via events.
public sealed class GameSession
{
    private IMoveProvider _white;
    private IMoveProvider _black;
    private List<Move> _moves = [];
    private List<ulong> _history = [];

    public Guid Id { get; }
    public Board Board { get; }
    public TimeControl TimeControl { get; }
    public TimeSpan WhiteRemaining { get; private set; }
    public TimeSpan BlackRemaining { get; private set; }
    public GameStatus Status { get; private set; } = GameStatus.InProgress;

    public IReadOnlyList<Move> Moves => _moves;

    public event Action<MovePlayedEvent>? MovePlayed;
    public event Action<Guid, GameStatus>? GameEnded;

    public GameSession(
        IMoveProvider white,
        IMoveProvider black,
        TimeControl timecontrol,
        Board? initialBoard = null,
        Guid? id = null
    )
    {
        _white = white;
        _black = black;

        TimeControl = timecontrol;

        WhiteRemaining = timecontrol.InitialTime;
        BlackRemaining = timecontrol.InitialTime;

        Board = initialBoard ?? Board.FromFen();
        Id = id ?? Guid.NewGuid();
        _history.Add(Board.Hash);
    }

    private GameStatus EndGame(GameStatus finalStatus)
    {
        Status = finalStatus;
        GameEnded?.Invoke(Id, finalStatus);
        return finalStatus;
    }

    public async Task<GameStatus> RunAsync(CancellationToken ct = default)
    {
        while (Status == GameStatus.InProgress)
        {
            ct.ThrowIfCancellationRequested();

            Color side = Board.SideToMove;
            IMoveProvider provider = side == Color.White ? _white : _black;
            TimeSpan remaining = side == Color.White ? WhiteRemaining : BlackRemaining;

            if (remaining <= TimeSpan.Zero)
            {
                return (
                    EndGame(
                        side == Color.White
                            ? GameStatus.BlackWinsByTimeout
                            : GameStatus.WhiteWinsByTimeout
                    )
                );
            }

            // Linked CTS cancels if either the server shuts down (ct) or this player's clock runs out.
            using var moveCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            moveCts.CancelAfter(remaining);

            long startTicks = Stopwatch.GetTimestamp();

            Move move;
            try
            {
                move = await provider.GetBestMoveAsync(
                    Board,
                    _history.ToArray(),
                    remaining,
                    TimeControl.Increment,
                    moveCts.Token
                );
            }
            // Only flag on time if the clock expired -- let server-shutdown cancellation bubble up.
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                SetRemaining(side, TimeSpan.Zero);
                return EndGame(
                    side == Color.White
                        ? GameStatus.BlackWinsByTimeout
                        : GameStatus.WhiteWinsByTimeout
                );
            }

            TimeSpan afterMove = remaining - Stopwatch.GetElapsedTime(startTicks);
            if (afterMove <= TimeSpan.Zero)
            {
                SetRemaining(side, TimeSpan.Zero);
                return EndGame(
                    side == Color.White
                        ? GameStatus.BlackWinsByTimeout
                        : GameStatus.WhiteWinsByTimeout
                );
            }

            // Kept in a non-async helper because stackalloc Span<Move> can't cross an await boundary.
            if (!IsLegalMove(move) || !Board.MakeMove(move, out _))
            {
                return EndGame(
                    side == Color.White
                        ? GameStatus.BlackWinsByIllegalMove
                        : GameStatus.WhiteWinsByIllegalMove
                );
            }

            SetRemaining(side, afterMove + TimeControl.Increment);
            _moves.Add(move);
            _history.Add(Board.Hash);

            MovePlayed?.Invoke(
                new MovePlayedEvent(Id, move, side, WhiteRemaining, BlackRemaining, _moves.Count)
            );

            Status = GameRules.GetStatus(Board, CollectionsMarshal.AsSpan(_history));
        }

        return EndGame(Status);
    }

    private void SetRemaining(Color side, TimeSpan value)
    {
        if (side == Color.White)
        {
            WhiteRemaining = value;
        }
        else
        {
            BlackRemaining = value;
        }
    }

    private bool IsLegalMove(Move candidate)
    {
        Span<Move> legal = stackalloc Move[256];
        int count = GameRules.GenerateLegalMoves(Board, legal);
        for (int i = 0; i < count; i++)
        {
            if (legal[i].Raw == candidate.Raw)
                return true;
        }
        return false;
    }
}
