# Proving Ground SMAF audio

The supplied Proving Ground package `7a90c4a5d373366ef7cf6d2f503d70e26cb4593bb4fe10babd3c2ffec761b8e1`
contains five SMAF scores in `res5.raw`, resource IDs 70–74. They total 15,197
bytes. `tools/research/mobile-later-j2me/inspect_pg_smaf.py` verifies the original
JAR hash/ZIP CRCs, every bundle range, all nested chunk boundaries, and all five
SMAF CRCs. The complete retained-byte/event report is `output/mobile-pg-smaf.json`.
No game code runs.

All seventeen tracks use Handy Phone Standard stream sequences with 4 ms
duration/gate units. Each seek range starts at zero and ends at its four-byte
end-of-sequence marker. There are 1,375 notes, 571 long and 487 short expression
events, 127 volume changes, 63 octave shifts, 61 bank/program/pan changes each,
25 short modulation events, 19 no-ops and 17 end markers. The five event timelines
end at 25,460, 65,784, 2,932, 3,460 and 3,188 ms; all encoded note gates close
before those ends. Original order, bytes, offsets and timing remain in the report.
The containers have score and contents chunks only; there are no graphics or PCM
chunks inside these five files.

The grammar, timebase mapping, pitch reference and checksum come from Yamaha's
[SMAF 3.05 specification](https://img.atwiki.jp/mmfuta/attach/19/78/SMAF3.05.pdf),
sections 4.1, 4.4.1 and 9.2. The note reference is explicit: mid-high A is 440 Hz.
It maps to MIDI note 69 before the authored octave-shift state.

The shared Audio-tab preview/export adapter, generic `audio` command and dedicated
`smaf-render` command now produce 48 kHz stereo PCM16 WAV plus a complete JSON
companion. No external synthesizer or SoundFont is needed. The manifest retains
the original SMAF bytes, every chunk, event and voice, scheduled commands,
converted native pitch values, numerical policy and dependency-table hash.
The [portable FM policy](mobile-smaf-fm.md) is explicit: authored voices and
controls drive synthesis, but this does not reproduce handset hardware timbre.

There are 49 setup-exclusive messages and 335 timed
exclusive messages. The latter appear only in IDs 71 and 72 and have forms such
as `43 03 90 b8 67 f7` and `43 03 90 c8 0a f7`; the [extended-command audit](mobile-smaf-exclusive.md) now resolves their full-score
register, pairing, key-on/update and queued key-off semantics from static source.
An independent scheduler retains all 295 effective commands alongside the 335
original messages. Forty-six targeted tests pass without skips. Five original
scores match all 5,063,058 stereo frames from the independent C numerical model,
including complete release tails. Six analytic cases check oscillator, pan,
volume, retrigger and continuous-phase behavior. Complete parsed metadata and
all 4,711 scheduled commands match the independent parser/scheduler. Ten actual
dedicated/generic CLI exports match the full reference PCM and manifests.
Malformed profiles, output collisions, budgets and cancellation are covered.
The source-duration probe reports authored score duration; rendered WAV duration
also includes the audible release tail.

The Apache-2.0 [Yamaha SMAF Player](https://github.com/akustikrausch/yamaha-smaf-player)
was inspected at revision `627f7ad8583ce34c5fec0269ef9778167af080d6` in the isolated
research-tools directory. It is a candidate reference, not an adopted dependency.
Its Handy Phone decoder sends timed exclusives only to a voice-definition parser;
the supplied short parameter messages cannot pass that parser and are ignored.
Its 0x10–0x13 timebase table also differs from Yamaha's specification, although
the supplied files all use 0x02. These gaps prohibit treating an unmodified render
as a complete performance reference. Its approximate default FM bank and custom
FM engine also require an explicit audition policy and validation.
