# SafeDisc compatibility entry points

The implementation and dependencies now live in
[CorpusTool/tools/safedisc](../../../CorpusTool/tools/safedisc/README.md).
This directory contains import/command-line shims so existing research commands
continue to work when both repositories are siblings. Set `CORPUSTOOL_ROOT` to
the CorpusTool checkout if it lives elsewhere. Relative command-line input and
output paths retain their usual meaning (the current working directory).

Install dependencies from the shared checkout:

```powershell
python -m pip install -r ../CorpusTool/tools/safedisc/requirements.txt
```

The two historical proof scripts now accept `--work-dir` and `--oracle`; pass
`TestOutput/THUG2_decrypted_end_to_end_v2.safedisc-work` explicitly to replay
retained evidence in this repository. Their default evidence/output root is
CorpusTool's `TestOutput/`. No game data or runtime evidence was moved.

See the [THUG2 handoff](../../../CorpusTool/docs/protection/thug2-safedisc-handoff.md)
and [protection workflows](../../../CorpusTool/docs/protection/README.md).
