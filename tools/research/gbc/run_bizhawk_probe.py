"""Prepare or run a private, bounded BizHawk GBC capture; never reuse a live session."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import time


ROOT = Path(__file__).resolve().parents[3]
VENDOR = ROOT / "tools/vendor/bizhawk"


def sha(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def lua_string(value: str) -> str:
    # JSON's basic string escapes are also accepted by Lua 5.1. Only ASCII paths
    # are passed here, avoiding JSON-only Unicode escape sequences.
    if not value.isascii():
        raise ValueError("This Lua 5.1 launcher requires ASCII paths")
    return json.dumps(value.replace("\\", "/"))


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("rom", type=Path)
    ap.add_argument("--output", type=Path, required=True, help="New run directory under TestOutput")
    ap.add_argument("--frames", type=int, default=1800)
    ap.add_argument("--capture-every", type=int, default=300)
    ap.add_argument("--press", action="append", default=[], help="FirstFrame:Button+Button:Length")
    ap.add_argument("--watch", help="read|write|execute:0xADDR, one exact-address bounded callback")
    ap.add_argument("--trace-start", type=int, default=0)
    ap.add_argument("--trace-end", type=int, default=10)
    ap.add_argument("--max-hits", type=int, default=256)
    ap.add_argument("--capture-on-watch", action="store_true", help="Capture native state and memory at each exact watch hit (maximum16)")
    ap.add_argument("--peek", action="append", default=[], help="Record one bus byte at frame/watch samples (e.g. 0xC4F6)")
    ap.add_argument("--audio", action="store_true", help="Capture native 16-bit stereo WAV using wave writer")
    ap.add_argument("--audio-driver-oracle", choices=("thps1", "thps2"),
                    help="Use the separate bounded native audio-state/register probe")
    ap.add_argument("--audio-music-slot", type=int, default=1)
    ap.add_argument("--audio-effect-slot", type=int, default=2)
    ap.add_argument("--audio-music-frame", type=int, default=120)
    ap.add_argument("--audio-effect-frame", type=int, default=240)
    ap.add_argument("--thps3-screen-selector", type=int, help="Controlled oracle: replace A at the first native 0D08 bitmap call with selector0..8")
    ap.add_argument("--thps3-level-selector", type=int,
                    help="Controlled oracle: replace A once at native 2E68 with level selector 0..8; preserves the separate exact watch")
    ap.add_argument("--thps3-collision-case", help="Controlled collision oracle: one source-owned case ID from thps3_collision_cases.py")
    ap.add_argument("--thps3-audio-stream", action="store_true", help="Controlled native selector40 -> streamed-wave slot6 oracle")
    ap.add_argument("--thps3-sequence-oracle", choices=("natural", "effect"), help="Native bank3F music updates, optionally one gated selector23 effect overlap")
    ap.add_argument("--thps1-level-selector", type=int, help="Controlled THPS1 initial level0..4: write C446 once before211B and capture native0D52 buffers")
    ap.add_argument("--thps1-sprite-oracle", choices=("assembly", "art"), help="Bounded source-template flips or native mode2/3 upload requests; recorded WRAM-only input interventions")
    ap.add_argument("--timeout", type=int, default=180)
    ap.add_argument("--prepare-only", action="store_true")
    args = ap.parse_args()
    rom = args.rom.resolve(strict=True)
    sprite_cases = None
    if args.thps1_sprite_oracle:
        from thps1_sprite_cases import SHA256, cases, lua_cases
        if sha(rom) != SHA256 or not 3000 <= args.frames <= 3600:
            ap.error("THPS1 sprite oracle requires the verified cartridge and 3000..3600 frames")
        if args.thps3_sequence_oracle or args.thps3_audio_stream or args.audio_driver_oracle or args.thps3_collision_case or args.watch or args.thps3_screen_selector is not None or args.thps3_level_selector is not None or args.thps1_level_selector is not None:
            ap.error("The separate THPS1 sprite oracle owns its callbacks and interventions")
        if args.press or args.peek or args.capture_on_watch or args.audio:
            ap.error("THPS1 sprite oracle uses its fixed input and state schedule")
        sprite_cases = cases(rom.read_bytes(), args.thps1_sprite_oracle)
        args.press = ["600:Start:2", "1500:A:2", "1800:A:2", "2100:A:2", "2400:A:2"]
    if args.thps3_sequence_oracle:
        from thps3_audio import SHA
        if sha(rom) != SHA or not 1800 <= args.frames <= 2400:
            ap.error("THPS3 sequence oracle requires the verified cartridge and 1800..2400 frames")
        if args.thps3_audio_stream or args.audio_driver_oracle or args.thps3_collision_case or args.watch or args.thps3_screen_selector is not None or args.thps3_level_selector is not None or args.thps1_level_selector is not None:
            ap.error("The separate THPS3 sequence oracle owns its callbacks and intervention")
        if args.press or args.peek or args.capture_on_watch:
            ap.error("THPS3 sequence oracle uses its fixed input and exact state schedule")
    if args.thps1_level_selector is not None:
        if not 0 <= args.thps1_level_selector <= 4 or args.frames < 2700:
            ap.error("THPS1 level selector must be 0..4 with at least2700 frames")
        if sha(rom) != "a365aa4da19001f6894ce64ba1cf184e9144362353cdf3db3eae49ac8a8a347c":
            ap.error("Controlled THPS1 levels require the verified cartridge")
        if args.thps3_audio_stream or args.audio_driver_oracle or args.thps3_collision_case or args.watch or args.thps3_screen_selector is not None or args.thps3_level_selector is not None:
            ap.error("The THPS1 level oracle owns its callbacks and selector intervention")
        if args.press or args.peek or args.capture_on_watch or args.audio:
            ap.error("The THPS1 level oracle uses a fixed menu schedule and its own exact snapshots")
        args.press = ["600:Start:2", "1200:Right:2", "1500:A:2", "1800:A:2", "2100:A:2", "2400:A:2"]
    thps3_stream = None
    if args.thps3_audio_stream:
        from thps3_audio import SHA, stream_records, selectors
        if sha(rom) != SHA:
            ap.error("THPS3 wave oracle requires the verified cartridge")
        if args.audio_driver_oracle or args.thps3_collision_case or args.watch or args.thps3_screen_selector is not None or args.thps3_level_selector is not None:
            ap.error("The THPS3 wave oracle owns its callbacks and selector intervention")
        if args.press or args.peek or args.capture_on_watch or args.frames < 1400:
            ap.error("THPS3 wave oracle owns input/state capture and requires at least1400 frames")
        thps3_stream = stream_records(rom.read_bytes())[6]
        game_selector = selectors(rom.read_bytes())[40]
        if game_selector['queueB'] != 0x81 or game_selector['selection'] != 6:
            ap.error("THPS3 native game selector40 no longer identifies streamed-wave slot6")
    collision_case = None
    if args.thps3_collision_case:
        from thps3_collision_cases import cases, classifier_expected
        if args.audio_driver_oracle or args.watch or args.thps3_screen_selector is not None or args.thps3_level_selector is not None:
            ap.error("The separate collision oracle owns its callbacks and interventions")
        if args.press or args.peek or args.audio or args.capture_on_watch:
            ap.error("The collision oracle has a fixed input schedule and its own exact snapshots")
        collision_case = next((case for case in cases(rom.read_bytes()) if case['id'] == args.thps3_collision_case), None)
        if collision_case is None:
            ap.error("Unknown source-owned collision case")
        if args.frames < 3300:
            ap.error("Collision oracle needs a frame bound of at least3300 for the fixed input schedule")
        args.press = ["1200:Start:8", "1500:A:8", "1800:A:8", "2100:A:8", "2400:A:8", "3000:Left:300"]
    audio_profile = None
    if args.audio_driver_oracle:
        from inspect_thps12_audio_tables import PROFILES
        audio_profile = next(p for p in PROFILES if p["id"] == args.audio_driver_oracle)
        if sha(rom) != audio_profile["sha256"]:
            ap.error("Audio driver oracle requires the matching verified cartridge")
        if args.watch or args.thps3_screen_selector is not None or args.thps3_level_selector is not None:
            ap.error("The separate audio oracle owns its callbacks and interventions")
        if args.press or args.peek:
            ap.error("The separate audio oracle uses controlled requests and its own state fields; --press/--peek do not apply")
        if not 1 <= args.audio_music_slot <= 14 or not 1 <= args.audio_effect_slot <= (28 if args.audio_driver_oracle == "thps1" else 31):
            ap.error("Audio oracle requires a nonzero in-table music/effect slot")
        if not 0 <= args.audio_music_frame < args.audio_effect_frame < args.frames - 60:
            ap.error("Require music-frame < effect-frame with at least60 later frames")
    if args.thps3_level_selector is not None:
        if not 0 <= args.thps3_level_selector <= 8:
            ap.error("THPS3 level selector must be 0..8")
        if args.thps3_screen_selector is not None:
            ap.error("Choose one explicit THPS3 selector intervention per run")
        if sha(rom) != "1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec":
            ap.error("Controlled level selection requires the verified THPS3 cartridge")
    if args.thps3_screen_selector is not None:
        if not 0 <= args.thps3_screen_selector <= 8 or args.frames < 120:
            ap.error("THPS3 selector must be0..8 with at least120 frames")
        if sha(rom) != "1320a14ccfcd0e36a578620ea943da13655f85ed2a99f31eb96bd43b7bde57ec":
            ap.error("Controlled bitmap selection requires the verified THPS3 cartridge")
        if args.watch:
            ap.error("Controlled bitmap selection owns the single watch")
        args.watch, args.trace_start, args.trace_end, args.max_hits = "execute:0x0D08", 0, args.frames, 1
    output = args.output.resolve()
    test_root = (ROOT / "TestOutput").resolve()
    if output == test_root or not output.is_relative_to(test_root):
        ap.error("Output must be a new child directory under repository TestOutput")
    if output.exists():
        ap.error("Output already exists; choose a fresh run directory")
    if rom.suffix.lower() not in {".gb", ".gbc"} or not 32768 <= rom.stat().st_size <= 8 * 1024 * 1024:
        ap.error("Expected a 32 KiB to 8 MiB .gb or .gbc ROM")
    if not 1 <= args.frames <= 36000 or not 1 <= args.capture_every <= args.frames:
        ap.error("frames must be 1..36000; capture-every must be 1..frames")
    if not 1 <= args.timeout <= 3600 or not 1 <= args.max_hits <= 65536:
        ap.error("timeout must be 1..3600; max-hits must be 1..65536")
    if not 0 <= args.trace_start < args.trace_end <= args.frames:
        ap.error("Require 0 <= trace-start < trace-end <= frames")
    presses = []
    for value in args.press:
        first, buttons, length = value.split(":")
        names = buttons.split("+")
        if any(n not in {"Up", "Down", "Left", "Right", "A", "B", "Start", "Select"} for n in names):
            ap.error("Unknown button in --press")
        if not 0 <= int(first) < args.frames or not 1 <= int(length) <= args.frames - int(first):
            ap.error("Press must stay within the bounded run")
        presses.append((int(first), names, int(length)))
    watch = None
    peeks = [int(value, 0) for value in args.peek]
    if len(peeks) > 16 or len(set(peeks)) != len(peeks) or any(not 0 <= value <= 0xFFFF for value in peeks):
        ap.error("Supply at most 16 distinct 16-bit --peek addresses")
    if args.watch:
        match = re.fullmatch(r"(read|write|execute):(0x[0-9a-fA-F]+)", args.watch)
        if not match:
            ap.error("Invalid watch; use one exact address such as write:0x8000")
        kind, address = match.groups()
        address = int(address, 16)
        if not 0 <= address <= 0xFFFF:
            ap.error("Watch address must be within the 16-bit System Bus")
        watch = (kind, address)
    if args.capture_on_watch and (watch is None or args.max_hits > 16):
        ap.error("Watch captures require an exact watch and at most16 hits")
    if args.thps3_level_selector is not None and watch == ("execute", 0x2E68):
        ap.error("The level intervention owns 2E68; use a separate observation address such as 2EE7")

    # A full private executable/dependency/config tree keeps settings, paths, save
    # RAM, and any dialogs out of the user's vendored installation and sessions.
    source_hashes = {str(rom): sha(rom), str(VENDOR / "config.ini"): sha(VENDOR / "config.ini")}
    runtime = output / "runtime"
    output.mkdir(parents=True)
    shutil.copytree(VENDOR, runtime)
    copied_rom = output / "input.gbc"
    shutil.copyfile(rom, copied_rom)
    config_path = runtime / "config.ini"
    config = json.loads(config_path.read_text(encoding="utf-8-sig"))
    config.update(SingleInstanceMode=False, RunInBackground=True,
                  AcceptBackgroundInput=False, AcceptBackgroundInputControllerOnly=False,
                  FirstBoot=False, UpdateAutoCheckEnabled=False, AutoLoadLastSaveSlot=False,
                  AutosaveSaveRAM=False, ClockThrottle=False, VSyncThrottle=False,
                  SoundThrottle=False, VSync=False, SoundVolume=0, SoundVolumeRWFF=0,
                  SoundEnabled=True, SoundEnabledNormal=True, SoundEnabledRWFF=True,
                  FrameSkip=0, DisplayMessages=False, ScreenshotCaptureOsd=False)
    config["PreferredCores"]["GB"] = config["PreferredCores"]["GBC"] = "Gambatte"
    config["Savestates"].update(Type=1, MakeBackups=False, SaveScreenshot=False)
    config["Rewind"]["Enabled"] = False
    config["CoreSettings"]["BizHawk.Emulation.Cores.Nintendo.Gameboy.Gameboy"] = {
        "$type": "BizHawk.Emulation.Cores.Nintendo.Gameboy.Gameboy+GambatteSettings, BizHawk.Emulation.Cores",
        "CGBColors": 1, "Muted": False, "RgbdsSyntax": True, "ShowBorder": False,
    }
    config["CoreSyncSettings"]["BizHawk.Emulation.Cores.Nintendo.Gameboy.Gameboy"] = {
        "$type": "BizHawk.Emulation.Cores.Nintendo.Gameboy.Gameboy+GambatteSyncSettings, BizHawk.Emulation.Cores",
        "EnableBIOS": False, "ConsoleMode": 2, "RealTimeRTC": False,
    }
    for value in config.values():
        if isinstance(value, dict) and "recentlist" in value:
            value["recentlist"], value["AutoLoad"] = [], False
    for value in config.get("CommonToolSettings", {}).values():
        value["AutoLoad"] = False
    for entry in config["PathEntries"]["Paths"]:
        system = re.sub(r"[^a-zA-Z0-9_-]", "_", entry["System"])
        type_name = re.sub(r"[^a-zA-Z0-9_-]", "_", entry["Type"])
        path = output / "user-data" / system / type_name
        path.mkdir(parents=True, exist_ok=True)
        entry["Path"] = str(path)
    config_path.write_text(json.dumps(config, indent=2), encoding="utf-8")
    config_lua = output / "probe-config.lua"
    press_lua = ",\n".join("{first=%d,length=%d,buttons={%s}}" % (
        first, length, ",".join(lua_string(n) for n in names)) for first, names, length in presses)
    config_lua.write_text("return {\noutput=%s, last_frame=%d, capture_every=%d,\n"
                          "trace_start=%d, trace_end=%d, max_hits=%d,\n"
                          "watch_kind=%s, watch_address=%d,\npresses={%s}, peek={%s}, bitmap_selector=%s, level_selector=%s, capture_on_watch=%s\n}\n" % (
                              lua_string(str(output)), args.frames, args.capture_every,
                              args.trace_start, args.trace_end, args.max_hits,
                              lua_string(watch[0]) if watch else "nil", watch[1] if watch else 0,
                              press_lua, ",".join(str(value) for value in peeks),
                              "nil" if args.thps3_screen_selector is None else str(args.thps3_screen_selector),
                              "nil" if args.thps3_level_selector is None else str(args.thps3_level_selector),
                              "true" if args.capture_on_watch else "false"), encoding="ascii")
    if audio_profile:
        from inspect_thps12_audio_tables import gbc_disasm
        raw_rom = rom.read_bytes()
        desired_bank = raw_rom[audio_profile["bank_table"] + args.audio_music_slot]
        fingerprint_lua = ",".join("[%d]=%s" % (bank, lua_string(raw_rom[bank*16384+0x2000:bank*16384+0x2010].hex()))
                                   for bank in audio_profile["banks"])
        write_sites, cursor = [], 0x4000
        while cursor < 0x4704 + audio_profile["driver_delta"]:
            ins = gbc_disasm.decode(raw_rom, cursor)
            if raw_rom[cursor] in (0xE0, 0xE2):
                write_sites.append(dict(address=cursor, opcode=raw_rom[cursor],
                                        literal=raw_rom[cursor+1] if raw_rom[cursor] == 0xE0 else 0,
                                        sourceHex=raw_rom[cursor:cursor+ins.size].hex()))
            cursor += ins.size
        sites_lua = ",".join("{address=%d,opcode=%d,literal=%d,source_hex=%s}" % (
            site["address"], site["opcode"], site["literal"], lua_string(site["sourceHex"])) for site in write_sites)
        config_lua.write_text("return {output=%s,last_frame=%d,capture_every=%d,"
                             "id=%s,state=%d,delta=%d,selected_music=%d,selected_bank=%d,"
                             "music_slot=%d,music_bank=%d,effect_slot=%d,music_frame=%d,effect_frame=%d,"
                             "max_drains=8192,max_writes=65536,fingerprints={%s},write_sites={%s}}\n" % (
                                 lua_string(str(output)), args.frames, args.capture_every,
                                 lua_string(audio_profile["id"]), audio_profile["state"], audio_profile["driver_delta"],
                                 audio_profile["selected_bank"]-1, audio_profile["selected_bank"],
                                 args.audio_music_slot, desired_bank, args.audio_effect_slot,
                                 args.audio_music_frame, args.audio_effect_frame, fingerprint_lua, sites_lua), encoding="ascii")
    if collision_case:
        cell = collision_case['cell']
        canaries = ','.join('[%d]=%d' % (int(name, 16), value) for name, value in collision_case['flagCanaries'].items())
        config_lua.write_text("return {output=%s,last_frame=%d,presses={%s},case_id=%s,kind=%s,level=%d,"
                             "entry=%d,x=%d,y=%d,shape=%d,active_plane=%d,canaries={%s},class_return=%d,fingerprint=%s}\n" % (
            lua_string(str(output)), args.frames, press_lua, lua_string(collision_case['id']), lua_string(collision_case['kind']),
            cell['level'], collision_case['entryAddress'], cell['x'], cell['y'], cell['shape'], collision_case['activePlane'],
            canaries, classifier_expected(collision_case)['address'], lua_string(rom.read_bytes()[0xa695:0xa6a5].hex())), encoding="ascii")
    if thps3_stream:
        from thps3_audio import read, gbc_disasm
        raw_rom = rom.read_bytes()
        wave_sites = []
        for bank, start, end in ((0, 0x099F, 0x09FD), (0x3D, 0x476C, 0x47A3)):
            cursor = start if bank == 0 else bank*16384+start-0x4000
            last = cursor+end-start
            while cursor < last:
                ins = gbc_disasm.decode(raw_rom, cursor)
                if raw_rom[cursor] in (0xE0, 0xE2, 0x12, 0x77):
                    wave_sites.append(dict(address=cursor if bank == 0 else cursor-bank*16384+0x4000,
                        opcode=raw_rom[cursor], literal=raw_rom[cursor+1] if raw_rom[cursor] == 0xE0 else 0,
                        sourceHex=raw_rom[cursor:cursor+ins.size].hex()))
                cursor += ins.size
        sites_lua = ",".join("{address=%d,opcode=%d,literal=%d,source_hex=%s}" % (
            site['address'], site['opcode'], site['literal'], lua_string(site['sourceHex'])) for site in wave_sites)
        config_lua.write_text("return {output=%s,last_frame=%d,selector=40,stream=6,bank=%d,address=%d,blocks=%d,"
            "fingerprint=%s,write_sites={%s}}\n" % (lua_string(str(output)), args.frames,
                thps3_stream['source']['bank'], thps3_stream['source']['address'], thps3_stream['blocks'],
                lua_string(read(raw_rom, 0x3D, 0x4000, 16).hex()), sites_lua), encoding="ascii")
    if args.thps1_level_selector is not None:
        setup_bytes = ','.join(str(value) for value in rom.read_bytes()[0x211b:0x212a])
        config_lua.write_text("return {output=%s,last_frame=%d,presses={%s},level=%d,setup_bytes={%s}}\n" % (
            lua_string(str(output)), args.frames, press_lua, args.thps1_level_selector, setup_bytes), encoding='ascii')
    if args.thps3_sequence_oracle:
        from thps3_audio import read, gbc_disasm, secondary_effect_records, selectors
        raw_rom = rom.read_bytes()
        descriptor = secondary_effect_records(raw_rom, 0x3F)[2]
        selector = selectors(raw_rom)[23]
        if selector['queueB'] != 1 or selector['selection'] != 2 or descriptor['nativeChannelValue'] != 2:
            ap.error("THPS3 source selector23 no longer identifies bank3F pulse2 effect2")
        sequence_sites, cursor = [], 0x3F * 16384
        while cursor < 0x3F * 16384 + 0x8F1:
            ins = gbc_disasm.decode(raw_rom, cursor)
            if raw_rom[cursor] in (0xE0, 0xE2, 0x12, 0x77):
                sequence_sites.append(dict(address=cursor-0x3F*16384+0x4000, opcode=raw_rom[cursor],
                    literal=raw_rom[cursor+1] if raw_rom[cursor] == 0xE0 else 0,
                    sourceHex=raw_rom[cursor:cursor+ins.size].hex()))
            cursor += ins.size
        sites_lua = ','.join('{address=%d,opcode=%d,literal=%d,source_hex=%s}' % (
            site['address'],site['opcode'],site['literal'],lua_string(site['sourceHex'])) for site in sequence_sites)
        config_lua.write_text('return {output=%s,last_frame=%d,start_frame=%d,effect=%s,effect_pattern=%d,fingerprint=%s,write_sites={%s}}\n' % (
            lua_string(str(output)),args.frames,1300 if args.thps3_sequence_oracle == 'effect' else 600,
            'true' if args.thps3_sequence_oracle == 'effect' else 'false',
            descriptor['patternAddress'],lua_string(read(raw_rom,0x3F,0x4000,16).hex()),sites_lua),encoding='ascii')
    if sprite_cases:
        config_lua.write_text('return {output=%s,last_frame=%d,start_frame=2700,maximum_case_frames=24,maximum_applications=%d,presses={%s},cases={%s}}\n' % (
            lua_string(str(output)), args.frames, len(sprite_cases)*48, press_lua, lua_cases(sprite_cases)), encoding='ascii')
    probe = output / "probe.lua"
    probe_source = Path(__file__).with_name("bizhawk_audio_probe.lua" if audio_profile else
        "bizhawk_thps1_sprite_probe.lua" if sprite_cases else
        "bizhawk_thps3_sequence_probe.lua" if args.thps3_sequence_oracle else
        "bizhawk_thps1_level_probe.lua" if args.thps1_level_selector is not None else
        "bizhawk_thps3_audio_probe.lua" if thps3_stream else
        "bizhawk_thps3_collision_probe.lua" if collision_case else "bizhawk_probe.lua")
    shutil.copyfile(probe_source, probe)
    command = [str(runtime / "EmuHawk.exe"), str(copied_rom),
               "--config=" + str(config_path), "--lua=" + str(probe)]
    if args.audio:
        command += ["--dump-type=wave", "--dump-name=" + str(output / "audio.wav")]
    manifest = dict(schemaVersion=1, originalRom=str(rom), copiedRom=str(copied_rom),
                    originalHashes=source_hashes, command=command, frameBound=args.frames,
                    screenshotColorPolicy="vivid: (component5 * 255 + 15) / 31",
                    stateFormat="Gambatte text state in BizHawk state ZIP", status="prepared")
    manifest["intervention"] = None if args.thps3_screen_selector is None else dict(
        kind="firstNativeBitmapSelectorOverride", address=0x0D08, register="A", value=args.thps3_screen_selector,
        purpose="Verify the original loader with a selected authored record; this does not prove natural gameplay reachability")
    if args.thps3_level_selector is not None:
        manifest["intervention"] = dict(kind="firstNativeLevelSelectorOverride", address=0x2E68,
            register="A", value=args.thps3_level_selector, maximumApplications=1,
            purpose="Verify native level buffer loading with a selected authored descriptor; spawn state and object scripts retain the natural menu selection, so this does not prove complete gameplay correctness")
    manifest["captureOnWatch"] = args.capture_on_watch
    manifest["probeSource"] = dict(path=str(probe_source), sha256=sha(probe_source))
    if audio_profile:
        manifest["audioRegisterWriteSites"] = write_sites
        manifest["audioCaptureBounds"] = dict(drains=8192, registerWrites=65536)
        manifest["intervention"] = dict(kind="sourceEquivalentAudioRequestWrites", profile=args.audio_driver_oracle,
            musicSlot=args.audio_music_slot, musicBank=desired_bank, effectSlot=args.audio_effect_slot,
            minimumMusicFrame=args.audio_music_frame, minimumEffectFrame=args.audio_effect_frame,
            purpose="Apply source selector output bytes at completed drains; native bank restoration, descriptor consumers, effect overlap and music restoration remain original code")
    if collision_case:
        manifest['intervention'] = dict(kind='sourceOwnedCollisionInputs', case=collision_case,
            maximumLevelSelections=1, maximumInputApplications=1,
            actualChangesFile='interventions.tsv',
            purpose='Original native consumers execute with one recorded authored cell input and state canaries; no map, ROM, PC or SP edits; gameplay reachability is not claimed')
    if thps3_stream:
        manifest['intervention'] = dict(kind='firstNativeAudioSelectorOverride', address=0x21EA,
            register='A', value=40, maximumApplications=1, stream=thps3_stream,
            purpose='Original game selector, enable gate, queue, driver switch and timer streamer execute; only the one source-owned selector argument changes')
        manifest['audioRegisterWriteSites'] = wave_sites
        manifest['audioCaptureBounds'] = dict(blocks=thps3_stream['blocks'], registerWrites=8192)
    if args.thps1_level_selector is not None:
        manifest['intervention'] = dict(kind='firstNativeThps1LevelSelectorWrite', address=0x211b,
            memoryAddress=0xc446, value=args.thps1_level_selector, maximumApplications=1,
            purpose='Select one authored level before native script/map/graphics setup; no PC, SP, register, ROM or map edits; initial background coverage only')
    if args.thps3_sequence_oracle:
        manifest['audioSequenceMode'] = args.thps3_sequence_oracle
        manifest['audioRegisterWriteSites'] = sequence_sites
        manifest['audioCaptureBounds'] = dict(operations=1200,registerWrites=32768,
            minimumFrame=1300 if args.thps3_sequence_oracle == 'effect' else 600)
        manifest['intervention'] = None if args.thps3_sequence_oracle == 'natural' else dict(
            kind='firstNativeAudioSelectorOverride',address=0x21EA,register='A',value=23,minimumFrame=1500,
            maximumApplications=1,gameSelector=selector,secondaryEffect=descriptor,
            purpose='Original selector enable gate, queue and native effect priority gate execute; only one source-owned selector argument changes')
    if sprite_cases:
        manifest['intervention'] = dict(kind='boundedThps1SpriteWramInputs', suite=args.thps1_sprite_oracle,
            minimumFrame=2700, maximumCaseFrames=24, maximumApplications=len(sprite_cases)*48,
            cases=sprite_cases, actualChangesFile='interventions.tsv',
            stateEvidence='Every intervention has before/after full WRAM and unchanged CPU registers in sprite-trace.tsv',
            purpose='Controlled source-template poses/flips and source-owned upload requests; original assembler, queue and DMA execute; no ROM, PC, SP, VRAM or palette edits; no natural scene or timeline reachability claim')
    manifest_path = output / "run.json"
    manifest_path.write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    if args.prepare_only:
        print(json.dumps(dict(status="prepared", output=str(output))))
        return
    if os.name != "nt":
        ap.error("Vendored EmuHawk is a Windows executable; use --prepare-only elsewhere")
    startup = subprocess.STARTUPINFO()
    startup.dwFlags |= subprocess.STARTF_USESHOWWINDOW
    startup.wShowWindow = subprocess.SW_HIDE
    env = dict(os.environ, NM_GBC_PROBE_CONFIG=str(config_lua))
    started = time.monotonic()
    with (output / "stdout.txt").open("wb") as stdout, (output / "stderr.txt").open("wb") as stderr:
        process = subprocess.Popen(command, cwd=runtime, env=env, startupinfo=startup,
                                   creationflags=subprocess.CREATE_NO_WINDOW,
                                   stdout=stdout, stderr=stderr)
        manifest.update(status="running", pid=process.pid)
        manifest_path.write_text(json.dumps(manifest, indent=2), encoding="utf-8")
        try:
            exit_code = process.wait(timeout=args.timeout)
            manifest.update(status="exited", exitCode=exit_code)
        except subprocess.TimeoutExpired:
            # Kill only the exact child retained by this launcher, never all EmuHawk processes.
            process.kill()
            process.wait()
            manifest.update(status="timeout", exitCode=process.returncode)
    manifest["elapsedSeconds"] = round(time.monotonic() - started, 3)
    manifest["originalsUnchanged"] = all(sha(Path(p)) == expected for p, expected in source_hashes.items())
    log_path = output / "probe.txt"
    manifest["probeCompleted"] = log_path.exists() and "complete frame=" in log_path.read_text()
    if audio_profile:
        log_text = log_path.read_text() if log_path.exists() else ""
        manifest["audioInterventionsApplied"] = "music-request-applied " in log_text and "effect-request-applied " in log_text
        manifest["audioOverlapObserved"] = "effect-overlap-observed " in log_text
        manifest["audioRestorationObserved"] = "effect-restoration-observed " in log_text
    if thps3_stream:
        log_text = log_path.read_text() if log_path.exists() else ""
        manifest['audioStreamObserved'] = all(value in log_text for value in
            ('selector-override ', 'source-request-queued ', 'stream-complete '))
    if args.thps3_sequence_oracle:
        log_text = log_path.read_text() if log_path.exists() else ''
        applications = re.findall(r'^selector-override frame=(\d+) A=(\d+)->23 context=([0-9a-f]+)$',log_text,re.MULTILINE)
        manifest['interventionApplications'] = [dict(frame=int(frame),before=int(before),after=23,contextHex=context)
                                               for frame,before,context in applications]
        manifest['audioEffectAccepted'] = 'effect-accepted ' in log_text
        manifest['audioRestorationObserved'] = 'effect-restored ' in log_text
        manifest['interventionValid'] = (len(applications)==1 and manifest['audioEffectAccepted'] and manifest['audioRestorationObserved']) if args.thps3_sequence_oracle == 'effect' else len(applications)==0
    if args.thps3_level_selector is not None:
        applications = re.findall(r"^level-selector-override frame=(\d+) address=2E68 A=(\d+)->(\d+)$",
                                  log_path.read_text() if log_path.exists() else "", re.MULTILINE)
        manifest["interventionApplications"] = [dict(frame=int(frame), before=int(before), after=int(after))
                                                 for frame, before, after in applications]
        manifest["interventionAppliedExactlyOnce"] = len(applications) == 1 and int(applications[0][2]) == args.thps3_level_selector
    if args.thps1_level_selector is not None:
        applications = re.findall(r'^level-selector-override frame=(\d+) address=211B C446=(\d+)->(\d+)$',
            log_path.read_text() if log_path.exists() else '', re.MULTILINE)
        manifest['interventionApplications'] = [dict(frame=int(frame), before=int(before), after=int(after)) for frame,before,after in applications]
        manifest['interventionAppliedExactlyOnce'] = len(applications) == 1 and int(applications[0][2]) == args.thps1_level_selector
    if sprite_cases:
        completed = re.findall(r'^case-complete id=(\S+) frame=(\d+)$', log_path.read_text() if log_path.exists() else '', re.MULTILINE)
        manifest['spriteCasesCompleted'] = [dict(id=name,frame=int(frame)) for name,frame in completed]
        manifest['interventionValid'] = [name for name,_ in completed] == [case['id'] for case in sprite_cases]
    manifest_path.write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    print(json.dumps({k: manifest[k] for k in ("status", "probeCompleted", "elapsedSeconds", "originalsUnchanged")}))
    if not manifest["probeCompleted"] or not manifest["originalsUnchanged"]:
        raise SystemExit(1)
    if args.thps3_level_selector is not None and not manifest["interventionAppliedExactlyOnce"]:
        raise SystemExit("Requested native level intervention was not applied exactly once")
    if args.thps1_level_selector is not None and not manifest['interventionAppliedExactlyOnce']:
        raise SystemExit('Requested THPS1 level intervention was not applied exactly once')
    if audio_profile and not all(manifest[key] for key in ("audioInterventionsApplied", "audioOverlapObserved", "audioRestorationObserved")):
        raise SystemExit("Audio request, overlap, or restoration was not observed")
    if thps3_stream and not manifest['audioStreamObserved']:
        raise SystemExit("Native selected wave stream was not observed to completion")
    if args.thps3_sequence_oracle and not manifest['interventionValid']:
        raise SystemExit('Native sequence intervention/overlap/restoration requirements were not observed')
    if sprite_cases and not manifest['interventionValid']:
        raise SystemExit('Bounded native sprite suite did not complete every requested case')


if __name__ == "__main__":
    main()
