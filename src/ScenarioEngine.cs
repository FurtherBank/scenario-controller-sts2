namespace ScenarioController;

public sealed class ScenarioEngine
{
    private ScenarioDocument? _document;
    private readonly ScenarioStore _store;
    public ScenarioState State { get; }
    public ScenarioDocument? Document => _document;

    public ScenarioEngine(ScenarioStore store)
    {
        _store = store;
        State = store.LoadState();
    }

    public void Load(string path, string runFingerprint, string? sourcePath = null)
    {
        _document = _store.Load(path);
        State.ScenarioId = _document.Id;
        State.SourcePath = sourcePath ?? path;
        State.RunFingerprint = runFingerprint;
        State.AppliedStepIds.Clear();
        State.VisitCounts.Clear();
        State.TransformCounts.Clear();
        State.Variables.Clear();
        _store.SaveState(State);
    }

    public void Restore(ScenarioDocument document, ScenarioState persistedState)
    {
        _document = document;
        State.ScenarioId = persistedState.ScenarioId ?? document.Id;
        State.SourcePath = persistedState.SourcePath;
        State.RunFingerprint = persistedState.RunFingerprint;
        State.AppliedStepIds = [.. persistedState.AppliedStepIds];
        State.VisitCounts = new Dictionary<string, int>(persistedState.VisitCounts);
        State.TransformCounts = new Dictionary<string, int>(persistedState.TransformCounts);
        State.Variables = new Dictionary<string, string>(persistedState.Variables);
    }

    public void Detach()
    {
        _document = null;
    }

    public void ResetState(string? runFingerprint = null)
    {
        State.ScenarioId = _document?.Id;
        if (!string.IsNullOrWhiteSpace(runFingerprint))
            State.RunFingerprint = runFingerprint;
        State.AppliedStepIds.Clear();
        State.VisitCounts.Clear();
        State.TransformCounts.Clear();
        State.Variables.Clear();
        _store.SaveState(State);
    }

    public void Unload()
    {
        _document = null;
        State.ScenarioId = null;
        State.SourcePath = null;
        State.RunFingerprint = null;
        State.AppliedStepIds.Clear();
        State.VisitCounts.Clear();
        State.TransformCounts.Clear();
        State.Variables.Clear();
        _store.SaveState(State);
    }

    public ScenarioDecision? Peek(RunContext context)
    {
        if (_document == null) return null;
        var normalized = NormalizeContext(context);
        var candidates = _document.Steps
            .Where(step => !State.AppliedStepIds.Contains(step.Id))
            .Where(step => Matches(step.When, normalized))
            .ToArray();
        if (candidates.Length == 0)
        {
            if (_document.Policy.Unmatched == "error")
                throw new InvalidOperationException($"No scenario step matched {context.RoomType} at act {context.Act}, floor {context.Floor}.");
            return null;
        }
        if (candidates.Length > 1 && _document.Policy.Conflict == "error")
            throw new InvalidOperationException($"Multiple scenario steps matched: {string.Join(", ", candidates.Select(x => x.Id))}");
        return new ScenarioDecision { Step = candidates[0], Set = candidates[0].Set };
    }

    public ScenarioDecision? Resolve(RunContext context)
    {
        var decision = Peek(context);
        if (decision == null) return null;
        State.AppliedStepIds.Add(decision.Step.Id);
        _store.SaveState(State);
        return decision;
    }

    public void MarkApplied(string stepId)
    {
        if (State.AppliedStepIds.Add(stepId))
            _store.SaveState(State);
    }

    public int ReleaseStepsAtCoordinate(int act, int row, int column)
    {
        if (_document == null) return 0;
        var released = 0;
        foreach (var step in _document.Steps)
        {
            var when = step.When;
            var sameAct = !when.Act.HasValue || when.Act.Value == act;
            if (!sameAct) continue;
            var sameCoord = when.Row.HasValue && when.Column.HasValue &&
                            when.Row.Value == row && when.Column.Value == column;
            var ancientStart = row == 0 && !when.Row.HasValue && !when.Column.HasValue &&
                               string.Equals(when.RoomType, "ancient", StringComparison.OrdinalIgnoreCase);
            if ((sameCoord || ancientStart) && State.AppliedStepIds.Remove(step.Id))
                released++;
        }
        if (released > 0)
            _store.SaveState(State);
        return released;
    }

    private ScenarioMatchContext NormalizeContext(RunContext context) => new(
        context.Act,
        context.Floor,
        context.Row,
        context.Column,
        context.RoomType,
        context.VisitIndex == 0 && State.VisitCounts.TryGetValue(context.RoomType, out var currentVisit) ? currentVisit : context.VisitIndex,
        context.Event,
        context.SelectedOption);

    public int CurrentVisit(string roomType) => State.VisitCounts.GetValueOrDefault(roomType);

    public int UpcomingVisit(string roomType) => CurrentVisit(roomType) + 1;

    public int Visit(string roomType)
    {
        var result = State.NextVisit(roomType);
        _store.SaveState(State);
        return result;
    }

    public int CurrentTransformCount(string queueKey) =>
        State.TransformCounts.GetValueOrDefault(queueKey);

    public int ConsumeTransform(string queueKey)
    {
        State.TransformCounts.TryGetValue(queueKey, out var current);
        State.TransformCounts[queueKey] = current + 1;
        _store.SaveState(State);
        return current;
    }

    public void RecordOption(string eventId, string optionId)
    {
        State.Variables[$"event:{eventId}:option"] = optionId;
        _store.SaveState(State);
    }

    private static bool Matches(ScenarioMatch match, ScenarioMatchContext context) =>
        (context.Act == 0 || !match.Act.HasValue || match.Act == context.Act) &&
        (context.Floor == 0 || !match.Floor.HasValue || match.Floor == context.Floor) &&
        (!match.Row.HasValue || match.Row == context.Row) &&
        (!match.Column.HasValue || match.Column == context.Column) &&
        (match.RoomType == null ||
            (string.IsNullOrEmpty(context.RoomType) && match.Row.HasValue && match.Column.HasValue) ||
            string.Equals(match.RoomType, context.RoomType, StringComparison.OrdinalIgnoreCase)) &&
        (!match.VisitIndex.HasValue || match.VisitIndex == context.VisitIndex) &&
        (match.Event == null || string.Equals(match.Event, context.Event, StringComparison.OrdinalIgnoreCase)) &&
        (match.SelectedOption == null || string.Equals(match.SelectedOption, context.SelectedOption, StringComparison.OrdinalIgnoreCase));
    private sealed record ScenarioMatchContext(int Act, int Floor, int Row, int Column, string RoomType, int VisitIndex, string? Event, string? SelectedOption);
}
