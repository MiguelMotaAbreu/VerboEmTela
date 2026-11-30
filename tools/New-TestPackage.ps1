[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9]+(?:[.\-][A-Za-z0-9]+)*)?\z')]
    [string]$Version,

    [string]$VoiceArchive
)

$ErrorActionPreference = 'Stop'
$runtime = 'win-x64'
$voiceModel = 'vits-piper-pt_BR-faber-medium'
$voiceArchiveSha256 = '7ADD3F923AD6BC25CA8A192805FD1A64D1B3893E4611C4A9719545A825039A83'
$repository = Split-Path $PSScriptRoot -Parent
if (!$VoiceArchive) {
    $VoiceArchive = Join-Path $repository ".tts-assets/$voiceModel.tar.bz2"
}
$artifacts = [IO.Path]::GetFullPath((Join-Path $repository 'artifacts'))
$package = Join-Path $artifacts "VerboEmTela-Teste-$Version-$runtime"

if (Test-Path -LiteralPath $package) {
    throw "O pacote ja existe em $package. Escolha outra versao."
}

function Assert-Sha256([string]$File, [string]$Expected) {
    $actual = (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash
    if ($actual -ne $Expected) {
        throw "SHA-256 inesperado em $File."
    }
}

$archive = (Resolve-Path -LiteralPath $VoiceArchive).ProviderPath
Assert-Sha256 $archive $voiceArchiveSha256
$project = Join-Path $repository 'src/VerboEmTela.Diagnostic/VerboEmTela.Diagnostic.csproj'
$ocrManifest = Join-Path $repository 'src/VerboEmTela.Ocr.Tesseract/ocr-components.v1.json'
$ocrComponents = Get-Content -LiteralPath $ocrManifest -Raw | ConvertFrom-Json
$ocrModels = $ocrComponents.languageModels

[void][IO.Directory]::CreateDirectory($artifacts)
if ((Get-Item -LiteralPath $artifacts -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw "A pasta de pacotes deve ser um diretorio local em $artifacts."
}

$staging = Join-Path $artifacts ('.incompleto-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($staging)

dotnet publish $project -c Release -r $runtime --self-contained true -p:Version=$Version -o $staging
if ($LASTEXITCODE -ne 0) {
    throw "A publicacao falhou. Os arquivos incompletos ficaram em $staging."
}

Assert-Sha256 (Join-Path $staging 'tessdata/por.traineddata') ($ocrModels | Where-Object profile -eq 'password').sha256
Assert-Sha256 (Join-Path $staging 'tessdata_best/por.traineddata') ($ocrModels | Where-Object profile -eq 'linguistic').sha256
foreach ($library in $ocrComponents.nativeLibraries) {
    $licensePath = Join-Path $staging $library.licenseFile
    if (!(Test-Path -LiteralPath $licensePath -PathType Leaf)) {
        throw "Licenca ausente para $($library.name) $($library.version)."
    }
    foreach ($binary in $library.files) {
        Assert-Sha256 (Join-Path $staging $binary.path) $binary.sha256
    }
}

tar.exe -xf $archive -C $staging
if ($LASTEXITCODE -ne 0) {
    throw "A extracao da voz falhou. Os arquivos incompletos ficaram em $staging."
}

$requiredFiles = @(
    'VerboEmTela.Diagnostic.exe',
    'coreclr.dll',
    'PresentationFramework.dll',
    'x64/tesseract50.dll',
    'x64/leptonica-1.82.0.dll',
    'sherpa-onnx-c-api.dll',
    'onnxruntime.dll',
    "$voiceModel/pt_BR-faber-medium.onnx",
    "$voiceModel/tokens.txt",
    "$voiceModel/espeak-ng-data/phontab",
    "$voiceModel/MODEL_CARD"
)
foreach ($file in $requiredFiles) {
    if (!(Test-Path -LiteralPath (Join-Path $staging $file) -PathType Leaf)) {
        throw "Arquivo ausente no pacote de teste: $file."
    }
}

$executable = Join-Path $staging 'VerboEmTela.Diagnostic.exe'
$configurationExample = Join-Path $staging 'monitoring.example.json'
& $executable --check-config $configurationExample
if ($LASTEXITCODE -ne 0) {
    throw "O modelo de configuracao do pacote falhou na validacao em $staging."
}

$dependencies = Get-Content -LiteralPath (Join-Path $staging 'VerboEmTela.Diagnostic.deps.json') -Raw | ConvertFrom-Json
$assetsPath = Join-Path (Split-Path $project -Parent) 'obj/project.assets.json'
$packageFolders = (Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json).packageFolders.PSObject.Properties.Name
Add-Type -AssemblyName System.IO.Compression.FileSystem
$packages = foreach ($library in ($dependencies.libraries.PSObject.Properties | Sort-Object Name)) {
    $type = $library.Value.type
    if ($type -notin @('package', 'runtimepack')) {
        continue
    }

    $id, $packageVersion = $library.Name -split '/', 2
    $id = $id -replace '^runtimepack\.', ''
    $cacheId = $id.ToLowerInvariant()
    $cacheVersion = $packageVersion.ToLowerInvariant()
    $nuspec = $null
    foreach ($folder in $packageFolders) {
        $candidate = Join-Path $folder "$cacheId/$cacheVersion/$cacheId.nuspec"
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            $nuspec = $candidate
            break
        }
    }
    if ($null -eq $nuspec) {
        throw "Metadados NuGet ausentes para $id $packageVersion."
    }

    $metadata = ([xml](Get-Content -LiteralPath $nuspec -Raw)).package.metadata
    $license = $metadata.license
    $declaredLicense = if ($license) { [ordered]@{ type = $license.type; value = $license.InnerText } }
    $nupkg = Join-Path (Split-Path $nuspec -Parent) "$cacheId.$cacheVersion.nupkg"
    $nugetArchive = [IO.Compression.ZipFile]::OpenRead($nupkg)
    try {
        $documents = @(
            foreach ($entry in ($nugetArchive.Entries | Sort-Object FullName)) {
                if ($entry.FullName -notmatch '\A(LICENSE|COPYING|NOTICE|THIRD-PARTY-NOTICES)(\.(txt|md))?\z') {
                    continue
                }

                $relativePath = "licenses/$cacheId/$cacheVersion/$($entry.FullName)"
                $destination = Join-Path $staging $relativePath
                [void][IO.Directory]::CreateDirectory((Split-Path $destination -Parent))
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $destination)
                $relativePath
            }
        )
    }
    finally {
        $nugetArchive.Dispose()
    }
    [ordered]@{
        id = $id
        version = $packageVersion
        type = $type
        packagePage = "https://www.nuget.org/packages/$id/$packageVersion"
        sourceRepository = $metadata.repository.url
        sourceRevision = $metadata.repository.commit
        archiveSha256 = (Get-FileHash -LiteralPath $nupkg -Algorithm SHA256).Hash
        declaredLicense = $declaredLicense
        declaredLicenseUrl = $metadata.licenseUrl
        licenseDocuments = $documents
    }
}

$licensingReview = 'licensing-review.md'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Package-Licensing.md') -Destination (Join-Path $staging $licensingReview)
$voiceModelPath = "$voiceModel/pt_BR-faber-medium.onnx"
$inventory = [ordered]@{
    schemaVersion = 1
    packageVersion = $Version
    runtimeIdentifier = $runtime
    packages = @($packages)
    ocrComponents = 'ocr-components.v1.json'
    voice = [ordered]@{
        id = $voiceModel
        sourceArchive = "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/$voiceModel.tar.bz2"
        sourceArchiveSha256 = $voiceArchiveSha256
        modelFile = $voiceModelPath
        modelSha256 = (Get-FileHash -LiteralPath (Join-Path $staging $voiceModelPath) -Algorithm SHA256).Hash
        modelCard = "$voiceModel/MODEL_CARD"
        phonemeData = "$voiceModel/espeak-ng-data"
    }
    licensingReview = $licensingReview
    fileChecksums = 'SHA256SUMS.txt'
}
$inventoryJson = $inventory | ConvertTo-Json -Depth 6
[IO.File]::WriteAllText((Join-Path $staging 'components.v1.json'), $inventoryJson + [Environment]::NewLine)

$hashes = Get-ChildItem -LiteralPath $staging -Recurse -File -Force | Sort-Object FullName | ForEach-Object {
    $relativePath = $_.FullName.Substring($staging.Length + 1).Replace('\', '/')
    $sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    "$sha256  $relativePath"
}
[IO.File]::WriteAllLines((Join-Path $staging 'SHA256SUMS.txt'), [string[]]$hashes)

if ([IO.Path]::GetDirectoryName($staging) -ne $artifacts -or [IO.Path]::GetDirectoryName($package) -ne $artifacts) {
    throw "Os caminhos de publicacao devem estar em $artifacts."
}
[IO.Directory]::Move($staging, $package)
Write-Output "Pacote de teste preparado em $package"
