using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.CLI;

internal sealed record PgSceneExportImage(string Kind, int Slot, int Index, string File, PgSceneImage Source);
