using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     Owns one file-input audio process and its diagnostic pipe, never any input,
///     temporary output, or final output file. Encoding has no overall deadline.
/// </summary>
internal static class AudioProcessRunner
{
    internal const int MaximumRetainedErrorCharacters = 1024 * 1024;
    private static readonly TimeSpan CleanupGrace = TimeSpan.FromSeconds(2);

    internal static async Task<AudioProcessResult> RunAsync(
        ProcessStartInfo startInfo, CancellationToken cancellationToken,
        TimeSpan? shutdownTimeout = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(startInfo);
        if (startInfo.UseShellExecute || !startInfo.RedirectStandardError || !startInfo.CreateNoWindow
            || startInfo.RedirectStandardInput || startInfo.RedirectStandardOutput)
        {
            throw new ArgumentException(
                "Audio processes require UseShellExecute=false, CreateNoWindow=true, redirected stderr, " +
                "and no redirected stdin or stdout.", nameof(startInfo));
        }

        var completionGrace = shutdownTimeout ?? TimeSpan.FromSeconds(30);
        if (completionGrace <= TimeSpan.Zero || completionGrace.TotalMilliseconds > uint.MaxValue - 1d)
        {
            throw new ArgumentOutOfRangeException(nameof(shutdownTimeout));
        }

        using var ioCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var process = new Process();
        process.StartInfo = startInfo;
        process.EnableRaisingEvents = true;
        var exit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler exited = (_, _) => exit.TrySetResult();
        process.Exited += exited;
        var diagnostics = new DiagnosticBuffer();
        var started = false;
        StreamReader? errorReader = null;
        Task? drain = null;
        Task? completion = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            started = process.Start();
            if (!started)
            {
                throw new InvalidOperationException("Audio process could not be started.");
            }

            // Keep parent exit independent of pipe EOF. In .NET 10 the event-based
            // WaitForExitAsync path may additionally join Process's async readers:
            // github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Diagnostics.Process/src/System/Diagnostics/Process.cs
            // An inherited pipe can outlive its parent; it must start, not defer, grace.
            if (process.HasExited)
            {
                exit.TrySetResult();
            }

            errorReader = process.StandardError;
            drain = DrainStandardErrorAsync(errorReader, diagnostics, ioCancellation.Token);
            completion = Task.WhenAll(drain, exit.Task);

            var first = await Task.WhenAny(drain, exit.Task).WaitAsync(cancellationToken).ConfigureAwait(false);
            // Observe reader failures immediately, including a fault while the
            // process remains live. Successful EOF or parent exit starts grace.
            await first.ConfigureAwait(false);
            try
            {
                await completion.WaitAsync(completionGrace, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException ex)
            {
                throw new TimeoutException(
                    "Audio process timed out while completing after stderr EOF or parent exit. " +
                    diagnostics.GetText(), ex);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new AudioProcessResult(process.ExitCode, diagnostics.GetText());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Preserve caller cancellation identity rather than the linked I/O token.
            throw new OperationCanceledException(cancellationToken);
        }
        finally
        {
            await ioCancellation.CancelAsync().ConfigureAwait(false);
            if (started)
            {
                try
                {
                    // Only the exact owned live process tree is targeted. Once
                    // the parent has exited, descendants may already be orphaned;
                    // do not find or kill unrelated processes by name or reused PID.
                    if (!process.HasExited)
                    {
                        process.Kill(true);
                    }
                    else
                    {
                        exit.TrySetResult();
                    }

                    await exit.Task.WaitAsync(CleanupGrace, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception
                                               or TimeoutException or NotSupportedException)
                {
                    // The process is already gone or cannot be signalled; the caller reports the real failure.
                }
            }

            // Closing our read end also bounds the exited-parent/held-write-end
            // case without claiming ownership of an already-orphaned descendant.
            try
            {
                errorReader?.Dispose();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // The reader is already torn down with the process; disposal is best effort.
            }

            if (drain != null)
            {
                try
                {
                    await drain.WaitAsync(CleanupGrace, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    ObserveLaterFault(drain);
                }
            }

            if (completion != null)
            {
                ObserveLaterFault(completion);
            }

            process.Exited -= exited;
        }
    }

    private static async Task DrainStandardErrorAsync(
        StreamReader reader, DiagnosticBuffer diagnostics, CancellationToken cancellationToken)
    {
        // No ReadLine/ReadToEnd: one unterminated diagnostic must not allocate
        // without limit. Continue draining even after retained text is truncated.
        var buffer = new char[4096];
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return;
            }

            diagnostics.Append(buffer.AsSpan(0, read));
        }
    }

    private static void ObserveLaterFault(Task task)
    {
        _ = task.ContinueWith(completed => { _ = completed.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private sealed class DiagnosticBuffer
    {
        private const int HalfCapacity = MaximumRetainedErrorCharacters / 2;
        private readonly Lock _gate = new();
        private readonly StringBuilder _head = new();
        private char[]? _tail;
        private int _tailLength;
        private int _tailPosition;
        private long _totalLength;

        internal void Append(ReadOnlySpan<char> text)
        {
            lock (_gate)
            {
                _totalLength += text.Length;
                var prefix = Math.Min(text.Length, HalfCapacity - _head.Length);
                _head.Append(text[..prefix]);
                text = text[prefix..];
                if (text.IsEmpty)
                {
                    return;
                }

                _tail ??= new char[HalfCapacity];
                while (!text.IsEmpty)
                {
                    var count = Math.Min(text.Length, HalfCapacity - _tailPosition);
                    text[..count].CopyTo(_tail.AsSpan(_tailPosition));
                    _tailPosition = (_tailPosition + count) % HalfCapacity;
                    _tailLength = Math.Min(HalfCapacity, _tailLength + count);
                    text = text[count..];
                }
            }
        }

        internal string GetText()
        {
            lock (_gate)
            {
                var result = new StringBuilder(_head.ToString());
                var omitted = _totalLength - _head.Length - _tailLength;
                if (omitted > 0)
                {
                    result.Append($"\n[stderr truncated; {omitted} characters omitted]\n");
                }

                if (_tail != null)
                {
                    var start = _tailLength == HalfCapacity ? _tailPosition : 0;
                    var first = Math.Min(_tailLength, HalfCapacity - start);
                    result.Append(_tail.AsSpan(start, first));
                    result.Append(_tail.AsSpan(0, _tailLength - first));
                }

                return result.ToString();
            }
        }
    }
}
