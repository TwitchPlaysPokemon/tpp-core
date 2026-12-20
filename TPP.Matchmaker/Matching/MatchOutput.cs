using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using TPP.Matchmaker.Data;
using TPP.Matchmaker.Sets;
using TPP.Matchmaker.Sim;

namespace TPP.Matchmaker.Matching;

/// <summary>
/// A finished match as JSON: the rules it was balanced under, the estimate, and each team member with
/// the exact pokecat-shaped instance pbrEngine can play.
/// </summary>
public static class MatchOutput
{
    private static JsonObject Named(int id, string? name) => new()
    {
        ["id"] = id,
        ["name"] = name,
        ["description"] = "",
    };

    private static JsonObject StatMap<T>(IReadOnlyList<T> values) where T : struct
    {
        var map = new JsonObject();
        for (int i = 0; i < StatCalc.StatNames.Length; i++) map[StatCalc.StatNames[i]] = JsonValue.Create(values[i]);
        return map;
    }

    private static JsonArray Strings(IEnumerable<string> values) =>
        new(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());

    /// <summary>
    /// An instantiated set in the exact mapping shape pokecat's <c>instantiate_pokeset</c> produces, so
    /// pbrEngine can consume it directly.
    /// </summary>
    public static JsonObject PokecatInstance(InstantiatedSet inst, PopulatedSet set, GameTables tables)
    {
        Species sp = set.Species;
        var species = new JsonObject
        {
            ["id"] = sp.Id,
            ["types"] = Strings(sp.Types),
            ["basestats"] = StatMap(sp.BaseStats.ToArray()),
            ["name"] = sp.Name,
            ["color"] = sp.Color,
        };
        if (sp.GenderRatios is { } ratios)
        {
            var genders = new JsonObject();
            if (ratios.M is { } m) genders["m"] = m;
            if (ratios.F is { } f) genders["f"] = f;
            species["gender_ratios"] = genders;
        }
        Ball ball = tables.Balls[inst.Ball];
        var moves = new JsonArray();
        foreach (MoveInstance m in inst.Moves)
        {
            MoveData d = tables.Moves[m.Move];
            moves.Add(new JsonObject
            {
                ["name_id"] = d.NameId,
                ["category"] = d.Category,
                ["id"] = d.Id,
                ["accuracy"] = d.Accuracy,
                ["name"] = d.Name,
                ["power"] = m.Power,
                ["pp"] = m.Pp,
                ["type"] = m.Type,
                ["target"] = d.Target,
                ["pp_ups"] = m.PpUps,
                ["displayname"] = m.DisplayName,
            });
        }
        return new JsonObject
        {
            ["species"] = species,
            ["setname"] = set.SetName,
            ["displayname"] = set.DisplayName,
            ["ingamename"] = set.IngameName,
            ["nature"] = new JsonObject
            {
                ["id"] = set.Nature.Id,
                ["name"] = set.Nature.Name,
                ["increased"] = set.Nature.Increased,
                ["decreased"] = set.Nature.Decreased,
            },
            ["ivs"] = StatMap(set.Ivs),
            ["evs"] = StatMap(set.Evs),
            ["stats"] = StatMap(set.Stats),
            ["ability"] = Named(inst.Ability, tables.AbilityName(inst.Ability)),
            ["item"] = Named(inst.Item, tables.ItemName(inst.Item)),
            ["ball"] = Named(ball.Id, ball.Name),
            ["moves"] = moves,
            ["gender"] = inst.Gender,
            ["level"] = set.Level,
            ["form"] = set.Form,
            ["shiny"] = set.Shiny,
            ["hidden"] = set.Hidden,
            ["biddable"] = set.Biddable,
            ["happiness"] = set.Happiness,
            ["rarity"] = set.Rarity,
            ["curr_hp"] = set.CurrHp,
            ["tags"] = Strings(set.Tags),
            ["status"] = new JsonObject
            {
                ["nonvolatile"] = new JsonObject
                {
                    ["slp"] = 0,
                    ["psn"] = false,
                    ["brn"] = false,
                    ["frz"] = false,
                    ["par"] = false,
                    ["tox"] = 0,
                },
                ["volatile"] = new JsonObject
                {
                    ["cnf"] = 0,
                    ["cur"] = false,
                    ["inf"] = false,
                    ["foc"] = false,
                    ["tau"] = false,
                    ["tor"] = false,
                },
            },
        };
    }

    /// <summary>A set and what was picked from its candidates, without a match around it.</summary>
    public static JsonObject Member(PopulatedSet set, InstantiatedSet inst, GameTables tables) => new()
    {
        ["key"] = set.Key,
        ["setname"] = set.SetName,
        ["species"] = set.Species.Id,
        ["displayname"] = set.DisplayName,
        ["rarity"] = set.Rarity,
        ["choices"] = new JsonObject
        {
            ["ability"] = tables.AbilityName(inst.Ability),
            ["item"] = tables.ItemName(inst.Item),
            ["ball"] = tables.Balls[inst.Ball].Name,
            ["gender"] = inst.Gender,
            ["moves"] = Strings(inst.Moves.Select(m => m.DisplayName)),
        },
        ["instance"] = PokecatInstance(inst, set, tables),
    };

    private static JsonObject AppliedJson(Applied a)
    {
        var o = new JsonObject();
        if (a.Species != null) o["species"] = a.Species;
        if (a.Form != null) o["form"] = a.Form;
        if (a.Shiny != null) o["shiny"] = a.Shiny;
        if (a.Ability != null) o["ability"] = a.Ability;
        if (a.Moves.Count > 0) o["moves"] = Strings(a.Moves);
        if (a.Item != null) o["item"] = a.Item;
        if (a.Pp != null) o["pp"] = a.Pp;
        if (a.Status is { } status) o["status"] = StatusKey(status);
        if (a.Hp != null) o["hp"] = a.Hp;
        return o;
    }

    private static string StatusKey(StatusName status) => status.ToString().ToLowerInvariant();

    /// <summary>
    /// A team member as it will be played: after the changes, with its starting HP and status in the
    /// pokecat-shaped instance. <paramref name="d"/> adds the pool it was drawn from.
    /// </summary>
    public static JsonObject TeamMember(TeamSlot t, SetPool pool, GameTables tables, Draft? d = null)
    {
        JsonObject plain = Member(t.Played(pool), t.Inst, tables);
        var instance = (JsonObject)plain["instance"]!;
        if (t.Start.Hp is { } hp) instance["curr_hp"] = hp;
        if (t.Start.Status != 0)
        {
            // pokecat's shape: sleep turns and the toxic counter are numbers, the rest flags.
            (string key, JsonNode value) = t.Start.Status switch
            {
                StatusCode.Slp => ("slp", (JsonNode)JsonValue.Create(t.Start.Sleep)),
                StatusCode.Psn => ("psn", JsonValue.Create(true)),
                StatusCode.Brn => ("brn", JsonValue.Create(true)),
                StatusCode.Par => ("par", JsonValue.Create(true)),
                StatusCode.Tox => ("tox", JsonValue.Create(1)),
                _ => ("frz", JsonValue.Create(true)),
            };
            instance["status"]!["nonvolatile"]![key] = value;
        }
        // Identify it by the drafted set, even after a species change.
        var o = new JsonObject { ["key"] = pool.Sets[t.Set].Key };
        if (d != null)
        {
            if (t.Slot.Pool is { } p) o["pool"] = d.Pools[p].Name;
            if (!t.Slot.Replaceable) o["locked"] = true;
            if (t.Traitor) o["traitor"] = true;
        }
        foreach (string field in new[] { "setname", "species", "displayname", "rarity", "choices" })
            o[field] = Detach(plain, field);
        if (!t.Applied.IsEmpty) o["changes"] = AppliedJson(t.Applied);
        o["instance"] = Detach(plain, "instance");
        return o;
    }

    private static JsonNode? Detach(JsonObject from, string field)
    {
        JsonNode? node = from[field];
        from.Remove(field);
        return node;
    }

    /// <summary>The whole match: rules, estimate, search statistics and both teams.</summary>
    public static JsonObject Match(MatchResult res, SetPool pool, GameTables tables, MatchConfig cfg, Draft d)
    {
        Rules rules = cfg.Rules;
        var o = new JsonObject
        {
            ["seed"] = cfg.Seed,
            ["format"] = rules.Doubles ? "doubles" : "singles",
            ["switching"] = Switching.Name(rules.Switching),
        };
        string[] noInputs = new[] { "blue", "red" }.Where((_, side) => (rules.RandomSides & (1 << side)) != 0).ToArray();
        if (noInputs.Length > 0) o["no_inputs"] = Strings(noInputs);
        // The ally-hit chance assumed for sides without inputs in doubles.
        if (rules.Doubles && rules.RandomSides != 0) o["ally_hit"] = rules.AllyHit;
        if (cfg.RandomOrder) o["random_order"] = true;
        if (cfg.Traitor) o["traitor"] = true;
        if (rules.Weather != 0) o["weather"] = WeatherCode.Name(rules.Weather);
        if (rules.Chart != 0) o["type_chart"] = tables.TypeCharts[rules.Chart].Name;
        if (rules.TurnLimit != 0) o["turn_limit"] = rules.TurnLimit;
        if (rules.Defeatist) o["defeatist"] = true;
        o["team_sizes"] = new JsonArray(res.Blue.Count, res.Red.Count);
        o["p_blue"] = res.PBlue;
        o["se"] = res.Se;
        o["sims"] = res.Sims;
        o["turns"] = new JsonObject
        {
            ["avg"] = res.Turns.Avg,
            ["p90"] = res.Turns.P90,
            ["capped"] = res.Turns.Capped,
        };
        o["search"] = new JsonObject
        {
            ["rounds"] = res.Stats.Rounds,
            ["swaps"] = res.Stats.Swaps,
            ["reorders"] = res.Stats.Reorders,
            ["battles"] = res.Stats.Battles,
            ["converged"] = res.Stats.Converged,
        };
        o["blue"] = new JsonArray(res.Blue.Select(t => (JsonNode?)TeamMember(t, pool, tables, d)).ToArray());
        o["red"] = new JsonArray(res.Red.Select(t => (JsonNode?)TeamMember(t, pool, tables, d)).ToArray());
        return o;
    }
}
