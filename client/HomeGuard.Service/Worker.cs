using HomeGuard.Core;

namespace HomeGuard.Service;

/// <summary>Placeholder background service. Replaced by the real enforcers from M2 onwards.</summary>
internal sealed partial class Worker(ILogger<Worker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogStarted(logger, CoreInfo.ProductName);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Product} service skeleton started")]
    private static partial void LogStarted(ILogger logger, string product);
}
