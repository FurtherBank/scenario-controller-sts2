const MASK = (1n << 64n) - 1n;
const INCR_DOUBLE = 1.1102230246251565e-16;

function rotl(x, k) { return ((x << BigInt(k)) | (x >> BigInt(64 - k))) & MASK; }
function splitmix64(x) {
  x = (x + 11400714819323198485n) & MASK;
  let z = (x ^ (x >> 30n)) * 13787848793156543929n & MASK;
  z = (z ^ (z >> 27n)) * 10723151780598845931n & MASK;
  return [x, (z ^ (z >> 31n)) & MASK];
}
class MegaRandom {
  constructor(seed) {
    let x = seed;
    [x, this.s0] = splitmix64(x); [x, this.s1] = splitmix64(x);
    [x, this.s2] = splitmix64(x); [, this.s3] = splitmix64(x);
  }
  nextU64() {
    const s0 = this.s0, s1 = this.s1;
    const result = rotl((s1 * 5n) & MASK, 7) * 9n & MASK;
    const t = (s1 << 17n) & MASK;
    this.s2 ^= s0; this.s3 ^= s1; this.s1 ^= this.s2; this.s0 ^= this.s3;
    this.s2 ^= t; this.s3 = rotl(this.s3, 45);
    this.s0 &= MASK; this.s1 &= MASK; this.s2 &= MASK; this.s3 &= MASK;
    return result;
  }
  nextDouble() { return Number(this.nextU64() >> 11n) * INCR_DOUBLE; }
  nextInt(max) { return Math.trunc(this.nextDouble() * max); }
  nextFloat() { return Math.fround(this.nextDouble()); }
}

const seeds = [0n, 1n, 0x0123456789abcdefn, MASK];
const vectors = seeds.map(seed => {
  const rng = new MegaRandom(seed);
  return {
    seed: seed.toString(16).padStart(16, '0'),
    uint64: Array.from({length: 8}, () => rng.nextU64().toString(16).padStart(16, '0')),
    int17: Array.from({length: 8}, () => rng.nextInt(17)),
    doubles: Array.from({length: 4}, () => rng.nextDouble()),
    floatBits: Array.from({length: 4}, () => {
      const buffer = new ArrayBuffer(4);
      new DataView(buffer).setFloat32(0, rng.nextFloat(), true);
      return new DataView(buffer).getUint32(0, true).toString(16).padStart(8, '0');
    }),
  };
});
process.stdout.write(JSON.stringify(vectors, null, 2) + '\n');
