// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Playback;
using Slfx77.Multitool.Media.Playback;
using Slfx77.Multitool.WinUI.Playback;

namespace NeversoftMultitool;

/// <summary>
///     Makes the player's input for a sound of Explore &gt; Assets, as the Audio view prepared it: an XA channel, a
///     Proving Ground Wii stereo pair, a DSP or VAG file and the formats Windows plays are staged from the file's
///     bytes; a bank's sound, a MIDI, SMAF or cue rendering is converted to a WAV that is kept for the session, keyed by
///     the sound and its rendering settings. Windows plays the input first, then the window's codec chain.
/// </summary>
/// <remarks>
///     Runs inside the player session's preparation. An input whose cleanup failed is kept and retried by
///     <see cref="RetireAsync" />; the WAVs live in this surface's own temporary folder, which is deleted once every
///     input retired.
/// </remarks>
internal sealed class FilesAudioPlayback
{
    private readonly Dictionary<AudioPreviewCacheKey, string> _rendered = [];
    private readonly List<IAsyncDisposable> _retained = [];
    private readonly string _temporary =
        Path.Combine(Path.GetTempPath(), "NeversoftMultitool", "AudioPreview", Guid.NewGuid().ToString("N"));
    private DecodedMediaProviderChain? _decoders;

    /// <summary>Whether the window's codec chain was connected.</summary>
    internal bool HasDecoders => _decoders is not null;

    /// <summary>The owned WAV for an exact already-prepared preview key, if it has a WAV output.</summary>
    internal string? RenderedWavePath(AudioPreviewCacheKey key) =>
        _rendered.TryGetValue(key, out var path) && File.Exists(path) &&
        Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase) ? path : null;

    /// <summary>Tests a destination against the folder that playback retires when Files closes.</summary>
    internal bool IsTemporaryDestination(string path)
    {
        var relative = Path.GetRelativePath(_temporary, Path.GetFullPath(path));
        return !Path.IsPathRooted(relative) && relative != ".." &&
               !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    /// <summary>Plays with the window's codecs after Windows, as the Audio view did.</summary>
    /// <param name="decoders">The window's codec chain.</param>
    /// <exception cref="ArgumentNullException">The chain is null.</exception>
    internal void ConfigureMediaDecoders(DecodedMediaProviderChain decoders)
    {
        ArgumentNullException.ThrowIfNull(decoders);
        _decoders = decoders;
    }

    /// <summary>The player's input for a file or a bank's sound; it owns the lease from the start.</summary>
    /// <param name="item">The file's row or the sound.</param>
    /// <param name="lease">Keeps the file's bytes readable; released with the input, or here on failure.</param>
    /// <param name="key">The sound and its rendering settings, which key a converted WAV.</param>
    /// <param name="vabSampleRate">The VAB rate, 0 for the rate the bank states.</param>
    /// <param name="midi">The SoundFont and rendering of a MIDI.</param>
    /// <param name="token">Stops the staging, the conversion and the player's admission.</param>
    /// <returns>The input, with its waveform reader.</returns>
    /// <exception cref="NotSupportedException">The sound has no playable timeline.</exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "WindowsFirstMediaInput.CreateAsync owns the input owner on entry, also when it refuses it.")]
    internal async Task<PreparedMediaInput> PrepareAsync(IListEntry item, MediaInputLease lease,
        AudioPreviewCacheKey key, int vabSampleRate, MidiRenderOptions midi, CancellationToken token)
    {
        MediaInputLease? sourceLease = lease;
        PreparedMediaFile? prepared = null;
        try
        {
            var decoders = _decoders ?? throw new InvalidOperationException("Audio decoders have not been registered.");
            string path;
            string name;
            if (XaFileOf(item) is { } xa)
            {
                int? channel = item is AudioSampleEntry sample ? sample.SampleIndex : null;
                prepared = await Task.Run(() => XaPlaybackPreparation.Prepare(xa.Source, channel, token), token) ??
                           throw new NotSupportedException("The selected XA channel has no supported playable timeline.");
                path = prepared.FilePath;
                name = Leaf(xa.FileName);
            }
            else if (item is AudioFileEntry { Source: ProvingGroundWiiStereoSource stereo })
            {
                prepared = await Task.Run(() => ProvingGroundWiiAudioRows.PreparePlaybackAsync(stereo, token), token);
                path = prepared.FilePath;
                name = Path.ChangeExtension(stereo.EntryName, ".wav");
            }
            else if (item is AudioFileEntry { AudioFormat: "DSP", AudioNotice: null } dsp &&
                     (prepared = await Task.Run(() => DspPlaybackPreparation.TryPrepareAsync(dsp.Source, dsp.FileName,
                         dsp.Size, token), token)) is not null)
            {
                path = prepared.FilePath;
                name = Leaf(dsp.FileName);
            }
            // A game profile the VAG reader does not know falls through to the converted WAV below.
            else if (item is AudioFileEntry { AudioFormat: "VAG", AudioNotice: null } vag &&
                     (prepared = await Task.Run(() => VagPlaybackPreparation.TryPrepareAsync(vag.Source, vag.FileName,
                         vag.Size, token), token)) is not null)
            {
                path = prepared.FilePath;
                name = Leaf(vag.FileName);
            }
            else if (item is AudioFileEntry { AudioNotice: null } file &&
                     AudioPlaybackPreparation.IsNativeCandidate(file.AudioFormat))
            {
                prepared = await Task.Run(() => AudioPlaybackPreparation.PrepareAsync(file.Source, file.FileName,
                    file.Size, token), token);
                path = prepared.FilePath;
                name = Leaf(file.FileName);
            }
            else
            {
                // Bank sounds, repaired MP3 carriers and MIDI or cue renderings are the game adapter's WAVs.
                if (!_rendered.TryGetValue(key, out var rendered) || !File.Exists(rendered))
                {
                    rendered = await Task.Run(() => AudioConverterTabOperations.ConvertForPreview(item, _temporary,
                        vabSampleRate, midi, token), token);
                    token.ThrowIfCancellationRequested();
                    _rendered[key] = rendered ??
                                     throw new NotSupportedException("The selected audio has no supported playable timeline.");
                }

                path = rendered;
                name = Path.GetFileName(rendered);
            }

            token.ThrowIfCancellationRequested();
            var owner = prepared is null ? new MediaInputOwner(sourceLease) : new MediaInputOwner(prepared, sourceLease);
            prepared = null;
            // The input owns its prerequisites from here on, also when the player refuses it.
            sourceLease = null;
            return await WindowsFirstMediaInput.CreateAsync(new MediaDecoderInput(path, name), owner, decoders, token);
        }
        catch (Exception error)
        {
            await RetainFailedAsync(error, prepared, sourceLease);
            throw;
        }
    }

    /// <summary>Retries the inputs whose cleanup failed, then forgets the WAVs and deletes the folder once nothing is held.</summary>
    /// <param name="deleteFolder">Whether the temporary folder goes too, as when the surface or its source retires.</param>
    /// <returns>Completion after every retry; their failures go together.</returns>
    internal async Task RetireAsync(bool deleteFolder)
    {
        List<Exception> failures = [];
        foreach (var retained in _retained.ToArray())
        {
            try
            {
                await retained.DisposeAsync();
                _retained.Remove(retained);
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }

        if (deleteFolder)
        {
            _rendered.Clear();
            if (failures.Count == 0 && _retained.Count == 0 && Directory.Exists(_temporary))
            {
                try
                {
                    Directory.Delete(_temporary, true);
                }
                catch (Exception error)
                {
                    failures.Add(error);
                }
            }
        }

        if (failures.Count > 0)
        {
            throw new AggregateException("The Files audio preview's inputs could not be retired.", failures);
        }
    }

    /// <summary>The XA file a row or channel plays from, or null for another format.</summary>
    private static AudioFileEntry? XaFileOf(IListEntry item) => item switch
    {
        AudioFileEntry { AudioFormat: "XA" } file => file,
        AudioSampleEntry { Parent: { AudioFormat: "XA" } file } => file,
        _ => null
    };

    /// <summary>The last name of an entry path.</summary>
    private static string Leaf(string entryPath)
    {
        var normalized = entryPath.Replace('\\', '/');
        var separator = normalized.LastIndexOf('/');
        return separator < 0 ? normalized : normalized[(separator + 1)..];
    }

    /// <summary>
    ///     Releases what a failed preparation held: a stream whose cursor did not close is kept with its source for the
    ///     retry; anything else is released now, and kept only when that fails.
    /// </summary>
    private async Task RetainFailedAsync(Exception error, PreparedMediaFile? prepared, MediaInputLease? lease)
    {
        List<IAsyncDisposable> pending = [];
        var staging = error.Data[AudioPlaybackPreparation.RetirementDataKey] as IAsyncDisposable;
        var cursor = AudioSourceInput.GetRetirement(error);
        if (staging is not null)
        {
            pending.Add(staging);
        }

        if (cursor is not null)
        {
            pending.Add(cursor);
        }

        if (prepared is not null)
        {
            pending.Add(prepared);
        }

        if (lease is not null)
        {
            pending.Add(lease);
        }

        if (pending.Count == 0)
        {
            return;
        }

        var owner = new MediaInputOwner([.. pending]);
        if (staging is not null || cursor is not null)
        {
            _retained.Add(owner);
            return;
        }

        try
        {
            await owner.DisposeAsync();
        }
        catch (Exception cleanup)
        {
            _retained.Add(owner);
            error.Data["AudioPlayback.InputCleanupFailure"] = cleanup;
        }
    }
}
