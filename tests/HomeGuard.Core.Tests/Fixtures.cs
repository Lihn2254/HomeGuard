namespace HomeGuard.Core.Tests;

/// <summary>Locates the shared schema/ and testdata/ folders copied next to the test binaries.</summary>
internal static class Fixtures
{
    public static string Root => AppContext.BaseDirectory;

    public static string SchemaPath => Path.Combine(Root, "schema", "policy.schema.json");

    public static string ValidPolicies => Path.Combine(Root, "testdata", "policies", "valid");

    public static string InvalidPolicies => Path.Combine(Root, "testdata", "policies", "invalid");

    public static string InvalidExpectationsPath => Path.Combine(Root, "testdata", "policies", "invalid-expectations.json");

    public static string Hosts => Path.Combine(Root, "testdata", "hosts");

    public static TheoryData<string> FileNames(string directory, string pattern = "*.json")
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.GetFiles(directory, pattern).Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetFileName(file));
        }

        return data;
    }
}
