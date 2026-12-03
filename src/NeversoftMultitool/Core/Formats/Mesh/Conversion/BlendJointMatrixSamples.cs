using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed record BlendJointMatrixSamples(int SkeletonIndex, int JointCount, int FrameCount, string TimesBuffer,
    string MatrixBuffer, bool StaticGxNormals)
{
    internal static List<BlendJointMatrixSamples>? Write(ZipArchive archive, ModelAnimation animation, int index)
    {
        if (animation.NdsSelectionSamples.Count == 0) return null;
        var samples = new List<BlendJointMatrixSamples>();
        foreach (var part in animation.NdsSelectionSamples)
        {
            var stem = $"buffers/anim_{index:D4}_rig_{part.SkeletonIndex:D4}";
            var times = stem + ".times.bin";
            var matrices = stem + ".matrices.bin";
            BlendPackageWriter.WriteFloatBuffer(archive, times, part.Times);
            using var stream = archive.CreateEntry(matrices, CompressionLevel.Fastest).Open();
            using var writer = new BinaryWriter(stream);
            foreach (var joint in part.JointSamples)
            {
                if (joint.Length != part.Times.Length) throw new InvalidDataException("The DS joint has an incomplete selection clip.");
                foreach (var value in MemoryMarshal.Cast<Matrix4x4, float>(joint.AsSpan())) writer.Write(value);
            }
            samples.Add(new(part.SkeletonIndex, part.JointSamples.Length, part.Times.Length, times, matrices,
                part.StaticGxNormals));
        }
        return samples;
    }
}
