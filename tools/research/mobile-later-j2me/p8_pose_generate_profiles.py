"""Generate exact class-hash routing from independently audited P8 sources."""
import json
import pathlib

audit = json.loads(pathlib.Path('output/mobile-p8-pose-source-audit.json').read_text())
rows = {}
for row in audit['variants']:
    value = (row['routes']['-8']['resourceId'] + 8, row['frameBytes'], row['angleBitWidth'],
             row['evaluatorSha256'], row['timingMotionControllerSha256'])
    previous = rows.setdefault(row['classSha256'], value)
    assert previous == value
assert len(rows) == 46
lines = ['namespace NeversoftMultitool.Core.Formats.Mobile;', '',
         '// Exact class hashes and helper bodies verified by p8_pose_source_audit.py.',
         'internal static class P8PoseSourceProfile', '{',
         '    internal static P8PoseProfile Find(string classSha256) => classSha256 switch', '    {']
for source, (base, stride, bits, evaluator, controller) in sorted(rows.items()):
    lines.append(f'        "{source}" => new(classSha256, {base}, {stride}, {bits}, "{evaluator}", "{controller}"),')
lines += ['        _ => throw new InvalidDataException("Unknown P8 pose source profile.")', '    };', '}', '',
          'public sealed record P8PoseProfile(string ClassSha256, int ResourceBase, int FrameBytes, int AngleBitWidth,',
          '    string EvaluatorSha256, string TimingMotionControllerSha256);', '']
pathlib.Path('output/mobile-p8-pose-stage/P8PoseSourceProfile.cs').write_text('\n'.join(lines))
