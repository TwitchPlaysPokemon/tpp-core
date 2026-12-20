using System;
using System.Linq;
using NUnit.Framework;
using TPP.Matchmaker.Data;
using TPP.Matchmaker.Sim;

namespace TPP.Matchmaker.Tests;

/// <summary>Gen 4 rules of single moves and abilities.</summary>
public partial class TurnRulesTest
{
    /// <summary>Plain Pokémon with plenty of HP, so that nothing faints.</summary>
    private static Mon Sturdy(string[] moves, string ability = "Guts", byte type = TypeId.Normal, byte gender = 1)
    {
        Mon m = Make(100, moves, ability, type: type, gender: gender);
        m.Hp = m.MaxHp = 8000;
        return m;
    }

    private static int Lost(ref Battle b, int pos) => b.At(pos).MaxHp - b.At(pos).Hp;

    /// <summary>The average damage of blue's first move, over the battles in which it hits.</summary>
    private static double Damages(Mon blue, Mon red)
    {
        double[] hits = Enumerable.Range(0, 400).Select(i =>
        {
            Battle b = New(blue, red, (ulong)i);
            Play(ref b, 0, Idle);
            return (double)Lost(ref b, 1);
        }).Where(d => d > 0).ToArray();
        return hits.Length == 0 ? 0 : hits.Average();
    }

    private static double Damages(string move, string ability = "Guts", string foeAbility = "Guts") =>
        Damages(Make(300, [move], ability), Sturdy(["Splash"], foeAbility));

    // ---- Encore, Disable, Spite ----

    [TestCase(300)]
    [TestCase(50)]
    public void EncoreHoldsAFoeToItsLastMove(int speed)
    {
        Battle b = New(Make(speed, ["Encore", "Splash"]), Make(100, ["Splash", "Seismic Toss"]));
        Play(ref b, 1, 0);
        Play(ref b, 0, 1);
        if (speed > 100)
        {
            Assert.That(b.At(0).Hp, Is.EqualTo(400), "encored before it could use the move it chose");
            (U8X9 acts, int n) = Policy.LegalActions(ref b, Golden.Sim, 1);
            Assert.That((n, acts[0]), Is.EqualTo((1, (byte)0)));
        }
        else
        {
            Assert.That(b.At(0).Hp, Is.EqualTo(300));
            (U8X9 acts, int n) = Policy.LegalActions(ref b, Golden.Sim, 1);
            Assert.That((n, acts[0]), Is.EqualTo((1, (byte)1)));
        }
    }

    [Test]
    public void EncoreFailsOnAPokemonThatHasNotMoved()
    {
        Battle b = New([Make(300, ["Encore", "Splash"])], [Make(100, ["Splash"]), Make(100, ["Splash"])]);
        Play(ref b, 1, 0);
        Play(ref b, 1, SwitchTo(1));
        Play(ref b, 0, Idle);
        Assert.That(b.At(1).Volatile & Vol.Encore, Is.EqualTo(0u));
    }

    [Test]
    public void DisableStopsTheMoveAFoeJustChose()
    {
        int disabled = 0;
        for (ulong i = 0; i < 50; i++)
        {
            Battle b = New(Make(300, ["Disable", "Splash"]), Make(100, ["Seismic Toss", "Splash"]), i);
            Play(ref b, 1, 0);
            Play(ref b, 0, 0);
            Assert.That(b.At(0).Hp, Is.EqualTo(b.At(1).DisableCtr > 0 ? 300 : 200));
            if (b.At(1).DisableCtr > 0) disabled++;
        }
        Assert.That(disabled, Is.GreaterThan(25));
    }

    [Test]
    public void SpiteTakesPpFromTheLastMove()
    {
        Battle b = New(Make(300, ["Spite", "Splash"]), Make(100, ["Splash", "Tackle"]));
        Play(ref b, 1, 0);
        byte pp = b.At(1).Pp[0];
        Play(ref b, 0, 1);
        Assert.That(b.At(1).Pp[0], Is.EqualTo(pp - 4));
    }

    // ---- moves with a condition or a price ----

    [Test]
    public void DreamEaterNeedsASleepingTarget()
    {
        Mon asleep = Sturdy(["Splash"]);
        (asleep.Status, asleep.StatusCtr) = (StatusCode.Slp, 5);
        Assert.That(Damages("Dream Eater"), Is.Zero);
        Assert.That(Damages(Make(300, ["Dream Eater"]), asleep), Is.GreaterThan(50));
    }

    [Test]
    public void FutureSightLandsTwoTurnsLaterOnWhoeverIsThere()
    {
        int hits = 0;
        for (ulong i = 0; i < 200; i++)
        {
            // Psychic-type damage would do nothing to a Dark type.
            Battle b = New([Make(300, ["Future Sight", "Splash"])],
                [Make(100, ["Splash"]), Make(100, ["Splash"], type: TypeId.Dark)], i);
            Play(ref b, 0, 0);
            Play(ref b, 0, SwitchTo(1));
            Assert.That(b.Sides[1].Mons[0].Hp + b.Sides[1].Mons[1].Hp, Is.EqualTo(800), "not yet");
            Play(ref b, 1, 0);
            Assert.That(b.Sides[1].Mons[0].Hp, Is.EqualTo(400));
            if (b.At(1).Hp < 400) hits++;
            ushort hp = b.At(1).Hp;
            for (int k = 0; k < 3; k++) Play(ref b, 1, 0);
            Assert.That(b.At(1).Hp, Is.EqualTo(hp), "the second use, with one on its way, failed");
        }
        Assert.That(hits, Is.InRange(165, 195), "90% accurate");
    }

    [Test]
    public void TheAiCountsAFutureSightOnItsWay()
    {
        Battle b = New(Make(300, ["Future Sight", "Splash"]), Make(100, ["Splash"]));
        int before = Policy.Eval(ref b, Golden.Sim, new EvalWeights());
        Play(ref b, 0, 0);
        Assert.That(Policy.Eval(ref b, Golden.Sim, new EvalWeights()), Is.GreaterThan(before));
    }

    [Test]
    public void LastResortComesLast()
    {
        Battle b = New(Make(300, ["Last Resort", "Splash", "Growl"]), Sturdy(["Splash"]));
        Play(ref b, 0, Idle);
        Play(ref b, 1, Idle);
        Play(ref b, 0, Idle);
        Assert.That(Lost(ref b, 1), Is.Zero);
        Play(ref b, 2, Idle);
        Play(ref b, 0, Idle);
        Assert.That(Lost(ref b, 1), Is.GreaterThan(0));
        Assert.That(Damages(Make(300, ["Last Resort"]), Sturdy(["Splash"])), Is.Zero, "its only move");
    }

    [Test]
    public void NaturalGiftUsesUpTheBerry()
    {
        Battle b = New(Make(300, ["Natural Gift"], item: "Oran Berry"), Sturdy(["Splash"]));
        Play(ref b, 0, Idle);
        int lost = Lost(ref b, 1);
        Assert.That((lost > 0, b.At(0).ItemConsumed), Is.EqualTo((true, (byte)1)));
        Play(ref b, 0, Idle);
        Assert.That(Lost(ref b, 1), Is.EqualTo(lost));
    }

    // ---- moves that build up or lock in ----

    /// <summary>Damage of each of the first uses in battles where all of them hit, averaged.</summary>
    private static double[] Uses(Mon blue, int uses)
    {
        var sum = new double[uses];
        int n = 0;
        for (ulong i = 0; i < 1500; i++)
        {
            Battle b = New(blue, Sturdy(["Splash"]), i);
            b.At(1).Hp = b.At(1).MaxHp = 60000;
            var dealt = new int[uses];
            for (int k = 0; k < uses; k++)
            {
                int before = b.At(1).Hp;
                Play(ref b, 0, Idle);
                dealt[k] = before - b.At(1).Hp;
            }
            if (dealt.Contains(0)) continue;
            for (int k = 0; k < uses; k++) sum[k] += dealt[k];
            n++;
        }
        return sum.Select(s => s / n).ToArray();
    }

    [TestCase("Rollout", new[] { 1.0, 2, 4, 8, 16, 1 })]
    [TestCase("Ice Ball", new[] { 1.0, 2, 4, 8, 16, 1 })]
    [TestCase("Fury Cutter", new[] { 1.0, 2, 4, 8, 16, 16 })]
    public void DoublesWithEachUseInARow(string move, double[] expected)
    {
        double[] uses = Uses(Make(300, [move]), 6);
        for (int k = 0; k < expected.Length; k++)
            Assert.That(uses[k] / uses[0], Is.EqualTo(expected[k]).Within(22).Percent, $"use {k + 1}");
    }

    [Test]
    public void RolloutLocksInUntilItMissesOrIsDone()
    {
        int missed = 0;
        for (ulong i = 0; i < 100; i++)
        {
            Battle b = New([Make(300, ["Rollout", "Splash"]), Make(300, ["Splash"])], [Sturdy(["Splash"])], i);
            byte pp = b.At(0).Pp[0];
            for (int use = 1; use <= 5; use++)
            {
                int before = Lost(ref b, 1);
                Play(ref b, 0, Idle);
                bool hit = Lost(ref b, 1) > before;
                Assert.That(Legal(ref b), Has.Length.EqualTo(hit && use < 5 ? 1 : 3), $"after use {use}");
                if (hit) continue;
                missed++;
                break;
            }
            Assert.That(b.At(0).Pp[0], Is.EqualTo(pp - 1), "paid for once");
            Assert.That(b.At(0).Volatile & Vol.Confused, Is.EqualTo(0u));
        }
        Assert.That(missed, Is.InRange(20, 65));
    }

    [Test]
    public void DefenseCurlDoublesRollout()
    {
        Battle b = New(Make(300, ["Defense Curl", "Rollout"]), Sturdy(["Splash"]));
        Play(ref b, 0, Idle);
        (uint curled, _) = Mechanics.EffectivePower(ref b, Golden.Sim, 0, 1, 1);
        Assert.That(curled, Is.EqualTo(60));
    }

    [Test]
    public void FuryCutterGrowsUntilAMoveFails()
    {
        // Platinum: another move in between doesn't end it, one that doesn't work does.
        Battle b = New(Make(300, ["Fury Cutter", "Growl"]), Sturdy(["Splash", "Protect"]));
        while (b.At(0).FuryCutterCtr < 3) Play(ref b, 0, Idle);
        Play(ref b, 1, 0);
        (uint power, _) = Mechanics.EffectivePower(ref b, Golden.Sim, 0, 1, 0);
        Assert.That(power, Is.EqualTo(80));
        Play(ref b, 1, 1);
        (power, _) = Mechanics.EffectivePower(ref b, Golden.Sim, 0, 1, 0);
        Assert.That(power, Is.EqualTo(10));
    }

    [Test]
    public void UproarLocksInAndKeepsEveryoneAwake()
    {
        var uses = new int[100];
        for (int i = 0; i < uses.Length; i++)
        {
            Battle b = New([Make(300, ["Uproar", "Splash"])], [Sturdy(["Spore", "Splash"])], (ulong)i);
            (b.At(1).Status, b.At(1).StatusCtr) = (StatusCode.Slp, 5);
            Play(ref b, 0, Idle);
            Assert.That(b.At(1).Status, Is.Zero, "woken up");
            uses[i] = 1;
            while (Legal(ref b).Length == 1)
            {
                Play(ref b, 0, uses[i] == 1 ? (byte)0 : (byte)1);
                if (uses[i] == 1) Assert.That(b.At(0).Status, Is.Zero, "can't fall asleep");
                uses[i]++;
                if (b.At(0).Status == StatusCode.Slp) break;
            }
            Assert.That(b.At(0).Volatile & Vol.Confused, Is.EqualTo(0u));
        }
        Assert.That(uses.Distinct().Order(), Is.EqualTo(new[] { 3, 4, 5, 6 }));
    }

    [Test]
    public void TripleKickHitsHarderEachTimeAndCanMissPartWay()
    {
        int[] damage = Enumerable.Range(0, 600).Select(i =>
        {
            Battle b = New(Make(300, ["Triple Kick"]), Sturdy(["Splash"]), (ulong)i);
            Play(ref b, 0, Idle);
            return Lost(ref b, 1);
        }).Where(d => d > 0).ToArray();
        // All three: 10 + 20 + 30 power, like Double Kick's 30 + 30. The first alone: a sixth of that.
        Assert.That(damage.Average() / Damages("Double Kick"), Is.InRange(0.78, 1.02));
        Assert.That((double)damage.Count(d => d < 0.35 * Damages("Double Kick")) / damage.Length, Is.InRange(0.05, 0.16));
    }

    // ---- what a hit does to its target ----

    [Test]
    public void BrickBreakRemovesScreensBeforeItHits()
    {
        Mon blue = Make(300, ["Brick Break"]);
        double with = 0, without = 0;
        for (ulong i = 0; i < 200; i++)
        {
            Battle plain = New(blue, Sturdy(["Splash"]), i), screened = plain;
            screened.Sides[1].Reflect = screened.Sides[1].LightScreen = 5;
            Play(ref plain, 0, Idle);
            Play(ref screened, 0, Idle);
            Assert.That((screened.Sides[1].Reflect, screened.Sides[1].LightScreen), Is.EqualTo(((byte)0, (byte)0)));
            (with, without) = (with + Lost(ref screened, 1), without + Lost(ref plain, 1));
        }
        Assert.That(with, Is.EqualTo(without));
    }

    [TestCase("Wake-Up Slap", StatusCode.Slp)]
    [TestCase("Smelling Salts", StatusCode.Par)]
    public void DoublesOnAStatusAndCuresIt(string move, byte status)
    {
        Mon ill = Sturdy(["Splash"]);
        (ill.Status, ill.StatusCtr) = (status, 5);
        Assert.That(Damages(Make(300, [move]), ill) / Damages(move), Is.InRange(1.85, 2.1));
        Battle b = New(Make(300, [move]), ill);
        Play(ref b, 0, Idle);
        Assert.That(b.At(1).Status, Is.Zero);
    }

    [TestCase("Flamethrower", true)]
    [TestCase("Tackle", false)]
    [TestCase("Will-O-Wisp", false)]
    public void AFireAttackThawsItsTarget(string move, bool thaws)
    {
        Battle b = New(Make(300, [move]), Sturdy(["Splash"]));
        b.At(1).Status = StatusCode.Frz;
        Play(ref b, 0, Idle);
        Assert.That(b.At(1).Status, Is.EqualTo(thaws ? StatusCode.None : StatusCode.Frz));
    }

    [Test]
    public void ASubstituteTakesTheSideEffectOfTheHitThatBreaksIt()
    {
        int broke = 0;
        for (ulong i = 0; i < 20; i++)
        {
            Battle b = New(Make(300, ["Icy Wind"]), Make(100, ["Splash"]), i);
            b.At(1).Volatile |= Vol.Substitute;
            b.At(1).SubHp = 1;
            Play(ref b, 0, Idle);
            if ((b.At(1).Volatile & Vol.Substitute) == 0) broke++;
            Assert.That((b.At(1).Hp, b.At(1).Stages[Stage.Spe]), Is.EqualTo(((ushort)400, (sbyte)0)));
        }
        Assert.That(broke, Is.GreaterThan(10));
    }

    [Test]
    public void RecoilCountsWhatASubstituteTook()
    {
        Battle b = New(Make(300, ["Double-Edge"]), Make(100, ["Splash"]));
        b.At(1).Volatile |= Vol.Substitute;
        b.At(1).SubHp = 30;
        Play(ref b, 0, Idle);
        Assert.That(b.At(0).Hp, Is.EqualTo(400 - 10));
    }

    [Test]
    public void WishHealsHalfTheHpOfThePokemonItReaches()
    {
        Mon small = Make(300, ["Splash"]);
        (small.Hp, small.MaxHp) = (10, 200);
        Battle b = New([Make(300, ["Wish"]), small], [Make(100, ["Splash"])]);
        Play(ref b, 0, Idle);
        Play(ref b, SwitchTo(1), Idle);
        Assert.That(b.At(0).Hp, Is.EqualTo(110));
    }

    [Test]
    public void ConfusionDamageDependsOnTheLevel()
    {
        int Worst(byte level) => Enumerable.Range(0, 60).Max(i =>
        {
            Battle b = New(Make(300, ["Splash"]), Make(100, ["Splash"]), (ulong)i);
            b.At(0).Level = level;
            b.At(0).Volatile |= Vol.Confused;
            b.At(0).ConfuseCtr = 5;
            Play(ref b, 0, Idle);
            return Lost(ref b, 0);
        });
        Assert.That(Worst(100), Is.InRange(30, 36));
        Assert.That(Worst(5), Is.InRange(1, 6));
    }

    // ---- abilities ----

    [TestCase("Overheat", "Thick Fat", 0.5)]
    [TestCase("Overheat", "Heatproof", 0.5)]
    [TestCase("Aura Sphere", "Filter", 0.75)]
    public void MoldBreakerIgnoresAbilitiesThatSoftenAHit(string move, string ability, double normally)
    {
        Assert.That(Damages(move, foeAbility: ability) / Damages(move), Is.EqualTo(normally).Within(10).Percent);
        Assert.That(Damages(move, "Mold Breaker", ability) / Damages(move), Is.EqualTo(1).Within(10).Percent);
    }

    [TestCase("Guts", false)]
    [TestCase("Mold Breaker", true)]
    public void MoldBreakerIgnoresSturdyAndClearBody(string ability, bool works)
    {
        Battle growl = New(Make(300, ["Growl"], ability), Make(100, ["Splash"], "Clear Body"));
        Play(ref growl, 0, Idle);
        Assert.That(growl.At(1).Stages[Stage.Atk], Is.EqualTo(works ? -1 : 0));
        Assert.That(Damages("Fissure", ability, "Sturdy") > 0, Is.EqualTo(works));
    }

    [Test]
    public void UnawareIgnoresTheOtherSidesStages()
    {
        Mon boosted = Make(300, ["Tackle"]), wall = Sturdy(["Splash"]);
        boosted.Stages[Stage.Atk] = 6;
        wall.Stages[Stage.Def] = 6;
        Mon unawareWall = Sturdy(["Splash"], "Unaware"), unaware = Make(300, ["Tackle"], "Unaware");
        double plain = Damages("Tackle");
        Assert.That(Damages(boosted, Sturdy(["Splash"])) / plain, Is.GreaterThan(3));
        Assert.That(Damages(boosted, unawareWall) / plain, Is.EqualTo(1).Within(5).Percent);
        Assert.That(Damages(unaware, wall) / plain, Is.EqualTo(1).Within(5).Percent);
    }

    [TestCase(1, 1.25)]
    [TestCase(2, 0.75)]
    [TestCase(0, 1)]
    public void RivalryDependsOnTheGenders(int foeGender, double factor)
    {
        double damage = Damages(Make(300, ["Tackle"], "Rivalry"), Sturdy(["Splash"], gender: (byte)foeGender));
        Assert.That(damage / Damages("Tackle"), Is.EqualTo(factor).Within(6).Percent);
    }

    [TestCase("Thunder Wave", "Volt Absorb")]
    [TestCase("Thunder Wave", "Motor Drive")]
    [TestCase("Will-O-Wisp", "Flash Fire")]
    public void AbsorbingAbilitiesTakeStatusMovesToo(string move, string ability)
    {
        for (ulong i = 0; i < 20; i++)
        {
            Battle b = New(Make(300, [move]), Make(100, ["Splash"], ability), i);
            b.At(1).Hp = 200;
            Play(ref b, 0, Idle);
            Assert.That(b.At(1).Status, Is.Zero);
            bool hit = ability switch
            {
                "Volt Absorb" => b.At(1).Hp == 300,
                "Motor Drive" => b.At(1).Stages[Stage.Spe] == 1,
                _ => (b.At(1).Volatile & Vol.FlashFire) != 0,
            };
            if (hit) return;
        }
        Assert.Fail("it never took effect");
    }

    [TestCase("Shadow Tag", true)]
    [TestCase("Guts", false)]
    public void ShadowTagDoesNotHoldItsLike(string ability, bool free)
    {
        Battle b = New([Make(300, ["Splash"], ability), Make(300, ["Splash"])], [Make(100, ["Splash"], "Shadow Tag")]);
        Assert.That(Mechanics.CanSwitch(ref b, Golden.Sim, 0), Is.EqualTo(free));
    }

    [Test]
    public void DrizzleMakesRainLast()
    {
        Battle b = New([Make(300, ["Splash"]), Make(300, ["Splash"], "Drizzle")], [Make(100, ["Rain Dance", "Splash"])]);
        Play(ref b, 0, 0);
        Play(ref b, SwitchTo(1), 1);
        for (int k = 0; k < 8; k++) Play(ref b, 0, 1);
        Assert.That(b.Weather, Is.EqualTo(WeatherCode.Rain));
    }

    [TestCase(0, StatusCode.Psn)]
    [TestCase(5, StatusCode.None)]
    public void SafeguardStopsToxicSpikes(int safeguard, byte expected)
    {
        Battle b = New([Make(300, ["Splash"]), Make(300, ["Splash"])], [Make(100, ["Splash"])]);
        b.Sides[0].ToxicSpikes = 1;
        b.Sides[0].Safeguard = (byte)safeguard;
        Play(ref b, SwitchTo(1), Idle);
        Assert.That(b.At(0).Status, Is.EqualTo(expected));
    }
}
