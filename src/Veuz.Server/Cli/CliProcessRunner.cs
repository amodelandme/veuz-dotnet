using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace Veuz.Server.Cli;

/// <summary>
/// Describes an external CLI process launch. Arguments are always passed individually
/// (mirroring <see cref="ProcessStartInfo.ArgumentList"/>), never via a shell.
/// </summary>
public sealed record CliProcessInvocation(
    string Executable,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string?> EnvironmentVariables,
    string? StandardInput = null);

/// <summary>Running external CLI process handle.</summary>
public interface ICliProcessHandle : IAsyncDisposable
{
    IAsyncEnumerable<string> ReadStandardOutputLinesAsync(CancellationToken ct);
    Task<string> ReadStandardErrorAsync(CancellationToken ct);
    Task<int> WaitForExitAsync(CancellationToken ct);
}

/// <summary>
/// Narrow process-spawning seam shared by external CLI adapters (<c>codex</c>, <c>gemini</c>,
/// <c>gh</c>) and substituted in tests to run deterministically offline.
/// </summary>
public interface ICliProcessRunner
{
    ICliProcessHandle Start(CliProcessInvocation invocation);
}

/// <summary>
/// Production <see cref="ICliProcessRunner"/> that invokes external CLIs strictly via
/// <see cref="ProcessStartInfo.ArgumentList"/> (never shell interpolation), drains stderr
/// eagerly to avoid pipe deadlocks, and terminates the process tree on cancellation or disposal.
/// </summary>
internal sealed class ProcessCliRunner : ICliProcessRunner
{
    public ICliProcessHandle Start(CliProcessInvocation invocation)
    {
        var startInfo = new ProcessStartInfo(invocation.Executable)
        {
            WorkingDirectory = invocation.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = invocation.StandardInput is not null,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = invocation.StandardInput is not null ? new UTF8Encoding(false) : null,
            CreateNoWindow = true,
        };

        foreach (var argument in invocation.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach (var (key, value) in invocation.EnvironmentVariables)
        {
            if (value is null)
            {
                startInfo.Environment.Remove(key);
            }
            else
            {
                startInfo.Environment[key] = value;
            }
        }

        var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to start '{invocation.Executable}' process.");

        return new ProcessCliHandle(process, invocation.StandardInput);
    }

    private sealed class ProcessCliHandle : ICliProcessHandle
    {
        private readonly Process _process;
        private readonly CancellationTokenSource _lifetimeCts = new();
        private readonly Task<string> _stderrTask;
        private readonly Task _stdinTask;
        private int _disposed;

        public ProcessCliHandle(Process process, string? standardInput)
        {
            _process = process;
            // Drain stderr immediately so a chatty CLI can never fill the OS pipe buffer and stall stdout.
            _stderrTask = _process.StandardError.ReadToEndAsync(_lifetimeCts.Token);
            _stdinTask = standardInput is null
                ? Task.CompletedTask
                : WriteAndCloseStandardInputAsync(process, standardInput, _lifetimeCts.Token);
        }

        public async IAsyncEnumerable<string> ReadStandardOutputLinesAsync(
            [EnumeratorCancellation] CancellationToken ct)
        {
            while (true)
            {
                string? line;
                try
                {
                    line = await _process.StandardOutput.ReadLineAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    TryKill(_process);
                    throw;
                }

                if (line is null)
                {
                    yield break;
                }

                yield return line;
            }
        }

        public async Task<string> ReadStandardErrorAsync(CancellationToken ct)
        {
            try
            {
                return await _stderrTask.WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                TryKill(_process);
                throw;
            }
        }

        public async Task<int> WaitForExitAsync(CancellationToken ct)
        {
            try
            {
                await _stdinTask.WaitAsync(ct);
                await _process.WaitForExitAsync(ct);
                return _process.ExitCode;
            }
            catch (OperationCanceledException)
            {
                TryKill(_process);
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            await _lifetimeCts.CancelAsync();
            TryKill(_process);

            await ObserveQuietlyAsync(_stdinTask);
            await ObserveQuietlyAsync(_stderrTask);

            _process.Dispose();
            _lifetimeCts.Dispose();
        }

        private static async Task WriteAndCloseStandardInputAsync(Process process, string content, CancellationToken ct)
        {
            try
            {
                await process.StandardInput.WriteAsync(content.AsMemory(), ct);
                await process.StandardInput.FlushAsync(ct);
            }
            catch (IOException)
            {
                // Process exited before reading stdin completely; exit code/stderr will report why.
            }
            finally
            {
                process.StandardInput.Close();
            }
        }

        private static async Task ObserveQuietlyAsync(Task task)
        {
            try
            {
                await task;
            }
            catch (OperationCanceledException)
            {
                // Expected during shutdown/disposal.
            }
            catch (IOException)
            {
                // Pipe already closed when process exited.
            }
        }

        private static void TryKill(Process process)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
                // Process already exited.
            }
        }
    }
}
