# DentalLab operations helpers (T34; D024, D029, D031). Windows PowerShell 5.1 compatible, ASCII only.
#
# Shared by Backup-DentalLab.ps1, Invoke-DentalLabRepositoryMaintenance.ps1,
# Invoke-DentalLabDailyMaintenance.ps1, Register-DentalLabOperations.ps1 and the restore scripts.
#
# Rules implemented here:
# - Database first, files second (D024): the dump is taken from one exported snapshot, and its manifest (row
#   counts, schema objects) is computed in the same snapshot; the file snapshot follows.
# - A backup succeeds only if the dump, its check and the restic file snapshot all succeed.
# - One operation at a time on the data root (exclusive lock file): no cleanup while a backup runs.
# - Physical deletion only of unreferenced files, after a grace period, present in the last successful
#   snapshot, never while a backup runs; referenced files are never touched.
# - Secrets (database and repository passwords) only reach child processes through their environment or
#   files; they are never printed, logged or put on a command line.

Set-StrictMode -Version 2.0
Import-Module (Join-Path $PSScriptRoot 'DentalLab.Deployment.psm1')

$script:StatusTasks = @('backup', 'repository', 'maintenance')
$script:CodePattern = '^[a-z][a-z0-9_]{0,63}$'

# ---- Errors -----------------------------------------------------------------------------------------

function New-OperationsError {
    # Throws an exception carrying a stable code (status files and the administrators' alert show the code).
    param([Parameter(Mandatory = $true)] [string] $Code, [Parameter(Mandatory = $true)] [string] $Message)
    $exception = New-Object System.InvalidOperationException($Message)
    $exception.Data['DentalLabCode'] = $Code
    throw $exception
}

function Get-OperationsErrorCode {
    param($ErrorRecord, [string] $Default = 'unexpected_error')
    $exception = $ErrorRecord
    if ($ErrorRecord -is [System.Management.Automation.ErrorRecord]) { $exception = $ErrorRecord.Exception }
    while ($null -ne $exception) {
        if ($exception.Data -and $exception.Data.Contains('DentalLabCode')) { return [string]$exception.Data['DentalLabCode'] }
        $exception = $exception.InnerException
    }
    return $Default
}

function ConvertTo-UtcText {
    param([Parameter(Mandatory = $true)] [DateTime] $Value)
    return $Value.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ', [System.Globalization.CultureInfo]::InvariantCulture)
}

function ConvertFrom-UtcText {
    param([AllowNull()] [AllowEmptyString()] [string] $Value)
    if ([string]::IsNullOrWhiteSpace($Value)) { return $null }
    $parsed = [DateTime]::MinValue
    $styles = [System.Globalization.DateTimeStyles]::AdjustToUniversal -bor [System.Globalization.DateTimeStyles]::AssumeUniversal
    if ([DateTime]::TryParse($Value, [System.Globalization.CultureInfo]::InvariantCulture, $styles, [ref]$parsed)) { return $parsed }
    return $null
}

function Get-JsonValue {
    # Strict-mode safe property access on objects from ConvertFrom-Json.
    param($Object, [Parameter(Mandatory = $true)] [string] $Name, $Default = $null)
    if ($null -eq $Object) { return $Default }
    $property = $Object.PSObject.Properties[$Name]
    if ($null -eq $property -or $null -eq $property.Value) { return $Default }
    return $property.Value
}

# ---- Settings and paths -----------------------------------------------------------------------------

function Get-OperationsPaths {
    param([Parameter(Mandatory = $true)] [string] $DataRoot)
    $root = Get-NormalizedPath $DataRoot
    return [pscustomobject]@{
        DataRoot         = $root
        Ops              = Join-Path $root 'ops'
        Settings         = Join-Path $root 'ops\operations.settings.json'
        Lock             = Join-Path $root 'ops\operations.lock'
        Work             = Join-Path $root 'ops\work'
        Status           = Join-Path $root 'status'
        DatabaseBackup   = Join-Path $root 'backups\database'
        Predeploy        = Join-Path $root 'backups\predeploy'
        Files            = Join-Path $root 'files'
        Config           = Join-Path $root 'config'
        Keys             = Join-Path $root 'keys'
        Logs             = Join-Path $root 'logs'
        MaintenanceLogs  = Join-Path $root 'logs\maintenance'
    }
}

function Assert-ShellSafePath {
    # Paths that go into a .cmd wrapper or a restic exclude pattern: no cmd metacharacters, no glob brackets.
    param([Parameter(Mandatory = $true)] [string] $Path, [string] $Name = 'path')
    if ($Path -match '[%"^&|<>!\[\]*?]') { throw "The $Name '$Path' must not contain any of % `" ^ & | < > ! [ ] * ?" }
}

function New-OperationsSettingsContent {
    <#
      The JSON of {DataRoot}\ops\operations.settings.json (non-secret). Written by
      Register-DentalLabOperations.ps1 and by the tests, so both use the same shape.
    #>
    param(
        [Parameter(Mandatory = $true)] [string] $DataRoot,
        [Parameter(Mandatory = $true)] [string] $ResticPath,
        [Parameter(Mandatory = $true)] [string] $Repository,
        [Parameter(Mandatory = $true)] [string] $PasswordFile,
        [Parameter(Mandatory = $true)] [string] $PostgresBin,
        [Parameter(Mandatory = $true)] [string] $PgPassFile,
        [string] $SecondaryRepository,
        [string] $DatabaseHost = 'localhost',
        [int] $DatabasePort = 5432,
        [string] $DatabaseName = 'dentallab',
        [string] $DatabaseUser = 'dentallab',
        [string[]] $CertificateThumbprints = @(),
        [ValidateSet('Report', 'Delete')] [string] $OrphanCleanupMode = 'Report',
        [int] $OrphanGracePeriodDays = 7,
        [string] $CacheDirectory,
        [string] $EventLogSource = 'DentalLab'
    )
    if (-not $CacheDirectory) { $CacheDirectory = Join-Path (Get-NormalizedPath $DataRoot) 'ops\restic-cache' }
    $settings = [ordered]@{
        schemaVersion          = 1
        dataRoot               = (Get-NormalizedPath $DataRoot)
        resticPath             = $ResticPath
        repository             = $Repository
        secondaryRepository    = $(if ($SecondaryRepository) { $SecondaryRepository } else { $null })
        passwordFile           = $PasswordFile
        cacheDirectory         = $CacheDirectory
        postgresBin            = $PostgresBin
        pgpassFile             = $PgPassFile
        database               = [ordered]@{ host = $DatabaseHost; port = $DatabasePort; name = $DatabaseName; user = $DatabaseUser }
        retention              = [ordered]@{ daily = 7; weekly = 4; monthly = 12 }
        checkReadDataSubset    = '10%'
        logRetentionDays       = 180
        minimumFreeSpaceGb     = 10
        minimumFreeSpacePercent = 10
        certificateThumbprints = @($CertificateThumbprints | Where-Object { $_ } | ForEach-Object { ($_ -replace '[^0-9A-Fa-f]', '').ToUpperInvariant() })
        certificateWarningDays = 30
        orphanCleanup          = [ordered]@{ mode = $OrphanCleanupMode; gracePeriodDays = $OrphanGracePeriodDays }
        eventLogSource         = $EventLogSource
    }
    return ($settings | ConvertTo-Json -Depth 5)
}

function Read-OperationsSettings {
    # Reads and validates the settings; throws settings_invalid with the first problem.
    param([Parameter(Mandatory = $true)] [string] $DataRoot)
    $paths = Get-OperationsPaths -DataRoot $DataRoot
    if (-not (Test-Path -LiteralPath $paths.Settings -PathType Leaf)) { New-OperationsError 'settings_missing' "Operations settings not found: $($paths.Settings) (run Register-DentalLabOperations.ps1)." }
    try { $json = Get-Content -LiteralPath $paths.Settings -Raw | ConvertFrom-Json }
    catch { New-OperationsError 'settings_invalid' "Operations settings are not valid JSON: $($paths.Settings)" }

    $problems = New-Object System.Collections.Generic.List[string]
    $absolute = {
        param([string] $name, [string] $value, [bool] $required)
        if ([string]::IsNullOrWhiteSpace($value)) { if ($required) { $problems.Add("$name is required") }; return }
        if (-not [System.IO.Path]::IsPathRooted($value)) { $problems.Add("$name must be an absolute path") }
    }
    $db = Get-JsonValue $json 'database'
    $retention = Get-JsonValue $json 'retention'
    $orphan = Get-JsonValue $json 'orphanCleanup'
    $settings = [pscustomobject]@{
        DataRoot                = [string](Get-JsonValue $json 'dataRoot' '')
        ResticPath              = [string](Get-JsonValue $json 'resticPath' '')
        Repository              = [string](Get-JsonValue $json 'repository' '')
        SecondaryRepository     = [string](Get-JsonValue $json 'secondaryRepository' '')
        PasswordFile            = [string](Get-JsonValue $json 'passwordFile' '')
        CacheDirectory          = [string](Get-JsonValue $json 'cacheDirectory' (Join-Path $paths.Ops 'restic-cache'))
        PostgresBin             = [string](Get-JsonValue $json 'postgresBin' '')
        PgPassFile              = [string](Get-JsonValue $json 'pgpassFile' '')
        DatabaseHost            = [string](Get-JsonValue $db 'host' 'localhost')
        DatabasePort            = [int](Get-JsonValue $db 'port' 5432)
        DatabaseName            = [string](Get-JsonValue $db 'name' 'dentallab')
        DatabaseUser            = [string](Get-JsonValue $db 'user' 'dentallab')
        KeepDaily               = [int](Get-JsonValue $retention 'daily' 7)
        KeepWeekly              = [int](Get-JsonValue $retention 'weekly' 4)
        KeepMonthly             = [int](Get-JsonValue $retention 'monthly' 12)
        CheckReadDataSubset     = [string](Get-JsonValue $json 'checkReadDataSubset' '10%')
        LogRetentionDays        = [int](Get-JsonValue $json 'logRetentionDays' 180)
        MinimumFreeSpaceGb      = [double](Get-JsonValue $json 'minimumFreeSpaceGb' 10)
        MinimumFreeSpacePercent = [double](Get-JsonValue $json 'minimumFreeSpacePercent' 10)
        CertificateThumbprints  = @(Get-JsonValue $json 'certificateThumbprints' @())
        CertificateWarningDays  = [int](Get-JsonValue $json 'certificateWarningDays' 30)
        OrphanCleanupMode       = [string](Get-JsonValue $orphan 'mode' 'Report')
        OrphanGracePeriodDays   = [int](Get-JsonValue $orphan 'gracePeriodDays' 7)
        EventLogSource          = [string](Get-JsonValue $json 'eventLogSource' 'DentalLab')
        Paths                   = $paths
    }

    if ([string]::IsNullOrWhiteSpace($settings.DataRoot) -or (Get-NormalizedPath $settings.DataRoot) -ne $paths.DataRoot) { $problems.Add("dataRoot must be '$($paths.DataRoot)'") }
    & $absolute 'resticPath' $settings.ResticPath $true
    & $absolute 'repository' $settings.Repository $true
    & $absolute 'secondaryRepository' $settings.SecondaryRepository $false
    & $absolute 'passwordFile' $settings.PasswordFile $true
    & $absolute 'cacheDirectory' $settings.CacheDirectory $true
    & $absolute 'postgresBin' $settings.PostgresBin $true
    & $absolute 'pgpassFile' $settings.PgPassFile $true
    if ($settings.DatabaseHost -notin @('localhost', '127.0.0.1', '::1')) { $problems.Add('database.host must be localhost (D029)') }
    if ($settings.DatabaseName -notmatch '^[a-z_][a-z0-9_]{0,62}$') { $problems.Add('database.name is not a valid name') }
    if ($settings.DatabaseUser -notmatch '^[a-z_][a-z0-9_]{0,62}$') { $problems.Add('database.user is not a valid name') }
    if ($settings.DatabasePort -lt 1 -or $settings.DatabasePort -gt 65535) { $problems.Add('database.port is invalid') }
    foreach ($keep in @('KeepDaily', 'KeepWeekly', 'KeepMonthly')) { if ($settings.$keep -lt 1) { $problems.Add("retention $keep must be at least 1") } }
    if ($settings.CheckReadDataSubset -notmatch '^(\d{1,2}(\.\d+)?%|100%|\d+/\d+)$') { $problems.Add('checkReadDataSubset must look like 10% or 1/12') }
    if ($settings.LogRetentionDays -lt 30) { $problems.Add('logRetentionDays must be at least 30') }
    if ($settings.MinimumFreeSpaceGb -lt 0 -or $settings.MinimumFreeSpacePercent -lt 0 -or $settings.MinimumFreeSpacePercent -gt 90) { $problems.Add('minimum free space settings are invalid') }
    if ($settings.CertificateWarningDays -lt 1) { $problems.Add('certificateWarningDays must be at least 1') }
    if ($settings.OrphanCleanupMode -notin @('Report', 'Delete')) { $problems.Add('orphanCleanup.mode must be Report or Delete') }
    if ($settings.OrphanGracePeriodDays -lt 1) { $problems.Add('orphanCleanup.gracePeriodDays must be at least 1') }
    if ($settings.EventLogSource -notmatch '^[A-Za-z][A-Za-z0-9.]{0,63}$') { $problems.Add('eventLogSource is invalid') }
    if ($problems.Count -eq 0) {
        foreach ($repo in @($settings.Repository, $settings.SecondaryRepository)) {
            if ([string]::IsNullOrWhiteSpace($repo)) { continue }
            if (Test-IsSameOrInside $repo $paths.DataRoot) { $problems.Add("the repository '$repo' must not be inside the data root") }
            if (Test-IsSameOrInside $paths.DataRoot $repo) { $problems.Add("the repository '$repo' must not contain the data root") }
        }
        try { Assert-ShellSafePath -Path $paths.DataRoot -Name 'data root' } catch { $problems.Add($_.Exception.Message) }
    }
    if ($problems.Count -gt 0) { New-OperationsError 'settings_invalid' ('Invalid operations settings: ' + ($problems -join '; ') + '.') }
    return $settings
}

function Test-RepositoryOnDataVolume {
    # True when the repository is on the same local drive as the data root (not an off-disk copy).
    param([Parameter(Mandatory = $true)] $Settings)
    if ($Settings.Repository.StartsWith('\\')) { return $false }
    $repoDrive = [System.IO.Path]::GetPathRoot([System.IO.Path]::GetFullPath($Settings.Repository))
    $dataDrive = [System.IO.Path]::GetPathRoot($Settings.Paths.DataRoot)
    return ($repoDrive.TrimEnd('\').ToUpperInvariant() -eq $dataDrive.TrimEnd('\').ToUpperInvariant())
}

# ---- Lock, log, event log and status ----------------------------------------------------------------

function Enter-OperationsLock {
    <#
      Exclusive lock for backup, repository maintenance, file cleanup and restore on one data root. Returns
      the open lock stream (dispose it to release; the OS releases it if the process dies).
    #>
    param([Parameter(Mandatory = $true)] [string] $Path, [int] $TimeoutSeconds = 0)
    $directory = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $directory)) { New-Item -ItemType Directory -Force -Path $directory | Out-Null }
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ($true) {
        try {
            $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::OpenOrCreate, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
            $stamp = [System.Text.Encoding]::ASCII.GetBytes(("{0} pid {1}`r`n" -f (ConvertTo-UtcText ([DateTime]::UtcNow)), $PID))
            $stream.SetLength(0); $stream.Write($stamp, 0, $stamp.Length); $stream.Flush()
            return $stream
        }
        catch [System.IO.IOException] {
            if ((Get-Date) -ge $deadline) { New-OperationsError 'operations_locked' "Another DentalLab operation (backup, maintenance or restore) holds $Path." }
            Start-Sleep -Seconds 5
        }
    }
}

function Exit-OperationsLock {
    param($Lock)
    if ($Lock) { $Lock.Dispose() }
}

function Write-OperationsLog {
    param([Parameter(Mandatory = $true)] [string] $Path, [Parameter(Mandatory = $true)] [AllowEmptyString()] [string] $Message, [string] $Color)
    $line = '{0}  {1}' -f (ConvertTo-UtcText ([DateTime]::UtcNow)), $Message
    [System.IO.File]::AppendAllText($Path, $line + "`r`n", (New-Object System.Text.UTF8Encoding($false)))
    if ($Color) { Write-Host $Message -ForegroundColor $Color } else { Write-Host $Message }
}

function Write-OperationsEvent {
    # Application event log, source DentalLab (registered by Register-DentalLabOperations.ps1). Returns $false when it can't write.
    param(
        [Parameter(Mandatory = $true)] [string] $Source,
        [ValidateSet('Information', 'Warning', 'Error')] [string] $EntryType = 'Information',
        [Parameter(Mandatory = $true)] [int] $EventId,
        [Parameter(Mandatory = $true)] [string] $Message
    )
    try {
        Write-EventLog -LogName Application -Source $Source -EntryType $EntryType -EventId $EventId -Message $Message -ErrorAction Stop
        return $true
    }
    catch { return $false }
}

function Read-OperationsStatus {
    param([Parameter(Mandatory = $true)] [string] $StatusDirectory, [Parameter(Mandatory = $true)] [string] $Task)
    $path = Join-Path $StatusDirectory ($Task + '.json')
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return $null }
    try { return (Get-Content -LiteralPath $path -Raw | ConvertFrom-Json) } catch { return $null }
}

function Write-OperationsStatus {
    <#
      Writes {DataRoot}\status\<task>.json atomically (temp file, then replace). The API reads it for the
      administrators' alert. Only codes and times, never messages, paths or secrets. On failure the last
      success is carried over from the previous file.
    #>
    param(
        [Parameter(Mandatory = $true)] [string] $StatusDirectory,
        [Parameter(Mandatory = $true)] [string] $Task,
        [Parameter(Mandatory = $true)] [ValidateSet('succeeded', 'failed')] [string] $Outcome,
        [Parameter(Mandatory = $true)] [DateTime] $StartedAtUtc,
        [string] $Code,
        [string[]] $Warnings = @(),
        [string] $SnapshotId
    )
    if ($script:StatusTasks -notcontains $Task) { throw "Unknown status task '$Task'." }
    if ($Code -and $Code -notmatch $script:CodePattern) { throw "Invalid status code '$Code'." }
    foreach ($w in $Warnings) { if ($w -notmatch $script:CodePattern) { throw "Invalid warning code '$w'." } }
    if (-not (Test-Path -LiteralPath $StatusDirectory)) { New-Item -ItemType Directory -Force -Path $StatusDirectory | Out-Null }

    $previous = Read-OperationsStatus -StatusDirectory $StatusDirectory -Task $Task
    $finished = [DateTime]::UtcNow
    $lastSuccess = [string](Get-JsonValue $previous 'lastSuccessAtUtc' '')
    $lastSuccessStarted = [string](Get-JsonValue $previous 'lastSuccessStartedAtUtc' '')
    $lastSnapshot = [string](Get-JsonValue $previous 'lastSuccessSnapshotId' '')
    if ($Outcome -eq 'succeeded') {
        $lastSuccess = ConvertTo-UtcText $finished
        $lastSuccessStarted = ConvertTo-UtcText $StartedAtUtc
        if ($SnapshotId) { $lastSnapshot = $SnapshotId }
    }
    $status = [ordered]@{
        schemaVersion           = 1
        task                    = $Task
        outcome                 = $Outcome
        startedAtUtc            = (ConvertTo-UtcText $StartedAtUtc)
        finishedAtUtc           = (ConvertTo-UtcText $finished)
        code                    = $(if ($Code) { $Code } else { $null })
        warnings                = @($Warnings | Sort-Object -Unique)
        lastSuccessAtUtc        = $(if ($lastSuccess) { $lastSuccess } else { $null })
        lastSuccessStartedAtUtc = $(if ($lastSuccessStarted) { $lastSuccessStarted } else { $null })
        lastSuccessSnapshotId   = $(if ($lastSnapshot) { $lastSnapshot } else { $null })
    }
    $path = Join-Path $StatusDirectory ($Task + '.json')
    $temporary = $path + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
    Write-Utf8File -Path $temporary -Content ($status | ConvertTo-Json -Depth 3)
    for ($attempt = 1; $attempt -le 10; $attempt++) {
        try {
            if (Test-Path -LiteralPath $path) { [System.IO.File]::Replace($temporary, $path, [NullString]::Value) } else { [System.IO.File]::Move($temporary, $path) }
            return
        }
        catch [System.IO.IOException] { if ($attempt -eq 10) { throw }; Start-Sleep -Milliseconds 300 }
        catch [System.UnauthorizedAccessException] { if ($attempt -eq 10) { throw }; Start-Sleep -Milliseconds 300 }
    }
}

# ---- Database (psql, pg_dump, pg_restore) -----------------------------------------------------------

function New-DatabaseTarget {
    <#
      Where and how to connect. -Environment holds what libpq needs for the password, for the child process
      only: @{ PGPASSFILE = ... } (scheduled tasks) or @{ PGPASSWORD = ... } (administrator, from the secrets
      file or a prompt).
    #>
    param(
        [Parameter(Mandatory = $true)] [string] $Server,
        [Parameter(Mandatory = $true)] [int] $Port,
        [Parameter(Mandatory = $true)] [string] $Database,
        [Parameter(Mandatory = $true)] [string] $Username,
        [hashtable] $Environment = @{}
    )
    return [pscustomobject]@{ Host = $Server; Port = $Port; Database = $Database; Username = $Username; Environment = $Environment }
}

function Get-TargetEnvironment {
    # Child environment for libpq: the target's own variables, and no inherited password or service settings.
    param([Parameter(Mandatory = $true)] $Target)
    return @{ Add = $Target.Environment; Remove = @('PGPASSWORD', 'PGPASSFILE', 'PGSERVICE', 'PGSERVICEFILE', 'PGOPTIONS') }
}

function Invoke-Psql {
    # Runs SQL (written to a file in the work directory, then removed) and returns psql's unaligned, tuples-only output.
    param(
        [Parameter(Mandatory = $true)] $Target,
        [Parameter(Mandatory = $true)] [string] $PostgresBin,
        [Parameter(Mandatory = $true)] [string] $Sql,
        [Parameter(Mandatory = $true)] [string] $WorkDirectory,
        [string] $ErrorCode = 'database_query_failed'
    )
    $psql = Resolve-PostgresTool -PostgresBin $PostgresBin -Name 'psql'
    if (-not (Test-Path -LiteralPath $WorkDirectory)) { New-Item -ItemType Directory -Force -Path $WorkDirectory | Out-Null }
    $file = Join-Path $WorkDirectory ('query-' + [guid]::NewGuid().ToString('N') + '.sql')
    Write-Utf8File -Path $file -Content $Sql
    try {
        $childEnv = Get-TargetEnvironment $Target
        $result = Invoke-NativeProcess -FilePath $psql -Arguments @('-X', '-q', '-A', '-t', '-w', '-v', 'ON_ERROR_STOP=1',
            '-h', $Target.Host, '-p', [string]$Target.Port, '-U', $Target.Username, '-d', $Target.Database, '-f', $file) -Environment $childEnv.Add -Remove $childEnv.Remove
    }
    finally { Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue }
    if ($result.ExitCode -ne 0) {
        $first = (($result.StdErr -split "`n") | Where-Object { $_.Trim() } | Select-Object -First 1)
        New-OperationsError $ErrorCode ("psql failed (exit code {0}): {1}" -f $result.ExitCode, $first)
    }
    return $result.StdOut.Trim()
}

function Get-DatabaseInventorySql {
    <#
      One JSON document describing the database: row count per table, the names of constraints, indexes,
      triggers and functions, constraints not validated, and objects not owned by the database owner. The
      backup computes it inside the dump's snapshot; a restore test computes it again and compares.
    #>
    return @'
WITH app_ns AS (
    SELECT oid, nspname, nspowner FROM pg_namespace
    WHERE nspname NOT IN ('pg_catalog', 'information_schema') AND nspname NOT LIKE 'pg\_%'
), db AS (
    SELECT datdba FROM pg_database WHERE datname = current_database()
)
SELECT json_build_object(
    'database', current_database(),
    'databaseOwner', (SELECT pg_get_userbyid(datdba) FROM db),
    'serverVersion', current_setting('server_version'),
    'lastMigration', CASE WHEN to_regclass('migrations."__EFMigrationsHistory"') IS NULL THEN NULL ELSE
        (xpath('/row/m/text()', query_to_xml('SELECT max("MigrationId") AS m FROM migrations."__EFMigrationsHistory"', false, true, '')))[1]::text END,
    'tables', COALESCE((SELECT json_object_agg(n.nspname || '.' || c.relname,
            (xpath('/row/c/text()', query_to_xml(format('SELECT count(*) AS c FROM %I.%I', n.nspname, c.relname), false, true, '')))[1]::text::bigint
            ORDER BY n.nspname, c.relname)
        FROM pg_class c JOIN app_ns n ON n.oid = c.relnamespace WHERE c.relkind IN ('r', 'p')), '{}'::json),
    'constraints', COALESCE((SELECT json_agg(n.nspname || '.' || c.relname || '.' || con.conname ORDER BY n.nspname || '.' || c.relname || '.' || con.conname)
        FROM pg_constraint con JOIN pg_class c ON c.oid = con.conrelid JOIN app_ns n ON n.oid = c.relnamespace), '[]'::json),
    'indexes', COALESCE((SELECT json_agg(n.nspname || '.' || c.relname ORDER BY n.nspname || '.' || c.relname)
        FROM pg_class c JOIN app_ns n ON n.oid = c.relnamespace WHERE c.relkind IN ('i', 'I')), '[]'::json),
    'triggers', COALESCE((SELECT json_agg(n.nspname || '.' || c.relname || '.' || t.tgname ORDER BY n.nspname || '.' || c.relname || '.' || t.tgname)
        FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN app_ns n ON n.oid = c.relnamespace WHERE NOT t.tgisinternal), '[]'::json),
    'functions', COALESCE((SELECT json_agg(n.nspname || '.' || p.proname || '(' || pg_get_function_identity_arguments(p.oid) || ')'
            ORDER BY n.nspname || '.' || p.proname || '(' || pg_get_function_identity_arguments(p.oid) || ')')
        FROM pg_proc p JOIN app_ns n ON n.oid = p.pronamespace), '[]'::json),
    'notValidatedConstraints', (SELECT count(*) FROM pg_constraint con JOIN pg_class c ON c.oid = con.conrelid
        JOIN app_ns n ON n.oid = c.relnamespace WHERE NOT con.convalidated),
    'objectsNotOwnedByDatabaseOwner',
        (SELECT count(*) FROM pg_class c JOIN app_ns n ON n.oid = c.relnamespace CROSS JOIN db
            WHERE c.relkind IN ('r', 'p', 'v', 'm', 'S', 'f') AND c.relowner <> db.datdba)
      + (SELECT count(*) FROM app_ns n CROSS JOIN db WHERE n.nspowner <> db.datdba AND n.nspowner <> 'pg_database_owner'::regrole)
      + (SELECT count(*) FROM pg_proc p JOIN app_ns n ON n.oid = p.pronamespace CROSS JOIN db WHERE p.proowner <> db.datdba)
);
'@
}

function Get-ReferencedFilesSql {
    <#
      Every file name the database refers to, with its stored checksum: attachments (also logically removed
      ones, D018/T18), recorded PDFs, the final name of every PDF row (a pending row adopts the file with that
      name, T19), and the logo of the settings and of every document snapshot (T19: logos are write-once).
    #>
    return @'
SELECT json_build_object(
    'attachments', COALESCE((SELECT json_agg(json_build_object('name', a."StoredName", 'sha256', a."Sha256", 'size', a."SizeBytes", 'removed', a."DeletedAt" IS NOT NULL)
        ORDER BY a."StoredName") FROM orders.order_attachments a), '[]'::json),
    'documents', COALESCE((SELECT json_agg(json_build_object('finalName', replace(p."Id"::text, '-', '') || '.pdf', 'name', p."StoredName",
            'sha256', p."Sha256", 'size', p."SizeBytes") ORDER BY p."Id") FROM documents.document_pdfs p), '[]'::json),
    'logos', COALESCE((SELECT json_agg(l ORDER BY l->>'name', l->>'sha256') FROM (
            SELECT DISTINCT jsonb_build_object('name', s."LogoFileName", 'sha256', s."LogoSha256") AS l
                FROM settings.laboratory_settings s WHERE s."LogoFileName" IS NOT NULL
            UNION
            SELECT DISTINCT jsonb_build_object('name', p."Snapshot"->'laboratory'->'logo'->>'fileName', 'sha256', p."Snapshot"->'laboratory'->'logo'->>'sha256')
                FROM documents.document_pdfs p WHERE p."Snapshot"->'laboratory'->'logo'->>'fileName' IS NOT NULL) logos), '[]'::json)
);
'@
}

function Get-DatabaseInventory {
    param([Parameter(Mandatory = $true)] $Target, [Parameter(Mandatory = $true)] [string] $PostgresBin, [Parameter(Mandatory = $true)] [string] $WorkDirectory)
    $text = Invoke-Psql -Target $Target -PostgresBin $PostgresBin -Sql (Get-DatabaseInventorySql) -WorkDirectory $WorkDirectory
    return ($text | ConvertFrom-Json)
}

function Get-ReferencedFiles {
    param([Parameter(Mandatory = $true)] $Target, [Parameter(Mandatory = $true)] [string] $PostgresBin, [Parameter(Mandatory = $true)] [string] $WorkDirectory)
    $text = Invoke-Psql -Target $Target -PostgresBin $PostgresBin -Sql (Get-ReferencedFilesSql) -WorkDirectory $WorkDirectory -ErrorCode 'file_references_failed'
    return ($text | ConvertFrom-Json)
}

function Test-DumpFile {
    # Preliminary check of a custom-format dump: non-empty, optional SHA-256, pg_restore --list readable. Returns the TOC entry count.
    param(
        [Parameter(Mandatory = $true)] [string] $DumpPath,
        [Parameter(Mandatory = $true)] [string] $PostgresBin,
        [string] $ExpectedSha256,
        [switch] $RequireMigrationHistory,
        # A dump of an empty database (a safety copy before a restore) has no TOC entries.
        [switch] $AllowEmpty
    )
    if (-not (Test-Path -LiteralPath $DumpPath -PathType Leaf) -or (Get-Item -LiteralPath $DumpPath).Length -eq 0) { New-OperationsError 'dump_verification_failed' "Dump missing or empty: $DumpPath" }
    if ($ExpectedSha256) {
        $actual = (Get-FileHash -LiteralPath $DumpPath -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $ExpectedSha256.ToLowerInvariant()) { New-OperationsError 'dump_checksum_mismatch' "The dump's SHA-256 does not match its manifest: $DumpPath" }
    }
    $pgRestore = Resolve-PostgresTool -PostgresBin $PostgresBin -Name 'pg_restore'
    $list = Invoke-NativeProcess -FilePath $pgRestore -Arguments @('--list', $DumpPath)
    if ($list.ExitCode -ne 0) { New-OperationsError 'dump_verification_failed' "pg_restore --list failed (exit code $($list.ExitCode)) for $DumpPath" }
    $entries = @($list.StdOut -split "`r?`n" | Where-Object { $_ -and -not $_.StartsWith(';') })
    if ($entries.Count -eq 0 -and -not $AllowEmpty) { New-OperationsError 'dump_verification_failed' "pg_restore --list shows no entries in $DumpPath" }
    if ($RequireMigrationHistory -and -not ($entries | Where-Object { $_ -match 'TABLE DATA migrations __EFMigrationsHistory' })) {
        New-OperationsError 'dump_verification_failed' "The dump has no migration history data: $DumpPath"
    }
    return $entries.Count
}

function Invoke-ConsistentDatabaseDump {
    <#
      pg_dump of the database from one exported snapshot, with the database inventory computed in the same
      snapshot (D024: database first). A psql session opens a REPEATABLE READ READ ONLY transaction,
      exports its snapshot, runs pg_dump --snapshot through a small .cmd wrapper (\!), computes the inventory
      and commits. The dump replaces {DataRoot}\backups\database\dentallab.dump only after it is complete
      and verified; manifest.json describes it. Returns the manifest.
    #>
    param(
        [Parameter(Mandatory = $true)] $Target,
        [Parameter(Mandatory = $true)] [string] $PostgresBin,
        [Parameter(Mandatory = $true)] [string] $OutputDirectory,
        [Parameter(Mandatory = $true)] [string] $WorkDirectory
    )
    $psql = Resolve-PostgresTool -PostgresBin $PostgresBin -Name 'psql'
    $pgDump = Resolve-PostgresTool -PostgresBin $PostgresBin -Name 'pg_dump'
    foreach ($p in @($OutputDirectory, $WorkDirectory, $pgDump)) { Assert-ShellSafePath -Path $p -Name 'dump path' }
    foreach ($v in @($Target.Host, [string]$Target.Port, $Target.Database, $Target.Username)) {
        if ($v -notmatch '^[A-Za-z0-9_.:-]+$') { New-OperationsError 'settings_invalid' 'Unexpected characters in the database connection settings.' }
    }
    foreach ($d in @($OutputDirectory, $WorkDirectory)) { if (-not (Test-Path -LiteralPath $d)) { New-Item -ItemType Directory -Force -Path $d | Out-Null } }

    $run = [guid]::NewGuid().ToString('N')
    $partial = Join-Path $OutputDirectory ('dentallab.dump.' + $run + '.partial')
    $exitFile = Join-Path $WorkDirectory ('pg_dump-' + $run + '.exitcode')
    $inventoryFile = Join-Path $WorkDirectory ('inventory-' + $run + '.json')
    $wrapper = Join-Path $WorkDirectory ('pg_dump-' + $run + '.cmd')
    $script = Join-Path $WorkDirectory ('dump-' + $run + '.sql')

    $cmd = @(
        '@echo off',
        ('"{0}" "--host={1}" "--port={2}" "--username={3}" "--dbname={4}" --no-password --format=custom "--snapshot=%DENTALLAB_SNAPSHOT%" "--file={5}"' -f $pgDump, $Target.Host, $Target.Port, $Target.Username, $Target.Database, $partial),
        ('> "{0}" echo %ERRORLEVEL%' -f $exitFile)
    ) -join "`r`n"
    [System.IO.File]::WriteAllText($wrapper, $cmd + "`r`n", [System.Text.Encoding]::ASCII)

    $sql = @(
        '\set ON_ERROR_STOP on',
        'BEGIN ISOLATION LEVEL REPEATABLE READ, READ ONLY;',
        'SELECT pg_export_snapshot() AS dentallab_snapshot \gset',
        '\setenv DENTALLAB_SNAPSHOT :dentallab_snapshot',
        ('\! "{0}"' -f $wrapper),
        ("\o '{0}'" -f $inventoryFile.Replace('\', '/')),
        (Get-DatabaseInventorySql),
        '\o',
        'COMMIT;'
    ) -join "`n"
    Write-Utf8File -Path $script -Content ($sql + "`n")

    try {
        $childEnv = Get-TargetEnvironment $Target
        $result = Invoke-NativeProcess -FilePath $psql -Arguments @('-X', '-q', '-A', '-t', '-w', '-h', $Target.Host, '-p', [string]$Target.Port,
            '-U', $Target.Username, '-d', $Target.Database, '-f', $script) -Environment $childEnv.Add -Remove $childEnv.Remove
        if ($result.ExitCode -ne 0) {
            $first = (($result.StdErr -split "`n") | Where-Object { $_.Trim() } | Select-Object -First 1)
            New-OperationsError 'database_dump_failed' ("The dump session failed (psql exit code {0}): {1}" -f $result.ExitCode, $first)
        }
        $dumpExit = $(if (Test-Path -LiteralPath $exitFile) { (Get-Content -LiteralPath $exitFile -Raw).Trim() } else { 'missing' })
        if ($dumpExit -ne '0') {
            $first = (($result.StdErr -split "`n") | Where-Object { $_.Trim() } | Select-Object -First 1)
            New-OperationsError 'database_dump_failed' ("pg_dump failed (exit code {0}): {1}" -f $dumpExit, $first)
        }
        if (-not (Test-Path -LiteralPath $inventoryFile)) { New-OperationsError 'database_dump_failed' 'The database inventory was not written.' }
        $inventoryText = (Get-Content -LiteralPath $inventoryFile -Raw).Trim()
        $inventory = $inventoryText | ConvertFrom-Json
        $entries = Test-DumpFile -DumpPath $partial -PostgresBin $PostgresBin -RequireMigrationHistory:($null -ne (Get-JsonValue $inventory 'lastMigration'))

        $final = Join-Path $OutputDirectory 'dentallab.dump'
        $manifestPath = Join-Path $OutputDirectory 'manifest.json'
        $item = Get-Item -LiteralPath $partial
        $manifest = [ordered]@{
            schemaVersion = 1
            createdAtUtc  = (ConvertTo-UtcText ([DateTime]::UtcNow))
            machine       = $env:COMPUTERNAME
            dump          = [ordered]@{
                file       = 'dentallab.dump'
                format     = 'custom'
                sizeBytes  = $item.Length
                sha256     = (Get-FileHash -LiteralPath $partial -Algorithm SHA256).Hash.ToLowerInvariant()
                tocEntries = $entries
            }
            inventory     = $inventory
        }
        if (Test-Path -LiteralPath $final) { [System.IO.File]::Replace($partial, $final, [NullString]::Value) } else { [System.IO.File]::Move($partial, $final) }
        $manifestTemp = $manifestPath + '.' + $run + '.tmp'
        Write-Utf8File -Path $manifestTemp -Content ($manifest | ConvertTo-Json -Depth 6)
        if (Test-Path -LiteralPath $manifestPath) { [System.IO.File]::Replace($manifestTemp, $manifestPath, [NullString]::Value) } else { [System.IO.File]::Move($manifestTemp, $manifestPath) }
        return ((Get-Content -LiteralPath $manifestPath -Raw) | ConvertFrom-Json)
    }
    finally {
        foreach ($f in @($partial, $exitFile, $inventoryFile, $wrapper, $script)) { Remove-Item -LiteralPath $f -Force -ErrorAction SilentlyContinue }
    }
}

# ---- restic -----------------------------------------------------------------------------------------

function Invoke-Restic {
    <#
      Runs restic against the primary (or -Secondary) repository. Repository and password file go to the
      child's environment (RESTIC_REPOSITORY, RESTIC_PASSWORD_FILE); inherited RESTIC_PASSWORD* variables are
      removed. Returns @{ ExitCode; StdOut; StdErr }.
    #>
    param(
        [Parameter(Mandatory = $true)] $Settings,
        [Parameter(Mandatory = $true)] [string[]] $Arguments,
        [string] $WorkingDirectory,
        [switch] $Secondary,
        [hashtable] $ExtraEnvironment = @{}
    )
    if (-not (Test-Path -LiteralPath $Settings.ResticPath -PathType Leaf)) { New-OperationsError 'restic_unavailable' "restic not found: $($Settings.ResticPath)" }
    $repository = $(if ($Secondary) { $Settings.SecondaryRepository } else { $Settings.Repository })
    $environment = @{ RESTIC_REPOSITORY = $repository; RESTIC_PROGRESS_FPS = '0.016' }
    if ($Settings.PasswordFile) { $environment['RESTIC_PASSWORD_FILE'] = $Settings.PasswordFile }
    if ($Settings.CacheDirectory) { $environment['RESTIC_CACHE_DIR'] = $Settings.CacheDirectory }
    foreach ($key in $ExtraEnvironment.Keys) { $environment[$key] = $ExtraEnvironment[$key] }
    $remove = @('RESTIC_PASSWORD', 'RESTIC_PASSWORD_FILE', 'RESTIC_PASSWORD_COMMAND', 'RESTIC_REPOSITORY_FILE', 'RESTIC_CACHE_DIR',
        'RESTIC_FROM_PASSWORD', 'RESTIC_FROM_PASSWORD_FILE', 'RESTIC_FROM_PASSWORD_COMMAND', 'RESTIC_FROM_REPOSITORY', 'RESTIC_FROM_REPOSITORY_FILE')
    $all = $(if ($Settings.CacheDirectory) { $Arguments } else { @('--no-cache') + $Arguments })
    return (Invoke-NativeProcess -FilePath $Settings.ResticPath -Arguments $all -WorkingDirectory $WorkingDirectory -Environment $environment -Remove $remove)
}

function New-ResticAccess {
    # A settings-like object for administrators' restore commands (no cache, optional password file).
    param([Parameter(Mandatory = $true)] [string] $ResticPath, [Parameter(Mandatory = $true)] [string] $Repository, [string] $PasswordFile)
    return [pscustomobject]@{ ResticPath = $ResticPath; Repository = $Repository; SecondaryRepository = ''; PasswordFile = $PasswordFile; CacheDirectory = '' }
}

function Test-ResticRepository {
    # Returns 'ok', 'missing' (exit code 10: no repository at that location) or 'unavailable'.
    param([Parameter(Mandatory = $true)] $Settings, [switch] $Secondary, [hashtable] $ExtraEnvironment = @{})
    $result = Invoke-Restic -Settings $Settings -Arguments @('cat', 'config', '--quiet') -Secondary:$Secondary -ExtraEnvironment $ExtraEnvironment
    if ($result.ExitCode -eq 0) { return 'ok' }
    if ($result.ExitCode -eq 10) { return 'missing' }
    return 'unavailable'
}

function Get-BackupSources {
    # Relative paths (from the data root) included in every snapshot, in this order: database dump first.
    param([Parameter(Mandatory = $true)] [string] $DataRoot)
    $root = Get-NormalizedPath $DataRoot
    $sources = @()
    foreach ($relative in @('backups\database', 'files', 'config', 'keys', 'backups\predeploy')) {
        if (Test-Path -LiteralPath (Join-Path $root $relative) -PathType Container) { $sources += $relative }
    }
    return $sources
}

function New-ResticExcludeFile {
    # Temporary upload/render files (*.tmp in the three file folders) are never backed up; anchored to the data root.
    param([Parameter(Mandatory = $true)] [string] $DataRoot, [Parameter(Mandatory = $true)] [string] $Path)
    $root = Get-NormalizedPath $DataRoot
    Assert-ShellSafePath -Path $root -Name 'data root'
    $lines = @('attachments', 'documents', 'settings') | ForEach-Object { (Join-Path $root ('files\' + $_)) + '\*.tmp' }
    [System.IO.File]::WriteAllText($Path, (($lines -join "`r`n") + "`r`n"), (New-Object System.Text.UTF8Encoding($false)))
    return $Path
}

function ConvertFrom-ResticJsonLines {
    # restic --json writes one JSON object per line; returns those that parse.
    param([AllowEmptyString()] [string] $Text)
    $items = @()
    foreach ($line in ($Text -split "`r?`n")) {
        $trimmed = $line.Trim()
        if (-not $trimmed.StartsWith('{')) { continue }
        try { $items += ($trimmed | ConvertFrom-Json) } catch { }
    }
    return $items
}

function Get-SnapshotFilePaths {
    # Paths (like /files/attachments/<name>) of the files in one snapshot under the given snapshot path, at
    # any depth (restic ls lists only the given directory itself unless --recursive is set).
    param([Parameter(Mandatory = $true)] $Settings, [Parameter(Mandatory = $true)] [string] $SnapshotId, [string] $Path = '/files')
    if ($SnapshotId -notmatch '^[0-9a-f]{8,64}$') { New-OperationsError 'snapshot_invalid' 'Invalid snapshot id.' }
    $result = Invoke-Restic -Settings $Settings -Arguments @('ls', '--json', '--recursive', $SnapshotId, $Path)
    if ($result.ExitCode -ne 0) { New-OperationsError 'repository_unavailable' "restic ls failed (exit code $($result.ExitCode))." }
    $set = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($item in (ConvertFrom-ResticJsonLines $result.StdOut)) {
        if ((Get-JsonValue $item 'type') -eq 'file' -and (Get-JsonValue $item 'path')) { [void]$set.Add([string]$item.path) }
    }
    return , $set
}

# ---- Files: inventory, orphans, verification --------------------------------------------------------

$script:FileFolders = [ordered]@{
    attachments = @{ Final = '^[0-9a-f]{32}\.(jpg|png|pdf|stl|ply|obj)$'; Temporary = '^[0-9a-f]{32}\.(jpg|png|pdf|stl|ply|obj)\.tmp$' }
    documents   = @{ Final = '^[0-9a-f]{32}\.pdf$'; Temporary = '^[0-9a-f]{32}\.pdf\.tmp$' }
    settings    = @{ Final = '^logo-[0-9a-f]{32}\.(png|jpg)$'; Temporary = '^logo-[0-9a-f]{32}\.(png|jpg)\.tmp$' }
}

function Get-StoredFiles {
    # The files directly in {FilesRoot}\attachments|documents|settings (no recursion, no reparse points followed).
    param([Parameter(Mandatory = $true)] [string] $FilesRoot)
    $items = @()
    foreach ($folder in $script:FileFolders.Keys) {
        $path = Join-Path $FilesRoot $folder
        if (-not (Test-Path -LiteralPath $path -PathType Container)) { continue }
        foreach ($file in (New-Object System.IO.DirectoryInfo($path)).EnumerateFiles()) {
            $items += [pscustomobject]@{
                Folder         = $folder
                Name           = $file.Name
                FullName       = $file.FullName
                Length         = $file.Length
                LastWriteUtc   = $file.LastWriteTimeUtc
                CreationUtc    = $file.CreationTimeUtc
                IsReparsePoint = (($file.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0)
            }
        }
    }
    return $items
}

function Get-ReferencedNameSets {
    # Per folder, the set of file names the database refers to.
    param([Parameter(Mandatory = $true)] $References)
    $sets = @{}
    foreach ($folder in $script:FileFolders.Keys) { $sets[$folder] = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal) }
    foreach ($a in @(Get-JsonValue $References 'attachments' @())) { [void]$sets.attachments.Add([string]$a.name) }
    foreach ($d in @(Get-JsonValue $References 'documents' @())) {
        [void]$sets.documents.Add([string]$d.finalName)
        if (Get-JsonValue $d 'name') { [void]$sets.documents.Add([string]$d.name) }
    }
    foreach ($l in @(Get-JsonValue $References 'logos' @())) { [void]$sets.settings.Add([string]$l.name) }
    return $sets
}

function Get-OrphanClassification {
    <#
      Pure decision for each stored file (no I/O): Referenced, Unknown (name not server-generated: never
      deleted), or an unreferenced file that is Eligible for deletion or held back (TooNew, NotInSnapshot,
      ReparsePoint). Temporary files (*.tmp) are never referenced and never backed up: eligible after the
      grace period. A final file is eligible only after the grace period AND when it is in the last
      successful snapshot (so a copy exists in the repository).
    #>
    param(
        [object[]] $Files = @(),
        [Parameter(Mandatory = $true)] $ReferencedSets,
        [Parameter(Mandatory = $true)] [DateTime] $NowUtc,
        [Parameter(Mandatory = $true)] [int] $GracePeriodDays,
        $SnapshotPaths
    )
    $cutoff = $NowUtc.AddDays(-$GracePeriodDays)
    $result = @()
    foreach ($file in $Files) {
        $patterns = $script:FileFolders[$file.Folder]
        $temporary = [regex]::IsMatch($file.Name, $patterns.Temporary)
        $final = [regex]::IsMatch($file.Name, $patterns.Final)
        $state = 'Referenced'
        if (-not $temporary -and -not $final) { $state = 'Unknown' }
        elseif ($final -and $ReferencedSets[$file.Folder].Contains($file.Name)) { $state = 'Referenced' }
        elseif ($file.IsReparsePoint) { $state = 'ReparsePoint' }
        elseif ($file.LastWriteUtc -gt $cutoff -or $file.CreationUtc -gt $cutoff) { $state = 'TooNew' }
        elseif ($temporary) { $state = 'Eligible' }
        elseif ($null -eq $SnapshotPaths -or -not $SnapshotPaths.Contains('/files/' + $file.Folder + '/' + $file.Name)) { $state = 'NotInSnapshot' }
        else { $state = 'Eligible' }
        $result += [pscustomobject]@{ Folder = $file.Folder; Name = $file.Name; FullName = $file.FullName; Length = $file.Length; LastWriteUtc = $file.LastWriteUtc; Temporary = $temporary; State = $state }
    }
    return $result
}

function Invoke-OrphanFileCleanup {
    <#
      Lists the stored files, then reads the references (so a file published and committed before the query is
      seen as referenced), classifies them and, in Delete mode, deletes only Eligible files whose size and
      write time are unchanged. The caller holds the operations lock (no backup runs meanwhile). Writes a CSV
      report (folder, name, size, state, action; no content, no patient data) and returns a summary.
    #>
    param(
        [Parameter(Mandatory = $true)] $Settings,
        [Parameter(Mandatory = $true)] $Target,
        [ValidateSet('Report', 'Delete')] [string] $Mode = 'Report',
        [Parameter(Mandatory = $true)] [string] $ReportPath,
        [DateTime] $NowUtc = [DateTime]::UtcNow
    )
    $files = @(Get-StoredFiles -FilesRoot $Settings.Paths.Files)
    $references = Get-ReferencedFiles -Target $Target -PostgresBin $Settings.PostgresBin -WorkDirectory $Settings.Paths.Work
    $sets = Get-ReferencedNameSets -References $references

    $snapshotPaths = $null
    $snapshotNote = 'none'
    $backup = Read-OperationsStatus -StatusDirectory $Settings.Paths.Status -Task 'backup'
    $snapshotId = [string](Get-JsonValue $backup 'lastSuccessSnapshotId' '')
    if ($snapshotId) {
        try { $snapshotPaths = Get-SnapshotFilePaths -Settings $Settings -SnapshotId $snapshotId -Path '/files'; $snapshotNote = $snapshotId.Substring(0, 8) }
        catch { $snapshotPaths = $null; $snapshotNote = 'unavailable' }
    }

    $classified = @(Get-OrphanClassification -Files $files -ReferencedSets $sets -NowUtc $NowUtc -GracePeriodDays $Settings.OrphanGracePeriodDays -SnapshotPaths $snapshotPaths)
    $rows = @()
    $deleted = 0
    foreach ($entry in $classified) {
        $action = 'kept'
        if ($entry.State -eq 'Eligible' -and $Mode -eq 'Delete') {
            $now = Get-Item -LiteralPath $entry.FullName -ErrorAction SilentlyContinue
            if ($now -and $now.Length -eq $entry.Length -and $now.LastWriteTimeUtc -eq $entry.LastWriteUtc) {
                Remove-Item -LiteralPath $entry.FullName -Force
                $action = 'deleted'
                $deleted++
            }
            else { $action = 'changed-kept' }
        }
        if ($entry.State -ne 'Referenced') {
            $rows += [pscustomobject]@{ folder = $entry.Folder; name = $entry.Name; sizeBytes = $entry.Length; lastWriteUtc = (ConvertTo-UtcText $entry.LastWriteUtc); state = $entry.State; action = $action }
        }
    }
    $directory = Split-Path -Parent $ReportPath
    if (-not (Test-Path -LiteralPath $directory)) { New-Item -ItemType Directory -Force -Path $directory | Out-Null }
    if ($rows.Count -gt 0) { $rows | Export-Csv -LiteralPath $ReportPath -NoTypeInformation -Encoding UTF8 } else { Write-Utf8File -Path $ReportPath -Content "folder,name,sizeBytes,lastWriteUtc,state,action`r`n" }

    $count = { param($state) @($classified | Where-Object { $_.State -eq $state }).Count }
    return [pscustomobject]@{
        Mode          = $Mode
        Files         = $classified.Count
        Referenced    = (& $count 'Referenced')
        Eligible      = (& $count 'Eligible')
        TooNew        = (& $count 'TooNew')
        NotInSnapshot = (& $count 'NotInSnapshot')
        Unknown       = (& $count 'Unknown')
        ReparsePoint  = (& $count 'ReparsePoint')
        Deleted       = $deleted
        Snapshot      = $snapshotNote
        Report        = $ReportPath
    }
}

function Compare-DatabaseInventory {
    <#
      Checks a database inventory (Get-DatabaseInventory) against the one in a backup manifest: same last
      migration, same row count per table, same constraint/index/trigger/function names; plus ownership and
      validated constraints. Returns check objects (Name, Passed, Detail).
    #>
    param([Parameter(Mandatory = $true)] $Actual, $Expected, [string] $ExpectedOwner)
    $checks = @()
    $new = { param([string] $name, [bool] $passed, [string] $detail) [pscustomobject]@{ Name = $name; Passed = $passed; Detail = $detail } }
    $owner = [string](Get-JsonValue $Actual 'databaseOwner' '')
    if ($ExpectedOwner) { $checks += & $new 'Database owner' ($owner -eq $ExpectedOwner) ("owner $owner, expected $ExpectedOwner") }
    $checks += & $new 'Every object owned by the database owner' ([int]$Actual.objectsNotOwnedByDatabaseOwner -eq 0) ("{0} object(s) with another owner" -f $Actual.objectsNotOwnedByDatabaseOwner)
    $checks += & $new 'No constraint left NOT VALID' ([int]$Actual.notValidatedConstraints -eq 0) ("{0} not validated" -f $Actual.notValidatedConstraints)
    if ($null -eq $Expected) { return $checks }

    $checks += & $new 'Same last migration as the backup' ([string]$Actual.lastMigration -eq [string]$Expected.lastMigration) ("restored {0}, backup {1}" -f $Actual.lastMigration, $Expected.lastMigration)
    $expectedTables = @{}
    foreach ($p in $Expected.tables.PSObject.Properties) { $expectedTables[$p.Name] = [long]$p.Value }
    $actualTables = @{}
    foreach ($p in $Actual.tables.PSObject.Properties) { $actualTables[$p.Name] = [long]$p.Value }
    $differences = @()
    foreach ($name in ($expectedTables.Keys | Sort-Object)) {
        if (-not $actualTables.ContainsKey($name)) { $differences += "$name missing" }
        elseif ($actualTables[$name] -ne $expectedTables[$name]) { $differences += ("{0}: {1} rows, backup {2}" -f $name, $actualTables[$name], $expectedTables[$name]) }
    }
    foreach ($name in ($actualTables.Keys | Sort-Object)) { if (-not $expectedTables.ContainsKey($name)) { $differences += "$name not in the backup" } }
    $rows = [long](($expectedTables.Values | Measure-Object -Sum).Sum)
    $checks += & $new 'Row count of every table matches the backup' ($differences.Count -eq 0) $(if ($differences.Count) { ($differences | Select-Object -First 10) -join '; ' } else { "{0} tables, {1} rows" -f $expectedTables.Count, $rows })
    foreach ($kind in @('constraints', 'indexes', 'triggers', 'functions')) {
        $a = @(Get-JsonValue $Actual $kind @() | ForEach-Object { [string]$_ })
        $e = @(Get-JsonValue $Expected $kind @() | ForEach-Object { [string]$_ })
        $missing = @($e | Where-Object { $a -notcontains $_ })
        $extra = @($a | Where-Object { $e -notcontains $_ })
        $checks += & $new ("Same $kind as the backup") (($missing.Count + $extra.Count) -eq 0) $(if ($missing.Count + $extra.Count) { 'missing: ' + (($missing | Select-Object -First 5) -join ', ') + '; extra: ' + (($extra | Select-Object -First 5) -join ', ') } else { "{0} $kind" -f $e.Count })
    }
    return $checks
}

function Test-RestoredData {
    <#
      Verifies a restored database and file tree. Returns a list of checks (Name, Passed, Detail):
      - the database inventory matches the backup manifest (row count per table; constraint, index,
        trigger and function names; same last migration);
      - no constraint left NOT VALID; every object owned by the database owner (ownership preserved);
      - every referenced attachment, recorded PDF and logo exists with the stored SHA-256 and size
        (original PDFs are the backed-up bytes, never regenerated);
      - informational: pending PDFs (generated by the recovery service after start) and unreferenced files.
    #>
    param(
        [Parameter(Mandatory = $true)] $Target,
        [Parameter(Mandatory = $true)] [string] $PostgresBin,
        [Parameter(Mandatory = $true)] [string] $FilesRoot,
        [Parameter(Mandatory = $true)] [string] $WorkDirectory,
        $Manifest,
        [string] $ExpectedOwner
    )
    $checks = New-Object System.Collections.Generic.List[object]
    $add = { param([string] $name, [bool] $passed, [string] $detail) $checks.Add([pscustomobject]@{ Name = $name; Passed = $passed; Detail = $detail }) }

    $inventory = Get-DatabaseInventory -Target $Target -PostgresBin $PostgresBin -WorkDirectory $WorkDirectory
    $expected = $(if ($Manifest) { $Manifest.inventory } else { $null })
    foreach ($check in @(Compare-DatabaseInventory -Actual $inventory -Expected $expected -ExpectedOwner $ExpectedOwner)) { $checks.Add($check) }

    $references = Get-ReferencedFiles -Target $Target -PostgresBin $PostgresBin -WorkDirectory $WorkDirectory
    $verify = {
        param([string] $folder, [string] $name, [string] $sha, $size)
        $path = Join-Path (Join-Path $FilesRoot $folder) $name
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return "$folder/$name missing" }
        $item = Get-Item -LiteralPath $path
        if ($null -ne $size -and [long]$item.Length -ne [long]$size) { return "$folder/$name size $($item.Length), expected $size" }
        $actual = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($sha -and $actual -ne $sha.ToLowerInvariant()) { return "$folder/$name SHA-256 mismatch" }
        return $null
    }
    $attachments = @(Get-JsonValue $references 'attachments' @())
    $problems = @($attachments | ForEach-Object { & $verify 'attachments' $_.name $_.sha256 $_.size } | Where-Object { $_ })
    & $add 'Every attachment exists with its SHA-256 and size (including logically removed ones)' ($problems.Count -eq 0) $(if ($problems.Count) { ($problems | Select-Object -First 5) -join '; ' } else { "{0} file(s)" -f $attachments.Count })
    $documents = @(Get-JsonValue $references 'documents' @())
    $recorded = @($documents | Where-Object { Get-JsonValue $_ 'name' })
    $pending = @($documents | Where-Object { -not (Get-JsonValue $_ 'name') })
    $problems = @($recorded | ForEach-Object { & $verify 'documents' $_.name $_.sha256 $_.size } | Where-Object { $_ })
    & $add 'Every recorded PDF exists with its original SHA-256 and size' ($problems.Count -eq 0) $(if ($problems.Count) { ($problems | Select-Object -First 5) -join '; ' } else { "{0} PDF(s)" -f $recorded.Count })
    $logos = @(Get-JsonValue $references 'logos' @())
    $problems = @($logos | ForEach-Object { & $verify 'settings' $_.name $_.sha256 $null } | Where-Object { $_ })
    & $add 'Every referenced logo exists with its SHA-256 (settings and document snapshots)' ($problems.Count -eq 0) $(if ($problems.Count) { ($problems | Select-Object -First 5) -join '; ' } else { "{0} logo file(s)" -f $logos.Count })
    & $add 'Pending PDFs (generated by the recovery service after start; informational)' $true ("{0} pending" -f $pending.Count)

    $sets = Get-ReferencedNameSets -References $references
    $stored = @(Get-StoredFiles -FilesRoot $FilesRoot)
    $unreferenced = @($stored | Where-Object { -not $sets[$_.Folder].Contains($_.Name) })
    & $add 'Unreferenced files (harmless extras; informational)' $true ("{0} file(s)" -f $unreferenced.Count)
    return $checks.ToArray()
}

# ---- Daily checks -----------------------------------------------------------------------------------

function Get-DiskSpaceWarnings {
    # 'disk_space_low' when a local drive holding one of the paths is below the minimum (GB or percent).
    param([Parameter(Mandatory = $true)] [string[]] $Paths, [double] $MinimumFreeGb = 10, [double] $MinimumFreePercent = 10)
    $report = @()
    $seen = @{}
    foreach ($path in $Paths) {
        if ([string]::IsNullOrWhiteSpace($path) -or $path.StartsWith('\\')) { continue }
        $root = [System.IO.Path]::GetPathRoot([System.IO.Path]::GetFullPath($path))
        if ($seen.ContainsKey($root)) { continue }
        $seen[$root] = $true
        try { $drive = New-Object System.IO.DriveInfo($root) } catch { continue }
        if (-not $drive.IsReady) { $report += [pscustomobject]@{ Drive = $root; FreeGb = $null; FreePercent = $null; Low = $true }; continue }
        $freeGb = [math]::Round($drive.AvailableFreeSpace / 1GB, 1)
        $percent = [math]::Round(100.0 * $drive.AvailableFreeSpace / $drive.TotalSize, 1)
        $report += [pscustomobject]@{ Drive = $root; FreeGb = $freeGb; FreePercent = $percent; Low = ($freeGb -lt $MinimumFreeGb -or $percent -lt $MinimumFreePercent) }
    }
    return $report
}

function Get-CertificateState {
    # For each thumbprint in LocalMachine\My: 'certificate_missing', 'certificate_expired', 'certificate_expiring' or 'ok'.
    param([string[]] $Thumbprints = @(), [int] $WarningDays = 30, [DateTime] $NowUtc = [DateTime]::UtcNow)
    $report = @()
    foreach ($thumbprint in $Thumbprints) {
        if (-not $thumbprint) { continue }
        $cert = Get-Item -LiteralPath ('Cert:\LocalMachine\My\' + $thumbprint) -ErrorAction SilentlyContinue
        if ($null -eq $cert) { $report += [pscustomobject]@{ Thumbprint = $thumbprint; NotAfterUtc = $null; State = 'certificate_missing' }; continue }
        $notAfter = $cert.NotAfter.ToUniversalTime()
        $state = $(if ($notAfter -le $NowUtc) { 'certificate_expired' } elseif ($notAfter -le $NowUtc.AddDays($WarningDays)) { 'certificate_expiring' } else { 'ok' })
        $report += [pscustomobject]@{ Thumbprint = $thumbprint; NotAfterUtc = $notAfter; State = $state }
    }
    return $report
}

function Remove-OldOperationLogs {
    # Deletes transcripts and reports older than the retention in logs\install, logs\deploy, logs\maintenance only
    # (the API's own log files are rotated by Serilog). Returns the number of files removed.
    param([Parameter(Mandatory = $true)] [string] $LogsRoot, [Parameter(Mandatory = $true)] [int] $RetentionDays, [DateTime] $NowUtc = [DateTime]::UtcNow)
    if ($RetentionDays -lt 30) { throw 'Log retention must be at least 30 days.' }
    $cutoff = $NowUtc.AddDays(-$RetentionDays)
    $removed = 0
    foreach ($folder in @('install', 'deploy', 'maintenance')) {
        $path = Join-Path $LogsRoot $folder
        if (-not (Test-Path -LiteralPath $path -PathType Container)) { continue }
        foreach ($file in (New-Object System.IO.DirectoryInfo($path)).EnumerateFiles()) {
            if ($file.Extension -notin @('.log', '.csv', '.json', '.txt')) { continue }
            if ($file.LastWriteTimeUtc -lt $cutoff) { $file.Delete(); $removed++ }
        }
    }
    return $removed
}

Export-ModuleMember -Function *
