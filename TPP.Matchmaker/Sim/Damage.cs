using System;

namespace TPP.Matchmaker.Sim;

/// <summary>One attack instance.</summary>
public struct Hit
{
    public uint Power;
    public byte Type;
    public byte Category;
    public bool Crit;
    /// <summary>85..=100, or 0 for the deterministic expectation.</summary>
    public uint Roll;
    /// <summary>Doubles: the move hits more than one target (×0.75).</summary>
    public bool Spread;
    /// <summary>Beat Up: the hitting team member's base Attack (0: not Beat Up).</summary>
    public uint BeatUpAtk;
    /// <summary>Beat Up: that team member's level.</summary>
    public uint BeatUpLevel;
}

/// <summary>Gen-4 damage formula, accuracy and type effectiveness (integer-exact).</summary>
public static class Damage
{
    /// <summary>Game move id of Solar Beam.</summary>
    private const ushort SolarBeam = 76;

    /// <summary>
    /// Beat Up (gen 4): the team index of each member of <paramref name="pos"/>'s side that can join in (not
    /// fainted, no status), in team order.
    /// </summary>
    public static (U8X6, int) BeatUpMembers(ref Battle b, int pos)
    {
        ref Side side = ref b.Sides[pos & 1];
        var @out = new U8X6();
        int n = 0;
        for (int i = 0; i < side.N; i++)
        {
            ref Mon m = ref side.Mons[i];
            if (m.Alive() && m.Status == StatusCode.None)
            {
                @out[n] = (byte)i;
                n += 1;
            }
        }
        return (@out, n);
    }

    /// <summary>Stat stage multiplier as (numerator, denominator).</summary>
    public static (uint, uint) StageMult(sbyte stage)
    {
        int s = Math.Clamp(stage, (sbyte)-6, (sbyte)6);
        if (s >= 0)
            return ((uint)(2 + s), 2);
        else
            return (2, (uint)(2 - s));
    }

    /// <summary>A stage as it counts for a Pokémon with <paramref name="ability"/>: Simple doubles it.</summary>
    public static sbyte StageFor(AbilityEffect ability, sbyte stage) =>
        ability == AbilityEffect.Simple ? (sbyte)Math.Clamp(stage * 2, -6, 6) : stage;

    /// <summary>Accuracy/evasion stage multiplier (3/9 .. 9/3).</summary>
    public static (uint, uint) AccStageMult(sbyte stage)
    {
        int s = Math.Clamp(stage, (sbyte)-6, (sbyte)6);
        if (s >= 0)
            return ((uint)(3 + s), 3);
        else
            return (3, (uint)(3 - s));
    }

    public static bool IsGrounded(SimTables t, in Mon mon)
    {
        if (t.Held(in mon).Effect == ItemEffect.IronBall && mon.HasItem())
            return true;
        if (ForcedGrounded(in mon))
            return true;
        if (mon.HasType(TypeId.Flying) && (mon.Volatile & Vol.Roosted) == 0)
            return false;
        if (t.AbilityOf(in mon).Effect == AbilityEffect.GroundImmune)
            return false;
        if ((mon.Volatile & Vol.MagnetRise) != 0)
            return false;
        return true;
    }

    /// <summary>
    /// Grounded by Gravity or Ingrain: Ground moves hit it even if it flies or levitates.
    /// </summary>
    public static bool ForcedGrounded(in Mon mon) =>
        (mon.Vol2 & Vol2.Gravity) != 0 || (mon.Volatile & Vol.Ingrain) != 0;

    /// <summary>
    /// Type effectiveness ×100 (0, 25, 50, 100, 200, 400), including ability and volatile-state based
    /// immunities.
    /// </summary>
    public static uint TypeEffectiveness(ref Battle b, SimTables t, byte moveType, in Mon attacker, in Mon defender)
    {
        AbilityEffect atkAb = t.AbilityOf(in attacker).Effect;
        AbilityEffect defAb = t.AbilityOf(in defender).Effect;
        bool moldBreaker = atkAb == AbilityEffect.MoldBreaker;
        bool grounded = moveType == TypeId.Ground && ForcedGrounded(in defender);
        if (moveType == TypeId.Ground && !grounded)
        {
            bool ironBall = t.Held(in defender).Effect == ItemEffect.IronBall && defender.HasItem();
            if (!ironBall)
            {
                if (defAb == AbilityEffect.GroundImmune && !moldBreaker)
                    return 0;
                if ((defender.Volatile & Vol.MagnetRise) != 0)
                    return 0;
            }
        }
        uint eff = 100u;
        for (int i = 0; i < 2; i++)
        {
            byte dt = defender.Types[i];
            if (dt == TypeId.None)
                continue;
            byte dtype = dt;
            // Roost: the chart's Flying entries don't count this turn.
            if (dtype == TypeId.Flying && (defender.Volatile & Vol.Roosted) != 0) continue;
            uint e = t.Effectiveness(b.Chart, moveType, dtype);
            bool identified = (defender.Vol2 & Vol2.Identified) != 0;
            if ((atkAb == AbilityEffect.Scrappy || identified) && t.Ignorable(b.Chart, moveType, dtype))
            {
                // The game skips the chart's entries after its separator (the Ghost ones), whatever
                // their multiplier.
                e = 10;
            }
            else if (e == 0)
            {
                if (dtype == TypeId.Dark && (defender.Vol2 & Vol2.MiracleEye) != 0)
                {
                    e = 10;
                }
                else if (dtype == TypeId.Flying && grounded)
                {
                    e = 10;
                }
                else if (dtype == TypeId.Flying && moveType == TypeId.Ground)
                {
                    bool ironBall = t.Held(in defender).Effect == ItemEffect.IronBall && defender.HasItem();
                    if (ironBall)
                        e = 10;
                }
            }
            eff = eff * e / 10;
        }
        return eff;
    }

    /// <summary>Extra critical-hit stages for this attacker/move.</summary>
    public static byte CritStage(SimTables t, in Mon attacker, in MoveRec rec)
    {
        uint s = rec.Crit;
        if ((attacker.Volatile & Vol.FocusEnergy) != 0)
            s += 2;
        // Even while Gastro Acid suppresses it.
        if (t.Ability(attacker.Ability).Effect == AbilityEffect.SuperLuck)
            s += 1;
        ItemRec item = t.Held(in attacker);
        if (attacker.HasItem() && item.Effect == ItemEffect.CritBoost && item.SpeciesOk(attacker.Species))
            s += item.Percent;
        return (byte)Math.Min(s, 4u);
    }

    /// <summary>Critical hit probability in 48ths for a crit stage: 1 in 16, 8, 4, 3 and 2.</summary>
    public static uint CritRate48(byte stage) => Math.Min(stage, (byte)4) switch
    {
        0 => 3u,
        1 => 6u,
        2 => 12u,
        3 => 16u,
        _ => 24u,
    };

    public static bool CritBlocked(SimTables t, in Mon attacker, in Mon defender) =>
        Mechanics.MetAbility(t, in attacker, in defender) == AbilityEffect.BattleArmor;

    /// <summary>Hit chance in percent (100 = certain).</summary>
    public static uint HitChance(ref Battle b, SimTables t, int atk, int def, in MoveRec rec)
    {
        ref Mon attacker = ref b.At(atk);
        ref Mon defender = ref b.At(def);
        AbilityEffect atkAb = t.AbilityOf(in attacker).Effect;
        AbilityEffect defAb = t.AbilityOf(in defender).Effect;
        if (atkAb == AbilityEffect.NoGuard || defAb == AbilityEffect.NoGuard)
            return 100;
        if (rec.Has(MoveFlag.NeverMiss))
            return 100;
        // Lock-On / Mind Reader, aimed at this Pokémon.
        if ((attacker.Vol2 & Vol2.LockOn) != 0 && b.Spots[atk].LockOnTarget == def)
            return 100;
        if (rec.Effect == MoveEffect.Pursuit && (defender.Vol2 & Vol2.Leaving) != 0)
            return 100;
        // The difference in levels counts, nothing else (a higher-level target is immune).
        if (rec.Effect == MoveEffect.Ohko)
            return (uint)Math.Clamp(30 + attacker.Level - defender.Level, 0, 100);
        uint acc = rec.Accuracy;
        if (acc == 0)
            return 100;
        // Thunder / Blizzard weather interaction.
        switch (rec.Id)
        {
            case 87:
                switch (Mechanics.WeatherNow(ref b, t))
                {
                    case WeatherCode.Rain:
                        return 100;
                    case WeatherCode.Sun:
                        acc = 50;
                        break;
                }
                break;
            case 59 when Mechanics.WeatherNow(ref b, t) == WeatherCode.Hail:
                return 100;
        }
        // Foresight / Odor Sleuth / Miracle Eye ignore raised evasion.
        sbyte eva = StageFor(Mechanics.MetAbility(t, in attacker, in defender), defender.Stages[Stage.Eva]);
        if ((defender.Vol2 & (Vol2.Identified | Vol2.MiracleEye)) != 0 && eva > 0)
            eva = 0;
        sbyte hit = StageFor(atkAb, attacker.Stages[Stage.Acc]);
        // Unaware: the other side's stages don't count.
        if (atkAb == AbilityEffect.Unaware)
            eva = 0;
        if (defAb == AbilityEffect.Unaware && atkAb != AbilityEffect.MoldBreaker)
            hit = 0;
        sbyte diff = (sbyte)Math.Clamp((short)(hit - eva), (short)-6, (short)6);
        (uint n, uint d) = AccStageMult(diff);
        acc = acc * n / d;
        byte weather = Mechanics.WeatherNow(ref b, t);
        if (atkAb == AbilityEffect.CompoundEyes)
            acc = acc * 130 / 100;
        if (defAb == AbilityEffect.WeatherEvasion
            && atkAb != AbilityEffect.MoldBreaker
            && weather != WeatherCode.None
            && weather == t.AbilityOf(in defender).Arg)
            acc = acc * 80 / 100;
        if (weather == WeatherCode.Fog)
            acc = acc * 6 / 10;
        if (atkAb == AbilityEffect.Hustle && rec.Category == Category.Physical)
            acc = acc * 80 / 100;
        if (defAb == AbilityEffect.TangledFeet
            && atkAb != AbilityEffect.MoldBreaker
            && (defender.Volatile & Vol.Confused) != 0)
            acc = acc * 50 / 100;
        if (t.Held(in defender).Effect == ItemEffect.BrightPowder)
            acc = acc * 90 / 100;
        switch (t.Held(in attacker).Effect)
        {
            case ItemEffect.WideLens:
                acc = acc * 110 / 100;
                break;
            case ItemEffect.ZoomLens when b.Done(def):
                acc = acc * 120 / 100;
                break;
        }
        // Micle Berry: the next move after eating it.
        if ((attacker.Vol2 & Vol2.Micle) != 0)
            acc = acc * 120 / 100;
        if (b.Gravity > 0)
            acc = acc * 10 / 6;
        return Math.Min(acc, 100u);
    }

    /// <summary>Plus / Minus: Special Attack ×1.5 while the ally has the partner ability.</summary>
    private static bool PlusMinus(ref Battle b, SimTables t, int atk)
    {
        if (b.Ally(atk) is not int allyPos)
            return false;
        ref Mon ally = ref b.At(allyPos);
        if (!ally.Alive())
            return false;
        AbilityEffect mine = t.AbilityOf(in b.At(atk)).Effect;
        AbilityEffect theirs = t.AbilityOf(in ally).Effect;
        return (mine == AbilityEffect.Plus && theirs == AbilityEffect.Minus)
               || (mine == AbilityEffect.Minus && theirs == AbilityEffect.Plus);
    }

    /// <summary>A Pokémon with Flower Gift is in on <paramref name="pos"/>'s side.</summary>
    private static bool FlowerGift(ref Battle b, SimTables t, int pos)
    {
        int nPos = b.NPos();
        for (int p = 0; p < nPos; p++)
        {
            if ((p & 1) == (pos & 1)
                && b.At(p).Alive()
                && t.AbilityOf(in b.At(p)).Effect == AbilityEffect.FlowerGift)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>A stage as the damage formula counts it, then as a multiplier.</summary>
    private static uint Staged(uint stat, AbilityEffect ability, sbyte stage, bool ignored, int crit)
    {
        int s = ignored ? 0 : StageFor(ability, stage);
        // A critical hit ignores the attacker's drops (crit 1) and the target's boosts (crit −1).
        if (s * crit < 0) s = 0;
        (uint n, uint d) = StageMult((sbyte)s);
        return stat * n / d;
    }

    /// <summary>
    /// The damage formula up to its final "+ 2", with every modifier in the order the game applies it, as
    /// each one rounds down. The critical hit itself, the random factor and the types come after it
    /// (<see cref="CalcDamage"/>).
    /// </summary>
    internal static ulong BaseDamage(ref Battle b, SimTables t, int atk, int def, in MoveRec rec, in Hit hit)
    {
        ref Mon attacker = ref b.At(atk);
        ref Mon defender = ref b.At(def);
        uint p = hit.Power;
        if (p == 0) return 0;
        bool phys = hit.Category == Category.Physical;
        byte type = hit.Type;
        AbilityRec ability = t.AbilityOf(in attacker);
        AbilityEffect atkAb = ability.Effect;
        AbilityEffect defAb = Mechanics.MetAbility(t, in attacker, in defender);
        ItemRec item = t.Held(in attacker);
        ItemRec defItem = t.Held(in defender);
        uint a = attacker.Stats[phys ? Stage.Atk : Stage.SpA];
        uint d = defender.Stats[phys ? Stage.Def : Stage.SpD];
        // Explosion and Self-Destruct halve the target's Defense; their power here already counts that.
        bool explodes = rec.Effect == MoveEffect.Explode;
        if (explodes) p /= 2;

        if (attacker.ChargedCtr > 0 && type == TypeId.Electric) p *= 2;
        if ((attacker.Dflags & Dflag.HelpingHand) != 0) p = p * 15 / 10;
        if (atkAb == AbilityEffect.Technician && p <= 60 && rec.Effect != MoveEffect.Struggle) p = p * 15 / 10;
        if (phys)
        {
            if (atkAb == AbilityEffect.HugePower) a *= 2;
            if (atkAb == AbilityEffect.SlowStart && attacker.SlowStartCtr is > 0 and < 6) a /= 2;
        }
        switch (item.Effect)
        {
            case ItemEffect.TypeBoost when item.Arg == type:
            // Muscle Band / Wise Glasses.
            case ItemEffect.CategoryBoost when item.Arg == (byte)Stage.Atk == phys:
                p = p * (100 + (uint)item.Percent) / 100;
                break;
            case ItemEffect.OrbBoost
                when item.SpeciesOk(attacker.Species)
                     && (type == TypeId.Dragon || type == item.Arg)
                     // Giratina's orb does nothing for a Pokémon that transformed into it.
                     && (item.Arg != TypeId.Ghost || (attacker.Vol2 & Vol2.Transformed) == 0):
                p = p * 120 / 100;
                break;
            case ItemEffect.Choice when item.Arg == (phys ? (byte)Stage.Atk : (byte)Stage.SpA):
            case ItemEffect.SpeciesSoulDew when !phys && item.SpeciesOk(attacker.Species):
                a = a * 150 / 100;
                break;
            case ItemEffect.SpeciesSpa2 when !phys && item.SpeciesOk(attacker.Species):
            case ItemEffect.SpeciesAtk2 when phys && item.SpeciesOk(attacker.Species):
                a *= 2;
                break;
            case ItemEffect.SpeciesAtkSpa2 when item.SpeciesOk(attacker.Species):
                p *= 2;
                break;
        }
        switch (defItem.Effect)
        {
            case ItemEffect.SpeciesSoulDew when !phys && defItem.SpeciesOk(defender.Species):
                d = d * 150 / 100;
                break;
            case ItemEffect.SpeciesSpd2 when !phys && defItem.SpeciesOk(defender.Species):
            case ItemEffect.MetalPowder when phys && defItem.SpeciesOk(defender.Species):
                d *= 2;
                break;
        }
        if (defAb == AbilityEffect.ThickFat && type is TypeId.Fire or TypeId.Ice) p /= 2;
        if (phys && (atkAb == AbilityEffect.Hustle
                     || (atkAb == AbilityEffect.Guts && attacker.Status != StatusCode.None)))
            a = a * 150 / 100;
        if (phys && defAb == AbilityEffect.MarvelScale && defender.Status != StatusCode.None) d = d * 150 / 100;
        if (!phys && atkAb is AbilityEffect.Plus or AbilityEffect.Minus && b.IsDoubles() && PlusMinus(ref b, t, atk))
            a = a * 150 / 100;
        if (type is TypeId.Electric or TypeId.Fire && SportOn(ref b, type)) p /= 2;
        if (atkAb == AbilityEffect.PinchBoost && ability.Arg == type && attacker.Hp <= attacker.MaxHp / 3)
            p = p * 150 / 100;
        if (type == TypeId.Fire)
        {
            if (defAb == AbilityEffect.Heatproof) p /= 2;
            if (defAb == AbilityEffect.DrySkin) p = p * 125 / 100;
        }
        if (atkAb == AbilityEffect.Rivalry && attacker.Gender != 0 && defender.Gender != 0)
            p = attacker.Gender == defender.Gender ? p * 125 / 100 : p * 75 / 100;
        if ((atkAb == AbilityEffect.IronFist && rec.Has(MoveFlag.Punch))
            || (atkAb == AbilityEffect.Reckless && (rec.Recoil > 0 || rec.Has(MoveFlag.RecoilCrash))))
            p = p * 12 / 10;
        byte w = Mechanics.WeatherNow(ref b, t);
        if (w == WeatherCode.Sun)
        {
            if (!phys && atkAb == AbilityEffect.SolarPower) a = a * 15 / 10;
            // Flower Gift: Attack and Special Defense ×1.5 for its side.
            if (phys && FlowerGift(ref b, t, atk)) a = a * 15 / 10;
            if (!phys && atkAb != AbilityEffect.MoldBreaker && FlowerGift(ref b, t, def)) d = d * 15 / 10;
        }
        else if (w == WeatherCode.Sand && !phys && defender.HasType(TypeId.Rock))
        {
            d = d * 15 / 10;
        }
        if (explodes) d /= 2;

        a = Staged(a, atkAb, attacker.Stages[phys ? Stage.Atk : Stage.SpA],
            defAb == AbilityEffect.Unaware, hit.Crit ? 1 : 0);
        d = Staged(d, defAb, defender.Stages[phys ? Stage.Def : Stage.SpD],
            atkAb == AbilityEffect.Unaware, hit.Crit ? -1 : 0);
        ulong level = attacker.Level;
        ulong dmg = (ulong)a * p * (level * 2 / 5 + 2) / Math.Max(d, 1u) / 50;
        if (phys && attacker.Status == StatusCode.Brn && atkAb != AbilityEffect.Guts) dmg /= 2;
        // Hurting itself in confusion: its side's screens and the weather don't count.
        if (atk == def) return dmg + 2;
        if (!hit.Crit && rec.Effect != MoveEffect.BrickBreak)
        {
            ref Side side = ref b.Sides[def & 1];
            if (phys ? side.Reflect > 0 : side.LightScreen > 0)
            {
                // Doubles: screens cut damage to 2/3 while both defenders stand.
                dmg = b.IsDoubles() && b.At(def ^ 2).Alive() ? dmg * 2 / 3 : dmg / 2;
            }
        }
        if (hit.Spread) dmg = dmg * 3 / 4;
        switch (w)
        {
            case WeatherCode.Sun when type == TypeId.Fire:
            case WeatherCode.Rain when type == TypeId.Water:
                dmg = dmg * 15 / 10;
                break;
            case WeatherCode.Sun when type == TypeId.Water:
            case WeatherCode.Rain when type == TypeId.Fire:
                dmg /= 2;
                break;
        }
        // Solar Beam is halved in any weather but sun.
        if (rec.Id == SolarBeam && w is WeatherCode.Rain or WeatherCode.Sand or WeatherCode.Hail or WeatherCode.Fog)
            dmg /= 2;
        if (type == TypeId.Fire && (attacker.Volatile & Vol.FlashFire) != 0) dmg = dmg * 15 / 10;
        return dmg + 2;
    }

    /// <summary>A Pokémon that used Mud Sport (Electric) or Water Sport (Fire) is in.</summary>
    private static bool SportOn(ref Battle b, byte type)
    {
        uint sport = type == TypeId.Electric ? Vol2.MudSport : Vol2.WaterSport;
        int nPos = b.NPos();
        for (int q = 0; q < nPos; q++)
            if (b.At(q).Alive() && (b.At(q).Vol2 & sport) != 0)
                return true;
        return false;
    }

    /// <summary>The random factor: ×0.85 to ×1 (<see cref="Hit.Roll"/>), at least 1.</summary>
    internal static ulong Rolled(ulong dmg, uint roll) =>
        Math.Max(roll == 0 ? (dmg * 92 / 100 + dmg * 93 / 100) / 2 : dmg * roll / 100, 1);

    /// <summary>Platinum's division: at least 1, unless there is nothing to divide.</summary>
    internal static uint Divide(uint amount, uint by) => amount == 0 ? 0 : Math.Max(amount / by, 1u);

    /// <summary>
    /// Full damage for one hit of <paramref name="atk"/>'s move on <paramref name="def"/>. Returns 0 when
    /// the target is immune.
    /// </summary>
    public static uint CalcDamage(ref Battle b, SimTables t, int atk, int def, in MoveRec rec, in Hit hit)
    {
        ref Mon attacker = ref b.At(atk);
        ref Mon defender = ref b.At(def);
        uint eff = TypeEffectiveness(ref b, t, hit.Type, in attacker, in defender);
        if (eff == 0 && rec.Effect != MoveEffect.BeatUp) return 0;
        AbilityEffect atkAb = t.AbilityOf(in attacker).Effect;
        ulong dmg;
        if (rec.Effect == MoveEffect.BeatUp)
        {
            // The team member's base Attack and level against the target's base Defense, with no stages or
            // other modifiers.
            dmg = (ulong)hit.BeatUpAtk * hit.Power * (ulong)(hit.BeatUpLevel * 2 / 5 + 2)
                  / Math.Max(defender.BaseDef, (byte)1) / 50 + 2;
            if (hit.Crit) dmg *= atkAb == AbilityEffect.Sniper ? 3u : 2u;
            if ((attacker.Dflags & Dflag.HelpingHand) != 0) dmg = dmg * 15 / 10;
            return (uint)Math.Min(Rolled(dmg, hit.Roll), ushort.MaxValue);
        }
        dmg = BaseDamage(ref b, t, atk, def, in rec, in hit);
        if (dmg == 0) return 0;
        if (hit.Crit)
            dmg *= atkAb == AbilityEffect.Sniper ? 3u : 2u;
        switch (t.Held(in attacker).Effect)
        {
            case ItemEffect.LifeOrb:
                dmg = dmg * 130 / 100;
                break;
            case ItemEffect.Metronome:
                dmg = dmg * (10 + (ulong)attacker.MetronomeCtr) / 10;
                break;
        }
        if ((attacker.Dflags & Dflag.MeFirst) != 0) dmg = dmg * 15 / 10;
        dmg = Rolled(dmg, hit.Roll);
        if (rec.Effect == MoveEffect.Struggle) return (uint)Math.Min(dmg, ushort.MaxValue);
        if (attacker.HasType(hit.Type))
            dmg = atkAb == AbilityEffect.Adaptability ? dmg * 2 : dmg * 15 / 10;
        // Super and not very effective at once: the order of the chart's entries decides the rounding.
        if (eff == 100 && ResistedFirst(ref b, t, hit.Type, in attacker, in defender))
            dmg = Math.Max(dmg / 2, 1) * 2;
        else
            dmg = Math.Max(dmg * eff / 100, 1);
        if (eff > 100)
        {
            if (Mechanics.MetAbility(t, in attacker, in defender) == AbilityEffect.Filter)
                dmg = Math.Max(dmg * 3 / 4, 1);
            if (t.Held(in attacker).Effect == ItemEffect.ExpertBelt)
                dmg = dmg * 120 / 100;
        }
        else if (eff < 100 && atkAb == AbilityEffect.TintedLens)
        {
            dmg *= 2;
        }
        return (uint)Math.Min(dmg, ushort.MaxValue);
    }

    /// <summary>
    /// One of the target's types resists the move, the other is weak to it, and the resistance comes first
    /// in the type chart.
    /// </summary>
    private static bool ResistedFirst(ref Battle b, SimTables t, byte type, in Mon attacker, in Mon defender)
    {
        byte one = defender.Types[0], two = defender.Types[1];
        if (one == TypeId.None || two == TypeId.None || type >= Data.GameTables.NumTypes) return false;
        uint e1 = t.Effectiveness(b.Chart, type, one), e2 = t.Effectiveness(b.Chart, type, two);
        if (e1 == 10 || e2 == 10 || e1 == e2 || e1 * e2 != 100) return false;
        bool oneFirst = t.Charts[b.Chart].Order(type, one) < t.Charts[b.Chart].Order(type, two);
        return (oneFirst ? e1 : e2) < 10;
    }

    /// <summary>
    /// The damage a confused Pokémon does to itself: a physical hit of power 40 with no type, which its own
    /// items, abilities and burn act on (but not Technician, a Life Orb or the Metronome item).
    /// </summary>
    public static uint SelfHit(ref Battle b, SimTables t, int pos, uint roll)
    {
        var hit = new Hit { Power = 40, Type = TypeId.Unknown, Category = Category.Physical };
        return (uint)Math.Min(
            Rolled(BaseDamage(ref b, t, pos, pos, in t.Moves[t.Struggle], in hit), roll), ushort.MaxValue);
    }

    /// <summary>
    /// Accuracy- and crit-weighted expected damage of <paramref name="rec"/> with the given power/type.
    /// </summary>
    public static uint ExpectedDamage(
        ref Battle b, SimTables t, int atk, int def, in MoveRec rec, uint power, byte type)
    {
        ref Mon attacker = ref b.At(atk);
        ref Mon defender = ref b.At(def);
        if (Mechanics.SetDamage(in rec, in attacker, in defender) is { } set)
        {
            return TypeEffectiveness(ref b, t, type, in attacker, in defender) == 0
                ? 0
                : set * HitChance(ref b, t, atk, def, in rec) / 100;
        }
        var baseHit = new Hit
        {
            Power = power,
            Type = type,
            Category = rec.Category,
            Crit = false,
            Roll = 0,
            Spread = false,
            BeatUpAtk = 0,
        };
        if (rec.Effect == MoveEffect.BeatUp)
        {
            (U8X6 members, int n) = BeatUpMembers(ref b, atk);
            uint beatUpAcc = HitChance(ref b, t, atk, def, in rec);
            uint sum = 0;
            for (int i = 0; i < n; i++)
            {
                Hit h = baseHit;
                ref Mon member = ref b.Sides[atk & 1].Mons[members[i]];
                h.BeatUpAtk = Math.Max(member.BaseAtk, (byte)1);
                h.BeatUpLevel = member.Level;
                sum += CalcDamage(ref b, t, atk, def, in rec, in h);
            }
            return sum * beatUpAcc / 100;
        }
        uint nc = CalcDamage(ref b, t, atk, def, in rec, in baseHit);
        if (nc == 0)
            return 0;
        uint cr = CritBlocked(t, in attacker, in defender) ? 0 : CritRate48(CritStage(t, in attacker, in rec));
        uint c;
        if (cr > 0)
        {
            Hit h = baseHit;
            h.Crit = true;
            c = CalcDamage(ref b, t, atk, def, in rec, in h);
        }
        else
        {
            c = 0;
        }
        uint weighted = (nc * (48 - cr) + c * cr) / 48;
        uint hitAcc = HitChance(ref b, t, atk, def, in rec);
        uint hits = rec.HitsMax <= 1 ? 1u
            : rec.HitsMin == rec.HitsMax ? rec.HitsMax
            : t.AbilityOf(in attacker).Effect == AbilityEffect.SkillLink ? rec.HitsMax
            : 3u;
        return weighted * hitAcc / 100 * hits;
    }
}
