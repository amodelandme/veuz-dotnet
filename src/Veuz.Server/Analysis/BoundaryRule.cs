using Veuz.Server.Sessions;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Analysis;

internal sealed record BoundaryRule(string Id, string Scope, string From, string To, string Action)
{
    public static async Task<IResult> SaveAsync(BoundaryRule[] rules, TargetRepoContext context,
        SessionJsonSidecarStore<BoundaryRule[]> store, CodeAnalysis analysis, CancellationToken ct)
    {
        if (context.Current is not { } repo) return Results.Problem("No Target Repo is open.", statusCode: 404);
        if (rules.Any(r => r is null || !Valid(r.Id) || !Valid(r.From) || !Valid(r.To)
            || r.Scope is not ("project" or "namespace") || r.Action is not ("allow" or "forbid"))
            || rules.DistinctBy(r => r.Id).Count() != rules.Length)
            return Results.Problem("Use unique rule IDs and non-empty, single-line names up to 120 characters.", statusCode: 400);

        await store.UpdateAsync(repo, _ => (rules, true), ct);
        analysis.Refresh(repo);
        return Results.Ok(rules);

        static bool Valid(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 120
            && value == value.Trim() && !value.Any(char.IsControl);
    }

    public bool Matches(string name, string pattern) =>
        name == pattern || (Scope == "namespace" && name.StartsWith(pattern + ".", StringComparison.Ordinal));
}
