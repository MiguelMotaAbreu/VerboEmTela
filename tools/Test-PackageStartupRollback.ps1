[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$VoicePackageDirectory,

    [Parameter(Mandatory)]
    [string]$PreviousPackageDirectory
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$withVoice = (Resolve-Path -LiteralPath $VoicePackageDirectory).ProviderPath
$previous = (Resolve-Path -LiteralPath $PreviousPackageDirectory).ProviderPath
if ($withVoice -eq $previous) {
    throw 'Informe duas pastas de pacote distintas.'
}

$repository = Split-Path $PSScriptRoot -Parent
$specProject = Join-Path $repository 'tests/VerboEmTela.Core.Specs/VerboEmTela.Core.Specs.csproj'
$installShortcut = Join-Path $PSScriptRoot 'Set-PackageShortcut.ps1'
dotnet build $specProject -c Release
if ($LASTEXITCODE -ne 0) {
    throw 'Nao foi possivel compilar o ensaio de audio simulado.'
}

$root = [IO.Directory]::CreateTempSubdirectory('VerboEmTela-startup-rollback-')
$config = Join-Path $root.FullName 'monitoring com espacos.json'
$invalidConfig = Join-Path $root.FullName 'monitoring teste.json'
$shortcutDirectory = Join-Path $root.FullName 'Atalhos'
$link = Join-Path $shortcutDirectory 'VerboEmTela.lnk'
$shell = $null

function Assert-StartupShortcut([string]$Package, [string]$Option, [string]$ExpectedAudio) {
    if (![IO.File]::Exists($link)) {
        throw 'O atalho ativo nao foi encontrado.'
    }

    $shortcut = $shell.CreateShortcut($link)
    try {
        $mode = ($shortcut.Arguments -split ' ', 2)[0]
        $expectedArguments = '{0} "{1}"' -f $Option, $config
        if ($shortcut.TargetPath -ne (Join-Path $Package 'VerboEmTela.Diagnostic.exe') -or
            $shortcut.WorkingDirectory -ne $Package -or $shortcut.Arguments -cne $expectedArguments) {
            throw 'O atalho ativo tem executavel, modo ou configuracao incorretos.'
        }
    }
    finally {
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut)
    }

    dotnet run --project $specProject -c Release --no-build -- --check-startup-mode $ExpectedAudio $mode $config
    if ($LASTEXITCODE -ne 0) {
        throw 'O modo selecionado falhou no ensaio com audio simulado.'
    }
}

try {
    $settings = @{
        profile = 'production'
        announcementVolumePercent = 60
        ocrRegions = @{
            sector = @{ left = 40; top = 180; width = 680; height = 110 }
            name = @{ left = 40; top = 340; width = 1300; height = 130 }
            password = @{ left = 1430; top = 340; width = 400; height = 130 }
            destination = @{ left = 40; top = 540; width = 780; height = 130 }
        }
    }
    [IO.File]::WriteAllText($config, ($settings | ConvertTo-Json -Depth 5))
    $configHash = (Get-FileHash -LiteralPath $config -Algorithm SHA256).Hash
    $settings.profile = 'test'
    [IO.File]::WriteAllText($invalidConfig, ($settings | ConvertTo-Json -Depth 5))
    $shell = New-Object -ComObject WScript.Shell

    & $installShortcut -PackageDirectory $previous -Configuration $config -ShortcutDirectory $shortcutDirectory
    Assert-StartupShortcut $previous '--startup-monitor' 'silent'

    & $installShortcut -PackageDirectory $withVoice -Configuration $config -ShortcutDirectory $shortcutDirectory -WithVoice
    Assert-StartupShortcut $withVoice '--startup-voice' 'voice'

    $voiceLinkHash = (Get-FileHash -LiteralPath $link -Algorithm SHA256).Hash
    $rejected = $false
    try {
        & $installShortcut -PackageDirectory $withVoice -Configuration $invalidConfig -ShortcutDirectory $shortcutDirectory -WithVoice
    }
    catch {
        if ($_.Exception.Message -notlike '*executavel recusou*') {
            throw
        }
        $rejected = $true
    }
    if (!$rejected -or (Get-FileHash -LiteralPath $link -Algorithm SHA256).Hash -ne $voiceLinkHash) {
        throw 'A troca invalida deveria ser recusada sem alterar o atalho ativo.'
    }

    & $installShortcut -PackageDirectory $previous -Configuration $config -ShortcutDirectory $shortcutDirectory
    Assert-StartupShortcut $previous '--startup-monitor' 'silent'
    if ((Get-FileHash -LiteralPath $config -Algorithm SHA256).Hash -ne $configHash) {
        throw 'A configuracao externa mudou durante o ensaio.'
    }

    Write-Output 'Selecao dos modos e rollback conferidos. Configuracao preservada.'
}
finally {
    if ($null -ne $shell) {
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell)
    }
    foreach ($file in @($link, $config, $invalidConfig)) {
        [IO.File]::Delete($file)
    }
    if ([IO.Directory]::Exists($shortcutDirectory)) {
        [IO.Directory]::Delete($shortcutDirectory)
    }
    $root.Delete()
}
