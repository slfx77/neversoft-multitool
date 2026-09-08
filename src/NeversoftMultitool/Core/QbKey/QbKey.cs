using System.Collections.Frozen;
using System.Globalization;

namespace NeversoftMultitool.Core.QbKey;

/// <summary>
///     Neversoft QBKey hash algorithm (reflected CRC-32) and name resolution.
///     Algorithm: polynomial 0xEDB88320, init 0xFFFFFFFF, no final XOR.
///     PS1/DC/Xbox-era games (Apocalypse through THPS2X) use case-sensitive hashing.
///     THUG+ era games lowercase input before hashing.
/// </summary>
public static class QbKey
{
    private static readonly uint[] Table = InitTable();
    private static readonly FrozenDictionary<uint, string> KnownNames = LoadKnownNames();

    /// <summary>
    ///     Hash a name using case-sensitive reflected CRC-32.
    ///     This is the correct algorithm for PS1/DC/Xbox-era Neversoft games
    ///     (Apocalypse, Spider-Man, THPS1, THPS2, THPS2X).
    /// </summary>
    public static uint Hash(string name)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var ch in name)
        {
            crc = (crc >> 8) ^ Table[(crc ^ (byte)ch) & 0xFF];
        }

        return crc;
    }

    /// <summary>
    ///     Hash with lowercase normalization (THUG+ era convention).
    /// </summary>
    public static uint HashLower(string name)
    {
        return Hash(name.ToLowerInvariant());
    }

    public static string? TryResolve(uint hash)
    {
        return KnownNames.GetValueOrDefault(hash);
    }

    public static IReadOnlyDictionary<uint, string> GetAllKnownMappings()
    {
        return KnownNames;
    }

    private static uint[] InitTable()
    {
        const uint poly = 0xEDB88320u;
        var table = new uint[256];
        for (var i = 0u; i < 256; i++)
        {
            var crc = i;
            for (var j = 0; j < 8; j++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ poly : crc >> 1;
            }

            table[i] = crc;
        }

        return table;
    }

    private static FrozenDictionary<uint, string> LoadKnownNames()
    {
        var dict = new Dictionary<uint, string>();
        var assembly = typeof(QbKey).Assembly;
        var resources = assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith("QbKeyNames", StringComparison.Ordinal))
            .OrderBy(name => name.Equals("QbKeyNames.txt", StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(name => name, StringComparer.Ordinal);

        foreach (var resourceName in resources)
        {
            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream == null)
            {
                continue;
            }

            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                // Format: name=0xHASH
                var eq = line.IndexOf('=');
                if (eq < 1 || eq >= line.Length - 1)
                {
                    continue;
                }

                var name = line[..eq];
                var hashStr = line[(eq + 1)..];
                if (uint.TryParse(hashStr.AsSpan(2), NumberStyles.HexNumber, null, out var hash))
                {
                    dict.TryAdd(hash, name);
                }
            }
        }

        return dict.ToFrozenDictionary();
    }
}
