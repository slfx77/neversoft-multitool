// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>Connects the original JAMDAT scene members to the CLI's authored backgrounds and timed props.</summary>
internal sealed class ThawJ2MeLevelCatalog
{
    private static readonly int[] SceneMembers = [25, 27, 29];
    private readonly Lock _gate = new();
    private IArchiveFileSystem? _activeArchive;
    private ThawGraphBundleFile? _activeBundle;
    private ThawSceneAnimationFile? _activeAnimation;
    private ThawSceneClockSample? _lastSample;
    private Level2DRender _lastFrame;

    internal static bool ContainsScenes(string jarPath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            using var archive = ArchiveFileSystem.TryOpen(jarPath);
            return archive is { Type: ArchiveAssetType.Jar } jar && jar.Entries.Any(entry =>
                JamdatArchive.IsFirstChunk(entry.Name) && FindLoader(jar, entry) is not null);
        }
        catch (Exception error) when (IsInvalidSource(error))
        {
            return false;
        }
    }

    internal IReadOnlyList<HandsetLevel2DSource> ReadArchive(ArchiveAssetBackend jar, ArchiveEntry primary,
        IArchiveFileSystem bundle, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (jar.Type != ArchiveAssetType.Jar || bundle.Type != ArchiveAssetType.Jamdat ||
            !ReferenceEquals(bundle.Parent, jar.FileSystem) || bundle.DisplayPath != $"{jar.DisplayPath}::{primary.FullName}" ||
            !JamdatArchive.IsFirstChunk(primary.Name) || FindLoader(jar.FileSystem, primary) is not { } loader)
        {
            return [];
        }

        try
        {
            var bytes = jar.ReadEntryBytes(loader);
            return Rows(new ArchiveAssetSource(jar, primary), bundle, bytes, [jar.ArchivePath], token);
        }
        catch (Exception error) when (IsInvalidSource(error))
        {
            return [];
        }
    }

    internal IReadOnlyList<HandsetLevel2DSource> ReadLoose(string path, IArchiveFileSystem bundle, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (bundle.Type != ArchiveAssetType.Jamdat || bundle.Parent is not null || !JamdatArchive.IsFirstChunk(path))
        {
            return [];
        }

        try
        {
            var loaderPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "i.class");
            using var loader = File.OpenRead(loaderPath);
            if (loader.Length is < 1 or > 1024 * 1024)
            {
                return [];
            }

            var bytes = new byte[(int)loader.Length];
            loader.ReadExactly(bytes);
            var primary = new FileSystemAssetSource(path);
            using var first = primary.OpenRead(token);
            var inputs = JamdatArchive.GetChunkPaths(first, path).Append(loaderPath).ToArray();
            token.ThrowIfCancellationRequested();
            return Rows(primary, bundle, bytes, inputs, token);
        }
        catch (Exception error) when (IsInvalidSource(error))
        {
            return [];
        }
    }

    private HandsetLevel2DSource[] Rows(AssetSource source, IArchiveFileSystem bundle, byte[] loader,
        IReadOnlyList<string> protectedPaths, CancellationToken token)
    {
        var profile = ThawGraphBundleFile.IdentifyLoader(loader);
        if (profile.MemberCount != bundle.Entries.Count)
        {
            return [];
        }

        var animationInputs = ReadAnimationInputs(source, bundle, profile.Profile, protectedPaths, token);
        return SceneMembers.Select((member, index) => new HandsetLevel2DSource("American Wasteland J2ME Level",
            FormattableString.Invariant($"Level {index + 1}"), source, animationInputs ?? protectedPaths,
            renderToken => Render(bundle, loader, member, null, renderToken),
            memberSelection: FormattableString.Invariant($"member_{member:D3}"),
            renderAtTime: animationInputs is null ? null :
                (milliseconds, renderToken) => Render(bundle, loader, member, milliseconds, renderToken))).ToArray();
    }

    private static IReadOnlyList<string>? ReadAnimationInputs(AssetSource source, IArchiveFileSystem bundle,
        string profile, IReadOnlyList<string> protectedPaths, CancellationToken token)
    {
        // The 1.0.83 scene graphs have no authored clocks.
        if (profile != "1.2.67")
        {
            return null;
        }

        try
        {
            if (source is ArchiveAssetSource packed &&
                packed.Backend.FindAllByName(packed.EntryName).Count(entry => entry.FullName == packed.Entry.FullName) == 1)
            {
                ThawAnimationCallerProfile.ReadAudited(profile,
                    name => ThawAnimationCallerProfile.ReadArchiveClass(packed, name, token), token);
                return protectedPaths;
            }

            if (source is FileSystemAssetSource loose &&
                string.Equals(Path.GetFullPath(loose.FileSystemPath), Path.GetFullPath(bundle.ContainerPath),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                var directory = Path.GetDirectoryName(loose.FileSystemPath)!;
                var callers = ThawAnimationCallerProfile.ReadAudited(profile,
                    name => ThawAnimationCallerProfile.ReadLooseClass(directory, name), token);
                return [.. protectedPaths, .. callers.Keys.Select(name => Path.Combine(directory, name))];
            }

            return null;
        }
        catch (Exception error) when (IsInvalidSource(error))
        {
            return null;
        }
    }

    private Level2DRender Render(IArchiveFileSystem archive, byte[] loader, int member, int? milliseconds,
        CancellationToken token)
    {
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_activeArchive, archive) || _activeBundle is null)
            {
                _activeBundle = ThawGraphBundleFile.Parse(archive, loader, token);
                _activeArchive = archive;
                _activeAnimation = null;
                _lastSample = null;
                _lastFrame = default;
            }

            if (milliseconds is null)
            {
                return ToLevelRender(ThawSceneRenderer.Render(_activeBundle, member, token));
            }

            var animation = _activeAnimation ??= ThawSceneAnimationFile.Parse(_activeBundle, token);
            var sample = animation.Sample(member, milliseconds.Value, token);
            if (_lastSample is { } previous && HasSameFrames(previous, sample))
            {
                return _lastFrame;
            }

            _lastFrame = ToLevelRender(animation.RenderSample(sample, token));
            _lastSample = sample;
            return _lastFrame;
        }
    }

    private static Level2DRender ToLevelRender(ThawSceneView view) =>
        new(view.Viewport.Width, view.Viewport.Height, view.Pixels);

    private static bool HasSameFrames(ThawSceneClockSample first, ThawSceneClockSample second)
    {
        if (first.MemberIndex != second.MemberIndex || first.Actions.Count != second.Actions.Count)
        {
            return false;
        }

        // Compare the whole ordered action state, including actions later replaced on the same target.
        for (var index = 0; index < first.Actions.Count; index++)
        {
            var left = first.Actions[index];
            var right = second.Actions[index];
            if (left.Target != right.Target || left.Frame.Index != right.Frame.Index)
            {
                return false;
            }
        }

        return true;
    }

    private static ArchiveEntry? FindLoader(IArchiveFileSystem jar, ArchiveEntry primary)
    {
        var loaders = jar.Entries.Where(entry => entry.Directory == primary.Directory &&
            entry.Name.Equals("i.class", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return loaders is [{ Name: "i.class", Size: > 0 and <= 1024 * 1024 } loader] ? loader : null;
    }

    private static bool IsInvalidSource(Exception error) =>
        (error is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException) &&
        ArchiveFileSystem.IsUnmarkedInputFailure(error);
}
