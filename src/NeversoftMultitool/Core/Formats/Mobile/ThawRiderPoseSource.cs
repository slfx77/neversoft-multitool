// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Original American Wasteland handset sprite poses sampled in source milliseconds.</summary>
internal sealed class ThawRiderPoseSource : IJ2meRiderPoseSource
{
    private readonly ThawAnimationFile _animations;
    private readonly ThawAnimationTable[] _clips;
    private readonly IReadOnlyList<string> _sourcePaths;

    private ThawRiderPoseSource(ThawAnimationFile animations, IReadOnlyList<string> sourcePaths)
    {
        _animations = animations;
        _sourcePaths = sourcePaths;
        ClipIds = animations.SkaterSequences.Select(sequence => sequence.Index).ToArray();
        _clips = animations.SkaterSequences.Select(sequence => animations.Table(sequence.Table)).ToArray();
    }

    /// <summary>Binds an original source while its existing archive lifetime is retained by the caller.</summary>
    internal static Func<CancellationToken, IJ2meRiderPoseSource>? TryBind(AssetSource primary, IArchiveFileSystem bundle,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (bundle.Type != ArchiveAssetType.Jamdat || !JamdatArchive.IsFirstChunk(primary.EntryName))
        {
            return null;
        }

        try
        {
            if (primary is ArchiveAssetSource member && member.Backend.Type == ArchiveAssetType.Jar &&
                ReferenceEquals(bundle.Parent, member.Backend.FileSystem) && bundle.DisplayPath == member.DisplayName &&
                member.Backend.FindAllByName(member.EntryName).Count(entry => entry.FullName == member.Entry.FullName) == 1)
            {
                return Bind(bundle, name => ReadArchiveClass(member, name, token), _ => [member.Backend.ArchivePath], token);
            }

            if (primary is not FileSystemAssetSource file || bundle.Parent is not null ||
                !string.Equals(Path.GetFullPath(file.FileSystemPath), Path.GetFullPath(bundle.ContainerPath),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                return null;
            }

            var directory = Path.GetDirectoryName(Path.GetFullPath(file.FileSystemPath))!;
            return Bind(bundle, name => ReadLooseClass(directory, name), SourcePaths, token);

            IReadOnlyList<string> SourcePaths(IEnumerable<string> callerNames)
            {
                using var first = file.OpenRead(token);
                return JamdatArchive.GetChunkPaths(first, file.FileSystemPath)
                    .Concat(callerNames.Prepend("i.class").Select(name => Path.Combine(directory, name))).ToArray();
            }
        }
        catch (Exception error) when ((error is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
                                      && ArchiveFileSystem.IsUnmarkedInputFailure(error))
        {
            return null;
        }
    }

    private static Func<CancellationToken, IJ2meRiderPoseSource>? Bind(IArchiveFileSystem bundle,
        Func<string, byte[]> readClass, Func<IEnumerable<string>, IReadOnlyList<string>> getSourcePaths, CancellationToken token)
    {
        var loader = readClass("i.class");
        var profile = ThawGraphBundleFile.IdentifyLoader(loader);
        if (profile.MemberCount != bundle.Entries.Count)
        {
            return null;
        }

        var callers = ThawAnimationCallerProfile.ReadAudited(profile.Profile, readClass, token);
        var paths = getSourcePaths(callers.Keys);
        return readToken => new ThawRiderPoseSource(
            ThawAnimationFile.Parse(ThawGraphBundleFile.Parse(bundle, loader, readToken), readToken), paths);
    }

    private static byte[] ReadLooseClass(string directory, string name)
    {
        using var stream = File.OpenRead(Path.Combine(directory, name));
        return ThawAnimationCallerProfile.ReadClass(stream);
    }

    private static byte[] ReadArchiveClass(ArchiveAssetSource primary, string name, CancellationToken token)
    {
        var matches = primary.Backend.FindAllByName(name)
            .Where(entry => entry.Directory == primary.Entry.Directory).Take(2).ToArray();
        if (matches is not [{ Size: > 0 and <= 1024 * 1024 } selected])
        {
            throw new InvalidDataException($"THAW animation requires the original {name} beside {primary.EntryName}.");
        }

        using var stream = primary.Backend.FileSystem.OpenRead(selected, token);
        return ThawAnimationCallerProfile.ReadClass(stream);
    }

    public IReadOnlyList<int> ClipIds { get; }
    public int DefaultClipId => 0;
    public int DefaultPhase => _clips[DefaultClipId].KeyMilliseconds[0];
    public bool UsesMilliseconds => true;

    public J2meRiderClipTiming? GetClipTiming(int clipId)
    {
        if (!HasClip(clipId))
        {
            return null;
        }

        var clip = _clips[clipId];
        return clip.PeriodMilliseconds > 0
            ? J2meRiderClipTiming.FromMilliseconds(clip.PeriodMilliseconds, loops: true)
            : J2meRiderClipTiming.FromMilliseconds(clip.KeyMilliseconds[^1], loops: false);
    }

    public int? GetInitialPhase(int clipId) => HasClip(clipId) ? _clips[clipId].KeyMilliseconds[0] : null;

    public IEnumerable<(int Index, int Phase)> GetKeys(int clipId) =>
        _clips[clipId].KeyMilliseconds.Select((milliseconds, index) => (index, milliseconds));

    public bool SupportsPhase(int clipId, int phase) => HasClip(clipId);

    private bool HasClip(int clipId) => (uint)clipId < (uint)_clips.Length;

    public DecodedImage RenderDefault(CancellationToken token = default) => Render(DefaultClipId, DefaultPhase, false, token);

    public DecodedImage Render(int clipId, int phase, bool mirror, CancellationToken token = default)
    {
        var pose = ThawSkaterRenderer.Render(_animations, clipId, phase, mirror, new ThawSkaterRenderBudget(), token);
        return new DecodedImage(pose.Width, pose.Height, pose.Pixels);
    }

    public DecodedImage RenderPlaybackFrame(int clipId, int phase, bool mirror, CancellationToken token = default) =>
        Render(clipId, phase, mirror, token);

    public void SavePng(string path, DecodedImage image, CancellationToken token = default) =>
        TransactionalOutputFile.WriteTransactionally(path, _sourcePaths,
            temporary => File.WriteAllBytes(temporary, PngExporter.Encode(image, token)), token);
}
