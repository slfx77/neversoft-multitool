using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gbc;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.CLI;

/// <summary>Opens a loose cartridge or the only cartridge member of an explicit ZIP.</summary>
internal static class GbcCartridgeInput
{
    internal static Stream Open(string path, CancellationToken token, Predicate<long>? acceptsZipLength = null)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        var archive = ArchiveAssetBackend.TryOpenIncludingZip(path) ??
                      throw new InvalidDataException("Could not open the GBC cartridge ZIP.");
        var owner = archive.FileSystem;
        Stream? cursor = null;
        try
        {
            var cartridges = archive.Entries
                .Where(static entry => entry.Name.EndsWith(".gbc", StringComparison.OrdinalIgnoreCase))
                .Take(2).ToArray();
            if (archive.Type != ArchiveAssetType.Zip || cartridges is not [var cartridge])
            {
                throw new InvalidDataException("The ZIP must contain exactly one .gbc cartridge.");
            }

            if (cartridge.Size is < 32768 or > GbcCartridgeHeader.MaximumRomBytes ||
                cartridge.CompressedSize > int.MaxValue || acceptsZipLength?.Invoke(cartridge.Size) == false)
            {
                throw new InvalidDataException("Unsupported GBC cartridge extent");
            }

            cursor = owner.OpenRead(cartridge, token);
            return new OwnedReadStream(cursor, owner);
        }
        catch
        {
            try
            {
                cursor?.Dispose();
            }
            finally
            {
                owner.Dispose();
            }

            throw;
        }
    }
}
