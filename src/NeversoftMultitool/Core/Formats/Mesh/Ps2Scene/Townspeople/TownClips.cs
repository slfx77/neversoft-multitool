// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Townspeople;

/// <summary>The skeletons and animations of a game, by the names that its scripts give them.</summary>
/// <param name="scripts">The game's scripts.</param>
/// <param name="files">The game's files.</param>
internal sealed class TownClips(QbScriptSet scripts, ThugSkaterSource files)
{
    private const string ConsoleExtension = ".ps2";
    private static readonly uint ClipName = QbChecksum.HashLower("descChecksum");
    private static readonly uint DefaultPose = QbChecksum.HashLower("default");
    private static readonly uint SkeletonList = QbChecksum.HashLower("skeletonload_all");

    private readonly Dictionary<uint, Dictionary<uint, string>> _lists = [];
    private readonly Dictionary<string, SkaAnimation?> _clips = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, Ps2Skeleton?> _skeletons = [];
    private readonly Lazy<SkaCompressTable?> _table = new(() =>
        files.Read("anims/standardkeyq.bin") is { } rotations && files.Read("anims/standardkeyt.bin") is { } translations
            ? SkaCompressTable.TryLoad(rotations, translations)
            : null);

    /// <summary>Reads an animation, or returns null when the game has none of that name.</summary>
    /// <param name="lists">The scripts that load animations. One that comes later replaces names of those before it.</param>
    /// <param name="name">The name.</param>
    internal SkaAnimation? Clip(IEnumerable<uint> lists, uint name)
    {
        var path = lists.Reverse().Select(list => List(list).GetValueOrDefault(name)).FirstOrDefault(static path => path is not null);
        if (path is null)
        {
            return null;
        }

        if (!_clips.TryGetValue(path, out var clip))
        {
            _clips[path] = clip = Read(path) is { } bytes ? SkaFile.Parse(bytes, _table.Value) : null;
        }

        return clip;
    }

    /// <summary>Reads a skeleton, or returns null when the game has none of that name.</summary>
    /// <param name="name">The name.</param>
    /// <param name="lists">The lists of its animations. One of them has the pose of a THPS4 skeleton.</param>
    internal Ps2Skeleton? Skeleton(uint name, IEnumerable<uint> lists)
    {
        if (!_skeletons.TryGetValue(name, out var skeleton))
        {
            var path = List(SkeletonList).GetValueOrDefault(name);
            skeleton = path is not null && Read(path) is { } bytes ? SkeletonAssetLoader.Parse(path, bytes) : null;
            if (skeleton is { Version: 1 })
            {
                skeleton = Clip(lists, DefaultPose) is { } pose ? Ps2SkeletonDefaultPose.EnrichWithDefaultPose(skeleton, pose) : null;
            }

            _skeletons[name] = skeleton;
        }

        return skeleton;
    }

    private byte[]? Read(string path) => files.Read(path + ConsoleExtension) ?? files.Read(path);

    // A list loads each file in a line of its own, or asks other lists to load theirs.
    private Dictionary<uint, string> List(uint name)
    {
        if (_lists.TryGetValue(name, out var list))
        {
            return list;
        }

        _lists[name] = list = [];
        foreach (var line in scripts.Function(name, static _ => 0)?.Lines ?? [])
        {
            if (Entry(line.Span) is { } entry)
            {
                list.TryAdd(entry.Name, entry.Path);
            }
            else if (line.Span is [{ Type: QbTokenType.Name } first, ..] && scripts.HasFunction(first.NameChecksum))
            {
                foreach (var (clip, path) in List(first.NameChecksum))
                {
                    list.TryAdd(clip, path);
                }
            }
        }

        return list;
    }

    // LoadAnim name = "anims\x\y.ska" descChecksum = y, or LoadSkeleton name = "skeletons/x.ske" x animName = animload_x
    private static (uint Name, string Path)? Entry(ReadOnlySpan<QbToken> line)
    {
        string? path = null;
        uint? name = null;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] is { Type: QbTokenType.String or QbTokenType.LocalString, StringValue: { } text })
            {
                path = text.Replace('\\', '/');
                if (i + 1 < line.Length && line[i + 1] is { Type: QbTokenType.Name } next)
                {
                    name = next.NameChecksum;
                }
            }
            else if (line[i] is { Type: QbTokenType.Name } field && field.NameChecksum == ClipName && i + 2 < line.Length &&
                     line[i + 1].Type == QbTokenType.Equals && line[i + 2].Type == QbTokenType.Name)
            {
                return path is null ? null : (line[i + 2].NameChecksum, path);
            }
        }

        return path is not null && name is { } skeleton && skeleton != ClipName ? (skeleton, path) : null;
    }
}
