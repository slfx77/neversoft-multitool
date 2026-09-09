using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Core.Formats.Texture.Ps2Scene.ZoneTex;

internal static class ThawZoneTexMdlSupport
{
    public static List<ThawZoneTexFile.MdlGsTextureState> ExtractTextureStatesFromMdl(byte[] mdlData)
    {
        var textureStates = new List<ThawZoneTexFile.MdlGsTextureState>();
        if (!Ps2GeomFile.IsPakMdl(mdlData))
        {
            return textureStates;
        }

        var scene = Ps2GeomFile.ParsePakMdl(mdlData);
        var seen = new HashSet<ThawZoneTexFile.MdlGsTextureState>();
        foreach (var leaf in scene.Leaves)
        {
            if (leaf.DmaTex0 == 0)
            {
                continue;
            }

            var state = new ThawZoneTexFile.MdlGsTextureState(
                leaf.DmaTex0,
                leaf.DmaTex1,
                leaf.DmaMipTbp1,
                leaf.DmaMipTbp2);
            if (seen.Add(state))
            {
                textureStates.Add(state);
            }
        }

        return textureStates;
    }

}
