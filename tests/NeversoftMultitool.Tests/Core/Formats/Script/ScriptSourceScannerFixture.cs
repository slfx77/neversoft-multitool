using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Script;

/// <summary>Authors tiny script containers without a private corpus or archive extraction.</summary>
internal sealed class ScriptSourceScannerFixture : IDisposable
{
    private readonly VideoConversionTestDirectory _directory = new();
    private readonly HashSet<string> _subdirectories = [];

    /// <summary>The exact directory owned by this fixture.</summary>
    internal string DirectoryPath => _directory.Path;

    /// <summary>Writes a synthetic input and tracks its parent directories for cleanup.</summary>
    internal async Task<string> WriteFileAsync(string relativePath, byte[] bytes, CancellationToken token)
    {
        var path = Path.GetFullPath(relativePath, DirectoryPath);
        if (!path.StartsWith(DirectoryPath + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ArgumentOutOfRangeException(nameof(relativePath));
        }
        var parent = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(parent);
        while (parent != DirectoryPath && _subdirectories.Add(parent))
        {
            parent = Path.GetDirectoryName(parent)!;
        }
        await File.WriteAllBytesAsync(path, bytes, token);
        return path;
    }

    /// <summary>Builds real roots omitted by the legacy tab backend, preserving each format's actual naming rules.</summary>
    internal Task<string> WriteFamilyAsync(string family, CancellationToken token)
    {
        (string Name, byte[] Data)[] scripts =
        [
            ("scripts/menu.qb.ps2", [0]),
            ("ignored.qb.tmp", [9]),
            ("levels/start.trg.n64", BuildTerminatorTrg())
        ];
        return family switch
        {
            "ddx" => WriteFileAsync("scripts.ddx", BuildDdx(scripts), token),
            "bon" => WriteFileAsync("textures.bon", BuildBon(), token),
            "zip" => WriteFileAsync("scripts.zip.wpc", BuildQZip(scripts), token),
            "cut" => WriteFileAsync("scene.cut.ps2", BuildCut(), token),
            _ => throw new ArgumentOutOfRangeException(nameof(family))
        };
    }

    /// <summary>Authors PRE v3 stored entries, including repeated names with independent payload ranges.</summary>
    internal static byte[] BuildPre(params (string Name, byte[] Data)[] files)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write(0);
        writer.Write(0xABCD0003u);
        writer.Write(files.Length);
        foreach (var (name, data) in files)
        {
            var nameBytes = Encoding.ASCII.GetBytes(name + "\0");
            writer.Write(data.Length);
            writer.Write(0);
            writer.Write(checked((short)nameBytes.Length));
            writer.Write((short)0);
            writer.Write(0u);
            writer.Write(nameBytes);
            writer.Write(data);
            writer.Write(new byte[(4 - data.Length % 4) % 4]);
        }
        var bytes = stream.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(bytes, bytes.Length);
        return bytes;
    }

    /// <summary>Authors one independently parseable TRG terminator node.</summary>
    internal static byte[] BuildTerminatorTrg()
    {
        var bytes = new byte[18];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 0x4752545F);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 0x00010002);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(16), 255);
        return bytes;
    }

    /// <summary>Deletes only files and directories created by this fixture, without a recursive filesystem operation.</summary>
    public void Dispose()
    {
        foreach (var directory in _subdirectories.OrderByDescending(static path => path.Length))
        {
            foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
            {
                File.Delete(path);
            }
            Directory.Delete(directory, recursive: false);
        }
        _directory.Dispose();
    }

    /// <summary>Writes the DDX bounded fixed-width name table and its contiguous stored payload region.</summary>
    private static byte[] BuildDdx((string Name, byte[] Data)[] files)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        var dataOffset = 16 + files.Length * 264;
        writer.Write(0u);
        writer.Write(dataOffset + files.Sum(static file => file.Data.Length));
        writer.Write(dataOffset);
        writer.Write(files.Length);
        var offset = 0;
        foreach (var (name, data) in files)
        {
            writer.Write(offset);
            writer.Write(data.Length);
            var nameBytes = Encoding.ASCII.GetBytes(name);
            writer.Write(nameBytes);
            writer.Write(new byte[256 - nameBytes.Length]);
            offset += data.Length;
        }
        foreach (var file in files)
        {
            writer.Write(file.Data);
        }
        return stream.ToArray();
    }

    /// <summary>Writes a BON v4 texture whose script-like stem must still remain a non-script DDS entry.</summary>
    private static byte[] BuildBon()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write("Bon\0"u8);
        writer.Write(4u);
        writer.Write(1u);
        writer.Write((ushort)0);
        writer.Write(new byte[12]);
        writer.Write((byte)1);
        var name = "texture.qb"u8.ToArray();
        writer.Write(checked((ushort)name.Length));
        writer.Write(name);
        writer.Write(new byte[3]);
        writer.Write(4u);
        writer.Write("DDS "u8);
        return stream.ToArray();
    }

    /// <summary>Writes local QZip records without a central directory, which the production local-header reader supports.</summary>
    private static byte[] BuildQZip((string Name, byte[] Data)[] files)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        foreach (var (name, data) in files)
        {
            var nameBytes = Encoding.UTF8.GetBytes(name);
            writer.Write(0x04034B50u);
            writer.Write((ushort)20);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write((ushort)0);
            writer.Write(0u);
            writer.Write(data.Length);
            writer.Write(data.Length);
            writer.Write(checked((ushort)nameBytes.Length));
            writer.Write((ushort)0);
            writer.Write(nameBytes);
            writer.Write(data);
        }
        return stream.ToArray();
    }

    /// <summary>Writes the CUT singleton QB role followed by one valid end-of-file token.</summary>
    private static byte[] BuildCut()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write(1);
        writer.Write(1);
        writer.Write(24);
        writer.Write(1);
        writer.Write(0u);
        writer.Write(0x2BBEA5C3u);
        writer.Write((byte)0);
        return stream.ToArray();
    }
}
