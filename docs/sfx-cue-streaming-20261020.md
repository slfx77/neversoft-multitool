# Physical SFX cue-table streaming — October 20, 2026

Source-only successor to `621d973b`; **UNBUILT / UNEXECUTED**.

`SfxPathResolver.TryParseEntries` now reads the physical cue table through a
borrowed stream instead of `BinaryProbeReader.TryReadAllBytes`. Its companion
lookup and sibling-alias scoring callers use this same path. Existing byte-array
and declared N64-layout entry points wrap their arrays in a local read-only
`MemoryStream` and delegate to the same grammar; there is no second parser.

The parser accumulates short reads into one 16-byte record. A 4,096-byte buffer
validates or drains the remaining tail without retaining it. Work remains
O(input bytes), with O(cue count) retained result rows and fixed parser scratch;
this does not claim that an arbitrarily large cue list requires bounded memory.
Known and observed input extents above `Array.MaxLength` are rejected. No cursor
is sought or disposed by the stream overload.

Compatibility requirements retained by the implementation are ordered duplicate
cues, loop/program/category/note/pitch/volume fields, the widened big-endian N64
alias, full and partial terminators, zero padding and exact existing format-error
strings. Nonzero record padding remains invalid. Finding malformed grammar does
not stop the physical read: the remaining input is drained through EOF, so a
later I/O failure still becomes `Failed to read SFX file` through the physical
entry point. Format errors remain distinct from that read error.

The separate `621d973b` VAB metadata-prefix reader retains its own 67,616-byte
bound. This change neither replaces VAB waveform scanning nor removes retained
GUI/archive bank arrays, changes cue mapping/rates, or adds cancellation and
codec behavior to the grammar.

Seven new methods declare 24 cases with literal field/error expectations,
forward-only short reads, a virtual one-MiB zero tail, late read failures,
oversize admission, physical parsing and borrowed ownership. The existing
termination suite and synthetic layout contract remain unchanged. The earlier
50-case VAB inventory is retained as preparation. The combined affected cohort
declares 88 cases across 46 methods; ten fixture-dependent corpus methods are
explicitly excluded. Neither source inspection nor a syntactic
tree parse establishes compilation, execution or codec/listening parity.

[Source-hashed callable review](complexity/sfx-cue-streaming-20261020.json)

Next acceptance: one portable application/test build with retained project
references, the exact affected cohort and actual source/payload correspondence.
The earlier Windows `935bf2f7` payload is retained for the separate native Audio
lifecycle probe; it does not qualify this parser successor.
