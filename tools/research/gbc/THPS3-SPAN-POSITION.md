# THPS3 integer span-position consumer

The verified cartridge's bank-2 routine `58F2` computes the two bytes at
`D7C0..D7C1` from actor position and an existing larger-class anchor. The
immutable `GbcThps3SpanPosition` now implements this bounded calculation.
It does not execute the callers' movement, controller decisions or dynamic
collision-map changes.

## Exact source contract

The inputs are world x at `D79D`, world y at `D7A0`, anchor x/y at
`D7BC/D7BE`, span at `D7BA` and orientation at `D7BB`. The six authored
families supply spans 32/48/72 and orientations 0/1. The public API rejects
other values and preserves every unsigned 16-bit coordinate bit.

`5926` computes x-minus-anchor and y-minus-13-minus-anchor with 16-bit wrap.
A negative wrapped y becomes zero. A negative wrapped x becomes its unsigned
two's-complement magnitude and sets the horizontal sign input. This includes
the `8000` magnitude, which remains `8000` on negation.

`12F5` handles zero axes before jointly shifting both magnitudes until each
fits in a byte. `1305` then jointly shifts their bytes until both are at most
128, checking zero axes between shifts. For nonzero x/y, it reads the byte at
bank 4:`4000 + (x-1)*128 + (y-1)`. All 16,384 bytes of that bank belong to this
lookup extent. The implementation reads these exact source bytes; it does not
replace them with a floating point function.

The axis/sign wrapper `12BA` produces the raw angle, and `58D8` orients it
about `0200`: orientation 0 subtracts the angle from `0200`; orientation 1
subtracts `0200` from the angle. `58F2` multiplies by the family span and stores
the low 16 bits. These are native integer values without an assigned physical
time or normalized distance unit.

Source metadata retains fixed `12BA..1357` (158 bytes), bank 2:`58D8..5964`
(141 bytes), bank 4's complete lookup table, and the selected table byte when
applicable. Source reads return copies. The overload accepting a collision
anchor verifies every field against `ReconstructAnchor` before use.

## Independent expectations

`thps3_span_position.py` executes original ROM instructions and checks a
separate semantic calculation against their intermediate and final results.
The portable fixture contains **17,744 original calls**: 16,384 table cases,
1,350 axis/sign/reduction/wrap cases across all six families, and ten distinct
inputs from twelve retained native anchor snapshots. Two snapshots have the
same math inputs and retain separate provenance records.

Nine additional cases select an original larger-class vertical-search result
from every initial level, then execute original `584A` and `58F2`. The combined
fixture generation executes **2,636,442 original instructions**. A separate
review also checked 384 full-word inputs / 70,925 instructions. The original
ROM remains unchanged.

The retained native anchors are **inputs only**. These fixtures do not claim
a native `58F2` return, natural reachability for every larger shape, or a full
movement simulation. The original runner checks returned registers, while the
production contract exposes the owned intermediate values and `D7C0` result.

```powershell
python -B tools/research/gbc/thps3_span_position.py --golden tests/NeversoftMultitool.Tests/GoldenFiles/GbcThps3SpanPosition.json
```

Two Core tests cover every fixture/table byte, all original source extents,
anchor validation, immutable source copies and rejected/cancelled inputs.
The optional `gbc-collision --vertical --span-position` route adds this
inspection at the explicit input world point when the search returns a larger
class. Otherwise it reports `noLargerClassAnchor` with no invented math result.
Existing vertical JSON omits the new field unless requested. The coordinated
build passes with 24 existing warnings and no errors; all 20 focused tests
pass (two span Core, eleven collision CLI and seven THPS2 artwork facts).
The actual CLI independently exports **ten files / 77,052 bytes / sixteen
queries**, matching **4,785 original instructions**, including 997 span-math
instructions. Both ROM and executing CLI bytes/mtime remain unchanged during
that verification. The report retains the exact command lines and executable
identity at `TestOutput/gbc-integration/thps3-span-position-01-validation.json`.
The independent actual verifier is `validate_thps3_span_export.py`.
