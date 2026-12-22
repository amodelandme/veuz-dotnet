using System.Runtime.CompilerServices;
using Veuz.Server.AgentRunners;

namespace Veuz.Server.Tests.Fixtures;

internal sealed class FakeCliProcessRunner(
    IReadOnlyList<string>? stdoutLines = null,
    string stderr = "",
    int exitCode = 0,
    Action<CliProcessInvocation>? onStart = null,
    Func<CancellationToken, IAsyncEnumerable<string>>? lineStreamFactory = null) : ICliProcessRunner
{
    private readonly List<CliProcessInvocation> _invocations = [];

    public IReadOnlyList<CliProcessInvocation> Invocations => _invocations;
    public bool WasCanceled { get; private set; }
    public bool WasDisposed { get; private set; }

    public ICliProcessHandle Start(CliProcessInvocation invocation)
    {
        _invocations.Add(invocation);
        onStart?.Invoke(invocation);
        return new FakeCliProcessHandle(
            stdoutLines ?? [],
            stderr,
            exitCode,
            lineStreamFactory,
            () => WasCanceled = true,
            () => WasDisposed = true);
    }

    private sealed class FakeCliProcessHandle(
        IReadOnlyList<string> stdoutLines,
        string stderr,
        int exitCode,
        Func<CancellationToken, IAsyncEnumerable<string>>? lineStreamFactory,
        Action onCanceled,
        Action onDisposed) : ICliProcessHandle
    {
        public async IAsyncEnumerable<string> ReadStandardOutputLinesAsync(
            [EnumeratorCancellation] CancellationToken ct)
        {
            if (lineStreamFactory is not null)
            {
                try
                {
                    await foreach (var line in lineStreamFactory(ct).WithCancellation(ct))
                    {
                        yield return line;
                    }
                }
                finally
                {
                    if (ct.IsCancellationRequested)
                    {
                        onCanceled();
                    }
                }

                yield break;
            }

            foreach (var line in stdoutLines)
            {
                if (ct.IsCancellationRequested)
                {
                    onCanceled();
                    ct.ThrowIfCancellationRequested();
                }

                yield return line;
                await Task.Yield();
            }
        }

        public Task<string> ReadStandardErrorAsync(CancellationToken ct) => Task.FromResult(stderr);

        public Task<int> WaitForExitAsync(CancellationToken ct)
        {
            if (ct.IsCancellationRequested)
            {
                onCanceled();
                return Task.FromCanceled<int>(ct);
            }

            return Task.FromResult(exitCode);
        }

        public ValueTask DisposeAsync()
        {
            onDisposed();
            return ValueTask.CompletedTask;
        }
    }
}
