// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool;

/// <summary>A literal shop clip tied to the exact roster row and original loose asset.</summary>
internal sealed class Thps4PcShopAnimationSource(MeshFileEntry character, Thps4PcSkaterCatalog.ShopClip clip) : AssetSource
{
    private readonly FileSystemAssetSource _source = new(clip.Path);

    internal MeshFileEntry Character { get; } = character;
    internal Thps4PcSkaterCatalog.ShopClip Clip { get; } = clip;
    internal bool IsDefault => string.Equals(Character.Thps4PcSkater?.IdleName, Clip.Name, StringComparison.OrdinalIgnoreCase);
    public override string DisplayName => $"{Character.FilePath}::clips/{Clip.Name}";
    public override string EntryName => _source.EntryName;
    public override string FileSystemPath => _source.FileSystemPath;
    public override byte[] ReadBytes() => _source.ReadBytes();
    public override bool CompanionExists(string nameWithExtension) => _source.CompanionExists(nameWithExtension);
    public override byte[]? TryReadCompanion(string nameWithExtension) => _source.TryReadCompanion(nameWithExtension);
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions, IReadOnlyList<string>? subdirs = null)
        => _source.TryReadCompanion(stem, extensions, subdirs);

    internal static (int BoneCount, IReadOnlyList<AnimationProbe> Probes) Discover(
        MeshFileEntry character, Thps4PcSkaterCatalog.Entry actor, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var rig = SkeletonAssetLoader.Parse(actor.SkeletonPath, File.ReadAllBytes(actor.SkeletonPath));
        var boneCount = rig.Bones.Length;
        var probes = new List<AnimationProbe>(actor.ShopClips.Count);
        foreach (var clip in actor.ShopClips)
        {
            token.ThrowIfCancellationRequested();
            var source = new Thps4PcShopAnimationSource(character, clip);
            try
            {
                if (Thps4PcDatAnimationFile.TryProbeExact(source.ReadBytes()) is { } probe && probe.BoneCount == boneCount)
                {
                    probes.Add(new AnimationProbe(source, clip.Name, probe.Duration, boneCount, MatchesSkeleton: true));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A missing or unreadable alternate clip must not hide the rest of the named actor.
            }
        }
        return (boneCount, probes);
    }

    internal string?[] ProtectedInputs() => Character.Thps4PcSkater!.ShopClipInputs(Character.Source.FileSystemPath, Clip);
}
