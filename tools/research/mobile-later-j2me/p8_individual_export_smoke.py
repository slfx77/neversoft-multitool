"""Export/verify all eleven individual-image P8 JARs using our compiled CLI.

Usage: python p8_individual_export_smoke.py --dll PATH_TO_TOOL_DLL
Writes only TestOutput/mobile-p8-individual-* and output/* smoke reports.
The game bytecode is never executed. The only executable is the supplied tool
DLL via dotnet, followed by the independent source-data reference script.
"""
import argparse
import json
import pathlib
import subprocess
import sys
import time
from p8_scene_reference import reference


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--dll', required=True)
    args = parser.parse_args()
    rows = [row for row in json.loads(pathlib.Path('output/mobile-p8-remaining-layout-census.json').read_text())['variants']
            if row['profile'] == 'individual-cached-slope']
    assert len(rows) == 11 and pathlib.Path(args.dll).is_file()
    results = []

    def export(row, target, extra):
        begin = time.monotonic()
        cli = subprocess.run(['dotnet', args.dll, 'p8-scene', row['path'], '-o', target, *extra], capture_output=True, text=True)
        assert cli.returncode == 0, (row['package'], cli.stdout, cli.stderr)
        elapsed = round(time.monotonic() - begin, 3)
        verify = subprocess.run([sys.executable, 'tools/research/mobile-later-j2me/p8_scene_render_reference.py',
            row['path'], target, str(row['width']), str(row['height']), str(row['projection'])], capture_output=True, text=True)
        assert verify.returncode == 0, (row['package'], verify.stdout, verify.stderr)
        checked = json.loads(verify.stdout)
        assert all(item['differingTriangleEdgePixels'] == 0 for item in checked['results'])
        return dict(package=row['package'], output=target, seconds=elapsed, arguments=extra,
                    cliExit=cli.returncode, referenceExit=verify.returncode, reference=checked)

    for row in rows:
        target = 'TestOutput/mobile-p8-individual-' + row['package'][:12] + '-scenes'
        result = export(row, target, [])
        assert result['reference']['levels'] == 5 and result['reference']['logicalImagesVerified'] == 30
        assert result['reference']['generatedImagesVerified'] == 3
        results.append(result)
        pathlib.Path('output/mobile-p8-individual-scene-smoke.json').write_text(json.dumps(results, indent=2))
        pathlib.Path('output/mobile-p8-individual-' + row['package'][:12] + '-reference.json').write_text(json.dumps(result['reference'], indent=2))
        print(row['package'][:12], result['seconds'], 'five scenes and all individual/generated images match exactly', flush=True)

    crops = []
    for cell in (12, 16, 22):
        row = next(row for row in rows if row['slopeCell'] == cell)
        scene = reference(row['path'])
        definitions = {(item['layer'], item['id']): item for item in scene['objectTypes']}
        placement = next(item for item in scene['levels'][0]['placements'] if definitions[item['layer'], item['typeId']]['flags'] & 2)
        scale = scene['scales'][placement['layer'] + 1]
        # A native sampling window across an authored slope, retaining the
        # camera-zero world origin and procedural tile phase.
        x = row['width'] // 2 + placement['x'] * 256 // (row['projection'] * scale['x'] >> 8)
        y = row['height'] // 2 + placement['y'] * 256 // (row['projection'] * scale['y'] >> 8) - 8
        extra = ['--level', '0', '--x', str(x), '--y', str(y), '--width', str(row['width']), '--height', str(row['height'])]
        target = 'TestOutput/mobile-p8-individual-cell-' + str(cell) + '-native-slope'
        result = export(row, target, extra)
        assert result['reference']['levels'] == 1 and result['reference']['images'] == 7
        crops.append(result)
        pathlib.Path('output/mobile-p8-individual-native-slopes.json').write_text(json.dumps(crops, indent=2))
        print('cell', cell, 'native slope crop matches exactly', flush=True)


if __name__ == '__main__': main()
