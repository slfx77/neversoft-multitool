# Portable SMAF FM audition

`SmafFile`, `SmafTimeline` and `SmafPortableFmRenderer` provide a bounded MA-2
HandyPhone score reader and an independently written two-operator FM audition.
The model identifier is `PortableSmafFm1`. It preserves authored performance
controls and voice parameters; it does not reproduce handset timbre or emulate
a Yamaha chip. No manufacturer implementation or lookup table is adopted.
The static source provenance and original voice/pitch ledger are retained in
[mobile-smaf-exclusive.md](mobile-smaf-exclusive.md).

## Accepted source and preservation

The first verified profile contains one `CNTI` and unique `MTR1`–`MTR4` chunks,
HandyPhone stream format 0, duration/gate timebase 2 (four milliseconds),
`MspI` complete-sequence seek bounds, `Mtsu` authored voices and `Mtsq` events.
Original byte length, SHA-256, CRC, every chunk payload, absolute byte offset,
event order/time/raw encoding, setup header, operator bit field and binding
remain available. Partial seek ranges, unknown chunk/event forms, unsupported
controllers and unresolved voice bindings fail explicitly.

The parser accepts exact two/four-operator voice records, while this synthesis
model requires two operators, serial algorithm 0 and raw/basic octave 1.
There is no default instrument substitution. The 49 corpus definitions all fit
that model. Pitch conversion retains the original packed integer, original
block/FNUM, source-quantized MA-3 block/FNUM/register and model Q32 phase step.
The 295 native pitch commands are never rounded to MIDI notes.

The scheduler has stable event/off queues; offs win timestamp ties. Preparing
the next normal note replaces the first pending strictly later off on that
channel. Native paired-register lookahead requires more than ten bytes before
the authored stop. It retains both source records. These branches derive from
`Set_EvList`, `Set_OffList`, `Search_OffList2`, `Set_Event` and `Direct_PitchBend2`.
[Pinned converter](https://github.com/denjhang/MA-3-MegaMod/blob/10099f6cf01c87997ae59c67254cc0ed37d7439e/megagrrl_ymu762%20code/firmware/main/YMU762/mammfcnv.c)

Initial volume 100, expression 127, pan 64 and modulation 0 follow
`MMF_Channel_Volume`, `MMF_Expression`, `MMF_Channel_Panpot` and
`MMF_Modulation_Depth` (header lines 137–140).
[Pinned definitions](https://github.com/denjhang/MA-3-MegaMod/blob/10099f6cf01c87997ae59c67254cc0ed37d7439e/megagrrl_ymu762%20code/firmware/main/YMU762/mammfcnv.h)

## Declared numerical model

These are portable model definitions, not inferred hardware curves. Arithmetic
after table construction is integer; signed division truncates toward zero.
The output is 48,000 Hz, stereo, little-endian PCM16. Events occur on their exact
four-millisecond grid (48 frames per millisecond).

### Oscillators and lookup data

Each operator has wrapping unsigned Q32 phase and a 4,096-entry signed lookup.
Lookup values use nearest-integer rounding, ties away from zero, with magnitude
32,767. Let `s(i)=sin(2πi/4096)`:

| Code | Portable waveform |
| ---: | --- |
| 0 | `s(i)` |
| 1 | `max(s(i), 0)` |
| 2 | `abs(s(i))` |
| 3 | `abs(s(i))` where `i mod 2048 < 1024`, otherwise zero |
| 4 | `sin(4πi/4096)` in the first half, otherwise zero |
| 5 | Absolute waveform 4 |
| 6 | Positive square in the first half, negative in the second |
| 7 | Half-cycle sign times `2^(-8*(i mod 2048)/2048)` |

An ordinary note uses `round(440*2^((note-69)/12)*2^32/48000)` as its base phase
step. Extended pitch first performs the verified integer compatibility scaling
`fnum=floor(originalFnum*0x10911/65536)`, normalizing overflow by halving FNUM and
incrementing block below 7. Its model step is `fnum*2^block*4096`. This retains
native quantization before the model oscillator. Multiplier 0 means one half;
other values are integer multipliers 1–15. Lookup sampling can alias above
Nyquist; no chip-specific muting rule is invented.

The attenuation lookup has 512 Q20 entries
`round(2^20*10^(-index/80))`: each index is 0.25 dB. Pitch ratios have 129 Q24
entries `round(2^24*2^(cents/1200))` for cents −64 through +64. The combined
little-endian waveform/attenuation/ratio/envelope-duration/note-step bytes have SHA-256
`7b45e7970e1a347a48819046e18f3dd070f515901f94724fd6cdaf5c237cf18e`.
The renderer rejects a runtime whose math library produces different table
bytes, rather than silently changing PCM.

### Envelopes and levels

Envelope levels use Q30 and a per-frame increment/decrement
`ceil(2^30/duration)`. Attack rises linearly to full scale. Decay falls to the
sustain level; decay rate 0 holds full scale. Sustain holds for envelope type 1
or release rate 0, otherwise decreases using the release duration. A key-off
starts release from the current level. Release rate 0 has a finite declared
duration, and the sustain flag selects release index 4. Values clamp exactly at
their endpoint; zero becomes idle. The carrier becoming idle completes a voice.

Durations below are samples at 48 kHz before key-rate scaling, in index order
0–15:

```text
attack  16384 11585 8192 5793 4096 2896 2048 1448 1024 724 512 362 256 181 128 91
decay       0 131072 92682 65536 46341 32768 23170 16384 11585 8192 5793 4096 2896 2048 1448 1024
release 262144 185364 131072 92682 65536 46341 32768 23170 16384 11585 8192 5793 4096 2896 2048 1448
```

Sustain level is attenuation index `SL*12` (3 dB steps); total level uses
`TL*3` (0.75 dB steps). Positive whole octaves above middle C add key-scale
attenuation `[0,6,12,24]` quarter-dB units per octave, capped at index 511.
Octaves are obtained from integer base phase steps, bounded −8 through +8.
When key-scale rate is enabled, duration is shifted by
`clamp(trunc(octave/2), -2, 2)`; a positive shift shortens it. Pitch updates
recompute rate/scaling while preserving the current envelope stage and level.

### Modulation, feedback and mix

The voice LFO is a sine with phase step for `2*(LFO+1)` Hz and advances before
each rendered frame. Operator vibrato contributes `2<<DVB` cents when enabled;
the native channel modulation depth 0–4 adds `[0,4,8,16,24]` cents. Multiplying
that sum by signed LFO/32767 and truncating gives the ratio lookup index.
Amplitude modulation uses attenuation index
`(LFO+32767)*(4<<DAM)/65534`, representing 0–1/2/4/8 dB.

Modulator feedback phase is
`(previous+prior)*FB*2^32/(2*32767*16)`. Its output drives carrier phase by
`modulator*2^31/32767`. Operator samples apply waveform, Q30 envelope, Q20
level/scaling and optional amplitude attenuation in that order. No phase or
envelope resets on continuous pitch updates. Native on counters wrap at eight
bits; only a resulting count of 1 starts a new voice.

Each voice is scaled by `volume*expression/127^2`, then linear left/right gains
`(127-pan)/127` and `pan/127`. The sixteen-voice sum is divided by 16 for fixed
headroom. There is no automatic normalization, reverb, limiter or hidden gain.

At authored EOF this portable policy releases any still-held voice and continues
existing releases until zero. It deliberately uses a finite release policy
instead of abrupt native all-sound-off. A tail beyond 120 seconds fails; no
sustain or release is silently shortened. Lower-only frame, release and
operator-work budgets and regular cancellation checks bound synthesis.

## Independent validation

The separately authored C reference in
`tools/research/mobile-jamdat/smaf_fm_reference.c` unpacks the original voice
bytes, recomputes native note counters, builds its own tables, and implements
the declared model as data-oriented state. It receives the independently
recovered schedule, not a C# export. No game or downloaded binary runs.

`prepare_smaf_pcm_reference.py` writes five original-score inputs and six small
analytical inputs. `run_smaf_pcm_reference.py` verifies a silent modulator/DC
square carrier with exact attack/release/pan samples, zero-volume silence,
phase-continuous retrigger invariance and a separate restart case. All eleven
references pass; the five corpus scores total 5,063,058 stereo frames including
their complete releases. The first compiled C# corpus check matches every PCM
byte, frame count, release count and operator-work count.

| Resource | Stereo frames | Release frames | PCM SHA-256 |
| ---: | ---: | ---: | --- |
| 70 | 1,265,749 | 43,669 | `8f972c04ee55c59de92ed744d8358b549d7c83d92eecd4376e6c55247ebf4255` |
| 71 | 3,173,444 | 15,812 | `a5dd5eb2ba61d8deb7faa1558dff9a6336f1c8f8ae5bda3c69b924ee12286a2b` |
| 72 | 186,133 | 45,397 | `2bbafe38b8edf58763fab1c1da442ba95ef79a03a03a7e1a84a6424648dca50d` |
| 73 | 258,901 | 92,821 | `abd7a0f5a72c65b549dad34b6dd3500fea88c74bb9bfdbf6197696430e390537` |
| 74 | 178,831 | 25,807 | `613192ef95823124cb95080041ecae44804c6a0c5443383b29fe4daae1139c92` |

Independent canonical metadata includes all 61 original chunks, 49 voices/98
operators, 3,202 source events and 4,711 scheduled commands. Exact JSON property
comparison checks every field, array order and source byte/offset, rather than
only an implementation-generated digest. Its golden is 1,648,404 bytes with
SHA-256 `51f3cc7aeb8f94174bba67826c9874941f58339055b51aedbed81420fbd407d0`.
Synthetic tests additionally cover unused native ordering/state boundaries.
The full integration suite passes all 46 tests with zero skips. CLI and Windows
builds complete without errors. Actual `smaf-render` and generic `audio` exports
both match all five original scores: every PCM byte, 4,711 scheduled commands,
295 native pitch commands and complete score/timeline metadata agree with the
independent references. All ten exports preserve the original package and raw
SMAF files. The reproducible checker is `validate_smaf_audio_export.py`; its
report is `TestOutput/mobile-smaf-cli-smoke/verification.json`.
