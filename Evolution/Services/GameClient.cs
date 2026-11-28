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
        connection.On<MatchSnapshot>(nameof(IGameClientEvents.MatchUpdated), match =>
        {
            if ((Lobby is null || match.RoomCode == Lobby.RoomCode) &&
                (Match is null || match.Revision >= Match.Revision))
            {
                Match = match;
                MatchChanged?.Invoke();
            }
        });
        connection.On<TraySnapshot>(nameof(IGameClientEvents.TrayUpdated), tray =>
        {
            if ((Lobby is null || tray.RoomCode == Lobby.RoomCode) &&
                (Tray is null || tray.Revision >= Tray.Revision))
            {
                Tray = tray;
                MatchChanged?.Invoke();
            }
        });
        connection.Closed += _ =>
        {
            latestUpdate = null;
            PlayerId = null;
            Match = null;
            Tray = null;
            SetLobby(null);
            MatchChanged?.Invoke();
            return Task.CompletedTask;
        };
    }

    public LobbySnapshot? Lobby { get; private set; }

    public Guid? PlayerId { get; private set; }
    public MatchSnapshot? Match { get; private set; }
    public TraySnapshot? Tray { get; private set; }

    public event Action? LobbyUpdated;
    public event Action? MatchChanged;

    public Task<GameCommandResult> StartMatch() =>
        connection.InvokeAsync<GameCommandResult>(nameof(IGameHub.StartMatch));

    public Task<GameCommandResult> PlaceModification(PlaceModificationRequest request) =>
        connection.InvokeAsync<GameCommandResult>(nameof(IGameHub.PlaceModification), request);

    public Task<GameCommandResult> SelectAttack(SelectAttackRequest request) =>
        connection.InvokeAsync<GameCommandResult>(nameof(IGameHub.SelectAttack), request);

    public Task<GameCommandResult> ConfirmTurn(ConfirmTurnRequest request) =>
        connection.InvokeAsync<GameCommandResult>(nameof(IGameHub.ConfirmTurn), request);

    public Task<LobbyResult> CreateRoom(CreateRoomRequest request) =>
        EnterRoom(nameof(IGameHub.CreateRoom), request);

    public Task<LobbyResult> JoinRoom(JoinRoomRequest request) =>
        EnterRoom(nameof(IGameHub.JoinRoom), request);

    private async Task<LobbyResult> EnterRoom(string method, object request)
    {
        await EnsureConnectedAsync();
        var result = await connection.InvokeAsync<LobbyResult>(method, request);
        if (result.Lobby is { } lobby && connection.State == HubConnectionState.Connected)
        {
            PlayerId = result.PlayerId;
            if (Match?.RoomCode != lobby.RoomCode)
                Match = null;
            if (Tray?.RoomCode != lobby.RoomCode)
                Tray = null;
            SetLobby(latestUpdate?.RoomCode == lobby.RoomCode ? latestUpdate : lobby);
            if (Match is not null)
                MatchChanged?.Invoke();
        }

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
