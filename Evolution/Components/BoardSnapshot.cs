namespace Evolution.Components;

public sealed record BoardSnapshot(
    IReadOnlyList<BoardPlayer> Players,
    IReadOnlyList<BoardAnimal> Animals,
    IReadOnlyList<BoardModification> Hand);

public sealed record BoardPlayer(Guid PlayerId, string Name);

public sealed record BoardAnimal(int AnimalId, Guid PlayerId, IReadOnlyList<string> Modifications);

public sealed record BoardModification(int ModificationId, string Name);

public sealed record PlaceSelection(int ModificationId, int? AnimalId);
