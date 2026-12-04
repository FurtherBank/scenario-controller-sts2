using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Modding;
using System.Reflection;
using MegaCrit.Sts2.Core.Rewards;

namespace ScenarioController;

/// <summary>
/// Runtime adapter for the v0.111.0 run-state hooks. The engine owns no game objects.
/// This adapter converts IDs from the JSON document into mutable game models at the
/// last responsible moment, so a failed ID is reported before the original result is
/// silently replaced.
/// </summary>
public sealed class ScenarioHooks : AbstractModel
{
    public override bool ShouldReceiveCombatHooks => false;

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.EnterRoom))]
    private static class EnterRoomPatch
    {
        private static void Prefix(RunManager __instance)
        {
            var state = __instance.GetType().GetField("<State>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(__instance) as RunState;
            if (state != null) MainFile.Runtime.ObserveRun(state);
        }
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.EnterMapCoord))]
    private static class EnterMapCoordPatch
    {
        private static void Prefix(RunManager __instance, MapCoord coord)
        {
            var state = __instance.DebugOnlyGetState();
            if (state == null) return;
            MainFile.Runtime.ObserveRun(state);
            var point = state.Map.GetPoint(coord);
            if (point == null || point.PointType is MapPointType.Ancient or MapPointType.Boss) return;
            var originalRoomType = NormalizePointType(point.PointType);
            var decision = MainFile.Runtime.Engine.Peek(new RunContext
            {
                Act = MainFile.Runtime.CurrentAct,
                Floor = MainFile.Runtime.CurrentFloor,
                Row = coord.row,
                Column = coord.col,
                RoomType = originalRoomType
            });
            if (decision?.Set.RoomType is not { Length: > 0 } targetRoomType) return;
            if (!TryParseMutablePointType(targetRoomType, out var targetPointType)) return;
            if (point.PointType != targetPointType)
            {
                point.PointType = targetPointType;
                MainFile.Logger.Info($"Overrode map point ({coord.row},{coord.col}) from {originalRoomType} to {targetRoomType}.");
            }
        }
    }

    [HarmonyPatch(typeof(RunManager), "RollRoomTypeFor")]
    private static class RollRoomTypeForPatch
    {
        private static void Postfix(MapPointType pointType, ref RoomType __result)
        {
            if (pointType != MapPointType.Unknown) return;
            var coord = CurrentMapCoordinate();
            var decision = PeekCoordinateAware(new RunContext
            {
                Act = MainFile.Runtime.CurrentAct,
                Floor = MainFile.Runtime.CurrentFloor,
                Row = coord.Row,
                Column = coord.Column,
                RoomType = "unknown"
            });
            var outcome = decision?.Set.UnknownOutcome?.ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(outcome)) return;
            __result = outcome switch
            {
                "event" => RoomType.Event,
                "monster" => RoomType.Monster,
                "shop" => RoomType.Shop,
                "treasure" => RoomType.Treasure,
                _ => __result
            };
            MainFile.Logger.Info($"Overrode unknown room outcome at ({coord.Row},{coord.Column}) to {__result}.");
        }
    }

    [HarmonyPatch(typeof(TreasureRoomRelicSynchronizer), nameof(TreasureRoomRelicSynchronizer.BeginRelicPicking))]
    private static class TreasureRelicPatch
    {
        private static void Postfix(TreasureRoomRelicSynchronizer __instance)
        {
            var coord = CurrentMapCoordinate();
            var decision = PeekCoordinateAware(new RunContext
            {
                Act = MainFile.Runtime.CurrentAct,
                Floor = MainFile.Runtime.CurrentFloor,
                Row = coord.Row,
                Column = coord.Column,
                RoomType = "treasure"
            });
            if (decision?.Set.Relic is not { Length: > 0 } relicId) return;
            var field = __instance.GetType().GetField("_currentRelics", BindingFlags.Instance | BindingFlags.NonPublic);
            if (field?.GetValue(__instance) is not List<RelicModel> relics || relics.Count == 0) return;
            var model = ModelDb.GetById<RelicModel>(new ModelId(
                ModelId.SlugifyCategory<RelicModel>(), relicId.ToUpperInvariant())).ToMutable();
            relics[0] = model;
            MainFile.Runtime.Engine.MarkApplied(decision.Step.Id);
            MainFile.Logger.Info($"Applied treasure relic '{relicId}' at ({coord.Row},{coord.Column}).");
        }
    }

    private static string NormalizePointType(MapPointType pointType) => pointType switch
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

    private static bool TryParseMutablePointType(string roomType, out MapPointType pointType)
    {
        pointType = roomType.ToLowerInvariant() switch
        {
            "monster" => MapPointType.Monster,
            "elite" => MapPointType.Elite,
            "restsite" => MapPointType.RestSite,
            "unknown" => MapPointType.Unknown,
            "shop" => MapPointType.Shop,
            "treasure" => MapPointType.Treasure,
            _ => MapPointType.Unassigned
        };
        return pointType != MapPointType.Unassigned;
    }

    public override Task BeforeRoomEntered(AbstractRoom room)
    {
        var roomType = NormalizeRoomType(room);
        var coordinate = CurrentMapCoordinate();
        MainFile.Runtime.Engine.Visit(roomType);
        var context = new RunContext
        {
            Act = MainFile.Runtime.CurrentAct,
            Floor = MainFile.Runtime.CurrentFloor,
            Row = coordinate.Row,
            Column = coordinate.Column,
            RoomType = roomType,
            VisitIndex = MainFile.Runtime.Engine.CurrentVisit(roomType)
        };
        var decision = PeekCoordinateAware(context);
        if (decision?.Set.EventRandomization != null)
            MainFile.Runtime.SetActiveEventRandomization(decision.Set.EventRandomization);
        var encounterId = decision?.Set.Encounter ?? (roomType == "boss" ? decision?.Set.Boss : null);
        if (encounterId is { Length: > 0 } && room is CombatRoom combatRoom)
        {
            if (!HasDeferredCombatRewards(decision!.Set))
                MainFile.Runtime.Engine.Resolve(context);
            ReplaceEncounter(combatRoom, encounterId);
            MainFile.Logger.Info($"Applied encounter '{encounterId}' at {roomType} visit {context.VisitIndex}.");
        }
        if (decision?.Set.Event is { Length: > 0 } eventId && room is EventRoom eventRoom)
        {
            MainFile.Runtime.Engine.Resolve(context);
            var replacement = ReplaceEvent(eventRoom, eventId);
            ApplyEventRandomization(replacement, decision.Set.EventRandomization);
            MainFile.Runtime.SetActiveEventRandomization(decision.Set.EventRandomization);
            MainFile.Logger.Info($"Applied event '{eventId}' at visit {context.VisitIndex}.");
        }
        return Task.CompletedTask;
    }

    private static bool HasDeferredCombatRewards(ScenarioSet set) =>
        (set.Cards != null && set.Cards.Any(id => !string.IsNullOrWhiteSpace(id))) ||
        !string.IsNullOrWhiteSpace(set.Potion) ||
        set.ClearPotion ||
        !string.IsNullOrWhiteSpace(set.Relic);

    private static ScenarioDecision? PeekCoordinateAware(RunContext context) =>
        MainFile.Runtime.Engine.Peek(context) ??
        MainFile.Runtime.Engine.Peek(new RunContext
        {
            Act = context.Act,
            Floor = context.Floor,
            Row = context.Row,
            Column = context.Column,
            RoomType = "",
            VisitIndex = context.VisitIndex
        });

    private static string NormalizeRoomType(AbstractRoom room) => room switch
    {
        EventRoom => "unknown",
        MerchantRoom => "shop",
        _ => room.RoomType.ToString().ToLowerInvariant()
    };

    internal static ScenarioMapCoordinate CurrentMapCoordinate()
    {
        var state = RunManager.Instance.DebugOnlyGetState();
        var visited = state?.GetType().GetField("_visitedMapCoords", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(state) as System.Collections.IEnumerable;
        var last = visited?.Cast<object>().LastOrDefault();
        if (last == null) return new ScenarioMapCoordinate(0, 0);
        var type = last.GetType();
        var row = (int)(type.GetField("row")?.GetValue(last) ?? 0);
        var column = (int)(type.GetField("col")?.GetValue(last) ?? 0);
        return new ScenarioMapCoordinate(row, column);
    }

    private static void ApplyEventRandomization(EventModel eventModel, ScenarioEventRandomization? plan)
    {
        if (plan == null) return;
        var eventName = eventModel.GetType().Name;
        try
        {
        if (plan.Dolls is { Count: > 0 })
            SetDollChoices(eventModel, plan.Dolls);
        if (!string.IsNullOrWhiteSpace(plan.TinkerTimeType))
            SetEnumMember(eventModel, ["_tinkerTimeType", "TinkerTimeType", "_chosenCardType", "ChosenCardType", "_cardType"], plan.TinkerTimeType, "TinkerTimeType");
        if (plan.TinkerTimeRiders is { Count: > 0 })
            SetEnumPoolMember(eventModel, ["_tinkerTimeRider", "TinkerTimeRider"], plan.TinkerTimeRiders, "TinkerTimeRider");
        if (!string.IsNullOrWhiteSpace(plan.TrialCase))
            SetScalarMember(eventModel, ["_trialStoryKey", "TrialStoryKey"], plan.TrialCase, "TrialCase");
        if (!string.IsNullOrWhiteSpace(plan.MuseumExhibit))
            SetRelicMember(eventModel, ["_offeredRelic", "OfferedRelic"], plan.MuseumExhibit, "MuseumExhibit");
        if (plan.Relics is { Count: > 0 })
            SetCollectionMembersByName(eventModel, BuildModels<RelicModel>(plan.Relics), ["relic", "doll", "exhibit"], "relic pool");
        if (plan.Cards is { Count: > 0 })
            SetCollectionMembersByName(eventModel, BuildModels<CardModel>(plan.Cards), ["card", "power"], "card pool");
        if (plan.Potions is { Count: > 0 })
            SetCollectionMembersByName(eventModel, BuildModels<PotionModel>(plan.Potions), ["potion"], "potion pool");
        if (plan.Curses is { Count: > 0 })
            SetCollectionMembersByName(eventModel, BuildModels<CardModel>(plan.Curses), ["curse"], "curse pool");
            MainFile.Logger.Info($"Applied event randomization for {eventName}.");
        }
        catch (Exception ex)
        {
            MainFile.Logger.Warn($"Event randomization for {eventName} was skipped: {ex.Message}");
        }
    }

    private static void SetDollChoices(object eventModel, IReadOnlyList<string> ids)
    {
        var field = eventModel.GetType().GetField("_dolls", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        if (field == null || !field.FieldType.IsArray) throw new MissingFieldException(eventModel.GetType().FullName, "_dolls");
        var elementType = field.FieldType.GetElementType()!;
        var choices = Array.CreateInstance(elementType, ids.Count);
        for (var i = 0; i < ids.Count; i++)
        {
            var choice = Activator.CreateInstance(elementType, true)!;
            var relicField = elementType.GetField("relic", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                ?? throw new MissingFieldException(elementType.FullName, "relic");
            relicField.SetValue(choice, BuildModels<RelicModel>([ids[i]])[0]);
            choices.SetValue(choice, i);
        }
        field.SetValue(eventModel, choices);
        MainFile.Logger.Info($"Applied dolls on {eventModel.GetType().Name}._dolls.");
    }

    private static void SetRelicMember(object target, string[] names, string id, string label)
    {
        var relic = BuildModels<RelicModel>([id])[0];
        SetMember(target, names, member => member.IsAssignableFrom(relic.GetType()) ? relic : null, label);
    }

    private static void ApplyRelicRandomization(object relic, ScenarioEventRandomization plan)
    {
        var typeName = relic.GetType().Name;
        try
        {
        if (plan.Relics is { Count: > 0 } && typeName is "ToyBox" or "SmallCapsule" or "LargeCapsule")
        {
            SetCollectionMembersByName(relic, BuildModels<RelicModel>(plan.Relics), ["relic", "option", "pool"], "relic pool");
            SetScalarMember(relic, ["SmallCapsuleOption", "LargeCapsuleOption", "RelicOption"], plan.Relics[0], "relic option");
        }
            if (plan.Curses is { Count: > 0 } && typeName == "NeowsBones")
                SetCollectionMembersByName(relic, BuildModels<CardModel>(plan.Curses), ["card", "curse", "pool"], "curse pool");
        }
        catch (Exception ex)
        {
            MainFile.Logger.Warn($"Special relic randomization for {typeName} was skipped: {ex.Message}");
        }
    }

    private static List<T> BuildModels<T>(IEnumerable<string> ids) where T : AbstractModel
    {
        return ids.Select(id =>
        {
            var model = ModelDb.GetById<T>(new ModelId(ModelId.SlugifyCategory<T>(), id.ToUpperInvariant()));
            var mutable = model.GetType().GetMethod("ToMutable", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.Invoke(model, null);
            return (T)(mutable ?? model);
        }).ToList();
    }

    private static void SetEnumPoolMember(object target, string[] names, IEnumerable<string> values, string label)
    {
        var value = values.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(value)) SetEnumMember(target, names, value, label);
    }

    private static void SetEnumMember(object target, string[] names, string value, string label) =>
        SetMember(target, names, member => member.IsEnum ? Enum.Parse(member, value, true) : null, label);

    private static void SetScalarMember(object target, string[] names, string value, string label) =>
        SetMember(target, names, member => member == typeof(string) ? value : member.IsEnum ? Enum.Parse(member, value, true) : null, label);

    private static void SetCollectionMember<T>(object target, string[] names, List<T> values, string label) where T : AbstractModel =>
        SetMember(target, names, member => ConvertCollection(member, values), label);

    private static void SetCollectionMembersByName<T>(object target, List<T> values, string[] nameParts, string label) where T : AbstractModel
    {
        var type = target.GetType();
        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
        {
            if (!nameParts.Any(part => field.Name.Contains(part, StringComparison.OrdinalIgnoreCase))) continue;
            var converted = ConvertCollection(field.FieldType, values);
            if (converted != null) field.SetValue(target, converted);
        }
        foreach (var property in type.GetProperties(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
        {
            if (!property.CanWrite || !nameParts.Any(part => property.Name.Contains(part, StringComparison.OrdinalIgnoreCase))) continue;
            var converted = ConvertCollection(property.PropertyType, values);
            if (converted != null) property.SetValue(target, converted);
        }
        MainFile.Logger.Info($"Applied {label} on {type.Name}.");
    }

    private static void SetMember(object target, IEnumerable<string> names, Func<Type, object?> convert, string label)
    {
        var type = target.GetType();
        foreach (var name in names)
        {
            var field = type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (field != null)
            {
                var value = convert(field.FieldType);
                if (value != null) { field.SetValue(target, value); MainFile.Logger.Info($"Applied {label} on {type.Name}.{name}."); return; }
            }
            var property = type.GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (property?.CanWrite == true)
            {
                var value = convert(property.PropertyType);
                if (value != null) { property.SetValue(target, value); MainFile.Logger.Info($"Applied {label} on {type.Name}.{name}."); return; }
            }
        }
        MainFile.Logger.Warn($"Could not apply {label}: no writable member found on {type.Name}.");
    }

    private static object? ConvertCollection<T>(Type targetType, List<T> values)
    {
        if (targetType.IsArray && targetType.GetElementType()?.IsAssignableFrom(typeof(T)) == true)
            return values.ToArray();
        if (targetType.IsAssignableFrom(values.GetType())) return values;
        if (targetType.IsGenericType && targetType.GetGenericArguments()[0].IsAssignableFrom(typeof(T)))
            return values;
        return null;
    }

    private static EventModel ReplaceEvent(EventRoom room, string eventId)
    {
        var canonical = ModelDb.GetById<EventModel>(new ModelId(
            ModelId.SlugifyCategory<EventModel>(), eventId.ToUpperInvariant()));
        var field = room.GetType().GetField("<CanonicalEvent>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(room.GetType().FullName, "<CanonicalEvent>k__BackingField");
        var replacement = canonical.ToMutable();
        field.SetValue(room, replacement);
        return replacement;
    }

    private static void ReplaceEncounter(CombatRoom room, string encounterId)
    {
        var canonical = ModelDb.GetById<EncounterModel>(new ModelId(
            ModelId.SlugifyCategory<EncounterModel>(), encounterId.ToUpperInvariant()));
        var mutable = canonical.ToMutable();
        var property = room.GetType().GetProperty("Encounter", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (property?.SetMethod != null)
        {
            property.SetValue(room, mutable);
            return;
        }
        var field = room.GetType().GetField("_encounter", BindingFlags.Instance | BindingFlags.NonPublic);
        if (field != null)
        {
            field.SetValue(room, mutable);
            return;
        }
        throw new InvalidOperationException("CombatRoom.Encounter is not writable in this game version.");
    }

    public override EventModel ModifyNextEvent(EventModel currentEvent)
    {
        var decision = MainFile.Runtime.Engine.Resolve(new RunContext
        {
            Act = 0,
            Floor = 0,
            RoomType = "unknown",
            VisitIndex = MainFile.Runtime.Engine.UpcomingVisit("event")
        });
        if (decision?.Set.Event is not { Length: > 0 } eventId)
            return currentEvent;

        var replacement = ModelDb.GetById<EventModel>(new ModelId(
            ModelId.SlugifyCategory<EventModel>(), eventId.ToUpperInvariant())).ToMutable();
        ApplyEventRandomization(replacement, decision.Set.EventRandomization);
        MainFile.Runtime.SetActiveEventRandomization(decision.Set.EventRandomization);
        MainFile.Logger.Info($"Applied event '{eventId}'.");
        return replacement;
    }

    public override bool TryModifyCardRewardOptions(
        Player player,
        List<CardCreationResult> cardRewardOptions,
        CardCreationOptions creationOptions)
    {
        var coordinate = CurrentMapCoordinate();
        var coordDecision = MainFile.Runtime.Engine.Peek(new RunContext
        {
            Act = player.RunState.CurrentActIndex + 1,
            Floor = player.RunState.ActFloor,
            Row = coordinate.Row,
            Column = coordinate.Column,
            RoomType = ""
        });
        var decision = coordDecision?.Set.Cards != null && coordDecision.Set.Cards.Any(id => !string.IsNullOrWhiteSpace(id))
            ? coordDecision
            : MainFile.Runtime.Engine.Resolve(new RunContext
        {
            Act = player.RunState.CurrentActIndex + 1,
            Floor = player.RunState.ActFloor,
            Row = coordinate.Row,
            Column = coordinate.Column,
            RoomType = "card_reward",
            VisitIndex = MainFile.Runtime.Engine.UpcomingVisit("card_reward")
        });
        if (decision?.Set.Cards is not { Count: > 0 } cards || !cards.Any(id => !string.IsNullOrWhiteSpace(id)))
            return false;

        for (var i = 0; i < cards.Count; i++)
        {
            var cardId = cards[i];
            if (string.IsNullOrWhiteSpace(cardId)) continue;
            var canonical = ModelDb.GetById<CardModel>(new ModelId(
                ModelId.SlugifyCategory<CardModel>(), cardId.ToUpperInvariant()));
            var result = new CardCreationResult(player.RunState.CreateCard(canonical, player));
            if (i < cardRewardOptions.Count)
                cardRewardOptions[i] = result;
            else
                cardRewardOptions.Add(result);
        }
        MainFile.Logger.Info($"Applied card reward [{string.Join(", ", cards.Select(c => c ?? "<vanilla>"))}].");
        return true;
    }

    public override bool TryModifyRewards(Player player, List<Reward> rewards, AbstractRoom? room)
    {
        if (room is not CombatRoom) return false;
        var coordinate = CurrentMapCoordinate();
        var act = player.RunState.CurrentActIndex + 1;
        var context = new RunContext
        {
            Act = act,
            Floor = player.RunState.ActFloor,
            Row = coordinate.Row,
            Column = coordinate.Column,
            RoomType = NormalizeRoomType(room)
        };
        var decision = PeekCoordinateAware(context);
        if (decision == null) return false;
        var set = decision.Set;
        var modified = false;
        var isAct3Boss = act == 3 && room.RoomType == RoomType.Boss;

        if (!isAct3Boss)
        {
            if (set.ClearPotion)
            {
                if (rewards.RemoveAll(r => r is PotionReward) > 0) modified = true;
            }
            else if (!string.IsNullOrWhiteSpace(set.Potion))
            {
                var potionModel = ModelDb.GetById<PotionModel>(new ModelId(
                    ModelId.SlugifyCategory<PotionModel>(), set.Potion.ToUpperInvariant())).ToMutable();
                rewards.RemoveAll(r => r is PotionReward);
                rewards.Add(new PotionReward(potionModel, player));
                modified = true;
            }
        }

        if (room.RoomType == RoomType.Elite && !string.IsNullOrWhiteSpace(set.Relic))
        {
            var relicModel = ModelDb.GetById<RelicModel>(new ModelId(
                ModelId.SlugifyCategory<RelicModel>(), set.Relic.ToUpperInvariant())).ToMutable();
            rewards.RemoveAll(r => r is RelicReward);
            rewards.Add(new RelicReward(relicModel, player, null));
            modified = true;
        }

        if (modified || set.Cards is { Count: > 0 })
        {
            MainFile.Runtime.Engine.MarkApplied(decision.Step.Id);
        }
        return modified;
    }

    public override decimal ModifyMerchantPrice(
        Player player,
        MerchantEntry entry,
        decimal cost)
    {
        var desired = MainFile.Runtime.Engine.Peek(new RunContext
        {
            Act = player.RunState.CurrentActIndex + 1,
            Floor = player.RunState.ActFloor,
            RoomType = "shop",
            VisitIndex = MainFile.Runtime.Engine.CurrentVisit("shop")
        })?.Set.Shop;
        if (desired == null) return cost;

        var id = ReadEntryId(entry);
        var item = desired.Cards.Concat(desired.Relics).Concat(desired.Potions)
            .Where(x => x != null)
            .FirstOrDefault(x => string.Equals(x!.Id, id, StringComparison.OrdinalIgnoreCase));
        return item?.Price ?? cost;
    }

    private static string? ReadEntryId(MerchantEntry entry)
    {
        if (entry is MerchantCardEntry card && card.CreationResult?.Card is { } cardModel)
            return cardModel.Id.Entry;
        if (entry is MerchantRelicEntry relic && relic.Model != null)
            return relic.Model.Id.Entry;
        if (entry is MerchantPotionEntry potion && potion.Model != null)
            return potion.Model.Id.Entry;

        foreach (var name in new[] { "Id", "ItemId", "ModelId", "Card", "Relic", "Potion", "Item" })
        {
            var property = entry.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var value = property?.GetValue(entry);
            if (value is ModelId modelId) return modelId.Entry;
            if (value is AbstractModel model) return model.Id.Entry;
            if (value is string text) return text;
        }
        return null;
    }

    public override IEnumerable<CardModel> ModifyMerchantCardPool(
        Player player,
        IEnumerable<CardModel> options)
    {
        var decision = MainFile.Runtime.Engine.Peek(new RunContext
        {
            Act = player.RunState.CurrentActIndex + 1,
            Floor = player.RunState.ActFloor,
            RoomType = "shop",
            VisitIndex = MainFile.Runtime.Engine.UpcomingVisit("shop")
        });
        if (decision?.Set.Shop?.Cards is not { Count: > 0 } cards)
            return options;

        var wanted = cards.Where(x => x != null && !string.IsNullOrWhiteSpace(x.Id)).Select(x => x!.Id.ToUpperInvariant()).ToHashSet();
        if (wanted.Count == 0) return options;
        return options.Where(x => wanted.Contains(x.Id.Entry.ToUpperInvariant()));
    }

    public override void ModifyMerchantCardCreationResults(
        Player player,
        List<CardCreationResult> cards)
    {
        // MerchantInventory.Setup applies the full stock after all vanilla entries exist.
    }

    [HarmonyPatch(typeof(MerchantInventory), nameof(MerchantInventory.Setup))]
    private static class MerchantInventorySetupPatch
    {
        private static void Postfix(MerchantInventory __instance) => MainFile.Runtime.ApplyShop(__instance);
    }

    [HarmonyPatch]
    private static class SpecialRelicRandomizationPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (var typeName in new[]
            {
                "MegaCrit.Sts2.Core.Models.Relics.ToyBox",
                "MegaCrit.Sts2.Core.Models.Relics.NeowsBones",
                "MegaCrit.Sts2.Core.Models.Relics.SmallCapsule",
                "MegaCrit.Sts2.Core.Models.Relics.LargeCapsule"
            })
            {
                var type = AccessTools.TypeByName(typeName);
                var method = type?.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .FirstOrDefault(candidate => candidate.Name == "AfterObtained");
                if (method != null) yield return method;
            }
        }

        private static void Prefix(object __instance)
        {
            var plan = MainFile.Runtime.ActiveEventRandomization;
            if (plan != null) ApplyRelicRandomization(__instance, plan);
        }
    }


    [HarmonyPatch]
    private static class EventChoiceRandomizationPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            var type = AccessTools.TypeByName("MegaCrit.Sts2.Core.Models.Events.TinkerTime");
            var method = type?.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(candidate => candidate.Name == "RiderChosen");
            if (method != null) yield return method;
        }

        private static void Prefix(object[] __args)
        {
            var riders = MainFile.Runtime.ActiveEventRandomization?.TinkerTimeRiders;
            if (riders is not { Count: > 0 } || __args.Length == 0 || __args[0] == null) return;
            var enumType = __args[0].GetType();
            __args[0] = Enum.Parse(enumType, riders[0], true);
        }
    }

    [HarmonyPatch]
    private static class NeowsBonesRelicPoolPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            var type = AccessTools.TypeByName("MegaCrit.Sts2.Core.Models.Relics.NeowsBones");
            var method = type?.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(candidate => candidate.Name == "GetValidRelics");
            if (method != null) yield return method;
        }

        private static void Postfix(ref IEnumerable<RelicModel> __result)
        {
            var relics = MainFile.Runtime.ActiveEventRandomization?.Relics;
            if (relics is { Count: > 0 })
                __result = BuildModels<RelicModel>(relics);
        }
    }

}

internal readonly record struct ScenarioMapCoordinate(int Row, int Column);
