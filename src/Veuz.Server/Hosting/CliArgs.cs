namespace Veuz.Server.Hosting;

internal sealed record CliParseResult(
    IReadOnlyDictionary<string, string?> Settings,
    string[] RemainingArgs,
    bool ShowHelp = false,
    string? Error = null);

/// <summary>
/// Parses <c>veuz-dotnet [path] [--port &lt;port&gt;] [--no-open]</c> into configuration
/// overrides so the server's <see cref="VeuzOptions"/> stay the single source of truth.
/// </summary>
internal static class CliArgs
{
    public const string Usage = """
        Usage: veuz-dotnet [path] [options]

        Open only trusted repositories. MSBuild and analyzers can run code during analysis.

        Arguments:
          path            Path to a local git repository (defaults to the current directory).

        Options:
          --port <port>   Loopback port to listen on 127.0.0.1 (defaults to a free port).
          --no-open       Do not open the default browser on startup.
          -h, --help      Show this help message.
        """;

    public static CliParseResult Parse(string[] args)
    {
        var settings = new Dictionary<string, string?>();
        var remaining = new List<string>();
        string? targetPath = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg is "-h" or "--help")
            {
                return new CliParseResult(settings, [.. remaining], ShowHelp: true);
            }

            if (arg == "--no-open")
            {
                settings[$"{VeuzOptions.SectionName}:{nameof(VeuzOptions.OpenBrowser)}"] = "false";
                continue;
            }

            if (arg.StartsWith("--port=", StringComparison.Ordinal) || arg == "--port")
            {
                string rawPort;
                if (arg.StartsWith("--port=", StringComparison.Ordinal))
                {
                    rawPort = arg["--port=".Length..];
                }
                else if (i + 1 < args.Length)
                {
                    rawPort = args[++i];
                }
                else
                {
                    return new CliParseResult(settings, [.. remaining], Error: "Missing value for --port.");
                }

                if (!int.TryParse(rawPort, out var port) || port is < 0 or > 65535)
                {
                    return new CliParseResult(settings, [.. remaining], Error: $"Invalid port '{rawPort}'. Expected 0-65535.");
                }

                settings[$"{VeuzOptions.SectionName}:{nameof(VeuzOptions.Port)}"] = port.ToString();
                continue;
            }

            if (!arg.StartsWith('-') && targetPath is null)
            {
                targetPath = Path.GetFullPath(arg);
                settings[$"{VeuzOptions.SectionName}:{nameof(VeuzOptions.TargetPath)}"] = targetPath;
                continue;
            }

            remaining.Add(arg);
        }

        return new CliParseResult(settings, [.. remaining]);
    }
}
