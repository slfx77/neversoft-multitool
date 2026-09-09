using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class NgageSceneProfileTests
{
    [Fact]
    public void FamiliarNameAndHeaderDoNotIdentifyARevision()
    {
        var source = new CompanionSource("_TRG\u0002\0\0\0"u8.ToArray());
        Assert.False(NgageSceneProfile.UsesExplicitSkyBindings(source,
            new TrgFile { FileName = "SkVans_T.trg", VersionMajor = 2, VersionMinor = 1 }));
        Assert.False(NgageSceneProfile.IsKnownTriggerRevision([]));
    }

    [Fact]
    public void NoParsedTriggerDoesNotReadCompanions()
    {
        var source = new CompanionSource(null, new InvalidOperationException("Should not read"));
        Assert.False(NgageSceneProfile.UsesExplicitSkyBindings(source, null));
        Assert.False(NgageSceneProfile.UsesExplicitSkyBindings(source, new TrgFile()));
    }

    [Fact]
    public void MissingOrUnreadableCompanionLeavesLegacyClassificationAvailable()
    {
        var trigger = new TrgFile { FileName = "SkVans_T.trg" };
        Assert.False(NgageSceneProfile.UsesExplicitSkyBindings(new CompanionSource(null), trigger));
        foreach (var error in new Exception[]
                     { new IOException(), new UnauthorizedAccessException(), new InvalidDataException() })
        {
            Assert.False(NgageSceneProfile.UsesExplicitSkyBindings(new CompanionSource(null, error), trigger));
        }
    }

    private sealed class CompanionSource(byte[]? bytes, Exception? error = null) : AssetSource
    {
        public override string DisplayName => "renamed-source";
        public override string EntryName => "renamed.psx";

        public override byte[] ReadBytes()
        {
            return [];
        }

        public override bool CompanionExists(string nameWithExtension)
        {
            return bytes != null;
        }

        public override byte[]? TryReadCompanion(string nameWithExtension)
        {
            return error == null ? bytes : throw error;
        }

        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null)
        {
            return TryReadCompanion(stem);
        }
    }
}