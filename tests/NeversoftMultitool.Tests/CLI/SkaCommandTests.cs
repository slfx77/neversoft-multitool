using System.Buffers.Binary;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Animation;

namespace NeversoftMultitool.Tests.CLI;

public sealed class SkaCommandTests
{
    [Fact]
    public void GetOutputStem_DegenerateThps4DatStemUsesFallback()
    {
        Assert.Equal("animation", SkaCommand.GetOutputStem(" ska.dat"));
    }

    [Fact]
    public void Execute_PreCancelled_PropagatesWithoutCreatingOutput()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "[cancelled].ska");
        var output = Path.Combine(temp.Path, "output");
        File.WriteAllBytes(input, "NOPE"u8.ToArray());

        Assert.Throws<OperationCanceledException>(() => Execute(
            input,
            output,
            verbose: true,
            cancellationToken: new CancellationToken(canceled: true)));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void Execute_BracketedInvalidFile_ReturnsFailureWithoutMarkupException()
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "bad[clip].ska");
        var output = Path.Combine(temp.Path, "output");
        File.WriteAllBytes(input, "NOPE"u8.ToArray());

        Assert.Equal(1, Execute(
            input,
            output,
            verbose: true,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void Execute_DuplicatePspObjectNamesUseCollisionSafeRelativeOutputs()
    {
        using var temp = new TempDirectory();
        var firstDirectory = Path.Combine(temp.Path, "final");
        var secondDirectory = Path.Combine(temp.Path, "rev1");
        Directory.CreateDirectory(firstDirectory);
        Directory.CreateDirectory(secondDirectory);
        File.WriteAllBytes(Path.Combine(firstDirectory, "shared.ska.psp"), BuildPspObjectClip());
        File.WriteAllBytes(Path.Combine(secondDirectory, "shared.ska.psp"), BuildPspObjectClip());
        var output = Path.Combine(temp.Path, "output");

        Assert.Equal(0, Execute(
            temp.Path,
            output,
            verbose: false,
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.True(File.Exists(Path.Combine(output, "final", "shared.glb")));
        Assert.True(File.Exists(Path.Combine(output, "rev1", "shared.glb")));
        Assert.False(File.Exists(Path.Combine(output, "shared.glb")));
    }

    private static int Execute(
        string input,
        string output,
        bool verbose,
        CancellationToken cancellationToken)
    {
        return SkaCommand.Execute(
            input,
            output,
            verbose,
            skePath: null,
            skinPath: null,
            texPath: null,
            sknPath: null,
            animationSkePath: null,
            cancellationToken: cancellationToken);
    }

    private static byte[] BuildPspObjectClip()
    {
        var data = new byte[0x50];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 0x28);
        BinaryPrimitives.WriteUInt32LittleEndian(
            data.AsSpan(4), SkaFile.FlagPlatform | SkaFile.FlagObjectAnimData);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(8), 1f);
        data[0x0D] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x0E), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x10), 1);
        data.AsSpan(0x14, 20).Fill(0xFF);

        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x28), 0x12345678);
        data[0x2C] = 1;
        data[0x2D] = 1;
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(0x44), 1f);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(0x48), 2f);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(0x4C), 3f);
        return data;
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), $"nmt-ska-command-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
    }
}
