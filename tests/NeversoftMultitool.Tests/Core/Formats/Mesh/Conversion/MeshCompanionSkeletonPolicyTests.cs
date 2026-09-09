using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class MeshCompanionSkeletonPolicyTests
{
    private static readonly string[] LaterCompanionNames =
        ["fixture.ske.xen", "fixture.ske.ps3"];

    [Theory]
    [InlineData("target.ske.xen")]
    [InlineData("target.ske.ps3")]
    public void ExplicitLaterPlatformNamesCannotBindLegacyMesh(
        string skeletonName)
    {
        WithTemporaryDirectory(directory =>
        {
            var skeletonPath = Path.Combine(directory, skeletonName);
            File.WriteAllBytes(
                skeletonPath,
                skeletonName.EndsWith(".ske.ps2", StringComparison.OrdinalIgnoreCase)
                    ? BuildPs2Skeleton()
                    : BuildLegacySkeleton());

            var skeleton = Resolve(directory, skeletonPath);

            Assert.Null(skeleton);
        });
    }

    [Theory]
    [InlineData("target.ske")]
    [InlineData("target.ske.ps2")]
    [InlineData("target.ske.ngc")]
    [InlineData("target.ske.xbx")]
    public void ExplicitLegacyPlatformNamesRemainAccepted(string skeletonName)
    {
        WithTemporaryDirectory(directory =>
        {
            var skeletonPath = Path.Combine(directory, skeletonName);
            File.WriteAllBytes(
                skeletonPath,
                skeletonName.EndsWith(".ske.ps2", StringComparison.OrdinalIgnoreCase)
                    ? BuildPs2Skeleton()
                    : BuildLegacySkeleton());

            var skeleton = Resolve(directory, skeletonPath);

            Assert.NotNull(skeleton);
            Assert.Single(skeleton.Bones);
        });
    }

    [Fact]
    public void MalformedExplicitRigFallsBackOnlyToLegacyCompanionNames()
    {
        WithTemporaryDirectory(directory =>
        {
            var malformedPath = Path.Combine(directory, "bad.ske");
            File.WriteAllBytes(malformedPath, [0x01, 0x02, 0x03]);
            var legacyCompanion = Path.Combine(directory, "fixture.ske");
            File.WriteAllBytes(legacyCompanion, BuildLegacySkeleton());

            var fallback = Resolve(directory, malformedPath);
            Assert.NotNull(fallback);
            Assert.Single(fallback.Bones);

            File.Delete(legacyCompanion);
            foreach (var laterName in LaterCompanionNames)
            {
                var laterCompanion = Path.Combine(directory, laterName);
                File.WriteAllBytes(laterCompanion, BuildLegacySkeleton());
                Assert.Null(Resolve(directory, malformedPath));
                File.Delete(laterCompanion);
            }
        });
    }

    private static Ps2Skeleton? Resolve(string directory, string explicitPath)
    {
        return MeshCompanionResolver.TryLoadPs2Skeleton(
            new FileSystemAssetSource(Path.Combine(directory, "fixture.skin.ps2")),
            "fixture",
            Ps2SceneSubFormat.Standard,
            explicitPath);
    }

    private static byte[] BuildLegacySkeleton()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0x12345678u);
        writer.Write(1);
        writer.Write(0x11111111u);
        writer.Write(0u);
        writer.Write(0x11111111u);
        return stream.ToArray();
    }

    private static byte[] BuildPs2Skeleton()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(2);
        writer.Write(0);
        writer.Write(1);
        writer.Write(0x11111111u);
        writer.Write(0u);
        writer.Write(0x11111111u);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(1f);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write(0f);
        return stream.ToArray();
    }

    private static void WithTemporaryDirectory([JetBrains.Annotations.InstantHandle] Action<string> action)
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "nmt-skeleton-policy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            action(directory);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}