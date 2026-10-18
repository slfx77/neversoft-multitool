# Loose Bink audio preview source routing

Loose DEE and SMO audition now uses the existing source operation and bounded
physical decoder instead of first allocating the complete encoded payload.
A bounded file open/read retains initial missing, inaccessible and unreadable
input failures. Physical AT3 retains its complete RIFF preparation; archive
routing, prepared-payload priority, codec admission and the CLI are unchanged.

The normal Release/Full isolated single-node Windows build passes with 293 warnings
and zero errors. No diagnostic targets the changed source. The actual source,
assembly and portable PDB match. The retained pre-fix producer rejects the targeted
public-caller check; the rebuilt producer passes all six DEE/SMO malformed,
missing and pre-canceled checks without opening a window. These check no complete
payload/source-cursor access, exact cancellation tokens, empty request-directory
behavior, no WAV publication and borrowed source ownership. The exact Shared pin
remains `9dc5490df1f82923ed7563bda6a2322c495c5a4c`.

Valid codec output, rates/channels, listening, archives, complete GUI/platform and
release acceptance remain open. The initial access preflight does not establish
all late I/O failures or an immutable physical-file snapshot. No peak-memory or
valid-decoder performance measurement is inferred from the rejection checks.

Evidence is retained in canonical Shared under
`TestOutput/nmt-dee-loose-preview-20261017` and the corresponding validation receipt.
