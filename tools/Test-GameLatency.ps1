# Check each TCP handler against the client-side latency budget. Run on a
# completed cap50 directory with a summary.csv and the five client logs.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Round,
    [double] $BudgetMs = 100,
    [int] $ExpectedPlayers = 50000,
    [string] $Csv
)
$ErrorActionPreference = 'Stop'
$summary = Import-Csv -LiteralPath (Join-Path $Round 'summary.csv')
$measurements = @{}
foreach ($row in $summary) {
    if ($row.op -eq 'TOTAL') { continue }
    $key = if ($row.op -eq 'Auth') { 'ReqGameAuthenticate' } else { $row.op }
    if ($measurements.ContainsKey($key)) { throw "Duplicate measurements for $key" }
    $measurements[$key] = $row
}
$controllers = Join-Path $PSScriptRoot '../GameServer/src/Game/Entries/Controllers'
$routes = foreach ($source in Get-ChildItem $controllers -Filter '*.cs' -Recurse) {
    $code = (Get-Content $source.FullName -Raw) -replace '(?s)/\*.*?\*/','' -replace '(?m)//.*$',''
    foreach ($match in [regex]::Matches($code, '\[RequestMapping[^\]]*\][^;{}]*?\b(Req[A-Z]\w+)\s+\w+')) {
        $match.Groups[1].Value
    }
}
if (!$routes) { throw 'No game routes found' }
$results = foreach ($op in ($routes + @($measurements.Keys) | Sort-Object -Unique)) {
    $row = $measurements[$op]
    $status = 'UNMEASURED'
    $p99 = $null
    if ($row -and [long]$row.n -gt 0 -and $row.p99 -match '^\d+(\.\d+)?$') {
        $p99 = [double]$row.p99
        $status = if ($p99 -lt $BudgetMs) { 'PASS' } else { 'FAIL' }
    }
    [pscustomobject]@{Operation=$op; Samples=[long]$row.n; P99ms=$p99; Status=$status}
}
if ($Csv) { $results | Export-Csv -LiteralPath $Csv -NoTypeInformation -Encoding utf8 }
$results | Group-Object Status | ForEach-Object { Write-Output "$($_.Name) $($_.Count)" }
$complete = 0
foreach ($i in 0..4) {
    $line = Get-Content -LiteralPath (Join-Path $Round "$i.log") -Tail 1
    if ($line -notmatch '^FINAL ready=(\d+) connected=(\d+) done=(\d+) cycles=(\d+) requests=\d+ failed=0 rejects=0$' -or
        $Matches[1] -ne $Matches[2] -or $Matches[1] -ne $Matches[3] -or $Matches[1] -ne $Matches[4]) {
        throw "Incomplete run or failures in client $i"
    }
    $complete += [int]$Matches[1]
}
if ($complete -ne $ExpectedPlayers) { throw "Expected $ExpectedPlayers players, got $complete" }
if ($results.Status -contains 'FAIL' -or $results.Status -contains 'UNMEASURED') { exit 1 }
