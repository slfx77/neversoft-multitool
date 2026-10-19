# Shared thumbnail retirement in NMT Video

Video browser presentation now uses pinned Shared `RetainedAsyncDisposal` for
failed-owner retention/removal and explicit retry. It retains its existing
pending first-attempt queue, shared active drain task and reentrant arrivals.
Newly failed current inputs wait for a later explicit retry. Source/loader
ordering and original failure causes remain; Shared can add an aggregate layer.

Runtime source is **18425b74**, unchanged Shared **9dc5490d**. Its original `9c05c651`
Windows build passed **292 warnings / zero errors, 6m 12.62s**, with Video
producer/deployed source proof. The first native run failed **0/26** because the
historical probe omitted required codec-provider setup. That failure and its
exit1/absence/released lease remain preserved.

The **be8bc3e2 tool-only checkpoint** supplies that setup; all 26 scenarios,
assertions, fixtures and cleanup rules remain unchanged. Actual `3d4cb939` qualification:

- Probe-only Windows Full Release, isolated, single-node locked/no-restore build:
  **17 warnings / zero errors, 42.79s**, `BuildProjectReferences=false`.
- **One new Probe source/PE-PDB binding**. Original application source proof
  remains explicitly preserved; sixteen producer/deployed App/Core/WinUI/Media
  DLL/PDB files stayed identical before/after build and native execution.
- **26/26 native retirement observations passed** against the actual application
  presentation and Shared controls/loaders. Executed App/WinUI hashes matched.
- Owned process **56756** exited normally with exit code 0, absent, lease released; no timeout,
  forced termination, stderr or cleanup failure.

The observations cover held source/worker lifetime, cancellation and stale
thumbnail suppression, shared active clear/shutdown tasks, injected dependency
failure, explicit clear/replacement/disposal retries, once-only release and
reentrant clear suppressing stale replacement. They use a four-byte synthetic
VID1 input and controlled one-pixel thumbnail factory; no real codec is decoded.

All 17 current warnings are **NU1900 unavailable NuGet vulnerability service**;
they are not the separately documented 17 SharpGLTF warnings or a new global
waiver. The probe source has no diagnostic occurrence. Application diagnostic
debt remains tied to its earlier 292-warning build; a probe-only build does not
clear it.

The [validation receipt](validation/video-thumbnail-retirement-20261019.json)
contains exact runtime/probe/review/payload/observation and evidence hashes.
README, 25 lock files, four inherited staged deletions and the Shared pin were guarded.
No App/Shared or portable rebuild/tests were repeated for the setup successor.
Actual evidence remains in the [probe-only qualification directory](../../Multitool.Shared/TestOutput/nmt-video-thumbnail-retirement-20261019/probe-setup/).

This closes the controlled Video presentation-owner retirement gate. Real
codec/audio/video playback, synchronization, complete outer-tab/MainWindow
shutdown and fault paths, broader GUI parity, performance, platform publishes
and full migration/release readiness remain open.
