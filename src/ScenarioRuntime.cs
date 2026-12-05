using System.Text.Json;
using System.Reflection;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Potions;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace ScenarioController;

/// <summary>
/// Owns scenario state and exposes small adapters for the game Hook layer.
/// The adapter methods deliberately accept game models only at the boundary so the
/// JSON engine remains testable without a game installation.
/// </summary>
public sealed class ScenarioRuntime
{
    private readonly ScenarioStore _store;
    private readonly FileSystemWatcher _watcher;
    private readonly object _loadGate = new();
    private DateTime _lastLoadedWriteUtc;
    public ScenarioEngine Engine { get; }
    public int CurrentAct { get; private set; } = 1;
    public int CurrentFloor { get; private set; }
    public ScenarioDecision? CurrentRoomDecision { get; private set; }
    public ScenarioSet? CurrentRoomSet => CurrentRoomDecision?.Set;

    public void SetCurrentRoomDecision(ScenarioDecision? value) => CurrentRoomDecision = value;

    public ScenarioRuntime(ScenarioStore store)
    {
        _store = store;
        Engine = new ScenarioEngine(store);
        _watcher = new FileSystemWatcher(store.ScenarioDirectory, "active.json")
        { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName };
        _watcher.Changed += (_, _) => TryAutoLoad();
        _watcher.Created += (_, _) => TryAutoLoad();
        _watcher.EnableRaisingEvents = true;
        TryAutoLoad();
    }

    public void LoadScenario(string path, string runFingerprint) => Engine.Load(path, runFingerprint);

    public void ObserveRun(RunState state)
    {
        CurrentAct = state.CurrentActIndex + 1;
        CurrentFloor = state.ActFloor;
    }

    public void ExportActive(string path)
    {
        if (Engine.Document == null) throw new InvalidOperationException("No scenario is loaded.");
        _store.Export(path, Engine.Document);
    }

    private void TryAutoLoad()
    {
        var path = Path.Combine(_store.ScenarioDirectory, "active.json");
        if (!File.Exists(path)) return;
        try
        {
            var writeUtc = File.GetLastWriteTimeUtc(path);
            lock (_loadGate)
            {
                if (writeUtc <= _lastLoadedWriteUtc) return;
                _lastLoadedWriteUtc = writeUtc;
            }
            LoadScenario(path, "live");
            MainFile.Logger.Info($"Loaded scenario {Engine.Document?.Id} from active.json.");
        }
        catch (Exception ex)
        {
            MainFile.Logger.Warn($"Scenario load failed: {ex.Message}");
        }
    }

    public void ApplyShop(MerchantInventory inventory)
    {
        var player = inventory.Player;
        var coord = ScenarioHooks.CurrentMapCoordinate();
        var decision = Engine.Resolve(new RunContext
        {
            Act = player.RunState.CurrentActIndex + 1,
            Floor = player.RunState.ActFloor,
            Row = coord.Row,
            Column = coord.Column,
            RoomType = "shop",
            VisitIndex = Engine.UpcomingVisit("shop")
        }) ?? Engine.Resolve(new RunContext
        {
            Act = player.RunState.CurrentActIndex + 1,
            Floor = player.RunState.ActFloor,
            Row = coord.Row,
            Column = coord.Column,
            RoomType = ""
        });
        var plan = decision?.Set.Shop;
        if (plan == null) return;

        MainFile.Logger.Info($"Applying shop plan with {plan.Cards.Count} cards, {plan.Relics.Count} relics, and {plan.Potions.Count} potions.");

        var cardEntries = inventory.CardEntries.ToList();
        for (var i = 0; i < cardEntries.Count; i++)
        {
            var plannedCard = i < plan.Cards.Count ? plan.Cards[i] : null;
            if (plannedCard == null || string.IsNullOrWhiteSpace(plannedCard.Id)) continue;
            var result = new CardCreationResult(player.RunState.CreateCard(
                ModelDb.GetById<CardModel>(new ModelId(ModelId.SlugifyCategory<CardModel>(), plannedCard.Id.ToUpperInvariant())), player));
            SetPrivateProperty(cardEntries[i], "CreationResult", result);
            if (result != null)
            {
                cardEntries[i].CalcCost();
                if (plannedCard!.Price is { } customCardPrice)
                    SetPrivateField(cardEntries[i], "_cost", customCardPrice);
            }
        }

        var relicEntries = inventory.RelicEntries.ToList();
        for (var i = 0; i < relicEntries.Count; i++)
        {
            var plannedRelic = i < plan.Relics.Count ? plan.Relics[i] : null;
            if (plannedRelic == null || string.IsNullOrWhiteSpace(plannedRelic.Id)) continue;
            var model = ModelDb.GetById<RelicModel>(new ModelId(
                ModelId.SlugifyCategory<RelicModel>(), plannedRelic.Id.ToUpperInvariant())).ToMutable();
            SetPrivateProperty(relicEntries[i], "Model", model);
            if (model != null)
            {
                relicEntries[i].CalcCost();
                if (plannedRelic!.Price is { } customRelicPrice)
                    SetPrivateField(relicEntries[i], "_cost", customRelicPrice);
            }
        }

        var potionEntries = inventory.PotionEntries.ToList();
        for (var i = 0; i < potionEntries.Count; i++)
        {
            var plannedPotion = i < plan.Potions.Count ? plan.Potions[i] : null;
            if (plannedPotion == null || string.IsNullOrWhiteSpace(plannedPotion.Id)) continue;
            var model = ModelDb.GetById<PotionModel>(new ModelId(
                ModelId.SlugifyCategory<PotionModel>(), plannedPotion.Id.ToUpperInvariant())).ToMutable();
            SetPrivateProperty(potionEntries[i], "Model", model);
            if (model != null)
            {
                potionEntries[i].CalcCost();
                if (plannedPotion!.Price is { } customPotionPrice)
                    SetPrivateField(potionEntries[i], "_cost", customPotionPrice);
            }
        }
        MainFile.Logger.Info("Applied shop plan.");
    }

    private static void SetPrivateProperty(object target, string name, object? value)
    {
        var property = target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingMemberException(target.GetType().FullName, name);
        property.SetValue(target, value);
    }

    private static void SetPrivateField(object target, string name, object value)
    {
        var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(target.GetType().FullName, name);
        field.SetValue(target, value);
    }

    public ScenarioDecision? OnRoom(int act, int floor, string roomType, string? eventId = null)
    {
        var visit = Engine.Visit(roomType);
        return Engine.Resolve(new RunContext
        {
            Act = act,
            Floor = floor,
            RoomType = roomType,
            VisitIndex = visit,
            Event = eventId
        });
    }

    public void OnEventOption(string eventId, string optionId) => Engine.RecordOption(eventId, optionId);

    public static string Describe(ScenarioDecision decision) =>
        JsonSerializer.Serialize(new { step = decision.Step.Id, set = decision.Set }, ScenarioJson.Options);
}
