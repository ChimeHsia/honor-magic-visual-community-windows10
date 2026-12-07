# Self-drawn glass demonstration

After building the x64 WPF project, run from the checkout:

```powershell
dotnet src/MagicCommunity/bin/Release/net10.0-windows/MagicCommunity.dll --glass-demo --root .
```

Only this explicit dispatch creates the demo. It shows one borderless, centered,
900×600 physical-pixel HWND, cycles through the three states and closes. It does
not construct the production controller, write preferences or enable platform capabilities.
The existing effects implementations are reused without modification.

`artifacts/glass-demo/<timestamp-guid>/` contains:

- `00-background.png`: actual captured screen area or registry wallpaper crop.
- `01-before.png`: square opaque window.
- `02-rounded.png`: the same opaque content with `RoundedCornerRegion`.
- `03-glass.png`: rounded window with the self-drawn material and a 1px light edge.
- `04-compare.png`: before/glass exports side by side, at original resolution.
- `report.json`: selected capture source, failure reason if applicable, physical
  rectangle/DPI, region readback results and frame timings.

The screenshots use `RenderTargetBitmap` on the **shown window's WPF viewport**.
Each export includes 28 physical pixels of the captured surroundings to expose the
corner shape. The comparison assembles those actual exports; it does not substitute
a separate picture of the interface. WPF uses the same rounded content clip so the
export preserves the shape even though `RenderTargetBitmap` does not capture HRGNs.
Native region application additionally verifies `GetWindowRgn`/`EqualRgn`.

The public GDI path reads a screen DC with `BitBlt` before the window is visible.
Failure or at least 99.5% near-black pixels triggers the registry wallpaper path
(`HKCU\Control Panel\Desktop\WallPaper`). The latter respects fill, fit, stretch,
center, tile and span positioning. It cannot reproduce desktop icons, other windows,
dynamic wallpaper or per-monitor wallpaper overrides. An almost-black real desktop
may also trigger this heuristic. Missing wallpaper fails explicitly; there is no
placeholder image.

The material uses WIC 1/8 downsampling, three separable box passes, upsampling,
a 38% midnight tint and deterministic ±2-channel grain. No graphics package, private
accent API or system backdrop is used. `SelfDrawnGlass.Render` returns a frozen bitmap.

Timings include bitmap generation and pixel material processing, excluding background
capture, controls and PNG encoding. The report records the first frame separately
from nine subsequent full frame samples. Cache the result rather than reblur on paint.
For refreshes exceeding 8ms, cache a blurred wallpaper per monitor/DPI/wallpaper and
crop it, or increase reduction from 8 to 16 (the full-size tint/grain cost remains).
Capture and decoding can also dominate startup and are measured separately.

This is a static self-drawn visual demo, not system material or a production effect.
It deliberately does not refresh during dragging: the photograph will stop matching
the desktop after a move. Native HRGN edges are binary; slight one-pixel stepping can
remain even with the antialiased WPF clip and inset highlight. Broad light wallpaper
areas can look gray under the dark tint, and fine wallpaper detail is intentionally lost.
