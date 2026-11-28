using System.Security.Cryptography;
using Evolution.Shared;
using Microsoft.AspNetCore.SignalR;

namespace Evolution.Server;

public sealed class LobbyService(IHubContext<GameHub, IGameClientEvents> hubContext)
{
    private const int MaxPlayers = 4;
    private readonly Dictionary<string, Room> rooms = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Room> roomsByConnection = new();

    // Keep membership changes and their broadcasts in the same order.
    private readonly SemaphoreSlim gate = new(1);

    public async Task<LobbyResult> EnterAsync(string connectionId, string? playerName,
        string? roomCode, bool createRoom, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(playerName))
        {
            return new LobbyResult(null, null, LobbyError.InvalidPlayerName);
        }

        await gate.WaitAsync(cancellationToken);
        try
        {
            if (roomsByConnection.ContainsKey(connectionId))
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

                if (existingRoom.Players.Count >= MaxPlayers)
                {
                    return new LobbyResult(null, null, LobbyError.RoomFull);
                }

                room = existingRoom;
            }

            await hubContext.Groups.AddToGroupAsync(connectionId, room.Code, cancellationToken);

            if (createRoom)
            {
                rooms.Add(room.Code, room);
            }

            var player = new LobbyPlayer(Guid.NewGuid(), playerName.Trim());
            room.Players.Add(connectionId, player);
            room.HostConnectionId ??= connectionId;
            roomsByConnection.Add(connectionId, room);

            var snapshot = room.Snapshot();
            await hubContext.Clients.Group(room.Code).LobbyUpdated(snapshot);
            return new LobbyResult(snapshot, player.PlayerId, null);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<GameCommandResult> StartMatchAsync(string connectionId, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (!roomsByConnection.TryGetValue(connectionId, out var room))
            {
                return new GameCommandResult(GameError.NotInRoom);
            }

            if (connectionId != room.HostConnectionId)
            {
                return new GameCommandResult(GameError.NotRoomHost);
            }

            if (room.Match is not null)
            {
                return new GameCommandResult(GameError.MatchAlreadyStarted);
            }

            if (room.Players.Count < 2)
            {
                return new GameCommandResult(GameError.NotEnoughPlayers);
            }

            var participants = room.Players.OrderByDescending(player => player.Key == connectionId)
                .Select(player => player.Value);
            var match = new GameRules(room.Code, participants);
            room.Match = match;
            await hubContext.Clients.Group(room.Code).MatchUpdated(match.Snapshot());
            foreach (var (recipient, player) in room.Players)
            {
                await hubContext.Clients.Client(recipient).TrayUpdated(match.TrayFor(player.PlayerId));
            }

            return new GameCommandResult(null);
        }
        finally
        {
            gate.Release();
        }
    }

    internal async Task<GameCommandResult> PlayAsync(string connectionId,
        Func<GameRules, Guid, GameError?> command, bool trayChanged, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (!roomsByConnection.TryGetValue(connectionId, out var room))
            {
                return new GameCommandResult(GameError.NotInRoom);
            }

            if (room.Match is not { } match)
            {
                return new GameCommandResult(GameError.MatchNotStarted);
            }

            var playerId = room.Players[connectionId].PlayerId;
            if (command(match, playerId) is { } error)
            {
                return new GameCommandResult(error);
            }

            await hubContext.Clients.Group(room.Code).MatchUpdated(match.Snapshot());
            if (trayChanged)
            {
                await hubContext.Clients.Client(connectionId).TrayUpdated(match.TrayFor(playerId));
            }

            return new GameCommandResult(null);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task DisconnectAsync(string connectionId)
    {
        await gate.WaitAsync();
        try
        {
            if (!roomsByConnection.Remove(connectionId, out var room))
            {
                return;
            }

            var player = room.Players[connectionId];
            room.Players.Remove(connectionId);
            if (room.Players.Count == 0)
            {
                rooms.Remove(room.Code);
                return;
            }

            if (room.HostConnectionId == connectionId)
            {
                room.HostConnectionId = room.Players.Keys.First();
            }

            if (room.Match is { } match)
            {
                match.Disconnect(player.PlayerId);
                await hubContext.Clients.Group(room.Code).MatchUpdated(match.Snapshot());
            }
            else
            {
                await hubContext.Clients.Group(room.Code).LobbyUpdated(room.Snapshot());
            }
        }
        finally
        {
            gate.Release();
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

    private sealed class Room(string code)
    {
        public string Code { get; } = code;
        public Dictionary<string, LobbyPlayer> Players { get; } = new();
        public string? HostConnectionId { get; set; }
        public GameRules? Match { get; set; }

        public LobbySnapshot Snapshot() => new(Code, Players.Values.ToArray())
        {
            HostPlayerId = Players[HostConnectionId!].PlayerId
        };
    }
}
