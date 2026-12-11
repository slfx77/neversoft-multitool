"""Audit the pinned Gambatte scanline selector against retained OAM fixtures."""
from __future__ import annotations

import json

from thps2_oam import ROOT, ROM_SHA256, sha


def selected_from_gambatte(oam):
    """Separate transcription of SpriteMapper::mapSprites before X sorting.

    Pinned original source uses unsigned bottomPos, 40 ascending OAM records,
    per-entry spriteHeight, and a ten-entry cap. These fixtures select 16px.
    """
    result = [[] for _ in range(144)]
    for index in range(40):
        height = 16
        bottom = (oam[index * 4] - 17 + height) & 0xFFFFFFFF
        if bottom < 144 - 1 + height:
            first = max(bottom + 1 - height, 0)
            end = min(bottom, 143) + 1
            for y in range(first, end):
                if len(result[y]) < 10:
                    result[y].append(index)
    return result


def main():
    output = ROOT / 'TestOutput/gbc-thps2-oam'
    source = output / 'gambatte-source'
    manifest = json.loads((source / 'source-manifest.json').read_bytes())
    assert manifest['submoduleCommit'] == '41625838dfcd4904c4f143cce9b7a118b9f6edc3'
    for row in manifest['files']:
        assert sha((source / row['file']).read_bytes()) == row['sha256']
    mapper = (source / 'sprite_mapper.cpp').read_text()
    constants = (source / 'lcddef.h').read_text()
    ppu = (source / 'ppu.cpp').read_text()
    assert 'lcd_max_num_sprites_per_line = 10' in constants
    assert 'for (int i = 0; i < lcd_num_oam_entries; ++i)' in mapper
    assert 'num_[ly] < need_sorting_flag + lcd_max_num_sprites_per_line' in mapper
    assert 'spritemap_[ly][num_[ly]++ - need_sorting_flag] = 2 * i' in mapper
    assert 'p.spriteList[i].oampos < minId' in ppu
    fixture = json.loads((output / 'native-composition.json').read_bytes())
    native_maximum_candidates = 0
    rows = []
    for provenance, cases in (('native', fixture['native']), ('synthetic', fixture['synthetic']['cases'])):
        for row in cases:
            oam = bytes.fromhex(row['hardwareOamHex'])
            expected = selected_from_gambatte(oam)
            assert expected == row['selectedScanlineEntries']
            maximum = max(sum(oam[index * 4] - 16 <= y < oam[index * 4] for index in range(40))
                          for y in range(144))
            if provenance == 'native':
                native_maximum_candidates = max(native_maximum_candidates, maximum)
            rows.append(dict(provenance=provenance, case=row.get('name', row.get('frame')),
                             maximumYCandidates=maximum, selectedLinesSha256=sha(json.dumps(expected).encode())))
    assert native_maximum_candidates == 10
    result = dict(schemaVersion=1, passed=True, romSha256=ROM_SHA256,
                  sourceManifestSha256=sha((source / 'source-manifest.json').read_bytes()),
                  source=manifest, cases=rows, nativeMaximumYCandidates=native_maximum_candidates,
                  provenance='Independent translation of pinned Gambatte selection source, not a compiled-core execution or new native probe. Retained native captures have at most ten Y candidates; over-quota cases are source-derived synthetic inputs.',
                  totals=dict(nativeCases=len(fixture['native']), syntheticCases=len(fixture['synthetic']['cases']),
                              scanlinesCompared=144 * len(rows)))
    (output / 'gambatte-selection-audit.json').write_text(json.dumps(result, indent=2) + '\n', encoding='utf-8')
    files = ('source-comparison.json', 'boundaries.json', 'native-composition.json',
             'gambatte-selection-audit.json', 'gambatte-source/source-manifest.json',
             'gambatte-source/native-version-proof.json')
    scripts = ('thps2_oam.py', 'thps2_oam_bounds.py', 'thps2_oam_composition.py', 'thps2_oam_source_audit.py')
    bundle = dict(schemaVersion=1, romSha256=ROM_SHA256,
                  reports=[dict(file=name, bytes=(output / name).stat().st_size,
                                sha256=sha((output / name).read_bytes())) for name in files],
                  scripts=[dict(file='tools/research/gbc/' + name,
                                sha256=sha((ROOT / 'tools/research/gbc' / name).read_bytes())) for name in scripts],
                  scope='Portable original-assembly fixture, explicit API bounds, retained native composition fixture and pinned-source scanline audit; no production output supplies expectations.')
    (output / 'portable-manifest.json').write_text(json.dumps(bundle, indent=2) + '\n', encoding='utf-8')
    print(json.dumps(dict(passed=True, **result['totals'], nativeMaximumYCandidates=native_maximum_candidates)), flush=True)


if __name__ == '__main__':
    main()
