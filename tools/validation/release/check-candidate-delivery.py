"""Check that the three local NMT targets share one source, notices and relink delivery."""

import argparse
from fnmatch import fnmatchcase
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys
import tarfile
from xml.etree import ElementTree


ROOT = Path(__file__).resolve().parents[3]
SHARED = "shared/Multitool.Shared"
BINDER = ROOT / SHARED / "tools/validation/native_image_delivery.py"
INVENTORY = "native-image-source/inventory-provenance.json"
MAX_METADATA_BYTES = 4 * 1024 * 1024
COMMON_NOTICES = ("LICENSE.md", "THIRD-PARTY-NOTICES.md", "LICENSES/LGPL-2.1-or-later.txt")
GUI_NOTICE = "DISTRIBUTION-NOTICE.md"
PROJECT = "src/NeversoftMultitool/"
METHOD_NOTICES = "notices/NeversoftMultitool/"
APP_PROJECT = PROJECT + "NeversoftMultitool.csproj"
APP_LOCK = PROJECT + "packages.lock.json"
BLENDER_PROJECT = "src/Slfx77.Multitool.Media.Blender/"
BLENDER_PROJECT_FILE = "Slfx77.Multitool.Media.Blender.csproj"
PFIM = "LICENSES/nuget/pfim/"
RUNTIME = "LICENSES/nuget/microsoft.netcore.app.runtime."
RUNTIME_FILES = ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT")
TARGETS = {
    ("NeversoftMultitool", "win-x64"): ("NeversoftMultitool.exe", "net10.0-windows10.0.19041.0"),
    ("NeversoftMultitoolCLI", "win-x64"): ("NeversoftMultitool.exe", "net10.0"),
    ("NeversoftMultitoolCLI", "linux-x64"): ("NeversoftMultitool", "net10.0"),
}


def read_bounded(stream, label):
    payload = stream.read(MAX_METADATA_BYTES + 1)
    if len(payload) > MAX_METADATA_BYTES:
        raise ValueError(f"{label} exceeds the metadata size limit.")
    return payload


def read_metadata(stream, label):
    payload = read_bounded(stream, label)
    document = json.loads(payload)
    if not isinstance(document, dict):
        raise ValueError(f"{label} must contain a JSON object.")
    return document, payload


def required_dependency_notices(project_bytes, lock_bytes):
    locked = json.loads(lock_bytes)["dependencies"]["net10.0"]["Pfim"]["resolved"]
    version_pattern = r"[0-9][0-9A-Za-z.+-]*"
    if not isinstance(locked, str) or not re.fullmatch(version_pattern, locked):
        raise ValueError(f"Invalid Pfim package version in {APP_LOCK}.")
    required = {f"{PFIM}{locked}/NOTICE.txt"}

    # Earlier projects shipped Pfim alone. The runtime pack version comes from the
    # release project's RID-specific publish item, independently of the SDK version.
    prefix = "../../" + RUNTIME + "$(RuntimeIdentifier)/"
    try:
        project = ElementTree.fromstring(project_bytes)
    except ElementTree.ParseError as error:
        raise ValueError(f"Invalid archived {APP_PROJECT}: {error}") from error
    for item in project.iter("None"):
        include = item.get("Include", "").replace("\\", "/")
        if include.startswith(prefix):
            version = include.removeprefix(prefix).removesuffix("/*")
            if include != f"{prefix}{version}/*" or not re.fullmatch(version_pattern, version):
                raise ValueError(f"Unsupported runtime notice include in {APP_PROJECT}: {include}")
            for platform in {platform for _, platform in TARGETS}:
                required.update(f"{RUNTIME}{platform}/{version}/{name}" for name in RUNTIME_FILES)
    return required


def read_application_metadata(archive, extract_root):
    prefix = extract_root + "/"
    source_methods = PROJECT + "Core/"
    required = {*COMMON_NOTICES, GUI_NOTICE}
    sdk = None
    notices = {}
    build_inputs = {}
    dependency_notices = {}
    for member in archive:
        relative = member.name.removeprefix(prefix)
        if relative == member.name:
            continue
        if relative == "global.json":
            if sdk is not None or not member.isfile():
                raise ValueError("The application source must contain one regular global.json.")
            with archive.extractfile(member) as metadata:
                configuration, _ = read_metadata(metadata, member.name)
            sdk = configuration["sdk"]["version"]
            if not isinstance(sdk, str) or not sdk:
                raise ValueError(f"Invalid SDK version in {member.name}.")
            continue
        if relative in (APP_PROJECT, APP_LOCK):
            if relative in build_inputs or not member.isfile():
                raise ValueError(f"Expected one regular application source member: {relative}")
            with archive.extractfile(member) as metadata:
                build_inputs[relative] = read_bounded(metadata, member.name)
            continue
        collected = notices
        if relative in required:
            published_path = relative
        elif relative.startswith(source_methods) and relative.endswith(".NOTICE.md"):
            published_path = METHOD_NOTICES + relative.removeprefix(PROJECT)
        elif ((relative.startswith(PFIM) and relative.endswith("/NOTICE.txt")) or
              (relative.startswith(RUNTIME) and relative.rsplit("/", 1)[-1] in RUNTIME_FILES)):
            published_path = relative
            collected = dependency_notices
        else:
            continue
        if (not member.isfile() or published_path in collected or
                any(part in ("", ".", "..") for part in published_path.split("/")) or
                "\\" in published_path):
            raise ValueError(f"Invalid or duplicate notice in application source: {member.name}")
        with archive.extractfile(member) as notice:
            collected[published_path] = read_bounded(notice, member.name)

    missing = sorted((required - notices.keys()) | ({APP_PROJECT, APP_LOCK} - build_inputs.keys()))
    if sdk is None:
        missing.insert(0, "global.json")
    if missing:
        raise ValueError(f"Application source is missing required metadata: {', '.join(missing)}")
    for path in sorted(required_dependency_notices(build_inputs[APP_PROJECT], build_inputs[APP_LOCK])):
        if path not in dependency_notices:
            raise ValueError(f"Application source is missing a required dependency notice: {path}")
        notices[path] = dependency_notices[path]
    return sdk, notices


def read_blender_workers(archive, extract_root):
    """Read published worker sources from the verified pin, including the importer modules."""
    prefix = f"{extract_root}/{SHARED}/{BLENDER_PROJECT}"
    sources = {}
    for member in archive:
        if not member.name.startswith(prefix):
            continue
        relative = member.name.removeprefix(prefix)
        if relative != BLENDER_PROJECT_FILE and not (relative.startswith("Python/") and relative.endswith(".py")):
            continue
        if (not member.isfile() or relative in sources or "\\" in relative or
                any(part in ("", ".", "..") for part in relative.split("/"))):
            raise ValueError(f"Invalid or duplicate Blender source member: {member.name}")
        with archive.extractfile(member) as stream:
            sources[relative] = read_bounded(stream, member.name)

    if BLENDER_PROJECT_FILE not in sources:
        raise ValueError(f"Shared source is missing {BLENDER_PROJECT}{BLENDER_PROJECT_FILE}.")
    try:
        project = ElementTree.fromstring(sources.pop(BLENDER_PROJECT_FILE))
    except ElementTree.ParseError as error:
        raise ValueError(f"Invalid archived {BLENDER_PROJECT_FILE}: {error}") from error

    workers = {}
    for item in project.iter("None"):
        destination = item.get("TargetPath", "").replace("\\", "/")
        if not destination.startswith("blender/") or item.get("CopyToPublishDirectory") in (None, "Never"):
            continue
        source_directory, _, pattern = item.get("Update", "").replace("\\", "/").rpartition("/")
        matches = {}
        for name, contents in sources.items():
            directory, _, filename = name.rpartition("/")
            if directory == source_directory and fnmatchcase(filename, pattern):
                matches[filename] = contents
        if not matches:
            raise ValueError(f"Shared source is missing Blender workers for {item.get('Update')}.")
        for filename, contents in matches.items():
            path = destination.replace("%(Filename)%(Extension)", filename)
            if not re.fullmatch(r"blender/(?:[\w-]+/)*[\w-]+\.py", path) or path in workers:
                raise ValueError(f"Invalid or duplicate published Blender worker: {path}")
            workers[path] = contents
    if "blender/import_model.py" not in workers:
        raise ValueError("The pinned Shared project does not publish blender/import_model.py.")
    return workers


def check_archive(directory, record, expected_name, read_archive):
    if record["archive"] != expected_name:
        raise ValueError(f"Expected source archive {expected_name}.")
    path = directory / expected_name
    if not path.is_file() or path.is_symlink():
        raise ValueError(f"Source archive is missing or is a link: {path}")
    with path.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != record["sha256"]:
            raise ValueError(f"Source archive SHA-256 differs from its receipt: {path}")
        stream.seek(0)
        with tarfile.open(fileobj=stream, mode="r|gz") as archive:
            if archive.pax_headers.get("comment") != record["commit"]:
                raise ValueError(f"Git archive revision differs from its receipt: {path}")
            return read_archive(archive)


def check_source_bundle(directory):
    receipt_path = directory / "SOURCE-REVISIONS.json"
    with receipt_path.open("rb") as stream:
        receipt, _ = read_metadata(stream, receipt_path)
    application = receipt["application"]
    submodules = receipt["submodules"]
    if not isinstance(submodules, dict) or set(submodules) != {SHARED}:
        raise ValueError("The source bundle must record NMT's single pinned Shared tree.")
    shared = submodules[SHARED]
    commit, pin = application["commit"], shared["commit"]
    if not all(isinstance(value, str) and re.fullmatch(r"[0-9a-f]{40}(?:[0-9a-f]{24})?", value)
               for value in (commit, pin)):
        raise ValueError("The source receipt must identify both trees by full Git commit IDs.")
    name = f"NeversoftMultitool-{commit[:8]}"
    if receipt["extractRoot"] != name:
        raise ValueError(f"The source receipt must use extraction root {name}.")
    sdk, notices = check_archive(directory, application, f"{name}.tar.gz",
                                 lambda archive: read_application_metadata(archive, name))
    workers = check_archive(directory, shared, f"{name}.shared-{pin[:8]}.tar.gz",
                            lambda archive: read_blender_workers(archive, name))
    return commit, pin, sdk, notices, workers


def check_target_notices(directory, framework, platform, notices):
    root = directory.resolve(strict=True)
    for relative, archived in notices.items():
        if relative == GUI_NOTICE and "-windows" not in framework:
            continue
        if relative.startswith(RUNTIME) and not relative.startswith(f"{RUNTIME}{platform}/"):
            continue
        # Runtime pack texts use -text in .gitattributes. Checkout newline conversion
        # remains admissible for the repository's other texts, including Pfim.
        check_target_file(directory / relative, root, archived, "notice",
                          normalize_line_endings=not relative.startswith(RUNTIME))


def check_target_file(path, root, archived, label, *, normalize_line_endings=False):
    if not path.is_file() or path.is_symlink() or not path.resolve().is_relative_to(root):
        raise ValueError(f"Candidate {label} is missing or is not a regular delivery file: {path}")
    with path.open("rb") as stream:
        published = read_bounded(stream, path)
    if normalize_line_endings:
        published = published.replace(b"\r\n", b"\n")
        archived = archived.replace(b"\r\n", b"\n")
    if published != archived:
        raise ValueError(f"Candidate {label} differs from archived source: {path}")


def check_target_shader_pack(target, framework, receipt):
    path = target / "nmt-routes.shaderpack"
    recorded = receipt.get("shaderPack")
    if "-windows" not in framework:
        if recorded is not None or path.exists() or path.is_symlink():
            raise ValueError(f"Windows GUI shader pack entered a command line candidate: {target}")
        return
    if (not isinstance(recorded, dict) or recorded.get("path") != path.name
            or not path.is_file() or path.is_symlink() or not path.resolve().is_relative_to(target.resolve())):
        raise ValueError(f"Missing Windows GUI shader pack or receipt: {target}")
    with path.open("rb") as stream:
        header = stream.read(48)
        if len(header) != 48 or header[:8] != b"MTSHPACK" or int.from_bytes(header[8:12], "little") != 2:
            raise ValueError(f"Unexpected Windows GUI shader pack format: {path}")
        stream.seek(0)
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    if path.stat().st_size != recorded.get("bytes") or digest != recorded.get("sha256"):
        raise ValueError(f"Windows GUI shader pack differs from its publish receipt: {path}")


def check_delivery(delivery_root, source_bundle):
    commit, pin, sdk, notices, workers = check_source_bundle(source_bundle)
    inventory_path = delivery_root / INVENTORY
    with inventory_path.open("rb") as stream:
        inventory, inventory_bytes = read_metadata(stream, inventory_path)
    rows = inventory["deliveryBindings"]
    if not isinstance(rows, list) or len(rows) != len(TARGETS):
        raise ValueError("Expected exactly three NMT native image bindings.")
    bindings = {(row["application"], row["platform"]): row for row in rows}
    if bindings.keys() != TARGETS.keys():
        raise ValueError("The native image binding targets differ from the three expected NMT targets.")

    for (application, platform), (executable, framework) in TARGETS.items():
        directory = f"{application}/{platform}"
        binding = bindings[application, platform]
        bound_binary = binding["executable"]
        if binding["checkpoint"] != commit or bound_binary["path"] != f"{directory}/{executable}":
            raise ValueError(f"The native image binding does not select {directory} at {commit}.")

        receipt_path = delivery_root / directory / "BUILD-RECEIPT.json"
        with receipt_path.open("rb") as stream:
            receipt, _ = read_metadata(stream, receipt_path)
        source = receipt["source"]
        if (receipt["schemaVersion"] != 1 or source["commit"] != commit or
                source["submodules"] != {SHARED: pin} or receipt["sdk"] != sdk):
            raise ValueError(f"The build receipt does not match the archived source and SDK: {receipt_path}")
        arguments = receipt["publishArguments"]
        if (not isinstance(arguments, list) or
                any(arguments.count(flag) != 1 or (flag, value) not in zip(arguments, arguments[1:])
                    for flag, value in (("-f", framework), ("-r", platform)))):
            raise ValueError(f"The build receipt does not record the expected target: {receipt_path}")
        binary = receipt["binary"]
        if (binary["path"] != executable or type(binary["bytes"]) is not int or binary["bytes"] <= 0 or
                binary["bytes"] != bound_binary["bytes"] or binary["sha256"] != bound_binary["sha256"]):
            raise ValueError(f"The build receipt does not match the bound executable: {receipt_path}")
        target = delivery_root / directory
        check_target_shader_pack(target, framework, receipt)
        check_target_notices(target, framework, platform, notices)
        root = target.resolve(strict=True)
        for relative, archived in workers.items():
            check_target_file(target / relative, root, archived, "loose Blender worker")

    # Recheck the very inventory used for the receipt comparisons, along with its actual files.
    result = subprocess.run(
        [sys.executable, str(BINDER), "check", "--root", str(delivery_root),
         "--inventory-sha256", hashlib.sha256(inventory_bytes).hexdigest()],
        capture_output=True, text=True, check=False,
    )
    if result.returncode:
        detail = result.stderr.strip() or result.stdout.strip()
        raise ValueError(f"Shared native image verification failed: {detail or result.returncode}")
    return commit, sdk


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("delivery_root", type=Path, help="directory with the three targets and native-image-source")
    parser.add_argument("source_bundle", type=Path, help="directory with the source archives and SOURCE-REVISIONS.json")
    args = parser.parse_args()
    try:
        commit, sdk = check_delivery(args.delivery_root.absolute(), args.source_bundle.resolve(strict=True))
    except (OSError, ValueError, TypeError, KeyError, tarfile.TarError) as error:
        parser.exit(1, f"Candidate delivery check failed: {error}\n")
    print(f"Verified three NMT targets at {commit} with SDK {sdk}.")


if __name__ == "__main__":
    main()
