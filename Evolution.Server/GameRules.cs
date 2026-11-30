using Evolution.Shared;

namespace Evolution.Server;

// LobbyService processes commands and timers for a match in order.
internal sealed class GameRules
{
    private const int SlotCount = 12;
    private const int RoundLimit = 12;
    private const int CooldownRounds = 2;
    private static readonly TimeSpan PlacementDuration = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan FeedingDuration = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ReconnectDuration = TimeSpan.FromSeconds(30);

    private readonly string roomCode;
    private readonly Player[] players;
    private readonly Random random;
    private int round = 1;
    private int completedRound;
    private int attackDeaths;
    private MatchPhase phase = MatchPhase.Placement;
    private DateTimeOffset? deadline;
    private FoodSupply? foodSupply;
    private AttackResolution? lastAttack;
    private PlayerScore[] scores = [];
    private MatchResult? result;

    public GameRules(string roomCode, IEnumerable<LobbyPlayer> participants, DateTimeOffset now, Random? random = null)
    {
        this.roomCode = roomCode;
        this.random = random ?? Random.Shared;
        players = participants.Select(participant => new Player(participant)).ToArray();
        StartRound(now);
    }

    public long Revision { get; private set; } = 1;
    public bool HasSeats => players.Any(player => !player.SeatExpired);

    public DateTimeOffset? NextDeadline() => players.Select(player => player.ReconnectDeadline)
        .Append(deadline).Min();

    public void AdvanceTo(DateTimeOffset now)
    {
        while (NextDeadline() is { } due && due <= now)
        {
            foreach (var player in players.Where(player => player.ReconnectDeadline == due))
            {
                player.ReconnectDeadline = null;
                player.SeatExpired = true;
                player.Animals.Clear();
                player.Tray.Clear();
                player.UnassignedFood = 0;
                Revision++;
            }

            if (!HasSeats)
            {
                deadline = null;
                return;
            }

            AdvancePhase(due);
        }
    }

    public GameCommandResult PlaceModification(Guid playerId, PlaceModificationRequest? request)
    {
        if (CheckCommand(playerId, request?.TurnNumber, MatchPhase.Placement, out var player) is { } error)
        {
            return Rejected(error);
        }

        var placement = request!;
        var tile = player.Tray.Find(tile => tile.TileId == placement.TileId);
        if (tile is null)
        {
            return Rejected(GameError.TileUnavailable);
        }

        if (placement.AnimalId is null)
        {
            if (placement.SlotIndex != 0)
            {
                return Rejected(GameError.InvalidSlot);
            }

            player.Animals.Add(new Animal());
        }
        else
        {
            var animal = player.FindAnimal(placement.AnimalId.Value);
            if (animal is null)
            {
                return Rejected(GameError.AnimalNotOwned);
            }

            if (animal.Sleeping)
            {
                return Rejected(GameError.AnimalSleeping);
            }

            if (placement.SlotIndex is < 0 or >= SlotCount)
            {
                return Rejected(GameError.InvalidSlot);
            }

            if (animal.Modifications.ContainsKey(placement.SlotIndex))
            {
                return Rejected(GameError.SlotOccupied);
            }

            if (animal.Has(tile.Type))
            {
                return Rejected(GameError.DuplicateModification);
            }

            animal.Modifications.Add(placement.SlotIndex, tile.Type);
        }

        player.Tray.Remove(tile);
        Revision++;
        return Accepted();
    }

    public GameCommandResult SelectAttack(Guid playerId, SelectAttackRequest? request)
    {
        if (CheckCommand(playerId, request?.TurnNumber, MatchPhase.Placement, out var player) is { } error)
        {
            return Rejected(error);
        }

        var attacker = player.FindAnimal(request!.AttackerId);
        if (attacker is null)
        {
            return Rejected(GameError.AnimalNotOwned);
        }

        if (!attacker.Has(ModificationType.Predator))
        {
            return Rejected(GameError.PredatorRequired);
        }

        if (attacker.Sleeping)
        {
            return Rejected(GameError.AnimalSleeping);
        }

        if (attacker.AttackSpent)
        {
            return Rejected(GameError.AttackSpent);
        }

        foreach (var opponent in players)
        {
            if (opponent != player && opponent.FindAnimal(request.TargetId) is { } target)
            {
                return ResolveAttack(player, attacker, opponent, target);
            }
        }

        return Rejected(GameError.InvalidAttackTarget);
    }

    public GameCommandResult Hibernate(Guid playerId, HibernateRequest? request)
    {
        if (CheckCommand(playerId, request?.TurnNumber, MatchPhase.Placement, out var player) is { } error)
        {
            return Rejected(error);
        }

        var animal = player.FindAnimal(request!.AnimalId);
        if (animal is null)
        {
            return Rejected(GameError.AnimalNotOwned);
        }

        if (!animal.Has(ModificationType.Hibernation))
        {
            return Rejected(GameError.HibernationRequired);
        }

        if (animal.Sleeping)
        {
            return Rejected(GameError.AnimalSleeping);
        }

        if (round < animal.HibernationReadyRound)
        {
            return Rejected(GameError.PropertyCoolingDown);
        }

        animal.Sleeping = true;
        animal.HibernationReadyRound = NextUseRound();
        Revision++;
        return Accepted();
    }

    public GameCommandResult ConfirmTurn(Guid playerId, ConfirmTurnRequest? request, DateTimeOffset now)
    {
        if (CheckCommand(playerId, request?.TurnNumber, MatchPhase.Placement, out var player) is { } error)
        {
            return Rejected(error);
        }

        player.PlacementConfirmed = true;
        Revision++;
        AdvancePhase(now);
        return Accepted();
    }

    public GameCommandResult AllocateFood(Guid playerId, AllocateFoodRequest? request, DateTimeOffset now)
    {
        if (CheckCommand(playerId, request?.TurnNumber, MatchPhase.Feeding, out var player) is { } error)
        {
            return Rejected(error);
        }

        var animal = player.FindAnimal(request!.AnimalId);
        if (animal is null)
        {
            return Rejected(GameError.AnimalNotOwned);
        }

        if (animal.Sleeping)
        {
            return Rejected(GameError.AnimalSleeping);
        }

        var amount = request.Amount;
        var available = animal.AssignedFood + player.UnassignedFood;
        var need = animal.FoodRequired - FoodFromProperties(animal);
        if (amount < 0 || amount > available || amount > Math.Max(0, need))
        {
            return Rejected(GameError.InvalidFoodAmount);
        }

        if (amount == animal.AssignedFood)
        {
            return Accepted();
        }

        player.UnassignedFood = available - amount;
        animal.AssignedFood = amount;
        Revision++;
        AdvancePhase(now);
        return Accepted();
    }

    public GameCommandResult ConfirmFeeding(Guid playerId, ConfirmFeedingRequest? request, DateTimeOffset now)
    {
        if (CheckCommand(playerId, request?.TurnNumber, MatchPhase.Feeding, out var player) is { } error)
        {
            return Rejected(error);
        }

        player.FeedingConfirmed = true;
        Revision++;
        AdvancePhase(now);
        return Accepted();
    }

    public void Disconnect(Guid playerId, DateTimeOffset now)
    {
        var player = FindPlayer(playerId);
        player.ReconnectDeadline = now + ReconnectDuration;
        Revision++;
        AdvancePhase(now);
    }

    public bool IsSeatExpired(Guid playerId) => FindPlayer(playerId).SeatExpired;

    public void Resume(Guid playerId, DateTimeOffset now)
    {
        FindPlayer(playerId).ReconnectDeadline = null;
        Revision++;
        AdvancePhase(now);
    }

    public MatchSnapshot Snapshot(DateTimeOffset now) => new(roomCode, Revision, round, RoundLimit, round,
        null, players.Select(PlayerSnapshot).ToArray(), null, result)
    {
        Phase = phase,
        ServerNowUtc = now,
        DeadlineUtc = deadline,
        CompletedRound = completedRound,
        Scores = scores,
        FoodSupply = foodSupply,
        LastAttack = lastAttack
    };

    public TraySnapshot TrayFor(Guid playerId)
    {
        var player = FindPlayer(playerId);
        return new TraySnapshot(roomCode, Revision, player.Tray.ToArray())
        {
            PlayerId = playerId,
            UnassignedFood = player.UnassignedFood
        };
    }

    private GameCommandResult ResolveAttack(Player player, Animal attacker, Player opponent, Animal target)
    {
        var targetBeforeAttack = AnimalSnapshot(target);
        var block = AttackBlockReason.None;
        if (target.Has(ModificationType.Shell) && !attacker.Has(ModificationType.Fangs))
        {
            block |= AttackBlockReason.Shell;
        }
        if (target.Has(ModificationType.Mimicry) && !attacker.Has(ModificationType.KeenSight))
        {
            block |= AttackBlockReason.Mimicry;
        }
        if (target.Has(ModificationType.Wings) && !attacker.Has(ModificationType.Wings))
        {
            block |= AttackBlockReason.Wings;
        }
        if (target.Has(ModificationType.Legs) && !attacker.Has(ModificationType.Legs))
        {
            block |= AttackBlockReason.Legs;
        }

        if (block != AttackBlockReason.None)
        {
            return Rejected(GameError.AttackBlocked) with
            {
                Attack = new AttackResolution(round, Revision, player.Id, attacker.Id, opponent.Id,
                    targetBeforeAttack, AttackOutcome.Blocked, block, false, false, 0)
            };
        }

        // Compatibility, tail removal, poison and deaths are resolved in a single queued command.
        attacker.AttackSpent = true;
        var tailDiscarded = target.Remove(ModificationType.Tail);
        if (!tailDiscarded)
        {
            opponent.Animals.Remove(target);
            attackDeaths++;
        }

        var poisoned = target.Has(ModificationType.Poisonous);
        var antidoteUsed = poisoned && attacker.Has(ModificationType.Antidote) && round >= attacker.AntidoteReadyRound;
        var attackerDied = poisoned && !antidoteUsed;
        if (antidoteUsed)
        {
            attacker.AntidoteReadyRound = NextUseRound();
        }
        if (attackerDied)
        {
            player.Animals.Remove(attacker);
            attackDeaths++;
        }

        var foodAwarded = tailDiscarded || attackerDied ? 0 : target.NormalFoodRequired;
        attacker.PredationFood += foodAwarded;
        Revision++;
        lastAttack = new AttackResolution(round, Revision, player.Id, attacker.Id, opponent.Id, targetBeforeAttack,
            tailDiscarded ? AttackOutcome.TailDiscarded : AttackOutcome.TargetKilled, block,
            attackerDied, antidoteUsed, foodAwarded);
        return Accepted() with { Attack = lastAttack };
    }

    private void AdvancePhase(DateTimeOffset now)
    {
        if (phase == MatchPhase.Placement &&
            (deadline <= now || (players.Any(player => player.Connected) &&
                players.All(player => !player.Connected || player.PlacementConfirmed))))
        {
            StartFeeding(now);
            Revision++;
        }

        if (phase == MatchPhase.Feeding && (deadline <= now || players.All(FeedingDone)))
        {
            FinishFeeding(now);
            Revision++;
        }
    }

    private void StartRound(DateTimeOffset now)
    {
        phase = MatchPhase.Placement;
        deadline = now + PlacementDuration;
        attackDeaths = 0;
        foodSupply = null;
        lastAttack = null;
        foreach (var player in players.Where(player => !player.SeatExpired))
        {
            player.PlacementConfirmed = false;
            player.FeedingConfirmed = false;
            player.UnassignedFood = 0;
            foreach (var animal in player.Animals)
            {
                animal.Sleeping = false;
                animal.AttackSpent = false;
                animal.PredationFood = 0;
                animal.AssignedFood = 0;
            }

            var cardsToDraw = player.Animals.Count == 0 ? 6 : player.Animals.Count + 1;
            for (var index = 0; index < cardsToDraw; index++)
            {
                var definition = ModificationCatalog.All[random.Next(ModificationCatalog.All.Count)];
                player.Tray.Add(new TrayTile(Guid.NewGuid(), definition.Type));
            }
        }
    }

    private void StartFeeding(DateTimeOffset now)
    {
        phase = MatchPhase.Feeding;
        deadline = now + FeedingDuration;

        var order = Enumerable.Range(0, players.Length)
            .Select(offset => players[(round - 1 + offset) % players.Length])
            .Where(player => !player.SeatExpired).ToArray();
        var reserve = order.Length switch
        {
            1 or 2 => RollDie() + 1,
            3 => RollDie() + RollDie(),
            4 => RollDie() + RollDie() + 1,
            _ => throw new InvalidOperationException("Feeding requires one to four reserved seats.")
        };

        var outstanding = order.Select(player => player.Animals.Sum(animal => Math.Max(0, Hunger(animal)))).ToArray();
        var remaining = reserve;
        while (remaining > 0 && outstanding.Any(need => need > 0))
        {
            for (var index = 0; index < order.Length && remaining > 0; index++)
            {
                if (outstanding[index] > 0)
                {
                    order[index].UnassignedFood++;
                    outstanding[index]--;
                    remaining--;
                }
            }
        }

        foodSupply = new FoodSupply(reserve, remaining, order[0].Id);
    }

    private void FinishFeeding(DateTimeOffset now)
    {
        foreach (var player in players)
        {
            while (player.UnassignedFood > 0)
            {
                var hungriestByProperties = player.Animals.Where(animal => Hunger(animal) > 0)
                    .OrderByDescending(animal => animal.Modifications.Count)
                    .ToArray();
                var ties = hungriestByProperties.TakeWhile(animal =>
                    animal.Modifications.Count == hungriestByProperties[0].Modifications.Count).Count();
                if (ties == 0)
                {
                    break;
                }

                hungriestByProperties[random.Next(ties)].AssignedFood++;
                player.UnassignedFood--;
            }

            player.UnassignedFood = 0;
            player.Animals.RemoveAll(animal => Hunger(animal) > 0);
        }

        completedRound = round;
        scores = players.Select(player => new PlayerScore(player.Id,
            player.Animals.Sum(animal => 2 + animal.Modifications.Count))).ToArray();
        if (round < RoundLimit)
        {
            round++;
            StartRound(now);
            return;
        }

        phase = MatchPhase.Finished;
        deadline = null;
        var eligible = scores.Where((_, index) => !players[index].SeatExpired).ToArray();
        var best = eligible.Max(score => score.Points);
        result = new MatchResult(scores, eligible.Where(score => score.Points == best)
            .Select(score => score.PlayerId).ToArray());
    }

    private GameError? CheckCommand(Guid playerId, int? requestedRound, MatchPhase expectedPhase, out Player player)
    {
        player = FindPlayer(playerId);
        if (requestedRound is null)
        {
            return GameError.InvalidCommand;
        }
        if (phase == MatchPhase.Finished)
        {
            return GameError.MatchFinished;
        }
        if (requestedRound != round)
        {
            return GameError.StaleTurn;
        }
        if (expectedPhase != phase)
        {
            return GameError.WrongPhase;
        }
        if (phase == MatchPhase.Placement ? player.PlacementConfirmed : player.FeedingConfirmed)
        {
            return GameError.AlreadyConfirmed;
        }

        return null;
    }

    private Player FindPlayer(Guid playerId) => players.Single(player => player.Id == playerId);
    private int RollDie() => random.Next(1, 7);
    private int NextUseRound() => round + CooldownRounds + 1;
    private int FoodFromProperties(Animal animal) =>
        animal.PredationFood + (animal.Has(ModificationType.Scavenger) ? attackDeaths : 0);
    private int Hunger(Animal animal) => animal.FoodRequired - FoodFromProperties(animal) - animal.AssignedFood;
    private static bool FeedingDone(Player player) => player.UnassignedFood == 0 || player.FeedingConfirmed;

    private GameCommandResult Accepted() => new(null) { Revision = Revision };
    private static GameCommandResult Rejected(GameError error) => new(error);

    private PlayerBoard PlayerSnapshot(Player player) => new(player.Id, player.Identity.Name, player.Connected,
        null, player.Animals.Select(AnimalSnapshot).ToArray())
    {
        PlacementConfirmed = player.PlacementConfirmed,
        FeedingConfirmed = phase == MatchPhase.Feeding && FeedingDone(player),
        ReconnectDeadlineUtc = player.ReconnectDeadline,
        SeatExpired = player.SeatExpired
    };

    private AnimalSnapshot AnimalSnapshot(Animal animal) => new(animal.Id, SlotCount,
        animal.Modifications.OrderBy(slot => slot.Key)
            .Select(slot => new PlacedModification(slot.Key, slot.Value)).ToArray())
    {
        FoodRequired = animal.FoodRequired,
        FoodFromProperties = FoodFromProperties(animal),
        AssignedFood = animal.AssignedFood,
        AttackSpent = animal.AttackSpent,
        Sleeping = animal.Sleeping,
        HibernationReadyRound = animal.Has(ModificationType.Hibernation) ? animal.HibernationReadyRound : null,
        AntidoteReadyRound = animal.Has(ModificationType.Antidote) ? animal.AntidoteReadyRound : null
    };

    private sealed class Player(LobbyPlayer identity)
    {
        public LobbyPlayer Identity { get; } = identity;
        public Guid Id => Identity.PlayerId;
        public bool Connected => !SeatExpired && ReconnectDeadline is null;
        public DateTimeOffset? ReconnectDeadline { get; set; }
        public bool SeatExpired { get; set; }
        public bool PlacementConfirmed { get; set; }
        public bool FeedingConfirmed { get; set; }
        public int UnassignedFood { get; set; }
        public List<TrayTile> Tray { get; } = [];
        public List<Animal> Animals { get; } = [];

        public Animal? FindAnimal(Guid id) => Animals.Find(animal => animal.Id == id);
    }

    private sealed class Animal
    {
        public Guid Id { get; } = Guid.NewGuid();
        public Dictionary<int, ModificationType> Modifications { get; } = new();
        public bool AttackSpent { get; set; }
        public bool Sleeping { get; set; }
        public int HibernationReadyRound { get; set; } = 1;
        public int AntidoteReadyRound { get; set; } = 1;
        public int PredationFood { get; set; }
        public int AssignedFood { get; set; }
        public int NormalFoodRequired => Has(ModificationType.Predator) ? 2 : 1;
        public int FoodRequired => Sleeping ? 0 : NormalFoodRequired;

        public bool Has(ModificationType type) => Modifications.ContainsValue(type);

        public bool Remove(ModificationType type)
        {
            foreach (var (slot, modification) in Modifications)
            {
                if (modification == type)
                {
                    return Modifications.Remove(slot);
                }
            }

            return false;
        }
    }
}
