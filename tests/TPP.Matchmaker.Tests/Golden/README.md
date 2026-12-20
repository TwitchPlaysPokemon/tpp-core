# Recorded expectations

These files hold what `TPP.Matchmaker` did when they were last recorded. The tests run the same inputs
again and fail on any difference, so a change to the simulator or the search can't slip in unnoticed.

| File | Holds | Checked by |
|---|---|---|
| `battles_sample.jsonl` | 460 battles, 20 for each of 23 rule suites: the starting state, then each turn's chosen actions, generator state, HP, active Pokémon, weather, outcome and a hash of the whole state | `BattleTraceTest` |
| `match_cases.json` | 104 match requests with the answer to each: the whole match, or the message the request is refused with | `MatchCasesTest` |
| `tables.json` | the compiled move, ability and item tables, type charts and special ids | `SimTablesTest` |
| `sim_config.json` | the default simulation settings | `BattleTraceTest` |
| `rng.json` | known output of the random number generator for a few seeds | `RngTest` |
| `match_sets.json` | the 41 sets the match cases draw from, in the format of `pbrpokemondb.json` | input of `MatchCasesTest` |
| `compiled_sample.json` | 12 sets copied from tpp's `pbrpokemondb.json` | input of `CompiledSetsTest` |

## When a test fails

A failure names the first difference: for a battle, the suite, the battle and the turn; for a match
case, the path of the value inside the answer. If the change is unintended, fix the code. If it is
intended, record again and read the diff of this folder before keeping it: every changed battle or
match should be explained by the change that was made.

## Recording

    TPP_MATCHMAKER_RECORD=1 dotnet test tests/TPP.Matchmaker.Tests

rewrites `battles_sample.jsonl`, `match_cases.json`, `tables.json` and `sim_config.json` in the source
tree from what the code does now. The battles are replayed from their recorded starting states and
the match cases from their recorded requests, so recording never changes the inputs.

- **A new match case:** add `{"name": ..., "request": {...}}` to `match_cases.json` and record.
- **A new battle:** add a line with `suite`, `index`, `blue`, `red` and a `start` state and record.
- **A change to the battle state's fields** changes every state hash: record, and check that the
  diff touches only hashes (and the new field).

`rng.json` is never recorded: the generator must not change, or every recording changes with it.
