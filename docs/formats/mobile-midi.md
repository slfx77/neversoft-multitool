# Mobile Standard MIDI Files

The accepted J2ME corpus contains 51 distinct Standard MIDI Files at 954 source
locations. This includes loose files, Project 8/Proving Ground bundle members,
and the MIDI objects in American Wasteland's resolved graphs. Original package
SHA-256, ZIP CRCs, resource offsets and every stream identity are checked by
`tools/research/mobile-later-j2me/inspect_mobile_midi.py`; no game code runs.

| Title | MIDI locations |
| --- | ---: |
| Underground | 8 |
| American Wasteland | 44 |
| Downhill Jam | 36 |
| Project 8 | 414 |
| Proving Ground | 452 |

All 51 streams close through every track's final end-of-track event. Forty-seven
are format 1 and four are format 0; fifty use 480 ticks per quarter note and one
uses 120. The distinct streams contain 79,599 events, including 77,119 channel
messages. Sequence durations range from approximately 0.5323 to 106.1038 seconds.
There are no SysEx messages, unknown chunks, extended headers, or tempo events
outside the conductor track in these sources.

The source message set includes note on/off, program change, pitch bend,
modulation controller 1, volume controller 7, and four channel-pressure messages.
All four pressure messages belong to Underground's `cockgun2.mid`, SHA-256
`85e132374bfb40f3cf90d6e24ad3415476cba9c1205141e00a2f7579488f4a58`.
A synthesizer that silently ignores channel pressure is therefore incomplete
even for this supplied collection.

## Timing and independent validation

The reference uses rational seconds and follows the original
[MMA Standard MIDI Files specification](https://midi.org/standard-midi-files-specification).
It retains source track/order, payload bytes, delta ticks, absolute ticks,
running-status use and encoded offsets. Tempo changes take effect after the
elapsed ticks preceding their event. Formats 0/1 share one timeline; format 2
keeps independent sequences. SMPTE division is separate from quarter-note tempo,
including the 30000/1001 rate for division code -29.

Both meta and SysEx messages cancel running status. Unknown meta payloads and
alien chunks remain preserved within their declared lengths. Equal-tick events
use original track and event order. This is a deterministic export ordering;
the files do not specify a different cross-track priority.

SMPTE-offset metadata remains intact, including source offsets around one hour.
Asset playback uses time relative to tick zero rather than adding an hour of
silence. MIDI port metadata in this corpus always selects port zero. These
choices must remain explicit when an integrated playback route is added.

The independent [Mido parser](https://mido.readthedocs.io/en/latest/files/midi.html)
also matches every event status, payload and delta in all 51 streams. Its merged
channel order and floating-point timeline match the rational reference, with a
maximum difference of `8.100187187665142e-13` seconds. `GoldenFiles/MobileMidi.json`
pins all 954 locations, durations and a canonical digest covering every timed
event. The large per-event report stays in `output/mobile-midi-events.json`.

```powershell
python tools/research/mobile-later-j2me/inspect_mobile_midi.py --output output/mobile-midi-events.json
# Optional independent library comparison, using an isolated Mido installation:
python tools/research/mobile-later-j2me/inspect_mobile_midi.py --mido output/research-tools/mido --output output/mobile-midi-events.json --golden tests/NeversoftMultitool.Tests/GoldenFiles/MobileMidi.json
```

## Synthesis work

Integrated MIDI synthesis supports the supplied streams. SoundFont selection defines
portable instrument timbre; the MIDI bytes do not identify the original handset's
instrument samples or speaker response. SMAF is a separate format and is not
covered by this SMF parser or census.

The isolated reference setup uses FluidSynth 2.6.0 and GeneralUser GS 2.0.3.
FluidSynth exposes the required
[channel-pressure and other MIDI messages](https://www.fluidsynth.org/api/group__midi__messages.html)
and [PCM rendering](https://www.fluidsynth.org/api/group__audio__rendering.html).
The SoundFont's [provider license](https://github.com/mrbumpy409/GeneralUser-GS/blob/684543d5e5efaef08d02be50dcda8d552478fa60/documentation/LICENSE.txt)
is retained alongside it. The setup script changes no system installation or
project dependency and does not bundle the font with the application.

`prepare_midi_reference.py` downloads into `output/research-tools/mobile-midi`,
verifies the publisher's FluidSynth release digest and the inspected SoundFont
Git blob, and records source URLs, revision, SHA-256 hashes and license identity.
Audio rendering, release-tail policy and application routing have separate
validation below; event parsing alone does not establish playback fidelity.

The production `StandardMidiFile` core now passes synthetic format/running-status,
tempo, SMPTE, corruption, cancellation and allocation-bound checks, plus the
complete independent event digest at every one of the 954 locations. Its parsing
limits are 4 MiB, 256 tracks, 262,144 events and 24 hours per timeline. CLI/test
and Windows builds passed in the 60-test scene/MIDI batch.

`render_mobile_midi_api.py` independently schedules every channel message through
the FluidSynth float-rendering API at 22,050 Hz, with gain 0.2, polyphony 1,024,
and reverb/chorus disabled. Float samples use round-to-even and saturated PCM16
conversion. At the source-relative end of events, sustain/sostenuto are released
and all notes receive note-off; rendering continues in 64-frame blocks until no
voice remains, with a 120-second limit that fails rather than silently truncates.
An initial two-second-tail experiment left active voices in 33 streams and was
replaced by this complete-release policy. All 51 reference streams now finish
with zero active voices, totaling 52,626,584 stereo PCM frames. Release intervals
range from one 64-frame block to approximately 39.129 seconds. The recorded
SoundFont and library hashes make this audition reference reproducible.

The production `FluidSynthMidiRenderer` passes all 51 independent PCM hashes,
frame counts and complete release lengths. The 58-test animation/MIDI batch
passed without skips. This validates the portable rendering policy; FluidSynth's
internal processing and the selected SoundFont do not establish original handset
synthesis.

The reference records 1,093 initial/default and program-change preset selections.
Three changes in two streams request percussion bank 128/program 30, which the
selected GeneralUser GS bank substitutes with bank 128/program 0 (`Standard 1`).
The affected stream hashes begin `637df0779a6f` (two changes) and `b9225acc41cc`
(one). Requested values, actual preset bank/program/name, and source track/order/
tick remain separate. FluidSynth's `get_program` retains the requested program
after fallback, so the renderer queries the active channel preset on the same
synthesis thread. See the official [MIDI API](https://www.fluidsynth.org/api/group__midi__messages.html)
and [SoundFont preset API](https://www.fluidsynth.org/api/group__soundfont__loader.html).
Adding these queries leaves every prior reference PCM hash unchanged.

The shared `MidiAudio` adapter, `midi-render`, generic `audio` route and desktop
preview are integrated. CLI/test and Windows builds pass with warnings. The
146-test integration run passed 144 cases; its only failures were synthetic JAR
fixtures missing a manifest. After correcting those fixtures, all ten affected
MIDI/N-Gage tests passed without skips. Dedicated, repeated, generic-audio and
archive-source exports match the independent PCM, all preset selections and
complete event metadata. The persistent `cockgun2` CLI smoke also matches its
independent reference and preserves its source hash. A render writes
PCM16 stereo WAV plus a complete MIDI/provenance JSON manifest. Both destinations
are checked before native synthesis and before the first write; original MIDI,
archive carriers, adjacent originals and selected dependencies are protected.
Use a separate output directory for repeatable exports: pre-existing files in the
source directory are conservatively treated as originals.

`midi-render input.mid --library path/to/libfluidsynth-3.dll --soundfont path/to/bank.sf2 -o output`
selects dependencies explicitly. `audio input-directory --midi-library ... --midi-soundfont ... -o output`
accepts the same configuration, while the desktop uses saved Settings paths.
Format-2 MIDI requires `midi-render --sequence-index`; automatic audition rejects
ambiguous tempo ownership, nonzero MIDI ports and SysEx. The displayed source
duration excludes the SoundFont release, while WAV playback includes that release.
