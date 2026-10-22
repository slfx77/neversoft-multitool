# Combined NMT diagnostic fixes

The first combined runtime build (`99a609d6`, Full315warnings/0errors) exposed S4136 for NDS overload adjacency and CA1068 for private XA token position. Moving the unchanged private NDS block and reordering XA's private signature/two forwarding calls fixes these without changing decoder bodies, output policy, token values, CLI fields or format support. Reversing only the declared edits reconstructs both exact prior sources, including original line endings.

The independent Tests build completed Full648warnings/0errors, then the source guard stopped normally before Windows. Four new test findings prevent retaining that assembly: CA1859 uses an exact private array parameter/Length for JAMDAT, CA1861 shares the same immutable XA filename expectation, and two S6966 findings now await tiny output reads with the original test token. Assertions, fixtures and478case/234method selection are unchanged.

The [source review addendum](complexity/physical-audio-diagnostic-fixes-20261021.json) binds these five current files to the earlier source-specific callable/cost reviews. It also reviews the constant-size expected-array initializer. These source repairs do not clear analyzer gates until fresh affected builds run. Original99a609d6 controls/results remain immutable; both compiler exits were normal, logs drained and no process was killed.

The continuation must rebuild runtime and Tests because both have actual repaired findings, then build Windows for the first time and execute the same focused tests. No old compilation is relabeled as current qualification. Native/GUI/platform/release gates remain separate.
