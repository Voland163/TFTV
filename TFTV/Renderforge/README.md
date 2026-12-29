# Renderforge inside TFTV

Parts of [Renderforge](https://github.com/UberMorgott/PhoenixPoint-Mod-Renderforge) by Morgott, (c) 2026, used under
CC BY-NC 4.0 (see LICENSE). Taken: the performance fixes, the save list cache, the picture quality settings,
pixel-perfect UI, the frame rate limit and the resolution list. Left out: upscaling, frame generation, the DirectX 12
switch and every picture filter, because they need Renderforge's native library.

- `Upstream/`: Renderforge's own code, brought in by `import_renderforge.py` with only the namespace changed. Don't edit it by hand:
  the next import overwrites it.
- the other files: what joins it to TFTV (settings, switching on and off, patching).

When the Renderforge mod itself is enabled, all of this stays off and the mod does the work.
