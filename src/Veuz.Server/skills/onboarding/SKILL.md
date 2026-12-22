---
name: onboarding
description: Interview the developer about a greenfield Target Repo and generate a tailored AGENTS.md in place.
---

# Greenfield Repository Onboarding

This Target Repo has neither `AGENTS.md` nor `CLAUDE.md`. Guide the developer through a concise onboarding interview and generate a tailored `AGENTS.md` at the repository root.

## Rules

- Do **not** copy `veuz-dotnet` skill folders, MCP config files, or session state into the Target Repo.
- Read any existing files (`GLOSSARY.md`, `docs/` or `Docs/`, project manifests, solution files) in place before asking questions.
- Ask focused questions in small batches about:
  1. Product goal and domain vocabulary.
  2. Tech stack, runtime versions, and build/test commands.
  3. Architectural boundaries and coding standards.
  4. Security or operational constraints.
- Once confirmed, write a concise, actionable `AGENTS.md` at the root of the Target Repo.
