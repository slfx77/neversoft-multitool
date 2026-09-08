using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>
///     Pins DHJ's explicit HED name/size ownership independently of DSP header
///     acceptance. Reads only one fixed metadata file, not the WAD or loose payloads.
///     This proves indexed population matching, not WAD payload identity/decoding.
/// </summary>
internal static class WiiDspDhjIndexProof
{
    private const int HeaderLength = 350_192;
    private const int EntryCount = 6_578;
    private const string HeaderSha256 = "9194093A42662991AC2650FA8AD67759EFD108E5D34328F42A710DA94199CBF3";

    internal static void AssertMatches(
        string buildRoot, IReadOnlyDictionary<string, int> relativeDspFiles, ITestOutputHelper output)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(buildRoot);
        ArgumentNullException.ThrowIfNull(relativeDspFiles);
        ArgumentNullException.ThrowIfNull(output);
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        Assert.Equal(EntryCount, relativeDspFiles.Count);
        // Enforce exact normalized names even when the caller's dictionary
        // happens to use a case-insensitive comparer.
        var remaining = relativeDspFiles.ToDictionary(static pair => pair.Key, static pair => pair.Value,
            StringComparer.Ordinal);
        var path = Path.Combine(buildRoot, "streams", "streamsn.hed");
        Assert.True(File.Exists(path), $"Missing fixed DHJ ownership index: {path}");
        byte[] hed;
        using (var input = File.OpenRead(path))
        {
            Assert.Equal(HeaderLength, input.Length);
            hed = new byte[HeaderLength];
            input.ReadExactly(hed);
        }

        Assert.Equal(HeaderSha256, Convert.ToHexString(SHA256.HashData(hed)));

        var position = 0;
        var count = 0;
        var ended = false;
        long expectedSector = 0;
        long totalBytes = 0;
        while (position + 4 <= hed.Length)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var sector = BinaryPrimitives.ReadUInt32LittleEndian(hed.AsSpan(position));
            position += 4;
            if (sector == uint.MaxValue)
            {
                ended = true;
                break;
            }

            Assert.True(position + 4 <= hed.Length, "Incomplete DHJ HED entry size.");
            var rawSize = BinaryPrimitives.ReadUInt32LittleEndian(hed.AsSpan(position));
            position += 4;
            Assert.Equal(0u, rawSize & 0x80000000); // External/NO_WAD entries are not this population.
            Assert.InRange(rawSize, 1u, (uint)int.MaxValue);
            Assert.Equal(0u, sector & 0xFF000000); // Never discard a foreign disc-region tag.
            Assert.Equal(expectedSector, sector);
            expectedSector = checked(sector + (rawSize + 2047L) / 2048);
            totalBytes += rawSize;

            var nameStart = position;
            while (position < hed.Length && hed[position] != 0)
            {
                Assert.True(position - nameStart < 1024, "Unbounded DHJ HED name.");
                Assert.InRange(hed[position], (byte)0x20, (byte)0x7E);
                position++;
            }

            Assert.True(position < hed.Length && position > nameStart, "Missing DHJ HED name terminator.");
            var name = Encoding.ASCII.GetString(hed, nameStart, position - nameStart);
            Assert.StartsWith(@"\streams\", name, StringComparison.Ordinal);
            Assert.Equal(name.ToLowerInvariant(), name);
            Assert.Equal("", Path.GetExtension(name));
            var normalized = name.Replace('\\', '/').TrimStart('/');
            Assert.DoesNotContain(normalized.Split('/'), static component => component is "" or "." or "..");
            var relativePath = "streams/streamsn/" + normalized;
            Assert.True(remaining.Remove(relativePath, out var actualSize),
                $"DHJ HED name is missing, differently cased, or duplicated: {relativePath}");
            Assert.Equal(checked((int)rawSize), actualSize);
            position++;
            while ((position & 3) != 0)
            {
                Assert.True(position < hed.Length, "Incomplete DHJ HED name padding.");
                Assert.Equal((byte)0, hed[position++]);
            }

            count++;
        }

        Assert.True(ended, "DHJ HED lacks the terminal sentinel.");
        Assert.Equal(hed.Length, position);
        Assert.Equal(EntryCount, count);
        Assert.Empty(remaining);
        Assert.Equal(124_295_712L, totalBytes);
        output.WriteLine($"DHJ HED ownership: {count} exact loose names/sizes, {totalBytes} payload bytes; " +
                         $"HED SHA256 {HeaderSha256}. Metadata population proof, not WAD payload decoding.");
    }
}