// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>
///     The Display tab of the Files inspector while a model or level is shown: the level viewers' camera and display
///     settings, the mesh skeleton of an Xbox, PC, GameCube, Xbox 360, PS3 or PSP skin, and the visibility groups. The
///     work is in <see cref="FilesSkeletonChoice" /> and <see cref="FilesVisibilityGroups" />; this pane only holds
///     their controls.
/// </summary>
/// <remarks>Use on the UI thread.</remarks>
public sealed partial class FilesDisplayPane : UserControl, IDisposable
{
    private readonly FilesVisibilityGroups _groups;
    private readonly FilesSkeletonChoice _skeleton;
    private bool _disposed;

    /// <summary>Creates the pane with nothing shown.</summary>
    public FilesDisplayPane()
    {
        InitializeComponent();
        _groups = new FilesVisibilityGroups(VisibilityStatus, VisibilityList);
        _skeleton = new FilesSkeletonChoice(SkeletonSection, SkeletonStatus, ChooseSkeletonFile,
            ChooseSkeletonFromArchive, ClearSkeleton);
        _groups.Changed += OnVisibilityChanged;
        _skeleton.Changed += OnSkeletonChanged;
    }

    /// <summary>Raised after the person switched a visibility group of the shown file: its preview is out of date.</summary>
    internal event EventHandler<MeshFileEntry>? VisibilityChanged;

    /// <summary>Raised after the person chose or cleared the shown file's skeleton: its preview is out of date.</summary>
    internal event EventHandler<MeshFileEntry>? SkeletonChanged;

    /// <summary>The slot of the level viewers' camera and display settings, which the preview controller fills.</summary>
    internal ContentControl LevelSettingsHost => LevelSettings;

    /// <summary>Connects the window services a skeleton choice opens its pickers with.</summary>
    /// <param name="window">Returns the pane's current window services, or null before they exist.</param>
    internal void Configure(Func<ScopedWindowWorkflowServices?> window) => _skeleton.Configure(window);

    /// <summary>Uses the window's language for the captions.</summary>
    /// <param name="localization">The window's language owner.</param>
    internal void Initialize(LocalizationController localization)
    {
        _groups.Initialize(localization);
        _skeleton.Initialize(localization);
    }

    /// <summary>Shows the settings of a file whose preview is being prepared, or of nothing.</summary>
    /// <param name="entry">The file's Models row, or null.</param>
    internal void Show(MeshFileEntry? entry)
    {
        if (!_disposed)
        {
            _skeleton.Show(entry);
            _groups.Reset(entry);
        }
    }

    /// <summary>Lists the visibility groups a prepared preview reported.</summary>
    /// <param name="entry">The file's Models row.</param>
    /// <param name="groups">The groups, or null when the preview reported none.</param>
    internal void ApplyGroups(MeshFileEntry entry, IReadOnlyList<ModelVisibilityGroup>? groups)
    {
        if (!_disposed)
        {
            _groups.Apply(entry, groups);
        }
    }

    /// <summary>The visibility choices for the next preparation of a file.</summary>
    /// <param name="entry">The file's Models row.</param>
    /// <returns>A copy of the choices, or null when the file has none.</returns>
    internal IReadOnlyDictionary<string, bool>? Overrides(MeshFileEntry entry) => _groups.Snapshot(entry);

    /// <summary>Stops following the controls and cancels a skeleton choice in progress.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _groups.Changed -= OnVisibilityChanged;
        _skeleton.Changed -= OnSkeletonChanged;
        _skeleton.Dispose();
        _groups.Dispose();
    }

    /// <summary>Forwards a changed visibility group.</summary>
    /// <param name="sender">The visibility list.</param>
    /// <param name="entry">The shown file.</param>
    private void OnVisibilityChanged(object? sender, MeshFileEntry entry) => VisibilityChanged?.Invoke(this, entry);

    /// <summary>Forwards a changed skeleton.</summary>
    /// <param name="sender">The skeleton choice.</param>
    /// <param name="entry">The shown file.</param>
    private void OnSkeletonChanged(object? sender, MeshFileEntry entry) => SkeletonChanged?.Invoke(this, entry);
}
