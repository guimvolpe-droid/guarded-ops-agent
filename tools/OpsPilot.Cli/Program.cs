using OpsPilot.Cli;

var command = args.FirstOrDefault() ?? "eval";
if (command != "eval")
{
    Console.Error.WriteLine("Usage: dotnet run --project tools/OpsPilot.Cli -- eval");
    return 2;
}

var root = FindRepoRoot();
var runner = new EvalRunner(
    Path.Combine(root, "eval", "scenarios"),
    Path.Combine(root, "data", "fixtures", "replay"));

var report = await runner.RunAsync();
var markdown = EvalRunner.RenderMarkdown(report);
var outputPath = Path.Combine(root, "eval", "results.md");
await File.WriteAllTextAsync(outputPath, markdown);

Console.WriteLine(markdown);
Console.WriteLine($"Written to {outputPath}");

if (!report.MatchesExpectations)
{
    Console.Error.WriteLine("Eval drifted from the documented expectations (including expected failures).");
    return 1;
}
return 0;

static string FindRepoRoot()
{
    foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
    {
        var dir = new DirectoryInfo(start);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "eval", "scenarios")))
                return dir.FullName;
            dir = dir.Parent;
        }
    }
    throw new DirectoryNotFoundException("Could not locate the repo root (eval/scenarios).");
}
