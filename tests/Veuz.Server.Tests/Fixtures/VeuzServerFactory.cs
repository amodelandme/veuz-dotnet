using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Veuz.Server.Tests.Fixtures;

/// <summary>
/// Boots the real <c>veuz-dotnet</c> ASP.NET Core pipeline in-process, launched against
/// <paramref name="targetPath"/> exactly as <c>veuz-dotnet &lt;path&gt;</c> would be, with an
/// isolated external Session data directory so tests never touch the user's real data dir.
/// </summary>
public sealed class VeuzServerFactory(
    string targetPath,
    IReadOnlyDictionary<string, string?>? extraSettings = null,
    Action<IServiceCollection>? configureServices = null) : WebApplicationFactory<Program>
{
    private readonly string _defaultDataDirectory =
        Path.Combine(Path.GetTempPath(), "veuz-tests-data", Guid.NewGuid().ToString("N"));

    public string DataDirectory => _defaultDataDirectory;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Veuz:TargetPath", targetPath);
        builder.UseSetting("Veuz:OpenBrowser", "false");
        builder.UseSetting("Veuz:DataDirectory", _defaultDataDirectory);
        foreach (var (key, value) in extraSettings ?? new Dictionary<string, string?>())
        {
            builder.UseSetting(key, value);
        }

        if (configureServices is not null)
        {
            builder.ConfigureTestServices(configureServices);
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (Directory.Exists(_defaultDataDirectory))
        {
            try
            {
                Directory.Delete(_defaultDataDirectory, recursive: true);
            }
            catch (IOException)
            {
                // Best effort cleanup.
            }
        }
    }
}
