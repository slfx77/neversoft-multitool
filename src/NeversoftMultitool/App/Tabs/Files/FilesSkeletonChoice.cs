// SPDX-License-Identifier: 0BSD

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>
///     The mesh skeleton of the shown file in the Files Display tab: an Xbox, PC, GameCube, Xbox 360, PS3 or PSP skin
///     can be bound to the exact skeleton that authored its joint indices, chosen as a file or from an archive, and
///     cleared back to rigid output. The rules are the Models view's Display Settings rules: the same picker suffixes,
///     name checks, exact-layout checks and parser; the choice is kept on the file's row, as Models keeps it.
/// </summary>
/// <remarks>
///     Use on the UI thread. One choice runs at a time; showing another file or closing the source cancels it. Until
///     the Models view adopts this class (design step 10), MeshConverterTab.xaml.cs keeps its own copy of these rules.
/// </remarks>
internal sealed class FilesSkeletonChoice : IDisposable
{
    private readonly Button _chooseArchive;
    private readonly Button _chooseFile;
    private readonly Button _clear;
    private readonly FrameworkElement _section;
    private readonly TextBlock _status;
    private bool _disposed;
    private MeshFileEntry? _entry;
    private LocalizationController? _localization;
    private CancellationTokenSource? _operation;
    private Func<ScopedWindowWorkflowServices?> _window = static () => null;

    /// <summary>Attaches the section and its controls; the section stays hidden until a skin that takes a skeleton is shown.</summary>
    /// <param name="section">The section, hidden for other files.</param>
    /// <param name="status">The caption that names the chosen skeleton or the reason a choice was rejected.</param>
    /// <param name="chooseFile">Chooses an extracted skeleton file.</param>
    /// <param name="chooseArchive">Chooses a skeleton entry of an archive.</param>
    /// <param name="clear">Returns the file to rigid output.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    internal FilesSkeletonChoice(FrameworkElement section, TextBlock status, Button chooseFile, Button chooseArchive,
        Button clear)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(chooseFile);
        ArgumentNullException.ThrowIfNull(chooseArchive);
        ArgumentNullException.ThrowIfNull(clear);
        _section = section;
        _status = status;
        _chooseFile = chooseFile;
        _chooseArchive = chooseArchive;
        _clear = clear;
        chooseFile.Click += OnChooseFile;
        chooseArchive.Click += OnChooseArchive;
        clear.Click += OnClear;
    }

    /// <summary>Raised after the shown file's skeleton was chosen or cleared: its preview must be prepared again.</summary>
    internal event EventHandler<MeshFileEntry>? Changed;

    /// <summary>Connects the window services the pickers open with.</summary>
    /// <param name="window">Returns the pane's current window services, or null before they exist.</param>
    internal void Configure(Func<ScopedWindowWorkflowServices?> window)
    {
        ArgumentNullException.ThrowIfNull(window);
        _window = window;
    }

    /// <summary>Uses the window's language for the caption.</summary>
    /// <param name="localization">The window's language owner.</param>
    internal void Initialize(LocalizationController localization)
    {
        ArgumentNullException.ThrowIfNull(localization);
        _localization = localization;
        Apply();
    }

    /// <summary>Shows the skeleton of another file, or hides the section; a choice in progress is canceled.</summary>
    /// <param name="entry">The file's Models row, or null.</param>
    internal void Show(MeshFileEntry? entry)
    {
        if (_disposed || ReferenceEquals(_entry, entry))
        {
            return;
        }

        Cancel();
        _entry = entry;
        Apply();
    }

    /// <summary>Cancels a choice in progress and stops following the buttons.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Cancel();
        _chooseFile.Click -= OnChooseFile;
        _chooseArchive.Click -= OnChooseArchive;
        _clear.Click -= OnClear;
    }

    /// <summary>Chooses an extracted skeleton file.</summary>
    /// <param name="sender">The button.</param>
    /// <param name="args">Unused.</param>
    private async void OnChooseFile(object sender, RoutedEventArgs args) => await ChooseAsync(false);

    /// <summary>Chooses a skeleton entry of an archive.</summary>
    /// <param name="sender">The button.</param>
    /// <param name="args">Unused.</param>
    private async void OnChooseArchive(object sender, RoutedEventArgs args) => await ChooseAsync(true);

    /// <summary>Returns the shown file to rigid output.</summary>
    /// <param name="sender">The button.</param>
    /// <param name="args">Unused.</param>
    private void OnClear(object sender, RoutedEventArgs args)
    {
        if (_disposed || _operation is not null ||
            _entry is not { SupportsExplicitXbxSkeleton: true, XbxSkeletonSelection: not null } entry)
        {
            return;
        }

        entry.XbxSkeletonSelection = null;
        Apply();
        Changed?.Invoke(this, entry);
    }

    /// <summary>Runs one choice for the shown file; the result is kept only while the file is still shown.</summary>
    /// <param name="fromArchive">Whether the skeleton is an archive entry.</param>
    /// <returns>Completion after the choice ended; failures show in the caption.</returns>
    private async Task ChooseAsync(bool fromArchive)
    {
        if (_disposed || _operation is not null || _window() is not { } window ||
            _entry is not { SupportsExplicitXbxSkeleton: true } entry)
        {
            return;
        }

        using var operation = entry.SourceLifetime is { } owner
            ? CancellationTokenSource.CreateLinkedTokenSource(owner.Snapshot.CancellationToken)
            : new CancellationTokenSource();
        _operation = operation;
        Apply();
        XbxSkeletonSelection? installed = null;
        DocumentText? failure = null;
        try
        {
            installed = fromArchive
                ? await ChooseFromArchiveAsync(entry, window, operation.Token, reason => failure = reason)
                : await ChooseFileAsync(entry, window, operation.Token, reason => failure = reason);
        }
        catch (OperationCanceledException)
        {
            // Another file was shown, the source closed, or the person dismissed a dialog.
        }
        catch (Exception error)
        {
            failure = DocumentText.Resource("Models.Skeleton.Rejected", error.Message);
        }
        finally
        {
            if (ReferenceEquals(_operation, operation))
            {
                _operation = null;
            }
        }

        if (_disposed || operation.IsCancellationRequested || !ReferenceEquals(_entry, entry))
        {
            return;
        }

        if (installed is not null)
        {
            entry.XbxSkeletonSelection = installed;
        }

        Apply();
        if (failure is { } reason)
        {
            Caption(reason);
        }

        if (installed is not null)
        {
            Changed?.Invoke(this, entry);
        }
    }

    /// <summary>Picks an extracted skeleton file and parses it on a worker, as Models does.</summary>
    /// <param name="entry">The skin.</param>
    /// <param name="window">The window services that open the picker.</param>
    /// <param name="token">Cancels the choice.</param>
    /// <param name="reject">Receives the reason a picked file is not this skin's skeleton.</param>
    /// <returns>The parsed skeleton, or null when nothing was picked or the file was rejected.</returns>
    private static async Task<XbxSkeletonSelection?> ChooseFileAsync(MeshFileEntry entry,
        ScopedWindowWorkflowServices window, CancellationToken token, Action<DocumentText> reject)
    {
        var path = await window.PickFileAsync(PickerExtensions(entry));
        token.ThrowIfCancellationRequested();
        if (path is null)
        {
            return null;
        }

        var fileName = Path.GetFileName(path);
        if (!IsSkeletonName(entry, fileName))
        {
            reject(DocumentText.Resource(IsLaterPs3(entry) ? "Models.Skeleton.ChooseLaterPs3"
                : IsNativeXen(entry) ? "Models.Skeleton.ChooseXen"
                : IsPsp(entry) ? "Models.Skeleton.ChoosePsp"
                : "Models.Skeleton.ChooseExtracted"));
            return null;
        }

        return await Task.Run(() => Parse(entry, fileName, fileName, File.ReadAllBytes(path), reject), token);
    }

    /// <summary>Picks an archive, lists its skeleton entries, lets the person pick one and parses it, as Models does.</summary>
    /// <param name="entry">The skin.</param>
    /// <param name="window">The window services that open the picker.</param>
    /// <param name="token">Cancels the choice and dismisses the dialog.</param>
    /// <param name="reject">Receives the reason when the archive holds no skeleton for this skin.</param>
    /// <returns>The parsed skeleton, or null when nothing was picked.</returns>
    private async Task<XbxSkeletonSelection?> ChooseFromArchiveAsync(MeshFileEntry entry,
        ScopedWindowWorkflowServices window, CancellationToken token, Action<DocumentText> reject)
    {
        var path = await window.PickFileAsync(ArchiveSourceRigCatalog.PickerExtensions);
        token.ThrowIfCancellationRequested();
        if (path is null || _section.XamlRoot is not { } root)
        {
            return null;
        }

        Caption(DocumentText.Resource("Models.Skeleton.ScanningArchive"));
        using var catalog = await Task.Run(
            () => ArchiveSourceRigCatalog.Open(path, name => IsSkeletonName(entry, name), token), token);
        if (catalog.Candidates.Count == 0)
        {
            reject(DocumentText.Resource(IsLaterPs3(entry) ? "Models.Skeleton.ArchiveEmptyLaterPs3"
                : IsNativeXen(entry) ? "Models.Skeleton.ArchiveEmptyXen"
                : IsPsp(entry) ? "Models.Skeleton.ArchiveEmptyPsp"
                : "Models.Skeleton.ArchiveEmptyExtracted"));
            return null;
        }

        var candidate = await ArchiveSourceRigDialog.ShowAsync(root, catalog.Candidates, token,
            "Models.Skeleton.ArchiveTitle");
        token.ThrowIfCancellationRequested();
        if (candidate is null)
        {
            return null;
        }

        Caption(DocumentText.Resource("Models.Skeleton.Validating"));
        // Read while the catalog still holds every archive; only the parsed rig survives it.
        return await Task.Run(() => Parse(entry, candidate.DisplayName, candidate.Source.EntryName,
            candidate.Source.ReadBytes(), reject), token);
    }

    /// <summary>Checks the exact layout a skin requires and parses the skeleton.</summary>
    /// <param name="entry">The skin.</param>
    /// <param name="label">The name shown for the choice.</param>
    /// <param name="name">The skeleton's file or entry name.</param>
    /// <param name="bytes">The skeleton's bytes.</param>
    /// <param name="reject">Receives the reason when the skeleton is not the exact layout the skin requires.</param>
    /// <returns>The choice, or null when it was rejected.</returns>
    private static XbxSkeletonSelection? Parse(MeshFileEntry entry, string label, string name, byte[] bytes,
        Action<DocumentText> reject)
    {
        var exactThawXen = SkeletonAssetLoader.IsExactThawXenMeshSkeleton(name, bytes);
        var exactLaterXen = SkeletonAssetLoader.IsExactLaterXenMeshSkeleton(name, bytes);
        var exactLaterPs3 = SkeletonAssetLoader.IsExactLaterPs3MeshSkeleton(name, bytes);
        var mismatch = entry.IsThawXenSkin && !exactThawXen ? "Models.Skeleton.NotExactThawXen"
            : entry.IsLaterXenSkin && !exactLaterXen ? "Models.Skeleton.NotExactLaterXen"
            : entry.IsLaterPs3Skin && !exactLaterPs3 ? "Models.Skeleton.NotExactLaterPs3"
            : null;
        if (mismatch is not null)
        {
            // The Models view's rule and wording (MeshConverterTab.xaml.cs), as catalogue texts.
            reject(DocumentText.Resource(mismatch));
            return null;
        }

        return new XbxSkeletonSelection(label, SkeletonAssetLoader.Parse(name, bytes), name, exactThawXen,
            exactLaterXen, exactLaterPs3);
    }

    /// <summary>The picker suffixes for a skin's skeleton files.</summary>
    /// <param name="entry">The skin.</param>
    /// <returns>The suffixes.</returns>
    private static string[] PickerExtensions(MeshFileEntry entry) => IsLaterPs3(entry) ? [".ps3"]
        : IsNativeXen(entry) ? [".xen"]
        : IsPsp(entry) ? [".ske"]
        : [".ske", ".ps2", ".ngc", ".xbx"];

    /// <summary>Whether a name is one of a skin's skeleton names.</summary>
    /// <param name="entry">The skin.</param>
    /// <param name="name">A file or entry name.</param>
    /// <returns>True for the skin's exact skeleton suffixes.</returns>
    private static bool IsSkeletonName(MeshFileEntry entry, string name) => IsLaterPs3(entry)
        ? SkeletonAssetLoader.IsExplicitLaterPs3MeshSkeletonFileName(name)
        : IsPsp(entry)
            ? SkeletonAssetLoader.IsExplicitPspMeshSkeletonFileName(name)
            : SkeletonAssetLoader.IsExplicitMeshSkeletonFileName(name, IsNativeXen(entry));

    /// <summary>Whether a skin is a Project 8 PS3 skin.</summary>
    /// <param name="entry">The skin.</param>
    /// <returns>True for a PS3 skin.</returns>
    private static bool IsLaterPs3(MeshFileEntry entry) => entry.IsLaterPs3Skin;

    /// <summary>Whether a skin is an Xbox 360 skin.</summary>
    /// <param name="entry">The skin.</param>
    /// <returns>True for a THAW or later Xbox 360 skin.</returns>
    private static bool IsNativeXen(MeshFileEntry entry) => entry.IsThawXenSkin || entry.IsLaterXenSkin;

    /// <summary>Whether a skin is a PSP skin.</summary>
    /// <param name="entry">The skin.</param>
    /// <returns>True for a PSP format.</returns>
    private static bool IsPsp(MeshFileEntry entry) => entry.Format.StartsWith("PSP (", StringComparison.Ordinal);

    /// <summary>Shows the section, the buttons and the caption for the shown file and any choice in progress.</summary>
    private void Apply()
    {
        var entry = _entry;
        var state = XbxSkeletonControlState.Create(entry?.SupportsExplicitXbxSkeleton == true,
            entry?.XbxSkeletonSelection is not null, _operation is not null);
        _section.Visibility = state.Visible ? Visibility.Visible : Visibility.Collapsed;
        _chooseFile.IsEnabled = state.ChooseEnabled;
        _chooseArchive.IsEnabled = state.ChooseEnabled;
        _clear.IsEnabled = state.ClearEnabled;
        var selection = entry?.XbxSkeletonSelection;
        Caption(selection is null
            ? DocumentText.Resource("Models.Skeleton.RigidOutput")
            : DocumentText.Resource("Models.Skeleton.Summary", DocumentText.Raw(selection.DisplayLabel),
                selection.Skeleton.Bones.Length));
        ToolTipService.SetToolTip(_status, selection?.DisplayLabel);
    }

    /// <summary>Binds the caption in the window's live language.</summary>
    /// <param name="text">The caption.</param>
    private void Caption(DocumentText text)
    {
        _localization?.Bind(_status, TextBlock.TextProperty, text.Resolve);
    }

    /// <summary>Cancels a choice in progress.</summary>
    private void Cancel()
    {
        var operation = _operation;
        _operation = null;
        operation?.Cancel();
    }
}
