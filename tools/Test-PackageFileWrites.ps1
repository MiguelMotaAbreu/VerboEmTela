[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$PackageDirectory
)

$ErrorActionPreference = 'Stop'
$package = (Resolve-Path -LiteralPath $PackageDirectory).ProviderPath
$integrityScript = Join-Path $PSScriptRoot 'Test-PackageIntegrity.ps1'
& $integrityScript -PackageDirectory $package
$manifest = Join-Path $package 'SHA256SUMS.txt'
$manifestHash = (Get-FileHash -LiteralPath $manifest -Algorithm SHA256).Hash

if (-not ('VerboEmTelaFileWriteProbe' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

public sealed class VerboEmTelaFileWriteProbe : IDisposable
{
    private readonly FileSystemWatcher _watcher;
    private readonly ConcurrentQueue<string> _notifications = new ConcurrentQueue<string>();
    private int _created, _deleted, _changed, _directoryMetadata, _errors;

    public VerboEmTelaFileWriteProbe(string root)
    {
        _watcher = new FileSystemWatcher(root)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
        };
        _watcher.Created += (_, e) => Record(e, ref _created);
        _watcher.Deleted += (_, e) => Record(e, ref _deleted);
        _watcher.Changed += (_, e) => RecordChange(e);
        _watcher.Renamed += (_, e) => Record(e, ref _changed);
        _watcher.Error += (_, _) => Interlocked.Increment(ref _errors);
        _watcher.EnableRaisingEvents = true;
    }

    public int Created => Volatile.Read(ref _created);
    public int Deleted => Volatile.Read(ref _deleted);
    public int Changes => Created + Deleted + Volatile.Read(ref _changed);
    public int DirectoryMetadataChanges => Volatile.Read(ref _directoryMetadata);
    public int Errors => Volatile.Read(ref _errors);
    public string[] Notifications => _notifications.ToArray();
    public void Dispose() => _watcher.Dispose();

    private void Record(FileSystemEventArgs change, ref int counter)
    {
        _notifications.Enqueue($"{change.ChangeType} {change.Name}");
        Interlocked.Increment(ref counter);
    }

    private void RecordChange(FileSystemEventArgs change)
    {
        if (Directory.Exists(change.FullPath))
        {
            Record(change, ref _directoryMetadata);
        }
        else
        {
            Record(change, ref _changed);
        }
    }

    public static ulong GetWrittenBytes(SafeProcessHandle process)
    {
        if (!GetProcessIoCounters(process, out IoCounters counters))
            throw new Win32Exception();

        return counters.WriteTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessIoCounters(SafeProcessHandle process, out IoCounters counters);
}
'@
}

function Measure-ProcessWrites([string]$Executable, [string[]]$Arguments, [string]$WorkingDirectory, [hashtable]$ChildEnvironment) {
    $start = [Diagnostics.ProcessStartInfo]::new($Executable)
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.WorkingDirectory = $WorkingDirectory
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    foreach ($entry in $ChildEnvironment.GetEnumerator()) { $start.Environment[$entry.Key] = $entry.Value }

    $stdout = [IO.MemoryStream]::new()
    $stderr = [IO.MemoryStream]::new()
    $child = $null
    try {
        $child = [Diagnostics.Process]::Start($start)
        $handle = $child.SafeHandle
        $outputCopy = $child.StandardOutput.BaseStream.CopyToAsync($stdout)
        $errorCopy = $child.StandardError.BaseStream.CopyToAsync($stderr)
        if (!$child.WaitForExit(35000)) { throw 'Tempo limite da chamada ficticia ou do controle de escrita.' }
        if (!$outputCopy.Wait(3000) -or !$errorCopy.Wait(3000)) { throw 'A captura da saida do processo ficou incompleta.' }

        [pscustomobject]@{
            ExitCode = $child.ExitCode
            OutputBytes = $stdout.Length + $stderr.Length
            WriteBytes = [VerboEmTelaFileWriteProbe]::GetWrittenBytes($handle)
        }
    }
    finally {
        if ($null -ne $child) {
            try {
                if (!$child.HasExited) {
                    $child.Kill($true)
                    [void]$child.WaitForExit(3000)
                }
            }
            finally { $child.Dispose() }
        }
        $stdout.Dispose()
        $stderr.Dispose()
    }
}

$traceName = 'VerboEmTela-file-writes-' + [Guid]::NewGuid().ToString('N')
$root = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) $traceName))
$execution = Join-Path $root.FullName 'execucao'
$control = Join-Path $root.FullName 'controle'
$isolated = Join-Path $root.FullName 'isolado'
$profileFolder = Join-Path $isolated 'perfil'
$appDataFolder = Join-Path $profileFolder 'AppData'
$local = Join-Path $appDataFolder 'Local'
$roaming = Join-Path $appDataFolder 'Roaming'
$temp = Join-Path $isolated 'temp'
$common = Join-Path $isolated 'ProgramData'
$controlProbe = $null
$audit = $null

try {
    foreach ($directory in @($execution, $control, $local, $roaming, $temp, $common)) {
        [void][IO.Directory]::CreateDirectory($directory)
    }

    $controlProbe = [VerboEmTelaFileWriteProbe]::new($control)
    $controlCommand = @'
[Console]::Out.Write('controle stdout')
[Console]::Error.Write('controle stderr')
$file = Join-Path $env:TEMP 'controle.bin'
try { [IO.File]::WriteAllBytes($file, [byte[]]::new(512)) }
finally { [IO.File]::Delete($file) }
'@
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($controlCommand))
    $powershell = Join-Path $PSHOME 'pwsh.exe'
    $positive = Measure-ProcessWrites $powershell @('-NoProfile', '-NonInteractive', '-EncodedCommand', $encoded) $execution @{ TEMP = $control }
    Start-Sleep -Milliseconds 250
    if ($positive.ExitCode -ne 0 -or $positive.OutputBytes -eq 0 -or
        $positive.WriteBytes -lt ($positive.OutputBytes + 512) -or
        $controlProbe.Created -eq 0 -or $controlProbe.Deleted -eq 0 -or $controlProbe.Errors -ne 0) {
        throw 'O controle com arquivo transitorio nao foi observado. Resultado inconclusivo.'
    }
    'Controle confirmado: transferencia para arquivo, criacao e exclusao observadas.'

    $audit = [VerboEmTelaFileWriteProbe]::new($isolated)
    $environment = @{
        TEMP = $temp; TMP = $temp; USERPROFILE = $profileFolder
        LOCALAPPDATA = $local; APPDATA = $roaming
        ProgramData = $common; ALLUSERSPROFILE = $common
    }
    $exe = Join-Path $package 'VerboEmTela.Diagnostic.exe'
    $voice = Join-Path $package 'vits-piper-pt_BR-faber-medium'
    $observed = Measure-ProcessWrites $exe @('--test-session', $voice, '--mute') $execution $environment
    Start-Sleep -Milliseconds 250
    if ($observed.ExitCode -ne 0) { throw "A chamada ficticia falhou com codigo $($observed.ExitCode)." }
    if ($audit.Errors -ne 0) { throw 'O observador de pastas perdeu eventos. Resultado inconclusivo.' }
    foreach ($change in $audit.Notifications) { Write-Verbose $change }
    if ($observed.OutputBytes -eq 0 -or $observed.WriteBytes -ne $observed.OutputBytes -or $audit.Changes -ne 0) {
        throw "Escrita nao explicada: $($observed.WriteBytes) bytes no processo, $($observed.OutputBytes) na saida, $($audit.Changes) mudancas nas pastas isoladas."
    }

    & $integrityScript -PackageDirectory $package
    if ((Get-FileHash -LiteralPath $manifest -Algorithm SHA256).Hash -ne $manifestHash) { throw 'O manifesto do pacote mudou.' }
    if (Get-ChildItem -LiteralPath $execution -Force) { throw 'A pasta de execucao recebeu arquivos.' }
    "Escrita contabilizada: $($observed.WriteBytes) bytes, todos na saida do processo. Nenhuma mudanca de arquivo nas pastas isoladas."
    "Notificacoes de metadados de diretorios existentes: $($audit.DirectoryMetadataChanges)."
}
finally {
    if ($null -ne $audit) { $audit.Dispose() }
    if ($null -ne $controlProbe) { $controlProbe.Dispose() }
    foreach ($directory in @($common, $temp, $roaming, $local, $appDataFolder, $profileFolder, $isolated, $control, $execution, $root.FullName)) {
        if ([IO.Directory]::Exists($directory) -and !(Get-ChildItem -LiteralPath $directory -Force)) {
            [IO.Directory]::Delete($directory)
        }
    }
    if ([IO.Directory]::Exists($root.FullName)) { Write-Output "Arquivos resultantes permanecem na pasta de ensaio: $($root.FullName)" }
}
