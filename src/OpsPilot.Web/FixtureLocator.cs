namespace OpsPilot.Web;

/// <summary>
/// Finds the replay fixtures directory: explicit config first, then a walk up from the
/// app base directory and from the working directory. Dev runs, tests and the container
/// all start in different places.
/// </summary>
public static class FixtureLocator
{
    public static string Resolve(string? configuredDirectory)
    {
        if (configuredDirectory is not null)
        {
            if (Directory.Exists(configuredDirectory))
                return configuredDirectory;
            throw new DirectoryNotFoundException($"Configured Llm:FixturesDir '{configuredDirectory}' does not exist.");
        }

        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                var candidate = Path.Combine(dir.FullName, "data", "fixtures", "replay");
                if (Directory.Exists(candidate))
                    return candidate;
                dir = dir.Parent;
            }
        }
        throw new DirectoryNotFoundException(
            "Could not locate data/fixtures/replay. Set Llm:FixturesDir explicitly.");
    }
}
