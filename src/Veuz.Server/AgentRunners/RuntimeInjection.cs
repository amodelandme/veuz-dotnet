using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Veuz.Server.FileSystem;

namespace Veuz.Server.AgentRunners;

/// <summary>
/// Builds runtime-only Skill and MCP injection artifacts outside the Target Repo (ADR-0005).
/// </summary>
internal static partial class RuntimeInjection
{
    public static string? FormatSkillsBlock(IReadOnlyList<BundledSkill>? skills)
    {
        if (skills is null || skills.Count == 0)
        {
            return null;
        }

        var builder = new StringBuilder();
        builder.AppendLine("## Bundled veuz-dotnet Skills (Runtime Injected)");
        foreach (var skill in skills)
        {
            builder.AppendLine();
            builder.Append("### Skill: ");
            builder.AppendLine(skill.Id);
            builder.AppendLine(skill.Instructions.Trim());
        }

        return builder.ToString();
    }

    public static string ComposePromptWithSkills(string prompt, IReadOnlyList<BundledSkill>? skills)
    {
        var skillsBlock = FormatSkillsBlock(skills);
        if (skillsBlock is null)
        {
            return prompt;
        }

        return $"{skillsBlock}\n\n## User Request\n{prompt}";
    }

    public static IReadOnlyList<string> BuildCodexMcpOverrides(IReadOnlyList<McpServerConfig>? servers)
    {
        if (servers is null || servers.Count == 0)
        {
            return [];
        }

        var args = new List<string>();
        foreach (var server in servers)
        {
            ValidateMcpServer(server);
            var prefix = $"mcp_servers.{server.Name}";

            if (!string.IsNullOrWhiteSpace(server.Command))
            {
                args.Add("-c");
                args.Add($"{prefix}.command={QuoteTomlString(server.Command)}");

                if (server.Args.Count > 0)
                {
                    var items = string.Join(", ", server.Args.Select(QuoteTomlString));
                    args.Add("-c");
                    args.Add($"{prefix}.args=[{items}]");
                }
            }
            else if (!string.IsNullOrWhiteSpace(server.Url))
            {
                args.Add("-c");
                args.Add($"{prefix}.url={QuoteTomlString(server.Url)}");
            }

            if (server.Env.Count > 0)
            {
                var entries = string.Join(
                    ", ",
                    server.Env.Select(kvp => $"{QuoteTomlString(kvp.Key)} = {QuoteTomlString(kvp.Value)}"));
                args.Add("-c");
                args.Add($"{prefix}.env={{ {entries} }}");
            }
        }

        return args;
    }

    public static async Task<StagedRuntimeFile?> StageGeminiSettingsAsync(
        string sessionDirectory,
        IReadOnlyList<McpServerConfig>? servers,
        CancellationToken ct)
    {
        if (servers is null || servers.Count == 0)
        {
            return null;
        }

        var mcpServers = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var server in servers)
        {
            ValidateMcpServer(server);
            var entry = new Dictionary<string, object>(StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(server.Command))
            {
                entry["command"] = server.Command;
                if (server.Args.Count > 0)
                {
                    entry["args"] = server.Args;
                }
            }
            else if (!string.IsNullOrWhiteSpace(server.Url))
            {
                entry["url"] = server.Url;
            }

            if (server.Env.Count > 0)
            {
                entry["env"] = server.Env;
            }

            mcpServers[server.Name] = entry;
        }

        var runFolderName = $"gemini-{Guid.NewGuid():N}";
        if (!PathContainment.TryResolve(sessionDirectory, Path.Combine("runtime", runFolderName), out var runDir))
        {
            throw new InvalidOperationException("Resolved Gemini runtime directory escaped the Session directory.");
        }

        Directory.CreateDirectory(runDir);
        var settingsPath = Path.Combine(runDir, "settings.json");
        var staged = new StagedRuntimeFile(runDir, settingsPath);
        try
        {
            await using var stream = new FileStream(
                settingsPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                4096,
                useAsync: true);
            await JsonSerializer.SerializeAsync(stream, new { mcpServers }, options: null, ct);
            return staged;
        }
        catch
        {
            await staged.DisposeAsync();
            throw;
        }
    }

    public static void ValidateMcpServer(McpServerConfig server)
    {
        if (!ValidServerNameRegex().IsMatch(server.Name))
        {
            throw new InvalidOperationException($"Invalid MCP server name '{server.Name}'.");
        }

        var hasCommand = !string.IsNullOrWhiteSpace(server.Command);
        var hasUrl = !string.IsNullOrWhiteSpace(server.Url);
        if (hasCommand == hasUrl)
        {
            throw new InvalidOperationException(
                $"MCP server '{server.Name}' must define exactly one of Command or Url.");
        }
    }

    private static string QuoteTomlString(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    if (char.IsControl(ch))
                    {
                        builder.Append($"\\u{(int)ch:X4}");
                    }
                    else
                    {
                        builder.Append(ch);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    [GeneratedRegex("^[a-zA-Z0-9_-]+$")]
    private static partial Regex ValidServerNameRegex();
}

/// <summary>
/// Tracks a temporary runtime config directory staged outside the Target Repo and removes it
/// when the Agent Runner turn completes, fails, or is canceled.
/// </summary>
internal sealed class StagedRuntimeFile(string directoryPath, string filePath) : IAsyncDisposable
{
    public string FilePath => filePath;

    public ValueTask DisposeAsync()
    {
        try
        {
            if (Directory.Exists(directoryPath))
            {
                Directory.Delete(directoryPath, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort cleanup of external runtime staging folder.
        }

        return ValueTask.CompletedTask;
    }
}
