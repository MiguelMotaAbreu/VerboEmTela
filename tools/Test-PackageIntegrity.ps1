[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$PackageDirectory
)

$ErrorActionPreference = 'Stop'
$directory = Get-Item -LiteralPath $PackageDirectory -Force
if ($directory -isnot [IO.DirectoryInfo] -or ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Informe a pasta do pacote, sem usar atalhos ou links.'
}

$manifestName = 'SHA256SUMS.txt'
$manifest = Get-Item -LiteralPath (Join-Path $directory.FullName $manifestName) -Force
if ($manifest -isnot [IO.FileInfo] -or ($manifest.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'O manifesto deve ser um arquivo da pasta do pacote.'
}

$expectedHashes = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($line in (Get-Content -LiteralPath $manifest.FullName -Encoding UTF8)) {
    if ($line -notmatch '\A([0-9a-f]{64})  (.+)\z') {
        throw 'O manifesto SHA-256 tem uma linha invalida.'
    }

    $relativePath = $Matches[2]
    if ($relativePath -eq $manifestName -or $expectedHashes.ContainsKey($relativePath)) {
        throw "Entrada indevida ou repetida no manifesto: $relativePath."
    }

    $expectedHashes.Add($relativePath, $Matches[1])
}
if ($expectedHashes.Count -eq 0) {
    throw 'O manifesto SHA-256 esta vazio.'
}

$verifiedCount = $expectedHashes.Count
$prefixLength = $directory.FullName.TrimEnd('\', '/').Length + 1
$pending = [Collections.Generic.Stack[IO.DirectoryInfo]]::new()
$pending.Push($directory)
while ($pending.Count -gt 0) {
    $current = $pending.Pop()
    foreach ($item in (Get-ChildItem -LiteralPath $current.FullName -Force)) {
        $relativePath = $item.FullName.Substring($prefixLength).Replace('\', '/')
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Link encontrado no pacote: $relativePath."
        }
        if ($item.PSIsContainer) {
            $pending.Push($item)
            continue
        }
        if ($relativePath -ceq $manifest.Name) {
            continue
        }

        $expectedHash = ''
        if (!$expectedHashes.TryGetValue($relativePath, [ref]$expectedHash)) {
            throw "Arquivo fora do manifesto: $relativePath."
        }
        $actualHash = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash
        if ($actualHash -ne $expectedHash) {
            throw "SHA-256 divergente: $relativePath."
        }

        [void]$expectedHashes.Remove($relativePath)
    }
}

if ($expectedHashes.Count -gt 0) {
    $missing = ($expectedHashes.Keys | Sort-Object | Select-Object -First 1)
    throw "Arquivo ausente: $missing. Total de arquivos ausentes: $($expectedHashes.Count)."
}

Write-Output "Integridade confirmada. $verifiedCount arquivos conferidos."
