using System.Text.Json;
using Sts2Sim.Core.Random;

var vectors = new List<object>();
foreach (var seed in new ulong[] { 0, 1, 0x0123456789abcdef, ulong.MaxValue })
{
    var rng = new Rng(seed);
    vectors.Add(new
    {
        seed = $"{seed:x16}",
        uint64 = Enumerable.Range(0, 8).Select(_ => $"{rng.NextUnsignedLong():x16}").ToArray(),
        int17 = Enumerable.Range(0, 8).Select(_ => rng.NextInt(17)).ToArray(),
        doubles = Enumerable.Range(0, 4).Select(_ => rng.NextDouble()).ToArray(),
        floatBits = Enumerable.Range(0, 4)
            .Select(_ => $"{BitConverter.SingleToInt32Bits(rng.NextFloat()):x8}")
            .ToArray(),
    });
}

Console.WriteLine(JsonSerializer.Serialize(vectors, new JsonSerializerOptions { WriteIndented = true }));
