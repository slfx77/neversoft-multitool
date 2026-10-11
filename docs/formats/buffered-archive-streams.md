# Buffered archive entry streams

`BufferArchiveFileSystem.OpenRead` captures raw entries through Shared's
`SeekableInputSnapshot` and the existing `SnapshotArchiveEntryStream` adapter.
It uses a fixed 64 KiB copy buffer instead of cloning the complete stored entry
into a managed array. The returned stream owns its private delete-on-close file.

Opening still uses the exact table occurrence and existing PAK/PAB precedence.
ZIP/DTRZ STORE entries retain their stored extent, which can differ from the
declared decoded size. Completed streams preserve their captured bytes after
parent-array mutation and have independent read and seek positions. Their
concrete type changes from `MemoryStream`; the public return type remains
`Stream`, with read-only, integer-position and beyond-EOF seek behavior.

The caller retains its archive/source lease. Cancellation during opening prevents
admission; later reads use their own cancellation tokens. Failed snapshot cleanup
preserves the opening error and Shared's existing cleanup and retirement markers.
Consumers must drain reads before disposing the cursor or retained prerequisites.

Temporary disk usage is proportional to the stored entry. Opening now performs
copying, hashing and file I/O, and can report temporary-storage failures. This
does not stream whole nested containers, change their weak-reference reload
policy, remove required decoded-container/index memory, or change `ReadEntry`.
Compressed PRE/PKR/ZIP/DTRZ adapters and other array-based decoders remain.

The bounded allocation comparison measures opening one already resident 8 MiB
synthetic entry, then verifies both complete outputs with a fixed buffer. Its
numbers describe that run, excluding carrier allocation, verification, disposal,
filesystem cache and unrelated process memory. It asserts byte correctness;
allocation and timing observations are not performance thresholds.
