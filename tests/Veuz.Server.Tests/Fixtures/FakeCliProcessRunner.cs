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
    private int _wasCanceled;
    private int _wasDisposed;

    public IReadOnlyList<CliProcessInvocation> Invocations => _invocations;
    public bool WasCanceled => Volatile.Read(ref _wasCanceled) != 0;
    public bool WasDisposed => Volatile.Read(ref _wasDisposed) != 0;

    public ICliProcessHandle Start(CliProcessInvocation invocation)
    {
        _invocations.Add(invocation);
        onStart?.Invoke(invocation);
        return new FakeCliProcessHandle(
            stdoutLines ?? [],
            stderr,
            exitCode,
            lineStreamFactory,
            () => Volatile.Write(ref _wasCanceled, 1),
            () => Volatile.Write(ref _wasDisposed, 1));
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

        public Task<string> ReadStandardErrorAsync(CancellationToken ct)
        {
            if (ct.IsCancellationRequested)
            {
                onCanceled();
                return Task.FromCanceled<string>(ct);
            }

            return Task.FromResult(stderr);
        }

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
