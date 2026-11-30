namespace Evolution.Components;

public sealed record PlaceSelection(int Round, Guid CardId, Guid? AnimalId, int SlotIndex);
public sealed record AttackSelection(int Round, Guid AttackerId, Guid TargetId);
public sealed record FoodSelection(int Round, Guid AnimalId, int Amount);
