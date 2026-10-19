# VAG file conversion: bounded source adoption

The existing public `VagDecoder.ConvertToWav(inputPath, outputDir, rate)` now
opens its original file through `FileSystemAssetSource` and delegates to the
existing complete-source converter. It removes the encoded `ReadAllBytes` array;
codec selection, sample counting, PCM conversion and transactional WAV writing
reuse the existing implementation. Public decoded-byte APIs remain available.

The complete source is drained before decoding, within the existing
`Array.MaxLength` admission. Read failures after an early SPU end marker therefore
remain observable. A retained seekable range is reread for conversion: this is not
an immutable snapshot. External mutation, later read failures and the longer
`FileShare.Read` handle lifetime are explicit differences from the old buffered
facade. Invalid-path and oversize diagnostic text may also differ.

Output that aliases the source is deliberately rejected to protect original
encoded bytes. Ordinary read/format/output failures keep the result contract;
marked process, input or snapshot retirement propagates with its retry owner
rather than being hidden in an ordinary failure result.

Nine additive physical-file cases cover VAGp/raw/stereo/KVAG rates, dotted output
stems, original bytes, missing input, source aliasing and destination conflicts.
Success and applicable failure cases require exclusive reopening of the original
input after return. Prior independent PCM expectations and test bodies remain.
These cases are prepared, **unexecuted**. Full builds, affected test execution,
source/payload correspondence and applicable GUI/CLI acceptance remain open.

The scoped callable review is
[`vag-file-streaming-20261019.json`](complexity/vag-file-streaming-20261019.json).
Historical prepared-byte callable reviews remain tied to their recorded source.
No Shared runtime or consumer pin changes are needed for this adoption.
