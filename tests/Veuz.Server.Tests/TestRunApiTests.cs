using System.Net.Http.Json;
using Veuz.Server.Tests.Fixtures;

namespace Veuz.Server.Tests;

public sealed class TestRunApiTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Streams_progress_and_results_from_the_active_checkout(bool passes)
    {
        using var repo = TempGitRepo.Create();
        repo.WriteFile("NuGet.Config", "<configuration><packageSources><clear /></packageSources></configuration>");
        repo.WriteFile("Tiny.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.4.0" />
                <PackageReference Include="xunit.v3" Version="3.2.2" />
                <PackageReference Include="xunit.runner.visualstudio" Version="3.1.5" />
              </ItemGroup>
            </Project>
            """);
        repo.WriteFile("Tests.cs", $$"""
            public class Tests
            {
                [Xunit.Fact] public void Check() => Xunit.Assert.True({{(passes ? "true" : "false")}}, "expected success");
            }
            """);
        await using var factory = new VeuzServerFactory(repo.RootPath);
        using var client = factory.CreateClient();
        var ct = TestContext.Current.CancellationToken;
        using var response = await client.PostAsJsonAsync("/api/tests/run", new { }, ct);
        response.EnsureSuccessStatusCode();
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        var events = await SseEventReader.ReadAllAsync(response, ct);
        Assert.Equal("progress", events[0].Data.GetProperty("status").GetString());
        var result = Assert.Single(events, e => e.Data.TryGetProperty("name", out var name)
            && name.GetString() == "Tests.Check").Data;
        Assert.Equal(passes ? "passed" : "failed", result.GetProperty("status").GetString());
        if (!passes) Assert.Contains("expected success", result.GetProperty("output").GetString());
        Assert.Equal("complete", events[^1].Data.GetProperty("status").GetString());
    }
}
