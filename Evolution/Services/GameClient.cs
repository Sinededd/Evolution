using System.Diagnostics;
using System.Net.WebSockets;
using System.Text.Json;
using Evolution.Shared;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.JSInterop;

namespace Evolution.Services;

public enum MatchConnectionStatus
{
    Disconnected,
    Connected,
    Reconnecting,
    ReservationLost
}

public sealed class GameClient : IMatchHub, IAsyncDisposable
{
    private const string SessionKey = "evolution.match";
    private static readonly TimeSpan ReservationWindow = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(1);

    private readonly HubConnection connection;
    private readonly IJSRuntime storage;
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim membershipGate = new(1, 1);
    private ResumeMatchRequest? seat;
    private LobbySnapshot? pendingLobby;
    private (MatchSnapshot Snapshot, long ReceivedAt)? pendingMatch;
    private TraySnapshot? pendingTray;
    private bool enteringRoom;
    private bool disposed;
    private long matchReceivedAt;
    private long reconnectStartedAt;

    public GameClient(Uri hubAddress, IJSRuntime storage)
    {
        this.storage = storage;
        connection = new HubConnectionBuilder().WithUrl(hubAddress).Build();
        connection.On<LobbySnapshot>(nameof(IGameClientEvents.LobbyUpdated), ReceiveLobbyUpdate);
        connection.On<MatchSnapshot>(nameof(IGameClientEvents.MatchUpdated), ReceiveMatch);
        connection.On<TraySnapshot>(nameof(IGameClientEvents.TrayUpdated), ReceiveTray);
        connection.Closed += OnConnectionClosed;
    }

    public LobbySnapshot? Lobby { get; private set; }
    public Guid? PlayerId => seat?.PlayerId;
    public MatchSnapshot? Match { get; private set; }
    public TraySnapshot? Tray { get; private set; }
    public MatchConnectionStatus Status { get; private set; }
    public ResumeError? LastResumeError { get; private set; }
    public bool CanSendCommands => Status == MatchConnectionStatus.Connected && connection.State == HubConnectionState.Connected;
    public TimeSpan TimeUntilDeadline => Match?.DeadlineUtc is { } deadline
        ? NonNegative(deadline - Match.ServerNowUtc - Stopwatch.GetElapsedTime(matchReceivedAt))
        : TimeSpan.Zero;
    public TimeSpan ReconnectTimeRemaining => Status == MatchConnectionStatus.Reconnecting
        ? NonNegative(ReservationWindow - Stopwatch.GetElapsedTime(reconnectStartedAt))
        : TimeSpan.Zero;

    public event Action? LobbyUpdated;
    public event Action? MatchChanged;

    public Task<GameCommandResult> StartMatch() => Send(nameof(IGameHub.StartMatch), []);
    public Task<GameCommandResult> PlaceModification(PlaceModificationRequest request) =>
        Send(nameof(IGameHub.PlaceModification), [request]);
    public Task<GameCommandResult> SelectAttack(SelectAttackRequest request) =>
        Send(nameof(IGameHub.SelectAttack), [request]);
    public Task<GameCommandResult> ConfirmTurn(ConfirmTurnRequest request) =>
        Send(nameof(IGameHub.ConfirmTurn), [request]);
    public Task<GameCommandResult> Hibernate(HibernateRequest request) =>
        Send(nameof(IMatchHub.Hibernate), [request]);
    public Task<GameCommandResult> AllocateFood(AllocateFoodRequest request) =>
        Send(nameof(IMatchHub.AllocateFood), [request]);
    public Task<GameCommandResult> ConfirmFeeding(ConfirmFeedingRequest request) =>
        Send(nameof(IMatchHub.ConfirmFeeding), [request]);

    public Task<LobbyResult> CreateRoom(CreateRoomRequest request) => EnterRoom(nameof(IGameHub.CreateRoom), request);
    public Task<LobbyResult> JoinRoom(JoinRoomRequest request) => EnterRoom(nameof(IGameHub.JoinRoom), request);

    public async Task<ResumeMatchResult> ResumeMatch(ResumeMatchRequest request)
    {
        await membershipGate.WaitAsync(lifetime.Token);
        try
        {
            if (seat is not null && seat != request)
                return new(null, null, null, ResumeError.AlreadyInRoom);

            if (CanSendCommands)
                return new(null, null, null, ResumeError.AlreadyInRoom);

            seat = request;
            return await RecoverAsync();
        }
        finally
        {
            membershipGate.Release();
        }
    }

    public async Task RestoreSessionAsync()
    {
        if (seat is not null || disposed)
            return;

        try
        {
            var json = await storage.InvokeAsync<string?>("sessionStorage.getItem", lifetime.Token, SessionKey);
            if (json is not null && JsonSerializer.Deserialize<ResumeMatchRequest>(json) is { } request)
                await ResumeMatch(request);
        }
        catch (JSException)
        {
            // The connection can still be recovered within the lifetime of the tab.
        }
        catch (JsonException)
        {
            await StoreSessionAsync(null);
        }
        catch (OperationCanceledException) when (disposed)
        {
        }
    }

    public async Task LeaveFinishedMatchAsync()
    {
        await membershipGate.WaitAsync(lifetime.Token);
        try
        {
            if (Match?.Phase != MatchPhase.Finished)
                return;

            ClearMembership(MatchConnectionStatus.Disconnected);
            await StoreSessionAsync(null);
            await connection.StopAsync(lifetime.Token);
        }
        finally
        {
            membershipGate.Release();
        }
    }

    private Task<GameCommandResult> Send(string method, object?[] args) => CanSendCommands
        ? connection.InvokeCoreAsync<GameCommandResult>(method, args, lifetime.Token)
        : Task.FromResult(new GameCommandResult(GameError.NotInRoom));

    private async Task<LobbyResult> EnterRoom(string method, object request)
    {
        await membershipGate.WaitAsync(lifetime.Token);
        try
        {
            if (seat is not null)
                return new(null, null, LobbyError.AlreadyInRoom);

            enteringRoom = true;
            ResetPending();
            await EnsureConnectedAsync(lifetime.Token);
            var result = await connection.InvokeAsync<LobbyResult>(method, request, lifetime.Token);
            if (result is { Lobby: { } lobby, PlayerId: Guid playerId, ResumeToken: { } token })
            {
                seat = new ResumeMatchRequest(lobby.RoomCode, playerId, token);
                Status = MatchConnectionStatus.Connected;
                LastResumeError = null;
                Lobby = pendingLobby?.RoomCode == lobby.RoomCode ? pendingLobby : lobby;
                TryPublishMatch();
                LobbyUpdated?.Invoke();
                MatchChanged?.Invoke();
                await StoreSessionAsync(seat);
            }

            return result;
        }
        finally
        {
            enteringRoom = false;
            membershipGate.Release();
            if (seat is not null && Status == MatchConnectionStatus.Connected &&
                connection.State == HubConnectionState.Disconnected)
            {
                _ = OnConnectionClosed(null);
            }
        }
    }

    private async Task OnConnectionClosed(Exception? _)
    {
        if (disposed || seat is null || Status != MatchConnectionStatus.Connected)
            return;

        StartRecovery();
        try
        {
            await membershipGate.WaitAsync(lifetime.Token);
            try
            {
                await RecoverAsync();
            }
            finally
            {
                membershipGate.Release();
            }
        }
        catch (OperationCanceledException) when (disposed)
        {
        }
    }

    // Only the membership gate holder may start a transport or attach it to a seat.
    private async Task<ResumeMatchResult> RecoverAsync()
    {
        if (seat is not { } reservation)
            return new(null, null, null, ResumeError.InvalidCredentials);

        if (Status != MatchConnectionStatus.Reconnecting)
            StartRecovery();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(ReconnectTimeRemaining);
        var token = timeout.Token;
        ResumeMatchResult? response = null;
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await EnsureConnectedAsync(token);
                    response = await connection.InvokeAsync<ResumeMatchResult>(nameof(IMatchHub.ResumeMatch), reservation, token);
                    if (response is { Error: null, Lobby: { } lobby, Match: { } match, Tray: { } tray } &&
                        lobby.RoomCode == reservation.RoomCode && match.RoomCode == reservation.RoomCode &&
                        tray.RoomCode == reservation.RoomCode && tray.PlayerId == reservation.PlayerId &&
                        match.Revision == tray.Revision)
                    {
                        Lobby = lobby;
                        Status = MatchConnectionStatus.Connected;
                        ReceiveMatch(match);
                        ReceiveTray(tray);
                        await StoreSessionAsync(reservation);
                        LobbyUpdated?.Invoke();
                        MatchChanged?.Invoke();
                        return response;
                    }

                    if (response.Error is not ResumeError.SeatInUse)
                        break;
                }
                catch (Exception exception) when (exception is HttpRequestException or IOException or
                                                   WebSocketException or AggregateException or InvalidOperationException or HubException)
                {
                    // A transport failure can be retried while the seat remains reserved.
                }

                await Task.Delay(RetryInterval, token);
            }
        }
        catch (OperationCanceledException) when (!disposed)
        {
        }

        if (disposed)
            throw new OperationCanceledException(lifetime.Token);

        LastResumeError = response?.Error == ResumeError.SeatInUse ? null : response?.Error;
        ClearMembership(MatchConnectionStatus.ReservationLost);
        await StoreSessionAsync(null);
        return new(null, null, null, LastResumeError ?? ResumeError.ReservationExpired);
    }

    private void ClearMembership(MatchConnectionStatus status)
    {
        Status = status;
        seat = null;
        Lobby = null;
        Match = null;
        Tray = null;
        ResetPending();
        LobbyUpdated?.Invoke();
        MatchChanged?.Invoke();
    }

    private void StartRecovery()
    {
        ResetPending();
        reconnectStartedAt = Stopwatch.GetTimestamp();
        Status = MatchConnectionStatus.Reconnecting;
        LastResumeError = null;
        MatchChanged?.Invoke();
    }

    private void ReceiveLobbyUpdate(LobbySnapshot snapshot)
    {
        if (!IsExpectedRoom(snapshot.RoomCode))
            return;

        pendingLobby = snapshot;
        if (seat?.RoomCode == snapshot.RoomCode && Status == MatchConnectionStatus.Connected)
        {
            Lobby = snapshot;
            LobbyUpdated?.Invoke();
        }
    }

    private void ReceiveMatch(MatchSnapshot snapshot)
    {
        if (IsExpectedRoom(snapshot.RoomCode) && snapshot.Revision >= (pendingMatch?.Snapshot.Revision ?? 0))
        {
            pendingMatch = (snapshot, Stopwatch.GetTimestamp());
            TryPublishMatch();
        }
    }

    private void ReceiveTray(TraySnapshot snapshot)
    {
        if (IsExpectedRoom(snapshot.RoomCode) && (seat is null || snapshot.PlayerId == seat.PlayerId) &&
            snapshot.Revision >= (pendingTray?.Revision ?? 0))
        {
            pendingTray = snapshot;
            TryPublishMatch();
        }
    }

    private void TryPublishMatch()
    {
        if (Status != MatchConnectionStatus.Connected || seat is not { } player ||
            pendingMatch is not { } match || pendingTray is not { } tray ||
            match.Snapshot.RoomCode != player.RoomCode || tray.RoomCode != player.RoomCode ||
            tray.PlayerId != player.PlayerId || match.Snapshot.Revision != tray.Revision ||
            match.Snapshot.Revision <= (Match?.Revision ?? 0))
        {
            return;
        }

        Match = match.Snapshot;
        Tray = tray;
        matchReceivedAt = match.ReceivedAt;
        MatchChanged?.Invoke();
    }

    private bool IsExpectedRoom(string roomCode) => seat is { } player ? player.RoomCode == roomCode : enteringRoom;

    private void ResetPending()
    {
        pendingLobby = null;
        pendingMatch = null;
        pendingTray = null;
    }

    private Task EnsureConnectedAsync(CancellationToken token) => connection.State == HubConnectionState.Disconnected
        ? connection.StartAsync(token)
        : Task.CompletedTask;

    private async ValueTask StoreSessionAsync(ResumeMatchRequest? request)
    {
        try
        {
            if (request is null)
                await storage.InvokeVoidAsync("sessionStorage.removeItem", lifetime.Token, SessionKey);
            else
                await storage.InvokeVoidAsync("sessionStorage.setItem", lifetime.Token, SessionKey, JsonSerializer.Serialize(request));
        }
        catch (JSException)
        {
            // Reconnection remains available while the tab keeps its in-memory seat.
        }
    }

    private static TimeSpan NonNegative(TimeSpan duration) => duration > TimeSpan.Zero ? duration : TimeSpan.Zero;

    public async ValueTask DisposeAsync()
    {
        if (disposed)
            return;

        disposed = true;
        await lifetime.CancelAsync();
        await connection.DisposeAsync();
        await membershipGate.WaitAsync();
        membershipGate.Dispose();
        lifetime.Dispose();
    }
}
