// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Browse;

/// <summary>
///     A name rule the application adds to the classifier, for rules whose code lives outside Core (the texture rule
///     in step 2; audio and video name rules in steps 8 and 9). It must read no file and be safe on any thread.
/// </summary>
/// <param name="fileName">The file name without folders.</param>
/// <returns>The media the rule claims for the name, or None.</returns>
internal delegate BrowseMedia BrowseNameRule(string fileName);
