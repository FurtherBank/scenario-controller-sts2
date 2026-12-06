using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Factories;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Unlocks;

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

    private static readonly FieldInfo? RunManagerStartTimeField =
        typeof(RunManager).GetField("_startTime", BindingFlags.Instance | BindingFlags.NonPublic);

    internal static string BuildRunFingerprint(RunState state, long startTime)
    {
        var seed = state.Rng?.StringSeed ?? "unknown";
        return $"{seed}:{state.AscensionLevel}:{startTime}";
    }

    private static long ReadRunStartTime(RunManager runManager)
    {
        if (RunManagerStartTimeField?.GetValue(runManager) is long value)
            return value;
        return 0L;
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.SetUpNewSingleplayer))]
    private static class SetUpNewSingleplayerPatch
    {
        private static void Postfix(RunManager __instance, RunState state)
        {
            if (state == null) return;
            MainFile.Runtime.ObserveRun(state);
            var fingerprint = BuildRunFingerprint(state, ReadRunStartTime(__instance));
            MainFile.Runtime.OnNewSingleplayerRunStarted(fingerprint);
        }
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.SetUpSavedSingleplayer))]
    private static class SetUpSavedSingleplayerPatch
    {
        private static void Prefix(RunState state, SerializableRun save)
        {
            if (state == null || save == null) return;
            MainFile.Runtime.ObserveRun(state);
            var fingerprint = BuildRunFingerprint(state, save.StartTime);
            if (MainFile.Runtime.OnSavedSingleplayerRunLoaded(fingerprint))
            {
                var currentCoord = state.CurrentMapCoord
                    ?? (save.VisitedMapCoords is { Count: > 0 } ? save.VisitedMapCoords[^1] : (MapCoord?)null);
                if (currentCoord is { } coord)
                {
                    var act = state.CurrentActIndex + 1;
                    var released = MainFile.Runtime.Engine.ReleaseStepsAtCoordinate(act, coord.row, coord.col);
                    if (released > 0)
                    {
                        MainFile.Logger.Info(
                            $"Released {released} scenario step(s) at act {act} ({coord.row},{coord.col}) for save/load replay.");
                    }
                }
            }
        }
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.SetUpNewMultiplayer))]
    private static class SetUpNewMultiplayerPatch
    {
        private static void Prefix() => MainFile.Runtime.DetachCurrentRun();
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.SetUpSavedMultiplayer))]
    private static class SetUpSavedMultiplayerPatch
    {
        private static void Prefix() => MainFile.Runtime.DetachCurrentRun();
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.SetUpReplay))]
    private static class SetUpReplayPatch
    {
        private static void Prefix() => MainFile.Runtime.DetachCurrentRun();
    }

    [HarmonyPatch(typeof(RunManager), nameof(RunManager.CleanUp))]
    private static class CleanUpRunPatch
    {
        private static void Postfix() => MainFile.Runtime.DetachCurrentRun();
    }

    [HarmonyPatch(typeof(SaveManager), nameof(SaveManager.DeleteCurrentRun))]
    private static class DeleteCurrentRunPatch
    {
        private static void Postfix() => MainFile.Runtime.ClearPersistedBinding();
    }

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
            if (decision == null)
            {
                // A node converted into "?" still carries its original room type in the
                // scenario step. Match that original type before falling back to vanilla.
                var state = RunManager.Instance.DebugOnlyGetState();
                var point = state?.Map?.GetPoint(coord.Row, coord.Column);
                if (point != null)
                {
                    decision = MainFile.Runtime.Engine.Peek(new RunContext
                    {
                        Act = MainFile.Runtime.CurrentAct,
                        Floor = MainFile.Runtime.CurrentFloor,
                        Row = coord.Row,
                        Column = coord.Column,
                        RoomType = NormalizePointType(point.PointType)
                    });
                    if (decision?.Set.RoomType?.Equals("unknown", StringComparison.OrdinalIgnoreCase) != true)
                        decision = null;
                }
            }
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
            if (!TryGetCanonicalModel<RelicModel>(relicId, out var model)) return;
            relics[0] = model;
            MainFile.Runtime.Engine.MarkApplied(decision.Step.Id);
            MainFile.Logger.Info($"Applied treasure relic '{relicId}' at ({coord.Row},{coord.Column}).");
        }
    }

    [HarmonyPatch(typeof(ActModel), nameof(ActModel.GenerateRooms), [typeof(RunState)])]
    private static class ActModelGenerateRoomsPatch
    {
        private static readonly FieldInfo? RoomsField =
            typeof(ActModel).GetField("_rooms", BindingFlags.Instance | BindingFlags.NonPublic);

        private static void Postfix(ActModel __instance, RunState runState)
        {
            try
            {
                if (runState == null || MainFile.Runtime.ActiveDocument == null) return;
                var actIndex = -1;
                for (var i = 0; i < runState.Acts.Count; i++)
                {
                    if (ReferenceEquals(runState.Acts[i], __instance))
                    {
                        actIndex = i;
                        break;
                    }
                }
                var actNumber = actIndex >= 0 ? actIndex + 1 : runState.CurrentActIndex + 1;
                var step = MainFile.Runtime.ActiveDocument.Steps.FirstOrDefault(s =>
                    (!s.When.Act.HasValue || s.When.Act.Value == actNumber) &&
                    !string.IsNullOrWhiteSpace(s.Set.Ancient) &&
                    (string.Equals(s.When.RoomType, "ancient", StringComparison.OrdinalIgnoreCase) || s.When.Row == 0));
                var desiredAncientId = step?.Set.Ancient;
                if (string.IsNullOrWhiteSpace(desiredAncientId)) return;
                if (!TryGetCanonicalModel<AncientEventModel>(desiredAncientId, out var canonicalAncient)) return;

                var roomsObj = RoomsField?.GetValue(__instance);
                if (roomsObj == null) return;
                var ancientProp = roomsObj.GetType().GetProperty("Ancient", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (ancientProp?.CanWrite == true)
                {
                    ancientProp.SetValue(roomsObj, canonicalAncient);
                }
                else
                {
                    var ancientField = roomsObj.GetType().GetField("_ancient", BindingFlags.Instance | BindingFlags.NonPublic);
                    ancientField?.SetValue(roomsObj, canonicalAncient);
                }
                MainFile.Logger.Info($"Pre-applied act {actNumber} ancient '{desiredAncientId}' on map RoomSet.");
            }
            catch (Exception ex)
            {
                MainFile.Logger.Warn($"ActModelGenerateRoomsPatch skipped: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(ActModel), nameof(ActModel.CreateMap), [typeof(RunState), typeof(bool)])]
    private static class ActModelCreateMapPatch
    {
        private static void Postfix(ActModel __instance, RunState runState, ref ActMap __result)
        {
            try
            {
                if (runState == null || __result == null || MainFile.Runtime.ActiveDocument == null) return;
                var actNumber = __instance.Index + 1;
                var steps = MainFile.Runtime.ActiveDocument.Steps
                    .Where(step => (!step.When.Act.HasValue || step.When.Act.Value == actNumber) &&
                                   step.When.Row.HasValue && step.When.Column.HasValue &&
                                   !string.IsNullOrWhiteSpace(step.Set.RoomType));
                foreach (var step in steps)
                {
                    var targetType = step.Set.RoomType!;
                    if (!TryParseMutablePointType(targetType, out var targetPointType)) continue;
                    var point = __result.GetPoint(step.When.Row!.Value, step.When.Column!.Value);
                    if (point == null || point.PointType is MapPointType.Ancient or MapPointType.Boss) continue;
                    if (point.PointType == targetPointType) continue;
                    var originalType = NormalizePointType(point.PointType);
                    point.PointType = targetPointType;
                    MainFile.Logger.Info(
                        $"Pre-applied map point ({step.When.Row.Value},{step.When.Column.Value}) in act {actNumber} from {originalType} to {targetType}.");
                }
            }
            catch (Exception ex)
            {
                MainFile.Logger.Warn($"ActModelCreateMapPatch skipped: {ex.Message}");
            }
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
        if (roomType == "ancient" && coordinate.Row == 0 && coordinate.Column == 0)
        {
            var startCoord = StartingMapCoordinate();
            if (startCoord.Row != 0 || startCoord.Column != 0)
                coordinate = startCoord;
        }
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
        if (decision == null && roomType == "ancient")
        {
            decision = MainFile.Runtime.Engine.Peek(new RunContext
            {
                Act = context.Act,
                Floor = context.Floor,
                RoomType = "ancient",
                VisitIndex = context.VisitIndex
            });
        }
        MainFile.Runtime.SetCurrentRoomDecision(decision);
        var encounterId = decision?.Set.Encounter ?? (roomType == "boss" ? decision?.Set.Boss : null);
        if (encounterId is { Length: > 0 } && room is CombatRoom combatRoom)
        {
            if (!HasDeferredCombatRewards(decision!.Set))
                MainFile.Runtime.Engine.Resolve(context);
            ReplaceEncounter(combatRoom, encounterId);
            MainFile.Logger.Info($"Applied encounter '{encounterId}' at {roomType} visit {context.VisitIndex}.");
        }
        if (decision?.Set.Ancient is { Length: > 0 } ancientId && room is EventRoom ancientEventRoom)
        {
            var currentAncientId = ancientEventRoom.CanonicalEvent?.Id.Entry;
            if (!string.Equals(currentAncientId, ancientId, StringComparison.OrdinalIgnoreCase))
            {
                ReplaceEvent(ancientEventRoom, ancientId);
                MainFile.Logger.Info($"Applied ancient '{ancientId}' at ({coordinate.Row},{coordinate.Column}).");
            }
            if (decision.Set.AncientSlots == null || decision.Set.AncientSlots.Count == 0)
            {
                MainFile.Runtime.Engine.MarkApplied(decision.Step.Id);
            }
        }
        if (decision?.Set.Event is { Length: > 0 } eventId && room is EventRoom eventRoom)
        {
            MainFile.Runtime.Engine.Resolve(context);
            ReplaceEvent(eventRoom, eventId);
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
        EventRoom { CanonicalEvent: AncientEventModel } => "ancient",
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

    private static ScenarioMapCoordinate StartingMapCoordinate()
    {
        var startPoint = RunManager.Instance.DebugOnlyGetState()?.Map?.StartingMapPoint;
        if (startPoint == null) return new ScenarioMapCoordinate(0, 0);
        return new ScenarioMapCoordinate(startPoint.coord.row, startPoint.coord.col);
    }

    internal static bool TryGetCanonicalModel<T>(string rawId, out T model) where T : AbstractModel
    {
        model = null!;
        if (string.IsNullOrWhiteSpace(rawId)) return false;
        try
        {
            var id = new ModelId(ModelId.SlugifyCategory<T>(), rawId.Trim().ToUpperInvariant());
            model = ModelDb.GetById<T>(id);
            return model != null;
        }
        catch (Exception ex)
        {
            MainFile.Logger.Warn($"Failed to resolve {typeof(T).Name} '{rawId}': {ex.Message}");
            return false;
        }
    }

    internal static ScenarioEventRandomization? ResolveEventPlan(EventModel eventModel)
    {
        var currentRoomSet = MainFile.Runtime.CurrentRoomSet;
        if (currentRoomSet?.EventRandomization != null)
            return currentRoomSet.EventRandomization;

        var coord = CurrentMapCoordinate();
        var decision = PeekCoordinateAware(new RunContext
        {
            Act = MainFile.Runtime.CurrentAct,
            Floor = MainFile.Runtime.CurrentFloor,
            Row = coord.Row,
            Column = coord.Column,
            RoomType = "unknown",
            VisitIndex = MainFile.Runtime.Engine.CurrentVisit("unknown"),
            Event = eventModel.Id.Entry
        });
        return decision?.Set.EventRandomization;
    }

    private static EventModel ReplaceEvent(EventRoom room, string eventId)
    {
        var canonical = ModelDb.GetById<EventModel>(new ModelId(
            ModelId.SlugifyCategory<EventModel>(), eventId.ToUpperInvariant()));
        var field = room.GetType().GetField("<CanonicalEvent>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(room.GetType().FullName, "<CanonicalEvent>k__BackingField");
        field.SetValue(room, canonical);
        return canonical;
    }

    private static void ReplaceEncounter(CombatRoom room, string encounterId)
    {
        var canonical = ModelDb.GetById<EncounterModel>(new ModelId(
            ModelId.SlugifyCategory<EncounterModel>(), encounterId.ToUpperInvariant()));
        var mutable = canonical.ToMutable();
        if (room.CombatState != null)
        {
            var stateProperty = room.CombatState.GetType().GetProperty("Encounter", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (stateProperty?.SetMethod != null)
            {
                stateProperty.SetValue(room.CombatState, mutable);
                return;
            }
            var stateField = room.CombatState.GetType().GetField("_encounter", BindingFlags.Instance | BindingFlags.NonPublic);
            if (stateField != null)
            {
                stateField.SetValue(room.CombatState, mutable);
                return;
            }
        }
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
            ModelId.SlugifyCategory<EventModel>(), eventId.ToUpperInvariant()));
        MainFile.Runtime.SetCurrentRoomDecision(decision);
        MainFile.Logger.Info($"Applied event '{eventId}'.");
        return replacement;
    }

    [HarmonyPatch(typeof(AncientEventModel), "GenerateInitialOptionsWrapper")]
    private static class AncientInitialOptionsPatch
    {
        private static readonly MethodInfo? RelicOptionMethod =
            typeof(AncientEventModel).GetMethod(
                "RelicOption",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                null,
                [typeof(RelicModel), typeof(string)],
                null);

        private static readonly PropertyInfo? GeneratedOptionsProperty =
            typeof(AncientEventModel).GetProperty(
                "GeneratedOptions",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private static void Postfix(AncientEventModel __instance, ref IReadOnlyList<EventOption> __result)
        {
            var decision = MainFile.Runtime.CurrentRoomDecision;
            if (decision?.Set.AncientSlots is not { Count: > 0 })
            {
                var coord = CurrentMapCoordinate();
                if (coord.Row == 0 && coord.Column == 0)
                {
                    var startCoord = StartingMapCoordinate();
                    if (startCoord.Row != 0 || startCoord.Column != 0)
                        coord = startCoord;
                }
                decision = PeekCoordinateAware(new RunContext
                {
                    Act = MainFile.Runtime.CurrentAct,
                    Floor = MainFile.Runtime.CurrentFloor,
                    Row = coord.Row,
                    Column = coord.Column,
                    RoomType = "ancient",
                    VisitIndex = MainFile.Runtime.Engine.CurrentVisit("ancient")
                }) ?? MainFile.Runtime.Engine.Peek(new RunContext
                {
                    Act = MainFile.Runtime.CurrentAct,
                    Floor = MainFile.Runtime.CurrentFloor,
                    RoomType = "ancient",
                    VisitIndex = MainFile.Runtime.Engine.CurrentVisit("ancient")
                });
            }

            var slots = decision?.Set.AncientSlots;
            if (slots == null || slots.Count == 0 || __result == null) return;

            var updated = __result.ToList();
            var possible = __instance.AllPossibleOptions?.ToList() ?? [];
            var modified = false;

            for (var index = 0; index < slots.Count; index++)
            {
                var rawRelicId = slots[index];
                if (string.IsNullOrWhiteSpace(rawRelicId)) continue;
                var targetId = rawRelicId.Trim().ToUpperInvariant();

                var option = possible.FirstOrDefault(opt =>
                    opt?.Relic != null &&
                    string.Equals(opt.Relic.Id.Entry, targetId, StringComparison.OrdinalIgnoreCase));

                if (option == null && RelicOptionMethod != null && TryGetCanonicalModel<RelicModel>(targetId, out var canonicalRelic))
                {
                    try
                    {
                        var mutableRelic = canonicalRelic.ToMutable();
                        option = RelicOptionMethod.Invoke(__instance, [mutableRelic, "INITIAL"]) as EventOption;
                    }
                    catch (Exception ex)
                    {
                        MainFile.Logger.Warn($"Failed to construct fallback RelicOption for '{targetId}' on {__instance.Id.Entry}: {ex.Message}");
                    }
                }

                if (option == null)
                {
                    MainFile.Logger.Warn($"Failed to build ancient slot {index} option for relic '{targetId}' on {__instance.Id.Entry}.");
                    continue;
                }

                if (index < updated.Count) updated[index] = option;
                else updated.Add(option);
                modified = true;
            }

            if (modified)
            {
                GeneratedOptionsProperty?.SetValue(__instance, updated);
                __result = updated;
                if (decision != null) MainFile.Runtime.Engine.MarkApplied(decision.Step.Id);
                MainFile.Logger.Info($"Applied ancientSlots [{string.Join(", ", updated.Select(o => o.Relic?.Id.Entry ?? o.TextKey))}] for {__instance.Id.Entry}.");
            }
        }
    }

    public override bool TryModifyCardRewardOptions(
        Player player,
        List<CardCreationResult> cardRewardOptions,
        CardCreationOptions creationOptions)
    {
        if (RandomizationScopeContext.Current is { } activeScope &&
            activeScope.TryDequeuePhilosopherReward(out var philosopherSlots))
        {
            if (philosopherSlots is { Count: > 0 } && philosopherSlots.Any(id => !string.IsNullOrWhiteSpace(id)))
            {
                var modified = false;
                for (var index = 0; index < philosopherSlots.Count; index++)
                {
                    var slotCardId = philosopherSlots[index];
                    if (string.IsNullOrWhiteSpace(slotCardId)) continue;
                    if (!TryGetCanonicalModel<CardModel>(slotCardId, out var scopedCanonical)) continue;
                    var created = new CardCreationResult(player.RunState.CreateCard(scopedCanonical, player));
                    if (index < cardRewardOptions.Count)
                        cardRewardOptions[index] = created;
                    else
                        cardRewardOptions.Add(created);
                    modified = true;
                }
                if (modified)
                {
                    MainFile.Logger.Info(
                        $"Applied ColorfulPhilosophers card reward override [{string.Join(", ", philosopherSlots.Select(c => c ?? "<vanilla>"))}].");
                    return true;
                }
            }
            return false;
        }

        if (RandomizationScopeContext.Current is { Cards.Count: > 0 } scope)
        {
            var scopeModified = false;
            for (var index = 0; index < cardRewardOptions.Count; index++)
            {
                if (!scope.TryDequeueCard(out var scopedCardId)) break;
                if (!TryGetCanonicalModel<CardModel>(scopedCardId, out var scopedCanonical)) continue;
                cardRewardOptions[index] = new CardCreationResult(player.RunState.CreateCard(scopedCanonical, player));
                scopeModified = true;
            }
            if (scopeModified)
            {
                MainFile.Logger.Info($"Applied scoped card reward override for {scope.SourceId}.");
                return true;
            }
        }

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

    // =========================================================================
    // Lifecycle Binding Patches (L1, L2, L3)
    // =========================================================================

    [HarmonyPatch(typeof(EventModel), nameof(EventModel.BeginEvent), [typeof(Player), typeof(EventCombatSynchronizer), typeof(bool)])]
    private static class EventBeginPatch
    {
        private static void Prefix(EventModel __instance, out ImmutableStack<RandomizationScope>? __state)
        {
            __state = null;
            try
            {
                var plan = ResolveEventPlan(__instance);
                if (plan == null) return;
                var scope = RandomizationScope.ForEvent(__instance.Id.Entry, plan);
                RandomizationScopeContext.BindEvent(__instance, scope);
                __state = RandomizationScopeContext.Push(scope);
                MainFile.Logger.Info($"Bound randomization scope for event '{__instance.Id.Entry}'.");
            }
            catch (Exception ex)
            {
                MainFile.Logger.Warn($"EventBeginPatch skipped for {__instance.Id.Entry}: {ex.Message}");
            }
        }

        private static Exception? Finalizer(ImmutableStack<RandomizationScope>? __state, Exception? __exception)
        {
            if (__state != null)
                RandomizationScopeContext.Restore(__state);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(EventSynchronizer), "ChooseOrFinish", [typeof(EventModel), typeof(EventOption)])]
    private static class EventChooseOrFinishPatch
    {
        private static void Prefix(EventModel eventModel, out ImmutableStack<RandomizationScope>? __state)
        {
            __state = null;
            if (eventModel != null && RandomizationScopeContext.TryGetEventScope(eventModel, out var scope))
                __state = RandomizationScopeContext.Push(scope);
        }

        private static Exception? Finalizer(ImmutableStack<RandomizationScope>? __state, Exception? __exception)
        {
            if (__state != null)
                RandomizationScopeContext.Restore(__state);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(RelicCmd), nameof(RelicCmd.Obtain), [typeof(RelicModel), typeof(Player), typeof(int)])]
    private static class RelicObtainPatch
    {
        private static void Prefix(RelicModel relic, out ImmutableStack<RandomizationScope>? __state)
        {
            __state = null;
            if (relic == null) return;
            try
            {
                var plan = RandomizationScopeContext.ResolveRelicPlan(
                    MainFile.Runtime.CurrentRoomSet,
                    MainFile.Runtime.Engine.Document,
                    relic.Id.Entry);
                if (plan == null) return;
                var scope = RandomizationScope.ForRelic(relic.Id.Entry, plan);
                __state = RandomizationScopeContext.Push(scope);
                MainFile.Logger.Info($"Pushed randomization scope for relic '{relic.Id.Entry}'.");
            }
            catch (Exception ex)
            {
                MainFile.Logger.Warn($"RelicObtainPatch skipped for {relic.Id.Entry}: {ex.Message}");
            }
        }

        private static Exception? Finalizer(ImmutableStack<RandomizationScope>? __state, Exception? __exception)
        {
            if (__state != null)
                RandomizationScopeContext.Restore(__state);
            return __exception;
        }
    }

    // =========================================================================
    // Shared Randomization Pipeline Patches (P1, P2, P2b, P3)
    // =========================================================================

    [HarmonyPatch]
    private static class RelicFactoryPullPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            var paramTypes = new[] { typeof(Player), typeof(RelicRarity), typeof(Func<RelicModel, bool>) };
            var front = AccessTools.Method(typeof(RelicFactory), nameof(RelicFactory.PullNextRelicFromFront), paramTypes);
            if (front != null) yield return front;
            var back = AccessTools.Method(typeof(RelicFactory), nameof(RelicFactory.PullNextRelicFromBack), paramTypes);
            if (back != null) yield return back;
        }

        private static bool Prefix(Player player, ref RelicModel __result)
        {
            var scope = RandomizationScopeContext.Current;
            if (scope == null || scope.Relics.Count == 0) return true;

            while (scope.TryDequeueRelic(out var relicId))
            {
                if (!TryGetCanonicalModel<RelicModel>(relicId, out var canonical)) continue;
                try
                {
                    player?.RelicGrabBag?.Remove(canonical);
                    player?.RunState?.SharedRelicGrabBag?.Remove(canonical);
                }
                catch (Exception ex)
                {
                    MainFile.Logger.Warn($"Grab bag cleanup warning for '{relicId}': {ex.Message}");
                }
                __result = canonical;
                MainFile.Logger.Info($"Applied scoped relic '{relicId}' for {scope.SourceId}.");
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(PotionFactory), "CreateRandomPotions", [typeof(IEnumerable<PotionModel>), typeof(int), typeof(Rng)])]
    private static class PotionFactoryCreateRandomPatch
    {
        private static bool Prefix(IEnumerable<PotionModel> options, int count, Rng rng, ref IEnumerable<PotionModel> __result)
        {
            var scope = RandomizationScopeContext.Current;
            if (scope == null || scope.Potions.Count == 0 || count <= 0) return true;

            var selected = new List<PotionModel>(count);
            while (selected.Count < count && scope.TryDequeuePotion(out var potionId))
            {
                if (TryGetCanonicalModel<PotionModel>(potionId, out var canonical))
                    selected.Add(canonical);
            }
            if (selected.Count == 0) return true;

            if (selected.Count < count && options != null)
            {
                var pool = options.ToList();
                while (selected.Count < count && pool.Count > 0)
                {
                    var pick = rng != null ? rng.NextItem(pool) : pool[0];
                    if (pick == null) break;
                    selected.Add(pick);
                }
            }
            __result = selected;
            MainFile.Logger.Info($"Applied scoped potions [{string.Join(", ", selected.Select(item => item.Id.Entry))}] for {scope.SourceId}.");
            return false;
        }
    }

    [HarmonyPatch(typeof(PotionReward), MethodType.Constructor, [typeof(PotionModel), typeof(Player)])]
    private static class PotionRewardCtorPatch
    {
        private static void Prefix(ref PotionModel potion)
        {
            var scope = RandomizationScopeContext.Current;
            if (scope == null || scope.IsRelic || scope.Potions.Count == 0) return;
            if (potion != null && string.Equals(potion.Id.Entry, "FOUL_POTION", StringComparison.OrdinalIgnoreCase))
                return;

            while (scope.TryDequeuePotion(out var potionId))
            {
                if (!TryGetCanonicalModel<PotionModel>(potionId, out var canonical)) continue;
                potion = canonical.ToMutable();
                MainFile.Logger.Info($"Applied scoped PotionReward '{potionId}' for {scope.SourceId}.");
                return;
            }
        }
    }

    [HarmonyPatch(typeof(CardPoolModel), nameof(CardPoolModel.GetUnlockedCards), [typeof(UnlockState), typeof(CardMultiplayerConstraint)])]
    private static class CursePoolUnlockedCardsPatch
    {
        private static void Postfix(CardPoolModel __instance, ref IEnumerable<CardModel> __result)
        {
            if (__instance is not CurseCardPool) return;
            var scope = RandomizationScopeContext.Current;
            if (scope == null || scope.Curses.Count == 0) return;

            var configuredIds = scope.DrainCurses();
            var resolved = new List<CardModel>(configuredIds.Count);
            foreach (var curseId in configuredIds)
            {
                if (!TryGetCanonicalModel<CardModel>(curseId, out var card)) continue;
                if (!card.CanBeGeneratedByModifiers)
                {
                    MainFile.Logger.Warn($"Curse '{curseId}' cannot be generated by modifiers; skipping in {scope.SourceId}.");
                    continue;
                }
                resolved.Add(card);
            }
            if (resolved.Count > 0)
            {
                var minRequired = string.Equals(scope.SourceId, "DISTINGUISHED_CAPE", StringComparison.OrdinalIgnoreCase)
                    ? 2
                    : 1;
                if (resolved.Count < minRequired && __result != null)
                {
                    foreach (var vanillaCard in __result)
                    {
                        if (resolved.Count >= minRequired) break;
                        if (vanillaCard == null || !vanillaCard.CanBeGeneratedByModifiers) continue;
                        if (resolved.Any(existing => existing.Id == vanillaCard.Id)) continue;
                        resolved.Add(vanillaCard);
                    }
                }
                __result = resolved;
                MainFile.Logger.Info($"Applied scoped curse pool [{string.Join(", ", resolved.Select(item => item.Id.Entry))}] for {scope.SourceId}.");
            }
        }
    }

    // =========================================================================
    // Specific Event & Relic Patches (S1 - S6)
    // =========================================================================

    [HarmonyPatch(typeof(NeowsBones), "GetValidRelics", [typeof(Player)])]
    private static class NeowsBonesRelicPoolPatch
    {
        private static void Postfix(ref IEnumerable<RelicModel> __result)
        {
            var scope = RandomizationScopeContext.Current;
            if (scope is not { IsRelic: true, SourceId: "NEOWS_BONES" } || scope.Relics.Count == 0) return;

            var selected = new List<RelicModel>(2);
            while (selected.Count < 2 && scope.TryDequeueRelic(out var relicId))
            {
                if (!TryGetCanonicalModel<RelicModel>(relicId, out var canonical)) continue;
                if (selected.All(existing => existing.Id != canonical.Id))
                    selected.Add(canonical.ToMutable());
            }
            if (selected.Count == 0) return;

            if (selected.Count == 1 && __result != null)
            {
                var fallback = __result.FirstOrDefault(candidate => candidate.Id != selected[0].Id);
                if (fallback != null)
                    selected.Add(fallback.IsMutable ? fallback : fallback.ToMutable());
            }
            __result = selected;
            MainFile.Logger.Info($"Applied NeowsBones relic pool [{string.Join(", ", selected.Select(item => item.Id.Entry))}].");
        }
    }

    [HarmonyPatch(typeof(MuseumOfTorture), "CalculateVars")]
    private static class MuseumOfTortureVarsPatch
    {
        private static readonly PropertyInfo? OfferedRelicProp =
            typeof(MuseumOfTorture).GetProperty("OfferedRelic", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private static void Postfix(MuseumOfTorture __instance)
        {
            var scope = RandomizationScopeContext.TryGetEventScope(__instance, out var bound)
                ? bound
                : RandomizationScopeContext.Current;
            var exhibitId = scope?.EventPlan?.MuseumExhibit;
            if (string.IsNullOrWhiteSpace(exhibitId)) return;
            if (!TryGetCanonicalModel<RelicModel>(exhibitId, out var canonical)) return;
            if (OfferedRelicProp?.SetMethod == null)
            {
                MainFile.Logger.Warn("MuseumOfTorture.OfferedRelic setter not found.");
                return;
            }
            OfferedRelicProp.SetValue(__instance, canonical);
            MainFile.Logger.Info($"Applied MuseumOfTorture exhibit '{exhibitId.ToUpperInvariant()}'.");
        }
    }

    [HarmonyPatch(typeof(Trial), "Accept")]
    private static class TrialAcceptPatch
    {
        private static readonly MethodInfo? NextIntMethod =
            AccessTools.Method(typeof(Rng), nameof(Rng.NextInt), [typeof(int)]);
        private static readonly MethodInfo ResolveTrialCaseMethod =
            AccessTools.Method(typeof(TrialAcceptPatch), nameof(ResolveTrialCase))!;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var replaced = false;
            foreach (var instruction in instructions)
            {
                if (!replaced && NextIntMethod != null && instruction.Calls(NextIntMethod))
                {
                    yield return new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(instruction);
                    yield return new CodeInstruction(OpCodes.Call, ResolveTrialCaseMethod);
                    replaced = true;
                    continue;
                }
                yield return instruction;
            }
            if (!replaced)
                MainFile.Logger.Warn("TrialAcceptPatch could not locate Rng.NextInt(int) in Trial.Accept.");
        }

        private static int ResolveTrialCase(Rng rng, int maxExclusive, Trial self)
        {
            var scope = RandomizationScopeContext.TryGetEventScope(self, out var bound)
                ? bound
                : RandomizationScopeContext.Current;
            var trialCase = scope?.EventPlan?.TrialCase?.Trim().ToUpperInvariant();
            var mapped = trialCase switch
            {
                "MERCHANT" => 0,
                "NOBLE" => 1,
                "NONDESCRIPT" => 2,
                _ => -1
            };
            if (mapped >= 0)
            {
                MainFile.Logger.Info($"Applied Trial case '{trialCase}' ({mapped}).");
                return mapped;
            }
            return rng.NextInt(maxExclusive);
        }
    }

    private static class DollRoomHelper
    {
        private static readonly FieldInfo? DollsField =
            typeof(DollRoom).GetField("_dolls", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly MethodInfo? ChooseDollMethod =
            typeof(DollRoom).GetMethod("ChooseDollAndShowDescription", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo? OptionFromChoiceMethod =
            typeof(DollRoom).GetMethod("OptionFromChoice", BindingFlags.Instance | BindingFlags.NonPublic);
        private static FieldInfo? _choiceRelicField;

        public static List<object> ResolveOrderedChoices(DollRoom dollRoom, int targetCount)
        {
            var result = new List<object>();
            var scope = RandomizationScopeContext.TryGetEventScope(dollRoom, out var bound)
                ? bound
                : RandomizationScopeContext.Current;
            var configuredDolls = scope?.EventPlan?.Dolls;
            if (configuredDolls is not { Count: > 0 }) return result;

            if (DollsField?.GetValue(null) is not Array nativeChoices || nativeChoices.Length == 0)
                return result;

            var nativeList = new List<(string RelicId, object Choice)>(nativeChoices.Length);
            foreach (var entry in nativeChoices)
            {
                if (entry == null) continue;
                _choiceRelicField ??= entry.GetType().GetField("relic", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (_choiceRelicField?.GetValue(entry) is RelicModel relic)
                    nativeList.Add((relic.Id.Entry.ToUpperInvariant(), entry));
            }

            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawId in configuredDolls)
            {
                if (result.Count >= targetCount) break;
                var normalized = rawId?.Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(normalized) || !used.Add(normalized)) continue;
                var match = nativeList.FirstOrDefault(item => item.RelicId == normalized);
                if (match.Choice != null)
                    result.Add(match.Choice);
                else
                    MainFile.Logger.Warn($"DollRoom unknown doll ID '{rawId}'; skipping.");
            }
            if (result.Count == 0) return result;

            foreach (var item in nativeList)
            {
                if (result.Count >= targetCount) break;
                if (used.Add(item.RelicId))
                    result.Add(item.Choice);
            }
            return result;
        }

        public static Task? InvokeChooseDoll(DollRoom dollRoom, object choice) =>
            ChooseDollMethod?.Invoke(dollRoom, [choice]) as Task;

        public static EventOption? InvokeOptionFromChoice(DollRoom dollRoom, object choice) =>
            OptionFromChoiceMethod?.Invoke(dollRoom, [choice]) as EventOption;
    }

    [HarmonyPatch(typeof(DollRoom), "ChooseRandom")]
    private static class DollRoomChooseRandomPatch
    {
        private static bool Prefix(DollRoom __instance, ref Task __result)
        {
            var choices = DollRoomHelper.ResolveOrderedChoices(__instance, 1);
            if (choices.Count == 0) return true;
            var task = DollRoomHelper.InvokeChooseDoll(__instance, choices[0]);
            if (task == null) return true;
            __result = task;
            MainFile.Logger.Info("Applied DollRoom ChooseRandom override.");
            return false;
        }
    }

    [HarmonyPatch(typeof(EventModel), "SetEventState", [typeof(LocString), typeof(IEnumerable<EventOption>)])]
    private static class DollRoomSetEventStatePatch
    {
        private static void Prefix(EventModel __instance, LocString description, ref IEnumerable<EventOption> eventOptions)
        {
            if (__instance is not DollRoom dollRoom || description == null) return;
            var targetCount = description.LocEntryKey switch
            {
                "DOLL_ROOM.pages.TAKE_SOME_TIME.description" => 2,
                "DOLL_ROOM.pages.EXAMINE.description" => 3,
                _ => 0
            };
            if (targetCount == 0) return;
            var choices = DollRoomHelper.ResolveOrderedChoices(dollRoom, targetCount);
            if (choices.Count == 0) return;

            var rebuilt = new List<EventOption>(choices.Count);
            foreach (var choice in choices)
            {
                var option = DollRoomHelper.InvokeOptionFromChoice(dollRoom, choice);
                if (option != null) rebuilt.Add(option);
            }
            if (rebuilt.Count > 0)
            {
                eventOptions = rebuilt;
                MainFile.Logger.Info($"Applied DollRoom SetEventState override ({description.LocEntryKey}, count={rebuilt.Count}).");
            }
        }
    }

    private static class TinkerTimeHelper
    {
        private static readonly MethodInfo? AttackMethod =
            typeof(TinkerTime).GetMethod("Attack", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo? SkillMethod =
            typeof(TinkerTime).GetMethod("Skill", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo? PowerMethod =
            typeof(TinkerTime).GetMethod("Power", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo? GetCardTypeHoverTipMethod =
            typeof(TinkerTime).GetMethod("GetCardTypeHoverTip", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo? GetRiderHoverTipMethod =
            typeof(TinkerTime).GetMethod("GetRiderHoverTip", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo? GetRiderLocKeyMethod =
            typeof(TinkerTime).GetMethod("GetRiderLocKey", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly MethodInfo? RiderChosenMethod =
            typeof(TinkerTime).GetMethod("RiderChosen", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo? L10NLookupMethod =
            typeof(EventModel).GetMethod("L10NLookup", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly MethodInfo? SetEventStateMethod =
            typeof(EventModel).GetMethod("SetEventState", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, [typeof(LocString), typeof(IEnumerable<EventOption>)]);
        private static readonly PropertyInfo? ChosenCardTypeProp =
            typeof(TinkerTime).GetProperty("ChosenCardType", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly PropertyInfo? RngProp =
            typeof(EventModel).GetProperty("Rng", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly Type? RiderEnumType =
            typeof(TinkerTime).GetNestedType("RiderEffect", BindingFlags.Public | BindingFlags.NonPublic);

        public static bool TryOverrideChooseCardType(TinkerTime instance)
        {
            var scope = RandomizationScopeContext.TryGetEventScope(instance, out var bound)
                ? bound
                : RandomizationScopeContext.Current;
            var plan = scope?.EventPlan;
            if (plan == null) return false;

            var rawTypes = new List<string>();
            if (plan.TinkerTimeCardTypes is { Count: > 0 })
                rawTypes.AddRange(plan.TinkerTimeCardTypes);
            else if (plan.TinkerTimeType is { Length: > 0 } singleType && !string.IsNullOrWhiteSpace(singleType))
                rawTypes.Add(singleType);
            if (rawTypes.Count == 0) return false;

            var selected = new List<CardType>(2);
            foreach (var raw in rawTypes)
            {
                if (selected.Count >= 2) break;
                if (!TryParseTinkerCardType(raw, out var cardType))
                {
                    MainFile.Logger.Warn($"TinkerTime invalid card type '{raw}'; skipping.");
                    continue;
                }
                if (!selected.Contains(cardType))
                    selected.Add(cardType);
            }
            if (selected.Count == 0) return false;

            if (selected.Count < 2)
            {
                var remaining = new[] { CardType.Attack, CardType.Skill, CardType.Power }
                    .Where(candidate => !selected.Contains(candidate))
                    .ToList();
                var rng = RngProp?.GetValue(instance) as Rng;
                if (remaining.Count > 0)
                    selected.Add(rng != null ? rng.NextItem(remaining) : remaining[0]);
            }

            if (L10NLookupMethod == null || SetEventStateMethod == null || GetCardTypeHoverTipMethod == null)
                return false;

            var options = new List<EventOption>(selected.Count);
            foreach (var cardType in selected)
            {
                var (method, textKey) = cardType switch
                {
                    CardType.Attack => (AttackMethod, "TINKER_TIME.pages.CHOOSE_CARD_TYPE.options.ATTACK"),
                    CardType.Skill => (SkillMethod, "TINKER_TIME.pages.CHOOSE_CARD_TYPE.options.SKILL"),
                    CardType.Power => (PowerMethod, "TINKER_TIME.pages.CHOOSE_CARD_TYPE.options.POWER"),
                    _ => (null, "")
                };
                if (method == null) return false;
                var onChosen = (Func<Task>)Delegate.CreateDelegate(typeof(Func<Task>), instance, method);
                var tip = (IHoverTip)GetCardTypeHoverTipMethod.Invoke(instance, [cardType])!;
                options.Add(new EventOption(instance, onChosen, textKey, [tip]));
            }

            var description = (LocString)L10NLookupMethod.Invoke(instance, ["TINKER_TIME.pages.CHOOSE_CARD_TYPE.description"])!;
            SetEventStateMethod.Invoke(instance, [description, options]);
            MainFile.Logger.Info($"Applied TinkerTime card types [{string.Join(", ", selected)}].");
            return true;
        }

        public static bool TryOverrideChooseRiderEffect(TinkerTime instance)
        {
            var scope = RandomizationScopeContext.TryGetEventScope(instance, out var bound)
                ? bound
                : RandomizationScopeContext.Current;
            var configured = scope?.EventPlan?.TinkerTimeRiders;
            if (configured is not { Count: > 0 }) return false;
            if (RiderEnumType == null || ChosenCardTypeProp == null || GetRiderLocKeyMethod == null ||
                GetRiderHoverTipMethod == null || RiderChosenMethod == null ||
                L10NLookupMethod == null || SetEventStateMethod == null)
                return false;

            var chosenCardType = (CardType)ChosenCardTypeProp.GetValue(instance)!;
            var validNames = chosenCardType switch
            {
                CardType.Attack => new[] { "Sapping", "Violence", "Choking" },
                CardType.Skill => new[] { "Energized", "Wisdom", "Chaos" },
                CardType.Power => new[] { "Expertise", "Curious", "Improvement" },
                _ => Array.Empty<string>()
            };
            if (validNames.Length == 0) return false;

            var selectedNames = new List<string>(2);
            foreach (var raw in configured)
            {
                if (selectedNames.Count >= 2) break;
                var matched = validNames.FirstOrDefault(name => string.Equals(name, raw?.Trim(), StringComparison.OrdinalIgnoreCase));
                if (matched != null && !selectedNames.Contains(matched))
                    selectedNames.Add(matched);
            }
            if (selectedNames.Count == 0) return false;

            if (selectedNames.Count < 2)
            {
                var remaining = validNames.Where(name => !selectedNames.Contains(name)).ToList();
                var rng = RngProp?.GetValue(instance) as Rng;
                if (remaining.Count > 0)
                    selectedNames.Add(rng?.NextItem(remaining) ?? remaining[0]);
            }

            var options = new List<EventOption>(selectedNames.Count);
            foreach (var riderName in selectedNames)
            {
                var riderValue = Enum.Parse(RiderEnumType, riderName, ignoreCase: true);
                var locKey = (string)GetRiderLocKeyMethod.Invoke(null, [riderValue])!;
                var tip = (IHoverTip)GetRiderHoverTipMethod.Invoke(instance, [riderValue])!;
                Func<Task> onChosen = () => (Task)RiderChosenMethod.Invoke(instance, [riderValue])!;
                options.Add(new EventOption(instance, onChosen, locKey, [tip]));
            }

            var description = (LocString)L10NLookupMethod.Invoke(instance, ["TINKER_TIME.pages.CHOOSE_RIDER.description"])!;
            SetEventStateMethod.Invoke(instance, [description, options]);
            MainFile.Logger.Info($"Applied TinkerTime riders [{string.Join(", ", selectedNames)}] for {chosenCardType}.");
            return true;
        }

        private static bool TryParseTinkerCardType(string? raw, out CardType cardType)
        {
            cardType = raw?.Trim().ToUpperInvariant() switch
            {
                "ATTACK" => CardType.Attack,
                "SKILL" => CardType.Skill,
                "POWER" => CardType.Power,
                _ => CardType.None
            };
            return cardType != CardType.None;
        }
    }

    [HarmonyPatch(typeof(TinkerTime), "ChooseCardType")]
    private static class TinkerTimeChooseCardTypePatch
    {
        private static bool Prefix(TinkerTime __instance, ref Task __result)
        {
            try
            {
                if (!TinkerTimeHelper.TryOverrideChooseCardType(__instance)) return true;
                __result = Task.CompletedTask;
                return false;
            }
            catch (Exception ex)
            {
                MainFile.Logger.Warn($"TinkerTimeChooseCardTypePatch failed: {ex.Message}");
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(TinkerTime), "ChooseRiderEffect")]
    private static class TinkerTimeChooseRiderEffectPatch
    {
        private static bool Prefix(TinkerTime __instance, ref Task __result)
        {
            try
            {
                if (!TinkerTimeHelper.TryOverrideChooseRiderEffect(__instance)) return true;
                __result = Task.CompletedTask;
                return false;
            }
            catch (Exception ex)
            {
                MainFile.Logger.Warn($"TinkerTimeChooseRiderEffectPatch failed: {ex.Message}");
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(ColorfulPhilosophers), "GenerateInitialOptions")]
    private static class ColorfulPhilosophersGenerateOptionsPatch
    {
        private static readonly PropertyInfo? CardPoolColorOrderProp =
            typeof(ColorfulPhilosophers).GetProperty("CardPoolColorOrder", BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly MethodInfo? OfferRewardsMethod =
            typeof(ColorfulPhilosophers).GetMethod("OfferRewards", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [typeof(CardPoolModel)], null);

        private static void Postfix(ColorfulPhilosophers __instance, ref IReadOnlyList<EventOption> __result)
        {
            try
            {
                var scope = RandomizationScopeContext.TryGetEventScope(__instance, out var bound)
                    ? bound
                    : RandomizationScopeContext.Current;
                var desiredColors = scope?.EventPlan?.PhilosopherColors;
                if (desiredColors == null || desiredColors.Count == 0 || __result == null) return;
                var rawPools = CardPoolColorOrderProp == null
                    ? null
                    : CardPoolColorOrderProp.GetMethod?.IsStatic == true
                        ? CardPoolColorOrderProp.GetValue(null)
                        : CardPoolColorOrderProp.GetValue(__instance);
                if (rawPools is not IEnumerable<CardPoolModel> allPools || OfferRewardsMethod == null)
                    return;

                var ownerPool = __instance.Owner?.Character?.CardPool;
                var poolsByKey = new Dictionary<string, CardPoolModel>(StringComparer.OrdinalIgnoreCase);
                foreach (var pool in allPools)
                {
                    if (pool == null || ReferenceEquals(pool, ownerPool)) continue;
                    if (!string.IsNullOrWhiteSpace(pool.EnergyColorName))
                        poolsByKey[pool.EnergyColorName.Trim().ToUpperInvariant()] = pool;
                }

                var existingByKey = new Dictionary<string, EventOption>(StringComparer.OrdinalIgnoreCase);
                foreach (var opt in __result)
                {
                    if (opt == null || string.IsNullOrWhiteSpace(opt.TextKey)) continue;
                    var suffix = opt.TextKey.Split('.').LastOrDefault()?.ToUpperInvariant();
                    if (!string.IsNullOrEmpty(suffix))
                        existingByKey[suffix] = opt;
                }

                var ordered = new List<EventOption>();
                var usedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var rawColor in desiredColors)
                {
                    if (string.IsNullOrWhiteSpace(rawColor)) continue;
                    var key = rawColor.Trim().ToUpperInvariant();
                    if (!usedKeys.Add(key)) continue;

                    if (existingByKey.TryGetValue(key, out var existingOpt))
                    {
                        ordered.Add(existingOpt);
                    }
                    else if (poolsByKey.TryGetValue(key, out var pool))
                    {
                        var capturedPool = pool;
                        Func<Task> onChosen = () => (Task)OfferRewardsMethod.Invoke(__instance, [capturedPool])!;
                        var optKey = $"COLORFUL_PHILOSOPHERS.pages.INITIAL.options.{key}";
                        ordered.Add(new EventOption(__instance, onChosen, optKey, Array.Empty<IHoverTip>()));
                    }
                    if (ordered.Count >= 3) break;
                }

                if (ordered.Count == 0) return;

                foreach (var opt in __result)
                {
                    if (ordered.Count >= 3) break;
                    var suffix = opt?.TextKey?.Split('.').LastOrDefault()?.ToUpperInvariant();
                    if (opt != null && !string.IsNullOrEmpty(suffix) && usedKeys.Add(suffix))
                        ordered.Add(opt);
                }

                __result = ordered;
                MainFile.Logger.Info(
                    $"Applied ColorfulPhilosophers colors [{string.Join(", ", ordered.Select(o => o.TextKey.Split('.').LastOrDefault()))}].");
            }
            catch (Exception ex)
            {
                MainFile.Logger.Warn($"ColorfulPhilosophersGenerateOptionsPatch fallback: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(ColorfulPhilosophers), "OfferRewards", [typeof(CardPoolModel)])]
    private static class ColorfulPhilosophersOfferRewardsPatch
    {
        private static void Prefix(ColorfulPhilosophers __instance, CardPoolModel pool)
        {
            try
            {
                if (pool == null) return;
                var scope = RandomizationScopeContext.TryGetEventScope(__instance, out var bound)
                    ? bound
                    : RandomizationScopeContext.Current;
                if (scope == null) return;
                var colorKey = pool.EnergyColorName?.Trim().ToUpperInvariant() ?? "";
                if (scope.TryEnqueuePhilosopherRewards(colorKey))
                {
                    MainFile.Logger.Info($"Queued ColorfulPhilosophers card rewards for color '{colorKey}'.");
                }
            }
            catch (Exception ex)
            {
                MainFile.Logger.Warn($"ColorfulPhilosophersOfferRewardsPatch skipped: {ex.Message}");
            }
        }
    }

    [HarmonyPatch]
    private static class TrashHeapRelicsPatch
    {
        private static MethodBase? TargetMethod() =>
            AccessTools.PropertyGetter(typeof(TrashHeap), "Relics");

        private static void Postfix(ref RelicModel[] __result)
        {
            var scope = RandomizationScopeContext.Current;
            if (scope is not { IsRelic: false, SourceId: "TRASH_HEAP" } || scope.Relics.Count == 0) return;

            var resolved = new List<RelicModel>();
            while (scope.TryDequeueRelic(out var relicId))
            {
                if (TryGetCanonicalModel<RelicModel>(relicId, out var canonical))
                    resolved.Add(canonical);
            }
            if (resolved.Count > 0)
            {
                __result = resolved.ToArray();
                MainFile.Logger.Info($"Applied TrashHeap relic pool [{string.Join(", ", resolved.Select(item => item.Id.Entry))}].");
            }
        }
    }

    [HarmonyPatch]
    private static class TrashHeapCardsPatch
    {
        private static MethodBase? TargetMethod() =>
            AccessTools.PropertyGetter(typeof(TrashHeap), "Cards");

        private static void Postfix(ref CardModel[] __result)
        {
            var scope = RandomizationScopeContext.Current;
            if (scope is not { IsRelic: false, SourceId: "TRASH_HEAP" } || scope.Cards.Count == 0) return;

            var resolved = new List<CardModel>();
            while (scope.TryDequeueCard(out var cardId))
            {
                if (TryGetCanonicalModel<CardModel>(cardId, out var canonical))
                    resolved.Add(canonical);
            }
            if (resolved.Count > 0)
            {
                __result = resolved.ToArray();
                MainFile.Logger.Info($"Applied TrashHeap card pool [{string.Join(", ", resolved.Select(item => item.Id.Entry))}].");
            }
        }
    }

    // =========================================================================
    // Card Transform Queue Patches
    // =========================================================================

    [HarmonyPatch(typeof(CardFactory), nameof(CardFactory.CreateRandomCardForTransform),
        [typeof(CardModel), typeof(bool), typeof(Rng)])]
    private static class CardFactoryTransformDefaultPatch
    {
        private static bool Prefix(CardModel original, bool isInCombat, ref CardModel __result)
            => !TryResolveTransformedCard(original, isInCombat, out __result);
    }

    [HarmonyPatch(typeof(CardFactory), nameof(CardFactory.CreateRandomCardForTransform),
        [typeof(CardModel), typeof(IEnumerable<CardModel>), typeof(bool), typeof(Rng)])]
    private static class CardFactoryTransformWithOptionsPatch
    {
        private static bool Prefix(CardModel original, bool isInCombat, ref CardModel __result)
            => !TryResolveTransformedCard(original, isInCombat, out __result);
    }

    internal static string ResolveTransformQueueKey(CardModel original)
    {
        var useOriginalPool =
            original.Type != CardType.Quest &&
            original.Rarity != CardRarity.Event &&
            original.Rarity != CardRarity.Ancient &&
            original.Rarity != CardRarity.Token;

        if (!useOriginalPool || original.Pool is ColorlessCardPool)
            return "colorless";

        if (original.Pool is CurseCardPool || original.Rarity == CardRarity.Curse)
            return "curse";

        if (original.Pool is StatusCardPool || original.Rarity == CardRarity.Status)
            return "status";

        return "character";
    }

    private static bool TryResolveTransformedCard(CardModel original, bool isInCombat, out CardModel replacement)
    {
        replacement = null!;
        var runtime = MainFile.Runtime;
        var queues = runtime?.ActiveDocument?.TransformQueues;
        if (queues == null || original == null) return false;

        if (isInCombat && !queues.IncludeCombat)
            return false;

        var queueKey = ResolveTransformQueueKey(original);
        var queue = queues.GetQueue(queueKey);
        if (queue == null || queue.Count == 0)
            return false;

        var index = runtime!.Engine.CurrentTransformCount(queueKey);
        if (index >= queue.Count)
        {
            MainFile.Logger.Info($"Transform queue '{queueKey}' exhausted (used {index}/{queue.Count}); falling back to vanilla.");
            return false;
        }

        runtime.Engine.ConsumeTransform(queueKey);
        var cardId = queue[index];
        if (string.IsNullOrWhiteSpace(cardId))
        {
            MainFile.Logger.Info($"Transform queue '{queueKey}[{index}]' is empty/null; falling back to vanilla.");
            return false;
        }

        if (!TryGetCanonicalModel<CardModel>(cardId, out var canonical))
        {
            MainFile.Logger.Warn($"Transform queue '{queueKey}[{index}]' has unknown card ID '{cardId}'; falling back to vanilla.");
            return false;
        }

        var scope = original.CardScope;
        if (scope == null)
        {
            MainFile.Logger.Warn($"Transform queue '{queueKey}[{index}]': original card '{original.Id.Entry}' has null CardScope; falling back to vanilla.");
            return false;
        }
        replacement = scope.CreateCard(canonical, original.Owner);
        MainFile.Logger.Info(
            $"Transform override [{queueKey} #{index + 1}/{queue.Count}]: {original.Id.Entry} -> {canonical.Id.Entry} (inCombat={isInCombat}).");
        return true;
    }

}

internal readonly record struct ScenarioMapCoordinate(int Row, int Column);
