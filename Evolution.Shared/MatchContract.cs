namespace Evolution.Shared;

// In match commands, TurnNumber is the shared round number.
// A null AnimalId and slot zero play the card as a new animal.
public sealed record PlaceModificationRequest(int TurnNumber, Guid TileId, Guid? AnimalId, int SlotIndex);
public sealed record SelectAttackRequest(int TurnNumber, Guid AttackerId, Guid TargetId);
public sealed record ConfirmTurnRequest(int TurnNumber);
public sealed record HibernateRequest(int TurnNumber, Guid AnimalId);
// Amount is the total number of the player's received tokens assigned to this animal.
public sealed record AllocateFoodRequest(int TurnNumber, Guid AnimalId, int Amount);
public sealed record ConfirmFeedingRequest(int TurnNumber);

public sealed record GameCommandResult(GameError? Error)
{
    public long? Revision { get; init; }
    // Includes the reason when the selected target's properties block an attack.
    public AttackResolution? Attack { get; init; }
}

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
    InvalidCommand = 15,
    WrongPhase = 16,
    AlreadyConfirmed = 17,
    DuplicateModification = 18,
    AttackSpent = 19,
    AttackBlocked = 20,
    AnimalSleeping = 21,
    HibernationRequired = 22,
    PropertyCoolingDown = 23,
    InvalidFoodAmount = 24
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
    Predator = 8,
    Hibernation = 9,
    Poisonous = 10,
    Scavenger = 11,
    Antidote = 12
}

public sealed record TrayTile(Guid TileId, ModificationType Type);
public sealed record TraySnapshot(string RoomCode, long Revision, IReadOnlyList<TrayTile> Tiles)
{
    public Guid PlayerId { get; init; }
    public int UnassignedFood { get; init; }
}

public sealed record PlacedModification(int SlotIndex, ModificationType Type);
public sealed record AnimalSnapshot(Guid AnimalId, int SlotCount, IReadOnlyList<PlacedModification> Modifications)
{
    public int FoodRequired { get; init; }
    public int FoodFromProperties { get; init; }
    public int AssignedFood { get; init; }
    public bool AttackSpent { get; init; }
    public bool Sleeping { get; init; }
    // Null when the property is absent. Otherwise this is the first round it can be used.
    public int? HibernationReadyRound { get; init; }
    public int? AntidoteReadyRound { get; init; }
}

public sealed record PlayerBoard(Guid PlayerId, string Name, bool Connected,
    ModificationType? StarterModification, IReadOnlyList<AnimalSnapshot> Animals)
{
    public bool PlacementConfirmed { get; init; }
    public bool FeedingConfirmed { get; init; }
    public DateTimeOffset? ReconnectDeadlineUtc { get; init; }
    public bool SeatExpired { get; init; }
}

public sealed record SelectedAttack(Guid AttackerId, Guid TargetId);
public sealed record AttackResolution(int Round, long Revision, Guid AttackerPlayerId, Guid AttackerId,
    Guid TargetPlayerId, AnimalSnapshot TargetBeforeAttack, AttackOutcome Outcome,
    AttackBlockReason BlockReason, bool AttackerDied, bool AntidoteUsed, int FoodAwarded);

public enum AttackOutcome
{
    Blocked = 1,
    TailDiscarded = 2,
    TargetKilled = 3
}

[Flags]
public enum AttackBlockReason
{
    None = 0,
    Shell = 1,
    Mimicry = 2,
    Wings = 4,
    Legs = 8
}

public sealed record PlayerScore(Guid PlayerId, int Points);
public sealed record MatchResult(IReadOnlyList<PlayerScore> Scores, IReadOnlyList<Guid> WinnerIds);
public sealed record FoodSupply(int Total, int Unissued, Guid FirstPlayerId);

public enum MatchPhase
{
    Placement = 1,
    Feeding = 2,
    Finished = 3
}

// CurrentPlayerId, StarterModification and SelectedAttack are legacy fields.
// Simultaneous matches leave them null and use the phase, readiness and LastAttack.
public sealed record MatchSnapshot(string RoomCode, long Revision, int Round, int RoundLimit, int TurnNumber,
    Guid? CurrentPlayerId, IReadOnlyList<PlayerBoard> Players, SelectedAttack? Attack, MatchResult? Result)
{
    public MatchPhase Phase { get; init; }
    public DateTimeOffset ServerNowUtc { get; init; }
    public DateTimeOffset? DeadlineUtc { get; init; }
    public int CompletedRound { get; init; }
    public IReadOnlyList<PlayerScore> Scores { get; init; } = [];
    public FoodSupply? FoodSupply { get; init; }
    public AttackResolution? LastAttack { get; init; }
}
