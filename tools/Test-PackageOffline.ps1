[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$PackageDirectory
)

$ErrorActionPreference = 'Stop'
$package = (Resolve-Path -LiteralPath $PackageDirectory).ProviderPath
$verifyIntegrity = Join-Path $PSScriptRoot 'Test-PackageIntegrity.ps1'
& $verifyIntegrity -PackageDirectory $package

if (-not ('OfflineAppContainer' -as [type])) {
    Add-Type -Path (Join-Path $PSScriptRoot 'OfflineAppContainer.cs')
}

$tempParent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\', '/')
$isolatedName = 'VerboEmTela-offline-' + [Guid]::NewGuid().ToString('N')
$root = [IO.Directory]::CreateDirectory((Join-Path $tempParent $isolatedName))
$container = $null
try {
    $container = [OfflineAppContainer]::new()
    & icacls.exe $root.FullName /grant "*$($container.Sid):(OI)(CI)(RX)" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Nao foi possivel permitir a leitura da copia temporaria.' }

    $copy = Join-Path $root.FullName 'pacote'
    Copy-Item -LiteralPath $package -Destination $copy -Recurse
    & $verifyIntegrity -PackageDirectory $copy
    $manifest = Join-Path $copy 'SHA256SUMS.txt'
    $manifestHash = (Get-FileHash -LiteralPath $manifest -Algorithm SHA256).Hash
    $work = [IO.Directory]::CreateDirectory((Join-Path $root.FullName 'execucao')).FullName

    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $client = [Net.Sockets.TcpClient]::new()
    try {
        $listener.Start()
        $port = $listener.LocalEndpoint.Port
        $client.Connect([Net.IPAddress]::Loopback, $port)
        $listener.AcceptTcpClient().Dispose()

        $curl = Join-Path $env:WINDIR 'System32/curl.exe'
        $attempt = $container.Run($curl, ('-q --silent --noproxy "*" --connect-timeout 2 --max-time 3 http://127.0.0.1:{0}/' -f $port), $work)
        if ($attempt.Item1 -notin 7, 28 -or $listener.Pending()) {
            throw "O controle nao confirmou o bloqueio de rede dentro do AppContainer. Codigo: $($attempt.Item1)."
        }
    }
    finally {
        $client.Dispose()
        $listener.Stop()
    }
    'Controle confirmado: a conexao local funciona no host e fica bloqueada no AppContainer.'

    $exe = Join-Path $copy 'VerboEmTela.Diagnostic.exe'
    $voice = Join-Path $copy 'vits-piper-pt_BR-faber-medium'
    $session = $container.Run($exe, ('--test-session "{0}" --simulate-audio' -f $voice), $work)
    Write-Output $session.Item2.Trim()
    if ($session.Item1 -ne 0 -or $session.Item2 -notmatch 'com áudio simulado\.') {
        throw "A chamada ficticia sem rede nao foi concluida. Codigo: $($session.Item1)."
    }

    & $verifyIntegrity -PackageDirectory $copy
    if ((Get-FileHash -LiteralPath $manifest -Algorithm SHA256).Hash -ne $manifestHash) { throw 'O manifesto da copia mudou.' }
    if (Get-ChildItem -LiteralPath $work -Force) { throw 'A pasta de execucao recebeu arquivos.' }
    'Ensaio offline concluido: OCR, deteccao, fila e sintese com audio simulado e pacote integro.'
}
finally {
    try {
        if ($null -ne $container) { $container.Dispose() }
    }
    finally {
        $resolved = (Resolve-Path -LiteralPath $root.FullName).ProviderPath
        if ($resolved -ne (Join-Path $tempParent $isolatedName)) { throw 'Caminho inesperado da copia temporaria.' }
        [IO.Directory]::Delete($resolved, $true)
    }
}
