using System.IO.Compression;
using System.Text;
using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core;

/// <summary>Authors tiny independent archives inside an existing flat TestOutput directory owner.</summary>
internal sealed class ExploreArchiveOwnershipFixture : IDisposable
{
    private readonly VideoConversionTestDirectory _directory = new();

    /// <summary>The owned directory used as the replacement folder source in lifetime checks.</summary>
    internal string DirectoryPath => _directory.Path;

    /// <summary>Writes a plaintext HED table whose entries retain their supplied order, names and independent byte ranges.</summary>
    /// <param name="cancellationToken">Cancels the actual asynchronous fixture writes.</param>
    /// <param name="files">Small independently authored entries, including any duplicate full paths.</param>
    /// <returns>The physical WAD path consumed by the real archive reader.</returns>
    internal async Task<string> WriteWadAsync(CancellationToken cancellationToken,
        params (string Name, byte[] Data)[] files)
    {
        using var wad = new MemoryStream();
        using var hed = new MemoryStream();
        using (var writer = new BinaryWriter(hed, Encoding.ASCII, leaveOpen: true))
        {
            foreach (var (name, data) in files)
            {
                var offset = checked((uint)wad.Length);
                wad.Write(data);
                writer.Write(Encoding.ASCII.GetBytes(name + "\0"));
                writer.Write(new byte[(4 - hed.Length % 4) % 4]);
                writer.Write(offset);
                writer.Write(checked((uint)data.Length));
            }
            writer.Write((byte)0xFF);
        }
        var path = Path.Combine(DirectoryPath, "TEST.WAD");
        await File.WriteAllBytesAsync(path, wad.ToArray(), cancellationToken);
        await File.WriteAllBytesAsync(Path.Combine(DirectoryPath, "TEST.HED"), hed.ToArray(), cancellationToken);
        return path;
    }

    /// <summary>Writes a valid stored ZIP so legacy rejection cannot pass merely because the input is malformed.</summary>
    /// <param name="cancellationToken">Cancels entry and fixture writes.</param>
    /// <returns>The physical ZIP path recognized by the existing filesystem factory.</returns>
    internal async Task<string> WriteZipAsync(CancellationToken cancellationToken)
    {
        using var data = new MemoryStream();
        using (var archive = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true))
        {
            await using var entry = archive.CreateEntry("movie.sfd", CompressionLevel.NoCompression).Open();
            await entry.WriteAsync(new byte[] { 71, 72, 73 }, cancellationToken);
        }
        var path = Path.Combine(DirectoryPath, "fixture.zip");
        await File.WriteAllBytesAsync(path, data.ToArray(), cancellationToken);
        return path;
    }

    /// <summary>Removes only the flat fixture files and their exact owned directory after source owners have closed.</summary>
    public void Dispose()
    {
        _directory.Dispose();
    }
}
