[CmdletBinding()]
param(
    [string]$ConfigPath,
    [string[]]$TableName,
    [switch]$ValidateOnly,
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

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
        try { return [Convert]::ToBase64String($algorithm.ComputeHash($stream)) }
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
# Shared tables come from Luban JSON. Never regenerate a second runtime copy as CSV.
$sharedDirectory = Join-Path (Split-Path $csvOutputDirectory -Parent) 'Shared'
$manifest = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $sharedDirectory 'ConfigVersion.json') | ConvertFrom-Json
$sharedNames = @($manifest.Tables.PSObject.Properties.Name)
$serverTables = @($config.tables | Where-Object { "$($_.name).json" -notin $sharedNames })
$enabledTables = @($serverTables | Where-Object { $_.enabled })
if ($TableName) {
    $requestedNames = @($TableName | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ } | Select-Object -Unique)
    foreach ($name in $requestedNames) {
        if ("$name.json" -in $sharedNames) { throw "$name is a shared table. Export with Luban instead." }
        if (@($serverTables | Where-Object { $_.name -eq $name }).Count -ne 1) {
            throw "Unknown or duplicate table name '$name'. Add it to $resolvedConfigPath first."
        }
    }
    $enabledTables = @($serverTables | Where-Object { $_.name -in $requestedNames })
}
if ($enabledTables.Count -eq 0) {
    throw 'No enabled tables were found in the conversion configuration.'
}

Write-Host "Source: $sourceDirectory"
Write-Host "Workbook copies: $excelCopyDirectory"
Write-Host "CSV output: $csvOutputDirectory"
Write-Host "Selected tables: $($enabledTables.name -join ', ')"

# Compare before opening Excel. The workbook copy is updated after a successful export.
$pending = @(foreach ($table in $enabledTables) {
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
    Write-Host 'Validation completed. No workbook was opened, copied or exported.'
    return
}
$skipped = $enabledTables.Count - $pending.Count
if ($pending.Count -eq 0) {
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

Write-Host "Completed: $($pending.Count) exported, $skipped skipped."
