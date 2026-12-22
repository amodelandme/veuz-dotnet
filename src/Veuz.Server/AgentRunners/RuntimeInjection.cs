using System.Diagnostics.CodeAnalysis;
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

    public static string? ComposeContextAndSkills(
        string? contextHandoff,
        IReadOnlyList<BundledSkill>? skills,
        string? queuedFeedback = null,
        string? contextChip = null)
    {
        var sections = new List<string>(4);
        if (!string.IsNullOrWhiteSpace(contextHandoff))
        {
            sections.Add(contextHandoff.Trim());
        }

        if (!string.IsNullOrWhiteSpace(queuedFeedback))
        {
            sections.Add(queuedFeedback.Trim());
        }

        if (!string.IsNullOrWhiteSpace(contextChip))
        {
            sections.Add(contextChip.Trim());
        }

        var skillsBlock = FormatSkillsBlock(skills);
        if (skillsBlock is not null)
        {
            sections.Add(skillsBlock.TrimEnd());
        }

        return sections.Count == 0 ? null : string.Join("\n\n", sections);
    }

    public static string ComposePromptWithSkills(string prompt, IReadOnlyList<BundledSkill>? skills) =>
        ComposePromptWithContext(prompt, contextHandoff: null, skills);

    public static string ComposePromptWithContext(
        string prompt,
        string? contextHandoff,
        IReadOnlyList<BundledSkill>? skills,
        string? queuedFeedback = null,
        string? contextChip = null)
    {
        var contextBlock = ComposeContextAndSkills(contextHandoff, skills, queuedFeedback, contextChip);
        return contextBlock is null ? prompt : $"{contextBlock}\n\n## User Request\n{prompt}";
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
            ValidateMcpServerOrThrow(server);
            var prefix = $"mcp_servers.{server.Name}";

            args.Add("-c");
            args.Add($"{prefix}.command={QuoteTomlString(server.Command)}");

            if (server.Args.Count > 0)
            {
                var items = string.Join(", ", server.Args.Select(QuoteTomlString));
                args.Add("-c");
                args.Add($"{prefix}.args=[{items}]");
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
            ValidateMcpServerOrThrow(server);
            var entry = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["command"] = server.Command,
            };
            if (server.Args.Count > 0)
            {
                entry["args"] = server.Args;
            }

            if (server.Env.Count > 0)
            {
                entry["env"] = server.Env;
            }

            mcpServers[server.Name] = entry;
        }

        var runtimeRoot = Path.Combine(sessionDirectory, "runtime");
        var runFolderName = $"gemini-{Guid.NewGuid():N}";
        if (!PathContainment.TryResolve(sessionDirectory, Path.Combine("runtime", runFolderName), out var runDir))
        {
            throw new InvalidOperationException("Resolved Gemini runtime directory escaped the Session directory.");
        }

        Directory.CreateDirectory(runDir);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(runDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var settingsPath = Path.Combine(runDir, "settings.json");
        var staged = new StagedRuntimeFile(runtimeRoot, runDir);
        try
        {
            await using var stream = CreateOwnerOnlyFile(settingsPath);
            await JsonSerializer.SerializeAsync(stream, new { mcpServers }, options: null, ct);
            return new StagedRuntimeFile(runtimeRoot, runDir, settingsPath);
        }
        catch
        {
            await staged.DisposeAsync();
            throw;
        }
    }

    public static bool TryValidateMcpServer(McpServerConfig server, [NotNullWhen(false)] out string? error)
    {
        if (!ValidServerNameRegex().IsMatch(server.Name))
        {
            error = $"Invalid MCP server name '{server.Name}'.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(server.Command))
        {
            error = $"MCP server '{server.Name}' must define a Command.";
            return false;
        }

        error = null;
        return true;
    }

    private static void ValidateMcpServerOrThrow(McpServerConfig server)
    {
        if (!TryValidateMcpServer(server, out var error))
        {
            throw new InvalidOperationException(error);
        }
    }

    private static FileStream CreateOwnerOnlyFile(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true);
        }

        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = 4096,
            Options = FileOptions.Asynchronous,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        };
        return new FileStream(path, options);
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

    [GeneratedRegex(@"^[a-zA-Z0-9_-]+\z")]
    private static partial Regex ValidServerNameRegex();
}

/// <summary>
/// Tracks a temporary runtime config directory staged outside the Target Repo and removes it
/// when the Agent Runner turn completes, fails, or is canceled.
/// </summary>
internal sealed class StagedRuntimeFile(string runtimeRoot, string directoryPath, string filePath = "") : IAsyncDisposable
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

            if (Directory.Exists(runtimeRoot) && !Directory.EnumerateFileSystemEntries(runtimeRoot).Any())
            {
                Directory.Delete(runtimeRoot);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort cleanup of external runtime staging folder.
        }

        return ValueTask.CompletedTask;
    }
}
