using System.Globalization;
using Microsoft.Win32;
using Slfx77.Multitool.Core.Settings;

namespace NeversoftMultitool.Core.Settings;

/// <summary>Stores workflow options portably and imports the former Windows registry values once.</summary>
public static class UserSettings
{
    private const string DefaultSubKeyPath = @"Software\NeversoftMultitool";
    private const string BlenderPathValueName = "BlenderPath";
    private const string PlayerVolumeValueName = "PlayerVolume";
    private const string MidiSoundFontPathValueName = "MidiSoundFontPath";
    private const string FluidSynthLibraryPathValueName = "FluidSynthLibraryPath";
    private static readonly Lock Sync = new();
    private static WorkflowSettingsStore _store = CreateStore(null, DefaultSubKeyPath);

    /// <summary>Gets the portable settings file path for user-facing diagnostics.</summary>
    public static string StorageDescription
    {
        get { lock (Sync) { return _store.StoragePath; } }
    }

    /// <summary>Gets or sets the explicit Blender executable, or null to retain automatic discovery.</summary>
    public static string? BlenderPath
    {
        get => ReadPath(BlenderPathValueName);
        set => WritePath(BlenderPathValueName, value);
    }

    /// <summary>Gets or sets shared audio/video preview volume in the range zero through one, defaulting to one.</summary>
    public static double PlayerVolume
    {
        get
        {
            lock (Sync)
            {
                return _store.Load().TryGetValue(PlayerVolumeValueName, out var raw) &&
                    double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                    ? NormalizePlayerVolume(value) : 1.0;
            }
        }
        set
        {
            var normalized = NormalizePlayerVolume(value);
            lock (Sync)
            {
                if (Math.Abs(PlayerVolume - normalized) < 0.0005) { return; }
                _store.Set(PlayerVolumeValueName, normalized.ToString("R", CultureInfo.InvariantCulture));
            }
            Changed?.Invoke();
        }
    }

    /// <summary>Gets or sets the explicit SoundFont bank for MIDI audition, or null when unconfigured.</summary>
    public static string? MidiSoundFontPath
    {
        get => ReadPath(MidiSoundFontPathValueName);
        set => WritePath(MidiSoundFontPathValueName, value);
    }

    /// <summary>Gets or sets the explicit native FluidSynth library, or null when unconfigured.</summary>
    public static string? FluidSynthLibraryPath
    {
        get => ReadPath(FluidSynthLibraryPathValueName);
        set => WritePath(FluidSynthLibraryPathValueName, value);
    }

    /// <summary>Reads an optional path from the portable snapshot.</summary>
    /// <param name="name">The invariant workflow setting name.</param>
    /// <returns>The stored nonblank value, or null when unconfigured.</returns>
    private static string? ReadPath(string name)
    {
        lock (Sync)
        {
            return _store.Load().TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;
        }
    }

    /// <summary>Stores a trimmed explicit path and notifies listeners only after publication.</summary>
    /// <param name="name">The invariant workflow setting name.</param>
    /// <param name="value">The path, or null/blank to remove the option.</param>
    private static void WritePath(string name, string? value)
    {
        lock (Sync) { _store.Set(name, string.IsNullOrWhiteSpace(value) ? null : value.Trim()); }
        Changed?.Invoke();
    }

    /// <summary>Converts NaN to the default volume and clamps all other inputs to the supported range.</summary>
    /// <param name="value">The requested or persisted volume.</param>
    /// <returns>A finite value between zero and one.</returns>
    internal static double NormalizePlayerVolume(double value) => double.IsNaN(value) ? 1.0 : Math.Clamp(value, 0.0, 1.0);

    /// <summary>Raised on the writing thread after a successfully stored option change.</summary>
    public static event Action? Changed;

    /// <summary>Creates a portable store whose optional importer only reads recognized string values.</summary>
    /// <param name="path">An explicit settings path, or null for the platform's user configuration directory.</param>
    /// <param name="legacySubKey">The legacy registry key, or null to disable import.</param>
    /// <returns>A store with no eager filesystem or registry access.</returns>
    private static WorkflowSettingsStore CreateStore(string? path, string? legacySubKey)
    {
        path ??= Path.Combine(Path.GetDirectoryName(SettingsLocation.ForApplication("NeversoftMultitool"))!, "workflow.json");
        return new WorkflowSettingsStore(path, legacySubKey is null ? null : () => ReadLegacy(legacySubKey));
    }

    /// <summary>Reads recognized legacy settings without creating, deleting, or updating registry values.</summary>
    /// <param name="subKey">The HKCU subkey used by the former application.</param>
    /// <returns>Recognized strings, empty on non-Windows platforms or when the legacy key is absent.</returns>
    private static Dictionary<string, string> ReadLegacy(string subKey)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!OperatingSystem.IsWindows()) { return values; }
        using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
        if (key is null) { return values; }
        foreach (var name in new[] { BlenderPathValueName, PlayerVolumeValueName, MidiSoundFontPathValueName, FluidSynthLibraryPathValueName })
        {
            if (key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string value)
            {
                values.Add(name, value);
            }
        }
        return values;
    }

    /// <summary>Redirects tests to isolated storage; null restores the ordinary application store.</summary>
    /// <param name="path">The test's private JSON file, or null to restore normal storage.</param>
    /// <param name="legacySubKey">An optional test-owned registry key for migration checks.</param>
    internal static void OverrideStorageForTesting(string? path, string? legacySubKey = null)
    {
        lock (Sync) { _store = CreateStore(path, path is null ? DefaultSubKeyPath : legacySubKey); }
    }
}
