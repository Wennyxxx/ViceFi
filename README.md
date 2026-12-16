<div align="center">

# ViceFi

**A web browser for your in-game phone**

**English** · [Русский](README.ru.md)

![Windows x64](https://img.shields.io/badge/Windows-x64-1676D2) ![VODKA](https://img.shields.io/badge/VODKA-0.7.6-353B48) ![WebView2](https://img.shields.io/badge/WebView2-087E79)

[Install](#install) · [Controls](#controls) · [Shortcuts](#shortcuts) · [Settings](#settings)

</div>

Ever find yourself alt-tabbing back to the same guide every five minutes? Open it on your character’s phone instead. Pin it to the home screen and it’ll be right there with the other apps next time you need it.

You can watch YouTube, scroll through Shorts, chat on Telegram and send photos from the in-game gallery. You can still walk or drive with a site open. On a controller, the right stick moves the cursor and the on-screen keyboard lets you type in English or Russian, emojis included.

## Install

There are two downloads for players under **Releases**:

- **Full** comes with shortcuts for Telegram, YouTube and TikTok.
- **Core** gives you the same browser with an empty shortcut list on a fresh install.

Both include uBlock Origin Lite. The **Source** archive includes the code and build instructions.

### Compatibility

ViceFi works on **VODKA 0.7.6** and **0.7.5**. Earlier and later versions may work too. I’ve only tested VODKA so far. If you get ViceFi running on another runner with VISE, let me know in Issues which one you used and its version.

You’ll need Windows x64, DirectX 12, [.NET Framework 4.8 or 4.8.1](https://dotnet.microsoft.com/download/dotnet-framework) and the [WebView2 Runtime for x64](https://developer.microsoft.com/microsoft-edge/webview2/).

### Where the files go

1. Close the game and unzip Full or Core.
2. Open your runner’s `mods` folder. In AmericasLauncher, go to **Mods → Open VODKA mods folder**. The default is usually `%LOCALAPPDATA%\larp\mods`. For VODKA Launcher, look in `%LOCALAPPDATA%\VODKA\mods`.
3. Copy the **contents** of the archive’s `mods` folder into yours. You should end up with `mods\iFruitDeck`, not `mods\mods\iFruitDeck`.
4. Start the game, pull out your phone and open **Browser**.

**You don’t need to install VISE separately.** If you already use shared VISE 0.6.2, leave it in place. Otherwise, ViceFi uses the bundled VISE Core 0.5.2. WorldSmith works alongside ViceFi too.

Already using ReShade? Back up your files and settings first. ViceFi ships with its own `ReShade.ini`.

## Controls

The **← arrow in the browser** takes you to the previous page. The **game’s Back button** closes a menu or takes you back to the phone’s home screen.

| Action | Mouse and keyboard | Controller |
|---|---|---|
| Pull out the phone | Usually ↑ | Your in-game phone button |
| Choose an app | Arrow keys | D-pad |
| Open | Shift or Enter | A |
| Back | Usually R | B |
| Move the cursor | Mouse | Right stick |
| Click or drag | Click or hold the left button | Tap or hold A |
| Context menu | Right-click | Press the right stick (R3) |
| Scroll | Wheel, ↑/↓ or PgUp/PgDn | D-pad ↑/↓ |
| Back and forward in page history | ←/→ | D-pad ←/→ |
| Search or enter a URL | Click the address bar or press Ctrl+L | X |
| Browser menu | Menu button | Y |
| Start page | Home when not typing | Y → Home page |
| New tab | Ctrl+T | Y → New tab |
| Switch tabs | Menu → Tabs | LB/RB |
| Browse gallery photos | ←/→ | LB/RB or ←/→ |

ViceFi reads Select, Back and direction bindings from the runner’s `bindings.ini`. If you remap them only in the game settings, the browser may still use the old keys. Esc pauses the game unless you’re typing, in which case it cancels the edit.

<details>
<summary><b>Typing with a controller</b></summary>

Press X in a text field to bring up the keyboard. Pick a key with the D-pad and press A to type.

| Button | Action |
|---|---|
| LB / RB | Switch languages / add a space |
| X / Y | Backspace / done |
| R3 | Open the edit menu |
| B | Hide the keyboard |

When editing an address or a shortcut name, press B again to cancel or select the field with A to keep typing. The smiley key opens the emoji panel. Select **1/2** for the second page.

On a physical keyboard, Ctrl+A, Ctrl+C, Ctrl+X and Ctrl+V work as usual. Backspace deletes text.

</details>

## Shortcuts

Open a site in a regular tab and choose **Menu → Add to Home Screen**. Give it a name of up to 20 characters. You can fit up to five shortcuts alongside Browser, depending on how much room is left on the phone.

Use **Phone shortcuts** to rename, move or remove them. If the old label is still there, put the phone away and pull it out again.

**Custom icons:** select a shortcut, then **Icon and color → File…**. You can use PNG, JPEG, WebP, ICO or SVG files up to 2 MB. Try **Fill circle** for a square image or **Logo on color** for a transparent one. You can also use the site’s icon, pick a letter or switch back to **Auto**.

Shortcuts leave out anything after `?` or `#` in a URL. For example, a video you saved at a particular timestamp may start from the beginning.

## Settings

- **Interface language.** Auto uses the language VODKA starts with. If none is set, it uses your Windows regional settings. If changing the game language leaves the browser in Russian, choose English here.
- **Keyboard.** The on-screen keyboard starts in the same language as the interface by default. You can set a different one or switch with LB while typing.
- **Tabs.** Multitasking is on by default. Turn on **Restore tabs** if you want to pick up where you left off after restarting the game. Private tabs aren’t restored.
- **Right-click to go back.** Turn this on if you’d rather go back a page than open the context menu.
- **Site mode.** If a page doesn’t fit the phone, try Mobile, Hybrid or Desktop. ViceFi remembers your choice for each site.

<details>
<summary><b>uBlock Origin Lite and filter updates</b></summary>

The blocker is on by default. In a regular tab, open **Settings → Ad Blocker**. `uBOL` means the extension is running. `Fallback` means only the built-in filter is active.

Filters ship with the extension. To update them manually:

1. Close the game and back up `mods\iFruitDeck\extensions\ublock-lite` somewhere outside `mods`.
2. Replace the whole folder with a newer unpacked Chromium build of uBlock Origin Lite (Manifest V3). You should see `manifest.json` directly inside `ublock-lite`.
3. Start the game and check the status in a regular tab. If the update didn’t work, close the game and put the old folder back.

</details>

## Site tips and quirks

- **YouTube.** Use the wheel or D-pad ↑/↓ to switch Shorts. If you get a black screen for 15–30 seconds before a video starts, try turning the blocker off and reloading the page to see if it makes a difference.
- **Telegram.** In the photo editor, drag the image with the mouse or hold A and move the right stick. Zoom with the wheel or D-pad ↑/↓.
- **TikTok is experimental.** Leave **Site mode → Automatic** selected. Point at the video to switch clips or at the comments to scroll through replies. Buttons can shift around in LIVE, search results and direct messages.

With WorldSmith open, holding ↑ can trigger Wavelink. The handbrake can also conflict with the phone if both use the same button.

## Updating or removing ViceFi

Close the game, back up the old version and copy the new files over it. If you added your own JSON files under `mods\iFruitDeck\Profiles`, keep a separate copy. To roll back, restore the previous package in full.

Shortcuts, settings and site data live in `%LOCALAPPDATA%\iFruitDeck` and normally survive updates. `iFruitDeck` was the mod’s original name. Leave the folder name as it is.

To uninstall, remove the `iFruitDeck` folder, `iFruitDeck.dll` and `iFruitDeck.addon64` from `mods`. Only remove `ReShade64.asi` and `ReShade.ini` if ViceFi installed them and no other mods use them.

<details>
<summary><b>Troubleshooting</b></summary>

If the shortcuts are missing and you see `Home H03`, check whether your shared VISE installation is enabled. For `H04`, make sure the entire `Home` folder came from the same archive.

When opening an issue, include your ViceFi version, runner and version, what you did and what went wrong. For input problems, mention whether you used a mouse or a controller. Leave out your browser data folder: it contains your site sessions.

</details>

## License

ViceFi code: [GPL-3.0-only](LICENSE). [Third-party credits and licenses](LICENSES.md) cover WebView2, ReShade, VISE, Luau, SDL3, Inter and a modified build of uBlock Origin Lite by Raymond Hill and contributors.

[Twemoji 14.0.2](https://github.com/twitter/twemoji) graphics by Twitter, Inc. and contributors, [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Selected PNGs were re-encoded and scaled for the keyboard and editor.

ViceFi is an unofficial single-player mod. It’s not affiliated with Rockstar Games, Take-Two Interactive or the services mentioned here. No game files are included.

## 👨‍💻 Authors

- [Wennyxxx](https://github.com/Wennyxxx) — Creator
- [Codex](https://github.com/codex) by OpenAI — AI-assisted development
