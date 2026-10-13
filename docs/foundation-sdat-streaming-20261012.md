# Bounded SDAT browsing and extraction

The Nintendo DS sound archive adapter uses one metadata grammar for caller-owned
bytes and borrowed streams. Physical browsing keeps the same handle for listing
and member reads through the existing archive filesystem. Metadata and member
copies no longer require a complete SDAT or member array.

Physical extraction uses the existing bounded, delete-on-close preparation and
Shared staged output writer. It retires the original handle before publishing,
preserving output aliases and callback-driven source replacement. Borrowed APIs
preserve the caller's cursor and lifetime. SDAT, NDS and CUT share their identical
full-source admission loop; complete admission remains noncancellable.

The adapter retains FAT order, first-owner precedence, optional ASCII names,
unnamed/short-member fallbacks, malformed-input boundaries, root creation,
between-member cancellation, completed callbacks and earlier successful outputs.
Existing commands, options and tests remain unchanged.

Full portable application, test and Windows compilation pass. The focused
cohort and one bounded original Sk8land metadata fixture have 132 passing
cases, 34 new SDAT cases. Existing assertions remain unchanged. The two
portable CUT JSON trimming findings are unchanged; no diagnostic is introduced.
The initial test-only async-read finding has a clean successor. No full soundtrack
decode sweep or native GUI launch was requested.

The exact Shared pin remains `2f7d09ae71113daf61503137d9f6fb747c2c5b64`.
Source-bound evidence is recorded in canonical Shared
`docs/validation/nmt-sdat-streaming-20261012.json`.

Native interaction, remaining codec/buffering adapters, advanced rendering,
quality/licensing and clean-recursive/platform/release acceptance remain open.
This component does not complete the application migration or M1-M6/TB1-TB6.
