using NeversoftMultitool.Tests.Core.Formats.Video;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Owns small XA compatibility inputs and isolated reference and source-conversion outputs.</summary>
internal sealed class XaStreamConversionFixture : IDisposable
{
    internal const int SectorBytes = 2336;
    internal const int SamplesPerSector = 4032;
    private readonly VideoConversionTestDirectory _owner = new();

    /// <summary>Creates two owned output directories without touching the external audio corpus.</summary>
    internal XaStreamConversionFixture()
    {
        Expected = Path.Combine(_owner.Path, "expected");
        Actual = Path.Combine(_owner.Path, "actual");
        Directory.CreateDirectory(Expected);
        Directory.CreateDirectory(Actual);
    }

    /// <summary>Gets the owner directory for a small physical input fixture.</summary>
    internal string Root => _owner.Path;
    /// <summary>Gets the unchanged byte decoder's destination.</summary>
    internal string Expected { get; }
    /// <summary>Gets the source converter's destination.</summary>
    internal string Actual { get; }

    /// <summary>
    ///     Builds nonzero predictors, later sectors that switch between mono and stereo at the channel's one rate,
    ///     and interleaved channel order. Channel 7 opens mono and turns stereo, as Spider-Man's COMPILED.XA does.
    /// </summary>
    /// <param name="kind">The mono, stereo, multichannel, mixed-rate or raw case.</param>
    /// <returns>A small complete XA input.</returns>
    internal static byte[] Create(string kind) => kind switch
    {
        "mono" => Join(Audio(2, 0, 0x21), Audio(2, 0, 0)),
        "stereo" => Join(Audio(2, 5, 0x43), Audio(2, 4, 0)),
        "multichannel" => Join(Audio(7, 0, 0x21), Audio(2, 0, 0x43), Audio(5, 5, 0x65),
            NonAudio(), Audio(2, 0, 0), Audio(7, 1, 0), Audio(5, 4, 0)),
        "mixed-rate" => Join(Audio(2, 0, 0x21), Audio(2, 4, 0)),
        "raw" => Raw(),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    /// <summary>Creates a repeated XA subheader and eighteen filter-one groups with retained predictor history.</summary>
    /// <param name="channel">The original channel identity.</param>
    /// <param name="coding">The sector's coding byte.</param>
    /// <param name="packedSamples">Two signed ADPCM nibbles repeated in the payload.</param>
    /// <returns>One normalized audio sector.</returns>
    internal static byte[] Audio(byte channel, byte coding, byte packedSamples)
    {
        var sector = new byte[SectorBytes];
        sector[0] = 1;
        sector[1] = channel;
        sector[2] = 0x64;
        sector[3] = coding;
        sector.AsSpan(0, 4).CopyTo(sector.AsSpan(4));
        for (var group = 0; group < 18; group++)
        {
            var offset = 8 + group * 128;
            sector.AsSpan(offset, 16).Fill(0x14);
            sector.AsSpan(offset + 16, 112).Fill(packedSamples);
        }
        return sector;
    }

    /// <summary>Concatenates only the supplied tiny sectors without modifying their individual bytes.</summary>
    /// <param name="sectors">Ordered complete sectors.</param>
    /// <returns>Their contiguous input representation.</returns>
    internal static byte[] Join(params byte[][] sectors) => sectors.SelectMany(sector => sector).ToArray();

    /// <summary>Lists every installed or staged file, using relative paths to compare independent output roots.</summary>
    /// <param name="directory">The fixture-owned output root.</param>
    /// <returns>Sorted relative paths, including any unexpectedly retained stage.</returns>
    internal static string[] Files(string directory) => Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(directory, path)).Order(StringComparer.Ordinal).ToArray();

    /// <summary>Creates a non-audio sector whose otherwise valid header must not add a channel or samples.</summary>
    /// <returns>A sector with both repeated audio flags cleared.</returns>
    private static byte[] NonAudio()
    {
        var sector = Audio(30, 0, 0x77);
        sector[2] &= 0xfb;
        sector[6] = sector[2];
        return sector;
    }

    /// <summary>Creates three raw stereo groups with predictor history crossing a zero-input group boundary.</summary>
    /// <returns>An integral non-sector-aligned raw XA input.</returns>
    private static byte[] Raw()
    {
        var data = new byte[3 * 128];
        for (var group = 0; group < 3; group++)
        {
            data.AsSpan(group * 128, 16).Fill(0x14);
        }
        data.AsSpan(16, 112).Fill(0x43);
        return data;
    }

    /// <summary>Removes only verified descendants of the owned scratch root, then retires its flat owner.</summary>
    public void Dispose()
    {
        DeleteOwned(Expected);
        DeleteOwned(Actual);
        _owner.Dispose();
    }

    /// <summary>Checks resolved containment before deleting this test's nested outputs.</summary>
    /// <param name="directory">One exact output directory owned by this fixture.</param>
    private void DeleteOwned(string directory)
    {
        var target = Path.GetFullPath(directory);
        var prefix = Path.GetFullPath(_owner.Path) + Path.DirectorySeparatorChar;
        Assert.StartsWith(prefix, target, StringComparison.OrdinalIgnoreCase);
        if (Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }
    }
}
