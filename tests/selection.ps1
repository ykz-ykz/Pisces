param([string]$ProductPath=(Join-Path (Split-Path -Parent $PSScriptRoot) 'Pisces.exe'))
# Run interactively under Windows PowerShell -STA. Only the fixture window is
# eligible for capture. The same-process guard also prevents synthetic copying.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,System.Drawing
$refs='WindowsBase','PresentationCore','PresentationFramework','UIAutomationTypes','UIAutomationProvider','System.Xaml','System.Drawing'
$libs=foreach($ref in $refs){[Reflection.Assembly]::LoadWithPartialName($ref).Location}
Add-Type -Path (Join-Path $PSScriptRoot 'SelectionChecks.cs') -ReferencedAssemblies $libs
[SelectionChecks]::Run((Resolve-Path $ProductPath).Path)
