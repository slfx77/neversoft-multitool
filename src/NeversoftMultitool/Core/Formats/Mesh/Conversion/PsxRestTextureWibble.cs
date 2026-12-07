// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The texture coordinates a PlayStation character's wibbled faces show at clock zero, the picture at rest.</summary>
/// <remarks>
///     <para>
///         M3d_PreprocessWibblyTextures rewrites the whole-texel UVs of every wibbled face each frame from the absolute
///         vblank clock. At clock zero the scroll and the base phase are zero, so a corner moves only by its amplitude
///         row's sample at its own phase, and only when the record's zero flag is clear. That flag is the one the
///         game's executable runs the item with (<see cref="PsxTextureWibble.ZeroAmplitudes" /> with the import's
///         <see cref="PsxEngineProfile.WibbleSineGate" />): a build with a load-time gate sets it unless some corner of
///         some face of the item reaches the gate, and without a gate the stored byte stands.
///     </para>
///     <para>
///         The four record corners of a face, the fourth included for a triangle, are then moved together by the
///         texture-window size, at most 16 times, until they agree on texel bit 8, and each keeps its whole texel modulo
///         256. The routine writes raw texel UVs without the texture's video-memory base, so it addresses the texture
///         only on a texture-window face (flag bit 5), whose window Spool_LoadTexturesToVRAM derives from the texture's
///         width and height. The stock scene repeats the texture over those sides, which is the same window.
///     </para>
///     <para>
///         The skinned writer emits each triangle of a face as three corners of its own, so a triangle is matched by its
///         three stored coordinates and wibbles; neighbouring faces moved by different tile counts stay distinct.
///     </para>
/// </remarks>
internal sealed class PsxRestTextureWibble
{
    private const ushort TextureWindowFlag = 0x0020;
    private const int TileShiftLimit = 16;

    /// <summary>The rcossin_tbl sine (4096 is one) at each sixteenth of a turn, the samples a phase selects at clock zero.</summary>
    /// <remarks>Read from the THPS2 prototype and Spider-Man executables; the whole table equals 4096·sin rounded.</remarks>
    private static readonly int[] PhaseSine =
        [0, 1567, 2896, 3784, 4096, 3784, 2896, 1567, 0, -1567, -2896, -3784, -4096, -3784, -2896, -1567];

    private readonly Dictionary<(Corner, Corner, Corner), (Vector2, Vector2, Vector2)> _triangles;

    private PsxRestTextureWibble(Dictionary<(Corner, Corner, Corner), (Vector2, Vector2, Vector2)> triangles)
    {
        _triangles = triangles;
    }

    /// <summary>Evaluates every wibbled face of the drawn meshes at clock zero.</summary>
    /// <param name="document">The parser's output, whose textures give each face's window.</param>
    /// <param name="file">The parsed PlayStation file the document was emitted from.</param>
    /// <param name="notDrawn">Meshes that are not drawn: lower levels of detail and the parts the writer leaves out.</param>
    /// <param name="sineGate">The gate the writer emitted the document with, the import's profile's.</param>
    /// <param name="wibbles">The time-zero coordinates of every wibbled triangle.</param>
    /// <param name="reason">Why the rest picture cannot be given exactly.</param>
    /// <param name="token">Cancels between meshes and faces.</param>
    /// <returns>Whether every wibbled face was evaluated.</returns>
    internal static bool TryCreate(ModelDocument document, PsxMeshFile file, IReadOnlySet<int> notDrawn, int? sineGate,
        [NotNullWhen(true)] out PsxRestTextureWibble? wibbles, out string? reason, CancellationToken token)
    {
        wibbles = null;
        reason = null;
        var triangles = new Dictionary<(Corner, Corner, Corner), (Vector2, Vector2, Vector2)>();
        var uBases = new byte[4];
        var vBases = new byte[4];
        var uWaves = new byte[4];
        var vWaves = new byte[4];
        var uTexels = new int[4];
        var vTexels = new int[4];
        var corners = new Corner[4];
        var atRest = new Vector2[4];
        for (var meshIndex = 0; meshIndex < file.Meshes.Count; meshIndex++)
        {
            token.ThrowIfCancellationRequested();
            if (notDrawn.Contains(meshIndex))
            {
                continue;
            }
            var mesh = file.Meshes[meshIndex];
            var record = mesh.Faces.FirstOrDefault(static face => face.TextureWibble is not null)?.TextureWibble;
            if (record is null)
            {
                continue;
            }
            if (!IsOneRecord(file, meshIndex, mesh, record))
            {
                reason = "A character part moved by more than one texture wibble record requires the original PSX presentation.";
                return false;
            }
            // The record's largest amplitudes already count the faces the reader set aside, as the loader does.
            var (zeroU, zeroV) = record.ZeroAmplitudes(sineGate);
            foreach (var face in mesh.Faces)
            {
                token.ThrowIfCancellationRequested();
                if (face.TextureWibble is not { } wibble)
                {
                    continue;
                }
                if (!face.IsTextured || (face.Flags & TextureWindowFlag) == 0 || wibble.Vertices.Length != 4)
                {
                    reason = "A texture wibble on a face without a texture window addresses video memory outside its texture in the engine.";
                    return false;
                }
                if (!TryWindow(document, face.TextureHash, out var width, out var height))
                {
                    reason = "A wibbled face needs a resolved, repeating texture whose sides are powers of two from 8 to 256 texels.";
                    return false;
                }
                for (var k = 0; k < 4; k++)
                {
                    uBases[k] = wibble.Vertices[k].U;
                    vBases[k] = wibble.Vertices[k].V;
                    uWaves[k] = wibble.Vertices[k].UAmplitudePhase;
                    vWaves[k] = wibble.Vertices[k].VAmplitudePhase;
                }
                EvaluateAxisAtRest(uBases, uWaves, zeroU, TileSize(width), uTexels);
                EvaluateAxisAtRest(vBases, vWaves, zeroV, TileSize(height), vTexels);
                var slots = face.IsQuad ? 4 : 3;
                for (var slot = 0; slot < slots; slot++)
                {
                    // The writer's stored coordinate and wibble for this corner, computed the same way.
                    var stored = face.GetTextureCoordinate(slot);
                    if (ModelTextureWibble.FromFace(file.Version, face, slot, (width, height), sineGate) is not { } emitted)
                    {
                        reason = "A wibbled face corner has no texture wibble.";
                        return false;
                    }
                    corners[slot] = new Corner(
                        PsxGeometryHelpers.ComputePsxTextureUv(file.Version, face, stored.U, stored.V, width, height), emitted);
                    atRest[slot] = PsxGeometryHelpers.ComputePsxTextureUv(file.Version, face, uTexels[slot], vTexels[slot],
                        width, height);
                }
                // The skinned writer's two triangles of a face are slots 0, 2, 1 and 1, 2, 3.
                if (!Register(triangles, corners, atRest, 0, 2, 1) ||
                    (face.IsQuad && !Register(triangles, corners, atRest, 1, 2, 3)))
                {
                    reason = "Two wibbled faces share stored corners whose texels at rest differ.";
                    return false;
                }
            }
        }
        wibbles = new PsxRestTextureWibble(triangles);
        return true;
    }

    /// <summary>Gives each wibbled corner of one emitted primitive its texture coordinate at rest.</summary>
    /// <param name="primitive">An emitted triangle list.</param>
    /// <param name="texCoords">Null when nothing moves; otherwise a coordinate for each wibbled corner and null elsewhere.</param>
    /// <param name="reason">Why a wibbled corner could not be matched to its face.</param>
    /// <param name="token">Cancels between triangle batches.</param>
    /// <returns>Whether every wibbled triangle was matched.</returns>
    internal bool TryResolve(ModelPrimitive primitive, out Vector2?[]? texCoords, out string? reason, CancellationToken token)
    {
        texCoords = null;
        reason = null;
        var vertices = primitive.Vertices;
        var indices = primitive.Indices;
        for (var t = 0; t + 2 < indices.Length; t += 3)
        {
            if ((t & 0x3fff) == 0)
            {
                token.ThrowIfCancellationRequested();
            }
            int a = indices[t], b = indices[t + 1], c = indices[t + 2];
            if ((uint)a >= vertices.Length || (uint)b >= vertices.Length || (uint)c >= vertices.Length)
            {
                reason = "The character has a triangle index outside its corners.";
                return false;
            }
            var wa = vertices[a].TextureWibble;
            var wb = vertices[b].TextureWibble;
            var wc = vertices[c].TextureWibble;
            if (wa is null && wb is null && wc is null)
            {
                continue;
            }
            if (wa is not { } ka || wb is not { } kb || wc is not { } kc || !_triangles.TryGetValue(
                    (new Corner(vertices[a].TexCoord, ka), new Corner(vertices[b].TexCoord, kb),
                        new Corner(vertices[c].TexCoord, kc)), out var uv))
            {
                reason = "A wibbled character triangle does not match an evaluated face.";
                return false;
            }
            texCoords ??= new Vector2?[vertices.Length];
            if (!Assign(texCoords, a, uv.Item1) || !Assign(texCoords, b, uv.Item2) || !Assign(texCoords, c, uv.Item3))
            {
                reason = "A shared wibbled corner has two different texels at rest.";
                return false;
            }
        }
        return true;
    }

    /// <summary>Evaluates one axis of a face's four record corners at clock zero, as M3d_PreprocessWibblyTextures does.</summary>
    /// <param name="bases">The four stored base texels.</param>
    /// <param name="amplitudePhases">The four amplitude (high nibble) and phase (low nibble) bytes.</param>
    /// <param name="zeroAmplitudes">The record's zero flag as the loader sets it.</param>
    /// <param name="tileSize">The texture-window size along this axis in texels; zero when the window does not wrap it.</param>
    /// <param name="texels">Receives the four whole texels, each in 0..255.</param>
    internal static void EvaluateAxisAtRest(ReadOnlySpan<byte> bases, ReadOnlySpan<byte> amplitudePhases,
        bool zeroAmplitudes, int tileSize, Span<int> texels)
    {
        Span<int> fixedPoint = stackalloc int[4];
        for (var k = 0; k < 4; k++)
        {
            var amplitude = amplitudePhases[k] >> 4;
            // WibbleTables row a holds (sine * a) >> 4 in 1/256 texel; at clock zero the phase alone picks the sample.
            var wave = zeroAmplitudes ? 0 : (PhaseSine[amplitudePhases[k] & 0x0F] * amplitude) >> 4;
            fixedPoint[k] = (bases[k] << 8) + wave;
        }
        var tile = tileSize << 8;
        for (var count = 0; count < TileShiftLimit && Straddles(fixedPoint); count++)
        {
            for (var k = 0; k < 4; k++)
            {
                fixedPoint[k] += tile;
            }
        }
        for (var k = 0; k < 4; k++)
        {
            texels[k] = (fixedPoint[k] & 0xFF00) >> 8;
        }
    }

    /// <summary>The tile a texture side gives the wibble routine, through the window Spool_LoadTexturesToVRAM stores.</summary>
    /// <param name="side">The texture's width or height in texels.</param>
    /// <returns>The side for 8 to 128 texels and zero for 256, where the window does not wrap.</returns>
    internal static int TileSize(int side)
    {
        var windowMask = (-side & 0xF8) >> 3;
        return -(windowMask << 3) & 0xFF;
    }

    private static bool Straddles(ReadOnlySpan<int> fixedPoint)
    {
        var all = fixedPoint[0] & fixedPoint[1] & fixedPoint[2] & fixedPoint[3];
        var any = fixedPoint[0] | fixedPoint[1] | fixedPoint[2] | fixedPoint[3];
        return ((all ^ any) & 0x10000) != 0;
    }

    private static bool IsOneRecord(PsxMeshFile file, int meshIndex, PsxMesh mesh, PsxTextureWibble record)
    {
        if (record.UsesFaceTextureCoordinates || file.Objects.Count(o => o.MeshIndex == meshIndex) != 1)
        {
            return false;
        }
        foreach (var face in mesh.Faces)
        {
            if (face.TextureWibble is { } other && (other.UsesFaceTextureCoordinates ||
                                                    other.UVelocity != record.UVelocity ||
                                                    other.VVelocity != record.VVelocity ||
                                                    other.Frequency != record.Frequency ||
                                                    other.StoredZeroUAmplitudes != record.StoredZeroUAmplitudes ||
                                                    other.StoredZeroVAmplitudes != record.StoredZeroVAmplitudes ||
                                                    other.LargestUAmplitude != record.LargestUAmplitude ||
                                                    other.LargestVAmplitude != record.LargestVAmplitude))
            {
                return false;
            }
        }
        return true;
    }

    private static bool TryWindow(ModelDocument document, uint hash, out int width, out int height)
    {
        width = 0;
        height = 0;
        var found = false;
        foreach (var texture in document.Textures)
        {
            if (texture.NativeChecksum != hash || texture.PngBytes is not { Length: > 0 } png)
            {
                continue;
            }
            if (texture.WrapU != ModelTextureWrap.Repeat || texture.WrapV != ModelTextureWrap.Repeat ||
                ModelDocumentGeometryAdapter.TryExtractPngDimensions(png) is not { } size ||
                (found && (size.Width != width || size.Height != height)))
            {
                return false;
            }
            (width, height) = size;
            found = true;
        }
        return found && IsWindowSide(width) && IsWindowSide(height);
    }

    private static bool IsWindowSide(int side) => side is >= 8 and <= 256 && BitOperations.IsPow2(side);

    private static bool Register(Dictionary<(Corner, Corner, Corner), (Vector2, Vector2, Vector2)> triangles,
        Corner[] corners, Vector2[] atRest, int a, int b, int c)
    {
        // Any rotation or winding of the triangle finds the same corners.
        (int, int, int)[] orders = [(a, b, c), (b, c, a), (c, a, b), (a, c, b), (c, b, a), (b, a, c)];
        foreach (var (x, y, z) in orders)
        {
            var key = (corners[x], corners[y], corners[z]);
            var value = (atRest[x], atRest[y], atRest[z]);
            if (!triangles.TryAdd(key, value) && triangles[key] != value)
            {
                return false;
            }
        }
        return true;
    }

    private static bool Assign(Vector2?[] texCoords, int index, Vector2 value)
    {
        if (texCoords[index] is { } existing && existing != value)
        {
            return false;
        }
        texCoords[index] = value;
        return true;
    }

    /// <summary>A corner as the writer emits it: the stored coordinate and the face's wibble for that slot.</summary>
    private readonly record struct Corner(Vector2 TexCoord, ModelTextureWibble Wibble);
}
