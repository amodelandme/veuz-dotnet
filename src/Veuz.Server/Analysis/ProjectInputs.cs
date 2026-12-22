using System.Text;
using System.Text.Json;
using Veuz.Server.Cli;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Analysis;

internal static class ProjectInputs
{
    // Evaluate items without building targets before MSBuildWorkspace follows references.
    // MSBuild evaluation itself still requires a trusted repo.
    public static async Task ValidateAsync(
        TargetRepo repo, HashSet<string> projects, ICliProcessRunner runner, CancellationToken ct)
    {
        var pending = new Queue<string>(projects);
        while (pending.TryDequeue(out var project))
        {
            ct.ThrowIfCancellationRequested();
            await using var process = runner.Start(new CliProcessInvocation("dotnet",
                ["msbuild", project, "-nologo", "-verbosity:quiet", "-getItem:Compile,ProjectReference"],
                repo.RootPath, new Dictionary<string, string?> { ["DOTNET_NOLOGO"] = "1" }));
            var output = new StringBuilder();
            await foreach (var line in process.ReadStandardOutputLinesAsync(ct)) output.AppendLine(line);
            if (await process.WaitForExitAsync(ct) != 0)
                throw new InvalidDataException($"Unable to evaluate {repo.ToRelativePath(project)}.");

            using var result = JsonDocument.Parse(output.ToString());
            foreach (var group in result.RootElement.GetProperty("Items").EnumerateObject())
            {
                foreach (var item in group.Value.EnumerateArray())
                {
                    ct.ThrowIfCancellationRequested();
                    var path = item.GetProperty("FullPath").GetString();
                    if (path is null || !repo.TryResolvePath(path, out var resolved))
                        throw new InvalidDataException("Project input outside the Target Repo.");
                    if (group.Name == "ProjectReference" && projects.Add(resolved)) pending.Enqueue(resolved);
                }
            }
        }
    }
}
