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
    $assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $ProductPath).Path)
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
