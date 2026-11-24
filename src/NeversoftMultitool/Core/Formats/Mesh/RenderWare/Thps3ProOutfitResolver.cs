namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>The original model, texture dictionaries and replacement images selected by a gameplay profile.</summary>
internal sealed record Thps3ProOutfitAssets(Thps3ProOutfitMesh BaseMesh, IReadOnlyList<Thps3ProOutfitMesh> Parts,
    IReadOnlyList<Thps3ProOutfitTexture> Textures);

internal sealed record Thps3ProOutfitMesh(string Slot, string Path, byte[] Skin, byte[] Tex);

internal sealed record Thps3ProOutfitTexture(string Slot, Thps3ProTextureSwap Swap, string Path, byte[] Bytes);

/// <summary>Reads the authored SKN/TEX pairs and image files from the installation that supplied the roster.</summary>
internal static class Thps3ProOutfitResolver
{
    /// <summary>Returns owned source bytes in original selection order. An unchanged slot has no extra asset.</summary>
    /// <remarks>The caller retains the profile source through the read. This resolves literal file inputs;
    /// animation, outfit compositing and interpretation of other callbacks belong to the consumer.</remarks>
    internal static Thps3ProOutfitAssets Resolve(AssetSource profileScript, Thps3ProProfile profile,
        Thps3ProAppearanceSources appearance, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(profileScript);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(appearance);
        token.ThrowIfCancellationRequested();
        using var install = Thps3ProOutfitInstall.Open(profileScript);
        var body = PackageName(profile.Body.Package);
        if (appearance.BaseMesh is not { } basePath)
            throw new InvalidDataException($"Profile '{profile.Id}' has no resolved base mesh.");
        var baseMesh = ReadMesh(install, body, "body", basePath, token);
        var parts = new List<Thps3ProOutfitMesh>();
        var replacements = new List<Thps3ProOutfitTexture>();
        var decks = appearance.DeckMenuPackages.Select(PackageName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var part in appearance.Parts)
        {
            token.ThrowIfCancellationRequested();
            if (part.Mesh is { } partPath)
                parts.Add(ReadMesh(install, body, part.Slot, partPath, token));
            foreach (var swap in part.TextureReplacements)
            {
                var directory = AssetPath(swap.ImageDirectory);
                var image = AssetPath(directory + "/" + swap.With);
                byte[]? data = null;
                if (directory.Equals("textures/boards", StringComparison.OrdinalIgnoreCase))
                    data = ReadDeckImage(install, decks, image, token);
                data ??= install.ReadPackage(body, image, token) ?? install.ReadLoose(image, token);
                if (data is null)
                    throw new InvalidDataException($"Missing '{image}' for {profile.Id}/{part.Slot}.");
                replacements.Add(new Thps3ProOutfitTexture(part.Slot, swap, image, data));
            }
        }
        token.ThrowIfCancellationRequested();
        return new Thps3ProOutfitAssets(baseMesh, parts.AsReadOnly(), replacements.AsReadOnly());
    }

    private static Thps3ProOutfitMesh ReadMesh(Thps3ProOutfitInstall install, string body, string slot,
        string authoredPath, CancellationToken token)
    {
        var path = AssetPath(authoredPath);
        if (!path.EndsWith(".skn", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"The outfit mesh '{path}' is not a PS2 SKN.");
        var texPath = Path.ChangeExtension(path, ".tex");
        var skin = install.ReadPackage(body, path, token);
        var tex = install.ReadPackage(body, texPath, token);
        if (skin is null && tex is null)
        {
            skin = install.ReadLoose(path, token);
            tex = install.ReadLoose(texPath, token);
        }
        if (skin is null || tex is null)
            throw new InvalidDataException($"Missing '{(skin is null ? path : texPath)}' for outfit slot '{slot}' in '{body}' or its loose install.");
        return new Thps3ProOutfitMesh(slot, path, skin, tex);
    }

    private static byte[]? ReadDeckImage(Thps3ProOutfitInstall install, string[] packages, string image,
        CancellationToken token)
    {
        byte[]? found = null;
        foreach (var package in packages)
        {
            if (install.ReadPackage(package, image, token) is not { } bytes) continue;
            if (found is not null && !bytes.AsSpan().SequenceEqual(found))
                throw new InvalidDataException($"Different selected board packages provide '{image}'.");
            found = bytes;
        }
        return found;
    }

    private static string AssetPath(string path) => AssetSource.NormalizeRelativeCompanionPath(path)
        ?? throw new InvalidDataException($"Invalid outfit asset path '{path}'.");

    private static string PackageName(string name)
    {
        var path = AssetPath(name);
        if (path.Contains('/') || !path.EndsWith(".pre", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Invalid outfit package name '{name}'.");
        return path;
    }
}
