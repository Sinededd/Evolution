using System.Security.Cryptography;
using System.Text;
using Evolution.Shared;
using Microsoft.AspNetCore.SignalR;

namespace Evolution.Server;

public sealed class LobbyService(IHubContext<GameHub, IGameClientEvents> hubContext, TimeProvider clock,
    ILogger<LobbyService> logger)
{
    private const int MaxPlayers = 4;
    private const int TokenLength = 64;
    private readonly Dictionary<string, Room> rooms = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Membership> connections = new();

    // Enqueue in receipt order, including timer and disconnect work, before touching room state.
    private readonly object queueLock = new();
    private Task queueTail = Task.CompletedTask;

    public Task<LobbyResult> EnterAsync(string connectionId, string? playerName, string? roomCode,
        bool createRoom, CancellationToken cancellationToken) => Enqueue(async _ =>
    {
        if (string.IsNullOrWhiteSpace(playerName))
        {
            return new LobbyResult(null, null, LobbyError.InvalidPlayerName);
        }
        if (connections.ContainsKey(connectionId))
        {
            return new LobbyResult(null, null, LobbyError.AlreadyInRoom);
        }

        Room room;
        if (createRoom)
        {
            room = new Room(GenerateRoomCode());
        }
        else
        {
            if (roomCode is null || !rooms.TryGetValue(roomCode.Trim(), out var existingRoom))
            {
                return new LobbyResult(null, null, LobbyError.RoomNotFound);
            }
            if (existingRoom.Match is not null)
            {
                return new LobbyResult(null, null, LobbyError.MatchAlreadyStarted);
            }
            if (existingRoom.Seats.Count >= MaxPlayers)
            {
                return new LobbyResult(null, null, LobbyError.RoomFull);
            }

            room = existingRoom;
        }

        await hubContext.Groups.AddToGroupAsync(connectionId, room.Code, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        if (createRoom)
        {
            rooms.Add(room.Code, room);
        }

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(TokenLength / 2));
        var seat = new Seat(new LobbyPlayer(Guid.NewGuid(), playerName.Trim()), Hash(token), connectionId);
        room.Seats.Add(seat);
        connections.Add(connectionId, new Membership(room, seat));

        var snapshot = room.Snapshot();
        await hubContext.Clients.Group(room.Code).LobbyUpdated(snapshot);
        return new LobbyResult(snapshot, seat.Player.PlayerId, null) { ResumeToken = token };
    });

    public Task<GameCommandResult> StartMatchAsync(string connectionId, CancellationToken cancellationToken) =>
        Enqueue(async now =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!connections.TryGetValue(connectionId, out var membership))
            {
                return new GameCommandResult(GameError.NotInRoom);
            }

            var (room, seat) = membership;
            if (room.Seats[0] != seat)
            {
                return new GameCommandResult(GameError.NotRoomHost);
            }
            if (room.Match is not null)
            {
                return new GameCommandResult(GameError.MatchAlreadyStarted);
            }
            if (room.Seats.Count < 2)
            {
                return new GameCommandResult(GameError.NotEnoughPlayers);
            }

            var match = new GameRules(room.Code, room.Seats.Select(seat => seat.Player), now);
            room.Match = match;
            await PublishChangesAsync(room, match, previousRevision: 0);
            return new GameCommandResult(null) { Revision = match.Revision };
        });

    internal Task<GameCommandResult> PlayAsync(string connectionId,
        Func<GameRules, Guid, DateTimeOffset, GameCommandResult> command, CancellationToken cancellationToken) =>
        Enqueue(async now =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!connections.TryGetValue(connectionId, out var membership))
            {
                return new GameCommandResult(GameError.NotInRoom);
            }
            if (membership.Room.Match is not { } match)
            {
                return new GameCommandResult(GameError.MatchNotStarted);
            }

            var previousRevision = match.Revision;
            match.AdvanceTo(now);
            var outcome = command(match, membership.Seat.Player.PlayerId, now);
            await PublishChangesAsync(membership.Room, match, previousRevision);
            return outcome;
        });

    public Task<ResumeMatchResult> ResumeAsync(string connectionId, ResumeMatchRequest? request,
        CancellationToken cancellationToken) => Enqueue(async now =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (connections.ContainsKey(connectionId))
        {
            return ResumeRejected(ResumeError.AlreadyInRoom);
        }
        if (request?.RoomCode is null || request.ResumeToken?.Length != TokenLength ||
            !rooms.TryGetValue(request.RoomCode.Trim(), out var room) ||
            room.Seats.Find(seat => seat.Player.PlayerId == request.PlayerId) is not { } seat ||
            !CryptographicOperations.FixedTimeEquals(seat.TokenHash, Hash(request.ResumeToken)))
        {
            return ResumeRejected(ResumeError.InvalidCredentials);
        }
        if (room.Match is not { } match)
        {
            return ResumeRejected(ResumeError.MatchNotStarted);
        }

        var previousRevision = match.Revision;
        match.AdvanceTo(now);
        try
        {
            if (match.IsSeatExpired(seat.Player.PlayerId))
            {
                return ResumeRejected(ResumeError.ReservationExpired);
            }
            if (seat.ConnectionId is not null)
            {
                return ResumeRejected(ResumeError.SeatInUse);
            }

            await hubContext.Groups.AddToGroupAsync(connectionId, room.Code, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            seat.ConnectionId = connectionId;
            connections.Add(connectionId, new Membership(room, seat));
            match.Resume(seat.Player.PlayerId, now);
            return new ResumeMatchResult(room.Snapshot(), match.Snapshot(clock.GetUtcNow()),
                match.TrayFor(seat.Player.PlayerId), null);
        }
        finally
        {
            await PublishChangesAsync(room, match, previousRevision);
        }
    });

    public Task DisconnectAsync(string connectionId) => Enqueue(async now =>
    {
        if (!connections.Remove(connectionId, out var membership))
        {
            return false;
        }

        var (room, seat) = membership;
        seat.ConnectionId = null;
        if (room.Match is { } match)
        {
            var previousRevision = match.Revision;
            match.AdvanceTo(now);
            match.Disconnect(seat.Player.PlayerId, now);
            await PublishChangesAsync(room, match, previousRevision);
        }
        else
        {
            room.Seats.Remove(seat);
            if (room.Seats.Count == 0)
            {
                rooms.Remove(room.Code);
            }
            else
            {
                await hubContext.Clients.Group(room.Code).LobbyUpdated(room.Snapshot());
            }
        }

        return true;
    });

    private async Task HandleDeadlineAsync(Room room)
    {
        try
        {
            await Enqueue(async now =>
            {
                if (!rooms.TryGetValue(room.Code, out var current) || current != room || room.Match is not { } match)
                {
                    return false;
                }

                var previousRevision = match.Revision;
                match.AdvanceTo(now);
                await PublishChangesAsync(room, match, previousRevision);
                return true;
            });
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to process a deadline for room {RoomCode}", room.Code);
        }
    }

    private async Task PublishChangesAsync(Room room, GameRules match, long previousRevision)
    {
        if (!match.HasSeats)
        {
            room.Timer?.Dispose();
            rooms.Remove(room.Code);
            return;
        }

        if (match.NextDeadline() is { } nextDeadline)
        {
            var delay = nextDeadline - clock.GetUtcNow();
            room.Timer ??= clock.CreateTimer(state => { _ = HandleDeadlineAsync(room); }, null,
                Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            room.Timer.Change(delay > TimeSpan.Zero ? delay : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
        else
        {
            room.Timer?.Dispose();
            room.Timer = null;
        }

        if (match.Revision != previousRevision)
        {
            await hubContext.Clients.Group(room.Code).MatchUpdated(match.Snapshot(clock.GetUtcNow()));
            await Task.WhenAll(room.Seats.Where(seat => seat.ConnectionId is not null).Select(seat =>
                hubContext.Clients.Client(seat.ConnectionId!).TrayUpdated(match.TrayFor(seat.Player.PlayerId))));
        }
    }

    private Task<T> Enqueue<T>(Func<DateTimeOffset, Task<T>> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task previous;
        DateTimeOffset now;
        lock (queueLock)
        {
            now = clock.GetUtcNow();
            previous = queueTail;
            queueTail = completion.Task;
        }

        return ProcessAsync();

        async Task<T> ProcessAsync()
        {
            await previous;
            try
            {
                return await action(now);
            }
            finally
            {
                completion.SetResult();
            }
        }
    }

    private string GenerateRoomCode()
    {
        string code;
        do
        {
            code = Convert.ToHexString(RandomNumberGenerator.GetBytes(4));
        }
        while (rooms.ContainsKey(code));

        return code;
    }

    private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
    private static ResumeMatchResult ResumeRejected(ResumeError error) => new(null, null, null, error);

    private sealed record Membership(Room Room, Seat Seat);

    private sealed class Seat(LobbyPlayer player, byte[] tokenHash, string connectionId)
    {
        public LobbyPlayer Player { get; } = player;
        public byte[] TokenHash { get; } = tokenHash;
        public string? ConnectionId { get; set; } = connectionId;
    }

    private sealed class Room(string code)
    {
        public string Code { get; } = code;
        public List<Seat> Seats { get; } = [];
        public GameRules? Match { get; set; }
        public ITimer? Timer { get; set; }

        public LobbySnapshot Snapshot() => new(Code, Seats.Select(seat => seat.Player).ToArray())
        {
            HostPlayerId = Seats[0].Player.PlayerId
        };
    }
}
