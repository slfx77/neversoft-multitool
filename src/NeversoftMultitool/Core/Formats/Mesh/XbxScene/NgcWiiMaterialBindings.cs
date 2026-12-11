// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Verified material programs indexed by their record within one Wii scene.</summary>
internal sealed class NgcWiiMaterialBindings
{
    internal Dictionary<int, NgcWiiSeparateAlpha> Coverage { get; } = [];
    internal Dictionary<int, NgcWiiOverlay> Overlays { get; } = [];
    internal Dictionary<int, NgcWiiFourLayer> FourLayers { get; } = [];
    internal Dictionary<int, NgcWiiIndirectMaterial> Indirect { get; } = [];

    internal IEnumerable<uint> SeparateTextureOrdinals => Coverage.Values.Select(binding => binding.TextureOrdinal)
        .Concat(Overlays.Values.Where(binding => binding.UsesSeparateOverlayAlpha).Select(binding => binding.OverlayOrdinal))
        .Concat(FourLayers.Values.SelectMany(binding => binding.Layers).Where(layer => layer.UsesSeparateGreen)
            .Select(layer => layer.TextureOrdinal));

    internal static NgcWiiMaterialBindings? ReadScene(ReadOnlySpan<byte> scene, int materialStart,
        int blendCount, int materialCount, int passStart, int passCount)
    {
        const int headerSize = 64;
        const int blendEntrySize = 8;
        const int textureEntrySize = 40;
        const int passRecordSize = 44;
        var textureDirectory = headerSize + blendCount * blendEntrySize;
        var listsStart = (textureDirectory + materialCount * textureEntrySize + 31) & ~31;
        var blendOffsets = ReadOffsets(scene, headerSize, blendCount, blendEntrySize, listsStart);
        var textureOffsets = ReadOffsets(scene, textureDirectory, materialCount, textureEntrySize, blendOffsets[^1]);
        var wibbles = scene[(materialStart + materialCount * NgcMaterialLayout.MaterialRecordSize)..passStart];
        NgcWiiMaterialBindings? result = null;
        for (var i = 0; i < materialCount; i++)
        {
            var material = scene[(materialStart + i * NgcMaterialLayout.MaterialRecordSize)..];
            var numPasses = material[4];
            var passIndex = BinaryPrimitives.ReadUInt16BigEndian(material[12..]);
            var textureIndex = BinaryPrimitives.ReadUInt16BigEndian(material[14..]);
            var blendIndex = BinaryPrimitives.ReadUInt16BigEndian(material[28..]);
            if (numPasses is not (1 or 2 or 4) || passIndex + numPasses > passCount ||
                textureIndex >= materialCount || blendIndex >= blendCount)
            {
                continue;
            }

            var entry = scene.Slice(textureDirectory + textureIndex * textureEntrySize, textureEntrySize);
            var program = scene[blendOffsets[blendIndex]..blendOffsets[blendIndex + 1]];
            var textures = scene[textureOffsets[textureIndex]..textureOffsets[textureIndex + 1]];
            var passOffset = passStart + passIndex * passRecordSize;
            if (numPasses == 4)
            {
                if (NgcWiiFourLayer.TryRead(material, entry, program, textures,
                        scene.Slice(passOffset, numPasses * passRecordSize), wibbles, out var fourLayer))
                {
                    (result ??= new NgcWiiMaterialBindings()).FourLayers.Add(i, fourLayer);
                }
                continue;
            }

            var pass = scene[passOffset..];
            // Patch offsets are relative to their owning texture list. The odd bit selects a separate chain.
            if (numPasses == 1 && BinaryPrimitives.ReadUInt16BigEndian(entry[24..]) == 0x28)
            {
                if (NgcWiiIndirectMaterial.TryRead(material, entry, program, textures, pass[..passRecordSize],
                        out var indirect))
                {
                    (result ??= new NgcWiiMaterialBindings()).Indirect.Add(i, indirect);
                }
                continue;
            }

            if (BinaryPrimitives.ReadUInt16BigEndian(entry[8..]) != 0 || entry[20..].ContainsAnyExcept((byte)0xFF))
            {
                continue;
            }

            var ordinal = BinaryPrimitives.ReadUInt32BigEndian(pass);
            if (ordinal == uint.MaxValue)
            {
                continue;
            }

            if (numPasses == 1 && BinaryPrimitives.ReadUInt16BigEndian(entry[16..]) == 41 &&
                !entry[10..16].ContainsAnyExcept((byte)0xFF) && !entry[18..20].ContainsAnyExcept((byte)0xFF) &&
                NgcWiiSeparateAlpha.TryRead(program, textures, ordinal + 1, out var alpha))
            {
                (result ??= new NgcWiiMaterialBindings()).Coverage.Add(i, alpha);
            }
            else if (numPasses == 2 && TryReadOverlaySlots(entry, out var usesSeparateOverlayAlpha))
            {
                var overlayPass = pass[passRecordSize..];
                var overlayOrdinal = BinaryPrimitives.ReadUInt32BigEndian(overlayPass);
                // These original pass flags select static base/overlay inputs. Other flags can replace matrices or inputs at draw time.
                if (ordinal != overlayOrdinal && overlayOrdinal != uint.MaxValue &&
                    BinaryPrimitives.ReadUInt16BigEndian(material[6..]) == 0x0400 &&
                    BinaryPrimitives.ReadUInt32BigEndian(material[8..]) == 0 &&
                    BinaryPrimitives.ReadUInt32BigEndian(pass[4..]) == 0x00810080 &&
                    BinaryPrimitives.ReadUInt32BigEndian(overlayPass[4..]) == 0x00010580 &&
                    NgcWiiOverlay.TryRead(program, textures, ordinal + 1, overlayOrdinal + 1, usesSeparateOverlayAlpha,
                        out var overlay))
                {
                    (result ??= new NgcWiiMaterialBindings()).Overlays.Add(i, overlay);
                }
            }
        }

        return result;
    }

    private static bool TryReadOverlaySlots(ReadOnlySpan<byte> entry, out bool usesSeparateOverlayAlpha)
    {
        var overlayColor = BinaryPrimitives.ReadUInt16BigEndian(entry[10..]);
        var baseAlpha = BinaryPrimitives.ReadUInt16BigEndian(entry[16..]);
        var overlayAlpha = BinaryPrimitives.ReadUInt16BigEndian(entry[18..]);
        usesSeparateOverlayAlpha = overlayColor == 0x28 && baseAlpha == 0xFFFF && overlayAlpha == 0x51;
        var usesSeparateBaseAlpha = overlayColor == 0x46 && baseAlpha == 0x29 && overlayAlpha == 0xFFFF;
        return (usesSeparateOverlayAlpha || usesSeparateBaseAlpha) && !entry[12..16].ContainsAnyExcept((byte)0xFF);
    }

    private static int[] ReadOffsets(ReadOnlySpan<byte> data, int directory, int count, int stride, int first)
    {
        // NgcMaterialLayout has already validated these bounded lists against the owning scene.
        var offsets = new int[count + 1];
        offsets[0] = first;
        for (var i = 0; i < count; i++)
        {
            offsets[i + 1] = checked(offsets[i] + (int)BinaryPrimitives.ReadUInt32BigEndian(data[(directory + i * stride)..]));
        }

        return offsets;
    }
}
