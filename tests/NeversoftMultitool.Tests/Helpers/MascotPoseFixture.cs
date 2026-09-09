namespace NeversoftMultitool.Tests.Helpers;

internal static class MascotPoseFixture
{
    internal static byte[] Build(bool collapseRoot = false)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("MT\u0005\0"u8);
        writer.Write((ushort)1);
        writer.Write((ushort)2);
        foreach (var count in new ushort[]
                     { (ushort)(collapseRoot ? 1 : 0), (ushort)(collapseRoot ? 0 : 1), 0, 0, 0, 0, 1, 0 })
        {
            writer.Write(count);
        }

        writer.Write(12345u);
        writer.Write((ushort)10);
        writer.Write((byte)(collapseRoot ? 0 : 1)); // Root zero affine or identity.
        if (collapseRoot)
        {
            writer.Write(new byte[24]);
        }

        writer.Write((byte)6); // Child translation, axis and roll tracks.
        writer.Write((ushort)2);
        writer.Write((ushort)0);
        Shorts(0, 0, 0);
        writer.Write((ushort)10);
        Shorts(4, 0, 0);
        writer.Write((ushort)1);
        writer.Write((ushort)0);
        Shorts(0, 0, 4096);
        writer.Write((ushort)1);
        writer.Write((ushort)0);
        Shorts(0);
        writer.Write((ushort)2);
        writer.Write((ushort)0);
        writer.Write(0u);
        writer.Write((ushort)5);
        writer.Write(2u);
        writer.Write(Enumerable.Range(0, 20).Select(value => (byte)(255 - value)).ToArray());
        return stream.ToArray();

        void Shorts(params short[] values)
        {
            foreach (var value in values)
            {
                writer.Write(value);
            }
        }
    }
}