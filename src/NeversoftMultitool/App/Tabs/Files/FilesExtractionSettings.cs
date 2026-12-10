// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool;

/// <summary>
///     The settings of the Files Extraction page, as BMT's settings pane keeps them (AssetExtractionSettingsPane.cs):
///     which sections show, and the choices an Extract reads. A section shows only while a node of its kind is checked;
///     the Archives section shows while an archive is checked, and with Recursively extract archives on every section
///     shows, since the archives' contents are not known before they open. Nothing is remembered between sessions, as
///     in BMT: every Convert box and Recursively extract archives start off, and both "Do not convert common formats"
///     boxes start on.
/// </summary>
/// <remarks>
///     Converting a video needs ffmpeg, which is looked up once: while it is missing, Convert videos is off and
///     disabled and the ffmpeg notice stays open in the Video section, so checked videos are written as they are. The
///     Textures section's three options are read by the existing <see cref="TexturesExtractionSection" />. Use on the
///     UI thread.
/// </remarks>
internal sealed class FilesExtractionSettings : IDisposable
{
    private bool _disposed;
    private FilesExtractionKinds _kinds;
    private bool _started;

    // The page's named controls this collaborator reads and writes, each under its name in FilesExtractionPane.xaml.
    internal required Expander ArchivesSection { get; init; }
    internal required CheckBox RecursiveArchives { get; init; }
    internal required Expander TexturesSection { get; init; }
    internal required CheckBox ConvertTextures { get; init; }
    internal required CheckBox KeepCommonTextures { get; init; }
    internal required TexturesExtractionSection TextureOptions { get; init; }
    internal required Expander BitmapsSection { get; init; }
    internal required CheckBox ConvertBitmaps { get; init; }
    internal required CheckBox KeepCommonBitmaps { get; init; }
    internal required Expander AudioSection { get; init; }
    internal required CheckBox ConvertAudio { get; init; }
    internal required FilesVabRatePicker VabRate { get; init; }
    internal required Expander VideoSection { get; init; }
    internal required CheckBox ConvertVideos { get; init; }
    internal required InfoBar FfmpegNotice { get; init; }

    /// <summary>
    ///     Looks ffmpeg up once and, while it is missing, turns Convert videos off for good and opens the notice; then
    ///     follows Recursively extract archives. Shows no section until <see cref="Show" /> is called.
    /// </summary>
    internal void Start()
    {
        if (_disposed || _started)
        {
            return;
        }

        _started = true;
        var missing = SfdConverter.FindFfmpeg() is null;
        FfmpegNotice.IsOpen = missing;
        if (missing)
        {
            ConvertVideos.IsChecked = false;
            ConvertVideos.IsEnabled = false;
        }

        RecursiveArchives.Checked += OnRecursiveArchivesChanged;
        RecursiveArchives.Unchecked += OnRecursiveArchivesChanged;
        Show(FilesExtractionKinds.None);
    }

    /// <summary>Shows the sections for the kinds checked now.</summary>
    /// <param name="kinds">The kinds the checked nodes hold (<see cref="FilesChecks.CheckedKinds" />).</param>
    internal void Show(FilesExtractionKinds kinds)
    {
        if (_disposed)
        {
            return;
        }

        _kinds = kinds;
        var archives = (kinds & FilesExtractionKinds.Archive) != 0;
        var everything = archives && RecursiveArchives.IsChecked == true;
        ArchivesSection.Visibility = Visible(archives);
        TexturesSection.Visibility = Visible(everything || (kinds & FilesExtractionKinds.Texture) != 0);
        BitmapsSection.Visibility = Visible(everything || (kinds & FilesExtractionKinds.Bitmap) != 0);
        AudioSection.Visibility = Visible(everything || (kinds & FilesExtractionKinds.Audio) != 0);
        VideoSection.Visibility = Visible(everything || (kinds & FilesExtractionKinds.Video) != 0);
    }

    /// <summary>The choices as the person set them now, captured when Extract is pressed.</summary>
    /// <returns>The choices; Convert videos is off while ffmpeg is missing.</returns>
    internal FilesExtractionChoices Capture() => new(ConvertTextures.IsChecked == true,
        KeepCommonTextures.IsChecked == true, ConvertBitmaps.IsChecked == true, KeepCommonBitmaps.IsChecked == true,
        ConvertAudio.IsChecked == true, ConvertVideos.IsEnabled && ConvertVideos.IsChecked == true,
        RecursiveArchives.IsChecked == true)
    {
        VabSampleRate = VabRate.SampleRate
    };

    /// <summary>The Textures section's options captured now; they apply only while Convert textures is on.</summary>
    /// <returns>The options.</returns>
    internal TexturesExtractionOptions CaptureTextureOptions() => TextureOptions.Capture();

    /// <summary>Stops following Recursively extract archives.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_started)
        {
            RecursiveArchives.Checked -= OnRecursiveArchivesChanged;
            RecursiveArchives.Unchecked -= OnRecursiveArchivesChanged;
        }
    }

    /// <summary>A visibility for a condition.</summary>
    /// <param name="visible">Whether to show.</param>
    /// <returns>Visible or Collapsed.</returns>
    private static Visibility Visible(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Recursively extract archives shows every section while an archive is checked, as in BMT.</summary>
    /// <param name="sender">The box.</param>
    /// <param name="args">Unused.</param>
    private void OnRecursiveArchivesChanged(object sender, RoutedEventArgs args) => Show(_kinds);
}
