// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Townspeople;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The models that the nodes of a THPS3 PS2 level name: <c>Models/name/name.dff</c> and the texture dictionary beside it, in
///     the level's package or in the folder that the package was unpacked to.
/// </summary>
internal sealed class Thps3Ps2LevelModelFiles : IDisposable
{
    private const string Folder = "Models";

    private readonly ArchiveAssetBackend? _package;
    private readonly string? _directory;
    private readonly CancellationToken _token;
    private readonly Dictionary<string, SkaAnimation?> _clips = new(StringComparer.OrdinalIgnoreCase);

    private Thps3Ps2LevelModelFiles(ArchiveAssetBackend? package, string? directory, CancellationToken token)
    {
        _package = package;
        _directory = directory;
        _token = token;
    }

    /// <summary>Opens the models in a level's package.</summary>
    /// <param name="open">Opens the package that holds the level's nodes.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The models, or null when the package cannot be opened.</returns>
    internal static Thps3Ps2LevelModelFiles? Open(Func<ArchiveAssetBackend?> open, CancellationToken token)
    {
        var package = open();
        if (package is { Type: ArchiveAssetType.Pre or ArchiveAssetType.CompressedPre })
        {
            return new Thps3Ps2LevelModelFiles(package, null, token);
        }

        package?.FileSystem.Dispose();
        return null;
    }

    /// <summary>Finds the models of a level whose packages were unpacked, in the folder of the package with its nodes.</summary>
    /// <param name="level">The level.</param>
    /// <param name="token">Cancels the search.</param>
    /// <returns>The models, or null when the level's nodes are not there.</returns>
    internal static Thps3Ps2LevelModelFiles? OpenExpanded(Thps3Ps2LevelManifest.Resolved level, CancellationToken token)
    {
        if (level.ManifestEntry.NodeArrayAssetPath is not { } member ||
            Thps3Ps2ParkPaths.DataForAsset(level.ManifestPath) is not { } data ||
            Thps3Ps2ParkPaths.DirectoryChild(data, "pre") is not { } pre ||
            Thps3Ps2ParkRestart.FindExpandedNodeScript(pre, member, token)?.FileSystemPath is not { } script)
        {
            return null;
        }

        // The script is at its path below the package's folder.
        var folder = new FileInfo(script).Directory;
        for (var depth = member.Split('/', '\\').Length - 1; depth > 0 && folder is not null; depth--)
        {
            folder = folder.Parent;
        }

        return folder is null ? null : new Thps3Ps2LevelModelFiles(null, folder.FullName, token);
    }

    /// <summary>Reads a model that does not bend, or returns null when the level has none of that name.</summary>
    /// <param name="name">The model's name, as the nodes give it.</param>
    internal LevelFiles.Append? ReadRigid(string name)
    {
        if (Find(name, ".dff") is not { } source)
        {
            return null;
        }

        var clump = RwDffFile.Parse(source.ReadBytes());
        if (clump.Atomics.Any(static atomic => atomic.SkinData is not null))
        {
            return null;
        }

        var textures = MeshCompanionResolver.BuildRwTextureSources(source, source.EntryName, null, _token).Compatibility;
        return (document, prefix, _) => RwGeometryWriter.AppendRigidModel(document, clump, textures, prefix);
    }

    /// <summary>Reads a person or an animal, a model that bends, or returns null when the level has none of that name.</summary>
    /// <param name="name">The model's name, as the nodes give it.</param>
    /// <param name="clips">The files of the animations it loads, in the order to try them.</param>
    /// <returns>The first of the animations that fits its skeleton, or null for none, and how to build it standing at its start.</returns>
    internal (SkaAnimation? Clip, Func<string, ModelDocument> Build)? ReadPerson(string name, IReadOnlyList<string> clips)
    {
        if (Find($"{Folder}/{name}/{name}.skn") is not { } source)
        {
            return null;
        }

        var clump = RwDffFile.Parse(source.ReadBytes());
        if ((clump.BaseHierarchySkin ?? clump.Atomics.Select(static atomic => atomic.SkinData).FirstOrDefault(static skin => skin is not null))
            is not { } skin)
        {
            return null;
        }

        var textures = MeshCompanionResolver.BuildRwTextureSources(source, source.EntryName, null, _token).Compatibility;
        var clip = clips.Select(ReadClip).FirstOrDefault(candidate => candidate is not null && Fits(candidate, skin.NumBones));
        return (clip, Build);

        // It stands at the first moment of the animation, or in its bind pose without one.
        ModelDocument Build(string model)
        {
            var document = RwDffModelParser.Build(model, new RenderWareDffNativeSource(clump, textures)
            {
                SkaAnimations = clip is null ? [] : [(model, clip)]
            });
            if (document.Skeletons.Count > 0)
            {
                StillPose.Hold(document, 0);
            }

            return document;
        }
    }

    /// <inheritdoc />
    public void Dispose() => _package?.FileSystem.Dispose();

    // The animation moves the skin's bones one for one, as the game's own Idle check for skaters asks.
    private static bool Fits(SkaAnimation clip, int bones) =>
        clip.HasCompleteThps3Payload && clip.BoneTracks.Length == bones &&
        !clip.BoneTracks.Where((track, slot) => track.BoneIndex != slot).Any();

    // A level without one of its animations is still worth showing. Those who play the same file share it, and so one model.
    private SkaAnimation? ReadClip(string path)
    {
        if (_clips.TryGetValue(path, out var known))
        {
            return known;
        }

        try
        {
            return _clips[path] = Find(path) is { } source ? SkaFile.Parse(source.ReadBytes()) : null;
        }
        catch (Exception failure) when (Thps4Ps2LevelSources.IsInputFailure(failure))
        {
            return _clips[path] = null;
        }
    }

    private AssetSource? Find(string name, string extension) => Find($"{Folder}/{name}/{name}{extension}");

    private AssetSource? Find(string path)
    {
        _token.ThrowIfCancellationRequested();
        if (_package is not null)
        {
            return Thps3Ps2LevelPackages.FindUnique(_package.Entries, path) is { } entry
                ? new MeshCompanionResolver.SameDirectoryArchiveAssetSource(new ArchiveAssetSource(_package, entry))
                : null;
        }

        return _directory is not null && FileSystemAssetSource.FindRelativeFile(_directory, path) is { } file
            ? new FileSystemAssetSource(file)
            : null;
    }
}
