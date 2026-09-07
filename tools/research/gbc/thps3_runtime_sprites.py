"""THPS3 group5 balance artwork and group6 runtime text source/native evidence.

This independent research does not modify the frozen production sprite catalog.
Runtime text is a compositor with explicit string/style inputs, not one authored
ROM frame. Its caller/scheduling boundaries remain recorded separately.
"""
from __future__ import annotations

import argparse
import csv
import json
from pathlib import Path

from PIL import Image

import thps3_sprites as sprites
from thps3_graphics_reference import tokens, sentinel
from thps3_sprite_timeline import MappedCpu
from extract_bizhawk_state import read_fields


class TextCpu(MappedCpu):
    def step(self):
        op = self.mem[self.pc]
        if op & 0xC7 == 0xC7:
            self.executed += 1
            self.push((self.pc + 1) & 65535)
            self.pc = op & 0x38
        else:
            super().step()


def region(rom, bank, address, count):
    at = bank * 16384 + address - (16384 if bank else 0)
    raw = rom[at:at + count]
    assert len(raw) == count and at // 16384 == (at + count - 1) // 16384
    return dict(bank=bank, address=address, romOffset=at, bytes=count,
                sha256=sprites.sha(raw), hex=raw.hex())


def text_width(rom, text):
    width = 0
    for ch in text:
        if not 32 <= ch < 96:
            raise ValueError("Text byte outside the structurally bounded font slots")
        advance = rom[0x3A55 + ch - 32]
        width += advance - 1 if advance else 3
    if width > 254:
        raise ValueError("Outside the bounded native byte-width arithmetic")
    return width + bool(width)


def shorten(rom, text):
    if len(text) > 31 or 0 in text:
        raise ValueError("Requires a bounded source string without its terminator")
    text = bytearray(text)
    events = []
    while text_width(rom, text) > 64:
        index = next((i for i, ch in enumerate(text) if ch in b"AEIOU"), None)
        if index is None:
            events.append(dict(kind="truncate", index=len(text) - 1, original=text[-1]))
            del text[-1]
        else:
            events.append(dict(kind="replaceVowel", index=index, original=text[index], replacement=39))
            text[index] = 39
    return bytes(text), events


def blit_line(rom, output, text, width, pieces, row):
    x = (pieces * 8 - width) // 2 + row * 64
    base = 0x6A5F + row * 1024
    for ch in text:
        advance = rom[0x3A55 + ch - 32]
        if ch == 32 or advance == 0:
            x += 3
            continue
        glyph = sprites.read(rom, 0x2D, base + (ch - 32) * 16, 16)
        # Native 3903 lays out two 8-pixel text rows in sequential 8x16 pieces.
        at = ((x * 2 & 0xF0) * 2 & 255) + (16 if x & 64 else 0)
        shift = x & 7
        for index, value in enumerate(glyph):
            target = at + index
            if shift == 0:
                output[target] = (output[target] & 0x80) | value
            elif value:
                mask = (255 << (7 - shift)) & 255
                output[target] = (output[target] & mask) | (value >> shift)
                spill = value << (8 - shift) & 255
                if spill:
                    output[target + 32] = spill
        x += advance - 1


def compose_text(rom, first, second):
    lines, events = zip(*(shorten(rom, line) for line in (first, second)))
    widths = [text_width(rom, line) for line in lines]
    pieces = (max(widths) + 7) // 8
    if not 1 <= pieces <= 8:
        raise ValueError("Both-empty input reaches the native zero-count wrap; no bounded sprite claimed")
    art = bytearray(pieces * 32)
    for row, (text, width) in enumerate(zip(lines, widths)):
        blit_line(rom, art, text, width, pieces, row)
    template = bytearray(sprites.read(rom, 2, 0x7463, 32))
    template[1] = pieces * 8 - 1
    template[4] = pieces
    return dict(lines=[line.decode("ascii") for line in lines], lineWidths=widths,
                width=max(widths), pieceCount=pieces, shortening=list(events),
                frameHex=template[:8 + pieces * 3].hex(),
                fullTemplateHex=template.hex(), artSha256=sprites.sha(art)), bytes(art)


def text_palette(rom, style):
    if not 0 <= style < 4:
        raise ValueError("Unsupported source text palette selector")
    return b"\x01\x00\x00\x00" + sprites.read(rom, 2, 0x76E2 + style * 6, 6)


def text_frame(record):
    raw = bytes.fromhex(record["frameHex"])
    return dict(group=6, index=0, boundsBytes=list(raw[:4]), pieceCount=raw[4],
                pieces=[dict(x=raw[at], y=raw[at + 1], paletteSelector=raw[at + 2])
                        for at in range(8, len(raw), 3)])


def source_census(rom):
    stream = sprites.read(rom, 0x32, 0x7F56, 0x8000 - 0x7F56)
    art, consumed, events = tokens(stream, 160)
    assert (art, consumed) == sentinel(stream, 160)
    assert len(art) == 160 and consumed == 86
    records = []
    colors = sprites.palette_words(sprites.read(rom, 2, 0x7873, 18))
    for index, start, count, tile in ((0, 0, 128, 0x76), (1, 0, 96, 0x76), (2, 128, 32, 0x7E)):
        info, absent = sprites.frame(rom, 5, index)
        assert absent is None and info["pieceCount"] * 32 == count
        decoded = art[start:start + count]
        rasters = []
        for flip in (0, 32, 64, 96):
            layout, rgba = sprites.render_source_frame(info, decoded, colors, flip)
            rasters.append(dict(flip=flip, **layout, rgbaSha256=sprites.sha(rgba)))
        records.append(dict(frame=info, decodedOffset=start, decodedBytes=count,
                            decodedSha256=sprites.sha(decoded), nativeTileBase=tile, rasters=rasters))
    widths = region(rom, 0, 0x3A55, 64)
    assert rom[0x3A95:0x3A9B] == b"TOTAL\0"
    return dict(balance=dict(storedSource=region(rom, 0x32, 0x7F56, consumed),
                             decodedBytes=len(art), decodedSha256=sprites.sha(art),
                             vramBank=1, destination=0x8760, frames=records,
                             loader=region(rom, 2, 0x772E, 0x13),
                             initializer=region(rom, 2, 0x76FA, 0x34),
                             actorConstructor=region(rom, 2, 0x7754, 0x19),
                             palette=region(rom, 2, 0x7872, 19)),
                text=dict(template=region(rom, 2, 0x7463, 32),
                          widthTable=widths, firstCodepoint=32, glyphCount=64,
                          fontSheets=[region(rom, 0x2D, at, 1024) for at in (0x6A5F, 0x6E5F)],
                          paletteStyles=[region(rom, 2, 0x76E2 + i * 6, 6) for i in range(4)],
                          codepointPolicy="Bounded 64 source slots; width-table end is independently referenced TOTAL string at3A95. No arbitrary out-of-range character reads",
                          runtimePolicy="Two mutable bounded text buffers D706/D726; native vowel substitution/truncation to64 pixels; double-buffered VRAM1:8560/8660; no one immutable authored runtime frame"))


def instruction_checks(rom):
    cpu = TextCpu(rom)
    balance, consumed, _ = tokens(sprites.read(rom, 0x32, 0x7F56, 170), 160)
    cpu.mem[0xFF8B] = 2; cpu.write_mem(0x2150, 2)
    cpu.r[1] = 0x32; cpu.set_pair(2, 0x7F56); cpu.set_pair(1, 0x8760)
    balance_instructions = cpu.call(0x0E17, 10000)
    assert cpu.mem[0x8760:0x8800] == balance and cpu.pair(2) == 0x7F56 + consumed and cpu.bank == 2
    cases = [(b"GET READY", b" "), (b"SKATE!", b" "), (b"TOTAL", b"123456"),
             (b"AEIOU" * 6, b"ZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZ"),
             (b"", b"!"), (b" " * 20, b" ")]
    cases.extend((bytes((code,)), b" ") for code in range(32, 96))
    count = 0; instructions = 0
    for first, second in cases:
        record, art = compose_text(rom, first, second)
        cpu.mem[0xC000:0xE000] = bytes(8192)
        cpu.mem[0xD706:0xD726] = first.ljust(32, b"\0")
        cpu.mem[0xD726:0xD746] = second.ljust(32, b"\0")
        cpu.mem[0xD74B:0xD76B] = sprites.read(rom, 2, 0x7463, 32)
        cpu.mem[0xD79A:0xD79C] = (0xD4BA).to_bytes(2, "little")
        cpu.mem[0xD4C7] = 0x66
        cpu.mem[0xFF8B] = 2; cpu.write_mem(0x2150, 2)
        cpu.mem[0xFF41] = 0
        cpu.writes.clear()
        instructions += cpu.call(0x75D5, 100000)
        assert cpu.mem[0xD300:0xD300 + len(art)] == art, (first, second, "art")
        assert cpu.mem[0x8560:0x8560 + len(art)] == art, (first, second, "uploaded art")
        assert cpu.mem[0xD74B:0xD76B].hex() == record["fullTemplateHex"], (first, second, "template")
        assert list(cpu.mem[0xD746:0xD74A]) == [*record["lineWidths"], record["width"], record["pieceCount"]]
        assert bytes(cpu.mem[0xD706:0xD726]).split(b"\0")[0].decode() == record["lines"][0]
        assert bytes(cpu.mem[0xD726:0xD746]).split(b"\0")[0].decode() == record["lines"][1]
        assert cpu.mem[0xD4C7] == 0x56 and cpu.bank == 2
        count += 1
    for style in range(4):
        cpu.mem[0xD74A] = 255
        cpu.mem[0xD400:0xD410] = bytes((12, 9, 0, 7, 12, 4, 1, 1, 12, 5, 2, 0, 3, 2, 12, 9))
        before = bytes(cpu.mem[0xD400:0xD410])
        cpu.r[7] = style; instructions += cpu.call(0x76A6, 2000)
        assert cpu.mem[0xD76B:0xD775] == text_palette(rom, style)
        expected = bytearray(before)
        for at in range(0, 16, 2):
            if expected[at] == 12: expected[at:at + 2] = b"\xff\0"
        assert cpu.mem[0xD400:0xD410] == expected
    return dict(textCompositionCases=count, paletteCases=4, instructions=instructions,
                balanceDecoderCases=1, balanceDecoderInstructions=balance_instructions,
                scope="Original75D5..766A plus3903/3A18/3A40 and76A6 instructions against independent bounded source models; plain memory VRAM destination, no PPU/cycle/interrupt claim")


def compare_display(rom, directory, stem, wram, vram, balance, text_art):
    if wram[0x16EF] != 0 or not 1 <= wram[0x166A] <= 16:
        return dict(excluded="Snapshot outside completed native draw-list boundary")
    hram = (directory / (stem + "_hram.bin")).read_bytes()
    io = (directory / (stem + "_io.bin")).read_bytes()
    if io[0x70] & 7 != 1:
        return dict(excluded="Selected WRAM bank is not the source object bank1")
    oam = (directory / (stem + "_oam.bin")).read_bytes()
    predicted, objects = bytearray(), []
    for order in range(wram[0x166A]):
        address = sprites.word(wram, 0x166B + order * 2)
        assert 0xD4BA <= address <= 0xD4BA + 15 * 27 and (address - 0xD4BA) % 27 == 0
        obj = wram[address - 0xC000:address - 0xC000 + 27]
        info, art = sprites.frame(rom, obj[12], sprites.word(obj, 10), wram)
        source_palette = None
        if obj[12] == 5:
            start = 128 if info["index"] == 2 else 0
            art = balance[start:start + info["pieceCount"] * 32]
            source_palette = sprites.read(rom, 2, 0x7873, 18)
        elif obj[12] == 6:
            art = text_art
            source_palette = text_palette(rom, wram[0x174A])[1:]
        part = sprites.assemble(obj, info, hram[0x22], len(predicted) // 4)
        predicted.extend(part)
        record = dict(address=address, group=obj[12], frameIndex=info["index"],
                      objectHex=obj.hex(), oamPieces=len(part) // 4)
        if source_palette is not None:
            at = (obj[14] >> 3 & 1) * 8192 + obj[13] * 16
            assert art == vram[at:at + len(art)], (stem, "source-bound visible artwork", obj[12])
            record.update(nativeArtBytes=len(art), nativeArtSha256=sprites.sha(art),
                          paletteHex=source_palette.hex())
        objects.append(record)
    shadow = (hram[0x12] - 0xC0) * 256
    assert wram[shadow:shadow + len(predicted)] == predicted
    display, spans = sprites.display_oam(rom, wram, objects, predicted)
    native_display = wram[shadow + 256:shadow + 256 + len(display)]
    report = dict(sourceOamHex=predicted.hex(), displayOamHex=display.hex(),
                  nativeDisplayOamHex=native_display.hex(), displayCopyMatches=native_display == display,
                  objects=objects, displaySpans=spans, hardwareMatches=oam[:len(display)] == display)
    if native_display != display:
        with (directory / "frames.tsv").open(newline="") as stream:
            registers = next(row for row in csv.DictReader(stream, delimiter="\t")
                             if int(row["frame"]) == int(stem.removeprefix("frame_")))
        sp = int(registers["SP"], 16)
        assert 0xFF80 <= sp <= 0xFFFE
        interrupted_pc = sprites.word(hram, sp - 0xFF80)
        assert 0x166B <= interrupted_pc < 0x16ED, (stem, "unexplained display-copy mismatch", registers, hex(interrupted_pc))
        report.update(pixelExclusion="VBlank interrupt suspended native display-span copy",
                      nativeRegisters=registers, interruptedReturnPc=interrupted_pc)
        return report
    if not report["hardwareMatches"]:
        report["pixelExclusion"] = "Native hardware OAM still belongs to another display batch"
        return report
    if wram[0x14B4] != 0:
        report["pixelExclusion"] = "Native palette transition active"
        return report
    _, fields = read_fields(directory / (stem + ".State"))
    native_palettes = fields["p_->cpu/mem_/lcd_/objpData_"]
    source_owners, source_start = {}, 0
    source_order_owners = []
    for record in objects:
        source_order_owners.extend([record] * record["oamPieces"])
        if "paletteHex" in record:
            obj = bytes.fromhex(record["objectHex"])
            words = sprites.palette_words(bytes.fromhex(record["paletteHex"]))
            for palette, colors in enumerate(words):
                slot = obj[15 + palette] & 7
                raw = b"".join(c.to_bytes(2, "little") for c in colors[1:])
                assert native_palettes[slot * 8 + 2:slot * 8 + 8] == raw
            record["paletteWords"] = words
    # Match native display span ordering, including its per-span reversal.
    reverse = len(predicted) // 4 >= 11 and len(objects) >= 2
    for start, count in spans:
        indices = range(start + count - 1, start - 1, -1) if reverse else range(start, start + count)
        for index in indices:
            source_owners[source_start] = source_order_owners[index]
            source_start += 1
    with Image.open(directory / (stem + ".png")) as image:
        native = image.convert("RGBA").tobytes()
    compared = bytearray(); comparisons = []
    for y in range(144):
        visible = [index for index in range(40) if oam[index * 4] - 16 <= y < oam[index * 4]][:10]
        for x in range(160):
            for index in visible:
                py, px, tile, attr = oam[index * 4:index * 4 + 4]
                sx, sy = x - (px - 8), y - (py - 16)
                if not 0 <= sx < 8: continue
                if attr & 64: sy = 15 - sy
                offset = (attr >> 3 & 1) * 8192 + (tile & 254) * 16 + sy * 2
                low, high = vram[offset:offset + 2]
                shift = sx if attr & 32 else 7 - sx
                color = (low >> shift & 1) | (high >> shift & 1) << 1
                if color == 0: continue
                owner = source_owners.get(index)
                if owner is None or "paletteWords" not in owner: break
                obj = bytes.fromhex(owner["objectHex"])
                palette_index = next(p for p in range(len(owner["paletteWords"])) if obj[15 + p] & 7 == attr & 7)
                raw = owner["paletteWords"][palette_index][color]
                rgba = bytes([((raw >> bit & 31) * 255 + 15) // 31 for bit in (0, 5, 10)] + [255])
                at = (y * 160 + x) * 4
                assert native[at:at + 4] == rgba, (stem, "opaque source pixel", owner["group"], x, y, rgba.hex(), native[at:at + 4].hex())
                compared.extend(native[at:at + 4]); comparisons.append((owner["group"], owner["frameIndex"]))
                break
    report.update(opaquePixelComparisons=len(compared) // 4, nativeOpaquePixelSha256=sprites.sha(compared),
                  comparedByFrame=[dict(group=g, frame=f, pixels=comparisons.count((g, f))) for g, f in sorted(set(comparisons))])
    return report


def compare_retained(rom, directory):
    manifest = json.loads((directory / "run.json").read_text())
    assert manifest["probeCompleted"] and manifest["originalsUnchanged"]
    intervention = manifest.get("intervention")
    if (intervention or {}).get("kind") == "nativeBalanceTaskActivation":
        from run_thps3_balance_probe import audit
        assert audit(directory, manifest) == manifest["interventionAudit"]
    balance, _, _ = tokens(sprites.read(rom, 0x32, 0x7F56, 170), 160)
    balance_checks, text_checks = [], []
    for path in sorted(directory.glob("frame_*_wram.bin")):
        wram = path.read_bytes()
        if len(wram) != 32768 or not 1 <= wram[0x1749] <= 8:
            continue
        stem = path.name.removesuffix("_wram.bin")
        vram = (directory / (stem + "_vram.bin")).read_bytes()
        assert vram[0x2760:0x2800] == balance, (directory, stem, "balance upload")
        balance_checks.append(dict(stem=stem, bytes=160, nativeSha256=sprites.sha(vram[0x2760:0x2800])))
        first = wram[0x1706:0x1726].split(b"\0")[0]
        second = wram[0x1726:0x1746].split(b"\0")[0]
        record, art = compose_text(rom, first, second)
        assert wram[0x174b:0x176b].hex() == record["fullTemplateHex"], (stem, "template")
        assert wram[0x1300:0x1300 + len(art)] == art, (stem, "WRAM text art")
        assert list(wram[0x1746:0x174a]) == [*record["lineWidths"], record["width"], record["pieceCount"]]
        palette = text_palette(rom, wram[0x174a])
        assert wram[0x176b:0x1775] == palette, (stem, "text palette cache")
        objects = []
        for at in range(0x14ba, 0x14ba + 16 * 27, 27):
            obj = wram[at:at + 27]
            if obj[12] != 6 or obj[0] & 1 == 0: continue
            start = (obj[14] >> 3 & 1) * 8192 + obj[13] * 16
            assert vram[start:start + len(art)] == art, (stem, "selected text VRAM")
            objects.append(dict(address=at + 0xC000, objectHex=obj.hex(), selectedVramOffset=start,
                                visible=bool(obj[0] & 2), nativeArtSha256=sprites.sha(vram[start:start + len(art)])))
        display = compare_display(rom, directory, stem, wram, vram, balance, art)
        text_checks.append(dict(stem=stem, **record, paletteStyle=wram[0x174a], paletteHex=palette.hex(), objects=objects,
                                display=display))
    return dict(directory=str(directory), intervention=intervention,
                originalHashes=manifest["originalHashes"], probeSha256=sprites.sha((directory / "probe.lua").read_bytes()),
                manifestGeneratedProbeSha256=manifest.get("generatedProbeSha256"),
                balanceUploads=balance_checks, textCompositions=text_checks)


def write_assets(rom, output, source):
    records = []
    def write(name, raw):
        (output / name).write_bytes(raw)
        records.append(dict(path=name, bytes=len(raw), sha256=sprites.sha(raw)))
    balance, _, _ = tokens(sprites.read(rom, 0x32, 0x7F56, 170), 160)
    write("balance-stored.bin", sprites.read(rom, 0x32, 0x7F56, 86))
    write("balance-decoded.bin", balance)
    palette = sprites.read(rom, 2, 0x7872, 19)
    write("balance-palette.bin", palette)
    colors = sprites.palette_words(palette[1:])
    for record in source["balance"]["frames"]:
        art = balance[record["decodedOffset"]:record["decodedOffset"] + record["decodedBytes"]]
        for flip in (0, 32, 64, 96):
            layout, rgba = sprites.render_source_frame(record["frame"], art, colors, flip)
            name = f"balance_{record['frame']['index']}_flip_{flip:02X}.png"
            Image.frombytes("RGBA", (layout["width"], layout["height"]), rgba).save(output / name)
            records.append(dict(path=name, **layout, rgbaSha256=sprites.sha(rgba)))
    write("text-template.bin", sprites.read(rom, 2, 0x7463, 32))
    write("font-widths.bin", rom[0x3A55:0x3A95])
    for index, address in enumerate((0x6A5F, 0x6E5F)):
        raw = sprites.read(rom, 0x2D, address, 1024)
        write(f"font_{index}.bin", raw)
        for style in range(4):
            colors = sprites.palette_words(text_palette(rom, style)[1:])[0]
            rgba = bytearray(64 * 64 * 4)
            for glyph in range(64):
                for y in range(8):
                    low, high = raw[glyph * 16 + y * 2:glyph * 16 + y * 2 + 2]
                    for x in range(8):
                        color = (low >> (7 - x) & 1) | (high >> (7 - x) & 1) << 1
                        if color == 0: continue
                        at = (((glyph // 8) * 8 + y) * 64 + (glyph % 8) * 8 + x) * 4
                        rgba[at:at + 4] = bytes([((colors[color] >> bit & 31) * 255 + 15) // 31 for bit in (0, 5, 10)] + [255])
            name = f"font_{index}_style_{style}.png"
            Image.frombytes("RGBA", (64, 64), bytes(rgba)).save(output / name)
            records.append(dict(path=name, width=64, height=64, rgbaSha256=sprites.sha(rgba)))
    for style in range(4):
        write(f"text-palette-style_{style}.bin", text_palette(rom, style))
    # Explicit source countdown pairs; these are examples of the dynamic path,
    # not an exhaustive finite census of all runtime strings.
    for first, second in ((b"GET READY", b"3"), (b"GET READY", b"2"), (b"GET READY", b"1"),
                          (b"GET READY", b" "), (b"SKATE!", b" ")):
        record, art = compose_text(rom, first, second)
        layout, rgba = sprites.render_source_frame(text_frame(record), art,
                            sprites.palette_words(text_palette(rom, 2)[1:]))
        name = "text_" + first.decode().replace(" ", "_").replace("!", "") + "_" + second.decode().strip() + ".png"
        Image.frombytes("RGBA", (layout["width"], layout["height"]), rgba).save(output / name)
        records.append(dict(path=name, composition=record, **layout, paletteStyle=2, rgbaSha256=sprites.sha(rgba)))
    return records


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rom", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--capture", type=Path, action="append", default=[])
    parser.add_argument("--instructions", action="store_true")
    args = parser.parse_args()
    rom = args.rom.read_bytes()
    assert len(rom) == 1048576 and sprites.sha(rom) == sprites.SHA
    report = dict(romSha256=sprites.SHA, source=source_census(rom),
                  native=[compare_retained(rom, directory) for directory in args.capture])
    if args.instructions: report["instructionChecks"] = instruction_checks(rom)
    assert args.rom.read_bytes() == rom
    args.output.mkdir(parents=True, exist_ok=True)
    report["artifacts"] = write_assets(rom, args.output, report["source"])
    (args.output / "runtime-sprites.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(dict(output=str(args.output), sourceBalanceFrames=3,
                          nativeTextCompositions=sum(len(c["textCompositions"]) for c in report["native"]),
                          instructionChecks=report.get("instructionChecks"))))


if __name__ == "__main__": main()
