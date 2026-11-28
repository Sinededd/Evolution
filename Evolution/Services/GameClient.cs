using Evolution.Shared;
using Microsoft.AspNetCore.SignalR.Client;

namespace Evolution.Services;

public sealed class GameClient : IGameHub, IAsyncDisposable
{
    private readonly HubConnection connection;
    private readonly SemaphoreSlim connectionLock = new(1);
    private LobbySnapshot? latestUpdate;

    public GameClient(Uri hubAddress)
    {
        connection = new HubConnectionBuilder()
            .WithUrl(hubAddress)
            .Build();

        connection.On<LobbySnapshot>(
            nameof(IGameClientEvents.LobbyUpdated),
            ReceiveLobbyUpdate);
        connection.Closed += _ =>
        {
            latestUpdate = null;
            SetLobby(null);
            return Task.CompletedTask;
        };
    }

    public LobbySnapshot? Lobby { get; private set; }

    public event Action? LobbyUpdated;

    public Task<LobbyResult> CreateRoom(CreateRoomRequest request) =>
        EnterRoom(nameof(IGameHub.CreateRoom), request);

    public Task<LobbyResult> JoinRoom(JoinRoomRequest request) =>
        EnterRoom(nameof(IGameHub.JoinRoom), request);

    private async Task<LobbyResult> EnterRoom(string method, object request)
    {
        await EnsureConnectedAsync();
        var result = await connection.InvokeAsync<LobbyResult>(method, request);
        if (result.Lobby is { } lobby && connection.State == HubConnectionState.Connected)
            SetLobby(latestUpdate?.RoomCode == lobby.RoomCode ? latestUpdate : lobby);

        return result;
    }

    private void ReceiveLobbyUpdate(LobbySnapshot snapshot)
    {
        latestUpdate = snapshot;
        if (Lobby?.RoomCode == snapshot.RoomCode)
            SetLobby(snapshot);
    }

    private void SetLobby(LobbySnapshot? lobby)
    {
        Lobby = lobby;
        LobbyUpdated?.Invoke();
    }

    private async Task EnsureConnectedAsync()
    {
        await connectionLock.WaitAsync();
        try
        {
            if (connection.State == HubConnectionState.Disconnected)
                await connection.StartAsync();
        }
        finally
        {
            connectionLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await connection.DisposeAsync();
        connectionLock.Dispose();
    }
}
