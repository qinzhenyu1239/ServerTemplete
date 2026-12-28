# Build a write plan only. The caller commits source files and the package together.
function Get-LubanColumnTypes([string]$Path) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        function Read-XmlPart([string]$Name) {
            $reader = [IO.StreamReader]::new($zip.GetEntry($Name).Open())
            try { [xml]$reader.ReadToEnd() } finally { $reader.Dispose() }
        }
        $strings = @()
        if ($zip.GetEntry('xl/sharedStrings.xml')) {
            $strings = @((Read-XmlPart 'xl/sharedStrings.xml').DocumentElement.ChildNodes | ForEach-Object { $_.InnerText })
        }
        $sheet = Read-XmlPart 'xl/worksheets/sheet1.xml'
        $names = @{}
        $types = @{}
        foreach ($row in $sheet.worksheet.sheetData.row | Select-Object -First 2) {
            foreach ($cell in $row.c) {
                $column = $cell.r -replace '[0-9]', ''
                $value = $cell.InnerText.Trim()
                if ($cell.GetAttribute('t') -eq 's') { $value = $strings[[int]$value].Trim() }
                if ($row.r -eq '1') { $names[$column] = $value }
                elseif ($names[$column]) { $types[$names[$column]] = $value }
            }
        }
        return $types
    }
    finally { $zip.Dispose() }
}

function Get-SharedFields([byte[]]$Bytes) {
    $rows = [Text.Encoding]::UTF8.GetString($Bytes) | ConvertFrom-Json
    $fields = [ordered]@{}
    foreach ($row in $rows.PSObject.Properties) {
        foreach ($field in $row.Value.PSObject.Properties) {
            if (!$fields.Contains($field.Name) -or $null -eq $fields[$field.Name]) {
                $fields[$field.Name] = $field.Value
            }
        }
    }
    return $fields
}

function Get-SharedClassPlan($Tables, [string]$Workbooks, [string]$Classes, $JsonChanges, [string]$Target) {
    $changes = [ordered]@{}
    $books = @{}
    foreach ($file in Get-ChildItem -LiteralPath $Workbooks -Filter '*.xlsx' -File) { $books[$file.BaseName] = $file }
    $sources = @{}
    foreach ($file in Get-ChildItem -LiteralPath $Classes -Filter '*.cs' -File) { $sources[$file.BaseName] = $file }
    $utf8 = [Text.UTF8Encoding]::new($false, $true)
    foreach ($entry in $Tables.Keys) {
        $name = [IO.Path]::GetFileNameWithoutExtension($entry)
        $fields = Get-SharedFields $Tables[$entry]
        if ($JsonChanges -and $JsonChanges.Contains($entry)) {
            $previous = Join-Path $Target $entry
            if ([IO.File]::Exists($previous)) {
                $old = Get-SharedFields ([IO.File]::ReadAllBytes($previous))
                foreach ($key in $old.Keys) {
                    if (!$fields.Contains($key)) {
                        Write-Warning "Removed from JSON: $name.$key (C# field retained)"
                    }
                    elseif ($null -ne $old[$key] -and $null -ne $fields[$key] -and
                        $old[$key].GetType() -ne $fields[$key].GetType()) {
                        Write-Warning "Review $name.$key sample type: $($old[$key].GetType().Name) -> $($fields[$key].GetType().Name)"
                    }
                }
            }
        }
        $book = $books[$name]
        $sourceFile = $sources[$name]
        $class = if ($sourceFile) { $sourceFile.BaseName } elseif ($book) { $book.BaseName } else {
            $name.Substring(0,1).ToUpperInvariant() + $name.Substring(1)
        }
        if ($class -cnotmatch '^[A-Za-z_][A-Za-z_0-9]*$') { throw "Invalid class name: $class" }
        $dest = Join-Path $Classes "$class.cs"
        $existing = @{}
        $newline = "`n"
        if ($sourceFile) {
            $code = $utf8.GetString([IO.File]::ReadAllBytes($dest))
            if ($code.Contains("`r`n")) { $newline = "`r`n" }
            if ($code -cnotmatch "\bpublic\s+class\s+$class\s*\{") { throw "Unexpected class layout: $dest" }
            foreach ($match in [regex]::Matches($code, '(?m)^\s*public\s+([\w.]+)\s+@?(\w+)\s*;')) {
                $existing[$match.Groups[2].Value] = $match.Groups[1].Value
            }
        }
        else {
            Write-Host "New class: $class"
            $code = "namespace Game.Datas.Excels;`n`n[System.Serializable]`npublic class $class`n{`n}"
        }
        $missing = @($fields.Keys | Where-Object { !$existing.ContainsKey($_) })
        if (!$missing.Count -and $sourceFile) { continue }
        $types = if ($book) { Get-LubanColumnTypes $book.FullName } else { @{} }
        # A column named Count (e.g. SkillUpgrade.Count) shadows the dictionary property.
        if (!$fields.psbase.Count) {
            if (!$types['ID']) { throw "Cannot infer empty table schema: $name" }
            $missing = @($types.Keys | Where-Object { $_ -ne '##var' -and !$existing.ContainsKey($_) } | Sort-Object)
        }
        $lines = foreach ($key in $missing) {
            if ($key -cnotmatch '^[A-Za-z_][A-Za-z_0-9]*$') { throw "Invalid C# field: $class.$key" }
            $value = $fields[$key]
            $type = switch ($types[$key]) {
                'int' { 'int' }
                'long' { 'long' }
                'float' { 'float' }
                'double' { 'double' }
                'bool' { 'bool' }
                'string' { 'string' }
                default {
                    if ($value -is [string]) { 'string' }
                    elseif ($value -is [bool]) { 'bool' }
                    elseif ($value -is [int] -or $value -is [long]) { 'long' }
                    elseif ($value -is [double]) { 'double' }
                    else { 'System.Text.Json.JsonElement' }
                }
            }
            Write-Host "Add: $class.$key ($type)"
            $member = if ($key -ceq $class) { $key.ToLowerInvariant() } else { $key }
            if ($member -cmatch '^[a-z]') { $member = "@$member" }
            "    public $type $member;"
        }
        $end = [regex]::Match($code, '(?m)^[ \t]*\}\s*(?:\}\s*)?\z')
        if (!$end.Success) { throw "Cannot locate class end: $dest" }
        $code = $code.Insert($end.Index, ($lines -join $newline) + $newline)
        $changes[$dest] = $utf8.GetBytes($code)
    }
    return $changes
}
