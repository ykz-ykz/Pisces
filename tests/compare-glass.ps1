param(
 [Parameter(Mandatory=$true)][string]$BaselinePath,
 [Parameter(Mandatory=$true)][string]$ProductPath,
 [ValidateSet('Fast','Compatible','Auto')][string]$Capture='Auto',
 [ValidateSet('Auto','High','Saver')][string]$Quality='Auto',
 [ValidateRange(1,20)][int]$Rounds=3,
 [int]$Display=0,[int]$DragMs=3500,[int]$LiveMs=2800,
 [string]$Csv,[switch]$Software
)
# Both builds are exercised by the same test binary and synthetic pointer trace.
# Metrics count changed material/positions observed by WPF, not physical scanout.
$ErrorActionPreference='Stop'
function Read-Measurement([string]$Log,[string]$Pattern) {
 $match=[regex]::Match($Log,$Pattern)
 if(!$match.Success){throw "Missing measurement for $Pattern in $Log"}
 [double]::Parse($match.Groups[1].Value.Replace(',','.'),[Globalization.CultureInfo]::InvariantCulture)
}
$rows=@()
for($round=1;$round -le $Rounds;$round++){
 $order=if($round % 2){'old','new'}else{'new','old'}
 foreach($version in $order){
  $path=if($version -eq 'old'){$BaselinePath}else{$ProductPath}
  $lines=& "$PSScriptRoot\glass.ps1" -ProductPath $path -Display $Display -Quality $Quality -Capture $Capture -DragMs $DragMs -Packets -LiveMs $LiveMs -Software:$Software
  $log=$lines -join [Environment]::NewLine
  if($log -notmatch 'PASS reveal'){throw "Incomplete run $round $version"}
  $record=[ordered]@{
   Round=$round;Version=$version;Capture=$Capture;Quality=$Quality;Software=$Software.IsPresent
   Provider=[regex]::Match($log,'Capture=(\S+)').Groups[1].Value
   RevealMs=Read-Measurement $log 'First reveal ([\d.,]+)'
   WithConstructorMs=Read-Measurement $log 'First reveal .*total=([\d.,]+)'
   MovesPerSec=Read-Measurement $log 'moves=([\d.,]+)'
   PositionsPerSec=Read-Measurement $log 'changedPositions=([\d.,]+)'
   PositionGapP95Ms=Read-Measurement $log 'Packets .*gapP95=([\d.,]+)'
   CropLagP95Px=Read-Measurement $log 'lagP95=([\d.,]+)'
   PointerErrorP95Px=Read-Measurement $log 'Input-to-window error P95=([\d.,]+)'
   DragCpuMsPerSec=Read-Measurement $log 'process CPU=([\d.,]+)'
  }
  if($LiveMs -gt 0){
   $record.ChangesPerSec=Read-Measurement $log 'material=([\d.,]+)'
   $record.ChangeGapP95Ms=Read-Measurement $log 'Dynamic .*gapP95=([\d.,]+)'
   $record.MotionStartMs=Read-Measurement $log 'Dynamic .*first=([\d.,]+)'
   $record.MotionCpuMsPerSec=Read-Measurement $log 'Dynamic .*CPU=([\d.,]+)'
   $record.StaticCpuMsPerSec=Read-Measurement $log 'Static CPU=([\d.,]+)'
   $record.SourceTicksPerSec=Read-Measurement $log 'Source ticks=([\d.,]+)'
  }
  $rows += [pscustomobject]$record
  if($Csv){
   $csvFlags=@{}
   if($PSVersionTable.PSVersion.Major -lt 6){$csvFlags.NoTypeInformation=$true}
   $rows | Export-Csv @csvFlags -Encoding UTF8 -LiteralPath $Csv
  }
  Write-Host ("Run {0} {1} {2} changed crops/s {3}" -f $round,$version,$record.Provider,$record.PositionsPerSec)
 }
}
foreach($version in 'old','new'){
 $summary=[ordered]@{Version=$version}
 foreach($key in $record.Keys | Select-Object -Skip 6){
  $values=@($rows | Where-Object Version -eq $version | ForEach-Object {$_.$key} | Sort-Object)
  $summary[$key]=($values[[math]::Floor(($values.Count-1)/2)]+$values[[math]::Floor($values.Count/2)])/2
 }
 [pscustomobject]$summary
}
