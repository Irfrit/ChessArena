namespace ChessArena.Application;

using System.Diagnostics;
using ChessArena.Domain;

public readonly record struct MovePlayedEvent(
    Guid GameId,
    Move Move,
    Color Side,
    TimeSpan WhiteRemaining,
    TimeSpan BlackRemaining,
    int Ply,
    string San = ""
);

// Runs a match between any two IMoveProvider implementations (built-in engine, Docker bot, or human).
// Enforces clocks with Stopwatch, rejects illegal bot moves, and notifies SignalR/tests via events.
public sealed class GameSession
{
    private readonly IMoveProvider _white;
    private readonly IMoveProvider _black;
    private readonly List<Move> _moves = [];

    private readonly List<string> _sans = [];
    private readonly Move[] _legalMoves = new Move[256];
    private int _legalMoveCount = -1;

    // Flat history buffer: providers get a ReadOnlyMemory view without a per-turn ToArray copy.
    private ulong[] _history = new ulong[256];
    private int _historyCount;

    public Guid Id { get; }
    public Board Board { get; }
    public TimeControl TimeControl { get; }
    public TimeSpan WhiteRemaining { get; private set; }
    public TimeSpan BlackRemaining { get; private set; }
    public GameStatus Status { get; private set; } = GameStatus.InProgress;

    private DateTimeOffset _turnStartedAt = DateTimeOffset.UtcNow;
    private TimeSpan _turnBaseWhite;
    private TimeSpan _turnBaseBlack;
    private volatile bool _started;

    private readonly object _turnGate = new();
    private TaskCompletionSource? _turnWaiter;

    // Remaining time as of *now*: the side to move ticks down from its base at turn start,
    // and clocks stay frozen until the ready handshake completes.

    public TimeSpan WhiteRemainingNow =>
        _started && Board.SideToMove == Color.White && Status == GameStatus.InProgress
            ? MaxZero(_turnBaseWhite - (DateTimeOffset.UtcNow - _turnStartedAt))
            : WhiteRemaining;

    public TimeSpan BlackRemainingNow =>
        _started && Board.SideToMove == Color.Black && Status == GameStatus.InProgress
            ? MaxZero(_turnBaseBlack - (DateTimeOffset.UtcNow - _turnStartedAt))
            : BlackRemaining;

    private static TimeSpan MaxZero(TimeSpan t) => t < TimeSpan.Zero ? TimeSpan.Zero : t;

    public IReadOnlyList<Move> Moves => _moves;

    public IReadOnlyList<string> MovesSan => _sans;

    // Legal moves for the current position, computed once per move and reused by snapshots.
    // Callers must hold BoardLock.
    public ReadOnlySpan<Move> CurrentLegalMoves
    {
        get
        {
            if (_legalMoveCount < 0)
                _legalMoveCount = GameRules.GenerateLegalMoves(Board, _legalMoves);
            return _legalMoves.AsSpan(0, _legalMoveCount);
        }
    }

    public object BoardLock { get; } = new();

    public event Func<MovePlayedEvent, Task>? MovePlayed;
    public event Action<Guid, GameStatus>? GameEnded;

    // Fired once the handshake gate passes (all humans joined) — clocks start now.
    public event Action? Started;

    public GameSession(
        IMoveProvider white,
        IMoveProvider black,
        TimeControl timecontrol,
        Board? initialBoard = null,
        Guid? id = null,
        IReadOnlyList<Move>? priorMoves = null
    )
    {
        _white = white;
        _black = black;

        TimeControl = timecontrol;

        WhiteRemaining = timecontrol.InitialTime;
        BlackRemaining = timecontrol.InitialTime;

        _turnBaseWhite = WhiteRemaining;
        _turnBaseBlack = BlackRemaining;

        Board = initialBoard ?? Board.FromFen();
        Id = id ?? Guid.NewGuid();
        _history[0] = Board.Hash;
        _historyCount = 1;

        if (priorMoves is { Count: > 0 })
            ReplayPriorMoves(priorMoves);
    }

    private void ReplayPriorMoves(IReadOnlyList<Move> priorMoves)
    {
        Span<Move> legal = stackalloc Move[256];
        Span<Move> replies = stackalloc Move[256];
        foreach (Move move in priorMoves)
        {
            int legalCount = GameRules.GenerateLegalMoves(Board, legal);
            string san = SanNotation.FormatWithoutSuffix(Board, move, legal[..legalCount]);
            if (!Board.MakeMove(move, out UndoState undo))
                throw new ArgumentException($"Stored move {move.Raw} is illegal in the recovered position.");

            int replyCount = GameRules.GenerateLegalMoves(Board, replies);
            if (GameRules.IsInCheck(Board, Board.SideToMove))
                san += replyCount == 0 ? "#" : "+";

            _moves.Add(move);
            _sans.Add(san);
            _undoStack.Add(undo);
            PushHistory(Board.Hash);
            Status = GameRules.GetStatus(
                Board,
                _history.AsSpan(0, _historyCount),
                replies[..replyCount]
            );
            if (Status != GameStatus.InProgress)
                break;
        }
    }

    // Completes when the turn flips to `side` (or immediately if it's already their turn).
    // Used by GameHub.SubmitMove to await the post-move board instead of polling.
    public Task WaitForTurnAsync(Color side, CancellationToken ct)
    {
        lock (_turnGate)
        {
            if (Board.SideToMove == side)
                return Task.CompletedTask;
            _turnWaiter ??= new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            return _turnWaiter.Task.WaitAsync(ct);
        }
    }

    private void PulseTurnWaiters()
    {
        TaskCompletionSource? waiter;
        lock (_turnGate)
        {
            waiter = _turnWaiter;
            _turnWaiter = null;
        }
        waiter?.TrySetResult();
    }

    private void CancelInterrupt()
    {
        try
        {
            _interruptCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Iteration already ended and disposed its CTS; the pending flag
            // is picked up by the top-of-loop check instead.
        }
    }

    private GameStatus EndGame(GameStatus finalStatus)
    {
        Status = finalStatus;
        PulseTurnWaiters();
        GameEnded?.Invoke(Id, finalStatus);
        return finalStatus;
    }

    public async Task<GameStatus> RunAsync(CancellationToken ct = default)
    {
        if (Status != GameStatus.InProgress)
            return EndGame(Status);

        // Handshake: clocks must not start until every human player has joined.
        // (Bots are ready instantly — they skip the wait.)
        foreach (var (provider, side) in new[] { (_white, Color.White), (_black, Color.Black) })
        {
            if (provider is not HumanMoveProvider human)
                continue;

            using var readyCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            readyCts.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                await human.WaitReadyAsync(readyCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return EndGame(
                    side == Color.White
                        ? GameStatus.BlackWinsByTimeout
                        : GameStatus.WhiteWinsByTimeout
                );
            }
        }

        _turnBaseWhite = WhiteRemaining;
        _turnBaseBlack = BlackRemaining;
        _turnStartedAt = DateTimeOffset.UtcNow;
        _started = true;
        Started?.Invoke();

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

            _turnBaseWhite = WhiteRemaining;
            _turnBaseBlack = BlackRemaining;
            _turnStartedAt = DateTimeOffset.UtcNow;

            if (HasPendingEndAction())
                return EndGame(PendingEndStatus());
            if (HasPendingTakeback())
            {
                UndoLastPair();
                if (TakenBack is not null)
                    await TakenBack();
                continue;
            }
            // Linked CTS cancels if either the server shuts down (ct) or this player's clock runs out.
            using var moveCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            moveCts.CancelAfter(remaining);
            _interruptCts = moveCts;

            long startTicks = Stopwatch.GetTimestamp();

            Move move;
            try
            {
                move = await provider.GetBestMoveAsync(
                    Board,
                    _history.AsMemory(0, _historyCount),
                    remaining,
                    TimeControl.Increment,
                    moveCts.Token
                );
            }
            catch (OperationCanceledException) when (HasPendingTakeback())
            {
                UndoLastPair();
                if (TakenBack is not null)
                    await TakenBack();
                continue;
            }
            catch (OperationCanceledException) when (HasPendingEndAction())
            {
                return EndGame(PendingEndStatus());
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

            // Board mutation section (legal check + SAN + make + status) is serialized against
            // hub-side parsing, and shares one legal-move list for SAN and end-of-game rules.
            AppliedMoveResult result;
            lock (BoardLock)
            {
                result = ApplyMove(move);
            }

            if (!result.Legal || !result.Applied)
            {
                return EndGame(
                    side == Color.White
                        ? GameStatus.BlackWinsByIllegalMove
                        : GameStatus.WhiteWinsByIllegalMove
                );
            }

            SetRemaining(side, afterMove + TimeControl.Increment);
            _moves.Add(move);
            _sans.Add(result.San);
            _undoStack.Add(result.Undo);
            Status = result.Status;
            lock (_actionGate)
            {
                _drawOfferBy = null; // any played move lapses a pending draw offer
                _takebackBy = null; // any played move lapses a pending takeback offer
                _takebackAccepted = false; // any played move lapses a pending takeback acceptance
            }

            if (MovePlayed is not null)
                await MovePlayed(
                    new MovePlayedEvent(
                        Id,
                        move,
                        side,
                        WhiteRemaining,
                        BlackRemaining,
                        _moves.Count,
                        result.San
                    )
                );

            PulseTurnWaiters();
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

    private readonly record struct AppliedMoveResult(
        bool Legal,
        bool Applied,
        string San,
        UndoState Undo,
        GameStatus Status
    );

    // Runs under BoardLock. One legal-move generation validates the move and feeds SAN
    // disambiguation; a second, for the opponent's reply, classifies mate/stalemate/draws.
    // Doing all of it here also keeps make/unmake off the board while hub threads may read it.
    private AppliedMoveResult ApplyMove(Move move)
    {
        Span<Move> legal = stackalloc Move[256];
        int legalCount = GameRules.GenerateLegalMoves(Board, legal);

        bool isLegal = false;
        for (int i = 0; i < legalCount; i++)
        {
            if (legal[i].Raw == move.Raw)
            {
                isLegal = true;
                break;
            }
        }

        if (!isLegal)
            return new AppliedMoveResult(false, false, "", default, GameStatus.InProgress);

        string san = SanNotation.FormatWithoutSuffix(Board, move, legal[..legalCount]);

        if (!Board.MakeMove(move, out UndoState undo))
        {
            _legalMoveCount = -1;
            return new AppliedMoveResult(true, false, san, default, GameStatus.InProgress);
        }

        PushHistory(Board.Hash);

        Span<Move> reply = stackalloc Move[256];
        int replyCount = GameRules.GenerateLegalMoves(Board, reply);
        reply[..replyCount].CopyTo(_legalMoves);
        _legalMoveCount = replyCount;
        if (GameRules.IsInCheck(Board, Board.SideToMove))
            san += replyCount == 0 ? "#" : "+";

        GameStatus status = GameRules.GetStatus(
            Board,
            _history.AsSpan(0, _historyCount),
            reply[..replyCount]
        );

        return new AppliedMoveResult(true, true, san, undo, status);
    }

    private void PushHistory(ulong hash)
    {
        if (_historyCount == _history.Length)
            Array.Resize(ref _history, _history.Length * 2);
        _history[_historyCount++] = hash;
    }

    private readonly object _actionGate = new();
    private Color? _resignBy;
    private Color? _drawOfferBy;
    private bool _drawAccepted;
    private CancellationTokenSource? _interruptCts;

    public Color? DrawOfferBy
    {
        get
        {
            lock (_actionGate)
            {
                return _drawOfferBy;
            }
        }
    }

    public Color? TakebackBy
    {
        get
        {
            lock (_actionGate)
            {
                return _takebackBy;
            }
        }
    }

    public bool TryResign(Color side)
    {
        lock (_actionGate)
        {
            if (Status != GameStatus.InProgress || _resignBy is not null)
                return false;
            _resignBy = side;
        }
        PulseTurnWaiters();
        CancelInterrupt();
        return true;
    }

    public bool TryOfferDraw(Color side)
    {
        lock (_actionGate)
        {
            if (
                Status != GameStatus.InProgress
                || Board.SideToMove != side
                || _drawOfferBy is not null
            )
                return false;
            _drawOfferBy = side;
        }
        return true;
    }

    public bool TryAcceptDraw(Color side)
    {
        lock (_actionGate)
        {
            if (Status != GameStatus.InProgress || _drawOfferBy is null || _drawOfferBy == side)
                return false;
            _drawAccepted = true;
        }
        CancelInterrupt();
        PulseTurnWaiters();
        return true;
    }

    public bool TryDeclineDraw(Color side)
    {
        lock (_actionGate)
        {
            if (_drawOfferBy is null || _drawOfferBy == side)
                return false;
            _drawOfferBy = null;
        }
        return true;
    }

    public bool TryOfferTakeback(Color side)
    {
        lock (_actionGate)
        {
            if (Status != GameStatus.InProgress || _moves.Count == 0 || _takebackBy is not null)
                return false;
            Color lastMover = _moves.Count % 2 == 1 ? Color.White : Color.Black;
            bool offererJustMoved = lastMover == side;
            bool offererToMoveWithReply = Board.SideToMove == side && _moves.Count >= 2;
            if (!offererJustMoved && !offererToMoveWithReply)
                return false;
            _takebackBy = side;
            return true;
        }
    }

    public bool TryAcceptTakeback(Color side)
    {
        lock (_actionGate)
        {
            if (Status != GameStatus.InProgress || _takebackBy is null || _takebackBy == side)
                return false;
            _takebackAccepted = true;
        }
        CancelInterrupt();
        PulseTurnWaiters();
        return true;
    }

    public bool TryDeclineTakeback(Color side)
    {
        lock (_actionGate)
        {
            if (_takebackBy is null || _takebackBy == side)
                return false;
            _takebackBy = null;
        }
        return true;
    }

    private bool HasPendingTakeback()
    {
        lock (_actionGate)
        {
            return _takebackAccepted && _takebackBy is not null;
        }
    }

    private void UndoLastPair()
    {
        Color requester;
        lock (_actionGate)
        {
            if (_takebackBy is not Color r)
            {
                _takebackAccepted = false;
                return;
            }
            requester = r;
        }

        lock (BoardLock)
        {
            Color lastMover = _moves.Count % 2 == 1 ? Color.White : Color.Black;
            int target = Math.Max(0, lastMover == requester ? _moves.Count - 1 : _moves.Count - 2);
            while (_moves.Count > target)
            {
                var mv = _moves[^1];
                Board.UnmakeMove(mv, _undoStack[^1]);
                _moves.RemoveAt(_moves.Count - 1);
                _sans.RemoveAt(_sans.Count - 1);
                _undoStack.RemoveAt(_undoStack.Count - 1);
                _historyCount--;
            }
            _legalMoveCount = -1;
        }

        lock (_actionGate)
        {
            _takebackBy = null;
            _takebackAccepted = false;
            _drawOfferBy = null;
        }

        (_white as HumanMoveProvider)?.ClearBufferedMove();
        (_black as HumanMoveProvider)?.ClearBufferedMove();

        _turnBaseWhite = WhiteRemaining;
        _turnBaseBlack = BlackRemaining;
        _turnStartedAt = DateTimeOffset.UtcNow;

        PulseTurnWaiters();
    }

    private bool HasPendingEndAction()
    {
        lock (_actionGate)
        {
            return _resignBy is not null || _drawAccepted;
        }
    }

    private GameStatus PendingEndStatus()
    {
        lock (_actionGate)
        {
            return _drawAccepted ? GameStatus.DrawByAgreement
                : _resignBy == Color.White ? GameStatus.BlackWinsByResignation
                : GameStatus.WhiteWinsByResignation;
        }
    }

    private List<UndoState> _undoStack = new();

    private Color? _takebackBy;
    private bool _takebackAccepted;

    public event Func<Task>? TakenBack;
}
