using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Core.Formats.Texture.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Builds the selected player's dressed and rigged model from the retail PS2 profile.</summary>
internal static class Thps3ProModelImporter
{
    internal const string RosterPath = "scripts/skater_profile.qb";

    internal static ModelDocument Read(MeshImportRequest request, string id)
    {
        var token = request.CancellationToken;
        var sourceScript = request.Source;
        if (request.Thps3SourceRead is { } observe)
        {
            var bytes = sourceScript.ReadBytes();
            observe(RosterPath, bytes);
            sourceScript = new BufferedAssetSource(sourceScript.DisplayName, sourceScript.EntryName, bytes);
        }
        var script = ScriptAssetParser.ParseQb(sourceScript, token);
        var profile = Thps3ProRoster.Read(script, token)
            .FirstOrDefault(row => row.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"The roster has no skater with ID '{id}'.");
        var options = Thps3ProParts.ReadBeside(request.Source, token, request.Thps3SourceRead);
        var appearance = options.Resolve(profile, token);
        foreach (var part in appearance.Parts)
        {
            if (!part.Matched)
                throw new NotSupportedException($"Cannot resolve '{part.Description}' for {profile.DisplayName}'s {part.Slot}.");
            if (part.TargetScript is not null && !part.CallbackResolved)
                throw new NotSupportedException($"Cannot interpret '{part.TargetScript}' for {profile.DisplayName}'s {part.Slot}.");
        }
        var colors = Thps3ProOutfitColors.Read(request.Source, profile, appearance, request.Thps3SourceRead, token);

        var outfit = Thps3ProOutfitResolver.Resolve(request.Source, profile, appearance, token);
        Thps3ProOutfitMesh[] inputs = [outfit.BaseMesh, .. outfit.Parts];
        var clumps = new RwDffClump[inputs.Length];
        for (var index = 0; index < inputs.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            request.Thps3SourceRead?.Invoke(inputs[index].Path, inputs[index].Skin);
            request.Thps3SourceRead?.Invoke(Path.ChangeExtension(inputs[index].Path, ".tex"), inputs[index].Tex);
            clumps[index] = RwDffFile.Parse(inputs[index].Skin);
        }
        if (request.Thps3SourceRead is { } observeTexture)
            foreach (var replacement in outfit.Textures) observeTexture(replacement.Path, replacement.Bytes);
        var model = Thps3ProComposition.Compose(clumps[0], clumps[1..], token);
        if (profile.WeightScale.GetValueOrDefault(1) != 1 || profile.ScalingMode is not null)
        {
            model = Thps3ProBodyWeight.Apply(model, options.ScalingScript, profile.WeightScale ?? 1f, profile.ScalingMode, token);
        }
        var owners = BindMaterials(inputs, clumps, outfit.Textures, token);
        var source = new RenderWareDffNativeSource(model.Clump, null)
        {
            GeometryTextures = model.GeometryOrigins.Select(origin =>
            {
                var input = origin.InputIndex;
                var slot = Thps3ProOutfitColors.RegisteredSlot(origin, inputs[input], clumps[input]);
                return slot is not null && colors.TryGetValue(slot, out var color)
                    ? owners[input] with { SkaterColor = color } : owners[input];
            }).ToArray(),
            ModelScale = profile.HeightScale ?? 1,
            SkaAnimations = Thps3ProIdleSource.Resolve(request, profile, model.BoneHashes.Length),
        };
        return RwDffModelParser.Build(profile.Id, source);
    }

    private static RwGeometryTextures[] BindMaterials(Thps3ProOutfitMesh[] inputs, RwDffClump[] clumps,
        IReadOnlyList<Thps3ProOutfitTexture> textures, CancellationToken token)
    {
        var owners = new RwGeometryTextures[inputs.Length];
        var applied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var swaps = new Dictionary<string, Thps3ProOutfitTexture>(StringComparer.OrdinalIgnoreCase);
        foreach (var texture in textures)
        {
            if (!swaps.TryAdd(texture.Swap.Replace, texture))
                throw new InvalidDataException($"Several outfit selections replace '{texture.Swap.Replace}'.");
        }
        for (var index = 0; index < inputs.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var mesh = inputs[index];
            var original = MeshCompanionResolver.BuildRwTxdTextureProvider(mesh.Tex)
                ?? throw new InvalidDataException($"Unreadable texture dictionary for '{mesh.Path}'.");
            var images = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var replacements = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var material in clumps[index].Geometries.SelectMany(geometry => geometry.Materials))
            {
                token.ThrowIfCancellationRequested();
                if (material.TextureName is not { Length: > 0 } name || images.ContainsKey(name)) continue;
                if (swaps.TryGetValue(name, out var replacement))
                {
                    if (!applied.Add(name))
                        throw new InvalidDataException($"Texture replacement '{name}' has multiple outfit mesh owners.");
                    images.Add(name, replacement.Bytes);
                    replacements.Add(name, replacement.Bytes);
                }
                else
                {
                    images.Add(name, original(name)
                        ?? throw new InvalidDataException($"Missing texture '{name}' in the dictionary for '{mesh.Path}'."));
                }
            }
            owners[index] = new RwGeometryTextures(mesh.Slot + "/", name => images.GetValueOrDefault(name),
                new RwPs2TextureDictionary(mesh.Tex, allowOutfitExtensions: true), replacements);
        }
        foreach (var name in swaps.Keys)
            if (!applied.Contains(name)) throw new InvalidDataException($"No outfit material uses replacement target '{name}'.");
        return owners;
    }
}
