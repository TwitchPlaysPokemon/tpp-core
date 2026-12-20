using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using NodaTime;
using TPP.Core.Commands.Definitions;
using TPP.Core.Configuration;
using TPP.Core.Overlay;
using TPP.Core.Utils;

namespace TPP.Core.Modes;

public sealed class DualcoreMode : IWithLifecycle
{
    private readonly ILogger<DualcoreMode> _logger;
    private readonly ModeBase _modeBase;
    private readonly WebsocketBroadcastServer _broadcastServer;
    private readonly DatabaseLock _databaseLock;
    private readonly MatchmakerServer? _matchmakerServer;

    public DualcoreMode(ILoggerFactory loggerFactory, BaseConfig baseConfig, CancellationTokenSource cancellationTokenSource)
    {
        _logger = loggerFactory.CreateLogger<DualcoreMode>();
        IStopToken stopToken = new CancellationStopToken(cancellationTokenSource);
        Setups.Databases repos = Setups.SetUpRepositories(loggerFactory, _logger, baseConfig);
        OverlayConnection overlayConnection;
        (_broadcastServer, overlayConnection) = Setups.SetUpOverlayServer(loggerFactory,
            baseConfig.OverlayWebsocketHost, baseConfig.OverlayWebsocketPort);
        _modeBase = new ModeBase(loggerFactory, repos, baseConfig, stopToken, null, overlayConnection);
        _matchmakerServer = Setups.SetUpMatchmakerServer(loggerFactory, baseConfig.Matchmaker);
        _databaseLock = new DatabaseLock(
            loggerFactory.CreateLogger<DatabaseLock>(), SystemClock.Instance, repos.KeyValueStore);
    }

    public async Task Start(CancellationToken cancellationToken)
    {
        await using IAsyncDisposable dbLock = await _databaseLock.Acquire();
        _logger.LogInformation("Dualcore mode starting");
        await TaskUtils.WhenAllFastExit(
            _modeBase.Start(cancellationToken),
            _broadcastServer.Start(cancellationToken),
            _matchmakerServer?.Start(cancellationToken) ?? Task.CompletedTask
        );
        _logger.LogInformation("Dualcore mode ended");
    }
}
