using System;
using static TPP.Matchmaker.Sim.BattleConst;

namespace TPP.Matchmaker.Sim;

// Whether a Pokémon can act, and small rules that moves share.
public static partial class Mechanics
{
    private static void SetChargeFlags(ref Mon mon, byte kind)
    {
        mon.Volatile |= Vol.Charging;
        switch (kind)
        {
            case Charge.Fly:
            case Charge.Bounce:
                mon.Volatile |= Vol.InAir;
                break;
            case Charge.Dig:
                mon.Volatile |= Vol.Underground;
                break;
            case Charge.Dive:
                mon.Volatile |= Vol.Underwater;
                break;
            case Charge.ShadowForce:
                mon.Volatile |= Vol.ShadowForce;
                break;
        }
    }

    /// <summary>Uproar wakes every Pokémon on the field but those with Soundproof.</summary>
    private static void WakeAll(ref Battle b, SimTables t)
    {
        int nPos = b.NPos();
        for (int p = 0; p < nPos; p++)
        {
            ref Mon m = ref b.At(p);
            if (m.Alive() && m.Status == StatusCode.Slp && Ability(t, in m) != AbilityEffect.Soundproof) Wake(ref m);
        }
    }

    private static void Wake(ref Mon m)
    {
        m.Status = StatusCode.None;
        m.StatusCtr = 0;
        m.Volatile &= ~Vol.Nightmare;
    }

    /// <summary>
    /// <paramref name="pos"/> eats berry <paramref name="id"/> (Pluck, Bug Bite, a flung berry): its effect
    /// whatever the eater's HP.
    /// </summary>
    private static void EatBerry(ref Battle b, SimTables t, int pos, ushort id)
    {
        ItemRec it = t.Item(id);
        Mon m = b.At(pos);
        if (!m.Alive()) return;
        bool canHeal = m.Hp < m.MaxHp;
        switch (it.Effect)
        {
            case ItemEffect.SitrusBerry when canHeal:
                Heal(ref b, pos, Math.Max((uint)m.MaxHp / 4, 1u));
                break;
            case ItemEffect.FlatHealBerry when canHeal:
                Heal(ref b, pos, it.Percent);
                break;
            case ItemEffect.ConfuseBerry when canHeal:
                Heal(ref b, pos, Math.Max((uint)m.MaxHp / 8, 1u));
                if (m.NatureMinus == (byte)(it.Arg + 1) && b.Sides[pos & 1].Safeguard == 0)
                    Confuse(ref b, t, pos, null);
                break;
            case ItemEffect.PinchBerry:
            {
                var d = new Stages7();
                d[Math.Min((int)it.Arg, 6)] = 1;
                ApplyStages(ref b, t, pos, in d, false);
                break;
            }
            case ItemEffect.StarfBerry:
            {
                var d = new Stages7();
                d[(int)RandBelow(ref b, 5)] = 2;
                ApplyStages(ref b, t, pos, in d, false);
                break;
            }
            case ItemEffect.LansatBerry:
                b.At(pos).Volatile |= Vol.FocusEnergy;
                break;
            case ItemEffect.MicleBerry:
                b.At(pos).Vol2 |= Vol2.Micle;
                break;
            case ItemEffect.PersimBerry:
            {
                ref Mon mm = ref b.At(pos);
                mm.Volatile &= ~Vol.Confused;
                mm.ConfuseCtr = 0;
                break;
            }
            case ItemEffect.CureBerry:
                CureWith(ref b.At(pos), in it);
                break;
            case ItemEffect.LeppaBerry:
            {
                // 10 PP to the move missing the most (up to its PP with all PP Ups).
                int best = -1;
                int bestMissing = 0;
                for (int k = 0; k < m.NMoves; k++)
                {
                    int missing = Math.Max(MaxPp(t, in m, k) - m.Pp[k], 0);
                    if (missing > bestMissing)
                    {
                        best = k;
                        bestMissing = missing;
                    }
                }
                if (best >= 0 && m.Pp[best] < MaxPp(t, in m, best))
                {
                    ref Mon mm = ref b.At(pos);
                    mm.Pp[best] = Math.Min((byte)(mm.Pp[best] + 10), MaxPp(t, in m, best));
                }
                break;
            }
        }
    }

    /// <summary>
    /// Whether the Pokémon at <paramref name="pos"/> gets to use move <paramref name="recIdx"/> (from
    /// <paramref name="slot"/>), in Platinum's order: sleep, freezing, Truant, recharging, flinching,
    /// Disable, Taunt, Imprison, Gravity, Heal Block, confusion, paralysis, infatuation.
    /// </summary>
    private static bool CanAct(ref Battle b, SimTables t, int pos, int recIdx, int? slot, bool recharge)
    {
        ref readonly MoveRec rec = ref t.Moves[recIdx];
        ref Mon m = ref b.At(pos);
        bool isExpected = Expected(ref b);
        AbilityEffect ab = Ability(t, in m);
        if (m.Status == StatusCode.Slp)
        {
            if (ab != AbilityEffect.Soundproof && Uproar(ref b, t))
            {
                Wake(ref m);
            }
            else
            {
                m.StatusCtr = (byte)Math.Max(m.StatusCtr - (ab == AbilityEffect.EarlyBird ? 2 : 1), 0);
                if (m.StatusCtr == 0)
                    Wake(ref m);
                else if (recharge || !rec.Has(MoveFlag.AsleepOnly))
                    return false;
            }
        }
        // A move that thaws its user does so only once nothing else stops it.
        bool thaws = !recharge && rec.Has(MoveFlag.ThawUser);
        if (m.Status == StatusCode.Frz)
        {
            if (b.Chance(20))
                m.Status = StatusCode.None;
            else if (!thaws)
                return false;
        }
        if (Loafs(ref b, t, in m))
        {
            Unlock(t, ref m);
            return false;
        }
        if (recharge)
        {
            m.Volatile &= ~Vol.Recharge;
            Unlock(t, ref m);
            return false;
        }
        if ((m.Volatile & Vol.Flinch) != 0)
        {
            Stopped(t, ref m);
            if (ab == AbilityEffect.Steadfast)
                ApplyStages(ref b, t, pos, EffectsStages(0, 0, 0, 0, 1, 0, 0), false);
            return false;
        }
        if ((slot is { } s && m.DisableCtr > 0 && m.DisableMove == s)
            || (m.TauntCtr > 0 && rec.Category == Category.Status)
            || Imprisoned(ref b, pos, recIdx))
        {
            Stopped(t, ref m);
            return false;
        }
        // These two don't end a Fury Cutter.
        if (b.Gravity > 0 && rec.Has(MoveFlag.Gravity))
        {
            m.Vol3 |= Vol3.MoveFailed;
            return false;
        }
        if (m.HealBlockCtr > 0 && rec.Has(MoveFlag.Heal)) return false;
        if ((m.Volatile & Vol.Confused) != 0)
        {
            if (m.ConfuseCtr > 0) m.ConfuseCtr -= 1;
            if (m.ConfuseCtr == 0)
            {
                m.Volatile &= ~Vol.Confused;
            }
            // Left out of the lookahead, like infatuation: it would otherwise see it never acting at all.
            else if (!isExpected && b.Chance(50))
            {
                Stopped(t, ref m);
                DealDamage(ref b, t, pos, Damage.SelfHit(ref b, t, pos, 85 + b.Below(16)));
                return false;
            }
        }
        if ((m.Status == StatusCode.Par && ab != AbilityEffect.MagicGuard && b.Chance(25))
            || ((m.Volatile & Vol.Attract) != 0 && !isExpected && b.Chance(50)))
        {
            Stopped(t, ref m);
            return false;
        }
        if (thaws && m.Status == StatusCode.Frz) m.Status = StatusCode.None;
        return true;
    }

    /// <summary>Truant: it loafs around this turn.</summary>
    private static bool Loafs(ref Battle b, SimTables t, in Mon m) =>
        Ability(t, in m) == AbilityEffect.Truant && ((m.Vol3 & Vol3.TruantParity) != 0) != ((b.Turn & 1) != 0);

    /// <summary>The Pokémon couldn't use its move, which also ends what held it to the move.</summary>
    private static void Stopped(SimTables t, ref Mon m)
    {
        m.Vol3 |= Vol3.MoveFailed;
        Unlock(t, ref m);
    }

    /// <summary>Change a Pokémon's ability for as long as it stays in.</summary>
    private static void SetAbility(ref Mon m, ushort ability)
    {
        if ((m.Vol2 & Vol2.AbilityChanged) == 0)
        {
            m.BaseAbility = m.Ability;
            m.Vol2 |= Vol2.AbilityChanged;
        }
        m.Ability = ability;
    }

    /// <summary>Change a Pokémon's types for as long as it stays in.</summary>
    private static void SetTypes(ref Mon m, U8X2 types)
    {
        if ((m.Vol2 & Vol2.TypesChanged) == 0)
        {
            m.BaseTypes = m.Types;
            m.Vol2 |= Vol2.TypesChanged;
        }
        m.Types = types;
    }

    /// <summary>Swallow / Spit Up: the Stockpile boosts and count are gone.</summary>
    private static void ReleaseStockpile(ref Mon m)
    {
        m.Stages[Stage.Def] = (sbyte)Math.Max(m.Stages[Stage.Def] - m.StockDef, -6);
        m.Stages[Stage.SpD] = (sbyte)Math.Max(m.Stages[Stage.SpD] - m.StockSpD, -6);
        m.StockDef = 0;
        m.StockSpD = 0;
        m.Stockpile = 0;
    }

    /// <summary>
    /// Whether <paramref name="pos"/> can't use its move in <paramref name="slot"/> right now: Torment
    /// (same move twice in a row), Heal Block, Gravity, or a foe's Imprison.
    /// </summary>
    public static bool MoveBlocked(ref Battle b, SimTables t, int pos, int slot)
    {
        ref Mon m = ref b.At(pos);
        ushort idx = m.Moves[slot];
        ref readonly MoveRec rec = ref t.Moves[idx];
        if ((m.Vol2 & Vol2.Torment) != 0 && m.LastMoveId == idx + 1) return true;
        if (m.HealBlockCtr > 0 && rec.Has(MoveFlag.Heal)) return true;
        if (b.Gravity > 0 && rec.Has(MoveFlag.Gravity)) return true;
        return Imprisoned(ref b, pos, idx);
    }

    /// <summary>A foe that used Imprison knows move <paramref name="idx"/>.</summary>
    private static bool Imprisoned(ref Battle b, int pos, int idx)
    {
        (I32X2 foes, int nf) = b.Foes(pos);
        for (int i = 0; i < nf; i++)
        {
            ref Mon fm = ref b.At(foes[i]);
            if (!fm.Alive() || (fm.Vol2 & Vol2.Imprison) == 0) continue;
            for (int k = 0; k < fm.NMoves; k++)
            {
                if (fm.Moves[k] == idx) return true;
            }
        }
        return false;
    }

    /// <summary>Whether <paramref name="pos"/> may use a move that another move calls.</summary>
    private static bool Callable(ref Battle b, SimTables t, int pos, int idx)
    {
        ref readonly MoveRec r = ref t.Moves[idx];
        ref Mon m = ref b.At(pos);
        return !(r.Has(MoveFlag.NoCall)
                 || (b.Gravity > 0 && r.Has(MoveFlag.Gravity))
                 || (m.HealBlockCtr > 0 && r.Has(MoveFlag.Heal)));
    }

    private static uint MultiHitCount(ref Battle b, SimTables t, int pos, in MoveRec rec)
    {
        if (rec.HitsMax <= 1) return 1;
        if (rec.HitsMin == rec.HitsMax) return rec.HitsMin;
        if (Ability(t, in b.At(pos)) == AbilityEffect.SkillLink) return rec.HitsMax;
        if (Expected(ref b)) return 3;
        uint r = b.Below(8);
        if (r <= 2) return 2;
        if (r <= 5) return 3;
        if (r == 6) return 4;
        return 5;
    }

    /// <summary>
    /// Confuse <paramref name="pos"/>; <paramref name="by"/> is the attacker for a move's confusion (its
    /// Mold Breaker ignores Own Tempo; Safeguard stops it), null for a berry's.
    /// </summary>
    private static bool Confuse(ref Battle b, SimTables t, int pos, int? by)
    {
        if (by.HasValue && by.Value != pos && b.Sides[pos & 1].Safeguard > 0) return false;
        ref Mon m = ref b.At(pos);
        if (!m.Alive() || (m.Volatile & Vol.Confused) != 0) return false;
        bool ignore = by.HasValue && Ability(t, in b.At(by.Value)) == AbilityEffect.MoldBreaker;
        if (!ignore && Ability(t, in m) == AbilityEffect.OwnTempo) return false;
        m.Volatile |= Vol.Confused;
        m.ConfuseCtr = (byte)(2 + RandBelow(ref b, 4));
        return true;
    }

    private static int? RandomBench(ref Battle b, int pos)
    {
        ref Side s = ref b.Sides[pos & 1];
        Span<int> cands = stackalloc int[MaxTeam];
        int n = 0;
        for (int k = 0; k < s.N; k++)
        {
            if (!s.IsActive(k) && s.Mons[k].Alive()) cands[n++] = k;
        }
        if (n == 0) return null;
        int i = (int)RandBelow(ref b, (uint)n);
        return cands[Math.Min(i, n - 1)];
    }
}
