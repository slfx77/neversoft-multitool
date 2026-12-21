// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeversoftMultitool.Core.Browse;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Lifetime;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.WinUI.Localization;
using Slfx77.Multitool.WinUI.Playback;

namespace NeversoftMultitool;

/// <summary>
///     What the Files audio surface (<see cref="FilesAudioSurface" />) shows, as the Audio view showed it. The first
///     time a file is shown its bytes are read (<see cref="FilesAudioRows" />): a file the Audio view would not have
///     listed goes back to the Files preview and shows its Contents. A file of one sound plays; a bank (VAB, KAT, FSB,
///     THAW XMA, Zodiac, GAX, the GBC waves, an XA of several channels) shows how to reach its sounds, and each of its
///     members plays on a single click. A VAB bank also offers its actual members directly in Preview. Playback starts
///     by itself when the previous sound was playing.
/// </summary>
/// <remarks>Use on the UI thread. Reads run on a worker under the shown node's lease.</remarks>
internal sealed class FilesAudioPreview
{
    private readonly NativeMediaSession _media;
    private readonly FilesAudioPlayback _playback;
    private readonly NativeMediaPreview _player;
    private readonly FilesAudioRows _rows;
    private readonly FilesAudioView _view;
    private readonly RetainedAsyncDisposal _memberInputs = new();
    private Action<BrowseNode>? _reroute;
    private BrowseNode? _bankNode;
    private int _bankSelection;
    private bool _disposed;
    private Task _stopping = Task.CompletedTask;

    /// <summary>The current VAB member's prepared WAV and its original protected bank inputs.</summary>
    internal FilesVabWave? SelectedVabWave { get; private set; }

    /// <summary>Works with the surface's player session, its preparation and its text.</summary>
    /// <param name="rows">The audio rows Files keeps, shared with the bank listing and Extract.</param>
    /// <param name="media">The surface's player session.</param>
    /// <param name="player">The surface's player.</param>
    /// <param name="playback">Makes the player's inputs.</param>
    /// <param name="view">The surface's icon, ring and text lines.</param>
    internal FilesAudioPreview(FilesAudioRows rows, NativeMediaSession media, NativeMediaPreview player,
        FilesAudioPlayback playback, FilesAudioView view)
    {
        _rows = rows;
        _media = media;
        _player = player;
        _playback = playback;
        _view = view;
        _view.BankMember.SelectionChanged += OnBankMemberChanged;
    }

    /// <summary>Connects the Files preview's existing reroute operation.</summary>
    /// <param name="reroute">Refreshes a selected sound or shows a refused file on its next surface.</param>
    /// <exception cref="ArgumentNullException">The callback is null.</exception>
    /// <exception cref="InvalidOperationException">The preview is already connected.</exception>
    internal void Configure(Action<BrowseNode> reroute)
    {
        ArgumentNullException.ThrowIfNull(reroute);
        if (_reroute is not null)
        {
            throw new InvalidOperationException("The Files audio preview is already connected.");
        }

        _reroute = reroute;
    }

    /// <summary>Whether a node is an audio file not yet refused, or a sound of a bank.</summary>
    /// <param name="node">The selected node.</param>
    /// <returns>False for another node, a refused file, and before the codecs are connected.</returns>
    internal bool CanShow(BrowseNode node) =>
        !_disposed && _reroute is not null && _playback.HasDecoders && FilesAudioFiles.IsAudio(node) &&
        !_rows.IsRefused(node);

    /// <summary>Shows a node: the current sound stops, the file is read once, then it plays or explains its bank.</summary>
    /// <param name="node">The selected node, which <see cref="CanShow" /> accepted.</param>
    /// <param name="tree">The tree it belongs to.</param>
    /// <param name="token">The selection's token.</param>
    /// <returns>Completion after the input was prepared, the bank explained, or the file went back.</returns>
    internal async Task ShowAsync(BrowseNode node, BrowseTree tree, CancellationToken token)
    {
        if (_disposed || token.IsCancellationRequested)
        {
            return;
        }

        long? autoplay = _player.IsPresentationActive ? _player.PresentationVersion : null;
        if (!ReferenceEquals(_bankNode, node))
        {
            ResetBankPicker();
        }

        Stop();
        ShowLoading();
        try
        {
            await RetryMemberInputsAsync();
            token.ThrowIfCancellationRequested();
            await ShowCoreAsync(node, tree, autoplay, token);
        }
        catch (Exception error) when (!_disposed && !token.IsCancellationRequested)
        {
            // As in the Audio view, the reason shows under the player and the selection stays.
            Trace.TraceError("Files audio preview failed for {0}: {1}", node.Path, error);
            if (error is OperationCanceledException)
            {
                _view.Loading.IsActive = false;
                _view.Icon.Visibility = Visibility.Visible;
            }
            else
            {
                ShowFailure(error.Message);
            }
        }
    }

    /// <summary>Reads the file once, then plays the sound or explains the bank.</summary>
    private async Task ShowCoreAsync(BrowseNode node, BrowseTree tree, long? autoplay, CancellationToken token)
    {
        if (!_rows.TryFind(node, out var parent, out var sample))
        {
            var admission = await AdmitAsync(node, tree, token);
            if (admission is { Sounds: not null })
            {
                ShowBank(node.Name, "DSP");
                return;
            }

            parent = admission?.Entry;
            if (parent is null)
            {
                return;
            }
        }

        var admittedParent = parent!;
        var isBank = sample is null && await IsBankAsync(admittedParent, token);
        if (_disposed || token.IsCancellationRequested)
        {
            return;
        }

        var isVab = admittedParent.AudioFormat == "VAB";
        _view.VabRate.Visibility = isVab ? Visibility.Visible : Visibility.Collapsed;
        _view.MidiOptions.Visibility = admittedParent.AudioFormat == "MIDI" ? Visibility.Visible : Visibility.Collapsed;
        int? bankMemberCount = null;
        if (isBank && isVab)
        {
            var members = await ReadBankMembersAsync(node, tree, admittedParent, token);
            if (_disposed || token.IsCancellationRequested)
            {
                return;
            }

            if (members.Count > 0)
            {
                sample = ShowBankPicker(node, members);
                bankMemberCount = members.Count;
                isBank = false;
            }
        }

        if (isBank)
        {
            ShowBank(admittedParent.FileName, admittedParent.AudioFormat);
            return;
        }

        if (sample is { IsPlayable: false })
        {
            ShowNames(sample);
            ShowUnavailable(sample);
            return;
        }

        IListEntry item = sample is null ? admittedParent : sample;
        var canOverrideVabRate = isVab && sample is not { CueSheet: not null, CueIndex: not null };
        _view.VabRate.IsEnabled = canOverrideVabRate;
        var vabRate = canOverrideVabRate ? _view.VabRate.SampleRate : 0;
        var midi = MidiRenderOptions.FromSettings();
        var key = sample is null
            ? new AudioPreviewCacheKey(admittedParent, null, vabRate, admittedParent.AudioFormat switch
            {
                "MIDI" => midi.CacheIdentity,
                "SMAF" => SmafPortableFmRenderer.RenderModel + ":" + SmafPortableFmRenderer.ExpectedTableSha256,
                _ => null
            })
            : new AudioPreviewCacheKey(sample, null, vabRate);
        ShowNames(item, vabRate);
        if (bankMemberCount is { } count)
        {
            LiveText.Bind(_view.Name, TextBlock.TextProperty, "Files.Audio.BankName", node.Path, count);
        }
        // A member reads its bank's bytes, so the bank's file stays readable while it plays.
        var leased = node.Origin is MemberOrigin member ? member.Container : node;
        await _stopping;
        await _media.ReplaceAsync(preparation =>
                AcquireLease(leased, tree) is { } lease
                    ? _playback.PrepareAsync(item, lease, key, vabRate, midi, preparation)
                    : throw new OperationCanceledException(preparation),
            _player.IsPresentationActive && autoplay == _player.PresentationVersion, token);
        if (!_disposed && !token.IsCancellationRequested)
        {
            _view.Loading.IsActive = false;
            _view.Icon.Visibility = Visibility.Visible;
            if (isVab && sample is not null && _playback.RenderedWavePath(key) is { } path)
            {
                var sources = admittedParent.CueSheets.Select(static sheet => sheet.Source).Prepend(admittedParent.Source);
                var originalPath = BrowseAssetSources.PhysicalInputPath(node, tree);
                SelectedVabWave = new FilesVabWave(path, [.. sources.Select(source => source.FileSystemPath ?? originalPath)]);
                _view.SaveWave.Visibility = Visibility.Visible;
                _view.SaveWave.IsEnabled = true;
            }
        }
    }

    /// <summary>Shows the player's failure under the sound, as the Audio view did.</summary>
    /// <param name="message">The decoder's or Windows' message.</param>
    internal void ShowFailure(string message)
    {
        if (_disposed)
        {
            return;
        }

        _view.Loading.IsActive = false;
        _view.Icon.Visibility = Visibility.Visible;
        LiveText.Bind(_view.Error, TextBlock.TextProperty, "Audio.PreviewFailed", message);
        _view.Error.Visibility = Visibility.Visible;
    }

    /// <summary>Stops the sound and empties the text, back to the placeholder.</summary>
    /// <returns>Completion after the player cleared.</returns>
    internal async Task ClearAsync()
    {
        Stop();
        _view.Placeholder.Visibility = Visibility.Visible;
        _view.Loading.IsActive = false;
        _view.Icon.Visibility = Visibility.Visible;
        LiveText.SetValue(_view.Name, TextBlock.TextProperty, string.Empty);
        LiveText.SetValue(_view.Info, TextBlock.TextProperty, string.Empty);
        LiveText.SetValue(_view.Error, TextBlock.TextProperty, string.Empty);
        _view.Error.Visibility = Visibility.Collapsed;
        _view.VabRate.Visibility = Visibility.Collapsed;
        _view.MidiOptions.Visibility = Visibility.Collapsed;
        ClearSaveWave();
        ResetBankPicker();
        await _stopping;
        await RetryMemberInputsAsync();
    }

    /// <summary>Stops showing; the surface then retires the session and the inputs.</summary>
    internal void Dispose()
    {
        _disposed = true;
        _view.BankMember.SelectionChanged -= OnBankMemberChanged;
        ClearSaveWave();
        ResetBankPicker();
    }

    /// <summary>Retries an original member-list cursor and its input lease before source retirement.</summary>
    internal Task RetryMemberInputsAsync() => _memberInputs.RetryFailedAsync();

    /// <summary>The lease that keeps a node's bytes readable, or null when its source is closing.</summary>
    private static MediaInputLease? AcquireLease(BrowseNode node, BrowseTree tree)
    {
        try
        {
            return BrowseAssetSources.AcquireLease(node, tree);
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException
                                          or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Reads a file once under its lease; a refused file goes back to the Files preview.</summary>
    private async Task<FilesAudioRows.Admission?> AdmitAsync(BrowseNode node, BrowseTree tree, CancellationToken token)
    {
        if (AcquireLease(node, tree) is not { } lease)
        {
            return null;
        }

        FilesAudioRows.Admission? admission;
        await using (lease)
        {
            try
            {
                admission = await Task.Run(() => _rows.Admit(node, tree, token), token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return null;
            }
        }

        if (admission is { Entry: null, Sounds: null } && !_disposed)
        {
            Trace.TraceInformation("Not audio the Audio view listed ({0}): {1}", admission.Refusal, node.Path);
            _reroute?.Invoke(node);
        }

        return _disposed || token.IsCancellationRequested ? null : admission;
    }

    /// <summary>Whether a file holds several sounds; an XA's channels are counted on a worker the first time.</summary>
    private static async Task<bool> IsBankAsync(AudioFileEntry file, CancellationToken token)
    {
        if (file.AudioFormat == "XA" && file.CachedChildren is null)
        {
            file.CacheChildren(await Task.Run(() => AudioConverterTabOperations.EnumerateChildren(file, token), token));
        }

        return file.IsExpandable;
    }

    /// <summary>Uses the same member enumeration and source lease as opening a bank in Files.</summary>
    private async Task<IReadOnlyList<AudioSampleEntry>> ReadBankMembersAsync(BrowseNode node, BrowseTree tree,
        AudioFileEntry bank, CancellationToken token)
    {
        if (bank.CachedChildren is { } cached)
        {
            return cached;
        }

        if (AcquireLease(node, tree) is not { } lease)
        {
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("The bank's original source is no longer available");
        }

        IAsyncDisposable release = lease;
        try
        {
            var members = await Task.Run(() => AudioConverterTabOperations.EnumerateChildren(bank, token), token);
            token.ThrowIfCancellationRequested();
            return bank.CacheChildren(members);
        }
        catch (Exception error) when (AudioSourceInput.GetRetirement(error) is { } cursor)
        {
            release = new MediaInputOwner(cursor, lease);
            throw;
        }
        finally
        {
            await _memberInputs.Own(release)!.DisposeAsync();
        }
    }

    /// <summary>Shows the bank's members without changing the focused file or batch checks.</summary>
    private AudioSampleEntry ShowBankPicker(BrowseNode node, IReadOnlyList<AudioSampleEntry> members)
    {
        _bankSelection = Math.Clamp(_bankSelection, 0, members.Count - 1);
        if (!ReferenceEquals(_bankNode, node))
        {
            _bankNode = null;
            _view.BankMember.ItemsSource = members.Select(AudioMemberProvider.NameOf).ToArray();
            _view.BankMember.SelectedIndex = _bankSelection;
            _bankNode = node;
        }
        _view.BankMember.Visibility = Visibility.Visible;
        return members[_bankSelection];
    }

    private void ResetBankPicker()
    {
        _bankNode = null;
        _bankSelection = 0;
        _view.BankMember.ItemsSource = null;
        _view.BankMember.Visibility = Visibility.Collapsed;
    }

    private void OnBankMemberChanged(object sender, SelectionChangedEventArgs args)
    {
        var selected = _view.BankMember.SelectedIndex;
        if (!_disposed && _bankNode is { } bank && selected >= 0 && selected != _bankSelection)
        {
            _bankSelection = selected;
            _reroute?.Invoke(bank);
        }
    }

    /// <summary>Stops the sound now; the next input waits for it.</summary>
    private void Stop() => _stopping = Observe(_media.ClearAsync().AsTask());

    /// <summary>Logs a failed stop; its retained inputs are retried by the surface.</summary>
    private static async Task Observe(Task stopping)
    {
        try
        {
            await stopping;
        }
        catch (Exception error)
        {
            Trace.TraceError("Files audio playback retirement failed: {0}", error);
        }
    }

    /// <summary>The ring in place of the icon, with no placeholder and no error.</summary>
    private void ShowLoading()
    {
        ClearSaveWave();
        _view.Placeholder.Visibility = Visibility.Collapsed;
        _view.Loading.IsActive = true;
        _view.Icon.Visibility = Visibility.Collapsed;
        if (_bankNode is null)
        {
            _view.BankMember.Visibility = Visibility.Collapsed;
        }
        _view.VabRate.Visibility = Visibility.Collapsed;
        _view.VabRate.IsEnabled = false;
        _view.MidiOptions.Visibility = Visibility.Collapsed;
        LiveText.SetValue(_view.Error, TextBlock.TextProperty, string.Empty);
        _view.Error.Visibility = Visibility.Collapsed;
    }

    private void ClearSaveWave()
    {
        SelectedVabWave = null;
        _view.SaveWave.Visibility = Visibility.Collapsed;
        _view.SaveWave.IsEnabled = false;
    }

    /// <summary>A bank's name and how to reach its sounds.</summary>
    /// <param name="name">The bank's file name.</param>
    /// <param name="format">The bank's format, or its sounds' format for a Wii bank.</param>
    private void ShowBank(string name, string format)
    {
        _view.Loading.IsActive = false;
        _view.Icon.Visibility = Visibility.Visible;
        LiveText.SetValue(_view.Name, TextBlock.TextProperty, name);
        if (format == "XA")
        {
            LiveText.Bind(_view.Info, TextBlock.TextProperty, "AudioPreview.XaInstructions");
        }
        else
        {
            LiveText.Bind(_view.Info, TextBlock.TextProperty, "AudioPreview.BankInstructions", format);
        }
    }

    /// <summary>The name and format line of a file or sound, as the Audio view wrote them.</summary>
    private void ShowNames(IListEntry item, int previewRate = 0)
    {
        if (item is AudioFileEntry file)
        {
            LiveText.SetValue(_view.Name, TextBlock.TextProperty, file.FileName);
            switch (file.AudioFormat)
            {
                case "MIDI":
                    LiveText.Bind(_view.Info, TextBlock.TextProperty, "AudioPreview.FormatNotice", file.AudioFormat,
                        new ResourceArgument("AudioPreview.MidiNotice"));
                    break;
                case "SMAF":
                    LiveText.Bind(_view.Info, TextBlock.TextProperty, "AudioPreview.FormatNotice", file.AudioFormat,
                        new ResourceArgument("AudioPreview.SmafNotice"));
                    break;
                default:
                    LiveText.SetValue(_view.Info, TextBlock.TextProperty, file.AudioFormat);
                    break;
            }

            return;
        }

        var sample = (AudioSampleEntry)item;
        var culture = CultureInfo.InvariantCulture;
        if (sample.N64Entry is { Id: var id })
        {
            var number = id.Index.ToString("D4", culture);
            if (id.CueSource is { } cueSource)
            {
                LiveText.Bind(_view.Name, TextBlock.TextProperty, "AudioPreview.N64CueName", sample.ParentFileName,
                    cueSource, number);
            }
            else
            {
                LiveText.Bind(_view.Name, TextBlock.TextProperty, "AudioPreview.N64EffectName",
                    sample.ParentFileName, number);
            }
        }
        else if (sample is { CueIndex: { } cue, CueSheet: { } sheet })
        {
            var cueText = cue.ToString("D3", culture);
            var index = sample.SampleIndex.ToString("D3", culture);
            if (sample.Parent.CueSheets.Count > 1)
            {
                LiveText.Bind(_view.Name, TextBlock.TextProperty, "AudioPreview.NamedSheetCueName",
                    sample.ParentFileName, sheet.FileName, cueText, index);
            }
            else
            {
                LiveText.Bind(_view.Name, TextBlock.TextProperty, "AudioPreview.CueName", sample.ParentFileName,
                    cueText, index);
            }
        }
        else
        {
            LiveText.SetValue(_view.Name, TextBlock.TextProperty, $"{sample.ParentFileName} — {sample.IndexDisplay}");
        }

        var channelKey = sample.Channels switch
        {
            > 1 => "AudioPreview.Stereo",
            1 => "AudioPreview.Mono",
            _ => "AudioPreview.ChannelsUnknown"
        };
        var encoding = sample.Encoding;
        var rate = previewRate > 0 ? previewRate : sample.SampleRate;
        var n64 = sample.N64Entry is not null;
        // An N64 sound is a reference render, and says so under its format, as the Audio view wrote it.
        LiveText.Bind(_view.Info, TextBlock.TextProperty, catalog =>
        {
            var channels = catalog.GetString(channelKey);
            var information = rate > 0
                ? catalog.Format("AudioPreview.SampleMetadata", encoding, rate, channels)
                : catalog.Format("AudioPreview.SampleMetadataUnknownRate", encoding, channels);
            return n64
                ? catalog.Format("AudioPreview.FormatNotice", information, catalog.GetString("AudioPreview.N64Notice"))
                : information;
        });
    }

    /// <summary>An N64 reference the ROM cannot render alone: its reason shows and nothing plays.</summary>
    /// <param name="sample">The selected reference.</param>
    private void ShowUnavailable(AudioSampleEntry sample)
    {
        _view.Loading.IsActive = false;
        _view.Icon.Visibility = Visibility.Visible;
        if (sample.UnavailableReason is { } reason)
        {
            LiveText.Bind(_view.Error, TextBlock.TextProperty, "AudioPreview.UnavailableReferenceDiagnostic", reason);
        }
        else
        {
            LiveText.Bind(_view.Error, TextBlock.TextProperty, "AudioPreview.UnavailableReference");
        }

        _view.Error.Visibility = Visibility.Visible;
    }
}

/// <summary>The parts of the Files audio surface its preview writes to.</summary>
/// <param name="Icon">The sound icon, hidden while the ring turns.</param>
/// <param name="Placeholder">The "click an entry" line.</param>
/// <param name="Loading">The ring.</param>
/// <param name="Name">The file or sound name.</param>
/// <param name="Info">The format line.</param>
/// <param name="Error">The error line.</param>
/// <param name="BankMember">The VAB preview member choice.</param>
/// <param name="SaveWave">The current decoded VAB member's save command.</param>
/// <param name="VabRate">The sample-rate control for a VAB bank or sample.</param>
/// <param name="MidiOptions">The window's dependency controls for MIDI.</param>
internal sealed record FilesAudioView(
    UIElement Icon,
    UIElement Placeholder,
    ProgressRing Loading,
    TextBlock Name,
    TextBlock Info,
    TextBlock Error,
    ComboBox BankMember,
    Button SaveWave,
    FilesVabRatePicker VabRate,
    FrameworkElement MidiOptions);

/// <summary>The immutable rendered member retained by the playback cache while a save is in progress.</summary>
internal sealed record FilesVabWave(string Path, IReadOnlyList<string?> ProtectedSources);
