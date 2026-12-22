# veuz-dotnet Owns Canonical Session History for Mid-Session Runner Switching

Users can switch **Agent Runners** (Codex ↔ Gemini CLI) and models at any point in a **Session**. Because external CLIs do not share conversation state with each other, `veuz-dotnet` maintains the canonical **Session** transcript and generates a structured context handoff whenever the active runner or model changes.

## Considered Options

- **Rely on each CLI's native session persistence**: Simpler per-CLI integration, but locks a session to a single vendor/CLI once started and loses conversation context on switch.
