# ORBIT P0-06 — Shared Capsule Visual & Motion Specification

**Authoritative Visual Source:** `assets/UI.webp` (copied immutably to `experiments/P0-06/reference/UI.webp`)
**Applies Identically To:**
- **Candidate A:** `experiments/P0-06/orbit-tauri-poc/` (Tauri 2 + React + TypeScript + HTML5 2D Canvas)
- **Candidate B:** `experiments/P0-06/orbit-wpf-poc/` (Native WPF on .NET 10 + `DrawingContext`)

---

## 1. Reference Image Verification & Document Conflict Note

| Property | Verified Value |
|---|---|
| Source path | `assets/UI.webp` / `experiments/P0-06/reference/UI.webp` |
| SHA-256 | `2a7642b92e84db95e439059c2902a749d8bdaba5b3edb1bb0fde08b7fa15b20d` |
| Pixel dimensions | `2048 × 1228` (`Bgr24`, 72 DPI metadata) |
| Measured capsule bounding box in image | `left = 108`, `top = 280`, `right = 1940`, `bottom = 840` (`1833 × 561` px, aspect `3.2674 : 1`) |
| Logical capsule dimensions | **`360 × 110` logical px** (aspect `3.2727 : 1`, scale `0.1964` logical px / image px) |
| Transparent host window dimensions | **`420 × 170` logical px** (`30 px` margin on all four sides for drop shadow, ambient glow, `-12 px` show travel, `±3 px` error shake, and hover/focus secondary controls) |

> **Document Conflict Recorded (for `RESULT.md`, do not edit `docs/`):** `docs/FINAL_UX_AND_VOICE_DESIGN.md` §1 states `360 × 72 logical px maximum`, whereas `assets/UI.webp` has a `3.27 : 1` aspect ratio requiring **`360 × 110` logical px** to preserve circular orb, switch, and house geometry without distortion. Per P0-06 §7, both prototypes use **`360 × 110` logical px** inside an identical **`420 × 170` logical px** window.

---

## 2. Coordinate System & Measured Geometry

All capsule-local coordinates `(x, y)` are measured in **logical px (DIPs at 96 DPI)** from the outer capsule's top-left `(0, 0)`. Inside the `420 × 170` host window, capsule `(0, 0)` sits at window `(30, 30)`.

| Element | Capsule `(x, y)` | Size `(w × h)` | Radius / Center | Specification |
|---|---|---|---|---|
| **Host Window** | `(-30, -30)` | `420.0 × 170.0` | — | Frameless, transparent, always-on-top, non-taskbar/clean overlay host |
| **Outer Capsule** | `(0.0, 0.0)` | `360.0 × 110.0` | `R = 55.0` (full pill) | Frosted glass surface + `1.0 px` directional light hairline border + soft ambient drop shadow |
| **Dark Core** | `(96.3, 14.1)` | `167.5 × 82.2` | `R = 41.1` (full pill) | Deep plum gradient pill centered horizontally (`96.3 + 167.5/2 = 180.05`), slightly below mid-y (`14.1 + 82.2/2 = 55.2`) |
| **Orb Chrome Ring** | `(105.9, 24.3)` | `62.0 × 62.0` | Center `(136.9, 55.3)`, `r = 31.0` | Multi-band metallic bezel (`2.55 px` visible rim around `Ø 56.9` sphere) in the **left** half of the dark core |
| **Orb Living Sphere** | `(108.45, 26.85)` | `56.9 × 56.9` | Center `(136.9, 55.3)`, `r = 28.45` | Iridescent warm-top / cool-bottom sphere divided by animated 11-point liquid wave + fixed top-half glass gloss ellipse |
| **Waveform (7 Bars)** | Centers `x`: `186.1, 194.1, 202.3, 210.4, 218.4, 226.6, 234.5` | Width `2.5` each | Center `y = 55.2`, cap `r = 1.25` | Rest heights `H = [5.3, 13.1, 26.1, 36.3, 14.5, 29.2, 14.5]`; grow symmetrically up/down from `y = 55.2` (height change, never scale transform) |
| **House Icon (Left)** | `(31.6, 37.6)` | `39.4 × 37.5` | Corner/apex round `~6.5` | Solid white rounded house silhouette with transparent/cut-out horizontal pill slot at `(40.8, 60.8)`, `20.8 × 6.9` (`r = 3.45`). Hit area: `48 × 48` at `(27.3, 32.35)` |
| **Upper Switch (Mic/Wake)** | `(288.4, 35.9)` | `36.5 × 16.9` | `R = 8.45` | **Outline style** (`1.2 px` white stroke, transparent interior). Rest **ON**: solid white knob center `(316.5, 44.35)`, `r = 5.1`. **OFF (ASSUMPTION)**: outline opacity `0.62`, knob center `(296.8, 44.35)`, `r = 5.1`. Hit area: `42 × 21.5` at `(285.6, 33.6)` |
| **Lower Switch (Gaming)** | `(288.8, 58.2)` | `35.7 × 16.1` | `R = 8.05` | **Filled white style** (`#FFFFFF` body with cut-out knob revealing frost underneath). Rest **OFF**: cut-out center `(296.9, 66.25)`, `r = 5.0`. **ON (ASSUMPTION)**: filled white `#FFFFFF` with subtle cyan-violet halo, cut-out center `(316.4, 66.25)`, `r = 5.0`. Hit area: `42 × 21.5` at `(285.6, 55.6)` (zero overlap with upper switch) |
| **Hover/Focus Secondary Bar** | `(252.0, -13.0)` | `80.0 × 22.0` | `R = 11.0` | **ASSUMPTION** (per `FINAL_UX_AND_VOICE_DESIGN.md` §1): floating translucent micro-pill with 3 vector icon buttons (`Settings`, `Collapse/Expand`, `Close`, `24 × 20` each); `opacity = 0, translateY = +4 px` at rest, revealed in `150 ms` on hover or keyboard focus only |
| **Collapsed Mode** | Center `(136.9, 55.3)` | `76.0 × 76.0` | `R = 38.0` | **ASSUMPTION** (per `FINAL_UX_AND_VOICE_DESIGN.md` §2): `280 ms` smooth morph contracting outer frost + dark core into a `Ø 76` circular orb pod around `(136.9, 55.3)` while fading out house, bars, and switches |

---

## 3. Shared Color, Surface & Typography Tokens

Mirrored 1:1 between CSS custom properties (`--orbit-*`) and WPF `ResourceDictionary` / frozen brushes (`Orbit.*`):

| Token (CSS / WPF) | Value | Usage |
|---|---|---|
| `--orbit-capsule-w` / `Orbit.CapsuleWidth` | `360` | Logical capsule width |
| `--orbit-capsule-h` / `Orbit.CapsuleHeight` | `110` | Logical capsule height |
| `--orbit-win-w` / `Orbit.WindowWidth` | `420` | Host window width |
| `--orbit-win-h` / `Orbit.WindowHeight` | `170` | Host window height |
| `--orbit-frost-end-alpha` / `Orbit.FrostEndColor` | `rgba(255, 255, 255, 0.44)` | Frosted rounded left/right caps |
| `--orbit-frost-mid-alpha` / `Orbit.FrostMidColor` | `rgba(255, 255, 255, 0.24)` | Frosted top/bottom center span |
| `--orbit-frost-border-hi` / `Orbit.FrostBorderHighlight` | `rgba(255, 255, 255, 0.62)` | Rim border top-left / end specular highlight |
| `--orbit-frost-border-lo` / `Orbit.FrostBorderLowlight` | `rgba(255, 255, 255, 0.26)` | Rim border bottom-center |
| `--orbit-core-top` / `Orbit.CoreTop` | `#2D1320` | Dark plum core top |
| `--orbit-core-mid-left` / `Orbit.CoreMidLeft` | `#3B1627` | Dark plum core middle-left |
| `--orbit-core-right` / `Orbit.CoreRight` | `#441E34` | Dark plum core right |
| `--orbit-core-bottom` / `Orbit.CoreBottom` | `#28131F` | Dark plum core bottom |
| `--orbit-orb-yellow` / `Orbit.OrbYellow` | `#E2C36A` | Sphere upper-left warm gold |
| `--orbit-orb-orange` / `Orbit.OrbOrange` | `#E39C60` | Sphere warm orange |
| `--orbit-orb-pink` / `Orbit.OrbPink` | `#E75A80` | Sphere warm coral-pink |
| `--orbit-orb-magenta` / `Orbit.OrbMagenta` | `#C927A9` | Sphere right-center magenta |
| `--orbit-orb-purple` / `Orbit.OrbPurple` | `#600499` | Sphere deep wave trough violet |
| `--orbit-orb-blue` / `Orbit.OrbBlue` | `#015FB3` | Sphere lower-left royal blue |
| `--orbit-orb-green` / `Orbit.OrbGreen` | `#04B17D` | Sphere lower-right emerald green |
| `--orbit-orb-cyan` / `Orbit.OrbCyan` | `#55B7B9` | Sphere upper-left / rim cyan |
| `--orbit-orb-teal` / `Orbit.OrbTeal` | `#0783A7` | Sphere bottom teal |
| `--orbit-ring-dark` / `Orbit.RingDark` | `#1C1A1D` | Chrome bezel dark metallic band |
| `--orbit-ring-mid` / `Orbit.RingMid` | `#5B5358` | Chrome bezel mid metallic band |
| `--orbit-ring-light` / `Orbit.RingLight` | `#988C92` | Chrome bezel specular metallic band |
| `--orbit-ring-spec` / `Orbit.RingSpecular` | `#DCD4D8` | Chrome bezel crisp highlight |
| `--orbit-glyph-white` / `Orbit.GlyphWhite` | `#F7F7F9` | House icon, waveform bars, switches |
| `--orbit-focus-ring` / `Orbit.FocusRing` | `#7DD3FC` (`2 px` solid, `2 px` offset) | High-contrast WCAG 2.2 keyboard focus indicator (≥ 4.8:1 against plum & frost) |
| `--orbit-glow-listen` / `Orbit.GlowListening` | `#38BDF8` / `#06B6D4` | Cool blue-cyan listening glow & inward ripples |
| `--orbit-glow-speak` / `Orbit.GlowSpeaking` | `#EC4899` / `#A855F7` | Warm pink-purple speaking glow & outward ripples |
| `--orbit-glow-error` / `Orbit.GlowError` | `#E2C36A` | Soft amber ring for Error / Paused |
| `--orbit-font-family` / `Orbit.FontFamily` | `"Segoe UI Variable Text", "Segoe UI", system-ui, sans-serif` | Crisp Windows 11 native UI font (used only in optional tooltip / mini Settings placeholder; zero permanent text inside the rest capsule) |

### Controlled Test Backdrop (Not Part of Capsule UI)
- Both prototypes support `--backdrop` (or an isolated companion backdrop window behind the capsule) rendering either:
  1. **Reference Aurora Gradient** approximating `UI.webp`'s background (`#1944A8` bottom-left blue → `#177F9E` top-center teal → `#9E1F5C` right magenta → `#7B1648` bottom-right) for direct visual comparison against `UI.webp`; or
  2. **High-Contrast Transparency Checker + Diagonal Grid** (`--backdrop checker`) so true desktop transparency, simulated frost vs real OS blur, and edge anti-aliasing are unmistakably visible in screenshots.

---

## 4. State Model & Motion Mathematics (Identical Constants)

### 4.1 Mock States & Keyboard Bindings
- **States:** `Idle` (`1`), `Listening` (`2`), `Thinking` (`3`), `Speaking` (`4`), `Error` / `Paused` (`5` toggles `Error` with one `300 ms` `±3 px` horizontal damped shake, or `Shift+5` for `Paused` without shake).
- **Try-it shortcuts (when capsule focused):**
  - **Hold `Space`:** `Listening` (`user` track); releasing `Space` enters `Thinking` (`2.0 s`) → `Speaking` (`orbit` track, `4.0 s`) → `Idle`.
  - **`S`:** `Speaking` (`orbit` track).
  - **`D` or `--demo`:** Continuous loop: `Idle` (`3.0 s`) → Wake transition + `Listening` (`6.0 s`, `user` track) → `Thinking` (`2.0 s`) → `Speaking` (`8.0 s`, `orbit` track) → `Idle`.
  - **`1`–`5`:** Direct jump to state (`250 ms` smooth parameter blend).

### 4.2 Voice Signal Smoothing
Source: `experiments/P0-06/motion/voice-envelope.json` (`seed = 20261230`, `60 Hz`, `960` samples/track).
For `level` and each of the 7 `band_i` values:
$$\tau = \begin{cases} 0.040\text{ s} & \text{if } \text{target} > \text{value} \\ 0.180\text{ s} & \text{otherwise} \end{cases}$$
$$\text{value}_{k+1} = \text{value}_k + (\text{target} - \text{value}_k)\cdot\left(1 - e^{-\Delta t / \tau}\right)$$

### 4.3 Seven-Bar Waveform Formulas (`i = 0..6`)
Rest heights: `H = [5.3, 13.1, 26.1, 36.3, 14.5, 29.2, 14.5]`. Center `y = 55.2`, width `2.5`, round caps (`r = 1.25`). All heights clamped to **`[3.0, 52.0]` logical px** and blended across `250 ms` during state transitions:
- **Idle:** $h_i(t) = H_i \cdot \left(1 + 0.08 \sin\left(\frac{2\pi t}{4.0} - 0.6 i\right)\right)$
- **Listening (`user` track):** $h_i(t) = 0.35 H_i + 44 \cdot \text{level} \cdot \text{band}_i \cdot \left(0.75 + 0.25 \sin(2\pi \cdot 2.2 t + 0.9 i)\right)$ *(flows leftward toward orb)*
- **Thinking:** $h_i(t) = 5.0 + 18.0 \cdot \max\left(0,\, \sin\left(\frac{2\pi t}{1.2} - 0.7 i\right)\right)$
- **Speaking (`orbit` track):** $h_i(t) = 0.35 H_i + 44 \cdot \text{level} \cdot \left(0.5 + 0.5 \sin(2\pi \cdot 1.6 t - 0.9 i)\right)$ *(flows rightward out from orb)*
- **Error / Paused:** $h_i(t) = 3.0$ *(settles into `2.5 × 3.0` dots)*

### 4.4 Living Liquid-Wave Orb
11 rest boundary anchors `(u_k, v_k)` in normalized sphere radii (`u ∈ [-1, 1]`, `v` positive downward from `(136.9, 55.3)`, `r = 28.45`):
`(-0.96, -0.08), (-0.58, -0.26), (-0.30, -0.28), (-0.17, -0.05), (-0.01, 0.19), (0.11, 0.22), (0.25, 0.09), (0.42, -0.12), (0.59, -0.15), (0.87, -0.11), (0.99, -0.08)`

Animated vertical displacement (interpolated via smooth Catmull-Rom cubic spline clipped to `r = 28.45`):
$$v'_k(t) = v_k + A \cdot \sin(2\pi f t + 4 u_k)\cdot(1 - u_k^2)$$

| State | `A` | `f` (Hz) | Orb Scale | Extra Visuals |
|---|---:|---:|---|---|
| **Idle** (`t = 0` exact rest pose) | `0.03` (`0` in static rest) | `0.15` | `1.000`–`1.012` (`4 s` cosine) | Color phase drift `1` turn / `12 s` (starts at `phase = 0` matching `UI.webp`) |
| **Listening** | `0.04 + 0.16 * level` | `1.40` | `1.0 + 0.03 * level` | Cool blue-cyan radial glow (`alpha = 0.2 + 0.6 * level`); ripple rings contract `22 px` **into** orb |
| **Thinking** | `0.08` | `0.90` | `1.000` | Warm/cool color swirl (`2.5 s`/turn); specular highlight orbits chrome ring (`1.5 s`/turn) |
| **Speaking** | `0.05 + 0.20 * level` | `1.80` | `1.0 + 0.06 * level` | Warm pink-purple radial glow (`alpha = 0.2 + 0.6 * level`); ripple rings expand `22 px` **out** from orb |
| **Error / Paused** | `0.00` | `0.00` | `1.000` | `65%` desaturation + soft amber `#E2C36A` ring; `Error` triggers one `300 ms` `±3 px` horizontal damped shake |

- **Ripple rings:** Spawn on rising edge of smoothed `level > 0.60` with `≥ 220 ms` cooldown, max `3` concurrent, `22 px` radial travel over `600 ms`, opacity `0.35 → 0.0`, strictly clipped to the dark core pill `(96.3, 14.1, 167.5, 82.2)`.
- **Upper glass gloss ellipse:** Fixed (`cx = 136.9, cy = 40.8, rx = 19.8, ry = 10.6`, linear white `0.36 → 0.02` vertical fade) so the sphere always reads as 3D glass.

### 4.5 Transitions & Power Policy
- **State blend:** `250 ms` smoothstep cross-fade on all continuous parameters (`A`, `f`, `scale`, `desaturation`, `glow color`, `bar target`).
- **Wake (`Idle → Listening`):** Orb pop `1.0 → 1.1 → 1.0` (`350 ms`); bars stagger outward from center bar `i = 3` (`30 ms * |i - 3|`); `900 ms` specular light sweep across top capsule border.
- **Show / Hide:** Show from `y - 12 px`, `scale = 0.92`, `opacity = 0` over `260 ms` `cubic-bezier(0.22, 1, 0.36, 1)`. Hide reverses in `180 ms` `cubic-bezier(0.4, 0, 1, 1)`. Manual hide auto-restores after `2,000 ms` (no tray in P0-06).
- **Switches & House:** Switch knob `220 ms` `cubic-bezier(0.34, 1.56, 0.64, 1)` overshoot + `0.95` press scale; House `1.06` hover / `0.94` press (`120 ms`).
- **Frame-rate & Zero-Tick Quiescence:**
  - Active states (`Listening`, `Thinking`, `Speaking`, or active micro-transition): **capped at `60 fps`** (`16.67 ms` min interval).
  - Calm `Idle` (`0..15 s` after launch or last interaction): **`30 fps`** (`33.33 ms` min interval).
  - Static rest (`> 15 s` without interaction in `Idle`, or `--static-rest` for screenshot parity): **returns smoothly to exact `t = 0` `UI.webp` rest pose and unsubscribes frame loop (`0` ticks/sec)**.
  - Hidden window: **unsubscribes frame loop immediately (`0` ticks/sec)**.
  - Mock Gaming Mode ON (lower switch ON): disables liquid wave & ripples; animates waveform bars only at **`30 fps`**.

---

## 5. Accessibility Contract

1. **Keyboard navigation (`Tab` / `Shift+Tab`):** Logical order:
   1. Mission Control button (left house) — `role="button"`, label `"Open Mission Control (mock)"`
   2. Orb state button (center orb) — `role="button"`, label `"ORBIT voice orb — press Space to talk (mock)"`
   3. Microphone / Wake switch (upper right) — `role="switch"` / `ToggleButton`, label `"Microphone and wake word (mock)"`, announces `checked` / `unchecked`
   4. Gaming Mode switch (lower right) — `role="switch"` / `ToggleButton`, label `"Gaming Mode (mock)"`, announces `checked` / `unchecked`
   5. Secondary toolbar controls (`Settings`, `Collapse capsule`, `Hide capsule`) — focusing any secondary control automatically reveals the secondary bar so focus is **never obscured** (WCAG 2.2 Focus Not Obscured).
2. **Drag alternative (WCAG 2.2 Dragging Movements):** In addition to pointer drag on the capsule background, `Alt + Arrow` keys nudge window position by `16 logical px` (`Alt + Home` resets to top-center).
3. **Reduced motion (`prefers-reduced-motion: reduce` / `!SystemParameters.ClientAreaAnimation`):** Disables continuous wave, shake, and pop motion; renders static `UI.webp` rest geometry and communicates state via subtle border/ring tint and accessible status label. Flash rate is `0 Hz` (strictly `< 3 Hz` everywhere).

---

## 6. Owner-Requested Compact Runtime Dimensions (`260 × 80` Logical px)

> **Preservation Note:** Sections 1–5 above retain the **original measured `assets/UI.webp` reference dimensions (`360 × 110` inside `420 × 170`)** that governed the completed P0-06 `ABAB` benchmark campaign (`benchmarks/raw-results.json`). After inspecting the rendered desktop size, the owner requested a proportional ~28% linear reduction (`~47.5%` smaller area) in both prototypes. Full report: [../OWNER_COMPACT_REFINEMENT.md](../OWNER_COMPACT_REFINEMENT.md).

| Element | Original Ref (`360 × 110`) | Compact Runtime (`260 × 80`) | Scale / Notes |
|---|---:|---:|---|
| **Host Window** | `420.0 × 170.0` | **`300.0 × 120.0`** | Verified live `375 × 150` phys px @ `120 DPI` (`125%`) |
| **Capsule Origin in Window** | `(30.0, 30.0)` | **`(20.0, 24.0)`** | Extra `24 px` top margin keeps secondary micro-pill inside window |
| **Outer Capsule** | `360.0 × 110.0`, `R = 55.0` | **`260.0 × 80.0`, `R = 40.0`** | Aspect `3.25 : 1` (vs `3.267 : 1` ref); `325 × 100` phys px @ `125%` |
| **Dark Plum Core** | `(96.3, 14.1)`, `167.5 × 82.2` | **`(69.5, 10.2)`, `121.0 × 59.8`** | `R = 29.9` full pill |
| **Orb Chrome Ring / Sphere** | `(136.9, 55.3)`, `r = 31.0 / 28.45` | **`(98.9, 40.2)`, `r = 22.55 / 20.70`** | Fixed glass gloss `(cx, cy-9.9)`, `rx=14.25, ry=7.7` |
| **Waveform (7 Bars)** | `w = 2.5`, `y = 55.2`, `[3.0, 52.0]` | **`w = 2.0`, `y = 40.15`, `[2.2, 37.8]`** | Rest heights `[3.9, 9.5, 19.0, 26.4, 10.5, 21.2, 10.5]`; centers `[134.4, 140.2, 146.1, 152.0, 157.7, 163.7, 169.4]` |
| **House Icon (Left)** | `(31.6, 37.6)`, `39.4 × 37.5` | Centered `(37.05, 40.98)`, `× (80/110)` | Hit area `38 × 38` at window `(38.0, 46.0)` |
| **Upper Switch (Mic/Wake)** | `(288.4, 35.9)`, `36.5 × 16.9` | **`(208.2, 26.1)`, `26.6 × 12.3`** | `1.25 px` stroke; knob `r = 3.75`; hit `34 × 16` at `(224.5, 48.2)` |
| **Lower Switch (Gaming)** | `(288.8, 58.2)`, `35.7 × 16.1` | **`(208.5, 42.3)`, `26.0 × 11.7`** | Cut-out knob `r = 3.65`; hit `34 × 16` at `(224.5, 64.5)` |
| **Hover/Focus Secondary Bar** | `(254.0, -14.0)`, `78 × 22` | Window `(196.0, 3.0)`, **`66 × 18`** | `R = 9.0`; 3 buttons `22 × 18` each; zero top clipping |
| **Collapsed Orb Pod** | `76 × 76` (`R = 38`) | **`56 × 56` (`R = 28`)** | Dark core `50 × 50` (`R = 25`) around `(98.9, 40.2)` |
| **Motion Amplitudes** | `44 * level`, `5 + 18 * sin`, shake `±3`, show `-12` | **`32 * level`, `3.6 + 13.1 * sin`, shake `±2.2`, show `-8.5`** | Same tracks, smoothing `τ = 40/180 ms`, ripples `16 px` |

---

## 7. Final Compact Dimensions (`220 × 68`) & Owner-Provided Orb References

> **Preservation Note:** Sections 1–5 preserve the original `360 × 110` baseline (`raw-results.json`), and Section 6 preserves the intermediate `260 × 80` refinement (`52db575`). This section records the final owner-requested `220 × 68` capsule dimensions and four authoritative orb reference images. Full report: [../FINAL_UI_POLISH.md](../FINAL_UI_POLISH.md).

### 7.1 Final Compact Geometry (`220 × 68` Logical px inside `260 × 100` Window)

| Element | `260 × 80` (`52db575`) | Final (`220 × 68`) | Notes |
|---|---:|---:|---|
| **Host Window** | `300.0 × 120.0` | **`260.0 × 100.0`** | Verified live `325 × 125` phys px @ `120 DPI` (`125%`) |
| **Capsule Origin in Window** | `(20.0, 24.0)` | **`(20.0, 20.0)`** | `20 px` top margin keeps hover bar & popover unclipped |
| **Outer Capsule** | `260.0 × 80.0`, `R = 40.0` | **`220.0 × 68.0`, `R = 34.0`** | `275 × 85` phys px @ `125%`; `-62.22%` area vs `360 × 110` |
| **Dark Plum Core** | `(69.5, 10.2)`, `121.0 × 59.8` | **`(58.8, 8.7)`, `102.4 × 50.8`** | `R = 25.4` full pill |
| **Orb Chrome Ring / Sphere** | `(98.9, 40.2)`, `r = 22.55 / 20.70` | **`(83.7, 34.2)`, `r = 19.15 / 17.60`** | Fixed gloss `(cx, cy - 8.4)`, `rx = 12.1, ry = 6.55` |
| **Waveform (7 Bars)** | `w = 2.0`, `y = 40.15`, `[2.2, 37.8]` | **`w = 1.8`, `y = 34.15`, `[1.9, 32.1]`** | Rest `[3.3, 8.1, 16.1, 22.4, 9.0, 18.0, 9.0]`; centers `[113.7..143.3]` |
| **House Icon (Left)** | Centered `(37.05, 40.98)`, `× (80/110)` | Centered `(31.35, 34.85)`, `× (68/110)` | Hit area `32 × 32` at window `(35.3, 38.8)` |
| **Upper Switch (Mic/Wake)** | `(208.2, 26.1)`, `26.6 × 12.3` | **`(176.0, 22.1)`, `22.6 × 10.45`** | `1.15 px` stroke; knob `r = 3.2`; hit `30 × 14` at `(192.3, 40.3)` |
| **Lower Switch (Gaming)** | `(208.5, 42.3)`, `26.0 × 11.7` | **`(176.3, 35.9)`, `22.1 × 9.95`** | Cut-out knob `r = 3.1`; hit `30 × 14` at `(192.3, 54.4)` |
| **Hover/Focus Secondary Bar** | `(196.0, 3.0)`, `66 × 18` | Window `(168.0, 2.0)`, **`60 × 16`** | `R = 8.0`; 3 buttons `20 × 16` each |
| **Collapsed Orb Pod** | `56 × 56` (`R = 28`) | **`48 × 48` (`R = 24`)** | Dark core `42 × 42` (`R = 21`) around `(83.7, 34.2)` |

### 7.2 State-Specific Orb Visuals & Shortcuts

| State | Shortcut | Authoritative Reference | Rendered Style |
|---|---|---|---|
| **Idle** | `1` | `assets/UI.webp` | Original multicolor liquid-wave orb (`t = 0` rest pose) |
| **Listening** | `2` / hold `Space` | `assets/ListningColor.jpg` | Hollow obsidian-black sphere + electric cyan/cobalt rim crescents + fine glass seams + inward cyan ripples |
| **Thinking** | `3` | `assets/ThinkingColor.jpg` | Luminous violet plasma nebula + swirling ridge filaments + incandescent white center core + orbiting bezel glint |
| **Speaking** | `4` / `S` | `assets/SpeakingColor.jpg` | Dark navy hollow sphere + silky lime/emerald/cyan/blue mesh wave ribbons reactive to `orbit` envelope + outward aqua ripples |
| **Executing** | `6` / `E` | `assets/ExecutingColor.jpg` | Molten solar-amber convection core + glowing gold-white filaments + slowly rotating machined dark-bronze ring (`8 s`/turn) + warm-tinted bars |
| **Error / Paused** | `5` / `Shift+5` | Existing prototype treatment | `65%` desaturated base orb + soft `#E2C36A` ring (`Error` adds `±1.85 px` damped shake) |
| **Demo Loop** | `D` / `--demo` | All 5 active/idle states | `18.5 s` loop: `Idle` (`2.5 s`) → `Listening` (`4.5 s`) → `Thinking` (`3.0 s`) → `Executing` (`3.5 s`) → `Speaking` (`5.0 s`) |
