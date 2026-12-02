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

The initial wrapper check used three focused Shared tests with a fake SDK and
synthetic admission. The November 15 recipes below additionally describe the
actual NMT `9bdf3624` / Shared `61eaa714` Linux source build and Windows-hosted Linux
publication. They do not establish GUI, Full Linux analyzer or release acceptance.

## Rebuilding binaries containing the adapted MDEC code

The IDCT routines and associated constants identified in
[THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md#ffmpeg-derived-ps1-mdec-inverse-transform)
are compiled into NMT. Rebuild NMT to use a modified implementation; replacing an
external FFmpeg executable does not replace these routines.

A binary distribution must identify its exact NMT commit, recursive submodule pins,
any additional source changes, and where recipients obtain the complete matching
source. Include the application and pinned Shared source, embedded resources,
project files, build scripts/configuration, any `global.json`, committed package
locks and genuine license/notice texts. Record the SDK/toolchain, package sources,
framework, runtime, restore/build options and binary/source hashes. An archive
without its submodule contents or a link to a moving branch is insufficient to
identify these build inputs. Do not include private game assets or game binaries.

Use the recorded SDK and recursive submodule commits. The November 15 checkpoint
used SDK 10.0.401. Current NMT source also pins the SDK through its root
`global.json`. Keep the delivered selection file with its matching source.

### Windows-hosted Full Linux publication

Run from the NMT source root in PowerShell 7. This is the sequence used by
`TestOutput/current-linux-delivery-20261115/run-publish.ps1`. Restore the complete
declared framework/RID graph **without** global `TargetFramework`,
`RuntimeIdentifier` or `SelfContained` overrides. Passing the Linux RID to restore
propagated it into Shared dependency graphs and failed their committed locks with
NU1004. The build-time project-reference property exclusions do not prevent that
NuGet restore behavior. Select the RID only for the subsequent `--no-restore`
publish; retain Full analysis and locked dependency inputs.

```powershell
$env:DOTNET_ROOT = 'C:/dev/Tools/dotnet10.0.401'
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
$publishDirectory = 'C:/dev/Multitool/_local-delivery-20261111/NeversoftMultitool-9bdf3624/linux-x64/'
if (Test-Path -LiteralPath $publishDirectory) { throw 'Preserve the existing publication; select a new output directory.' }
$buildOptions = @{
    Project = 'src/NeversoftMultitool/NeversoftMultitool.csproj'
    Configuration = 'Release'; AnalyzerProfile = 'Full'; Isolated = $true
    CompilerHeapCapGB = 6; MaxNodes = 1; CompilerParallel = $false
    MinFreeGB = 0; MinCommitHeadroomGB = 8; TimeoutMinutes = 30
}
./tools/scripts/build.ps1 -Action restore @buildOptions `
    -Property 'RestoreLockedMode=true','Configuration=Release','BuildInParallel=false'
if ($LASTEXITCODE -ne 0) { throw 'Locked restore failed.' }
./tools/scripts/build.ps1 -Action publish @buildOptions -Framework net10.0 `
    -Property @('RestoreLockedMode=true','RuntimeIdentifier=linux-x64','SelfContained=true',
        'BuildInParallel=false',("PublishDir=" + $publishDirectory)) -BuildArgs '--no-restore'
if ($LASTEXITCODE -ne 0) { throw 'Full publish failed.' }
```

The batch wrapper also guards the selected source and bounds its owned child tree
to 30 minutes; `TimeoutMinutes` above controls build admission, not execution time.
The exact Full cross-publish and actual Linux CLI checks passed for the retained
checkpoint. This is Windows-hosted compilation, not a Full Linux analyzer pass.

### Linux Fast source rebuild

The existing `run-fast-source.sh` in
`shared/Multitool.Shared/TestOutput/linux-acceptance/nmt-current-20261115/` ran these
build steps in the prepared source layout. That layout supplies the recorded SDK,
package cache and `NuGet.Config`; this recipe does not install or replace them.
Run within the existing serialized 600-second bound. The environment limits apply
only to this shell and its children.

```bash
set -euo pipefail
cache_root=${MULTITOOL_ACCEPTANCE_CACHE_ROOT:-$HOME/.cache/multitool-modernization-20260909}
validation_root="$cache_root/nmt-current-20261115"
export DOTNET_ROOT="$cache_root/dotnet" NUGET_PACKAGES="$cache_root/nuget-source"
export PATH="$DOTNET_ROOT:$PATH"
export DOTNET_PROCESSOR_COUNT=1 DOTNET_GCHeapHardLimit=0x60000000
export DOTNET_gcServer=0 DOTNET_GCConserveMemory=5 MSBUILDDISABLENODEREUSE=1
cd "$validation_root"
test "$(dotnet --version)" = 10.0.401
app=nmt/src/NeversoftMultitool/NeversoftMultitool.csproj
tests=nmt/tests/NeversoftMultitool.Tests/NeversoftMultitool.Tests.csproj
common=(-p:Configuration=Release -m:1 -nodeReuse:false -p:UseSharedCompilation=false
    -p:BuildInParallel=false -p:EnableWindowsTargeting=true)
restore=(--locked-mode --configfile "$validation_root/NuGet.Config" -p:RestoreAdditionalProjectSources=)
dotnet restore "$tests" "${restore[@]}" "${common[@]}" -p:AnalyzerProfile=Full
dotnet restore "$tests" "${restore[@]}" "${common[@]}" -p:AnalyzerProfile=Fast
build=(--no-restore "${common[@]}" -p:AnalyzerProfile=Fast
    "-p:CompilerResponseFile=$validation_root/nmt/shared/Multitool.Shared/build/compiler-serial.rsp"
    "-p:RestoreConfigFile=$validation_root/NuGet.Config")
dotnet build "$app" -f net10.0 "${build[@]}"
dotnet build "$tests" "${build[@]}" -p:BuildProjectReferences=false
```

Full in the first Linux command is **restore only**. The existing script verifies
the captured source and compares Fast's separate restored graph with that Full
restore; it then runs seven focused test classes and the rebuilt CLI help command.
The retained run passed 63 cases. Fast compilation and those checks do not qualify
Full Linux analysis or publishing.
For a Windows GUI source build, select `net10.0-windows10.0.19041.0` on Windows
with its recorded WinUI prerequisites; the Linux recipe does not compile that GUI.

### Published executable replacement check

On November 15, a Linux rebuild from `9bdf3624` changed the first output of the
actual `MdecDecoder.Idct1D` transform. Calling `DecodeFrame` in the rebuilt DLL
changed 162 of 768 RGB bytes on a synthetic frame. Rebuilding the original
source reproduced the stock bytes. The published CLI still needs a separate
check on each delivered runtime.

Publish the stock executable from the candidate source. In a disposable copy
of the same source, change `outBuf[outOff] = (e0 + o0) >> shift;` in
`MdecDecoder.Idct1D` to `outBuf[outOff] = ((e0 + o0) >> shift) + 17;`, then
repeat the same locked publication into a separate output directory. Run the
following from the source root on the target OS with FFmpeg and FFprobe on
`PATH`. Pass the two published executables, including the `.exe` suffix on
Windows.

```shell
python tools/validation/check-mdec-replacement.py STOCK_EXECUTABLE REPLACEMENT_EXECUTABLE
```

The check generates one three-frame synthetic STR, runs the normal `str`
command in both executables and compares decoded RGB. Both must produce all
three 16 × 16 frames. The stock output must match the fixture's levels, and
the rebuilt decoder must change the resulting pixels. The check also verifies
that the two notices are present beside each binary.

Keep `THIRD-PARTY-NOTICES.md`, `LICENSES/LGPL-2.1-or-later.txt` and other required
notices readable beside the executable. Final acceptance must verify the actual
Windows/Linux outputs against the matching source, exercise a rebuilt modified
IDCT with an appropriate fixture, and check the delivered notices. These instructions
prepare that acceptance; they do not establish final distribution compliance.
