using System.Text.Json;
using Sts2Sim.Core.Content;
using Sts2Sim.Core.Content.Acts;
using Sts2Sim.Core.Map;
using Sts2Sim.Core.Models;
using Sts2Sim.Core.Models.CardPools;
using Sts2Sim.Core.Models.Events;
using Sts2Sim.Core.Models.PotionPools;
using Sts2Sim.Core.Models.RelicPools;
using Sts2Sim.Core.Entities.Relics;
using Sts2Sim.Core.Rooms;
using Sts2Sim.Core.Runs;
using System.Reflection;

if (args.Length >= 2 && string.Equals(args[0], "--dump-map", StringComparison.OrdinalIgnoreCase))
{
    var dumpSeed = args[1];
    var dumpAscension = args.Length >= 3 && int.TryParse(args[2], out var parsedAsc) ? Math.Clamp(parsedAsc, 0, 10) : 0;
    var map = new MapCatalog().Create(dumpSeed, dumpAscension);
    var json = JsonSerializer.Serialize(map, new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    });
    var outIndex = Array.IndexOf(args, "--output");
    if (outIndex >= 0 && outIndex + 1 < args.Length)
        File.WriteAllText(args[outIndex + 1], json);
    else
        Console.WriteLine(json);
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<MapCatalog>();
var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/api/map", (string seed, int ascension, MapCatalog maps) => maps.Create(seed, ascension));
app.MapGet("/api/catalog", (MapCatalog maps) => maps.Catalog());
app.Run();

internal sealed class MapCatalog
{
    private readonly Lock _gate = new();
    private bool _initialized;
    private CatalogResponse? _catalog;

    public MapResponse Create(string seed, int ascension)
    {
        lock (_gate)
        {
            EnsureInitialized();
            var canonicalSeed = CanonicalizeSeed(seed);
            var run = new RunState(canonicalSeed, ascensionLevel: ascension);
            typeof(RunState).GetMethod("EnsureRoomsGenerated", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(run, null);
            var acts = new List<ActResponse>();
            for (var index = 0; index < run.Acts.Count; index++)
            {
                acts.Add(ReadAct(index + 1, run));
                if (index + 1 < run.Acts.Count) run.AdvanceToNextAct();
            }
            return new MapResponse(canonicalSeed, ascension, acts);
        }
    }

    private static string CanonicalizeSeed(string seed) =>
        seed.Trim().ToUpperInvariant().Replace('O', '0').Replace('I', '1');

    public CatalogResponse Catalog()
    {
        lock (_gate)
        {
            EnsureInitialized();
            return _catalog ??= BuildCatalog();
        }
    }

    private void EnsureInitialized()
    {
        if (_initialized) return;
        ModelDb.Init(ContentRegistry.AllTypes);
        _initialized = true;
    }

    private static CatalogResponse BuildCatalog()
    {
        var names = LoadNames();
        var images = LoadImages();
        return new CatalogResponse(
            Cards(),
            Relics(),
            Potions(),
            Events(),
            Ancients(),
            Encounters(),
            names,
            images);

        static IReadOnlyList<ContentResponse> Cards()
        {
            var pools = new (string Pool, CardPoolModel Model)[]
            {
                ("ironclad", new IroncladCardPool()),
                ("silent", new SilentCardPool()),
                ("defect", new DefectCardPool()),
                ("necrobinder", new NecrobinderCardPool()),
                ("regent", new RegentCardPool()),
                ("colorless", new ColorlessCardPool()),
                ("curse", new CurseCardPool()),
                ("status", new StatusCardPool()),
                ("fool", new FoolCardPool()),
            };
            var seen = new HashSet<string>();
            var cards = new List<ContentResponse>();
            foreach (var (pool, model) in pools)
            {
                foreach (var card in model.AllCards)
                {
                    if (!seen.Add(card.Id.Entry)) continue;
                    cards.Add(new ContentResponse(card.Id.Entry, pool, card.Rarity.ToString().ToLowerInvariant(), card.Type.ToString().ToLowerInvariant(), null, null, null, null, card.IsMultiplayerOnly));
                }
            }
            return cards;
        }

        static IReadOnlyList<ContentResponse> Relics()
        {
            var pools = new (string Pool, RelicPoolModel Model)[]
            {
                ("shared", SharedRelicPool.Instance),
                ("ironclad", new IroncladRelicPool()),
                ("silent", new SilentRelicPool()),
                ("defect", new DefectRelicPool()),
                ("necrobinder", new NecrobinderRelicPool()),
                ("regent", new RegentRelicPool()),
                ("fool", new FoolRelicPool()),
            };
            var seen = new HashSet<string>();
            var relics = new List<ContentResponse>();
            foreach (var (pool, model) in pools)
            {
                foreach (var relic in model.AllRelics)
                {
                    if (!seen.Add(relic.Id.Entry)) continue;
                    int? cost = relic.MerchantCost is > 0 and < 100000 ? relic.MerchantCost : null;
                    relics.Add(new ContentResponse(relic.Id.Entry, pool, relic.Rarity.ToString().ToLowerInvariant(), null, null, null, null, cost));
                }
            }
            foreach (var relic in ModelDb.All<RelicModel>().Where(relic => relic.Rarity == RelicRarity.Ancient))
            {
                if (!seen.Add(relic.Id.Entry)) continue;
                relics.Add(new ContentResponse(relic.Id.Entry, "ancient", "ancient", null, null, null, null, null));
            }
            foreach (var relic in ModelDb.All<RelicModel>().Where(relic => relic.Rarity == RelicRarity.Event))
            {
                if (!seen.Add(relic.Id.Entry)) continue;
                relics.Add(new ContentResponse(relic.Id.Entry, "event", "event", null, null, null, null, null));
            }
            return relics;
        }

        static IReadOnlyList<ContentResponse> Potions()
        {
            var pools = new (string Pool, PotionPoolModel Model)[]
            {
                ("shared", SharedPotionPool.Instance),
                ("ironclad", new IroncladPotionPool()),
                ("silent", new SilentPotionPool()),
                ("defect", new DefectPotionPool()),
                ("necrobinder", new NecrobinderPotionPool()),
                ("regent", new RegentPotionPool()),
                ("fool", new FoolPotionPool()),
            };
            var seen = new HashSet<string>();
            var potions = new List<ContentResponse>();
            foreach (var (pool, model) in pools)
            {
                foreach (var potion in model.AllPotions)
                {
                    if (!seen.Add(potion.Id.Entry)) continue;
                    potions.Add(new ContentResponse(potion.Id.Entry, pool, potion.Rarity.ToString().ToLowerInvariant(), null, null));
                }
            }
            return potions;
        }

        static IReadOnlyList<ContentResponse> Events()
        {
            var sharedActs = new Dictionary<string, int[]>
            {
                ["THE_LEGENDS_WERE_TRUE"] = [1],
                ["BRAIN_LEECH"] = [1, 2],
                ["ROOM_FULL_OF_CHEESE"] = [1, 2],
                ["TEA_MASTER"] = [1, 2],
                ["DOLL_ROOM"] = [2],
                ["MUSEUM_OF_TORTURE"] = [2],
                ["STONE_OF_ALL_TIME"] = [2],
                ["WELCOME_TO_WONGOS"] = [2],
                ["CRYSTAL_SPHERE"] = [2, 3],
                ["FAKE_MERCHANT"] = [2, 3],
                ["POTION_COURIER"] = [2, 3],
                ["RANWID_THE_ELDER"] = [2, 3],
                ["RELIC_TRADER"] = [2, 3],
                ["SYMBIOTE"] = [2, 3],
                ["SELF_HELP_BOOK"] = [1, 2, 3],
                ["SLIPPERY_BRIDGE"] = [1, 2, 3],
                ["THE_FUTURE_OF_POTIONS"] = [1, 2, 3],
                ["THIS_OR_THAT"] = [1, 2, 3],
                ["WAR_HISTORIAN_REPY"] = [],
            };
            var poolActs = new Dictionary<string, int>
            {
                ["overgrowth"] = 1,
                ["underdocks"] = 1,
                ["hive"] = 2,
                ["glory"] = 3,
            };
            var pools = new (string Pool, IReadOnlyList<Type> Types)[]
            {
                ("shared", SharedEventPool.All),
                ("overgrowth", Act1EventPool.All),
                ("underdocks", UnderdocksEventPool.All),
                ("hive", Act2EventPool.All),
                ("glory", Act3EventPool.All),
            };
            var byId = new Dictionary<string, (string PrimaryPool, List<string> Pools)>();
            foreach (var (pool, types) in pools)
            {
                foreach (var type in types)
                {
                    var id = ModelDb.GetId(type).Entry;
                    if (!byId.TryGetValue(id, out var entry))
                    {
                        entry = (pool, new List<string>());
                        byId[id] = entry;
                    }
                    if (!entry.Pools.Contains(pool)) entry.Pools.Add(pool);
                }
            }
            return byId.Select(kvp =>
            {
                var isShared = kvp.Value.Pools.Contains("shared");
                int[] acts = isShared
                    ? (sharedActs.TryGetValue(kvp.Key, out var sa) ? sa : [1, 2, 3])
                    : kvp.Value.Pools.Where(p => poolActs.ContainsKey(p)).Select(p => poolActs[p]).Distinct().Order().ToArray();
                return new ContentResponse(
                    kvp.Key,
                    kvp.Value.PrimaryPool,
                    isShared ? "shared" : "act",
                    null,
                    null,
                    kvp.Value.Pools,
                    acts);
            }).ToList();
        }

        static IReadOnlyList<ContentResponse> Ancients()
        {
            (Type Type, int[] Acts)[] entries =
            [
                (typeof(Neow), [1]),
                (typeof(Darv), [2, 3]),
                (typeof(Orobas), [2]),
                (typeof(Pael), [2]),
                (typeof(Tezcatara), [2]),
                (typeof(Nonupeipe), [3]),
                (typeof(Tanx), [3]),
                (typeof(Vakuu), [3]),
            ];
            return entries.Select(entry => new ContentResponse(
                ModelDb.GetId(entry.Type).Entry,
                "ancient",
                null,
                null,
                null,
                null,
                entry.Acts)).ToArray();
        }

        static IReadOnlyList<ContentResponse> Encounters()
        {
            var acts = new (string Act, ActDefinition Definition)[]
            {
                ("overgrowth", new Overgrowth()),
                ("underdocks", new Underdocks()),
                ("hive", new Hive()),
                ("glory", new Glory()),
            };
            var encounters = new List<ContentResponse>();
            foreach (var (act, definition) in acts)
            {
                Add(definition.MonsterEncounterCandidates, "monster");
                Add(definition.EliteEncounterCandidates, "elite");
                Add(definition.BossEncounterCandidates, "boss");

                void Add(IReadOnlyList<EncounterDefinition> source, string tier)
                {
                    foreach (var encounter in source)
                        encounters.Add(new ContentResponse(encounter.IdEntry, act, tier, null, null));
                }
            }
            return encounters;
        }
    }

    private static Dictionary<string, Dictionary<string, string>> LoadNames()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "assets", "names.json");
        if (!File.Exists(path)) path = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "assets", "names.json");
        if (!File.Exists(path)) return new();
        return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(path)) ?? new();
    }

    private static Dictionary<string, Dictionary<string, string>> LoadImages()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "assets", "manifest.json");
        if (!File.Exists(path)) path = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "assets", "manifest.json");
        if (!File.Exists(path)) return new();
        return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(path)) ?? new();
    }

    private static ActResponse ReadAct(int number, RunState run)
    {
        var map = run.Map;
        var points = map.GetAllMapPoints().Append(map.StartingMapPoint).Append(map.BossMapPoint);
        if (map.SecondBossMapPoint is { } secondPoint) points = points.Append(secondPoint);
        var nodes = points
            .Distinct()
            .OrderBy(point => point.coord.row)
            .ThenBy(point => point.coord.col)
            .Select(point => new NodeResponse(
                point.coord.row,
                point.coord.col,
                RoomName(point.PointType),
                point.Children.Select(child => new CoordinateResponse(child.coord.row, child.coord.col)).OrderBy(child => child.Row).ThenBy(child => child.Column).ToArray()))
            .ToArray();
        var actId = run.Act.GetType().Name.ToLowerInvariant();
        var generated = (Array)typeof(RunState).GetField("_generatedRooms", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(run)!;
        var rooms = generated.GetValue(number - 1)!;
        var boss = (EncounterDefinition)rooms.GetType().GetProperty("Boss")!.GetValue(rooms)!;
        var second = rooms.GetType().GetProperty("SecondBoss")!.GetValue(rooms) as EncounterDefinition;
        var ancient = (Type)rooms.GetType().GetProperty("Ancient")!.GetValue(rooms)!;
        return new ActResponse(
            number,
            actId,
            nodes,
            boss.IdEntry,
            second?.IdEntry,
            ModelDb.GetId(ancient).Entry);
    }

    private static string RoomName(MapPointType type) => type switch
    {
        MapPointType.Unknown => "unknown",
        MapPointType.Shop => "shop",
        MapPointType.Treasure => "treasure",
        MapPointType.RestSite => "restsite",
        MapPointType.Monster => "monster",
        MapPointType.Elite => "elite",
        MapPointType.Boss => "boss",
        MapPointType.Ancient => "ancient",
        _ => "unknown"
    };
}

internal sealed record MapResponse(string Seed, int Ascension, IReadOnlyList<ActResponse> Acts);
internal sealed record ActResponse(int Act, string Id, IReadOnlyList<NodeResponse> Nodes, string? Boss, string? SecondBoss, string? Ancient);
internal sealed record NodeResponse(int Row, int Column, string RoomType, IReadOnlyList<CoordinateResponse> Next);
internal sealed record CoordinateResponse(int Row, int Column);
internal sealed record CatalogResponse(
    IReadOnlyList<ContentResponse> Cards,
    IReadOnlyList<ContentResponse> Relics,
    IReadOnlyList<ContentResponse> Potions,
    IReadOnlyList<ContentResponse> Events,
    IReadOnlyList<ContentResponse> Ancients,
    IReadOnlyList<ContentResponse> Encounters,
    Dictionary<string, Dictionary<string, string>> Names,
    Dictionary<string, Dictionary<string, string>> Images);
internal sealed record ContentResponse(
    string Id,
    string Pool,
    string? Rarity,
    string? Type,
    string? Image,
    IReadOnlyList<string>? Pools = null,
    IReadOnlyList<int>? Acts = null,
    int? Cost = null,
    bool Multiplayer = false);
