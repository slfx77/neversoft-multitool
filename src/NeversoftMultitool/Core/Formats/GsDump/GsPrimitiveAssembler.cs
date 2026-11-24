// SPDX-License-Identifier: 0BSD
// Authored in November 2026 for the replacement of NMT's GS dump interpreter. Written from prose descriptions
// of the earlier interpreter's observable behaviour; the earlier source was not open to the author.

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>Vertex writes: field extraction, projection, the latched attributes and the primitive queue.</summary>
internal sealed class GsPrimitiveAssembler
{
    /// <summary>The smallest |Q| a perspective divide uses; below it S and T are used undivided.</summary>
    internal const float MinimumPerspectiveQ = 0.000001f;

    /// <summary>The replay state.</summary>
    private readonly GsReplayState _state;

    /// <summary>The audit records.</summary>
    private readonly GsReplayAudit _audit;

    /// <summary>The rasterizer.</summary>
    private readonly GsRasterizer _rasterizer;

    /// <summary>Creates the primitive assembler over the replay state, with the collaborators it calls.</summary>
    internal GsPrimitiveAssembler(GsReplayState state, GsReplayAudit audit, GsRasterizer rasterizer)
    {
        _state = state;
        _audit = audit;
        _rasterizer = rasterizer;
    }

    /// <summary>
    ///     Handles XYZ2, XYZF2, XYZ3 or XYZF3 written as a 64-bit value (register list or A+D). X is bits 0 to 15
    ///     and Y bits 16 to 31. Without fog Z is bits 32 to 63; with fog Z is bits 32 to 55 and F, bits 56 to 63,
    ///     becomes the current fog. <paramref name="neverKick" /> is set for XYZ3 and XYZF3.
    /// </summary>
    internal void WriteXyz(ulong value, bool withFog, bool neverKick)
    {
        var rawX = (int)(value & 0xFFFF);
        var rawY = (int)((value >> 16) & 0xFFFF);
        uint z;
        if (withFog)
        {
            z = (uint)((value >> 32) & 0xFF_FFFF);
            _state.Regs.Fog = (byte)(value >> 56);
        }
        else
        {
            z = (uint)(value >> 32);
        }

        AddVertex(rawX, rawY, z, neverKick);
    }

    /// <summary>
    ///     Handles XYZ2, XYZF2, XYZ3 or XYZF3 in packed form. X and Y are the low 16 bits of words 0 and 1 and ADC is
    ///     bit 15 of word 3. Without fog Z is word 2; with fog Z is bits 4 to 27 of word 2 and F, bits 4 to 11 of
    ///     word 3, becomes the current fog. The vertex completes no primitive when ADC is set or
    ///     <paramref name="neverKick" /> is.
    /// </summary>
    internal void WritePackedXyz(ReadOnlySpan<byte> qword, bool withFog, bool neverKick)
    {
        var word0 = BinaryPrimitives.ReadUInt32LittleEndian(qword);
        var word1 = BinaryPrimitives.ReadUInt32LittleEndian(qword[4..]);
        var word2 = BinaryPrimitives.ReadUInt32LittleEndian(qword[8..]);
        var word3 = BinaryPrimitives.ReadUInt32LittleEndian(qword[12..]);
        var rawX = (int)(word0 & 0xFFFF);
        var rawY = (int)(word1 & 0xFFFF);
        var adc = ((word3 >> 15) & 1) != 0;
        uint z;
        if (withFog)
        {
            z = (word2 >> 4) & 0xFF_FFFF;
            _state.Regs.Fog = (byte)((word3 >> 4) & 0xFF);
        }
        else
        {
            z = word2;
        }

        AddVertex(rawX, rawY, z, neverKick || adc);
    }

    /// <summary>
    ///     Counts a vertex write, projects it with the current context's XYOFFSET and the output scale, latches the
    ///     colour, fog and texture coordinates, reports it to the vertex sink and hands it to the primitive queue.
    /// </summary>
    private void AddVertex(int rawX, int rawY, uint z, bool noKick)
    {
        var primitiveType = _state.Regs.PrimitiveType;
        var context = _state.Regs.Context;

        _state.Gif.XyzWriteCount++;
        GsReplayAudit.Count(_state.Gif.XyzWritesByPrimitive, GsReplayAudit.PrimitiveNames[primitiveType]);
        GsReplayAudit.Count(_state.XyzByTex0, context.Tex0);

        // XYOFFSET: OFX is bits 0 to 15 and OFY bits 32 to 47, both 12.4 fixed point. The difference is signed.
        var offsetX = (int)(context.XyOffset & 0xFFFF);
        var offsetY = (int)((context.XyOffset >> 32) & 0xFFFF);
        var x = (rawX - offsetX) / 16f * _state.ScaleX;
        var y = (rawY - offsetY) / 16f * _state.ScaleY;
        var depth = (float)z;

        float u;
        float v;
        float q;
        if (_state.Regs.FixedTextureCoordinates)
        {
            // UV mode: texel units times 16, normalised by the current TEX0's width and height (TW and TH).
            var tex0 = new GsTex0(context.Tex0);
            var width = Math.Max(1, tex0.Width);
            var height = Math.Max(1, tex0.Height);
            u = _state.Regs.U / 16f / width;
            v = _state.Regs.V / 16f / height;
            q = 1f;
        }
        else
        {
            u = _state.Regs.S;
            v = _state.Regs.T;
            q = _state.Regs.Q;
        }

        var vertex = new GsVertex(
            x,
            y,
            depth,
            _state.Regs.R,
            _state.Regs.G,
            _state.Regs.B,
            _state.Regs.A,
            u,
            v,
            q,
            _state.Regs.Fog,
            noKick);

        _state.Options.DrawVertexSink?.Invoke(new GsDrawVertexInfo(
            (int)_state.Gif.GifTagCount,
            _state.Vsync,
            context.Tex0,
            primitiveType,
            x,
            y,
            depth,
            u,
            v,
            q,
            noKick));

        QueueVertex(primitiveType, vertex);
    }

    /// <summary>
    ///     Adds a vertex to the primitive being assembled and draws what it completes. Points draw at once; lines,
    ///     line strips and the invalid type are dropped and counted as unsupported; triangle lists draw every third
    ///     vertex; strips and fans keep growing until the next PRIM or PRMODE write; sprites draw every second
    ///     vertex. A vertex with the no-kick flag suppresses the primitive it would complete.
    /// </summary>
    private void QueueVertex(int primitiveType, in GsVertex vertex)
    {
        switch (primitiveType)
        {
            case 0:
                if (!vertex.NoKick)
                {
                    _rasterizer.RasterPoint(vertex);
                }

                break;
            case 3:
                QueueTriangleListVertex(vertex);
                break;
            case 4:
                QueueTriangleStripVertex(vertex);
                break;
            case 5:
                QueueTriangleFanVertex(vertex);
                break;
            case 6:
                QueueSpriteVertex(vertex);
                break;
            default:
                // Lines (1), line strips (2) and the invalid type (7) are not rasterized.
                _audit.Unsupported("primitive_" + GsReplayAudit.PrimitiveNames[primitiveType].ToLowerInvariant());
                break;
        }
    }

    /// <summary>
    ///     Triangle list: every third vertex draws the three queued ones unless one is no-kick, then empties the
    ///     queue.
    /// </summary>
    private void QueueTriangleListVertex(in GsVertex vertex)
    {
        _state.Queue.Add(vertex);
        if (_state.Queue.Count < 3)
        {
            return;
        }

        var a = _state.Queue[0];
        var b = _state.Queue[1];
        var c = _state.Queue[2];
        _state.Queue.Clear();
        if (!a.NoKick && !b.NoKick && !c.NoKick)
        {
            _rasterizer.RasterTriangle(a, b, c, counted: true);
        }
    }

    /// <summary>
    ///     Triangle strip: from the third vertex on, a kicking vertex draws the last three queued vertices, swapping
    ///     the first two when the queue length is even. The queue is never trimmed. Triangles with two vertices at
    ///     exactly the same position are skipped, kept from the earlier interpreter because font strips restart
    ///     between glyphs by repeating a position.
    /// </summary>
    private void QueueTriangleStripVertex(in GsVertex vertex)
    {
        _state.Queue.Add(vertex);
        var count = _state.Queue.Count;
        if (count < 3 || vertex.NoKick)
        {
            return;
        }

        var v0 = _state.Queue[count - 3];
        var v1 = _state.Queue[count - 2];
        var v2 = _state.Queue[count - 1];
        if (HasCoincidentVertices(v0, v1, v2))
        {
            return;
        }

        if ((count & 1) == 1)
        {
            _rasterizer.RasterTriangle(v0, v1, v2, counted: true);
        }
        else
        {
            _rasterizer.RasterTriangle(v1, v0, v2, counted: true);
        }
    }

    /// <summary>
    ///     Triangle fan: from the third vertex on, a kicking vertex draws the first queued vertex, the second-last and
    ///     the newest, with the same exact-position skip as strips. The queue keeps growing.
    /// </summary>
    private void QueueTriangleFanVertex(in GsVertex vertex)
    {
        _state.Queue.Add(vertex);
        var count = _state.Queue.Count;
        if (count < 3 || vertex.NoKick)
        {
            return;
        }

        var v0 = _state.Queue[0];
        var v1 = _state.Queue[count - 2];
        var v2 = _state.Queue[count - 1];
        if (HasCoincidentVertices(v0, v1, v2))
        {
            return;
        }

        _rasterizer.RasterTriangle(v0, v1, v2, counted: true);
    }

    /// <summary>
    ///     Sprite: every second vertex draws the two queued ones unless one is no-kick, then empties the queue.
    /// </summary>
    private void QueueSpriteVertex(in GsVertex vertex)
    {
        _state.Queue.Add(vertex);
        if (_state.Queue.Count < 2)
        {
            return;
        }

        var a = _state.Queue[0];
        var b = _state.Queue[1];
        _state.Queue.Clear();
        if (!a.NoKick && !b.NoKick)
        {
            _rasterizer.RasterSprite(a, b);
        }
    }

    /// <summary>True when two of the three vertices have bit-for-bit equal screen X and Y.</summary>
    private static bool HasCoincidentVertices(in GsVertex v0, in GsVertex v1, in GsVertex v2)
    {
        return SamePosition(v0, v1) || SamePosition(v1, v2) || SamePosition(v0, v2);
    }

    /// <summary>True when both vertices have exactly equal screen X and Y.</summary>
    private static bool SamePosition(in GsVertex first, in GsVertex second)
    {
        return first.X == second.X && first.Y == second.Y;
    }
}
