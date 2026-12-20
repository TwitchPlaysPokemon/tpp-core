using System;
using static TPP.Matchmaker.Sim.BattleConst;

namespace TPP.Matchmaker.Sim;

// Attacks: their hits, and what each hit sets off.
public static partial class Mechanics
{
    private const ushort Chatot = 441;

    /// <summary>
    /// An attack that reaches <paramref name="foe"/>, with all its hits. <paramref name="chance"/> is its
    /// chance to hit in expected mode, which scales the damage there. Returns false if it does nothing.
    /// </summary>
    private static bool Attack(ref Battle b, SimTables t, ref Use u, int foe, in MoveRec rec, uint chance)
    {
        int pos = u.User;
        bool isExpected = Expected(ref b);
        MoveEffect effect = rec.Effect;
        (uint power, byte ty) = u.Spent != 0
            ? (u.SpentPower, u.SpentType)
            : PowerOf(ref b, t, pos, foe, in rec, rec.Power, rec.Type);
        // Rolled for each target of its own.
        uint roll = RollPower(ref b, in rec);
        if (roll == PresentHeal)
        {
            // Whatever the target's type or ability, and through a Substitute.
            ref Mon d = ref b.At(foe);
            if (d.HealBlockCtr == 0) Heal(ref b, foe, Damage.Divide(d.MaxHp, 4));
            return true;
        }
        if (roll != 0) power = StrongOnHidden(in b.At(foe), in rec) ? roll * 2 : roll;
        bool moldBreaker = Ability(t, in b.At(pos)) == AbilityEffect.MoldBreaker;
        if (!moldBreaker && Absorbs(ref b, t, foe, in rec, ty)) return false;
        // Gen 4: even if the target is immune.
        if (effect == MoveEffect.BrickBreak)
        {
            b.Sides[foe & 1].Reflect = 0;
            b.Sides[foe & 1].LightScreen = 0;
        }
        if (AbilityStops(ref b, t, pos, foe, in rec, ty))
        {
            if (Ability(t, in b.At(foe)) == AbilityEffect.WonderGuard) b.At(pos).Vol2 |= Vol2.NoEffect;
            return false;
        }
        if (Damage.TypeEffectiveness(ref b, t, ty, in b.At(pos), in b.At(foe)) == 0)
        {
            b.At(pos).Vol2 |= Vol2.NoEffect;
            return false;
        }
        if (effect == MoveEffect.Ohko && b.At(foe).Level > b.At(pos).Level) return false;

        U8X6 members = default;
        uint hits;
        if (effect == MoveEffect.BeatUp)
        {
            (members, int n) = Damage.BeatUpMembers(ref b, pos);
            hits = (uint)n;
        }
        else
        {
            hits = MultiHitCount(ref b, t, pos, in rec);
        }
        bool landed = false;
        for (uint k = 0; k < hits; k++)
        {
            ref Mon attacker = ref b.At(pos);
            ref Mon defender = ref b.At(foe);
            if (k > 0)
            {
                // It stops when somebody faints, and one that hits in its sleep hits once.
                if (!defender.Alive() || !attacker.Alive() || attacker.Status == StatusCode.Slp) break;
                // Triple Kick checks its accuracy for every hit.
                if (effect == MoveEffect.TripleKick)
                {
                    uint acc = Damage.HitChance(ref b, t, pos, foe, in rec);
                    chance = chance * acc / 100;
                    if (!isExpected && acc < 100 && b.Below(100) >= acc) break;
                }
            }
            // Color Change may have changed the type since the last hit.
            uint eff = Damage.TypeEffectiveness(ref b, t, ty, in attacker, in defender);
            if (eff == 0) break;
            var hit = new Hit
            {
                Power = effect == MoveEffect.TripleKick ? power * (k + 1) / 2 : power,
                Type = ty,
                Category = rec.Category,
                Spread = IsSpread(ref b, foe, rec.Scope),
            };
            if (effect == MoveEffect.BeatUp)
            {
                ref Mon member = ref b.Sides[pos & 1].Mons[members[(int)k]];
                hit.BeatUpAtk = Math.Max(member.BaseAtk, (byte)1);
                hit.BeatUpLevel = member.Level;
            }
            uint cr = Damage.CritBlocked(t, in attacker, in defender) || b.Sides[foe & 1].LuckyChant > 0
                ? 0
                : Damage.CritRate48(Damage.CritStage(t, in attacker, in rec));
            uint dmg;
            if (SetDamage(in rec, in attacker, in defender) is { } set)
            {
                // 50%, 60%, … 150% of the level.
                dmg = effect == MoveEffect.Psywave && !isExpected
                    ? Math.Max(attacker.Level * (5 + b.Below(11)) / 10, 1u)
                    : set;
            }
            else if (effect is MoveEffect.Counter or MoveEffect.MirrorCoat or MoveEffect.MetalBurst)
            {
                ref Spot spot = ref b.Spots[pos];
                dmg = effect switch
                {
                    MoveEffect.Counter => (uint)spot.PhysFrom[spot.LastPhysBy - 1] * 2,
                    MoveEffect.MirrorCoat => (uint)spot.SpecFrom[spot.LastSpecBy - 1] * 2,
                    _ => (uint)spot.LastDmg * 15 / 10,
                };
            }
            else if (isExpected)
            {
                uint plain = Damage.CalcDamage(ref b, t, pos, foe, in rec, in hit);
                hit.Crit = true;
                uint crit = cr > 0 ? Damage.CalcDamage(ref b, t, pos, foe, in rec, in hit) : 0;
                hit.Crit = false;
                dmg = (plain * (48 - cr) + crit * cr) / 48;
            }
            else
            {
                hit.Crit = cr > 0 && b.Below(48) < cr;
                // Spit Up always does its most.
                hit.Roll = effect == MoveEffect.SpitUp ? 100 : 85 + b.Below(16);
                dmg = Damage.CalcDamage(ref b, t, pos, foe, in rec, in hit);
            }
            if (dmg == 0) break;
            if (isExpected) dmg = Math.Max(dmg * chance / 100, 1u);
            if (effect == MoveEffect.FalseSwipe && (defender.Volatile & Vol.Substitute) == 0)
            {
                dmg = Math.Min(dmg, (uint)defender.Hp - 1);
                if (dmg == 0)
                {
                    // It still hit: the Life Orb takes its toll.
                    landed = true;
                    u.TookHp = true;
                    break;
                }
            }
            // The berries that halve a hit of one type.
            ItemRec held = t.Held(in defender);
            bool halved = held.Effect == ItemEffect.ResistBerry
                          && held.Arg == ty
                          && (eff > 100 || held.Percent == 1)
                          && UsesFormula(in rec);
            uint dealt = Strike(ref b, t, ref u, foe, dmg, rec.Category, halved);
            landed = true;
            HitEffects(ref b, t, ref u, foe, in rec, in hit, dealt);
            AfterHit(ref b, t, ref u, foe, in rec, ty, eff, dealt);
        }
        if (landed && effect == MoveEffect.FuryCutter)
            b.At(pos).FuryCutterCtr = (byte)Math.Min(b.At(pos).FuryCutterCtr + 1, 5);
        return landed;
    }

    /// <summary>Its damage comes from the damage formula (the others ignore the type chart).</summary>
    private static bool UsesFormula(in MoveRec rec) => rec.Effect is not (MoveEffect.FixedDamage
        or MoveEffect.LevelDamage
        or MoveEffect.Psywave
        or MoveEffect.SuperFang
        or MoveEffect.Endeavor
        or MoveEffect.Ohko
        or MoveEffect.Counter
        or MoveEffect.MirrorCoat
        or MoveEffect.MetalBurst);

    /// <summary>
    /// A move for several Pokémon is weaker while it has more than one target: the target's partner stands
    /// too, or (Earthquake, Surf, …) two others do, the user among them.
    /// </summary>
    private static bool IsSpread(ref Battle b, int foe, byte scope)
    {
        if (!b.IsDoubles()) return false;
        if (scope == Scope.Foes) return b.At(foe ^ 2).Alive();
        if (scope != Scope.Adjacent) return false;
        int others = 0;
        for (int q = 0; q < MaxPos; q++)
            if (q != foe && b.At(q).Alive())
                others += 1;
        return others >= 2;
    }

    /// <summary>
    /// One hit for <paramref name="dmg"/>, on the Substitute if there is one, with what Counter, Bide and
    /// the Shell Bell will know of it: they don't notice that a berry halved it (<paramref name="halved"/>).
    /// Returns the HP the Pokémon lost.
    /// </summary>
    private static uint Strike(
        ref Battle b, SimTables t, ref Use u, int foe, uint dmg, byte category, bool halved)
    {
        ref Mon m = ref b.At(foe);
        ref Spot spot = ref b.Spots[foe];
        byte by = (byte)(u.User + 1);
        spot.BideBy = by;
        if ((m.Volatile & Vol.Substitute) != 0)
        {
            u.HitDmg = Math.Min(dmg, m.SubHp);
            m.SubHp -= (ushort)u.HitDmg;
            if (m.SubHp == 0) m.Volatile &= ~Vol.Substitute;
            u.SubHit |= 1 << foe;
            u.BellDmg += u.HitDmg;
            return 0;
        }
        bool endures = (m.Volatile & Vol.Endure) != 0;
        ItemEffect held = Item(t, in m);
        if (!endures)
        {
            // With a Focus Sash and full HP it hangs on through all hits of the move.
            if ((held == ItemEffect.FocusSash && m.Hp == m.MaxHp)
                || (held == ItemEffect.FocusBand && !Expected(ref b) && b.Below(10) == 0))
            {
                m.Vol3 |= Vol3.HangsOn;
            }
        }
        if (dmg >= m.Hp && (endures || (m.Vol3 & Vol3.HangsOn) != 0))
        {
            dmg = (uint)m.Hp - 1;
            if (!endures && held == ItemEffect.FocusSash) UseUp(ref b, foe);
        }
        ushort taken = (ushort)Math.Min(dmg, ushort.MaxValue);
        if (m.BideCtr > 0) m.BideDmg = (ushort)Math.Min(m.BideDmg + taken, ushort.MaxValue);
        if (category == Category.Physical)
        {
            spot.PhysFrom[u.User] = taken;
            spot.LastPhysBy = by;
        }
        else
        {
            spot.SpecFrom[u.User] = taken;
            spot.LastSpecBy = by;
        }
        spot.LastDmg = taken;
        spot.LastDmgBy = by;
        u.BellDmg += Math.Min(dmg, m.Hp);
        u.TookHp = true;
        if (halved)
        {
            dmg = Damage.Divide(dmg, 2);
            UseUp(ref b, foe);
        }
        uint lost = Math.Min(dmg, m.Hp);
        u.HitDmg = lost;
        m.Hp -= (ushort)lost;
        if (lost > 0)
        {
            m.Vol3 |= Vol3.LostHp;
            // Not for a hit a Substitute took: Focus Punch keeps its focus.
            m.Volatile |= Vol.HitThisTurn;
        }
        return lost;
    }

    /// <summary>The target flinches if it has yet to act.</summary>
    private static void Flinch(ref Battle b, SimTables t, int pos, int foe)
    {
        ref Mon m = ref b.At(foe);
        if (!b.Done(foe) && MetAbility(t, in b.At(pos), in m) != AbilityEffect.InnerFocus) m.Volatile |= Vol.Flinch;
    }

    /// <summary>
    /// What one hit sets off, in the game's order: Anger Point, the effects of the move, Rage, the target's
    /// ability, and the King's Rock. <paramref name="dealt"/> is the HP the target lost (0 if a Substitute
    /// took the hit).
    /// </summary>
    private static void HitEffects(
        ref Battle b, SimTables t, ref Use u, int foe, in MoveRec rec, in Hit hit, uint dealt)
    {
        int pos = u.User;
        ref Mon attacker = ref b.At(pos);
        ref Mon target = ref b.At(foe);
        AbilityEffect met = MetAbility(t, in attacker, in target);
        bool serene = Ability(t, in attacker) == AbilityEffect.SereneGrace;
        bool subHit = (u.SubHit & (1 << foe)) != 0;
        // Anger Point: a critical hit maxes its Attack, even one a Substitute took.
        if (hit.Crit && target.Alive() && Ability(t, in target) == AbilityEffect.AngerPoint)
            target.Stages[Stage.Atk] = 6;

        MoveEffects(ref b, t, ref u, foe, in rec, dealt, met);

        if (rec.SecChance > 0)
        {
            bool onUser = rec.SecTarget == EffectTarget.Self;
            // Effects on the user (Overheat, Meteor Mash, …) come even if the target fainted.
            bool open = onUser || (b.At(foe).Alive() && !subHit && met != AbilityEffect.ShieldDust);
            if (rec.Has(MoveFlag.ChatotOnly))
                open &= attacker.Species == Chatot && (attacker.Vol2 & Vol2.Transformed) == 0;
            if (open && b.Chance((uint)rec.SecChance * (serene ? 2u : 1u)))
                Secondary(ref b, t, pos, foe, in rec);
            if (rec.Effect == MoveEffect.Fang && open && b.Chance(serene ? 20u : 10u)) Flinch(ref b, t, pos, foe);
        }

        target = ref b.At(foe);
        if (dealt > 0 && target.Alive())
        {
            if ((target.Vol3 & Vol3.Raging) != 0 && foe != pos)
                ApplyStages(ref b, t, foe, EffectsStages(1, 0, 0, 0, 0, 0, 0), false);
            // Color Change: the damaged Pokémon takes the move's type.
            if (Ability(t, in target) == AbilityEffect.ColorChange
                && !subHit
                && rec.Power > 0
                && rec.Effect is not (MoveEffect.Struggle or MoveEffect.Pivot)
                && hit.Type != TypeId.Unknown
                && !target.HasType(hit.Type))
            {
                SetTypes(ref target, EffectsTypes(hit.Type, TypeId.None));
            }
        }
        if (dealt > 0 && !subHit && rec.Has(MoveFlag.Contact)) AnswerContact(ref b, t, pos, foe);
        if (dealt > 0
            && b.At(foe).Alive()
            && Item(t, in b.At(pos)) == ItemEffect.KingsRock
            && !rec.Has(MoveFlag.NoKingsRock)
            && met != AbilityEffect.ShieldDust
            && b.Chance(10))
        {
            Flinch(ref b, t, pos, foe);
        }
    }

    /// <summary>The effect a move has by chance.</summary>
    private static void Secondary(ref Battle b, SimTables t, int pos, int foe, in MoveRec rec)
    {
        int on = rec.SecTarget == EffectTarget.Self ? pos : foe;
        bool anyStage = false;
        for (int i = 0; i < Stage.Count; i++) anyStage |= rec.SecStages[i] != 0;
        if (anyStage) ApplyStages(ref b, t, on, in rec.SecStages, on == foe, pos);
        byte status = rec.SecStatus;
        if (rec.Effect == MoveEffect.TriAttack)
        {
            status = RandBelow(ref b, 3) switch
            {
                0 => StatusCode.Brn,
                1 => StatusCode.Par,
                _ => StatusCode.Frz,
            };
        }
        if (status != 0) TryStatus(ref b, t, on, status, StatusBy.Move, pos);
        if (rec.SecFlinch != 0 && on == foe) Flinch(ref b, t, pos, foe);
        if (rec.SecConfuse != 0) Confuse(ref b, t, on, pos);
    }

    /// <summary>
    /// What a move always does when it hits: draining, recoil, taking an item, binding, and so on.
    /// </summary>
    private static void MoveEffects(
        ref Battle b, SimTables t, ref Use u, int foe, in MoveRec rec, uint dealt, AbilityEffect met)
    {
        int pos = u.User;
        ref Mon attacker = ref b.At(pos);
        ref Mon target = ref b.At(foe);
        bool touched = dealt > 0 && (u.SubHit & (1 << foe)) == 0;
        // Draining and recoil count the damage a Substitute took.
        if (u.HitDmg > 0 && rec.Drain > 0)
        {
            uint amount = WithBigRoot(t, in attacker, Math.Max(u.HitDmg * rec.Drain / 100, 1u));
            // Gen 4: not for Dream Eater.
            if (Ability(t, in target) == AbilityEffect.LiquidOoze && rec.Effect != MoveEffect.DreamEater)
                IndirectDamage(ref b, t, pos, amount);
            else if (attacker.HealBlockCtr == 0)
                Heal(ref b, pos, amount);
        }
        if (u.HitDmg > 0 && rec.Recoil > 0 && Ability(t, in attacker) != AbilityEffect.RockHead)
            IndirectDamage(ref b, t, pos, Damage.Divide(u.HitDmg, rec.Recoil));
        switch (rec.Effect)
        {
            case MoveEffect.Struggle:
                DealDamage(ref b, t, pos, Damage.Divide(attacker.MaxHp, 4));
                break;
            case MoveEffect.Recharge:
                attacker.Volatile |= Vol.Recharge;
                break;
            case MoveEffect.StatusSlap when touched && target.Alive() && target.Status == rec.Status:
                Wake(ref target);
                break;
            case MoveEffect.Feint:
            case MoveEffect.TwoTurn when rec.Arg == Charge.ShadowForce:
                target.Volatile &= ~Vol.Protect;
                break;
            case MoveEffect.KnockOff when touched && met != AbilityEffect.StickyHold && CanLoseItem(t, in target):
                target.ItemConsumed = 1;
                target.ItemLost = 2;
                break;
            case MoveEffect.Pluck
                when touched
                     && met != AbilityEffect.StickyHold
                     && target.HasItem()
                     && t.Item(target.Item).Berry != 0
                     && (target.Vol2 & Vol2.Custap) == 0
                     && attacker.Alive():
            {
                ushort berry = target.Item;
                UseUp(ref b, foe);
                target.ItemLost = 1;
                if (Ability(t, in attacker) != AbilityEffect.Klutz && attacker.EmbargoCtr == 0)
                    EatBerry(ref b, t, pos, berry);
                break;
            }
            // The user must hold nothing, without having had its own item knocked off.
            case MoveEffect.Thief
                when touched
                     && met != AbilityEffect.StickyHold
                     && CanLoseItem(t, in target)
                     && attacker.Ability != t.Ids.Multitype
                     && !attacker.HasItem()
                     && attacker.ItemLost != 2
                     && attacker.Alive():
            {
                ushort item = target.Item;
                target.ItemConsumed = 1;
                target.ItemLost = 1;
                GiveItem(ref attacker, item);
                break;
            }
            case MoveEffect.Bind when touched && target.Alive() && target.BindCtr == 0:
                target.BindCtr = Item(t, in attacker) == ItemEffect.GripClaw
                    ? (byte)6
                    : (byte)(3 + (byte)RandBelow(ref b, 4));
                SetHolder(ref target, Vol2.BoundBy, pos);
                break;
            case MoveEffect.RapidSpin:
            {
                ref Side s = ref b.Sides[pos & 1];
                s.StealthRock = 0;
                s.Spikes = 0;
                s.ToxicSpikes = 0;
                attacker.Volatile &= ~Vol.LeechSeed;
                attacker.BindCtr = 0;
                break;
            }
            case MoveEffect.Fling when touched && target.Alive():
            {
                ItemRec it = t.Item(u.Spent);
                // Embargo keeps the target from eating or using what hits it.
                if (target.EmbargoCtr == 0 && it.Berry != 0) EatBerry(ref b, t, foe, u.Spent);
                if (target.EmbargoCtr == 0 && it.Effect == ItemEffect.WhiteHerb) Restore(ref target);
                if (target.EmbargoCtr == 0 && it.Effect == ItemEffect.MentalHerb) target.Volatile &= ~Vol.Attract;
                if (it.FlingEffect == 0 || met == AbilityEffect.ShieldDust) break;
                if (it.FlingEffect == ItemRec.FlingFlinch)
                    Flinch(ref b, t, pos, foe);
                else
                    TryStatus(ref b, t, foe, it.FlingEffect, StatusBy.Move, pos);
                break;
            }
        }
    }

    /// <summary>
    /// Its item can be knocked off or stolen: not from a Pokémon with Multitype, nor the Griseous Orb, nor an
    /// item that let its holder move first this turn.
    /// </summary>
    private static bool CanLoseItem(SimTables t, in Mon m) =>
        m.HasItem()
        && m.Ability != t.Ids.Multitype
        && !HoldsGriseousOrb(t, in m)
        && (m.Vol2 & (Vol2.Custap | Vol2.QuickClaw)) == 0;

    /// <summary>The Pokémon now holds <paramref name="item"/> (0: nothing).</summary>
    private static void GiveItem(ref Mon m, ushort item)
    {
        m.Item = item;
        // With Unburden, a Pokémon that gave its item away is faster too.
        m.ItemConsumed = item == 0 ? (byte)1 : (byte)0;
        m.ItemLost = 0;
        m.Volatile &= ~Vol.CameInWithoutItem;
    }

    /// <summary>
    /// After each hit: the berries of the user and the target that act on their HP, the target's items that
    /// answer a hit, thawing, and the items that cure a status or restore stats.
    /// </summary>
    private static void AfterHit(
        ref Battle b, SimTables t, ref Use u, int foe, in MoveRec rec, byte ty, uint eff, uint dealt)
    {
        int pos = u.User;
        CheckBerries(ref b, t, pos);
        CheckBerries(ref b, t, foe);
        ref Mon attacker = ref b.At(pos);
        ref Mon target = ref b.At(foe);
        if (dealt > 0 && (u.SubHit & (1 << foe)) == 0)
        {
            switch (Item(t, in target))
            {
                case ItemEffect.JabocaBerry when rec.Category == Category.Physical && attacker.Alive():
                case ItemEffect.RowapBerry when rec.Category == Category.Special && attacker.Alive():
                    if (Ability(t, in attacker) == AbilityEffect.MagicGuard) break;
                    UseUp(ref b, foe);
                    IndirectDamage(ref b, t, pos, Damage.Divide(attacker.MaxHp, 8));
                    break;
                // Heals 1/4 after a super-effective hit.
                case ItemEffect.EnigmaBerry when eff > 100 && target.Alive():
                    UseUp(ref b, foe);
                    Heal(ref b, foe, Damage.Divide(target.MaxHp, 4));
                    break;
                // Clings to an attacker that touched it and holds nothing.
                case ItemEffect.StickyBarb
                    when rec.Has(MoveFlag.Contact)
                         && attacker.Alive()
                         && !attacker.HasItem()
                         && attacker.ItemLost != 2:
                {
                    ushort barb = target.Item;
                    target.ItemConsumed = 1;
                    target.ItemLost = 1;
                    GiveItem(ref attacker, barb);
                    break;
                }
            }
            // A Fire move thaws the Pokémon it hits.
            if (ty == TypeId.Fire && target.Alive() && target.Status == StatusCode.Frz)
                target.Status = StatusCode.None;
        }
        for (int p = 0; p < b.NPos(); p++) CheckStatusItem(ref b, t, p);
    }

    /// <summary>HP that <paramref name="m"/> drains, or draws from its roots or ring: ×1.3 with Big Root.</summary>
    private static uint WithBigRoot(SimTables t, in Mon m, uint amount) =>
        Item(t, in m) == ItemEffect.BigRoot ? amount * 130 / 100 : amount;

    /// <summary>
    /// What the ability of <paramref name="foe"/> does to <paramref name="pos"/> for touching it with one hit.
    /// </summary>
    private static void AnswerContact(ref Battle b, SimTables t, int pos, int foe)
    {
        if (!b.At(pos).Alive()) return;
        AbilityRec ab = t.AbilityOf(in b.At(foe));
        uint maxHp = b.At(pos).MaxHp;
        switch (ab.Effect)
        {
            case AbilityEffect.ContactStatus:
                if (b.Chance(30)) TryStatus(ref b, t, pos, ab.Arg, StatusBy.Ability, foe);
                break;
            case AbilityEffect.EffectSpore:
                if (b.Chance(30))
                {
                    byte status = RandBelow(ref b, 3) switch
                    {
                        0 => StatusCode.Slp,
                        1 => StatusCode.Par,
                        _ => StatusCode.Psn,
                    };
                    TryStatus(ref b, t, pos, status, StatusBy.Ability, foe);
                }
                break;
            case AbilityEffect.RoughSkin:
                IndirectDamage(ref b, t, pos, Damage.Divide(maxHp, 8));
                break;
            case AbilityEffect.CuteCharm when b.At(foe).Alive():
                if (b.Chance(30)) TryAttract(ref b, t, pos, foe, false);
                break;
            case AbilityEffect.Aftermath when !b.At(foe).Alive() && !DampIn(ref b, t):
                IndirectDamage(ref b, t, pos, Damage.Divide(maxHp, 4));
                break;
        }
    }

    /// <summary>
    /// Whether the ability of <paramref name="foe"/> takes a move of type <paramref name="ty"/> for itself
    /// (<see cref="AbsorbsMove"/>), and what it gets out of it.
    /// </summary>
    private static bool Absorbs(ref Battle b, SimTables t, int foe, in MoveRec rec, byte ty)
    {
        ref Mon m = ref b.At(foe);
        if (!AbsorbsMove(t, in m, in rec, ty)) return false;
        AbilityRec ab = t.AbilityOf(in m);
        switch (ab.Effect)
        {
            case AbilityEffect.TypeAbsorbHeal or AbilityEffect.DrySkin:
                if (m.HealBlockCtr == 0) Heal(ref b, foe, Damage.Divide(m.MaxHp, 4));
                break;
            case AbilityEffect.TypeAbsorbBoost:
            {
                var d = new Stages7();
                d[ab.Arg2] = 1;
                ApplyStages(ref b, t, foe, in d, false);
                break;
            }
            case AbilityEffect.FlashFire:
                m.Volatile |= Vol.FlashFire;
                break;
        }
        return true;
    }

    /// <summary>
    /// Bide: store damage for two turns, then deal it back doubled to the last Pokémon that hit the user.
    /// It hits any type and never misses, but not through Protect or out of reach.
    /// </summary>
    private static void Bide(ref Battle b, SimTables t, ref Use u, in MoveRec rec)
    {
        int pos = u.User;
        ref Mon m = ref b.At(pos);
        if (m.BideCtr == 0)
        {
            m.BideCtr = 2;
            m.BideDmg = 0;
            LockTo(ref m, u.Cur, u.Slot);
            return;
        }
        m.BideCtr -= 1;
        if (m.BideCtr > 0) return;
        m.LockId = 0;
        uint dmg = 2 * (uint)m.BideDmg;
        m.BideDmg = 0;
        int foe = b.Spots[pos].BideBy - 1;
        if (foe < 0 || !b.At(foe).Alive()) foe = RandomFoe(ref b, pos);
        if (dmg == 0
            || foe < 0
            || (b.At(foe).Volatile & Vol.Protect) != 0
            || (OutOfReach(in b.At(foe), in rec) && !SureHit(ref b, t, pos, foe)))
        {
            Missed(ref b, t, ref u, -1, in rec);
            return;
        }
        u.Landed = true;
        uint dealt = Strike(ref b, t, ref u, foe, dmg, rec.Category, false);
        var hit = new Hit { Type = TypeId.Unknown, Category = rec.Category };
        HitEffects(ref b, t, ref u, foe, in rec, in hit, dealt);
        AfterHit(ref b, t, ref u, foe, in rec, TypeId.Unknown, 100, dealt);
    }

    /// <summary>
    /// Future Sight / Doom Desire (gen 4): typeless damage (no critical hit, no same-type bonus, hits any
    /// type) worked out now, that lands at the end of the second turn after this one on whoever is in the
    /// target's place then. Fails while one is already on its way there.
    /// </summary>
    private static bool StartFutureSight(ref Battle b, SimTables t, int pos, int foe, int move)
    {
        ref readonly MoveRec rec = ref t.Moves[move];
        ref Side side = ref b.Sides[foe & 1];
        int slot = foe >> 1;
        if (side.FutureCtr[slot] > 0) return false;
        var hit = new Hit { Power = rec.Power, Type = TypeId.Unknown, Category = rec.Category };
        ulong dmg = Damage.Rolled(
            Damage.BaseDamage(ref b, t, pos, foe, in rec, in hit), Expected(ref b) ? 0 : 85 + b.Below(16));
        // Helping Hand counts here once more.
        if ((b.At(pos).Dflags & Dflag.HelpingHand) != 0) dmg = dmg * 15 / 10;
        side.FutureCtr[slot] = 3;
        side.FutureDmg[slot] = (ushort)Math.Min(dmg, ushort.MaxValue);
        side.FutureAcc[slot] = rec.Accuracy;
        side.FutureMove[slot] = (ushort)move;
        side.FutureBy[slot] = (byte)pos;
        return true;
    }

    /// <summary>
    /// End of turn: a Future Sight or Doom Desire whose time has come lands or misses, with the accuracy of
    /// whoever is in its user's place now.
    /// </summary>
    private static void LandFutureSight(ref Battle b, SimTables t, ReadOnlySpan<int> order)
    {
        foreach (int p in order)
        {
            ref Side side = ref b.Sides[p & 1];
            int slot = p >> 1;
            if (side.FutureCtr[slot] == 0) continue;
            side.FutureCtr[slot] -= 1;
            if (side.FutureCtr[slot] > 0) continue;
            uint dmg = side.FutureDmg[slot];
            side.FutureDmg[slot] = 0;
            if (!b.At(p).Alive() || dmg == 0) continue;
            ref readonly MoveRec rec = ref t.Moves[side.FutureMove[slot]];
            int by = side.FutureBy[slot];
            if (OutOfReach(in b.At(p), in rec) && !SureHit(ref b, t, by, p)) continue;
            uint acc = Damage.HitChance(ref b, t, by, p, in rec);
            if (Expected(ref b))
                dmg = Math.Max(dmg * acc / 100, 1u);
            else if (b.Below(100) >= acc)
                continue;
            // Endure is over by now; a Focus Sash still works.
            b.At(p).Volatile &= ~Vol.Endure;
            var u = new Use { User = by };
            uint dealt = Strike(ref b, t, ref u, p, dmg, rec.Category, false);
            ref Mon m = ref b.At(p);
            m.Vol3 &= ~Vol3.HangsOn;
            if (dealt > 0 && m.Alive() && (m.Vol3 & Vol3.Raging) != 0)
                ApplyStages(ref b, t, p, EffectsStages(1, 0, 0, 0, 0, 0, 0), false);
        }
    }
}
