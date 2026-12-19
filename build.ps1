param([string]$OutputPath = (Join-Path $PSScriptRoot 'Pisces.exe'))
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$refs = @('System.Net.Http.dll','System.Web.Extensions.dll','System.Security.dll','System.Windows.Forms.dll','System.Drawing.dll','System.Xaml.dll','WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll','WPF\UIAutomationClient.dll','WPF\UIAutomationTypes.dll')
$arguments = $refs | ForEach-Object { '/reference:' + (Join-Path $framework $_) }
$arguments += '/reference:' + (Join-Path $framework 'WPF\System.Speech.dll')
$arguments += '/reference:' + (Join-Path $framework 'System.IO.Compression.dll')
$arguments += '/reference:' + (Join-Path $env:WINDIR 'System32\WinMetadata\Windows.Data.winmd')
foreach ($contract in 'Foundation','Globalization','Graphics','Media','Storage') {
    $arguments += '/reference:' + (Join-Path $env:WINDIR "System32\WinMetadata\Windows.$contract.winmd")
}
$winrt = Get-ChildItem (Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL\System.Runtime.WindowsRuntime') -Recurse -Filter System.Runtime.WindowsRuntime.dll | Select-Object -First 1
$arguments += '/reference:' + $winrt.FullName
$runtime = Get-ChildItem (Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL\System.Runtime') -Recurse -Filter System.Runtime.dll | Select-Object -First 1
$arguments += '/reference:' + $runtime.FullName
$arguments += '/resource:' + (Join-Path $PSScriptRoot 'src\en-us.ipa.zip') + ',Pisces.IPA'
$arguments += '/resource:' + (Join-Path $PSScriptRoot 'src\morph-gloss.zip') + ',Pisces.Morph.Gloss'
$arguments += '/resource:' + (Join-Path $PSScriptRoot 'src\morphology.tsv') + ',Pisces.Morph.Rules'
$arguments += '/resource:' + (Join-Path $PSScriptRoot 'src\MORPHOLOGY-NOTICE.txt') + ',Pisces.Morph.Notice'
$arguments += '/resource:' + (Join-Path $PSScriptRoot 'LICENSE') + ',Pisces.License'
$arguments += '/resource:' + (Join-Path $PSScriptRoot 'THIRD-PARTY-NOTICES.md') + ',Pisces.Credits'
$arguments += '/resource:' + (Join-Path $PSScriptRoot 'vendor\HarmonyOS\Fonts.zip') + ',Pisces.Fonts'
$parser = Join-Path $PSScriptRoot 'vendor\HtmlAgilityPack\HtmlAgilityPack.dll'
$arguments += '/reference:' + $parser
$arguments += '/resource:' + $parser + ',Pisces.HtmlParser'
$arguments += '/resource:' + (Join-Path $PSScriptRoot 'vendor\HtmlAgilityPack\LICENSE') + ',Pisces.HtmlParser.License'
$arguments += '/resource:' + (Join-Path $PSScriptRoot 'src\GlassScroll.xaml') + ',Pisces.GlassScroll.xaml'
$arguments += '/resource:' + (Join-Path $PSScriptRoot 'src\UpdateWindow.xaml') + ',Pisces.Update.xaml'
$arguments += '/resource:' + (Join-Path $PSScriptRoot 'src\practice-win64.lock') + ',Pisces.Practice.lock'
$arguments += '/resource:' + (Join-Path $PSScriptRoot 'src\practice_worker.py') + ',Pisces.Practice.py'
$mirrorKey = Join-Path $PSScriptRoot 'deploy\update-mirror\public-key.xml'
$arguments += '/resource:' + $mirrorKey + ',Pisces.MirrorKey'
$sources = (Get-ChildItem (Join-Path $PSScriptRoot 'src\*.cs')).FullName
# Embed only runtime artwork. Do not ship unused render exports or local drafts.
$rhineAssets = @(
    'Controls.xaml', 'Shell.xaml', 'Study.xaml', 'Workbench.xaml',
    'Matrix.png', 'Paper.png', 'Study.png', 'Tile.png', 'Trns.png',
    'Slides.png', 'SlideMiddle.png', 'SlideNear.png', 'SlideFront.png', 'SlideTip.png'
)
foreach ($asset in $rhineAssets) {
    $arguments += '/resource:' + (Join-Path $PSScriptRoot "src\Rhine$asset") + ",Pisces.Rhine$asset"
}
# Embedded PCM cues are generated offline by tools/sound-design/render.py.
$audioDir = Join-Path $PSScriptRoot 'src\InterfaceAudio'
if (!(Test-Path -LiteralPath (Join-Path $audioDir 'boot.wav'))) {throw 'Missing UI audio resources'}
foreach ($cue in Get-ChildItem -LiteralPath $audioDir -Filter '*.wav' -File | Sort-Object Name) {
    $arguments += '/resource:' + $cue.FullName + ',Pisces.UIAudio.' + $cue.Name
}
$view = Join-Path $PSScriptRoot 'src\Reader.xaml'
$icon = Join-Path $PSScriptRoot 'src\lens.ico'
$arguments += '/resource:' + $icon + ',Pisces.S1.ico'
$arguments += '/resource:' + (Join-Path $PSScriptRoot 'src\lens-dark.ico') + ',Pisces.S1.Dark.ico'
$arguments += '/resource:' + (Join-Path $PSScriptRoot 'src\lens-light.ico') + ',Pisces.S1.Light.ico'
$manifest = Join-Path $PSScriptRoot 'src\Pisces.manifest'
$compiler = Join-Path $framework 'csc.exe'
$temp = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('pisces-build-' + [Guid]::NewGuid().ToString('N'))))
$importer = Join-Path $temp.FullName 'ImportAutomation.exe'
$interop = Join-Path $temp.FullName 'Automation.dll'
$shaderCompiler = Join-Path $temp.FullName 'CompileGlass.exe'
$shaders = Join-Path $temp.FullName 'Glass.bin'
try {
    & $compiler /nologo /target:exe /platform:x64 "/out:$shaderCompiler" (Join-Path $PSScriptRoot 'build\CompileGlass.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Could not build shader compiler.' }
    & $shaderCompiler (Join-Path $PSScriptRoot 'src\LiquidLens.hlsl') $shaders
    if ($LASTEXITCODE -ne 0) { throw 'Could not compile glass shaders.' }
    $arguments += "/resource:$shaders,Pisces.Glass.bin"
    & $compiler /nologo /target:exe "/out:$importer" (Join-Path $PSScriptRoot 'build\ImportAutomation.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Could not build the Windows UI Automation importer.' }
    & $importer $interop
    if ($LASTEXITCODE -ne 0) { throw 'Could not import the Windows UI Automation interfaces.' }
    & $compiler /nologo /codepage:65001 /optimize+ /platform:x64 /target:winexe "/link:$interop" "/resource:$view,Pisces.Reader.xaml" "/win32icon:$icon" "/win32manifest:$manifest" "/out:$OutputPath" @arguments @sources
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
} finally {
    [IO.File]::Delete($shaderCompiler)
    [IO.File]::Delete($shaders)
    [IO.File]::Delete($interop)
    [IO.File]::Delete($importer)
    $temp.Delete()
}
Write-Output $OutputPath
