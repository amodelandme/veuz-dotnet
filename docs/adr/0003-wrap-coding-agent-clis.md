# Wrap Existing Coding-Agent CLIs

`veuz-dotnet` will run AI coding work by wrapping existing coding-agent CLIs (starting with Codex and Gemini CLI) behind an internal adapter boundary, passing bundled skills and MCP configuration to the CLI and streaming structured output into the UI.

## Considered Options

- **Build an embedded LLM/MCP agent loop in C#**: Full event-level control, but requires building and maintaining an entire coding agent (shell execution, file editing, sandboxing, context management) plus direct API billing instead of reusing CLI subscriptions.
- **Passive file-watching companion**: Minimal backend, but cannot launch sessions, supply bundled skills/MCPs, or drive agent turns directly from the UI.
