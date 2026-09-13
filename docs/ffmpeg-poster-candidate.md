# FFmpeg poster candidate

The Video browser's retained thumbnail worker now routes loose SFD, PSS, Bink,
compound Bink, PSMF, TGR and supported SMO sources through shared poster
processing. Existing VID1/STR producers and persistent identities remain intact.
Preview focus, export checks, source leases, search and navigation retain their
existing owners. This is source integration awaiting application acceptance.

NMT keeps suffix interpretation and container admission. Its borrowed-stream
probe reads at most 60 header bytes, checks that stream's length and restores
position. The MPEG path and span entry points share the same parsing body;
PSMF/SMO checks reuse their existing size identities. Legacy CLI routing and its
regression tests retain their behavior, including the original ungated SFD/PSS/
Bink dispatch.

Shared owns the private child-readable input copy, process lifetime, bounded
metadata response and poster decoding. The private input has a 512 MiB
per-request disk limit and uses 64 KiB copy reads. This temporary limit is
separate from the application's accepted 512 MiB persistent thumbnail budget.
The selected video's metadata is limited to 64 KiB of JSON at depth eight.
Durations use exact bounded decimal/exponent parsing; absent values remain
unknown. Source dimensions are admitted before the frame request.

The poster selects the first video stream by its absolute input-stream index.
Its target follows the shared duration-tenth/one-second recipe. Output-side
`-ss` decodes and discards earlier frames, avoiding FFmpeg's warning-only
fallback after a failed demuxer input seek. The argument is explicitly floored
to microseconds and then subject to FFmpeg's frame-time-base quantization. The
clock is the normalized container timeline, including any video delay behind
audio. [FFmpeg documents the input/output distinction](https://ffmpeg.org/ffmpeg.html#Main-options).

Automatic display transforms and sample-aspect normalization run in FFmpeg.
The scale profile uses nearest sampling, bounded dimensions and square output
pixels. Its `reset_sar` capability is required; unsupported tool versions fail
the request. One PAM response carries its actual output dimensions and straight
RGBA pixels. The parser requires a bounded header, the exact RGBA profile and
one complete payload, rejecting truncation and extra images. Actual rotated,
anamorphic, delayed-video and frame-selection fixtures remain required.
[Scale behavior](https://ffmpeg.org/ffmpeg-filters.html#scale) and
[probe stream selection](https://ffmpeg.org/ffprobe.html#Main-options) are
documented by FFmpeg.

PATH-discovered executable names, shims and version strings do not establish
the identity of a decoder and its loaded dependencies. These new posters use
the existing bounded memory cache. Persistent FFmpeg poster reuse remains open
until the decoding implementation can be identified and invalidated correctly.
No cache hit from an unidentified external decoder is promoted into this path.

The existing application conversion commands, JSON fields, defaults and native
player remain unchanged. Current Shared/NMT tests, real codec output, application
interaction, cancellation during decoding and distributed payload checks must
pass before this candidate counts as verified browser adoption. Native decoder
allocations remain an external cost; bounded captured output is not a bound on
the entire child process's memory.
