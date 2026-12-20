using System.Numerics;

namespace TPP.Matchmaker;

/// <summary>
/// Small deterministic random number generator: xoshiro128** seeded through splitmix64.
/// Everything random in the matchmaker (instantiating sets, drafting, battles) draws from it,
/// so a seed fully determines a result.
/// </summary>
public struct Rng
{
    private uint _s0, _s1, _s2, _s3;

    public static ulong SplitMix64(ref ulong state)
    {
        unchecked
        {
            state += 0x9E37_79B9_7F4A_7C15UL;
            ulong z = state;
            z = (z ^ (z >> 30)) * 0xBF58_476D_1CE4_E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D0_49BB_1331_11EBUL;
            return z ^ (z >> 31);
        }
    }

    public Rng(ulong seed)
    {
        ulong st = seed;
        ulong a = SplitMix64(ref st);
        ulong b = SplitMix64(ref st);
        _s0 = (uint)a;
        _s1 = (uint)(a >> 32);
        _s2 = (uint)b;
        _s3 = (uint)(b >> 32);
    }

    /// <summary>An independent stream for (seed, index).</summary>
    public static Rng ForIndex(ulong seed, ulong index)
    {
        ulong st = unchecked(seed ^ (index * 0xD6E8_FEB8_6659_FD93UL));
        return new Rng(SplitMix64(ref st));
    }

    public static Rng FromState(uint s0, uint s1, uint s2, uint s3) =>
        new() { _s0 = s0, _s1 = s1, _s2 = s2, _s3 = s3 };

    public readonly (uint S0, uint S1, uint S2, uint S3) State => (_s0, _s1, _s2, _s3);

    public uint NextU32()
    {
        unchecked
        {
            uint result = BitOperations.RotateLeft(_s1 * 5, 7) * 9;
            uint t = _s1 << 9;
            _s2 ^= _s0;
            _s3 ^= _s1;
            _s1 ^= _s2;
            _s0 ^= _s3;
            _s2 ^= t;
            _s3 = BitOperations.RotateLeft(_s3, 11);
            return result;
        }
    }

    public ulong NextU64()
    {
        ulong hi = NextU32();
        return (hi << 32) | NextU32();
    }

    /// <summary>Uniform integer in <c>0..n</c> (n &gt; 0).</summary>
    public uint Below(uint n) => (uint)(((ulong)NextU32() * n) >> 32);

    /// <summary><see cref="Below(uint)"/> for a collection size.</summary>
    public int Below(int n) => (int)Below((uint)n);

    /// <summary>Uniform float in [0, 1).</summary>
    public double NextDouble() => (NextU32() >> 8) / 16777216.0;
}
