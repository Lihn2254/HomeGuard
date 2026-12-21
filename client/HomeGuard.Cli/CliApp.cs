using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using HomeGuard.Core.Apps;
using HomeGuard.Core.Control;
using HomeGuard.Core.Policies;
using HomeGuard.Core.Web;

namespace HomeGuard.Cli;

/// <summary>
/// homeguard.exe: status, reload and pause go to the service over the control channel (elevated
/// administrators only); validate-policy and inspect run locally and need no service.
/// </summary>
internal sealed class CliApp
{
    private readonly IControlClient _client;
    private readonly TextWriter _out;
    private readonly TextWriter _err;
    private readonly TimeProvider _time;
    private readonly string _defaultPolicyPath;

    private CliApp(IControlClient client, TextWriter output, TextWriter error, TimeProvider time, string defaultPolicyPath)
    {
        _client = client;
        _out = output;
        _err = error;
        _time = time;
        _defaultPolicyPath = defaultPolicyPath;
    }

    /// <summary>The policy file of an installed service.</summary>
    public static string InstalledPolicyPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "HomeGuard", PolicyStore.PolicyFileName);

    public static Task<int> RunAsync(
        string[] args,
        IControlClient client,
        TextWriter output,
        TextWriter error,
        TimeProvider time,
        string? defaultPolicyPath = null,
        CancellationToken cancellationToken = default)
    {
        var app = new CliApp(client, output, error, time, defaultPolicyPath ?? InstalledPolicyPath);
        var root = app.BuildCommands();
        return root.Parse(args).InvokeAsync(new InvocationConfiguration { Output = output, Error = error }, cancellationToken);
    }

    private RootCommand BuildCommands()
    {
        var root = new RootCommand("HomeGuard admin tool. status, reload and pause need an elevated prompt and a running service.");

        var json = new Option<bool>("--json") { Description = "Print the status as JSON, for scripts." };
        var status = new Command("status", "Show the service state, the policy in force, the pause state and recent blocks.") { json };
        status.SetAction((parse, ct) => StatusAsync(parse.GetValue(json), ct));
        root.Subcommands.Add(status);

        var reload = new Command("reload", "Re-read policy.json now and report validation errors.");
        reload.SetAction((_, ct) => ReloadAsync(ct));
        root.Subcommands.Add(reload);

        var minutes = new Argument<int>("minutes")
        {
            Description = $"How long to pause app and web blocking, 1 to {ControlChannel.MaxPauseMinutes} minutes; 0 resumes now.",
        };

        var pause = new Command("pause", "Break-glass: suspend app and web blocking for a while. It resumes on its own, also across restarts.") { minutes };
        pause.SetAction((parse, ct) => PauseAsync(parse.GetValue(minutes), ct));
        root.Subcommands.Add(pause);

        var policyPath = new Argument<string?>("path")
        {
            Description = $"Policy file to check. Default: {_defaultPolicyPath}",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var validate = new Command("validate-policy", "Check a policy file without the service. Use it before saving edits.") { policyPath };
        validate.SetAction(parse => ValidatePolicy(parse.GetValue(policyPath) ?? _defaultPolicyPath));
        root.Subcommands.Add(validate);

        var exePath = new Argument<string>("exe-path") { Description = "The executable to inspect." };
        var inspect = new Command("inspect", "Show the values an app rule can match for an executable, and a rule to paste into the policy.") { exePath };
        inspect.SetAction(parse => Inspect(parse.GetValue(exePath)!));
        root.Subcommands.Add(inspect);

        return root;
    }

    private async Task<int> StatusAsync(bool asJson, CancellationToken cancellationToken)
    {
        var (response, exitCode) = await SendAsync(new ControlRequest(ControlCommands.Status), cancellationToken).ConfigureAwait(false);
        if (response is null)
        {
            return exitCode;
        }

        if (response.Status is not { } status)
        {
            return UnexpectedAnswer();
        }

        if (asJson)
        {
            _out.WriteLine(JsonSerializer.Serialize(status, ControlJsonContext.Default.StatusReport));
            return ExitCodes.Success;
        }

        var now = _time.GetUtcNow();
        _out.WriteLine($"HomeGuard {status.ServiceVersion}, running since {Local(status.StartedAtUtc)}");
        if (status.DryRun)
        {
            _out.WriteLine("Mode:         DRY RUN: problems are logged, nothing is blocked");
        }

        _out.WriteLine($"Policy:       {DescribePolicy(status)}");
        _out.WriteLine($"Rules:        {status.AppRuleCount} app rule(s); {status.DomainRuleCount} domain rule(s), {status.BlockedHostnameCount} host name(s) in the hosts file");
        _out.WriteLine(status.PausedUntilUtc is { } until
            ? $"Enforcement:  PAUSED until {Local(until)} ({MinutesLeft(until, now)} min left; 'homeguard pause 0' resumes now)"
            : "Enforcement:  active");

        if (status.PolicyErrors.Count == 0)
        {
            _out.WriteLine("Policy file:  OK");
        }
        else
        {
            _out.WriteLine($"Policy file:  REJECTED, still enforcing version {status.PolicyVersion}:");
            foreach (var error in status.PolicyErrors)
            {
                _out.WriteLine($"                {error}");
            }
        }

        _out.WriteLine();
        _out.WriteLine("Recent app blocks (newest first):");
        if (status.RecentBlocks.Count == 0)
        {
            _out.WriteLine("  none since the service started");
        }

        foreach (var block in status.RecentBlocks)
        {
            var dryRun = block.DryRun ? "  (dry run: not closed)" : string.Empty;
            _out.WriteLine($"  {Local(block.TimeUtc)}  {block.Rule}  {block.ImagePath}  {block.User}{dryRun}");
        }

        return ExitCodes.Success;
    }

    private string DescribePolicy(StatusReport status)
    {
        var loaded = status.PolicyLoadedAtUtc is { } at ? $", in force since {Local(at)}" : string.Empty;
        return status.PolicySource switch
        {
            PolicySource.PolicyFile => $"version {status.PolicyVersion} from policy.json{loaded}",
            PolicySource.LastKnownGood => $"version {status.PolicyVersion} from the last-known-good copy (policy.json is invalid){loaded}",
            _ => "none: no valid policy has been loaded, nothing is enforced",
        };
    }

    private async Task<int> ReloadAsync(CancellationToken cancellationToken)
    {
        var (response, exitCode) = await SendAsync(new ControlRequest(ControlCommands.Reload), cancellationToken).ConfigureAwait(false);
        if (response is null)
        {
            return exitCode;
        }

        if (response.Reload is not { } reload)
        {
            return UnexpectedAnswer();
        }

        if (reload.Errors.Count > 0)
        {
            _err.WriteLine($"policy.json was rejected; still enforcing version {reload.PolicyVersion}:");
            foreach (var error in reload.Errors)
            {
                _err.WriteLine($"  {error}");
            }

            return ExitCodes.Failure;
        }

        _out.WriteLine(reload.Changed
            ? $"Policy version {reload.PolicyVersion} is now in force."
            : $"Policy version {reload.PolicyVersion} is already in force (policy.json has not changed).");
        return ExitCodes.Success;
    }

    private async Task<int> PauseAsync(int minutes, CancellationToken cancellationToken)
    {
        if (minutes < 0 || minutes > ControlChannel.MaxPauseMinutes)
        {
            _err.WriteLine($"Minutes must be from 0 to {ControlChannel.MaxPauseMinutes}.");
            return ExitCodes.Failure;
        }

        var (response, exitCode) = await SendAsync(new ControlRequest(ControlCommands.Pause, minutes), cancellationToken).ConfigureAwait(false);
        if (response is null)
        {
            return exitCode;
        }

        if (response.Pause is not { } pause)
        {
            return UnexpectedAnswer();
        }

        if (pause.PausedUntilUtc is { } until)
        {
            _out.WriteLine($"Enforcement paused until {Local(until)}: apps and websites are not blocked until then.");
            _out.WriteLine("It resumes on its own, also if the service restarts. 'homeguard pause 0' resumes now.");
        }
        else
        {
            _out.WriteLine("Enforcement resumed.");
        }

        return ExitCodes.Success;
    }

    private int ValidatePolicy(string path)
    {
        byte[] bytes;
        try
        {
            var length = new FileInfo(path).Length;
            if (length > PolicyLoader.MaxPolicyBytes)
            {
                _err.WriteLine($"{path} is {length} bytes; the limit is {PolicyLoader.MaxPolicyBytes}.");
                return ExitCodes.Failure;
            }

            bytes = File.ReadAllBytes(path);
        }
        catch (UnauthorizedAccessException)
        {
            _err.WriteLine($"Access denied reading {path}. The HomeGuard data folder is for administrators: use an elevated prompt.");
            return ExitCodes.AccessDenied;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            _err.WriteLine($"{path} not found.");
            return ExitCodes.Failure;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            _err.WriteLine($"Cannot read {path}: {ex.Message}");
            return ExitCodes.Failure;
        }

        var result = PolicyLoader.Load(bytes);
        if (!result.IsValid)
        {
            _err.WriteLine($"{path} is NOT valid ({result.Errors.Count} problem(s)):");
            foreach (var error in result.Errors)
            {
                _err.WriteLine($"  {error}");
            }

            return ExitCodes.Failure;
        }

        var policy = result.Policy;
        var hostNames = HostsSectionRenderer.RenderNames(policy.Web).Count;
        _out.WriteLine($"{path} is valid: policy version {policy.PolicyVersion}, {policy.Apps.Blocked.Count} app rule(s), "
            + $"{policy.Web.BlockedDomains.Count} domain rule(s) ({hostNames} host name(s)).");
        return ExitCodes.Success;
    }

    private int Inspect(string path)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            _err.WriteLine($"Invalid path '{path}': {ex.Message}");
            return ExitCodes.Failure;
        }

        if (!File.Exists(fullPath))
        {
            _err.WriteLine(Directory.Exists(fullPath) ? $"{fullPath} is a folder; give the path of an .exe file." : $"{fullPath} not found.");
            return ExitCodes.Failure;
        }

        string? description = null;
        try
        {
            description = FileVersionInfo.GetVersionInfo(fullPath).FileDescription;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The report shows what could be read.
        }

        var report = ExecutableReport.Create(fullPath, ExecutableInspector.Instance, description);
        if (report.Sha256 is null)
        {
            _err.WriteLine($"Cannot read {fullPath} (access denied or locked). Try an elevated prompt.");
            return ExitCodes.Failure;
        }

        var originalFileName = report.OriginalFileName is null
            ? "(none)"
            : report.OriginalFileNameIsFallback ? $"{report.OriginalFileName}  (file name; no OriginalFilename in the version info)" : report.OriginalFileName;

        _out.WriteLine($"File:               {report.Path}");
        _out.WriteLine($"originalFileName:   {originalFileName}");
        _out.WriteLine($"publisher:          {report.Publisher ?? "(no embedded signature)"}");
        _out.WriteLine($"sha256:             {report.Sha256}");
        _out.WriteLine($"packageFamilyName:  {report.PackageFamilyName ?? "(not a Store app)"}");

        if (report.Notes.Count > 0)
        {
            _out.WriteLine();
            _out.WriteLine("Notes:");
            foreach (var note in report.Notes)
            {
                _out.WriteLine($"  - {note}");
            }
        }

        _out.WriteLine();
        if (report.SuggestedRule is { } rule)
        {
            _out.WriteLine("Suggested rule (add it to \"apps\": { \"blocked\": [ ... ] } in policy.json, then run validate-policy):");
            _out.WriteLine(FormatRule(rule));
        }
        else
        {
            _out.WriteLine("No rule can be suggested: HomeGuard never blocks this program.");
        }

        return ExitCodes.Success;
    }

    internal static string FormatRule(AppRule rule)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            writer.WriteString("label", rule.Label);
            writer.WriteStartObject("match");
            WriteIfSet(writer, "packageFamilyName", rule.Match.PackageFamilyName);
            WriteIfSet(writer, "originalFileName", rule.Match.OriginalFileName);
            WriteIfSet(writer, "publisher", rule.Match.Publisher);
            WriteIfSet(writer, "sha256", rule.Match.Sha256);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WriteIfSet(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is not null)
        {
            writer.WriteString(name, value);
        }
    }

    /// <summary>Sends a request and turns channel failures and refusals into messages and exit codes.</summary>
    private async Task<(ControlResponse? Response, int ExitCode)> SendAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        ControlResponse response;
        try
        {
            response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (ControlChannelException ex)
        {
            _err.WriteLine(ex.Message);
            return (null, ex.Failure == ControlFailure.AccessDenied ? ExitCodes.AccessDenied : ExitCodes.ServiceUnreachable);
        }

        if (!response.Ok)
        {
            _err.WriteLine($"The service refused the request: {response.Error ?? "no reason given"}");
            return (null, ExitCodes.Failure);
        }

        return (response, ExitCodes.Success);
    }

    private int UnexpectedAnswer()
    {
        _err.WriteLine("The service sent an unexpected answer. Is homeguard.exe the same version as the service?");
        return ExitCodes.ServiceUnreachable;
    }

    private string Local(DateTimeOffset utc) =>
        TimeZoneInfo.ConvertTime(utc, _time.LocalTimeZone).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static int MinutesLeft(DateTimeOffset until, DateTimeOffset now) =>
        Math.Max(1, (int)Math.Ceiling((until - now).TotalMinutes));
}
