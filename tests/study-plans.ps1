param([string]$ProductPath)

$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSEdition -eq 'Core') {
    $arguments = @('-NoProfile', '-File', $PSCommandPath)
    if ($ProductPath) { $arguments += @('-ProductPath', $ProductPath) }
    & (Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe') @arguments
    if ($LASTEXITCODE -ne 0) { throw 'Study plan checks failed.' }
    return
}

$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$scratch = Join-Path $tempRoot ('pisces-study-plans-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($scratch) | Out-Null
$members = [Reflection.BindingFlags]'Public, NonPublic, Instance'

function Assert-Check([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
    Write-Output "PASS $Message"
}

function New-Stores([string]$Root) {
    $vocab = [Activator]::CreateInstance($vocabType, $members, $null, @($Root), $null)
    $books = [Activator]::CreateInstance($bookType, $members, $null, @($Root, $vocab), $null)
    @{ Vocab = $vocab; Books = $books }
}

function Write-Plan([string]$Root, [string]$Id, [int]$ReviewedAt) {
    $folder = Join-Path (Join-Path $Root 'Plans') $Id
    [IO.Directory]::CreateDirectory($folder) | Out-Null
    $plan = @{
        Id = $Id; Name = $Id; CreatedAt = 1; LastStudiedAt = $ReviewedAt
        Words = @(@{ Key = 'apple'; Word = 'apple' })
        Progress = @{ apple = @{ Key = 'apple'; Word = 'apple'; ReviewCount = 2; Mastered = $true } }
    }
    [IO.File]::WriteAllText((Join-Path $folder 'plan.json'), ($plan | ConvertTo-Json -Compress -Depth 5))
    Join-Path $folder 'plan.json'
}

try {
    if (!$ProductPath) {
        $ProductPath = Join-Path $scratch 'Pisces.exe'
        & (Join-Path (Split-Path -Parent $PSScriptRoot) 'build.ps1') -OutputPath $ProductPath
    }
    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $ProductPath).Path))
    $vocabType = $assembly.GetType('Pisces.VocabStore', $true)
    $bookType = $assembly.GetType('Pisces.WordbookStore', $true)
    $active = $bookType.GetMethod('ActivePlan', $members)
    $selection = $bookType.GetMethod('ActivePlanId', $members)
    $activate = $bookType.GetMethod('ActivatePlan', $members)

    $root = Join-Path $scratch 'existing'
    $planFile = Write-Plan $root 'plan-older' 10
    Write-Plan $root 'plan-newer' 20 | Out-Null
    $stats = Join-Path $root 'stats.json'
    [IO.File]::WriteAllText($stats, '{"DailyGoal":30,"ActivePlanId":"plan-older"}')
    $hash = (Get-FileHash -LiteralPath $planFile).Hash
    $stores = New-Stores $root
    Assert-Check ($selection.Invoke($stores.Books, $null) -eq 'plan-older') 'migrates the exact selected plan, even when another is newer'

    [IO.File]::WriteAllText($stats, '{unreadable')
    $stores = New-Stores $root
    $plan = $active.Invoke($stores.Books, $null)
    Assert-Check ($plan.Id -eq 'plan-older' -and $plan.Progress['apple'].ReviewCount -eq 2 -and $plan.Progress['apple'].Mastered) 'a fresh store restores the same plan and progress with damaged stats'
    Assert-Check ((Get-FileHash -LiteralPath $planFile).Hash -eq $hash) 'restoration does not rewrite the plan file'

    [IO.File]::Delete($stats)
    $stores = New-Stores $root
    $vocabType.GetMethod('SetDailyGoal', $members).Invoke($stores.Vocab, @(35))
    Assert-Check ($selection.Invoke($stores.Books, $null) -eq 'plan-older') 'rewriting daily statistics cannot cancel the plan'

    $selector = Join-Path $root 'active-plan.json'
    $locked = [IO.File]::Open($selector, 'Open', 'Read', 'None')
    try {
        $failed = $false
        try { $activate.Invoke($stores.Books, @('plan-newer')) }
        catch { $failed = $_.Exception.GetBaseException() -is [IO.IOException] }
        Assert-Check ($failed -and $selection.Invoke($stores.Books, $null) -eq 'plan-older') 'failed save keeps the displayed selection unchanged'
    } finally { $locked.Dispose() }

    $activate.Invoke($stores.Books, @('plan-newer'))
    $stores = New-Stores $root
    Assert-Check ($selection.Invoke($stores.Books, $null) -eq 'plan-newer') 'an explicit plan switch survives reopening'
    $activate.Invoke($stores.Books, [object[]]@($null))
    [IO.File]::WriteAllText($stats, '{"ActivePlanId":"plan-older"}')
    $stores = New-Stores $root
    Assert-Check ($null -eq $selection.Invoke($stores.Books, $null)) 'vocabulary-only mode stays selected despite a stale legacy plan ID'

    $root = Join-Path $scratch 'legacy-vocab-only'
    Write-Plan $root 'plan-saved' 10 | Out-Null
    $stats = Join-Path $root 'stats.json'
    [IO.File]::WriteAllText($stats, '{"ActivePlanId":null}')
    $stores = New-Stores $root
    $locked = [IO.File]::Open($stats, 'Open', 'Read', 'None')
    try {
        Assert-Check ($null -eq $selection.Invoke($stores.Books, $null) -and !(Test-Path (Join-Path $root 'active-plan.json'))) 'a busy legacy file cannot commit an inferred selection'
    } finally { $locked.Dispose() }
    Assert-Check ($null -eq $selection.Invoke($stores.Books, $null)) 'legacy vocabulary-only mode is preserved during migration'

    function Invoke-Store($store,$method,[object[]]$values=@()) {
        $store.GetType().GetMethod($method,$members).Invoke($store,$values)
    }
    function Assert-Locked($path,$action,$message) {
        $lock=[IO.File]::Open($path,'Open','ReadWrite','None')
        try {
            $blocked=$false
            try { & $action | Out-Null } catch { $blocked=$_.Exception.GetBaseException() -is [IO.IOException] }
            Assert-Check $blocked $message
        } finally { $lock.Dispose() }
    }

    $root = Join-Path $scratch 'faults'
    $file=Write-Plan $root 'plan-test' 10
    $brokenRoot=Join-Path $scratch 'broken'
    [IO.Directory]::CreateDirectory($brokenRoot) | Out-Null
    $brokenFile=Join-Path $brokenRoot 'words.json'
    [IO.File]::WriteAllText($brokenFile,'{invalid')
    $broken=(New-Stores $brokenRoot).Vocab
    $refused=$false
    try {Invoke-Store $broken ImportLines @('new,meaning')}catch{$refused=$true}
    Assert-Check ($refused -and [IO.File]::ReadAllText($brokenFile) -eq '{invalid') 'malformed vocabulary cannot be overwritten'
    $stores=New-Stores $root
    $v=$stores.Vocab
    $words=Join-Path $root 'words.json'
    [IO.File]::WriteAllText($words,'[{"Key":"apple","Word":"apple"}]')
    Assert-Locked $words { Invoke-Store $v All } 'busy first read fails explicitly'
    Assert-Check ((Invoke-Store $v All).Word -eq 'apple') 'next read recovers original vocabulary'
    Assert-Locked $words { Invoke-Store $v ImportLines @('banana,fruit') } 'blocked save cannot report success'
    Assert-Check (!(Invoke-Store $v Contains @('banana'))) 'failed save discards uncommitted cache'
    $null=Invoke-Store $v ImportLines @('banana,fruit')
    Assert-Check (@(Invoke-Store $v All).Count -eq 2 -and [IO.File]::Exists($words+'.bak')) 'retry preserves both words and a backup'
    $books=$stores.Books
    Assert-Locked $file { Invoke-Store $books LoadPlan @('plan-test') } 'busy plan is not treated as missing'
    Invoke-Store $books ActivatePlan @('plan-test')
    $cold=New-Stores $root
    Assert-Locked (Join-Path $root 'active-plan.json') { Invoke-Store $cold.Books ActivePlan } 'locked selector cannot fall back to stale settings'
    Assert-Check ((Invoke-Store $cold.Books ActivePlan).Id -eq 'plan-test') 'active plan recovers after unlock'
    $statsFile=Join-Path $root 'stats.json'
    Assert-Locked $statsFile { Invoke-Store $v RecordReview @('apple',2) } 'statistics write failure interrupts grading'
    Assert-Check ((Invoke-Store $v Snapshot @('apple')).ReviewCount -eq 0) 'statistics failure rolls back word review'
    $prior=Invoke-Store $v GetStats
    $star=Invoke-Store $v Snapshot @('apple')
    $plan=Invoke-Store $books ActivePlan
    $oldplan=$plan.Progress['apple']
    $oldcopy=Invoke-Store $oldplan Clone
    $stamp=$plan.LastStudiedAt
    Assert-Locked $file { Invoke-Store $books RecordPlanReview @('plan-test',$star,2) } 'blocked progress save fails explicitly'
    Assert-Check ((Invoke-Store $books ActivePlan).Progress['apple'].ReviewCount -eq 2) 'failed plan write invalidates changed state'
    $null=Invoke-Store $books RecordPlanReview @('plan-test',$star,2)
    $null=Invoke-Store $v RecordReview @('apple',2)
    Invoke-Store $v RestoreSnapshot @($star)
    Invoke-Store $books RestorePlanSnapshot @('plan-test','apple',$oldcopy,$stamp)
    Invoke-Store $v RestoreActivity @($prior)
    $fresh=New-Stores $root
    Assert-Check ((Invoke-Store $fresh.Vocab Snapshot @('apple')).ReviewCount -eq 0 -and (Invoke-Store $fresh.Books ActivePlan).Progress['apple'].ReviewCount -eq 2) 'undo restores different notebook and plan histories'
    $stats=Invoke-Store $fresh.Vocab GetStats
    Assert-Check ($stats.TotalReviews -eq 0 -and $stats.StreakDays -eq 0 -and !$stats.LastStudyDate) 'undo removes first check-in'
    $prior.LastStudyDate='2023-01-01'
    $prior.StreakDays=3
    $prior.DailyCounts['2023-01-01']=4
    Invoke-Store $v RecordDailyActivity
    Invoke-Store $v RestoreActivity @($prior)
    $stats=Invoke-Store $v GetStats
    Assert-Check ($stats.LastStudyDate -eq '2023-01-01' -and $stats.DailyCounts['2023-01-01'] -eq 4 -and $stats.StreakDays -eq 3) 'undo restores original date across days'
    $banana=Invoke-Store $v Snapshot @('banana')
    $cards=Invoke-Store $books BuildPrioritySession @($v,$false,10,[long]3000000000)
    $ct=$assembly.GetType('Pisces.StudySessionCard')
    $outside=$cards | Where-Object {$ct.GetField('Entry',$members).GetValue($_).Key -eq 'banana'}
    Assert-Check (!$ct.GetField('PlanId',$members).GetValue($outside)) 'unrelated favorite has no plan id'
    $null=Invoke-Store $books RecordPlanReview @('plan-test',$banana,2)
    Invoke-Store $v Remove @('banana')
    Assert-Check (!(Invoke-Store $books ActivePlan).Progress.ContainsKey('banana')) 'removed favorite cannot leak into plan'
    $null=Invoke-Store $v AddManual @('stay up','remain, "awake"','ipa','context')
    $review=Invoke-Store $v RecordReview @('stay up',2)
    $csv=Invoke-Store $v ExportCsv
    $copy=(New-Stores (Join-Path $scratch 'copy')).Vocab
    $null=Invoke-Store $copy ImportLines @($csv)
    $entry=Invoke-Store $copy Snapshot @('stay up')
    Assert-Check ($entry.Translation -eq 'remain, "awake"' -and $entry.ReviewCount -eq 1 -and $entry.DueAt -eq $review.DueAt -and !(Invoke-Store $copy Contains @('Word'))) 'CSV round trip preserves quotes, phrases and review state'
    $legacy='Word,IPA,Translation,Context,ExampleEn,ExampleZh,Stage,ReviewCount,Mastered' + [Environment]::NewLine + '"old","","old, word","","","","",5,Yes'
    $null=Invoke-Store $copy ImportLines @($legacy)
    Assert-Check ((Invoke-Store $copy Snapshot @('old')).Mastered) 'legacy CSV is readable'

    foreach($name in 'UsageHistory','RecentStore') {
        $directory=[string](Join-Path $scratch $name)
        $type=$assembly.GetType("Pisces.$name")
        $store=[Activator]::CreateInstance($type,$members,$null,@($directory),$null)
        [IO.File]::WriteAllText($directory,'busy')
        if($name -eq 'UsageHistory'){
            $usage=[Activator]::CreateInstance($assembly.GetType('Pisces.Gemini+Usage'),$true)
            Invoke-Store $store Record @('audit',$usage,$null)
        } else {
            $row=[Activator]::CreateInstance($assembly.GetType('Pisces.RecentTranslation'),$true)
            $row.Id='202601010000000000000-test-audit'
            Invoke-Store $store Save @($row)
        }
        Assert-Check ([IO.File]::Exists($directory+'.pending.json')) "$name persists pending writes"
        [IO.File]::Delete($directory)
        $null=[Activator]::CreateInstance($type,$members,$null,@($directory),$null)
        $null=[Activator]::CreateInstance($type,$members,$null,@($directory),$null)
        $files=[IO.Directory]::GetFiles($directory)
        Assert-Check ($files.Count -eq 1 -and [IO.File]::ReadAllLines($files[0]).Length -eq 1 -and ![IO.File]::Exists($directory+'.pending.json')) "$name replays once after restart"
    }

    $root = Join-Path $scratch 'one-archive'

    Write-Plan $root 'plan-saved' 10 | Out-Null
    $stores = New-Stores $root
    Assert-Check ($selection.Invoke($stores.Books, $null) -eq 'plan-saved') 'recovers the sole archived plan when no selection was recorded'
} finally {
    $resolved = [IO.Path]::GetFullPath($scratch)
    if ([IO.Path]::GetDirectoryName($resolved) -eq $tempRoot.TrimEnd('\') -and
        [IO.Path]::GetFileName($resolved).StartsWith('pisces-study-plans-', [StringComparison]::Ordinal)) {
        [IO.Directory]::Delete($resolved, $true)
    }
}
