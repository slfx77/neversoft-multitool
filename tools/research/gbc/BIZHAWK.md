# GBC BizHawk observation workflow

`run_bizhawk_probe.py` prepares a private copy of the vendored BizHawk 2.6.3
installation, ROM, config, and Lua script in a **new** `TestOutput` subdirectory.
It launches a bounded hidden child and preserves hashes of the original ROM and
vendored config. It does not attach to or terminate an existing emulator session.
Use this for unfinished source-format research; game execution and captures are
evidence for the independent parsers, not a substitute for exported asset data.

```powershell
python tools/research/gbc/run_bizhawk_probe.py '<imported ROM>.gbc' `
  --output TestOutput/gbc-bizhawk/thps1-intro --frames 1800 --capture-every 300 `
  --press 600:Start:2 --audio
```

Add `--prepare-only` to create and inspect the complete run plan without launching.
Outputs include `run.json` (source hashes, exact command, live PID, final result),
`probe.txt`, frame/register TSV, PNGs, complete VRAM/OAM/WRAM/HRAM and bus IO dumps,
text-format native savestates, and optional `audio.wav`. Timeout kills only the
specific child process created by the launcher. A complete probe requires a
terminal `complete frame=` record; a process exit alone does not prove success.

For a source-loader watch, choose one exact System Bus address and a short frame
window, for example `--watch write:0x8000 --trace-start 100 --trace-end 110
--max-hits 256`. The callback is unregistered at its hit or frame bound. Do not
treat no hits as a complete source audit; DMA and bank switching need their own
source-level examination.

Use repeated `--peek 0xC4F6` arguments (maximum 16) to retain selected bus bytes
such as source-proven bank shadows alongside the registers. These are debugger
reads. Ordinary probes issue no CPU-register or memory writes.

For a controlled THPS3 bitmap-loader oracle, `--thps3-screen-selector 3`
(indices 0..8) replaces A at the first exact `0D08` execute callback, then
immediately removes the callback. This option requires the verified THPS3 ROM
hash and at least 120 frames; it owns the single watch. The intervention is
recorded in `run.json` and `probe.txt`. It changes only the isolated emulator's
register state. Such a run verifies the original loader's output for the selected
authored record; it does not prove that normal gameplay selects that record.

`--thps3-level-selector 0` instead installs a separate one-shot callback at
`2E68`. It replaces A with one of the nine verified level selectors and preserves
the ordinary watch, allowing `--watch execute:0x2EE7 --max-hits 1
--capture-on-watch` to dump all loaded buffers at the exact return point.
`run.json` records the intervention and its actual before/after/frame; the run
fails unless it was applied exactly once. The two selector interventions cannot
be combined. Spawn state and object scripts retain the natural menu selection,
so controlled level runs establish loader behavior, not complete level play.

The known natural gameplay sequence is `--press 1200:Start:8 --press 1500:A:8
--press 1800:A:8 --press 2100:A:8 --press 2400:A:8` with a 2,700-frame bound.
Use `--trace-start 0 --trace-end 2700 --capture-every 2700 --peek 0xC9B3`.
The natural Foundry load reaches `2EE7` at frame 2475. The level source verifier
accepts exact callback capture stems through `thps3_levels.py --native-load`;
ordinary periodic captures are not substituted for loader-hook evidence.

`extract_bizhawk_state.py <capture>.State --output TestOutput/<new-directory>`
decodes each named native state array, retaining full native paths, byte lengths,
hashes and small scalar values in `state.json`. This uses the installed
`TextState<T>` contract (`Root`, nested `Objects`, base64 `Data`, `ExtraData`) and
the `CoreText.txt` state ZIP member. The member is **JSON followed by a hexadecimal
binary-state backup**, not one JSON document. The extractor parses the JSON prefix
and preserves the complete trailer as `container/binary-state-backup`.

The raw palettes are `p_->cpu/mem_/lcd_/bgpData_` and
`p_->cpu/mem_/lcd_/objpData_`, each 64 bytes containing 32 little-endian RGB555
words. The separate `p_->cpu/mem_/lcd_/ppu_/p_.bgPalette` and `p_.spPalette`
fields are 128-byte arrays of converted ARGB32 colors; they are not the original
palette words. Raw arrays can be compared with ROM palette sources without
changing emulated IO state.

## API evidence from the installed assemblies

The following was checked by decompiling the actual installed managed assemblies
into ignored `TestOutput/gbc-bizhawk`, rather than assuming a newer Lua API:

| Capability | BizHawk 2.6.3 / Gambatte contract |
|---|---|
| Isolated configuration | `--config=<path>` and `--lua=<path>` parsed by `ArgParser`. |
| Core | `Nintendo.Gameboy.Gameboy`, Gambatte-Speedrun r717+; GBC mode, BIOS disabled, deterministic RTC. |
| Lua | Lua 5.1: use `bit.band` etc., not Lua 5.3 bitwise operators. `frameadvance` cannot yield through `pcall`/`xpcall`. |
| Domains | `WRAM`, `ROM`, `VRAM`, `OAM`, `HRAM`, `System Bus`; `CartRAM` only if allocated. Domain-list table is zero-indexed. |
| Bulk reads | `memory.read_bytes_as_array(address, length, domain)` returns a one-indexed table. Raw VRAM contains both banks. |
| Registers | `emu.getregisters()`: PC, SP, A, B, C, D, E, F, H, L. `emu.totalexecutedcycles()` includes callback-relative cycles. |
| Watches | `event.onmemoryread/write/execute(fn, address, name, "System Bus")`; unregister with `event.unregisterbyid(id)`. |
| Callback caveat | `NamedLuaFunction.MemCallback` drops all address/value/flags arguments before invoking Lua. Close over an exact address. A Lua-filtered broad address range cannot attribute its hits. |
| Palette capture | Raw palettes are absent from Lua domains. Gambatte text savestates serialize native named arrays; retain the state rather than writing palette-index IO registers. |
| Screenshot | `client.screenshot(path)` saves the native framebuffer without OSD. The isolated config selects `vivid`: each 5-bit component expands as `(c * 255 + 15) / 31`. |
| State | `savestate.save(path, true)`; isolated `Savestates.Type=1` selects text. Saving palette evidence requires no state load or palette-register write. |
| Audio | `--dump-type=wave --dump-name=<path>` uses `WavWriterV` (16-bit PCM); volume zero mutes local playback without muting core synthesis. |

The local installation's old GBA notes apply to mGBA; they do not establish GBC
callback, DMA, or IO behavior. Dynamic confirmation of each used GBC observation
path is retained with its run before it is used as a decoder oracle.

## Confirmed boot captures

`TestOutput/gbc-bizhawk/thps1-boot-01`, `thps2-boot-01`, and `thps3-boot-01`
each completed a bounded 1,200-frame run with ten screenshots/text states. Their
run manifests confirm unchanged original ROMs and vendored configuration. The
independent state/audio checks are retained in
`TestOutput/gbc-bizhawk/boot-audio-state-verification.json`.

| Title | WAV stereo frames | Nonzero PCM samples | Sample range | Saved states |
|---|---:|---:|---|---:|
| THPS | 884,904 | 779,528 | −9,328..8,010 | 10 |
| THPS2 | 885,286 | 856,497 | −9,601..7,037 | 10 |
| THPS3 | 885,000 | 883,782 | −9,101..5,673 | 10 |

All three WAVs are nonempty 44,100 Hz, stereo, signed 16-bit PCM. These are
emulator observation captures of the driven boot sequence; they do not establish
complete music/SFX selection or independent sound decoding.

Across all 30 states, both raw palettes have the expected 64-byte extent and all
1,920 converted palette colors exactly match the configured vivid conversion.
The native text-state metadata reports CGB mode and matches every appended binary
backup's frame, lag, overflow, cycle, and CGB/SGB fields. Binary backups are
231,361 bytes for THPS/THPS2 and 239,553 bytes for THPS3.

The backup is explained by the installed
`BizHawk.Emulation.Common.StatableExtensions.SaveStateText`: it calls the core's
native text serializer, then unconditionally calls `CloneSavestate().SaveAsHexFast`.
`Gameboy.SaveStateBinary` emits a little-endian native-buffer size and buffer,
followed by lag/frame/overflow/cycle and mode fields (27 bytes of wrapper data).
Local decompilations are retained as `TestOutput/gbc-bizhawk/StatableExtensions.cs`
and `Gameboy.cs`.

## Confirmed THPS1/2 audio driver oracle

The separate `bizhawk_audio_probe.lua` is selected by
`run_bizhawk_probe.py --audio-driver-oracle thps1` or `thps2`. It uses the same
fresh private runtime, hidden child process, wall timeout and original ROM/config
hash checks. Generic input presses and observation watches are unavailable in
this mode; the probe owns its bounded callbacks and clearly logged interventions.

It applies one source-equivalent music request at a completed drain: the game's
music mirror, pending music selector and selected-bank shadow receive the same
values as the fixed-bank selector. The original next VBlank restores the hardware
bank, and the native descriptor consumer starts the music. The probe later writes
effect slot 2 to the pending selector while music channel 1 is active. **This
accepted-effect input bypasses the priority/repeat gate at `000:3F9A`.** It is
not evidence that the original request routine accepted that input naturally.
Every intervention records its frame, core counter, address, old/new values and
purpose; natural selector-write observations are retained separately.

`4002` captures each nonempty drain's entry state. The current probe also captures
every entry during the injected-effect window, including initially empty work
counters: an interrupt can enqueue work before that call returns. THPS1 `405D` or THPS2 `4062`,
with A equal to zero, captures the native completed drain. Every snapshot retains
all 288 driver bytes, mapped-bank fingerprint, bank shadow and register-write
ordinal bounds. Exact instruction callbacks at the verified `E0/E2` write sites
sample CPU A immediately **before** the original `LDH` instruction. The raw write
value therefore comes from the known source register, not discarded memory
callback arguments or masked APU reads. Each event retains instruction bytes/PC,
target register, bank proof, frame and observed core counter. The counter is kept
as evidence; no sample timestamps are inferred.

Both 600-frame runs completed and preserved their original inputs:

| Run under `TestOutput/gbc-bizhawk` | Matched drains | Matched register writes inside drains | Effect overlap / native restoration |
|---|---:|---:|---|
| `thps1-audio-state-01` | 545 / 545 | 1,531 | Frames 241 / 249 |
| `thps2-audio-state-01` | 521 / 521 | 1,398 | Frames 242 / 250 |

`compare_thps12_audio_oracle.py` loaded each captured entry's 288 state bytes and
mapped audio bank into the bounded source instruction runner, executed the actual
cartridge `4002` routine to return, and compared every final state byte and ordered
raw register write. All **1,066 drains and 2,929 writes** matched. No captured drain
crossed a frame/bank boundary or remained incomplete. Both effects were separately
observed restoring the underlying music flags to `9B` through the original
`48C2` return path. THPS2's event is included in matched drain 210. THPS1's event
belongs to an unpaired drain-zero interval, so **its exact restoration transition
was not among the matched drain pairs**. A call whose counters were initially zero can receive
new work during an interrupt; the current probe's effect-window rule retains
that case for the next comparison.

This first comparison establishes native agreement for the research instruction
runner on these selected music/effect scenarios. The separately translated
production `GbcThps12AudioSequencer` now also passes every retained pair and ordered
write through the native-only golden fixtures. Its broader source-instruction
fixtures cover 91 logical music/effect scenarios and 10,920 enqueue/drain steps;
those are supplemental source coverage, not additional BizHawk captures. Neither
comparison covers PCM, APU behavior, cycle placement or the bypassed priority/repeat
gate. The CLI applies the actual translated request functions separately.

Reproduce from the repository root with fresh output names:

```powershell
$thps1Rom = "Sample/Builds/Tony Hawk's Pro Skater (GBC - Variants)/Variants/a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c/game.gbc"
$thps2Rom = "Sample/Builds/Tony Hawk's Pro Skater 2 (GBC - Variants)/Variants/9b3505986288ff7f7648472e3caa555c044ec1f6b0e8f656f64811fd65b489a3/game.gbc"
python tools/research/gbc/run_bizhawk_probe.py $thps1Rom --output TestOutput/gbc-bizhawk/thps1-audio-state-03 --audio-driver-oracle thps1 --frames 600 --capture-every 100 --timeout 120
python tools/research/gbc/run_bizhawk_probe.py $thps2Rom --output TestOutput/gbc-bizhawk/thps2-audio-state-03 --audio-driver-oracle thps2 --frames 600 --capture-every 100 --timeout 120
python tools/research/gbc/compare_thps12_audio_oracle.py TestOutput/gbc-bizhawk/thps1-audio-state-03
python tools/research/gbc/compare_thps12_audio_oracle.py TestOutput/gbc-bizhawk/thps2-audio-state-03
```

The defaults select music slot 1 at/after frame 120 and effect slot 2 at/after
frame 240 when the required channel state is present. Explicit slot/frame options
are available, but another effect's completion/restoration is not guaranteed by
the two proven scenarios. The launcher requires both request applications, overlap
and native restoration to be observed. Reports in each run include `run.json`,
`drains.tsv`, `register-writes.tsv`, `selector-observations.tsv`, `restorations.tsv`,
`probe.txt`, and `source-instruction-comparison.json`.

The later `thps1-audio-state-02` and `thps2-audio-state-02` runs investigate that
entry-time gap and are not additional clean goldens. THPS1 restoration is paired
as drain 2026, but its entry/exit span frames 248/249 with both work counters zero
at both endpoints; the comparison excludes this interrupt-crossing pair. Both
runs exceeded their original 2,048-entry cap while retaining every entry in the
effect window. The old Lua host swallowed callback assertions and continued the
outer frame loop, so their historical `run.json` completion marker was insufficient.
Their comparison reports now explicitly mark `captureExceededDeclaredBound=true`
and return failure. The probe now catches callback errors, records failure and
exits without a completion marker; its configured cap is 8,192 entries. No entry
state is reconstructed to make an interrupted drain appear to match.
