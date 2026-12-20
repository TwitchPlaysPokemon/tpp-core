using System;
using System.Linq;
using NUnit.Framework;
using TPP.Matchmaker.Sim;

namespace TPP.Matchmaker.Tests;

/// <summary>
/// Rules taken from Pokémon Platinum's own code (pret/pokeplatinum). It decides where Pokémon Showdown's
/// gen 4 battles do something else.
/// </summary>
public partial class TurnRulesTest
{
    private static Mon AtSpeed(Mon m, ushort speed)
    {
        m.Stats[Stage.Spe] = speed;
        return m;
    }

    private static Mon AtLevel(Mon m, byte level)
    {
        m.Level = level;
        return m;
    }

    private static bool Holds(ref Battle b, int pos, string item) =>
        b.At(pos).HasItem() && b.At(pos).Item == ItemId(item);

    private static bool HasFlag(ref Battle b, int pos, uint flag) => (b.At(pos).Volatile & flag) != 0;

    private static int Move(string name) => Golden.Tables.MoveIndex(name)!.Value;

    /// <summary>Like <see cref="Play"/> for two Pokémon a side, each with its action and target.</summary>
    private static void PlayDoubles(ref Battle b, params (byte Act, byte Target)[] acts)
    {
        Turn turn = Turn.None;
        for (int p = 0; p < 4; p++) (turn.Acts[p], turn.Tgts[p]) = acts[p];
        Mechanics.RunTurn(ref b, Golden.Sim, in turn, Chooser);
    }

    private static readonly (byte, byte) Waits = (Idle, 0);

    // ---- called moves ----

    [Test]
    public void ACalledOutrageHoldsItsUser()
    {
        Battle b = New(Make(50, ["Copycat", "Splash"]), Sturdy(["Outrage"]));
        b.At(0).Hp = b.At(0).MaxHp = 8000;
        Play(ref b, 0, 0);
        Assert.That(b.At(0).LockId, Is.EqualTo(Move("Outrage") + 1));
    }

    [Test]
    public void SnoreStillNeedsSleepWhenItIsCalled()
    {
        Battle b = New([Make(300, ["Assist"]), Make(300, ["Snore"])], [Sturdy(["Splash"])]);
        Play(ref b, 0, 0);
        Assert.That(Lost(ref b, 1), Is.Zero);
    }

    [Test]
    public void ACalledReturnUsesItsUsersHappiness()
    {
        Mon user = Make(300, ["Assist"]), other = Make(300, ["Return"]);
        user.Happiness = 255;
        Battle happy = New([user, other], [Sturdy(["Splash"])]);
        user.Happiness = 25;
        Battle sad = New([user, other], [Sturdy(["Splash"])]);
        Play(ref happy, 0, 0);
        Play(ref sad, 0, 0);
        Assert.That(Lost(ref happy, 1), Is.GreaterThan(5 * Lost(ref sad, 1)));
    }

    [Test]
    public void CopycatDoesNotRepeatWhatAMoveCalled()
    {
        // The foe's last move is Copycat itself, which can't be copied.
        Battle b = New(Make(300, ["Seismic Toss", "Copycat"]), Sturdy(["Copycat"]));
        b.At(0).Hp = b.At(0).MaxHp = 8000;
        Play(ref b, 0, 0);
        Assert.That(Lost(ref b, 0), Is.EqualTo(100));
        Play(ref b, 1, Idle);
        Assert.That(Lost(ref b, 1), Is.EqualTo(100));
    }

    [Test]
    public void SleepTalkFailsWhenAChoiceItemHoldsItsUser()
    {
        Battle b = Asleep(["Sleep Talk", "Seismic Toss"], 9, Sturdy(["Splash"]));
        b.At(0).Item = ItemId("Choice Band");
        Play(ref b, 0, 0);
        Assert.That(Lost(ref b, 1), Is.EqualTo(100));
        Play(ref b, 0, 0);
        Assert.That(Lost(ref b, 1), Is.EqualTo(100));
    }

    [Test]
    public void SleepTalkFailsUnderEncore()
    {
        Battle b = Asleep(["Sleep Talk", "Seismic Toss"], 9, Sturdy(["Encore", "Splash"]));
        b.At(0).Stats[Stage.Spe] = 300;
        Play(ref b, 0, 0);
        Assert.That((Lost(ref b, 1), HasFlag(ref b, 0, Vol.Encore)), Is.EqualTo((100, true)));
        Play(ref b, 0, 1);
        Assert.That(Lost(ref b, 1), Is.EqualTo(100));
    }

    [Test]
    public void FuryCutterGrowsWhenSleepTalkCallsIt()
    {
        Battle b = Asleep(["Sleep Talk", "Fury Cutter"], 9, Sturdy(["Splash"], "No Guard"));
        for (int i = 0; i < 3; i++) Play(ref b, 0, 0);
        Assert.That(b.At(0).FuryCutterCtr, Is.EqualTo(3));
    }

    [Test]
    public void GravityDoesNotEndFuryCutter()
    {
        Battle b = New(Make(100, ["Fly", "Fury Cutter"]), AtSpeed(Sturdy(["Gravity"]), 300));
        b.At(0).FuryCutterCtr = 2;
        b.Gravity = 3;
        Play(ref b, 0, Idle);
        Assert.That((Lost(ref b, 1), b.At(0).FuryCutterCtr), Is.EqualTo((0, (byte)2)));
    }

    // ---- end of the turn ----

    [Test]
    public void TheFasterPokemonGoesThroughItsWholeEndOfTurnFirst()
    {
        // Both would faint from poison: the faster one does, and that ends the battle.
        Mon fast = WithStatus(WithHp(Make(300, ["Splash"]), 5), StatusCode.Psn);
        Mon slow = WithStatus(WithHp(Make(100, ["Splash"]), 5), StatusCode.Psn);
        Battle b = New(fast, slow);
        Play(ref b, 0, 0);
        Assert.That((b.Outcome, b.At(1).Hp), Is.EqualTo((Outcome.Red, (ushort)5)));
    }

    [Test]
    public void ToxicGrowsInWholeSixteenths()
    {
        Mon mon = WithStatus(Make(100, ["Splash"]), StatusCode.Tox);
        mon.Hp = mon.MaxHp = 319; // a sixteenth is 19
        Battle b = New(mon, Sturdy(["Splash"]));
        for (int i = 0; i < 3; i++) Play(ref b, 0, 0);
        Assert.That(Lost(ref b, 0), Is.EqualTo(19 + 38 + 57));
    }

    [Test]
    public void WishComesBeforeTheWeather()
    {
        Battle b = New(WithHp(Make(100, ["Wish", "Splash"]), 10), Sturdy(["Splash"], type: TypeId.Rock));
        Play(ref b, 0, 0);
        (b.Weather, b.WeatherCtr) = (WeatherCode.Sand, 255);
        Play(ref b, 1, 0);
        Assert.That(b.At(0).Hp, Is.EqualTo(10 + 200 - 25));
    }

    [Test]
    public void TwoPartnersCanWishAtOnce()
    {
        Battle b = New([WithHp(Make(100, ["Wish", "Splash"]), 10), WithHp(Make(90, ["Wish", "Splash"]), 10)],
            [Sturdy(["Splash"]), Sturdy(["Splash"])]).Doubles();
        PlayDoubles(ref b, (0, 0), Waits, (0, 2), Waits);
        PlayDoubles(ref b, (1, 0), Waits, (1, 2), Waits);
        Assert.That((b.At(0).Hp, b.At(2).Hp), Is.EqualTo(((ushort)210, (ushort)210)));
    }

    [Test]
    public void LeechSeedHealsWhoeverStandsInItsUsersPlace()
    {
        Battle b = New([WithHp(Make(100, ["Leech Seed"]), 100), WithHp(Make(100, ["Splash"]), 100)],
            [Sturdy(["Splash"]), Sturdy(["Splash"])]).Doubles();
        do PlayDoubles(ref b, (0, 3), Waits, Waits, Waits);
        while (!HasFlag(ref b, 3, Vol.LeechSeed));
        Assert.That((b.At(0).Hp > 100, b.At(2).Hp), Is.EqualTo((true, (ushort)100)));
    }

    [Test]
    public void ABindingMoveHurtsTwoToFiveTimes()
    {
        var times = new int[8];
        for (ulong i = 0; i < 400; i++)
        {
            Battle b = New(Make(300, ["Wrap", "Splash"]), Sturdy(["Splash"]), i);
            Play(ref b, 0, Idle);
            if (b.At(1).BindCtr == 0) continue;
            int n = 1;
            for (int hp = b.At(1).Hp; ; hp = b.At(1).Hp, n++)
            {
                Play(ref b, 1, Idle);
                if (b.At(1).Hp == hp) break;
            }
            times[n] += 1;
        }
        Assert.That(times.Select(n => n > 0), Is.EqualTo(new[] { false, false, true, true, true, true, false, false }));
    }

    [Test]
    public void ASubstituteFreesItsUserFromABindingMove()
    {
        Battle b = New(Sturdy(["Substitute"]), Sturdy(["Splash"]));
        b.At(0).BindCtr = 4;
        Play(ref b, 0, 0);
        Assert.That((b.At(0).BindCtr, Lost(ref b, 0)), Is.EqualTo(((byte)0, 2000)));
    }

    // ---- moves that don't get through ----

    [Test]
    public void TormentDoesNotStopAMoveThatWasChosen()
    {
        Battle b = New(Make(300, ["Torment"]), Make(100, ["Seismic Toss", "Splash"]));
        Play(ref b, Idle, 0);
        Play(ref b, 0, 0);
        Assert.That(Lost(ref b, 0), Is.EqualTo(200));
        Assert.That(Mechanics.MoveBlocked(ref b, Golden.Sim, 1, 0), Is.True, "but it can't be chosen next");
    }

    [Test]
    public void FocusPunchCostsPpEvenIfItsUserLosesFocus()
    {
        Battle b = New(Make(300, ["Seismic Toss"]), Make(100, ["Focus Punch"]));
        byte pp = b.At(1).Pp[0];
        Play(ref b, 0, 0);
        Assert.That((b.At(1).Pp[0], Lost(ref b, 0), b.At(1).LastMoveId),
            Is.EqualTo(((byte)(pp - 1), 0, (ushort)(Move("Focus Punch") + 1))));
    }

    [TestCase("Explosion")]
    [TestCase("Self-Destruct")]
    public void ItsUserLivesWithNobodyToHit(string move)
    {
        Mon foe = WithHp(Make(300, ["Memento"]), 1);
        Battle b = New([Make(100, [move])], [foe, Make(100, ["Splash"])]);
        Play(ref b, 0, 0);
        Assert.That((b.At(0).Alive(), b.At(0).Pp[0]),
            Is.EqualTo((true, (byte)(Golden.Sim.Moves[Move(move)].Pp - 1))));
    }

    [TestCase("Protect")]
    [TestCase("Detect")]
    [TestCase("Endure")]
    public void ProtectingItselfNeedsAFoeThatHasYetToMove(string move)
    {
        Battle b = New(Make(100, [move]), Make(300, ["Protect", "Seismic Toss"]));
        Play(ref b, 0, 0);
        Assert.That(b.At(0).ProtectCtr, Is.Zero, "it failed, so the next one is certain");
        Play(ref b, 0, 1);
        Assert.That(b.At(0).ProtectCtr, Is.EqualTo(1));
    }

    [Test]
    public void SnatchStealsAndMagicCoatBounces()
    {
        Battle b = New(Make(100, ["Snatch", "Magic Coat"]), Make(300, ["Swords Dance", "Growl"]));
        Play(ref b, 0, 0);
        Assert.That((b.At(0).Stages[Stage.Atk], b.At(1).Stages[Stage.Atk]), Is.EqualTo(((sbyte)2, (sbyte)0)));
        Play(ref b, 1, 1);
        Assert.That((b.At(0).Stages[Stage.Atk], b.At(1).Stages[Stage.Atk]), Is.EqualTo(((sbyte)2, (sbyte)-1)));
    }

    [Test]
    public void HypnosisWorksOnDarkTypes()
    {
        double asleep = Share(300, i =>
        {
            Battle b = New(Make(300, ["Hypnosis"]), Sturdy(["Splash"], type: TypeId.Dark), i);
            Play(ref b, 0, Idle);
            return b.At(1).Status == StatusCode.Slp;
        });
        Assert.That(asleep, Is.GreaterThan(0.4));
    }

    [Test]
    public void MementosUserFaintsEvenIfTheTargetIsProtected()
    {
        Battle b = New([Make(100, ["Memento"]), Make(100, ["Splash"])], [Make(100, ["Protect"])]);
        Play(ref b, 0, 0);
        Assert.That((b.At(0).Alive(), b.At(1).Stages[Stage.Atk]), Is.EqualTo((false, (sbyte)0)));
    }

    [Test]
    public void RoarCanFailAgainstAHigherLevel()
    {
        double Works(byte level) => Share(400, i =>
        {
            Battle b = New([AtLevel(Make(100, ["Roar"]), level)], [Make(100, ["Splash"]), Make(100, ["Splash"])], i);
            Play(ref b, 0, Idle);
            return b.Sides[1].Active[0] == 1;
        });
        Assert.That(Works(100), Is.EqualTo(1));
        Assert.That(Works(5), Is.InRange(0.6, 0.9));
    }

    [Test]
    public void ProtectDoesNotStopCounter()
    {
        Battle b = New(Make(100, ["Counter"]), Make(300, ["Seismic Toss", "Splash"]));
        Play(ref b, 0, 0);
        Assert.That(Lost(ref b, 1), Is.EqualTo(200));
    }

    [Test]
    public void FireFangGoesThroughWonderGuard()
    {
        // A known bug of the game.
        Battle fire = New(Make(300, ["Fire Fang"]), Sturdy(["Splash"], "Wonder Guard"));
        Battle ice = New(Make(300, ["Ice Fang"]), Sturdy(["Splash"], "Wonder Guard"));
        for (int i = 0; i < 5; i++)
        {
            Play(ref fire, 0, 0);
            Play(ref ice, 0, 0);
        }
        Assert.That((Lost(ref fire, 1) > 0, Lost(ref ice, 1)), Is.EqualTo((true, 0)));
    }

    [Test]
    public void NoGuardReachesAPokemonUnderground()
    {
        Battle b = New(Make(100, ["Seismic Toss"], "No Guard"), Make(300, ["Dig"]));
        Play(ref b, 0, 0);
        Assert.That(Lost(ref b, 1), Is.EqualTo(100));
    }

    [Test]
    public void LockOnWorksOnlyOnItsTarget()
    {
        Battle b = New([Make(300, ["Lock-On", "Seismic Toss"]), Sturdy(["Splash"])],
            [Make(100, ["Splash"]), Make(310, ["Splash", "Dig"])]).Doubles();
        PlayDoubles(ref b, (0, 1), Waits, Waits, Waits);
        PlayDoubles(ref b, (1, 3), Waits, Waits, (1, 0));
        Assert.That(Lost(ref b, 3), Is.Zero);
    }

    [Test]
    public void FollowMeDrawsOutrage()
    {
        for (ulong i = 0; i < 20; i++)
        {
            Battle b = New([Make(100, ["Outrage"]), Make(100, ["Splash"])],
                [Sturdy(["Splash"]), Sturdy(["Follow Me"])], i).Doubles();
            PlayDoubles(ref b, (0, 1), Waits, Waits, (0, 3));
            Assert.That(Lost(ref b, 1), Is.Zero);
        }
    }

    [Test]
    public void TheLastFollowMeDrawsEverything()
    {
        Battle b = New([Make(50, ["Seismic Toss"]), Make(50, ["Splash"])],
            [AtSpeed(Sturdy(["Follow Me"]), 200), AtSpeed(Sturdy(["Follow Me"]), 100)]).Doubles();
        PlayDoubles(ref b, (0, 1), (0, 1), Waits, (0, 3));
        Assert.That((Lost(ref b, 1), Lost(ref b, 3)), Is.EqualTo((0, 100)));
    }

    // ---- attacks ----

    [Test]
    public void AFocusSashHoldsThroughAllHitsOfAMove()
    {
        Mon foe = Make(100, ["Splash"], item: "Focus Sash");
        foe.Hp = foe.MaxHp = 20;
        Battle b = New(Make(300, ["Double Kick", "Splash"]), foe);
        Play(ref b, 0, Idle);
        Assert.That((b.At(1).Hp, b.At(1).HasItem()), Is.EqualTo(((ushort)1, false)));
    }

    [Test]
    public void ASitrusBerryIsEatenBetweenHits()
    {
        // Without the berry the second hit would knock it out.
        double lives = Share(200, i =>
        {
            Battle b = New(Make(300, ["Double Hit"]), WithHp(Make(100, ["Splash"], item: "Sitrus Berry"), 60), i);
            Play(ref b, 0, Idle);
            return b.At(1).Alive() && !b.At(1).HasItem();
        });
        Assert.That(lives, Is.GreaterThan(0.6));
    }

    [Test]
    public void AConfusedPokemonHitsItselfWithItsOwnStrength()
    {
        double Hurts(string? item, string ability) => Enumerable.Range(0, 400).Select(i =>
        {
            Mon mon = Make(100, ["Splash"], ability, item);
            Battle b = New(mon, Sturdy(["Splash"]), (ulong)i);
            b.At(0).Volatile |= Vol.Confused;
            b.At(0).ConfuseCtr = 5;
            Play(ref b, 0, Idle);
            return (double)Lost(ref b, 0);
        }).Where(d => d > 0).Average();
        double plain = Hurts(null, "Guts");
        Assert.That(Hurts("Choice Band", "Guts") / plain, Is.EqualTo(1.5).Within(0.08));
        Assert.That(Hurts(null, "Huge Power") / plain, Is.EqualTo(2).Within(0.1));
    }

    [Test]
    public void AContactAbilityTouchesAnAttackerBehindItsSubstitute()
    {
        double paralysed = Share(400, i =>
        {
            Battle b = BehindASubstitute(Make(300, ["Vice Grip"]), Sturdy(["Splash"], "Static"), i);
            Play(ref b, 0, Idle);
            return b.At(0).Status == StatusCode.Par;
        });
        Assert.That(paralysed, Is.EqualTo(0.3).Within(0.08));
    }

    [Test]
    public void StaticIgnoresSafeguard()
    {
        double paralysed = Share(400, i =>
        {
            Battle b = New(Make(300, ["Vice Grip"]), Sturdy(["Splash"], "Static"), i);
            b.Sides[0].Safeguard = 5;
            Play(ref b, 0, Idle);
            return b.At(0).Status == StatusCode.Par;
        });
        Assert.That(paralysed, Is.EqualTo(0.3).Within(0.08));
    }

    private static double Flinches(string move, string ability = "Guts") => Share(1000, i =>
    {
        Battle b = New(Make(300, [move], ability, "King's Rock"), Sturdy(["Seismic Toss"]), i);
        b.At(0).Hp = b.At(0).MaxHp = 8000;
        Play(ref b, 0, 0);
        return Lost(ref b, 0) == 0;
    });

    [Test]
    public void KingsRockWorksOnceForEachHit()
    {
        Assert.That(Flinches("Vice Grip"), Is.EqualTo(0.1).Within(0.04));
        Assert.That(Flinches("Vice Grip", "Serene Grace"), Is.EqualTo(0.1).Within(0.04));
        Assert.That(Flinches("Double Hit"), Is.EqualTo(0.17).Within(0.05));
        Assert.That(Flinches("Psychic"), Is.Zero);
    }

    [Test]
    public void AssuranceCountsDamageOfAnyKind()
    {
        // Here: what Belly Drum costs the foe.
        double hurt = Damages(Make(100, ["Assurance"]), Sturdy(["Splash"]));
        double after = Enumerable.Range(0, 300).Average(i =>
        {
            Battle c = New(Make(100, ["Assurance"]), AtSpeed(Sturdy(["Belly Drum"]), 300), (ulong)i);
            Play(ref c, 0, 0);
            return (double)Lost(ref c, 1) - 4000;
        });
        Assert.That(after / hurt, Is.EqualTo(2).Within(0.15));
    }

    [Test]
    public void AvalancheDoublesOnlyOnThePokemonThatHurtIt()
    {
        (int, int) Against(byte target)
        {
            Battle b = New([Make(50, ["Avalanche"]), Make(50, ["Splash"])],
                [Sturdy(["Seismic Toss"]), Sturdy(["Splash"])]).Doubles();
            b.At(0).Hp = b.At(0).MaxHp = 8000;
            PlayDoubles(ref b, (0, target), (0, 0), Waits, Waits);
            return (Lost(ref b, 1), Lost(ref b, 3));
        }
        Assert.That(Against(1).Item1, Is.GreaterThan(1.4 * Against(3).Item2));
    }

    [Test]
    public void CounterFailsIfOnlyThePartnerHitItsUser()
    {
        Battle b = New([Sturdy(["Counter"]), Sturdy(["Seismic Toss"])],
            [Sturdy(["Splash"]), Sturdy(["Splash"])]).Doubles();
        PlayDoubles(ref b, (0, 1), Waits, (0, 0), Waits);
        Assert.That((Lost(ref b, 0), Lost(ref b, 1), Lost(ref b, 2), Lost(ref b, 3)), Is.EqualTo((100, 0, 0, 0)));
    }

    [Test]
    public void CounterAnswersTheLastPhysicalAttack()
    {
        Battle b = New([Sturdy(["Counter"]), Sturdy(["Splash"])],
            [AtSpeed(Sturdy(["Seismic Toss"]), 300), AtSpeed(Sturdy(["Seismic Toss"]), 200)]).Doubles();
        PlayDoubles(ref b, (0, 1), (0, 0), Waits, (0, 0));
        Assert.That((Lost(ref b, 1), Lost(ref b, 3)), Is.EqualTo((0, 200)));
    }

    [Test]
    public void FutureSightCanMiss()
    {
        double hits = Share(400, i =>
        {
            Battle b = New(Make(100, ["Future Sight", "Splash"]), Sturdy(["Splash"]), i);
            Play(ref b, 0, 0);
            b.At(1).Stages[Stage.Eva] = 6;
            Play(ref b, 1, 0);
            Play(ref b, 1, 0);
            return Lost(ref b, 1) > 0;
        });
        Assert.That(hits, Is.EqualTo(0.3).Within(0.08));
    }

    [Test]
    public void FutureSightMissesAPokemonUndergroundAndIsNotEndured()
    {
        Battle b = New(Make(100, ["Future Sight", "Splash"], "Keen Eye"), WithHp(Make(300, ["Splash", "Dig", "Endure"]), 1));
        Play(ref b, 0, 0);
        Play(ref b, 1, 0);
        Play(ref b, 1, 1);
        Assert.That(b.At(1).Alive(), Is.True);
        double survives = Share(200, i =>
        {
            Battle c = New(Make(100, ["Future Sight", "Splash"]), WithHp(Make(300, ["Splash", "Endure"]), 1), i);
            Play(ref c, 0, 0);
            Play(ref c, 1, 0);
            Play(ref c, 1, 1);
            return c.At(1).Alive();
        });
        Assert.That(survives, Is.EqualTo(0.1).Within(0.07), "only when it misses");
    }

    [Test]
    public void PunishmentCountsEveryBoost()
    {
        Battle b = New(Make(100, ["Punishment"]), Make(100, ["Splash"]));
        b.At(1).Stages[Stage.Eva] = 2;
        b.At(1).Stages[Stage.Acc] = 1;
        (uint power, _) = Mechanics.EffectivePower(ref b, Golden.Sim, 0, 1, 0);
        Assert.That(power, Is.EqualTo(120));
    }

    [Test]
    public void WringOutHasUpTo121Power()
    {
        Battle b = New(Make(100, ["Wring Out"]), Make(100, ["Splash"]));
        (uint full, _) = Mechanics.EffectivePower(ref b, Golden.Sim, 0, 1, 0);
        b.At(1).Hp = 200;
        (uint half, _) = Mechanics.EffectivePower(ref b, Golden.Sim, 0, 1, 0);
        Assert.That((full, half), Is.EqualTo((121u, 61u)));
    }

    [Test]
    public void SuckerPunchHitsAPokemonThatHasToStruggle()
    {
        Battle b = New(Make(100, ["Sucker Punch"]), Sturdy(["Splash"]));
        Play(ref b, 0, Act.Struggle);
        Assert.That(Lost(ref b, 1), Is.GreaterThan(2000));
    }

    [Test]
    public void FalseSwipeCostsLifeOrbHpEvenAtOneHp()
    {
        Battle b = New(Make(100, ["False Swipe"], item: "Life Orb"), WithHp(Make(100, ["Splash"]), 1));
        Play(ref b, 0, 0);
        Assert.That((b.At(1).Hp, Lost(ref b, 0)), Is.EqualTo(((ushort)1, 40)));
    }

    [Test]
    public void EarthquakeAndMagnitudeHitHarderUnderground()
    {
        foreach (string move in new[] { "Earthquake", "Magnitude" })
        {
            double above = AverageLoss(Make(50, [move]), [Sturdy(["Splash"])], 0);
            double below = AverageLoss(Make(50, [move]), [Sturdy(["Dig"])], 0);
            Assert.That(below / above, Is.EqualTo(2).Within(0.25), move);
        }
    }

    [Test]
    public void PursuitOnALeavingPokemonCannotBeStopped()
    {
        for (ulong i = 0; i < 60; i++)
        {
            Mon pursuer = WithStatus(Make(100, ["Pursuit"]), StatusCode.Par);
            Battle b = New([Make(300, ["Splash"]), Make(300, ["Splash"])], [pursuer], i);
            b.At(1).Volatile |= Vol.Confused | Vol.Attract;
            b.At(1).ConfuseCtr = 5;
            Play(ref b, SwitchTo(1), 0);
            Assert.That((b.Sides[0].Mons[0].Hp < 400, b.Sides[0].Mons[1].Hp), Is.EqualTo((true, (ushort)400)));
        }
    }

    [Test]
    public void StruggleIsTheLastMoveForTorment()
    {
        Battle b = New(Make(100, ["Seismic Toss", "Splash"]), Sturdy(["Splash"]));
        b.At(0).Vol2 |= Vol2.Torment;
        Play(ref b, 0, 0);
        Assert.That(Mechanics.MoveBlocked(ref b, Golden.Sim, 0, 0), Is.True);
        Play(ref b, Act.Struggle, 0);
        Assert.That(Mechanics.MoveBlocked(ref b, Golden.Sim, 0, 0), Is.False);
    }

    [Test]
    public void BideIsOverWhenItsUserCannotMove()
    {
        Battle b = New(Make(100, ["Bide"]), Sturdy(["Seismic Toss", "Spore"]));
        Play(ref b, 0, 0);
        Assert.That(b.At(0).LockId, Is.Not.Zero);
        b.At(1).Stats[Stage.Spe] = 300;
        Play(ref b, 0, 1);
        Assert.That((b.At(0).LockId, b.At(0).BideCtr), Is.EqualTo(((ushort)0, (byte)0)));
    }

    // ---- status moves ----

    [Test]
    public void AHealingWishBringsTheReplacementInAtOnce()
    {
        // The slower attack hits the newcomer.
        Battle b = New([Make(300, ["Healing Wish"]), WithHp(Make(100, ["Splash"]), 50)], [Make(100, ["Seismic Toss"])]);
        Play(ref b, 0, 0);
        Assert.That((b.Sides[0].Active[0], b.At(0).Hp, b.Sides[0].Mons[0].Alive()),
            Is.EqualTo(((byte)1, (ushort)300, false)));
    }

    [Test]
    public void ALunarDanceRestoresAllPp()
    {
        Mon next = Make(100, ["Seismic Toss"]);
        next.Pp[0] = 1;
        Battle b = New([Make(300, ["Lunar Dance"]), next], [Make(100, ["Splash"])]);
        Play(ref b, 0, 0);
        Assert.That(b.At(0).Pp[0], Is.EqualTo(Golden.Sim.Moves[Move("Seismic Toss")].Pp * 8 / 5));
    }

    [Test]
    public void AFailedRoostKeepsTheFlyingType()
    {
        Battle b = New(Make(300, ["Roost"], type: TypeId.Flying), Sturdy(["Earthquake"]));
        Play(ref b, 0, 0);
        Assert.That(Lost(ref b, 0), Is.Zero);
        b.At(0).Hp = 100;
        Play(ref b, 0, 0);
        Assert.That(b.At(0).Hp, Is.LessThan(300));
    }

    [Test]
    public void SimpleDoublesAChangeWhenItIsUsed()
    {
        Battle b = New([Make(100, ["Swords Dance", "Baton Pass"], "Simple"), Make(100, ["Splash"])], [Sturdy(["Splash"])]);
        Play(ref b, 0, 0);
        Assert.That(b.At(0).Stages[Stage.Atk], Is.EqualTo(2));
        Play(ref b, 1, 0);
        Assert.That(b.At(0).Stages[Stage.Atk], Is.EqualTo(2), "it passes on what is stored");
    }

    [Test]
    public void MagicGuardIsNeitherParalysedNorPoisonedBySpikes()
    {
        for (ulong i = 0; i < 60; i++)
        {
            Battle b = New(WithStatus(Make(300, ["Seismic Toss"], "Magic Guard"), StatusCode.Par), Sturdy(["Splash"]), i);
            Play(ref b, 0, 0);
            Assert.That(Lost(ref b, 1), Is.EqualTo(100));
        }
        Battle c = New([Make(100, ["Splash"]), Make(100, ["Splash"], "Magic Guard")], [Sturdy(["Splash"])]);
        c.Sides[0].ToxicSpikes = 2;
        Play(ref c, SwitchTo(1), 0);
        Assert.That(c.At(0).Status, Is.EqualTo(StatusCode.None));
    }

    [Test]
    public void BatonPassHandsOnWhatHoldsThePokemon()
    {
        Battle b = New([Make(100, ["Baton Pass"], "Levitate"), Make(100, ["Splash"], "Levitate")], [Sturdy(["Splash"])]);
        ref Mon m = ref b.At(0);
        (m.EmbargoCtr, m.HealBlockCtr) = (4, 5);
        m.Vol2 |= Vol2.MudSport | Vol2.WaterSport;
        m.Vol3 |= Vol3.AbilityOff;
        Play(ref b, 0, 0);
        m = ref b.At(0);
        Assert.That((b.Sides[0].Active[0], m.EmbargoCtr, m.HealBlockCtr, m.Vol2 & (Vol2.MudSport | Vol2.WaterSport),
                m.Vol3 & Vol3.AbilityOff),
            Is.EqualTo(((byte)1, (byte)3, (byte)4, Vol2.MudSport | Vol2.WaterSport, Vol3.AbilityOff)));
    }

    [Test]
    public void APassedPowerTrickSwapsTheNewcomersStats()
    {
        Mon next = Make(100, ["Splash"]);
        (next.Stats[Stage.Atk], next.Stats[Stage.Def]) = (300, 150);
        Battle b = New([Make(100, ["Power Trick", "Baton Pass", "Splash"]), next], [Sturdy(["Splash"])]);
        Play(ref b, 0, 0);
        Play(ref b, 1, 0);
        Assert.That((b.At(0).Stats[Stage.Atk], b.At(0).Stats[Stage.Def]), Is.EqualTo(((ushort)150, (ushort)300)));
        Play(ref b, SwitchTo(0), 0);
        Assert.That(b.Sides[0].Mons[1].Stats[Stage.Atk], Is.EqualTo(300));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TransformWorksOnAPokemonBehindASubstituteOrProtect(bool protect)
    {
        Battle b = New(Make(100, ["Transform"], item: "Choice Band"), Make(50, ["Seismic Toss", "Protect"], "Intimidate"));
        if (!protect)
        {
            b.At(1).Volatile |= Vol.Substitute;
            b.At(1).SubHp = 100;
        }
        Play(ref b, 0, protect ? (byte)1 : Idle);
        Assert.That((b.At(0).Moves[0], b.At(0).ChoiceLock), Is.EqualTo(((ushort)Move("Seismic Toss"), (byte)0xFF)));
        Assert.That(b.At(1).Stages[Stage.Atk], Is.EqualTo(protect ? -1 : 0), "the copied Intimidate acts");
    }

    [Test]
    public void ASwappedAbilityActsAsIfItsOwnerCameIn()
    {
        Battle b = New(WithStatus(Make(300, ["Skill Swap"], "Intimidate"), StatusCode.Psn), Sturdy(["Splash"], "Immunity"));
        b.At(0).Vol3 |= Vol3.IntimidateDone;
        Play(ref b, 0, 0);
        Assert.That(b.At(0).Status, Is.EqualTo(StatusCode.None), "Immunity cures");
        Assert.That(b.At(0).Stages[Stage.Atk], Is.EqualTo(-1), "Intimidate acts");
    }

    [Test]
    public void GastroAcidSuppressesAnAbilityAndWorrySeedReplacesIt()
    {
        Battle b = New(Make(300, ["Gastro Acid", "Worry Seed", "Spore"]), Sturdy(["Splash"], "Levitate"));
        Play(ref b, 0, 0);
        Assert.That(b.At(1).Ability, Is.EqualTo(AbilityId("Levitate")));
        Play(ref b, 1, 0);
        Play(ref b, 2, 0);
        Assert.That((b.At(1).Ability, b.At(1).Status), Is.EqualTo((AbilityId("Insomnia"), StatusCode.Slp)),
            "the new one is suppressed too");
    }

    [Test]
    public void TheGriseousOrbStaysWhereItIs()
    {
        Mon giratina = Sturdy(["Splash"]);
        giratina.Item = ItemId("Griseous Orb");
        foreach (string move in new[] { "Trick", "Thief", "Knock Off", "Skill Swap", "Embargo" })
        {
            Battle b = New(Make(300, [move], "Levitate"), giratina);
            Play(ref b, 0, 0);
            Assert.That((Holds(ref b, 1, "Griseous Orb"), b.At(1).EmbargoCtr, b.At(1).Ability),
                Is.EqualTo((true, (byte)0, AbilityId("Guts"))), move);
        }
    }

    [Test]
    public void ImprisonNeedsASharedMove()
    {
        Battle b = New(Make(300, ["Imprison", "Splash"]), Sturdy(["Growl"]));
        Play(ref b, 0, 0);
        Assert.That(b.At(0).Vol2 & Vol2.Imprison, Is.Zero);
        b = New(Make(300, ["Imprison", "Splash"]), Sturdy(["Splash"]));
        Play(ref b, 0, 0);
        Assert.That(b.At(0).Vol2 & Vol2.Imprison, Is.Not.Zero);
    }

    [Test]
    public void MirrorMoveCopiesAMoveThatProtectStopped()
    {
        Battle b = New(Make(100, ["Protect", "Mirror Move"]), Sturdy(["Seismic Toss", "Splash"]));
        Play(ref b, 0, 0);
        Play(ref b, 1, Idle);
        Assert.That(Lost(ref b, 1), Is.EqualTo(100));
    }

    [Test]
    public void MirrorMoveForgetsAFoeThatLeft()
    {
        Battle b = New([Make(100, ["Splash", "Mirror Move"])], [Sturdy(["Seismic Toss"]), Sturdy(["Splash"])]);
        Play(ref b, 0, 0);
        Play(ref b, Idle, SwitchTo(1));
        Play(ref b, 1, Idle);
        Assert.That(Lost(ref b, 1), Is.Zero);
    }

    [Test]
    public void AcupressureWorksOnThePartnerButNotThroughASubstitute()
    {
        Battle b = New([Make(100, ["Acupressure"]), Make(100, ["Splash"])],
            [Sturdy(["Splash"]), Sturdy(["Splash"])]).Doubles();
        PlayDoubles(ref b, (0, 2), Waits, Waits, Waits);
        Assert.That((Sum(b.At(0).Stages), Sum(b.At(2).Stages)), Is.EqualTo((0, 2)));
        b.At(0).Volatile |= Vol.Substitute;
        b.At(0).SubHp = 100;
        PlayDoubles(ref b, (0, 0), Waits, Waits, Waits);
        Assert.That(Sum(b.At(0).Stages), Is.Zero);

        static int Sum(Stages7 s) => Enumerable.Range(0, Stage.Count).Sum(i => s[i]);
    }

    [Test]
    public void ConversionTwoAnswersTheLastMoveThatHitItsUser()
    {
        Battle b = New(Make(300, ["Splash", "Conversion 2"]), Sturdy(["Seismic Toss", "Protect"]));
        Play(ref b, 0, 0);
        Play(ref b, 1, 1);
        byte type = b.At(0).Types[0];
        Assert.That(type, Is.Not.EqualTo(TypeId.Normal));
        Assert.That(Golden.Sim.Effectiveness(b.Chart, TypeId.Fighting, type), Is.LessThan(10));
    }

    [Test]
    public void HazeEndsFocusEnergyAndPsychUpCopiesIt()
    {
        Battle b = New(Make(300, ["Psych Up", "Haze"]), Sturdy(["Focus Energy", "Splash"]));
        Play(ref b, Idle, 0);
        Play(ref b, 0, 1);
        Assert.That((HasFlag(ref b, 0, Vol.FocusEnergy), HasFlag(ref b, 1, Vol.FocusEnergy)), Is.EqualTo((true, true)));
        Play(ref b, 1, 1);
        Assert.That((HasFlag(ref b, 0, Vol.FocusEnergy), HasFlag(ref b, 1, Vol.FocusEnergy)), Is.EqualTo((false, false)));
    }

    [TestCase("Heal Bell", StatusCode.Psn)]
    [TestCase("Aromatherapy", StatusCode.None)]
    public void SoundproofHearsNoHealBell(string move, byte left)
    {
        Battle b = New([Make(100, [move]), WithStatus(Make(100, ["Splash"], "Soundproof"), StatusCode.Psn)],
            [Sturdy(["Splash"])]);
        Play(ref b, 0, 0);
        Assert.That(b.Sides[0].Mons[1].Status, Is.EqualTo(left));
    }

    [Test]
    public void HealBlockStopsNeitherBerriesNorTheShellBell()
    {
        Battle b = New(WithHp(Make(100, ["Seismic Toss"], item: "Sitrus Berry"), 150), Sturdy(["Splash"]));
        b.At(0).HealBlockCtr = 5;
        Play(ref b, 0, 0);
        Assert.That(b.At(0).Hp, Is.EqualTo(250));
        b = New(WithHp(Make(100, ["Seismic Toss"], item: "Shell Bell"), 150), Sturdy(["Splash"]));
        b.At(0).HealBlockCtr = 5;
        Play(ref b, 0, 0);
        Assert.That(b.At(0).Hp, Is.EqualTo(162));
    }

    [Test]
    public void MagnetRiseFailsWithLevitate()
    {
        Battle b = New(Make(100, ["Magnet Rise"], "Levitate"), Sturdy(["Splash"]));
        Play(ref b, 0, 0);
        Assert.That(HasFlag(ref b, 0, Vol.MagnetRise), Is.False);
    }

    [Test]
    public void MoonlightHealsTwentyThirtiethsInTheSun()
    {
        Battle b = New(WithHp(Make(100, ["Moonlight"]), 1), Sturdy(["Splash"]));
        (b.Weather, b.WeatherCtr) = (WeatherCode.Sun, 5);
        Play(ref b, 0, 0);
        Assert.That(b.At(0).Hp, Is.EqualTo(1 + 400 * 20 / 30));
    }

    [Test]
    public void SwallowTakesBackOnlyWhatStockpileGave()
    {
        Battle b = New(WithHp(Make(100, ["Stockpile", "Swallow"]), 10), Sturdy(["Splash"]));
        b.At(0).Stages[Stage.Def] = 6;
        Play(ref b, 0, 0);
        Assert.That((b.At(0).Stages[Stage.Def], b.At(0).Stages[Stage.SpD]), Is.EqualTo(((sbyte)6, (sbyte)1)));
        Play(ref b, 1, 0);
        Assert.That((b.At(0).Stages[Stage.Def], b.At(0).Stages[Stage.SpD], b.At(0).Hp),
            Is.EqualTo(((sbyte)6, (sbyte)0, (ushort)110)));
    }

    [Test]
    public void DestinyBondSparesThePartner()
    {
        Battle b = New([WithHp(Make(300, ["Destiny Bond"]), 50), Make(100, ["Earthquake"])],
            [Sturdy(["Splash"]), Sturdy(["Splash"])]).Doubles();
        PlayDoubles(ref b, (0, 0), Waits, (0, 1), Waits);
        Assert.That((b.Sides[0].Mons[0].Alive(), b.Sides[0].Mons[1].Alive()), Is.EqualTo((false, true)));
    }

    [Test]
    public void ToxicSpikesDoNotReachBehindAPassedSubstitute()
    {
        Battle b = New([Make(100, ["Baton Pass"]), Make(100, ["Splash"])], [Sturdy(["Splash"])]);
        b.At(0).Volatile |= Vol.Substitute;
        b.At(0).SubHp = 100;
        b.Sides[0].ToxicSpikes = 1;
        Play(ref b, 0, 0);
        Assert.That((b.Sides[0].Active[0], b.At(0).Status), Is.EqualTo(((byte)1, StatusCode.None)));
    }

    [Test]
    public void RestWorksDuringAnUproarWithSoundproof()
    {
        Battle b = New(WithHp(Sturdy(["Rest"], "Soundproof"), 100), Make(300, ["Uproar"]));
        Play(ref b, 0, 0);
        Assert.That(b.At(0).Status, Is.EqualTo(StatusCode.Slp));
    }

    [Test]
    public void TrickRoomTurnsTheOrderAround()
    {
        Battle b = New(Make(300, ["Trick Room", "Seismic Toss"]), WithHp(Make(100, ["Splash", "Seismic Toss"]), 100));
        b.At(0).Hp = 100;
        Play(ref b, 0, 0);
        Assert.That(b.TrickRoom, Is.EqualTo(4));
        Play(ref b, 1, 1);
        Assert.That(b.Outcome, Is.EqualTo(Outcome.Red));
    }

    // ---- items ----

    [Test]
    public void TrickWorksUnderEmbargoButNotAfterKnockOff()
    {
        Battle b = New(Make(100, ["Trick"], "Unburden", "Choice Scarf"), Sturdy(["Splash", "Seismic Toss"]));
        b.At(0).EmbargoCtr = 5;
        Play(ref b, 0, 0);
        Assert.That((b.At(0).HasItem(), Holds(ref b, 1, "Choice Scarf")), Is.EqualTo((false, true)));
        Assert.That(Mechanics.EffectiveSpeed(ref b, Golden.Sim, 0), Is.EqualTo(200), "Unburden");
        Play(ref b, Idle, 1);
        Assert.That(Mechanics.ChoiceLocked(Golden.Sim, in b.At(1), 0), Is.True);

        b = New(Make(100, ["Trick"], item: "Choice Scarf"), AtSpeed(SturdyWith("Knock Off", "Leftovers"), 300));
        Play(ref b, 0, 0);
        Assert.That((b.At(0).HasItem(), Holds(ref b, 1, "Leftovers")), Is.EqualTo((false, true)));
    }

    [Test]
    public void AThiefIsHeldByAStolenChoiceItem()
    {
        Battle b = New(Make(100, ["Thief", "Splash"]), SturdyWith("Splash", "Choice Band"));
        Play(ref b, 0, 0);
        Assert.That((Holds(ref b, 0, "Choice Band"), Mechanics.ChoiceLocked(Golden.Sim, in b.At(0), 1)),
            Is.EqualTo((true, true)));
    }

    [Test]
    public void FlingsEffectIsASideEffect()
    {
        Battle b = New(Make(300, ["Fling"], item: "Flame Orb"), Sturdy(["Splash"], "Shield Dust"));
        Play(ref b, 0, 0);
        Assert.That((Lost(ref b, 1) > 0, b.At(1).Status), Is.EqualTo((true, StatusCode.None)));
        b = New(Make(300, ["Fling"], "Klutz", "Flame Orb"), Sturdy(["Splash"]));
        Play(ref b, 0, 0);
        Assert.That((Lost(ref b, 1) > 0, b.At(1).Status), Is.EqualTo((true, StatusCode.Brn)), "Klutz doesn't matter");
    }

    [Test]
    public void AFlungWhiteHerbRestoresStats()
    {
        Battle b = New(Make(300, ["Fling"], item: "White Herb"), Sturdy(["Splash"]));
        b.At(1).Stages[Stage.Atk] = -3;
        Play(ref b, 0, 0);
        Assert.That(b.At(1).Stages[Stage.Atk], Is.Zero);
    }

    [Test]
    public void RecycleBringsBackWhatThePlaceLastUsedUp()
    {
        Battle b = New([WithHp(Make(100, ["Splash"], item: "Sitrus Berry"), 150), Make(100, ["Recycle"])],
            [Sturdy(["Splash"])]);
        Play(ref b, 0, 0);
        Play(ref b, SwitchTo(1), 0);
        Play(ref b, 0, 0);
        Assert.That(Holds(ref b, 0, "Sitrus Berry"), Is.True);
    }

    [Test]
    public void ALeppaBerryFillsTheFirstEmptyMove()
    {
        Mon mon = Make(100, ["Growl", "Splash", "Seismic Toss"], item: "Leppa Berry");
        (mon.Pp[0], mon.Pp[1]) = (0, 0);
        Battle b = New(mon, Sturdy(["Splash"]));
        Play(ref b, 2, 0);
        Assert.That((b.At(0).Pp[0], b.At(0).Pp[1]), Is.EqualTo(((byte)10, (byte)0)));
    }

    [Test]
    public void AWhiteHerbActsAfterHeartSwap()
    {
        Battle b = New(Make(100, ["Heart Swap"], item: "White Herb"), Sturdy(["Splash"]));
        b.At(1).Stages[Stage.Def] = -2;
        Play(ref b, 0, 0);
        Assert.That((b.At(0).Stages[Stage.Def], b.At(0).HasItem()), Is.EqualTo(((sbyte)0, false)));
    }

    [Test]
    public void SafeguardStopsTheConfusionOfABerry()
    {
        Mon mon = WithHp(Make(100, ["Splash"], item: "Figy Berry"), 100);
        mon.NatureMinus = (byte)(Golden.Sim.Item(ItemId("Figy Berry")).Arg + 1);
        Battle b = New(mon, Sturdy(["Splash"]));
        Play(ref b, 0, 0);
        Assert.That(HasFlag(ref b, 0, Vol.Confused), Is.True);
        b = New(mon, Sturdy(["Splash"]));
        b.Sides[0].Safeguard = 5;
        Play(ref b, 0, 0);
        Assert.That((HasFlag(ref b, 0, Vol.Confused), b.At(0).HasItem()), Is.EqualTo((false, false)));
    }

    // ---- abilities ----

    [Test]
    public void OwnTempoCuresConfusionThatGotPastIt()
    {
        Battle b = New(Make(300, ["Confuse Ray"], "Mold Breaker"), Sturdy(["Splash"], "Own Tempo"));
        Play(ref b, 0, 0);
        Assert.That(HasFlag(ref b, 1, Vol.Confused), Is.False);
    }

    [Test]
    public void AFrozenFlashFireIsThawed()
    {
        Battle b = New(Make(300, ["Flamethrower"]), WithStatus(Sturdy(["Splash"], "Flash Fire"), StatusCode.Frz));
        Play(ref b, 0, Idle);
        Assert.That((Lost(ref b, 1) > 0, b.At(1).Status is StatusCode.Frz), Is.EqualTo((true, false)));
    }

    [Test]
    public void ColorChangeActsBetweenHits()
    {
        // Twice as much on a Normal type, then as much as usual on what is now a Fighting type.
        double changing = Damages(Make(300, ["Double Kick"]), Sturdy(["Splash"], "Color Change"));
        double plain = Damages(Make(300, ["Double Kick"]), Sturdy(["Splash"]));
        Assert.That(changing / plain, Is.EqualTo(0.75).Within(0.05));
    }

    [Test]
    public void HeatproofHalvesBurnDamage()
    {
        Battle b = New(WithStatus(Sturdy(["Splash"], "Heatproof"), StatusCode.Brn), Sturdy(["Splash"]));
        Play(ref b, 0, 0);
        Assert.That(Lost(ref b, 0), Is.EqualTo(500));
    }

    [Test]
    public void AngerPointCountsACriticalHitOnASubstitute()
    {
        double angry = Share(600, i =>
        {
            Battle b = BehindASubstitute(Sturdy(["Splash"], "Anger Point"), Make(300, ["Vice Grip"]), i);
            Play(ref b, Idle, 0);
            return b.At(0).Stages[Stage.Atk] == 6;
        });
        Assert.That(angry, Is.EqualTo(1 / 16.0).Within(0.04));
    }

    [TestCase("Reflect", 1)]
    [TestCase("Gravity", 2)]
    [TestCase("Stealth Rock", 2)]
    [TestCase("Perish Song", 2)]
    [TestCase("Copycat", 1)]
    public void PressureCountsForMovesThatReachItsPokemon(string move, int cost)
    {
        Battle b = New(Make(300, [move]), Sturdy(["Splash"], "Pressure"));
        byte pp = b.At(0).Pp[0];
        Play(ref b, 0, 0);
        Assert.That(pp - b.At(0).Pp[0], Is.EqualTo(cost));
    }

    [Test]
    public void TruantKeepsAlternatingInItsSleep()
    {
        var acts = new int[2];
        for (int asleep = 0; asleep < 2; asleep++)
        {
            Battle b = New(Make(100, ["Seismic Toss"], "Truant"), Sturdy(["Splash"]));
            if (asleep == 1) (b.At(0).Status, b.At(0).StatusCtr) = (StatusCode.Slp, 3);
            for (int i = 0; i < 4; i++)
            {
                int before = Lost(ref b, 1);
                Play(ref b, 0, 0);
                if (Lost(ref b, 1) > before) acts[asleep] |= 1 << i;
            }
        }
        // Awake it acts on turns 1 and 3; asleep for two turns, on turn 3 only.
        Assert.That(acts, Is.EqualTo(new[] { 0b0101, 0b0100 }));
    }
}
