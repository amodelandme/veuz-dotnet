using System.Runtime.CompilerServices;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Analysis;

internal sealed record Finding(string Code, string Severity, string Category, string Message, string SourceLocation);
internal sealed record AnalysisUpdate(string Status, IReadOnlyList<Finding> Findings);

internal interface ICodeAnalyzer
{
    // Null means this analyzer does not support the Target Repo.
    Task<IReadOnlyList<Finding>?> AnalyzeAsync(TargetRepo repo, CancellationToken ct);
}

internal sealed class CodeAnalysis(IEnumerable<ICodeAnalyzer> analyzers, ILogger<CodeAnalysis> logger) : IDisposable
{
    private readonly Lock _gate = new();
    private TargetRepo? _repo;
    private CancellationTokenSource? _stop;
    private Task<AnalysisUpdate>? _current;

    public void Start(TargetRepo repo)
    {
        lock (_gate)
        {
            Stop();
            _repo = repo;
            _stop = new();
            var ct = _stop.Token;
            _current = Task.Run(() => AnalyzeAsync(repo, ct), ct);
        }
    }

    public async IAsyncEnumerable<AnalysisUpdate> Events([EnumeratorCancellation] CancellationToken ct)
    {
        Task<AnalysisUpdate>? job;
        lock (_gate)
        {
            if (_current is { IsCompleted: true } && _repo is { } repo) Start(repo);
            job = _current;
        }
        if (job is null) yield break;
        yield return new("loading", []);
        AnalysisUpdate result;
        try
        {
            result = await job.WaitAsync(ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            yield break; // The user switched Target Repos.
        }
        yield return result;
    }

    private async Task<AnalysisUpdate> AnalyzeAsync(TargetRepo repo, CancellationToken ct)
    {
        try
        {
            foreach (var analyzer in analyzers)
            {
                if (await analyzer.AnalyzeAsync(repo, ct) is { } findings)
                    return new("ready", findings);
            }
            return new("notApplicable", []);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Code analysis failed");
            return new("error", []);
        }
    }

    public void Dispose()
    {
        lock (_gate) Stop();
    }

    private void Stop()
    {
        _repo = null;
        _current = null;
        _stop?.Cancel();
        _stop?.Dispose();
        _stop = null;
    }
}
