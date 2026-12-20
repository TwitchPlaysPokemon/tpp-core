using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using TPP.Matchmaker.Data;
using TPP.Matchmaker.Sim;

namespace TPP.Matchmaker.Tests;

/// <summary>
/// Rules whose results were compared with Pokémon Showdown's gen 4 battles (where it
/// differs, and for Fling's power with each item: with Pokémon Platinum's own code).
/// </summary>
public partial class TurnRulesTest
{
    private static Mon SturdyWith(string move, string item)
    {
        Mon m = Sturdy([move, "Splash"]);
        m.Item = ItemId(item);
        return m;
    }

    /// <summary>The average HP red's Pokémon loses to blue's first move while red does <paramref name="red"/>.</summary>
    private static double AverageLoss(Mon blue, Mon[] reds, byte red) =>
        Enumerable.Range(0, 300).Average(i =>
        {
            Battle b = New([blue], reds, (ulong)i);
            Play(ref b, 0, red);
            return (double)Lost(ref b, 1);
        });

    // ---- weather ----

    [TestCase("Sandstorm", "Guts", 2000)]
    [TestCase("Hail", "Guts", 2000)]
    [TestCase("Sunny Day", "Dry Skin", 4000)]
    public void WeatherFromAMoveActsFourTimes(string move, string ability, int lost)
    {
        Battle b = New(Sturdy([move, "Splash"]), Sturdy(["Splash"], ability));
        Play(ref b, 0, 0);
        for (int i = 0; i < 6; i++) Play(ref b, 1, 0);
        Assert.That((Lost(ref b, 1), b.Weather), Is.EqualTo((lost, WeatherCode.None)));
    }

    [Test]
    public void WeatherFromAnAbilityLasts()
    {
        Battle b = New(Sturdy(["Splash"]), Sturdy(["Splash"]));
        (b.Weather, b.WeatherCtr) = (WeatherCode.Sand, 255);
        for (int i = 0; i < 9; i++) Play(ref b, 0, 0);
        Assert.That(Lost(ref b, 1), Is.EqualTo(9 * 500));
    }

    [TestCase("Dig", WeatherCode.Sand, 0)]
    [TestCase("Dive", WeatherCode.Hail, 0)]
    [TestCase("Fly", WeatherCode.Sand, 500)]
    [TestCase("Shadow Force", WeatherCode.Hail, 500)]
    public void DigAndDiveShelterFromTheWeather(string move, byte weather, int lost)
    {
        Battle b = New(Sturdy([move]), Sturdy(["Splash"]));
        (b.Weather, b.WeatherCtr) = (weather, 5);
        Play(ref b, 0, 0);
        Assert.That(Lost(ref b, 0), Is.EqualTo(lost));
    }

    // ---- coming in ----

    [Test]
    public void SpeedBoostWaitsATurnAfterSwitchingIn()
    {
        Battle b = New([Make(100, ["Splash"]), Make(100, ["Splash"], "Speed Boost")], [Make(100, ["Splash"])]);
        Play(ref b, SwitchTo(1), 0);
        Assert.That(b.At(0).Stages[Stage.Spe], Is.Zero);
        Play(ref b, 0, 0);
        Assert.That(b.At(0).Stages[Stage.Spe], Is.EqualTo(1));
    }

    [Test]
    public void SpeedBoostWorksOnTheFirstTurnOfTheBattle()
    {
        Battle b = New(Make(100, ["Splash"], "Speed Boost"), Make(100, ["Splash"]));
        Play(ref b, 0, 0);
        Assert.That(b.At(0).Stages[Stage.Spe], Is.EqualTo(1));
    }

    [Test]
    public void PaybackDoublesOnAPokemonThatCameInThisTurn()
    {
        Mon fast = Make(300, ["Payback"]);
        Mon[] reds = [Sturdy(["Splash"]), Sturdy(["Splash"])];
        Assert.That(AverageLoss(fast, reds, SwitchTo(1)) / AverageLoss(fast, reds, 0), Is.EqualTo(2).Within(0.1));
    }

    [TestCase(0, 2)]
    [TestCase(2, 0)]
    public void ABatonPassedLeechSeedStillHealsItsPlanter(int planter, int other)
    {
        Battle b = New([Make(300, ["Splash"]), Make(300, ["Splash"])],
            [Sturdy(["Baton Pass"]), Sturdy(["Splash"]), Sturdy(["Splash"])]).Doubles();
        b.At(1).Volatile |= Vol.LeechSeed;
        if (planter == 2) b.At(1).Dflags |= Dflag.SeederSlot1;
        b.At(0).Hp = b.At(2).Hp = 10;
        PlayDoubles(ref b, 1, 0, 1, 0);
        Assert.That(b.Sides[1].Active[0], Is.EqualTo(2), "passed");
        Assert.That((b.At(planter).Hp, b.At(other).Hp), Is.EqualTo(((ushort)400, (ushort)10)));
    }

    // ---- Yawn ----

    [TestCase(0, true)]
    [TestCase(3, false)]
    public void SafeguardStopsYawn(int safeguard, bool drowsy)
    {
        Battle b = New(Make(300, ["Yawn"]), Make(100, ["Splash"]));
        b.Sides[1].Safeguard = (byte)safeguard;
        Play(ref b, 0, 0);
        Assert.That(b.At(1).YawnCtr > 0, Is.EqualTo(drowsy));
    }

    [TestCase("Safeguard")]
    [TestCase("Substitute")]
    public void NothingPutUpAfterAYawnStopsIt(string move)
    {
        Battle b = New(Make(300, ["Yawn", "Splash"]), Make(100, [move, "Splash"]));
        Play(ref b, 0, 0);
        Play(ref b, 1, 1);
        Assert.That(b.At(1).Status, Is.EqualTo(StatusCode.Slp));
    }

    // ---- contact ----

    [Test]
    public void EveryHitOfAMoveTouchesItsTarget()
    {
        Battle b = New(Sturdy(["Double Kick"], "No Guard"), Sturdy(["Splash"], "Rough Skin"));
        Play(ref b, 0, 0);
        Assert.That(Lost(ref b, 0), Is.EqualTo(2000));
    }

    [Test]
    public void AMoveStopsHittingOnceRoughSkinKnocksItsUserOut()
    {
        Mon weak = WithHp(Sturdy(["Double Kick"], "No Guard"), 1);
        Battle one = New([weak, weak], [Sturdy(["Splash"], "Rough Skin")]);
        Play(ref one, 0, 0);
        Battle both = New(Sturdy(["Double Kick"], "No Guard"), Sturdy(["Splash"]));
        Play(ref both, 0, 0);
        Assert.That(one.At(0).Alive(), Is.False);
        Assert.That((double)Lost(ref one, 1) / Lost(ref both, 1), Is.LessThan(0.75));
    }

    [Test]
    public void AMoveStopsHittingOnceItsUserFallsAsleep()
    {
        int fewest = int.MaxValue;
        int most = 0;
        for (ulong i = 0; i < 400; i++)
        {
            Battle b = New(Make(300, ["Fury Swipes"], "Skill Link"), Sturdy(["Splash"], "Effect Spore"), i);
            Play(ref b, 0, 0);
            if (b.At(0).Status != StatusCode.Slp) continue;
            (fewest, most) = (Math.Min(fewest, Lost(ref b, 1)), Math.Max(most, Lost(ref b, 1)));
        }
        Assert.That(most, Is.GreaterThan(3 * fewest), "one to five hits");
    }

    [TestCase("Guts", 0)]
    [TestCase("Rough Skin", 50)]
    public void StruggleMakesContact(string ability, int more)
    {
        Mon spent = Make(300, ["Tackle"]);
        spent.Pp[0] = 0;
        Battle b = New(spent, Sturdy(["Splash"], ability));
        Play(ref b, Act.Struggle, 0);
        Assert.That(Lost(ref b, 1), Is.GreaterThan(0));
        Assert.That(Lost(ref b, 0), Is.EqualTo(100 + more));
    }

    // ---- Jump Kick ----

    private static Mon Kicker(string ability = "Battle Armor")
    {
        Mon m = Make(300, ["Jump Kick"], ability);
        m.Hp = m.MaxHp = 8000;
        return m;
    }

    [Test]
    public void AMissedJumpKickCostsHalfItsDamage()
    {
        var hits = new List<double>();
        var crashes = new List<double>();
        for (ulong i = 0; i < 3000; i++)
        {
            Battle b = New(Kicker(), Sturdy(["Splash"], "Battle Armor"), i);
            Play(ref b, 0, Idle);
            if (Lost(ref b, 1) > 0)
            {
                Assert.That(Lost(ref b, 0), Is.Zero);
                hits.Add(Lost(ref b, 1));
            }
            else
            {
                crashes.Add(Lost(ref b, 0));
            }
        }
        Assert.That(crashes, Has.Count.GreaterThan(50));
        Assert.That(crashes.Average() / hits.Average(), Is.EqualTo(0.5).Within(0.02));
    }

    [Test]
    public void AJumpKickStoppedByProtectCostsHalfItsDamage()
    {
        double hit = Damages(Kicker("No Guard"), Sturdy(["Splash"], "Battle Armor"));
        Battle b = New(Kicker("No Guard"), Sturdy(["Protect"], "Battle Armor"));
        Play(ref b, 0, 0);
        Assert.That(Lost(ref b, 0) / hit, Is.EqualTo(0.5).Within(0.06));
    }

    [TestCase("No Guard", 200)]
    [TestCase("Magic Guard", 0)]
    public void AJumpKickAtAGhostCostsHalfTheGhostsHp(string ability, int lost)
    {
        Battle b = New(Kicker(ability), Make(100, ["Splash"], type: TypeId.Ghost));
        Play(ref b, 0, 0);
        Assert.That((Lost(ref b, 0), Lost(ref b, 1)), Is.EqualTo((lost, 0)));
    }

    [Test]
    public void AJumpKickAtAPokemonUndergroundCrashes()
    {
        Battle b = New(Kicker(), Make(400, ["Dig"]));
        Play(ref b, 0, 0);
        Assert.That(Lost(ref b, 0), Is.InRange(20, 200));
    }

    // ---- items ----

    [TestCase("Leech Seed", 1300)]
    [TestCase("Ingrain", 650)]
    [TestCase("Aqua Ring", 650)]
    public void BigRootAddsToHealingOverTime(string move, int healed)
    {
        Mon m = WithHp(SturdyWith(move, "Big Root"), 1000);
        m.Ability = AbilityId("No Guard");
        Battle b = New(m, Sturdy(["Splash"]));
        Play(ref b, 0, 0);
        Assert.That(b.At(0).Hp - 1000, Is.EqualTo(healed));
    }

    [TestCase("Nugget", 30)]
    [TestCase("Potion", 30)]
    [TestCase("Lucky Egg", 30)]
    [TestCase("Odd Keystone", 80)]
    [TestCase("Soothe Bell", 10)]
    [TestCase("Iron Ball", 130)]
    [TestCase("Cheri Berry", 10)]
    [TestCase("Flame Plate", 90)]
    [TestCase("Dusk Ball", 0)]
    [TestCase("Flame Mail", 0)]
    public void FlingsAlmostAnyItem(string item, int power)
    {
        Battle b = New(SturdyWith("Fling", item), Sturdy(["Splash"]));
        Assert.That(Mechanics.EffectivePower(ref b, Golden.Sim, 0, 1, 0).Item1, Is.EqualTo(power));
        Play(ref b, 0, 0);
        Assert.That((Lost(ref b, 1) > 0, b.At(0).HasItem()), Is.EqualTo((power > 0, power == 0)));
    }

    [TestCase("Strength", 0.5)]
    [TestCase("Surf", 1.0)]
    public void MetalPowderDoublesDittosDefenseOnly(string move, double factor)
    {
        Mon ditto = SturdyWith("Splash", "Metal Powder");
        ditto.Species = 132;
        double normally = Damages(Make(300, [move]), Sturdy(["Splash"]));
        Assert.That(Damages(Make(300, [move]), ditto) / normally, Is.EqualTo(factor).Within(0.03));
    }

    // ---- Encore, Feint ----

    [Test]
    public void EncoreEndsWhenTheMoveRunsOutOfPp()
    {
        Mon red = Make(100, ["Splash", "Seismic Toss"]);
        red.Pp[0] = 1;
        Battle b = New(Make(300, ["Splash"]), red);
        b.At(1).Volatile |= Vol.Encore;
        (b.At(1).EncoreMove, b.At(1).EncoreCtr) = (0, 6);
        Play(ref b, 0, 0);
        Assert.That(b.At(1).Volatile & Vol.Encore, Is.Zero);
        (U8X9 acts, int n) = Policy.LegalActions(ref b, Golden.Sim, 1);
        Assert.That((n, acts[0]), Is.EqualTo((1, (byte)1)), "free to use its other move");
    }

    [Test]
    public void TheAiDoesNotCountOnFeintAfterAProtect()
    {
        Battle b = New(Make(300, ["Splash", "Feint"]), WithHp(Make(100, ["Protect", "Splash"]), 60));
        Play(ref b, 0, 0);
        Assert.That(b.At(1).ProtectCtr, Is.GreaterThan(0), "it did protect itself");
        Battle without = b;
        without.At(0).NMoves = 1;
        Assert.That(Policy.Eval(ref b, Golden.Sim, new EvalWeights()),
            Is.EqualTo(Policy.Eval(ref without, Golden.Sim, new EvalWeights())));
    }

    // ---- Substitute ----

    [TestCase("Encore")]
    [TestCase("Taunt")]
    [TestCase("Torment")]
    [TestCase("Disable")]
    [TestCase("Spite")]
    [TestCase("Attract")]
    public void ASubstituteDoesNotStop(string move)
    {
        Battle b = New(Make(300, [move, "Splash"], "No Guard"), Make(100, ["Splash", "Tackle"], gender: 2));
        Play(ref b, 1, 0);
        b.At(1).Volatile |= Vol.Substitute;
        b.At(1).SubHp = 100;
        byte pp = b.At(1).Pp[0];
        Play(ref b, 0, 1);
        Mon foe = b.At(1);
        bool works = move switch
        {
            "Encore" => (foe.Volatile & Vol.Encore) != 0,
            "Taunt" => foe.TauntCtr > 0,
            "Torment" => (foe.Vol2 & Vol2.Torment) != 0,
            "Disable" => foe.DisableCtr > 0,
            "Spite" => foe.Pp[0] == pp - 4,
            _ => (foe.Volatile & Vol.Attract) != 0,
        };
        Assert.That(works, Is.True);
    }

    [TestCase("Mean Look")]
    [TestCase("Yawn")]
    [TestCase("Confuse Ray")]
    public void ASubstituteStillStops(string move)
    {
        Battle b = New(Make(300, [move], "No Guard"), Make(100, ["Splash"]));
        b.At(1).Volatile |= Vol.Substitute;
        b.At(1).SubHp = 100;
        Play(ref b, 0, 0);
        Assert.That(b.At(1).Volatile & (Vol.Trapped | Vol.Confused), Is.Zero);
        Assert.That(b.At(1).YawnCtr, Is.Zero);
    }

    private static int HpChangeFromASubstitute(string move, string foeAbility = "Guts", string? item = null)
    {
        Battle b = New(WithHp(Make(300, [move], "No Guard", item), 200), Make(100, ["Splash"], foeAbility));
        b.At(1).Volatile |= Vol.Substitute;
        b.At(1).SubHp = 30;
        Play(ref b, 0, 0);
        Assert.That((b.At(1).Volatile & Vol.Substitute, Lost(ref b, 1)), Is.EqualTo((0u, 0)));
        return b.At(0).Hp - 200;
    }

    [TestCase("Giga Drain", "Guts", 15)]
    [TestCase("Drain Punch", "Guts", 15)]
    [TestCase("Giga Drain", "Liquid Ooze", -15)]
    public void DrainingASubstituteHeals(string move, string ability, int change) =>
        Assert.That(HpChangeFromASubstitute(move, ability), Is.EqualTo(change));

    [Test]
    public void ShellBellDoesNotHealFromASubstitute() =>
        Assert.That(HpChangeFromASubstitute("Tackle", item: "Shell Bell"), Is.Zero);

    [TestCase("Double-Edge", 10)]
    [TestCase("Brave Bird", 10)]
    [TestCase("Head Smash", 15)]
    [TestCase("Take Down", 7)]
    public void RecoilIsAnExactFractionOfTheDamage(string move, int recoil) =>
        Assert.That(HpChangeFromASubstitute(move), Is.EqualTo(-recoil));

    // ---- more single moves ----

    [TestCase("Guts", TypeId.Ghost)]
    [TestCase("Wonder Guard", TypeId.Poison)]
    public void BrickBreakRemovesScreensOfAnImmunePokemon(string ability, byte type)
    {
        Battle b = New(Make(300, ["Brick Break"]), Make(100, ["Splash"], ability, type: type));
        b.Sides[1].Reflect = b.Sides[1].LightScreen = 5;
        Play(ref b, 0, 0);
        Assert.That((Lost(ref b, 1), b.Sides[1].Reflect, b.Sides[1].LightScreen),
            Is.EqualTo((0, (byte)0, (byte)0)));
    }

    [TestCase("Mimic", false)]
    [TestCase("Metronome", true)]
    public void EncoreDoesNotWorkOnMimic(string move, bool works)
    {
        Battle b = New(Make(300, ["Encore"], "No Guard"), Make(100, [move]));
        b.At(1).LastMoveId = (ushort)(b.At(1).Moves[0] + 1);
        Play(ref b, 0, Idle);
        Assert.That((b.At(1).Volatile & Vol.Encore) != 0, Is.EqualTo(works));
    }

    [TestCase("Protect")]
    [TestCase("Detect")]
    [TestCase("Endure")]
    public void ProtectIsNoFasterThanFollowMe(string move) =>
        Assert.That(Golden.Sim.Moves[Make(100, [move]).Moves[0]].Priority,
            Is.EqualTo(Golden.Sim.Moves[Make(100, ["Follow Me"]).Moves[0]].Priority));

    [Test]
    public void SecretPowerMakesNoContact()
    {
        Battle b = New(Make(300, ["Secret Power"]), Sturdy(["Splash"], "Rough Skin"));
        Play(ref b, 0, 0);
        Assert.That((Lost(ref b, 0), Lost(ref b, 1) > 0), Is.EqualTo((0, true)));
    }
}
