# THPS4 PS2 packaged collision ownership

## Summary

THPS4 PS2's thirteen authored main scenes do not have loose same-directory COL
companions. The final build's `SKATE4/Scripts/Levels.qb` selects collision PREs
instead. The optional overlay reader handles those thirteen main packages and
the two independently owned editor-shell packages, without changing the shared
PRE/LZSS readers or the render-only level composition path.

This is a bounded final-build profile, not a general PRE-to-GEOM matcher. The
editor mains are geometry dictionaries for later instancing: rendering their
raw collision and shell does **not** reconstruct a playable custom park.

## File identity and ownership

The source manifest is 25,557 bytes, SHA-256
`a04108177ed37a775d8208007fdf3b9bca8aa818ac46e61a2cac72b7a7ad7c81`.
Its thirteen main names are `alc`, `cnv`, `jnk`, `kon`, `lon`, `sch`, `sf2`,
`zoo`, `skateshop`, `hof`, `motox`, `sk4ed`, and `sk4ed2`. Each has an explicit
`colpre` string. The two editor entries additionally own `sk4ed_shell` and
`sk4ed2_shell` respectively.

The reader resolves only the unique same-build loose layout:

```
SKATE4/
  Scripts/Levels.qb
  Levels/<owner>/<owner>.geom.ps2
  pre/<authored colpre>
      ::Levels/<owner>/<owner>.col.ps2
```

For a shell, the package name is the script-authored expression
`outer_shell + "col.pre"`; its internal entry is likewise the exact shell owner.
Case and slash variants are accepted without stripping leading paths or
resolving traversal. Missing, ambiguous, cross-owner, or malformed selections
decline. Canonical loose skies, shells selected on their own, and residue cannot
fall through to generic same-stem lookup. The direct `SKATE4.WAD` level namespace
also declines: direct WAD composition is not established by this profile.

## PRE v2 framing

All fifteen source packages use this exact single-entry compressed profile:

| Offset | Field | Required value or meaning |
| --- | --- | --- |
| `0x00` | u32 total bytes | Exact physical package length |
| `0x04` | u32 version | `0xABCD0002` |
| `0x08` | i32 entry count | One |
| `0x0C` | i32 expanded bytes | Positive, complete COL length |
| `0x10` | i32 compressed bytes | Positive, exact token-stream length |
| `0x14` | i16 name bytes | Minimal four-byte-aligned NUL-terminated ASCII extent |
| `0x16` | u16 reserved | Zero |
| `0x18` | name, then compressed bytes | Exact owned entry; zero name/data alignment padding |

Compressed data ends at the declared padded EOF; no second entry or residue is
accepted. The LZSS ring has 4,096 slots, starts writing at 4,078, and initializes
the preceding slots to spaces. Flag bits are consumed low-to-high; one denotes
a literal, zero a two-byte reference with a 12-bit ring index and length 3–18.
Overlapping copies and wraparound are supported. References to the initially
unwritten final eighteen slots are rejected until this stream writes them.

The reader preflights every complete token before allocating output. It rejects
clipped final references, trailing compressed bytes, impossible expansion,
nonzero unused final flag bits, and unknown framing profiles. These are scoped
checks established by all fifteen packages, not changes to the tolerant general
archive reader. Cancellation is checked during preflight and materialization.

## COL v8 storage and validation

The existing distinct v8 parser handles a 32-byte header, 64-byte object records,
a 16-byte-aligned vertex pool, mixed 12-/8-byte face records, and the complete
BSP node/index tail. Vertex records are sixteen bytes: float32 XYZ and RGBA,
not half-float coordinates. The source's aggregate vertex-kind counts are zero;
the known exporter alternative explicitly writes the float count.

Object vertex ordinals and face byte offsets must form exact, non-overlapping
pool partitions. Every face uses object-local vertex indices. BSP nodes and leaf
index ranges must cover their respective pools exactly, remain acyclic/unshared,
and reference every authored face in its owning object. Finite positions and
bounds, known flags, complete records, and exact EOF are required.

Across the fifteen payloads: 18,789,082 expanded bytes, 10,766 objects,
538,221 vertices, 486,113 authored faces, 67,170 BSP branches, 77,936 leaves,
and 1,143,315 BSP face references. The common writer omits 779 degenerate faces
and emits 485,334 overlay triangles. The thirteen composed documents retain
their original 837,055 render triangles, plus those optional collision triangles.

## Same-space validation and runtime meaning

All 9,545 raw render-object nodes have unique same-checksum collision objects.
GEOM stores a center and half-extents; COL stores min/max. Reconstructing those
bounds agrees within one float ULP at the participating coordinate magnitude.
The overlay reader also requires a non-degenerate collision triangle whose
three corners each match decoded vertices from that same render object within
1/32 unit per axis, half the PS2 VIF position step. All fifteen assets provide
such a coordinate anchor. Raw/parsed leaf identity and finite geometry are
checked; transformed/instanced node profiles are not guessed.

This does not require collision and visual topology to be identical. Some
collision surfaces intentionally simplify rendered objects; 160 nonempty
checksum-matched objects have no shared vertex even within 1/16 unit. Some
ordinary-level objects also have runtime-local/dynamic geometry outside their
stored object bounds. A universal vertex-inside-header-box test would therefore
reject valid source data.

Shipping QB markers 249 and 251 load the editor main with `is_dictionary` and
the shell with `no_supersectors`. Markers 409/412 load the main collision PRE
and scene; markers 419/421 separately load the shell collision. These are literal
numbered QB terminators, not reconstructed source-text line numbers. Editor
startup/PRK placement, animated level objects, collectables, and gameplay logic
remain separate work.

The collision-only manifest validates a contiguous classic QB token stream,
exact EOF, checksum names, all thirteen owners, unique global symbols, flat
literal owner components, and unconditional ordinary-loader statement boundaries.
The complex generic/editor loader bytecode is fingerprinted as a whole, including
control flow. Modified or unknown logic declines instead of treating mere call
presence as proof. Render-only manifest parsing remains independent.

Main and shell are both parsed and aligned before mutation. Failure or
cancellation rolls back the whole optional overlay. Each component retains its
own package/entry provenance and dictionary role in the model document, Blender
metadata, and `neversoftThps4Ps2Collision` glTF scene extras. Overlay is off by
default; enabling it must not change the underlying render layers or textures.

## Evidence trail

- Production: `Thps4Ps2CollisionManifest`, `Thps4Ps2CollisionPackage`,
  `Thps4Ps2CollisionAlignment`, `Thps4Ps2CollisionOverlayResolver`, and `ColFile`.
- Regression/corpus gates: `Thps4Ps2CollisionPackageTests`,
  `Thps4Ps2PackagedCollisionCorpusTests`, and `Thps4Ps2CollisionOverlayTests`.
- Retained source audit and reproducible probes:
  `TestOutput/thps4-packaged-collision-triage-20260905/`.
- Build/test/export/viewer results:
  `TestOutput/thps4-ps2-packaged-collision-20260905/README.md`.
- `Sample/thug/Code/Core/compress.cpp` corroborates LZSS history semantics;
  `Sample/thug/Code/Gfx/NGPS/p_nx.cpp` corroborates dictionary-load behavior.
  THUG's v9+ collision-version assertion is **not** THPS4 v8 layout evidence.
