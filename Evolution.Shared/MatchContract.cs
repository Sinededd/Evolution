namespace Evolution.Shared;

// A null AnimalId selects the separate starter cell, whose slot index is zero.
public sealed record PlaceModificationRequest(int TurnNumber, Guid TileId, Guid? AnimalId, int SlotIndex);
public sealed record SelectAttackRequest(int TurnNumber, Guid AttackerId, Guid TargetId);
public sealed record ConfirmTurnRequest(int TurnNumber);

public sealed record GameCommandResult(GameError? Error);

public enum GameError
{
    NotInRoom = 1,
    NotRoomHost = 2,
    NotEnoughPlayers = 3,
    MatchAlreadyStarted = 4,
    MatchNotStarted = 5,
    MatchFinished = 6,
    NotYourTurn = 7,
    StaleTurn = 8,
    TileUnavailable = 9,
    AnimalNotOwned = 10,
    InvalidSlot = 11,
    SlotOccupied = 12,
    PredatorRequired = 13,
    InvalidAttackTarget = 14,
    InvalidCommand = 15
}

public enum ModificationType
{
    Shell = 1,
    KeenSight = 2,
    Wings = 3,
    Fangs = 4,
    Legs = 5,
    Mimicry = 6,
    Tail = 7,
    Predator = 8
}

public sealed record TrayTile(Guid TileId, ModificationType Type);
public sealed record TraySnapshot(string RoomCode, long Revision, IReadOnlyList<TrayTile> Tiles);

public sealed record PlacedModification(int SlotIndex, ModificationType Type);
public sealed record AnimalSnapshot(Guid AnimalId, int SlotCount, IReadOnlyList<PlacedModification> Modifications);
public sealed record PlayerBoard(Guid PlayerId, string Name, bool Connected,
    ModificationType? StarterModification, IReadOnlyList<AnimalSnapshot> Animals);

public sealed record SelectedAttack(Guid AttackerId, Guid TargetId);
public sealed record PlayerScore(Guid PlayerId, int Points);
public sealed record MatchResult(IReadOnlyList<PlayerScore> Scores, IReadOnlyList<Guid> WinnerIds);

public sealed record MatchSnapshot(string RoomCode, long Revision, int Round, int RoundLimit, int TurnNumber,
    Guid? CurrentPlayerId, IReadOnlyList<PlayerBoard> Players, SelectedAttack? Attack, MatchResult? Result);
