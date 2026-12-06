# RNG parity POC

This POC compares the game-derived `MegaRandom` implementation running under .NET with an equivalent JavaScript implementation using `BigInt`.

```bash
dotnet run --project tools/rng-parity-poc/RngParityPoc.csproj > /tmp/rng-dotnet.json
node tools/rng-parity-poc/rng-parity.js > /tmp/rng-js.json
diff -u /tmp/rng-dotnet.json /tmp/rng-js.json
```

An empty diff means the integer PRNG, bounded integer conversion, `NextDouble`, and the binary32-rounded `NextFloat` agree for all vectors. This is the core needed for a browser/WASM map generator. The map-level POC should still compare serialized maps across a large seed corpus before replacing the current .NET server.
