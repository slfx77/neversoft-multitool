using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.CLI;

/// <summary>Shared loose-file and archive-carrier protection for OTA output plans.</summary>
internal static class NokiaOtaOutputProtection
{
    internal static bool IsCandidate(string path)
    {
        if (Path.GetExtension(path).Equals(".ott", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!MobileAudioFormatSupport.NeedsContentProbe(path))
        {
            return false;
        }

        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[3];
            return stream.ReadAtLeast(header, header.Length, false) == header.Length
                   && NokiaOtaAudio.HasMagic(header);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static void Preflight(IEnumerable<AssetSource> sources, IEnumerable<string> destinations,
        CancellationToken token = default)
    {
        var outputs = destinations.ToArray();
        if (outputs.Length == 0)
        {
            return;
        }

        var paths = sources.Select(source => source.FileSystemPath
                                             ?? (source as ArchiveAssetSource)?.Backend.ArchivePath)
            .Where(path => path != null).Select(path => Path.GetFullPath(path!))
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToArray();
        // Include adjacent originals even if they were not selected as audio.
        var allSources = new HashSet<string>(paths,
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var directory in paths.Select(Path.GetDirectoryName).Distinct())
        {
            token.ThrowIfCancellationRequested();
            if (directory != null)
            {
                foreach (var path in Directory.EnumerateFiles(directory))
                {
                    allSources.Add(path);
                }
            }
        }

        var prepared = SourceSafeOutputFile.PrepareSources(allSources, token);
        foreach (var destination in outputs)
        {
            token.ThrowIfCancellationRequested();
            prepared.RejectAliases(destination);
        }
    }
}
