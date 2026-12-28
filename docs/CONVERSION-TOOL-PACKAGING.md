# ISO-to-GOD tool packaging assessment

## Current Aurorix implementation

The C# application tree at the UI-refinement baseline contains no ISO2GOD executable, conversion wrapper, or ISO-to-GOD workflow. There is therefore no existing conversion integration to preserve or test in this pass.

## Redistribution review

The `r4dius/Iso2God` repository describes its project as a decompiled version of Iso2God. Its tracked repository tree does not contain a LICENSE or COPYING file. A public release ZIP does not establish redistribution permission. Aurorix must not embed or repackage those binaries unless the rightsholder supplies a clear redistribution grant.

## Alternative implementation

The separate `iliazeus/iso2god-rs` project has a tracked MIT license and publishes a Windows x64 executable. It is a different implementation with its own CLI and behavior, not a drop-in package substitution for the decompiled Windows application. Before integrating it, Aurorix needs an explicit conversion workflow, process/error handling, output compatibility checks, and Windows tests using representative Xbox 360 and Original Xbox images.

This UI-refinement change does not redistribute either project's binaries. No converter dependency or manually configured external path is introduced.
