namespace Veuz.Server.TargetRepos;

/// <summary>
/// Holds the Target Repo for the running server. A singleton so later work (the repo
/// switcher) has one place to change it.
/// </summary>
public sealed class TargetRepoContext(TargetRepo? current)
{
    /// <summary>The open Target Repo, or <c>null</c> when launched outside a git repository.</summary>
    public TargetRepo? Current { get; } = current;
}
