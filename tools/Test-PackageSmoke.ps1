[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$PackageDirectory
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$packagePath = (Resolve-Path -LiteralPath $PackageDirectory).ProviderPath
$integrityScript = Join-Path $PSScriptRoot 'Test-PackageIntegrity.ps1'
$manifest = Join-Path $packagePath 'SHA256SUMS.txt'
$executable = Join-Path $packagePath 'VerboEmTela.Diagnostic.exe'
$voice = Join-Path $packagePath 'vits-piper-pt_BR-faber-medium'

& $integrityScript -PackageDirectory $packagePath
$manifestHash = (Get-FileHash -LiteralPath $manifest -Algorithm SHA256).Hash
$workingDirectory = Join-Path ([IO.Path]::GetTempPath()) ('VerboEmTela-ensaio-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($workingDirectory)

Push-Location -LiteralPath $workingDirectory
try {
    & $executable --test-session $voice --mute
    $executionExitCode = $LASTEXITCODE

    if ($manifestHash -ne (Get-FileHash -LiteralPath $manifest -Algorithm SHA256).Hash) {
        throw 'A sessao alterou o manifesto do pacote.'
    }
    & $integrityScript -PackageDirectory $packagePath
    if (Get-ChildItem -LiteralPath $workingDirectory -Force) {
        throw "A sessao gravou na pasta de ensaio: $workingDirectory."
    }
    if ($executionExitCode -ne 0) {
        throw "O teste ficticio falhou com codigo $executionExitCode."
    }

    Write-Output 'Teste de abertura concluido. Hashes preservados e pasta de ensaio vazia.'
}
finally {
    Pop-Location
    if (!(Get-ChildItem -LiteralPath $workingDirectory -Force)) {
        [IO.Directory]::Delete($workingDirectory)
    }
}
