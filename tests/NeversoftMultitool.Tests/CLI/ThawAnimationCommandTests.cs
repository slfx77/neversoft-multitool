using NeversoftMultitool.CLI;
using NeversoftMultitool.Tests.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class ThawAnimationCommandTests
{
    [Theory]
    [InlineData("unknown-loader")]
    [InlineData("missing-loader")]
    [InlineData("oversized-loader")]
    [InlineData("cancelled")]
    [InlineData("negative-sequence")]
    [InlineData("past-last-sequence")]
    public void InvalidInputs_FailBeforeOutputAndPreserveOriginalBundle(string error)
    {
        var root = Path.Combine(Path.GetTempPath(), "nmt-thaw-animation-" + Guid.NewGuid().ToString("N"));
        try
        {
            var source = Path.Combine(root, "source");
            var output = Path.Combine(root, "output");
            ThawGraphFixture.WriteBundle(source, ThawGraphFixture.Images());
            var loader = Path.Combine(source, "i.class");
            if (error == "unknown-loader")
            {
                File.WriteAllBytes(loader, [0, 1, 2]);
            }

            if (error == "oversized-loader")
            {
                using var stream = File.Create(loader);
                stream.SetLength(1024 * 1024 + 1);
            }

            var first = Path.Combine(source, "game.0");
            var before = File.ReadAllBytes(first);
            int? sequence = error switch
            {
                "negative-sequence" => -1,
                "past-last-sequence" => 32,
                _ => null
            };
            Assert.Equal(1,
                ThawAnimationCommand.Execute(first, output, sequence,
                    token: new CancellationToken(error == "cancelled")));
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