"""Archive the exact tracked NMT and pinned Shared build inputs for a candidate."""

import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import tempfile


ROOT = Path(__file__).resolve().parents[3]
SHARED = "shared/Multitool.Shared"
APP_EXCLUSIONS = (
    "tools/safedisc",
    "tests/NeversoftMultitool.Tests/GoldenFiles",
    "tests/NeversoftMultitool.Tests/TestData",
    # Optional research tools pending separate review of their PCSX2-derived tables.
    "tools/reverse-engineering/ps2/vu1_disasm.py",
    "tools/reverse-engineering/ps2/vu_disasm.py",
)
SHARED_INPUTS = (
    ".editorconfig", ".gitattributes", "LICENSE", "README.md", "NuGet.Config", "global.json",
    "docs/image-native-relink.md",
    "Directory.Build.props", "Directory.Packages.props", "build",
    "src/Slfx77.Multitool.Core", "src/Slfx77.Multitool.Media",
    "src/Slfx77.Multitool.Media.Blender", "src/Slfx77.Multitool.Media.Processing",
    "src/Slfx77.Multitool.WinUI", "src/Slfx77.Multitool.WinUI.Direct3D12",
    "src/Slfx77.Multitool.WinUI.Direct3D12.Shaders",
    "third_party/SharpGLTF", "third_party/Win2D",
    "tools/validation/native_image_delivery.py",
    "tools/vendor/gltf-validator/gltf-validator.json",
    "tools/scripts/Multitool.Build.psm1", "tools/scripts/NOTICE.md",
)
SHADER_PACK_TARGET = "build/Multitool.ShaderPack.targets"
SHARED_SHADER_PACK_INPUTS = (
    "tools/Slfx77.Multitool.ShaderPackTool",
    "tools/Slfx77.Multitool.ControlGallery/Worlds/ComponentProbeShaders.cs",
    "tools/Slfx77.Multitool.NativeRendering.Sample/SampleShaders.cs",
)


def git(repo, *args):
    return subprocess.run(["git", "-C", str(repo), *args], check=True, stdout=subprocess.PIPE).stdout


def gitlinks(repo, commit):
    pins = {}
    for row in git(repo, "ls-tree", "-r", "-z", commit).split(b"\0"):
        if row.startswith(b"160000 commit "):
            metadata, path = row.decode("utf-8").split("\t", 1)
            pins[path] = metadata.rsplit(" ", 1)[1]
    return pins


def source_revisions(repo, ref):
    app = git(repo, "rev-parse", "--verify", "--end-of-options", ref + "^{commit}").decode().strip()
    pins = gitlinks(repo, app)
    if pins.keys() != {SHARED}:
        raise ValueError("Expected NMT's single Shared gitlink. Update the source archive inputs for this tree.")
    shared_repo = repo / SHARED
    actual_top = Path(git(shared_repo, "rev-parse", "--show-toplevel").decode().strip()).resolve()
    if actual_top != shared_repo.resolve():
        raise ValueError("An initialized Shared repository is required to read the pinned tree.")
    shared = pins[SHARED]
    if gitlinks(shared_repo, shared):
        raise ValueError("Pinned Shared contains additional gitlinks. Update the source archive inputs.")
    return app, shared


def archive(repo, commit, destination, prefix, paths):
    git(repo, "-c", "core.autocrlf=false", "-c", "core.eol=lf", "archive", "--format=tar.gz",
        f"--prefix={prefix}", f"--output={destination}", commit, "--", *paths)
    with destination.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    return {"commit": commit, "archive": destination.name, "sha256": digest}


def write_bundle(repo, ref, output):
    if output.exists():
        raise ValueError(f"Choose a new output directory: {output}")
    app, shared = source_revisions(repo, ref)
    shared_repo = repo / SHARED
    shared_inputs = SHARED_INPUTS
    # The shader-pack target owns these build-time inputs. Older pins archive without them.
    if git(shared_repo, "ls-tree", "--name-only", shared, "--", SHADER_PACK_TARGET):
        shared_inputs += SHARED_SHADER_PACK_INPUTS
    name = f"NeversoftMultitool-{app[:8]}"
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="nmt-source-", dir=output.parent) as temp:
        bundle = Path(temp) / "source"
        bundle.mkdir()
        app_entry = archive(repo, app, bundle / f"{name}.tar.gz", f"{name}/",
                            [".", *(f":(exclude,top,literal){path}" for path in APP_EXCLUSIONS)])
        shared_entry = archive(shared_repo, shared, bundle / f"{name}.shared-{shared[:8]}.tar.gz",
                               f"{name}/{SHARED}/", shared_inputs)
        receipt = {
            "extractRoot": name,
            "application": {**app_entry, "excludedPaths": APP_EXCLUSIONS},
            "submodules": {SHARED: {**shared_entry, "includedPaths": shared_inputs}},
        }
        (bundle / "SOURCE-REVISIONS.json").write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
        if output.exists():
            raise ValueError(f"Output directory was created during archiving: {output}")
        bundle.rename(output)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="new local directory for the two archives and source receipt")
    parser.add_argument("--commit", default="HEAD", help="NMT commit or ref to archive")
    args = parser.parse_args()
    try:
        write_bundle(ROOT, args.commit, args.output.resolve())
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"Source archive failed: {error}\n")
    print(args.output.resolve())


if __name__ == "__main__":
    main()
