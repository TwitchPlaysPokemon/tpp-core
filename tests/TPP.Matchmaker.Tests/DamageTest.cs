using NUnit.Framework;
using TPP.Matchmaker.Sim;

namespace TPP.Matchmaker.Tests;

public class DamageTest
{
    [Test]
    public void StageTables()
    {
        Assert.That(Damage.StageMult(0), Is.EqualTo((2u, 2u)));
        Assert.That(Damage.StageMult(2), Is.EqualTo((4u, 2u)));
        Assert.That(Damage.StageMult(-1), Is.EqualTo((2u, 3u)));
        Assert.That(Damage.StageMult(6), Is.EqualTo((8u, 2u)));
        Assert.That(Damage.AccStageMult(-6), Is.EqualTo((3u, 9u)));
        Assert.That(Damage.CritRate48(0), Is.EqualTo(3u));
        Assert.That(Damage.CritRate48(2), Is.EqualTo(12u));
    }
}
