// SPDX-License-Identifier: 0BSD

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Owns one trusted encoder shim, its exact process handle and tiny signal/output files.</summary>
internal sealed class StrEncoderProcessFixture : IDisposable
{
    private readonly VideoConversionTestDirectory _directory;
    private readonly string _shell;
    private readonly string _readyPath;
    private readonly string _releasePath;
    private Process? _process;

    /// <summary>Locates the existing platform shell and creates only this instance's flat synthetic-output directory.</summary>
    internal StrEncoderProcessFixture()
    {
        _shell = OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe")
            : "/bin/sh";
        Assert.SkipWhen(!File.Exists(_shell), "The platform shell is unavailable for the STR encoder fixture.");
        _directory = new VideoConversionTestDirectory();
        _readyPath = Path.Combine(_directory.Path, "ready");
        _releasePath = Path.Combine(_directory.Path, "release");
        OutputPath = Path.Combine(_directory.Path, "target space's.mp4");
        CapturedInputPath = Path.Combine(_directory.Path, "stdin space's.rgb");
    }

    /// <summary>The exact synthetic encoder destination containing spaces and an apostrophe.</summary>
    internal string OutputPath { get; }

    /// <summary>The independently captured bytes actually accepted by the child's stdin.</summary>
    internal string CapturedInputPath { get; }

    /// <summary>Builds literal argv for a ready-signaled shim which waits for explicit release before its supplied program.</summary>
    /// <param name="windows">Trusted test-authored PowerShell body.</param>
    /// <param name="unix">Trusted test-authored POSIX shell body.</param>
    /// <returns>The platform executable and complete argument tokens, without quoting or reparsing those tokens.</returns>
    internal (string Executable, IReadOnlyList<string> Arguments) Command(string windows, string unix)
    {
        var publishWindows = $"[IO.File]::WriteAllText('{PowerShellQuote(_readyPath)}.pending', $PID.ToString()); " +
            $"[IO.File]::Move('{PowerShellQuote(_readyPath)}.pending', '{PowerShellQuote(_readyPath)}'); " +
            $"while (-not [IO.File]::Exists('{PowerShellQuote(_releasePath)}')) {{ [Threading.Thread]::Sleep(25) }}; ";
        var publishUnix = $"printf '%s' $$ > '{ShellQuote(_readyPath)}.pending'; " +
            $"mv '{ShellQuote(_readyPath)}.pending' '{ShellQuote(_readyPath)}'; " +
            $"while test ! -f '{ShellQuote(_releasePath)}'; do sleep 0.025; done; ";
        return OperatingSystem.IsWindows()
            ? (_shell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand",
                Convert.ToBase64String(Encoding.Unicode.GetBytes("$ErrorActionPreference = 'Stop'; " + publishWindows + windows))])
            : (_shell, ["-c", publishUnix + unix]);
    }

    /// <summary>Builds a shim which preserves every byte accepted through stdin in the independently named capture file.</summary>
    /// <param name="stayQuietAfterInput">Whether to remain alive with open stderr after actual input EOF.</param>
    /// <returns>The unchanged raw-copy shim, with its completion behavior selected by the test.</returns>
    internal (string Executable, IReadOnlyList<string> Arguments) CaptureCommand(bool stayQuietAfterInput = false)
    {
        var windows = $"$capture = [IO.File]::Create('{PowerShellQuote(CapturedInputPath)}'); " +
            "try { [Console]::OpenStandardInput().CopyTo($capture) } finally { $capture.Dispose() }; ";
        var unix = $"cat > '{ShellQuote(CapturedInputPath)}'; ";
        if (stayQuietAfterInput)
        {
            windows += "[Threading.Thread]::Sleep(60000);";
            unix += "sleep 60;";
        }
        return Command(windows, unix);
    }

    /// <summary>Passes the generated script and captured-input filenames as actual literal argv, including spaces and apostrophes.</summary>
    /// <returns>A ready-signaled raw-copy invocation whose paths are independent argument tokens.</returns>
    internal (string Executable, IReadOnlyList<string> Arguments) LiteralCaptureCommand()
    {
        var windows = OperatingSystem.IsWindows();
        var command = Command("$capture = [IO.File]::Create($capturePath); " +
            "try { [Console]::OpenStandardInput().CopyTo($capture) } finally { $capture.Dispose() };",
            "cat > \"$1\"");
        var scriptPath = Path.Combine(_directory.Path, windows ? "encoder space's.ps1" : "encoder space's.sh");
        var script = windows
            ? "param([string]$capturePath)\n" + Encoding.Unicode.GetString(Convert.FromBase64String(command.Arguments[^1]))
            : command.Arguments[1];
        File.WriteAllText(scriptPath, script, new UTF8Encoding(false));
        return windows
            ? (_shell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File",
                scriptPath, CapturedInputPath])
            : (_shell, [scriptPath, CapturedInputPath]);
    }

    /// <summary>Waits for the atomically complete PID signal, then retains only that fixture process's actual handle.</summary>
    /// <param name="cancellationToken">Test cancellation for the readiness wait.</param>
    /// <returns>Completion once the shim is held at its release gate and its process handle is retained.</returns>
    internal async Task WaitReadyAsync(CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        while (!File.Exists(_readyPath) && timer.Elapsed < TimeSpan.FromSeconds(20))
        {
            await Task.Delay(25, cancellationToken);
        }
        Assert.True(File.Exists(_readyPath), "The STR encoder shim did not publish its ready signal.");
        var id = int.Parse(await File.ReadAllTextAsync(_readyPath, cancellationToken), CultureInfo.InvariantCulture);
        _process = Process.GetProcessById(id);
        Assert.False(_process.HasExited);
    }

    /// <summary>Releases this shim's program after the test has retained its process handle.</summary>
    internal void Release() => File.WriteAllText(_releasePath, "continue");

    /// <summary>Checks the already retained exact process has exited before conversion returns or releases an input.</summary>
    internal void AssertExited()
    {
        Assert.NotNull(_process);
        Assert.True(_process.WaitForExit(1000), "The owned STR encoder survived conversion completion.");
    }

    /// <summary>Quotes a fixture-owned path embedded in a trusted PowerShell single-quoted literal.</summary>
    /// <param name="path">The generated path, never untrusted shell code.</param>
    /// <returns>The literal's escaped contents.</returns>
    internal static string PowerShellQuote(string path) => path.Replace("'", "''", StringComparison.Ordinal);

    /// <summary>Quotes a fixture-owned path embedded in a trusted POSIX shell single-quoted literal.</summary>
    /// <param name="path">The generated path, never untrusted shell code.</param>
    /// <returns>The literal's escaped contents.</returns>
    internal static string ShellQuote(string path) => path.Replace("'", "'\"'\"'", StringComparison.Ordinal);

    /// <summary>Reaps only the retained fixture handle, then removes the exact existing flat output owner.</summary>
    public void Dispose()
    {
        if (_process is not null)
        {
            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                }
                _process.WaitForExit(2000);
            }
            catch (Exception failure) when (failure is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // Shared may have already retired this retained process; no process-name or fresh PID search is used.
            }
            finally
            {
                _process.Dispose();
            }
        }
        _directory.Dispose();
    }
}
