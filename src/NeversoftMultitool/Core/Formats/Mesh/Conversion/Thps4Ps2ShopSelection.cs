// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal sealed record Thps4Ps2ShopSelection(Thps4Ps2ShopCatalog Catalog, Thps4Ps2ShopCatalog.Entry Entry);
