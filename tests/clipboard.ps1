param([string]$ProductPath=(Join-Path (Split-Path -Parent $PSScriptRoot) 'Pisces.exe'))
# Use a dedicated process. Its window station must be selected before WPF starts.
$ErrorActionPreference='Stop'
$fx=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$test=Join-Path $env:TEMP ('Pisces-clipboard-'+[Guid]::NewGuid().ToString('N')+'.exe')
try{
 $refs=@('WPF\PresentationCore','WPF\PresentationFramework','WPF\WindowsBase','System.Xaml','System.Drawing')|ForEach-Object {"/r:$fx\$_.dll"}
 & "$fx\csc.exe" /nologo /codepage:65001 /platform:x64 /optimize+ "/out:$test" @refs "$PSScriptRoot\ClipboardChecks.cs"
 if($LASTEXITCODE){throw 'Clipboard test compilation failed'}
 & $test (Resolve-Path -LiteralPath $ProductPath).Path
 if($LASTEXITCODE){throw 'Clipboard test failed'}
}finally{
 if(Test-Path -LiteralPath $test){Remove-Item -LiteralPath $test}
}
