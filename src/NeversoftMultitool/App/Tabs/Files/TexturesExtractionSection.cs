// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml.Controls;

namespace NeversoftMultitool;

/// <summary>
///     The Textures section of the Files Extraction settings page: the Textures view's three export options, Create
///     subdirectories, Include DDS and Include mip atlas, each off until the person turns it on, as they were there.
/// </summary>
/// <remarks>Use on the UI thread.</remarks>
internal sealed class TexturesExtractionSection
{
    private readonly CheckBox _createSubdirectories;
    private readonly CheckBox _includeDds;
    private readonly CheckBox _includeMipAtlas;

    /// <summary>Reads the section's three boxes.</summary>
    /// <param name="createSubdirectories">Create subdirectories.</param>
    /// <param name="includeDds">Include DDS.</param>
    /// <param name="includeMipAtlas">Include mip atlas.</param>
    internal TexturesExtractionSection(CheckBox createSubdirectories, CheckBox includeDds, CheckBox includeMipAtlas)
    {
        _createSubdirectories = createSubdirectories;
        _includeDds = includeDds;
        _includeMipAtlas = includeMipAtlas;
    }

    /// <summary>The options as the person set them now, captured when an extraction starts.</summary>
    /// <returns>The options.</returns>
    internal TexturesExtractionOptions Capture() => new(_createSubdirectories.IsChecked == true,
        _includeDds.IsChecked == true, _includeMipAtlas.IsChecked == true);
}

/// <summary>The Textures section's options for one extraction.</summary>
/// <param name="CreateSubdirectories">Whether each format writes into its established per-file folder.</param>
/// <param name="WriteDds">Whether PSX extraction also writes DDS files.</param>
/// <param name="WriteMipAtlas">Whether PSX extraction also writes its mip atlas.</param>
internal readonly record struct TexturesExtractionOptions(bool CreateSubdirectories, bool WriteDds, bool WriteMipAtlas);
