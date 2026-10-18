# AT3 legacy source input and texture status language

Source-based AT3 conversion now reads non-ATRAC3+ RIFF metadata through the
existing bounded header discriminator and stream layout reader instead of
allocating the complete encoded carrier. The staged extent remains available
for metadata beyond the old physical probe prefix, preserving clamped lengths,
authored sample rate and channels, original input admission, and decoder/output
policy. The established ATRAC3+ branch, physical-path and prepared-byte overloads,
codec selection, CLI contracts, and output naming remain unchanged.

Metadata scanning uses constant working space. Existing source capture can
still use temporary disk proportional to encoded input; decoder and output costs
remain separate. The borrowed source and its cursor retain their existing owner,
closure-before-decoding boundary, cancellation, and retirement behavior. This
change does not claim constant total conversion memory or remove every remaining
encoded-payload fallback.

Texture list statuses, thumbnail badges, and metadata tooltips now use the
existing live language catalog. Rows created before language initialization also
receive that catalog. Language changes retain original rows, artwork, export
checks, and preview ownership without starting another decode or replacing the
source. The original parent status text remains available to existing diagnostic
callers; palette labels retain their original meaning.

The final normal Release/Full portable/test and Windows application builds passed
with 934 and 293 warnings respectively, zero errors, and no diagnostics in the
changed files. All 36 affected AT3 cases passed, including 11 new cases and zero
skips. They cover legacy metadata beyond the prefix, repeated format chunks,
seekable and forward inputs, allocation independent of carrier size, malformed
input, original read failures, and cancellation with borrowed-source retention.
Seven actual source/PE/PDB occurrences and test deployment match the qualified
source. These results do not clear existing repository-wide diagnostic debt.

The application base was `880b35d2a56eee38cebf89674cb6a7c84838cb42`, retaining exact
Shared `9dc5490df1f82923ed7563bda6a2322c495c5a4c`. Canonical evidence is in
`Multitool.Shared/TestOutput/nmt-at3-legacy-source-20261017/result.json` and
`source-correspondence.json`. No GUI was opened for this batch. Interactive live
language, loaded preview/check retention, source replacement, real-codec and
archive behavior, listening, Linux/macOS execution, publishes, and final
migration/release acceptance remain open. The complete M1-M6/TB1-TB6 program
remains active.
