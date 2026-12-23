[CmdletBinding()]
param(
    [string]$ConfigPath,
    [string[]]$TableName,
    [switch]$ValidateOnly,
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'SharedClasses.ps1')

if ([string]::IsNullOrWhiteSpace($ConfigPath)) {
    $ConfigPath = Join-Path $PSScriptRoot 'LubanExcelToCsv.json'
}

function Get-NormalizedFieldName {
    param([AllowEmptyString()][string]$Name)

    if ($null -eq $Name) { return '' }
    return ([regex]::Replace($Name.ToLowerInvariant(), '[^a-z0-9]', ''))
}

function Get-ContentHash {
    param([string]$Path)

    $stream = [IO.File]::OpenRead($Path)
    try {
        $algorithm = [System.Security.Cryptography.SHA256]::Create()
        try { return [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-', '') }
        finally { $algorithm.Dispose() }
    }
    finally { $stream.Dispose() }
}

function ConvertTo-CsvField {
    param([AllowNull()]$Value)

    if ($null -eq $Value) { return '' }
    $text = [string]$Value
    if ($text.Contains('"')) { $text = $text.Replace('"', '""') }
    if ($text.IndexOfAny([char[]]@(',', '"', "`r", "`n")) -ge 0) {
        return '"' + $text + '"'
    }
    return $text
}

function Read-CsvTemplate {
    param([string]$Path)

    Add-Type -AssemblyName Microsoft.VisualBasic
    $parser = [Microsoft.VisualBasic.FileIO.TextFieldParser]::new($Path)
    try {
        $parser.TextFieldType = [Microsoft.VisualBasic.FileIO.FieldType]::Delimited
        $parser.SetDelimiters(',')
        $parser.HasFieldsEnclosedInQuotes = $true
        $rows = @()
        for ($index = 0; $index -lt 3; $index++) {
            if ($parser.EndOfData) {
                throw "CSV template must contain description, type and field-name rows: $Path"
            }
            $rows += ,$parser.ReadFields()
        }
        return ,$rows
    }
    finally {
        $parser.Close()
    }
}

function Convert-CellValue {
    param(
        [AllowNull()]$Value,
        [string]$TargetType
    )

    $type = $TargetType.Trim().ToLowerInvariant()
    if ($null -eq $Value -or ([string]$Value).Length -eq 0) {
        if ($type -in @('int', 'long', 'float', 'double')) { return '0' }
        return ''
    }

    if ($Value -is [bool]) {
        if ($type -in @('int', 'long', 'float', 'double')) {
            return $(if ($Value) { '1' } else { '0' })
        }
        return $Value.ToString().ToUpperInvariant()
    }

    $culture = [System.Globalization.CultureInfo]::InvariantCulture
    switch ($type) {
        'int' { return ([Convert]::ToInt32($Value, $culture)).ToString($culture) }
        'long' { return ([Convert]::ToInt64($Value, $culture)).ToString($culture) }
        'float' { return ([Convert]::ToDouble($Value, $culture)).ToString('G15', $culture) }
        'double' { return ([Convert]::ToDouble($Value, $culture)).ToString('G15', $culture) }
        default { return [string]$Value }
    }
}

function Convert-LubanType {
    param([string]$TypeName)

    $type = $TypeName.Trim().ToLowerInvariant()
    if ($type -eq 'bool') { return 'int' }
    if ($type -in @('int', 'long', 'float', 'double', 'string')) { return $type }
    throw "Unsupported Luban field type: $TypeName"
}

function New-SpreadsheetApplication {
    foreach ($programId in @('Excel.Application', 'ket.Application')) {
        try {
            $application = New-Object -ComObject $programId
            Write-Host "Spreadsheet application: $programId"
            return $application
        }
        catch {
            continue
        }
    }
    throw 'Microsoft Excel or WPS Spreadsheets is required to convert XLSX files.'
}

function Get-SharedSyncPlan {
    param([string]$Source, [string]$Target, [string]$Workbooks, [string]$Classes)

    $manifestName = 'ConfigVersion.json'
    $manifestPath = Join-Path $Source $manifestName
    if (-not [IO.File]::Exists($manifestPath)) {
        throw "Run Luban gen.bat first. Missing: $manifestPath"
    }
    $bytes = [IO.File]::ReadAllBytes($manifestPath)
    $manifest = [Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json
    [string[]]$names = @($manifest.Tables.PSObject.Properties | ForEach-Object { $_.Name })
    [Array]::Sort($names, [StringComparer]::Ordinal)
    $files = @(Get-ChildItem -LiteralPath $Source -File -Filter '*.json' -Force)
    if (!$names.Count -or $files.Count -ne ($names.Count + 1)) {
        throw "The output JSON set does not match $manifestPath"
    }

    $changes = [ordered]@{}
    $tables = [ordered]@{}
    $inputText = [Text.StringBuilder]::new()
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        foreach ($name in $names) {
            if ($name -cnotmatch '\A[a-z0-9_]+\.json\z' -or $name.Length -gt 128 -or $files.Name -cnotcontains $name) {
                throw "Invalid or missing JSON table: $name"
            }
            $data = [IO.File]::ReadAllBytes((Join-Path $Source $name))
            $tables[$name] = $data
            $hash = [BitConverter]::ToString($sha.ComputeHash($data)).Replace('-', '')
            if ($hash -cne $manifest.Tables.$name) { throw "Luban SHA256 mismatch: $name" }
            [void]$inputText.Append($name).Append(':').Append($hash).Append([char]10)
            $dest = Join-Path $Target $name
            if (![IO.File]::Exists($dest) -or (Get-ContentHash $dest) -cne $hash) {
                $changes[$name] = $data
            }
        }
        $version = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($inputText.ToString()))).Replace('-', '')
        if ($version -cne $manifest.Version) { throw "Invalid aggregate version in $manifestPath" }

        # Only retire unmodified files tracked by the previous package.
        $oldManifest = Join-Path $Target $manifestName
        if ([IO.Directory]::Exists($Target)) {
            $old = $null
            foreach ($file in Get-ChildItem -LiteralPath $Target -File -Filter '*.json' -Force) {
                if ($file.Name -ceq $manifestName -or $names -ccontains $file.Name) { continue }
                if (!$old -and [IO.File]::Exists($oldManifest)) {
                    $old = Get-Content -LiteralPath $oldManifest -Raw -Encoding UTF8 | ConvertFrom-Json
                }
                $entry = if ($old) { $old.Tables.PSObject.Properties[$file.Name] }
                if (!$entry -or $entry.Value -cne (Get-ContentHash $file.FullName)) {
                    throw "Untracked or modified JSON in Shared. Review before syncing: $($file.FullName)"
                }
                $changes[$file.Name] = $null
            }
        }
        if (![IO.File]::Exists($oldManifest) -or (Get-ContentHash $oldManifest) -cne [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '')) {
            $changes[$manifestName] = $bytes
        }
    }
    finally { $sha.Dispose() }

    Write-Host "Shared: $Source -> $Target"
    Write-Host "Version: $version ($($names.Count) tables)"
    foreach ($name in $changes.Keys) {
        if ($null -eq $changes[$name]) { Write-Host "Retire: $name" }
        else { Write-Host "Sync: $name" }
    }
    $plan = Get-SharedClassPlan $tables $Workbooks $Classes $changes $Target
    Write-Host "Shared class files changed: $($plan.Count)"
    foreach ($name in $changes.Keys) { $plan[(Join-Path $Target $name)] = $changes[$name] }
    return $plan
}

function Invoke-SharedSync {
    param([string]$Target, $Changes)

    if (!$Changes.Count) { Write-Host 'Shared JSON and classes are up to date.'; return }
    [void][IO.Directory]::CreateDirectory($Target)
    $backup = [ordered]@{}
    $suffix = '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        # Apply verified bytes in order, publishing the version file last.
        foreach ($dest in $Changes.Keys) {
            $temp = $dest + $suffix
            $previous = $null
            if ([IO.File]::Exists($dest)) { $previous = [IO.File]::ReadAllBytes($dest) }
            try {
                if ($null -eq $Changes[$dest]) { [IO.File]::Delete($dest) }
                else {
                    [IO.File]::WriteAllBytes($temp, $Changes[$dest])
                    if ($null -eq $previous) { [IO.File]::Move($temp, $dest) }
                    else { [IO.File]::Replace($temp, $dest, $temp + '.bak') }
                }
                $backup[$dest] = $previous
            }
            finally {
                [IO.File]::Delete($temp)
                [IO.File]::Delete($temp + '.bak')
            }
        }
    }
    catch {
        foreach ($dest in $backup.Keys) {
            if ($null -eq $backup[$dest]) { [IO.File]::Delete($dest) }
            else { [IO.File]::WriteAllBytes($dest, $backup[$dest]) }
        }
        throw
    }
}

$resolvedConfigPath = (Resolve-Path -LiteralPath $ConfigPath).Path
$config = Get-Content -LiteralPath $resolvedConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json
$sourceDirectory = [System.IO.Path]::GetFullPath([string]$config.paths.sourceExcelDirectory)
$excelCopyDirectory = [System.IO.Path]::GetFullPath([string]$config.paths.excelCopyDirectory)
$csvOutputDirectory = [System.IO.Path]::GetFullPath([string]$config.paths.csvOutputDirectory)

if (-not (Test-Path -LiteralPath $sourceDirectory -PathType Container)) {
    throw "Source Excel directory does not exist: $sourceDirectory"
}
if (-not (Test-Path -LiteralPath $csvOutputDirectory -PathType Container)) {
    throw "CSV output directory does not exist: $csvOutputDirectory"
}
$outputDirectory = Join-Path (Split-Path $sourceDirectory -Parent) 'output'
$sharedDirectory = Join-Path (Split-Path $csvOutputDirectory -Parent) 'Shared'
$serverTables = @($config.tables)
$enabledTables = @($serverTables | Where-Object { $_.enabled })
$syncShared = !$TableName
if ($TableName) {
    $requestedNames = @($TableName | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ } | Select-Object -Unique)
    foreach ($name in $requestedNames) {
        if (@($serverTables | Where-Object { $_.name -eq $name }).Count -eq 1) { continue }
        if ($name -notmatch '^[a-z0-9_]+$' -or ![IO.File]::Exists((Join-Path $outputDirectory "$($name.ToLowerInvariant()).json"))) {
            throw "Unknown or duplicate table name '$name'."
        }
        # A shared version must always be synchronized as one complete package.
        $syncShared = $true
    }
    $enabledTables = @($serverTables | Where-Object { $_.name -in $requestedNames })
}
if ($syncShared) {
    $classes = Join-Path (Split-Path (Split-Path $csvOutputDirectory -Parent) -Parent) 'src/Game/Datas/Excels'
    $changes = Get-SharedSyncPlan $outputDirectory $sharedDirectory $sourceDirectory $classes
}

Write-Host "Source: $sourceDirectory"
Write-Host "Workbook copies: $excelCopyDirectory"
Write-Host "CSV output: $csvOutputDirectory"
Write-Host "Server CSV tables: $(@($enabledTables | ForEach-Object { $_.name }) -join ', ')"

# Compare before opening Excel. The workbook copy is updated after a successful export.
$pending = @(foreach ($table in $enabledTables) {
    if ($table.name -ne 'TrapGrid' -and [IO.File]::Exists((Join-Path $outputDirectory "$($table.name.ToLowerInvariant()).json"))) {
        throw "Table '$($table.name)' is already in Luban output. Remove its CSV mapping."
    }
    $sourceWorkbook = Join-Path $sourceDirectory ([string]$table.workbook)
    $copiedWorkbook = Join-Path $excelCopyDirectory ([string]$table.workbook)
    $outputCsv = Join-Path $csvOutputDirectory ([string]$table.outputCsv)
    if (-not (Test-Path -LiteralPath $sourceWorkbook -PathType Leaf)) {
        throw "Source workbook does not exist for table '$($table.name)': $sourceWorkbook"
    }

    $reason = if ($Force) { 'forced' }
    elseif (-not (Test-Path -LiteralPath $outputCsv -PathType Leaf)) { 'CSV missing' }
    elseif (-not (Test-Path -LiteralPath $copiedWorkbook -PathType Leaf)) { 'workbook copy missing' }
    elseif ((Get-ContentHash $sourceWorkbook) -cne (Get-ContentHash $copiedWorkbook)) {
        'source workbook changed'
    }
    else { $null }

    if ($reason) {
        Write-Host "Export: $($table.name) ($reason)"
        [PSCustomObject]@{
            Table = $table
            SourceWorkbook = $sourceWorkbook
            CopiedWorkbook = $copiedWorkbook
            OutputCsv = $outputCsv
        }
    }
    else {
        Write-Host "Skipped: $($table.name) (unchanged)"
    }
})
if ($ValidateOnly) {
    Write-Host 'Validation completed. No files changed.'
    return
}
$skipped = $enabledTables.Count - $pending.Count
if ($pending.Count -eq 0) {
    if ($syncShared) { Invoke-SharedSync -Target $sharedDirectory -Changes $changes }
    Write-Host "Completed: 0 exported, $skipped skipped."
    return
}
[System.IO.Directory]::CreateDirectory($excelCopyDirectory) | Out-Null

$application = New-SpreadsheetApplication
$application.Visible = $false
$application.DisplayAlerts = $false

try {
    foreach ($entry in $pending) {
        $table = $entry.Table
        $copiedWorkbook = $entry.CopiedWorkbook
        $outputCsv = $entry.OutputCsv

        $existingMetadata = @{}
        $useWorkbookSchema = $table.PSObject.Properties['useWorkbookSchema']
        if ($useWorkbookSchema -and $useWorkbookSchema.Value -eq $true) {
            Write-Host "Using workbook metadata for '$($table.name)'."
        }
        elseif (Test-Path -LiteralPath $outputCsv -PathType Leaf) {
            $templateRows = Read-CsvTemplate -Path $outputCsv
            $descriptions = $templateRows[0]
            $types = $templateRows[1]
            $fields = $templateRows[2]
            if ($descriptions.Count -ne $types.Count -or $types.Count -ne $fields.Count) {
                throw "The first three rows have different column counts: $outputCsv"
            }

            for ($index = 0; $index -lt $fields.Count; $index++) {
                $normalized = Get-NormalizedFieldName ([string]$fields[$index])
                $existingMetadata[$normalized] = [PSCustomObject]@{
                    Field = [string]$fields[$index]
                    Type = [string]$types[$index]
                    Description = [string]$descriptions[$index]
                }
            }
        }
        else {
            Write-Host "CSV template not found; creating a new file from workbook metadata: $outputCsv"
        }

        $stagedWorkbook = Join-Path $excelCopyDirectory ('.export-' + [Guid]::NewGuid().ToString('N') + [IO.Path]::GetExtension($copiedWorkbook))
        $temporaryCsv = "$outputCsv.$([Guid]::NewGuid().ToString('N')).tmp"
        $workbook = $null
        try {
            Copy-Item -LiteralPath $entry.SourceWorkbook -Destination $stagedWorkbook
            $workbook = $application.Workbooks.Open($stagedWorkbook, 0, $true)
            $worksheet = $workbook.Worksheets.Item([string]$table.worksheet)
            $usedRange = $worksheet.UsedRange
            $lastUsedRow = $usedRange.Row + $usedRange.Rows.Count - 1
            $lastUsedColumn = $usedRange.Column + $usedRange.Columns.Count - 1
            # Three-row Luban metadata uses ## in row 3; older tables may have ##group plus ##comment.
            $thirdRowMarker = ([string]$worksheet.Cells.Item(3, 1).Text).Trim()
            $descriptionRow = if ($thirdRowMarker -in @('##', '##comment')) { 3 } else { 4 }
            $firstDataRow = $descriptionRow + 1
            $seenSourceFields = @{}
            $outputDescriptions = @()
            $outputTypes = @()
            $outputFields = @()
            $columnMappings = @()
            for ($column = 1; $column -le $lastUsedColumn; $column++) {
                $sourceName = [string]$worksheet.Cells.Item(1, $column).Text
                if ($sourceName -eq '##var' -or [string]::IsNullOrWhiteSpace($sourceName)) { continue }
                $normalized = Get-NormalizedFieldName $sourceName
                if ($seenSourceFields.ContainsKey($normalized)) {
                    throw "Duplicate source field '$sourceName' in workbook: $copiedWorkbook"
                }
                $seenSourceFields[$normalized] = $true

                $sourceType = Convert-LubanType ([string]$worksheet.Cells.Item(2, $column).Text)
                $sourceDescription = [string]$worksheet.Cells.Item($descriptionRow, $column).Text
                if ($existingMetadata.ContainsKey($normalized)) {
                    $metadata = $existingMetadata[$normalized]
                    $outputFields += $metadata.Field
                    $outputTypes += $metadata.Type
                    $outputDescriptions += $(if ([string]::IsNullOrWhiteSpace($sourceDescription)) {
                        $metadata.Description
                    } else {
                        $sourceDescription
                    })
                }
                else {
                    $outputFields += $sourceName
                    $outputTypes += $sourceType
                    $outputDescriptions += $sourceDescription
                }
                $columnMappings += $column
            }

            if ($columnMappings.Count -eq 0) {
                throw "No exportable fields found in '$($table.name)' worksheet '$($table.worksheet)'."
            }

            $descriptions = $outputDescriptions
            $types = $outputTypes
            $fields = $outputFields
            $templateRows = @($descriptions, $types, $fields)

            $writer = [System.IO.StreamWriter]::new(
                $temporaryCsv,
                $false,
                [System.Text.UTF8Encoding]::new($false))
            try {
                foreach ($headerRow in $templateRows) {
                    $writer.WriteLine((@($headerRow | ForEach-Object { ConvertTo-CsvField $_ }) -join ','))
                }

                $writtenRows = 0
                $skipCommentRows = $table.PSObject.Properties['skipCommentRows']
                if ($firstDataRow -le $lastUsedRow) {
                    $dataColumnCount = $columnMappings[$columnMappings.Count - 1]
                    $dataRowCount = $lastUsedRow - $firstDataRow + 1
                    Write-Host "Reading $($table.name): $dataRowCount worksheet data rows"
                    # Reading Value2 for the whole range avoids a COM call for each cell.
                    $dataRange = $worksheet.Range(
                        $worksheet.Cells.Item($firstDataRow, 1),
                        $worksheet.Cells.Item($lastUsedRow, $dataColumnCount))
                    $data = $dataRange.Value2
                    $firstRowIndex = $data.GetLowerBound(0)
                    $firstColumnIndex = $data.GetLowerBound(1)
                    for ($row = $firstRowIndex; $row -le $data.GetUpperBound(0); $row++) {
                        if ($skipCommentRows -and $skipCommentRows.Value -eq $true -and
                            ([string]$data[$row, $firstColumnIndex]).Trim().StartsWith('##')) { continue }
                        $keyValue = $data[$row, ($firstColumnIndex + $columnMappings[0] - 1)]
                        if ($null -eq $keyValue -or ([string]$keyValue).Trim().Length -eq 0) { continue }

                        $values = for ($index = 0; $index -lt $fields.Count; $index++) {
                            $value = $data[$row, ($firstColumnIndex + $columnMappings[$index] - 1)]
                            try {
                                ConvertTo-CsvField (Convert-CellValue -Value $value -TargetType ([string]$types[$index]))
                            }
                            catch {
                                $worksheetRow = $firstDataRow + $row - $firstRowIndex
                                throw "Workbook '$($table.workbook)', sheet '$($table.worksheet)', row ${worksheetRow}, field '$($fields[$index])': cannot convert '$value' to '$($types[$index])'. $($_.Exception.Message)"
                            }
                        }
                        $writer.WriteLine(($values -join ','))
                        $writtenRows++
                    }
                }
            }
            finally {
                $writer.Dispose()
            }
            $workbook.Close($false)
            [System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($workbook) | Out-Null
            $workbook = $null

            $backupCsv = "$outputCsv.$([Guid]::NewGuid().ToString('N')).bak"
            try {
                if (Test-Path -LiteralPath $outputCsv -PathType Leaf) {
                    if ((Get-ContentHash $temporaryCsv) -cne (Get-ContentHash $outputCsv)) {
                        [System.IO.File]::Replace($temporaryCsv, $outputCsv, $backupCsv)
                    }
                }
                else {
                    [System.IO.File]::Move($temporaryCsv, $outputCsv)
                }
            }
            catch {
                if (Test-Path -LiteralPath $temporaryCsv) {
                    [System.IO.File]::Delete($temporaryCsv)
                }
                throw
            }
            finally {
                if (Test-Path -LiteralPath $backupCsv) {
                    [System.IO.File]::Delete($backupCsv)
                }
            }
            if (-not (Test-Path -LiteralPath $copiedWorkbook -PathType Leaf) -or
                (Get-ContentHash $stagedWorkbook) -cne (Get-ContentHash $copiedWorkbook)) {
                Copy-Item -LiteralPath $stagedWorkbook -Destination $copiedWorkbook -Force
            }
            Write-Host "Converted: $copiedWorkbook -> $outputCsv ($writtenRows data rows)"
        }
        finally {
            if ($null -ne $workbook) {
                $workbook.Close($false)
                [System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($workbook) | Out-Null
            }
            [IO.File]::Delete($temporaryCsv)
            [IO.File]::Delete($stagedWorkbook)
        }
    }
}
finally {
    $application.Quit()
    [System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($application) | Out-Null
    [GC]::Collect()
    [GC]::WaitForPendingFinalizers()
}

if ($syncShared) { Invoke-SharedSync -Target $sharedDirectory -Changes $changes }
Write-Host "Completed: $($pending.Count) exported, $skipped skipped."
