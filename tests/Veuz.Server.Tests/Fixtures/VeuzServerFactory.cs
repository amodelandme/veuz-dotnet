using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Veuz.Server.Tests.Fixtures;

/// <summary>
/// Boots the real <c>veuz-dotnet</c> ASP.NET Core pipeline in-process, launched against
/// <paramref name="targetPath"/> exactly as <c>veuz-dotnet &lt;path&gt;</c> would be.
/// </summary>
public sealed class VeuzServerFactory(
    string targetPath,
    IReadOnlyDictionary<string, string?>? extraSettings = null) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Veuz:TargetPath", targetPath);
        builder.UseSetting("Veuz:OpenBrowser", "false");
        foreach (var (key, value) in extraSettings ?? new Dictionary<string, string?>())
        {
            builder.UseSetting(key, value);
        }
    }
}
