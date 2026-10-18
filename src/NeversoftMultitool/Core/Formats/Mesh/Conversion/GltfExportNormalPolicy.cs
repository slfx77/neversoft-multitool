// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Selects the established normal treatment independently of the graph builder that emitted the mesh.</summary>
internal enum GltfExportNormalPolicy
{
    /// <summary>The compatibility MeshBuilder welded complete vertices; apply its existing per-primitive GLB smoother.</summary>
    Compatibility,
    /// <summary>The ordinary DDM graph retains source indices; apply the existing material-local source votes afterward.</summary>
    DdmVotes,
    /// <summary>DFF preparation already reproduced welded full-vertex/material-group votes, or retained authored normals.</summary>
    PreparedDff
}
