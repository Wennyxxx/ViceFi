# ViceFi v1.0.0 · Licenses & credits

Copyright © 2026 ViceFi contributors. Original ViceFi code is licensed under the **GNU General Public License, version 3 only** (SPDX: `GPL-3.0-only`). See [LICENSE](LICENSE). It is distributed without warranty. This does not relicense third-party software, graphics, site names, or data. No endorsement is implied.

**Source:** `ViceFi-v1.0.0-Source.zip` alongside the Full and Core archives. See `BUILD.md` for the offline build and `dependencies.json` for pinned inputs. The technical name `iFruitDeck` is retained for binary and user-data compatibility. Keep `Notices/` and each component's own licenses when redistributing.

## Runtime and integration

| Component and source | License / attribution |
|---|---|
| [ReShade 6.8.0](https://github.com/crosire/reshade) · [project](https://reshade.me/) | Patrick Mours, BSD-3-Clause; API 20 headers BSD-3-Clause OR MIT. See `Notices/ReShade.txt` and companion notices. |
| [VISE](https://github.com/letilav0/VISE) · [Core 0.5.2](https://github.com/letilav0/VISE/tree/v0.5.2) · [GameUI headers 0.6.2](https://github.com/letilav0/VISE/tree/v0.6.2) | letilav0, MIT, `Notices/VISE-VISE.txt`. Shared VISE, ViceHook and WorldSmith are not bundled as separate installs. |
| [Luau](https://github.com/luau-lang/luau) / [Lua](https://www.lua.org/) | Roblox Corporation and Lua.org, PUC-Rio; MIT, `Notices/VISE-Luau.txt`. |
| [SDL3](https://github.com/libsdl-org/SDL) | Sam Lantinga and contributors, zlib, `Notices/SDL3.txt`. Headers 3.4.20; the game provides the runtime. |
| [Microsoft WebView2 SDK 1.0.2903.40](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.2903.40) | Microsoft, BSD-3-Clause for the bundled SDK files. See `mods/iFruitDeck/Browser/WebView2-LICENSE.txt` or `vendor/WebView2-LICENSE.txt` in Source. [Evergreen Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) is separate. |
| [DirectX-Headers](https://github.com/microsoft/DirectX-Headers) / [C++/WinRT](https://github.com/microsoft/cppwinrt) | Microsoft, MIT for the respective open-source headers. Windows SDK and .NET Framework are separate Microsoft products. |
| [Rust](https://github.com/rust-lang/rust) | Rust Project Developers, MIT OR Apache-2.0 except as otherwise noted; [third-party notices](https://github.com/rust-lang/rust/blob/master/COPYRIGHT). |

The VISE build and native compatibility metadata in `Home/profiles` identifies the 1.0.2.1 profile. Its source field credits [ragetools/vi-natives](https://github.com/ragetools/vi-natives), [reditec/SparkIV](https://github.com/reditec/SparkIV), [reditec/openrage](https://github.com/reditec/openrage) and VISE. These datasets are not claimed as original ViceFi work. Their separate redistribution terms are not established by the VISE code license alone.

## ReShade component notices

See the corresponding `Notices/ReShade-*.txt` files, including all copyright and warranty terms.

| Notice suffix | License |
|---|---|
| d3d12, d3d911on12 | Microsoft MIT |
| d3d12on7 | Microsoft Software License Terms for Microsoft Direct3D 12 on Windows 7 |
| fpng | Public domain / Unlicense |
| glad | MIT; Khronos specifications Apache-2.0; separate EGL/Khronos terms |
| imgui | [Dear ImGui](https://github.com/ocornut/imgui), Omar Cornut, MIT |
| jxl_simple_lossless | JPEG XL Project Authors, BSD-3-Clause |
| minhook | MinHook and HDE 32/64, BSD-2-Clause |
| openvr | Valve, BSD-3-Clause |
| openxr | Apache-2.0 |
| spirv | Khronos, MIT |
| stb | MIT OR Unlicense |
| utfcpp | BSL-1.0 |
| vma | AMD, MIT |

## Content blocker

**Modified uBlock Origin Lite 2026.1214.1444**, Raymond Hill and contributors, GPL-3.0-or-later. [uBlock source](https://github.com/gorhill/uBlock) · [MV3 build scripts](https://github.com/gorhill/uBlock/tree/master/platform/mv3) · [uBOL releases](https://github.com/uBlockOrigin/uBOL-home/releases) · [uAssets](https://github.com/uBlockOrigin/uAssets).

This is not an official release of the extension. Local changes dated **2026-12-16**: `manifest.json` omits update_url; `js/background.js` suppresses the initial dashboard, chooses Optimal when broad host access is granted (otherwise Basic), and handles optional command events. Updates are manual.

Full/Core contain `mods/iFruitDeck/extensions/ublock-lite/`. Source contains the same unpacked tree, including modified scripts, under `vendor/ublock-lite/`. See the included LICENSE.txt, README.md, dashboard credits and per-file headers. This tree contains generated rules and bundles, not a complete snapshot of upstream filter inputs or all upstream build submodules. `rulesets/ruleset-details.json` lists all 57 rulesets and source homepages. These resources retain their respective terms; the extension license alone does not establish a license for every list.

- [Inter](https://github.com/rsms/inter) by Rasmus Andersson and the Inter Project Authors: SIL Open Font License 1.1, `css/fonts/Inter/LICENSE.txt`.
- [CodeMirror](https://codemirror.net/) and [quickstart](https://github.com/RPGillespie6/codemirror-quickstart): MIT, Marijn Haverbeke and contributors, Bryan Gillespie; both licenses in `lib/codemirror/`.
- [CSSTree](https://github.com/csstree/csstree): Roman Dvornov, MIT. `lib/s14e-serializer.js`: Raymond Hill, Apache-2.0.
- [RegexAnalyzer](https://github.com/foo123/RegexAnalyzer/issues/1#issuecomment-750039255): author permission quoted in `lib/regexanalyzer/README.md`. [Punycode.js](https://github.com/mathiasbynens/punycode.js), Mathias Bynens, MIT.
- [Font Awesome](https://fontawesome.com/license/free), Dave Gandy; [Flagpedia](https://flagpedia.net/about), David Krmela (flags described as public domain in the included README); [AdGuard Scriptlets](https://github.com/AdguardTeam/Scriptlets), including the dashboard credit for google-ima3-dai to Adam Wróblewski.
- [EasyList / EasyPrivacy](https://easylist.to/), [Peter Lowe’s list](https://pgl.yoyo.org/adservers/), [URLhaus filter](https://gitlab.com/malware-filter/urlhaus-filter), uBlock filters and regional contributors: see the ruleset metadata for individual sources.

## Artwork

[Twemoji 14.0.2](https://github.com/twitter/twemoji/tree/v14.0.2/assets/72x72) graphics © Twitter, Inc. and other contributors, [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Selected PNGs, some re-encoded as RGBA and scaled for the keyboard and editor. Full attribution and terms in `Notices/Twemoji.txt`. Segoe UI and Microsoft Sans Serif are supplied by Windows; their font files are not included.

ViceFi is an independent single-player project. Product and service names are used for identification. No game executable, original game artwork, audio or game font files are included.
