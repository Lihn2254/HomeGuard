namespace HomeGuard.Core.Apps;

/// <summary>Recognises Microsoft Store (MSIX/AppX) install folders in executable paths.</summary>
public static class PackagePaths
{
    /// <summary>
    /// Derives the package family name from a path inside a package's install folder. Store apps
    /// install to a folder named after the package full name,
    /// <c>Name_Version_Architecture_ResourceId_PublisherId</c> (e.g. under
    /// <c>C:\Program Files\WindowsApps</c>), and the family name is <c>Name_PublisherId</c>.
    /// System apps under <c>%windir%\SystemApps</c> use the family name itself as the folder name.
    /// </summary>
    public static bool TryGetPackageFamilyName(string path, out string? packageFamilyName)
    {
        packageFamilyName = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var segments = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);

        // The innermost package folder wins (the last segment is the file itself).
        for (var i = segments.Length - 2; i >= 0; i--)
        {
            var parts = segments[i].Split('_');
            if (parts.Length == 5 && IsPackageName(parts[0]) && Version.TryParse(parts[1], out _) && IsPublisherId(parts[4]))
            {
                packageFamilyName = parts[0] + "_" + parts[4];
                return true;
            }

            if (parts.Length == 2 && i > 0 && IsPackageName(parts[0]) && IsPublisherId(parts[1])
                && string.Equals(segments[i - 1], "SystemApps", StringComparison.OrdinalIgnoreCase))
            {
                packageFamilyName = segments[i];
                return true;
            }
        }

        return false;
    }

    // Package names: 3-50 characters of letters, digits, '.' and '-'.
    private static bool IsPackageName(string value) =>
        value.Length is >= 3 and <= 50 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-');

    // Publisher ids: 13 characters of Crockford base32, lower case.
    private static bool IsPublisherId(string value) =>
        value.Length == 13 && value.All(c => char.IsAsciiDigit(c) || char.IsAsciiLetterLower(c));
}
