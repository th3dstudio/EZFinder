# AGENTS.md - TH3D EZFinder Guidelines

This file defines branding, README, and engineering guidelines for AI coding agents and contributors working in `th3dstudio/EZFinder`.

## TH3D Studio Branding & README Guidelines

All TH3D Studio repositories share a consistent dark visual identity modeled after `th3dstudio/UnifiedFirmware`. Keep every README, SVG graphic, logo, WPF UI control, and release note aligned with these rules.

### Official Color Palette

| Role | Hex | Usage |
| :--- | :--- | :--- |
| Background (primary) | `#181a1f` | Window background, hero banner & header card start gradient |
| Background (mid) | `#131720` | Card mid gradient, panel surface |
| Background (deep) | `#0f172a` | Card end gradient, icon backing, DataGrid rows |
| Control / Neutral pill | `#202631` | Input background, neutral badge fill |
| Border | `#2c3440` | Card, input, and badge outer borders |
| Divider | `#334155` | Vertical/horizontal hairlines |
| Primary Teal | `#008b9c` | Primary badges, left accent bars, subtle glow (`hover: #006f7d`, `pill fill: #0d2b33`) |
| TH3D Cyan / Blue | `#82cbe1` | Vector cube mark, `TH3D` wordmark, highlights, active UI text |
| Accent Orange | `#db6c04` | Primary CTAs, release badges, alternating section bars (`pill fill: #2e1c0d`, `soft text: #fdba74`) |
| Headings / Body / Muted | `#ffffff` / `#cbd5e1` / `#94a3b8` | Text hierarchy |
| Semantic Success / Error | `#3fb950` / `#f85149` | Status indicators |

### Top Accent Bar Gradient

Use `#008b9c` (0%) -> `#82cbe1` (48%) -> `#db6c04` (100%) on hero banners, logos, and app title headers.

### Vector Mark & Typography

- Always reuse the official TH3D isometric cube and `TH3D` vector wordmark paths verbatim from `.github/assets/hero-banner.svg`.
- Font stack for SVGs: `-apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, Helvetica, Arial, sans-serif`.
- Location line when used in hero banners: `STUDIO LLC  ·  HOBART, INDIANA`.

### Required `.github/assets/` Structure

- `hero-banner.svg` (`1200x300`, `rx="16"`, 5px top gradient stripe, circuit traces, subtle watermark, 3 status pills).
- `header-*.svg` (`1200x76`, `rx="12"`, 6px left bar alternating `#008b9c` and `#db6c04`, 42x42 icon tile on the left, uppercase eyebrow + bold title).
- `logo-ezfinder.svg` + `logo-ezfinder.png` (`512x512` square emblem).
- `logo-ezfinder-horizontal.svg` + `logo-ezfinder-horizontal.png` (`900x240` horizontal lockup).
- `logo-ezhome.svg` (shared reference emblem from `th3dstudio/EZHome`).

### README Structure Standard

1. Centered `hero-banner.svg` linked to `https://th3dstudio.com/`.
2. Centered row of `shields.io` badges using `style=for-the-badge` and brand hex colors (`db6c04` Releases, `008b9c` Store, `006f7d` Support Portal, `181a1f` Discourse Forum).
3. Horizontal rule followed by a GitHub `[!IMPORTANT]` callout summarizing the tool.
4. Sections separated by full-width `.github/assets/header-*.svg` images (`width="100%"`).
5. Official TH3D links:
   - Store: `https://th3dstudio.com/`
   - Support Portal: `https://th3dstudio.com/support/`
   - Maker Community Forum: `https://community.th3dstudio.com/`
   - Contact / Bug Reports: `https://th3dstudio.com/contact-us/?topic=support`
   - Firmware Repo: `https://github.com/th3dstudio/EZHome`
   - Releases: `https://github.com/th3dstudio/EZFinder/releases`

### Punctuation Rule (Strict)

- **Never use em dashes (U+2014) or en dashes (U+2013)** anywhere: not in READMEs, SVGs, XAML, C#, docs, comments, commit messages, release notes, or UI strings. Use standard ASCII hyphens (`-`), commas, colons, parentheses, or periods.

## EZFinder Engineering Rules

- **License:** GNU GPLv3 (`LICENSE`). Keep TH3D Studio LLC copyright notices intact.
- **Stack:** C# / .NET 8 WPF (`net8.0-windows`), published as a self-contained single-file `win-x64` executable (`EZFinder.exe`). Never commit compiled `.exe` binaries to git history; attach them to GitHub Releases only.
- **Modular Discovery:** Implement new device types as `IDeviceProbe` classes in `src/EZFinder/Services/` so OctoPrint, Klipper, EZHome, and future TH3D hardware stay cleanly isolated.
- **Hardware Safety (Never Brick Sealed Devices):**
  - Hard-lock firmware selection by CPU architecture (`ESP8266`/`ESP8285` vs `ESP32-C3`) in both the UI dropdown and `TasmotaFlasherService`.
  - Always validate firmware binary headers (`FirmwareValidator`) before upload (reject factory images, wrong flash mode/size, or wrong chip ID).
  - Always download a config backup (`GET /dl`) before flashing.
  - Always call `GET /up` before `POST /u2?fsz=<len>` with `Referer: http://<ip>/up`.
  - For ESP32-C3 (`EZPlug V2`), always trigger `GET /u4?u4=fct&api=` and wait for `"true"` before uploading.
  - Require the explicit double-check confirmation dialog (`ConfirmFlashDialog`) before any bulk flash starts.
- **Tests:** Run `dotnet test` and confirm all tests pass before publishing or tagging a release.
