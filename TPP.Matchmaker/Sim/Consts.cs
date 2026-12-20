namespace TPP.Matchmaker.Sim;

/// <summary>Type ids, in the order of the game's type list.</summary>
public static class TypeId
{
    public const byte Normal = 0, Fighting = 1, Flying = 2, Poison = 3, Ground = 4, Rock = 5, Bug = 6, Ghost = 7,
        Steel = 8, Unknown = 9, Fire = 10, Water = 11, Grass = 12, Electric = 13, Psychic = 14, Ice = 15,
        Dragon = 16, Dark = 17;

    /// <summary>No (second) type.</summary>
    public const byte None = 0xFF;
}

/// <summary>Non-volatile status codes.</summary>
public static class StatusCode
{
    public const byte None = 0, Brn = 1, Par = 2, Psn = 3, Tox = 4, Slp = 5, Frz = 6;
}

public static class WeatherCode
{
    public const byte None = 0, Sun = 1, Rain = 2, Sand = 3, Hail = 4;

    /// <summary>
    /// PBR's deep fog: moves are 60% as accurate. Only a starting weather; Defog and the weather moves
    /// and abilities clear it.
    /// </summary>
    public const byte Fog = 5;

    public static string Name(byte w) => w switch
    {
        Sun => "sun",
        Rain => "rain",
        Sand => "sand",
        Hail => "hail",
        Fog => "fog",
        _ => "none",
    };
}

/// <summary>Move categories.</summary>
public static class Category
{
    public const byte Physical = 0, Special = 1, Status = 2;
}

/// <summary>Stat stage indices.</summary>
public static class Stage
{
    public const int Atk = 0, Def = 1, SpA = 2, SpD = 3, Spe = 4, Acc = 5, Eva = 6;
    public const int Count = 7;
}

/// <summary>Move flag bits.</summary>
public static class MoveFlag
{
    public const uint Contact = 1 << 0;
    public const uint Sound = 1 << 1;
    public const uint HitsUnderground = 1 << 2;
    public const uint HitsFlying = 1 << 3;
    public const uint HitsUnderwater = 1 << 4;
    public const uint Punch = 1 << 5;
    public const uint ThawUser = 1 << 6;
    public const uint NeverMiss = 1 << 7;
    public const uint RecoilCrash = 1 << 8;
    public const uint Unimplemented = 1 << 9;
    public const uint BypassProtect = 1 << 10;
    public const uint SelfTarget = 1 << 11;
    public const uint IgnoreSub = 1 << 12;
    public const uint FirstTurnOnly = 1 << 13;
    /// <summary>Bounced back by Magic Coat.</summary>
    public const uint Reflectable = 1 << 14;
    /// <summary>Stolen by Snatch.</summary>
    public const uint Snatchable = 1 << 15;
    /// <summary>Can't be used under Heal Block.</summary>
    public const uint Heal = 1 << 16;
    /// <summary>Can't be used under Gravity.</summary>
    public const uint Gravity = 1 << 17;
    /// <summary>Never called by Metronome, Assist or Copycat, nor copied by Mimic.</summary>
    public const uint NoCall = 1 << 18;
    /// <summary>Never copied by Mirror Move.</summary>
    public const uint NoMirror = 1 << 19;
    /// <summary>Never used by Me First.</summary>
    public const uint NoMeFirst = 1 << 20;
    /// <summary>Never called by Sleep Talk (nor is any two-turn move).</summary>
    public const uint NoSleepTalk = 1 << 21;
    /// <summary>Works only while the user is asleep.</summary>
    public const uint AsleepOnly = 1 << 22;
    /// <summary>Double damage to a Pokémon up in the air (Fly, Bounce).</summary>
    public const uint DoublesOnFlying = 1 << 23;
    /// <summary>A King's Rock never makes the target flinch.</summary>
    public const uint NoKingsRock = 1 << 24;
    /// <summary>Its secondary effect works only for Chatot itself.</summary>
    public const uint ChatotOnly = 1 << 25;
}

/// <summary>Two-turn move kinds (<see cref="MoveRec.Arg"/> of a <see cref="MoveEffect.TwoTurn"/> move).</summary>
public static class Charge
{
    public const byte None = 0, Solar = 1, Fly = 2, Dig = 3, Dive = 4, Bounce = 5, SkyAttack = 6, SkullBash = 7,
        RazorWind = 8, ShadowForce = 9;
}

public static class Hazard
{
    public const byte StealthRock = 1, Spikes = 2, ToxicSpikes = 3;
}

public static class Screen
{
    public const byte Reflect = 1, LightScreen = 2;
}

/// <summary>Who a move's primary or secondary effect acts on.</summary>
public static class EffectTarget
{
    public const byte Self = 0, Foe = 1;
}

/// <summary>Gen 4 target class of a move (from <c>moves.json</c>), used in doubles.</summary>
public static class Scope
{
    /// <summary>One chosen Pokémon (<c>normal</c>, <c>any</c>, <c>adjacentFoe</c>).</summary>
    public const byte Single = 0;
    /// <summary>The user only.</summary>
    public const byte User = 1;
    /// <summary>Both foes (<c>allAdjacentFoes</c>).</summary>
    public const byte Foes = 2;
    /// <summary>Both foes and the ally (<c>allAdjacent</c>).</summary>
    public const byte Adjacent = 3;
    /// <summary>A random foe (<c>randomNormal</c>).</summary>
    public const byte RandomFoe = 4;
    /// <summary>The user's side: no target is chosen.</summary>
    public const byte Field = 5;
    /// <summary>The ally (<c>adjacentAlly</c>).</summary>
    public const byte Ally = 6;
    /// <summary>The user or its ally (<c>adjacentAllyOrSelf</c>).</summary>
    public const byte AllyOrSelf = 7;
    /// <summary>Whoever last damaged the user (Counter, Mirror Coat, Metal Burst).</summary>
    public const byte Scripted = 8;
    /// <summary>The whole field (<c>all</c>), and the foes' side: no target is chosen, but Pressure counts.</summary>
    public const byte Everywhere = 9, FoeSide = 10;

    public static byte FromName(string name) => name switch
    {
        "self" => User,
        "allAdjacentFoes" => Foes,
        "allAdjacent" => Adjacent,
        "randomNormal" => RandomFoe,
        "all" => Everywhere,
        "foeSide" => FoeSide,
        "allySide" or "allyTeam" => Field,
        "adjacentAlly" => Ally,
        "adjacentAllyOrSelf" => AllyOrSelf,
        "scripted" => Scripted,
        _ => Single,
    };

    /// <summary>Whether the user picks this move's target.</summary>
    public static bool NeedsTarget(byte scope) => scope == Single;
}

/// <summary>Moves (<see cref="MoveRec.Id"/>) with rules of their own.</summary>
public static class MoveIds
{
    public const ushort Return = 216, Frustration = 218, HiddenPower = 237, Judgment = 449;
}

/// <summary>Sizes and sentinels of the battle state, and position arithmetic.</summary>
public static class BattleConst
{
    public const int MaxTeam = 6;
    /// <summary>4 moves + up to 5 switches.</summary>
    public const int MaxActions = 4 + MaxTeam - 1;
    public const byte TurnCap = 200;
    /// <summary>Battle positions: <c>side | slot &lt;&lt; 1</c> (singles uses 0 and 1 only).</summary>
    public const int MaxPos = 4;
    /// <summary>"No target" / "no position".</summary>
    public const byte NoPos = 0xFF;

    public static int SideOf(int pos) => pos & 1;
    public static int SlotOf(int pos) => pos >> 1;
    public static int PosOf(int side, int slot) => side | (slot << 1);
}

/// <summary>Number of active Pokémon per side.</summary>
public static class Format
{
    public const byte Singles = 1, Doubles = 2;
}

/// <summary>Volatile flag bits (<see cref="Mon.Volatile"/>).</summary>
public static class Vol
{
    public const uint Confused = 1u << 0;
    public const uint Substitute = 1u << 1;
    public const uint LeechSeed = 1u << 2;
    public const uint Protect = 1u << 3;
    public const uint Flinch = 1u << 4;
    public const uint Charging = 1u << 5;
    public const uint Underground = 1u << 6;
    public const uint InAir = 1u << 7;
    public const uint Underwater = 1u << 8;
    public const uint Recharge = 1u << 9;
    public const uint Roosted = 1u << 10;
    public const uint FlashFire = 1u << 11;
    /// <summary>Held in by Mean Look, Block or Spider Web (a binding move: <see cref="Mon.BindCtr"/>).</summary>
    public const uint Trapped = 1u << 12;
    public const uint Cursed = 1u << 13;
    public const uint FocusEnergy = 1u << 14;
    public const uint Attract = 1u << 15;
    public const uint Ingrain = 1u << 16;
    public const uint AquaRing = 1u << 17;
    public const uint MagnetRise = 1u << 18;
    public const uint DestinyBond = 1u << 19;
    public const uint Endure = 1u << 20;
    public const uint HitThisTurn = 1u << 23;
    /// <summary>It came in without its item and has got none since: no Unburden.</summary>
    public const uint CameInWithoutItem = 1u << 25;
    public const uint ShadowForce = 1u << 26;
    public const uint Nightmare = 1u << 27;
    // Bits 21, 24 and 28 are free.
    public const uint Encore = 1u << 29;
    /// <summary>Set on entry, cleared when the Pokémon first uses a move (Fake Out window).</summary>
    public const uint FirstTurn = 1u << 30;
    /// <summary>Came in during this turn, rather than starting it on the field.</summary>
    public const uint CameIn = 1u << 31;
    public const uint SemiInvuln = Underground | InAir | Underwater | ShadowForce;
    /// <summary>Flags cleared when the Pokémon leaves the field.</summary>
    public const uint ClearOnSwitch = ~0u;
}

/// <summary>More volatile flag bits (<see cref="Mon.Vol2"/>), all cleared on switching out.</summary>
public static class Vol2
{
    /// <summary>Torment: can't use the same move twice in a row.</summary>
    public const uint Torment = 1u << 0;
    /// <summary>Foresight / Odor Sleuth: evasion ignored, Normal and Fighting hit Ghost.</summary>
    public const uint Identified = 1u << 1;
    /// <summary>Miracle Eye: evasion ignored, Psychic hits Dark.</summary>
    public const uint MiracleEye = 1u << 2;
    /// <summary>Magic Coat this turn.</summary>
    public const uint MagicCoat = 1u << 3;
    /// <summary>Snatch this turn.</summary>
    public const uint Snatch = 1u << 4;
    /// <summary>Grudge until the Pokémon moves again.</summary>
    public const uint Grudge = 1u << 5;
    /// <summary>Power Trick: Attack and Defense swapped.</summary>
    public const uint PowerTrick = 1u << 6;
    /// <summary>Mud Sport: Electric moves have half power while this Pokémon is in.</summary>
    public const uint MudSport = 1u << 7;
    /// <summary>Water Sport: Fire moves have half power while this Pokémon is in.</summary>
    public const uint WaterSport = 1u << 8;
    /// <summary>Imprison: foes can't use moves this Pokémon knows.</summary>
    public const uint Imprison = 1u << 9;
    /// <summary>Transformed (the side's <see cref="Side.Transform"/> backup holds the original).</summary>
    public const uint Transformed = 1u << 10;
    /// <summary>Grounded by Gravity.</summary>
    public const uint Gravity = 1u << 11;
    /// <summary>Lock-On / Mind Reader: this Pokémon's moves can't miss.</summary>
    public const uint LockOn = 1u << 12;
    /// <summary>The ability was changed (<see cref="Mon.BaseAbility"/> holds the Pokémon's own).</summary>
    public const uint AbilityChanged = 1u << 13;
    /// <summary>The types were changed (<see cref="Mon.BaseTypes"/> holds the Pokémon's own).</summary>
    public const uint TypesChanged = 1u << 14;
    /// <summary>Mimic replaced a move (<see cref="Mon.MimicSlot"/>, <see cref="Mon.MimicMove"/>, <see cref="Mon.MimicPp"/>).</summary>
    public const uint Mimicked = 1u << 15;
    /// <summary>Micle Berry eaten: the next move's accuracy ×1.2.</summary>
    public const uint Micle = 1u << 16;
    /// <summary>
    /// Custap Berry: in a pinch at the start of the turn, and the Pokémon and another one use a move:
    /// it moves first in its priority bracket and eats the berry.
    /// </summary>
    public const uint Custap = 1u << 17;
    // Bits 18, 19 and 28 are free.
    /// <summary>
    /// This turn's move had no effect on its target through a type immunity (ends an Outrage-style
    /// rampage).
    /// </summary>
    public const uint NoEffect = 1u << 20;
    /// <summary>
    /// Quick Claw let this Pokémon move first this turn: the claw can't be knocked off or stolen until
    /// the turn ends.
    /// </summary>
    public const uint QuickClaw = 1u << 21;
    /// <summary>
    /// Where the position that infatuated, trapped or bound this Pokémon is kept (2 bits each): the hold
    /// ends when that position's Pokémon leaves.
    /// </summary>
    public const int AttractedBy = 22, TrappedBy = 24, BoundBy = 26;
    /// <summary>On its way out (switching, U-turn) while a foe's Pursuit strikes it.</summary>
    public const uint Leaving = 1u << 29;
    /// <summary>Used Defense Curl since coming in: Rollout and Ice Ball do double damage.</summary>
    public const uint Curled = 1u << 30;
    /// <summary>Used Minimize since coming in: Stomp does double damage.</summary>
    public const uint Minimized = 1u << 31;
    /// <summary>Cleared at the end of every turn.</summary>
    public const uint PerTurn = MagicCoat | Snatch;
}

/// <summary>Even more volatile flag bits (<see cref="Mon.Vol3"/>), all cleared on switching out.</summary>
public static class Vol3
{
    /// <summary>Gastro Acid: the ability does nothing.</summary>
    public const uint AbilityOff = 1u << 0;
    /// <summary>
    /// Truant: which turns it loafs on. It loafs when this differs from the lowest bit of
    /// <see cref="Battle.Turn"/>.
    /// </summary>
    public const uint TruantParity = 1u << 1;
    /// <summary>
    /// It couldn't use its move this turn (flinching, full paralysis, infatuation, hurting itself, Disable,
    /// Taunt, Imprison, Gravity): an Outrage or Uproar ends.
    /// </summary>
    public const uint MoveFailed = 1u << 2;
    /// <summary>It lost HP this turn, to anything (Assurance).</summary>
    public const uint LostHp = 1u << 3;
    /// <summary>Its Focus Sash or Focus Band holds for the rest of this move.</summary>
    public const uint HangsOn = 1u << 4;
    /// <summary>Rage: each hit it takes raises its Attack.</summary>
    public const uint Raging = 1u << 5;
    /// <summary>Its Intimidate, Download, weather or Trace already took effect since it came in.</summary>
    public const uint IntimidateDone = 1u << 6, DownloadDone = 1u << 7, WeatherDone = 1u << 8, TraceDone = 1u << 9;
    /// <summary>Cleared at the start of every turn.</summary>
    public const uint PerTurn = MoveFailed | LostHp | HangsOn;
}

/// <summary>What gives a Pokémon a status, which decides what can stop it.</summary>
public enum StatusBy
{
    /// <summary>A move: Safeguard, a Substitute and abilities (but for Mold Breaker) stop it.</summary>
    Move,
    /// <summary>The ability of a Pokémon it touched: only abilities stop it.</summary>
    Ability,
    /// <summary>Synchronize: like <see cref="Ability"/>, and it isn't passed on again.</summary>
    Synchronize,
    /// <summary>Its own Toxic Orb or Flame Orb: Safeguard and abilities stop it.</summary>
    Item,
    /// <summary>Toxic Spikes: Safeguard, a Substitute and abilities stop it.</summary>
    Spikes,
    /// <summary>Yawn's sleep: only abilities stop it.</summary>
    Yawn,
}

/// <summary>Doubles-only per-Pokémon flags (<see cref="Mon.Dflags"/>).</summary>
public static class Dflag
{
    /// <summary>Helping Hand boosts this Pokémon's move this turn.</summary>
    public const byte HelpingHand = 1 << 0;
    /// <summary>Leech Seed was planted from the foe's slot 1 (else slot 0).</summary>
    public const byte SeederSlot1 = 1 << 2;
    /// <summary>Dragged in by Roar / Whirlwind this turn: doesn't act until next turn.</summary>
    public const byte DraggedIn = 1 << 3;
    /// <summary>Me First: this Pokémon's move this turn does 1.5× damage.</summary>
    public const byte MeFirst = 1 << 7;
    /// <summary>Cleared at the start of every turn.</summary>
    public const byte PerTurn = HelpingHand | DraggedIn | MeFirst;
}

/// <summary>Action encoding: 0..4 = move slot, 4..4+MaxTeam = switch to that team index.</summary>
public static class Act
{
    public const byte Move0 = 0;
    public const byte SwitchBase = 4;
    public const byte Struggle = 250;
    public const byte Recharge = 251;
    public const byte None = 255;

    public static bool IsSwitch(byte a) => a >= SwitchBase && a < SwitchBase + BattleConst.MaxTeam;
    public static int SwitchTarget(byte a) => a - SwitchBase;
    public static bool IsMove(byte a) => a < 4;
}

/// <summary>tpp's per-match switching setting.</summary>
public static class Switching
{
    /// <summary>Switch freely; the side picks every replacement.</summary>
    public const byte On = 0;
    /// <summary>
    /// No switching by choice; every replacement (faint, U-turn, Baton Pass) is the first living benched
    /// Pokémon in starting order.
    /// </summary>
    public const byte Off = 1;
    /// <summary>
    /// No switching by choice and fainted Pokémon are replaced in starting order, but the side picks who
    /// comes in after U-turn / Baton Pass.
    /// </summary>
    public const byte Special = 2;

    public static string Name(byte s) => s switch
    {
        Off => "off",
        Special => "special",
        _ => "on",
    };
}

public static class Outcome
{
    public const byte Ongoing = 0, Blue = 1, Red = 2, Draw = 3;
}

/// <summary>Simulation mode used for the policy's payoff evaluation vs real play.</summary>
public static class Mode
{
    /// <summary>Real stochastic play.</summary>
    public const byte Sampled = 0;
    /// <summary>Deterministic expectation (average rolls, accuracy-scaled damage).</summary>
    public const byte Expected = 1;
}
