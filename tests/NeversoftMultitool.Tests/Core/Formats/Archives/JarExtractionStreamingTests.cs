using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks JAR preflight, complete-file publication and retained outputs through the public extraction route.</summary>
public sealed class JarExtractionStreamingTests : IDisposable
{
    /// <summary>The exact manifest authored first by the existing package fixture.</summary>
    private static readonly byte[] _manifest = "Manifest-Version: 1.0\r\nMIDlet-Name: Synthetic\r\n"u8.ToArray();

    /// <summary>The first authored member's independent expected payload.</summary>
    private static readonly byte[] _firstPayload = [10, 20, 30, 40, 50];

    /// <summary>The later authored member's independent expected payload.</summary>
    private static readonly byte[] _laterPayload = [61, 62, 63];

    /// <summary>Existing output bytes that failed preflight or unrelated publication must not change.</summary>
    private static readonly byte[] _sentinel = [91, 92, 93, 94];

    /// <summary>The original package-order completed counts, including the manifest and empty member.</summary>
    private static readonly (int Current, int Total)[] _threeCallbacks = [(1, 3), (2, 3), (3, 3)];

    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates only this test's bounded synthetic input and extraction directory under TestOutput.</summary>
    public JarExtractionStreamingTests()
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
        {
            repository = repository.Parent;
        }

        if (repository is null)
        {
            throw new DirectoryNotFoundException("Cannot locate the NeversoftMultitool test checkout.");
        }

        _outputRoot = Path.Combine(repository.FullName, "TestOutput");
        _directory = Path.Combine(_outputRoot, "nmt-jar-extraction-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>The caller's output directory, which must remain absent when preflight rejects the package.</summary>
    private string ExtractionDirectory => Path.Combine(_directory, "extracted");

    /// <summary>The unchanged filename-derived extraction root.</summary>
    private string ExtractionRoot => Path.Combine(ExtractionDirectory, "fixture");

    /// <summary>Nested compressed bytes and an empty member publish exactly in the original package callback order.</summary>
    [Fact]
    public async Task NestedAndEmptyMembersRetainBytesAndCallbackOrder()
    {
        var payload = new byte[200_003];
        for (var index = 0; index < payload.Length; index++)
        {
            payload[index] = (byte)(index % 251);
        }

        var token = TestContext.Current.CancellationToken;
        var input = await WritePackageAsync(JarArchiveTests.Package(("nested/game.bin", payload), ("nested/empty.bin", [])), token);
        var progress = new List<(int Current, int Total)>();

        JarArchive.ExtractFiles(input, ExtractionDirectory, (current, total) => progress.Add((current, total)), token);

        Assert.Equal(_threeCallbacks, progress);
        Assert.Equal(_manifest, await File.ReadAllBytesAsync(Output("META-INF/MANIFEST.MF"), token));
        Assert.Equal(payload, await File.ReadAllBytesAsync(Output("nested/game.bin"), token));
        Assert.Empty(await File.ReadAllBytesAsync(Output("nested/empty.bin"), token));
        Assert.Equal(3, Directory.GetFiles(ExtractionRoot, "*", SearchOption.AllDirectories).Length);
    }

    /// <summary>The public route still overwrites matching destinations while retaining unrelated files.</summary>
    [Fact]
    public async Task CompletePublicationPreservesOverwritePolicy()
    {
        var token = TestContext.Current.CancellationToken;
        var input = await WritePackageAsync(JarArchiveTests.Package(("first.bin", _firstPayload)), token);
        Directory.CreateDirectory(ExtractionRoot);
        await File.WriteAllBytesAsync(Output("first.bin"), _sentinel, token);
        await File.WriteAllBytesAsync(Output("unrelated.bin"), _sentinel, token);

        JarArchive.ExtractFiles(input, ExtractionDirectory, token: token);

        Assert.Equal(_firstPayload, await File.ReadAllBytesAsync(Output("first.bin"), token));
        Assert.Equal(_sentinel, await File.ReadAllBytesAsync(Output("unrelated.bin"), token));
        Assert.Equal(_manifest, await File.ReadAllBytesAsync(Output("META-INF/MANIFEST.MF"), token));
        Assert.Equal(3, Directory.GetFiles(ExtractionRoot, "*", SearchOption.AllDirectories).Length);
    }

    /// <summary>A later invalid member prevents all publication and preserves either an absent tree or existing outputs.</summary>
    /// <param name="truncated">Whether the later directory record overstates decoded length rather than changing CRC.</param>
    /// <param name="existingOutputs">Whether complete previous destinations already exist before preflight.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task InvalidLaterMemberFailsPreflightWithoutChangingOutputs(bool truncated, bool existingOutputs)
    {
        var token = TestContext.Current.CancellationToken;
        var package = JarArchiveTests.Package(("first.bin", _firstPayload), ("later.bin", _laterPayload));
        var central = FindCentralRecord(package, "later.bin");
        if (truncated)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(package.AsSpan(central + 24), (uint)_laterPayload.Length + 1);
        }
        else
        {
            package[central + 16] ^= 1;
        }

        var input = await WritePackageAsync(package, token);
        if (existingOutputs)
        {
            Directory.CreateDirectory(ExtractionRoot);
            await File.WriteAllBytesAsync(Output("first.bin"), _sentinel, token);
            await File.WriteAllBytesAsync(Output("later.bin"), _sentinel, token);
        }

        var callbacks = 0;
        var failure = Assert.Throws<InvalidDataException>(() =>
            JarArchive.ExtractFiles(input, ExtractionDirectory, (_, _) => callbacks++, token));

        Assert.Equal(truncated ? "Truncated JAR member: later.bin" : "JAR member failed length/CRC validation: later.bin", failure.Message);
        Assert.Equal(0, callbacks);
        Assert.False(File.Exists(Output("META-INF/MANIFEST.MF")));
        if (existingOutputs)
        {
            Assert.Equal(_sentinel, await File.ReadAllBytesAsync(Output("first.bin"), token));
            Assert.Equal(_sentinel, await File.ReadAllBytesAsync(Output("later.bin"), token));
            Assert.Equal(2, Directory.GetFiles(ExtractionRoot, "*", SearchOption.AllDirectories).Length);
        }
        else
        {
            Assert.False(Directory.Exists(ExtractionDirectory));
        }
    }

    /// <summary>Pre-cancellation preserves its token and prevents input admission, callbacks and destination creation.</summary>
    [Fact]
    public async Task PreCancellationStopsBeforeOpeningInputOrCreatingOutputs()
    {
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await canceled.CancelAsync();
        var callbacks = 0;
        var missingInput = Path.Combine(_directory, "missing.jar");

        var failure = Assert.Throws<OperationCanceledException>(() =>
            JarArchive.ExtractFiles(missingInput, ExtractionDirectory, (_, _) => callbacks++, canceled.Token));

        Assert.Equal(canceled.Token, failure.CancellationToken);
        Assert.Equal(0, callbacks);
        Assert.False(Directory.Exists(ExtractionDirectory));
    }

    /// <summary>Callback cancellation retains complete published members and the original final-callback return behavior.</summary>
    /// <param name="hasLaterMember">Whether the next original loop iteration must observe cancellation.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationAfterFirstAuthoredMemberRetainsPublication(bool hasLaterMember)
    {
        var token = TestContext.Current.CancellationToken;
        var package = hasLaterMember
            ? JarArchiveTests.Package(("first.bin", _firstPayload), ("later.bin", _laterPayload))
            : JarArchiveTests.Package(("first.bin", _firstPayload));
        var input = await WritePackageAsync(package, token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var callbacks = 0;
        var failure = Record.Exception(() => JarArchive.ExtractFiles(input, ExtractionDirectory, (current, total) =>
        {
            callbacks++;
            Assert.Equal(hasLaterMember ? 3 : 2, total);
            if (current == 2)
            {
                cancellation.Cancel();
            }
        }, cancellation.Token));

        if (hasLaterMember)
        {
            Assert.Equal(cancellation.Token, Assert.IsType<OperationCanceledException>(failure).CancellationToken);
        }
        else
        {
            Assert.Null(failure);
        }

        Assert.Equal(2, callbacks);
        Assert.Equal(_manifest, await File.ReadAllBytesAsync(Output("META-INF/MANIFEST.MF"), token));
        Assert.Equal(_firstPayload, await File.ReadAllBytesAsync(Output("first.bin"), token));
        Assert.False(File.Exists(Output("later.bin")));
        Assert.Equal(2, Directory.GetFiles(ExtractionRoot, "*", SearchOption.AllDirectories).Length);
    }

    /// <summary>The original callback exception escapes after complete publication, retires the input owner and leaves later files absent.</summary>
    [Fact]
    public async Task CallbackFailurePreservesCompleteOutputAndOriginalException()
    {
        var token = TestContext.Current.CancellationToken;
        var package = JarArchiveTests.Package(("first.bin", _firstPayload), ("later.bin", _laterPayload));
        var input = await WritePackageAsync(package, token);
        var failure = new InvalidOperationException("observer failure");
        var callbacks = 0;

        var actual = Assert.Throws<InvalidOperationException>(() =>
            JarArchive.ExtractFiles(input, ExtractionDirectory, (current, total) =>
            {
                callbacks++;
                Assert.Equal(3, total);
                if (current == 2)
                {
                    throw failure;
                }
            }, token));

        Assert.Same(failure, actual);
        Assert.Equal(2, callbacks);
        Assert.Equal(_manifest, await File.ReadAllBytesAsync(Output("META-INF/MANIFEST.MF"), token));
        Assert.Equal(_firstPayload, await File.ReadAllBytesAsync(Output("first.bin"), token));
        Assert.False(File.Exists(Output("later.bin")));
        Assert.Equal(2, Directory.GetFiles(ExtractionRoot, "*", SearchOption.AllDirectories).Length);
        Assert.Equal(package, await File.ReadAllBytesAsync(input, token));
        using var exclusive = File.Open(input, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(package.Length, exclusive.Length);
    }

    /// <summary>A later directory/file collision keeps earlier complete outputs, the blocking directory and its contents without stage residue.</summary>
    [Fact]
    public async Task LaterDestinationCollisionRetainsPriorOutputsAndCleansStage()
    {
        var token = TestContext.Current.CancellationToken;
        var input = await WritePackageAsync(JarArchiveTests.Package(
            ("first.bin", _firstPayload), ("blocked.bin", _laterPayload), ("later.bin", _laterPayload)), token);
        Directory.CreateDirectory(Output("blocked.bin"));
        var sentinelPath = Path.Combine(Output("blocked.bin"), "sentinel.bin");
        await File.WriteAllBytesAsync(sentinelPath, _sentinel, token);
        var callbacks = 0;

        var error = Record.Exception(() =>
            JarArchive.ExtractFiles(input, ExtractionDirectory, (_, total) =>
            {
                callbacks++;
                Assert.Equal(4, total);
            }, token));

        Assert.True(error is IOException or UnauthorizedAccessException);
        Assert.Equal(2, callbacks);
        Assert.Equal(_manifest, await File.ReadAllBytesAsync(Output("META-INF/MANIFEST.MF"), token));
        Assert.Equal(_firstPayload, await File.ReadAllBytesAsync(Output("first.bin"), token));
        Assert.True(Directory.Exists(Output("blocked.bin")));
        Assert.Equal(_sentinel, await File.ReadAllBytesAsync(sentinelPath, token));
        Assert.False(File.Exists(Output("later.bin")));
        Assert.Equal(3, Directory.GetFiles(ExtractionRoot, "*", SearchOption.AllDirectories).Length);
    }

    /// <summary>Writes only the bounded existing package fixture to this test's owned input path.</summary>
    /// <param name="package">The already-authored descriptor package.</param>
    /// <param name="token">Cancels the actual asynchronous fixture write.</param>
    /// <returns>The physical JAR path consumed by the public extraction method.</returns>
    private async Task<string> WritePackageAsync(byte[] package, CancellationToken token)
    {
        var path = Path.Combine(_directory, "fixture.jar");
        await File.WriteAllBytesAsync(path, package, token);
        return path;
    }

    /// <summary>Resolves one member's unchanged destination under the public route's filename-derived root.</summary>
    /// <param name="member">The safe synthetic member path.</param>
    /// <returns>The expected complete output path.</returns>
    private string Output(string member) => Path.Combine(ExtractionRoot, member);

    /// <summary>Locates an exact small fixture record to alter only its decoded length or CRC.</summary>
    /// <param name="package">The bounded package produced by the existing fixture.</param>
    /// <param name="name">The full UTF-8 member path to match.</param>
    /// <returns>The beginning of the member's standard central-directory header.</returns>
    /// <exception cref="InvalidDataException">The requested synthetic record is absent.</exception>
    private static int FindCentralRecord(byte[] package, string name)
    {
        for (var offset = 0; offset <= package.Length - 46; offset++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(package.AsSpan(offset)) != 0x02014B50)
            {
                continue;
            }

            var length = BinaryPrimitives.ReadUInt16LittleEndian(package.AsSpan(offset + 28));
            if (length <= package.Length - offset - 46
                && Encoding.UTF8.GetString(package, offset + 46, length) == name)
            {
                return offset;
            }
        }

        throw new InvalidDataException("Synthetic JAR member is absent from the central directory.");
    }

    /// <summary>Removes only this test's verified directory after archive, snapshot and destination owners have retired.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "nmt-jar-extraction-");
}
