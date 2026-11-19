# Code Quality Workflow

This repo keeps code cleanup local-first.

## Analyzer Policy

Use the [application build wrapper](../tools/scripts/build.ps1) and the
[analyzer policy in the pinned Shared submodule](../shared/Multitool.Shared/docs/analyzer-profiles.md).
Owned projects use the .NET SDK analyzers and Roslynator 5.0.0, together with
compiler, XML documentation and xUnit diagnostics. Sonar is no longer part of
the required build or IDE analyzer graph.

`Development` enables ordinary code analysis. `Fast` defers build analysis and
does not establish a quality result. `Full` also runs the trim, single-file and
AOT analysis requested by each project; publishing and packing require it.
Analyzer failures `AD0001` and `AD0002` remain errors.

After the exact Shared pin and affected lock files have been integrated, run
one Full baseline for a coherent checkpoint:

```powershell
.\tools\scripts\build.ps1 `
  -Project NeversoftMultitool.slnx `
  -Configuration Release -AnalyzerProfile Full `
  -Isolated -MaxNodes 1 -CompilerParallel $false `
  -Property RestoreLockedMode=true
```

The wrapper retains the coordinated build slot and memory admission checks.
Use `-DryRun` to inspect the command. When analyzer packages or inputs change,
add `-BuildArgs '-t:Rebuild'` to the affected Full validation so a previously
compiled assembly cannot bypass analysis. Do not rebuild unchanged targets
merely to repeat an accepted result. The separate `-Full` switch does not select
the analyzer profile.

The replacement requires a baseline of all enabled SDK and Roslynator findings,
not just the explicitly configured rules. A passing policy fixture or Shared
build does not qualify this application's source, restored graph or published
outputs. Consumer integration and final qualification must be recorded separately.

## Warning-Clean Target

The cleanup target for `src` and `tests` is a warning-clean Full build, with
source-specific dispositions for justified exceptions. Address demonstrated
defects first; group nonurgent formatting work into coherent changes rather
than suppressing whole rule families.

That includes:

- Compiler, SDK and Roslynator warnings
- XML documentation mismatches
- xUnit analyzer warnings

Analyzer replacement does not remove the
[non-equivalent source review obligations](../shared/Multitool.Shared/docs/analyzer-profiles.md):
exact floating-point comparisons, loop progress and simplification, cognitive
complexity, coupling, commented-out code, regex execution bounds, retained
cancellation/resource ownership and test assertion intent. Preserve justified
parser, schema and naming exceptions. Record review evidence for these obligations;
absence of a replacement warning is not proof that they pass.

## Repo Rules

- Run `.\tools\maintenance\verify-repo-structure.ps1` for repo-structure checks. This is intentionally a script, not a unit test.
- Partial classes are limited to XAML code-behind, source-generation bridge types (`[GeneratedRegex]`, `JsonSerializerContext`), and the explicitly-tracked stateful splits (`GsGifInterpreter`, `Ps2GsVram`); the authoritative allowlist lives in `tools/maintenance/verify-repo-structure.ps1`.
- Tracked C# files under `src` and `tests` should stay near the soft `<=500` line target.
- Any intentional exceptions to the soft size target must stay explicit in `tools/maintenance/verify-repo-structure.ps1`.
- GUI code-behind should remain UI wiring only; non-UI workflows belong in helpers/controllers/services.

## Blender animation channels reviewed on November 19

Reviewed six declarations at `7eabb86d395e` in about three minutes. `BlendPackageWriter.WriteAnimations` and `WriteFloatBuffer` stream the stored keys and retain per-channel ZIP metadata. In `import_package.py`, `_read_float_buffer`, `_channel_values_in_pose_basis`, `_make_animations` and `_resolve_channel_data_path` do linear work in the channel and value counts, plus Blender's own curve updates. The importer holds the compressed package and decompressed channel values in memory. Cancellation is checked around the synchronous package write.

Both ordinary-rig gaps were corrected in the shipped Python importer on November 19. `Step` emits Blender `CONSTANT`, while `Linear` keeps `LINEAR`, including after the ordinary pose-basis conversion. Missing skeleton/bone owners, nonobject channels, nonstring buffer paths, invalid counts or property strides, missing/short/overlong buffers, nonfinite or unordered keys, and unsupported interpolation now raise an action/channel-specific error before saving. Bone names are escaped in RNA paths on both ordinary and joint-local rigs. The normal exporter already propagates the helper's nonzero exit and preserves the existing destination through its output transaction. Morph-channel handling is unchanged. `Interpolation` has been required and emitted since the first animation-package implementation (`49f6e6b34b72`, July 2), so a missing field remains a refusal.

`tools/validation/mesh/test_blend_animation_channels.py` runs the actual importer in headless Blender. All 14 tests passed with Blender 5.1.1: saved/reopened Step and Linear translation/rotation/scale curves were checked at original keys and between keys, including an actual pose-bone midpoint with a quoted/backslash name; malformed inputs preserved an existing destination, including a valid first channel followed by an invalid channel. The single process took 2.120 seconds (1.196 seconds in tests), with temporary files removed. Run with `blender --background --factory-startup --python-exit-code 1 --python tools/validation/mesh/test_blend_animation_channels.py`. No GUI or whole-animation fidelity claim follows from these focused checks.

The original THPS3 idle uses valid linear channels. The managed package writer was unchanged; its animation-buffer extraction remains a separate size-maintenance candidate.
