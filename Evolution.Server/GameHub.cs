using Evolution.Shared;
using Microsoft.AspNetCore.SignalR;

namespace Evolution.Server;

public sealed class GameHub(LobbyService lobby) : Hub<IGameClientEvents>, IMatchHub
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
        lobby.PlayAsync(Context.ConnectionId, (match, playerId, _) => match.PlaceModification(playerId, request),
            Context.ConnectionAborted);

    public Task<GameCommandResult> SelectAttack(SelectAttackRequest request) =>
        lobby.PlayAsync(Context.ConnectionId, (match, playerId, _) => match.SelectAttack(playerId, request),
            Context.ConnectionAborted);

    public Task<GameCommandResult> ConfirmTurn(ConfirmTurnRequest request) =>
        lobby.PlayAsync(Context.ConnectionId, (match, playerId, now) => match.ConfirmTurn(playerId, request, now),
            Context.ConnectionAborted);

    public Task<GameCommandResult> Hibernate(HibernateRequest request) =>
        lobby.PlayAsync(Context.ConnectionId, (match, playerId, _) => match.Hibernate(playerId, request),
            Context.ConnectionAborted);

    public Task<GameCommandResult> AllocateFood(AllocateFoodRequest request) =>
        lobby.PlayAsync(Context.ConnectionId, (match, playerId, now) => match.AllocateFood(playerId, request, now),
            Context.ConnectionAborted);

    public Task<GameCommandResult> ConfirmFeeding(ConfirmFeedingRequest request) =>
        lobby.PlayAsync(Context.ConnectionId, (match, playerId, now) => match.ConfirmFeeding(playerId, request, now),
            Context.ConnectionAborted);

    public Task<ResumeMatchResult> ResumeMatch(ResumeMatchRequest request) =>
        lobby.ResumeAsync(Context.ConnectionId, request, Context.ConnectionAborted);

    public override Task OnDisconnectedAsync(Exception? exception) =>
        lobby.DisconnectAsync(Context.ConnectionId);
}
