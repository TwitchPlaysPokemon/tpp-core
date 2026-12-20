namespace TPP.Matchmaker.Sim;

// The numeric values are part of the simulator tables: keep the order.

/// <summary>What a move does beyond the numbers in <c>moves.json</c>.</summary>
public enum MoveEffect : byte
{
    /// <summary>Plain damage (default for damaging moves) or a no-op status move.</summary>
    Damage,
    /// <summary>Stat stage change (<c>target</c>, <c>stages</c>).</summary>
    Stages,
    /// <summary>Inflict a non-volatile status (<c>status</c>).</summary>
    Status,
    /// <summary>Confuse the target (optionally with <c>stages</c>, e.g. Swagger).</summary>
    Confuse,
    /// <summary>Heal <c>percent</c> of max HP.</summary>
    Heal,
    /// <summary>Synthesis / Moonlight / Morning Sun (weather dependent heal).</summary>
    WeatherHeal,
    Rest,
    Wish,
    Protect,
    Endure,
    Substitute,
    LeechSeed,
    Curse,
    Haze,
    Taunt,
    Encore,
    Disable,
    Yawn,
    Attract,
    /// <summary>Two-turn move; <c>charge</c> selects the semi-invulnerable state.</summary>
    TwoTurn,
    /// <summary>Hyper Beam style: must recharge next turn.</summary>
    Recharge,
    /// <summary>Set <c>weather</c>.</summary>
    Weather,
    /// <summary>Reflect / Light Screen (<c>screen</c>).</summary>
    Screen,
    Safeguard,
    Mist,
    Tailwind,
    TrickRoom,
    MagnetRise,
    /// <summary>Entry hazard (<c>hazard</c>).</summary>
    Hazard,
    RapidSpin,
    Defog,
    /// <summary>Explosion / Self-Destruct: user faints.</summary>
    Explode,
    Ohko,
    /// <summary>Fixed damage <c>arg</c>.</summary>
    FixedDamage,
    /// <summary>Seismic Toss / Night Shade.</summary>
    LevelDamage,
    SuperFang,
    PainSplit,
    Endeavor,
    Counter,
    MirrorCoat,
    MetalBurst,
    SuckerPunch,
    FocusPunch,
    /// <summary>U-turn: damage then switch.</summary>
    Pivot,
    /// <summary>Roar / Whirlwind.</summary>
    ForceSwitch,
    BatonPass,
    /// <summary><c>hits: [min, max]</c>.</summary>
    MultiHit,
    /// <summary>Flail / Reversal.</summary>
    Flail,
    /// <summary>Eruption / Water Spout.</summary>
    Eruption,
    Brine,
    Facade,
    Payback,
    Avalanche,
    Punishment,
    GyroBall,
    WeatherBall,
    WringOut,
    Assurance,
    KnockOff,
    Thief,
    BellyDrum,
    PsychUp,
    FocusEnergy,
    SleepTalk,
    Memento,
    HealBell,
    Refresh,
    PerishSong,
    DestinyBond,
    /// <summary>Binding move (Wrap, Fire Spin…): damage + trap 2–5 turns.</summary>
    Bind,
    MeanLook,
    Spite,
    Acupressure,
    /// <summary>Doubles: draws the foes' single-target moves to the user this turn.</summary>
    FollowMe,
    /// <summary>Doubles: the ally's move this turn has 1.5× power.</summary>
    HelpingHand,
    Struggle,
    /// <summary>Use a random move (not one the user knows or <c>no_call</c>).</summary>
    Metronome,
    /// <summary>Use a random move of a teammate's.</summary>
    Assist,
    Copycat,
    MirrorMove,
    MeFirst,
    NaturePower,
    Mimic,
    Sketch,
    Transform,
    Torment,
    Foresight,
    MiracleEye,
    LockOn,
    Gravity,
    HealBlock,
    Embargo,
    LuckyChant,
    GastroAcid,
    WorrySeed,
    RolePlay,
    SkillSwap,
    Trick,
    Recycle,
    Fling,
    PowerTrick,
    /// <summary>Power Swap (<c>arg</c> 0), Guard Swap (1), Heart Swap (2).</summary>
    StageSwap,
    PsychoShift,
    /// <summary>Healing Wish (<c>arg</c> 0), Lunar Dance (1).</summary>
    HealingWish,
    Grudge,
    Stockpile,
    Swallow,
    SpitUp,
    Conversion,
    Conversion2,
    Camouflage,
    Bide,
    Ingrain,
    AquaRing,
    /// <summary>Mud Sport (<c>arg</c> = Electric) / Water Sport (Fire).</summary>
    Sport,
    MagicCoat,
    Snatch,
    Imprison,
    Nightmare,
    /// <summary>Low Kick / Grass Knot: 20-120 power by the target's weight.</summary>
    WeightPower,
    /// <summary>Magnitude: random 10-150 power for each use.</summary>
    Magnitude,
    /// <summary>Present: 40 / 80 / 120 power, or heals the target 1/4.</summary>
    Present,
    /// <summary>Trump Card: 40-200 power by the PP left.</summary>
    TrumpCard,
    /// <summary>
    /// Beat Up (gen 4): one typeless hit per healthy team member, from its
    /// base Attack against the target's base Defense.
    /// </summary>
    BeatUp,
    /// <summary>Captivate: <c>stages</c> on a foe of the opposite gender.</summary>
    Captivate,
    /// <summary>
    /// Outrage / Thrash / Petal Dance: locks the user in for 2-3 uses, then
    /// confuses it.
    /// </summary>
    Rampage,
    /// <summary>Pluck / Bug Bite: the user eats the target's berry.</summary>
    Pluck,
    /// <summary>Solar Beam style charge is <c>TwoTurn</c>; this is for "effect not modelled".</summary>
    Unimplemented,
    /// <summary>Pursuit: strikes a foe that is leaving before it is gone, with double power.</summary>
    Pursuit,
    /// <summary>Dream Eater: fails unless the target sleeps (nor through a Substitute, gen 4).</summary>
    DreamEater,
    /// <summary>Future Sight / Doom Desire: typeless damage, worked out now, that lands two turns later.</summary>
    FutureSight,
    /// <summary>Last Resort: fails until the user has used all its other moves since coming in.</summary>
    LastResort,
    /// <summary>Natural Gift: uses up the held berry; fails without one.</summary>
    NaturalGift,
    /// <summary>Brick Break: removes the target's Reflect and Light Screen before it hits.</summary>
    BrickBreak,
    /// <summary>Rollout / Ice Ball: locks the user in for 5 uses, each twice as strong, until one misses.</summary>
    Rollout,
    /// <summary>Fury Cutter: twice as strong for each use in a row that hit, up to ×16.</summary>
    FuryCutter,
    /// <summary>Triple Kick: three hits of rising power, each with its own accuracy check.</summary>
    TripleKick,
    /// <summary>Uproar: locks the user in for 2-5 uses, during which nobody can sleep.</summary>
    Uproar,
    /// <summary>
    /// Smelling Salts / Wake-Up Slap: double power on a target with <c>status</c>, which it cures.
    /// </summary>
    StatusSlap,
    /// <summary>Ice / Fire / Thunder Fang: a separate 10% chance to make the target flinch.</summary>
    Fang,
    /// <summary>Psywave: 50-150% of the user's level as damage.</summary>
    Psywave,
    /// <summary>Tri Attack: its status is a burn, freezing or paralysis.</summary>
    TriAttack,
    /// <summary>Stomp: double power on a Pokémon that used Minimize.</summary>
    Stomp,
    /// <summary>Rage: until the user uses another move, each hit it takes raises its Attack.</summary>
    Rage,
    /// <summary>False Swipe: leaves the target at least 1 HP.</summary>
    FalseSwipe,
    /// <summary>Feint: hits only a Pokémon protecting itself, and lifts the protection.</summary>
    Feint,
}

/// <summary>What an ability does.</summary>
public enum AbilityEffect : byte
{
    None,
    GroundImmune,
    /// <summary>Immune to <c>type</c>, heals 25% (Water/Volt Absorb).</summary>
    TypeAbsorbHeal,
    /// <summary>Immune to <c>type</c>, boosts <c>stat</c> by 1 (Motor Drive, Storm Drain, Lightning Rod in gen 4 = just redirect; we treat as immune+boost only for Motor Drive).</summary>
    TypeAbsorbBoost,
    FlashFire,
    DrySkin,
    Intimidate,
    Sturdy,
    /// <summary>×2 speed in <c>weather</c>.</summary>
    SpeedInWeather,
    Technician,
    /// <summary>×1.5 <c>type</c> moves when HP ≤ 1/3.</summary>
    PinchBoost,
    ThickFat,
    NaturalCure,
    SereneGrace,
    SpeedBoost,
    Guts,
    QuickFeet,
    Adaptability,
    MoldBreaker,
    /// <summary>Sets <c>weather</c> on entry.</summary>
    WeatherSetter,
    MagicGuard,
    HugePower,
    ClearBody,
    HyperCutter,
    KeenEye,
    Pressure,
    Sniper,
    Hustle,
    SuperLuck,
    BattleArmor,
    /// <summary>Immune to <c>status</c>.</summary>
    StatusImmune,
    InnerFocus,
    RockHead,
    TintedLens,
    Filter,
    Scrappy,
    IronFist,
    Reckless,
    ShedSkin,
    Hydration,
    /// <summary>Evasion ×1.25 in <c>weather</c>.</summary>
    WeatherEvasion,
    CompoundEyes,
    NoGuard,
    /// <summary>Contact: 30% inflict <c>status</c> on attacker.</summary>
    ContactStatus,
    RoughSkin,
    Aftermath,
    Download,
    Truant,
    SlowStart,
    WonderGuard,
    Unburden,
    PoisonHeal,
    MarvelScale,
    SolarPower,
    Heatproof,
    LiquidOoze,
    EarlyBird,
    SkillLink,
    Stall,
    Klutz,
    ArenaTrap,
    ShadowTag,
    MagnetPull,
    Synchronize,
    Anticipation,
    IceBody,
    RainDish,
    Rivalry,
    Unaware,
    Simple,
    Soundproof,
    Damp,
    Static,
    Multitype,
    /// <summary>
    /// Doubles: draws single-target moves of <c>type</c> to this Pokémon (gen 4
    /// Lightning Rod / Storm Drain: redirect only, no immunity).
    /// </summary>
    Redirect,
    /// <summary>Special Attack ×1.5 while the ally has Minus.</summary>
    Plus,
    /// <summary>Special Attack ×1.5 while the ally has Plus.</summary>
    Minus,
    /// <summary>Can't be forced out by Roar / Whirlwind.</summary>
    SuctionCups,
    /// <summary>Pinch berries trigger at ≤ 50% HP instead of ≤ 25%.</summary>
    Gluttony,
    /// <summary>
    /// Cloud Nine / Air Lock: while a Pokémon with it is on the field,
    /// the weather (fog included) has no effect.
    /// </summary>
    CloudNine,
    /// <summary>Can't be infatuated, and Captivate fails on it.</summary>
    Oblivious,
    /// <summary>Can't be confused.</summary>
    OwnTempo,
    /// <summary>Contact: 30% to infatuate the attacker.</summary>
    CuteCharm,
    /// <summary>Its item can't be taken (Trick, Switcheroo, Thief, Covet, Knock Off).</summary>
    StickyHold,
    /// <summary>+1 Speed each time it flinches.</summary>
    Steadfast,
    /// <summary>Moves aimed at it are half as accurate while it's confused.</summary>
    TangledFeet,
    /// <summary>No status conditions (or Yawn) while the sun shines.</summary>
    LeafGuard,
    /// <summary>On entry copies a foe's ability.</summary>
    Trace,
    /// <summary>In sun, its side's Attack and Special Defense ×1.5.</summary>
    FlowerGift,
    /// <summary>Attack to +6 when a critical hit lands on it.</summary>
    AngerPoint,
    /// <summary>Becomes the type of each damaging move that hits it.</summary>
    ColorChange,
    /// <summary>The secondary effects of foes' moves don't affect it.</summary>
    ShieldDust,
    /// <summary>Castform: Fire in sun, Water in rain, Ice in hail.</summary>
    Forecast,
    /// <summary>Sleeping foes lose 1/8 of their HP each turn.</summary>
    BadDreams,
    /// <summary>All its moves are Normal type.</summary>
    Normalize,
    Unimplemented,
    /// <summary>Effect Spore: like <see cref="ContactStatus"/>, with sleep, paralysis or poison.</summary>
    EffectSpore,
}

/// <summary>What a held item does.</summary>
public enum ItemEffect : byte
{
    None,
    Leftovers,
    BlackSludge,
    FocusSash,
    FocusBand,
    LifeOrb,
    /// <summary>Choice Band/Specs/Scarf: <c>stat</c> ×1.5, locked into first move.</summary>
    Choice,
    SitrusBerry,
    /// <summary><c>stat</c> +1 at ≤ 25% HP (Salac, Petaya, Liechi, Ganlon, Apicot).</summary>
    PinchBerry,
    /// <summary>Cure any status (Lum) or the given <c>status</c> (Chesto, Cheri…).</summary>
    CureBerry,
    ToxicOrb,
    FlameOrb,
    IronBall,
    MachoBrace,
    LaggingTail,
    ExpertBelt,
    /// <summary><c>type</c> moves ×(100+percent)/100.</summary>
    TypeBoost,
    /// <summary>Extends <c>weather</c> to 8 turns.</summary>
    WeatherRock,
    LightClay,
    KingsRock,
    /// <summary>Crit stage +<c>percent</c> (1 or 2), optionally only for <c>species</c>.</summary>
    CritBoost,
    ZoomLens,
    WideLens,
    BrightPowder,
    QuickClaw,
    PowerHerb,
    WhiteHerb,
    /// <summary>Attack ×2 for <c>species</c> (Thick Club).</summary>
    SpeciesAtk2,
    /// <summary>Atk and SpA ×2 for <c>species</c> (Light Ball).</summary>
    SpeciesAtkSpa2,
    /// <summary>SpA and SpD ×1.5 for <c>species</c> (Soul Dew).</summary>
    SpeciesSoulDew,
    /// <summary>SpA ×2 for <c>species</c> (DeepSeaTooth).</summary>
    SpeciesSpa2,
    /// <summary>SpD ×2 for <c>species</c> (DeepSeaScale).</summary>
    SpeciesSpd2,
    ShedShell,
    BigRoot,
    /// <summary>Damages a physical (Jaboca) / special (Rowap) attacker by 1/8.</summary>
    JabocaBerry,
    RowapBerry,
    StarfBerry,
    CustapBerry,
    MetalPowder,
    /// <summary>Damage ×(1 + n/10) after n uses in a row of the same move (n ≤ 10).</summary>
    Metronome,
    /// <summary>
    /// Halves a super-effective hit of <c>type</c> (with <c>percent</c> 1: any hit of
    /// <c>type</c>, as Chilan does for Normal), then is eaten.
    /// </summary>
    ResistBerry,
    /// <summary>Heals <c>percent</c> HP at ≤ 50% (Oran 10, Berry Juice 20).</summary>
    FlatHealBerry,
    /// <summary>
    /// Heals 1/8 at ≤ 50%; confuses if the nature lowers <c>stat</c> (Figy, Wiki,
    /// Mago, Aguav, Iapapa).
    /// </summary>
    ConfuseBerry,
    /// <summary>Crit stage +2 at ≤ 25%.</summary>
    LansatBerry,
    /// <summary>Next move's accuracy ×1.2 at ≤ 25%.</summary>
    MicleBerry,
    /// <summary>Heals 1/4 after a super-effective hit.</summary>
    EnigmaBerry,
    /// <summary>Cures confusion.</summary>
    PersimBerry,
    /// <summary>Restores 10 PP to a move that runs out.</summary>
    LeppaBerry,
    /// <summary>Cures infatuation.</summary>
    MentalHerb,
    /// <summary>Infatuates whoever infatuates the holder.</summary>
    DestinyKnot,
    /// <summary>Binding moves last 5 turns.</summary>
    GripClaw,
    /// <summary>Heals 1/8 of the damage the holder deals.</summary>
    ShellBell,
    /// <summary>
    /// Hurts the holder 1/8 each turn; moves to a contact attacker with no
    /// item.
    /// </summary>
    StickyBarb,
    /// <summary>Physical (<c>stat</c> atk) or special (<c>stat</c> spa) moves ×(100+percent)/100.</summary>
    CategoryBoost,
    /// <summary>
    /// Dragon and <c>type</c> moves ×1.2 for <c>species</c> (Adamant, Lustrous and
    /// Griseous Orbs).
    /// </summary>
    OrbBoost,
    /// <summary>Speed ×2 for <c>species</c> (Quick Powder).</summary>
    SpeciesSpe2,
    Unimplemented,
}
