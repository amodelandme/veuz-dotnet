# Store Session State Outside Target Repositories

`viz-dotnet` will store its working session state (grilling transcripts, inline ADR comment sidecars, stage progress, and unsent drafts) in a user-level data directory outside the target repository (e.g., `~/.local/share/viz-dotnet/`). Real project deliverables—ADRs, `GLOSSARY.md`, source code, tests, and GitHub issues—remain in the target repository and its issue tracker as usual.

## Considered Options

- **In-repo `.workflow/` or `.viz-dotnet/` folder**: Dropped because it leaves untracked files or requires `.gitignore` modifications in every repository `viz-dotnet` opens.
