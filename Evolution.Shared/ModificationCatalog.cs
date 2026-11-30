namespace Evolution.Shared;

public sealed record ModificationDefinition(ModificationType Type, string Name, string IconKey, string Description);

public static class ModificationCatalog
{
    public static IReadOnlyList<ModificationDefinition> All { get; } = Array.AsReadOnly<ModificationDefinition>(
    [
        new(ModificationType.Shell, "Панцирь", "shell", "Защищает от хищника без «Клыков»."),
        new(ModificationType.KeenSight, "Зоркость", "keen-sight", "Позволяет атаковать животное с «Мимикрией»."),
        new(ModificationType.Wings, "Крылья", "wings", "Защищают от хищника без «Крыльев»."),
        new(ModificationType.Fangs, "Клыки", "fangs", "Позволяют атаковать животное с «Панцирем»."),
        new(ModificationType.Legs, "Лапы", "legs", "Защищают от хищника без «Лап»."),
        new(ModificationType.Mimicry, "Мимикрия", "mimicry", "Защищает от хищника без «Зоркости»."),
        new(ModificationType.Tail, "Хвост", "tail", "Автоматически сбрасывается при состоявшейся атаке. Животное выживает, хищник не получает еду."),
        new(ModificationType.Predator, "Хищник", "predator", "Позволяет атаковать животное соперника. Требует одну дополнительную единицу еды."),
        new(ModificationType.Hibernation, "Спячка", "hibernation", "Животное засыпает до следующего раунда. В спячке оно не ест, не атакует и не получает новые свойства. Перезарядка занимает два полных раунда."),
        new(ModificationType.Poisonous, "Ядовитый", "poisonous", "При состоявшейся атаке хищник погибает, если у него не сработало «Противоядие»."),
        new(ModificationType.Scavenger, "Падальщик", "scavenger", "Даёт одну единицу еды за каждое животное, погибшее из-за нападения в этом раунде."),
        new(ModificationType.Antidote, "Противоядие", "antidote", "Автоматически защищает при атаке на «Ядовитого». Готово сразу после выкладки. Перезарядка занимает два полных раунда.")
    ]);
}
