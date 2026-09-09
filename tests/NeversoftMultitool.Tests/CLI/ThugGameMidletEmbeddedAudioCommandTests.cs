using NeversoftMultitool.CLI;
using NeversoftMultitool.Tests.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ThugGameMidletEmbeddedAudioCommandTests
{
    [Theory]
    [InlineData("missing")]
    [InlineData("unknown")]
    [InlineData("oversized")]
    public void UnsupportedEmbeddedAudioClass_RejectsWholeExportBeforeWriting(string kind)
    {
        var root = Path.Combine(Path.GetTempPath(), "nmt-gamemidlet-ota-preflight-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "source");
            var output = Path.Combine(root, "output");
            GameMidletFixture.Create().WriteDirectory(source);
            if (kind != "missing")
            {
                File.WriteAllBytes(Path.Combine(source, "h.class"),
                    kind == "unknown" ? [202, 254, 186, 190] : new byte[1024 * 1024 + 1]);
            }

            var before = Directory.GetFiles(source).ToDictionary(path => path, File.ReadAllBytes);
            Assert.Equal(1, ThugGameMidletCommand.Execute(source, output, embeddedAudio: true, token: TestContext.Current.CancellationToken));
            Assert.False(Directory.Exists(output));
            foreach (var (path, bytes) in before)
            {
                Assert.Equal(bytes, File.ReadAllBytes(path));
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}