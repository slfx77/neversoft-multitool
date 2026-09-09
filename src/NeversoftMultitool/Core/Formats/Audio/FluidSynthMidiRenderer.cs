using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Finite, source-timed MIDI audition through an explicitly supplied FluidSynth library and SoundFont.</summary>
public static class FluidSynthMidiRenderer
{
    public const int SampleRate = 22050;
    public const int MaximumSongSeconds = 600;
    public const int MaximumReleaseSeconds = 120;
    public const double RenderGain = 0.2;
    public const int RenderPolyphony = 1024;

    /// <summary>Writes interleaved little-endian stereo PCM16. The caller owns output staging and its WAV header.</summary>
    public static Result Render(StandardMidiFile midi, Stream pcm, string libraryPath, string soundFontPath,
        int? sequenceIndex = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(midi);
        ArgumentNullException.ThrowIfNull(pcm);
        token.ThrowIfCancellationRequested();
        var sequence = Validate(midi, sequenceIndex);
        var timeline = midi.Timelines[sequence];
        var endFrame = checked((int)timeline.Duration.FloorFrames(SampleRate));
        if (!pcm.CanWrite)
        {
            throw new ArgumentException("PCM destination must be writable.", nameof(pcm));
        }

        libraryPath = Path.GetFullPath(libraryPath);
        soundFontPath = Path.GetFullPath(soundFontPath);
        if (!File.Exists(libraryPath))
        {
            throw new FileNotFoundException("FluidSynth library not found.", libraryPath);
        }

        if (!File.Exists(soundFontPath))
        {
            throw new FileNotFoundException("SoundFont not found.", soundFontPath);
        }

        using (var font = File.OpenRead(soundFontPath))
        {
            if (font.Length is < 12 or > 256 * 1024 * 1024)
            {
                throw new InvalidDataException("SoundFont file must fit the 256 MiB input limit.");
            }

            Span<byte> header = stackalloc byte[12];
            font.ReadExactly(header);
            if (!header[..4].SequenceEqual("RIFF"u8) || !header[8..].SequenceEqual("sfbk"u8)
                                                     || BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) !=
                                                     font.Length - 8)
            {
                throw new InvalidDataException("Expected a complete RIFF SoundFont bank.");
            }
        }

        using var synth = new Api(libraryPath, soundFontPath);
        var presets = Enumerable.Range(0, 16).Select(channel => synth.Preset(channel)).ToList();
        var floats = new float[8192];
        var bytes = new byte[floats.Length * 2];
        var pin = GCHandle.Alloc(floats, GCHandleType.Pinned);
        try
        {
            var pointer = pin.AddrOfPinnedObject();
            var current = 0;
            var events = 0;
            foreach (var item in timeline.Events)
            {
                token.ThrowIfCancellationRequested();
                if (!item.IsChannel)
                {
                    continue;
                }

                var frame = checked((int)item.Seconds.FloorFrames(SampleRate));
                Write(frame - current);
                synth.Event(item);
                if (item.Message == 12)
                {
                    presets.Add(synth.Preset(item.Channel, item));
                }

                current = frame;
                events++;
            }

            Write(endFrame - current);
            synth.Release();
            var releaseFrames = 0;
            do
            {
                if (releaseFrames + 64 > MaximumReleaseSeconds * SampleRate)
                {
                    throw new InvalidDataException(
                        "SoundFont voices did not finish within the 120-second release limit.");
                }
                // At least one internal block also drains any samples buffered
                // before the final MIDI message. Never silently cut a live tail.
                Write(64);
                releaseFrames += 64;
            } while (synth.ActiveVoices != 0);

            return new Result(synth.Version, sequence, endFrame, releaseFrames, endFrame + releaseFrames,
                events, SampleRate, RenderGain, RenderPolyphony, presets);

            void Write(int frames)
            {
                if (frames < 0)
                {
                    throw new InvalidDataException("MIDI event times are not ordered.");
                }

                while (frames != 0)
                {
                    token.ThrowIfCancellationRequested();
                    var count = Math.Min(frames, 4096);
                    synth.Render(count, pointer);
                    for (var sample = 0; sample < count * 2; sample++)
                    {
                        var value = floats[sample];
                        if (!float.IsFinite(value))
                        {
                            throw new InvalidDataException("FluidSynth returned a nonfinite sample.");
                        }

                        var scaled = Math.Round((double)value * 32768, MidpointRounding.ToEven);
                        var quantized = (short)Math.Clamp(scaled, short.MinValue, short.MaxValue);
                        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(sample * 2), quantized);
                    }

                    pcm.Write(bytes, 0, count * 4);
                    frames -= count;
                }
            }
        }
        finally
        {
            pin.Free();
        }
    }

    internal static int Validate(StandardMidiFile midi, int? sequenceIndex)
    {
        if (midi.Format == 2 && sequenceIndex == null)
        {
            throw new NotSupportedException("Format-2 MIDI requires an explicit independent sequence index.");
        }

        var sequence = sequenceIndex ?? 0;
        if ((uint)sequence >= midi.Timelines.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(sequenceIndex));
        }

        if (midi.HasNonConductorTempo)
        {
            throw new NotSupportedException("MIDI audition requires format-1 tempo events in the conductor track.");
        }

        var timeline = midi.Timelines[sequence];
        if (timeline.Duration.TotalSeconds > MaximumSongSeconds)
        {
            throw new NotSupportedException("MIDI audition is limited to ten minutes of source events.");
        }

        foreach (var item in timeline.Events)
        {
            if (item.Status is 0xf0 or 0xf7)
            {
                throw new NotSupportedException("This MIDI audition route does not interpret SysEx payloads.");
            }

            if (item.MetaType == 0x21 && (item.Payload.Length == 0 || item.Payload[0] != 0))
            {
                throw new NotSupportedException("This MIDI audition route supports port zero only.");
            }
        }

        return sequence;
    }

    // Channel/program numbers remain zero-based MIDI values. Null source indices
    // identify the default selections made when the SoundFont is loaded.
    public sealed record PresetSelection(
        int? Track,
        int? Order,
        long Tick,
        int Channel,
        int RequestedBank,
        int RequestedProgram,
        int? ActualBank,
        int? ActualProgram,
        string? Name)
    {
        public bool Substituted => RequestedBank != ActualBank || RequestedProgram != ActualProgram;
    }

    public sealed record Result(
        string SynthVersion,
        int Sequence,
        int EventEndFrame,
        int ReleaseFrames,
        int Frames,
        int ChannelEvents,
        int Rate,
        double Gain,
        int Polyphony,
        IReadOnlyList<PresetSelection> PresetSelections);

    private sealed class Api : IDisposable
    {
        private readonly Query _active;
        private readonly Delete _deleteSettings, _deleteSynth;
        private readonly GetPreset _getPreset;
        private readonly GetProgram _getProgram;
        private readonly Action2 _noteOff, _program, _pressure, _pitch;
        private readonly Action3 _noteOn, _keyPressure, _cc;
        private readonly Query _presetBank, _presetNumber;
        private readonly CreateSynth _presetName;
        private readonly RenderFloat _render;
        private nint _library, _settings, _synth;

        public Api(string libraryPath, string fontPath)
        {
            _library = NativeLibrary.Load(libraryPath, typeof(FluidSynthMidiRenderer).Assembly,
                DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.SafeDirectories);
            try
            {
                var version = Bind<Create>("fluid_version_str")();
                Version = Marshal.PtrToStringUTF8(version) ??
                          throw new InvalidDataException("FluidSynth has no version string.");
                var components = Version.Split('.');
                if (components.Length < 2 || components[0] != "2" || !int.TryParse(components[1], out var minor) ||
                    minor < 2)
                {
                    throw new NotSupportedException(
                        "MIDI audition requires FluidSynth 2.2 or later in the 2.x series.");
                }

                _deleteSettings = Bind<Delete>("delete_fluid_settings");
                _deleteSynth = Bind<Delete>("delete_fluid_synth");
                _noteOff = Bind<Action2>("fluid_synth_noteoff");
                _program = Bind<Action2>("fluid_synth_program_change");
                _pressure = Bind<Action2>("fluid_synth_channel_pressure");
                _pitch = Bind<Action2>("fluid_synth_pitch_bend");
                _noteOn = Bind<Action3>("fluid_synth_noteon");
                _keyPressure = Bind<Action3>("fluid_synth_key_pressure");
                _cc = Bind<Action3>("fluid_synth_cc");
                _render = Bind<RenderFloat>("fluid_synth_write_float");
                _active = Bind<Query>("fluid_synth_get_active_voice_count");
                _getProgram = Bind<GetProgram>("fluid_synth_get_program");
                _getPreset = Bind<GetPreset>("fluid_synth_get_channel_preset");
                _presetBank = Bind<Query>("fluid_preset_get_banknum");
                _presetNumber = Bind<Query>("fluid_preset_get_num");
                _presetName = Bind<CreateSynth>("fluid_preset_get_name");
                _settings = Bind<Create>("new_fluid_settings")();
                if (_settings == 0)
                {
                    throw new InvalidDataException("FluidSynth could not allocate settings.");
                }

                var num = Bind<SettingNumber>("fluid_settings_setnum");
                var integer = Bind<SettingInteger>("fluid_settings_setint");
                Check(num(_settings, "synth.sample-rate", SampleRate));
                Check(num(_settings, "synth.gain", RenderGain));
                Check(integer(_settings, "synth.reverb.active", 0));
                Check(integer(_settings, "synth.chorus.active", 0));
                Check(integer(_settings, "synth.cpu-cores", 1));
                Check(integer(_settings, "synth.polyphony", RenderPolyphony));
                _synth = Bind<CreateSynth>("new_fluid_synth")(_settings);
                if (_synth == 0)
                {
                    throw new InvalidDataException("FluidSynth could not allocate a synthesizer.");
                }

                if (Bind<LoadFont>("fluid_synth_sfload")(_synth, fontPath, 1) < 0)
                {
                    throw new InvalidDataException("FluidSynth could not load the selected SoundFont.");
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public string Version { get; }
        public int ActiveVoices => _active(_synth);

        public void Dispose()
        {
            if (_synth != 0)
            {
                _deleteSynth(_synth);
                _synth = 0;
            }

            if (_settings != 0)
            {
                _deleteSettings(_settings);
                _settings = 0;
            }

            if (_library != 0)
            {
                NativeLibrary.Free(_library);
                _library = 0;
            }
        }

        public void Event(StandardMidiFile.MidiEvent item)
        {
            var channel = item.Channel;
            var data = item.Payload;
            var kind = item.Message;
            if (kind == 8 || (kind == 9 && data[1] == 0))
            {
                _noteOff(_synth, channel, data[0]); // Unmatched note-off is a legal no-op.
                return;
            }

            Check(kind switch
            {
                9 => _noteOn(_synth, channel, data[0], data[1]),
                10 => _keyPressure(_synth, channel, data[0], data[1]),
                11 => _cc(_synth, channel, data[0], data[1]),
                12 => _program(_synth, channel, data[0]),
                13 => _pressure(_synth, channel, data[0]),
                14 => _pitch(_synth, channel, data[0] | (data[1] << 7)),
                _ => throw new InvalidDataException("Unhandled MIDI channel message.")
            });
        }

        public void Release()
        {
            for (var channel = 0; channel < 16; channel++)
            {
                foreach (var controller in new[] { 64, 66, 123 })
                {
                    Check(_cc(_synth, channel, controller, 0));
                }
            }
        }

        public PresetSelection Preset(int channel, StandardMidiFile.MidiEvent? item = null)
        {
            Check(_getProgram(_synth, channel, out _, out var bank, out var program));
            // get_program retains the requested program after fallback. Query
            // the active preset on this same synthesis thread for the actual one.
            var preset = _getPreset(_synth, channel);
            return new PresetSelection(item?.Track, item?.Order, item?.Tick ?? 0, channel, bank, program,
                preset == 0 ? null : _presetBank(preset), preset == 0 ? null : _presetNumber(preset),
                preset == 0 ? null : Marshal.PtrToStringUTF8(_presetName(preset)));
        }

        public void Render(int frames, nint buffer)
        {
            Check(_render(_synth, frames, buffer, 0, 2, buffer, 1, 2));
        }

        private T Bind<T>(string name) where T : Delegate
        {
            return Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_library, name));
        }

        private static void Check(int status)
        {
            if (status != 0)
            {
                throw new InvalidDataException("FluidSynth rejected a setting or MIDI/render operation.");
            }
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate nint Create();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate nint CreateSynth(nint settings);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void Delete(nint handle);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Query(nint handle);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate nint GetPreset(nint synth, int channel);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GetProgram(nint synth, int channel, out int soundFont, out int bank, out int program);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int SettingNumber(nint settings, [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
            double value);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int SettingInteger(nint settings, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int value);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int LoadFont(nint synth, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int reset);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Action2(nint synth, int channel, int first);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int Action3(nint synth, int channel, int first, int second);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int RenderFloat(nint synth, int frames, nint left, int leftOffset, int leftStride, nint right,
            int rightOffset, int rightStride);
    }
}
