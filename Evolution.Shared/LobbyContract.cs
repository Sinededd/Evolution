namespace Evolution.Shared;

public static class GameHubRoutes
{
    public const string Game = "/hubs/game";
}

public interface IGameHub
{
    Task<LobbyResult> CreateRoom(CreateRoomRequest request);
    Task<LobbyResult> JoinRoom(JoinRoomRequest request);
    Task<GameCommandResult> StartMatch();
    Task<GameCommandResult> PlaceModification(PlaceModificationRequest request);
    Task<GameCommandResult> SelectAttack(SelectAttackRequest request);
    Task<GameCommandResult> ConfirmTurn(ConfirmTurnRequest request);
}

public interface IGameClientEvents
{
    // Sent to the room after a player joins or leaves.
    Task LobbyUpdated(LobbySnapshot lobby);
    Task MatchUpdated(MatchSnapshot match);
    Task TrayUpdated(TraySnapshot tray);
}

public sealed record CreateRoomRequest(string PlayerName);

public sealed record JoinRoomRequest(string RoomCode, string PlayerName);

public sealed record LobbyPlayer(Guid PlayerId, string Name);

public sealed record LobbySnapshot(string RoomCode, IReadOnlyList<LobbyPlayer> Players)
{
    public Guid HostPlayerId { get; init; }
}

// Success supplies the room snapshot and the caller's player ID.
// A rejected request supplies only an error code, which the client can display in its own language.
public sealed record LobbyResult(LobbySnapshot? Lobby, Guid? PlayerId, LobbyError? Error);

public enum LobbyError
{
    InvalidPlayerName = 1,
    RoomNotFound = 2,
    RoomFull = 3,
    AlreadyInRoom = 4,
    MatchAlreadyStarted = 5
}
