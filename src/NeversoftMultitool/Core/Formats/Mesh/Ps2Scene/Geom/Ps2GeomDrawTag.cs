using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>Reads complete uploaded draw templates, independently of the preceding A+D setup packet.</summary>
/// <remarks>The retail VU parser reads the tag in place and dispatches through its reserved address bits.
/// Ordinary projection can rewrite PRIM or synthesize clipped packets. Only the audited billboard routines
/// preserve the original PRE word; an ordinary template is source evidence, not effective GS state.</remarks>
internal static class Ps2GeomDrawTag
{
    internal static Ps2GeomReflectionLane? Apply(ref Ps2GeomGsContext context, byte[] data, int start, int end)
    {
        context.DrawPrimTemplate = null;
        context.DrawDispatch = null;
        context.DepthTag = null;
        context.DrawSingleSided = null;
        context.InvalidatesPrim = false;
        if (start < 0 || end < start || end > data.Length)
        {
            return null;
        }

        Candidate? candidate = null;
        var cycle = 0;
        var mode = 0;
        var draws = 0;
        ulong? template = null;
        var sameTemplate = true;
        int? dispatch = null;
        float? depthTag = null;
        var preserved = true;
        var uncertain = false;
        var unknownDispatch = false;
        var usesOriginalContext = true;
        bool? singleSided = null;
        Ps2GeomReflectionLane? reflectionLane = null;
        for (var offset = start; offset <= end - 4;)
        {
            var next = Ps2GeomVifVertexDecoder.VifNextCode(data, offset, end);
            if (next <= offset || next > end)
            {
                // A partial range must not publish state borrowed from the next packet.
                return null;
            }
            var command = data[offset + 3] & 0x7F;
            var count = data[offset + 2];
            var immediate = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));
            if (command is 0x04 or 0x30)
            {
                // An in-packet ITOP or STROW replaces the runtime dispatch context or position row.
                usesOriginalContext = false;
            }
            else if (command == 0x01)
            {
                cycle = immediate;
            }
            else if (command == 0x05)
            {
                mode = immediate & 3;
            }
            else if (command is 0x14 or 0x15 or 0x17)
            {
                if (command == 0x14 && immediate == 8 && candidate is { } draw &&
                    draw.Lanes == (1 << draw.Registers) - 1)
                {
                    draws++;
                    if (draws == 1)
                    {
                        template = draw.Prim;
                        dispatch = draw.Dispatch;
                        depthTag = draw.DepthTag;
                        singleSided = draw.Dispatch == 60 ? draw.SingleSided : null;
                        if (draw.ReflectionOffset is { } offsetOfNormals && !draw.RepeatedLane && draw.SignedPositions16)
                        {
                            reflectionLane = new Ps2GeomReflectionLane(offsetOfNormals, draw.Count);
                        }
                    }
                    else
                    {
                        sameTemplate &= template == draw.Prim;
                        if (dispatch != draw.Dispatch)
                        {
                            dispatch = null;
                        }
                        singleSided = null;
                    }
                    preserved &= draw.Dispatch is 80 or 82 or 84;
                }
                else
                {
                    uncertain |= candidate.HasValue;
                    unknownDispatch = true;
                }
                // Never assemble a template using attributes from a following MSCAL.
                candidate = null;
                mode = 0;
            }
            else if (command == 0x6C && count == 1 && mode == 0 && next - offset == 20)
            {
                uncertain |= candidate.HasValue;
                if (TryRead(data.AsSpan(offset + 4, 16), immediate, cycle, out var found, out var drawTemplate))
                {
                    candidate = found;
                }
                else
                {
                    uncertain |= drawTemplate;
                    candidate = null;
                }
            }
            else if ((command & 0x60) == 0x60 && candidate is { } pending)
            {
                var lane = (immediate & 0x3FF) - pending.Address;
                if (cycle == (0x100 | pending.Registers) && (immediate & 0x8000) != 0 &&
                    count == pending.Count && IsLane(command, lane, mode, pending))
                {
                    var bit = 1 << (lane - 1);
                    pending.RepeatedLane |= (pending.Lanes & bit) != 0;
                    pending.Lanes |= bit;
                    // Slot 62 consumes a signed, unmasked V3_16 normal in its ST lane (ITOF15).
                    if (pending.Dispatch == 62 && lane == 1 && command == 0x69 && (immediate & 0x4000) == 0)
                    {
                        pending.ReflectionOffset = offset + 4;
                    }
                    if (lane == pending.Registers)
                    {
                        pending.SignedPositions16 = command == 0x6D && (immediate & 0x4000) == 0;
                    }
                    candidate = pending;
                }
                else
                {
                    uncertain = true;
                    candidate = null;
                }
            }
            offset = next;
        }
        if (draws == 0)
        {
            return null;
        }

        // An ordinary draw overwrites the previous effective value through runtime-dependent VU code.
        // Invalidation participates in inherited-state merging even when no A+D registers changed.
        context.InvalidatesPrim = true;
        context.Present &= ~GsRegisterMask.Prim;
        context.Prim = 0;
        uncertain |= candidate.HasValue;
        context.DrawPrimTemplate = sameTemplate && !uncertain ? template : null;
        context.DrawDispatch = uncertain || unknownDispatch ? null : dispatch;
        context.DepthTag = !uncertain && !unknownDispatch && usesOriginalContext && draws == 1 ? depthTag : null;
        context.DrawSingleSided = uncertain ? null : singleSided;
        if (sameTemplate && preserved && !uncertain && template is { } prim)
        {
            Ps2GeomGsSource.Apply(ref context, 0, prim);
        }
        return draws == 1 && context.DrawDispatch == 62 && usesOriginalContext ? reflectionLane : null;
    }

    private static bool TryRead(ReadOnlySpan<byte> tag, ushort immediate, int cycle, out Candidate candidate,
        out bool drawTemplate)
    {
        candidate = default;
        drawTemplate = false;
        var first = BinaryPrimitives.ReadUInt32LittleEndian(tag);
        var second = BinaryPrimitives.ReadUInt32LittleEndian(tag[4..]);
        var registers = (int)(second >> 28);
        var count = (int)(first & 0x7FFF);
        var dispatch = (int)(second & 0x7FF);
        if ((immediate & 0x8000) == 0 || registers is < 2 or > 4 || count is < 3 or > 255 ||
            cycle != (0x100 | registers) || ((second >> 26) & 3) != 0 ||
            (second & 0x4000) == 0 || ((second >> 15) & 7) != 4 ||
            BinaryPrimitives.ReadUInt16LittleEndian(tag[12..]) != count * registers)
        {
            return false;
        }

        // Upper unused register nibbles carry runtime data in original packets (for example 0x3f800412).
        var tagZ = BinaryPrimitives.ReadUInt32LittleEndian(tag[8..]);
        var registerBits = tagZ & ((1u << (registers * 4)) - 1);
        drawTemplate = registerBits is 0x41 or 0x412 or 0x41F2 or 0x512;
        var known = dispatch switch
        {
            58 => registers == 2 && registerBits == 0x41,
            60 or 62 or 72 => registers == 3 && registerBits == 0x412,
            70 => registers == 4 && registerBits == 0x41F2,
            80 or 82 or 84 => registers == 3 && registerBits == 0x512 && count == 4,
            _ => false
        };
        if (!known)
        {
            return false;
        }
        candidate = new Candidate
        {
            Address = immediate & 0x3FF,
            Registers = registers,
            Count = count,
            Dispatch = dispatch,
            Prim = (second >> 15) & 0x7FF,
            SingleSided = (second & 0x0800) != 0
        };
        if (dispatch is 58 or 60 or 62 or 70 or 72)
        {
            // The VU consumes the entire word as a float before the GS uses its low REGS nibbles.
            var depth = BitConverter.UInt32BitsToSingle(tagZ);
            if (float.IsFinite(depth))
            {
                candidate.DepthTag = float.IsSubnormal(depth) ? 0 : depth;
            }
        }
        return true;
    }

    private static bool IsLane(int command, int lane, int mode, Candidate candidate)
    {
        if (lane <= 0 || lane > candidate.Registers)
        {
            return false;
        }
        if (lane == candidate.Registers)
        {
            return candidate.Dispatch is 80 or 82 or 84
                ? command == 0x6C && mode == 0
                : (command & 0x7E) == 0x6C && mode == 1;
        }
        var dimensions = ((command >> 2) & 3) + 1;
        var format = command & 3;
        if (mode != 0)
        {
            return false;
        }
        if (candidate.Registers >= 3 && lane == 1)
        {
            return dimensions == 2 && format is 0 or 1 || dimensions == 3 && format == 1;
        }
        if (candidate.Registers == 4 && lane == 2)
        {
            return dimensions == 3 && format == 1;
        }
        return dimensions is 3 or 4 && format == 2;
    }

    private struct Candidate
    {
        internal int Address;
        internal int Registers;
        internal int Count;
        internal int Dispatch;
        internal float? DepthTag;
        internal int Lanes;
        internal int? ReflectionOffset;
        internal bool RepeatedLane;
        internal bool SignedPositions16;
        internal ulong Prim;
        internal bool SingleSided;
    }
}
