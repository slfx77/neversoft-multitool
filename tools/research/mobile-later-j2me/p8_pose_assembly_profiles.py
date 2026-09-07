"""Generate exact, source-audited assembly routing into the staging directory."""
import json
import pathlib
from p8_body_generate_profiles import MODES


def main():
    load = lambda name: json.loads(pathlib.Path('output/' + name + '.json').read_text())['variants']
    corpus = {row['package']: row for row in load('mobile-p8-body-cell-census')}
    canvas = {row['package']: row for row in load('mobile-p8-canvas-audit')}
    body = {row['package']: row for row in load('mobile-p8-body-source-audit')}
    trig = {row['package']: row for row in load('mobile-p8-pose-trig-audit')}
    profiles = {}
    for row in load('mobile-p8-pose-body-source-audit'):
        package = row['package']; p = row['projection']; b = body[package]
        # The source methods are named d/e in the compact family and e/f in
        # the expanded family. Sorted method order is sin then cos in both.
        helpers = trig[package]['helpers']; assert len(helpers) == 2
        value = (corpus[package]['base'], canvas[package]['width'], canvas[package]['height'],
                 p['numerator'], p['centerSource'], MODES[b['cropAndStrideSha256']],
                 row['componentDrawSha256'], row['frontSelectionSha256'], b['cropAndStrideSha256'],
                 b['drawSha256'], helpers[0]['sourceSha256'], helpers[1]['sourceSha256'])
        assert profiles.setdefault(row['classSha256'], value) == value
    assert len(profiles) == 46
    lines = ['namespace NeversoftMultitool.Core.Formats.Mobile;', '',
             '// Exact original class gates; source proof is retained by the P8 pose/body audits.',
             'internal static class P8PoseAssemblySourceProfile', '{',
             '    internal static P8PoseAssemblyProfile Find(string classSha256) => classSha256 switch', '    {']
    for digest, values in sorted(profiles.items()):
        args = ', '.join(json.dumps(value) if isinstance(value, str) else str(value) for value in values)
        lines.append(f'        "{digest}" => new(classSha256, {args}),')
    lines += ['        _ => throw new InvalidDataException("This canvas has no verified P8 pose assembly source profile.")',
              '    };', '}', '',
              'public sealed record P8PoseAssemblyProfile(string ClassSha256, int ResourceBase, int ViewportWidth, int ViewportHeight,',
              '    int ProjectionNumerator, string CenterSource, string CacheMode, string ComponentDrawSha256,',
              '    string FrontSelectionSha256, string CacheBuilderSha256, string CacheDrawSha256, string SinSha256, string CosSha256);', '']
    output = pathlib.Path('output/mobile-p8-assembly-stage/P8PoseAssemblySourceProfile.cs')
    output.parent.mkdir(parents=True, exist_ok=True); output.write_text('\n'.join(lines))


if __name__ == '__main__': main()
