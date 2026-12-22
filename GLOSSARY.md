# veuz-dotnet

A visual agentic coding workbench that turns terminal-based engineering workflows into an interactive browser interface for any repository, with first-class support for C#/.NET 10+.

## Language

**Target Repo**:
The local git repository that `veuz-dotnet` is opened against for a **Session**.
_Avoid_: Project, workspace, codebase

**Session**:
A single feature or task workflow run against a **Target Repo**, tracking its conversation transcript, inline ADR comments, and progress across pipeline stages.
_Avoid_: Run, thread, workspace

**Agent Runner**:
An external coding-agent CLI (such as Codex or Gemini CLI) that `veuz-dotnet` invokes to execute workflow **Skills** against a **Target Repo**.
_Avoid_: Provider, engine, backend

**Stage**:
One of the five non-linear views in the workflow sidebar (`Grill & ADR`, `Spec & Tickets`, `Live Work`, `Code Analysis`, `Final Review`), which a user can enter in any order.
_Avoid_: Step, phase, tab

**Skill**:
A reusable prompt-and-procedure bundle shipped with `veuz-dotnet` (for C#/.NET 10+ or other languages) that guides an **Agent Runner** through a specific engineering task.
_Avoid_: Workflow file, macro, prompt template

**Code Analyzer**:
A language-specific static analysis module plugged into the `Code Analysis` **Stage** (starting with the built-in Roslyn analyzer for `.NET` **Target Repos**).
_Avoid_: Linter, scanner, diagnostic plugin
