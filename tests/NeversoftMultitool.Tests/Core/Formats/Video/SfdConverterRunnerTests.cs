using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

public sealed class SfdConverterRunnerTests
{
    private static readonly double[] ExpectedProgress = [0.25, 1.0];

    [Fact]
    public async Task RunFfmpegAsync_DrainsLargeStderrBeforeTheChildConsumesStdinAndReportsProgress()
    {
        using var fixture = new RunnerProcessFixture();
        using var cancellation = CompletionCancellation();
        var input = new byte[4 * 1024 * 1024];
        var progress = new ConcurrentQueue<double>();
        // The diagnostic alone exceeds pipe capacity. Writing all stdin before
        // draining stderr deadlocks before this shim ever reaches its input read.
        var command = fixture.Command(
            "[Console]::Error.WriteLine('x' * 262144); " +
            "[Console]::Error.WriteLine('frame=1 time=00:00:01.25 bitrate=N/A'); [Console]::Error.Flush(); " +
            "$received = New-Object IO.MemoryStream; [Console]::OpenStandardInput().CopyTo($received); " +
            $"[IO.File]::WriteAllText('{PowerShellQuote(fixture.ByteCountPath)}', $received.Length.ToString()); " +
            $"if ($received.Length -ne {input.Length}) {{ exit 9 }}; " +
            "[Console]::Error.WriteLine('frame=2 time=00:00:09.00 bitrate=N/A');",
            "head -c 262144 /dev/zero | tr '\\000' x >&2; printf '\\n' >&2; " +
            "printf '%s\\n' 'frame=1 time=00:00:01.25 bitrate=N/A' >&2; received=$(wc -c); " +
            $"printf '%s' \"$received\" > '{ShellQuote(fixture.ByteCountPath)}'; " +
            $"test $received -eq {input.Length} || exit 9; " +
            "printf '%s\\n' 'frame=2 time=00:00:09.00 bitrate=N/A' >&2");

        var result = await SfdConverter.RunFfmpegAsync(command.Executable, command.Arguments,
                fixture.OutputPath, 5, new InlineProgress(progress.Enqueue), cancellation.Token, input)
            .WaitAsync(TimeSpan.FromSeconds(45), TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(fixture.OutputPath, result.OutputPath);
        Assert.Equal(input.LongLength, long.Parse(await File.ReadAllTextAsync(fixture.ByteCountPath, TestContext.Current.CancellationToken)));
        Assert.Equal(ExpectedProgress, progress.ToArray());
        fixture.AssertRecordedProcessesExited();
        fixture.AssertOutputUntouched();
    }

    [Fact]
    public async Task RunFfmpegAsync_SuccessfulEarlyStdinCloseStillSucceeds()
    {
        using var fixture = new RunnerProcessFixture();
        using var cancellation = CompletionCancellation();
        // A successful consumer need not read the entire archive member. Its
        // closed pipe must not replace the successful exit with an I/O error.
        var command = fixture.Command("exit 0;", "exit 0");
        var result = await SfdConverter.RunFfmpegAsync(command.Executable, command.Arguments,
                fixture.OutputPath, 0, null, cancellation.Token, new byte[4 * 1024 * 1024])
            .WaitAsync(TimeSpan.FromSeconds(45), TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(fixture.OutputPath, result.OutputPath);
        fixture.AssertRecordedProcessesExited();
        fixture.AssertOutputUntouched();
    }

    /// <summary>Actual process argv preserves spaces and apostrophes in the script, input and output filenames.</summary>
    /// <returns>Completion after the child copies the exact named input to the exact named output.</returns>
    [Fact]
    public async Task RunFfmpegAsync_LiteralArgumentsPreserveSpacesAndApostrophes()
    {
        using var fixture = new RunnerProcessFixture();
        using var cancellation = CompletionCancellation();
        var inputPath = Path.Combine(fixture.OutputDirectory, "source space's.sfd");
        var outputPath = Path.Combine(fixture.OutputDirectory, "target space's.mp4");
        byte[] expected = [0, 255, 128, 13, 10, 65];
        await File.WriteAllBytesAsync(inputPath, expected, TestContext.Current.CancellationToken);
        var command = fixture.CopyCommand(inputPath, outputPath);

        var result = await SfdConverter.RunFfmpegAsync(command.Executable, command.Arguments,
                outputPath, 0, null, cancellation.Token)
            .WaitAsync(TimeSpan.FromSeconds(45), TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(outputPath, result.OutputPath);
        Assert.Equal(expected, await File.ReadAllBytesAsync(outputPath, TestContext.Current.CancellationToken));
        Assert.Equal(expected, await File.ReadAllBytesAsync(inputPath, TestContext.Current.CancellationToken));
        fixture.AssertRecordedProcessesExited();
        fixture.AssertOutputUntouched();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunFfmpegAsync_QuietConversionHasNoEncodeDeadlineAndCancellationKillsItsTree(bool stdin)
    {
        using var fixture = new RunnerProcessFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var command = fixture.StalledTreeCommand();
        var conversion = SfdConverter.RunFfmpegAsync(command.Executable, command.Arguments,
            fixture.OutputPath, 0, null, cancellation.Token,
            stdin ? new byte[4 * 1024 * 1024] : null, TimeSpan.FromSeconds(1));
        try
        {
            await fixture.WaitForRecordedProcesses();
            // The one-second override is a completion grace, not a conversion
            // deadline. Neither exit nor stderr EOF has occurred while quiet.
            await Task.Delay(TimeSpan.FromMilliseconds(1250), TestContext.Current.CancellationToken);
            Assert.False(conversion.IsCompleted, "A live, quiet encode acquired a whole-conversion deadline");
            fixture.AssertRecordedProcessesAlive();
            await cancellation.CancelAsync();

            var result = await conversion.WaitAsync(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken);
            Assert.False(result.Success);
            Assert.Equal("Cancelled", result.ErrorMessage);
            Assert.Null(result.OutputPath);
            fixture.AssertRecordedProcessesExited(2);
            fixture.AssertOutputUntouched();
        }
        finally
        {
            await cancellation.CancelAsync();
            await ObserveCleanup(conversion);
        }
    }

    [Fact]
    public async Task RunFfmpegAsync_AlreadyCancelledNeverLaunches()
    {
        using var fixture = new RunnerProcessFixture();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var command = fixture.Command("exit 0;", "exit 0");

        var result = await SfdConverter.RunFfmpegAsync(command.Executable, command.Arguments,
            fixture.OutputPath, 0, null, cancellation.Token, new byte[4 * 1024 * 1024]);

        Assert.False(result.Success);
        Assert.Equal("Cancelled", result.ErrorMessage);
        Assert.False(File.Exists(fixture.ProcessIdsPath));
        fixture.AssertOutputUntouched();
    }

    [Fact]
    public async Task RunnerFixture_StderrEofOccursWithLiveParentAndChildAndBlockedStdin()
    {
        using var fixture = new RunnerProcessFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var command = fixture.StalledTreeCommand(true);
        // Observe the pipe directly, independently of RunFfmpegAsync. A shim
        // that only closes one of several inherited write handles never emits
        // EOF and cannot exercise the runner's completion-grace contract.
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(command.Executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardInput = true
            };
        foreach (var argument in command.Arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }
        Assert.True(process.Start());
        var stderr = process.StandardError.ReadToEndAsync(cancellation.Token);
        var input = Task.Run(async () =>
            await process.StandardInput.BaseStream.WriteAsync(new byte[4 * 1024 * 1024], cancellation.Token), TestContext.Current.CancellationToken);
        try
        {
            await fixture.WaitForRecordedProcesses();
            fixture.AssertRecordedProcessesAlive();
            Assert.False(stderr.IsCompleted, "The diagnostic pipe closed before the release trigger");
            Assert.False(input.IsCompleted, "The quiet shim unexpectedly consumed or closed stdin");
            fixture.Release();

            // PowerShell can emit a CLIXML serialization preamble for Add-Type
            // diagnostics. ReadToEnd completion proves EOF regardless of that
            // incidental text; it need not be an empty diagnostic stream.
            await stderr.WaitAsync(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken);
            fixture.AssertRecordedProcessesAlive();
            Assert.False(input.IsCompleted, "Stderr EOF must not close stdin or terminate the live shim");
            fixture.AssertOutputUntouched();
        }
        finally
        {
            await cancellation.CancelAsync();
            if (!process.HasExited)
            {
                process.Kill(true);
            }

            await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None);
            await ObserveCleanup(input);
            await ObserveCleanup(stderr);
        }

        fixture.AssertRecordedProcessesExited(2);
    }

    [Fact]
    public async Task RunFfmpegAsync_StderrEofStartsBoundedCompletionGraceAndKillsStillLiveTree()
    {
        using var fixture = new RunnerProcessFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var command = fixture.StalledTreeCommand(true);
        // Input also remains blocked: EOF must put a bound on all owned I/O
        // and process exit, not only the already-completed diagnostic stream.
        var conversion = SfdConverter.RunFfmpegAsync(command.Executable, command.Arguments,
            fixture.OutputPath, 0, null, cancellation.Token, new byte[4 * 1024 * 1024],
            TimeSpan.FromSeconds(1));
        try
        {
            await fixture.WaitForRecordedProcesses();
            fixture.AssertRecordedProcessesAlive();
            var timer = Stopwatch.StartNew();
            fixture.Release();

            var result = await conversion.WaitAsync(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken);
            Assert.False(result.Success);
            Assert.Contains("timed out", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            Assert.InRange(timer.Elapsed.TotalSeconds, 0.8, 6);
            fixture.AssertRecordedProcessesExited(2);
            fixture.AssertOutputUntouched();
        }
        finally
        {
            await cancellation.CancelAsync();
            await ObserveCleanup(conversion);
        }
    }

    [Fact]
    public async Task RunFfmpegAsync_NonzeroExitReportsFailureWithoutDeletingOutput()
    {
        using var fixture = new RunnerProcessFixture();
        using var cancellation = CompletionCancellation();
        var command = fixture.Command("[Console]::Error.WriteLine('synthetic failure'); exit 17;",
            "printf '%s\\n' 'synthetic failure' >&2; exit 17");

        var result = await SfdConverter.RunFfmpegAsync(command.Executable, command.Arguments,
                fixture.OutputPath, 0, null, cancellation.Token)
            .WaitAsync(TimeSpan.FromSeconds(45), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("ffmpeg exited with code 17", result.ErrorMessage);
        Assert.Null(result.OutputPath);
        fixture.AssertRecordedProcessesExited();
        fixture.AssertOutputUntouched();
    }

    [Fact]
    public async Task RunFfmpegAsync_ProgressCallbackExceptionCleansUpLiveProcessTree()
    {
        using var fixture = new RunnerProcessFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var command = fixture.StalledTreeCommand(progressAfterRelease: true);
        const string message = "runner progress callback failed";
        var conversion = SfdConverter.RunFfmpegAsync(command.Executable, command.Arguments,
            fixture.OutputPath, 2, new InlineProgress(_ => throw new InvalidOperationException(message)),
            cancellation.Token, new byte[4 * 1024 * 1024]);
        try
        {
            await fixture.WaitForRecordedProcesses();
            fixture.AssertRecordedProcessesAlive();
            fixture.Release();

            var result = await conversion.WaitAsync(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken);
            Assert.False(result.Success);
            Assert.Equal(message, result.ErrorMessage);
            fixture.AssertRecordedProcessesExited(2);
            fixture.AssertOutputUntouched();
        }
        finally
        {
            await cancellation.CancelAsync();
            await ObserveCleanup(conversion);
        }
    }

    [Fact]
    public async Task ConvertToMp4_RealRunnerCancellationPreservesSourceAndDestinationAndCleansStage()
    {
        using var fixture = new RunnerProcessFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var sourceBytes = new byte[] { 0, 0, 1, 0xBA, 0x21, 0, 1, 0, 1, 0x80, 0, 1 };
        await File.WriteAllBytesAsync(fixture.InputPath, sourceBytes, TestContext.Current.CancellationToken);
        var command = fixture.StalledTreeCommand();
        var stages = new ConcurrentQueue<string>();
        SfdConverter.FfmpegRunner runner = (_, _, outputPath, totalSeconds, progress, token, stdinData) =>
        {
            // Model an encoder that already opened/wrote its temporary output.
            // This test composes the public staging path with the real runner,
            // not a synthetic cancellation result returned by the delegate.
            File.WriteAllBytes(outputPath, [0, 0, 0, 24, (byte)'f', (byte)'t', (byte)'y', (byte)'p']);
            stages.Enqueue(outputPath);
            return SfdConverter.RunFfmpegAsync(command.Executable, command.Arguments,
                outputPath, totalSeconds, progress, token, stdinData).GetAwaiter().GetResult();
        };
        var conversion = Task.Run(() => SfdConverter.ConvertToMp4(fixture.InputPath, fixture.OutputDirectory,
            () => command.Executable, _ => null, runner, cancellationToken: cancellation.Token), CancellationToken.None);
        try
        {
            await fixture.WaitForRecordedProcesses();
            fixture.AssertRecordedProcessesAlive();
            var stage = Assert.Single(stages);
            Assert.NotEqual(fixture.OutputPath, stage);
            Assert.Equal(fixture.OutputDirectory, Path.GetDirectoryName(stage));
            Assert.True(File.Exists(stage));
            await cancellation.CancelAsync();

            var result = await conversion.WaitAsync(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken);
            Assert.False(result.Success);
            Assert.Equal("Cancelled", result.ErrorMessage);
            Assert.Equal(sourceBytes, await File.ReadAllBytesAsync(fixture.InputPath, TestContext.Current.CancellationToken));
            fixture.AssertOutputUntouched();
            Assert.False(File.Exists(stage));
            Assert.Equal(new[] { fixture.OutputPath }, Directory.GetFiles(fixture.OutputDirectory));
            fixture.AssertRecordedProcessesExited(2);
        }
        finally
        {
            await cancellation.CancelAsync();
            await ObserveCleanup(conversion);
        }
    }

    private static CancellationTokenSource CompletionCancellation()
    {
        // Emergency harness bound for finite shims, with cold shell startup
        // allowance. This is deliberately not the runner's completion grace.
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(40));
        return cancellation;
    }

    private static async Task ObserveCleanup(Task conversion)
    {
        try
        {
            await conversion.WaitAsync(TimeSpan.FromSeconds(6), CancellationToken.None);
        }
        catch
        {
            /* Preserve the test failure; fixture disposal is final best-effort process cleanup. */
        }
    }

    private static string PowerShellQuote(string value)
    {
        return value.Replace("'", "''", StringComparison.Ordinal);
    }

    private static string ShellQuote(string value)
    {
        return value.Replace("'", "'\"'\"'", StringComparison.Ordinal);
    }

    // Progress<T> posts callbacks asynchronously and would not test the runner's
    // handling of an exception raised inside its owned stderr-drain task.
    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value)
        {
            report(value);
        }
    }

    private sealed class RunnerProcessFixture : IDisposable
    {
        private static readonly byte[] ExistingOutput =
        [
            0, 0, 0, 24, (byte)'f', (byte)'t', (byte)'y', (byte)'p',
            (byte)'i', (byte)'s', (byte)'o', (byte)'m', 0, 0, 0, 0,
            (byte)'i', (byte)'s', (byte)'o', (byte)'m', (byte)'m', (byte)'p', (byte)'4', (byte)'2'
        ];

        private readonly string _directory;
        private readonly string _releasePath;
        private readonly string _shell;

        internal RunnerProcessFixture()
        {
            _shell = OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                    "WindowsPowerShell", "v1.0", "powershell.exe")
                : "/bin/sh";
            Assert.SkipWhen(!File.Exists(_shell), "Platform shell unavailable for deterministic subprocess test");
            var repository = new DirectoryInfo(AppContext.BaseDirectory);
            while (repository != null && !File.Exists(Path.Combine(repository.FullName, "CLAUDE.md")))
            {
                repository = repository.Parent;
            }

            Assert.NotNull(repository);
            _directory = Path.Combine(repository.FullName, "TestOutput", "sfd-runner-" + Guid.NewGuid().ToString("N"));
            OutputDirectory = Path.Combine(_directory, "output");
            Directory.CreateDirectory(OutputDirectory);
            InputPath = Path.Combine(_directory, "movie.sfd");
            OutputPath = Path.Combine(OutputDirectory, "movie.mp4");
            File.WriteAllBytes(OutputPath, ExistingOutput);
            ProcessIdsPath = Path.Combine(_directory, "process-ids.txt");
            ByteCountPath = Path.Combine(_directory, "byte-count.txt");
            _releasePath = Path.Combine(_directory, "release.txt");
        }

        internal string InputPath { get; }
        internal string OutputDirectory { get; }
        internal string OutputPath { get; }
        internal string ProcessIdsPath { get; }
        internal string ByteCountPath { get; }

        public void Dispose()
        {
            foreach (var id in ReadProcessIds())
            {
                try
                {
                    using var process = Process.GetProcessById(id);
                    if (!process.HasExited)
                    {
                        process.Kill(true);
                    }

                    process.WaitForExit(1000);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException
                                               or Win32Exception)
                {
                    // The recorded child may already have exited before cleanup can open it.
                }
            }

            Directory.Delete(_directory, true);
        }

        /// <summary>Prepends the existing atomic process-readiness marker to an exact platform shim.</summary>
        /// <param name="windows">The original PowerShell program.</param>
        /// <param name="unix">The original POSIX shell program.</param>
        /// <returns>The executable and literal platform argument tokens.</returns>
        internal (string Executable, IReadOnlyList<string> Arguments) Command(string windows, string unix)
        {
            return EncodeCommand(
                PublishWindowsProcessIds("$PID.ToString()") + windows,
                PublishUnixProcessIds("printf '%s' $$") + unix);
        }

        /// <summary>Writes a fixture-owned copy script and passes its three filenames as literal process tokens.</summary>
        /// <param name="inputPath">The exact existing file whose bytes must be copied unchanged.</param>
        /// <param name="outputPath">The independent destination created by the child, never parsed as shell text.</param>
        /// <returns>The platform interpreter and exact script, input and output argument tokens.</returns>
        internal (string Executable, IReadOnlyList<string> Arguments) CopyCommand(string inputPath, string outputPath)
        {
            var windows = OperatingSystem.IsWindows();
            var scriptPath = Path.Combine(_directory, windows ? "copy space's.ps1" : "copy space's.sh");
            var script = windows
                ? "param([string]$inputPath, [string]$outputPath)\n$ErrorActionPreference = 'Stop'; " +
                  PublishWindowsProcessIds("$PID.ToString()") + "[IO.File]::Copy($inputPath, $outputPath);"
                : PublishUnixProcessIds("printf '%s' $$") + "cp -- \"$1\" \"$2\"";
            File.WriteAllText(scriptPath, script, new UTF8Encoding(false));
            return windows
                ? (_shell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File",
                    scriptPath, inputPath, outputPath])
                : (_shell, [scriptPath, inputPath, outputPath]);
        }

        /// <summary>Builds the existing ready-signaled quiet parent and child with independently triggered stderr behavior.</summary>
        /// <param name="closeStderrAfterRelease">Closes only the diagnostic pipe after the fixture release signal.</param>
        /// <param name="progressAfterRelease">Publishes one progress line after release while both processes remain alive.</param>
        /// <returns>The interpreter and unchanged shim program in literal argument tokens.</returns>
        internal (string Executable, IReadOnlyList<string> Arguments) StalledTreeCommand(
            bool closeStderrAfterRelease = false, bool progressAfterRelease = false)
        {
            var childArguments = "-NoLogo -NoProfile -NonInteractive -EncodedCommand " +
                                 Convert.ToBase64String(Encoding.Unicode.GetBytes("[Threading.Thread]::Sleep(60000)"));
            var windows = closeStderrAfterRelease
                ? "Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; " +
                  "public static class RunnerPipe { [DllImport(\"kernel32.dll\")] " +
                  "public static extern IntPtr GetStdHandle(int which); " +
                  "[DllImport(\"kernel32.dll\", SetLastError=true)] " +
                  "public static extern bool CloseHandle(IntPtr handle); " +
                  "[DllImport(\"kernel32.dll\", SetLastError=true)] " +
                  "public static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags); }'; " +
                  // Windows PowerShell's .NET Framework Process.Start can
                  // inherit unrelated inheritable handles even when the child's
                  // own stderr is redirected. Remove inheritance before launch,
                  // otherwise the child retains an extra copy of our pipe.
                  "if (-not [RunnerPipe]::SetHandleInformation([RunnerPipe]::GetStdHandle(-12), 1, 0)) " +
                  "{ throw 'Could not remove stderr handle inheritance' }; "
                : "";
            windows += "$childInfo = New-Object Diagnostics.ProcessStartInfo; " +
                       $"$childInfo.FileName = '{PowerShellQuote(_shell)}'; " +
                       $"$childInfo.Arguments = '{childArguments}'; " +
                       "$childInfo.UseShellExecute = $false; $childInfo.CreateNoWindow = $true; " +
                       // The child must not retain our diagnostic pipe in the EOF
                       // test. Its private stderr is quiet and needs no draining.
                       "$childInfo.RedirectStandardError = $true; " +
                       "$childProcess = [Diagnostics.Process]::Start($childInfo); " +
                       PublishWindowsProcessIds("($PID.ToString() + ',' + $childProcess.Id)");
            var unix = "sleep 60 2>/dev/null & child=$!; " + PublishUnixProcessIds("printf '%s,%s' $$ $child");
            if (closeStderrAfterRelease || progressAfterRelease)
            {
                windows += $"while (-not [IO.File]::Exists('{PowerShellQuote(_releasePath)}')) " +
                           "{ [Threading.Thread]::Sleep(25) }; ";
                unix += $"while test ! -f '{ShellQuote(_releasePath)}'; do sleep 0.025; done; ";
            }

            if (closeStderrAfterRelease)
            {
                // Console stream disposal need not close its non-owning OS
                // handle. Close the actual inherited pipe to guarantee EOF
                // while this root and its separately redirected child live.
                windows += "[Console]::Error.Flush(); " +
                           "if (-not [RunnerPipe]::CloseHandle([RunnerPipe]::GetStdHandle(-12))) { exit 29 }; ";
                unix += "exec 2>&-; ";
            }

            if (progressAfterRelease)
            {
                windows += "[Console]::Error.WriteLine('time=00:00:01.00'); [Console]::Error.Flush(); ";
                unix += "printf '%s\\n' 'time=00:00:01.00' >&2; ";
            }

            return EncodeCommand(windows + "[Threading.Thread]::Sleep(60000);", unix + "wait");
        }

        // An atomically published complete PID list is readiness, never an
        // empty file that happened to become visible before its write finished.
        private string PublishWindowsProcessIds(string expression)
        {
            return $"[IO.File]::WriteAllText('{PowerShellQuote(ProcessIdsPath)}.pending', {expression}); " +
                   $"[IO.File]::Move('{PowerShellQuote(ProcessIdsPath)}.pending', '{PowerShellQuote(ProcessIdsPath)}'); ";
        }

        private string PublishUnixProcessIds(string command)
        {
            return $"{command} > '{ShellQuote(ProcessIdsPath)}.pending'; " +
                   $"mv '{ShellQuote(ProcessIdsPath)}.pending' '{ShellQuote(ProcessIdsPath)}'; ";
        }

        /// <summary>Encodes a PowerShell program or supplies a shell program as one exact argument without manual quoting.</summary>
        /// <param name="windows">The complete fixture program for Windows PowerShell.</param>
        /// <param name="unix">The complete fixture program for the POSIX shell.</param>
        /// <returns>The executable and exact literal argv consumed by the production runner.</returns>
        private (string Executable, IReadOnlyList<string> Arguments) EncodeCommand(string windows, string unix)
        {
            return OperatingSystem.IsWindows()
                ? (_shell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand",
                    Convert.ToBase64String(Encoding.Unicode.GetBytes("$ErrorActionPreference = 'Stop'; " + windows))])
                : (_shell, ["-c", unix]);
        }

        internal async Task WaitForRecordedProcesses()
        {
            var timer = Stopwatch.StartNew();
            // Startup is independent of the post-ready cancellation/EOF bound.
            // In particular, Add-Type and cold PowerShell can take seconds.
            while (!File.Exists(ProcessIdsPath) && timer.Elapsed < TimeSpan.FromSeconds(20))
            {
                await Task.Delay(25, TestContext.Current.CancellationToken);
            }

            Assert.True(File.Exists(ProcessIdsPath), "Conversion shim did not reach its ready marker");
            Assert.Equal(2, ReadProcessIds().Length);
        }

        internal void Release()
        {
            File.WriteAllText(_releasePath, "continue");
        }

        internal void AssertOutputUntouched()
        {
            Assert.Equal(ExistingOutput, File.ReadAllBytes(OutputPath));
        }

        internal void AssertRecordedProcessesAlive()
        {
            var ids = ReadProcessIds();
            Assert.Equal(2, ids.Length);
            foreach (var id in ids)
            {
                using var process = Process.GetProcessById(id);
                Assert.False(process.HasExited, $"Conversion-owned process {id} exited before the test trigger");
            }
        }

        internal void AssertRecordedProcessesExited(int expectedCount = 1)
        {
            var ids = ReadProcessIds();
            Assert.Equal(expectedCount, ids.Length);
            foreach (var id in ids)
            {
                try
                {
                    using var process = Process.GetProcessById(id);
                    Assert.True(process.WaitForExit(1000), $"Conversion-owned process {id} survived completion");
                }
                catch (ArgumentException)
                {
                    /* Already reaped by the OS. */
                }
            }
        }

        private int[] ReadProcessIds()
        {
            return File.Exists(ProcessIdsPath)
                ? File.ReadAllText(ProcessIdsPath).Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(int.Parse).ToArray()
                : [];
        }
    }
}
