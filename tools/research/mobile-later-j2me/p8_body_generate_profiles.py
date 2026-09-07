"""Generate the exact source-class routing table into the staging directory."""
import json
import pathlib

MODES = {
    'c01970a21b27b8ad8bdeecba21d2b078de40c361911529fb213be5e9cecff28f': 'runtime-rotations',
    '7f253a366a21940807de0184241a794883a3a000b66a74de983b2992e0dc4704': 'cached-rotations',
    '2b5b479cc1ff4bfb79002748b8c75d9411d216d3a0b0511d6316a95cc1925463': 'cached-sheet',
}


def main():
    audit = json.loads(pathlib.Path('output/mobile-p8-body-source-audit.json').read_text())
    corpus = json.loads(pathlib.Path('output/mobile-p8-body-cell-census.json').read_text())
    bases = {row['package']: row['base'] for row in corpus['variants']}
    profiles = {}
    for row in audit['variants']:
        value = (bases[row['package']], MODES[row['cropAndStrideSha256']])
        assert profiles.setdefault(row['classSha256'], value) == value
    assert len(profiles) == 46
    lines = ['namespace NeversoftMultitool.Core.Formats.Mobile;', '',
             '// Exact canvas hashes verified by p8_body_source_audit.py; unknown revisions reject.',
             'internal static class P8BodySourceProfile', '{',
             '    internal static (int Base, string CacheMode) Find(string classSha256) => classSha256 switch', '    {']
    for digest, (base, mode) in sorted(profiles.items()):
        lines.append(f'        "{digest}" => ({base}, "{mode}"),')
    lines.extend(['        _ => throw new InvalidDataException("This canvas has no verified P8 body-cell source profile.")',
                  '    };', '}', ''])
    output = pathlib.Path('output/mobile-p8-body-stage/P8BodySourceProfile.cs')
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text('\n'.join(lines))


if __name__ == '__main__':
    main()
