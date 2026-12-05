using System.Text.Json;

namespace ScenarioController;

public sealed class ScenarioStore
{
    private readonly string _root;
    public string ScenarioDirectory => Path.Combine(_root, "scenarios");
    public string StatePath => Path.Combine(_root, "state.json");
    public string BoundScenarioPath => Path.Combine(_root, "bound_scenario.json");

    public ScenarioStore(string? root = null)
    {
        _root = root ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SlayTheSpire2", "ScenarioController");
        Directory.CreateDirectory(ScenarioDirectory);
    }

    public ScenarioDocument Load(string path)
    {
        var json = File.ReadAllText(path);
        var document = JsonSerializer.Deserialize<ScenarioDocument>(json, ScenarioJson.Options)
            ?? throw new InvalidDataException("Scenario JSON is empty.");
        Validate(document);
        return document;
    }

    public ScenarioState LoadState()
    {
        if (!File.Exists(StatePath)) return new ScenarioState();
        return JsonSerializer.Deserialize<ScenarioState>(File.ReadAllText(StatePath), ScenarioJson.Options)
            ?? new ScenarioState();
    }

    public void SaveState(ScenarioState state)
    {
        var temporary = StatePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(state, ScenarioJson.Options));
        File.Move(temporary, StatePath, true);
    }

    public void ClearState()
    {
        if (File.Exists(StatePath))
            File.Delete(StatePath);
    }

    public void SaveBoundScenario(string sourcePath)
    {
        var fullSource = Path.GetFullPath(sourcePath);
        var target = Path.GetFullPath(BoundScenarioPath);
        var comparison = OperatingSystem.IsMacOS() || OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(fullSource, target, comparison))
            return;
        var temporary = target + ".tmp";
        File.Copy(fullSource, temporary, overwrite: true);
        File.Move(temporary, target, overwrite: true);
    }

    public ScenarioDocument? LoadBoundScenario()
    {
        if (!File.Exists(BoundScenarioPath))
            return null;
        return Load(BoundScenarioPath);
    }

    public void DeleteBoundScenario()
    {
        if (File.Exists(BoundScenarioPath))
            File.Delete(BoundScenarioPath);
    }

    public void Export(string path, ScenarioDocument document)
    {
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(document, ScenarioJson.Options));
        File.Move(temporary, path, true);
    }

    private static void Validate(ScenarioDocument document)
    {
        if (document.SchemaVersion != 1)
            throw new InvalidDataException($"Unsupported scenario schema version {document.SchemaVersion}.");
        if (string.IsNullOrWhiteSpace(document.Id))
            throw new InvalidDataException("Scenario id is required.");
        if (document.Policy.Unmatched is not ("vanilla" or "error"))
            throw new InvalidDataException("policy.unmatched must be vanilla or error.");
        if (document.Policy.Conflict is not ("error" or "first"))
            throw new InvalidDataException("policy.conflict must be error or first.");
        var duplicateIds = document.Steps.GroupBy(x => x.Id).Where(x => x.Count() > 1).Select(x => x.Key).ToArray();
        if (duplicateIds.Length > 0)
            throw new InvalidDataException($"Duplicate step id: {string.Join(", ", duplicateIds)}");
    }
}
