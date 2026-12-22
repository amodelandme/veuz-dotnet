# Local .NET Server for the Workflow UI

We will run `veuz-dotnet` as a local .NET web server (`localhost`) rather than a zero-server static HTML file. This lets the app read and write repo files directly, push live updates to the browser without manual refreshes, and avoid browser folder-picker permissions and copy-paste handoffs.

## Considered Options

- **Zero-server static HTML file**: Dropped because browser security blocks direct file access, requiring manual folder picking, manual reloads, and copy-pasting feedback back into agent chat.
