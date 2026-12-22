// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

internal static class Thps4PcSceneMaterials
{
    internal static XbxMaterial Read(Thps4PcSceneReader reader, int materialIndex)
    {
        var checksum = reader.ReadUInt32($"material {materialIndex} checksum");
        var passCountRaw = reader.ReadUInt32($"material {materialIndex} pass count");
        if (passCountRaw is 0 or > Thps4PcDatSceneFile.MaxPasses)
        {
            throw new InvalidDataException(
                $"THPS4 PC scene material {materialIndex} has invalid pass count {passCountRaw}");
        }

        var alphaCutoffRaw = reader.ReadUInt32($"material {materialIndex} alpha cutoff");
        if (alphaCutoffRaw > byte.MaxValue)
        {
            throw new InvalidDataException(
                $"THPS4 PC scene material {materialIndex} has invalid alpha cutoff {alphaCutoffRaw}");
        }

        var sorted = reader.ReadBoolean($"material {materialIndex} sorted flag");
        var drawOrder = reader.ReadFiniteSingle($"material {materialIndex} draw order");
        var singleSided = reader.ReadBoolean($"material {materialIndex} single-sided flag");
        var grassify = reader.ReadBoolean($"material {materialIndex} grass flag");

        var grassHeight = 0f;
        var grassLayers = 0;
        if (grassify)
        {
            grassHeight = reader.ReadFiniteSingle($"material {materialIndex} grass height");
            grassLayers = reader.ReadInt32($"material {materialIndex} grass layer count");
            if (grassLayers <= 0)
            {
                throw new InvalidDataException(
                    $"THPS4 PC scene material {materialIndex} has invalid grass layer count {grassLayers}");
            }
        }

        var passCount = (int)passCountRaw;
        var passes = new XbxPass[passCount];
        for (var pass = 0; pass < passes.Length; pass++)
        {
            passes[pass] = ReadPass(reader, materialIndex, pass);
        }

        return new XbxMaterial
        {
            Checksum = checksum,
            // THPS4 serializes one material identity rather than the later
            // checksum/name-checksum pair.
            NameChecksum = checksum,
            NumPasses = passCount,
            AlphaCutoff = (int)alphaCutoffRaw,
            HasNoAlphaTest = alphaCutoffRaw == 0,
            Sorted = sorted,
            DrawOrder = drawOrder,
            SingleSided = singleSided,
            NoBfc = !singleSided,
            ZBias = 0,
            Grassify = grassify,
            GrassHeight = grassHeight,
            GrassLayers = grassLayers,
            Passes = passes
        };
    }

    private static XbxPass ReadPass(Thps4PcSceneReader reader, int materialIndex, int passIndex)
    {
        var label = $"material {materialIndex} pass {passIndex}";
        var textureChecksum = reader.ReadUInt32($"{label} texture checksum");
        var flags = reader.ReadUInt32($"{label} flags");
        var hasColor = reader.ReadBoolean($"{label} color flag");
        var color = reader.ReadVector3($"{label} color");
        var blendMode = reader.ReadUInt32($"{label} blend mode");
        var fixedAlpha = reader.ReadUInt32($"{label} fixed alpha");
        var uAddressing = reader.ReadUInt32($"{label} U addressing");
        var vAddressing = reader.ReadUInt32($"{label} V addressing");
        var filteringMode = reader.ReadUInt32($"{label} filtering mode");

        // THPS4 carries ambient, diffuse and specular RGB triples per pass.
        // The portable scene material does not expose those lighting terms,
        // but every component is still structurally validated.
        for (var component = 0; component < 9; component++)
        {
            reader.ReadFiniteSingle($"{label} lighting component {component}");
        }

        if ((flags & XbxMaterialFlags.UvWibble) != 0)
        {
            for (var component = 0; component < 8; component++)
            {
                reader.ReadFiniteSingle($"{label} UV-wibble component {component}");
            }
        }

        if (passIndex == 0 && (flags & XbxMaterialFlags.VcWibble) != 0)
        {
            var sequenceCount = reader.ReadCount(
                $"{label} VC-wibble sequence count", 8);
            for (var sequence = 0; sequence < sequenceCount; sequence++)
            {
                var keyCount = reader.ReadCount(
                    $"{label} VC-wibble sequence {sequence} key count",
                    8,
                    4);
                reader.ReadInt32($"{label} VC-wibble sequence {sequence} phase");
                reader.Skip((long)keyCount * 8, $"{label} VC-wibble sequence {sequence} keys");
            }
        }

        if ((flags & XbxMaterialFlags.PassTextureAnimates) != 0)
        {
            var keyCount = reader.ReadCount(
                $"{label} animated-texture key count", 8, 12);
            reader.ReadInt32($"{label} animated-texture period");
            reader.ReadInt32($"{label} animated-texture iterations");
            reader.ReadInt32($"{label} animated-texture phase");
            reader.Skip((long)keyCount * 8, $"{label} animated-texture keys");
        }

        reader.ReadUInt32($"{label} mip MMAG");
        reader.ReadUInt32($"{label} mip MMIN");
        reader.ReadFiniteSingle($"{label} mip K");
        reader.ReadFiniteSingle($"{label} mip L");

        return new XbxPass
        {
            TextureChecksum = textureChecksum,
            Flags = flags,
            HasColor = hasColor,
            Color = color,
            BlendMode = blendMode,
            FixedAlpha = fixedAlpha,
            UAddressing = XbxPass.AddressMode(uAddressing),
            VAddressing = XbxPass.AddressMode(vAddressing),
            FilteringMode = filteringMode
        };
    }
}
