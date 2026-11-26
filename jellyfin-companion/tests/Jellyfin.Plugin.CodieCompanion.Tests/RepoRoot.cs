namespace Jellyfin.Plugin.CodieCompanion.Tests;

/// <summary>
/// Locates the jellyfin-companion repo root (the folder holding Codie.Companion.sln) by
/// walking up from the test binary. Tests never assume a working directory.
/// </summary>
internal static class RepoRoot
{
    public static string Value { get; } = Find();

    private static string Find()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Codie.Companion.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            "Could not locate Codie.Companion.sln above " + AppContext.BaseDirectory);
    }
}
