# Runtime Injection of Bundled Skills and MCP Config

`veuz-dotnet` will inject its bundled workflow skills and MCP server configuration into the **Agent Runner** (Codex or Gemini CLI) at runtime rather than copying skill or MCP files into the **Target Repo**. Existing repo files (`AGENTS.md`, `CLAUDE.md`, `GLOSSARY.md`, `docs/` or `Docs/`) are read in place. If a greenfield **Target Repo** has neither `AGENTS.md` nor `CLAUDE.md`, a bundled onboarding skill interviews the user about the project and tech stack to generate a tailored `AGENTS.md`.

## Considered Options

- **Copy skills and MCP configs into each Target Repo**: Makes skills available when running CLIs outside `veuz-dotnet`, but pollutes target repositories and causes skill version drift across repos.
