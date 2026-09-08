using NeversoftMultitool.Core.Settings;

namespace NeversoftMultitool.Core.Formats.Audio;

internal sealed record MidiRenderOptions(string? LibraryPath, string? SoundFontPath)
{
    public string CacheIdentity => $"{Identity(LibraryPath)}|{Identity(SoundFontPath)}";

    public static MidiRenderOptions FromSettings()
    {
        return new MidiRenderOptions(UserSettings.FluidSynthLibraryPath, UserSettings.MidiSoundFontPath);
    }

    private static string Identity(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "unconfigured";
        }

        try
        {
            var file = new FileInfo(path);
            return $"{file.FullName}:{(file.Exists ? file.Length : -1)}:{file.LastWriteTimeUtc.Ticks}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return path;
        }
    }
}
