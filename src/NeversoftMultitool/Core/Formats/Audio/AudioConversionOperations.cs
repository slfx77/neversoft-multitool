using System.Collections.ObjectModel;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Registers implemented portable audio conversion and dispatches existing workers with explicit dependency requirements.</summary>
internal static class AudioConversionOperations
{
    /// <summary>Immutable private format, executable and display-key metadata for the implemented portable routes.</summary>
    private static readonly ReadOnlyCollection<(string Format, string Id, string NameKey)> _formats =
        Array.AsReadOnly<(string Format, string Id, string NameKey)>(
        [
            ("ADX", "audio.convert.adx", "Audio.Convert.ADX"),
            ("XA", "audio.convert.xa", "Audio.Convert.XA"),
            ("VAB", "audio.convert.vab", "Audio.Convert.VAB"),
            ("VAG", "audio.convert.vag", "Audio.Convert.VAG"),
            ("PCM", "audio.convert.pcm", "Audio.Convert.PCM"),
            ("SWAV", "audio.convert.swav", "Audio.Convert.SWAV"),
            ("STRM", "audio.convert.strm", "Audio.Convert.STRM"),
            ("HWAS", "audio.convert.hwas", "Audio.Convert.HWAS"),
            ("GAX", "audio.convert.gax", "Audio.Convert.GAX"),
            ("FSB3", "audio.convert.fsb3", "Audio.Convert.FSB3"),
            ("THAW XMA", "audio.convert.thaw-xma", "Audio.Convert.ThawXma"),
            ("SND", "audio.convert.snd", "Audio.Convert.SND"),
            ("KAT", "audio.convert.kat", "Audio.Convert.KAT"),
            ("KVAG", "audio.convert.kvag", "Audio.Convert.KVAG"),
            ("Zodiac SFX", "audio.convert.zodiac-sfx", "Audio.Convert.ZodiacSfx"),
            ("DSP", "audio.convert.dsp", "Audio.Convert.DSP"),
            ("WAV", "audio.copy.wav", "Audio.Copy.WAV"),
            ("OTA", "audio.convert.ota", "Audio.Convert.OTA"),
            ("SMAF", "audio.convert.smaf", "Audio.Convert.SMAF"),
            ("MIDI", "audio.convert.midi", "Audio.Convert.MIDI"),
            ("PSS", "audio.convert.pss", "Audio.Convert.PSS"),
            ("SEQ", "audio.convert.seq", "Audio.Convert.SEQ")
        ]);

    /// <summary>Registers every declared route around one unchanged audio converter without opening any source.</summary>
    /// <param name="registry">The existing application capability registry composed before workflow execution.</param>
    /// <exception cref="ArgumentNullException">The registry is null.</exception>
    /// <exception cref="ArgumentException">A declared operation identifier is already registered.</exception>
    /// <remarks>WAV copies admitted containers rather than decoding arbitrary codecs. SEQ requires the original VAB
    /// companion. MIDI requires a selected native FluidSynth library and SoundFont bank. FSB3 and THAW XMA conversion
    /// require ffmpeg, and THAW XMA additionally requires its original DAT index companion. Other conditional codec,
    /// external decoder and unrecognized routes remain outside this registration.</remarks>
    internal static void Register(CapabilityRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var operation = new AudioConversionOperation();
        foreach (var format in _formats)
        {
            RegisterFormat(registry, format, operation);
        }
    }

    /// <summary>Executes a declared audio registration or retains the original legacy route for other format identifiers.</summary>
    /// <param name="request">The unchanged captured source, name, optional payload, rates and output plan.</param>
    /// <param name="cancellationToken">The original conversion job token.</param>
    /// <returns>The existing converter's exact result, including counts, notices and skipped state.</returns>
    /// <exception cref="ArgumentNullException">The request or source is null.</exception>
    /// <exception cref="OperationCanceledException">The original conversion token is canceled.</exception>
    /// <remarks>Call only from the existing CLI or background-worker boundary, never on the UI thread. Only the matched
    /// registration is constructed for an item; the application registry is not rebuilt. Unsupported or conditional
    /// formats use the unchanged legacy dispatcher. No source, lease, codec, job or playback ownership is introduced.</remarks>
    internal static AudioConvertResult Execute(AudioConversionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Source);
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var format in _formats)
        {
            var comparison = format.Format == "WAV" ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!request.AudioFormat.Equals(format.Format, comparison))
            {
                continue;
            }
            var registry = new CapabilityRegistry();
            RegisterFormat(registry, format, new AudioConversionOperation());
            return registry.ExecuteAsync<AudioConversionRequest, AudioConvertResult>(format.Id, request,
                cancellationToken).GetAwaiter().GetResult();
        }
        return AudioConversionOperation.Execute(request, cancellationToken);
    }

    /// <summary>Uses the same capability and format-admission implementation for composition and individual worker dispatch.</summary>
    /// <param name="registry">The existing or single-item capability registry.</param>
    /// <param name="format">The private immutable format, identifier and localized display-key metadata.</param>
    /// <param name="operation">The existing converter shared by the composed registrations.</param>
    /// <remarks>Declared dependencies are invariant requirements, not current-machine availability or codec probes.</remarks>
    private static void RegisterFormat(CapabilityRegistry registry,
        (string Format, string Id, string NameKey) format, AudioConversionOperation operation)
    {
        IReadOnlyList<string> requiredDependencies = format.Format switch
        {
            "SEQ" => ["vab-companion"],
            "MIDI" => ["fluidsynth-native-library", "soundfont-bank"],
            "FSB3" => ["ffmpeg"],
            "THAW XMA" => ["ffmpeg", "thaw-xma-dat-companion"],
            _ => []
        };
        registry.Register<AudioConversionRequest, AudioConvertResult>(
            new OperationCapability(format.Id, format.NameKey, ["audio"], ["windows", "linux", "macos"],
                requiredDependencies),
            new AudioFormatConversionOperation(format.Format, operation));
    }
}
