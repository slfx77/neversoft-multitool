// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Reads the Santa Monica sky geometry colour from its owning retail WorldZone script.</summary>
internal static class Ps2WorldzoneSkyColour
{
    private const string ScriptPath = "worlds/worldzones/z_sm/z_sm_scripts.qb.ps2";
    private static readonly uint ScriptType = QbChecksum.HashLower(".sqb");
    private static readonly uint ScriptKey = QbChecksum.HashLower(@"worlds\worldzones\z_sm\z_sm_scripts.qb");

    internal static uint? TryRead(byte[] pakBytes, WorldzoneTimeOfDay time, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(pakBytes);
        token.ThrowIfCancellationRequested();
        // All keeps the normal inspection geometry selection and uses the afternoon sky for comparison.
        var preset = time switch
        {
            WorldzoneTimeOfDay.Day or WorldzoneTimeOfDay.All => "z_sm_tod_afternoon_sky",
            WorldzoneTimeOfDay.Night => "z_sm_tod_night_sky",
            _ => null
        };
        if (preset is null)
        {
            return null;
        }
        try
        {
            var matches = PakArchive.GetTypedEntries(pakBytes).Where(pair => pair.TypeHash == ScriptType &&
                pair.Entry.PakAssetChecksum == ScriptKey).Select(static pair => pair.Entry).Take(2).ToArray();
            token.ThrowIfCancellationRequested();
            if (matches is not [var entry] || !entry.FullName.Equals(ScriptPath, StringComparison.OrdinalIgnoreCase) ||
                entry.InCompanion || entry.Offset < 0 || entry.Size <= 0 || entry.Offset > pakBytes.LongLength - entry.Size)
            {
                return null;
            }
            using var input = new MemoryStream(pakBytes, checked((int)entry.Offset), checked((int)entry.Size), false);
            var script = new Thps3ProQb(QbFile.Parse(input, entry.FullName, token), token);
            var sky = script.RequireGlobal(preset);
            var r = sky.Require("sky_red").Integer;
            var g = sky.Require("sky_green").Integer;
            var b = sky.Require("sky_blue").Integer;
            token.ThrowIfCancellationRequested();
            if (r is < 0 or > 255 || g is < 0 or > 255 || b is < 0 or > 255)
            {
                return null;
            }
            // SLUS_212.95 0x177534-50 packs script RGB and neutral GS alpha into the sky record.
            return 0x80000000u | (uint)b << 16 | (uint)g << 8 | (uint)r;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or ArgumentException
                                      or OverflowException or IndexOutOfRangeException)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }
}
