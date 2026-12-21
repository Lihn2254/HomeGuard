using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using HomeGuard.Core.Control;
using HomeGuard.Service.Control;
using HomeGuard.Service.Tests.Apps;
using Microsoft.Extensions.Logging;
using Shouldly;

namespace HomeGuard.Service.Tests.Control;

/// <summary>
/// The real named pipe end to end, under a unique test pipe name. Nothing outside this process is
/// touched: the pipe disappears with the test.
/// </summary>
public sealed class ControlPipeServerTests : IAsyncLifetime
{
    private readonly ControlFixture _fixture = new();
    private readonly TestLogger<ControlPipeServer> _log = new();
    private readonly string _pipeName = "HomeGuard.Tests." + Guid.NewGuid().ToString("N");
    private ControlPipeServer? _server;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_server is not null)
        {
            await _server.StopAsync(CancellationToken.None);
            _server.Dispose();
        }

        _fixture.Dispose();
    }

    private async Task<ControlPipeServer> StartServerAsync(Func<PipeSecurity>? security = null, bool waitUntilListening = true)
    {
        _server = new ControlPipeServer(
            _fixture.Handler,
            new FakeProcessSystem(),
            _log,
            _pipeName,
            security ?? (() => ControlPipeSecurity.Create(includeCurrentUser: true)));
        await _server.StartAsync(TestContext.Current.CancellationToken);
        if (waitUntilListening)
        {
            await _server.Listening.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }

        return _server;
    }

    private ControlClient Client() => new(_pipeName, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10));

    [Fact]
    public async Task Status_round_trip_over_the_pipe()
    {
        _fixture.SavePolicy(30, "example.com");
        _fixture.Store.Initialize();
        await StartServerAsync();

        var response = await Client().SendAsync(new ControlRequest(ControlCommands.Status), TestContext.Current.CancellationToken);

        response.Ok.ShouldBeTrue();
        response.Status.ShouldNotBeNull().PolicyVersion.ShouldBe(30);
        response.Status.BlockedHostnameCount.ShouldBe(2);

        // The client is identified by its process id (the fake process system knows no user).
        _fixture.Log.Messages(LogLevel.Debug).ShouldContain($"Status requested by pid {Environment.ProcessId}");
    }

    [Fact]
    public async Task Serves_one_request_after_another()
    {
        await StartServerAsync();

        for (var i = 0; i < 5; i++)
        {
            var response = await Client().SendAsync(new ControlRequest(ControlCommands.Pause, i), TestContext.Current.CancellationToken);
            response.Ok.ShouldBeTrue();
        }

        _log.Messages(LogLevel.Error).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_refused_request_comes_back_as_an_error()
    {
        await StartServerAsync();

        var response = await Client().SendAsync(new ControlRequest(ControlCommands.Pause, 999), TestContext.Current.CancellationToken);

        response.Ok.ShouldBeFalse();
        response.Error.ShouldNotBeNull().ShouldContain("240");
    }

    [Fact]
    public async Task A_malformed_request_gets_an_error_and_the_server_keeps_going()
    {
        await StartServerAsync();
        var ct = TestContext.Current.CancellationToken;

        await using (var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await pipe.ConnectAsync(2000, ct);
            var body = Encoding.UTF8.GetBytes("nope!");
            var frame = new byte[4 + body.Length];
            BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
            body.CopyTo(frame, 4);
            await pipe.WriteAsync(frame, ct);

            var response = await ControlChannel.ReadAsync(pipe, ControlJsonContext.Default.ControlResponse, ct);
            response.Ok.ShouldBeFalse();
            response.Error.ShouldNotBeNull().ShouldStartWith("Malformed request");
        }

        (await Client().SendAsync(new ControlRequest(ControlCommands.Status), ct)).Ok.ShouldBeTrue();
    }

    [Fact]
    public async Task The_installed_acl_shuts_out_a_non_elevated_user()
    {
        using (var identity = WindowsIdentity.GetCurrent())
        {
            if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            {
                Assert.Skip("The test process is elevated; the access check needs a non-elevated token.");
            }
        }

        await StartServerAsync(() => ControlPipeSecurity.Create());

        var ex = await Should.ThrowAsync<ControlChannelException>(
            () => Client().SendAsync(new ControlRequest(ControlCommands.Status), TestContext.Current.CancellationToken));

        ex.Failure.ShouldBe(ControlFailure.AccessDenied);
        ex.Message.ShouldContain("elevated");
    }

    [Fact]
    public async Task No_service_means_unavailable()
    {
        var client = new ControlClient(_pipeName, TimeSpan.FromMilliseconds(300));

        var ex = await Should.ThrowAsync<ControlChannelException>(
            () => client.SendAsync(new ControlRequest(ControlCommands.Status), TestContext.Current.CancellationToken));

        ex.Failure.ShouldBe(ControlFailure.Unavailable);
        ex.Message.ShouldContain("not running");
    }

    [Fact]
    public async Task The_server_refuses_to_share_a_name_someone_else_holds_and_takes_it_once_free()
    {
        var squatter = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        try
        {
            var server = await StartServerAsync(waitUntilListening: false);

            await WaitUntilAsync(() => _log.Messages(LogLevel.Error).Any(m => m.Contains("Cannot create the control pipe", StringComparison.Ordinal)));
            server.Listening.IsCompleted.ShouldBeFalse();
        }
        finally
        {
            await squatter.DisposeAsync();
        }

        await _server!.Listening.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        (await Client().SendAsync(new ControlRequest(ControlCommands.Status), TestContext.Current.CancellationToken)).Ok.ShouldBeTrue();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            DateTime.UtcNow.ShouldBeLessThan(deadline, "Condition not met in time.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
}
