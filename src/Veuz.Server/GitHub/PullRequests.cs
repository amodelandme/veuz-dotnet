using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Veuz.Server.Cli;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.GitHub;

internal static class PullRequests
{
    internal sealed record Draft(string SessionId, string Repository, string Head, string Branch, string Title, string Body);
    private sealed record OpenPr(int Number, bool IsCrossRepository);

    public static async Task<IResult> PublishAsync(Draft draft, TargetRepoContext context,
        GitClient git, ICliProcessRunner runner, CancellationToken ct)
    {
        var snapshot = context.GetSnapshot();
        if (snapshot.Repo is not { } repo) return Results.Problem("No Target Repo is open.", statusCode: 404);
        if (string.IsNullOrWhiteSpace(draft.Body) || string.IsNullOrWhiteSpace(draft.Title)
            || draft.Title.Any(char.IsControl) || string.IsNullOrWhiteSpace(draft.Branch))
            return Results.Problem("A branch, title and Markdown body are required.", statusCode: 400);

        try
        {
            if (snapshot.Session?.SessionId != draft.SessionId
                || await git.BranchAsync(repo, ct) != draft.Branch
                || (await git.ReviewOutputAsync(repo, ["rev-parse", "HEAD"], ct)).Trim() != draft.Head)
                return Results.Problem("The checkout changed. Refresh Final Review.", statusCode: 409);

            var repository = await Gh(["repo", "view", "--json", "nameWithOwner", "--jq", ".nameWithOwner"]);
            if (repository != draft.Repository)
                return Results.Problem("GitHub repository changed. Refresh Final Review.", statusCode: 409);
            var remote = await Gh(["api", $"repos/{{owner}}/{{repo}}/branches/{Uri.EscapeDataString(draft.Branch)}",
                "--jq", ".commit.sha"]);
            if (remote != draft.Head)
                return Results.Problem("Push the reviewed commit before publishing.", statusCode: 409);

            var json = await Gh(["pr", "list", "--repo", repository, "--head", draft.Branch,
                "--state", "open", "--json", "number,isCrossRepository"]);
            var open = JsonSerializer.Deserialize<OpenPr[]>(json, JsonSerializerOptions.Web)
                ?? throw new JsonException();
            var matches = open.Where(pr => !pr.IsCrossRepository).ToArray();
            if (matches.Length > 1)
                return Results.Problem("Multiple open PRs use this branch. Select one on GitHub.", statusCode: 409);

            List<string> args = matches.Length == 0
                ? ["pr", "create", "--head", draft.Branch, "--title", draft.Title]
                : ["pr", "edit", matches[0].Number.ToString()];
            args.AddRange(["--repo", repository, "--body-file", "-"]);
            var output = await Gh(args, draft.Body);
            if (!Uri.TryCreate(output, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
                return Results.Problem("Check GitHub. The command succeeded but returned no PR link.", statusCode: 502);
            return matches.Length == 0
                ? Results.Created(url, new { url, status = "created" })
                : Results.Ok(new { url, status = "updated" });
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or JsonException)
        {
            return Results.Problem("Check GitHub CLI authentication, branch and repository permissions.",
                title: "Unable to publish PR.", statusCode: 502);
        }

        async Task<string> Gh(IReadOnlyList<string> arguments, string? input = null)
        {
            await using var process = runner.Start(new("gh", arguments, repo.RootPath,
                new Dictionary<string, string?> { ["GH_PROMPT_DISABLED"] = "1", ["NO_COLOR"] = "1" }, input));
            var output = new StringBuilder();
            await foreach (var line in process.ReadStandardOutputLinesAsync(ct)) output.AppendLine(line);
            var error = await process.ReadStandardErrorAsync(ct);
            if (await process.WaitForExitAsync(ct) != 0)
                throw new IOException(string.IsNullOrWhiteSpace(error) ? "GitHub CLI failed." : error.Trim());
            return output.ToString().Trim();
        }
    }
}
