using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

public sealed class AudioProcessRunnerTests
{
    [Fact]
    public async Task RunAsync_PreservesExactSmallDiagnosticsAndNonzeroExitWithoutOwningFiles()
    {
        using var fixture = new AudioProcessFixture();
        using var cancellation = FiniteShimCancellation();
        var command = fixture.Command("[Console]::Error.Write('synthetic failure'); exit 17;",
            "printf '%s' 'synthetic failure' >&2; exit 17");
        var result = await RunFinite(command, cancellation);

        Assert.Equal(17, result.ExitCode);
        Assert.Equal("synthetic failure", result.StandardError);
        fixture.AssertFilesUntouched();
        fixture.AssertRecordedProcessesExited(1);
    }

    [Fact]
    public async Task RunAsync_DrainsOversizedUnterminatedStderrAndRetainsBoundedHeadAndTail()
    {
        using var fixture = new AudioProcessFixture();
        using var cancellation = FiniteShimCancellation();
        const int payloadLength = 2 * 1024 * 1024;
        var command = fixture.Command(
            $"[Console]::Error.Write('START|' + ('x' * {payloadLength}) + '|END'); exit 23;",
            $"printf '%s' 'START|' >&2; head -c {payloadLength} /dev/zero | tr '\\000' x >&2; " +
            "printf '%s' '|END' >&2; exit 23");
        var result = await RunFinite(command, cancellation);

        Assert.Equal(23, result.ExitCode);
        Assert.StartsWith("START|", result.StandardError);
        Assert.EndsWith("|END", result.StandardError);
        Assert.Contains("[stderr truncated; 1048586 characters omitted]", result.StandardError);
        Assert.InRange(result.StandardError.Length, AudioProcessRunner.MaximumRetainedErrorCharacters,
            AudioProcessRunner.MaximumRetainedErrorCharacters + 100);
        fixture.AssertFilesUntouched();
        fixture.AssertRecordedProcessesExited(1);
    }

    [Fact]
    public async Task RunAsync_QuietLiveTreeHasNoEncodeDeadlineAndCancellationKillsBothProcesses()
    {
        using var fixture = new AudioProcessFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var operation = AudioProcessRunner.RunAsync(fixture.TreeCommand(TreeBehavior.Quiet),
            cancellation.Token, TimeSpan.FromSeconds(1));
        try
        {
            await fixture.WaitForReady();
            await Task.Delay(1250, TestContext.Current.CancellationToken);
            fixture.AssertTrackedProcessesAlive();
            Assert.False(operation.IsCompleted, "Completion grace became a whole-conversion deadline.");
            await cancellation.CancelAsync();

            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                operation.WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken));
            Assert.Equal(cancellation.Token, error.CancellationToken);
            fixture.AssertTrackedProcessesExited();
            fixture.AssertFilesUntouched();
        }
        finally
        {
            await cancellation.CancelAsync();
            fixture.KillTrackedProcesses();
            await ObserveOwnedOperation(operation);
        }
    }

    [Fact]
    public async Task RunAsync_PreCanceledNeverLaunches()
    {
        using var fixture = new AudioProcessFixture();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var command = fixture.Command("exit 0;", "exit 0");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AudioProcessRunner.RunAsync(command, cancellation.Token));

        Assert.False(File.Exists(fixture.ProcessIdsPath));
        fixture.AssertFilesUntouched();
    }

    [Fact]
    public async Task RunAsync_StderrEofWithLiveParentStartsGraceThenKillsOwnedTree()
    {
        using var fixture = new AudioProcessFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var operation = AudioProcessRunner.RunAsync(fixture.TreeCommand(TreeBehavior.CloseStderr),
            cancellation.Token, TimeSpan.FromSeconds(1));
        try
        {
            await fixture.WaitForReady();
            fixture.AssertTrackedProcessesAlive();
            Assert.False(operation.IsCompleted);
            var timer = Stopwatch.StartNew();
            fixture.Release();

            var error = await Assert.ThrowsAsync<TimeoutException>(() =>
                operation.WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken));

            Assert.Contains("completing after stderr EOF or parent exit", error.Message);
            Assert.InRange(timer.Elapsed.TotalSeconds, 0.8, 8);
            fixture.AssertTrackedProcessesExited();
            fixture.AssertFilesUntouched();
        }
        finally
        {
            await cancellation.CancelAsync();
            fixture.KillTrackedProcesses();
            await ObserveOwnedOperation(operation);
        }
    }

    [Fact]
    public async Task RunAsync_ExitedParentWithChildHeldStderrReturnsBoundedlyWithoutClaimingOrphanKill()
    {
        using var fixture = new AudioProcessFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var operation = AudioProcessRunner.RunAsync(fixture.TreeCommand(TreeBehavior.ParentExit),
            cancellation.Token, TimeSpan.FromSeconds(1));
        try
        {
            await fixture.WaitForReady();
            fixture.AssertTrackedProcessesAlive();
            fixture.Release();
            await fixture.WaitForParentExit();

            var error = await Assert.ThrowsAsync<TimeoutException>(() =>
                operation.WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken));

            Assert.Contains("completing after stderr EOF or parent exit", error.Message);
            // This is a real held pipe, not just a slow parent: the parent has
            // already exited, but our independently tracked child still lives.
            fixture.AssertOnlyTrackedChildAlive();
            fixture.AssertFilesUntouched();
        }
        finally
        {
            await cancellation.CancelAsync();
            // The fixture, not the runner, owns cleanup of this deliberately
            // orphaned test child through its previously captured process handle.
            fixture.KillTrackedProcesses();
            await ObserveOwnedOperation(operation);
        }

        fixture.AssertTrackedProcessesExited();
    }

    [Fact]
    public async Task RunAsync_QuietProcessCanFinishNormallyAfterMoreThanCompletionGrace()
    {
        using var fixture = new AudioProcessFixture();
        using var cancellation = FiniteShimCancellation();
        var command = fixture.Command("[Threading.Thread]::Sleep(1250); exit 0;", "sleep 1.25; exit 0");
        var result = await RunFinite(command, cancellation, TimeSpan.FromMilliseconds(100));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StandardError);
        fixture.AssertFilesUntouched();
        fixture.AssertRecordedProcessesExited(1);
    }

    [Fact]
    public async Task RunAsync_StderrDecoderFailureCleansUpTheStillLiveTree()
    {
        using var fixture = new AudioProcessFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var command = fixture.TreeCommand(TreeBehavior.InvalidStderr);
        command.StandardErrorEncoding = new UTF8Encoding(false, true);
        var operation = AudioProcessRunner.RunAsync(command, cancellation.Token);
        try
        {
            await fixture.WaitForReady();
            fixture.AssertTrackedProcessesAlive();
            fixture.Release();

            await Assert.ThrowsAsync<DecoderFallbackException>(() =>
                operation.WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken));

            fixture.AssertTrackedProcessesExited();
            fixture.AssertFilesUntouched();
        }
        finally
        {
            await cancellation.CancelAsync();
            fixture.KillTrackedProcesses();
            await ObserveOwnedOperation(operation);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StrictConversion_RealRunnerCancellationPreservesFilesAndCleansOwnedStages(bool byteInput)
    {
        using var fixture = new AudioProcessFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var sourceBytes = await File.ReadAllBytesAsync(fixture.InputPath, TestContext.Current.CancellationToken);
        var originalBytes = sourceBytes.ToArray();
        var command = fixture.TreeCommand(TreeBehavior.Quiet);
        var stages = new ConcurrentQueue<(string Input, string Output)>();
        AudioPcmTranscoder transcoder = (input, output, out error, token) =>
        {
            error = "";
            // A valid but not-yet-published WAV already exists while the real
            // owned process is stalled. Cancellation must not install it.
            WavWriter.WritePcm16(output, 22050, 1, [777, -888, 999, -1111]);
            stages.Enqueue((input, output));
            var processResult = AudioProcessRunner.RunAsync(command, token).GetAwaiter().GetResult();
            error = processResult.StandardError;
            return processResult.ExitCode == 0;
        };
        var operation = Task.Run(() => byteInput
            ? StrictFfmpegAudioConverter.ConvertBytes(sourceBytes, ".at3", "existing", fixture.DirectoryPath,
                22050, 1, "test audio", transcoder, cancellation.Token)
            : StrictFfmpegAudioConverter.ConvertPath(fixture.InputPath, "existing", fixture.DirectoryPath,
                22050, 1, "test audio", transcoder, cancellation.Token), CancellationToken.None);
        try
        {
            await fixture.WaitForReady();
            fixture.AssertTrackedProcessesAlive();
            var stage = Assert.Single(stages);
            Assert.NotEqual(fixture.OutputPath, stage.Output);
            Assert.Equal(fixture.DirectoryPath, Path.GetDirectoryName(stage.Output));
            Assert.EndsWith(".tmp", stage.Output);
            Assert.True(File.Exists(stage.Output));
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(stage.Input, TestContext.Current.CancellationToken));
            if (byteInput)
            {
                Assert.NotEqual(fixture.InputPath, stage.Input);
                Assert.Equal(fixture.DirectoryPath, Path.GetDirectoryName(stage.Input));
            }
            else
            {
                Assert.Equal(fixture.InputPath, stage.Input);
            }

            fixture.AssertFilesUntouched();
            await cancellation.CancelAsync();

            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                operation.WaitAsync(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken));

            Assert.Equal(cancellation.Token, error.CancellationToken);
            fixture.AssertTrackedProcessesExited();
            fixture.AssertFilesUntouched();
            Assert.Equal(originalBytes, sourceBytes);
            Assert.False(File.Exists(stage.Output));
            if (byteInput)
            {
                Assert.False(File.Exists(stage.Input));
            }

            Assert.Empty(Directory.GetFiles(fixture.DirectoryPath, "*.tmp"));
            Assert.Equal(new[] { fixture.InputPath }, Directory.GetFiles(fixture.DirectoryPath, "*.at3"));
        }
        finally
        {
            await cancellation.CancelAsync();
            fixture.KillTrackedProcesses();
            await ObserveOwnedOperation(operation);
        }
    }

    [Theory]
    [InlineData("shell")]
    [InlineData("stderr")]
    [InlineData("stdin")]
    [InlineData("stdout")]
    [InlineData("window")]
    public async Task RunAsync_RejectsUnsupportedSettingsBeforeLaunch(string setting)
    {
        using var fixture = new AudioProcessFixture();
        var command = fixture.Command("exit 0;", "exit 0");
        switch (setting)
        {
            case "shell": command.UseShellExecute = true; break;
            case "stderr": command.RedirectStandardError = false; break;
            case "stdin": command.RedirectStandardInput = true; break;
            case "stdout": command.RedirectStandardOutput = true; break;
            case "window": command.CreateNoWindow = false; break;
        }

        await Assert.ThrowsAsync<ArgumentException>(() => AudioProcessRunner.RunAsync(command, CancellationToken.None));

        Assert.False(File.Exists(fixture.ProcessIdsPath));
        fixture.AssertFilesUntouched();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(4294967295d)]
    public async Task RunAsync_RejectsInvalidCompletionGraceBeforeLaunch(double milliseconds)
    {
        using var fixture = new AudioProcessFixture();
        var command = fixture.Command("exit 0;", "exit 0");

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => AudioProcessRunner.RunAsync(command,
            CancellationToken.None, TimeSpan.FromMilliseconds(milliseconds)));

        Assert.False(File.Exists(fixture.ProcessIdsPath));
        fixture.AssertFilesUntouched();
    }

    [Fact]
    public async Task RunAsync_StartFailureDoesNotChangeCallerFiles()
    {
        using var fixture = new AudioProcessFixture();
        var command = fixture.Command("exit 0;", "exit 0");
        command.FileName = Path.Combine(fixture.DirectoryPath, "missing-audio-tool");

        await Assert.ThrowsAsync<Win32Exception>(() =>
            AudioProcessRunner.RunAsync(command, CancellationToken.None));

        Assert.False(File.Exists(fixture.ProcessIdsPath));
        fixture.AssertFilesUntouched();
    }

    private static async Task<AudioProcessResult> RunFinite(
        ProcessStartInfo command, CancellationTokenSource cancellation, TimeSpan? grace = null)
    {
        var operation = AudioProcessRunner.RunAsync(command, cancellation.Token, grace);
        try
        {
            return await operation.WaitAsync(TimeSpan.FromSeconds(50), TestContext.Current.CancellationToken);
        }
        finally
        {
            await cancellation.CancelAsync();
            await ObserveOwnedOperation(operation);
        }
    }

    private static CancellationTokenSource FiniteShimCancellation()
    {
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(45));
        return cancellation;
    }

    private static async Task ObserveOwnedOperation(Task operation)
    {
        try
        {
            await operation.WaitAsync(TimeSpan.FromSeconds(8), CancellationToken.None);
        }
        catch
        {
            // Cleanup has canceled the operation and killed any tracked live
            // processes. Observe an exceptionally late pipe fault as well.
            _ = operation.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    private enum TreeBehavior
    {
        Quiet,
        CloseStderr,
        ParentExit,
        InvalidStderr
    }

    // Adapted from the proven private SfdConverterRunnerTests fixture without
    // changing that fixture or widening video runner behavior.
    private sealed class AudioProcessFixture : IDisposable
    {
        private static readonly byte[] InputBytes = [0x52, 0x49, 0x46, 0x46, 3, 2, 1];
        private readonly byte[] _outputBytes;
        private readonly string _outputRoot;
        private readonly string _releasePath;
        private readonly string _shell;
        private readonly List<Process> _tracked = [];

        internal AudioProcessFixture()
        {
            _shell = OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                    "WindowsPowerShell", "v1.0", "powershell.exe")
                : "/bin/sh";
            Assert.SkipWhen(!File.Exists(_shell), "Platform shell unavailable for deterministic process fixture.");
            var repository = new DirectoryInfo(AppContext.BaseDirectory);
            while (repository != null && !File.Exists(Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
            {
                repository = repository.Parent;
            }

            Assert.NotNull(repository);
            _outputRoot = Path.GetFullPath(Path.Combine(repository.FullName, "TestOutput"));
            DirectoryPath = Path.Combine(_outputRoot, "audio-process-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DirectoryPath);
            ProcessIdsPath = Path.Combine(DirectoryPath, "process-ids.txt");
            _releasePath = Path.Combine(DirectoryPath, "release.txt");
            InputPath = Path.Combine(DirectoryPath, "source.at3");
            OutputPath = Path.Combine(DirectoryPath, "existing.wav");
            File.WriteAllBytes(InputPath, InputBytes);
            WavWriter.WritePcm16(OutputPath, 22050, 1, [123, -456, 789, -1234]);
            _outputBytes = File.ReadAllBytes(OutputPath);
        }

        internal string DirectoryPath { get; }
        internal string ProcessIdsPath { get; }
        internal string InputPath { get; }

        internal string OutputPath { get; }

        public void Dispose()
        {
            KillTrackedProcesses();
            foreach (var process in _tracked)
            {
                process.Dispose();
            }

            var target = Path.GetFullPath(DirectoryPath);
            Assert.Equal(_outputRoot, Path.GetDirectoryName(target));
            Assert.StartsWith("audio-process-", Path.GetFileName(target));
            if (Directory.Exists(target))
            {
                Directory.Delete(target, true);
            }
        }

        internal ProcessStartInfo Command(string windows, string unix)
        {
            return Encode(
                PublishWindows("$PID.ToString()") + windows,
                PublishUnix("printf '%s' $$") + unix);
        }

        internal ProcessStartInfo TreeCommand(TreeBehavior behavior)
        {
            var childArguments = "-NoLogo -NoProfile -NonInteractive -EncodedCommand " +
                                 Convert.ToBase64String(Encoding.Unicode.GetBytes("[Threading.Thread]::Sleep(60000)"));
            var windows = behavior == TreeBehavior.CloseStderr
                ? "Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; " +
                  "public static class AudioRunnerPipe { [DllImport(\"kernel32.dll\")] " +
                  "public static extern IntPtr GetStdHandle(int which); " +
                  "[DllImport(\"kernel32.dll\", SetLastError=true)] " +
                  "public static extern bool CloseHandle(IntPtr handle); " +
                  "[DllImport(\"kernel32.dll\", SetLastError=true)] " +
                  "public static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags); }'; " +
                  "if (-not [AudioRunnerPipe]::SetHandleInformation([AudioRunnerPipe]::GetStdHandle(-12), 1, 0)) " +
                  "{ throw 'Could not remove stderr handle inheritance' }; "
                : "";
            windows += "$childInfo = New-Object Diagnostics.ProcessStartInfo; " +
                       $"$childInfo.FileName = '{PowerShellQuote(_shell)}'; " +
                       $"$childInfo.Arguments = '{childArguments}'; " +
                       "$childInfo.UseShellExecute = $false; $childInfo.CreateNoWindow = $true; " +
                       // ParentExit intentionally leaves stderr inherited. The EOF
                       // profile isolates it and clears unrelated inherited copies.
                       (behavior == TreeBehavior.ParentExit ? "" : "$childInfo.RedirectStandardError = $true; ") +
                       "$childProcess = [Diagnostics.Process]::Start($childInfo); " +
                       PublishWindows("($PID.ToString() + ',' + $childProcess.Id)");
            var unix = (behavior == TreeBehavior.ParentExit ? "sleep 60 & " : "sleep 60 2>/dev/null & ") +
                       "child=$!; " + PublishUnix("printf '%s,%s' $$ $child");
            if (behavior != TreeBehavior.Quiet)
            {
                windows += $"while (-not [IO.File]::Exists('{PowerShellQuote(_releasePath)}')) " +
                           "{ [Threading.Thread]::Sleep(25) }; ";
                unix += $"while test ! -f '{ShellQuote(_releasePath)}'; do sleep 0.025; done; ";
            }

            if (behavior == TreeBehavior.CloseStderr)
            {
                windows += "[Console]::Error.Flush(); " +
                           "if (-not [AudioRunnerPipe]::CloseHandle([AudioRunnerPipe]::GetStdHandle(-12))) { exit 29 }; ";
                unix += "exec 2>&-; ";
            }

            if (behavior == TreeBehavior.InvalidStderr)
            {
                windows +=
                    "$errorBytes = [Console]::OpenStandardError(); $errorBytes.WriteByte(255); $errorBytes.Flush(); ";
                unix += "printf '\\377' >&2; ";
            }

            return behavior == TreeBehavior.ParentExit
                ? Encode(windows + "exit 0;", unix + "exit 0")
                : Encode(windows + "[Threading.Thread]::Sleep(60000);", unix + "wait");
        }

        private static string PowerShellQuote(string value)
        {
            return value.Replace("'", "''", StringComparison.Ordinal);
        }

        private static string ShellQuote(string value)
        {
            return value.Replace("'", "'\"'\"'", StringComparison.Ordinal);
        }

        private ProcessStartInfo Encode(string windows, string unix)
        {
            var result = new ProcessStartInfo(_shell)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };
            if (OperatingSystem.IsWindows())
            {
                result.ArgumentList.Add("-NoLogo");
                result.ArgumentList.Add("-NoProfile");
                result.ArgumentList.Add("-NonInteractive");
                result.ArgumentList.Add("-EncodedCommand");
                result.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(
                    "$ErrorActionPreference = 'Stop'; " + windows)));
            }
            else
            {
                result.ArgumentList.Add("-c");
                result.ArgumentList.Add(unix);
            }

            return result;
        }

        private string PublishWindows(string value)
        {
            return $"[IO.File]::WriteAllText('{PowerShellQuote(ProcessIdsPath)}.pending', {value}); " +
                   $"[IO.File]::Move('{PowerShellQuote(ProcessIdsPath)}.pending', '{PowerShellQuote(ProcessIdsPath)}'); ";
        }

        private string PublishUnix(string command)
        {
            return $"{command} > '{ShellQuote(ProcessIdsPath)}.pending'; " +
                   $"mv '{ShellQuote(ProcessIdsPath)}.pending' '{ShellQuote(ProcessIdsPath)}'; ";
        }

        internal async Task WaitForReady()
        {
            var timer = Stopwatch.StartNew();
            // Cold PowerShell/Add-Type startup is not part of the cancellation
            // or completion-grace deadline under test.
            while (!File.Exists(ProcessIdsPath) && timer.Elapsed < TimeSpan.FromSeconds(30))
            {
                await Task.Delay(25, TestContext.Current.CancellationToken);
            }

            Assert.True(File.Exists(ProcessIdsPath), "Audio shim did not publish readiness.");
            var ids = ReadIds();
            Assert.Equal(2, ids.Length);
            foreach (var id in ids)
            {
                var process = Process.GetProcessById(id);
                _tracked.Add(process);
                // Capture the actual process while alive, not a new process
                // found by a potentially reused numeric PID during cleanup.
                _ = process.SafeHandle;
                process.EnableRaisingEvents = true;
                Assert.False(process.HasExited);
            }
        }

        internal void Release()
        {
            File.WriteAllText(_releasePath, "continue");
        }

        internal void AssertFilesUntouched()
        {
            Assert.Equal(InputBytes, File.ReadAllBytes(InputPath));
            Assert.Equal(_outputBytes, File.ReadAllBytes(OutputPath));
        }

        internal void AssertTrackedProcessesAlive()
        {
            Assert.Equal(2, _tracked.Count);
            foreach (var process in _tracked)
            {
                Assert.False(process.HasExited, $"Owned process {process.Id} exited before the trigger.");
            }
        }

        internal async Task WaitForParentExit()
        {
            Assert.Equal(2, _tracked.Count);
            await _tracked[0].WaitForExitAsync()
                .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }

        internal void AssertOnlyTrackedChildAlive()
        {
            Assert.True(_tracked[0].HasExited);
            Assert.False(_tracked[1].HasExited, "The held-pipe witness child unexpectedly exited.");
        }

        internal void AssertTrackedProcessesExited()
        {
            Assert.Equal(2, _tracked.Count);
            foreach (var process in _tracked)
            {
                Assert.True(process.WaitForExit(2000), $"Owned process {process.Id} survived runner cleanup.");
            }
        }

        internal void AssertRecordedProcessesExited(int count)
        {
            var ids = ReadIds();
            Assert.Equal(count, ids.Length);
            foreach (var id in ids)
            {
                try
                {
                    using var process = Process.GetProcessById(id);
                    Assert.True(process.WaitForExit(1000), $"Completed shim {id} is still alive.");
                }
                catch (ArgumentException)
                {
                    // The shim may already have exited before this cleanup check.
                }
            }
        }

        private int[] ReadIds()
        {
            return File.Exists(ProcessIdsPath)
                ? File.ReadAllText(ProcessIdsPath).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse)
                    .ToArray()
                : [];
        }

        internal void KillTrackedProcesses()
        {
            foreach (var process in _tracked)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(true);
                    }

                    process.WaitForExit(2000);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception
                                               or NotSupportedException)
                {
                    // The shim may already have exited before this cleanup check.
                }
            }
        }
    }
}
