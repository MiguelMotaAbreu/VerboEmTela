[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$PackageDirectory,

    [Parameter(Mandatory)]
    [string]$Configuration,

    [Parameter(Mandatory)]
    [string]$ShortcutDirectory,

    [switch]$WithVoice
)

$ErrorActionPreference = 'Stop'
$packagePath = (Resolve-Path -LiteralPath $PackageDirectory).ProviderPath
$configPath = (Resolve-Path -LiteralPath $Configuration).ProviderPath
$outputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ShortcutDirectory)
$packagePrefix = $packagePath.TrimEnd('\', '/') + '\'
foreach ($path in @($configPath, $outputPath)) {
    if (($path.TrimEnd('\', '/') + '\').StartsWith($packagePrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'A configuracao e o atalho devem ficar fora da pasta do pacote.'
    }
}

& (Join-Path $PSScriptRoot 'Test-PackageIntegrity.ps1') -PackageDirectory $packagePath
$executable = Join-Path $packagePath 'VerboEmTela.Diagnostic.exe'
$link = Join-Path $outputPath 'VerboEmTela.lnk'
$staging = Join-Path $outputPath ('.atalho-' + [Guid]::NewGuid().ToString('N'))
$prepared = Join-Path $staging 'VerboEmTela.lnk'
[void][IO.Directory]::CreateDirectory($staging)

try {
    $prepareArguments = @('--prepare-startup', $configPath, $staging)
    if ($WithVoice) {
        $prepareArguments += '--with-voice'
    }
    & $executable @prepareArguments
    if ($LASTEXITCODE -ne 0) {
        throw 'O executavel recusou a configuracao ou nao conseguiu preparar o atalho.'
    }

    if ([IO.File]::Exists($link)) {
        [IO.File]::Replace($prepared, $link, [NullString]::Value)
    }
    else {
        [IO.File]::Move($prepared, $link)
    }
    Write-Output "Atalho atualizado em $link"
}
finally {
    [IO.File]::Delete($prepared)
    [IO.Directory]::Delete($staging)
}
