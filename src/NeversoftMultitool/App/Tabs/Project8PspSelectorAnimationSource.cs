// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;

namespace NeversoftMultitool;

/// <summary>A selector action tied to the exact original roster row.</summary>
internal sealed class Project8PspSelectorAnimationSource(MeshFileEntry character, string name) : AssetSource
{
    internal MeshFileEntry Character { get; } = character;
    internal string Name { get; } = name;
    internal bool IsDefault => Name == PspProject8SkaterMotion.IdleName;

    public override string DisplayName => $"{Character.Source.DisplayName}::clips/{Name}";
    public override string EntryName => Name;
    public override byte[] ReadBytes() =>
        throw new NotSupportedException("This selector action requires the original Project 8 PSP installation.");
    public override bool CompanionExists(string nameWithExtension) => false;
    public override byte[]? TryReadCompanion(string nameWithExtension) => null;
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions, IReadOnlyList<string>? subdirs = null) => null;

    internal static IReadOnlyList<AnimationProbe> Discover(MeshFileEntry character, PspRemixSkaterPortraits.Actor actor,
        CancellationToken token) => PspProject8SkaterPortraitModel.ListActions(actor, token)
        .Select(clip => new AnimationProbe(new Project8PspSelectorAnimationSource(character, clip.Name),
            clip.Name, clip.Duration, PspProject8SkaterPortraitModel.JointCount, MatchesSkeleton: true))
        .ToArray();
}
