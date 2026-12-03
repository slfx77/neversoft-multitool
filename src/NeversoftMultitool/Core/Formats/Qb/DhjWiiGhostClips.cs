// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Resolves the recorded cues within the selected retail Wii animation packages.</summary>
internal sealed record DhjWiiGhostClips(DhjWiiGhostRig Rig,
    IReadOnlyList<DhjWiiGhostClip> Clips, DhjWiiGhostClip? DefaultFallback, IReadOnlyList<string> SourcePaths)
{
    private const uint DefaultCue = 0x1CA1FF20;
    private static readonly uint AnimationType = Key.HashLower(".ska");

    internal static DhjWiiGhostClips Read(string qbPackage, DhjWiiGhostRig rig,
        DhjWiiGhostReplay replay, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var install = DhjWiiGhostAppearance.RequireInstallRoot(qbPackage);
        var pakDirectory = Path.GetDirectoryName(qbPackage)!;

        var rotation = Path.Combine(install, "anims", "standardkeyQ.bin");
        var translation = Path.Combine(install, "anims", "standardkeyT.bin");
        var tables = SkaCompressTable.TryLoad(ReadTable(rotation), ReadTable(translation))
            ?? throw new InvalidDataException("The original Wii animation lookup tables are invalid.");

        var permanent = Path.Combine(pakDirectory, "perm_anims", "perm_anims.pak.ngc");
        var banks = Directory.EnumerateFiles(Path.Combine(pakDirectory, "unloadable_anims"), "*anims.pak.ngc")
            .Order(StringComparer.Ordinal)
            .Prepend(permanent)
            .ToArray();
        var cues = replay.Keys.Select(static key => key.AnimationChecksum).Where(static cue => cue != 0).Distinct();
        var clips = new Dictionary<uint, DhjWiiGhostClip>();
        foreach (var cue in cues)
        {
            // The animation manager combines the reference rig and recorded cue in a 32-bit asset key.
            // Look up the saved cue without applying a second character remapping.
            var checksum = unchecked(cue + rig.Reference);
            clips.Add(checksum, new(cue, checksum, null, null, false));
        }

        foreach (var bank in banks)
        {
            token.ThrowIfCancellationRequested();
            ReadClips(bank, install, clips, tables, rig.BoneMap.SourceBoneCount, token);
        }

        DhjWiiGhostClip? fallback = null;
        if (clips.Values.Any(static clip => clip.Animation is null && !clip.Ambiguous))
        {
            // The original Source node retries a failed lookup with the same reference and Default.
            var defaultAsset = unchecked(DefaultCue + rig.Reference);
            if (!clips.TryGetValue(defaultAsset, out fallback))
            {
                var originalDefault = new Dictionary<uint, DhjWiiGhostClip>
                {
                    [defaultAsset] = new(DefaultCue, defaultAsset, null, null, false)
                };
                ReadClips(permanent, install, originalDefault, tables, rig.BoneMap.SourceBoneCount, token);
                fallback = originalDefault[defaultAsset];
            }
        }
        return new(rig, clips.Values.ToArray(), fallback?.Animation is not null ? fallback : null,
            [rotation, translation, .. banks]);
    }

    private static void ReadClips(string bank, string install, Dictionary<uint, DhjWiiGhostClip> clips,
        SkaCompressTable tables, int sourceBones, CancellationToken token)
    {
        var name = Path.GetRelativePath(install, bank).Replace('\\', '/');
        using var input = File.OpenRead(bank);
        foreach (var entry in PakArchive.GetHeaderRelativeWiiPrimaryFileList(input, token))
        {
            token.ThrowIfCancellationRequested();
            if (entry.PakTypeHash != AnimationType || !clips.TryGetValue(entry.PakAssetChecksum, out var clip))
            {
                continue;
            }
            if (clip.Package is not null || clip.Ambiguous)
            {
                clips[entry.PakAssetChecksum] = clip with { Package = null, Animation = null, Ambiguous = true };
                continue;
            }
            var data = DhjWiiGhostAppearance.ReadMember(input, entry, 1024 * 1024);
            if (!SkaThawParser.IsThawSka(data, out var bigEndian) || !bigEndian)
            {
                throw new InvalidDataException($"Recorded clip {clip.Cue:X8} in '{name}' does not use the Wii SKA layout.");
            }
            var animation = SkaFile.Parse(data, tables);
            if (animation.BoneTracks.Length != sourceBones || !float.IsFinite(animation.Duration) || animation.Duration < 0)
            {
                throw new InvalidDataException($"Recorded clip {clip.Cue:X8} in '{name}' does not match the reference rig.");
            }
            clips[entry.PakAssetChecksum] = clip with { Package = name, Animation = animation };
        }
    }

    private static byte[] ReadTable(string path)
    {
        using var input = File.OpenRead(path);
        if (input.Length != 2048)
        {
            throw new InvalidDataException($"Invalid Wii SKA lookup table '{Path.GetFileName(path)}'.");
        }
        var data = new byte[2048];
        input.ReadExactly(data);
        return data;
    }
}

internal sealed record DhjWiiGhostClip(uint Cue, uint Asset, string? Package, SkaAnimation? Animation, bool Ambiguous);
