# DS singular and affine animation follow-up

Updated 2026-09-06. **Seven singular-bind DHJ drawing models now export and play
through both production GLB and custom Blender package paths.** General affine
preservation remains open. GBA and independently changing GBC/mobile
implementations are outside this work.

## Verified production increment

The full two-cart binding/bake gate now reports DHJ **128/129 drawing models**
(up from 121), with 193 camera stubs excluded from that denominator. PG remains
**131/135 drawing models**, with 332 camera stubs. All 789 bindings remain
applicable. Cloudcover and the four PG monkey pieces below still reject;
the already-accepted PG clock's affine loss is not fixed.

`TestOutput/nds-singular-verifier-20260906-7d82f831/run-02` verifies all seven
restored models through actual export, serialized skin/texture inspection and
the production CPU loader: 3,748 source frames and 1,402,692 indexed-corner
comparisons including static/bind controls, maximum position error 5.00078e-7.
All 16 saved GLBs have zero Khronos errors/warnings; all four topology synthetics
pass. The fourteen corpus animated/static GLBs are byte-identical to the initial
integration witnesses. The ROM and pinned relevant sources remain unchanged.

The [integration record](../../TestOutput/nds-singular-integration-20260906-bc97ff143ea841a58bacf7b03b536869/README.md)
also retains the normal Windows build, two full binding/bake gates, 47 three-cart
static/composition regressions (18 explicit corpus cases), 2,525 broader default
mesh/animation/rendering passes and all sixteen separately configured Blender
regressions. The broader run leaves 787 explicit tests pending; it is not a full
non-GBA corpus sweep. Failed intermediate attempts remain recorded.

Production retains original GX local coordinates, uses identity inverse binds
for the singular route, and validates normalized TRS recomposition against each
authored source-frame matrix. Zero scales are never replaced. Triangle selection
is the union of posed bind and accepted source-frame geometry, preserving faces
that appear after a collapsed bind; an actual GLB regression covers that case.
The exporter also preserves coincident local vertices separated by different
joints, which SharpGLTF's ordinary triangle insertion discarded. Ordinary,
PSX packet-colour and texture-wibble skinned layouts share the corrected route.

Generic viewer framing now measures posed skins. The final textured
perfectbalance GLB matches the byte-pinned actual browser proof at rest and all
81 frames, including its 64x64 image, alpha mask, nearest sampler and zero scale.
Framing radius changes from the raw-local 13.6830 to posed 1.8653. The evidence is
in `TestOutput/nds-singular-textured-browser-20260906-mtqe-98a1cf26`; placeholder
normals and existing unlit policy still do not establish native/lit shading.

The separate inverse-quality audit found 16 translation-dominated cancellation
outliers. A dimensionless linear-identity guard must not classify them using an
absolute tolerance in model-space translation units. Two of those accepted
DHJ clips, cs01/cs06, also retain measured non-TRS residuals; this increment does
not claim to fix them. See `TestOutput/nds-bind-quality-20260906-a86312fe`.

Blender's built-in glTF import preserves the earlier singular witness through
all 81 frames and save/reopen. That historical proof did not cover the application's
custom package importer (`TestOutput/nds-singular-blender-audit-20260906-mtq8-207bafb1`).
The custom route now explicitly marks the raw-joint-local representation, validates
flat joints/identity inverse binds/identity placement/rigid influences in both
producer and consumer, and uses identity edit rests with authored pose TRS.
The ordinary non-rigid edit-bone guard remains unchanged; this is not general
affine Blender support or automatic support for other non-rigid bind layouts.

The [custom Blender integration](../../TestOutput/nds-blend-int-20260906-f183d04e/README.md)
and [independent actual-export audit](../../TestOutput/nds-blend-20260906-a874b91f/README.md)
cover all seven models, 3,748 source frames and authored poses before and after
save/reopen: **2,803,596 corner comparisons**, maximum normalized position error
**4.85204e-7** against the unchanged 1e-6 limit. Zero scales and source UV/colors
survive. All twenty packed PNGs across twenty-eight files decode byte-for-byte
to source RGBA. Scoped portable unlit materials preserve normalized MASK,
nearest filtering, culling and float vertex colors; independent synthetic Eevee
pixels cover material/vertex/texture RGB and alpha products.
Sharing the armature's basis removes a measured redundant-parent-transform
rounding error without changing vertices, bones or tolerance. The saved timelines
start at key zero and cover all actual FCurve extents (0..64, 0..1361 and 0..1312),
at unchanged 24 FPS. These are source-key/data and portable rendering checks,
not native timing, between-key interpolation or NDS lighting fidelity.
All five real textured cases use Repeat/Repeat; mixed-axis wrapping and other
native material policies are not newly proved by this route. The existing GUI
animation export call chain reaches it, but no live WinUI/WebView2 check was run
for this increment; `nds-mesh` remains a GLB-only CLI command.
The final helper passes 46 focused cases (including Blender-renamed/escaped joint
names) and 75 surrounding compatibility cases, with five explicit cases pending
in the latter run. The normal Windows retry passes with analyzers enabled;
its cancelled memory-pressured shared-compiler attempt is retained separately.
The current C# assembly also passes 64 selected explicit DS regressions, and
all sixteen retained GLBs remain byte-identical to the earlier validated exports.
The broader 2,583-pass run used the pre-name-hardening helper and leaves 787
explicit cases pending; these overlapping runs are not an all-game corpus sweep.

## Historical pre-integration diagnostic

The isolated helper in
`TestOutput/nds-affine-diagnostic-20260906-mtpx4kh1-c4818345` invokes the
then-current `NdsAnimatedModelWriter.TryPopulate`, then independently walks every drawing
model's source frames through that revision's pose scatter and GX interpretation. It
compares normalized TRS recomposition against those float matrices, not native
fixed-point hardware. Translation magnitude does not dilute its relative error:
the denominator uses the largest absolute coefficient of the linear 3x3 part.

The DHJ cart pass is complete: 322 bindings, 129 drawing models, 193 camera stubs,
121 baked models at that revision, and the exact eight omissions below. All bindings
apply; all outcome predictions match the writer; the ROM hash remains unchanged.
It inspected 39,957 drawing frames and 1,190,930 matrix samples.

| Drawing model | Geometry pair | Frames | Measured rejection |
| --- | --- | ---: | --- |
| perfectbalance | `13bacd60.13bacd60` | 81 | Singular bind only |
| mult | `2412cbf7.2412cbf7` | 81 | Singular bind only |
| cloudcover | `31d1dc8b.0cd9d4ba` | 801 | Decomposition fails at frame 0 / provenance 216 and every later frame; bind is invertible |
| cs03 | `3ef6061d.3ef6061d` | 1,702 | Singular bind only |
| cs02 | `49f1368b.49f1368b` | 1,641 | Singular bind only |
| boostbank | `98696a91.98696a91` | 81 | Singular bind only |
| boostfull | `a076014b.a076014b` | 81 | Singular bind only |
| instantboost | `bb8089b5.bb8089b5` | 81 | Singular bind only |

All seven singular-bind omissions decompose throughout their clips with measured
relative linear residual below 3e-7. The five 81-frame cases share identical
geometry and animation bytes. Their source geometry has nondegenerate animated
triangles despite the zero scale; substituting a nonzero scale is not a fix.

Eight already-accepted DHJ models exceed 1e-4 relative recomposition residual;
none exceed 1e-3. Thus an accepted bake is not itself lossless affine proof.
The old comment that normalizing a decomposed quaternion "loses nothing" is
not a general invariant.

The full two-cart run subsequently completed in 17m13.815s: 87,570 drawing frames,
1,396,587 matrix samples, all 789 binding rows and all twelve omissions reconcile.
Both ROM hashes and the pinned relevant sources remain unchanged. PG has 135
drawing models, 332 camera stubs and 131 bakes at that revision. Its four omitted
`Frontend_Visual` pieces have invertible binds but fail decomposition:

| Piece ID | Authored name | First failed frame / provenance | Failed frames |
| --- | --- | --- | ---: |
| `2979a27b` | item_monkey_04 | 0 / 356 | 361 |
| `b71d37d8` | item_monkey_03 | 0 / 276 | 361 |
| `5e7e92ed` | item_monkey_05 | 22 / 276 | 36 |
| `c777c357` | item_monkey_06 | 22 / 356 | 36 |

All have first geometry ID `ed3cc41b` and 361 frames. The frame-22 cases also
lose up to 7.46% in relative linear-matrix coefficients on their decomposable
frames; retaining just those frames is not a fidelity fix.

More importantly, already-accepted PG `ed3cc41b.07a5e623`
(`item_skateBoardClock_03`) exceeds 1% relative matrix residual on all 361 frames.
Its maximum is 6.45077% at frame 137 / provenance 276, with maximum absolute
coefficient residual 0.428104758. This is a matrix-error measurement, not an
image/vertex-error percentage. Fourteen accepted PG models exceed 1e-4;
only this clock exceeds 1e-3. No missing/extra provenance, vertex-count changes
or nonfinite recompositions were observed. The smaller residuals still need
spatial/native-reference assessment before being labelled lossless.

## Initial singular GLB representation proof

`TestOutput/nds-singular-export-proof-20260906-mtpxlcta-432a4ceb` uses the exact
308-byte perfectbalance geometry and 1,024-byte, 81-frame clip. Observed original
local coordinates are compared with the unchanged GX interpreter's positions,
topology and provenance at rest and every source frame.

Raw local positions plus an identity inverse-bind matrix preserve the authored
joint transform without requiring its inverse. The pre-integration exporter's
`NodeBuilder.LocalMatrix` assignment rejected the singular matrix. An
isolated alternative assigns accurately recomposed explicit TRS, including zero
scale, and then calls the existing material, animation and skinned-mesh routines.

The resulting GLB has eight vertices, four triangles, one skin and one animation.
The production CPU loader reproduces rest positions exactly; its maximum error
over all 81 source frames is 4.3958426e-7. Zero scale remains authored throughout.
Khronos validation reports zero errors and zero warnings, with one unused-UV
informational message because this positional proof supplies no texture bank.
The standard NDS material policy is unchanged (`RenderMaterial.Unlit` defaults
true). This is not new native lighting/normal fidelity evidence.

The pre-framing-fix browser viewer also reproduced rest plus all 81 source frames:
984 indexed-corner comparisons have maximum positional error 3.4541519e-7, with
no runtime or WebGL errors. Four CPU and four browser stills are retained. The
browser used raw-local bounds for ordinary skins, making this model appear small.
The production posed-framing fix and its later checks are recorded above.

Both consumers produce finite, nonzero normals throughout this witness, but all
stored normals are the writer's UnitY placeholders and remain tangent to the
posed faces. The existing unlit policy displays the positional proof; these
results do not establish native or lit normal fidelity.

This initial artifact is a harness proof, not itself a production importer/exporter
fix. Later textured and direct-Blender checks are recorded above; between-frame
fidelity, native timing and the Windows WebView2 application host remain outside
this headless Edge proof.
The existing 30 FPS export cadence remains an explicit portable policy. The
aliases and two larger singular models were not exported by this single-fixture
proof.

## Remaining implementation requirements

1. Broaden native normal/shading, Windows WebView2-host and between-frame/timing
   evidence without changing materials or scales to conceal transform errors.
2. Address genuinely non-TRS motion (DHJ cloudcover, measured PG cases,
   and accepted residuals). A quaternion normalization or denser TRS bake cannot
   by itself represent shear. Keep camera stubs outside drawing-model denominators.
