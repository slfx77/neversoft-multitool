# Shared media process candidate

Shared source: `d73979f137ab32e1fa69480dd7de1383dec49b41`.
Consumer baseline: `c86fbe08a0ff0ea9e5a5a09ea10e389577e2ac96`.

The audio conversion entry point now delegates process ownership to
`Slfx77.Multitool.Media.Processes.MediaProcessRunner` through the recorded Shared
submodule. `AudioProcessRunner` remains a compatibility adapter for existing
callers. It retains the cancellation-first validation order, stderr-only pipe
profile, argument names, audio diagnostic wording, completion grace and
`AudioProcessResult` fields.

The shared runner drains stderr with the existing bounded prefix/suffix policy.
An optional binary stdout profile accepts an explicit byte limit up to 64 MiB;
overflow fails instead of returning truncated data. A quiet process has no
overall encoding deadline. Output EOF or parent exit starts completion grace,
and a failure in either pipe remains observable during that grace. Cleanup
targets only the exact owned live process tree and closes its own pipe readers.
It does not rediscover descendants after their parent has exited.

`StrictFfmpegAudioConverter`, its format callers, output validation and
publication, existing tests, CLI commands and options are unchanged. The shared
implementation retains the extracted code's MIT license and source notice.

This implements a reusable process component and integrates its stderr-only
profile in NMT. The new Shared tests contain 27 cases, including synthetic
child-process checks for the bounded binary profile.
Current compiled tests, GUI behavior and published payload correspondence remain
unverified until the complete committed consumer passes coordinated validation.
Historical audio test results do not validate this new dependency pin.

This change does not complete FFmpeg-backed video posters. Those adapters still
require explicit child-readable input ownership, selected-stream metadata and
stable decoder identity before persistent cache reuse. Redirected stdin is not
supported by this initial shared runner. Existing VID1/STR poster acceptance and
the broader browser, native viewer, dialogue and release requirements remain open.
