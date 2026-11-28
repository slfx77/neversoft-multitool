// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;
using Value = NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3ProQb.Value;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Original Project 8 PS3 playable profiles with a single stock body and an authored model default pose.</summary>
internal sealed record P8Ps3SkaterCatalog(string ProfilePath, AssetSource? ProfileSource,
    IReadOnlyList<P8Ps3SkaterCatalog.Profile> Profiles, IReadOnlyList<P8Ps3SkaterCatalog.Entry> Entries)
{
    internal sealed record Profile(string Id, string DisplayName, bool IsPro);
    internal sealed record Entry(string Id, string DisplayName, AssetSource Skin, AssetSource Skeleton,
        AssetSource AnimationSkeleton, AssetSource Idle, string IdleName, AssetSource RotationTable,
        AssetSource TranslationTable, Vector3 Scale)
    {
        internal IReadOnlyList<uint> ModelProfileKeys { get; init; } = [];
    }

    // Original PS3 PAK +0x14 short and +0x10 full keys. QB.PAK owns these scripts; CAS.PAK owns the appearances/options.
    private const uint ProfileKey = 0xD5DAC431;
    private const uint ProfileFullKey = 0x2EC015C2;
    private const uint ModelMenu = 0x371F1D51;

    internal Profile? FindProfile(string name) => Profiles.FirstOrDefault(profile =>
        profile.Id.Equals(name, StringComparison.OrdinalIgnoreCase) || profile.DisplayName.Equals(name, StringComparison.OrdinalIgnoreCase));

    internal Entry? FindEntry(string name)
    {
        if (Entries.FirstOrDefault(entry => entry.Id.Equals(name, StringComparison.OrdinalIgnoreCase)
            || entry.DisplayName.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } named)
        {
            return named;
        }
        var key = Key.HashLower(name);
        var aliases = Entries.Where(entry => entry.ModelProfileKeys.Contains(key)).Take(2).ToArray();
        return aliases is [var entry] ? entry : null;
    }

    internal static string? FindProfilePath(string input, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        return P8Ps3SkaterSources.FindProfilePath(input);
    }

    internal static P8Ps3SkaterCatalog? Find(string input, CancellationToken token = default)
    {
        if (FindProfilePath(input, token) is not { } path)
        {
            return null;
        }
        using var scripts = ArchiveFileSystem.TryOpen(path);
        return scripts is null ? null : Read(scripts, null, token);
    }

    internal static P8Ps3SkaterCatalog? ReadArchive(ArchiveAssetBackend backend, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        return backend.FileSystem.NestingDepth == 0 && backend.Type == ArchiveAssetType.Pak
            && FindProfilePath(backend.ArchivePath, token) is not null ? Read(backend.FileSystem, backend, token) : null;
    }

    private static P8Ps3SkaterCatalog? Read(IArchiveFileSystem scripts, ArchiveAssetBackend? borrowed, CancellationToken token)
    {
        try
        {
            var data = P8Ps3SkaterSources.DataDirectory(scripts.ContainerPath)!;
            var roster = P8Ps3SkaterSources.Script(scripts, ProfileKey, ProfileFullKey, token);
            var models = P8Ps3SkaterSources.Script(scripts, 0x1B29CFF6, 0x07C3F33F, token);
            var pedProfiles = P8Ps3SkaterSources.Script(scripts, 0xA8B8DD21, 0x8FC6E6CE, token);
            var pedOptions = P8Ps3SkaterSources.Script(scripts, 0xF4D55EFD, 0x9CF0FA80, token);
            if (roster?.Global(Key.HashLower("master_skater_list")) is not { Kind: QbTokenType.StartArray } master
                || models?.Global(ModelMenu) is not { Kind: QbTokenType.StartArray } menu || pedProfiles is null || pedOptions is null)
            {
                return null;
            }

            using var cas = P8Ps3SkaterSources.Open(data, "PAK/cas.pak.ps3", token);
            var appearances = P8Ps3SkaterSources.Script(cas, 0xAE911D57, 0x6AF458A4, token);
            var options = P8Ps3SkaterSources.Script(cas, 0xD162EA2E, 0x1A61216A, token);
            var rotations = P8Ps3SkaterSources.File(data, "ANIMS/standardkeyq.bin.ps3");
            var translations = P8Ps3SkaterSources.File(data, "ANIMS/standardkeyt.bin.ps3");
            var materials = P8Ps3SkaterSources.File(data, "FXFILES/materiallibrary.bin.ps3");
            using var global = P8Ps3SkaterSources.Open(data, "ZONES/global.pak.ps3", token);
            using var anims = P8Ps3SkaterSources.Open(data, "PAK/perm_anims.pak.ps3", token);
            var roles = ReadModelRoles(menu, models, pedProfiles, pedOptions, token);
            var bodies = options?.Global(Key.HashLower("CAS_BODY")) is { Kind: QbTokenType.StartArray } bodyOptions
                ? Options(bodyOptions, token) : [];
            var payloads = new Dictionary<(uint Type, uint Key), AssetSource?>();
            var profiles = new List<Profile>();
            var entries = new List<Entry>();
            foreach (var row in master.Elements())
            {
                token.ThrowIfCancellationRequested();
                if (row.Kind != QbTokenType.StartStruct)
                {
                    continue;
                }
                try
                {
                    var name = row.Require("name");
                    var display = row.Require("display_name").Text;
                    var pro = row.Flag("is_pro");
                    var id = Identifier(name);
                    var profileIndex = profiles.Count;
                    profiles.Add(new(id, display, pro));
                    if (!pro || string.IsNullOrWhiteSpace(display) || rotations is null || translations is null || materials is null
                        || appearances?.Global(row.Require("default_appearance").Key) is not { } appearance
                        || appearance.Field("CAS_BODY") is not { } body || !bodies.TryGetValue(body.Require("desc_id").Key, out var option)
                        || option is not { } chosen || chosen.Field("skeleton") is not { } rig
                        || AssetSource.NormalizeRelativeCompanionPath(chosen.Require("mesh").Text) is not { } path
                        || !roles.TryGetValue(path, out var candidates)
                        || Choose(candidates, rig.Key, out var modelProfiles) is not { } role || P8Ps3SkaterSources.Skin(data, path) is not { } skin)
                    {
                        continue;
                    }
                    // A source name absent from the debugger dictionary can still be verified against its literal CAS label.
                    if (chosen.Field("frontend_desc") is { } label && Key.HashLower(label.Text) == name.Key)
                    {
                        id = label.Text.ToLowerInvariant();
                        profiles[profileIndex] = new(id, display, pro);
                    }
                    var scale = appearance.Field("scale")?.Vector ?? Vector3.One;
                    if (ValidScale(scale) && Asset(P8Ps3SkaterSources.SkeletonType, rig.Key) is { } skeleton
                        && Asset(P8Ps3SkaterSources.SkeletonType, role.AnimationSkeleton) is { } animSkeleton
                        && Asset(P8Ps3SkaterSources.AnimationType, role.Idle) is { } idle)
                    {
                        entries.Add(new(id, display, skin, skeleton, animSkeleton, idle, role.IdleName, rotations, translations, scale)
                        {
                            ModelProfileKeys = modelProfiles
                        });
                    }
                }
                catch (InvalidDataException failure) when (ArchiveFileSystem.IsUnmarkedInputFailure(failure))
                {
                    // A malformed or inherited appearance cannot substitute for a different playable body.
                }
            }
            var ids = profiles.ToLookup(static p => p.Id, StringComparer.OrdinalIgnoreCase);
            var profileSource = borrowed is not null && P8Ps3SkaterSources.Member(scripts, P8Ps3SkaterSources.ScriptType,
                ProfileKey, ProfileFullKey, token) is { } original ? new ArchiveAssetSource(borrowed, original) : null;
            token.ThrowIfCancellationRequested();
            return new(scripts.ContainerPath, profileSource, profiles, entries.Where(e => ids[e.Id].Count() == 1).ToArray());

            AssetSource? Asset(uint type, uint key)
            {
                if (!payloads.TryGetValue((type, key), out var source))
                {
                    source = P8Ps3SkaterSources.Detached(type == P8Ps3SkaterSources.AnimationType ? anims : global, type, key, token);
                    payloads.Add((type, key), source);
                }
                return source;
            }
        }
        catch (InvalidDataException failure) when (ArchiveFileSystem.IsUnmarkedInputFailure(failure))
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private sealed record ModelRole(uint Profile, uint? ModelSkeleton, uint AnimationSkeleton, uint Idle, string IdleName);

    private static Dictionary<string, List<ModelRole>> ReadModelRoles(Value menu, Thps3ProQb models, Thps3ProQb profiles,
        Thps3ProQb options, CancellationToken token)
    {
        var result = new Dictionary<string, List<ModelRole>>(StringComparer.OrdinalIgnoreCase);
        var meshes = Options(options.RequireGlobal("ped_body"), token);
        // The model menu itself selects these lists. Playable Jason Lee is declared under View Peds.
        var viewers = menu.Elements().Where(item => item.Kind == QbTokenType.StartStruct
            && item.Field("text")?.Text is "View Pros" or "View Peds")
            .Select(item => models.Global(item.Require("array").Key)).OfType<Value>()
            .Where(static list => list.Kind == QbTokenType.StartArray).SelectMany(static list => list.Elements());
        foreach (var viewer in viewers)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (viewer.Kind != QbTokenType.StartStruct || profiles.Global(viewer.Require("profile").Key) is not { } ped
                    || ped.Field("ped_body") is not { } body || !meshes.TryGetValue(body.Require("desc_id").Key, out var model)
                    || model is not { } mesh || AssetSource.NormalizeRelativeCompanionPath(mesh.Require("mesh").Text) is not { } path
                    || SingleName(viewer, "SkeletonName") is not { } animationSkeleton)
                {
                    continue;
                }
                var idle = viewer.Require("defaultAnim");
                var role = new ModelRole(viewer.Require("profile").Key, ped.Field("SkeletonName")?.Key, animationSkeleton, idle.Key, idle.Name);
                if (!result.TryGetValue(path, out var roles))
                {
                    result.Add(path, roles = []);
                }
                roles.Add(role);
            }
            catch (InvalidDataException failure) when (ArchiveFileSystem.IsUnmarkedInputFailure(failure))
            {
                // Other model-viewer entries include nonhuman and procedural models.
            }
        }
        return result;
    }

    // Original model declarations repeat SkeletonName = human. Conflicting values have no proven binding.
    internal static uint? SingleName(Value row, string field)
    {
        var key = Key.HashLower(field);
        uint? value = null;
        foreach (var item in row.Fields().Where(f => f.Key.Key == key))
        {
            if (item.Data is not { Kind: QbTokenType.Name } data || value.HasValue && value != data.Key)
            {
                return null;
            }
            value = data.Key;
        }
        return value;
    }

    private static ModelRole? Choose(List<ModelRole> candidates, uint rig, out uint[] modelProfiles)
    {
        var matches = candidates.Where(r => r.ModelSkeleton is null || r.ModelSkeleton == rig).ToArray();
        modelProfiles = matches.Select(static r => r.Profile).Distinct().ToArray();
        return matches.Length != 0 && matches.All(r => r.AnimationSkeleton == matches[0].AnimationSkeleton && r.Idle == matches[0].Idle)
            ? matches[0] : null;
    }

    private static Dictionary<uint, Value?> Options(Value array, CancellationToken token)
    {
        var result = new Dictionary<uint, Value?>();
        foreach (var option in array.Elements())
        {
            token.ThrowIfCancellationRequested();
            if (option.Kind == QbTokenType.StartStruct && SingleName(option, "desc_id") is { } key && !result.TryAdd(key, option))
            {
                result[key] = null;
            }
        }
        return result;
    }

    private static string Identifier(Value name) => Key.HashLower(name.Name) == name.Key ? name.Name.ToLowerInvariant() : $"0x{name.Key:X8}";

    private static bool ValidScale(Vector3 scale) => float.IsFinite(scale.X) && float.IsFinite(scale.Y) && float.IsFinite(scale.Z)
        && scale.X > 0 && scale.Y > 0 && scale.Z > 0;
}
