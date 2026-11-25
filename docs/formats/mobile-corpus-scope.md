# Mobile corpus scope and identification

> Moved here on 2026-09-21 from `tools/corpus/SampleGenerator/MOBILE.md` when that importer was
> retired. Corpus generation belongs to the sibling CorpusTool repository, which since the same
> day makes one build per unmodified package instead of the importer's `(… - Variants)` trees.
> Redistributor relabels, re-zips and mods are not corpus media. The scope decisions and identity
> evidence below still stand.

This corpus covers Tony Hawk title families through **Tony Hawk's Proving Ground**, including adaptations developed for other platforms. The cutoff follows the title, rather than the release date of each port. N-Gage and Zodiac builds are in scope. **Disney's Extreme Skate Adventure is also in the project's scope**, but is deferred during this mobile implementation pass. Importing and organizing a package establishes a research sample; it does not establish support for decoding its game assets.

## Title and platform categories

| Supplied material | Category | Identification notes |
| --- | --- | --- |
| Native `TonyHawk4` JARs | Pro Skater 4 / J2ME | Preserve the package's own name. Do not infer a Street or Vert edition from the abbreviated filename alone. |
| Underground JARs | Underground / J2ME | Keep device and package variants distinguishable. |
| Underground Level Pack JARs | Underground Level Pack / J2ME | The supplied metadata identifies a level pack. It is not evidence of an Underground 2 package. |
| American Wasteland JARs | American Wasteland / J2ME | A mobile adaptation within the title cutoff. |
| Project 8 JARs | Project 8 / J2ME | A mobile adaptation within the title cutoff. |
| Downhill Jam and Downhill Jam 3D JARs | Downhill Jam / J2ME | Retain the 3D label and device distinctions as variant information. The label alone does not establish a separate game. |
| Downhill Jam II mod | Excluded / modified package | Acquired by accident; mods are not corpus media. Not an official sequel. |
| Proving Ground JARs | Proving Ground / J2ME | Included even though contemporary coverage dates this mobile adaptation to 2008. |
| Tony Hawk, Tony Hawk 2, and Tony Hawk 3 MeBoy JARs | Excluded / unofficial emulator wrappers | Inspection identified wrappers containing Game Boy ROMs. These repackaged JARs are outside scope and need not be retained. |
| Pro Skater ZIP containing N-Gage files | Pro Skater / N-Gage | Classify by the files inside the ZIP, preserving the supplied version label. |
| Pro Skater 4 Zodiac ZIP | Pro Skater 4 / Zodiac | A distinct platform build, separate from J2ME packages. |
| Disney's Extreme Skate Adventure ISO material | Project scope / deferred | Retain as a candidate for a later pass; this mobile import does not establish Disney asset compatibility. |

**Tony Hawk: VERT is excluded**, as requested: it is a separate 2009 title beyond Proving Ground. It should not be confused with the older Pro Skater mobile Vert edition. Tony Jaa packages are unrelated and excluded. The unofficial MeBoy wrappers are also excluded; their presence does not establish native J2ME adaptations of Pro Skater 1–3.

No Underground 2 package was identified in the supplied collection. This describes the collection inspected here and makes no claim about whether every mobile edition is globally lost or preserved.

## Evidence and uncertainty

- Nokia's own May 2003 announcement names **Tony Hawk's Pro Skater for N-Gage** and identifies its collaboration with Activision and Ideaworks3D. The [Nokia announcement](https://www.globenewswire.com/news-release/2003/05/14/1846566/0/en/nokia-announces-blockbuster-activision-title-for-nokia-n-gage-tm-game-deck.html) and [game manual](https://allaboutsymbian.com/images/ngage/manuals/User%20Manual%20TonyHawksProSkater.pdf) support the title and platform identity.
- The [GameSpot Zodiac review](https://www.gamespot.com/reviews/tony-hawks-pro-skater-4-review/1900-6101435/) describes Semi Logic's port of Vicarious Visions' Game Boy Advance Pro Skater 4. Shared ancestry does not make the Zodiac files interchangeable with GBA files.
- [Pocket Gamer's August 2008 announcement](https://www.pocketgamer.com/tony-hawks-proving-ground/tony-hawks-proving-ground-ollies-onto-mobile/) describes In-Fusio's mobile Proving Ground as an adaptation of the preceding year's console title. A strict 2007 package-release cutoff would incorrectly exclude it.
- The [November 2009 Java review of VERT](https://www.pocketgamer.com/tony-hawk-vert/review/) identifies the Glu game as a new entry. The year is sufficient for the scope decision; no exact release day is assigned here.
- [JAMDAT's September 2004 filing](https://www.sec.gov/Archives/edgar/data/1135271/000104746904029500/a2142022zs-1a.htm) lists **Tony Hawk's Pro Skater: Street** with a 2003 introduction year and **Tony Hawk's Pro Skater: Vert** with a 2002 introduction year. Historical naming varies, so this does not assign an ambiguous local `TonyHawk4` package to either edition.

## Preservation and implementation boundary

For accepted samples, retain original package names, source locations, manifest metadata, and content hashes. Each distinct unmodified package is its own build, even when titles and version strings match: handset resources, language and runtime requirements can differ, and so can a behaviour-affecting manifest attribute (entry class, MIDP/CLDC profile, data size, version, icon). Redistributor relabels (manifest text edited over identical game files), re-zips and mods are not corpus media; a relabelled copy is kept only when it is the only surviving copy of its game files.

Flag unreadable packages for review rather than treating failed extraction as an empty game. ZIP/JAR expansion exposes files for investigation; it does not decode proprietary resources or demonstrate that a package runs. Native J2ME resources, N-Gage files, and Zodiac databases require separate format investigation before asset decoder support is claimed.

Existing Pro Skater 4 readers may be useful when Disney is investigated. The repository currently documents [PRE/PRX archives, textures, meshes, collision, and scripts](../../README.md) for Tony Hawk builds, but this pass found no Disney-specific support documentation or tests. Partial compatibility remains unverified until Disney samples are checked against the relevant readers.

## Rehearsing the historical mobile tests on Linux

The default suite uses the curated catalog, including its per-package Project 8 and Proving Ground goldens. Three archive tests retain expectations for the original 197 readable JARs and two damaged JARs. Two opt-in tests cover all eleven historical THAW packages and the alternate Downhill Jam soundtrack. Run these five in a second test host. The archived importer at `ca8cffb3` generates their original directory layout from the supplied collection.

Use Bash, Python 3 and the .NET 10 SDK. Set `nmt` to a clean checkout with its portable Release tests already built, the curated `Sample/Builds` available and its sibling `Media` accessible. Set `originals` to the original collection directory (the folder named `96x65pixels_j2me` in the preservation backup). The importer needs NuGet access or a populated cache on first use.

The default suite also uses local originals in `tests/TestData` and their preserved comparison files under `tests/NeversoftMultitool.Tests/GoldenFiles/{Archives/Wad,Psx,Rle}`. Historical build names resolve through the private `../CorpusTool/profiles/NeversoftMultitool.json`. If that profile is stored elsewhere, set `NEVERSOFT_CORPUS_PROFILE` to its readable path.

```bash
set -euo pipefail
nmt=$(pwd -P)
originals=/path/to/96x65pixels_j2me
scratch=$(mktemp -d)
legacy="$scratch/historical"
bin="$nmt/tests/NeversoftMultitool.Tests/bin/Release/net10.0"
mkdir -p "$scratch/tool" "$legacy/runner" "$legacy/TestOutput"
profile=${NEVERSOFT_CORPUS_PROFILE:-"$nmt/../CorpusTool/profiles/NeversoftMultitool.json"}
if [[ -r "$profile" ]]; then export NEVERSOFT_CORPUS_PROFILE="$profile"; fi
git -C "$nmt" archive ca8cffb3 -- src tools/corpus/SampleGenerator Directory.Build.props Directory.Build.rsp |
  tar -x -C "$scratch/tool"
DOTNET_PROCESSOR_COUNT=1 dotnet run -c Release --project "$scratch/tool/tools/corpus/SampleGenerator" \
  -p:TargetFrameworks=net10.0 -p:RuntimeIdentifiers=linux-x64 -p:RunAnalyzers=false \
  -p:EnableWindowsTargeting=true -p:UseSharedCompilation=false -p:NuGetAudit=false -- \
  --mobile-root "$originals" --research-root "$scratch/cache" --sample-root "$legacy/Sample/Builds"
```

The importer should report 199 imported packages (197 JARs, one N-Gage and one Zodiac) and two quarantined packages. To share the non-mobile builds, link the directories that the curated catalog does not own. The test host locates fixtures relative to its assembly, so put a copy of the test DLL in the temporary tree alongside links to its dependencies and the committed goldens.

```bash
python3 - "$nmt/Sample/Builds" "$legacy/Sample/Builds" <<'PY'
import json, sys
from pathlib import Path
live, legacy = (Path(p).resolve(strict=True) for p in sys.argv[1:])
rows = json.loads((live / "mobile-catalog.json").read_text(encoding="utf-8-sig"))["variants"]
mobile = {row.get("outputPath") for row in rows}
for build in live.iterdir():
    if build.is_dir() and build.name not in mobile:
        (legacy / build.name).symlink_to(build, target_is_directory=True)
PY
ln -s "$nmt/tests" "$legacy/tests"
for item in "$bin"/*; do
  case ${item##*/} in TestOutput|TestResults|NeversoftMultitool.Tests.dll) continue;; esac
  ln -s "$item" "$legacy/runner/"
done
cp "$bin/NeversoftMultitool.Tests.dll" "$legacy/runner/"

historical_defaults=(
  '*MobileArchiveCorpusTests.ImportedJars_EveryMemberMatchesPreservedContents'
  '*MobileArchiveCorpusTests.Project8AndProvingGround_AllNestedBundlesReadWithExactNamesAndBytes'
  '*MobileArchiveCorpusTests.DamagedJars_CannotBeFullyReadThroughSharedBackend'
)
historical_explicit=(
  '*JamdatArchiveTests.ImportedThawCorpus_ContainsTwoValidatedBundleFamilies'
  '*MobileAudioCorpusTests.Mp3_DownhillJamAlternateSoundtrackMatchesReferencePcm'
)
dotnet "$bin/NeversoftMultitool.Tests.dll" --filter-not-method "${historical_defaults[@]}"
dotnet "$legacy/runner/NeversoftMultitool.Tests.dll" --explicit on \
  --filter-method "${historical_defaults[@]}" "${historical_explicit[@]}"
rm -r -- "$scratch"
```

Record both host results. The historical run should report five passes and zero skips. Separate opt-in corpus sweeps have their own fixture requirements.
