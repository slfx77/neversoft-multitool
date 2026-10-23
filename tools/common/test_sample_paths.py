"""Synthetic private-profile/path compatibility checks; no game data required."""
import importlib.util
import io
import json
import sys
from contextlib import redirect_stderr, redirect_stdout
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import sample_paths


class SamplePathsTests(unittest.TestCase):
    def setUp(self):
        output = sample_paths.REPO_ROOT / "TestOutput"
        output.mkdir(exist_ok=True)
        self.temporary = tempfile.TemporaryDirectory(prefix="sample-paths-test-", dir=output)
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.profile = self.root / "profile.json"
        self.addCleanup(patch.stopall)
        patch.dict("os.environ", NEVERSOFT_CORPUS_PROFILE=str(self.profile)).start()
        patch.object(sample_paths, "SAMPLE_BUILDS", self.root / "Builds").start()
        sample_paths._index.cache_clear()
        self.addCleanup(sample_paths._index.cache_clear)
        sample_paths._mobile_catalog.cache_clear()
        self.addCleanup(sample_paths._mobile_catalog.cache_clear)

    def write(self, **extra):
        profile = dict(builds=[dict(game="Fixture", date="2001-2-3", platform="GBC", kind="Final",
                                   previousNames=["Old"])])
        profile.update(extra)
        self.profile.write_text(json.dumps(profile), encoding="utf-8")

    def test_renamed_tree_lookup_and_canonical_preference(self):
        self.write()
        canonical = sample_paths.SAMPLE_BUILDS / "Fixture (2001-2-3, GBC - Final)"
        rom = canonical / "Variants/fixture/game.gbc"
        rom.parent.mkdir(parents=True)
        rom.write_bytes(b"fixture")
        (sample_paths.SAMPLE_BUILDS / "Old").mkdir()
        self.assertEqual(sample_paths.build_dir("Old"), canonical)
        self.assertEqual(sample_paths.find("Old", "GAME.GBC"), rom)
        self.assertEqual(sample_paths.find_all("Old", "*.gbc"), [rom])

    def test_old_directory_works_before_rename_and_without_profile(self):
        self.write()
        legacy = sample_paths.SAMPLE_BUILDS / "Old"
        legacy.mkdir(parents=True)
        self.assertEqual(sample_paths.build_dir("Old"), legacy)
        self.profile.unlink()
        self.assertEqual(sample_paths.resolve_build_name("Old"), "Old")

    def test_custom_name_and_variant(self):
        self.write(naming={"undated": "{game}: {platform}"}, builds=[dict(
            game="Fixture", platform="GBC", kind="Final", variant="rev-2", previousNames=["Old"])])
        self.assertEqual(sample_paths.resolve_build_name("Old"), "Fixture_ GBC (rev-2)")

    def test_partial_date_precision_is_preserved(self):
        for date in ("2001-2", "2001"):
            self.write(builds=[dict(game="Fixture", date=date, platform="GBC", kind="Final", previousNames=["Old"])])
            self.assertEqual(sample_paths.resolve_build_name("Old"), f"Fixture ({date}, GBC - Final)")

    def test_unsafe_alias_is_rejected(self):
        self.write(builds=[dict(game="Fixture", previousNames=["../escape"])])
        with self.assertRaises(ValueError):
            sample_paths.resolve_build_name("Old")

    def test_ambiguous_alias_is_rejected(self):
        self.write(builds=[dict(game=name, previousNames=["Old"]) for name in ("One", "Two")])
        with self.assertRaises(ValueError):
            sample_paths.resolve_build_name("Old")


    def test_gbc_alias_accepts_the_native_cartridge_name(self):
        self.write()
        rom = sample_paths.SAMPLE_BUILDS / "Fixture (2001-2-3, GBC - Final)" / "THPS_NATIVE.gbc"
        rom.parent.mkdir(parents=True)
        rom.write_bytes(b"literal cartridge fixture")
        self.assertEqual(sample_paths.gbc_rom("Old"), rom)
        self.assertEqual(sample_paths.gbc_rom("Fixture"), rom)

    def test_gbc_missing_and_ambiguous_inputs_are_refused(self):
        self.write()
        with self.assertRaises(SystemExit):
            sample_paths.gbc_rom("Old")
        directory = sample_paths.SAMPLE_BUILDS / "Fixture (2001-2-3, GBC - Final)"
        directory.mkdir(parents=True)
        (directory / "First.gbc").write_bytes(b"first")
        (directory / "Second.gbc").write_bytes(b"second")
        with self.assertRaises(SystemExit):
            sample_paths.gbc_rom("Old")

    def script(self, name, directory="gbc"):
        path = sample_paths.REPO_ROOT / "tools" / "research" / directory / (name + ".py")
        spec = importlib.util.spec_from_file_location("sample_locator_" + name, path)
        module = importlib.util.module_from_spec(spec)
        previous = sys.modules.get(spec.name)
        sys.modules[spec.name] = module
        def restore_module():
            if previous is None:
                sys.modules.pop(spec.name, None)
            else:
                sys.modules[spec.name] = previous
        self.addCleanup(restore_module)
        with patch.object(sys, "path", [str(path.parent), *sys.path]):
            spec.loader.exec_module(module)
        return module

    def test_thps1_module_import_and_help_do_not_require_a_corpus(self):
        names = ("make_thps1_levels_golden", "thps1_levels", "validate_thps1_level_export",
                 "validate_thps1_levels", "thps1_sprites")
        with patch.object(sample_paths, "gbc_rom", side_effect=AssertionError("default corpus was resolved")):
            for name in names:
                with self.subTest(script=name):
                    module = self.script(name)
                    with patch.object(sys, "argv", [name, "--help"]), redirect_stdout(io.StringIO()):
                        with self.assertRaises(SystemExit) as exited:
                            module.main()
                    self.assertEqual(exited.exception.code, 0)

    def test_thps1_explicit_rom_reaches_its_input_before_any_default_lookup(self):
        class InputSelected(Exception):
            pass
        explicit = self.root / "supplied.gbc"
        explicit.write_bytes(b"literal override fixture")
        names = ("make_thps1_levels_golden", "thps1_levels", "validate_thps1_level_export",
                 "validate_thps1_levels", "thps1_sprites")
        with patch.object(sample_paths, "gbc_rom", side_effect=AssertionError("default corpus was resolved")):
            for name in names:
                with self.subTest(script=name):
                    module = self.script(name)
                    selected = []
                    def first_read(path):
                        selected.append(path)
                        raise InputSelected()
                    arguments = [name, "--rom", str(explicit)]
                    if name == "validate_thps1_levels":
                        arguments += ["--capture", str(self.root / "unused-capture")]
                    with patch.object(sys, "argv", arguments), patch.object(Path, "read_bytes", first_read), \
                            patch.object(Path, "mkdir", side_effect=AssertionError("unexpected output directory")), \
                            patch.object(Path, "write_text", side_effect=AssertionError("unexpected output write")):
                        with self.assertRaises(InputSelected):
                            module.main()
                    self.assertEqual(selected, [explicit])

    def test_legacy_rom_path_attribute_resolves_only_when_requested(self):
        with patch.object(sample_paths, "gbc_rom", side_effect=AssertionError("eager corpus lookup")):
            module = self.script("thps1_sprites")
        explicit = self.root / "legacy-compatible.gbc"
        with patch.object(module, "gbc_rom", return_value=explicit) as lookup:
            self.assertEqual(module.ROM_PATH, explicit)
            lookup.assert_called_once_with("Tony Hawk's Pro Skater (2000-3, GBC - Final)")

    def test_mobile_legacy_root_retains_hash_directory_and_contents(self):
        legacy = self.root / "legacy"
        source = legacy / ("a" * 64) / "original.jar"
        source.parent.mkdir(parents=True)
        source.write_bytes(b"literal package fixture")
        contents = source.parent / "Contents"
        with patch.object(sample_paths, "_mobile_catalog", side_effect=AssertionError("legacy root consulted catalogue")):
            self.assertEqual(sample_paths.mobile_package_sources(legacy_root=legacy), [("a" * 64, source, contents)])

    def test_mobile_catalogue_keeps_the_actual_build_contents_root(self):
        builds = self.root / "NMT" / "Sample" / "Builds"
        catalogue = builds / "mobile-catalog.json"
        builds.mkdir(parents=True)
        source = self.root / "Media" / "Catalogued build" / "Native-name.jar"
        source.parent.mkdir(parents=True)
        source.write_bytes(b"literal package fixture")
        catalogue.write_text(json.dumps({"variants": [
            {"status": "imported", "title": {"id": "fixture"}, "sha256": "b" * 64, "outputPath": "Catalogued build"},
            {"status": "failed", "title": {"id": "fixture"}, "sha256": "c" * 64, "outputPath": "Excluded build"}]}), encoding="utf-8")
        with patch.object(sample_paths, "SAMPLE_BUILDS", builds), patch.object(sample_paths, "MOBILE_CATALOG", catalogue):
            self.assertEqual(sample_paths.mobile_package_sources("fixture"),
                             [("b" * 64, source, builds / "Catalogued build" / "Contents")])

    def test_mobile_package_ambiguity_does_not_guess_an_original(self):
        builds = self.root / "NMT" / "Sample" / "Builds"
        directory = builds / "Fixture"
        directory.mkdir(parents=True)
        media = self.root / "Media" / "Fixture"
        media.mkdir(parents=True)
        (media / "First.jar").write_bytes(b"first")
        (media / "Second.zip").write_bytes(b"second")
        with patch.object(sample_paths, "SAMPLE_BUILDS", builds):
            self.assertEqual(sample_paths.package_in(directory), directory / "original.jar")
            legacy = directory / "original.zip"
            legacy.write_bytes(b"legacy")
            self.assertEqual(sample_paths.package_in(directory), legacy)

    def test_mobile_cli_preserves_root_and_refuses_conflicting_title(self):
        class SourceSelected(Exception):
            pass
        legacy = self.root / "custom-root"
        for name in ("inspect_dhj_tracks", "inspect_mascot_capsule"):
            module = self.script(name, "mobile-later-j2me")
            for arguments, title, directory in ((["--root", str(legacy)], "thdj-j2me", legacy),
                                                (["--title", "fixture"], "fixture", None)):
                with self.subTest(script=name, arguments=arguments):
                    with patch.object(module, "mobile_package_sources", side_effect=SourceSelected) as choose, \
                            patch.object(sys, "argv", [name, *arguments]):
                        with self.assertRaises(SourceSelected):
                            module.main()
                    choose.assert_called_once_with(title, directory)
            with patch.object(sys, "argv", [name, "--root", str(legacy), "--title", "fixture"]), \
                    redirect_stderr(io.StringIO()):
                with self.assertRaises(SystemExit) as exited:
                    module.main()
                self.assertEqual(exited.exception.code, 2)


    def test_remaining_gbc_import_and_help_do_not_require_a_corpus(self):
        names = ("thps2_art_service", "thps3_audio", "thps3_span_position",
                 "thps3_vertical_collision", "validate_thps3_sprite_animation",
                 "validate_thps3_sprite_export", "validate_thps3_text_export",
                 "validate_audio_streams_export")
        with patch.object(sample_paths, "gbc_rom", side_effect=AssertionError("eager source lookup")):
            for name in names:
                with self.subTest(script=name):
                    module = self.script(name)
                    with patch.object(sys, "argv", [name, "--help"]), redirect_stdout(io.StringIO()):
                        with self.assertRaises(SystemExit) as exited:
                            module.main()
                    self.assertEqual(exited.exception.code, 0)

    def test_remaining_gbc_explicit_rom_reaches_the_input_before_default_lookup(self):
        class InputSelected(Exception):
            pass
        explicit = self.root / "supplied-extra.gbc"
        explicit.write_bytes(b"literal explicit source")
        extra = {
            "thps2_art_service": [],
            "thps3_audio": [],
            "thps3_span_position": [],
            "thps3_vertical_collision": [],
            "validate_thps3_sprite_animation": [str(self.root)],
            "validate_thps3_sprite_export": ["--export", str(self.root / "unused-export")],
            "validate_thps3_text_export": [str(self.root)],
        }
        with patch.object(sample_paths, "gbc_rom", side_effect=AssertionError("default source lookup")):
            for name, arguments in extra.items():
                with self.subTest(script=name):
                    module = self.script(name)
                    selected = []
                    def first_read(path):
                        selected.append(path)
                        raise InputSelected()
                    with patch.object(sys, "argv", [name, "--rom", str(explicit), *arguments]), \
                            patch.object(Path, "read_bytes", first_read), \
                            patch.object(Path, "mkdir", side_effect=AssertionError("unexpected directory")), \
                            patch.object(Path, "write_text", side_effect=AssertionError("unexpected output")):
                        with self.assertRaises(InputSelected):
                            module.main()
                    self.assertEqual(selected, [explicit])

    def test_remaining_legacy_rom_attributes_resolve_only_when_requested(self):
        names = (("thps2_art_service", "ROM"), ("thps3_audio", "DEFAULT_ROM"),
                 ("thps3_span_position", "ROM"), ("thps3_vertical_collision", "ROM"),
                 ("validate_thps3_sprite_animation", "ROM"),
                 ("validate_thps3_sprite_export", "ROM_PATH"), ("validate_thps3_text_export", "ROM"))
        for name, attribute in names:
            with self.subTest(script=name):
                with patch.object(sample_paths, "gbc_rom", side_effect=AssertionError("eager source lookup")):
                    module = self.script(name)
                explicit = self.root / "legacy-extra.gbc"
                title = ("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)" if name == "thps2_art_service"
                         else "Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)")
                with patch.object(module, "gbc_rom", return_value=explicit) as lookup:
                    self.assertEqual(getattr(module, attribute), explicit)
                    lookup.assert_called_once_with(title)

    def test_audio_validator_selects_its_default_only_at_the_source_read_boundary(self):
        class InputSelected(Exception):
            pass
        with patch.object(sample_paths, "gbc_rom", side_effect=AssertionError("eager source lookup")):
            module = self.script("validate_audio_streams_export")
        explicit = self.root / "audio-source.gbc"
        explicit.write_bytes(b"literal source read boundary")
        directory = self.root / "audio-export"
        directory.mkdir()
        manifest = directory / "gbc-audio-streams-manifest.json"
        manifest.write_text(json.dumps(dict(
            schemaVersion=1, titleId="thps3-gbc",
            sourceSha256="1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec",
            selectedStreams=[0], nativeStateAddress=0xC467, maximumEvents=65536,
            maximumOutputBytes=32 * 1024 * 1024, preSetupNr51=255, interruptedBank=0x3D,
            streamingModeEnabled=True, schedulePolicy="untimed; no CPU interrupts; PCM",
            sequenceExtentPolicy="source order-list starts; not inferred",
            streamExtentPolicy="no audible duration", nibblePolicy="Upper then lower")), encoding="utf-8")
        read_bytes = Path.read_bytes
        for supplied in (explicit, None):
            with self.subTest(explicit=supplied is not None):
                events = []
                def choose(title):
                    events.append("default")
                    return explicit
                def read_until_source(path):
                    events.append(path)
                    if path == explicit:
                        raise InputSelected()
                    return read_bytes(path)
                with patch.object(module._audio, "gbc_rom", side_effect=choose) as lookup, \
                        patch.object(Path, "read_bytes", read_until_source), \
                        patch.object(Path, "mkdir", side_effect=AssertionError("unexpected directory")), \
                        patch.object(Path, "write_text", side_effect=AssertionError("unexpected output")):
                    with self.assertRaises(InputSelected):
                        module.validate(directory, supplied)
                self.assertEqual(events, [manifest, explicit] if supplied else [manifest, "default", explicit])
                self.assertEqual(lookup.call_count, 0 if supplied else 1)

    def test_explicit_mobile_catalogue_keeps_its_own_media_root(self):
        class InputSelected(Exception):
            pass
        builds = self.root / "Alternate" / "NMT" / "Sample" / "Builds"
        directory = builds / "Fixture"
        directory.mkdir(parents=True)
        catalogue = builds / "mobile-catalog.json"
        variant = dict(status="imported", title=dict(id="fixture", platform="J2ME"),
                       sha256="d" * 64, outputPath="Fixture")
        catalogue.write_text(json.dumps(dict(variants=[variant])), encoding="utf-8")
        expected = self.root / "Alternate" / "Media" / "Fixture" / "Native.jar"
        expected.parent.mkdir(parents=True)
        expected.write_bytes(b"explicit catalogue source")
        default_builds = self.root / "Default" / "NMT" / "Sample" / "Builds"
        wrong = self.root / "Default" / "Media" / "Fixture" / "Other.jar"
        wrong.parent.mkdir(parents=True)
        wrong.write_bytes(b"unrelated repository source")
        with patch.object(sample_paths, "SAMPLE_BUILDS", default_builds):
            self.assertEqual(sample_paths.package_in(directory, builds_root=builds), expected)
            for name in ("inspect_mobile_midi", "resource_census"):
                with self.subTest(script=name):
                    module = self.script(name, "mobile-later-j2me")
                    selected = []
                    def first_read(path):
                        selected.append(path)
                        raise InputSelected()
                    with patch.object(Path, "read_bytes", first_read):
                        with self.assertRaises(InputSelected):
                            if name == "inspect_mobile_midi":
                                module.census(catalogue)
                            else:
                                module.inspect_variant(builds, variant)
                    self.assertEqual(selected, [expected])
            legacy = directory / "original.zip"
            legacy.write_bytes(b"explicit legacy package")
            self.assertEqual(sample_paths.package_in(directory, builds_root=builds), legacy)


    def test_gbc_validator_default_and_explicit_sources_survive_report_publication(self):
        source = self.root / "report-protected-source.gbc"
        source_bytes = b"literal original cartridge boundary"
        source.write_bytes(source_bytes)
        for name in ("validate_thps3_sprite_animation", "validate_thps3_text_export"):
            module = self.script(name)
            for explicit in (False, True):
                with self.subTest(script=name, explicit=explicit):
                    export = self.root / (name + "-export")
                    export.mkdir(exist_ok=True)
                    report = self.root / (name + "-" + str(explicit)) / "report.json"
                    arguments = [name, str(export), "--report", str(report)]
                    if explicit:
                        arguments += ["--rom", str(source)]
                    with patch.object(sys, "argv", arguments), \
                            patch.object(module, "validate", return_value={"fixture": True}) as validate, \
                            patch.object(module, "gbc_rom", return_value=source) as lookup, \
                            redirect_stdout(io.StringIO()):
                        module.main()
                    validate.assert_called_once_with(export, source)
                    self.assertEqual(lookup.call_count, 0 if explicit else 1)
                    self.assertEqual(report.read_text(encoding="utf-8"), '{\n  "fixture": true\n}\n')
                    self.assertEqual(source.read_bytes(), source_bytes)

    def test_gbc_validator_report_protection_retains_source_and_export_bytes(self):
        source = self.root / "unchanged-source.gbc"
        source_bytes = b"literal protected original"
        source.write_bytes(source_bytes)
        for name in ("validate_thps3_sprite_animation", "validate_thps3_text_export"):
            module = self.script(name)
            export = self.root / (name + "-protected-export")
            export.mkdir()
            for explicit in (False, True):
                for report in (source, export / "forbidden-report.json"):
                    with self.subTest(script=name, explicit=explicit, report=report.name):
                        arguments = [name, str(export), "--report", str(report)]
                        if explicit:
                            arguments += ["--rom", str(source)]
                        with patch.object(sys, "argv", arguments), \
                                patch.object(module, "validate", return_value={"fixture": True}) as validate, \
                                patch.object(module, "gbc_rom", return_value=source) as lookup:
                            with self.assertRaisesRegex(ValueError, "outside the export and source"):
                                module.main()
                        validate.assert_called_once_with(export, source)
                        self.assertEqual(lookup.call_count, 0 if explicit else 1)
                        self.assertEqual(source.read_bytes(), source_bytes)
                        self.assertEqual(list(export.iterdir()), [])

if __name__ == "__main__":
    unittest.main()
