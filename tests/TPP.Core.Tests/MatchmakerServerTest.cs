using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using TPP.Matchmaker.Matching;

namespace TPP.Core.Tests;

public class MatchmakerServerTest
{
    private const string Request = """
        {"pools": {"all": {}}, "blue": [{"pool": "all", "count": 2}], "red": [{"pool": "all", "count": 2}],
         "search": {"seed": 1, "sims": 40, "screen_sims": 20, "max_battles": 400}}
        """;

    /// <summary>A search that would go on for minutes.</summary>
    private const string EndlessRequest = """
        {"pools": {"all": {}}, "blue": [{"pool": "all", "count": 4}], "red": [{"pool": "all", "count": 4}],
         "rules": {"format": "doubles"},
         "search": {"seed": 1, "tolerance": 1e-9, "max_rounds": 1000000, "max_battles": 2000000000}}
        """;

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task<(HttpStatusCode Status, JsonNode Body)> Send(
        HttpClient client, HttpMethod method, string path, string? body = null)
    {
        var message = new HttpRequestMessage(method, path);
        if (body != null) message.Content = new StringContent(body, Encoding.UTF8, "application/json");
        HttpResponseMessage response = await client.SendAsync(message);
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/json"));
        return (response.StatusCode, JsonNode.Parse(await response.Content.ReadAsStringAsync())!);
    }

    [Test]
    public async Task ServesMatchesHealthAndReloadsOverHttp()
    {
        string sets = Path.Combine(AppContext.BaseDirectory, "compiled_sample.json");
        int port = FreePort();
        var server = new MatchmakerServer(NullLogger<MatchmakerServer>.Instance, "127.0.0.1", port,
            MatchService.Create(sets, maxBattles: 100_000));
        using var stop = new CancellationTokenSource();
        Task running = server.Start(stop.Token);
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

            (HttpStatusCode status, JsonNode health) = await Send(client, HttpMethod.Get, "/health");
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(health["sets"]!.GetValue<int>(), Is.GreaterThan(0));
            string hash = health["sets_hash"]!.GetValue<string>();

            (status, JsonNode match) = await Send(client, HttpMethod.Post, "/match", Request);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), match.ToJsonString());
            Assert.That(match["blue"]!.AsArray(), Has.Count.EqualTo(2));
            Assert.That(match["red"]!.AsArray(), Has.Count.EqualTo(2));
            Assert.That(match["sets_hash"]!.GetValue<string>(), Is.EqualTo(hash));
            Assert.That(match["blue"]![0]!["instance"]!["species"]!["name"]!.GetValue<string>(), Is.Not.Empty);

            (status, JsonNode error) = await Send(client, HttpMethod.Post, "/match", """{"pools": {}}""");
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(error["error"]!["code"]!.GetValue<string>(),
                Is.EqualTo(MatchServiceException.UnreadableRequest));
            Assert.That(error["error"]!["message"]!.GetValue<string>(), Is.Not.Empty);

            (status, JsonNode reloaded) = await Send(client, HttpMethod.Post, "/reload");
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(reloaded["sets_hash"]!.GetValue<string>(), Is.EqualTo(hash));

            (status, error) = await Send(client, HttpMethod.Get, "/match");
            Assert.That(status, Is.EqualTo(HttpStatusCode.MethodNotAllowed));
            (status, error) = await Send(client, HttpMethod.Get, "/modes");
            Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(error["error"]!["code"]!.GetValue<string>(), Is.EqualTo("not_found"));
        }
        finally
        {
            stop.Cancel();
            await running;
        }
    }

    private static MatchmakerServer Server(int port) => new(NullLogger<MatchmakerServer>.Instance, "127.0.0.1", port,
        MatchService.Create(Path.Combine(AppContext.BaseDirectory, "compiled_sample.json"), maxBattles: int.MaxValue));

    private static async Task AssertStillSearching(Task search)
    {
        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.That(search.IsCompleted, Is.False, "this search should take minutes");
    }

    [Test]
    public async Task ASearchStopsWhenItsClientIsGone()
    {
        int port = FreePort();
        using var stop = new CancellationTokenSource();
        Task running = Server(port).Start(stop.Token);
        try
        {
            var impatient = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            using var giveUp = new CancellationTokenSource();
            Task search = impatient.PostAsync("/match", new StringContent(EndlessRequest), giveUp.Token);
            await AssertStillSearching(search);
            await giveUp.CancelAsync();
            impatient.Dispose();

            // Searches run one at a time, so this one is answered only once the first has stopped.
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            (HttpStatusCode status, JsonNode match) = await Send(client, HttpMethod.Post, "/match", Request)
                .WaitAsync(TimeSpan.FromSeconds(15));
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), match.ToJsonString());
        }
        finally
        {
            await stop.CancelAsync();
            await running;
        }
    }

    [Test]
    [NonParallelizable] // it measures the CPU time of the process
    public async Task ASearchStopsWhenTheServerShutsDown()
    {
        int port = FreePort();
        using var stop = new CancellationTokenSource();
        Task running = Server(port).Start(stop.Token);
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        Task search = client.PostAsync("/match", new StringContent(EndlessRequest));
        await AssertStillSearching(search);
        await stop.CancelAsync();
        await running.WaitAsync(TimeSpan.FromSeconds(10));
        // A search left running would keep every core busy.
        await Task.Delay(TimeSpan.FromSeconds(1));
        TimeSpan before = Process.GetCurrentProcess().TotalProcessorTime;
        await Task.Delay(TimeSpan.FromSeconds(1));
        Assert.That((Process.GetCurrentProcess().TotalProcessorTime - before).TotalSeconds, Is.LessThan(0.5));
    }
}
