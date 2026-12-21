using System.IO.Pipes;
using System.Security.Principal;

namespace HomeGuard.Core.Control;

/// <summary>Why a request could not be delivered.</summary>
public enum ControlFailure
{
    /// <summary>The service is not running, or not answering.</summary>
    Unavailable,

    /// <summary>The pipe exists but this user may not open it (not an elevated administrator).</summary>
    AccessDenied,

    /// <summary>The connection broke or the answer was malformed.</summary>
    Protocol,
}

/// <summary>A request could not be delivered to the service, or got no usable answer.</summary>
public sealed class ControlChannelException : Exception
{
    public ControlChannelException()
    {
    }

    public ControlChannelException(string message)
        : base(message)
    {
    }

    public ControlChannelException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public ControlChannelException(ControlFailure failure, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Failure = failure;
    }

    public ControlFailure Failure { get; }
}

/// <summary>Sends one request to the service.</summary>
public interface IControlClient
{
    /// <summary>Throws <see cref="ControlChannelException"/> when the service cannot be reached or does not answer properly.</summary>
    Task<ControlResponse> SendAsync(ControlRequest request, CancellationToken cancellationToken);
}

/// <summary>Talks to the service over <see cref="ControlChannel.PipeName"/>.</summary>
public sealed class ControlClient : IControlClient
{
    private readonly string _pipeName;
    private readonly TimeSpan _connectTimeout;
    private readonly TimeSpan _responseTimeout;

    public ControlClient(string pipeName = ControlChannel.PipeName, TimeSpan? connectTimeout = null, TimeSpan? responseTimeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        _pipeName = pipeName;
        _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(3);
        _responseTimeout = responseTimeout ?? TimeSpan.FromSeconds(30);
    }

    public async Task<ControlResponse> SendAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Identification only: the service may check who we are but cannot act as us.
        using var pipe = new NamedPipeClientStream(
            ".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);

        try
        {
            await pipe.ConnectAsync(_connectTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            throw new ControlChannelException(ControlFailure.Unavailable,
                $@"The HomeGuard service is not running or not answering (no connection to \\.\pipe\{_pipeName} within {_connectTimeout.TotalSeconds:0} s).", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ControlChannelException(ControlFailure.AccessDenied,
                "Access denied. Only administrators can control HomeGuard: run this from an elevated prompt (Run as administrator).", ex);
        }
        catch (IOException ex)
        {
            throw new ControlChannelException(ControlFailure.Unavailable, $"Cannot connect to the HomeGuard service: {ex.Message}", ex);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_responseTimeout);
        try
        {
            await ControlChannel.WriteAsync(pipe, request, ControlJsonContext.Default.ControlRequest, timeout.Token).ConfigureAwait(false);
            return await ControlChannel.ReadAsync(pipe, ControlJsonContext.Default.ControlResponse, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ControlChannelException(ControlFailure.Unavailable,
                $"The HomeGuard service did not answer within {_responseTimeout.TotalSeconds:0} s.", ex);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            throw new ControlChannelException(ControlFailure.Protocol, $"The connection to the HomeGuard service failed: {ex.Message}", ex);
        }
    }
}
