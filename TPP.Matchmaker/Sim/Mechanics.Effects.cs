using System;

namespace TPP.Matchmaker.Sim;

// Status moves, end-of-turn effects and berries.
public static partial class Mechanics
{
    /// <summary>Seven stage changes, in the order atk def spA spD spe acc eva.</summary>
    private static Stages7 EffectsStages(sbyte atk, sbyte def, sbyte spa, sbyte spd, sbyte spe, sbyte acc, sbyte eva)
    {
        var d = new Stages7();
        d[0] = atk;
        d[1] = def;
        d[2] = spa;
        d[3] = spd;
        d[4] = spe;
        d[5] = acc;
        d[6] = eva;
        return d;
    }

    private static U8X2 EffectsTypes(byte first, byte second)
    {
        var types = new U8X2();
        types[0] = first;
        types[1] = second;
        return types;
    }

    /// <summary>Game move id of Defense Curl.</summary>
    private const ushort DefenseCurl = 111;
    /// <summary>Game move id of Splash.</summary>
    private const ushort Splash = 150;
    /// <summary>Game move id of Minimize.</summary>
    private const ushort Minimize = 107;
    /// <summary>Game move id of Heal Bell (Aromatherapy has the same effect).</summary>
    private const ushort HealBell = 215;
    /// <summary>Game move id of Charge.</summary>
    private const ushort ChargeMove = 268;

    /// <summary>
    /// The slot of the last move <paramref name="m"/> used since coming in, if it was one of its own that
    /// it still has (not Struggle, a replaced Mimic, …): what Encore, Disable and Spite act on.
    /// </summary>
    private static int? LastUsedSlot(in Mon m) =>
        m.LastMoveId != 0 && m.LastMove < m.NMoves && m.Moves[m.LastMove] == m.LastMoveId - 1
            ? m.LastMove
            : null;

    /// <summary>
    /// The effect of a status move by <paramref name="pos"/> on <paramref name="foe"/>. Returns whether it
    /// did anything.
    /// </summary>
    private static bool DoStatusMove(
        ref Battle b,
        SimTables t,
        int pos,
        int foe,
        in MoveRec rec,
        int? slot,
        ISwitchChooser chooser)
    {
        bool isExpected = Expected(ref b);
        Mon attacker = b.At(pos);
        Mon defender = b.At(foe);
        bool foeSub = (defender.Volatile & Vol.Substitute) != 0;
        int targetSide = rec.Target == EffectTarget.Self ? pos : foe;
        // Soundproof: a sound move aimed at the Pokémon fails. Roar and Perish Song check it themselves.
        bool aimedAtFoe = rec.Effect switch
        {
            MoveEffect.Status => true,
            MoveEffect.Stages or MoveEffect.Confuse => targetSide == foe,
            _ => false,
        };
        if (rec.Has(MoveFlag.Sound) && aimedAtFoe
                                    && MetAbility(t, in attacker, in defender) == AbilityEffect.Soundproof)
        {
            return false;
        }
        switch (rec.Effect)
        {
            case MoveEffect.Stages:
            {
                if (targetSide == foe && foeSub) return false;
                bool changed = ApplyStages(ref b, t, targetSide, in rec.Stages, targetSide == foe, pos);
                switch (rec.Id)
                {
                    case DefenseCurl:
                        b.At(pos).Vol2 |= Vol2.Curled;
                        break;
                    case Minimize:
                        b.At(pos).Vol2 |= Vol2.Minimized;
                        break;
                    case ChargeMove:
                        b.At(pos).ChargedCtr = 2;
                        return true;
                }
                return changed;
            }
            case MoveEffect.Captivate:
            {
                if (foeSub
                    || attacker.Gender == 0
                    || defender.Gender == 0
                    || attacker.Gender == defender.Gender
                    || MetAbility(t, in attacker, in defender) == AbilityEffect.Oblivious)
                {
                    return false;
                }
                ApplyStages(ref b, t, foe, in rec.Stages, true, pos);
                break;
            }
            case MoveEffect.Status:
            {
                // Thunder Wave into Volt Absorb or Motor Drive, Will-O-Wisp into Flash Fire.
                byte ty = Ability(t, in attacker) == AbilityEffect.Normalize ? TypeId.Normal : rec.Type;
                if (Ability(t, in attacker) != AbilityEffect.MoldBreaker && Absorbs(ref b, t, foe, in rec, ty))
                    return false;
                if (foeSub) return false;
                // Of the status moves only Thunder Wave minds the target's type.
                if (rec.Type == TypeId.Electric
                    && Damage.TypeEffectiveness(ref b, t, ty, in attacker, in defender) == 0)
                {
                    return false;
                }
                return TryStatus(ref b, t, foe, rec.Status, StatusBy.Move, pos);
            }
            case MoveEffect.Confuse:
            {
                if (targetSide == foe && foeSub) return false;
                bool anyStage = false;
                for (int i = 0; i < Stage.Count; i++)
                {
                    if (rec.Stages[i] != 0)
                    {
                        anyStage = true;
                        break;
                    }
                }
                if (anyStage) ApplyStages(ref b, t, targetSide, in rec.Stages, targetSide == foe, pos);
                return Confuse(ref b, t, targetSide, pos) || anyStage;
            }
            case MoveEffect.Heal:
            {
                if (attacker.Hp == attacker.MaxHp) return false;
                Heal(ref b, pos, Math.Max((uint)attacker.MaxHp * Math.Max(rec.Percent, (byte)1) / 100, 1u));
                if (rec.Arg == 1) b.At(pos).Volatile |= Vol.Roosted;
                break;
            }
            case MoveEffect.WeatherHeal:
            {
                if (attacker.Hp == attacker.MaxHp) return false;
                uint max = attacker.MaxHp;
                uint amount = WeatherNow(ref b, t) switch
                {
                    WeatherCode.None => max / 2,
                    WeatherCode.Sun => max * 20 / 30,
                    _ => max / 4,
                };
                Heal(ref b, pos, Math.Max(amount, 1u));
                break;
            }
            case MoveEffect.Rest:
            {
                AbilityRec ab = t.AbilityOf(in attacker);
                // Fails while asleep too (called by Sleep Talk).
                if (attacker.Hp == attacker.MaxHp
                    || attacker.Status == StatusCode.Slp
                    || (ab.Effect != AbilityEffect.Soundproof && Uproar(ref b, t))
                    || (ab.Effect == AbilityEffect.StatusImmune && ab.Arg == StatusCode.Slp))
                {
                    return false;
                }
                ref Mon m = ref b.At(pos);
                m.Hp = m.MaxHp;
                m.Status = StatusCode.Slp;
                m.StatusCtr = 3; // asleep for two turns, acts on the third
                m.ToxicCtr = 0;
                break;
            }
            case MoveEffect.Wish:
            {
                ref Side s = ref b.Sides[pos & 1];
                if (s.WishCtr[pos >> 1] != 0) return false;
                s.WishCtr[pos >> 1] = 2;
                break;
            }
            case MoveEffect.Protect:
            case MoveEffect.Endure:
            {
                ref Mon m = ref b.At(pos);
                byte ctr = m.ProtectCtr;
                // It needs another Pokémon that has yet to act, and works half as often each time in a row.
                bool ok = StillToMove(ref b, pos) && (ctr == 0 || (!isExpected && b.Below(1u << ctr) == 0));
                m.ProtectCtr = ok ? (byte)Math.Min(ctr + 1, 3) : (byte)0;
                if (!ok) return false;
                m.Volatile |= rec.Effect == MoveEffect.Protect ? Vol.Protect : Vol.Endure;
                break;
            }
            case MoveEffect.Substitute:
            {
                uint cost = Damage.Divide(attacker.MaxHp, 4);
                if ((attacker.Volatile & Vol.Substitute) != 0 || attacker.Hp <= cost) return false;
                DealDamage(ref b, t, pos, cost);
                ref Mon m = ref b.At(pos);
                m.SubHp = (ushort)cost;
                m.Volatile |= Vol.Substitute;
                // It slips out of a Wrap or Fire Spin.
                m.BindCtr = 0;
                break;
            }
            case MoveEffect.LeechSeed:
            {
                if (foeSub
                    || defender.HasType(TypeId.Grass)
                    || (defender.Volatile & Vol.LeechSeed) != 0)
                {
                    return false;
                }
                ref Mon fm = ref b.At(foe);
                fm.Volatile |= Vol.LeechSeed;
                if (pos >> 1 == 1)
                    fm.Dflags |= Dflag.SeederSlot1;
                else
                    fm.Dflags &= unchecked((byte)~Dflag.SeederSlot1);
                break;
            }
            case MoveEffect.Curse:
            {
                if (attacker.HasType(TypeId.Ghost))
                {
                    if (foeSub || (defender.Volatile & Vol.Cursed) != 0) return false;
                    DealDamage(ref b, t, pos, Damage.Divide(attacker.MaxHp, 2));
                    b.At(foe).Volatile |= Vol.Cursed;
                }
                else
                {
                    return ApplyStages(ref b, t, pos, EffectsStages(1, 1, 0, 0, -1, 0, 0), false);
                }
                break;
            }
            case MoveEffect.Haze:
            {
                for (int s = 0; s < b.NPos(); s++)
                {
                    b.At(s).Stages = default;
                    b.At(s).Volatile &= ~Vol.FocusEnergy;
                }
                break;
            }
            // Gen 4: a Substitute stops neither Taunt, Encore, Disable, Spite, Torment nor Attract.
            case MoveEffect.Taunt:
            {
                byte turns = isExpected ? (byte)3 : (byte)(3 + (byte)b.Below(3));
                ref Mon fm = ref b.At(foe);
                if (fm.TauntCtr != 0) return false;
                fm.TauntCtr = turns;
                break;
            }
            case MoveEffect.Encore:
            {
                ref Mon fm = ref b.At(foe);
                if ((fm.Volatile & Vol.Encore) == 0
                    && LastUsedSlot(in fm) is { } lm
                    && fm.Pp[lm] > 0
                    && t.Moves[fm.Moves[lm]].Effect is not (MoveEffect.Encore
                        or MoveEffect.MirrorMove
                        or MoveEffect.Mimic
                        or MoveEffect.Sketch
                        or MoveEffect.Transform))
                {
                    fm.Volatile |= Vol.Encore;
                    fm.EncoreMove = (byte)lm;
                    fm.EncoreCtr = (byte)(4 + RandBelow(ref b, 5));
                    break;
                }
                return false;
            }
            case MoveEffect.Disable:
            {
                ref Mon fm = ref b.At(foe);
                if (fm.DisableCtr == 0 && LastUsedSlot(in fm) is { } lm && fm.Pp[lm] > 0)
                {
                    fm.DisableMove = (byte)lm;
                    fm.DisableCtr = (byte)(4 + RandBelow(ref b, 4));
                    break;
                }
                return false;
            }
            case MoveEffect.Yawn:
            {
                AbilityEffect met = MetAbility(t, in attacker, in defender);
                if (foeSub
                    || b.Sides[foe & 1].Safeguard > 0
                    || defender.Status != StatusCode.None
                    || defender.YawnCtr > 0
                    || (met == AbilityEffect.StatusImmune && Forbids(t.AbilityOf(in defender), StatusCode.Slp))
                    || (met == AbilityEffect.LeafGuard && WeatherNow(ref b, t) == WeatherCode.Sun)
                    || (Ability(t, in defender) != AbilityEffect.Soundproof && Uproar(ref b, t)))
                {
                    return false;
                }
                b.At(foe).YawnCtr = 2;
                break;
            }
            case MoveEffect.Attract:
            {
                bool mb = Ability(t, in attacker) == AbilityEffect.MoldBreaker;
                return TryAttract(ref b, t, foe, pos, mb);
            }
            case MoveEffect.Weather:
            {
                byte w = (byte)rec.Arg;
                if (b.Weather == w) return false;
                b.Weather = w;
                bool rock = false;
                if (attacker.HasItem())
                {
                    ItemRec it = t.Held(in attacker);
                    rock = it.Effect == ItemEffect.WeatherRock && it.Arg == w;
                }
                b.WeatherCtr = rock ? (byte)8 : (byte)5;
                break;
            }
            case MoveEffect.Screen:
            {
                byte turns = Item(t, in attacker) == ItemEffect.LightClay ? (byte)8 : (byte)5;
                ref Side s = ref b.Sides[pos & 1];
                switch ((byte)rec.Arg)
                {
                    case Screen.Reflect:
                        if (s.Reflect != 0) return false;
                        s.Reflect = turns;
                        break;
                    default:
                        if (s.LightScreen != 0) return false;
                        s.LightScreen = turns;
                        break;
                }
                break;
            }
            case MoveEffect.Safeguard:
            {
                if (b.Sides[pos & 1].Safeguard != 0) return false;
                b.Sides[pos & 1].Safeguard = 5;
                break;
            }
            case MoveEffect.Mist:
            {
                if (b.Sides[pos & 1].Mist != 0) return false;
                b.Sides[pos & 1].Mist = 5;
                break;
            }
            case MoveEffect.Tailwind:
            {
                if (b.Sides[pos & 1].Tailwind != 0) return false;
                b.Sides[pos & 1].Tailwind = 3;
                break;
            }
            case MoveEffect.TrickRoom:
            {
                b.TrickRoom = b.TrickRoom > 0 ? (byte)0 : (byte)5;
                break;
            }
            case MoveEffect.MagnetRise:
            {
                ref Mon m = ref b.At(pos);
                if ((m.Volatile & (Vol.MagnetRise | Vol.Ingrain)) != 0
                    || Ability(t, in m) == AbilityEffect.GroundImmune)
                {
                    return false;
                }
                m.Volatile |= Vol.MagnetRise;
                m.MagnetCtr = 5;
                break;
            }
            case MoveEffect.Hazard:
            {
                ref Side s = ref b.Sides[foe & 1];
                switch ((byte)rec.Arg)
                {
                    case Hazard.StealthRock:
                        if (s.StealthRock != 0) return false;
                        s.StealthRock = 1;
                        break;
                    case Hazard.Spikes:
                        if (s.Spikes >= 3) return false;
                        s.Spikes += 1;
                        break;
                    default:
                        if (s.ToxicSpikes >= 2) return false;
                        s.ToxicSpikes += 1;
                        break;
                }
                break;
            }
            case MoveEffect.Defog:
            {
                ApplyStages(ref b, t, foe, EffectsStages(0, 0, 0, 0, 0, 0, -1), true, pos);
                ref Side s = ref b.Sides[foe & 1];
                s.StealthRock = 0;
                s.Spikes = 0;
                s.ToxicSpikes = 0;
                s.Reflect = 0;
                s.LightScreen = 0;
                s.Safeguard = 0;
                s.Mist = 0;
                if (b.Weather == WeatherCode.Fog)
                {
                    b.Weather = WeatherCode.None;
                    b.WeatherCtr = 0;
                }
                break;
            }
            case MoveEffect.PainSplit:
            {
                if (foeSub) return false;
                uint total = (uint)attacker.Hp + (uint)defender.Hp;
                uint each = total / 2;
                ref Mon am = ref b.At(pos);
                am.Hp = (ushort)Math.Min(each, (uint)am.MaxHp);
                ref Mon fm = ref b.At(foe);
                fm.Hp = (ushort)Math.Max(Math.Min(each, (uint)fm.MaxHp), 1u);
                if (fm.Hp < defender.Hp) fm.Vol3 |= Vol3.LostHp;
                if (am.Hp < attacker.Hp) am.Vol3 |= Vol3.LostHp;
                break;
            }
            case MoveEffect.ForceSwitch:
            {
                if (!b.Sides[foe & 1].HasBench() || (defender.Volatile & Vol.Ingrain) != 0) return false;
                // Gen 4: Soundproof blocks Roar (a sound move), not Whirlwind;
                // Suction Cups blocks both. Mold Breaker ignores either.
                bool moldBreaker = Ability(t, in attacker) == AbilityEffect.MoldBreaker;
                bool blocked = Ability(t, in defender) switch
                {
                    AbilityEffect.SuctionCups => true,
                    AbilityEffect.Soundproof => rec.Has(MoveFlag.Sound),
                    _ => false,
                };
                if (blocked && !moldBreaker) return false;
                // It can fail against a Pokémon of a higher level.
                if (!isExpected
                    && attacker.Level < defender.Level
                    && (b.Below(256) * ((uint)attacker.Level + defender.Level) >> 8) + 1 <= (uint)defender.Level / 4)
                {
                    return false;
                }
                if (RandomBench(ref b, foe) is not int k) return false;
                DoSwitch(ref b, t, foe, k);
                b.At(foe).Dflags |= Dflag.DraggedIn;
                b.Acted |= (byte)(1 << foe);
                break;
            }
            case MoveEffect.BatonPass:
            {
                if (!b.Sides[pos & 1].HasBench()) return false;
                int k = chooser.Choose(ref b, t, pos);
                if (b.Sides[pos & 1].IsActive(k) || !b.Sides[pos & 1].Mons[k].Alive()) return false;
                DoSwitch(ref b, t, pos, k, batonPass: true);
                break;
            }
            case MoveEffect.BellyDrum:
            {
                uint cost = (uint)attacker.MaxHp / 2;
                if ((uint)attacker.Hp <= cost || attacker.Stages[Stage.Atk] >= 6) return false;
                DealDamage(ref b, t, pos, cost);
                b.At(pos).Stages[Stage.Atk] = 6;
                break;
            }
            case MoveEffect.PsychUp:
            {
                b.At(pos).Stages = defender.Stages;
                b.At(pos).Volatile |= defender.Volatile & Vol.FocusEnergy;
                break;
            }
            case MoveEffect.FocusEnergy:
            {
                if ((attacker.Volatile & Vol.FocusEnergy) != 0) return false;
                b.At(pos).Volatile |= Vol.FocusEnergy;
                break;
            }
            case MoveEffect.Memento:
            {
                // Its user faints whatever happens (see `Perform`).
                return !foeSub && ApplyStages(ref b, t, foe, EffectsStages(-2, 0, -2, 0, 0, 0, 0), true, pos);
            }
            case MoveEffect.HealBell:
            {
                // Heal Bell doesn't work on a Pokémon with Soundproof; its user's Mold Breaker gets past an
                // active one's.
                bool bell = rec.Id == HealBell;
                ref Side s = ref b.Sides[pos & 1];
                for (int i = 0; i < s.N; i++)
                {
                    ref Mon m = ref s.Mons[i];
                    if (!m.Alive()) continue;
                    AbilityEffect ab = i != s.Active[pos >> 1] && s.IsActive(i)
                        ? MetAbility(t, in attacker, in m)
                        : Ability(t, in m);
                    if (bell && ab == AbilityEffect.Soundproof) continue;
                    m.Status = StatusCode.None;
                    m.StatusCtr = 0;
                    m.ToxicCtr = 0;
                    m.Volatile &= ~Vol.Nightmare;
                }
                break;
            }
            case MoveEffect.Refresh:
            {
                ref Mon m = ref b.At(pos);
                if (m.Status is not (StatusCode.Brn or StatusCode.Psn or StatusCode.Tox or StatusCode.Par))
                    return false;
                m.Status = StatusCode.None;
                m.ToxicCtr = 0;
                break;
            }
            case MoveEffect.PerishSong:
            {
                bool any = false;
                for (int s = 0; s < b.NPos(); s++)
                {
                    ref Mon m = ref b.At(s);
                    AbilityEffect met = s == pos ? Ability(t, in m) : MetAbility(t, in attacker, in m);
                    if (!m.Alive() || m.PerishCtr != 0 || met == AbilityEffect.Soundproof) continue;
                    m.PerishCtr = 4; // decremented at end of this turn to 3
                    any = true;
                }
                return any;
            }
            case MoveEffect.DestinyBond:
            {
                b.At(pos).Volatile |= Vol.DestinyBond;
                break;
            }
            case MoveEffect.MeanLook:
            {
                if (foeSub) return false;
                ref Mon fm = ref b.At(foe);
                if ((fm.Volatile & Vol.Trapped) != 0) return false;
                fm.Volatile |= Vol.Trapped;
                SetHolder(ref fm, Vol2.TrappedBy, pos);
                break;
            }
            case MoveEffect.Spite:
            {
                ref Mon fm = ref b.At(foe);
                if (LastUsedSlot(in fm) is not { } lm || fm.Pp[lm] == 0) return false;
                fm.Pp[lm] = (byte)Math.Max(fm.Pp[lm] - 4, 0);
                break;
            }
            case MoveEffect.Acupressure:
            {
                // The user or its partner, if it has no Substitute; a stat that can still rise.
                int on = foe == (pos ^ 2) && b.IsDoubles() ? foe : pos;
                if ((b.At(on).Volatile & Vol.Substitute) != 0 || RandomStat(ref b, on, Stage.Count) is not { } i)
                    return false;
                var d = new Stages7();
                d[i] = 2;
                return ApplyStages(ref b, t, on, in d, false);
            }
            case MoveEffect.FollowMe when b.IsDoubles():
            {
                b.Sides[pos & 1].FollowMe = (byte)((pos >> 1) + 1);
                break;
            }
            case MoveEffect.HelpingHand:
            {
                if (b.Ally(pos) is not int al) return false;
                ref Mon m = ref b.At(al);
                if (!m.Alive() || b.Done(al) || ((m.Dflags | attacker.Dflags) & Dflag.HelpingHand) != 0) return false;
                m.Dflags |= Dflag.HelpingHand;
                break;
            }
            // ---- conditions on the target ----
            case MoveEffect.Torment:
            {
                if ((defender.Vol2 & Vol2.Torment) != 0) return false;
                b.At(foe).Vol2 |= Vol2.Torment;
                break;
            }
            case MoveEffect.Foresight:
            {
                b.At(foe).Vol2 |= Vol2.Identified;
                break;
            }
            case MoveEffect.MiracleEye:
            {
                b.At(foe).Vol2 |= Vol2.MiracleEye;
                break;
            }
            case MoveEffect.LockOn when !foeSub:
            {
                ref Mon m = ref b.At(pos);
                m.Vol2 |= Vol2.LockOn;
                m.LockOnCtr = 2;
                b.Spots[pos].LockOnTarget = (byte)foe;
                break;
            }
            case MoveEffect.HealBlock when !foeSub && defender.HealBlockCtr == 0:
            {
                b.At(foe).HealBlockCtr = 5;
                break;
            }
            case MoveEffect.Embargo
                when !foeSub && defender.EmbargoCtr == 0 && defender.Ability != t.Ids.Multitype
                     && !HoldsGriseousOrb(t, in defender):
            {
                ref Mon m = ref b.At(foe);
                m.EmbargoCtr = 5;
                break;
            }
            case MoveEffect.Nightmare
                when !foeSub
                     && defender.Status == StatusCode.Slp
                     && (defender.Volatile & Vol.Nightmare) == 0:
            {
                b.At(foe).Volatile |= Vol.Nightmare;
                break;
            }
            case MoveEffect.Imprison:
            {
                if ((attacker.Vol2 & Vol2.Imprison) != 0) return false;
                (I32X2 foes, int nf) = b.Foes(pos);
                bool shared = false;
                for (int i = 0; i < nf; i++)
                {
                    ref Mon m = ref b.At(foes[i]);
                    if (!m.Alive()) continue;
                    for (int k = 0; k < m.NMoves; k++)
                        for (int own = 0; own < attacker.NMoves; own++)
                            shared |= m.Moves[k] == attacker.Moves[own];
                }
                if (!shared) return false;
                b.At(pos).Vol2 |= Vol2.Imprison;
                break;
            }
            case MoveEffect.Grudge:
            {
                b.At(pos).Vol2 |= Vol2.Grudge;
                break;
            }
            case MoveEffect.MagicCoat when StillToMove(ref b, pos):
            {
                b.At(pos).Vol2 |= Vol2.MagicCoat;
                break;
            }
            case MoveEffect.Snatch when StillToMove(ref b, pos):
            {
                b.At(pos).Vol2 |= Vol2.Snatch;
                break;
            }
            // ---- field and side ----
            case MoveEffect.Gravity when b.Gravity == 0:
            {
                b.Gravity = 5;
                for (int q = 0; q < b.NPos(); q++)
                {
                    ref Mon m = ref b.At(q);
                    if (m.Alive())
                    {
                        m.Vol2 |= Vol2.Gravity;
                        m.Volatile &= ~Vol.MagnetRise;
                        m.MagnetCtr = 0;
                        // Fly / Bounce in progress come back down.
                        if ((m.Volatile & Vol.InAir) != 0) Unlock(t, ref m);
                    }
                }
                break;
            }
            case MoveEffect.LuckyChant:
            {
                ref Side sd = ref b.Sides[pos & 1];
                if (sd.LuckyChant != 0) return false;
                sd.LuckyChant = 5;
                break;
            }
            case MoveEffect.Sport:
            {
                uint sport = rec.Arg == (short)TypeId.Electric ? Vol2.MudSport : Vol2.WaterSport;
                if ((attacker.Vol2 & sport) != 0) return false;
                b.At(pos).Vol2 |= sport;
                break;
            }
            // ---- abilities ----
            case MoveEffect.GastroAcid
                when !foeSub && (defender.Vol3 & Vol3.AbilityOff) == 0 && defender.Ability != t.Ids.Multitype:
            {
                b.At(foe).Vol3 |= Vol3.AbilityOff;
                break;
            }
            case MoveEffect.WorrySeed
                when !foeSub
                     && defender.Ability != t.Ids.Truant
                     && defender.Ability != t.Ids.Multitype
                     && !HoldsGriseousOrb(t, in defender):
            {
                SetAbility(ref b.At(foe), t.Ids.Insomnia);
                break;
            }
            case MoveEffect.RolePlay
                when defender.Ability != t.Ids.WonderGuard
                     && defender.Ability != t.Ids.Multitype
                     && attacker.Ability != t.Ids.Multitype
                     && !HoldsGriseousOrb(t, in attacker):
            {
                SetAbility(ref b.At(pos), defender.Ability);
                GainAbility(ref b, t, pos);
                break;
            }
            case MoveEffect.SkillSwap
                when defender.Ability != t.Ids.WonderGuard
                     && defender.Ability != t.Ids.Multitype
                     && attacker.Ability != t.Ids.WonderGuard
                     && attacker.Ability != t.Ids.Multitype
                     && !HoldsGriseousOrb(t, in attacker)
                     && !HoldsGriseousOrb(t, in defender):
            {
                SetAbility(ref b.At(pos), defender.Ability);
                SetAbility(ref b.At(foe), attacker.Ability);
                GainAbility(ref b, t, pos);
                GainAbility(ref b, t, foe);
                break;
            }
            // ---- items ----
            case MoveEffect.Trick
                when !foeSub
                     && MetAbility(t, in attacker, in defender) != AbilityEffect.StickyHold
                     && attacker.Ability != t.Ids.Multitype
                     && defender.Ability != t.Ids.Multitype
                     && !HoldsGriseousOrb(t, in attacker)
                     && !HoldsGriseousOrb(t, in defender)
                     && (defender.Vol2 & (Vol2.Custap | Vol2.QuickClaw)) == 0
                     && attacker.ItemLost != 2
                     && defender.ItemLost != 2
                     && (attacker.HasItem() || defender.HasItem()):
            {
                GiveItem(ref b.At(pos), defender.HasItem() ? defender.Item : (ushort)0);
                GiveItem(ref b.At(foe), attacker.HasItem() ? attacker.Item : (ushort)0);
                // A Choice item locks its new holder when it next moves.
                b.At(foe).ChoiceLock = 0xFF;
                break;
            }
            case MoveEffect.Recycle:
            {
                // The last item used up in this place, by whoever stood there.
                ref ushort last = ref b.Sides[pos & 1].Recycled[pos >> 1];
                if (attacker.HasItem() || last == 0) return false;
                GiveItem(ref b.At(pos), last);
                last = 0;
                break;
            }
            // ---- stats and stages ----
            case MoveEffect.PowerTrick:
            {
                ref Mon m = ref b.At(pos);
                (m.Stats[Stage.Atk], m.Stats[Stage.Def]) = (m.Stats[Stage.Def], m.Stats[Stage.Atk]);
                m.Vol2 ^= Vol2.PowerTrick;
                break;
            }
            case MoveEffect.StageSwap:
            {
                Stages7 a = attacker.Stages;
                Stages7 d = defender.Stages;
                switch (rec.Arg)
                {
                    case 0:
                        (a[Stage.Atk], d[Stage.Atk]) = (d[Stage.Atk], a[Stage.Atk]);
                        (a[Stage.SpA], d[Stage.SpA]) = (d[Stage.SpA], a[Stage.SpA]);
                        break;
                    case 1:
                        (a[Stage.Def], d[Stage.Def]) = (d[Stage.Def], a[Stage.Def]);
                        (a[Stage.SpD], d[Stage.SpD]) = (d[Stage.SpD], a[Stage.SpD]);
                        break;
                    default:
                        for (int i = 0; i < Stage.Count; i++) (a[i], d[i]) = (d[i], a[i]);
                        break;
                }
                b.At(pos).Stages = a;
                b.At(foe).Stages = d;
                break;
            }
            case MoveEffect.PsychoShift
                when attacker.Status != StatusCode.None && defender.Status == StatusCode.None && !foeSub:
            {
                if (!TryStatus(ref b, t, foe, attacker.Status, StatusBy.Move, pos)) return false;
                CureStatusIf(ref b, pos, true);
                break;
            }
            // ---- types ----
            case MoveEffect.Conversion when attacker.Ability != t.Ids.Multitype:
            {
                // The type of one of its other moves that it doesn't have itself.
                var cands = new U8X4();
                int n = 0;
                for (int k = 0; k < attacker.NMoves; k++)
                {
                    ushort mv = attacker.Moves[k];
                    byte own = mv == t.Ids.Curse ? TypeId.Normal : t.Moves[mv].Type;
                    if (mv == t.Ids.Conversion || attacker.HasType(own)) continue;
                    // For a Ghost, Curse is a Ghost move.
                    if (mv == t.Ids.Curse && attacker.HasType(TypeId.Ghost)) continue;
                    cands[n++] = own;
                }
                if (n == 0) return false;
                SetTypes(ref b.At(pos), EffectsTypes(cands[(int)RandBelow(ref b, (uint)n)], TypeId.None));
                break;
            }
            case MoveEffect.Conversion2
                when b.Spots[pos].Conv2Move != 0 && attacker.Ability != t.Ids.Multitype:
            {
                // A type that resists the last move that was used on it.
                byte aty = b.Spots[pos].Conv2Type;
                if (aty == TypeId.Unknown) aty = TypeId.Normal;
                Span<byte> cands = stackalloc byte[18];
                int n = 0;
                for (byte ty = 0; ty < 18; ty++)
                {
                    if (ty != TypeId.Unknown && !attacker.HasType(ty) && t.Effectiveness(b.Chart, aty, ty) < 10)
                    {
                        cands[n] = ty;
                        n++;
                    }
                }
                if (n == 0) return false;
                SetTypes(ref b.At(pos), EffectsTypes(cands[(int)RandBelow(ref b, (uint)n)], TypeId.None));
                break;
            }
            case MoveEffect.Camouflage
                when !attacker.HasType(TypeId.Normal) && attacker.Ability != t.Ids.Multitype:
            {
                SetTypes(ref b.At(pos), EffectsTypes(TypeId.Normal, TypeId.None));
                break;
            }
            // ---- HP ----
            case MoveEffect.HealingWish when b.Sides[pos & 1].HasBench():
            {
                // The user faints, and the Pokémon it heals comes in at once.
                b.At(pos).Hp = 0;
                CheckFaints(ref b);
                int k = chooser.Choose(ref b, t, pos);
                ref Side s = ref b.Sides[pos & 1];
                if (s.IsActive(k) || !s.Mons[k].Alive()) return true;
                s.HealingWish |= (byte)((rec.Arg == 0 ? 1 : 4) << (pos >> 1));
                DoSwitch(ref b, t, pos, k);
                break;
            }
            case MoveEffect.Stockpile when attacker.Stockpile < 3:
            {
                ref Mon m = ref b.At(pos);
                m.Stockpile += 1;
                ApplyStages(ref b, t, pos, EffectsStages(0, 1, 0, 1, 0, 0, 0), false);
                // Swallow and Spit Up take back only what it really gave.
                if (m.Stages[Stage.Def] > attacker.Stages[Stage.Def]) m.StockDef += 1;
                if (m.Stages[Stage.SpD] > attacker.Stages[Stage.SpD]) m.StockSpD += 1;
                break;
            }
            case MoveEffect.Swallow when attacker.Stockpile > 0:
            {
                uint max = attacker.MaxHp;
                uint amount = attacker.Stockpile switch
                {
                    1 => max / 4,
                    2 => max / 2,
                    _ => max,
                };
                Heal(ref b, pos, Math.Max(amount, 1u));
                ReleaseStockpile(ref b.At(pos));
                break;
            }
            case MoveEffect.Ingrain:
            {
                if ((attacker.Volatile & Vol.Ingrain) != 0) return false;
                b.At(pos).Volatile |= Vol.Ingrain;
                break;
            }
            case MoveEffect.AquaRing:
            {
                if ((attacker.Volatile & Vol.AquaRing) != 0) return false;
                b.At(pos).Volatile |= Vol.AquaRing;
                break;
            }
            // ---- copying moves and Pokémon ----
            case MoveEffect.Mimic:
            case MoveEffect.Sketch:
            {
                if (slot is not int s) return false;
                bool sketch = rec.Effect == MoveEffect.Sketch;
                int idx = (sketch ? b.Spots[foe].Sketched : defender.LastMoveId) - 1;
                if ((attacker.Vol2 & Vol2.Transformed) != 0 || idx < 0 || (!sketch && foeSub)) return false;
                ref readonly MoveRec r = ref t.Moves[idx];
                bool known = false;
                for (int i = 0; i < attacker.NMoves; i++)
                {
                    if (attacker.Moves[i] == (ushort)idx)
                    {
                        known = true;
                        break;
                    }
                }
                if (idx == t.Struggle
                    || idx == t.Ids.Sketch
                    || r.Has(MoveFlag.ChatotOnly)
                    || (!sketch && r.Effect is MoveEffect.Metronome or MoveEffect.Mimic)
                    || known)
                {
                    return false;
                }
                ref Mon m = ref b.At(pos);
                if (!sketch && (m.Vol2 & Vol2.Mimicked) == 0)
                {
                    m.Vol2 |= Vol2.Mimicked;
                    m.MimicSlot = (byte)s;
                    m.MimicMove = m.Moves[s];
                    m.MimicPp = m.Pp[s];
                }
                m.Moves[s] = (ushort)idx;
                m.MovePower[s] = r.Power;
                m.MoveType[s] = r.Type;
                if (r.Effect == MoveEffect.LastResort) m.UsedMoves = 0;
                m.Pp[s] = sketch ? Math.Max(r.Pp, (byte)1) : Math.Clamp(r.Pp, (byte)1, (byte)5);
                break;
            }
            case MoveEffect.Transform
                when (attacker.Vol2 & Vol2.Transformed) == 0
                     && (defender.Vol2 & Vol2.Transformed) == 0:
            {
                // Keep the user's own data (with Power Trick and ability or type
                // changes undone) to restore when it switches out.
                U16X5 stats = attacker.Stats;
                if ((attacker.Vol2 & Vol2.PowerTrick) != 0)
                    (stats[Stage.Atk], stats[Stage.Def]) = (stats[Stage.Def], stats[Stage.Atk]);
                ushort ownAbility = (attacker.Vol2 & Vol2.AbilityChanged) != 0
                    ? attacker.BaseAbility
                    : attacker.Ability;
                U8X2 ownTypes = (attacker.Vol2 & Vol2.TypesChanged) != 0 ? attacker.BaseTypes : attacker.Types;
                b.Sides[pos & 1].Transform[pos >> 1] = new Backup
                {
                    Species = attacker.Species,
                    Ability = ownAbility,
                    Stats = stats,
                    Moves = attacker.Moves,
                    MovePower = attacker.MovePower,
                    MoveType = attacker.MoveType,
                    Pp = attacker.Pp,
                    Types = ownTypes,
                    NMoves = attacker.NMoves,
                    HiddenType = attacker.HiddenType,
                    HiddenPower = attacker.HiddenPower,
                };
                ref Mon m = ref b.At(pos);
                m.Species = defender.Species;
                m.Ability = defender.Ability;
                m.Stats = defender.Stats;
                m.Stages = defender.Stages;
                m.Types = defender.Types;
                m.Moves = defender.Moves;
                m.MovePower = defender.MovePower;
                m.MoveType = defender.MoveType;
                m.NMoves = defender.NMoves;
                m.HiddenType = defender.HiddenType;
                m.HiddenPower = defender.HiddenPower;
                m.ChoiceLock = 0xFF;
                // The copied ability acts as if the Pokémon had just come in.
                m.Vol3 &= ~(Vol3.IntimidateDone | Vol3.DownloadDone | Vol3.WeatherDone | Vol3.TraceDone);
                for (int k = 0; k < 4; k++)
                {
                    m.Pp[k] = k < defender.NMoves
                        ? Math.Clamp(t.Moves[defender.Moves[k]].Pp, (byte)1, (byte)5)
                        : (byte)0;
                }
                m.Vol2 = (m.Vol2 & ~(Vol2.PowerTrick | Vol2.AbilityChanged | Vol2.TypesChanged))
                         | Vol2.Transformed;
                m.Volatile &= ~Vol.Encore;
                m.EncoreCtr = 0;
                m.DisableCtr = 0;
                m.UsedMoves = 0;
                GainAbility(ref b, t, pos);
                break;
            }
            // Nothing happens, but that isn't a failure: it doesn't end a Fury Cutter.
            case MoveEffect.Damage when rec.Id == Splash:
                break;
            default:
                return false;
        }
        return true;
    }

    /// <summary>
    /// What an ability needs to know when a Pokémon gets it in the middle of a battle: Truant loafs on every
    /// other turn from now on, and Slow Start counts anew.
    /// </summary>
    private static void GainAbility(ref Battle b, SimTables t, int pos)
    {
        ref Mon m = ref b.At(pos);
        switch (t.Ability(m.Ability).Effect)
        {
            case AbilityEffect.Truant:
                m.Vol3 = (b.Turn & 1) != 0 ? m.Vol3 | Vol3.TruantParity : m.Vol3 & ~Vol3.TruantParity;
                break;
            case AbilityEffect.SlowStart:
                m.SlowStartCtr = 6;
                break;
        }
    }

    /// <summary>
    /// Cures the status of the Pokémon at <paramref name="pos"/>: unconditionally if
    /// <paramref name="always"/> (also clearing its toxic counter), else only if it has one.
    /// </summary>
    private static void CureStatusIf(ref Battle b, int pos, bool always)
    {
        ref Mon m = ref b.At(pos);
        if (always || m.Status != StatusCode.None)
        {
            m.Status = StatusCode.None;
            m.ToxicCtr = 0;
        }
    }

    /// <summary>
    /// The Pokémon on the field, the fastest first (the slowest under Trick Room): the order in which the
    /// effects at the end of a turn reach them. A speed tie is random (in expected mode: the tie-break
    /// side first). Returns how many there are.
    /// </summary>
    private static int SpeedOrder(ref Battle b, SimTables t, Span<int> order)
    {
        int n = b.NPos();
        Span<uint> speed = stackalloc uint[BattleConst.MaxPos];
        for (int p = 0; p < n; p++)
        {
            uint s = b.At(p).Alive() ? EffectiveSpeed(ref b, t, p) : 0u;
            if (b.TrickRoom > 0) s = uint.MaxValue - s;
            int i = p;
            for (; i > 0; i--)
            {
                int other = order[i - 1];
                bool before = s != speed[other] ? s > speed[other]
                    : Expected(ref b) ? (p & 1) == (b.TieBreak & 1) && (other & 1) != (p & 1)
                    : b.Below(2) == 0;
                if (!before) break;
                order[i] = other;
            }
            order[i] = p;
            speed[p] = s;
        }
        return n;
    }

    /// <summary>
    /// After an effect that may have knocked out <paramref name="pos"/>: frees what it held, and returns
    /// whether the battle is over.
    /// </summary>
    private static bool BattleLost(ref Battle b, int pos)
    {
        if (b.At(pos).Alive()) return false;
        CheckFaints(ref b);
        return IsOver(ref b);
    }

    /// <summary>
    /// The effects at the end of a turn, in Platinum's order: first those of the sides and the field, then
    /// all of the fastest Pokémon's, then all of the next one's, and last Future Sight, Perish Song and
    /// Trick Room. They stop at the faint that decides the battle.
    /// </summary>
    public static void EndOfTurn(ref Battle b, SimTables t)
    {
        Span<int> order = stackalloc int[BattleConst.MaxPos];
        int n = SpeedOrder(ref b, t, order);
        for (int s = 0; s < 2; s++)
        {
            ref Side sd = ref b.Sides[s];
            if (sd.Reflect > 0) sd.Reflect -= 1;
            if (sd.LightScreen > 0) sd.LightScreen -= 1;
            if (sd.Mist > 0) sd.Mist -= 1;
            if (sd.Safeguard > 0) sd.Safeguard -= 1;
            if (sd.Tailwind > 0) sd.Tailwind -= 1;
            if (sd.LuckyChant > 0) sd.LuckyChant -= 1;
        }
        for (int i = 0; i < n; i++)
        {
            int p = order[i];
            ref Side sd = ref b.Sides[p & 1];
            if (sd.WishCtr[p >> 1] == 0) continue;
            sd.WishCtr[p >> 1] -= 1;
            // Gen 4: half the HP of the Pokémon it heals.
            if (sd.WishCtr[p >> 1] == 0 && b.At(p).Alive() && b.At(p).HealBlockCtr == 0)
                Heal(ref b, p, Math.Max((uint)b.At(p).MaxHp / 2, 1u));
        }
        // Weather runs out before it would act: five turns of hail hurt four times.
        if (b.Weather != WeatherCode.None && b.WeatherCtr != 255)
        {
            if (b.WeatherCtr > 0) b.WeatherCtr -= 1;
            if (b.WeatherCtr == 0) b.Weather = WeatherCode.None;
        }
        byte w = WeatherNow(ref b, t);
        if (w != WeatherCode.None)
        {
            for (int i = 0; i < n; i++) WeatherEffect(ref b, t, order[i], w);
            CheckFaints(ref b);
            if (IsOver(ref b)) return;
        }
        if (b.Gravity > 0)
        {
            b.Gravity -= 1;
            if (b.Gravity == 0)
            {
                for (int q = 0; q < n; q++) b.At(q).Vol2 &= ~Vol2.Gravity;
            }
        }
        for (int i = 0; i < n; i++)
            if (b.At(order[i]).Alive() && EndOfTurnFor(ref b, t, order[i]))
                return;
        LandFutureSight(ref b, t, order[..n]);
        for (int i = 0; i < n; i++)
        {
            ref Mon m = ref b.At(order[i]);
            if (!m.Alive() || m.PerishCtr == 0) continue;
            m.PerishCtr -= 1;
            if (m.PerishCtr == 0) m.Hp = 0;
        }
        if (b.TrickRoom > 0) b.TrickRoom -= 1;
        // What lasts for one turn is over.
        for (int p = 0; p < n; p++)
        {
            ref Mon m = ref b.At(p);
            m.Vol2 &= ~Vol2.PerTurn;
            m.Volatile &= ~Vol.Roosted;
            if (m.SlowStartCtr > 0) m.SlowStartCtr -= 1;
            // Falling asleep ends a rampage, with no confusion.
            if (m.Status == StatusCode.Slp && m.LockId != 0)
            {
                Unlock(t, ref m);
                m.LockId = 0;
                if (m.LockCtr != 0xFF) m.LockCtr = 0;
            }
        }
    }

    /// <summary>What the weather does at the end of a turn to the Pokémon at <paramref name="pos"/>.</summary>
    private static void WeatherEffect(ref Battle b, SimTables t, int pos, byte weather)
    {
        ref Mon m = ref b.At(pos);
        if (!m.Alive()) return;
        AbilityRec ab = t.AbilityOf(in m);
        uint sixteenth = Math.Max((uint)m.MaxHp / 16, 1u);
        uint eighth = Math.Max((uint)m.MaxHp / 8, 1u);
        // Weather doesn't hurt a Pokémon using Dig or Dive.
        bool sheltered = (m.Volatile & (Vol.Underground | Vol.Underwater)) != 0;
        switch (weather)
        {
            case WeatherCode.Sand:
                if (!sheltered
                    && !m.HasType(TypeId.Rock)
                    && !m.HasType(TypeId.Ground)
                    && !m.HasType(TypeId.Steel)
                    && !(ab.Effect == AbilityEffect.WeatherEvasion && ab.Arg == WeatherCode.Sand))
                {
                    IndirectDamage(ref b, t, pos, sixteenth);
                }
                break;
            case WeatherCode.Hail:
                if (ab.Effect == AbilityEffect.IceBody)
                {
                    Heal(ref b, pos, sixteenth);
                }
                else if (!sheltered
                         && !m.HasType(TypeId.Ice)
                         && !(ab.Effect == AbilityEffect.WeatherEvasion && ab.Arg == WeatherCode.Hail))
                {
                    IndirectDamage(ref b, t, pos, sixteenth);
                }
                break;
            case WeatherCode.Rain:
                switch (ab.Effect)
                {
                    case AbilityEffect.RainDish:
                        Heal(ref b, pos, sixteenth);
                        break;
                    case AbilityEffect.DrySkin:
                        Heal(ref b, pos, eighth);
                        break;
                    case AbilityEffect.Hydration:
                        CureStatusIf(ref b, pos, false);
                        break;
                }
                break;
            case WeatherCode.Sun:
                if (!sheltered && ab.Effect is AbilityEffect.DrySkin or AbilityEffect.SolarPower)
                    IndirectDamage(ref b, t, pos, eighth);
                break;
        }
    }

    /// <summary>
    /// All effects at the end of a turn that belong to the living Pokémon at <paramref name="pos"/>.
    /// Returns whether one of them decided the battle.
    /// </summary>
    private static bool EndOfTurnFor(ref Battle b, SimTables t, int pos)
    {
        ref Mon m = ref b.At(pos);
        uint sixteenth = Math.Max((uint)m.MaxHp / 16, 1u);
        uint eighth = Math.Max((uint)m.MaxHp / 8, 1u);
        uint quarter = Math.Max((uint)m.MaxHp / 4, 1u);
        // Ingrain and Aqua Ring each heal 1/16 (not under Heal Block).
        if ((m.Volatile & (Vol.Ingrain | Vol.AquaRing)) != 0 && m.HealBlockCtr == 0)
        {
            uint heal = WithBigRoot(t, in m, sixteenth);
            if ((m.Volatile & Vol.Ingrain) != 0) Heal(ref b, pos, heal);
            if ((m.Volatile & Vol.AquaRing) != 0) Heal(ref b, pos, heal);
        }
        AbilityEffect ab = Ability(t, in m);
        if (ab == AbilityEffect.SpeedBoost && (m.Volatile & Vol.CameIn) == 0)
            ApplyStages(ref b, t, pos, EffectsStages(0, 0, 0, 0, 1, 0, 0), false);
        else if (ab == AbilityEffect.ShedSkin && m.Status != StatusCode.None && b.Chance(30))
            CureStatusIf(ref b, pos, false);
        CheckBerries(ref b, t, pos);
        switch (Item(t, in m))
        {
            case ItemEffect.Leftovers:
                Heal(ref b, pos, sixteenth);
                break;
            case ItemEffect.BlackSludge:
                if (m.HasType(TypeId.Poison))
                    Heal(ref b, pos, sixteenth);
                else
                    IndirectDamage(ref b, t, pos, eighth);
                break;
        }
        if (!m.Alive()) return BattleLost(ref b, pos);
        if ((m.Volatile & Vol.LeechSeed) != 0)
        {
            int seeder = ((pos & 1) ^ 1) | ((m.Dflags & Dflag.SeederSlot1) != 0 ? 2 : 0);
            if (b.At(seeder).Alive() && ab != AbilityEffect.MagicGuard)
            {
                uint d = WithBigRoot(t, in b.At(seeder), IndirectDamage(ref b, t, pos, eighth));
                if (ab == AbilityEffect.LiquidOoze)
                    IndirectDamage(ref b, t, seeder, d);
                else if (b.At(seeder).HealBlockCtr == 0)
                    Heal(ref b, seeder, d);
                if (BattleLost(ref b, seeder)) return true;
                if (!m.Alive()) return BattleLost(ref b, pos);
            }
        }
        switch (m.Status)
        {
            case StatusCode.Psn:
                if (ab == AbilityEffect.PoisonHeal)
                    Heal(ref b, pos, eighth);
                else
                    IndirectDamage(ref b, t, pos, eighth);
                break;
            case StatusCode.Tox:
                m.ToxicCtr = (byte)Math.Min(m.ToxicCtr + 1, 15);
                if (ab == AbilityEffect.PoisonHeal)
                    Heal(ref b, pos, eighth);
                else
                    IndirectDamage(ref b, t, pos, sixteenth * m.ToxicCtr);
                break;
            case StatusCode.Brn:
                IndirectDamage(ref b, t, pos, ab == AbilityEffect.Heatproof ? Math.Max(eighth / 2, 1u) : eighth);
                break;
        }
        if (m.Alive() && (m.Volatile & Vol.Nightmare) != 0)
        {
            if (m.Status == StatusCode.Slp)
                IndirectDamage(ref b, t, pos, quarter);
            else
                m.Volatile &= ~Vol.Nightmare;
        }
        if (m.Alive() && (m.Volatile & Vol.Cursed) != 0) IndirectDamage(ref b, t, pos, quarter);
        // A binding move lets go on its last turn, with no damage.
        if (m.Alive() && m.BindCtr > 0)
        {
            m.BindCtr -= 1;
            if (m.BindCtr > 0) IndirectDamage(ref b, t, pos, sixteenth);
        }
        if (m.Alive() && m.Status == StatusCode.Slp)
        {
            (I32X2 foes, int nf) = b.Foes(pos);
            for (int i = 0; i < nf; i++)
            {
                if (!b.At(foes[i]).Alive() || Ability(t, in b.At(foes[i])) != AbilityEffect.BadDreams) continue;
                IndirectDamage(ref b, t, pos, eighth);
                break;
            }
        }
        if (!m.Alive()) return BattleLost(ref b, pos);
        if (m.LockCtr > 0) RampageTick(ref b, t, pos);
        if (m.DisableCtr > 0) m.DisableCtr -= 1;
        if (m.EncoreCtr > 0)
        {
            // It also ends when the move runs out of PP.
            m.EncoreCtr = m.Pp[m.EncoreMove] == 0 ? (byte)0 : (byte)(m.EncoreCtr - 1);
            if (m.EncoreCtr == 0) m.Volatile &= ~Vol.Encore;
        }
        if (m.LockOnCtr > 0)
        {
            m.LockOnCtr -= 1;
            if (m.LockOnCtr == 0) m.Vol2 &= ~Vol2.LockOn;
        }
        if (m.ChargedCtr > 0) m.ChargedCtr -= 1;
        if (m.TauntCtr > 0) m.TauntCtr -= 1;
        if (m.MagnetCtr > 0)
        {
            m.MagnetCtr -= 1;
            if (m.MagnetCtr == 0) m.Volatile &= ~Vol.MagnetRise;
        }
        if (m.HealBlockCtr > 0) m.HealBlockCtr -= 1;
        if (m.EmbargoCtr > 0) m.EmbargoCtr -= 1;
        if (m.YawnCtr > 0)
        {
            m.YawnCtr -= 1;
            // A Safeguard or Substitute put up since the Yawn is too late.
            if (m.YawnCtr == 0) TryStatus(ref b, t, pos, StatusCode.Slp, StatusBy.Yawn, pos);
        }
        CheckStatusItem(ref b, t, pos);
        switch (Item(t, in m))
        {
            case ItemEffect.ToxicOrb:
                TryStatus(ref b, t, pos, StatusCode.Tox, StatusBy.Item, pos);
                break;
            case ItemEffect.FlameOrb:
                TryStatus(ref b, t, pos, StatusCode.Brn, StatusBy.Item, pos);
                break;
            case ItemEffect.StickyBarb:
                IndirectDamage(ref b, t, pos, eighth);
                return BattleLost(ref b, pos);
        }
        return false;
    }

    /// <summary>
    /// Outrage / Thrash / Petal Dance and Uproar count down at the end of each turn, the first one too. An
    /// Outrage that is over confuses its user from fatigue (not if it already is, or has Own Tempo). A turn
    /// on which the user couldn't use the move, or the target was immune, ends either with no confusion; a
    /// miss or Protect doesn't. An Uproar first wakes every Pokémon without Soundproof.
    /// </summary>
    private static void RampageTick(ref Battle b, SimTables t, int pos)
    {
        ref Mon m = ref b.At(pos);
        MoveEffect effect = t.Moves[LockedMove(in m)].Effect;
        if (effect is not (MoveEffect.Rampage or MoveEffect.Uproar)) return;
        if (effect == MoveEffect.Uproar) WakeAll(ref b, t);
        bool failed = (m.Vol3 & Vol3.MoveFailed) != 0 || (m.Vol2 & Vol2.NoEffect) != 0;
        m.LockCtr = failed ? (byte)0 : (byte)(m.LockCtr - 1);
        if (m.LockCtr == 0) m.LockId = 0;
        if (!failed && m.LockCtr == 0 && effect == MoveEffect.Rampage && (m.Volatile & Vol.Confused) == 0)
            Confuse(ref b, t, pos, null);
    }

    /// <summary>Berries and herbs of every Pokémon (see the overload for one).</summary>
    private static void CheckBerries(ref Battle b, SimTables t)
    {
        for (int p = 0; p < b.NPos(); p++)
        {
            CheckBerries(ref b, t, p);
            CheckStatusItem(ref b, t, p);
        }
    }

    /// <summary>
    /// The White Herb, the cure berries and the Mental Herb: they act on the stat stages, status, confusion
    /// or infatuation of their holder.
    /// </summary>
    private static void CheckStatusItem(ref Battle b, SimTables t, int pos)
    {
        ref Mon m = ref b.At(pos);
        if (!m.Alive() || !m.HasItem()) return;
        switch (t.Held(in m).Effect)
        {
            case ItemEffect.WhiteHerb:
                WhiteHerb(ref b, t, pos);
                break;
            case ItemEffect.PersimBerry when (m.Volatile & Vol.Confused) != 0:
                UseUp(ref b, pos);
                m.Volatile &= ~Vol.Confused;
                m.ConfuseCtr = 0;
                break;
            case ItemEffect.CureBerry:
                EatCureBerry(ref b, t, pos);
                break;
            case ItemEffect.MentalHerb when (m.Volatile & Vol.Attract) != 0:
                UseUp(ref b, pos);
                m.Volatile &= ~Vol.Attract;
                break;
        }
    }

    /// <summary>A held White Herb restores every lowered stat.</summary>
    private static void WhiteHerb(ref Battle b, SimTables t, int pos)
    {
        ref Mon m = ref b.At(pos);
        if (!m.HasItem() || t.Held(in m).Effect != ItemEffect.WhiteHerb) return;
        if (Restore(ref m)) UseUp(ref b, pos);
    }

    /// <summary>Puts lowered stats back to normal; returns whether there were any.</summary>
    private static bool Restore(ref Mon m)
    {
        bool any = false;
        for (int i = 0; i < Stage.Count; i++)
        {
            if (m.Stages[i] >= 0) continue;
            m.Stages[i] = 0;
            any = true;
        }
        return any;
    }

    /// <summary>
    /// Berries that act on the HP or PP of their holder, and the White Herb. Platinum looks after each hit
    /// (of a move that hits several times too), for the attacker and its target, and once at the end of a
    /// turn.
    /// </summary>
    private static void CheckBerries(ref Battle b, SimTables t, int pos)
    {
        ref Mon m = ref b.At(pos);
        if (!m.Alive() || !m.HasItem()) return;
        ItemRec it = t.Held(in m);
        bool half = (uint)m.Hp * 2 <= (uint)m.MaxHp;
        bool pinch = PinchHp(t, in m);
        switch (it.Effect)
        {
            case ItemEffect.WhiteHerb:
                WhiteHerb(ref b, t, pos);
                break;
            case ItemEffect.SitrusBerry when half:
                UseUp(ref b, pos);
                Heal(ref b, pos, Math.Max((uint)m.MaxHp / 4, 1u));
                break;
            case ItemEffect.FlatHealBerry when half:
                UseUp(ref b, pos);
                Heal(ref b, pos, it.Percent);
                break;
            case ItemEffect.ConfuseBerry when half:
                UseUp(ref b, pos);
                Heal(ref b, pos, Math.Max((uint)m.MaxHp / 8, 1u));
                if (m.NatureMinus == (byte)(it.Arg + 1) && b.Sides[pos & 1].Safeguard == 0)
                    Confuse(ref b, t, pos, null);
                break;
            case ItemEffect.PinchBerry when pinch && m.Stages[Math.Min((int)it.Arg, 6)] < 6:
            {
                UseUp(ref b, pos);
                var d = new Stages7();
                d[Math.Min((int)it.Arg, 6)] = 1;
                ApplyStages(ref b, t, pos, in d, false);
                break;
            }
            case ItemEffect.StarfBerry when pinch && RandomStat(ref b, pos, 5) is { } stat:
            {
                UseUp(ref b, pos);
                var d = new Stages7();
                d[stat] = 2;
                ApplyStages(ref b, t, pos, in d, false);
                break;
            }
            case ItemEffect.LansatBerry when pinch && (m.Volatile & Vol.FocusEnergy) == 0:
                UseUp(ref b, pos);
                m.Volatile |= Vol.FocusEnergy;
                break;
            case ItemEffect.MicleBerry when pinch:
                UseUp(ref b, pos);
                m.Vol2 |= Vol2.Micle;
                break;
            case ItemEffect.LeppaBerry:
                for (int k = 0; k < m.NMoves; k++)
                {
                    if (m.Pp[k] != 0) continue;
                    UseUp(ref b, pos);
                    m.Pp[k] = Math.Min((byte)10, MaxPp(t, in m, k));
                    break;
                }
                break;
        }
    }

    /// <summary>
    /// A random one of the first <paramref name="count"/> stats of the Pokémon at <paramref name="pos"/>
    /// that can still rise; null if none can.
    /// </summary>
    private static int? RandomStat(ref Battle b, int pos, int count)
    {
        ref Mon m = ref b.At(pos);
        Span<int> open = stackalloc int[Stage.Count];
        int n = 0;
        for (int i = 0; i < count; i++)
            if (m.Stages[i] < 6)
                open[n++] = i;
        return n == 0 ? null : open[(int)RandBelow(ref b, (uint)n)];
    }

    /// <summary>A move's PP with all PP Ups.</summary>
    private static byte MaxPp(SimTables t, in Mon m, int slot) =>
        (byte)Math.Clamp((uint)t.Moves[m.Moves[slot]].Pp * 8 / 5, 1u, 255u);
}
