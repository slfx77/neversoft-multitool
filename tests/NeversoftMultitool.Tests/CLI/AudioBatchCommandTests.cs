using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using Spectre.Console;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks batch accounting and presentation with actual managed converters and isolated console capture.</summary>
[CollectionDefinition(nameof(AudioBatchCommandTests), DisableParallelization = true)]
[Collection(nameof(AudioBatchCommandTests))]
public sealed class AudioBatchCommandTests
{
    /// <summary>Failures and format skips preserve later success, exact counters, discovery order and adjacent notices.</summary>
    [Fact]
    public void MixedBatchPreservesCountersOrderNoticesAndSuccessfulOutputs()
    {
        var directory = CreateFixtureDirectory();
        try
        {
            var input = Path.Combine(directory, "input");
            var output = Path.Combine(directory, "output");
            Directory.CreateDirectory(input);
            var originals = new Dictionary<string, byte[]>
            {
                ["[bank].vab"] = SfxTestBuilder.CreateVab([16, 16]),
                ["[skip].at3"] = [0x10, 0x20, 0x30, 0x40],
                ["[bad].vag"] = new byte[4],
                // Latin-1 basic song: one pattern, one A note, thirty-second duration, no repeats.
                ["[tone].ott"] = [0x02, 0x4a, 0x3a, 0x40, 0x04, 0x00, 0x02, 0x6a, 0x80, 0x00],
                ["[late]"] = new byte[16]
            };
            foreach (var (name, bytes) in originals)
            {
                File.WriteAllBytes(Path.Combine(input, name), bytes);
            }

            // Named candidates are processed before extensionless sources regardless of directory enumeration order.
            var files = Directory.GetFiles(input);
            var expectedOrder = files.Where(file => Path.HasExtension(file))
                .Concat(files.Where(file => !Path.HasExtension(file)))
                .Select(file => Path.GetFileName(file)).ToArray();
            using var captured = new StringWriter(CultureInfo.InvariantCulture);
            var console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Out = new AnsiConsoleOutput(captured),
                Ansi = AnsiSupport.No,
                Interactive = InteractionSupport.No
            });
            console.Profile.Width = 4096;
            var previousConsole = AnsiConsole.Console;
            int result;
            try
            {
                AnsiConsole.Console = console;
                result = AudioCommand.Execute(input, output, true, 0,
                    cancellationToken: TestContext.Current.CancellationToken);
            }
            finally
            {
                AnsiConsole.Console = previousConsole;
            }

            Assert.Equal(1, result);
            var lines = captured.ToString().Split(['\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.Equal("Found 5 audio file(s) (1 detected as headerless audio)", lines[0]);
            var expectedMessages = new Dictionary<string, string>
            {
                ["[bank].vab"] = "2 samples",
                ["[skip].at3"] = "Not a RIFF/WAVE ATRAC3 container",
                ["[bad].vag"] = "File too small to contain audio data",
                ["[tone].ott"] = "OK",
                ["[late]"] = "OK"
            };
            var cursor = 1;
            foreach (var filename in expectedOrder)
            {
                Assert.Equal($"{filename}: {expectedMessages[filename]}", lines[cursor++]);
                if (filename == "[tone].ott")
                {
                    Assert.Equal($"{filename}: {NokiaOtaAudio.SynthesisNotice}", lines[cursor++]);
                }
            }

            Assert.Equal(lines.Length - 1, cursor);
            Assert.StartsWith("Converted 3/5 files (4 WAV files, 1 failed) in ", lines[cursor]);
            Assert.EndsWith("s (1 not this format)", lines[cursor]);
            Assert.Equal("[late]", expectedOrder[^1]);

            string[] expectedOutputs = ["[bank]/001.wav", "[bank]/002.wav", "[late].wav", "[tone].wav"];
            var written = Directory.GetFiles(output, "*", SearchOption.AllDirectories);
            Assert.Equal(expectedOutputs.Order(StringComparer.Ordinal),
                written.Select(path => Path.GetRelativePath(output, path).Replace('\\', '/'))
                    .Order(StringComparer.Ordinal));
            foreach (var path in written)
            {
                var wave = File.ReadAllBytes(path);
                Assert.True(wave.Length > 44);
                Assert.Equal("RIFF"u8.ToArray(), wave[..4]);
                Assert.Equal("WAVE"u8.ToArray(), wave[8..12]);
            }

            foreach (var (name, bytes) in originals)
            {
                Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(input, name)));
            }
        }
        finally
        {
            TestDirectoryCleanup.Delete(directory, Path.GetDirectoryName(directory)!, "audio-batch-");
        }
    }

    /// <summary>Cancellation in reporting stops pending files but retains final completion; observer exceptions propagate.</summary>
    /// <param name="reportedIndex">The discovered source whose completed status triggers cancellation.</param>
    /// <param name="throwFromWriter">Whether the observer itself throws after requesting cancellation.</param>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    public void ReportingCancellationPreservesOriginalBatchBoundary(int reportedIndex, bool throwFromWriter)
    {
        var directory = CreateFixtureDirectory();
        try
        {
            var input = Path.Combine(directory, "input");
            var output = Path.Combine(directory, "output");
            Directory.CreateDirectory(input);
            File.WriteAllBytes(Path.Combine(input, "first.vag"), new byte[16]);
            File.WriteAllBytes(Path.Combine(input, "second.vag"), new byte[16]);
            var discovered = Directory.GetFiles(input);
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            var observerError = new OperationCanceledException("The output observer stopped.", cancellation.Token);
            using var captured = new StatusObserverWriter(
                $"{Path.GetFileName(discovered[reportedIndex])}: OK", () =>
                {
                    cancellation.Cancel();
                    if (throwFromWriter)
                    {
                        throw observerError;
                    }
                });
            var finalResultCompleted = reportedIndex == 1 && !throwFromWriter;
            if (finalResultCompleted)
            {
                Assert.Equal(0, ExecuteWithWriter(input, output, captured, cancellation.Token));
            }
            else
            {
                var error = Assert.ThrowsAny<OperationCanceledException>(() =>
                    ExecuteWithWriter(input, output, captured, cancellation.Token));
                Assert.Equal(cancellation.Token, error.CancellationToken);
                if (throwFromWriter)
                {
                    Assert.Same(observerError, error);
                }
            }

            Assert.True(captured.Triggered);
            var expectedWritten = reportedIndex + 1;
            Assert.Equal(expectedWritten, Directory.GetFiles(output, "*.wav").Length);
            for (var index = 0; index < discovered.Length; index++)
            {
                var wave = Path.Combine(output, Path.GetFileNameWithoutExtension(discovered[index]) + ".wav");
                Assert.Equal(index < expectedWritten, File.Exists(wave));
                if (index < expectedWritten)
                {
                    Assert.Equal("RIFF"u8.ToArray(), File.ReadAllBytes(wave)[..4]);
                }

                Assert.Equal(new byte[16], File.ReadAllBytes(discovered[index]));
            }

            var text = captured.ToString();
            if (finalResultCompleted)
            {
                Assert.Contains("Converted 2/2 files (2 WAV files, 0 failed) in ", text, StringComparison.Ordinal);
            }
            else
            {
                Assert.DoesNotContain("Converted ", text, StringComparison.Ordinal);
            }
        }
        finally
        {
            TestDirectoryCleanup.Delete(directory, Path.GetDirectoryName(directory)!, "audio-batch-");
        }
    }

    /// <summary>Runs the actual command with isolated output and always restores the process-wide Spectre console.</summary>
    /// <param name="input">The directory containing only this test's source files.</param>
    /// <param name="output">The independent conversion destination.</param>
    /// <param name="writer">The observing writer used for this invocation.</param>
    /// <param name="cancellationToken">The command token controlled by the observing writer.</param>
    /// <returns>The command's unchanged exit code.</returns>
    private static int ExecuteWithWriter(string input, string output, TextWriter writer,
        CancellationToken cancellationToken)
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(writer),
            Ansi = AnsiSupport.No,
            Interactive = InteractionSupport.No
        });
        console.Profile.Width = 4096;
        var previousConsole = AnsiConsole.Console;
        try
        {
            AnsiConsole.Console = console;
            return AudioCommand.Execute(input, output, true, 0, cancellationToken: cancellationToken);
        }
        finally
        {
            AnsiConsole.Console = previousConsole;
        }
    }

    /// <summary>Creates a uniquely named, bounded fixture directory under the current checkout's TestOutput folder.</summary>
    /// <returns>The directory containing only this test's synthetic inputs and outputs.</returns>
    /// <exception cref="DirectoryNotFoundException">The test process cannot locate its source checkout.</exception>
    private static string CreateFixtureDirectory()
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository != null && !File.Exists(Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
        {
            repository = repository.Parent;
        }

        if (repository == null)
        {
            throw new DirectoryNotFoundException("Cannot locate the NeversoftMultitool test checkout.");
        }

        var directory = Path.Combine(repository.FullName, "TestOutput", "audio-batch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    /// <summary>Invokes one observer when actual command output reaches a selected completed-file status.</summary>
    /// <param name="status">The exact status substring that identifies the selected completed source.</param>
    /// <param name="observe">The action invoked once from within the matching console write.</param>
    private sealed class StatusObserverWriter(string status, Action observe) : StringWriter(CultureInfo.InvariantCulture)
    {
        internal bool Triggered { get; private set; }

        /// <summary>Retains a character and observes the accumulated status after it has been written.</summary>
        /// <param name="value">The character emitted by the console.</param>
        public override void Write(char value)
        {
            base.Write(value);
            ObserveStatus();
        }

        /// <summary>Retains a string and observes the accumulated status after it has been written.</summary>
        /// <param name="value">The text emitted by the console.</param>
        public override void Write(string? value)
        {
            base.Write(value);
            ObserveStatus();
        }

        /// <summary>Retains a character span and observes the accumulated status after it has been written.</summary>
        /// <param name="buffer">The text emitted by the console.</param>
        public override void Write(ReadOnlySpan<char> buffer)
        {
            base.Write(buffer);
            ObserveStatus();
        }

        /// <summary>Retains an array slice and observes the accumulated status after it has been written.</summary>
        /// <param name="buffer">The console's text buffer.</param>
        /// <param name="index">The first character to retain.</param>
        /// <param name="count">The number of characters to retain.</param>
        public override void Write(char[] buffer, int index, int count)
        {
            base.Write(buffer, index, count);
            ObserveStatus();
        }

        /// <summary>Runs the observer once, including when it throws, after the selected status becomes visible.</summary>
        private void ObserveStatus()
        {
            if (!Triggered && ToString().Contains(status, StringComparison.Ordinal))
            {
                Triggered = true;
                observe();
            }
        }
    }
}
