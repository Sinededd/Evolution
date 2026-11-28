using Evolution.Shared;
using Microsoft.AspNetCore.SignalR;

namespace Evolution.Server;

public sealed class GameHub(LobbyService lobby) : Hub<IGameClientEvents>, IGameHub
{
    public Task<LobbyResult> CreateRoom(CreateRoomRequest request) =>
        lobby.EnterAsync(Context.ConnectionId, request?.PlayerName, roomCode: null,
            createRoom: true, Context.ConnectionAborted);

    public Task<LobbyResult> JoinRoom(JoinRoomRequest request) =>
        lobby.EnterAsync(Context.ConnectionId, request?.PlayerName, request?.RoomCode,
            createRoom: false, Context.ConnectionAborted);

    public Task<GameCommandResult> StartMatch() =>
        lobby.StartMatchAsync(Context.ConnectionId, Context.ConnectionAborted);

    public Task<GameCommandResult> PlaceModification(PlaceModificationRequest request) =>
        lobby.PlayAsync(Context.ConnectionId, (match, playerId) => match.PlaceModification(playerId, request),
            trayChanged: true, Context.ConnectionAborted);

    public Task<GameCommandResult> SelectAttack(SelectAttackRequest request) =>
        lobby.PlayAsync(Context.ConnectionId, (match, playerId) => match.SelectAttack(playerId, request),
            trayChanged: false, Context.ConnectionAborted);

    public Task<GameCommandResult> ConfirmTurn(ConfirmTurnRequest request) =>
        lobby.PlayAsync(Context.ConnectionId, (match, playerId) => match.ConfirmTurn(playerId, request),
            trayChanged: true, Context.ConnectionAborted);

    public override Task OnDisconnectedAsync(Exception? exception) =>
        lobby.DisconnectAsync(Context.ConnectionId);
}
