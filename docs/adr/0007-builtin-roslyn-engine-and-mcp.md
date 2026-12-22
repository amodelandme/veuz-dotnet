# Built-In Roslyn Analysis Engine and MCP Server

`veuz-dotnet` will ship a built-in Roslyn analysis library (`MSBuildWorkspace` / semantic model) that both powers the **Code Analysis** UI directly and exposes the same analysis tools over MCP to the active **Agent Runner**. For v1, architecture boundary checks will use explicit project/namespace dependency rules rather than parsing freeform ADR prose, with richer Roslyn rules added iteratively.

## Considered Options

- **External third-party Roslyn MCP server**: Reduces initial Roslyn code, but requires managing an extra binary and does not guarantee the structured call-graph, coupling, diff-scoped diagnostic, and boundary-rule payloads needed by Stage 4.

## Consequences

- Loading large `.sln` files with `MSBuildWorkspace` is non-trivial in time and memory, so Roslyn workspace loading must run lazily in the background when a `.NET` **Target Repo** is opened rather than blocking CLI startup.
