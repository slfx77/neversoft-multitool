using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>
///     Optional, test-only standalone DSP PCM oracle: official Windows x64 vgmstream r2117,
///     source commit 71e2361042531fe767fb98300cf8c1ee95e539a0. This does not establish Wii
///     hardware, mixer, resampler, or runtime-loop parity and never downloads a decoder.
///     The standard recognizer rejects all-zero coefficient tables; independently validated
///     inputs with that exact exception use a caller-owned TXTH sidecar and the same DSP codec.
///     This verifies raw-codec PCM, not standard-header recognition, without changing source
///     headers/audio or substituting silence. See tools/vendor/vgmstream/README.md.
/// </summary>
internal static class WiiDspExternalOracle
{
    private const string ExecutableSha256 =
        "29DF08C557ADA8269C92A6ABFE3886AD2F65849B0B26BA78A0819B363BBC5B85";

    private static readonly TimeSpan DecodeTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(5);

    internal static string RequireExecutable()
    {
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        var configured = Environment.GetEnvironmentVariable("NMT_VGMSTREAM_PATH");
        if (string.IsNullOrEmpty(configured))
        {
            Assert.Skip(
                "Set NMT_VGMSTREAM_PATH to the pinned vgmstream r2117 executable; see tools/vendor/vgmstream/README.md.");
        }

        Assert.False(string.IsNullOrWhiteSpace(configured), "NMT_VGMSTREAM_PATH is not a valid executable path.");
        var executable = Path.GetFullPath(configured);
        Assert.True(File.Exists(executable), $"NMT_VGMSTREAM_PATH does not exist: {executable}");
        using var stream = File.OpenRead(executable);
        var actualHash = Convert.ToHexString(SHA256.HashData(stream));
        Assert.True(actualHash == ExecutableSha256,
            $"vgmstream executable SHA-256 mismatch: expected {ExecutableSha256}, actual {actualHash}.");
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        return executable;
    }

    /// <summary>
    ///     Decodes 1–32 independently preflighted inputs once (-i), without loop repeats or
    ///     fades. Callers place each input alone in an owned TestOutput subdirectory, check
    ///     every predictor is 0–7 before calling, and validate each resulting input.dsp.wav's
    ///     exact PCM samples, rate, channel count and length. Exit zero is not decode proof:
    ///     r2117 reports success if any input opens and does not propagate every write error.
    ///     For an all-zero coefficient table only, the caller may supply input.dsp.txth that
    ///     reads the authored big-endian rate/count, coefficients at 0x1C and both signed
    ///     initial histories at 0x40/0x42, then decodes unchanged payload bytes from 0x60.
    ///     The caller checks/removes sidecars between batches and records this raw-DSP route
    ///     separately from standard recognition; zero coefficients alone do not imply silence.
    /// </summary>
    internal static async Task DecodeBatchAsync(
        string executable, IReadOnlyList<string> inputPaths, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var testCancellation = TestContext.Current.CancellationToken;
        testCancellation.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentNullException.ThrowIfNull(inputPaths);
        if (inputPaths.Count is < 1 or > 32)
        {
            throw new ArgumentOutOfRangeException(nameof(inputPaths), "Oracle batches require 1–32 inputs.");
        }

        var command = new ProcessStartInfo(Path.GetFullPath(executable))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        command.ArgumentList.Add("-i");
        foreach (var input in inputPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentException.ThrowIfNullOrWhiteSpace(input);
            var absolute = Path.GetFullPath(input);
            Assert.True(File.Exists(absolute), $"Oracle input does not exist: {absolute}");
            Assert.False(File.Exists(absolute + ".wav"), $"Oracle output already exists: {absolute}.wav");
            command.ArgumentList.Add(absolute);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, testCancellation);
        deadline.CancelAfter(DecodeTimeout);
        using var process = new Process();
        process.StartInfo = command;
        process.EnableRaisingEvents = true;
        // A native exit event does not depend on EOF from either redirected pipe.
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler exitHandler = (_, _) => exited.TrySetResult();
        process.Exited += exitHandler;
        var stdout = new DiagnosticBuffer();
        var stderr = new DiagnosticBuffer();
        var stdoutDrain = Task.CompletedTask;
        var stderrDrain = Task.CompletedTask;
        StreamReader? stdoutReader = null;
        StreamReader? stderrReader = null;
        var started = false;
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            started = process.Start();
            Assert.True(started, "vgmstream could not be started.");
            // Retain the actual process handle; cleanup never finds processes by name/PID.
            _ = process.SafeHandle;
            if (process.HasExited)
            {
                exited.TrySetResult();
            }

            stdoutReader = process.StandardOutput;
            stderrReader = process.StandardError;
            stdoutDrain = DrainAsync(stdoutReader, stdout, deadline.Token);
            stderrDrain = DrainAsync(stderrReader, stderr, deadline.Token);

            var pending = new List<Task> { exited.Task, stdoutDrain, stderrDrain };
            while (pending.Count != 0)
            {
                var finished = await Task.WhenAny(pending).WaitAsync(deadline.Token).ConfigureAwait(false);
                await finished.ConfigureAwait(false); // A pipe failure stops a still-live process promptly.
                pending.Remove(finished);
            }

            deadline.Token.ThrowIfCancellationRequested();
            Assert.True(process.ExitCode == 0,
                $"vgmstream exited with {process.ExitCode}.\nstdout:\n{stdout.GetText()}\nstderr:\n{stderr.GetText()}");
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested
                                                    && !testCancellation.IsCancellationRequested
                                                    && deadline.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"vgmstream exceeded the two-minute test timeout.\nstdout:\n{stdout.GetText()}\nstderr:\n{stderr.GetText()}",
                ex);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        finally
        {
            await deadline.CancelAsync();
            if (started)
            {
                try
                {
                    // A pinned DSP decode does not launch other tools. Kill only an owned
                    // live tree; never chase an orphan using an already-reusable numeric PID.
                    if (!process.HasExited)
                    {
                        process.Kill(true);
                    }
                    else
                    {
                        exited.TrySetResult();
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
                {
                    // Cleanup remains best effort after cancellation or process exit.
                }
            }

            ClosePipe(stdoutReader);
            ClosePipe(stderrReader);
            // Share one five-second cleanup budget between the process and both drains.
            // Cancellation/closing our read ends also bounds inherited-writer pipe hangs.
            var cleanup = Task.WhenAll(started ? exited.Task : Task.CompletedTask, stdoutDrain, stderrDrain);
            try
            {
                await cleanup.WaitAsync(CleanupTimeout, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                ObserveLaterFault(cleanup);
            }

            ObserveLaterFault(stdoutDrain);
            ObserveLaterFault(stderrDrain);
            process.Exited -= exitHandler;
        }
    }

    private static async Task DrainAsync(
        StreamReader reader, DiagnosticBuffer diagnostics, CancellationToken cancellationToken)
    {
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

    private static void ClosePipe(StreamReader? reader)
    {
        try
        {
            reader?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Cleanup remains best effort after cancellation or process exit.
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
        private const int MaximumCharacters = 16 * 1024;
        private readonly Lock _gate = new();
        private readonly StringBuilder _text = new();
        private long _omitted;

        internal void Append(ReadOnlySpan<char> text)
        {
            lock (_gate)
            {
                var retained = Math.Min(text.Length, MaximumCharacters - _text.Length);
                _text.Append(text[..retained]);
                _omitted += text.Length - retained;
            }
        }

        internal string GetText()
        {
            lock (_gate)
            {
                return _text + (_omitted == 0 ? "" : $"\n[{_omitted} diagnostic characters omitted]");
            }
        }
    }
}
