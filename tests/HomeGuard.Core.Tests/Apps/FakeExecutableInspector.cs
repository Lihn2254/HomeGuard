using HomeGuard.Core.Apps;

namespace HomeGuard.Core.Tests.Apps;

/// <summary>In-memory executable facts keyed by image path, counting every lookup.</summary>
internal sealed class FakeExecutableInspector : IExecutableInspector
{
    private readonly Dictionary<string, FakeFile> _files = new(StringComparer.OrdinalIgnoreCase);

    public int OriginalFileNameCalls { get; private set; }

    public int Sha256Calls { get; private set; }

    public int PublisherCalls { get; private set; }

    public FakeExecutableInspector Add(string imagePath, string? originalFileName = null, string? sha256 = null, string? publisher = null)
    {
        _files[imagePath] = new FakeFile(originalFileName, sha256, publisher);
        return this;
    }

    public string? GetOriginalFileName(string imagePath)
    {
        OriginalFileNameCalls++;
        return _files.GetValueOrDefault(imagePath)?.OriginalFileName;
    }

    public string? GetSha256(string imagePath)
    {
        Sha256Calls++;
        return _files.GetValueOrDefault(imagePath)?.Sha256;
    }

    public string? GetPublisher(string imagePath)
    {
        PublisherCalls++;
        return _files.GetValueOrDefault(imagePath)?.Publisher;
    }

    private sealed record FakeFile(string? OriginalFileName, string? Sha256, string? Publisher);
}

internal static class TestProcesses
{
    /// <summary>A process the child would launch: interactive session, standard user, not elevated.</summary>
    public static ProcessFacts Child(string imagePath, string? packageFamilyName = null, int processId = 4242) => new()
    {
        ProcessId = processId,
        ImagePath = imagePath,
        PackageFamilyName = packageFamilyName,
        SessionId = 1,
        IsElevated = false,
        IsAdminMember = false,
    };
}
