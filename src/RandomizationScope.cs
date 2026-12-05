using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Models;

namespace ScenarioController;

internal sealed class RandomizationScope
{
    public string SourceId { get; }
    public bool IsRelic { get; }
    public Queue<string> Relics { get; }
    public Queue<string> Cards { get; }
    public Queue<string> Potions { get; }
    public Queue<string> Curses { get; }
    public ScenarioEventRandomization? EventPlan { get; }
    public Queue<List<string?>?> PhilosopherRewardSlots { get; } = new();

    private RandomizationScope(
        string sourceId,
        bool isRelic,
        IEnumerable<string>? relics,
        IEnumerable<string>? cards,
        IEnumerable<string>? potions,
        IEnumerable<string>? curses,
        ScenarioEventRandomization? eventPlan)
    {
        SourceId = sourceId.ToUpperInvariant();
        IsRelic = isRelic;
        Relics = ToNormalizedQueue(relics);
        Cards = ToNormalizedQueue(cards);
        Potions = ToNormalizedQueue(potions);
        Curses = ToNormalizedQueue(curses);
        EventPlan = eventPlan;
    }

    public static RandomizationScope ForEvent(string eventId, ScenarioEventRandomization plan) =>
        new(eventId, isRelic: false, plan.Relics, plan.Cards, plan.Potions, plan.Curses, plan);

    public static RandomizationScope ForRelic(string relicId, ScenarioRelicRandomization plan) =>
        new(relicId, isRelic: true, plan.Relics, plan.Cards, plan.Potions, plan.Curses, eventPlan: null);

    public bool TryDequeueRelic(out string relicId) => TryDequeue(Relics, out relicId);
    public bool TryDequeueCard(out string cardId) => TryDequeue(Cards, out cardId);
    public bool TryDequeuePotion(out string potionId) => TryDequeue(Potions, out potionId);

    public bool TryEnqueuePhilosopherRewards(string colorKey)
    {
        PhilosopherRewardSlots.Clear();
        var map = EventPlan?.PhilosopherCards;
        if (map == null || map.Count == 0 || string.IsNullOrWhiteSpace(colorKey))
            return false;

        PhilosopherColorCards? plan = null;
        if (!map.TryGetValue(colorKey, out plan))
        {
            foreach (var (k, v) in map)
            {
                if (string.Equals(k, colorKey, StringComparison.OrdinalIgnoreCase))
                {
                    plan = v;
                    break;
                }
            }
        }
        if (plan == null) return false;

        PhilosopherRewardSlots.Enqueue(plan.Common);
        PhilosopherRewardSlots.Enqueue(plan.Uncommon);
        PhilosopherRewardSlots.Enqueue(plan.Rare);
        return true;
    }

    public bool TryDequeuePhilosopherReward(out List<string?>? slots)
    {
        if (PhilosopherRewardSlots.Count > 0)
        {
            slots = PhilosopherRewardSlots.Dequeue();
            return true;
        }
        slots = null;
        return false;
    }

    public List<string> DrainCurses()
    {
        var result = new List<string>(Curses.Count);
        while (Curses.Count > 0)
            result.Add(Curses.Dequeue());
        return result;
    }

    private static bool TryDequeue(Queue<string> queue, out string id)
    {
        if (queue.Count > 0)
        {
            id = queue.Dequeue();
            return true;
        }
        id = string.Empty;
        return false;
    }

    private static Queue<string> ToNormalizedQueue(IEnumerable<string>? items)
    {
        var queue = new Queue<string>();
        if (items == null) return queue;
        foreach (var item in items)
        {
            if (!string.IsNullOrWhiteSpace(item))
                queue.Enqueue(item.Trim().ToUpperInvariant());
        }
        return queue;
    }
}

internal static class RandomizationScopeContext
{
    private static readonly AsyncLocal<ImmutableStack<RandomizationScope>> Stack = new();
    private static readonly ConditionalWeakTable<EventModel, RandomizationScope> EventScopes = new();

    public static RandomizationScope? Current =>
        Stack.Value is { IsEmpty: false } stack ? stack.Peek() : null;

    public static ImmutableStack<RandomizationScope> Push(RandomizationScope scope)
    {
        var previous = Stack.Value ?? ImmutableStack<RandomizationScope>.Empty;
        Stack.Value = previous.Push(scope);
        return previous;
    }

    public static void Restore(ImmutableStack<RandomizationScope>? previous)
    {
        Stack.Value = previous ?? ImmutableStack<RandomizationScope>.Empty;
    }

    public static void BindEvent(EventModel eventModel, RandomizationScope scope)
    {
        EventScopes.AddOrUpdate(eventModel, scope);
    }

    public static bool TryGetEventScope(EventModel eventModel, out RandomizationScope scope) =>
        EventScopes.TryGetValue(eventModel, out scope!);

    public static ScenarioRelicRandomization? ResolveRelicPlan(
        ScenarioSet? currentRoomSet,
        ScenarioDocument? document,
        string relicId)
    {
        if (string.IsNullOrWhiteSpace(relicId)) return null;
        return FindRelicPlan(currentRoomSet?.RelicRandomization, relicId)
            ?? FindRelicPlan(document?.RelicRandomization, relicId);
    }

    private static ScenarioRelicRandomization? FindRelicPlan(
        Dictionary<string, ScenarioRelicRandomization>? map,
        string relicId)
    {
        if (map == null || map.Count == 0) return null;
        if (map.TryGetValue(relicId, out var direct)) return direct;
        foreach (var (key, value) in map)
        {
            if (string.Equals(key, relicId, StringComparison.OrdinalIgnoreCase))
                return value;
        }
        return null;
    }
}
