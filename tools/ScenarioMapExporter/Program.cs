using System.Reflection;
using System.Text.Json;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models.Acts;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Models;

var seed = ReadOption(args, "--seed");
var outputPath = ReadOption(args, "--output");
if (seed == null || outputPath == null)
{
    Console.Error.WriteLine("usage: ScenarioMapExporter --seed <seed> --output <map.json>");
    return 2;
}

var output = ScenarioMapExport.Create(seed);
var json = JsonSerializer.Serialize(output, new JsonSerializerOptions { WriteIndented = true });
File.WriteAllText(outputPath, json);
Console.WriteLine($"Wrote {output.Acts.Sum(act => act.Nodes.Count)} map nodes to {outputPath}.");
return 0;

static string? ReadOption(string[] values, string name)
{
    var index = Array.IndexOf(values, name);
    return index >= 0 && index + 1 < values.Length ? values[index + 1] : null;
}

internal static class ScenarioMapExport
{
    public static MapExport Create(string seed)
    {
        var acts = new ActModel[] { new Overgrowth(), new Underdocks(), new Hive() };
        var result = new MapExport { Seed = seed, Acts = [] };
        for (var index = 0; index < acts.Length; index++)
        {
            var rng = new Rng(unchecked((ulong)HashCode.Combine(seed, index)), $"act_{index + 1}_map");
            var map = new StandardActMap(rng, acts[index], false, false, false);
            result.Acts.Add(ReadAct(index + 1, acts[index].GetType().Name, map));
        }
        return result;
    }

    private static ActExport ReadAct(int number, string id, ActMap map)
    {
        var nodes = map.GetAllMapPoints()
            .OrderBy(point => point.coord.row)
            .ThenBy(point => point.coord.col)
            .Select(point => new NodeExport
            {
                Row = point.coord.row,
                Column = point.coord.col,
                RoomType = RoomName(point.PointType),
                Next = point.Children.Select(child => new CoordinateExport(child.coord.row, child.coord.col)).OrderBy(x => x.Row).ThenBy(x => x.Column).ToList()
            })
            .ToList();
        return new ActExport { Act = number, Id = id.ToLowerInvariant(), Nodes = nodes };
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

internal sealed class MapExport
{
    public string Seed { get; set; } = "";
    public List<ActExport> Acts { get; set; } = [];
}

internal sealed class ActExport
{
    public int Act { get; set; }
    public string Id { get; set; } = "";
    public List<NodeExport> Nodes { get; set; } = [];
}

internal sealed class NodeExport
{
    public int Row { get; set; }
    public int Column { get; set; }
    public string RoomType { get; set; } = "";
    public List<CoordinateExport> Next { get; set; } = [];
}

internal sealed record CoordinateExport(int Row, int Column);
