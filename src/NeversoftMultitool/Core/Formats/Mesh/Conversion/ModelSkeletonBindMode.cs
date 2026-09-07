namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The authored relationship between skin vertices and skeleton bind transforms.</summary>
public enum ModelSkeletonBindMode
{
    /// <summary>Keep the existing authored-bind interpretation for ordinary skeletons.</summary>
    Standard,

    /// <summary>
    ///     Each vertex is in one joint's local coordinates, with one weight of exactly one.
    ///     Joints are flat, inverse binds and placement transforms are identity, and the
    ///     authored joint TRS acts directly on vertices, including any zero scales.
    /// </summary>
    FlatJointLocalIdentityInverseBind
}
