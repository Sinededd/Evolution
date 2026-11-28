namespace Evolution.Components;

public sealed record BoardSnapshot(
    IReadOnlyList<BoardPlayer> Players,
    IReadOnlyList<BoardAnimal> Animals,
    IReadOnlyList<BoardModification> Hand);

public sealed record BoardPlayer(Guid PlayerId, string Name);

public sealed record BoardAnimal(Guid AnimalId, Guid PlayerId, IReadOnlyList<string?> Modifications, int SlotCount = 12);

public sealed record BoardModification(Guid ModificationId, string Name);

public sealed record PlaceSelection(Guid ModificationId, Guid? AnimalId, int SlotIndex = 0);
