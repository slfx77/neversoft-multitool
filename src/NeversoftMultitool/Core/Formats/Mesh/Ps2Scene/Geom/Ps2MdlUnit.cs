// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>The unit that a packaged scene measures in.</summary>
/// <remarks>
///     A corner is a number of steps from the middle of its mesh. The games up to Project 8 measure their world in inches and
///     take sixteen steps to the inch. Proving Ground measures in metres and takes 4096 to the metre. No field says which, but
///     the tree keeps the box of each mesh in the world's own units, and the corners have to fill it.
/// </remarks>
/// <param name="Step">The length of the steps in which it stores the corners of its triangles.</param>
/// <param name="Inch">The length of an inch.</param>
internal readonly record struct Ps2MdlUnit(float Step, float Inch)
{
    /// <summary>The step of the games that measure in inches.</summary>
    internal const float InchStep = 1f / 16f;

    internal static readonly Ps2MdlUnit Inches = new(InchStep, 1f);
    internal static readonly Ps2MdlUnit Metres = new(1f / 4096f, 0.0254f);

    // As far from sixteen as from 4096.
    private const float StepsBetween = 256f;

    // A few boxes are far larger or smaller than their mesh, so the middle one of many decides.
    private const int Samples = 32;

    /// <summary>Finds the unit of a scene.</summary>
    /// <param name="data">The scene.</param>
    /// <param name="leaves">Its meshes.</param>
    /// <param name="streams">Where the data of the meshes starts.</param>
    /// <returns>The unit, which is inches when no mesh has a box.</returns>
    internal static Ps2MdlUnit Read(byte[] data, IEnumerable<Ps2MdlPreamble.PreambleRecord> leaves, int streams)
    {
        var steps = new List<float>(Samples);
        foreach (var leaf in leaves)
        {
            var size = Longest(leaf.Size);
            var start = (long)streams + leaf.Field40;
            if (!(size > 0) || start < 0 || start > data.Length - 16)
            {
                continue;
            }

            var end = start + 16 + BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)start)) * 16L;
            if (end > data.Length)
            {
                continue;
            }

            // The larger step would put the corners of a sky beyond what the decoder takes for a mesh.
            var corners = Ps2GeomVifVertexDecoder.ExtractBatchesFromVif(data, (int)start + 8, (int)end, Vector3.Zero, Metres.Step)
                .SelectMany(static batch => batch.Vertices).Select(static vertex => vertex.Position).ToList();
            if (corners.Count == 0)
            {
                continue;
            }

            steps.Add(Longest(corners.Aggregate(Vector3.Max) - corners.Aggregate(Vector3.Min)) / Metres.Step / 2 / size);
            if (steps.Count == Samples)
            {
                break;
            }
        }

        steps.Sort();
        return steps.Count > 0 && steps[steps.Count / 2] > StepsBetween ? Metres : Inches;
    }

    private static float Longest(Vector3 size) => MathF.Max(size.X, MathF.Max(size.Y, size.Z));
}
