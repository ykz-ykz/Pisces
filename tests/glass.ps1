param(
 [string]$ProductPath=(Join-Path (Split-Path -Parent $PSScriptRoot) 'Pisces.exe'),
 [ValidateSet('Fast','Compatible','Auto')][string]$Capture='Fast',
 [ValidateSet('Auto','High','Saver','Off')][string]$Quality='High',
 [int]$Display=0, [int]$DragMs=1800, [string]$Images='', [switch]$Menu,[switch]$Packets,[switch]$Flow,[switch]$Software,[int]$LiveMs=0,
 [switch]$RequireGpu
)
# Use a separate .NET Framework process. Never start the tray, load credentials or send a translation.
$ErrorActionPreference='Stop'
$dir=Join-Path $env:TEMP ('pisces-glass-test-'+[guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $dir
$fx=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$test=Join-Path $dir 'GlassChecks.exe'
$refs=@('WPF\PresentationCore','WPF\PresentationFramework','WPF\WindowsBase','System.Xaml','System.Drawing','System.Windows.Forms')|ForEach-Object {"/r:$fx\$_.dll"}
$previousPerf=$env:PISCES_GLASS_PERF
try{
 & "$fx\csc.exe" /nologo /codepage:65001 /platform:x64 /optimize+ "/out:$test" @refs "$PSScriptRoot\GlassChecks.cs"
 if($LASTEXITCODE){throw 'glass test compilation failed'}
 if($Images){$null=New-Item -ItemType Directory -Force $Images}else{$Images='-'}
 $env:PISCES_GLASS_PERF='1'
 & $test (Resolve-Path $ProductPath).Path $Capture $Quality $Display $DragMs $Images ([int]$Menu.IsPresent) ([int]$Packets.IsPresent) ([int]$Flow.IsPresent) ([int]$Software.IsPresent) $LiveMs ([int]$RequireGpu.IsPresent)
 if($LASTEXITCODE){throw 'glass test failed'}
}finally{
 $env:PISCES_GLASS_PERF=$previousPerf
 $log=Join-Path $dir 'glass-perf.log'
 if(Test-Path -LiteralPath $log){
  Get-Content -LiteralPath $log|Select-Object -Last 6
  if($Images -and $Images -ne '-'){Copy-Item -LiteralPath $log -Destination $Images}
  Remove-Item -LiteralPath $log
 }
 if(Test-Path -LiteralPath $test){Remove-Item -LiteralPath $test}
 [IO.Directory]::Delete($dir)
}
