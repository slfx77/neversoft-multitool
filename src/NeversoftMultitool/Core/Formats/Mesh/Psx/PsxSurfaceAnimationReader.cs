using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     Applies a deterministic static state of the PSX-era renderer's tagged
///     texture-wibble (tag 6) and colour-pulse (tag 7) tables. The binary
///     contracts and runtime interpolation are decompilation-verified in
///     <c>docs/wibbly_texture_animation.md</c> in the THPS2 matching project.
///     Colour pulses evaluate the serialized playhead and accumulator as the
///     authored pre-tick state — some assets deliberately start partway
///     through a key interval (fire that would be black at key zero).
///     Every parse bakes that state into the palette. The game ticks only the
///     regions its routines are passed (<c>PsxSurfaceEffectRegions</c>, read
///     from all sixteen PS1 executables on 2026-12-07): M3d_RenderSetup passes
///     both environment regions and the object region to the pulse routine in
///     every build, and the items region too except in Apocalypse and THPS1
///     (THPS2 proto 0x80095740-70; Spider-Man final 0x80076228-58); Spider-Man
///     passes some named effect objects from its frame routine. Which file is
///     in which region is read only in part: the items file by its spooled
///     name, and in THPS2 final, THPS3 and THPS4 the object region as the
///     "&lt;level&gt;_O" file the level script names (trigger command 0x8E),
///     after the items load has set it to 255, on which both routines return
///     there. That <c>_g.psx</c> fills an environment region and <c>_o.psx</c>
///     the object region elsewhere is inferred from the names. A file the game
///     never ticks shows its stored colour table, which the bake replaces, so
///     the native packet route refuses to animate a file whose region it does
///     not take to tick. The
///     2026-07-22 raw-palette rule for banks mis-attributed the l1a1 "?"'s
///     in-game dark blue to the bank copy; that colour is the ITEMS-region
///     copy's own staggered-blue pulse, and the bank duplicate never reaches
///     output (POWERUP suppression + items substitution). Fire/star bank art
///     serializes BLACK with the pulse as its only colour source (corrected
///     2026-07-29). Pulse metadata is parsed either way. The baked colour is
///     the engine's integer GTE result (<see cref="PsxColourPulseEvaluator" />).
///     Texture-wibble records keep the item's two zero-amplitude bytes as
///     stored and the largest amplitude nibble of each axis over all of the
///     item's faces. Whether the engine switches a sine off at load depends on
///     the game's executable, not on the file version, so the reader does not
///     decide it: <see cref="PsxTextureWibble.ZeroAmplitudes" /> does, with the
///     gate of the import's <see cref="PsxEngineProfile" />.
/// </summary>
internal static class PsxSurfaceAnimationReader
{
    private const uint StopTag = uint.MaxValue;
    private const uint TextureWibbleTag = 6;
    private const uint ColourPulseTag = 7;
    private const int ObjectTableOffset = 12;
    private const int ObjectRecordSize = 36;
    private const int WibbleHeaderSize = 16;
    private const int WibbleFaceSize = 16;
    private const int WibbleCornerCount = 4;

    internal static PsxSurfaceAnimationResult ApplyStaticFrame(
        BinaryReader reader,
        ushort version,
        IReadOnlyList<PsxMeshObject> objects,
        IReadOnlyList<PsxMesh> meshes,
        Vector4[]? sourcePalette,
        bool bakeColourPulses)
    {
        var palette = sourcePalette;
        var pulses = new List<PsxColourPulse>();
        var stream = reader.BaseStream;
        var savedPosition = stream.Position;
        try
        {
            if (!stream.CanSeek || stream.Length < 8)
            {
                return new PsxSurfaceAnimationResult(palette, pulses);
            }

            stream.Seek(4, SeekOrigin.Begin);
            var metaTop = reader.ReadUInt32();
            if (metaTop < 8 || metaTop + 4L > stream.Length)
            {
                return new PsxSurfaceAnimationResult(palette, pulses);
            }

            stream.Seek(metaTop, SeekOrigin.Begin);
            for (var chunkCount = 0; chunkCount < 256 && stream.Position + 4 <= stream.Length; chunkCount++)
            {
                var tag = reader.ReadUInt32();
                if (tag == StopTag)
                {
                    break;
                }

                if (stream.Position + 4 > stream.Length)
                {
                    break;
                }

                var length = reader.ReadUInt32();
                var chunkStart = stream.Position;
                var chunkEnd = chunkStart + length;
                if (chunkEnd < chunkStart || chunkEnd > stream.Length)
                {
                    break;
                }

                switch (tag)
                {
                    case TextureWibbleTag:
                        ApplyTextureWibbles(reader, chunkEnd, version, objects, meshes);
                        break;
                    case ColourPulseTag when palette is { Length: > 0 }:
                        if (bakeColourPulses)
                        {
                            palette = (Vector4[])palette.Clone();
                        }

                        ReadColourPulses(
                            reader,
                            chunkEnd,
                            bakeColourPulses ? palette : null,
                            pulses);
                        break;
                }

                stream.Seek(chunkEnd, SeekOrigin.Begin);
            }
        }
        catch (EndOfStreamException)
        {
            // Malformed optional animation metadata must not invalidate the
            // otherwise usable static mesh.
        }
        finally
        {
            if (stream.CanSeek)
            {
                stream.Seek(savedPosition, SeekOrigin.Begin);
            }
        }

        return new PsxSurfaceAnimationResult(palette, pulses);
    }

    private static void ApplyTextureWibbles(
        BinaryReader reader,
        long chunkEnd,
        ushort version,
        IReadOnlyList<PsxMeshObject> objects,
        IReadOnlyList<PsxMesh> meshes)
    {
        var stream = reader.BaseStream;
        while (stream.Position + WibbleHeaderSize <= chunkEnd)
        {
            var itemOffset = reader.ReadUInt32();
            if (itemOffset == 0)
            {
                break;
            }

            var uVelocity = reader.ReadInt16();
            var vVelocity = reader.ReadInt16();
            var frequency = reader.ReadInt32();
            var faceCount = reader.ReadUInt16();

            // ZeroUAmplitudes/ZeroVAmplitudes as stored (0 in every shipped
            // file). An executable with a load-time gate overwrites them
            // (PsxTextureWibble.ZeroAmplitudes).
            var storedZeroU = reader.ReadByte() != 0;
            var storedZeroV = reader.ReadByte() != 0;
            var faceDataStart = stream.Position;
            var faceDataEnd = faceDataStart + (long)faceCount * WibbleFaceSize;
            if (faceDataEnd > chunkEnd)
            {
                break;
            }

            // Every raw face of the item counts toward its largest amplitudes,
            // including faces the geometry reader set aside: the engine's
            // load-time routine walks the item's own face records.
            var faces = new PsxTextureWibbleVertex[faceCount][];
            var largestU = 0;
            var largestV = 0;
            for (var rawFaceIndex = 0; rawFaceIndex < faceCount; rawFaceIndex++)
            {
                var vertices = new PsxTextureWibbleVertex[WibbleCornerCount];
                for (var slot = 0; slot < vertices.Length; slot++)
                {
                    vertices[slot] = new PsxTextureWibbleVertex(
                        reader.ReadByte(),
                        reader.ReadByte(),
                        reader.ReadByte(),
                        reader.ReadByte());
                    largestU = Math.Max(largestU, vertices[slot].UAmplitudePhase >> 4);
                    largestV = Math.Max(largestV, vertices[slot].VAmplitudePhase >> 4);
                }

                faces[rawFaceIndex] = vertices;
            }

            var objectIndex = ResolveObjectIndex(itemOffset, objects.Count);
            PsxMesh? mesh = null;
            if (objectIndex >= 0)
            {
                var meshIndex = objects[objectIndex].MeshIndex;
                if (meshIndex < meshes.Count)
                {
                    mesh = meshes[meshIndex];
                }
            }

            for (var rawFaceIndex = 0; rawFaceIndex < faceCount; rawFaceIndex++)
            {
                if (mesh == null || rawFaceIndex >= mesh.FaceReadInfos.Count)
                {
                    continue;
                }

                var acceptedFaceIndex = mesh.FaceReadInfos[rawFaceIndex].AcceptedFaceIndex;
                if (acceptedFaceIndex is not { } faceIndex || faceIndex >= mesh.Faces.Count)
                {
                    continue;
                }

                mesh.Faces[faceIndex].ApplyTextureWibble(new PsxTextureWibble
                {
                    UVelocity = uVelocity,
                    VVelocity = vVelocity,
                    Frequency = frequency,
                    StoredZeroUAmplitudes = storedZeroU,
                    StoredZeroVAmplitudes = storedZeroV,
                    LargestUAmplitude = (byte)largestU,
                    LargestVAmplitude = (byte)largestV,
                    Vertices = faces[rawFaceIndex],
                    // Spider-Man PC's v6 path ignores the two legacy base-UV
                    // bytes in each wibble vertex and starts from the face's
                    // widened u16/i16 coordinates instead. The shipped PC
                    // executable does this at 0x0047619F-0x00476204. Port
                    // assets use zero placeholders or redundant byte-range
                    // copies there, never values that differ from face UVs.
                    UsesFaceTextureCoordinates = version == 0x06
                });
            }

            stream.Seek(faceDataEnd, SeekOrigin.Begin);
        }
    }

    private static void ReadColourPulses(
        BinaryReader reader,
        long chunkEnd,
        Vector4[]? paletteToBake,
        List<PsxColourPulse> pulses)
    {
        var stream = reader.BaseStream;
        while (stream.Position + 4 <= chunkEnd)
        {
            var colourIndex = reader.ReadByte();
            var keyCount = reader.ReadByte();
            var initialKeyIndex = reader.ReadByte();
            var initialTimeAccumulator = reader.ReadByte();
            var keysEnd = stream.Position + (long)keyCount * 4;
            if (keyCount == 0 || keysEnd > chunkEnd)
            {
                break;
            }

            var keys = new PsxColourPulseKey[keyCount];
            for (var keyIndex = 0; keyIndex < keys.Length; keyIndex++)
            {
                keys[keyIndex] = new PsxColourPulseKey(
                    reader.ReadByte(),
                    reader.ReadByte(),
                    reader.ReadByte(),
                    reader.ReadByte());
            }

            pulses.Add(new PsxColourPulse
            {
                ColourIndex = colourIndex,
                InitialKeyIndex = initialKeyIndex,
                InitialTimeAccumulator = initialTimeAccumulator,
                Keys = keys
            });

            if (paletteToBake == null || colourIndex >= paletteToBake.Length)
            {
                continue;
            }

            // The serialized pre-tick playhead, evaluated with the engine's
            // walk and integer GTE rounding: the byte the game writes into
            // pColourTable.
            var initial = PsxColourPulseEvaluator.Evaluate(keys, initialKeyIndex, initialTimeAccumulator);
            paletteToBake[colourIndex] = new Vector4(
                initial.X / 255f,
                initial.Y / 255f,
                initial.Z / 255f,
                1f);
        }
    }

    private static int ResolveObjectIndex(uint itemOffset, int objectCount)
    {
        if (itemOffset < ObjectTableOffset)
        {
            return -1;
        }

        var relative = itemOffset - ObjectTableOffset;
        if (relative % ObjectRecordSize != 0)
        {
            return -1;
        }

        var objectIndex = (int)(relative / ObjectRecordSize);
        return objectIndex < objectCount ? objectIndex : -1;
    }
}
