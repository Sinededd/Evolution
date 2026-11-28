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

    public override Task OnDisconnectedAsync(Exception? exception) =>
        lobby.DisconnectAsync(Context.ConnectionId);
}
