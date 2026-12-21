# Windows PowerShell 5.1. The elevated entry points only manage one page file.
# No engine, package executable, external settings file or startup task runs elevated.
[CmdletBinding()]
param(
    [ValidateSet('Load','Preview','Apply','Undo','Restore')][string]$Action = 'Preview',
    [ValidateRange(1,120000)][int]$BudgetMB = 120000
)
$ErrorActionPreference = 'Stop'

function Get-PageConfiguration {
    $cs = Get-CimInstance -ClassName Win32_ComputerSystem -ErrorAction Stop
    $settings = @(Get-CimInstance -ClassName Win32_PageFileSetting -ErrorAction Stop)
    if ($null -eq $cs.AutomaticManagedPagefile -or $settings.Count -gt 1) {
        throw 'Multiple or unknown Windows paging settings.'
    }
    $name = ''
    $minimum = $maximum = 0
    if ($settings.Count) {
        $name = [string]$settings[0].Name
        $minimum = [long]$settings[0].InitialSize
        $maximum = [long]$settings[0].MaximumSize
        if ($name -notmatch '^[A-Z]:\\pagefile\.sys$') { throw 'Nonstandard page file path.' }
    }
    [pscustomobject]@{Auto=[bool]$cs.AutomaticManagedPagefile;Name=$name;Initial=$minimum;Maximum=$maximum}
}

function Get-PageMachine {
    $config = Get-PageConfiguration
    $active = @(Get-CimInstance -ClassName Win32_PageFileUsage -ErrorAction Stop)
    if ($active.Count -gt 1 -or ($active.Count -and $active[0].TempPageFile)) {
        throw 'Multiple or temporary page files.'
    }
    $os = Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop
    $memory = Get-CimInstance -ClassName Win32_PerfRawData_PerfOS_Memory -ErrorAction Stop
    if (-not $os.TotalVisibleMemorySize -or -not $memory.CommittedBytes) { throw 'Memory data unavailable.' }
    $path = $config.Name
    $allocated = 0
    if ($active.Count) {
        if ($path -and $active[0].Name -ne $path) { throw 'A page file move is pending.' }
        $path = [string]$active[0].Name
        $allocated = [long]$active[0].AllocatedBaseSize
        if (!$config.Auto -and !$config.Name) { throw 'Removal of a page file is pending.' }
    }
    if (!$path) { $path = $os.SystemDrive + '\pagefile.sys' }
    if ($path -notmatch '^[A-Z]:\\pagefile\.sys$') { throw 'Nonstandard page file path.' }
    $drive = $path.Substring(0,2)
    $volume = Get-CimInstance -ClassName Win32_LogicalDisk -Filter "DeviceID='$drive'" -ErrorAction Stop
    $disk = Get-Partition -DriveLetter $drive[0] -ErrorAction Stop | Get-Disk -ErrorAction Stop
    $physical = @(Get-PhysicalDisk -ErrorAction Stop | Where-Object {
        $disk.UniqueId -and $_.UniqueId -eq $disk.UniqueId
    })
    $ssd = $volume.DriveType -eq 3 -and $volume.FileSystem -eq 'NTFS' -and
        $physical.Count -eq 1 -and $physical[0].MediaType -eq 'SSD' -and
        $disk.BusType -notin @('USB','SD','MMC','iSCSI','Virtual','File Backed Virtual') -and
        !$disk.IsReadOnly -and !$disk.IsOffline
    $dump = Get-ItemPropertyValue -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\CrashControl' -Name CrashDumpEnabled
    [pscustomobject]@{
        Config=$config; Path=$path; SSD=$ssd; Active=$allocated
        Ram=[long][math]::Floor($os.TotalVisibleMemorySize/1024)
        Commit=[long][math]::Ceiling($memory.CommittedBytes/1MB)
        Free=[long][math]::Floor($volume.FreeSpace/1MB)
        Size=[long][math]::Floor($volume.Size/1MB)
        Dump=($drive -eq $os.SystemDrive -and $dump -notin @(0,3))
    }
}

function Get-PagePlan($machine, [int]$limit) {
    # MiB for WMI, decimal MB for the Lc0 estimate. Extra 10 GiB includes
    # engine startup and a margin above the current system commit charge.
    $m = $machine
    $reserve = [long][math]::Max(32768.0, [math]::Ceiling($m.Size * 0.10))
    $usable = [long][math]::Floor(($m.Free + $m.Active - $reserve)/4096)*4096
    $visits = [math]::Max(0.0, ($limit - 280) * 1000000.0 / 184)
    $needed = [math]::Ceiling(($m.Commit + 10240 + $visits * 350 / 1MB - $m.Ram)/4096)*4096
    $target = [long][math]::Min(262144.0,[math]::Max(8192.0,$needed))
    $max = [long][math]::Min([double]$target,[double]$usable)
    $initial = [long][math]::Max(8192.0,[math]::Max([double]$m.Active,[double]$m.Config.Initial))
    if ($m.Dump) { $initial = [long][math]::Max([double]$initial, $m.Ram + 257.0) }
    $state = 'Apply'
    if (!$m.SSD) { $state='Unsupported' }
    elseif ($m.Config.Maximum -ge $target -or $m.Active -ge $target) { $state='Enough' }
    elseif ($max -lt $initial -or $max -le $m.Active -or $max -le $m.Config.Maximum) {
        $state='Space'
    }
    if ($state -ne 'Apply') {
        $initial = $m.Config.Initial
        $max = $m.Config.Maximum
    }
    [pscustomobject]@{State=$state;Name=$m.Path;Initial=$initial;Maximum=$max;
        Target=$target;Reserve=$reserve;Active=$m.Active;Free=$m.Free;Ram=$m.Ram;Commit=$m.Commit}
}

function Test-PageMatch($left,$right) {
    if ($null -eq $left -or $null -eq $right -or $left.Auto -ne $right.Auto) { return $false }
    if ($left.Auto) { return $true }
    return ($left.Name -eq $right.Name -and $left.Initial -eq $right.Initial -and $left.Maximum -eq $right.Maximum)
}

# Keep rollback data in an administrator-owned HKLM value, never in the ZIP.
function Read-PageBackup {
    $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SOFTWARE\ChessEnginePresets')
    if ($null -eq $key) { return }
    try {
        $value = $key.GetValue('PageFileBackup')
        if ($value) { return ($value | ConvertFrom-Json) }
    } finally { $key.Dispose() }
}

function Write-PageBackup($data) {
    $key = [Microsoft.Win32.Registry]::LocalMachine.CreateSubKey('SOFTWARE\ChessEnginePresets')
    try {
        if ($null -eq $data) { $key.DeleteValue('PageFileBackup',$false) }
        else { $key.SetValue('PageFileBackup',($data | ConvertTo-Json -Depth 5 -Compress)) }
        $key.Flush()
    } finally { $key.Dispose() }
}

function Set-PageConfiguration($desired,[string]$path) {
    if ($path -notmatch '^[A-Z]:\\pagefile\.sys$' -or ($desired.Name -and $desired.Name -ne $path)) {
        throw 'Page file path mismatch.'
    }
    $system = Get-WmiObject -Class Win32_ComputerSystem -EnableAllPrivileges -ErrorAction Stop
    if ($system.AutomaticManagedPagefile -ne $desired.Auto) {
        $system.AutomaticManagedPagefile = [bool]$desired.Auto
        [void]$system.Put()
    }
    if ($desired.Auto) { return }
    $files = @(Get-WmiObject -Class Win32_PageFileSetting -EnableAllPrivileges -ErrorAction Stop)
    if ($files.Count -gt 1 -or ($files.Count -and $files[0].Name -ne $path)) {
        throw 'Page file configuration changed.'
    }
    if (!$desired.Name) {
        # Only used to undo creation when the original system had no page file.
        if ($files.Count) { $files[0].Delete() }
    } elseif ($files.Count) {
        $files[0].InitialSize = [uint32]$desired.Initial
        $files[0].MaximumSize = [uint32]$desired.Maximum
        [void]$files[0].Put()
    } else {
        $props = @{Name=$path;InitialSize=[uint32]$desired.Initial;MaximumSize=[uint32]$desired.Maximum}
        $null = Set-WmiInstance -Class Win32_PageFileSetting -Arguments $props -EnableAllPrivileges -PutType CreateOnly -ErrorAction Stop
    }
}

# 0 = verified, 10 = no change, 11 = external change, 12 = rolled back,
# 13 = recovery could not be verified. Recompute all values after elevation.
function Invoke-PageChange([bool]$undo,[int]$limit) {
    $saved = Read-PageBackup
    if ($undo) {
        if (!$saved) { return 10 }
        $old = Get-PageConfiguration
        if (!(Test-PageMatch $old $saved.After)) { return 11 }
        $new = $saved.Before
        $path = $saved.After.Name
    } else {
        $state = Get-PageMachine
        $old = $state.Config
        $plan = Get-PagePlan $state $limit
        if ($plan.State -ne 'Apply') { return 10 }
        if ($saved -and !(Test-PageMatch $old $saved.After)) { return 11 }
        $path = $plan.Name
        $new = [pscustomobject]@{Auto=$false; Name=$path; Initial=$plan.Initial; Maximum=$plan.Maximum}
        $before = if ($saved) { $saved.Before } else { $old }
        Write-PageBackup ([pscustomobject]@{Before=$before;After=$new})
    }
    try { $same = Test-PageMatch (Get-PageConfiguration) $old }
    catch { $same = $false }
    if (!$same) {
        if (!$undo) { Write-PageBackup $saved }
        return 11
    }
    try {
        Set-PageConfiguration $new $path
        if (!(Test-PageMatch (Get-PageConfiguration) $new)) { throw 'Verification failed.' }
        if ($undo) { Write-PageBackup $null }
        return 0
    } catch {
        try {
            Set-PageConfiguration $old $path
            if (!(Test-PageMatch (Get-PageConfiguration) $old)) { return 13 }
            Write-PageBackup $saved
            return 12
        } catch { return 13 }
    }
}

function Start-PageHelper([ValidateSet('Apply','Undo')]$operation,[int]$limit) {
    $hostPath = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
    $file = Join-Path $PSScriptRoot 'PageFile.ps1'
    $arguments = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File "{0}" -Action {1} -BudgetMB {2}' -f $file,$operation,$limit
    $job = Start-Process -FilePath $hostPath -ArgumentList $arguments -WorkingDirectory ([Environment]::SystemDirectory) -Verb RunAs -WindowStyle Hidden -PassThru -Wait -ErrorAction Stop
    return $job.ExitCode
}

function Get-PageResult([string]$message, [bool]$pending=$false) {
    [pscustomobject]@{Message=$message;Pending=$pending}
}

function Request-PageSetup([int]$limit,[bool]$restore=$false) {
    try {
        $saved = Read-PageBackup
        if ($restore) {
            if (!$saved) { return Get-PageResult 'No saved Windows page file settings.' }
            $config = Get-PageConfiguration
            $operation = 'Undo'
        } else {
            $machine = Get-PageMachine
            $config = $machine.Config
            $plan = Get-PagePlan $machine $limit
            $operation = 'Apply'
        }
        if ($saved -and !(Test-PageMatch $config $saved.After)) {
            return Get-PageResult 'Windows paging was changed separately. Keeping the current settings.'
        }
        if (!$restore) {
            $prefix = "Page file $($plan.Name). Active $($plan.Active) MiB. Free $($plan.Free) MiB."
            if ($plan.State -eq 'Unsupported') {
                return Get-PageResult "$prefix No verified local SSD. Settings unchanged."
            }
            if ($saved -and $plan.Active -lt $saved.After.Initial) {
                return Get-PageResult "$prefix Restart Windows to activate the saved page file." $true
            }
            if ($plan.State -eq 'Enough') {
                return Get-PageResult "$prefix Existing capacity is sufficient."
            }
            if ($plan.State -eq 'Space') {
                return Get-PageResult "$prefix No safe increase with a $($plan.Reserve) MiB disk reserve. Settings unchanged."
            }
            Write-Host "$prefix Planned range $($plan.Initial) to $($plan.Maximum) MiB."
        }
        Write-Host 'Windows may ask for administrator approval to change paging. No automatic restart.'
        try { $code = Start-PageHelper $operation $limit }
        catch { return Get-PageResult 'Administrator approval was cancelled or unavailable. Windows settings unchanged.' }
        switch ($code) {
            0 {
                if ($restore) { return Get-PageResult 'Previous Windows paging settings restored. Restart Windows when convenient.' }
                $actual = Get-PageConfiguration
                $record = Read-PageBackup
                if (!$record -or !(Test-PageMatch $actual $record.After)) { return Get-PageResult 'Check the page file settings in Windows. Verification failed.' }
                return Get-PageResult "SSD page file $($actual.Name) set to $($actual.Initial) to $($actual.Maximum) MiB. Restart Windows after testing." $true
            }
            10 { return Get-PageResult 'No Windows paging change was needed.' }
            11 { return Get-PageResult 'Windows paging was changed separately. Keeping the current settings.' }
            12 { return Get-PageResult 'Could not change paging. Previous Windows settings restored.' }
            default { return Get-PageResult 'Check the page file settings in Windows. Verification failed.' }
        }
    } catch {
        return Get-PageResult 'Could not verify a safe paging configuration. Check the Windows settings.'
    }
}

if ($Action -eq 'Load') { return }
if ($Action -eq 'Preview') {
    Get-PagePlan (Get-PageMachine) $BudgetMB
    return
}
if ($Action -eq 'Restore') {
    $result = Request-PageSetup $BudgetMB $true
    Write-Host $result.Message
    return
}

$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { exit 13 }
$mutex = [Threading.Mutex]::new($false,'Global\ChessEnginePresetsPageFile')
$locked = $false
try {
    $locked = $mutex.WaitOne(0)
    if (!$locked) { exit 11 }
    $rc = Invoke-PageChange ($Action -eq 'Undo') $BudgetMB
    exit $rc
} catch { exit 13 }
finally {
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
