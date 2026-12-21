using System.Buffers.Binary;
using System.Text;
using HomeGuard.Core.Control;
using HomeGuard.Core.Policies;
using Shouldly;

namespace HomeGuard.Core.Tests.Control;

public sealed class ControlChannelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_message_round_trips()
    {
        var response = new ControlResponse
        {
            Ok = true,
            Reload = new ReloadReport(true, 31, PolicySource.PolicyFile, ["[Parse] broken"]),
        };
        using var stream = new MemoryStream();

        await ControlChannel.WriteAsync(stream, response, ControlJsonContext.Default.ControlResponse, Ct);
        stream.Position = 0;
        var read = await ControlChannel.ReadAsync(stream, ControlJsonContext.Default.ControlResponse, Ct);

        read.Ok.ShouldBeTrue();
        read.Reload.ShouldNotBeNull().PolicyVersion.ShouldBe(31);
        read.Reload.Errors.ShouldBe(["[Parse] broken"]);
    }

    [Fact]
    public async Task The_frame_is_a_length_prefix_and_camel_case_json_with_enum_names()
    {
        var request = new ControlRequest("pause", 5);
        using var stream = new MemoryStream();

        await ControlChannel.WriteAsync(stream, request, ControlJsonContext.Default.ControlRequest, Ct);

        var bytes = stream.ToArray();
        BinaryPrimitives.ReadInt32LittleEndian(bytes).ShouldBe(bytes.Length - 4);
        Encoding.UTF8.GetString(bytes, 4, bytes.Length - 4).ShouldBe("""{"command":"pause","minutes":5}""");

        using var enumStream = new MemoryStream();
        await ControlChannel.WriteAsync(enumStream, new ControlResponse { Ok = true, Reload = new ReloadReport(false, 1, PolicySource.LastKnownGood, []) },
            ControlJsonContext.Default.ControlResponse, Ct);
        Encoding.UTF8.GetString(enumStream.ToArray(), 4, (int)enumStream.Length - 4).ShouldContain("\"policySource\":\"LastKnownGood\"");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(ControlChannel.MaxMessageBytes + 1)]
    public async Task An_invalid_length_is_rejected_without_reading_further(int length)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, length);
        using var stream = new MemoryStream(header);

        await Should.ThrowAsync<InvalidDataException>(() => ControlChannel.ReadAsync(stream, ControlJsonContext.Default.ControlRequest, Ct));
    }

    [Fact]
    public async Task A_truncated_message_is_rejected()
    {
        var frame = new byte[4 + 3];
        BinaryPrimitives.WriteInt32LittleEndian(frame, 10);
        using var stream = new MemoryStream(frame);

        var ex = await Should.ThrowAsync<InvalidDataException>(() => ControlChannel.ReadAsync(stream, ControlJsonContext.Default.ControlRequest, Ct));
        ex.Message.ShouldContain("closed");
    }

    [Fact]
    public async Task Malformed_json_is_rejected()
    {
        var body = Encoding.UTF8.GetBytes("{ nope");
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        using var stream = new MemoryStream(frame);

        await Should.ThrowAsync<InvalidDataException>(() => ControlChannel.ReadAsync(stream, ControlJsonContext.Default.ControlRequest, Ct));
    }
}
