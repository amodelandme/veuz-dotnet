using Veuz.Server.Sessions;
using System.Runtime.CompilerServices;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Analysis;

internal interface ICodeAnalyzer
{
    // Null means this analyzer does not support the Target Repo.
    Task<IReadOnlyList<Finding>?> AnalyzeAsync(TargetRepo repo, BoundaryRule[] rules, CancellationToken ct);
}

internal sealed class CodeAnalysis(IEnumerable<ICodeAnalyzer> analyzers, SessionJsonSidecarStore<BoundaryRule[]> store, ILogger<CodeAnalysis> logger) : IDisposable
{
    private readonly Lock _gate = new();
    private bool _observed;
    private TargetRepo? _repo;
    private CancellationTokenSource? _stop;
    private Task<AnalysisUpdate>? _current;

    public void Refresh(TargetRepo repo)
    {
        lock (_gate)
        {
            if (ReferenceEquals(repo, _repo)) Start(repo);
        }
    }

    public void Start(TargetRepo repo)
    {
        lock (_gate)
        {
            Stop();
            _observed = false;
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
            // First entry consumes the background scan. Later visits and Refresh
            // request a new snapshot, sharing any work already in progress.
            if (_observed && _current is { IsCompleted: true } && _repo is { } repo) Start(repo);
            _observed = true;
            job = _current;
        }
        if (job is null) yield break;
        yield return new(AnalysisStatus.Loading, []);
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
            var rules = await store.ReadAsync(repo, saved => saved ?? [], ct);
            foreach (var analyzer in analyzers)
            {
                if (await analyzer.AnalyzeAsync(repo, rules, ct) is { } findings)
                    return new(AnalysisStatus.Ready, findings, rules);
            }
            return new(AnalysisStatus.NotApplicable, []);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Code analysis failed");
            return new(AnalysisStatus.Error, []);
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
