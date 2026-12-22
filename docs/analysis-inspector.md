# Symbol & Dependency Inspector

Choose a finding or a symbol in Code Analysis. The graph shows direct calls and constructor invocations resolved by Roslyn, including calls from unchanged source. Coupling counts distinct neighbors in the loaded code and excludes self-calls. Stability is incoming divided by incoming plus outgoing, or N/A for an isolated symbol. External library implementations and dynamic dispatch are outside the scan.

## Boundary rules

Use **Boundary rules** in Code Analysis to configure project and namespace restrictions for the current Session. The inspector highlights forbidden calls and other dependencies flagged by those rules. Repeated references to the same symbol count once. If multiple rules flag a dependency, the edge shows the first rule and the diagnostics list shows each violation. Select **Include violations outside changed lines** to inspect existing violations.

Suggested Fix shows a preview only. Boundary previews use placeholder abstractions such as `port` or `IRow`. Check that the abstraction exists and preserves behavior before adopting the change. Diagnostic previews cover missing semicolons, selected unused declarations and methods, and CA1822. Refresh after editing to recompute the graph.
