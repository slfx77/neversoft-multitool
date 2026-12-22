# Neversoft Multitool: Windows distribution notice

This notice describes the components in the Windows application delivery. It
adds no license restrictions and does not replace any component's own terms.
It is not a license for game data, user-supplied media or separately installed
tools, and is not a notice for a Linux delivery without these Windows components.

## Application and imported code

[LICENSE.md](LICENSE.md) supplies the 0BSD grant for the reviewed owned
application and Shared code. Imported implementations and dependencies retain
their own grants, conditions, copyrights and exceptions. Preserve the
[application component notices](THIRD-PARTY-NOTICES.md), exact texts in
[LICENSES/nuget/](LICENSES/nuget/) and the delivered [Shared notices](notices/)
when redistributing their corresponding components.

The FFmpeg-derived MDEC inverse transform is compiled into this executable.
Its [LGPL-2.1-or-later text](LICENSES/LGPL-2.1-or-later.txt), preserved attribution,
exact matching modified source and application rebuild instructions are required
for the selected binary delivery. Replacing an external FFmpeg executable does
not replace this code. The application notice identifies the adapted routines,
known provenance limits and rebuild guide. The Magick companion below does not
supply this separate application-source obligation. Preserve the delivered
[Pfim notice](LICENSES/nuget/pfim/0.11.2/NOTICE.txt) as well.

## Microsoft Windows components

The delivered [Windows App SDK 2.4.0 agreement](LICENSES/nuget/microsoft.windowsappsdk/2.4.0/license.txt)
and [Windows ML 2.1.74 agreement](LICENSES/nuget/microsoft.windows.ai.machinelearning/2.1.74/license.txt)
apply to their respective components, not to the application's owned 0BSD code.
Preserve their original notices and the Windows ML
[third-party notices](LICENSES/nuget/microsoft.windows.ai.machinelearning/2.1.74/ThirdPartyNotices.txt).
The ML [source directions](LICENSES/nuget/microsoft.windows.ai.machinelearning/2.1.74/SOURCE.md)
identify the supplier-declared ONNX Runtime/Eigen source, patches and source-request
fallback. They do not assert reproduction of Microsoft's binary.

The delivery also carries Microsoft's Direct3D 12 runtime, the unmodified
`D3D12/D3D12Core.dll` of the `Microsoft.Direct3D.D3D12` 1.621.0 package, for the
native 3D views. Its [Microsoft DirectX agreement](D3D12/LICENSE.txt) lies beside
it and applies to that file alone, and only on Windows. Preserve it.

External distribution must satisfy section 3 of the applicable Microsoft
agreements, including significant application functionality, agreement by
distributors and external end users to appropriately protective terms, the
distributor's indemnity obligation and the distribution restrictions. This notice
does not establish that recipient agreement or state that external distribution
has been approved. Preserve the agreements' third-party/open-source exceptions,
including the applicable exception for modification and reverse engineering.
Do not extend Microsoft component restrictions to independently licensed code.

## Native image source and relink materials

The Magick.NET-Q16-AnyCPU 15.0.0 native image component has separately licensed
constituents. Preserve its [original notice](notices/Magick.NET/Notice.txt). A delivery
containing it must supply [IMAGE-NATIVE-SOURCE.md](IMAGE-NATIVE-SOURCE.md) beside
the executable. That delivery-specific sidecar must identify the exact binary
and provide working recipient access to the matching source/relink companion:
`image-native-relink.md`, `inventory-provenance.json`, the selected source and
configuration archives, build/relink inputs, instructions and original notices.
A developer checkout, package cache path or general upstream link is not that
access. This notice alone does not supply or qualify the companion.

Retain the covered components' source, modification, relinking and debugging
rights under their actual LGPL/MPL terms, and any installation information
required for the selected delivery. Keep the companion accessible as those terms
require. Its manifest must match the delivered stock native file; diagnostic
marker builds are not application payloads. If the sidecar, required material or
recipient agreement is missing, the external distribution preparation is
incomplete; the presence of this notice does not resolve those obligations.
