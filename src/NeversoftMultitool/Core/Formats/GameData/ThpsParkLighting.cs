// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>The lights the retail park editor places in a park of one theme and size.</summary>
/// <param name="Mix">The mix percentage the colour table is built with.</param>
/// <param name="Intensity">The light intensity.</param>
/// <param name="FallOff">The fall-off the intensity table is built with.</param>
/// <param name="Cells">The cells the lights stand over, as (x, z).</param>
internal sealed record ThpsParkLightSet(int Mix, int Intensity, int FallOff, IReadOnlyList<(int X, int Z)> Cells);

/// <summary>The retail park editor's light table and the vertex colours it gives a built park.</summary>
/// <remarks>
///     <para>
///         The table is 4 themes by 5 size classes of 32-byte records, indexed theme * 5 + size class: a light count
///         byte, three zero bytes, then i32 mix, intensity and fall-off, then eight (x, z) cell byte pairs, of which the
///         unused ones are zero (THPS2 edmod.bin 0xECF8 reads it). It is accepted only when exactly one run of 20
///         records of that shape exists and every light stands on its park's grid.
///     </para>
///     <para>
///         A light stands at ((x - (W &gt;&gt; 1)) * 340, -1000, ((H &gt;&gt; 1) - z) * 340). The editor builds a
///         1024-byte intensity table, max(0, (1023 - (1023 - i) * fallOff / 10) / 4), and a 256-byte colour table,
///         ((i - 128) * mix + 12800) / 100, each division truncating toward zero (0xEEC0). For each face corner it adds,
///         over the lights, intensity[min(1023, (intensity &lt;&lt; 10) / r²)] with r² from the corner's X and Z
///         offsets to the light (1023 when r² is zero; each offset is held in a 16-bit GTE register and squared there),
///         clamps the sum to 255 and stores colour[sum] as the corner's colour byte (0x10494).
///     </para>
/// </remarks>
internal sealed class ThpsParkLighting
{
    internal const int Themes = 4;
    internal const int SizeClasses = 5;
    internal const int CellSize = 340;
    private const int Record = 32;
    private const int Records = Themes * SizeClasses;
    private const int MaximumLights = 8;
    private const int CellPairs = 0x10;
    private const int MaximumMix = 100;
    private const int MaximumFallOff = 20;
    private const int MaximumIntensity = 1 << 21;
    private const int IntensityRange = 0x400;
    private const int MaximumSum = 0xFF;

    private readonly IReadOnlyList<ThpsParkLightSet> _sets;

    private ThpsParkLighting(IReadOnlyList<ThpsParkLightSet> sets) => _sets = sets;

    /// <summary>The light set of a theme and size class.</summary>
    internal ThpsParkLightSet For(int theme, int sizeClass) => _sets[(theme * SizeClasses) + sizeClass];

    /// <summary>Reads the light table from the editor overlay.</summary>
    /// <param name="editor">edmod.bin.</param>
    /// <param name="sizes">The grid sizes by size class.</param>
    /// <returns>The table, or null unless exactly one run of its shape exists.</returns>
    internal static ThpsParkLighting? Read(ReadOnlySpan<byte> editor, IReadOnlyList<(int Width, int Height)> sizes)
    {
        if (sizes.Count != SizeClasses)
        {
            return null;
        }

        ThpsParkLightSet[]? found = null;
        for (var start = 0; start + (Records * Record) <= editor.Length; start += 4)
        {
            var sets = new ThpsParkLightSet[Records];
            var valid = true;
            for (var i = 0; i < Records && valid; i++)
            {
                var set = ReadSet(editor.Slice(start + (i * Record), Record), sizes[i % SizeClasses]);
                valid = set is not null;
                sets[i] = set!;
            }

            if (!valid)
            {
                continue;
            }

            if (found is not null)
            {
                return null;
            }

            found = sets;
        }

        return found is null ? null : new ThpsParkLighting(found);
    }

    /// <summary>The lit colour bytes of a park's lights, ready to sample at world positions.</summary>
    internal static ThpsParkLightField Build(ThpsParkLightSet set, int width, int height)
    {
        var intensity = new byte[IntensityRange];
        for (var i = 0; i < intensity.Length; i++)
        {
            var value = (IntensityRange - 1 - ((IntensityRange - 1 - i) * set.FallOff / 10)) / 4;
            intensity[i] = (byte)Math.Max(0, value);
        }

        var colour = new byte[MaximumSum + 1];
        for (var i = 0; i < colour.Length; i++)
        {
            colour[i] = unchecked((byte)((((i - 128) * set.Mix) + 0x3200) / 100));
        }

        var lights = set.Cells.Select(cell => (((cell.X - (width >> 1)) * CellSize), ((height >> 1) - cell.Z) * CellSize))
            .ToArray();
        return new ThpsParkLightField(lights, set.Intensity << 10, intensity, colour);
    }

    private static ThpsParkLightSet? ReadSet(ReadOnlySpan<byte> record, (int Width, int Height) size)
    {
        int count = record[0];
        if (count is < 1 or > MaximumLights || record[1] != 0 || record[2] != 0 || record[3] != 0)
        {
            return null;
        }

        var mix = BinaryPrimitives.ReadInt32LittleEndian(record[4..]);
        var intensity = BinaryPrimitives.ReadInt32LittleEndian(record[8..]);
        var fallOff = BinaryPrimitives.ReadInt32LittleEndian(record[12..]);
        if (mix is < 1 or > MaximumMix || intensity is <= 0 or >= MaximumIntensity || fallOff is < 1 or > MaximumFallOff)
        {
            return null;
        }

        var cells = new (int X, int Z)[count];
        for (var i = 0; i < MaximumLights; i++)
        {
            int x = record[CellPairs + (i * 2)];
            int z = record[CellPairs + (i * 2) + 1];
            if (i >= count)
            {
                if (x != 0 || z != 0)
                {
                    return null;
                }

                continue;
            }

            if (x > size.Width || z > size.Height)
            {
                return null;
            }

            cells[i] = (x, z);
        }

        return new ThpsParkLightSet(mix, intensity, fallOff, cells);
    }
}

/// <summary>A park's lights with the editor's intensity and colour tables, sampled at a point.</summary>
/// <param name="Lights">The lights' X and Z.</param>
/// <param name="Strength">The intensity shifted left by ten, the numerator of each light's term.</param>
/// <param name="Intensity">The 1024-byte intensity table.</param>
/// <param name="Colour">The 256-byte colour table.</param>
internal sealed record ThpsParkLightField(IReadOnlyList<(int X, int Z)> Lights, int Strength, byte[] Intensity, byte[] Colour)
{
    /// <summary>The colour byte the editor stores for a corner at world X and Z.</summary>
    internal byte At(int x, int z)
    {
        var sum = 0;
        foreach (var light in Lights)
        {
            int dx = unchecked((short)(x - light.X));
            int dz = unchecked((short)(z - light.Z));
            var squared = (dx * dx) + (dz * dz);
            var index = squared == 0 ? Intensity.Length - 1 : Math.Min(Intensity.Length - 1, Strength / squared);
            sum += Intensity[index];
        }

        return Colour[Math.Min(sum, Colour.Length - 1)];
    }
}
