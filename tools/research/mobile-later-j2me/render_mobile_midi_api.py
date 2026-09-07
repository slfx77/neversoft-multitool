"""Finite offline MIDI audition reference using the FluidSynth synthesis API.

Source-relative event times come from the independently checked rational census.
After end-of-track, release all notes and render until voices finish (120s cap).
Native float samples become PCM16 with round-to-even and saturation. FluidSynth
uses internal render blocks; this is a portable audition, not handset emulation.
"""
import argparse
import ctypes as ct
import hashlib
import json
from pathlib import Path
import wave

import numpy as np

from validate_mobile_midi_render import read_source


RATE = 22050
RELEASE_LIMIT_FRAMES = 120 * RATE


def digest(raw):
    return hashlib.sha256(raw).hexdigest()


class Synth:
    def __init__(self, library, font):
        self.library = ct.CDLL(str(library), winmode=0x1100)
        self.settings = self.synth = None
        self.new_settings = self.bind("new_fluid_settings", ct.c_void_p)
        self.delete_settings = self.bind("delete_fluid_settings", None, ct.c_void_p)
        self.setnum = self.bind("fluid_settings_setnum", ct.c_int, ct.c_void_p, ct.c_char_p, ct.c_double)
        self.setint = self.bind("fluid_settings_setint", ct.c_int, ct.c_void_p, ct.c_char_p, ct.c_int)
        self.new_synth = self.bind("new_fluid_synth", ct.c_void_p, ct.c_void_p)
        self.delete_synth = self.bind("delete_fluid_synth", None, ct.c_void_p)
        self.sfload = self.bind("fluid_synth_sfload", ct.c_int, ct.c_void_p, ct.c_char_p, ct.c_int)
        self.write_float = self.bind("fluid_synth_write_float", ct.c_int, ct.c_void_p, ct.c_int,
                                    ct.c_void_p, ct.c_int, ct.c_int, ct.c_void_p, ct.c_int, ct.c_int)
        self.noteon = self.bind("fluid_synth_noteon", ct.c_int, ct.c_void_p, ct.c_int, ct.c_int, ct.c_int)
        self.noteoff = self.bind("fluid_synth_noteoff", ct.c_int, ct.c_void_p, ct.c_int, ct.c_int)
        self.key_pressure = self.bind("fluid_synth_key_pressure", ct.c_int, ct.c_void_p, ct.c_int, ct.c_int, ct.c_int)
        self.cc = self.bind("fluid_synth_cc", ct.c_int, ct.c_void_p, ct.c_int, ct.c_int, ct.c_int)
        self.program = self.bind("fluid_synth_program_change", ct.c_int, ct.c_void_p, ct.c_int, ct.c_int)
        self.pressure = self.bind("fluid_synth_channel_pressure", ct.c_int, ct.c_void_p, ct.c_int, ct.c_int)
        self.pitch = self.bind("fluid_synth_pitch_bend", ct.c_int, ct.c_void_p, ct.c_int, ct.c_int)
        self.active = self.bind("fluid_synth_get_active_voice_count", ct.c_int, ct.c_void_p)
        self.get_program = self.bind("fluid_synth_get_program", ct.c_int, ct.c_void_p, ct.c_int,
                                    ct.POINTER(ct.c_int), ct.POINTER(ct.c_int), ct.POINTER(ct.c_int))
        self.get_preset = self.bind("fluid_synth_get_channel_preset", ct.c_void_p, ct.c_void_p, ct.c_int)
        self.preset_bank = self.bind("fluid_preset_get_banknum", ct.c_int, ct.c_void_p)
        self.preset_number = self.bind("fluid_preset_get_num", ct.c_int, ct.c_void_p)
        self.preset_name = self.bind("fluid_preset_get_name", ct.c_char_p, ct.c_void_p)
        try:
            self.settings = self.new_settings()
            assert self.settings
            for name, value in ((b"synth.sample-rate", RATE), (b"synth.gain", 0.2)):
                assert self.setnum(self.settings, name, value) == 0, (name, value)
            for name, value in ((b"synth.reverb.active", 0), (b"synth.chorus.active", 0),
                                (b"synth.cpu-cores", 1), (b"synth.polyphony", 1024)):
                assert self.setint(self.settings, name, value) == 0, (name, value)
            self.synth = self.new_synth(self.settings)
            assert self.synth
            assert self.sfload(self.synth, str(font).encode("utf-8"), 1) >= 0
        except BaseException:
            self.close()
            raise

    def bind(self, name, result, *arguments):
        function = getattr(self.library, name)
        function.restype, function.argtypes = result, arguments
        return function

    def close(self):
        if self.synth:
            self.delete_synth(self.synth)
            self.synth = None
        if self.settings:
            self.delete_settings(self.settings)
            self.settings = None

    def event(self, event):
        channel = event["channel"]
        data = bytes.fromhex(event["data"])
        kind = event["message"]
        if kind == 8 or kind == 9 and data[1] == 0:
            self.noteoff(self.synth, channel, data[0]) # Unmatched note-off is a legal no-op.
            return
        if kind == 9:
            result = self.noteon(self.synth, channel, *data)
        elif kind == 10:
            result = self.key_pressure(self.synth, channel, *data)
        elif kind == 11:
            result = self.cc(self.synth, channel, *data)
        elif kind == 12:
            result = self.program(self.synth, channel, data[0])
        elif kind == 13:
            result = self.pressure(self.synth, channel, data[0])
        elif kind == 14:
            result = self.pitch(self.synth, channel, data[0] | data[1] << 7)
        else:
            raise ValueError("Unhandled channel event")
        assert result == 0, (event, result)

    def render(self, wav, frames, hasher):
        floats = np.empty(8192, dtype=np.float32)
        pointer = floats.ctypes.data
        while frames:
            count = min(4096, frames)
            assert self.write_float(self.synth, count, pointer, 0, 2, pointer, 1, 2) == 0
            samples = floats[:count * 2]
            assert np.isfinite(samples).all()
            pcm = np.clip(np.rint(samples.astype(np.float64) * 32768), -32768, 32767).astype("<i2").tobytes()
            wav.writeframesraw(pcm)
            hasher.update(pcm)
            frames -= count

    def preset(self, channel, event=None):
        font, bank, program = ct.c_int(), ct.c_int(), ct.c_int()
        assert self.get_program(self.synth, channel, ct.byref(font), ct.byref(bank), ct.byref(program)) == 0
        preset = self.get_preset(self.synth, channel)
        actual_bank = self.preset_bank(preset) if preset else None
        actual_program = self.preset_number(preset) if preset else None
        return dict(track=event["track"] if event else None, order=event["order"] if event else None,
                    tick=event["tick"] if event else 0, channel=channel, requestedBank=bank.value,
                    requestedProgram=program.value, actualBank=actual_bank, actualProgram=actual_program,
                    name=self.preset_name(preset).decode("utf-8") if preset else None,
                    substituted=bank.value != actual_bank or program.value != actual_program)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--all", action="store_true")
    args = parser.parse_args()
    builds = Path("Sample/Builds")
    variants = {v["sha256"]: v for v in json.loads((builds / "mobile-catalog.json").read_text())["variants"]
                if v["status"] == "imported"}
    census = json.loads(Path("output/mobile-midi-events.json").read_text())
    tools = Path("output/research-tools/mobile-midi").resolve()
    provenance = json.loads((tools / "provenance.json").read_text())
    library = (tools / provenance["fluidSynth"]["executables"][0]).with_name("libfluidsynth-3.dll")
    font = tools / "GeneralUser-GS.sf2"
    assert digest(font.read_bytes()) == provenance["soundFont"]["sha256"]
    selected = census["streams"] if args.all else [s for s in census["streams"] if "d" in s["smf"]["channelMessages"]]
    output = Path("TestOutput/mobile-midi-api-reference").resolve()
    output.mkdir(parents=True, exist_ok=True)
    results = []
    for stream in selected:
        raw = read_source(stream, variants, builds)
        assert digest(raw) == stream["sha256"]
        events = sorted((event for track in stream["smf"]["tracks"] for event in track if event["kind"] == "channel"),
                        key=lambda event: (event["tick"], event["track"], event["order"]))
        end = stream["smf"]["durationsSeconds"][0]
        end_frame = end[0] * RATE // end[1]
        hasher, current = hashlib.sha256(), 0
        synth = Synth(library, font)
        try:
            presets = [synth.preset(channel) for channel in range(16)]
            with wave.open(str(output / (stream["sha256"] + ".wav")), "wb") as wav:
                wav.setparams((2, 2, RATE, 0, "NONE", "not compressed"))
                for event in events:
                    fraction = event["seconds"]
                    frame = fraction[0] * RATE // fraction[1]
                    synth.render(wav, frame - current, hasher)
                    synth.event(event)
                    if event["message"] == 12:
                        presets.append(synth.preset(event["channel"], event))
                    current = frame
                synth.render(wav, end_frame - current, hasher)
                for channel in range(16):
                    for controller in (64, 66, 123):
                        assert synth.cc(synth.synth, channel, controller, 0) == 0
                # Render at least one internal block to drain samples preceding
                # the last API message. Preserve the complete instrument release,
                # including long SF2 envelopes, instead of cutting at two seconds.
                release_frames = 0
                while True:
                    if release_frames + 64 > RELEASE_LIMIT_FRAMES:
                        raise ValueError("SoundFont release exceeds the finite reference limit")
                    synth.render(wav, 64, hasher)
                    release_frames += 64
                    remaining = synth.active(synth.synth)
                    if remaining == 0:
                        break
        finally:
            synth.close()
        result = dict(sourceSha256=stream["sha256"], channelEvents=len(events), eventEndFrame=end_frame,
                      frames=end_frame + release_frames, pcmSha256=hasher.hexdigest(), releaseFrames=release_frames,
                      voicesAfterRelease=remaining, presetSelections=presets)
        results.append(result)
        (output / "reference.json").write_text(json.dumps(dict(toolchain=provenance,
            librarySha256=digest(library.read_bytes()), sampleRate=RATE, gain=0.2, releaseLimitFrames=RELEASE_LIMIT_FRAMES,
            reverb=False, chorus=False, polyphony=1024, streams=results), indent=2), encoding="utf-8")
        print(stream["sha256"][:12], result["frames"], "PCM frames, remaining voices", remaining, flush=True)


if __name__ == "__main__":
    main()
