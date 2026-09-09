using NeversoftMultitool.CLI;
using NeversoftMultitool.Tests.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ThawGraphResolvedCommandTests
{
    [Theory]
    [InlineData("unknown-class")]
    [InlineData("oversized-class")]
    [InlineData("missing-class")]
    [InlineData("selector-without-resolution")]
    public void UnsupportedResolutionInputs_FailBeforeInstallingAnyArtifact(string error)
    {
        var root = Path.Combine(Path.GetTempPath(), "nmt-thaw-resolved-" + Guid.NewGuid().ToString("N"));
        try
        {
            var source = Path.Combine(root, "source");
            var output = Path.Combine(root, "output");
            ThawGraphFixture.WriteBundle(source, ThawGraphFixture.Images());
            var loader = Path.Combine(source, "i.class");
            if (error == "unknown-class")
            {
                File.WriteAllBytes(loader, [0, 1, 2]);
            }

            if (error == "oversized-class")
            {
                using var stream = File.Create(loader);
                stream.SetLength(1024 * 1024 + 1);
            }

            var first = Path.Combine(source, "game.0");
            var before = File.ReadAllBytes(first);
            var resolve = error != "selector-without-resolution";
            Assert.Equal(1, ThawGraphCommand.Execute(first, output, resolve: resolve, languageCode: resolve ? 7 : 3, token: TestContext.Current.CancellationToken));
            Assert.Equal(before, File.ReadAllBytes(first));
            Assert.False(Directory.Exists(output));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }
}