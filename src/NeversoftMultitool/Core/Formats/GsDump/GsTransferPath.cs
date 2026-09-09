using JetBrains.Annotations;

namespace NeversoftMultitool.Core.Formats.GsDump;

// Raw packet paths are validated with Enum.IsDefined and cast from their stored values.
[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.Members)]
internal enum GsTransferPath
{
    Path1Old = 0,
    Path2 = 1,
    Path3 = 2,
    Path1New = 3,
    Dummy = 4
}
