using System.Globalization;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;

namespace TPP.Matchmaker.Tests;

public class RngTest
{
    private static uint[] State(Rng rng)
    {
        (uint a, uint b, uint c, uint d) = rng.State;
        return [a, b, c, d];
    }

    private static uint[] Uints(JsonElement e) => e.EnumerateArray().Select(x => x.GetUInt32()).ToArray();

    [Test]
    public void MatchesKnownStreams()
    {
        JsonElement golden = Golden.ReadJson(Golden.Vendored("rng.json"));
        int streams = 0;
        foreach (JsonElement stream in golden.GetProperty("streams").EnumerateArray())
        {
            ulong seed = ulong.Parse(stream.GetProperty("seed").GetString()!, CultureInfo.InvariantCulture);
            var rng = new Rng(seed);
            Assert.That(State(rng), Is.EqualTo(Uints(stream.GetProperty("state"))), $"seed {seed}: state");
            foreach (uint expected in Uints(stream.GetProperty("next_u32")))
                Assert.That(rng.NextU32(), Is.EqualTo(expected), $"seed {seed}: next_u32");
            foreach (JsonElement below in stream.GetProperty("then_below").EnumerateArray())
            {
                uint n = below.GetProperty("n").GetUInt32();
                Assert.That(rng.Below(n), Is.EqualTo(below.GetProperty("value").GetUInt32()), $"seed {seed}: below({n})");
            }
            foreach (JsonElement f in stream.GetProperty("then_f64").EnumerateArray())
                Assert.That(rng.NextDouble(), Is.EqualTo(f.GetDouble()), $"seed {seed}: f64");
            foreach (JsonElement u in stream.GetProperty("then_next_u64").EnumerateArray())
                Assert.That(rng.NextU64(), Is.EqualTo(ulong.Parse(u.GetString()!, CultureInfo.InvariantCulture)),
                    $"seed {seed}: next_u64");
            Assert.That(State(rng), Is.EqualTo(Uints(stream.GetProperty("state_after"))), $"seed {seed}: state after");
            foreach (JsonElement forIndex in stream.GetProperty("for_index").EnumerateArray())
            {
                ulong index = ulong.Parse(forIndex.GetProperty("index").GetString()!, CultureInfo.InvariantCulture);
                Assert.That(State(Rng.ForIndex(seed, index)), Is.EqualTo(Uints(forIndex.GetProperty("state"))),
                    $"for_index({seed}, {index})");
            }
            streams++;
        }
        Assert.That(streams, Is.EqualTo(5));
    }

    [Test]
    public void IsDeterministic()
    {
        var a = new Rng(42);
        var b = new Rng(42);
        for (int i = 0; i < 100; i++) Assert.That(a.NextU32(), Is.EqualTo(b.NextU32()));
        var c = new Rng(43);
        Assert.That(a.NextU32(), Is.Not.EqualTo(c.NextU32()));
    }

    [Test]
    public void BelowIsInRange()
    {
        var rng = new Rng(1);
        for (int i = 0; i < 10_000; i++) Assert.That(rng.Below(7u), Is.LessThan(7u));
    }

    [Test]
    public void FromStateContinuesAStream()
    {
        var a = new Rng(7);
        a.NextU32();
        (uint s0, uint s1, uint s2, uint s3) = a.State;
        Rng b = Rng.FromState(s0, s1, s2, s3);
        Assert.That(b.NextU64(), Is.EqualTo(a.NextU64()));
    }
}
