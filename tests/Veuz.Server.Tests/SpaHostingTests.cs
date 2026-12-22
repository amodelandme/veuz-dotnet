using System.Net;
using System.Text.RegularExpressions;
using Veuz.Server.Tests.Fixtures;

namespace Veuz.Server.Tests;

/// <summary>
/// The compiled React SPA (built by MSBuild into wwwroot) is served as static files with no
/// Node.js process involved.
/// </summary>
public sealed partial class SpaHostingTests : IDisposable
{
    private readonly TempGitRepo _repo = TempGitRepo.Create();
    private readonly VeuzServerFactory _factory;
    private readonly HttpClient _client;

    public SpaHostingTests()
    {
        _factory = new VeuzServerFactory(_repo.RootPath);
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
        _repo.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/")]
    [InlineData("/live-work")]
    [InlineData("/stages/code-analysis")]
    public async Task Serves_the_compiled_SPA_entry_point_for_app_routes(string route)
    {
        var response = await _client.GetAsync(route, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("<div id=\"root\"></div>", await response.Content.ReadAsStringAsync(Ct));
        // The entry point must never be cached, or users keep loading stale bundles.
        Assert.True(response.Headers.CacheControl?.NoCache, "index.html should be served with no-cache");
    }

    [Fact]
    public async Task Serves_fingerprinted_bundles_as_immutable_static_assets()
    {
        var indexHtml = await _client.GetStringAsync("/", Ct);
        var scriptPath = BundleScript().Match(indexHtml).Groups["path"].Value;
        Assert.StartsWith("/assets/", scriptPath);

        var response = await _client.GetAsync(scriptPath, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/javascript", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("immutable", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Unknown_API_routes_return_404_instead_of_the_SPA()
    {
        var response = await _client.GetAsync("/api/does-not-exist", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [GeneratedRegex("""<script[^>]+src="(?<path>[^"]+\.js)"[^>]*>""")]
    private static partial Regex BundleScript();
}
