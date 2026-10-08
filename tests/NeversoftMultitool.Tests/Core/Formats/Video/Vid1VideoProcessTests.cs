using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using NeversoftMultitool.Core.Formats.Vid1;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Exercises the converter's actual process adapter, including quiet cancellation and diagnostic limits.</summary>
public sealed class Vid1VideoProcessTests(TestPaths paths)
{
    /// <summary>A canceled conversion must not start even an invalid executable.</summary>
    [Fact]
    public void AlreadyCanceledDoesNotLaunch()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.False(Vid1VideoConverter.TryRunProcess("missing-vid1-process-fixture", "", out var stderr,
            out var error, cancellation.Token));
        Assert.Empty(stderr);
        Assert.Equal("Cancelled", error);
    }

    /// <summary>Exit status and trimmed diagnostic failures retain the existing converter contract.</summary>
    /// <param name="exitCode">The fixture's requested exit status.</param>
    /// <param name="message">Optional stderr text.</param>
    [Theory]
    [InlineData(0, "diagnostic")]
    [InlineData(7, "diagnostic")]
    [InlineData(7, "")]
    public void ExitAndDiagnosticContractIsPreserved(int exitCode, string message)
    {
        var command = Command($"[Console]::Error.Write('{message}'); exit {exitCode}",
            $"printf '%s' '{message}' >&2; exit {exitCode}");
        var success = Vid1VideoConverter.TryRunProcess(command.Executable, command.Arguments,
            out var stderr, out var error, TestContext.Current.CancellationToken);
        Assert.Equal(exitCode == 0, success);
        Assert.Equal(message, stderr);
        var failure = message.Length > 0 ? message :
            $"{Path.GetFileName(command.Executable)} exited with code {exitCode}";
        Assert.Equal(exitCode == 0 ? "" : failure, error);
    }

    /// <summary>A noisy child drains fully while retaining only the Shared diagnostic budget.</summary>
    [Fact]
    public void LargeDiagnosticsAreBoundedAndRetainBothEnds()
    {
        var command = Command("[Console]::Error.Write('start:' + ('x' * 2097152) + ':end')",
            "printf 'start:' >&2; head -c 2097152 /dev/zero | tr '\\000' x >&2; printf ':end' >&2");
        Assert.True(Vid1VideoConverter.TryRunProcess(command.Executable, command.Arguments,
            out var stderr, out var error, TestContext.Current.CancellationToken), error);
        Assert.StartsWith("start:", stderr);
        Assert.EndsWith(":end", stderr);
        Assert.InRange(stderr.Length, 1, MediaProcessRunner.MaximumRetainedErrorCharacters + 1024);
    }

    /// <summary>Cancellation interrupts an open, quiet diagnostic pipe and retires its owned child before returning.</summary>
    [Fact]
    public async Task CancellationStopsQuietChild()
    {
        Assert.NotNull(paths.TestOutputDir);
        var directory = Path.Combine(paths.TestOutputDir, "vid1-process-" + Guid.NewGuid().ToString("N"));
        var pidPath = Path.Combine(directory, "owned.pid");
        var escapedWindowsPath = pidPath.Replace("'", "''", StringComparison.Ordinal);
        var escapedUnixPath = pidPath.Replace("'", "'\\''", StringComparison.Ordinal);
        var command = Command($"[IO.File]::WriteAllText('{escapedWindowsPath}.pending', $PID.ToString()); " +
                              $"[IO.File]::Move('{escapedWindowsPath}.pending', '{escapedWindowsPath}'); " +
                              "[Threading.Thread]::Sleep(60000)",
            $"printf '%s' $$ > '{escapedUnixPath}.pending'; mv '{escapedUnixPath}.pending' '{escapedUnixPath}'; sleep 60");
        Directory.CreateDirectory(directory);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var conversion = Task.Run(() =>
        {
            var success = Vid1VideoConverter.TryRunProcess(command.Executable, command.Arguments,
                out var stderr, out var error, cancellation.Token);
            return (success, stderr, error);
        }, CancellationToken.None);
        Process? child = null;
        try
        {
            using var readiness = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            readiness.CancelAfter(TimeSpan.FromSeconds(20));
            while (!File.Exists(pidPath) || new FileInfo(pidPath).Length == 0)
            {
                await Task.Delay(25, readiness.Token);
            }
            var pid = int.Parse(await File.ReadAllTextAsync(pidPath, readiness.Token),
                System.Globalization.CultureInfo.InvariantCulture);
            child = Process.GetProcessById(pid);
            Assert.False(child.HasExited);
            Assert.False(conversion.IsCompleted);
            await cancellation.CancelAsync();
            var result = await conversion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(result.success);
            Assert.Equal("Cancelled", result.error);
            Assert.Empty(result.stderr);
            Assert.True(child.HasExited);
        }
        finally
        {
            await cancellation.CancelAsync();
            try
            {
                if (child is { HasExited: false })
                {
                    child.Kill(true);
                    await child.WaitForExitAsync(CancellationToken.None)
                        .WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None);
                }
            }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception or TimeoutException)
            {
                // Cleanup races must not replace the original assertion; the conversion owner also retires this child.
            }
            finally
            {
                child?.Dispose();
                try
                {
                    await conversion.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
                }
                catch (TimeoutException)
                {
                    // The failed readiness/completion assertion already reports the stuck conversion.
                }
                finally
                {
                    Directory.Delete(directory, true);
                }
            }
        }
    }

    /// <summary>Builds a literal script command for the host's existing shell, without launching it.</summary>
    /// <param name="windows">Windows PowerShell fixture source.</param>
    /// <param name="unix">POSIX shell fixture source.</param>
    /// <returns>The shell executable and correctly quoted argument string.</returns>
    private static (string Executable, string Arguments) Command(string windows, string unix)
    {
        if (OperatingSystem.IsWindows())
        {
            var shell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                "WindowsPowerShell", "v1.0", "powershell.exe");
            Assert.SkipWhen(!File.Exists(shell), "Windows PowerShell is unavailable for the process fixture.");
            return (shell, "-NoLogo -NoProfile -NonInteractive -EncodedCommand " +
                           Convert.ToBase64String(Encoding.Unicode.GetBytes(windows)));
        }

        Assert.SkipWhen(!File.Exists("/bin/sh"), "POSIX shell is unavailable for the process fixture.");
        return ("/bin/sh", "-c \"" + unix.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal) + "\"");
    }
}
