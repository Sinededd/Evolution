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

public interface IMatchHub : IGameHub
{
    Task<GameCommandResult> Hibernate(HibernateRequest request);
    Task<GameCommandResult> AllocateFood(AllocateFoodRequest request);
    Task<GameCommandResult> ConfirmFeeding(ConfirmFeedingRequest request);
    Task<ResumeMatchResult> ResumeMatch(ResumeMatchRequest request);
}

public interface IGameClientEvents
{
    // Sent to the room after a player joins or leaves.
    Task LobbyUpdated(LobbySnapshot lobby);
    Task MatchUpdated(MatchSnapshot match);
    // Sent directly to the player who owns the tray.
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
public sealed record LobbyResult(LobbySnapshot? Lobby, Guid? PlayerId, LobbyError? Error)
{
    // Bearer credential provided only to the caller. Keep it across connection changes.
    public string? ResumeToken { get; init; }
}

public sealed record ResumeMatchRequest(string RoomCode, Guid PlayerId, string ResumeToken);

// All snapshots are taken after attaching the caller to the reserved seat.
public sealed record ResumeMatchResult(LobbySnapshot? Lobby, MatchSnapshot? Match, TraySnapshot? Tray,
    ResumeError? Error);

public enum ResumeError
{
    InvalidCredentials = 1,
    AlreadyInRoom = 2,
    SeatInUse = 3,
    ReservationExpired = 4,
    MatchNotStarted = 5
}

public enum LobbyError
{
    InvalidPlayerName = 1,
    RoomNotFound = 2,
    RoomFull = 3,
    AlreadyInRoom = 4,
    MatchAlreadyStarted = 5
}
