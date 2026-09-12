using Microsoft.Win32;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Settings;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks explicit-path precedence, portable workflow options, and non-destructive registry migration.</summary>
[Collection("User settings")]
public sealed class BlenderLocatorTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Nmt-settings-" + Guid.NewGuid().ToString("N"));
    private readonly string _settingsPath;
    private int _notifications;

    /// <summary>Redirects the application facade to an isolated file before any setting is read.</summary>
    public BlenderLocatorTests()
    {
        Directory.CreateDirectory(_directory);
        _settingsPath = Path.Combine(_directory, "workflow.json");
        UserSettings.OverrideStorageForTesting(_settingsPath);
    }

    /// <summary>An explicit existing executable overrides a stale saved path.</summary>
    [Fact]
    public void Resolve_ExplicitFile_ReturnsThatFile()
    {
        var executable = Path.Combine(_directory, "blender.exe");
        File.WriteAllBytes(executable, [0]);
        UserSettings.BlenderPath = Path.Combine(_directory, "missing");
        Assert.Equal(executable, BlenderLocator.Resolve(executable, out var reason));
        Assert.Equal("", reason);
    }

    /// <summary>An explicit installation directory finds its executable.</summary>
    [Fact]
    public void Resolve_ExplicitInstallDirectory_FindsExecutableInside()
    {
        var executable = Path.Combine(_directory, "blender.exe");
        File.WriteAllBytes(executable, [0]);
        Assert.Equal(executable, BlenderLocator.Resolve(_directory, out _));
    }

    /// <summary>A missing explicit path is reported without falling back to a saved executable.</summary>
    [Fact]
    public void Resolve_ExplicitMissingPath_FailsNamingThatPath()
    {
        var missing = Path.Combine(_directory, "missing", "blender.exe");
        Assert.Null(BlenderLocator.Resolve(missing, out var reason));
        Assert.Contains(missing, reason, StringComparison.Ordinal);
    }

    /// <summary>A stale saved path identifies the option and its portable storage location.</summary>
    [Fact]
    public void Resolve_SavedSettingMissing_FailsNamingThatPath()
    {
        var missing = Path.Combine(_directory, "missing", "blender.exe");
        UserSettings.BlenderPath = missing;
        Assert.Null(BlenderLocator.Resolve(null, out var reason));
        Assert.Contains(missing, reason, StringComparison.Ordinal);
        Assert.Contains(_settingsPath, reason, StringComparison.Ordinal);
    }

    /// <summary>All explicit workflow paths persist across store instances on every platform.</summary>
    [Fact]
    public void UserSettings_PathsRoundTripThroughPortableStorage()
    {
        UserSettings.Changed += CountNotification;
        try
        {
            Assert.Null(UserSettings.BlenderPath);
            UserSettings.BlenderPath = "  blender-path  ";
            UserSettings.MidiSoundFontPath = "bank.sf2";
            UserSettings.FluidSynthLibraryPath = "fluid-library";
            UserSettings.OverrideStorageForTesting(_settingsPath);
            Assert.Equal("blender-path", UserSettings.BlenderPath);
            Assert.Equal("bank.sf2", UserSettings.MidiSoundFontPath);
            Assert.Equal("fluid-library", UserSettings.FluidSynthLibraryPath);
            Assert.Equal(3, _notifications);
            UserSettings.BlenderPath = null;
            Assert.Null(UserSettings.BlenderPath);
            Assert.Equal(4, _notifications);
        }
        finally { UserSettings.Changed -= CountNotification; }
    }

    /// <summary>Non-finite volume input cannot escape the supported finite range.</summary>
    [Theory]
    [InlineData(double.NaN, 1.0)]
    [InlineData(double.PositiveInfinity, 1.0)]
    [InlineData(double.NegativeInfinity, 0.0)]
    [InlineData(-0.25, 0.0)]
    [InlineData(0.25, 0.25)]
    [InlineData(1.25, 1.0)]
    public void NormalizePlayerVolume_MapsNaNAndClampsOtherValues(double value, double expected)
    {
        var normalized = UserSettings.NormalizePlayerVolume(value);
        Assert.True(double.IsFinite(normalized));
        Assert.Equal(expected, normalized);
    }

    /// <summary>Volume persistence is invariant, normalized, and does not notify for unchanged values.</summary>
    [Fact]
    public void UserSettings_PlayerVolume_NormalizesNaNToDefault()
    {
        UserSettings.Changed += CountNotification;
        try
        {
            UserSettings.PlayerVolume = 0.25;
            UserSettings.PlayerVolume = 0.25;
            Assert.Equal(0.25, UserSettings.PlayerVolume);
            Assert.Equal(1, _notifications);
            UserSettings.PlayerVolume = double.NaN;
            Assert.Equal(1.0, UserSettings.PlayerVolume);
            Assert.Equal(2, _notifications);
            var store = new WorkflowSettingsStore(_settingsPath);
            Assert.Equal("1", store.Load()["PlayerVolume"]);
            store.Set("PlayerVolume", "NaN");
            Assert.Equal(1.0, UserSettings.PlayerVolume);
            Assert.Equal(2, _notifications);
        }
        finally { UserSettings.Changed -= CountNotification; }
    }

    /// <summary>Windows migration imports only once and leaves every legacy value intact.</summary>
    [Fact]
    public void UserSettings_ImportsRegistryOnceWithoutUpdatingIt()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Legacy registry import requires Windows; portable storage tests run on all platforms.");
            return;
        }
        var subKey = @"Software\Nmt-Migration-Test-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var legacy = Registry.CurrentUser.CreateSubKey(subKey))
            {
                legacy.SetValue("BlenderPath", "legacy-blender");
                legacy.SetValue("MidiSoundFontPath", "legacy.sf2");
                legacy.SetValue("FluidSynthLibraryPath", "legacy-library");
                legacy.SetValue("PlayerVolume", "0.4");
            }
            UserSettings.OverrideStorageForTesting(_settingsPath, subKey);
            Assert.Equal("legacy-blender", UserSettings.BlenderPath);
            Assert.Equal("legacy.sf2", UserSettings.MidiSoundFontPath);
            Assert.Equal("legacy-library", UserSettings.FluidSynthLibraryPath);
            Assert.Equal(0.4, UserSettings.PlayerVolume);
            UserSettings.BlenderPath = null;
            UserSettings.PlayerVolume = 0.8;
            UserSettings.OverrideStorageForTesting(_settingsPath, subKey);
            Assert.Null(UserSettings.BlenderPath);
            Assert.Equal(0.8, UserSettings.PlayerVolume);
            using var retained = Registry.CurrentUser.OpenSubKey(subKey);
            Assert.Equal("legacy-blender", retained?.GetValue("BlenderPath"));
            Assert.Equal("0.4", retained?.GetValue("PlayerVolume"));
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false); }
    }

    /// <summary>Restores the default facade and removes only the test-owned temporary directory.</summary>
    public void Dispose()
    {
        UserSettings.OverrideStorageForTesting(null);
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>Counts published setting notifications while remaining scoped to this test instance.</summary>
    private void CountNotification() => _notifications++;
}
