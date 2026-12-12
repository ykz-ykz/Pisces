param([string]$ProductPath=(Join-Path (Split-Path -Parent $PSScriptRoot) 'Pisces.exe'))
$ErrorActionPreference='Stop'
$app=[Reflection.Assembly]::LoadFrom((Resolve-Path $ProductPath).Path)
$flags=[Reflection.BindingFlags]'NonPublic,Instance'
$dir=[IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('pisces-find-'+[guid]::NewGuid().ToString('N'))))
try{
    $type=$app.GetType('Pisces.RecentStore')
    $store=$type.GetConstructors($flags)[0].Invoke(@($dir.FullName))
    $method=$app.GetType('Pisces.LensWindow').GetMethod('SearchHistoryBatch',[Reflection.BindingFlags]'NonPublic,Static')
    foreach($n in 1..102){
        $row=@{Blocks=@(@{Original="line $n";Translated="译文 $n"})}
        if($n -eq 102){$row.Blocks+=@{Original=('abc '*80)+'FindMe';Translated='第二段翻译'}}
        $file=Join-Path $dir.FullName ("20250102120000{0:D7}-id-text.json" -f $n)
        $row | ConvertTo-Json -Depth 4 | Set-Content $file -Encoding UTF8
    }
    $ids=$type.GetMethod('Ids',$flags).Invoke($store,$null)
    [array]::Reverse($ids)
    function Find-Batch($q,$start,$token=[Threading.CancellationToken]::None){
        $method.Invoke($null,@($store,$ids,$start,96,$q,$token))
    }
    if(@(Find-Batch 'line' 0).Count -ne 96){throw 'first batch size'}
    'PASS first batch'
    if(@(Find-Batch 'findme' 0).Count){throw 'early hit'}
    $hit=Find-Batch 'findme' 96
    if($hit.SourceLine.Match -cne 'FindMe' -or $hit.Preview.Length -gt 30){throw 'missing excerpt'}
    'PASS late hit in second block with preserved case'
    $hit=Find-Batch '第二段' 96
    if($hit.DetailLine.Match -ne '第二段'){throw 'missing translation'}
    'PASS translated text match'
    $cancel=[Threading.CancellationTokenSource]::new()
    $cancel.Cancel()
    try {Find-Batch 'line' 0 $cancel.Token;throw 'not cancelled'}catch [System.Management.Automation.MethodInvocationException] {
        if($_.Exception.InnerException -isnot [OperationCanceledException]){throw}
    }
    'PASS cancelled query'
}finally{
    foreach($file in $dir.GetFiles('*.json')){$file.Delete()}
    $dir.Delete()
}
