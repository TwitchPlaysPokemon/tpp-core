using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TPP.Core.Utils;
using TPP.Matchmaker.Matching;

namespace TPP.Core;

/// <summary>
/// HTTP server that makes balanced PBR matches on request. It keeps no state between requests but the
/// loaded sets; cooldowns, modes and bids are the caller's business.
/// <list type="bullet">
/// <item><c>POST /match</c>: a match request as JSON in, the match as JSON out.</item>
/// <item><c>POST /reload</c>: read the set file again.</item>
/// <item><c>GET /health</c>: what is loaded.</item>
/// </list>
/// A failed request answers <c>{"error": {"code", "message"}}</c>: status 400 when the request is at fault
/// (codes in <see cref="MatchServiceException"/>), 404 or 405 for an unknown path or method, else 500.
/// A search stops when its client disconnects or the server shuts down.
/// </summary>
public sealed class MatchmakerServer : IWithLifecycle
{
    /// <summary>A request body larger than this is refused.</summary>
    private const int MaxRequestBytes = 4 * 1024 * 1024;

    /// <summary>How often to check that the client of a running search is still there.</summary>
    private static readonly TimeSpan ClientCheckInterval = TimeSpan.FromMilliseconds(500);

    private readonly ILogger<MatchmakerServer> _logger;
    private readonly string _host;
    private readonly int _port;
    private readonly MatchService _service;
    /// <summary>A search already uses every core, so searches run one at a time.</summary>
    private readonly SemaphoreSlim _searching = new(1, 1);

    private HttpListener? _httpListener;

    public MatchmakerServer(ILogger<MatchmakerServer> logger, string host, int port, MatchService service)
    {
        _logger = logger;
        if (host is "0.0.0.0" or "::")
        {
            logger.LogWarning(
                "Configured matchmaker server host as '{Host}', but the host is being used as a http listener " +
                "prefix, not as a bind address. Assuming '*' instead to listen on all interfaces", host);
            host = "*";
        }
        _host = host;
        _port = port;
        _service = service;
    }

    /// <summary>
    /// Keeps responding to new incoming requests until the cancellation token is cancelled.
    /// </summary>
    public async Task Start(CancellationToken cancellationToken)
    {
        if (_httpListener != null)
            throw new InvalidOperationException("Cannot listen: The internal http listener is already running!");
        _httpListener = new HttpListener();
        _httpListener.Prefixes.Add($"http://{_host}:{_port}/");
        _httpListener.Start();
        _logger.LogInformation("Started matchmaker server on {Prefixes} with {Sets} sets",
            _httpListener.Prefixes, _service.Current.Pool.Sets.Count);

        HttpListener listener = _httpListener;
        Task webserverTask = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync();
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
                {
                    _logger.LogDebug("matchmaker server listener was stopped");
                    return;
                }
                // A search takes seconds: answer each request on its own, so /health stays responsive.
                _ = Task.Run(() => HandleSingleConnection(context, cancellationToken), CancellationToken.None);
            }
        });
        Task cancellationTask = cancellationToken.WhenCanceled();
        if (await Task.WhenAny(webserverTask, cancellationTask) == cancellationTask)
        {
            _httpListener.Stop();
            _httpListener = null;
            await webserverTask;
        }
        else
        {
            throw new InvalidOperationException(
                "Unexpectedly encountered a graceful shutdown (listening ended but no stop was requested)");
        }
    }

    private async Task HandleSingleConnection(HttpListenerContext context, CancellationToken shutdown)
    {
        HttpListenerRequest request = context.Request;
        int status;
        JsonObject body;
        try
        {
            (status, body) = await Respond(request, shutdown);
        }
        catch (MatchServiceException e)
        {
            status = e.Code == MatchServiceException.ReloadFailed ? 500 : 400;
            body = Error(e.Code, e.Message);
            if (status == 500) _logger.LogError(e, "Matchmaker server could not reload its sets");
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Matchmaker server stopped a search: {Reason}",
                shutdown.IsCancellationRequested ? "shutting down" : "the client is gone");
            context.Response.Abort();
            return;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Matchmaker server failed handling {Method} {Url}", request.HttpMethod, request.RawUrl);
            status = 500;
            body = Error("internal_error", e.Message);
        }
        try
        {
            byte[] buffer = Encoding.UTF8.GetBytes(body.ToJsonString());
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.ContentLength64 = buffer.Length;
            await context.Response.OutputStream.WriteAsync(buffer);
            context.Response.Close();
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or IOException)
        {
            _logger.LogDebug(e, "Matchmaker server could not send its response, the client is gone");
        }
    }

    private static JsonObject Error(string code, string message) =>
        new() { ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };

    private async Task<(int Status, JsonObject Body)> Respond(
        HttpListenerRequest request, CancellationToken shutdown)
    {
        string path = request.Url?.AbsolutePath.TrimEnd('/').ToLowerInvariant() ?? "";
        string? method = path switch
        {
            "/health" => "GET",
            "/match" or "/reload" => "POST",
            _ => null,
        };
        if (method == null) return (404, Error("not_found", $"no such path: {path}"));
        if (request.HttpMethod != method) return (405, Error("method_not_allowed", $"{path} takes {method}"));
        switch (path)
        {
            case "/health":
                return (200, _service.Status());
            case "/reload":
            {
                MatchService.Loaded loaded = _service.Reload();
                _logger.LogInformation("Matchmaker server reloaded {Sets} sets ({Skipped} skipped)",
                    loaded.Pool.Sets.Count, loaded.Report.Errors.Count);
                return (200, _service.Status());
            }
            default:
            {
                string? json = await ReadBody(request);
                if (json == null)
                    return (413, Error("request_too_large", $"a request is at most {MaxRequestBytes} bytes"));
                using var search = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
                using var answered = new CancellationTokenSource();
                Task watch = CancelWhenClientGone(request, search, answered.Token);
                try
                {
                    await _searching.WaitAsync(search.Token);
                    try
                    {
                        return (200, _service.Match(json, search.Token));
                    }
                    finally
                    {
                        _searching.Release();
                    }
                }
                finally
                {
                    await answered.CancelAsync();
                    await watch;
                }
            }
        }
    }

    /// <summary>
    /// Cancels <paramref name="search"/> once the client has closed its connection. HttpListener doesn't
    /// tell, so this looks for the connection in the system's list, and leaves the search alone if it
    /// can't be found there to begin with.
    /// </summary>
    private async Task CancelWhenClientGone(
        HttpListenerRequest request, CancellationTokenSource search, CancellationToken answered)
    {
        try
        {
            IPEndPoint client = request.RemoteEndPoint;
            int port = request.LocalEndPoint.Port;
            if (!IsConnected(client, port)) return;
            // Not on a single look, in case one is wrong.
            for (int missing = 0; missing < 2;)
            {
                await Task.Delay(ClientCheckInterval, answered);
                missing = IsConnected(client, port) ? 0 : missing + 1;
            }
            await search.CancelAsync();
        }
        catch (OperationCanceledException)
        {
            // Answered.
        }
        catch (Exception e)
        {
            _logger.LogDebug(e, "Matchmaker server can't tell whether the client is still connected");
        }
    }

    private static bool IsConnected(IPEndPoint client, int localPort)
    {
        IPAddress address = client.Address.MapToIPv6();
        return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections().Any(c =>
            c.State == TcpState.Established
            && c.LocalEndPoint.Port == localPort
            && c.RemoteEndPoint.Port == client.Port
            && c.RemoteEndPoint.Address.MapToIPv6().Equals(address));
    }

    /// <summary>The request body as text, or null if it is too large.</summary>
    private static async Task<string?> ReadBody(HttpListenerRequest request)
    {
        if (request.ContentLength64 > MaxRequestBytes) return null;
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await request.InputStream.ReadAsync(chunk)) > 0)
        {
            if (buffer.Length + read > MaxRequestBytes) return null;
            buffer.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }
}
