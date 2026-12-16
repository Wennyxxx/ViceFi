# Building ViceFi 1.0.0

This is the buildable source for the mod, not an installer. Do not copy the source tree to the game. Use a short local path outside any live runner. Keep the extracted file bytes unchanged (especially PNG, JSON and INI files).

## Inputs

- Windows x64, PowerShell 7.2+, Visual Studio 2022 Build Tools (MSVC x64 and a Windows SDK with C++/WinRT), .NET Framework 4.8 and its developer SDK, .NET SDK 9 with Roslyn, Rust MSVC x64 with edition 2024 support.
- Extract either matching **ViceFi-v1.0.0-Full-win-x64.zip** or **ViceFi-v1.0.0-Core-win-x64.zip** next to Source as `package`. Point `-Package` at the directory containing `mods`, not `mods` itself. Do not point it at a live install.
- The script takes the compiled third-party dependencies and compatibility data from this package only, using the SHA-256 lock in `dependencies.json`. It never downloads or starts VISE, the game or the launcher. `vendor/ublock-lite` is the actual shipped unpacked extension, not a second browser profile. See [licenses and upstream sources](LICENSES.md) and [extension build notes](vendor/ublock-lite/README.md).

## Build from the Source root

~~~powershell
pwsh -NoProfile -File .\Build.ps1 -Package ..\package -Edition Full -Output ..\full-out
pwsh -NoProfile -File .\Build.ps1 -Package ..\package -Edition Core -Output ..\core-out
~~~

Use a **new output path** for every build. Default builds compile the add-on, capture bridge, Home plugin, Rust library and managed browser, and generate the atlas and icons. Home hashes are generated in the build tree. No installed files or source inputs are modified. Output: `dist/` under the selected output directory. Distribute only that directory's contents; never zip the entire build directory.

For the 1.0.0 release path, which preserves the unchanged, hash-locked native backend and artwork and compiles only the browser and the ReShade add-on:

~~~powershell
pwsh -NoProfile -File .\Build.ps1 -Package ..\package -Edition Full -ReuseStableNative -Output ..\release-out
~~~

Core is the same runtime without the three `mods/iFruitDeck/Profiles/*.json` presets. Do not remove the two technical files in `Home/profiles`. Use an archive tool that preserves paths relative to `dist`. Compiler, fonts and SDK differences can change output hashes. Never distribute installed profiles or logs. For an offline build of ViceFi the unpacked extension is used as-is; regenerating its third-party filter bundles is a separate upstream process.

## Что важно

Распакуй Source и любой из архивов этой версии в соседние папки. В примерах рабочая папка — корень исходников, `..\package` содержит `mods`. Указывай новый каталог вывода. По умолчанию пересобирается весь собственный код; `-ReuseStableNative` повторяет схему релиза с сохранением проверенного ядра. Пакуется только содержимое `dist`. Никаких папок реальной установки или профиля для сборки не требуется.
