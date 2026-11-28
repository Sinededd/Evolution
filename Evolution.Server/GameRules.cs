using Evolution.Shared;

namespace Evolution.Server;

// One instance per match. LobbyService serializes commands and snapshot delivery.
internal sealed class GameRules
{
    private const int InnerSlots = 12;
    private const int TotalSlots = 30;
    private const int RoundLimit = 12;
    private static readonly ModificationType[] ModificationTypes = Enum.GetValues<ModificationType>();

    private readonly string roomCode;
    private readonly Player[] players;
    private int currentIndex;
    private int round = 1;
    private int turnNumber = 1;
    private long revision = 1;
    private SelectedAttack? attack;
    private MatchResult? result;

    public GameRules(string roomCode, IEnumerable<LobbyPlayer> participants)
    {
        this.roomCode = roomCode;
        players = participants.Select(participant => new Player(participant)).ToArray();
        foreach (var player in players)
        {
            player.Tray.Add(new TrayTile(Guid.NewGuid(), ModificationType.Predator));
            player.Tray.Add(new TrayTile(Guid.NewGuid(), ModificationType.Shell));
            DrawTile(player);
        }
    }

    public GameError? PlaceModification(Guid playerId, PlaceModificationRequest? request)
    {
        if (CheckTurn(playerId, request?.TurnNumber) is { } error)
        {
            return error;
        }

        var player = players[currentIndex];
        var placement = request!;
        var tile = player.Tray.Find(tile => tile.TileId == placement.TileId);
        if (tile is null)
        {
            return GameError.TileUnavailable;
        }

        if (placement.AnimalId is null)
        {
            if (placement.SlotIndex != 0)
            {
                return GameError.InvalidSlot;
            }

            if (player.StarterModification is not null)
            {
                return GameError.SlotOccupied;
            }

            player.StarterModification = tile.Type;
        }
        else
        {
            var animal = player.Animals.Find(animal => animal.Id == placement.AnimalId);
            if (animal is null)
            {
                return GameError.AnimalNotOwned;
            }

            if (placement.SlotIndex < 0 || placement.SlotIndex >= animal.SlotCount)
            {
                return GameError.InvalidSlot;
            }

            if (!animal.Modifications.TryAdd(placement.SlotIndex, tile.Type))
            {
                return GameError.SlotOccupied;
            }
        }

        player.Tray.Remove(tile);
        revision++;
        return null;
    }

    public GameError? SelectAttack(Guid playerId, SelectAttackRequest? request)
    {
        if (CheckTurn(playerId, request?.TurnNumber) is { } error)
        {
            return error;
        }

        var player = players[currentIndex];
        var selection = request!;
        var attacker = player.Animals.Find(animal => animal.Id == selection.AttackerId);
        if (attacker is null)
        {
            return GameError.AnimalNotOwned;
        }

        if (!attacker.Modifications.ContainsValue(ModificationType.Predator))
        {
            return GameError.PredatorRequired;
        }

        if (!players.Any(opponent => opponent != player && opponent.Connected
                && opponent.Animals.Exists(animal => animal.Id == selection.TargetId)))
        {
            return GameError.InvalidAttackTarget;
        }

        attack = new SelectedAttack(selection.AttackerId, selection.TargetId);
        revision++;
        return null;
    }

    public GameError? ConfirmTurn(Guid playerId, ConfirmTurnRequest? request)
    {
        if (CheckTurn(playerId, request?.TurnNumber) is { } error)
        {
            return error;
        }

        var player = players[currentIndex];
        if (player.StarterModification is { } starterModification)
        {
            var animal = new Animal();
            animal.Modifications.Add(0, starterModification);
            player.Animals.Add(animal);
            player.StarterModification = null;
        }

        if (attack is not null)
        {
            foreach (var opponent in players)
            {
                opponent.Animals.RemoveAll(animal => animal.Id == attack.TargetId);
            }

            attack = null;
        }

        AdvanceTurn();
        if (result is null)
        {
            DrawTile(player);
        }

        revision++;
        return null;
    }

    public void Disconnect(Guid playerId)
    {
        var player = players.Single(player => player.Identity.PlayerId == playerId);
        player.Connected = false;
        player.StarterModification = null;
        if (player == players[currentIndex]
            || (attack is not null && player.Animals.Exists(animal => animal.Id == attack.TargetId)))
        {
            attack = null;
        }

        if (result is null)
        {
            if (players.Count(candidate => candidate.Connected) < 2)
            {
                Finish();
            }
            else if (player == players[currentIndex])
            {
                AdvanceTurn();
            }
        }

        revision++;
    }

    public MatchSnapshot Snapshot() => new(roomCode, revision, round, RoundLimit, turnNumber,
        result is null ? players[currentIndex].Identity.PlayerId : null,
        players.Select(player => new PlayerBoard(player.Identity.PlayerId, player.Identity.Name,
            player.Connected, player.StarterModification,
            player.Animals.Select(animal => animal.Snapshot()).ToArray())).ToArray(),
        attack, result);

    public TraySnapshot TrayFor(Guid playerId) => new(roomCode, revision,
        players.Single(player => player.Identity.PlayerId == playerId).Tray.ToArray());

    private GameError? CheckTurn(Guid playerId, int? expectedTurn)
    {
        if (result is not null)
        {
            return GameError.MatchFinished;
        }

        if (players[currentIndex].Identity.PlayerId != playerId)
        {
            return GameError.NotYourTurn;
        }

        if (expectedTurn is null)
        {
            return GameError.InvalidCommand;
        }

        return expectedTurn == turnNumber ? null : GameError.StaleTurn;
    }

    private void AdvanceTurn()
    {
        var nextIndex = currentIndex;
        do
        {
            nextIndex++;
            if (nextIndex == players.Length)
            {
                if (round == RoundLimit)
                {
                    Finish();
                    return;
                }

                nextIndex = 0;
                round++;
            }
        }
        while (!players[nextIndex].Connected);

        currentIndex = nextIndex;
        turnNumber++;
    }

    private void Finish()
    {
        attack = null;
        var scores = players.Select(player => new PlayerScore(player.Identity.PlayerId,
            player.Animals.Sum(animal => 1 + animal.Modifications.Count))).ToArray();
        var eligibleScores = scores.Where((_, index) => players[index].Connected).ToArray();
        var bestScore = eligibleScores.Length == 0 ? 0 : eligibleScores.Max(score => score.Points);
        result = new MatchResult(scores, eligibleScores.Where(score => score.Points == bestScore)
            .Select(score => score.PlayerId).ToArray());
    }

    private static void DrawTile(Player player) => player.Tray.Add(new TrayTile(Guid.NewGuid(),
        ModificationTypes[Random.Shared.Next(ModificationTypes.Length)]));

    private sealed class Player(LobbyPlayer identity)
    {
        public LobbyPlayer Identity { get; } = identity;
        public bool Connected { get; set; } = true;
        public ModificationType? StarterModification { get; set; }
        public List<TrayTile> Tray { get; } = [];
        public List<Animal> Animals { get; } = [];
    }

    private sealed class Animal
    {
        public Guid Id { get; } = Guid.NewGuid();
        public Dictionary<int, ModificationType> Modifications { get; } = new();
        public int SlotCount => Modifications.Count >= InnerSlots ? TotalSlots : InnerSlots;

        public AnimalSnapshot Snapshot() => new(Id, SlotCount, Modifications.OrderBy(slot => slot.Key)
            .Select(slot => new PlacedModification(slot.Key, slot.Value)).ToArray());
    }
}
