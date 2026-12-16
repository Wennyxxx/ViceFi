#requires -Version 7.2
# ViceFi v1.0.0. Offline Windows x64 build. Does not launch or install anything.
[CmdletBinding()]
param(
 [Parameter(Mandatory)][string]$Package,
 [ValidateSet('Full','Core')][string]$Edition='Full',
 [switch]$ReuseStableNative,
 [string]$Output
)
$ErrorActionPreference='Stop'
$src=$PSScriptRoot
$pkg=(Resolve-Path -LiteralPath $Package).ProviderPath
if(!$Output){$Output=Join-Path $src "build-$Edition"}
$build=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
if(Test-Path -LiteralPath $build){throw 'Use a new empty output path.'}
$dist="$build/dist"
$mods="$dist/mods"; $b="$mods/iFruitDeck/Browser"; $homeDir="$mods/iFruitDeck/Home"
$deps=Get-Content -Raw -LiteralPath "$src/dependencies.json"|ConvertFrom-Json -AsHashtable
function Put([string]$from,[string]$to){
 [void][IO.Directory]::CreateDirectory((Split-Path $to))
 [IO.File]::Copy($from,$to,$false)
}
function RunTool([string]$name){
 & $name @args
 if($LASTEXITCODE -ne 0){throw "$name failed ($LASTEXITCODE)"}
}
foreach($file in $deps.Keys){
 if(!$ReuseStableNative -and $file -match '/(iFruitDeck\.dll|FrameSource\.dll|atlas\.rgba|iFruitDeckHome\.asi|[^/]+\.png)$'){continue}
 $from=Join-Path $pkg $file
 if((Get-FileHash -LiteralPath $from -Algorithm SHA256).Hash -ne $deps[$file]){throw "Mismatched dependency: $file"}
 Put $from "$dist/$file"
}
Put "$src/ReShade.ini" "$mods/ReShade.ini"
if($Edition -eq 'Full'){
 foreach($id in 'telegram','tiktok','youtube'){Put "$src/Profiles/$id.json" "$mods/iFruitDeck/Profiles/$id.json"}
}
[void][IO.Directory]::CreateDirectory("$mods/iFruitDeck/extensions")
Copy-Item -LiteralPath "$src/vendor/ublock-lite" -Destination "$mods/iFruitDeck/extensions/ublock-lite" -Recurse -Force
$headers="$src/headers"
$net=Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$vswhere=Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs=& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if(!$vs){throw 'Missing MSVC x64'}
$csc=(Get-ChildItem "$env:ProgramFiles/dotnet/sdk/*/Roslyn/bincore/csc.dll"|Sort-Object { [Version]($_.Directory.Parent.Parent.Name.Split('-')[0]) } -Descending|Select-Object -First 1).FullName
if(!$csc){throw '.NET SDK needed'}
Import-Module -Name "$vs/Common7/Tools/Microsoft.VisualStudio.DevShell.dll"
Enter-VsDevShell -VsInstallPath $vs -DevCmdArguments '-arch=x64 -host_arch=x64' -SkipAutomaticLocation
Push-Location -LiteralPath $build
try{
 RunTool lib.exe /nologo /machine:x64 "/def:$src/deck.def" /out:deck.lib
 RunTool cl.exe /nologo /std:c++20 /O2 /MT /EHsc /utf-8 /DNOMINMAX "/I$headers" "/I$headers/directx" /LD "$src/phone.cpp" /link /Brepro "/out:$mods/iFruitDeck.addon64" /implib:phone.lib deck.lib user32.lib
 if(!$ReuseStableNative){
  $fxsdk=Get-ChildItem ([IO.Path]::Combine([Environment]::GetFolderPath('ProgramFilesX86'),'Windows Kits\NETFXSDK\*\Include\um\metahost.h')) | Sort-Object FullName -Descending | Select-Object -First 1
  if(!$fxsdk){throw '.NET Framework 4.8 SDK needed'}
  $fx=$fxsdk.Directory.Parent.Parent.FullName
  Put "$src/app/FrameSource.cpp" "$build/FrameSource.cpp"
  RunTool cl.exe "/I$fx\Include\um" /nologo /std:c++20 /EHsc /O2 /MT /LD FrameSource.cpp /link /Brepro "/LIBPATH:$fx\Lib\um\x64" "/out:$b/FrameSource.dll" /implib:FrameSource.lib windowsapp.lib d3d11.lib user32.lib mscoree.lib
  $plugin="$homeDir/plugins"; $icons="$homeDir/scripts/ifruitdeck"
  New-Item -ItemType Directory -Path $plugin,$icons|Out-Null
  RunTool cl.exe /nologo /std:c++20 /O2 /MT /EHsc /utf-8 /DNOMINMAX "/I$headers/vise052" /LD "$src/bridge/Home.cpp" /link /Brepro "/out:$plugin/iFruitDeckHome.asi" /implib:Home.lib
  RunTool "$net\csc.exe" /nologo /target:exe /platform:x64 /optimize+ /codepage:65001 /out:Atlas.exe /r:System.Drawing.dll "$src\app\Atlas.cs"
  RunTool "$build/Atlas.exe" "$b/atlas.rgba" $icons
  $bridge=[IO.File]::ReadAllText("$src/bridge/iFruitDeck.rs")
  $pattern='\("([^"]+)",\d+,"[0-9a-f]{64}"\)'
  if([regex]::Matches($bridge,$pattern).Count -ne 11){throw 'Unexpected Home manifest'}
  $bridge=[regex]::Replace($bridge,$pattern,[Text.RegularExpressions.MatchEvaluator]{
   param($m)
   $name=$m.Groups[1].Value
   $path="$homeDir/$name"
   $hash=(Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant()
   return '("'+$name+'",'+(Get-Item -LiteralPath $path).Length+',"'+$hash+'")'
  })
  [void][IO.Directory]::CreateDirectory("$build/bridge")
  Copy-Item -LiteralPath "$src/tests" -Destination "$build/tests" -Recurse
  [IO.File]::WriteAllText("$build/bridge/iFruitDeck.rs",$bridge)
  RunTool rustc --edition 2024 --crate-type cdylib --crate-name ifruit_deck -C opt-level=3 --remap-path-prefix "$build=." --remap-path-prefix "$src=." -C strip=symbols -C target-feature=+crt-static --out-dir $build "$build/bridge/iFruitDeck.rs"
  Put "$build/ifruit_deck.dll" "$mods/iFruitDeck.dll"
 }
 $refs=@('mscorlib','System','System.Core','System.Windows.Forms','System.Drawing','System.Web.Extensions','System.Web')|ForEach-Object{"/r:$net/$_.dll"}
 $refs+=@("/r:$b/Microsoft.Web.WebView2.Core.dll","/r:$b/Microsoft.Web.WebView2.WinForms.dll")
 $sources=@(Get-ChildItem "$src/app/*.cs"|Sort-Object Name|ForEach-Object FullName)
 $keys=@(Get-ChildItem "$src/Emoji/*.png"|ForEach-Object{"/resource:$($_.FullName),Deck.Keys.$($_.Name)"})
 if($keys.Count -ne 56){throw 'Unexpected emoji count'}
 RunTool dotnet $csc @keys /nologo /platform:x64 /optimize+ /utf8output /nostdlib+ /deterministic+ @refs @sources /target:library "/out:$b/Browser.dll"
 Copy-Item -LiteralPath "$src/Notices" -Destination "$dist/Notices" -Recurse
 foreach($file in 'README.md','README.ru.md','LICENSE','LICENSES.md'){Put "$src/$file" "$dist/$file"}
 $sum=Get-ChildItem -LiteralPath $dist -File -Recurse -Force|Sort-Object FullName|ForEach-Object{
  (Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant()+'  '+[IO.Path]::GetRelativePath($dist,$_.FullName).Replace('\','/')
 }
 [IO.File]::WriteAllLines("$dist/SHA256SUMS.txt",[string[]]$sum)
 Write-Host "Built $Edition in $dist"
}finally{Pop-Location}

