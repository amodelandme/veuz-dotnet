# Symbol & Dependency Inspector

Choose a finding or a symbol in Code Analysis. The graph shows direct calls and constructor invocations resolved by Roslyn, including calls from unchanged source. Coupling counts distinct neighbors in the loaded code and excludes self-calls. Stability is incoming divided by incoming plus outgoing, or N/A for an isolated symbol. External library implementations and dynamic dispatch are outside the scan.

## Forbidden calls

Configure the server with ASP.NET Core environment variables before launching it. For example, these settings flag calls from Domain to Storage, including child namespaces.

```sh
export Veuz__Boundaries__DOMAIN01__FromNamespace=Domain
export Veuz__Boundaries__DOMAIN01__ToNamespace=Storage
export Veuz__Boundaries__DOMAIN01__ReplacementReceiver=Ports.Store
```

Use a separate rule ID for each restriction. Each side needs a namespace or an exact assembly name (`FromAssembly` or `ToAssembly`). If both are specified they must both match. The first matching rule in configuration key order labels the edge. Changed call sites also appear in Architecture. Settings apply to all Target Repos opened by this server.

Suggested Fix shows a preview only. Boundary previews use the configured receiver or a placeholder named `port`. Check that the abstraction exists and preserves behavior before adopting the change. Diagnostic previews cover missing semicolons, selected unused declarations and methods, and CA1822. Refresh after editing to recompute the graph.
