using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Checks one captured CUT's original names, bounded member publication and extraction cancellation boundaries.</summary>
public sealed class CutCapturedInputTests
{
    private const uint ExtCif = 0x5AC14717;
    private const uint ExtCam = 0x05CA1497;
    private const uint ExtOba = 0x2E4BF21B;
    private const uint ExtText = 0x2208E9E8;
    private const uint ExtTex = 0x1512808D;
    private const uint ExtGeom = 0xE7308C1F;

    /// <summary>Resolves names, duplicate members and the manifest from captured bytes without opening the naming path.</summary>
    [Fact]
    public void CapturedExtractionUsesOriginalBytesNamesAndManifestWithoutReopeningPath()
    {
        using var directory = new AudioConversionTestDirectory();
        var inputPath = Path.Combine(directory.Path, "missing", "scene.cut.ps2");
        var output = Path.Combine(directory.Path, "output");
        var text = Encoding.ASCII.GetBytes("captured_texture captured_geometry");
        var textureKey = global::NeversoftMultitool.Core.QbKey.QbKey.HashLower("captured_texture");
        var geometryKey = global::NeversoftMultitool.Core.QbKey.QbKey.HashLower("captured_geometry");
        (uint NameKey, uint ExtensionKey, byte[] Payload)[] members =
        [
            (0, ExtCif, [1, 0, 0, 0, 0, 0, 0, 0]),
            (0, ExtText, text),
            (textureKey, ExtTex, [1, 2, 3, 4]),
            (textureKey, ExtTex, [5, 6]),
            (geometryKey, ExtGeom, [7, 8, 9]),
            (0, ExtCam, [10, 11])
        ];
        var data = Build(members);
        var original = data.ToArray();
        var secondTextureOffset = 8 + members.Length * 16 + members[0].Payload.Length
            + members[1].Payload.Length + members[2].Payload.Length;
        string[] names = ["objects.cif", "placement.q", "captured_texture.tex.ps2",
            $"captured_texture_{secondTextureOffset:x8}.tex.ps2", "captured_geometry.geom.ps2", "camera.cam"];
        string[] types = ["cif", "q", "tex", "tex", "geom", "cam"];
        var progress = new List<(int, int)>();
        var manifestPath = Path.Combine(output, "scene.cut.cif.json");

        CutArchive.ExtractFiles(data, inputPath, output, (current, total) =>
        {
            Assert.True(File.Exists(Path.Combine(output, "scene.cut", names[current - 1])));
            Assert.False(File.Exists(manifestPath));
            progress.Add((current, total));
        }, TestContext.Current.CancellationToken);

        Assert.False(File.Exists(inputPath));
        Assert.Equal(original, data);
        Assert.Equal(Enumerable.Range(1, members.Length).Select(index => (index, members.Length)), progress);
        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        Assert.Equal("scene.cut.ps2", manifest.RootElement.GetProperty("source").GetString());
        Assert.Equal(0, manifest.RootElement.GetProperty("objects").GetArrayLength());
        Assert.False(manifest.RootElement.TryGetProperty("camAnimDuration", out _));
        var files = manifest.RootElement.GetProperty("files");
        Assert.Equal(members.Length, files.GetArrayLength());
        for (var index = 0; index < members.Length; index++)
        {
            Assert.Equal(members[index].Payload, File.ReadAllBytes(Path.Combine(output, "scene.cut", names[index])));
            Assert.Equal(names[index], files[index].GetProperty("file").GetString());
            Assert.Equal(types[index], files[index].GetProperty("type").GetString());
            Assert.Equal(members[index].Payload.Length, files[index].GetProperty("size").GetInt32());
            if (members[index].NameKey == 0)
            {
                Assert.False(files[index].TryGetProperty("nameChecksum", out _));
            }
            else
            {
                Assert.Equal($"0x{members[index].NameKey:X8}", files[index].GetProperty("nameChecksum").GetString());
            }
        }
    }

    /// <summary>Cancellation between members preserves a completed overwrite and the later destination's original bytes.</summary>
    [Fact]
    public void CancellationBetweenMembersRetainsCompletedAndPriorLaterOutputs()
    {
        using var directory = new AudioConversionTestDirectory();
        var output = Path.Combine(directory.Path, "output");
        var extractionRoot = Directory.CreateDirectory(Path.Combine(output, "scene")).FullName;
        File.WriteAllBytes(Path.Combine(extractionRoot, "camera.cam"), [90, 91]);
        byte[] previous = [92, 93];
        File.WriteAllBytes(Path.Combine(extractionRoot, "object.oba"), previous);
        var data = Build((0, ExtCam, [1, 2, 3]), (0, ExtOba, [4, 5]));
        using var cancellation = new CancellationTokenSource();
        var progress = new List<(int, int)>();

        var actual = Assert.Throws<OperationCanceledException>(() => CutArchive.ExtractFiles(data,
            Path.Combine(directory.Path, "scene.cut"), output, (current, total) =>
            {
                progress.Add((current, total));
                cancellation.Cancel();
            }, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.Equal(new[] { (1, 2) }, progress);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(extractionRoot, "camera.cam")));
        Assert.Equal(previous, File.ReadAllBytes(Path.Combine(extractionRoot, "object.oba")));
        Assert.False(File.Exists(Path.Combine(output, "scene.cif.json")));
        Assert.Equal(2, Directory.GetFiles(extractionRoot).Length);
    }

    /// <summary>The original callback failure propagates after publication without modifying later members or writing a manifest.</summary>
    [Fact]
    public void CallbackFailurePreservesCompletedMemberAndPriorLaterOutput()
    {
        using var directory = new AudioConversionTestDirectory();
        var output = Path.Combine(directory.Path, "output");
        var extractionRoot = Directory.CreateDirectory(Path.Combine(output, "scene")).FullName;
        byte[] previous = [90, 91];
        File.WriteAllBytes(Path.Combine(extractionRoot, "object.oba"), previous);
        var data = Build((0, ExtCam, [1, 2, 3]), (0, ExtOba, [4, 5]));
        var failure = new IOException("Original completed-member observer failed.");
        var callbacks = 0;

        var actual = Assert.Throws<IOException>(() => CutArchive.ExtractFiles(data,
            Path.Combine(directory.Path, "scene.cut"), output, (current, total) =>
            {
                Assert.Equal(1, current);
                Assert.Equal(2, total);
                callbacks++;
                throw failure;
            }, TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.Equal(1, callbacks);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(extractionRoot, "camera.cam")));
        Assert.Equal(previous, File.ReadAllBytes(Path.Combine(extractionRoot, "object.oba")));
        Assert.False(File.Exists(Path.Combine(output, "scene.cif.json")));
        Assert.Equal(2, Directory.GetFiles(extractionRoot).Length);
    }

    /// <summary>Cancellation requested by the final callback still permits the legacy manifest write and ordinary overwrites.</summary>
    [Fact]
    public void FinalCallbackCancellationStillWritesManifestAndOverwritesExistingMember()
    {
        using var directory = new AudioConversionTestDirectory();
        var output = Path.Combine(directory.Path, "output");
        var extractionRoot = Directory.CreateDirectory(Path.Combine(output, "scene")).FullName;
        File.WriteAllBytes(Path.Combine(extractionRoot, "camera.cam"), [99]);
        var manifestPath = Path.Combine(output, "scene.cif.json");
        File.WriteAllText(manifestPath, "previous manifest");
        var data = Build((0, ExtCam, [1, 2, 3]));
        using var cancellation = new CancellationTokenSource();
        var callbacks = 0;

        CutArchive.ExtractFiles(data, Path.Combine(directory.Path, "scene.cut"), output, (current, total) =>
        {
            Assert.Equal(1, current);
            Assert.Equal(1, total);
            callbacks++;
            cancellation.Cancel();
        }, cancellation.Token);

        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(1, callbacks);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(extractionRoot, "camera.cam")));
        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        Assert.Equal("scene.cut", manifest.RootElement.GetProperty("source").GetString());
        Assert.Equal("camera.cam", Assert.Single(manifest.RootElement.GetProperty("files").EnumerateArray())
            .GetProperty("file").GetString());
    }

    /// <summary>Physical admission observes cancellation first; once captured, the original TOC parser keeps failure precedence.</summary>
    [Fact]
    public void CancellationAdmissionDoesNotMaskCapturedMalformedToc()
    {
        using var directory = new AudioConversionTestDirectory();
        var token = new CancellationToken(true);
        var output = Path.Combine(directory.Path, "output");

        var canceled = Assert.Throws<OperationCanceledException>(() => CutArchive.ExtractFiles((string)null!, output,
            token: token));
        var malformed = Assert.Throws<InvalidDataException>(() => CutArchive.ExtractFiles(new byte[4],
            Path.Combine(directory.Path, "missing.cut"), output, token: token));

        Assert.Equal(token, canceled.CancellationToken);
        Assert.Equal("Not a CUT container: file too small", malformed.Message);
        Assert.False(Directory.Exists(output));
    }

    /// <summary>A captured physical source can retain its legacy replacement behavior without a new alias-rejection rule.</summary>
    [Fact]
    public void PhysicalCapturePreservesLegacyAliasedDestinationOverwrite()
    {
        using var directory = new AudioConversionTestDirectory();
        var inputRoot = Directory.CreateDirectory(Path.Combine(directory.Path, "camera")).FullName;
        var inputPath = Path.Combine(inputRoot, "camera.cam");
        var data = Build((0, ExtCam, [1, 2, 3]));
        File.WriteAllBytes(inputPath, data);

        CutArchive.ExtractFiles(inputPath, directory.Path, token: TestContext.Current.CancellationToken);

        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(inputPath));
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.Path, "camera.cif.json")));
        Assert.Equal("camera.cam", manifest.RootElement.GetProperty("source").GetString());
    }

    /// <summary>A large physical member allocates one complete source capture and fixed workspace instead of duplicate captures and member arrays.</summary>
    [Fact]
    public void PhysicalExtractionUsesOneCaptureAndBoundedMemberCopyWorkspace()
    {
        using var directory = new AudioConversionTestDirectory();
        const int payloadBytes = 8 * 1024 * 1024;
        var payload = new byte[payloadBytes];
        Array.Fill(payload, (byte)0x5A);
        var data = Build((0, ExtCam, payload));
        var inputPath = Path.Combine(directory.Path, "scene.cut");
        File.WriteAllBytes(inputPath, data);
        var output = Path.Combine(directory.Path, "output");
        var before = GC.GetAllocatedBytesForCurrentThread();

        CutArchive.ExtractFiles(inputPath, output, token: TestContext.Current.CancellationToken);

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 12 * 1024 * 1024,
            $"An 8 MiB member allocated {allocated} managed bytes instead of one capture and bounded workspace.");
        using var result = File.OpenRead(Path.Combine(output, "scene", "camera.cam"));
        Assert.Equal(payloadBytes, result.Length);
        var buffer = new byte[64 * 1024];
        long inspected = 0;
        int count;
        while ((count = result.Read(buffer)) > 0)
        {
            Assert.Equal(-1, buffer.AsSpan(0, count).IndexOfAnyExcept((byte)0x5A));
            inspected += count;
        }
        Assert.Equal(payloadBytes, inspected);
        Assert.Equal(data.Length, new FileInfo(inputPath).Length);
        Assert.Equal(data, File.ReadAllBytes(inputPath));
    }

    /// <summary>Builds an independent version-one CUT directory with contiguous explicitly keyed members.</summary>
    /// <param name="members">Original name/extension keys and exact member bytes in directory order.</param>
    /// <returns>The complete small synthetic capture, with no production listing or naming used to construct it.</returns>
    private static byte[] Build(params (uint NameKey, uint ExtensionKey, byte[] Payload)[] members)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        writer.Write(1);
        writer.Write(members.Length);
        var offset = checked(8 + members.Length * 16);
        foreach (var member in members)
        {
            writer.Write(checked((uint)offset));
            writer.Write(member.Payload.Length);
            writer.Write(member.NameKey);
            writer.Write(member.ExtensionKey);
            offset = checked(offset + member.Payload.Length);
        }
        foreach (var member in members)
        {
            writer.Write(member.Payload);
        }
        return output.ToArray();
    }
}
