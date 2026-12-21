using System.IO.Pipes;
using System.Security.Principal;
using HomeGuard.Core.Control;
using HomeGuard.Service.Apps;
using HomeGuard.Service.Native;

namespace HomeGuard.Service.Control;

/// <summary>
/// Serves <c>\\.\pipe\HomeGuard.Control</c> for the admin CLI, one client at a time.
/// <para>
/// The first instance is created with <see cref="PipeOptions.FirstPipeInstance"/>, so if another
/// process got the name first the service refuses to share it (and logs an error) instead of
/// letting that process answer the CLI. While a client is served, the next instance already exists,
/// so the name is never free for someone else to take.
/// </para>
/// <para>
/// A failure here never stops the service: enforcement matters more than the CLI. Errors are
/// logged and the server tries again.
/// </para>
/// </summary>
internal sealed partial class ControlPipeServer : BackgroundService
{
    private const int MaxInstances = 4;
    private static readonly TimeSpan s_clientTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan s_maxRetryDelay = TimeSpan.FromSeconds(60);

    private readonly ControlRequestHandler _handler;
    private readonly IProcessSystem _processes;
    private readonly ILogger<ControlPipeServer> _logger;
    private readonly string _pipeName;
    private readonly Func<PipeSecurity> _security;
    private readonly TaskCompletionSource _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ControlPipeServer(
        ControlRequestHandler handler,
        IProcessSystem processes,
        ILogger<ControlPipeServer> logger,
        string pipeName,
        Func<PipeSecurity> security)
    {
        _handler = handler;
        _processes = processes;
        _logger = logger;
        _pipeName = pipeName;
        _security = security;
    }

    /// <summary>Completes once the pipe exists (for tests).</summary>
    internal Task Listening => _listening.Task;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        NamedPipeServerStream? next = null;
        var failures = 0;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var server = next;
                next = null;
                if (server is null)
                {
                    try
                    {
                        server = CreateInstance(first: true);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        failures++;
                        var delay = TimeSpan.FromSeconds(Math.Min(s_maxRetryDelay.TotalSeconds, 5.0 * failures));
                        if (failures == 1)
                        {
                            LogCreateFailed(_logger, ex, _pipeName);
                        }

                        await Task.Delay(delay, stoppingToken).ConfigureAwait(false);
                        continue;
                    }
                }

                if (failures > 0)
                {
                    LogRecovered(_logger, _pipeName, failures);
                    failures = 0;
                }

                if (_listening.TrySetResult())
                {
                    LogListening(_logger, _pipeName);
                }

                try
                {
                    await server.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);

                    // Hold the name while this client is served.
                    next = TryCreateInstance();
                    await ServeAsync(server, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    // Shutdown.
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidOperationException)
                {
                    // The client went away or timed out; nothing to repair.
                    LogClientFailed(_logger, ex.Message);
                }
                finally
                {
                    await server.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            if (next is not null)
            {
                await next.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private NamedPipeServerStream CreateInstance(bool first) =>
        NamedPipeServerStreamAcl.Create(
            _pipeName,
            PipeDirection.InOut,
            MaxInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : PipeOptions.None),
            inBufferSize: 0,
            outBufferSize: 0,
            _security());

    private NamedPipeServerStream? TryCreateInstance()
    {
        try
        {
            return CreateInstance(first: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The loop creates a first instance again after this client.
            LogCreateFailed(_logger, ex, _pipeName);
            return null;
        }
    }

    private async Task ServeAsync(NamedPipeServerStream server, CancellationToken stoppingToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(s_clientTimeout);

        var client = DescribeClient(server);
        ControlResponse response;
        try
        {
            var request = await ControlChannel.ReadAsync(server, ControlJsonContext.Default.ControlRequest, timeout.Token).ConfigureAwait(false);
            response = _handler.Handle(request, client);
        }
        catch (InvalidDataException ex)
        {
            LogBadRequest(_logger, client, ex.Message);
            response = ControlResponse.Failure($"Malformed request: {ex.Message}");
        }
        catch (Exception ex) when (ex is not (IOException or OperationCanceledException or OutOfMemoryException))
        {
            LogHandlerFailed(_logger, ex, client);
            response = ControlResponse.Failure($"The service failed to handle the request: {ex.Message}");
        }

        await ControlChannel.WriteAsync(server, response, ControlJsonContext.Default.ControlResponse, timeout.Token).ConfigureAwait(false);

        // Closing our end too early can discard the answer before the client reads it: wait until
        // the client hangs up (a read returns 0) or the timeout passes.
        var buffer = new byte[1];
        while (await server.ReadAsync(buffer, timeout.Token).ConfigureAwait(false) > 0)
        {
            // A well-behaved client sends nothing more.
        }
    }

    private string DescribeClient(NamedPipeServerStream server)
    {
        if (!NativeMethods.GetNamedPipeClientProcessId(server.SafePipeHandle, out var processId))
        {
            return "unknown client";
        }

        try
        {
            if (_processes.Inspect(processId)?.User is { } sid)
            {
                return $"{sid.Translate(typeof(NTAccount)).Value} (pid {processId})";
            }
        }
        catch (Exception ex) when (ex is IdentityNotMappedException or SystemException)
        {
            // Fall through to the bare process id.
        }

        return $"pid {processId}";
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Control channel listening on pipe {PipeName}")]
    private static partial void LogListening(ILogger logger, string pipeName);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Cannot create the control pipe {PipeName} (another process may be holding the name); homeguard.exe will not work until this is fixed. Retrying")]
    private static partial void LogCreateFailed(ILogger logger, Exception exception, string pipeName);

    [LoggerMessage(Level = LogLevel.Information, Message = "Control pipe {PipeName} created after {Failures} failed attempt(s)")]
    private static partial void LogRecovered(ILogger logger, string pipeName, int failures);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Control client disconnected early: {Reason}")]
    private static partial void LogClientFailed(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Malformed control request from {Client}: {Reason}")]
    private static partial void LogBadRequest(ILogger logger, string client, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Control request from {Client} failed")]
    private static partial void LogHandlerFailed(ILogger logger, Exception exception, string client);
}
