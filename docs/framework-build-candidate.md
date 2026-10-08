# Framework selection and locked restore

This build-wrapper adoption preserves application source, targets, commands and
the committed complete lock files from `282f430a`. Shared
`800e8da4ef26c57edfc54019dca57cf04b2c6d3d` fixes `-Framework` by forwarding
only `TargetFramework`. The SDK can then restore the complete declared graph
before compiling the selected framework. The prior plural override caused
NU1004 by narrowing the graph against the existing dual-target application lock.

Explicit `-Action restore -Framework ...` is now rejected before admission.
Use `-Action restore` for the complete declared graph. The test project already
declares `net10.0` and needs no framework override. Keep locked restore enabled;
this change does not regenerate or relax dependency locks.

Three focused Shared tests passed using a fake SDK and synthetic admission.
Actual consumer restore/build, the current poster tests, GUI checks and publish
validation remain pending. Compiler ownership, isolated defaults, two build
slots, abandoned-owner recovery and the 4 GiB memory gate are unchanged.
