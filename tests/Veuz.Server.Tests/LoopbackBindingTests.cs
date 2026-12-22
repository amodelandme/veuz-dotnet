using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Veuz.Server.Tests.Fixtures;

namespace Veuz.Server.Tests;

public sealed class LoopbackBindingTests : IDisposable
{
    private readonly TempGitRepo _repo = TempGitRepo.Create();

    public void Dispose() => _repo.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Real_server_listens_only_on_127_0_0_1_and_answers_API_requests()
    {
        await using var factory = new VeuzServerFactory(_repo.RootPath);
        factory.UseKestrel();
        factory.StartServer();

        var addresses = BoundAddresses(factory);

        Assert.NotEmpty(addresses);
        Assert.All(addresses, address => Assert.Equal(IPAddress.Loopback.ToString(), address.Host));

        // Talk to the socket directly: an ambient HTTP(S)_PROXY must not intercept loopback calls.
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = addresses[0] };
        var response = await http.GetAsync("/api/target-repo", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Configured_wildcard_urls_cannot_widen_the_binding()
    {
        await using var factory = new VeuzServerFactory(
            _repo.RootPath,
            extraSettings: new Dictionary<string, string?> { ["urls"] = "http://0.0.0.0:0;http://[::]:0" });
        factory.UseKestrel();
        factory.StartServer();

        var addresses = BoundAddresses(factory);

        Assert.NotEmpty(addresses);
        Assert.All(addresses, address => Assert.Equal(IPAddress.Loopback.ToString(), address.Host));
    }

    [Fact]
    public async Task Rejects_requests_whose_Host_header_is_not_loopback()
    {
        // Defends against DNS rebinding: a malicious web page resolving its own domain to
        // 127.0.0.1 must not be able to read Target Repo files through the browser.
        await using var factory = new VeuzServerFactory(_repo.RootPath);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/target-repo");
        request.Headers.Host = "evil.example.com";

        var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static Uri[] BoundAddresses(VeuzServerFactory factory) =>
        factory.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses.Select(address => new Uri(address))
            .ToArray();
}
