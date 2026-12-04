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
SHADER_TARGETS = "build/Neversoft.ShaderPack.targets"
SHADER_DECLARATIONS = "tools/validation/rendering/nmt-routes-shaders.json"
SHADER_CONSUMER = PROJECT + "App/Rendering/NmtShaderPack.cs"
SHADER_TOOL = "tools/Slfx77.Multitool.ShaderPack/"
SHADER_PROJECT = "src/Slfx77.Multitool.WinUI.Direct3D12.Shaders/"
SHADER_NOTICES = "notices/Slfx77.Multitool.WinUI.Direct3D12.Shaders/"
SHADER_NOTICE_FILES = ("NOTICE.md", "LICENSE.SharpGen.txt", "LICENSE.Vortice.txt",
                       "LICENSE.Vortice.Mathematics.txt")
SHADER_PACK_VERIFIER = SHADER_TOOL + "ShaderConsumerPackVerifier.cs"
SHADER_PACK_TOOL = SHADER_TOOL + "Program.cs"
PUBLISH_TOOL = "tools/validation/release/publish-candidate.ps1"
BUNDLE_READER = "tools/validation/release/read_dotnet_assembly.py"
EMBEDDED_CHECK_COMMAND = b"check-embedded-consumer"
RENDERER_ASSEMBLY = "Slfx77.Multitool.WinUI.Direct3D12.dll"
STOCK_PACK_NAME = "shared-stock-scene.shaderpack"
STOCK_RESOURCE = "Slfx77.Multitool.WinUI.Direct3D12.Scenes." + STOCK_PACK_NAME
SHADER_SHARED_INPUTS = {
    "LICENSE", "global.json", "NuGet.Config", "Directory.Build.props", "Directory.Packages.props",
    "build/Multitool.Analyzers.props",
    *(SHADER_TOOL + name for name in (
        "Program.cs", "ShaderConsumerManifest.cs", "ShaderWorkList.cs",
        "ShaderWorkListExpansion.cs", "Slfx77.Multitool.ShaderPack.csproj", "packages.lock.json")),
    *(SHADER_PROJECT + name for name in (
        "ShaderBytecodePack.cs", "ShaderCompiler.cs", "ShaderIncludeResolver.cs", "ShaderInventory.cs", "ShaderInventoryPack.cs",
        "ShaderPermutationKey.cs", "ShaderSource.cs", "Slfx77.Multitool.WinUI.Direct3D12.Shaders.csproj",
        "packages.lock.json", *SHADER_NOTICE_FILES)),
}
STOCK_RENDERER = "src/Slfx77.Multitool.WinUI.Direct3D12/"
STOCK_PROJECT = STOCK_RENDERER + "Slfx77.Multitool.WinUI.Direct3D12.csproj"
STOCK_TARGETS = "build/Multitool.StockSceneShaderPack.targets"
STOCK_LOADER = STOCK_RENDERER + "Scenes/StockSceneShaders.cs"
STOCK_PIPELINES = STOCK_RENDERER + "Scenes/ScenePipelineResources.cs"
STOCK_DECLARATIONS = STOCK_RENDERER + "Scenes/Shaders/stock-scene-shaders.json"
STOCK_HLSL = STOCK_RENDERER + "Scenes/Shaders/Scene.hlsl"
SCREEN_BACKGROUND_PASS = STOCK_RENDERER + "Scenes/SceneScreenBackgroundPass.cs"
SCREEN_BACKGROUND_HLSL = STOCK_RENDERER + "Scenes/Shaders/SceneScreenBackground.hlsl"
PALETTE_LIGHT_ROUTE = STOCK_RENDERER + "Scenes/ScenePaletteLightRoute.cs"
PALETTE_LIGHT_HLSL = STOCK_RENDERER + "Scenes/Shaders/ScenePaletteLight.hlsl"
STOCK_PASS_SOURCES = {SCREEN_BACKGROUND_HLSL, PALETTE_LIGHT_HLSL}
STOCK_PASS_ROUTES = {SCREEN_BACKGROUND_PASS, PALETTE_LIGHT_ROUTE}
STOCK_PASS_INPUTS = STOCK_PASS_SOURCES | STOCK_PASS_ROUTES | {
    STOCK_RENDERER + "Scenes/SceneScreenBackgroundPipeline.cs",
    STOCK_RENDERER + "Scenes/ScenePaletteLightPipelines.cs",
    STOCK_RENDERER + "Scenes/ScenePaletteLightInputLayout.cs",
}
STOCK_MARKERS = {STOCK_TARGETS, STOCK_LOADER, STOCK_DECLARATIONS}
STOCK_DOCUMENTS = {STOCK_PROJECT, STOCK_TARGETS, STOCK_DECLARATIONS, STOCK_PIPELINES, SHADER_PACK_TOOL} | STOCK_PASS_ROUTES
STOCK_TARGET_SUPPORT = {
    "src/Slfx77.Multitool.Core/Slfx77.Multitool.Core.csproj",
    "src/Slfx77.Multitool.Core/packages.lock.json",
    "build/Multitool.Analyzers.Versions.props",
    "build/Multitool.Dependencies.props",
    "build/Multitool.Quality.globalconfig",
}
STOCK_INPUTS = (STOCK_MARKERS | STOCK_DOCUMENTS | {STOCK_HLSL, SHADER_PACK_VERIFIER}
                | SHADER_SHARED_INPUTS | STOCK_TARGET_SUPPORT)
STOCK_VARIANTS = {
    "stock": ((), {"VSMain", "VSSelection", "PSSelection", "VSFullscreen", "PSDownsample", "PSInspection"}),
    "visible-1x": (("SCENE_SAMPLE_COUNT 1",), {"PSMain"}),
    "visible-4x": (("SCENE_SAMPLE_COUNT 4",), {"PSMain"}),
    "encoded-1x": (("SCENE_DISPLAY_BLEND 1", "SCENE_SAMPLE_COUNT 1"), {"PSMain"}),
    "encoded-4x": (("SCENE_DISPLAY_BLEND 1", "SCENE_SAMPLE_COUNT 4"), {"PSMain"}),
    "transmission-4x": (("SCENE_SAMPLE_COUNT 4", "SCENE_TRANSMISSION_SAMPLES 1"), {"PSMain"}),
    "depth-offset-1x": (("SCENE_VIEW_DEPTH_OFFSET 1", "SCENE_SAMPLE_COUNT 1"), {"PSMain"}),
    "depth-offset-4x": (("SCENE_VIEW_DEPTH_OFFSET 1", "SCENE_SAMPLE_COUNT 4"), {"PSMain"}),
    "inspection-offset": (("SCENE_VIEW_DEPTH_OFFSET 1",), {"VSMain", "PSInspection"}),
}
PALETTE_MACROS = ("PL_INT0", "PL_INT1", "PL_POSITION")
STOCK_PASS_VARIANTS = {
    "screen-background": (SCREEN_BACKGROUND_HLSL, [], {"VSScreenBackground", "PSScreenBackground"}),
    **{
        f"palette-light-{presence}": (
            PALETTE_LIGHT_HLSL,
            [{"name": name, "value": value} for name, value in zip(PALETTE_MACROS, presence, strict=True)],
            {"VSPaletteLight", "PSPaletteLight", "PSPaletteLightInspection"} if presence == "000" else {"VSPaletteLight"},
        )
        for presence in ("000", "100", "110", "001", "101", "111")
    },
}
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


def record_shader_member(members, relative, member):
    members[relative] = relative not in members and member.isfile() and member.size > 0


def require_shader_members(members, paths, scope):
    missing = sorted(path for path in paths if not members.get(path))
    if missing:
        raise ValueError(f"{scope} is missing unique regular shader inputs: {', '.join(missing)}")


def unique_stock_json_fields(pairs):
    fields = dict(pairs)
    if len(fields) != len(pairs):
        raise ValueError("The Shared stock declaration repeats a JSON field.")
    return fields


def check_stock_declaration(payload):
    declaration = json.loads(payload, object_pairs_hook=unique_stock_json_fields)
    compiler = {"family": "FXC", "flags1": 0x4A800, "flags2": 0, "optimizationLevel": 3,
                "definitions": [], "sourceEncoding": "UTF-8"}
    if (not isinstance(declaration, dict) or declaration.get("inventory") != "shared-stock-scene"
            or declaration.get("compiler") != compiler):
        raise ValueError("The Shared stock inventory must use its exact strict FXC policy.")
    seen = set()
    for variant in declaration["variants"]:
        name = variant["id"]
        if name in seen or name not in STOCK_VARIANTS and name not in STOCK_PASS_VARIANTS:
            raise ValueError(f"Invalid or duplicate Shared stock variant {name}.")
        seen.add(name)
        if name in STOCK_PASS_VARIANTS:
            hlsl, definitions, entry_points = STOCK_PASS_VARIANTS[name]
            preamble = []
        else:
            macros, entry_points = STOCK_VARIANTS[name]
            hlsl, definitions = STOCK_HLSL, []
            preamble = [{"text": "".join(f"#define {macro}\n" for macro in macros)}] if macros else []
        source = [*preamble, {"path": hlsl}]
        diagnostic = f"Slfx77.Multitool.WinUI.Direct3D12.Scenes.{Path(hlsl).name}"
        if (variant["file"] != hlsl or variant["source"] != source or variant["includes"] != {}
                or variant["diagnosticSourceName"] != diagnostic):
            raise ValueError(f"The Shared stock variant {name} has a different source or preamble.")
        if variant.get("definitions", []) != definitions:
            raise ValueError(f"The Shared stock variant {name} has different shader definitions.")
        entries = variant["entries"]
        keys = {(entry["entryPoint"], entry["profile"]) for entry in entries}
        expected = {(entry, "vs_5_1" if entry.startswith("VS") else "ps_5_1") for entry in entry_points}
        if len(entries) != len(keys) or keys != expected:
            raise ValueError(f"The Shared stock variant {name} has different shader entries.")
    if not STOCK_VARIANTS.keys() <= seen:
        raise ValueError("The Shared stock inventory omits a required production variant.")
    stock_passes = seen & STOCK_PASS_VARIANTS.keys()
    if stock_passes and stock_passes != STOCK_PASS_VARIANTS.keys():
        raise ValueError("The Shared stock inventory omits a required screen background or palette light variant.")
    return bool(stock_passes)


def check_stock_source(members, documents):
    stock_import = Path(STOCK_TARGETS).name.encode() in documents.get(STOCK_PROJECT, b"")
    stock_runtime = b"StockSceneShaders" in documents.get(STOCK_PIPELINES, b"")
    pass_routes = {path for path in STOCK_PASS_ROUTES if b"StockSceneShaders.Get" in documents.get(path, b"")}
    if not (stock_import or stock_runtime or STOCK_MARKERS.intersection(members) or pass_routes):
        return

    require_shader_members(members, STOCK_INPUTS, "Shared stock renderer source")
    project = ElementTree.fromstring(documents[STOCK_PROJECT])
    stock_import = [item for item in project.iter("Import")
                    if item.get("Project", "").replace("\\", "/").endswith("/" + STOCK_TARGETS)]
    if len(stock_import) != 1 or not stock_runtime:
        raise ValueError("The archived Shared renderer must import and use its stock shader pack.")
    targets = ElementTree.fromstring(documents[STOCK_TARGETS])
    commands = [node.get("Command", "") for node in targets.iter("Exec")]
    if not any("-- compile-consumer " in command and "StockSceneShaderPackManifest" in command
               for command in commands):
        raise ValueError("The archived Shared renderer must build its declared stock shader pack.")
    if (not any(node.get("LogicalName") == STOCK_RESOURCE for node in targets.iter("EmbeddedResource"))
            or b"/Scenes/Shaders/stock-scene-shaders.json" not in documents[STOCK_TARGETS]
            or b"/Scenes/Shaders/Scene.hlsl" not in documents[STOCK_TARGETS]):
        raise ValueError("The Shared stock shader build must bind its stock inputs and embedded resource.")
    pass_inventory = check_stock_declaration(documents[STOCK_DECLARATIONS])
    shader_inputs = {path for item in targets.iter("_StockSceneShaderInput")
                     for path in item.get("Include", "").replace("\\", "/").split(";")}
    pass_inputs = {path for path in STOCK_PASS_SOURCES if any(
        item.endswith("/" + path.removeprefix(STOCK_RENDERER)) for item in shader_inputs)}
    if pass_inventory or pass_routes or pass_inputs:
        require_shader_members(members, STOCK_PASS_INPUTS, "Shared stock screen background and palette light source")
        if not pass_inventory or pass_routes != STOCK_PASS_ROUTES or pass_inputs != STOCK_PASS_SOURCES:
            raise ValueError("The archived Shared stock pack must declare, build and use both screen background and palette light.")


def shader_shared_inputs(project_bytes, declaration, targets, members):
    project = ElementTree.fromstring(project_bytes)
    imported = any(node.get("Project") == "../../" + SHADER_TARGETS for node in project.iter("Import"))
    pack_files = {SHADER_TARGETS, SHADER_DECLARATIONS, SHADER_CONSUMER}
    if not imported and pack_files.isdisjoint(members):
        return ()
    if not imported:
        raise ValueError("The archived application does not import its shader pack build targets.")
    require_shader_members(members, pack_files, "Application source")
    if b"-- compile-consumer " not in targets:
        raise ValueError("The archived application does not generate its declared shader pack.")
    variants = declaration["variants"]
    if not variants:
        raise ValueError("The archived shader declaration has no variants.")
    for variant in variants:
        fragments = variant["source"]
        if not fragments or fragments[-1].get("path") != variant["file"] or not variant["entries"]:
            raise ValueError(f"The shader variant {variant['id']} lacks its declared root file.")
        paths = {fragment["path"] for fragment in fragments if "path" in fragment}
        paths.update(variant["includes"].values())
        if any(":" in path or "\\" in path or
               any(part in ("", ".", "..") for part in path.split("/")) for path in paths):
            raise ValueError(f"The shader variant {variant['id']} declares a path outside application source.")
        require_shader_members(members, paths, "Application source")
    return (SHADER_SHARED_INPUTS | {SHADER_PACK_VERIFIER}
            if b"-- check-consumer " in targets else SHADER_SHARED_INPUTS)


def read_application_metadata(archive, extract_root):
    prefix = extract_root + "/"
    source_methods = PROJECT + "Core/"
    required = {*COMMON_NOTICES, GUI_NOTICE}
    sdk = None
    notices = {}
    build_inputs = {}
    dependency_notices = {}
    members = {}
    shader_declaration = None
    shader_targets = None
    publisher = b""
    for member in archive:
        relative = member.name.removeprefix(prefix)
        if relative == member.name:
            continue
        record_shader_member(members, relative, member)
        if relative == PUBLISH_TOOL and members[relative]:
            with archive.extractfile(member) as publish:
                publisher = read_bounded(publish, member.name)
            continue
        if relative == SHADER_DECLARATIONS and members[relative]:
            with archive.extractfile(member) as metadata:
                shader_declaration, _ = read_metadata(metadata, member.name)
            continue
        if relative == SHADER_TARGETS and members[relative]:
            with archive.extractfile(member) as targets:
                shader_targets = read_bounded(targets, member.name)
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
    shader_inputs = shader_shared_inputs(build_inputs[APP_PROJECT], shader_declaration, shader_targets, members)
    require_embedded = EMBEDDED_CHECK_COMMAND in publisher or BUNDLE_READER in members
    if require_embedded:
        require_shader_members(members, {PUBLISH_TOOL, BUNDLE_READER}, "Application embedded shader validation")
        if (EMBEDDED_CHECK_COMMAND not in publisher or b"read_dotnet_assembly.py" not in publisher
                or b"sharedRendererShaderPack" not in publisher):
            raise ValueError("The archived publisher must bind the embedded Shared pack to the GUI executable.")
    return sdk, notices, shader_inputs, require_embedded


def read_blender_workers(archive, extract_root, required_shaders=(), shader_notices=None, *, require_embedded=False):
    """Read published worker sources from the verified pin, including the importer modules."""
    prefix = f"{extract_root}/{SHARED}/{BLENDER_PROJECT}"
    shared_prefix = f"{extract_root}/{SHARED}/"
    sources = {}
    shader_members = {}
    stock_documents = {}
    tracked_shaders = {path.casefold(): path for path in set(required_shaders) | STOCK_INPUTS | STOCK_PASS_INPUTS}
    for member in archive:
        if member.name.startswith(shared_prefix):
            relative = member.name.removeprefix(shared_prefix)
            expected = tracked_shaders.get(relative.casefold())
            if expected and relative != expected:
                shader_members[expected] = False
            elif expected:
                record_shader_member(shader_members, relative, member)
                name = relative.removeprefix(SHADER_PROJECT)
                if shader_members[relative]:
                    if relative in required_shaders and name in SHADER_NOTICE_FILES:
                        with archive.extractfile(member) as notice:
                            shader_notices[SHADER_NOTICES + name] = read_bounded(notice, member.name)
                    if relative in STOCK_DOCUMENTS:
                        with archive.extractfile(member) as document:
                            stock_documents[relative] = read_bounded(document, member.name)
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
    require_shader_members(shader_members, required_shaders, "Shared source")
    check_stock_source(shader_members, stock_documents)
    if require_embedded and (STOCK_DECLARATIONS not in stock_documents or
            EMBEDDED_CHECK_COMMAND not in stock_documents.get(SHADER_PACK_TOOL, b"")):
        raise ValueError("The archived Shared pin must support embedded shader pack validation.")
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


def check_source_bundle(directory, *, pack_policy=None):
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
    sdk, notices, shader_inputs, embedded = check_archive(
        directory, application, f"{name}.tar.gz", lambda archive: read_application_metadata(archive, name))
    shader_notices = {}
    workers = check_archive(directory, shared, f"{name}.shared-{pin[:8]}.tar.gz",
                            lambda archive: read_blender_workers(
                                archive, name, shader_inputs, shader_notices, require_embedded=embedded))
    notices.update(shader_notices)
    if pack_policy is not None:
        pack_policy["sharedEmbedded"] = embedded
    return commit, pin, sdk, notices, workers


def check_target_notices(directory, framework, platform, notices):
    root = directory.resolve(strict=True)
    for relative, archived in notices.items():
        if (relative == GUI_NOTICE or relative.startswith(SHADER_NOTICES)) and "-windows" not in framework:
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


def check_target_shader_pack(target, framework, receipt, *, required=True):
    path = target / "nmt-routes.shaderpack"
    recorded = receipt.get("shaderPack")
    if "-windows" not in framework:
        if recorded is not None or path.exists() or path.is_symlink():
            raise ValueError(f"Windows GUI shader pack entered a command line candidate: {target}")
        return
    if not required:
        if recorded is not None or path.exists() or path.is_symlink():
            raise ValueError(f"Unexpected shader pack for a pre-pack GUI candidate: {target}")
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


def check_embedded_shader_pack(target, binary, framework, receipt, *, required):
    recorded = receipt.get("sharedRendererShaderPack")
    gui = "-windows" in framework
    if (not required or not gui) and recorded is not None:
        raise ValueError(f"Unexpected embedded Shared shader pack receipt: {target}")
    if not required:
        return

    from read_dotnet_assembly import read_bundled_assembly

    for name in (RENDERER_ASSEMBLY, STOCK_PACK_NAME):
        unexpected = target / name
        if unexpected.exists() or unexpected.is_symlink():
            raise ValueError(f"The Shared shader pack and renderer must ship inside the Windows GUI: {unexpected}")
    renderer = read_bundled_assembly(target / binary, RENDERER_ASSEMBLY)
    if not gui:
        if renderer is not None:
            raise ValueError(f"The Shared Windows renderer entered a command line candidate: {target}")
        return
    if renderer is None or not isinstance(recorded, dict):
        raise ValueError(f"Missing bundled Shared renderer or shader pack receipt: {target}")
    if (recorded.get("assembly") != RENDERER_ASSEMBLY or recorded.get("assemblyBytes") != len(renderer)
            or recorded.get("assemblySha256") != hashlib.sha256(renderer).hexdigest()
            or recorded.get("resource") != STOCK_RESOURCE or type(recorded.get("bytes")) is not int
            or recorded["bytes"] < 48 or any(not isinstance(recorded.get(field), str)
                or not re.fullmatch(r"[0-9a-f]{64}", recorded[field]) for field in ("sha256", "fingerprint"))):
        raise ValueError(f"The bundled Shared renderer differs from its shader pack publish receipt: {target}")


def check_delivery(delivery_root, source_bundle):
    pack_policy = {}
    commit, pin, sdk, notices, workers = check_source_bundle(source_bundle, pack_policy=pack_policy)
    shader_pack = SHADER_NOTICES + "NOTICE.md" in notices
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
        check_target_shader_pack(target, framework, receipt, required=shader_pack)
        check_embedded_shader_pack(target, executable, framework, receipt, required=pack_policy["sharedEmbedded"])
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
    except (OSError, ValueError, TypeError, KeyError, tarfile.TarError, ElementTree.ParseError) as error:
        parser.exit(1, f"Candidate delivery check failed: {error}\n")
    print(f"Verified three NMT targets at {commit} with SDK {sdk}.")


if __name__ == "__main__":
    main()
