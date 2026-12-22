namespace Veuz.Server.Hosting;

/// <summary>Settings bound from the <c>Veuz</c> configuration section (CLI args map onto these).</summary>
public sealed class VeuzOptions
{
    public const string SectionName = "Veuz";

    /// <summary>Path the user launched with (<c>veuz-dotnet &lt;path&gt;</c>); defaults to the current directory.</summary>
    public string? TargetPath { get; set; }

    /// <summary>Loopback port to listen on. <c>0</c> lets the OS pick a free port.</summary>
    public int Port { get; set; }

    /// <summary>Whether to open the default browser once the server is listening.</summary>
    public bool OpenBrowser { get; set; } = true;

    /// <summary>
    /// User-level directory outside any Target Repo where Session state is persisted
    /// (see ADR-0004). Defaults to <c>~/.local/share/veuz-dotnet</c> on Linux.
    /// </summary>
    public string? DataDirectory { get; set; }
}
