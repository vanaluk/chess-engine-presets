# All OS setters, storage reads and UAC requests are replaced before use.
$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path -Parent $PSScriptRoot) 'scripts\PageFile.ps1') -Action Load

function Assert-Case($passed,$label) {
    if (!$passed) { throw "Page file test failed: $label" }
}
# Exercise the real WMI adapter against in-memory provider doubles.
function Test-PageProvider {
    $model = [pscustomobject]@{AutomaticManagedPagefile=$true;Calls=0}
    $file = [pscustomobject]@{Name='C:\pagefile.sys';InitialSize=0;MaximumSize=0;Calls=0;Removed=$false}
    foreach ($obj in $model,$file) {
        $obj | Add-Member -MemberType ScriptMethod -Name Put -Value { $this.Calls++ }
    }
    $file | Add-Member -MemberType ScriptMethod -Name Delete -Value { $this.Removed=$true }
    $provider = [pscustomobject]@{System=$model;File=$file}
    function Get-WmiObject {
        param([string]$Class,[switch]$EnableAllPrivileges,$ErrorAction)
        if (!$EnableAllPrivileges) { throw 'Missing provider privileges' }
        if ($Class -eq 'Win32_ComputerSystem') { return $provider.System }
        if ($Class -eq 'Win32_PageFileSetting') { if ($null -ne $provider.File) { return $provider.File }; return }
        throw 'Unexpected WMI class'
    }
    function Set-WmiInstance {
        param($Class,$Arguments,[switch]$EnableAllPrivileges,$PutType,$ErrorAction)
        if (!$EnableAllPrivileges -or $PutType -ne 'CreateOnly') { throw 'Unsafe creation' }
        $provider.File = [pscustomobject]$Arguments
    }
    $desired = [pscustomobject]@{Auto=$false;Name=$file.Name;Initial=16384;Maximum=65536}
    Set-PageConfiguration $desired $file.Name
    Assert-Case ($model.Calls -eq 1 -and !$model.AutomaticManagedPagefile) 'switch Windows policy'
    Assert-Case ($file.Calls -eq 1 -and $file.InitialSize -eq 16384 -and $file.MaximumSize -eq 65536) 'write sizes'
    $absent = [pscustomobject]@{Auto=$false;Name='';Initial=0;Maximum=0}
    Set-PageConfiguration $absent $file.Name
    Assert-Case ($file.Removed) 'undo creation'
    $provider.File=$null
    Set-PageConfiguration $desired $file.Name
    Assert-Case ($provider.File.Name -eq $file.Name -and $provider.File.MaximumSize -eq 65536) 'create file setting'
}
Test-PageProvider

function New-Desktop {
    [pscustomobject]@{
        Config=[pscustomobject]@{Auto=$true; Name=''; Initial=0; Maximum=0}
        Path='C:\pagefile.sys';SSD=$true;Active=8192;Ram=65536;Commit=16384
        Free=500*1024;Size=1000*1024;Dump=$true
    }
}
function Get-PageMachine { return $script:pc }
function Get-PageConfiguration { return $script:pc.Config }
function Read-PageBackup { return $script:backup }
function Write-PageBackup($data) { $script:backup=$data }
function Set-PageConfiguration($desired,[string]$path) {
    $script:writes++
    $script:pc.Config=$desired
    if ($script:failure -eq 'write' -and $script:writes -eq 1) { throw 'simulated write failure' }
    if ($script:failure -eq 'verify' -and $script:writes -eq 1) {
        $script:pc.Config=[pscustomobject]@{Auto=$false;Name=$path;Initial=2048;Maximum=3072}
    }
}
function Start-PageHelper($operation,$limit) {
    $script:prompts++
    if ($script:denied) { throw 'simulated UAC cancellation' }
    Invoke-PageChange ($operation -eq 'Undo') $limit
}
function Reset-PageTest {
    $script:pc=New-Desktop
    $script:backup=$null
    $script:writes=0
    $script:prompts=0
    $script:denied=$false
    $script:failure=''
}

Reset-PageTest
$plan=Get-PagePlan $pc 120000
Assert-Case ($plan.State -eq 'Apply' -and $plan.Initial -ge 65536+257) 'dump reserve'
Assert-Case ($plan.Maximum -gt $plan.Initial -and $plan.Maximum -le 262144) 'bounded maximum'
Assert-Case ($plan.Maximum -le $pc.Active + $pc.Free - $plan.Reserve) 'free space'
Write-Host "Simulated 64 GiB desktop. Initial $($plan.Initial) MiB, maximum $($plan.Maximum) MiB."
$pc.Free=180*1024
$limited=Get-PagePlan $pc 120000
Assert-Case ($limited.State -eq 'Apply' -and $limited.Maximum -lt $plan.Maximum) 'smaller disk'
$pc.Free=24*1024
$result=Request-PageSetup 120000
Assert-Case (!$result.Pending -and $prompts -eq 0 -and $writes -eq 0) 'low disk'
Reset-PageTest
$pc.SSD=$false
$result=Request-PageSetup 120000
Assert-Case (!$result.Pending -and $prompts -eq 0) 'unverified disk'
Reset-PageTest
$denied=$true
$result=Request-PageSetup 120000
Assert-Case (!$result.Pending -and $prompts -eq 1 -and !$writes -and !$backup) 'cancel'
Reset-PageTest
$result=Request-PageSetup 120000
Assert-Case ($result.Pending -and $writes -eq 1 -and $backup.Before.Auto -and !$pc.Config.Auto) 'apply'
$result=Request-PageSetup 120000
Assert-Case ($result.Pending -and $prompts -eq 1) 'pending reboot'
$pc.Active=$pc.Config.Initial
$result=Request-PageSetup 120000
Assert-Case (!$result.Pending -and $prompts -eq 1) 'idempotence'
$result=Request-PageSetup 120000 $true
Assert-Case ($pc.Config.Auto -and !$backup -and $writes -eq 2) 'restore automatic management'

Reset-PageTest
$pc.Config=[pscustomobject]@{Auto=$false;Name=$pc.Path;Initial=12288;Maximum=262144}
$result=Request-PageSetup 120000
Assert-Case (!$prompts -and !$writes) 'larger existing manual maximum'
$pc.Config.Maximum=20480
$result=Request-PageSetup 120000
Assert-Case ($result.Pending -and $pc.Config.Maximum -gt 20480) 'manual increase'
$result=Request-PageSetup 120000 $true
Assert-Case ($pc.Config.Maximum -eq 20480 -and $pc.Config.Initial -eq 12288) 'manual restore'
Reset-PageTest
$pc.Config.Auto=$false
$pc.Active=0
$result=Request-PageSetup 120000
Assert-Case ($result.Pending -and $pc.Config.Name -eq $pc.Path) 'creation'
$result=Request-PageSetup 120000 $true
Assert-Case (!$pc.Config.Name -and !$pc.Config.Auto) 'restore absent page file'
Reset-PageTest
$result=Request-PageSetup 120000
$pc.Config=[pscustomobject]@{Auto=$false;Name=$pc.Path;Initial=12000;Maximum=12000}
$result=Request-PageSetup 120000 $true
Assert-Case ($prompts -eq 1 -and $writes -eq 1 -and $pc.Config.Initial -eq 12000) 'no overwrite of manual edits'
foreach ($kind in 'write','verify') {
    Reset-PageTest
    $failure=$kind
    $rc=Invoke-PageChange $false 120000
    Assert-Case ($rc -eq 12 -and $pc.Config.Auto -and $writes -eq 2 -and !$backup) "rollback on $kind failure"
}
Write-Host 'All page file planning and recovery scenarios passed. No system writes.'
