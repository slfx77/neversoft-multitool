// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Texture.Psx;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>Describes embedded indexed textures without expanding pixels or opening a companion file.</summary>
internal sealed class PsxIndexedBankMaterials
{
    private static readonly SceneMaterialPreparationRequirement Preparation = new("nmt.psx.indexed-texels",
        "Prepare the indexed image with its selected CLUT and the PS1 packet color modulation before export.");
    private static readonly SceneMaterialPreparationRequirement CharacterPreparation = new("nmt.psx.character-packets",
        "The v4 character needs its indexed texture and CLUT prepared with the original packet lighting and draw state.");
    private static readonly SceneBlendEquation Modulate = new(
        new SceneBlendTerm(Vector4.Zero, Vector4.One, SceneBlendInput.DestinationColor), SceneBlendTerm.Zero, clamp: false);
    private readonly Dictionary<(int Image, bool DoubleSided), int> _materialIndices = [];
    private readonly Dictionary<uint, int> _imageByHash = [];
    private readonly SceneMaterialPreparationRequirement _preparation;
    internal List<SceneImage> Images { get; } = [];
    internal List<SceneMaterial> Materials { get; } = [];
    internal List<ScenePalette> Palettes { get; }
    internal IEnumerable<SceneSampler> Samplers => Images.Count == 0 ? [] :
        [new SceneSampler(SceneTextureWrap.Repeat, SceneTextureWrap.Repeat, SceneTextureFilter.Nearest, SceneTextureFilter.Nearest)];

    internal PsxIndexedBankMaterials(PsxIndexedBankLayout layout, ScenePalette[] rgbPalette, byte[] bytes,
        AssetReference reference, bool full, CancellationToken token, bool character = false)
    {
        _preparation = character ? CharacterPreparation : Preparation;
        Palettes = [.. rgbPalette];
        var identity = reference.ToString();
        for (var i = 0; i < layout.Palettes.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var clut = layout.Palettes[i];
            var words = new ushort[clut.Colors];
            for (var j = 0; j < words.Length; j++)
                words[j] = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(clut.Offset + j * 2));
            var location = new SceneSourceLocation(identity, $"clut:{i}", clut.Offset, 2 * clut.Colors, reference);
            Palettes.Add(PsxLibraryLookup.DescribePalette(new PsxTextureHeader { TexId = clut.Id },
                new PsxPalette { TexId = clut.Id, ColorData = words }, location));
        }
        foreach (var image in layout.Images)
        {
            token.ThrowIfCancellationRequested();
            var name = $"tex_{image.Hash:X8}";
            var extent = image.PixelOffset - image.HeaderOffset + image.PixelBytes;
            var location = new SceneSourceLocation(identity, name, image.HeaderOffset, extent, reference);
            var format = new SceneTextureDescriptor(image.Width, image.Height, isCube: false,
                mipLevels: [new SceneTextureMip(0, SceneTextureMipPresence.Authored, image.Width, image.Height)],
                pixelFormatNamespace: "PSX", pixelFormatCode: image.Bits == 4 ? "CLUT4" : "CLUT8",
                bitsPerPixel: image.Bits, channels: SceneTextureChannels.Indexed, layout: "Linear padded rows");
            var original = full ? new SceneImagePayload("PSX", bytes.AsSpan(image.HeaderOffset, extent)) : null;
            var source = new SceneImageSource("PSX", format, original, location, origin: SceneImageOrigin.SourceReference,
                missingReason: full ? null : "Full native detail retains the indexed image record.",
                paletteIndex: rgbPalette.Length + image.ClutIndex);
            var extra = FormattableString.Invariant(
                $$"""{"nameSlot":{{image.NameIndex}},"nameHash":{{image.Hash}},"rowBytes":{{image.RowBytes}}}""");
            _imageByHash.Add(image.Hash, Images.Count);
            Images.Add(new SceneImage(name, source, extra));
        }
    }

    internal int? Material(PsxFace face)
    {
        if (!face.IsTextured && !face.IsDoubleSided) return null;
        var image = face.IsTextured ? _imageByHash[face.TextureHash] : -1;
        var key = (image, face.IsDoubleSided);
        if (_materialIndices.TryGetValue(key, out var index)) return index;
        var name = image < 0 ? "packet color" : Images[image].Name;
        SceneTextureLayer[] layers = image < 0 ? [] : [new SceneTextureLayer(SceneTextureLayerRole.BaseColor,
            new SceneTextureBinding(image, 0), SceneTextureSwizzle.Identity, Modulate, Modulate, Vector4.One, Vector4.One)];
        var surface = new SceneMaterialSource(Vector4.One, true, SceneLightingModel.Lambert, layers,
            requiredPreparation: image < 0 ? null : _preparation);
        var raster = new SceneRenderState(cull: face.IsDoubleSided ? SceneCullMode.None : SceneCullMode.Back,
            frontFace: SceneFaceWinding.Clockwise);
        index = Materials.Count;
        Materials.Add(SceneMaterial.FromSource(name, surface, raster, image < 0 ? null : """{"neutralPacketColor":128}"""));
        _materialIndices.Add(key, index);
        return index;
    }
}
