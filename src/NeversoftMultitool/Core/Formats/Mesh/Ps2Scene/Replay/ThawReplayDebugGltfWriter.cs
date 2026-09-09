using System.Numerics;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Replay;

internal static class ThawReplayDebugGltfWriter
{
    internal static string FormatKickReport(IReadOnlyList<ThawReplayKickExtractor.ExtractedKick> kicks)
    {
        var sb = new StringBuilder();
        sb.AppendLine(
            "KickIndex\tBatchIndex\tSetupIndex\tFirstCommandOffset\tAddress\tNloop\tFullStart\tFullEnd\tTriangles\tMeshes\tColor\tName");
        foreach (var kick in kicks)
        {
            var colorHex = GetKickColorHex(kick.KickIndex);
            sb.Append(kick.KickIndex).Append('\t')
                .Append(kick.BatchIndex).Append('\t')
                .Append(kick.SetupIndex).Append('\t')
                .Append("0x").Append(kick.FirstCommandOffset.ToString("X6")).Append('\t')
                .Append(kick.KickPacket.Address).Append('\t')
                .Append(kick.KickPacket.Nloop).Append('\t')
                .Append(kick.FullOutputWindow.Length > 0 ? kick.FullOutputWindow[0] : -1).Append('\t')
                .Append(kick.FullOutputWindow.Length > 0 ? kick.FullOutputWindow[^1] : -1).Append('\t')
                .Append(kick.TriangleCount).Append('\t')
                .Append(kick.Meshes.Length).Append('\t')
                .Append(colorHex).Append('\t')
                .Append(GetKickName(kick))
                .AppendLine();
        }

        return sb.ToString();
    }

    internal static string GetKickName(ThawReplayKickExtractor.ExtractedKick kick)
    {
        return
            $"kick_{kick.KickIndex:D3}_batch_{kick.BatchIndex:D3}_setup_{kick.SetupIndex:D2}_0x{kick.FirstCommandOffset:X6}_addr_{kick.KickPacket.Address}";
    }

    internal static string GetKickColorHex(int kickIndex)
    {
        var color = GetKickColor(kickIndex);
        var r = (int)Math.Round(color.X * 255f);
        var g = (int)Math.Round(color.Y * 255f);
        var b = (int)Math.Round(color.Z * 255f);
        return $"#{r:X2}{g:X2}{b:X2}";
    }

    private static Vector4 GetKickColor(int kickIndex)
    {
        var hue = (float)(kickIndex * 0.6180339887498949 % 1.0);
        var rgb = HsvToRgb(hue, 0.72f, 1.0f);
        return new Vector4(rgb, 1f);
    }

    private static Vector3 HsvToRgb(float hue, float saturation, float value)
    {
        var scaledHue = hue * 6f;
        var sector = (int)MathF.Floor(scaledHue);
        var fraction = scaledHue - sector;
        var p = value * (1f - saturation);
        var q = value * (1f - fraction * saturation);
        var t = value * (1f - (1f - fraction) * saturation);

        return sector switch
        {
            0 => new Vector3(value, t, p),
            1 => new Vector3(q, value, p),
            2 => new Vector3(p, value, t),
            3 => new Vector3(p, q, value),
            4 => new Vector3(t, p, value),
            _ => new Vector3(value, p, q)
        };
    }

}
