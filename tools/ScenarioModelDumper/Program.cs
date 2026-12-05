using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;

var outputPath = args.Length > 0 ? args[0] : "/tmp/sts2-models-dump.json";
var pckPath = args.Length > 1
    ? args[1]
    : Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "Library/Application Support/Steam/steamapps/common/Slay the Spire 2/SlayTheSpire2.app/Contents/Resources/Slay the Spire 2.pck");

// 1. Bootstrap LocManager with zhs localization tables directly from the Godot .pck
BootstrapLocManagerFromPck(pckPath);

// 2. Initialize ModelDb without ModManager
var sts2Asm = typeof(ModelDb).Assembly;
var modelTypes = sts2Asm.GetTypes()
    .Where(t => !t.IsAbstract && typeof(AbstractModel).IsAssignableFrom(t))
    .ToArray();
ModelDb.Init(modelTypes);

static void BootstrapLocManagerFromPck(string packPath)
{
    if (!File.Exists(packPath)) return;
    var locTables = new Dictionary<string, LocTable>(StringComparer.OrdinalIgnoreCase);
    var locTableCtor = typeof(LocTable).GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
        .FirstOrDefault(c => c.GetParameters().Length == 3);

    using (var fs = File.OpenRead(packPath))
    using (var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: true))
    {
        var magic = Encoding.ASCII.GetString(br.ReadBytes(4));
        if (magic != "GDPC") return;
        br.ReadUInt32(); br.ReadUInt32(); br.ReadUInt32(); br.ReadUInt32(); br.ReadUInt32();
        var fileBase = br.ReadUInt64();
        var directoryOffset = br.ReadUInt64();
        fs.Seek((long)directoryOffset, SeekOrigin.Begin);
        var count = br.ReadUInt32();
        var entries = new List<(string Path, long Offset, long Size)>();
        for (uint i = 0; i < count; i++)
        {
            var len = br.ReadUInt32();
            var rawPath = br.ReadBytes((int)len);
            var nul = Array.IndexOf(rawPath, (byte)0);
            var path = Encoding.UTF8.GetString(rawPath, 0, nul >= 0 ? nul : rawPath.Length);
            var off = br.ReadUInt64();
            var sz = br.ReadUInt64();
            br.ReadBytes(20);
            if (path.StartsWith("localization/zhs/", StringComparison.Ordinal) && path.EndsWith(".json", StringComparison.Ordinal))
                entries.Add((path, (long)(fileBase + off), (long)sz));
        }

        foreach (var (path, offset, size) in entries)
        {
            fs.Seek(offset, SeekOrigin.Begin);
            var bytes = br.ReadBytes((int)size);
            var tableName = Path.GetFileNameWithoutExtension(path);
            var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(bytes);
            if (dict == null || locTableCtor == null) continue;
            var table = (LocTable)locTableCtor.Invoke([tableName, dict, null]);
            locTables[tableName] = table;
        }
    }

    var mgr = (LocManager)RuntimeHelpers.GetUninitializedObject(typeof(LocManager));
    var lmType = typeof(LocManager);
    lmType.GetField("_tables", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(mgr, locTables);
    lmType.GetField("_engTables", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(mgr, locTables);
    lmType.GetField("<Language>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(mgr, "zhs");
    lmType.GetField("<CultureInfo>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(mgr, CultureInfo.GetCultureInfo("zh-CN"));
    lmType.GetField("<StringComparer>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(mgr, StringComparer.OrdinalIgnoreCase);
    var loadFmt = lmType.GetMethod("LoadLocFormatters", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance);
    if (loadFmt != null) loadFmt.Invoke(loadFmt.IsStatic ? null : mgr, null);
    lmType.GetField("<Instance>k__BackingField", BindingFlags.NonPublic | BindingFlags.Static)?.SetValue(null, mgr);
    Console.WriteLine($"LocManager tables={locTables.Count}, instance={LocManager.Instance != null}");
}

static Dictionary<string, object> SafeReadVars(DynamicVarSet? varSet)
{
    var dict = new Dictionary<string, object>();
    if (varSet == null) return dict;
    foreach (var kv in varSet)
    {
        var val = kv.Value;
        if (val is StringVar sv) dict[kv.Key] = sv.StringValue ?? "";
        else dict[kv.Key] = val.BaseValue;
    }
    return dict;
}

static string FormatCardCost(CardModel card)
{
    if (card.EnergyCost.CostsX) return "X";
    var v = card.EnergyCost.GetWithModifiers(CostModifiers.None);
    return v < 0 ? "不可打出" : v.ToString();
}

static string NormalizePool(string? raw)
{
    if (string.IsNullOrWhiteSpace(raw)) return "other";
    var s = raw.ToLowerInvariant();
    foreach (var suffix in new[] { "_card_pool", "_relic_pool", "_potion_pool", "_pool" })
        if (s.EndsWith(suffix, StringComparison.Ordinal)) s = s[..^suffix.Length];
    return s;
}

var cardRows = new List<object>();
var cardErrors = new List<string>();
foreach (var c in ModelDb.AllCards.OrderBy(x => x.Id.Entry))
{
    try
    {
        var m = (CardModel)c.ToMutable();
        var baseCost = FormatCardCost(m);
        var baseStar = m.CanonicalStarCost;
        var baseKw = m.Keywords.Select(k => k.ToString()).OrderBy(x => x).ToList();
        var baseVars = SafeReadVars(m.DynamicVars);

        string upgCost = baseCost;
        int upgStar = baseStar;
        List<string> upgKw = [.. baseKw];
        Dictionary<string, object> upgVars = new(baseVars);
        bool canUpgrade = false;
        try
        {
            if (m.MaxUpgradeLevel > 0)
            {
                m.UpgradeInternal();
                canUpgrade = true;
                upgCost = FormatCardCost(m);
                upgStar = m.CanonicalStarCost;
                upgKw = m.Keywords.Select(k => k.ToString()).OrderBy(x => x).ToList();
                upgVars = SafeReadVars(m.DynamicVars);
            }
        }
        catch { }

        cardRows.Add(new
        {
            id = c.Id.Entry,
            pool = NormalizePool(c.Pool?.Id.Entry),
            type = c.Type.ToString(),
            rarity = c.Rarity.ToString(),
            target = c.TargetType.ToString(),
            multiplayer = c.MultiplayerConstraint != CardMultiplayerConstraint.None,
            canUpgrade,
            cost = baseCost,
            upgradedCost = upgCost,
            starCost = baseStar >= 0 ? (int?)baseStar : null,
            upgradedStarCost = upgStar >= 0 ? (int?)upgStar : null,
            keywords = baseKw,
            upgradedKeywords = upgKw,
            vars = baseVars,
            upgradedVars = upgVars
        });
    }
    catch (Exception ex)
    {
        cardErrors.Add($"{c.Id.Entry}: {ex.GetType().Name}: {ex.Message}");
    }
}

var relicRows = new List<object>();
var relicErrors = new List<string>();
foreach (var r in ModelDb.AllRelics.OrderBy(x => x.Id.Entry))
{
    try
    {
        var m = (RelicModel)r.ToMutable();
        relicRows.Add(new
        {
            id = r.Id.Entry,
            pool = NormalizePool(r.Pool?.Id.Entry),
            rarity = r.Rarity.ToString(),
            vars = SafeReadVars(m.DynamicVars)
        });
    }
    catch (Exception ex)
    {
        relicErrors.Add($"{r.Id.Entry}: {ex.GetType().Name}: {ex.Message}");
        relicRows.Add(new
        {
            id = r.Id.Entry,
            pool = NormalizePool(r.Pool?.Id.Entry),
            rarity = r.Rarity.ToString(),
            vars = new Dictionary<string, object>()
        });
    }
}

var potionRows = new List<object>();
var potionErrors = new List<string>();
foreach (var p in ModelDb.AllPotions.OrderBy(x => x.Id.Entry))
{
    try
    {
        var m = (PotionModel)p.ToMutable();
        potionRows.Add(new
        {
            id = p.Id.Entry,
            pool = NormalizePool(p.Pool?.Id.Entry),
            rarity = p.Rarity.ToString(),
            usage = p.Usage.ToString(),
            target = p.TargetType.ToString(),
            vars = SafeReadVars(m.DynamicVars)
        });
    }
    catch (Exception ex)
    {
        potionErrors.Add($"{p.Id.Entry}: {ex.GetType().Name}: {ex.Message}");
        potionRows.Add(new
        {
            id = p.Id.Entry,
            pool = NormalizePool(p.Pool?.Id.Entry),
            rarity = p.Rarity.ToString(),
            usage = p.Usage.ToString(),
            target = p.TargetType.ToString(),
            vars = new Dictionary<string, object>()
        });
    }
}

var eventRows = new List<object>();
var eventErrors = new List<string>();
foreach (var e in ModelDb.AllEvents.OrderBy(x => x.Id.Entry))
{
    Dictionary<string, object> vars = [];
    try
    {
        var m = (EventModel)e.ToMutable();
        vars = SafeReadVars(m.DynamicVars);
    }
    catch (Exception ex)
    {
        eventErrors.Add($"{e.Id.Entry}: {ex.GetType().Name}: {ex.Message}");
    }
    eventRows.Add(new
    {
        id = e.Id.Entry,
        isShared = e.IsShared,
        isAncient = e is AncientEventModel,
        vars
    });
}

var payload = new
{
    counts = new { cards = cardRows.Count, relics = relicRows.Count, potions = potionRows.Count, events = eventRows.Count },
    errors = new { cards = cardErrors, relics = relicErrors, potions = potionErrors, events = eventErrors },
    cards = cardRows,
    relics = relicRows,
    potions = potionRows,
    events = eventRows
};

File.WriteAllText(outputPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Dumped cards={cardRows.Count} (err={cardErrors.Count}), relics={relicRows.Count} (err={relicErrors.Count}), potions={potionRows.Count} (err={potionErrors.Count}), events={eventRows.Count} (err={eventErrors.Count})");
