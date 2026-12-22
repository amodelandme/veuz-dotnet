using Veuz.Server.Analysis;
using System.Net;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;
using Veuz.Server.AgentRunners;
using Veuz.Server.Cli;
using Veuz.Server.Docs;
using Veuz.Server.GitHub;
using Veuz.Server.Sessions;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Hosting;

internal static class VeuzServer
{
    private const string NoCacheHeaderValue = "no-cache, no-store, must-revalidate";

    public static WebApplicationBuilder AddVeuzServer(this WebApplicationBuilder builder)
    {
        builder.Services.AddOptions<VeuzOptions>().BindConfiguration(VeuzOptions.SectionName);
        builder.Services.AddProblemDetails();

        // Security: always listen on the IPv4 loopback interface only. An explicit Listen()
        // overrides any `urls` / ASPNETCORE_URLS / launchSettings value, so configuration
        // can never widen the binding to 0.0.0.0 and expose repo files to the network.
        builder.WebHost.ConfigureKestrel((context, kestrel) =>
        {
            var port = context.Configuration.GetValue<int>($"{VeuzOptions.SectionName}:{nameof(VeuzOptions.Port)}");
            kestrel.Listen(IPAddress.Loopback, port);
        });

        // Security: reject requests whose Host header is not loopback. Blocks DNS-rebinding
        // attacks where a web page points its own domain at 127.0.0.1 to call this API.
        builder.Services.Configure<HostFilteringOptions>(options =>
        {
            options.AllowedHosts = ["localhost", "127.0.0.1"];
            options.AllowEmptyHosts = false;
        });

        builder.Services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<VeuzOptions>>().Value;
            return new SessionStore(options.DataDirectory);
        });
        builder.Services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<VeuzOptions>>().Value;
            return new BundledSkillCatalog(options.SkillsDirectory);
        });
        builder.Services.AddSingleton<GitClient>();
        builder.Services.AddSingleton<CodeAnalysis>();
        builder.Services.AddSingleton<IRoslynAnalyzer, RoslynAnalyzer>();
        builder.Services.AddSingleton<ICodeAnalyzer>(sp => sp.GetRequiredService<IRoslynAnalyzer>());
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddMcpServer()
            .WithHttpTransport(o => o.SessionMode = ModelContextProtocol.AspNetCore.HttpServerSessionMode.Stateless)
            .WithTools<RoslynTools>();
        builder.Services.AddSingleton(sp => new SessionJsonSidecarStore<BoundaryRule[]>(
            sp.GetRequiredService<SessionStore>(), "boundaries.json"));
        builder.Services.AddSingleton<DocWatchService>();
        builder.Services.AddSingleton<DocCommentStore>();
        builder.Services.AddSingleton<DocEditQueueStore>();
        builder.Services.AddSingleton<Stage1FeedbackQueue>();
        builder.Services.AddSingleton<ICliProcessRunner, ProcessCliRunner>();
        builder.Services.AddSingleton<IGitHubIssuesClient, GitHubIssuesClient>();
        builder.Services.AddSingleton<IAgentRunner, CodexAgentRunner>();
        builder.Services.AddSingleton<IAgentRunner, GeminiAgentRunner>();

        // Resolved lazily so the final configuration (including test overrides) is used.
        builder.Services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<VeuzOptions>>().Value;
            var targetPath = options.TargetPath ?? Environment.CurrentDirectory;
            var context = new TargetRepoContext();
            context.Opened += sp.GetRequiredService<CodeAnalysis>().Start;
            var initialRepo = TargetRepo.Discover(targetPath);
            if (initialRepo is null)
            {
                return context;
            }

            var sessionStore = sp.GetRequiredService<SessionStore>();
            var session = sessionStore.OpenOrCreateAsync(initialRepo, CancellationToken.None).GetAwaiter().GetResult();
            context.Switch(initialRepo, session);
            return context;
        });

        return builder;
    }

    public static WebApplication UseVeuzServer(this WebApplication app)
    {
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = context =>
            {
                var path = context.Context.Request.Path;
                if (path.StartsWithSegments("/assets", StringComparison.OrdinalIgnoreCase))
                {
                    context.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
                }
                else if (string.Equals(context.File.Name, "index.html", StringComparison.OrdinalIgnoreCase))
                {
                    context.Context.Response.Headers.CacheControl = NoCacheHeaderValue;
                }
            },
        });

        app.MapTargetRepoEndpoints();
        app.MapRoslynMcp();
        app.MapPut("/api/analysis/rules", BoundaryRule.SaveAsync);
        app.MapGet("/api/analysis/events", (TargetRepoContext context, CodeAnalysis analysis, CancellationToken ct) =>
            context.Current is null ? Results.NotFound() : Results.ServerSentEvents(analysis.Events(ct)));
        app.MapPost("/api/tests/run", (HttpRequest request, TargetRepoContext context, SessionStore store,
            ICliProcessRunner runner, CancellationToken ct) =>
            !request.HasJsonContentType() ? Results.StatusCode(415) : context.Current is not { } repo
                ? Results.NotFound() : Results.ServerSentEvents(TestRun.Events(repo, store, runner, ct)));
        app.MapSessionEndpoints();
        app.MapDocEndpoints();
        app.MapDocCommentEndpoints();
        app.MapAgentRunnerEndpoints();
        app.MapGitHubEndpoints();

        // Keep unknown API paths returning 404 instead of falling through to index.html.
        app.MapFallback("/api/{**rest}", () => Results.NotFound());
        app.MapFallback(async context =>
        {
            var indexFile = app.Environment.WebRootFileProvider.GetFileInfo("index.html");
            if (!indexFile.Exists)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.Headers.CacheControl = NoCacheHeaderValue;
            await context.Response.SendFileAsync(indexFile, context.RequestAborted);
        });

        app.Lifetime.ApplicationStarted.Register(() =>
        {
            var options = app.Services.GetRequiredService<IOptions<VeuzOptions>>().Value;
            if (!options.OpenBrowser)
            {
                return;
            }

            var addresses = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()?.Addresses;
            var rawAddress = addresses?.FirstOrDefault();
            if (rawAddress is not null && Uri.TryCreate(rawAddress, UriKind.Absolute, out var uri))
            {
                BrowserLauncher.TryOpen(uri, app.Logger);
            }
        });

        return app;
    }
}
