# React + Vite Frontend Compiled into wwwroot

We will build the `veuz-dotnet` UI with React and Vite, compiled into static assets inside the .NET server's `wwwroot/` folder. At runtime, `veuz-dotnet` remains a single self-contained .NET tool with no Node.js dependency and zero impact on target repositories.

## Considered Options

- **Blazor**: Familiar C# stack, but the five planned views rely heavily on interactive node graphs, diff viewers, and block-anchored markdown comments that require JavaScript libraries and painful JS interop.
- **Plain HTML + CSS + vanilla JS**: Zero build tooling, but managing live state across five interactive views (Kanban, DAG, call graph, diff editor, transcript) quickly becomes brittle.
