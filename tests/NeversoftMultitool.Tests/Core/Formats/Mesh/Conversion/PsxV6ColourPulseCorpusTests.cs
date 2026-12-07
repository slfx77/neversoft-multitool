// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Runs every version-6 colour pulse of the Spider-Man ports that starts between two keys through the channel
///     table the level writer uses, with the colour the writer exports for a Gouraud corner that is neither
///     engine-lit nor an untextured semi-transparent stand-in: the engine's byte bake, linearized. The consumers draw
///     frame 0 as a continuous lerp of the linear keys. Where the stored byte is within one display byte of that
///     frame 0, the corner must animate; where it is more than two display bytes off, it must stay static.
/// </summary>
public sealed class PsxV6ColourPulseCorpusTests(TestPaths paths)
{
    private const ushort PortVersion = 6;
    private const float OneDisplayByte = 1f / 255f;
    private const float TwoDisplayBytes = 2f / 255f;

    /// <summary>
    ///     No v6 pulse may stay static merely because its stored colour is a whole byte of the colour table.
    /// </summary>
    /// <param name="build">The port build whose .psx files are swept.</param>
    [CorpusTheory]
    [InlineData("Spider-Man (2001-8-20, PC - Final)")]
    [InlineData("Spider-Man (2001-1-16, DC - Prototype)")]
    public void MidIntervalPulse_AnimatesWhenTheStoredByteIsWithinOneDisplayByteOfTheDrawnFrameZero(string build)
    {
        var files = paths.FindSampleFiles(build, "*.psx")
            .Where(static path => Path.GetExtension(path).Equals(".psx", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.SkipWhen(files.Length == 0, $"{build} .psx files are not available.");

        var within = 0;
        var beyond = 0;
        var failures = new List<string>();
        foreach (var path in files)
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length < 2 || BinaryPrimitives.ReadUInt16LittleEndian(bytes) != PortVersion)
            {
                continue;
            }

            PsxMeshFile? file;
            try
            {
                // Texture-only .psx files parse to null; they carry no mesh.
                file = PsxMeshFile.Parse(bytes);
            }
            catch
            {
                continue;
            }

            if (file is not { GouraudPalette: { } palette } || file.ColourPulses.Count == 0)
            {
                continue;
            }

            var pulses = new Dictionary<byte, PsxColourPulse>();
            foreach (var source in file.ColourPulses)
            {
                // The channel table keeps the last pulse of an index, as this does.
                pulses[source.ColourIndex] = source;
            }

            var channels = new PsxColourPulseChannels();
            foreach (var mesh in file.Meshes)
            {
                foreach (var face in mesh.Faces)
                {
                    // The writer binds no engine-lit corner, and an untextured semi-transparent face exports a
                    // stand-in rather than the palette colour this test compares.
                    if (!face.IsGouraud
                        || PsxGeometryHelpers.IsEngineLitFace(file.Version, mesh, face)
                        || (face.IsSemiTransparent && !face.IsTextured))
                    {
                        continue;
                    }

                    foreach (var index in CornerIndices(face))
                    {
                        if (index >= palette.Length
                            || !pulses.TryGetValue(index, out var pulse)
                            || !TryDrawnFrameZero(pulse, out var drawn))
                        {
                            continue;
                        }

                        var exported = PsxGeometryHelpers.DisplayRgbToLinear(palette[index]);
                        var gap = DisplayGap(drawn, exported);
                        var channel = channels.Resolve(
                            file, face, index, usesDisplayRgb: true, emitPacket: false,
                            ps1TexturedModulation: false, untexturedStandIn: false, exportedColor: exported);
                        if (gap <= OneDisplayByte)
                        {
                            within++;
                            if (channel == 0)
                            {
                                failures.Add($"{Path.GetFileName(path)} index {index}: stored byte is " +
                                             $"{gap * 255f:F3} display bytes from the drawn frame 0, but static");
                            }
                        }
                        else if (gap > TwoDisplayBytes)
                        {
                            beyond++;
                            if (channel != 0)
                            {
                                failures.Add($"{Path.GetFileName(path)} index {index}: drawn frame 0 is " +
                                             $"{gap * 255f:F3} display bytes from the stored byte, but animated");
                            }
                        }
                    }
                }
            }
        }

        Assert.True(within > 0, $"{build} has no mid-interval v6 pulse within one byte of its stored colour.");
        Assert.True(
            failures.Count == 0,
            $"{failures.Count} of {within + beyond} corners:\n" + string.Join("\n", failures.Take(15)));
    }

    /// <summary>The palette index of each corner the writer emits for <paramref name="face" />.</summary>
    private static IEnumerable<byte> CornerIndices(PsxFace face)
    {
        yield return face.R;
        yield return face.G;
        yield return face.B;
        if (face.IsQuad)
        {
            yield return face.Mode;
        }
    }

    /// <summary>
    ///     Frame 0 as the consumers draw a v6 pulse: the engine's key walk, then a continuous lerp of
    ///     <c>Time / Interval</c> between the linear keys. False when the pulse starts on a key.
    /// </summary>
    private static bool TryDrawnFrameZero(PsxColourPulse pulse, out Vector4 drawn)
    {
        drawn = default;
        if (pulse.Keys.Length == 0)
        {
            return false;
        }

        var intervals = pulse.Keys.Select(static key => key.Interval).ToArray();
        var playhead = PsxColourPulseEvaluator.Locate(intervals, pulse.InitialKeyIndex, pulse.InitialTimeAccumulator);
        if (playhead.Interval == 0 || playhead.Time == 0)
        {
            return false;
        }

        drawn = Vector4.Lerp(
            LinearKey(pulse.Keys[playhead.KeyIndex]),
            LinearKey(pulse.Keys[playhead.NextKeyIndex]),
            playhead.Time / (float)playhead.Interval);
        return true;
    }

    /// <summary>A pulse key as a v6 channel publishes it: linear and clamped to the normalized carrier.</summary>
    private static Vector4 LinearKey(PsxColourPulseKey key)
    {
        return Vector4.Clamp(
            PsxGeometryHelpers.DisplayRgbToLinear(new Vector4(key.R / 255f, key.G / 255f, key.B / 255f, 1f)),
            Vector4.Zero,
            Vector4.One);
    }

    /// <summary>The largest RGB difference of two linear colours, measured after the sRGB encode.</summary>
    private static float DisplayGap(Vector4 a, Vector4 b)
    {
        return MathF.Max(
            MathF.Abs(Display(a.X) - Display(b.X)),
            MathF.Max(MathF.Abs(Display(a.Y) - Display(b.Y)), MathF.Abs(Display(a.Z) - Display(b.Z))));
    }

    private static float Display(float value)
    {
        value = MathF.Max(value, 0f);
        return value <= 0.0031308f ? value * 12.92f : 1.055f * MathF.Pow(value, 1f / 2.4f) - 0.055f;
    }
}
