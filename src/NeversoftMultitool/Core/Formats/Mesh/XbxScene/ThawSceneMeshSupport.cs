using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

internal static class ThawSceneMeshSupport
{
    private const int SMeshHeaderSize = 224;
    private const int TexCoordSize = 8;

    public static XbxMaterial ReadMaterial(BinaryReader r)
    {
        var checksum = r.ReadUInt32();
        var nameChecksum = r.ReadUInt32();
        var numPasses = Math.Clamp(r.ReadInt32(), 0, ThawSceneFile.MaxPasses);

        r.ReadByte();
        var doubleSided = r.ReadByte() > 0;
        r.ReadUInt16();

        var opacityCutoff = r.ReadByte();
        r.ReadByte();
        var useOpacityCutoff = r.ReadUInt16() > 0;

        r.BaseStream.Position += 24;
        var drawOrder = r.ReadSingle();

        var passFlags = ReadUInt32Array(r, ThawSceneFile.MaxPasses);
        var passChecksums = ReadUInt32Array(r, ThawSceneFile.MaxPasses);
        var passColors = new Vector3[ThawSceneFile.MaxPasses];
        // The 4th colour component mirrors the engine's m_color[pass][3]
        // (= fixed_alpha/128 in THUG material.cpp:671). Preserve it as
        // XbxPass.ColorW so *_FIXED blend decoding can compare both sources.
        var passColorWs = new float[ThawSceneFile.MaxPasses];
        for (var i = 0; i < ThawSceneFile.MaxPasses; i++)
        {
            passColors[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            passColorWs[i] = r.ReadSingle();
        }

        var passBlendModes = new uint[ThawSceneFile.MaxPasses];
        var passBlendModeExtras = new short[ThawSceneFile.MaxPasses];
        for (var i = 0; i < ThawSceneFile.MaxPasses; i++)
        {
            passBlendModes[i] = r.ReadUInt16();
            passBlendModeExtras[i] = r.ReadInt16();
        }

        var passAddressing = ReadUInt32Array(r, ThawSceneFile.MaxPasses);
        r.BaseStream.Position += ThawSceneFile.MaxPasses * 8;
        r.BaseStream.Position += ThawSceneFile.MaxPasses * 4;
        r.BaseStream.Position += ThawSceneFile.MaxPasses * 4;
        r.BaseStream.Position += 16;

        r.ReadInt32();
        r.ReadInt32();
        r.ReadInt32();
        r.ReadInt32();

        r.BaseStream.Position += 16;

        var passes = new XbxPass[numPasses];
        for (var p = 0; p < numPasses; p++)
        {
            passes[p] = new XbxPass
            {
                TextureChecksum = passChecksums[p],
                Flags = passFlags[p],
                HasColor = true,
                Color = passColors[p],
                BlendMode = passBlendModes[p],
                // ColorW IS the fix scalar (m_color[3] = fixed_alpha/128,
                // material.cpp:671) — survey-confirmed: nonzero for every
                // *_FIXED-mode pass in the THAW PC corpus, ~zero elsewhere.
                FixedAlpha = (uint)Math.Clamp(MathF.Round(passColorWs[p] * 128f), 0f, 255f),
                UAddressing = XbxPass.AddressMode(passAddressing[p] & 0xFFFF),
                VAddressing = XbxPass.AddressMode((passAddressing[p] >> 16) & 0xFFFF),
                ColorW = passColorWs[p],
                BlendModeExtra = passBlendModeExtras[p]
            };
        }

        return new XbxMaterial
        {
            Checksum = checksum,
            NameChecksum = nameChecksum,
            NumPasses = numPasses,
            AlphaCutoff = useOpacityCutoff ? opacityCutoff : 0,
            Sorted = MathF.Abs(drawOrder) > float.Epsilon,
            DrawOrder = drawOrder,
            SingleSided = !doubleSided,
            NoBfc = false,
            ZBias = 0,
            Grassify = false,
            Passes = passes
        };
    }

    public static XbxMesh ReadSMesh(
        BinaryReader r, int headerOffset, int offScene, int sectorFlags, XbxMaterial[] materials)
    {
        if (!CanRead(r, headerOffset, SMeshHeaderSize))
        {
            return new XbxMesh
            {
                Vertices = [],
                FaceIndices = [],
                IsPreTriangulated = true
            };
        }

        r.BaseStream.Position = headerOffset;

        var meshFlags = r.ReadUInt32();
        var spherePos = ReadVec3(r);
        var sphereRadius = r.ReadSingle();
        var materialChecksum = r.ReadUInt32();
        var vertexStride = r.ReadByte();
        r.BaseStream.Position += 3;
        r.BaseStream.Position += 4;
        r.BaseStream.Position += 2;
        r.BaseStream.Position += 2;
        r.BaseStream.Position += 2;
        var vertexCount = r.ReadUInt16();

        var faceCount0 = r.ReadInt32();
        if (faceCount0 < 0)
        {
            throw new InvalidDataException($"THAW mesh face count {faceCount0} is invalid");
        }

        r.BaseStream.Position += 12;
        r.BaseStream.Position += 8;
        r.BaseStream.Position += 16;
        r.BaseStream.Position += 12;

        var faceOffset0Raw = r.ReadInt32();
        r.BaseStream.Position += 28;
        var vertexOffsetRaw = r.ReadInt32();

        var passCount = GetPassCount(materials, materialChecksum);
        var isBillboard = (sectorFlags & ThawSceneFile.SecflagBillboard) != 0;

        ushort[] faceIndices = [];
        if (faceCount0 > 0 && faceOffset0Raw > 0)
        {
            var faceOffset = offScene + faceOffset0Raw;
            var faceBytes = 4L + faceCount0 * 2L;
            if (CanRead(r, faceOffset, faceBytes))
            {
                r.BaseStream.Position = faceOffset;
                r.ReadInt32();
                var rawIndices = new ushort[faceCount0];
                for (var i = 0; i < faceCount0; i++)
                {
                    rawIndices[i] = r.ReadUInt16();
                }

                faceIndices = TriangulateStrips(rawIndices, isBillboard);
            }
        }

        XbxVertex[] vertices = [];
        Vector2[][] extraTexCoords = [];
        if (vertexCount > 0 && vertexOffsetRaw > 0 && vertexStride > 0)
        {
            var vertexOffset = offScene + vertexOffsetRaw;
            var vertexBytes = (long)vertexCount * vertexStride;
            var bareStride = GetMinimumVertexStride(sectorFlags, 0);

            // Coordinates are stored up to the last layer that is not a reflection, so chrome has none.
            var hasCoordinates = passCount > 0 && vertexStride != bareStride;
            if (vertexStride >= GetMinimumVertexStride(sectorFlags, hasCoordinates ? passCount : 0) && CanRead(r, vertexOffset, vertexBytes))
            {
                r.BaseStream.Position = vertexOffset;
                (vertices, extraTexCoords) = ReadVertexBuffer(r, sectorFlags, vertexCount, vertexStride, hasCoordinates ? passCount : 0);
                if (!hasCoordinates && Array.Find(materials, material => material.Checksum == materialChecksum) is { Passes: [var first, ..] } &&
                    (first.Flags & XbxMaterialFlags.Environment) != 0)
                {
                    for (var i = 0; i < vertices.Length; i++)
                    {
                        var place = StillReflection.At(vertices[i].Normal, new Vector2(.5f));
                        vertices[i].TexCoord = place with { Y = 1f - place.Y };
                    }
                }
            }
        }

        return new XbxMesh
        {
            BsphereCenter = spherePos,
            BsphereRadius = sphereRadius,
            MeshFlags = meshFlags,
            MaterialChecksum = materialChecksum,
            Vertices = vertices,
            ExtraTexCoords = extraTexCoords,
            FaceIndices = faceIndices,
            IsPreTriangulated = true
        };
    }

    private static bool CanRead(BinaryReader r, long offset, long byteCount)
    {
        var length = r.BaseStream.Length;
        return offset >= 0 && byteCount >= 0 && offset <= length && byteCount <= length - offset;
    }

    private static int GetMinimumVertexStride(int sectorFlags, int passCount)
    {
        var isSkinned = (sectorFlags & ThawSceneFile.SecflagHasWeights) != 0;
        var hasNormals = (sectorFlags & ThawSceneFile.SecflagHasNormals) != 0;
        var hasColors = (sectorFlags & ThawSceneFile.SecflagHasColors) != 0;

        var stride = 12;
        if (isSkinned)
        {
            stride += 12;
            if (hasNormals)
            {
                stride += 4;
            }
        }
        else if (hasNormals)
        {
            stride += 12;
        }

        if (hasColors)
        {
            stride += 4;
        }

        if (passCount > 0)
        {
            stride += 8;
        }

        return stride;
    }

    private static ushort[] TriangulateStrips(ushort[] rawIndices, bool billboard)
    {
        var triangles = new List<ushort>();
        var stripStart = 0;

        for (var i = 0; i <= rawIndices.Length; i++)
        {
            if (i == rawIndices.Length || rawIndices[i] == 0x7FFF)
            {
                TriangulateOneStrip(rawIndices, stripStart, i, triangles, billboard);
                stripStart = i + 1;
            }
        }

        return triangles.ToArray();
    }

    private static void TriangulateOneStrip(
        ushort[] indices, int start, int end, List<ushort> output, bool billboard)
    {
        var len = end - start;
        for (var f = 2; f < len; f++)
        {
            ushort i0;
            ushort i1;
            ushort i2;
            if (f % 2 == 0)
            {
                i0 = indices[start + f - 2];
                i1 = indices[start + f - 1];
                i2 = indices[start + f];
            }
            else
            {
                i0 = indices[start + f - 2];
                i1 = indices[start + f];
                i2 = indices[start + f - 1];
            }

            if (i0 == i1 || i1 == i2 || i0 == i2)
            {
                continue;
            }

            if (billboard)
            {
                output.Add(i2);
                output.Add(i1);
                output.Add(i0);
            }
            else
            {
                output.Add(i0);
                output.Add(i1);
                output.Add(i2);
            }
        }
    }

    private static (XbxVertex[] Vertices, Vector2[][] ExtraTexCoords) ReadVertexBuffer(
        BinaryReader r, int sectorFlags, int vertexCount, int vertexStride, int passCount)
    {
        var vertices = new XbxVertex[vertexCount];
        Vector2[][] extraTexCoords = [];
        var isSkinned = (sectorFlags & ThawSceneFile.SecflagHasWeights) != 0;
        var hasNormals = (sectorFlags & ThawSceneFile.SecflagHasNormals) != 0;
        var hasColors = (sectorFlags & ThawSceneFile.SecflagHasColors) != 0;
        var isBillboard = (sectorFlags & ThawSceneFile.SecflagBillboard) != 0;

        for (var i = 0; i < vertexCount; i++)
        {
            var vertStart = r.BaseStream.Position;
            var vertex = new XbxVertex();

            if (isSkinned)
            {
                vertex.Position = ReadVec3(r);
                XbxSkinVertexCodec.ReadSkinningData(r, ref vertex);

                if (hasNormals)
                {
                    vertex.Normal = UnpackNormal(r.ReadUInt32());
                    vertex.HasNormal = true;
                }
            }
            else
            {
                var position = ReadVec3(r);
                var normal = Vector3.Zero;

                if (hasNormals)
                {
                    normal = ReadVec3(r);
                    vertex.HasNormal = true;
                }

                if (isBillboard)
                {
                    position += normal;
                    normal = Vector3.UnitZ;
                    vertex.HasNormal = true;
                }

                vertex.Position = position;
                vertex.Normal = normal;
            }

            if (hasColors)
            {
                var blue = r.ReadByte();
                var green = r.ReadByte();
                var red = r.ReadByte();
                var alpha = r.ReadByte();
                vertex.Color = new Vector4(red / 128f, green / 128f, blue / 128f, alpha / 128f);
                vertex.HasColor = true;
            }

            if (passCount > 0)
            {
                var u = r.ReadSingle();
                var v = r.ReadSingle();
                vertex.TexCoord = new Vector2(u, 1.0f - v);
                if (i == 0)
                {
                    var stored = (vertStart + vertexStride - r.BaseStream.Position) / TexCoordSize;
                    extraTexCoords = [.. Enumerable.Range(1, passCount).Take((int)Math.Clamp(stored, 0, passCount - 1))
                        .Select(_ => new Vector2[vertexCount])];
                }

                foreach (var set in extraTexCoords)
                {
                    set[i] = new Vector2(r.ReadSingle(), 1.0f - r.ReadSingle());
                }
            }

            vertices[i] = vertex;
            r.BaseStream.Position = vertStart + vertexStride;
        }

        return (vertices, extraTexCoords);
    }

    private static Vector3 UnpackNormal(uint packed)
    {
        var ix = (int)(packed & 0x7FF);
        if ((packed & 0x400) != 0)
        {
            ix -= 0x800;
        }

        var iy = (int)((packed >> 11) & 0x7FF);
        if ((packed & (0x400 << 11)) != 0)
        {
            iy -= 0x800;
        }

        var iz = (int)((packed >> 22) & 0x3FF);
        if ((packed & (0x200 << 22)) != 0)
        {
            iz -= 0x400;
        }

        var nx = ix / 1023f;
        var ny = iy / 1023f;
        var nz = iz / 511f;
        var len = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
        if (len > 0)
        {
            nx /= len;
            ny /= len;
            nz /= len;
        }

        return new Vector3(nx, ny, nz);
    }

    private static int GetPassCount(XbxMaterial[] materials, uint checksum)
    {
        foreach (var material in materials)
        {
            if (material.Checksum == checksum)
            {
                return material.NumPasses;
            }
        }

        return 1;
    }

    private static Vector3 ReadVec3(BinaryReader r)
    {
        return new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
    }

    private static uint[] ReadUInt32Array(BinaryReader r, int count)
    {
        var values = new uint[count];
        for (var i = 0; i < count; i++)
        {
            values[i] = r.ReadUInt32();
        }

        return values;
    }
}
