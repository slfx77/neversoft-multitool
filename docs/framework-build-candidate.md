# Framework selection and locked restore

This build-wrapper adoption preserves application source, targets, commands and
the committed complete lock files from `282f430a`. Shared
`800e8da4ef26c57edfc54019dca57cf04b2c6d3d` fixes `-Framework` by forwarding
only `TargetFramework`. The SDK can then restore the complete declared graph
before compiling the selected framework. The prior plural override caused
NU1004 by narrowing the graph against the existing dual-target application lock.

Explicit `-Action restore -Framework ...` is now rejected before admission.
Use `-Action restore` for the complete declared graph. The test project already
declares `net10.0` and needs no framework override. Keep locked restore enabled;
this change does not regenerate or relax dependency locks.

Three focused Shared tests passed using a fake SDK and synthetic admission.
Actual consumer restore/build, the current poster tests, GUI checks and publish
validation remain pending. Compiler ownership, isolated defaults, two build
slots, abandoned-owner recovery and the 4 GiB memory gate are unchanged.

## Rebuilding binaries containing the adapted MDEC code

The IDCT routines and associated constants identified in
[THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md#ffmpeg-derived-ps1-mdec-inverse-transform)
are compiled into NMT. Rebuild NMT to use a modified implementation; replacing an
external FFmpeg executable does not replace these routines.

A binary distribution must identify its exact NMT commit, recursive submodule pins,
any additional source changes, and where recipients obtain the complete matching
source. Include the application and pinned Shared source, embedded resources,
project files, build scripts/configuration, `global.json`, committed package locks
and genuine license/notice texts. Record the SDK/toolchain, package sources,
framework, runtime, restore/build options and binary/source hashes. An archive
without its submodule contents or a link to a moving branch is insufficient to
identify these build inputs. Do not include private game assets or game binaries.

Use the SDK selected by `global.json` and the recorded recursive submodule commits.
The existing wrapper can prepare a locked portable source build in PowerShell:

```powershell
./tools/scripts/build.ps1 -Action build -Project src/NeversoftMultitool/NeversoftMultitool.csproj -Framework net10.0 -Configuration Release -AnalyzerProfile Fast -Isolated -MaxNodes 1 -Property RestoreLockedMode=true
```

On Linux, add `EnableWindowsTargeting=true` to the `-Property` array so the declared
Windows targets can restore. For the Windows GUI source build, select
`-Framework net10.0-windows10.0.19041.0` on Windows with its recorded WinUI prerequisites.
These Fast source builds do not qualify publishing or the outstanding Full/Sonar
quality workflow. Final publishes require Full and a separately qualified recipe;
their restore must use the same runtime, self-contained and other restore-affecting
settings as the subsequent `--no-restore` publish, without narrowing the lock graph.

Keep `THIRD-PARTY-NOTICES.md`, `LICENSES/LGPL-2.1-or-later.txt` and other required
notices readable beside the executable. Final acceptance must verify the actual
Windows/Linux outputs against the matching source, exercise a rebuilt modified
IDCT with an appropriate fixture, and check the delivered notices. These instructions
prepare that acceptance; they do not establish final distribution compliance.
