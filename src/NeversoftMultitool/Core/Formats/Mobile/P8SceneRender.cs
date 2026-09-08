namespace NeversoftMultitool.Core.Formats.Mobile;

public sealed record P8SceneRender(byte[] Backdrop, IReadOnlyList<byte[]> Layers, byte[] Composite);
