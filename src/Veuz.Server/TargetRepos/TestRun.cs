using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Veuz.Server.Cli;
using Veuz.Server.FileSystem;
using Veuz.Server.Sessions;

namespace Veuz.Server.TargetRepos;

internal sealed record TestUpdate(string Status, string? Output = null, string? Name = null, string? Outcome = null);

internal static class TestRun
{
    public static async IAsyncEnumerable<TestUpdate> Events(TargetRepo repo, SessionStore store,
        ICliProcessRunner runner, [EnumeratorCancellation] CancellationToken ct)
    {
        var root = store.GetSessionDirectory(repo);
        if (!PathContainment.TryResolve(root, $"tests-{Guid.NewGuid():N}", out var directory))
            throw new InvalidDataException("Invalid results directory.");
        Directory.CreateDirectory(directory);
        try
        {
            yield return new("progress", "Starting dotnet test…");
            await using var process = runner.Start(new("dotnet",
                ["test", "--logger", "console;verbosity=normal", "--logger", "trx", "--results-directory", directory],
                repo.RootPath, new Dictionary<string, string?> { ["DOTNET_CLI_UI_LANGUAGE"] = "en-US" }));
            await foreach (var line in process.ReadStandardOutputLinesAsync(ct))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                yield return new("progress", line);
                if (LiveResult(line) is { } result) yield return result;
            }

            var exit = await process.WaitForExitAsync(ct);
            var error = await process.ReadStandardErrorAsync(ct);
            if (!string.IsNullOrWhiteSpace(error)) yield return new("progress", error);

            // Use the structured report for outcomes, independent of console language and formatting.
            var count = 0;
            var failed = false;
            foreach (var file in Directory.EnumerateFiles(directory, "*.trx"))
            {
                if (!PathContainment.TryResolve(root, file, out var path)) throw new InvalidDataException();
                await foreach (var result in ReadReport(path, ct))
                {
                    failed |= result.Status == "failed";
                    count++;
                    yield return result;
                }
            }
            if (exit != 0 && !failed) yield return new("error", $"dotnet test exited with code {exit}.");
            else if (count == 0) yield return new("error", "No test results were produced.");
            else yield return new("complete");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Normal VSTest output ends a result line with the elapsed time in brackets.
    // These counts are provisional until the TRX report replaces them.
    private static TestUpdate? LiveResult(string line)
    {
        var text = line.Trim();
        var end = text.LastIndexOf(" [", StringComparison.Ordinal);
        var space = text.IndexOf(' ');
        if (space < 0 || end <= space + 1 || !text.EndsWith(']')) return null;
        var status = text[..space];
        return status is "Passed" or "Failed" or "Skipped"
            ? new("live", Name: text[(space + 1)..end], Outcome: status.ToLowerInvariant()) : null;
    }

    private static async IAsyncEnumerable<TestUpdate> ReadReport(string path, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        var report = await XDocument.LoadAsync(stream, LoadOptions.None, ct);
        XNamespace ns = report.Root!.Name.Namespace;
        foreach (var test in report.Descendants(ns + "UnitTestResult"))
        {
            ct.ThrowIfCancellationRequested();
            var status = (string?)test.Attribute("outcome") switch
            {
                "Passed" => "passed",
                "NotExecuted" => "skipped",
                _ => "failed",
            };
            var output = test.Element(ns + "Output");
            var details = output is null || status != "failed" ? null : string.Join("\n",
                output.Descendants().Where(e => !e.HasElements).OrderByDescending(e => e.Parent?.Name == ns + "ErrorInfo")
                    .Select(e => e.Value));
            yield return new(status, details, (string?)test.Attribute("testName") ?? "Unnamed test");
        }
    }
}
