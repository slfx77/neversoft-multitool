using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skin;

internal struct GsRegisters
{
    public ulong Tex0 { get; set; }
    public uint Tex0Cbp { get; set; }
    public ulong Alpha1 { get; set; }
    public byte AlphaRef { get; set; }
    public Ps2GsSetupState? SetupState { get; set; }
}
