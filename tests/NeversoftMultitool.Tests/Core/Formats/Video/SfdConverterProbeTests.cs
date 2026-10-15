using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

public sealed class SfdConverterProbeTests
{
    private const string VideoJson = "{\"streams\":[{\"codec_type\":\"video\",\"width\":320,\"height\":240}]}";

    [Fact]
    public async Task RunProbe_DrainsBothOutputsBeforeTheChildConsumesLargeStdin()
    {
        using var fixture = new ProbeProcessFixture();
        var input = new byte[4 * 1024 * 1024];
        // Both outputs exceed pipe capacity before the child even reads stdin.
        // A synchronous write-before-read probe deterministically deadlocks.
        var command = fixture.Command(
            "[Console]::Out.Write(' ' * 262144); [Console]::Out.Flush(); " +
            "[Console]::Error.Write('x' * 262144); [Console]::Error.Flush(); " +
            "$received = New-Object IO.MemoryStream; [Console]::OpenStandardInput().CopyTo($received); " +
            $"if ($received.Length -ne {input.Length}) {{ exit 9 }}; [Console]::Out.Write('{VideoJson}');",
            "head -c 262144 /dev/zero | tr '\\000' ' '; " +
            "head -c 262144 /dev/zero | tr '\\000' x >&2; " +
            $"received=$(wc -c); test $received -eq {input.Length} || exit 9; printf '%s' '{VideoJson}'");

        // This case tests pipe ordering, not the production deadline (covered
        // below). Cold Windows PowerShell startup alone can exceed six seconds.
        var result = await Task.Run(() => SfdConverter.RunProbe(command.Executable, command.Arguments,
                "<stdin>", null, null, input, cancellationToken: TestContext.Current.CancellationToken, timeout: TimeSpan.FromSeconds(30)))
            .WaitAsync(TimeSpan.FromSeconds(40), TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(320, result.Width);
        Assert.Equal(240, result.Height);
        Assert.Equal(input.LongLength, result.FileSize);
        fixture.AssertRecordedProcessesExited();
    }

    [Fact]
    public async Task RunProbe_SuccessfulEarlyStdinCloseStillReturnsMetadata()
    {
        using var fixture = new ProbeProcessFixture();
        // Real ffprobe may identify a stream and exit before accepting all of
        // an archive member. Its broken input pipe must not discard valid JSON.
        var command = fixture.Command($"[Console]::Out.Write('{VideoJson}');",
            $"printf '%s' '{VideoJson}'");
        var result = await Task.Run(() => SfdConverter.RunProbe(command.Executable, command.Arguments,
                "<stdin>", null, null, new byte[4 * 1024 * 1024], cancellationToken: TestContext.Current.CancellationToken,
                timeout: TimeSpan.FromSeconds(30)))
            .WaitAsync(TimeSpan.FromSeconds(40), TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(320, result.Width);
        fixture.AssertRecordedProcessesExited();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunProbe_DeadlineCoversBlockedInputAndOutputAndKillsTheShimTree(bool stdin)
    {
        using var fixture = new ProbeProcessFixture();
        var command = fixture.StalledTreeCommand();
        var timer = Stopwatch.StartNew();
        // Exercise the real ten-second deadline. A two-second override can
        // kill cold Windows PowerShell before it starts/publishes its child,
        // which tests startup scheduling instead of the intended tree cleanup.
        // Keep both recorded-PID assertions: absence is not a passing cleanup.
        var result = await Task.Run(() => SfdConverter.RunProbe(command.Executable, command.Arguments,
                "<stdin>", null, null, stdin ? new byte[4 * 1024 * 1024] : null,
                cancellationToken: TestContext.Current.CancellationToken))
            .WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

        Assert.Null(result);
        Assert.InRange(timer.Elapsed.TotalSeconds, 8, 19);
        fixture.AssertRecordedProcessesExited(2);
    }

    [Fact]
    public async Task RunProbe_CancellationInterruptsAQuietBlockedProcessAndItsChild()
    {
        using var fixture = new ProbeProcessFixture();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var command = fixture.StalledTreeCommand();
        var probe = Task.Run(() => SfdConverter.RunProbe(command.Executable, command.Arguments,
            "<stdin>", null, null, new byte[4 * 1024 * 1024], cancellationToken: cancellation.Token, timeout: TimeSpan.FromSeconds(30)), CancellationToken.None);
        try
        {
            await fixture.WaitForRecordedProcesses();
            await cancellation.CancelAsync();
            Assert.Null(await probe.WaitAsync(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken));
            fixture.AssertRecordedProcessesExited(2);
        }
        finally
        {
            await cancellation.CancelAsync();
        }
    }

    [Fact]
    public void RunProbe_AlreadyCancelledNeverStartsAChild()
    {
        using var fixture = new ProbeProcessFixture();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var command = fixture.Command($"[Console]::Out.Write('{VideoJson}');", $"printf '%s' '{VideoJson}'");
        Assert.Null(SfdConverter.RunProbe(command.Executable, command.Arguments,
            "<stdin>", null, null, [], cancellationToken: cancellation.Token));
        Assert.False(File.Exists(fixture.ProcessIdsPath));
    }

    /// <summary>A probe that consumes stdin before quiet analysis keeps the whole-run deadline rather than a cleanup-only grace.</summary>
    [Fact]
    public async Task RunProbe_QuietAnalysisAfterInputEofKeepsItsDeadline()
    {
        using var fixture = new ProbeProcessFixture();
        var command = fixture.Command(
            "[Console]::OpenStandardInput().CopyTo([IO.Stream]::Null); " +
            $"[Threading.Thread]::Sleep(3000); [Console]::Out.Write('{VideoJson}');",
            $"cat >/dev/null; sleep 3; printf '%s' '{VideoJson}'");

        var result = await Task.Run(() => SfdConverter.RunProbe(command.Executable, command.Arguments,
                "<stdin>", null, null, [1, 2, 3], cancellationToken: TestContext.Current.CancellationToken,
                timeout: TimeSpan.FromSeconds(30)), TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(40), TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal(320, result.Width);
        Assert.Equal(3, result.FileSize);
        fixture.AssertRecordedProcessesExited();
    }

    /// <summary>Ordinary malformed output or a nonzero exit retains the established null-result probe policy.</summary>
    /// <param name="unsuccessfulExit">Whether valid metadata is followed by an unsuccessful process exit.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunProbe_OrdinaryOutputFailureStillReturnsNull(bool unsuccessfulExit)
    {
        using var fixture = new ProbeProcessFixture();
        var output = unsuccessfulExit ? VideoJson : "invalid-json";
        var exitCode = unsuccessfulExit ? 7 : 0;
        var command = fixture.Command($"[Console]::Out.Write('{output}'); exit {exitCode};",
            $"printf '%s' '{output}'; exit {exitCode}");

        var result = await Task.Run(() => SfdConverter.RunProbe(command.Executable, command.Arguments,
                "<stdin>", null, null, [], cancellationToken: TestContext.Current.CancellationToken,
                timeout: TimeSpan.FromSeconds(30)), TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(40), TestContext.Current.CancellationToken);

        Assert.Null(result);
        fixture.AssertRecordedProcessesExited();
    }

    private sealed class ProbeProcessFixture : IDisposable
    {
        private readonly string _directory;
        private readonly string _shell;

        internal ProbeProcessFixture()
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
            _directory = Path.Combine(repository.FullName, "TestOutput", "sfd-probe-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            ProcessIdsPath = Path.Combine(_directory, "process-ids.txt");
        }

        internal string ProcessIdsPath { get; }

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

        internal (string Executable, IReadOnlyList<string> Arguments) Command(string windows, string unix)
        {
            return EncodeCommand(
                PublishWindowsProcessIds("$PID.ToString()") + windows,
                PublishUnixProcessIds("printf '%s' $$") + unix);
        }

        internal (string Executable, IReadOnlyList<string> Arguments) StalledTreeCommand()
        {
            var childArguments = "-NoLogo -NoProfile -NonInteractive -EncodedCommand " +
                                 Convert.ToBase64String(Encoding.Unicode.GetBytes("[Threading.Thread]::Sleep(60000)"));
            // Match a PATH shim plus native child. Both PIDs are recorded by
            // this fixture before waiting; cleanup never searches by image name.
            return EncodeCommand(
                "$childInfo = New-Object Diagnostics.ProcessStartInfo; " +
                $"$childInfo.FileName = '{PowerShellQuote(_shell)}'; " +
                $"$childInfo.Arguments = '{childArguments}'; " +
                "$childInfo.UseShellExecute = $false; $childInfo.CreateNoWindow = $true; " +
                "$childProcess = [Diagnostics.Process]::Start($childInfo); " +
                PublishWindowsProcessIds("($PID.ToString() + ',' + $childProcess.Id)") +
                "[Threading.Thread]::Sleep(60000);",
                "sleep 60 & child=$!; " + PublishUnixProcessIds("printf '%s,%s' $$ $child") + "wait");
        }

        // File.Exists is the ready signal: publish only after writing and
        // closing the complete PID list. Direct WriteAllText/redirect creates
        // a visible empty file first, racing cancellation and cleanup checks.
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

        /// <summary>Builds exact platform argument tokens without changing either shim program.</summary>
        /// <param name="windows">The complete existing Windows shim script.</param>
        /// <param name="unix">The complete existing Unix shim script.</param>
        /// <returns>The platform executable and literal argv used by the production Shared owner.</returns>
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
            // Wait for actual readiness, with startup allowance separate from
            // the six-second post-cancellation cleanup assertion. This remains
            // below the cancellation test's thirty-second emergency deadline.
            while (!File.Exists(ProcessIdsPath) && timer.Elapsed < TimeSpan.FromSeconds(20))
            {
                await Task.Delay(25, TestContext.Current.CancellationToken);
            }

            Assert.True(File.Exists(ProcessIdsPath), "Probe child did not reach its ready marker");
            Assert.Equal(2, ReadProcessIds().Length);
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
                    Assert.True(process.WaitForExit(1000), $"Probe-owned process {id} survived probe completion");
                }
                catch (ArgumentException)
                {
                    // Already reaped by the OS.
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

        private static string PowerShellQuote(string value)
        {
            return value.Replace("'", "''", StringComparison.Ordinal);
        }

        private static string ShellQuote(string value)
        {
            return value.Replace("'", "'\"'\"'", StringComparison.Ordinal);
        }
    }
}