# Proving Ground SMAF extended notes and voices

This research closes the timed-exclusive parameter gap recorded in
[mobile-smaf.md](mobile-smaf.md). The independently written parser, scheduler and
portable FM model are described in [mobile-smaf-fm.md](mobile-smaf-fm.md).
No game or downloaded implementation ran.

## Original corpus verification

`tools/research/mobile-jamdat/inspect_smaf_extended_notes.py` rereads the original
JAR `7a90c4a5d373366ef7cf6d2f503d70e26cb4593bb4fe10babd3c2ffec761b8e1`, checks its
SHA-256 and ZIP CRCs, then checks every bundle/chunk boundary and all five SMAF
checksums through the independent census parser. Its complete byte/field census
must equal `output/mobile-pg-smaf.json`. Originals remain unchanged.

Run from the repository root:

```powershell
python tools/research/mobile-jamdat/inspect_smaf_extended_notes.py
```

The retained report is `output/mobile-smaf-extended-notes.json`. It contains all
335 timed message bytes, offsets, orders and times; 49 complete voice records,
repacked operator-byte checks, native converted voice bytes and all bindings.
The canonical stream-ledger SHA-256 is
`e61e74e9e2e9a66a612130c7966d31d77163949111c0cd4179712624e2bd84d6`.

| Score resource | Track | Raw timed messages | Combined pairs | Native pitch commands |
| --- | ---: | ---: | ---: | ---: |
| 71 | 3 | 319 | 32 | 287 |
| 72 | 2 | 8 | 4 | 4 |
| 72 | 3 | 8 | 4 | 4 |

The 295 commands comprise 104 on/update and 191 off/pitch commands. All 61 program
changes, 1,375 ordinary notes and 295 direct commands resolve to authored voices.
There is no default-bank fallback in this corpus. All 49 definitions have two
operators, algorithm 0, basic octave 1 and no sustain flag; they produce 18 distinct
converted voice bodies. Authored waveforms are 0/1/2/3/5/6/7. Feedback, LFO,
multiplier, envelope rates, levels, scaling and modulation fields remain explicit.

## Manufacturer source evidence

The public MA-3-MegaMod mirror is pinned at revision
`10099f6cf01c87997ae59c67254cc0ed37d7439e`. Files under
`megagrrl_ymu762 code/firmware/main/YMU762/` identify Yamaha 2001–2003 copyright.
This is a modified firmware mirror, not a verified pristine SDK distribution.

| File | Version | SHA-256 |
| --- | --- | --- |
| `mammfcnv.c` | 1.3.7.5, 2003-04-08 | `c9041d26c2a86bc271fbf2a2cd8d018dc5ed1a5bc7779570c87a3da369319e35` |
| `masnddrv.c` | Driver in the same tree | `cb7bd66153ca8e765ad15820fd8256283124abad411d5dbde36d405a3bcb66fb` |
| `maphrcnv.c` | 1.6.1.0, 2003-04-04 | `db68c38a39e9e9e8a5b3d8fcb0374d7cf8697ca7ae43f355abe9debb6bf8bf96` |
| `matable.h` | Driver tables | `d2dd2efd2891f3b3ce5f358e04a968dd0b67ec360fec566f2bedc0a8885bda5f` |

The full-score converter recognizes `43 03 90 Bn/Cn value F7`: B stores low pitch,
C stores high pitch, and the low nibble selects a global channel. Registers start
at zero. An immediately adjacent opposite-register event with zero duration is
combined; subsequent single writes remain effective. High bit 5 selects key-on;
the remaining five bits and low byte form block/FNUM. The separate phrase path
uses different channel addressing and initial-register flags. Voice loading and
bank/program binding are also explicit. Relevant functions: `Direct_PitchBend2`
(2005), `Get_Param_MA2` (1662), `Set_Voice2` (1755), `Bank_Program2` (1966),
`NextEvent2_PlayS` (2198). Line numbers count LF only.
[Full-score converter](https://github.com/denjhang/MA-3-MegaMod/blob/10099f6cf01c87997ae59c67254cc0ed37d7439e/megagrrl_ymu762%20code/firmware/main/YMU762/mammfcnv.c)

The driver extracts 10-bit FNUM and three-bit block. Untransposed MA-2 to MA-3
conversion scales FNUM by `0x10911 >> 16`, then normalizes overflow. Its first on
command starts a voice; further on commands update velocity/pitch. Off commands
clear the channel note counter and write pitch after key-off. It does not round
these commands to semitones. See `GetFmBlockFnumMa2` (959), `GetSlot` (554),
`MaSndDrv_NoteOnMa2Ex` (2236), `MaSndDrv_NoteOffMa2Ex` (1771).
[Sound driver](https://github.com/denjhang/MA-3-MegaMod/blob/10099f6cf01c87997ae59c67254cc0ed37d7439e/megagrrl_ymu762%20code/firmware/main/YMU762/masnddrv.c)

## Provenance and implementation boundary

The mirror has a [GPLv3 root license](https://github.com/denjhang/MA-3-MegaMod/blob/10099f6cf01c87997ae59c67254cc0ed37d7439e/LICENSE)
and a nested [BSD-2-Clause firmware license](https://github.com/denjhang/MA-3-MegaMod/blob/10099f6cf01c87997ae59c67254cc0ed37d7439e/megagrrl_ymu762%20code/firmware/LICENSE)
attributed to kunoichi labs / natalie null. A separate Yamaha redistribution grant
was not located. No mirrored driver/converter code is adopted or redistributed.
Source downloads and license fingerprints are isolated in
`output/mobile-smaf-exclusive-audit/`; the research script checks source hashes.

The implemented route is an independently written managed scheduler and
two-operator portable FM audition. It retains every original parameter and
command and preserves continuous pitch updates. Its oscillator/envelope policy
and independent validation are recorded separately. Device timbre, analog output
and chip-exact envelopes are outside that claim. Unknown voice/control forms
reject before synthesis; finite release and work limits are explicit.

The inspected Apache-2.0
[portable FM candidate](https://github.com/akustikrausch/yamaha-smaf-player/blob/627f7ad8583ce34c5fec0269ef9778167af080d6/src/ma_fm_core.cpp)
is not an unchanged playback reference: its curves are approximate, and its
surrounding player omits these timed commands. Its MA-2 parser also masks the bank
high bit and leaves the sustain flag unmapped. These are reasons to retain the
verified parser/command ledger independently of the eventual portable DSP.
