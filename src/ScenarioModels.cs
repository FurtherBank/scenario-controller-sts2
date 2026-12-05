using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScenarioController;

public sealed class ScenarioDocument
{
    public int SchemaVersion { get; set; } = 1;
    public string Id { get; set; } = "unnamed";
    public string? GameVersion { get; set; }
    public string? Seed { get; set; }
    public int? Ascension { get; set; }
    public ScenarioPolicy Policy { get; set; } = new();
    public Dictionary<string, ScenarioRelicRandomization>? RelicRandomization { get; set; }
    public ScenarioTransformQueues? TransformQueues { get; set; }
    public List<ScenarioStep> Steps { get; set; } = [];

    public string? ResolveSeed()
    {
        if (!string.IsNullOrWhiteSpace(Seed))
            return Seed.Trim();
        if (!string.IsNullOrWhiteSpace(Id) &&
            Id.StartsWith("seed-", StringComparison.OrdinalIgnoreCase))
        {
            var suffix = Id["seed-".Length..].Trim();
            if (!string.IsNullOrEmpty(suffix) &&
                !string.Equals(suffix, "draft", StringComparison.OrdinalIgnoreCase))
            {
                return suffix;
            }
        }
        return null;
    }
}

public sealed class ScenarioPolicy
{
    public string Unmatched { get; set; } = "vanilla";
    public string Conflict { get; set; } = "error";
    public bool StrictIds { get; set; } = true;
}

public sealed class ScenarioStep
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ScenarioMatch When { get; set; } = new();
    public ScenarioSet Set { get; set; } = new();
    public List<ScenarioBranch> Branches { get; set; } = [];
}

public sealed class ScenarioMatch
{
    public int? Act { get; set; }
    public int? Floor { get; set; }
    public int? Row { get; set; }
    public int? Column { get; set; }
    public string? RoomType { get; set; }
    public int? VisitIndex { get; set; }
    public string? Event { get; set; }
    public string? SelectedOption { get; set; }
}

public sealed class ScenarioSet
{
    public string? RoomType { get; set; }
    public string? UnknownOutcome { get; set; }
    public string? Event { get; set; }
    public ScenarioEventRandomization? EventRandomization { get; set; }
    public Dictionary<string, ScenarioRelicRandomization>? RelicRandomization { get; set; }
    public string? Encounter { get; set; }
    public List<string?>? Cards { get; set; }
    public string? Potion { get; set; }
    public bool ClearPotion { get; set; }
    public string? Relic { get; set; }
    public ShopPlan? Shop { get; set; }
    public string? Ancient { get; set; }
    public List<string?>? AncientSlots { get; set; }
    public string? Boss { get; set; }
    public string? SecondBoss { get; set; }
    public List<string>? BossRelics { get; set; }
}

public sealed class ScenarioRelicRandomization
{
    public List<string>? Relics { get; set; }
    public List<string>? Cards { get; set; }
    public List<string>? Potions { get; set; }
    public List<string>? Curses { get; set; }
}

public sealed class ScenarioTransformQueues
{
    public bool IncludeCombat { get; set; }
    public List<string?>? Character { get; set; }
    public List<string?>? Colorless { get; set; }
    public List<string?>? Curse { get; set; }
    public List<string?>? Status { get; set; }

    public IReadOnlyList<string?>? GetQueue(string key) => key switch
    {
        "character" => Character,
        "colorless" => Colorless,
        "curse" => Curse,
        "status" => Status,
        _ => null
    };
}

public sealed class ScenarioEventRandomization
{
    public List<string>? Relics { get; set; }
    public List<string>? Cards { get; set; }
    public List<string>? Potions { get; set; }
    public List<string>? Curses { get; set; }
    public List<string>? Dolls { get; set; }
    public List<string>? TinkerTimeCardTypes { get; set; }
    public string? TinkerTimeType { get; set; }
    public List<string>? TinkerTimeRiders { get; set; }
    public string? TrialCase { get; set; }
    public string? MuseumExhibit { get; set; }
    public List<string>? PhilosopherColors { get; set; }
    public Dictionary<string, PhilosopherColorCards>? PhilosopherCards { get; set; }
}

public sealed class PhilosopherColorCards
{
    public List<string?>? Common { get; set; }
    public List<string?>? Uncommon { get; set; }
    public List<string?>? Rare { get; set; }
}

public sealed class ShopPlan
{
    public List<ShopItem?> Cards { get; set; } = [];
    public List<ShopItem?> Relics { get; set; } = [];
    public List<ShopItem?> Potions { get; set; } = [];
}

public sealed class ShopItem
{
    public string Id { get; set; } = "";
    public int? Price { get; set; }
}

public sealed class ScenarioBranch
{
    public ScenarioMatch When { get; set; } = new();
    public List<ScenarioStep> Then { get; set; } = [];
}

public sealed class RunContext
{
    public int Act { get; init; }
    public int Floor { get; init; }
    public int Row { get; init; }
    public int Column { get; init; }
    public string RoomType { get; init; } = "";
    public int VisitIndex { get; init; }
    public string? Event { get; init; }
    public string? SelectedOption { get; init; }
}

public sealed class ScenarioState
{
    public string? ScenarioId { get; set; }
    public string? SourcePath { get; set; }
    public string? RunFingerprint { get; set; }
    public HashSet<string> AppliedStepIds { get; set; } = [];
    public Dictionary<string, int> VisitCounts { get; set; } = [];
    public Dictionary<string, int> TransformCounts { get; set; } = [];
    public Dictionary<string, string> Variables { get; set; } = [];

    public int NextVisit(string roomType)
    {
        VisitCounts.TryGetValue(roomType, out var current);
        current++;
        VisitCounts[roomType] = current;
        return current;
    }
}

public sealed class ScenarioDecision
{
    public required ScenarioStep Step { get; init; }
    public required ScenarioSet Set { get; init; }
}

public static class ScenarioJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        AllowTrailingCommas = false,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters = { new JsonStringEnumConverter() }
    };
}
