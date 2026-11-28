using System.Buffers.Binary;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Preserves worldzone command compatibility while checking confirmed outputs from partial combined exports.</summary>
/// <param name="paths">Locates the single retained worldzone corpus fixture without copying its payload.</param>
/// <param name="testOutput">Records independent validation of the actual retained worldzone GLB.</param>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class Ps2SceneCommandTests(TestPaths paths, ITestOutputHelper testOutput)
{
    /// <summary>A real worldzone GLB remains reported without verbose mode when the existing Blender writer rejects its explicit helper.</summary>
    /// <returns>Completion after checking original failure accounting, actual geometry and read-only corpus-source release.</returns>
    [CorpusFact]
    public async Task ExecuteWorldzone_BothWithMissingHelperReportsConfirmedGlbWithoutCompleteSummary()
    {
        var validator = GbaGlbExportValidator.Require();
        var input = paths.FindSampleFile("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)", "z_sm.pak.ps2");
        Assert.SkipWhen(input is null, "THAW PS2 z_sm.pak.ps2 sample not available");
        var sourceInfo = new FileInfo(input);
        var originalLength = sourceInfo.Length;
        var originalWriteTime = sourceInfo.LastWriteTimeUtc;
        using var temp = new TempDirectory();
        var output = Path.Combine(temp.Path, "output");
        var helper = Path.Combine(temp.Path, "missing-helper[fixture].exe");
        var result = -1;
        var text = CliConsoleCapture.Run(() => result = Ps2SceneCommand.Create()
            .Parse([input, "--worldzone", "--output", output, "--format", "both", "--blender-helper", helper])
            .Invoke());

        Assert.Equal(1, result);
        var glb = Assert.Single(Directory.GetFiles(output, "*.glb", SearchOption.AllDirectories));
        Assert.Equal("z_sm.glb", Path.GetFileName(glb));
        Assert.Empty(Directory.GetFiles(output, "*.blend", SearchOption.AllDirectories));
        Assert.Contains("Error: Blender was not found at the specified path: " + helper, text, StringComparison.Ordinal);
        Assert.Contains("retained z_sm.pak.ps2 -> " + Path.GetRelativePath(output, glb), text, StringComparison.Ordinal);
        Assert.DoesNotContain("Worldzone: ", text, StringComparison.Ordinal);
        Assert.DoesNotContain("  wrote ", text, StringComparison.Ordinal);
        Assert.DoesNotContain(glb, text, StringComparison.Ordinal);
        Assert.False(File.Exists(helper));

        await using (var stream = new FileStream(glb, FileMode.Open, FileAccess.Read, FileShare.Read,
                         bufferSize: 4096, useAsync: true))
        {
            var model = ModelRoot.ReadGLB(stream);
            Assert.NotEmpty(model.LogicalMeshes);
            Assert.True(model.LogicalMeshes.SelectMany(static mesh => mesh.Primitives)
                .Sum(static primitive => primitive.GetTriangleIndices().Count()) > 0);
        }
        await GbaGlbExportValidator.ValidateAsync(validator, glb, testOutput);
        sourceInfo.Refresh();
        Assert.Equal(originalLength, sourceInfo.Length);
        Assert.Equal(originalWriteTime, sourceInfo.LastWriteTimeUtc);
        using var released = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(originalLength, released.Length);
    }

    [Fact]
    public void ExecuteWorldzone_RecognizedPakWithNoExportableMesh_ReturnsFailureWithoutOutput()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "empty.pak.ps2");
        var output = Path.Combine(temp.Path, "output");
        File.WriteAllBytes(input, CreateEmptyRecognizedWorldzonePak());

        Assert.True(Ps2WorldzoneDetection.IsWorldzonePak(input));

        var result = Ps2SceneCommand.Create()
            .Parse([input, "--worldzone", "--output", output])
            .Invoke();

        Assert.Equal(1, result);
        Assert.True(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(output));
    }

    internal static byte[] CreateEmptyRecognizedWorldzonePak()
    {
        var data = new byte[104];
        BinaryPrimitives.WriteUInt32LittleEndian(
            data.AsSpan(0), Ps2WorldzoneDetection.WorldzoneMdlTypeHash);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 96u);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 4u);

        BinaryPrimitives.WriteUInt32LittleEndian(
            data.AsSpan(32), Ps2WorldzoneDetection.WorldzonePlacementTypeHash);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(36), 68u);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(40), 4u);

        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(64), 0xB524565Fu);
        return data;
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"nmt-ps2scene-command-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, true);
            }
        }
    }
}
