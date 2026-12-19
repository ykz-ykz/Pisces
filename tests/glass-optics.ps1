param(
 [string]$ProductPath=(Join-Path (Split-Path -Parent $PSScriptRoot) 'Pisces.exe'),
 [switch]$Warp,[int]$Adapter=-1,[switch]$List,[int]$PeerAdapter=-1
)
$ErrorActionPreference='Stop'
$test=Join-Path $env:TEMP ('pisces-optics-'+[guid]::NewGuid().ToString('N')+'.exe')
$fx=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
try {
 & "$fx\csc.exe" /nologo /codepage:65001 /platform:x64 /optimize+ "/out:$test" "/r:$fx\System.Drawing.dll" "$PSScriptRoot\GlassOptics.cs"
 if($LASTEXITCODE){throw 'Optics test compilation failed'}
 if($Warp -and $Adapter -ge 0){throw 'Choose either WARP or a DXGI adapter.'}
 if($PeerAdapter -ge 0 -and ($Adapter -lt 0 -or $Adapter -eq $PeerAdapter)){throw 'Select two distinct hardware adapters for the handoff test.'}
 $driver=if($List){'list'}elseif($Warp){'warp'}else{'hardware'}
 & $test (Resolve-Path -LiteralPath $ProductPath).Path $driver $Adapter $PeerAdapter
 if($LASTEXITCODE){throw 'Optics test failed'}
}finally{
 if(Test-Path -LiteralPath $test){Remove-Item -LiteralPath $test}
}
