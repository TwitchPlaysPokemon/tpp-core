using System;
using static TPP.Matchmaker.Sim.BattleConst;

namespace TPP.Matchmaker.Sim;

/// <summary>Picks a switch-in for the Pokémon at <c>pos</c> (forced replacements, pivots).</summary>
public interface ISwitchChooser
{
    byte Choose(ref Battle b, SimTables t, int pos);
}

/// <summary>
/// Turn execution: switching, move resolution, effects, end-of-turn.
/// <para>
/// Everything is written against <see cref="Battle"/> by position index so the same code works for the
/// real (sampled) battle and for the policy's expected-value lookahead (<see cref="Mode.Expected"/>).
/// </para>
/// </summary>
public static partial class Mechanics
{
    private static bool Expected(ref Battle b) => b.Mode == Mode.Expected;

    /// <summary>Uniform <c>0..n</c>, deterministic (n/2) in expected mode.</summary>
    private static uint RandBelow(ref Battle b, uint n) => Expected(ref b) ? n / 2 : b.Below(n);

    private static AbilityEffect Ability(SimTables t, in Mon m) => t.AbilityOf(in m).Effect;

    private static ItemEffect Item(SimTables t, in Mon m) => t.Held(in m).Effect;

    /// <summary>
    /// The defender's ability as the attacker meets it: none when the attacker's Mold Breaker ignores it.
    /// </summary>
    internal static AbilityEffect MetAbility(SimTables t, in Mon attacker, in Mon defender) =>
        Ability(t, in attacker) == AbilityEffect.MoldBreaker ? AbilityEffect.None : Ability(t, in defender);

    /// <summary>
    /// Infatuate <paramref name="pos"/> with <paramref name="source"/> (Attract, Cute Charm): opposite
    /// genders, not already infatuated, not Oblivious (unless <paramref name="ignoreAbility"/>).
    /// </summary>
    private static bool TryAttract(ref Battle b, SimTables t, int pos, int source, bool ignoreAbility)
    {
        Mon m = b.At(pos);
        Mon src = b.At(source);
        if (!m.Alive()
            || m.Gender == 0
            || src.Gender == 0
            || m.Gender == src.Gender
            || (m.Volatile & Vol.Attract) != 0
            || (!ignoreAbility && Ability(t, in m) == AbilityEffect.Oblivious))
        {
            return false;
        }
        b.At(pos).Volatile |= Vol.Attract;
        SetHolder(ref b.At(pos), Vol2.AttractedBy, source);
        // Destiny Knot infatuates the source back.
        if (Item(t, in m) == ItemEffect.DestinyKnot
            && (src.Volatile & Vol.Attract) == 0
            && Ability(t, in src) != AbilityEffect.Oblivious)
        {
            b.At(source).Volatile |= Vol.Attract;
            SetHolder(ref b.At(source), Vol2.AttractedBy, pos);
        }
        return true;
    }

    /// <summary>
    /// Remember which position infatuated, trapped or bound a Pokémon; <paramref name="hold"/> is the
    /// <see cref="Vol2"/> field for it.
    /// </summary>
    private static void SetHolder(ref Mon m, int hold, int source) =>
        m.Vol2 = (m.Vol2 & ~(0b11u << hold)) | ((uint)source << hold);

    private static bool HeldBy(in Mon m, int hold, int source) => ((m.Vol2 >> hold) & 0b11u) == (uint)source;

    /// <summary>
    /// The Pokémon at <paramref name="pos"/> leaves or faints: those it infatuated, trapped or bound are
    /// free. Mean Look lasts if the user leaves by Baton Pass (<paramref name="keepTrapped"/>).
    /// </summary>
    private static void ReleaseHolds(ref Battle b, int pos, bool keepTrapped)
    {
        int nPos = b.NPos();
        for (int q = 0; q < nPos; q++)
        {
            if (q == pos) continue;
            ref Mon m = ref b.At(q);
            if ((m.Volatile & Vol.Attract) != 0 && HeldBy(in m, Vol2.AttractedBy, pos))
                m.Volatile &= ~Vol.Attract;
            if (!keepTrapped && (m.Volatile & Vol.Trapped) != 0 && HeldBy(in m, Vol2.TrappedBy, pos))
                m.Volatile &= ~Vol.Trapped;
            if (m.BindCtr > 0 && HeldBy(in m, Vol2.BoundBy, pos))
                m.BindCtr = 0;
            if ((m.Vol2 & Vol2.LockOn) != 0 && b.Spots[q].LockOnTarget == pos)
            {
                // A Lock-On aimed at it is lost, or starts anew for the one that Baton Pass brings in.
                m.LockOnCtr = keepTrapped ? (byte)2 : (byte)0;
                if (!keepTrapped) m.Vol2 &= ~Vol2.LockOn;
            }
            b.Spots[q].CopiedFrom[pos] = 0;
            if ((q & 1) != (pos & 1)) b.Spots[q].Copied = 0;
        }
        b.Spots[pos] = default;
    }

    private const ushort Castform = 351;

    /// <summary>
    /// Castform's Forecast: Fire in sun, Water in rain, Ice in hail, Normal otherwise (sand, fog, no
    /// weather, or Cloud Nine on the field).
    /// </summary>
    public static void UpdateForecast(ref Battle b, SimTables t)
    {
        bool haveWeather = false;
        byte w = WeatherCode.None;
        int nPos = b.NPos();
        for (int p = 0; p < nPos; p++)
        {
            ref Mon m = ref b.At(p);
            if (!m.Alive() || m.Species != Castform || Ability(t, in m) != AbilityEffect.Forecast)
                continue;
            if (!haveWeather)
            {
                w = WeatherNow(ref b, t);
                haveWeather = true;
            }
            byte ty = w switch
            {
                WeatherCode.Sun => TypeId.Fire,
                WeatherCode.Rain => TypeId.Water,
                WeatherCode.Hail => TypeId.Ice,
                _ => TypeId.Normal,
            };
            if (m.Types[0] != ty || m.Types[1] != TypeId.None)
            {
                var types = new U8X2();
                types[0] = ty;
                types[1] = TypeId.None;
                SetTypes(ref m, types);
            }
        }
    }

    /// <summary>
    /// Trace: copy the ability of a random foe whose ability can be copied (not Trace, Multitype or
    /// Forecast). Fails while no foe qualifies, and tries again later.
    /// </summary>
    private static void TryTrace(ref Battle b, SimTables t, int pos)
    {
        (I32X2 foes, int nf) = b.Foes(pos);
        var cands = new I32X2();
        int n = 0;
        for (int i = 0; i < nf; i++)
        {
            int f = foes[i];
            ref Mon m = ref b.At(f);
            if (m.Alive()
                && Ability(t, in m) is not (AbilityEffect.Trace or AbilityEffect.Multitype or AbilityEffect.Forecast))
            {
                cands[n] = f;
                n += 1;
            }
        }
        if (n == 0)
            return;
        int chosen = cands[(int)RandBelow(ref b, (uint)n)];
        ushort ab = b.At(chosen).Ability;
        ref Mon me = ref b.At(pos);
        SetAbility(ref me, ab);
        me.Vol3 |= Vol3.TraceDone;
    }

    public static bool CanSwitch(ref Battle b, SimTables t, int pos)
    {
        ref Side s = ref b.Sides[pos & 1];
        ref Mon mon = ref b.At(pos);
        if (!s.HasBench())
            return false;
        if (!mon.Alive())
            return true;
        if (Item(t, in mon) == ItemEffect.ShedShell)
            return true;
        if ((mon.Volatile & (Vol.Trapped | Vol.Ingrain)) != 0 || mon.BindCtr > 0)
            return false;
        (I32X2 foes, int nf) = b.Foes(pos);
        for (int i = 0; i < nf; i++)
        {
            ref Mon foe = ref b.At(foes[i]);
            if (foe.Alive())
            {
                switch (Ability(t, in foe))
                {
                    // Gen 4: Pokémon with Shadow Tag don't hold each other.
                    case AbilityEffect.ShadowTag when Ability(t, in mon) != AbilityEffect.ShadowTag:
                        return false;
                    case AbilityEffect.ArenaTrap when Damage.IsGrounded(t, in mon):
                        return false;
                    case AbilityEffect.MagnetPull when mon.HasType(TypeId.Steel):
                        return false;
                }
            }
        }
        return true;
    }

    public static uint EffectiveSpeed(ref Battle b, SimTables t, int pos)
    {
        ref Mon mon = ref b.At(pos);
        AbilityRec ab = t.AbilityOf(in mon);
        (uint n, uint d) = Damage.StageMult(Damage.StageFor(ab.Effect, mon.Stages[Stage.Spe]));
        uint s = (uint)mon.Stats[Stage.Spe] * n / d;
        bool quickFeet = false;
        switch (ab.Effect)
        {
            case AbilityEffect.SpeedInWeather when WeatherNow(ref b, t) == ab.Arg:
                s *= 2;
                break;
            case AbilityEffect.QuickFeet when mon.Status != StatusCode.None:
                s = s * 3 / 2;
                quickFeet = true;
                break;
            case AbilityEffect.SlowStart when mon.SlowStartCtr is > 0 and < 6:
                s /= 2;
                break;
            case AbilityEffect.Unburden
                when mon.ItemConsumed is 1 or 2 && (mon.Volatile & Vol.CameInWithoutItem) == 0:
                s *= 2;
                break;
        }
        if (mon.HasItem())
        {
            ItemRec it = t.Held(in mon);
            switch (it.Effect)
            {
                case ItemEffect.Choice when it.Arg == (byte)Stage.Spe:
                    s = s * 3 / 2;
                    break;
                case ItemEffect.IronBall:
                case ItemEffect.MachoBrace:
                    s /= 2;
                    break;
                case ItemEffect.SpeciesSpe2 when it.SpeciesOk(mon.Species):
                    s *= 2;
                    break;
            }
        }
        if (mon.Status == StatusCode.Par && !quickFeet)
            s /= 4;
        if (b.Sides[pos & 1].Tailwind > 0)
            s *= 2;
        return Math.Max(s, 1u);
    }

    /// <summary>
    /// Base power and type of a move slot used on <paramref name="tgt"/> after dynamic-power effects.
    /// </summary>
    public static (uint, byte) EffectivePower(ref Battle b, SimTables t, int pos, int tgt, int slot)
    {
        ref Mon mon = ref b.At(pos);
        ref readonly MoveRec rec = ref t.Moves[mon.Moves[slot]];
        (uint p, byte ty) = PowerOf(ref b, t, pos, tgt, in rec, mon.MovePower[slot], mon.MoveType[slot]);
        if (rec.Effect == MoveEffect.TrumpCard)
        {
            // Before the move: its PP once this use is paid for.
            return (TrumpCardPower((byte)Math.Max(mon.Pp[slot] - 1, 0)), ty);
        }
        return (p, ty);
    }

    /// <summary>Trump Card's power from the PP left after paying for the use.</summary>
    private static uint TrumpCardPower(byte pp) => pp switch
    {
        0 => 200u,
        1 => 80u,
        2 => 60u,
        3 => 50u,
        _ => 40u,
    };

    /// <summary>Present (gen 4): the roll that heals the target instead of hurting it.</summary>
    private const uint PresentHeal = uint.MaxValue;

    /// <summary>
    /// Magnitude / Present: the power rolled for one use of the move (once for all its targets). 0: not
    /// rolled (another move, or expected mode, which uses the mean from <see cref="PowerOf"/>);
    /// <see cref="PresentHeal"/>: Present heals.
    /// </summary>
    private static uint RollPower(ref Battle b, in MoveRec rec)
    {
        if (Expected(ref b))
            return 0;
        switch (rec.Effect)
        {
            case MoveEffect.Magnitude:
                return b.Below(100) switch
                {
                    <= 4 => 10u,
                    <= 14 => 30u,
                    <= 34 => 50u,
                    <= 64 => 70u,
                    <= 84 => 90u,
                    <= 94 => 110u,
                    _ => 150u,
                };
            case MoveEffect.Present:
                return b.Below(10) switch
                {
                    <= 1 => PresentHeal,
                    <= 5 => 40u,
                    <= 8 => 80u,
                    _ => 120u,
                };
            default:
                return 0;
        }
    }

    /// <summary>
    /// Power and type of <paramref name="rec"/> used by <paramref name="pos"/> on <paramref name="tgt"/>,
    /// from its base power and type (the move slot's, or the move's own for a called move).
    /// </summary>
    public static (uint, byte) PowerOf(
        ref Battle b, SimTables t, int pos, int tgt, in MoveRec rec, uint @base, byte baseTy)
    {
        ref Mon mon = ref b.At(pos);
        ref Mon foe = ref b.At(tgt);
        uint p = @base;
        byte ty = baseTy;
        // What depends on the Pokémon itself, also when another move calls the move.
        switch (rec.Id)
        {
            case MoveIds.Return:
                p = Math.Max((uint)mon.Happiness * 10 / 25, 1u);
                break;
            case MoveIds.Frustration:
                p = Math.Max((255u - mon.Happiness) * 10 / 25, 1u);
                break;
            case MoveIds.HiddenPower:
                (p, ty) = (mon.HiddenPower, mon.HiddenType);
                break;
            case MoveIds.Judgment:
                ty = t.Held(in mon).PlateType;
                break;
        }
        switch (rec.Effect)
        {
            case MoveEffect.Flail:
            {
                // The game measures the HP in 64ths.
                uint x = mon.MaxHp == 0 ? 64u : (uint)mon.Hp * 64 / mon.MaxHp;
                p = x switch
                {
                    <= 1 => 200u,
                    <= 5 => 150u,
                    <= 12 => 100u,
                    <= 21 => 80u,
                    <= 42 => 40u,
                    _ => 20u,
                };
                break;
            }
            case MoveEffect.Eruption:
                p = Math.Max(150 * (uint)mon.Hp / Math.Max(mon.MaxHp, (ushort)1), 1u);
                break;
            case MoveEffect.Brine:
                if ((uint)foe.Hp * 2 <= foe.MaxHp)
                    p *= 2;
                break;
            case MoveEffect.Facade:
                if (mon.Status is StatusCode.Brn or StatusCode.Psn or StatusCode.Tox or StatusCode.Par)
                    p *= 2;
                break;
            case MoveEffect.Payback:
                // Gen 4: also on a Pokémon that came in this turn.
                if (b.Done(tgt))
                    p *= 2;
                break;
            case MoveEffect.Pursuit:
                if ((foe.Vol2 & Vol2.Leaving) != 0)
                    p *= 2;
                break;
            case MoveEffect.Stomp:
                if ((foe.Vol2 & Vol2.Minimized) != 0)
                    p *= 2;
                break;
            case MoveEffect.StatusSlap:
                if (foe.Status == rec.Status && (foe.Volatile & Vol.Substitute) == 0)
                    p *= 2;
                break;
            case MoveEffect.Rollout:
                if (LockedInto(t, in mon, MoveEffect.Rollout))
                    p <<= 5 - mon.LockCtr;
                if ((mon.Vol2 & Vol2.Curled) != 0)
                    p *= 2;
                break;
            case MoveEffect.FuryCutter:
                p <<= Math.Min(mon.FuryCutterCtr, (byte)4);
                break;
            // The average of its three hits (10, 20, 30).
            case MoveEffect.TripleKick:
                p *= 2;
                break;
            case MoveEffect.Avalanche:
                // Only if this target hurt the user.
                if (b.Spots[pos].PhysFrom[tgt] != 0 || b.Spots[pos].SpecFrom[tgt] != 0)
                    p *= 2;
                break;
            case MoveEffect.Assurance:
                // However the target lost HP this turn.
                if ((foe.Vol3 & Vol3.LostHp) != 0)
                    p *= 2;
                break;
            case MoveEffect.Punishment:
            {
                int positive = 0;
                for (int i = 0; i < Stage.Count; i++)
                    positive += Math.Max(foe.Stages[i], (sbyte)0);
                p = Math.Min(60 + 20 * (uint)positive, 200u);
                break;
            }
            case MoveEffect.GyroBall:
            {
                uint us = EffectiveSpeed(ref b, t, pos);
                uint fs = EffectiveSpeed(ref b, t, tgt);
                p = Math.Min(25 * fs / us + 1, 150u);
                break;
            }
            case MoveEffect.WeatherBall:
            {
                byte w = WeatherNow(ref b, t);
                switch (w)
                {
                    case WeatherCode.Sun:
                        ty = TypeId.Fire;
                        break;
                    case WeatherCode.Rain:
                        ty = TypeId.Water;
                        break;
                    case WeatherCode.Sand:
                        ty = TypeId.Rock;
                        break;
                    case WeatherCode.Hail:
                        ty = TypeId.Ice;
                        break;
                }
                // Fog doubles the power too but leaves it Normal.
                if (w != WeatherCode.None)
                    p *= 2;
                break;
            }
            case MoveEffect.WringOut:
                p = 1 + 120 * (uint)foe.Hp / Math.Max(foe.MaxHp, (ushort)1);
                break;
            case MoveEffect.Struggle:
                p = 50;
                ty = TypeId.Unknown;
                break;
            case MoveEffect.SpitUp:
                p = 100 * (uint)mon.Stockpile;
                break;
            case MoveEffect.Fling:
                p = t.Usable(in mon).Fling;
                break;
            case MoveEffect.WeightPower:
                p = t.Weight(foe.Species) switch
                {
                    >= 2000 => 120u,
                    >= 1000 => 100u,
                    >= 500 => 80u,
                    >= 250 => 60u,
                    >= 100 => 40u,
                    _ => 20u,
                };
                break;
            // Random power: the mean here (for planning and expected mode); `RollPower` rolls the real
            // power for each use.
            case MoveEffect.Magnitude:
                p = 71;
                break;
            case MoveEffect.Present:
                p = 52;
                break;
            // In a move: the PP left in the slot the user chose (that of the calling move for a called
            // Trump Card).
            case MoveEffect.TrumpCard:
                p = TrumpCardPower(mon.LastMove < 4 ? mon.Pp[mon.LastMove] : (byte)5);
                break;
            case MoveEffect.BeatUp:
                p = 10;
                ty = TypeId.Unknown;
                break;
            case MoveEffect.NaturalGift:
            {
                ItemRec it = t.Usable(in mon);
                (p, ty) = (it.GiftPower, it.GiftType);
                break;
            }
        }
        if (StrongOnHidden(in foe, in rec)) p *= 2;
        // Normalize (gen 4): every move is Normal, Hidden Power and Weather Ball included.
        if (Ability(t, in mon) == AbilityEffect.Normalize && rec.Effect != MoveEffect.Struggle)
            ty = TypeId.Normal;
        return (p, ty);
    }

    /// <summary>
    /// The move has twice the power on a Pokémon underground, underwater or in the air, where it reaches it.
    /// </summary>
    private static bool StrongOnHidden(in Mon foe, in MoveRec rec)
    {
        uint hidden = (rec.Has(MoveFlag.HitsUnderground) ? Vol.Underground : 0u)
                      | (rec.Has(MoveFlag.HitsUnderwater) ? Vol.Underwater : 0u)
                      | (rec.Has(MoveFlag.DoublesOnFlying) ? Vol.InAir : 0u);
        return (foe.Volatile & hidden) != 0;
    }

    /// <summary>A living Pokémon other than <paramref name="pos"/> has yet to act this turn.</summary>
    private static bool StillToMove(ref Battle b, int pos)
    {
        for (int q = 0; q < b.NPos(); q++)
            if (q != pos && b.At(q).Alive() && !b.Done(q))
                return true;
        return false;
    }

    /// <summary>
    /// Whether an attack of <paramref name="pos"/> on <paramref name="foe"/> is bound to fail, whatever
    /// its accuracy: Dream Eater on a Pokémon that is awake, Last Resort too early, Natural Gift without
    /// a berry, Feint on a Pokémon that isn't protecting itself.
    /// </summary>
    public static bool MoveFails(ref Battle b, SimTables t, int pos, int foe, in MoveRec rec)
    {
        switch (rec.Effect)
        {
            case MoveEffect.DreamEater:
                ref Mon target = ref b.At(foe);
                return target.Status != StatusCode.Slp || (target.Volatile & Vol.Substitute) != 0;
            case MoveEffect.LastResort:
                return !LastResortReady(t, in b.At(pos));
            case MoveEffect.NaturalGift:
                return t.Usable(in b.At(pos)).GiftPower == 0;
            case MoveEffect.Feint:
                return (b.At(foe).Volatile & Vol.Protect) == 0;
            default:
                return false;
        }
    }

    /// <summary>
    /// Whether an attack of type <paramref name="ty"/> by <paramref name="pos"/> does nothing to
    /// <paramref name="foe"/> because of its ability (Levitate aside, which counts as a type immunity).
    /// </summary>
    public static bool AbilityStops(ref Battle b, SimTables t, int pos, int foe, in MoveRec rec, byte ty)
    {
        ref Mon attacker = ref b.At(pos);
        ref Mon defender = ref b.At(foe);
        if (Ability(t, in attacker) == AbilityEffect.MoldBreaker) return false;
        AbilityRec ab = t.AbilityOf(in defender);
        return ab.Effect switch
        {
            AbilityEffect.Soundproof => rec.Has(MoveFlag.Sound),
            AbilityEffect.Sturdy => rec.Effect == MoveEffect.Ohko,
            // The game takes Fire Fang for a move that only gets ready, so it goes through.
            AbilityEffect.WonderGuard => rec.Effect != MoveEffect.Struggle
                                         && !(rec.Effect == MoveEffect.Fang && rec.Type == TypeId.Fire)
                                         && ty != TypeId.Unknown
                                         && Damage.TypeEffectiveness(ref b, t, ty, in attacker, in defender) <= 100,
            _ => AbsorbsMove(t, in defender, in rec, ty),
        };
    }

    /// <summary>
    /// An ability that takes moves of type <paramref name="ty"/> for itself: Volt Absorb, Water Absorb,
    /// Dry Skin, Motor Drive, Flash Fire.
    /// </summary>
    private static bool AbsorbsType(AbilityRec ab, byte ty) => ab.Effect switch
    {
        AbilityEffect.TypeAbsorbHeal or AbilityEffect.TypeAbsorbBoost => ab.Arg == ty,
        AbilityEffect.DrySkin => ty == TypeId.Water,
        AbilityEffect.FlashFire => ty == TypeId.Fire,
        _ => false,
    };

    /// <summary>
    /// Whether the ability of <paramref name="m"/> takes this move for itself: Water moves only if they do
    /// damage, Fire moves (Will-O-Wisp too) not while it is frozen.
    /// </summary>
    internal static bool AbsorbsMove(SimTables t, in Mon m, in MoveRec rec, byte ty)
    {
        AbilityRec ab = t.AbilityOf(in m);
        if (!AbsorbsType(ab, ty)) return false;
        return ty switch
        {
            TypeId.Water => rec.IsDamaging(),
            TypeId.Fire => m.Status != StatusCode.Frz
                           && (rec.IsDamaging() || (rec.Effect == MoveEffect.Status && rec.Status == StatusCode.Brn)),
            _ => true,
        };
    }

    /// <summary>
    /// The damage of a move that doesn't use the damage formula, as far as it can be told beforehand
    /// (Psywave: its mean); null for any other move.
    /// </summary>
    internal static uint? SetDamage(in MoveRec rec, in Mon attacker, in Mon defender) => rec.Effect switch
    {
        MoveEffect.FixedDamage => (uint)Math.Max(rec.Arg, (short)1),
        MoveEffect.LevelDamage or MoveEffect.Psywave => attacker.Level,
        MoveEffect.SuperFang => Math.Max((uint)defender.Hp / 2, 1u),
        MoveEffect.Endeavor => defender.Hp > attacker.Hp ? (uint)(defender.Hp - attacker.Hp) : 0u,
        MoveEffect.Ohko => attacker.Level < defender.Level ? 0u : defender.Hp,
        _ => null,
    };

    /// <summary>Its Choice item, if it still holds it, keeps it from using <paramref name="slot"/>.</summary>
    public static bool ChoiceLocked(SimTables t, in Mon m, int slot) =>
        m.ChoiceLock != 0xFF && m.ChoiceLock != slot && Item(t, in m) == ItemEffect.Choice;

    /// <summary>It knows Last Resort and another move, and has used all others since coming in.</summary>
    private static bool LastResortReady(SimTables t, in Mon m)
    {
        int known = 0;
        for (int s = 0; s < m.NMoves; s++)
        {
            if (t.Moves[m.Moves[s]].Effect == MoveEffect.LastResort)
                known += 1;
            else if ((m.UsedMoves & (1 << s)) == 0)
                return false;
        }
        return known > 0 && known < m.NMoves;
    }

    /// <summary>It is locked into a move with <paramref name="effect"/> (Outrage, Rollout, Uproar, …).</summary>
    private static bool LockedInto(SimTables t, in Mon m, MoveEffect effect) =>
        m.Alive() && m.LockId != 0 && t.Moves[LockedMove(in m)].Effect == effect;

    /// <summary>The move (index) a Pokémon is held to; see <see cref="Mon.LockId"/>.</summary>
    private static int LockedMove(in Mon m) => m.LockId - 1;

    /// <summary>
    /// What was holding a Pokémon to its move is over: the second turn of a two-turn move, Bide, Rollout,
    /// and Fury Cutter's count. An Outrage or Uproar ends by itself at the end of the turn.
    /// </summary>
    private static void Unlock(SimTables t, ref Mon m)
    {
        m.Volatile &= ~(Vol.Charging | Vol.SemiInvuln);
        m.BideCtr = 0;
        m.FuryCutterCtr = 0;
        if (m.LockId == 0 || t.Moves[LockedMove(in m)].Effect is MoveEffect.Rampage or MoveEffect.Uproar) return;
        m.LockId = 0;
        m.LockCtr = 0;
    }

    /// <summary>Some Pokémon on the field is making an Uproar: nobody can sleep.</summary>
    private static bool Uproar(ref Battle b, SimTables t)
    {
        int nPos = b.NPos();
        for (int p = 0; p < nPos; p++)
            if (LockedInto(t, in b.At(p), MoveEffect.Uproar))
                return true;
        return false;
    }

    /// <param name="user">
    /// The Pokémon whose move does this: its Mold Breaker ignores the target's ability.
    /// </param>
    private static bool ApplyStages(
        ref Battle b, SimTables t, int pos, in Stages7 deltas, bool fromFoe, int? user = null)
    {
        bool mist = b.Sides[pos & 1].Mist > 0;
        ref Mon mon = ref b.At(pos);
        if (!mon.Alive())
            return false;
        AbilityEffect ab = user is { } u ? MetAbility(t, in b.At(u), in mon) : Ability(t, in mon);
        bool changed = false;
        for (int i = 0; i < 7; i++)
        {
            sbyte d = deltas[i];
            if (d == 0)
                continue;
            if (d < 0 && fromFoe)
            {
                if (mist || (mon.Volatile & Vol.Substitute) != 0)
                    continue;
                if (ab == AbilityEffect.ClearBody)
                    continue;
                if (ab == AbilityEffect.HyperCutter && i == Stage.Atk)
                    continue;
                if (ab == AbilityEffect.KeenEye && i == Stage.Acc)
                    continue;
            }
            sbyte before = mon.Stages[i];
            mon.Stages[i] = (sbyte)Math.Clamp(before + d, -6, 6);
            if (mon.Stages[i] != before)
                changed = true;
        }
        if (changed) WhiteHerb(ref b, t, pos);
        return changed;
    }

    /// <summary>
    /// Try to give the Pokémon at <paramref name="pos"/> a status; <paramref name="source"/> is the position
    /// it comes from. Returns whether it got it.
    /// </summary>
    private static bool TryStatus(ref Battle b, SimTables t, int pos, byte st, StatusBy by, int source)
    {
        ref Mon mon = ref b.At(pos);
        if (!mon.Alive() || mon.Status != StatusCode.None) return false;
        // A move's status on its own user isn't stopped by these.
        bool own = by == StatusBy.Move && source == pos;
        if (b.Sides[pos & 1].Safeguard > 0 && !own && by is StatusBy.Move or StatusBy.Item or StatusBy.Spikes)
            return false;
        if ((mon.Volatile & Vol.Substitute) != 0 && !own && by is StatusBy.Move or StatusBy.Spikes) return false;
        AbilityRec ab = t.AbilityOf(in mon);
        bool sun = WeatherNow(ref b, t) == WeatherCode.Sun;
        switch (st)
        {
            case StatusCode.Brn when mon.HasType(TypeId.Fire):
            case StatusCode.Psn or StatusCode.Tox when mon.HasType(TypeId.Poison) || mon.HasType(TypeId.Steel):
            case StatusCode.Frz when mon.HasType(TypeId.Ice) || sun:
            case StatusCode.Slp when ab.Effect != AbilityEffect.Soundproof && Uproar(ref b, t):
                return false;
        }
        bool ignored = by == StatusBy.Move && !own && Ability(t, in b.At(source)) == AbilityEffect.MoldBreaker;
        if (!ignored && (Forbids(ab, st) || (ab.Effect == AbilityEffect.LeafGuard && sun))) return false;
        mon.Status = st;
        mon.ToxicCtr = 0;
        // The turn it wakes counts too, so this is 1-4 turns lost.
        if (st == StatusCode.Slp) mon.StatusCtr = Expected(ref b) ? (byte)3 : (byte)(2 + b.Below(4));
        if (st is StatusCode.Slp or StatusCode.Frz) Unlock(t, ref mon);
        if (ab.Effect == AbilityEffect.Synchronize
            && !own
            && by is StatusBy.Move or StatusBy.Ability
            && st is StatusCode.Brn or StatusCode.Par or StatusCode.Psn or StatusCode.Tox)
        {
            byte passed = st == StatusCode.Tox ? StatusCode.Psn : st;
            TryStatus(ref b, t, source, passed, StatusBy.Synchronize, pos);
        }
        EatCureBerry(ref b, t, pos);
        return true;
    }

    /// <summary>The ability keeps its owner from having status <paramref name="st"/>.</summary>
    private static bool Forbids(AbilityRec ab, byte st) =>
        ab.Effect == AbilityEffect.StatusImmune
        && (ab.Arg == st || (ab.Arg == StatusCode.Psn && st == StatusCode.Tox));

    /// <summary>
    /// What a cure berry does for a Pokémon that eats it: cures the status it is for (Pecha Berry: bad
    /// poison too), Lum Berry any status and confusion. Returns whether there was anything to cure.
    /// </summary>
    private static bool CureWith(ref Mon m, in ItemRec berry)
    {
        bool cured = false;
        if (m.Status != StatusCode.None
            && (berry.Arg == 0
                || berry.Arg == m.Status
                || (berry.Arg == StatusCode.Psn && m.Status == StatusCode.Tox)))
        {
            m.Status = StatusCode.None;
            m.StatusCtr = 0;
            m.ToxicCtr = 0;
            m.Volatile &= ~Vol.Nightmare;
            cured = true;
        }
        if (berry.Arg == 0 && (m.Volatile & Vol.Confused) != 0)
        {
            m.Volatile &= ~Vol.Confused;
            m.ConfuseCtr = 0;
            cured = true;
        }
        return cured;
    }

    /// <summary>The Pokémon eats the cure berry it holds if there is something for it to cure.</summary>
    private static void EatCureBerry(ref Battle b, SimTables t, int pos)
    {
        ref Mon m = ref b.At(pos);
        if (!m.Alive() || !m.HasItem()) return;
        ItemRec it = t.Held(in m);
        if (it.Effect == ItemEffect.CureBerry && CureWith(ref m, in it))
            UseUp(ref b, pos);
    }

    private static uint Heal(ref Battle b, int pos, uint amount)
    {
        ref Mon mon = ref b.At(pos);
        if (!mon.Alive())
            return 0;
        ushort before = mon.Hp;
        mon.Hp = (ushort)Math.Min(mon.Hp + amount, (uint)mon.MaxHp);
        return (uint)(mon.Hp - before);
    }

    /// <summary>
    /// Takes HP from the Pokémon at <paramref name="pos"/> by anything but an attack (see
    /// <see cref="Strike"/>). Returns the HP actually lost.
    /// </summary>
    private static uint DealDamage(ref Battle b, SimTables t, int pos, uint dmg)
    {
        ref Mon mon = ref b.At(pos);
        uint d = Math.Min(dmg, mon.Hp);
        mon.Hp -= (ushort)d;
        if (d > 0) mon.Vol3 |= Vol3.LostHp;
        return d;
    }

    private static uint IndirectDamage(ref Battle b, SimTables t, int pos, uint dmg)
    {
        ref Mon mon = ref b.At(pos);
        if (Ability(t, in mon) == AbilityEffect.MagicGuard)
            return 0;
        return DealDamage(ref b, t, pos, dmg);
    }

    private static void OnFaint(ref Battle b, int pos)
    {
        ref Mon mon = ref b.At(pos);
        if (mon.Hp == 0 && mon.Volatile != 0)
        {
            mon.Volatile = 0;
            mon.Stages = default;
        }
    }

    internal static void CheckFaints(ref Battle b)
    {
        int nPos = b.NPos();
        for (int s = 0; s < nPos; s++)
        {
            bool dead = !b.At(s).Alive();
            if (dead)
            {
                bool wasCredited = b.At(s).LockCtr == 0xFF;
                OnFaint(ref b, s);
                if (!wasCredited)
                {
                    ReleaseHolds(ref b, s, false);
                    b.At(s).LockId = 0;
                    b.At(s).LockCtr = 0xFF;
                    ref Side other = ref b.Sides[(s & 1) ^ 1];
                    other.Kos = (byte)Math.Min(other.Kos + 1, 255);
                }
            }
        }
    }

    /// <summary>
    /// Switch <paramref name="pos"/> to team index <paramref name="idx"/>, applying entry effects.
    /// </summary>
    public static void DoSwitch(ref Battle b, SimTables t, int pos, int idx, bool batonPass = false)
    {
        SwitchIn(ref b, t, pos, idx, batonPass);
        ApplyEntryEffects(ref b, t, pos);
        CheckAbilities(ref b, t);
    }

    /// <summary>
    /// Put team index <paramref name="idx"/> at <paramref name="pos"/>, without its entry effects. With
    /// <paramref name="batonPass"/> it takes over the stages and conditions Baton Pass hands on.
    /// </summary>
    public static void SwitchIn(ref Battle b, SimTables t, int pos, int idx, bool batonPass = false)
    {
        byte lockOnTarget = b.Spots[pos].LockOnTarget;
        ReleaseHolds(ref b, pos, batonPass);
        if (batonPass) b.Spots[pos].LockOnTarget = lockOnTarget;
        int slot = pos >> 1;
        bool gravity = b.Gravity > 0;
        ref Side s = ref b.Sides[pos & 1];
        int cur = s.Active[slot];
        Backup backup = s.Transform[slot];
        Mon passer = s.Mons[cur];
        {
            ref Mon old = ref s.Mons[cur];
            UndoChanges(ref old, in backup, t);
            old.Volatile = 0;
            old.Stages = default;
            old.ToxicCtr = 0;
            old.ChoiceLock = 0xFF;
            old.ConfuseCtr = 0;
            old.TauntCtr = 0;
            old.EncoreCtr = 0;
            old.DisableCtr = 0;
            old.ProtectCtr = 0;
            old.BindCtr = 0;
            old.PerishCtr = 0;
            old.YawnCtr = 0;
            old.MagnetCtr = 0;
            old.LockCtr = old.Alive() ? (byte)0 : (byte)0xFF;
            old.SubHp = 0;
            old.CritBonus = 0;
            old.LockId = 0;
            old.Dflags = 0;
            if (old.Alive() && t.AbilityOf(in old).Effect == AbilityEffect.NaturalCure)
            {
                old.Status = StatusCode.None;
                old.StatusCtr = 0;
            }
        }
        s.Active[slot] = (byte)idx;
        ref Mon newm = ref s.Mons[idx];
        newm.ChoiceLock = 0xFF;
        newm.Volatile = 0;
        newm.Dflags = 0;
        newm.Vol2 = gravity ? Vol2.Gravity : 0u;
        newm.Vol3 = 0;
        if (batonPass)
        {
            newm.Stages = passer.Stages;
            newm.Volatile = passer.Volatile
                            & (Vol.Substitute
                               | Vol.LeechSeed
                               | Vol.Confused
                               | Vol.FocusEnergy
                               | Vol.Ingrain
                               | Vol.AquaRing
                               | Vol.MagnetRise
                               | Vol.Cursed
                               | Vol.Trapped);
            newm.Vol2 |= passer.Vol2 & ((0b11u << Vol2.TrappedBy)
                                        | Vol2.LockOn | Vol2.PowerTrick | Vol2.MudSport | Vol2.WaterSport);
            newm.Vol3 |= passer.Vol3 & Vol3.AbilityOff;
            if ((newm.Vol2 & Vol2.PowerTrick) != 0)
                (newm.Stats[Stage.Atk], newm.Stats[Stage.Def]) = (newm.Stats[Stage.Def], newm.Stats[Stage.Atk]);
            newm.LockOnCtr = passer.LockOnCtr;
            newm.EmbargoCtr = passer.EmbargoCtr;
            newm.HealBlockCtr = passer.HealBlockCtr;
            newm.SubHp = passer.SubHp;
            newm.ConfuseCtr = passer.ConfuseCtr;
            newm.MagnetCtr = passer.MagnetCtr;
            newm.PerishCtr = passer.PerishCtr;
            // Who planted the Leech Seed.
            newm.Dflags = (byte)(passer.Dflags & Dflag.SeederSlot1);
        }
        newm.Volatile |= Vol.CameIn;
        // Slow Start lasts for the five turns after this one, and Truant acts on the first of them.
        newm.SlowStartCtr = b.InTurn ? (byte)6 : (byte)5;
        if (((b.Turn + (b.InTurn ? 1 : 0)) & 1) != 0) newm.Vol3 |= Vol3.TruantParity;
        if (newm.ItemConsumed is 1 or 2) newm.Volatile |= Vol.CameInWithoutItem;
    }

    /// <summary>
    /// The entry effects of Pokémon that come in at the same time (the leads, or both sides' replacements):
    /// the fastest first, so the slowest one's weather stays. A speed tie is random (in expected mode:
    /// the order given).
    /// </summary>
    public static void EnterTogether(ref Battle b, SimTables t, ReadOnlySpan<int> positions)
    {
        Span<(uint Speed, uint Tie, int Pos)> order = stackalloc (uint, uint, int)[MaxPos];
        int n = 0;
        bool tied = false;
        foreach (int pos in positions)
        {
            if (!b.At(pos).Alive()) continue;
            uint speed = EffectiveSpeed(ref b, t, pos);
            if (b.TrickRoom > 0) speed = uint.MaxValue - speed;
            for (int i = 0; i < n; i++) tied |= order[i].Speed == speed;
            order[n++] = (speed, 0, pos);
        }
        if (tied && !Expected(ref b))
        {
            for (int i = 0; i < n; i++) order[i].Tie = b.NextU32();
        }
        // Stable sort, highest first.
        for (int i = 1; i < n; i++)
        {
            for (int j = i; j > 0; j--)
            {
                bool before = order[j].Speed != order[j - 1].Speed
                    ? order[j].Speed > order[j - 1].Speed
                    : order[j].Tie > order[j - 1].Tie;
                if (!before) break;
                (order[j - 1], order[j]) = (order[j], order[j - 1]);
            }
        }
        for (int i = 0; i < n; i++)
            ApplyEntryEffects(ref b, t, order[i].Pos);
        CheckAbilities(ref b, t);
    }

    /// <summary>
    /// Undo what the battle changed about a Pokémon that leaves the field: Transform, Mimic, Power Trick,
    /// ability and type changes, Embargo, and the conditions that end on switching.
    /// </summary>
    private static void UndoChanges(ref Mon m, in Backup backup, SimTables t)
    {
        if ((m.Vol2 & Vol2.AbilityChanged) != 0)
            m.Ability = m.BaseAbility;
        if ((m.Vol2 & Vol2.TypesChanged) != 0)
            m.Types = m.BaseTypes;
        if ((m.Vol2 & Vol2.Transformed) != 0)
        {
            m.Species = backup.Species;
            m.Ability = backup.Ability;
            m.Types = backup.Types;
            m.Stats = backup.Stats;
            m.Moves = backup.Moves;
            m.MovePower = backup.MovePower;
            m.MoveType = backup.MoveType;
            m.Pp = backup.Pp;
            m.NMoves = backup.NMoves;
            m.HiddenType = backup.HiddenType;
            m.HiddenPower = backup.HiddenPower;
        }
        else if ((m.Vol2 & Vol2.PowerTrick) != 0)
        {
            ushort atk = m.Stats[Stage.Atk];
            m.Stats[Stage.Atk] = m.Stats[Stage.Def];
            m.Stats[Stage.Def] = atk;
        }
        if ((m.Vol2 & Vol2.Mimicked) != 0)
        {
            int k = m.MimicSlot;
            int mv = m.MimicMove;
            m.Moves[k] = m.MimicMove;
            m.MovePower[k] = t.Moves[mv].Power;
            m.MoveType[k] = t.Moves[mv].Type;
            m.Pp[k] = m.MimicPp;
        }
        m.Vol2 = 0;
        m.Vol3 = 0;
        m.FuryCutterCtr = 0;
        m.StockDef = 0;
        m.StockSpD = 0;
        m.HealBlockCtr = 0;
        m.EmbargoCtr = 0;
        m.LockOnCtr = 0;
        m.BideCtr = 0;
        m.BideDmg = 0;
        m.Stockpile = 0;
        m.MetronomeCtr = 0;
        m.LastMoveId = 0;
        m.UsedMoves = 0;
        m.ChargedCtr = 0;
        m.MetronomeMove = 0;
    }

    /// <summary>Hazards, a Healing Wish, and the berry of a Pokémon that comes in.</summary>
    private static void ApplyEntryEffects(ref Battle b, SimTables t, int pos)
    {
        // Hazards.
        byte sr, spikes, tspikes;
        {
            ref Side s = ref b.Sides[pos & 1];
            sr = s.StealthRock;
            spikes = s.Spikes;
            tspikes = s.ToxicSpikes;
        }
        Mon mon = b.At(pos);
        if (!mon.Alive())
            return;
        // Magic Guard: none of them touch it, not even to clear Toxic Spikes away.
        bool guarded = Ability(t, in mon) == AbilityEffect.MagicGuard;
        bool grounded = Damage.IsGrounded(t, in mon);
        if (tspikes > 0 && grounded && !guarded)
        {
            if (mon.HasType(TypeId.Poison))
                b.Sides[pos & 1].ToxicSpikes = 0;
            else
                TryStatus(ref b, t, pos, tspikes >= 2 ? StatusCode.Tox : StatusCode.Psn, StatusBy.Spikes, pos);
        }
        if (spikes > 0 && grounded)
        {
            uint div = spikes switch
            {
                1 => 8u,
                2 => 6u,
                _ => 4u,
            };
            IndirectDamage(ref b, t, pos, Math.Max((uint)mon.MaxHp / div, 1u));
        }
        if (sr > 0)
        {
            uint eff = 100u;
            for (int i = 0; i < 2; i++)
            {
                byte dt = mon.Types[i];
                if (dt != TypeId.None)
                    eff = eff * t.Effectiveness(b.Chart, TypeId.Rock, dt) / 10;
            }
            IndirectDamage(ref b, t, pos, Math.Max((uint)mon.MaxHp * eff / 800, 1u));
        }
        byte bits = (byte)((1 | 4) << (pos >> 1));
        byte wish = (byte)(b.Sides[pos & 1].HealingWish & bits);
        b.Sides[pos & 1].HealingWish &= (byte)~bits;
        if (wish != 0 && b.At(pos).Alive())
        {
            ref Mon m = ref b.At(pos);
            m.Hp = m.MaxHp;
            m.Status = StatusCode.None;
            m.StatusCtr = 0;
            m.ToxicCtr = 0;
            if ((wish & (4 << (pos >> 1))) != 0)
            {
                // Lunar Dance also restores all PP.
                for (int k = 0; k < m.NMoves; k++) m.Pp[k] = Math.Max(m.Pp[k], MaxPp(t, in m, k));
            }
        }
        EatCureBerry(ref b, t, pos);
        b.At(pos).Volatile |= Vol.FirstTurn;
    }

    /// <summary>
    /// What abilities do after every move and when a Pokémon comes in: they cure their owner of what they
    /// prevent, and the abilities that act on coming in do so, for all Pokémon on the field, the fastest
    /// first: Trace, then those that bring weather, Intimidate, and Download. Each acts once for a Pokémon
    /// that came in, also if it only got the ability later.
    /// </summary>
    private static void CheckAbilities(ref Battle b, SimTables t)
    {
        uint pending = 0;
        int nPos = b.NPos();
        for (int p = 0; p < nPos; p++)
        {
            ref Mon m = ref b.At(p);
            if (!m.Alive()) continue;
            CureByAbility(t, ref m);
            pending |= EntryFlag(t, in m) & ~m.Vol3;
        }
        if (pending != 0)
        {
            Span<int> order = stackalloc int[MaxPos];
            int n = SpeedOrder(ref b, t, order);
            for (uint flag = Vol3.TraceDone; flag >= Vol3.IntimidateDone; flag = NextEntry(flag))
            {
                for (int i = 0; i < n; i++)
                {
                    ref Mon m = ref b.At(order[i]);
                    if (m.Alive() && EntryFlag(t, in m) == flag && (m.Vol3 & flag) == 0)
                        EntryAbility(ref b, t, order[i], flag);
                }
            }
            for (int p = 0; p < nPos; p++)
                if (b.At(p).Alive())
                    CureByAbility(t, ref b.At(p));
        }
        UpdateForecast(ref b, t);
    }

    /// <summary>Trace, weather, Intimidate, Download, then 0.</summary>
    private static uint NextEntry(uint flag) => flag switch
    {
        Vol3.TraceDone => Vol3.WeatherDone,
        Vol3.WeatherDone => Vol3.IntimidateDone,
        Vol3.IntimidateDone => Vol3.DownloadDone,
        _ => 0,
    };

    /// <summary>The <see cref="Vol3"/> flag that says an ability has acted since its owner came in (0: none).</summary>
    private static uint EntryFlag(SimTables t, in Mon m) => Ability(t, in m) switch
    {
        AbilityEffect.Trace => HoldsGriseousOrb(t, in m) ? 0 : Vol3.TraceDone,
        AbilityEffect.WeatherSetter => Vol3.WeatherDone,
        AbilityEffect.Intimidate => Vol3.IntimidateDone,
        AbilityEffect.Download => Vol3.DownloadDone,
        _ => 0,
    };

    /// <summary>An ability that prevents a condition also ends it, if its owner got it by other means.</summary>
    private static void CureByAbility(SimTables t, ref Mon m)
    {
        AbilityRec ab = t.AbilityOf(in m);
        switch (ab.Effect)
        {
            case AbilityEffect.StatusImmune when m.Status != StatusCode.None && Forbids(ab, m.Status):
                m.Status = StatusCode.None;
                m.StatusCtr = 0;
                m.ToxicCtr = 0;
                m.Volatile &= ~Vol.Nightmare;
                break;
            case AbilityEffect.OwnTempo:
                m.Volatile &= ~Vol.Confused;
                m.ConfuseCtr = 0;
                break;
            case AbilityEffect.Oblivious:
                m.Volatile &= ~Vol.Attract;
                break;
        }
    }

    /// <summary>The ability of <paramref name="pos"/> that acts on coming in does so.</summary>
    private static void EntryAbility(ref Battle b, SimTables t, int pos, uint flag)
    {
        (I32X2 foes, int nf) = b.Foes(pos);
        if (flag == Vol3.TraceDone)
        {
            // Tries again later if there was nothing to copy.
            TryTrace(ref b, t, pos);
            return;
        }
        b.At(pos).Vol3 |= flag;
        switch (flag)
        {
            case Vol3.IntimidateDone:
            {
                var deltas = new Stages7();
                deltas[Stage.Atk] = -1;
                for (int i = 0; i < nf; i++)
                    ApplyStages(ref b, t, foes[i], in deltas, true);
                break;
            }
            case Vol3.WeatherDone:
                // Lasting, even if a move already started the same weather.
                b.Weather = t.AbilityOf(in b.At(pos)).Arg;
                b.WeatherCtr = 255;
                break;
            case Vol3.DownloadDone:
            {
                // The foes' defenses as they are now; one behind a Substitute doesn't count.
                uint def = 0u, spd = 0u;
                for (int i = 0; i < nf; i++)
                {
                    ref Mon m = ref b.At(foes[i]);
                    if (!m.Alive() || (m.Volatile & Vol.Substitute) != 0) continue;
                    (uint n, uint d) = Damage.StageMult(m.Stages[Stage.Def]);
                    def += m.Stats[Stage.Def] * n / d;
                    (n, d) = Damage.StageMult(m.Stages[Stage.SpD]);
                    spd += m.Stats[Stage.SpD] * n / d;
                }
                if (def + spd == 0) break;
                var deltas = new Stages7();
                deltas[def >= spd ? Stage.SpA : Stage.Atk] = 1;
                ApplyStages(ref b, t, pos, in deltas, false);
                break;
            }
        }
    }

    private static int MovePriority(SimTables t, ref Battle b, int pos, byte a)
    {
        if (Act.IsSwitch(a))
            return 100;
        if (a == Act.Recharge || a == Act.None)
            return 0;
        ref Mon mon = ref b.At(pos);
        if (a == Act.Struggle)
            return 0;
        ref readonly MoveRec rec = ref t.Moves[mon.Moves[a]];
        int p = rec.Priority * 10;
        // Stall / Lagging Tail move last within the bracket, a Custap Berry (see `Vol2.Custap`) first.
        if (Ability(t, in mon) == AbilityEffect.Stall || Item(t, in mon) == ItemEffect.LaggingTail)
            p -= 5;
        else if ((mon.Vol2 & Vol2.Custap) != 0)
            p += 5;
        return p;
    }

    private static bool CustapReady(SimTables t, in Mon m) =>
        Item(t, in m) == ItemEffect.CustapBerry && PinchHp(t, in m);

    /// <summary><paramref name="pos"/> uses a move this turn (not a switch or nothing).</summary>
    private static bool UsesMove(ref Battle b, in U8X4 acts, int pos)
    {
        byte a = acts[pos];
        return b.At(pos).Alive() && a != Act.None && !Act.IsSwitch(a);
    }

    /// <summary>Low enough HP for a pinch berry: ≤ 25%, or ≤ 50% with Gluttony.</summary>
    private static bool PinchHp(SimTables t, in Mon m)
    {
        uint quarter = Ability(t, in m) == AbilityEffect.Gluttony ? 2u : 4u;
        return (uint)m.Hp * quarter <= m.MaxHp;
    }

    private static int FirstMover(ref Battle b, SimTables t, U8X2 actions)
    {
        int p0 = MovePriority(t, ref b, 0, actions[0]);
        int p1 = MovePriority(t, ref b, 1, actions[1]);
        if (p0 != p1)
            return p0 > p1 ? 0 : 1;
        // Quick Claw.
        if (!Expected(ref b))
        {
            bool q0 = Item(t, in b.Sides[0].ActiveMon()) == ItemEffect.QuickClaw && b.Below(5) == 0;
            bool q1 = Item(t, in b.Sides[1].ActiveMon()) == ItemEffect.QuickClaw && b.Below(5) == 0;
            if (q0) b.At(0).Vol2 |= Vol2.QuickClaw;
            if (q1) b.At(1).Vol2 |= Vol2.QuickClaw;
            if (q0 != q1)
                return q0 ? 0 : 1;
        }
        uint s0 = EffectiveSpeed(ref b, t, 0);
        uint s1 = EffectiveSpeed(ref b, t, 1);
        if (s0 == s1)
            return Expected(ref b) ? b.TieBreak & 1 : (int)b.Below(2);
        int faster = s0 > s1 ? 0 : 1;
        return b.TrickRoom > 0 ? 1 - faster : faster;
    }

    /// <summary>
    /// Order in which positions act: in singles the classic two-way comparison, in doubles a sort by
    /// priority, Quick Claw, speed (reversed under Trick Room) and a random tie-break.
    /// </summary>
    private static (I32X4, int) TurnOrder(ref Battle b, SimTables t, in U8X4 acts)
    {
        var order = new I32X4();
        if (!b.IsDoubles())
        {
            var actions = new U8X2();
            actions[0] = acts[0];
            actions[1] = acts[1];
            int first = FirstMover(ref b, t, actions);
            order[0] = first;
            order[1] = 1 - first;
            order[2] = 2;
            order[3] = 3;
            return (order, 2);
        }
        // The sort key (priority, Quick Claw, speed, tie-break), one field per array.
        var keyPri = new I32X4();
        var keyClaw = new U32X4();
        var keySpe = new U32X4();
        var keyTie = new U32X4();
        for (int p = 0; p < MaxPos; p++)
        {
            int pri = MovePriority(t, ref b, p, acts[p]);
            bool alive = b.At(p).Alive();
            bool claw = !Expected(ref b)
                        && alive
                        && Item(t, in b.At(p)) == ItemEffect.QuickClaw
                        && b.Below(5) == 0;
            if (claw) b.At(p).Vol2 |= Vol2.QuickClaw;
            uint spe = alive ? EffectiveSpeed(ref b, t, p) : 0u;
            if (b.TrickRoom > 0)
                spe = uint.MaxValue - spe;
            uint tie;
            if (Expected(ref b))
                tie = (byte)(p & 1) == (b.TieBreak & 1) ? 1u : 0u;
            else
                tie = b.Below(1u << 16);
            keyPri[p] = pri;
            keyClaw[p] = claw ? 1u : 0u;
            keySpe[p] = spe;
            keyTie[p] = tie;
        }
        for (int i = 0; i < MaxPos; i++)
            order[i] = i;
        // Stable sort by descending key.
        for (int i = 1; i < MaxPos; i++)
        {
            for (int j = i; j > 0; j--)
            {
                int x = order[j - 1];
                int y = order[j];
                int cmp = keyPri[y].CompareTo(keyPri[x]);
                if (cmp == 0)
                    cmp = keyClaw[y].CompareTo(keyClaw[x]);
                if (cmp == 0)
                    cmp = keySpe[y].CompareTo(keySpe[x]);
                if (cmp == 0)
                    cmp = keyTie[y].CompareTo(keyTie[x]);
                if (cmp <= 0)
                    break;
                order[j - 1] = y;
                order[j] = x;
            }
        }
        return (order, MaxPos);
    }

    /// <summary>
    /// Execute one full singles turn (both actions + end of turn). Fainted Pokémon are not replaced here;
    /// see <see cref="NeedsReplacement"/>.
    /// </summary>
    public static void ExecuteTurn(ref Battle b, SimTables t, U8X2 actions, ISwitchChooser chooser)
    {
        Turn turn = Turn.Singles(actions[0], actions[1]);
        RunTurn(ref b, t, in turn, chooser);
    }

    /// <summary>
    /// The slot from which <paramref name="pos"/> can use Pursuit on a Pokémon that leaves now; −1 if it
    /// can't: it must have chosen Pursuit and not acted yet, and not be asleep, frozen or loafing.
    /// </summary>
    private static int PursuitSlot(ref Battle b, SimTables t, int pos, in U8X4 acts)
    {
        ref Mon m = ref b.At(pos);
        if (!m.Alive()
            || (b.Acted & (1 << pos)) != 0
            || m.Status is StatusCode.Slp or StatusCode.Frz
            || Loafs(ref b, t, in m)
            || Selected(ref b, t, pos, in acts) is not { } move
            || t.Moves[move].Effect != MoveEffect.Pursuit)
        {
            return -1;
        }
        for (int k = 0; k < m.NMoves; k++)
            if (m.Moves[k] == move)
                return m.Pp[k] > 0 ? k : -1;
        return -1;
    }

    /// <summary>
    /// The Pokémon at <paramref name="pos"/> is about to leave by switching or U-turn (not by Baton Pass):
    /// foes that chose Pursuit and haven't acted yet, whoever they aimed at, use it on the leaving Pokémon
    /// now. That is their action for the turn, and neither paralysis, confusion or infatuation, nor a miss
    /// or Protect stops it.
    /// </summary>
    private static void PursueLeaving(ref Battle b, SimTables t, int pos, in U8X4 acts)
    {
        (I32X2 foes, int n) = b.Foes(pos);
        for (int i = 0; i < n && b.At(pos).Alive(); i++)
        {
            int by = foes[i];
            int slot = PursuitSlot(ref b, t, by, in acts);
            if (slot < 0) continue;
            ref Mon m = ref b.At(by);
            int move = m.Moves[slot];
            ref readonly MoveRec rec = ref t.Moves[move];
            int cost = Ability(t, in b.At(pos)) == AbilityEffect.Pressure ? 2 : 1;
            m.Pp[slot] = (byte)Math.Max(m.Pp[slot] - cost, 0);
            m.LastMove = (byte)slot;
            m.LastMoveId = (ushort)(move + 1);
            m.ChoiceLock = Item(t, in m) == ItemEffect.Choice ? (byte)slot : (byte)0xFF;
            b.Acted |= (byte)(1 << by);
            b.At(pos).Vol2 |= Vol2.Leaving;
            bool bonded = (b.At(pos).Volatile & Vol.DestinyBond) != 0;
            var u = new Use { User = by, Slot = slot, Chosen = move, Cur = move, Target = pos };
            Attack(ref b, t, ref u, pos, in rec, 100);
            b.At(pos).Vol2 &= ~Vol2.Leaving;
            b.At(pos).Vol3 &= ~Vol3.HangsOn;
            if (bonded && !b.At(pos).Alive()) b.At(by).Hp = 0;
            AfterMoveItems(ref b, t, ref u);
            CheckBerries(ref b, t);
            CheckFaints(ref b);
        }
    }

    /// <summary>Execute one full turn of any format.</summary>
    public static void RunTurn(ref Battle b, SimTables t, in Turn turn, ISwitchChooser chooser)
    {
        int nPos = b.NPos();
        b.InTurn = true;
        b.Acted = 0;
        b.Sides[0].FollowMe = b.Sides[1].FollowMe = 0;
        for (int s = 0; s < nPos; s++)
        {
            ref Mon m = ref b.At(s);
            m.Volatile &= ~(Vol.HitThisTurn
                            | Vol.CameIn
                            | Vol.Endure
                            | Vol.Flinch);
            m.Vol3 &= ~Vol3.PerTurn;
            ref Spot spot = ref b.Spots[s];
            spot.PhysFrom = default;
            spot.SpecFrom = default;
            spot.LastDmg = 0;
            spot.LastDmgBy = spot.LastPhysBy = spot.LastSpecBy = 0;
            m.Dflags &= unchecked((byte)~Dflag.PerTurn);
            m.Vol2 &= ~(Vol2.Custap | Vol2.QuickClaw | Vol2.NoEffect);
        }
        // Custap Berry (gen 4): checked as the turn starts, and only when another Pokémon also uses a
        // move.
        for (int p = 0; p < nPos; p++)
        {
            if (!UsesMove(ref b, in turn.Acts, p) || !CustapReady(t, in b.At(p)))
                continue;
            bool another = false;
            for (int q = 0; q < nPos; q++)
            {
                if (q != p && UsesMove(ref b, in turn.Acts, q))
                {
                    another = true;
                    break;
                }
            }
            if (another)
                b.At(p).Vol2 |= Vol2.Custap;
        }
        (I32X4 order, int n) = TurnOrder(ref b, t, in turn.Acts);
        for (int i = 0; i < n; i++)
        {
            int pos = order[i];
            if (i > 0) b.Acted |= (byte)(1 << order[i - 1]);
            if (b.Outcome != Outcome.Ongoing)
                break;
            byte a = turn.Acts[pos];
            if (!b.At(pos).Alive() || a == Act.None)
                continue;
            // A Pokémon Roar dragged in didn't choose this action (the one it replaced did), and Pursuit may
            // already have struck a foe that was leaving.
            if ((b.Acted & (1 << pos)) != 0)
                continue;
            // The Custap Berry that lets it move first is eaten as it acts.
            if ((b.At(pos).Vol2 & Vol2.Custap) != 0)
            {
                bool custap = Item(t, in b.At(pos)) == ItemEffect.CustapBerry;
                b.At(pos).Vol2 &= ~Vol2.Custap;
                if (custap) UseUp(ref b, pos);
            }
            if (Act.IsSwitch(a))
            {
                int idx = Act.SwitchTarget(a);
                ref Side s = ref b.Sides[pos & 1];
                if (s.Mons[idx].Alive() && !s.IsActive(idx))
                {
                    // Gen 4: even if Pursuit knocks it out, the Pokémon chosen comes in right away.
                    PursueLeaving(ref b, t, pos, in turn.Acts);
                    DoSwitch(ref b, t, pos, idx);
                }
            }
            else
            {
                UseMove(ref b, t, pos, a, turn.Tgts[pos], in turn.Acts, chooser);
            }
            CheckBerries(ref b, t);
            CheckFaints(ref b);
            UpdateForecast(ref b, t);
            if (IsOver(ref b)) break;
        }
        if (!IsOver(ref b)) EndOfTurn(ref b, t);
        b.Acted = 0;
        // Protect is over now, not when the next turn starts: the AI judges the position in between.
        for (int p = 0; p < nPos; p++) b.At(p).Volatile &= ~(Vol.Protect | Vol.CameIn);
        CheckFaints(ref b);
        UpdateForecast(ref b, t);
        b.InTurn = false;
        b.Turn = (byte)Math.Min(b.Turn + 1, 255);
        UpdateOutcome(ref b);
    }

    /// <summary>A side has no Pokémon left: the battle ends there, in the middle of a turn too.</summary>
    private static bool IsOver(ref Battle b) => b.Sides[0].AliveCount() == 0 || b.Sides[1].AliveCount() == 0;

    public static void UpdateOutcome(ref Battle b)
    {
        byte blue = b.Sides[0].AliveCount();
        byte red = b.Sides[1].AliveCount();
        if (blue == 0 && red == 0)
            b.Outcome = Outcome.Draw;
        else if (red == 0)
            b.Outcome = Outcome.Blue;
        else if (blue == 0)
            b.Outcome = Outcome.Red;
        else if (b.TurnLimit != 0 && b.Turn >= b.TurnLimit)
            b.Outcome = Judge(ref b);
        else if (b.Turn >= TurnCap)
            b.Outcome = Outcome.Draw;
        else
            b.Outcome = Outcome.Ongoing;
    }

    /// <summary>
    /// The weather as it acts: none while a Pokémon with Cloud Nine or Air Lock is on the field (the
    /// weather itself stays and keeps counting down).
    /// </summary>
    public static byte WeatherNow(ref Battle b, SimTables t)
    {
        if (b.Weather == WeatherCode.None)
            return WeatherCode.None;
        int nPos = b.NPos();
        for (int p = 0; p < nPos; p++)
        {
            ref Mon m = ref b.At(p);
            if (m.Alive() && t.AbilityOf(in m).Effect == AbilityEffect.CloudNine)
                return WeatherCode.None;
        }
        return b.Weather;
    }

    /// <summary>
    /// PBR's judgement when the battle timer runs out: the side with more Pokémon left wins; with as
    /// many, the higher average share of HP left among them wins; otherwise a draw.
    /// </summary>
    public static byte Judge(ref Battle b)
    {
        (ulong bn, ulong bf) = JudgeScore(ref b, 0);
        (ulong rn, ulong rf) = JudgeScore(ref b, 1);
        if (bn > rn || (bn == rn && bf > rf))
            return Outcome.Blue;
        if (bn < rn || (bn == rn && bf < rf))
            return Outcome.Red;
        return Outcome.Draw;

        static (ulong, ulong) JudgeScore(ref Battle battle, int s)
        {
            ref Side side = ref battle.Sides[s];
            ulong n = 0;
            ulong frac = 0;
            for (int i = 0; i < side.N; i++)
            {
                ref Mon m = ref side.Mons[i];
                if (m.Alive())
                {
                    n += 1;
                    frac += (ulong)m.Hp * 1_000_000 / Math.Max(m.MaxHp, (ushort)1);
                }
            }
            return (n, frac);
        }
    }

    public static bool NeedsReplacement(ref Battle b, int pos) =>
        !b.At(pos).Alive() && b.Sides[pos & 1].HasBench();
}
