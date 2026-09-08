namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record PgSceneRender(byte[] Backdrop, IReadOnlyList<byte[]> Layers, byte[] Composite);
