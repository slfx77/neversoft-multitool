# THPS3 level tasks that select dynamic map copies

The original task selector binds all 20 literal map-copy records and the
separate mutable copy producer to their level IDs. This is a conservative
source call graph: it follows both conditional branches and explicitly selected
spawned tasks. It does not execute the scheduler, establish natural branch
reachability, or close every graphics/task producer in the cartridge.

```powershell
python -B tools/research/gbc/thps3_map_task_bindings.py --output TestOutput/gbc-thps3-map-task-bindings-new
```

The current report is
`TestOutput/gbc-thps3-map-task-bindings-02/bindings.json`: **472,165 bytes**,
SHA-256 `a7da4990a0cdad6db88755cd44cac157dc6af122b637fc956b53b121bee96926`.
It retains each decoded instruction's exact ROM range/hash, external call
edges, table pointers, literal argument chains and all 24 raw CALL/JP34DA
occurrences. Every one of those 24 sites has a task binding. Raw occurrences
are reconciled against source flow; their absence elsewhere does not exclude
indirect callers. The original ROM hash and modification time remain unchanged.

## Task selection

Fixed `2B59` passes B=2 and table `2C16` to `2BB8`. The second call at `2B75`
passes B=3 and table `2C31`, conditional on `D4B7 != 0`. The helper indexes
`DB47 * 3`, reads a bank byte into C and an address into HL, returns on the
all-zero triple, and otherwise jumps to `1468`.

The allocator scans 16 task records of stride `58` hex, writes the supplied
code bank and saves the entry address. B is retained as a raw task parameter;
this audit does not name its meaning. The table has nine rows, using the
separately proven level selector domain. Both roots are null for levels 5, 6
and 8. Every non-null root selects bank 3.

| Global level | Primary entry | Conditional secondary entry | Map-copy ownership from these roots |
|---:|---|---|---|
| 0 | `4630` | `45AA` | Six records `46E0/46F4/4708/471C/4730/4744` |
| 1 | `40B0` | `4112` | One record `4108` |
| 2 | `41AC` | `4265` | Spawned `4222`, mutable descriptor `C9D2..C9DB` |
| 3 | `4486` | `441F` | Five records `4534/4548/455C/4570/4584` |
| 4 | `42CB` | `43C5` | Four records `436D/4381/4395/43A9` |
| 7 | `47C8` | `475B` | Four records `489A/48A4/48AE/48B8` |

These bindings identify the source level for the copier's descriptor. They
do not establish that a trigger is satisfied or that its task allocation
succeeds in any particular restored game state. Fixed helper calls remain
external boundaries; no zero-unresolved count is presented as full scheduler
or presentation closure.

## Mutable level-2 descriptor

The primary level-2 task reaches `420E`, whose literal argument sequence
selects HL=`4222`, C=3, B=7 for `CALL 1468`. The spawned task initializes
`C9D2=1`, `C9D3=16`, A=`35` hex, BC=`0340`, DE=`0320`. Its loop constructs
source X/Y from BC/DE, destination X from BC and destination Y by decrementing
the high byte of DE. It calls `34DA` at `424E`, yields through `141A`, then
subtracts 16 from BC and decrements its 53-iteration counter.

Thus the descriptors have source Y=800, destination Y=544 and X values
832, 816, …, 0, each copying one column of 16 metatiles. Resuming after the
yield is an explicit scheduling boundary; original copier execution can
verify each operation without pretending to execute the complete task.

The earlier `-01` report intentionally stopped at the allocator and therefore
left `424E` unbound. It remains unchanged as historical evidence. The current
report follows only literal allocator argument chains to add spawned roots.
Independent review checked all four chains; a subsequent `-03` run adds explicit
instruction-boundary assertions and produces the byte-identical report/hash.
Copier state, wrapped offsets and ordered overlap behavior are a separate
original-instruction proof; no production implementation is claimed here.
