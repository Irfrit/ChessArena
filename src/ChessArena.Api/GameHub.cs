namespace ChessArena.Api;

using Microsoft.AspNetCore.SignalR;

// SignalR rooms keyed by matchId so browsers only get MovePlayed/GameEnded events for matches they watch.
public sealed class GameHub : Hub
{
    public Task JoinMatch(Guid matchId) =>
        Groups.AddToGroupAsync(Context.ConnectionId, matchId.ToString());

    public Task LeaveMatch(Guid matchId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, matchId.ToString());
}
