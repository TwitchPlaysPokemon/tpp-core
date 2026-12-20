using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Threading;
using TPP.Matchmaker.Data;
using TPP.Matchmaker.Sets;
using TPP.Matchmaker.Sim;

namespace TPP.Matchmaker.Matching;

/// <summary>Why a <see cref="MatchService"/> call failed, as a code a caller can switch on.</summary>
public sealed class MatchServiceException(string code, string message, Exception? inner = null)
    : Exception(message, inner)
{
    /// <summary>The request isn't JSON in the request format.</summary>
    public const string UnreadableRequest = "unreadable_request";
    /// <summary>The request names something that doesn't exist or can't be combined.</summary>
    public const string InvalidRequest = "invalid_request";
    /// <summary>No match could be made, for example a pool has too few sets.</summary>
    public const string NoMatch = "no_match";
    /// <summary>The set file couldn't be read. The sets loaded before stay in use.</summary>
    public const string ReloadFailed = "reload_failed";

    public string Code { get; } = code;
}

/// <summary>
/// Makes matches from requests against one set file, which can be reloaded while matches are being made.
/// Holds nothing between calls but the loaded sets.
/// </summary>
public sealed class MatchService
{
    /// <summary>One loaded set file.</summary>
    public sealed record Loaded(SetPool Pool, string Hash, DateTimeOffset At, LoadReport Report);

    private readonly string _setsPath;
    private readonly GameTables _tables;
    private readonly SimTables _sim;
    private readonly int _maxBattles;
    private volatile Loaded _loaded;

    /// <param name="setsPath">tpp's compiled set file, <c>pbrpokemondb.json</c>.</param>
    /// <param name="maxBattles">The most battles one request may simulate, whatever it asks for.</param>
    public MatchService(string setsPath, GameTables tables, SimTables sim, int maxBattles)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBattles, 1);
        _setsPath = setsPath;
        _tables = tables;
        _sim = sim;
        _maxBattles = maxBattles;
        _loaded = Load();
    }

    /// <summary>A service on the game data shipped with the library.</summary>
    public static MatchService Create(string setsPath, int maxBattles)
    {
        GameTables tables = GameTables.Load();
        return new MatchService(setsPath, tables, new SimTables(tables, Effects.Default), maxBattles);
    }

    public Loaded Current => _loaded;

    private Loaded Load()
    {
        byte[] bytes = File.ReadAllBytes(_setsPath);
        (SetPool pool, LoadReport report) =
            CompiledSets.Read(new MemoryStream(bytes), Path.GetFileName(_setsPath), _tables);
        return new Loaded(pool, Convert.ToHexStringLower(SHA256.HashData(bytes)), DateTimeOffset.UtcNow, report);
    }

    /// <summary>
    /// Reads the set file again. Matches being made finish on the sets they started with. If the file can't
    /// be read, the sets loaded before stay in use.
    /// </summary>
    public Loaded Reload()
    {
        try
        {
            return _loaded = Load();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new MatchServiceException(MatchServiceException.ReloadFailed, e.Message, e);
        }
    }

    /// <summary>What is loaded: the set count, the set file's SHA-256 and when it was read.</summary>
    public JsonObject Status()
    {
        Loaded l = _loaded;
        return new JsonObject
        {
            ["sets"] = l.Pool.Sets.Count,
            ["sets_hash"] = l.Hash,
            ["loaded_at"] = l.At.ToString("O"),
            ["skipped"] = new JsonArray(l.Report.Errors.Select(e => (JsonNode?)$"set {e.Doc}: {e.Message}").ToArray()),
        };
    }

    /// <summary>
    /// Makes the match a request in JSON asks for. A request without a seed gets a random one, which the
    /// match reports. The match also carries <c>sets_hash</c>, the SHA-256 of the set file it was drawn from.
    /// </summary>
    /// <exception cref="MatchServiceException">If there is no match to give.</exception>
    /// <exception cref="OperationCanceledException">If <paramref name="cancel"/> is cancelled first.</exception>
    public JsonObject Match(string requestJson, CancellationToken cancel = default)
    {
        Loaded l = _loaded;
        MatchRequest request;
        try
        {
            request = MatchRequest.Parse(requestJson);
        }
        catch (MatchException e)
        {
            throw new MatchServiceException(MatchServiceException.UnreadableRequest, e.Message, e);
        }
        if (request.Search.Seed == null)
            request = request with { Search = request.Search with { Seed = (ulong)Random.Shared.NextInt64() } };
        Draft draft;
        MatchConfig config;
        try
        {
            (draft, config) = request.Resolve(l.Pool, _tables);
        }
        catch (MatchException e)
        {
            throw new MatchServiceException(MatchServiceException.InvalidRequest, e.Message, e);
        }
        config = config with { MaxBattles = Math.Min(config.MaxBattles, _maxBattles) };
        try
        {
            MatchResult result = new MatchSearch(l.Pool, _tables, _sim).Search(config, draft, cancel);
            JsonObject match = MatchOutput.Match(result, l.Pool, _tables, config, draft);
            match["sets_hash"] = l.Hash;
            return match;
        }
        catch (MatchException e)
        {
            throw new MatchServiceException(MatchServiceException.NoMatch, e.Message, e);
        }
    }
}
