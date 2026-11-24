using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Texture.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Looks up each skin texture in its own TEX and applies any image selected for that raster by the game.</summary>
internal sealed class DffPs2SkinTextureLookup
{
    private readonly Dictionary<string, RwPs2NativeTexture> _originals = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RwPs2NativeTexture> _uploads = new(StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlyDictionary<string, byte[]>? _replacements;
    private readonly string? _reason;

    internal DffPs2SkinTextureLookup(IReadOnlyList<RwPs2NativeTexture> textures, string? reason,
        IReadOnlyDictionary<string, byte[]>? replacements, CancellationToken token)
    {
        _reason = reason;
        _replacements = replacements;
        foreach (var texture in textures)
        {
            token.ThrowIfCancellationRequested();
            if (!_originals.TryAdd(texture.Name, texture))
            {
                DuplicateNames = true;
                break;
            }
        }
    }

    internal bool DuplicateNames { get; }

    internal string? Resolve(string name, CancellationToken token, out RwPs2NativeTexture? raster)
    {
        raster = null;
        if (DuplicateNames) return "Duplicate PS2 source texture identities retain compatibility.";
        if (_reason is not null) return _reason;
        if (_uploads.TryGetValue(name, out raster)) return null;
        _originals.TryGetValue(name, out raster);
        var dot = name.LastIndexOf('.');
        var alias = dot > 0 ? _originals.GetValueOrDefault(name[..dot]) : null;
        if (raster is not null && alias is not null && !ReferenceEquals(raster, alias))
            return "Ambiguous PS2 texture suffix aliases retain compatibility.";
        raster ??= alias;
        if (raster is null) return "The PS2 skin raw source texture is unresolved.";
        if (_replacements is not null && _replacements.TryGetValue(name, out var png))
        {
            if (!Thps3ProTextureUpload.TryApply(raster, png, out var uploaded, out var reason, token))
                return reason ?? $"The PS2 raster cannot receive the selected image for '{name}'.";
            raster = uploaded ?? throw new InvalidDataException($"Missing result for PS2 raster upload '{name}'.");
            _uploads.Add(name, raster);
        }
        return null;
    }
}
