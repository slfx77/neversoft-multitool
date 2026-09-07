# Optional vgmstream DSP verification oracle

The Wii DSP corpus tests optionally compare production PCM with the official
Windows x64 **vgmstream r2117** command-line decoder. This is an external test
oracle, not an application dependency, automatic installation, or a claim of
native Wii hardware/mixer/resampler/loop-playback parity.

## Pinned acquisition

- Project: [vgmstream](https://vgmstream.org/), by the vgmstream contributors.
- Release: [r2117](https://github.com/vgmstream/vgmstream/releases/tag/r2117),
  published 2026-05-19.
- Source commit: `71e2361042531fe767fb98300cf8c1ee95e539a0`.
- Official asset: [vgmstream-win64.zip](https://github.com/vgmstream/vgmstream/releases/download/r2117/vgmstream-win64.zip).
- Archive SHA-256 (also published in the official release asset metadata):
  `6C4A8A3813864FEFED081BBD337DBC0AD93BF88E0B92F5DB98D7AB258B22DC6C`.
- `vgmstream-cli.exe` SHA-256, independently measured after acquisition:
  `29DF08C557ADA8269C92A6ABFE3886AD2F65849B0B26BA78A0819B363BBC5B85`.
- Executable size: 2,876,928 bytes; locally checked version: `r2117`.

The audit's downloaded payload is retained outside Git under
`TestOutput/wii-dsp-decoding-20260906/oracle/r2117/`. Keep all shipped notices,
including `COPYING`, and accompanying DLLs with the executable. Upstream's
[COPYING](https://github.com/vgmstream/vgmstream/blob/71e2361042531fe767fb98300cf8c1ee95e539a0/COPYING)
records its copyright and permission notices; bundled dependencies carry their
own notices. Record acquisition time, archive/executable hashes, reported
version, commands and output evidence with any new audit. Do not commit binaries
or place them on PATH as part of these tests.

## Opt-in test use

Set `NMT_VGMSTREAM_PATH` to the full path of the pinned `vgmstream-cli.exe`.
An absent variable skips only the external-oracle tests. A configured missing
file or executable hash mismatch fails rather than silently selecting another
decoder. `WiiDspExternalOracle` never downloads, installs, or launches a shell.

The helper batches at most 32 isolated inputs per invocation, passes `-i` to
decode each authored stream once without loop repetition/fades, drains both
diagnostic pipes, and applies a two-minute test-only timeout with bounded
process-tree cleanup. Inputs and generated `input.dsp.wav` files belong in
fresh caller-owned TestOutput subdirectories, with one input per directory to
prevent automatic dual-stereo companion pairing. Each caller must preflight
every predictor index as 0–7 and validate every output's exact PCM content,
sample count, channel count and rate. Exit zero alone is not proof that every
input decoded or that a WAV was completely written.

## All-zero coefficient recognition exception

r2117's standard DSP recognizer rejects a table containing 16 zero coefficients
as a detection heuristic (`src/meta/ngc_dsp_std.c`, lines 81–83). This is not a
restriction of its DSP codec. The bounded real Downhill Jam witness
`thdj_misc/th_newrecord_00` has 3,232 unchanged source bytes: standard recognition
fails, while the raw-DSP TXTH route decodes its authored 5,488 mono samples at
22,050 Hz, all zero. This witness does not by itself establish the full corpus
gate; retain the separate sweep results.

For this exact all-zero-table exception only, the corpus test places the following
`input.dsp.txth` alongside the isolated, byte-identical `input.dsp`:

```ini
codec = NGC_DSP
channels = 1
sample_rate = @0x08:BE
start_offset = 0x60
sample_type = samples
num_samples = @0x00:BE
coef_offset = 0x1C
coef_endianness = BE
hist_offset = 0x40
hist_endianness = BE
loop_flag = 0
```

The existing `-i input.dsp` invocation then falls back to TXTH and still writes
`input.dsp.wav`. Header and body default to that original input; offset reads
default to 32-bit values. The
[pinned TXTH implementation](https://github.com/vgmstream/vgmstream/blob/71e2361042531fe767fb98300cf8c1ee95e539a0/src/meta/txth.c#L497)
loads all 16 signed coefficients without the standard recognizer's nonzero
heuristic and preserves both signed initial histories at `0x40/0x42`.
The [pinned TXTH syntax](https://github.com/vgmstream/vgmstream/blob/71e2361042531fe767fb98300cf8c1ee95e539a0/doc/TXTH.md#L383)
documents the coefficient and history fields.

No source header, coefficients, histories or encoded audio are changed, and no
silence is substituted: zero coefficients do not generally imply silent audio.
The external codec must still decode every authored sample, and the test must
compare the actual PCM. The caller rejects stale sidecars before each batch and
removes each sidecar afterward so it cannot affect another input. Its
`ZeroCoefficientTables` summary records this exception. Describe these outputs
as **vgmstream r2117 raw DSP via TXTH**, not successful standard DSP-header
recognition. All other inputs retain the normal recognizer route.

## Reference scope

The r2117 [standard DSP parser](https://github.com/vgmstream/vgmstream/blob/71e2361042531fe767fb98300cf8c1ee95e539a0/src/meta/ngc_dsp_std.c)
explicitly supports extensionless Downhill Jam Wii files and loads their authored
coefficients, initial histories and sample count. Its
[DSP decoder](https://github.com/vgmstream/vgmstream/blob/71e2361042531fe767fb98300cf8c1ee95e539a0/src/coding/ngc_dsp_decoder.c)
uses high-nibble-first 14-sample/eight-byte frames, +1024 predictor rounding and
signed-16-bit saturation.

This release predates research reference commit
`52741d92fb3449dca125aee44c034c33f8cd7abd`. The valid-stream DSP arithmetic is the
same, but the later revision adds a predictor-index clamp absent from r2117.
Do not use this executable as a malformed-input rejection oracle. FFmpeg THP
rounding and Dolphin accelerator saturation differ from this standalone-file
contract; passing these tests must not be described as native hardware parity.
