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

    public async Task DisconnectAsync(string connectionId)
    {
        await gate.WaitAsync();
        try
        {
            if (!roomsByConnection.Remove(connectionId, out var room))
            {
                return;
            }

            room.Players.Remove(connectionId);
            if (room.Players.Count == 0)
            {
                rooms.Remove(room.Code);
                return;
            }

            await hubContext.Clients.Group(room.Code).LobbyUpdated(room.Snapshot());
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

        public LobbySnapshot Snapshot() => new(Code, Players.Values.ToArray());
    }
}
