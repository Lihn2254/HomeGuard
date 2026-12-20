using System.Text.Json;
using HomeGuard.Core.Policies;
using Shouldly;

namespace HomeGuard.Core.Tests.Policies;

/// <summary>Runs the shared fixtures in testdata/policies (the same files the hub tests will use).</summary>
public class PolicyFixtureTests
{
    public static TheoryData<string> ValidFiles => Fixtures.FileNames(Fixtures.ValidPolicies);

    public static TheoryData<string> InvalidFiles => Fixtures.FileNames(Fixtures.InvalidPolicies);

    [Theory]
    [MemberData(nameof(ValidFiles))]
    public void Valid_fixture_loads(string file)
    {
        var result = PolicyLoader.LoadFile(Path.Combine(Fixtures.ValidPolicies, file));

        result.IsValid.ShouldBeTrue(string.Join(Environment.NewLine, result.Errors));
        result.Policy.SchemaVersion.ShouldBe(1);
    }

    [Theory]
    [MemberData(nameof(ValidFiles))]
    public void Valid_fixture_round_trips_through_the_model(string file)
    {
        // Model -> JSON must still satisfy the schema, and a second trip must be stable.
        // Together with UnmappedMemberHandling.Disallow this keeps the C# records and the schema in step.
        var first = PolicyLoader.LoadFile(Path.Combine(Fixtures.ValidPolicies, file));
        first.IsValid.ShouldBeTrue();

        var json = PolicyLoader.Serialize(first.Policy);
        var second = PolicyLoader.Load(System.Text.Encoding.UTF8.GetBytes(json));

        second.IsValid.ShouldBeTrue(string.Join(Environment.NewLine, second.Errors));
        PolicyLoader.Serialize(second.Policy).ShouldBe(json);
    }

    [Theory]
    [MemberData(nameof(InvalidFiles))]
    public void Invalid_fixture_is_rejected_with_an_error_naming_the_field(string file)
    {
        var expected = Expectations()[file];

        var result = PolicyLoader.LoadFile(Path.Combine(Fixtures.InvalidPolicies, file));

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(
            e => e.Kind == expected.Kind && e.Path == expected.Path,
            $"Expected a {expected.Kind} error at '{expected.Path}'. Got:{Environment.NewLine}{string.Join(Environment.NewLine, result.Errors)}");
        result.Errors.ShouldAllBe(e => !string.IsNullOrWhiteSpace(e.Message));
    }

    [Fact]
    public void Every_invalid_fixture_has_an_expectation_and_vice_versa()
    {
        var files = Directory.GetFiles(Fixtures.InvalidPolicies, "*.json").Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToList();
        var listed = Expectations().Keys.Order(StringComparer.Ordinal).ToList();

        listed.ShouldBe(files);
    }

    [Fact]
    public void Embedded_schema_matches_the_shared_schema_file()
    {
        PolicySchema.ReadText().ReplaceLineEndings().ShouldBe(File.ReadAllText(Fixtures.SchemaPath).ReplaceLineEndings());
    }

    private static Dictionary<string, (PolicyErrorKind Kind, string Path)> Expectations()
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(Fixtures.InvalidExpectationsPath));
        return document.RootElement.EnumerateObject()
            .Where(p => !p.Name.StartsWith('$'))
            .ToDictionary(
                p => p.Name,
                p => (Enum.Parse<PolicyErrorKind>(p.Value.GetProperty("kind").GetString()!, ignoreCase: true),
                      p.Value.GetProperty("path").GetString()!));
    }
}
