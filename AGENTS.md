# veuz-dotnet

A local .NET 10+ visual agentic workflow workbench with a React + Vite UI compiled into `wwwroot/`.

## Collaboration & Mentor Mode

- Explain engineering and architectural decisions in plain, simple terms as we go—teach *why*, not just *what*.
- The maintainer is a backend .NET developer strengthening frontend skills: use backend/.NET analogies when introducing React, CSS, or browser concepts.
- Flag non-obvious trade-offs and security implications before implementing them.

## Architecture & Boundaries

- Follow `GLOSSARY.md` vocabulary and `docs/adr/` decisions; flag any conflict before overriding.
- **Zero target-repo clutter:** Never write `veuz-dotnet` session state, skill folders, or Node/React artifacts into a **Target Repo**.
- **Thin frontend, smart backend:** Keep repo I/O, git, `gh`, Roslyn analysis, and **Agent Runner** orchestration in `.NET`. React renders state and dispatches user actions.

## .NET Standards

- Prefer small, cohesive modules with narrow public seams; avoid leaking Roslyn or CLI runner internals across boundaries.
- Pass `CancellationToken` through all async paths; dispose all `IDisposable` / `IAsyncDisposable` resources cleanly.
- **Security:** Canonicalize and validate every file path against the **Target Repo** or session root (prevent path traversal). Always pass external process arguments (`git`, `gh`, `codex`, `gemini`) via `ProcessStartInfo.ArgumentList`—never shell string interpolation. Bind the local server to `127.0.0.1` only.

## React & TypeScript Standards

- Use strict TypeScript (no `any`). Keep components small, readable, and single-purpose.
- **Security:** Never use `dangerouslySetInnerHTML` on unescaped Markdown, diffs, or agent output—use safe Markdown rendering with sanitization.
- Follow the Precision Graphite design tokens (`#111113` canvas, `#18181B` panels, `#27272A` 1px borders, `#6366F1` accent; no neon glows).

## UI Mockups (Reference)

Visual references for the 5 stages live in `docs/` (`03` and `04` are the canonical Precision Graphite theme; apply that same theme to `01`, `02`, and `05`):

- `docs/01-grill-and-adr.jpg` — Stage 1: Grill & ADR
- `docs/02-spec-and-tickets-kanban.jpg` — Stage 2: Spec & Tickets (plus Triage tab)
- `docs/03-live-work-precision-graphite.jpg` — Stage 3: Live Work
- `docs/04-roslyn-analysis-precision-graphite.jpg` — Stage 4: Code Analysis (Roslyn)
- `docs/05-final-review-and-pr.jpg` — Stage 5: Final Review & PR

## Verification

- Run `dotnet test` and frontend typecheck/build before claiming a task is done. *(Update with exact commands once scaffolded.)*

## Agent skills

### Issue tracker

Issues and specs are tracked as GitHub Issues in `amodelandme/veuz-dotnet` via `gh`. See `docs/agents/issue-tracker.md`.

### Triage labels

Default canonical labels (`needs-triage`, `needs-info`, `ready-for-agent`, `ready-for-human`, `wontfix`). See `docs/agents/triage-labels.md`.

### Domain docs

Single-context layout (`GLOSSARY.md` and `docs/adr/` at repo root). See `docs/agents/domain.md`.
