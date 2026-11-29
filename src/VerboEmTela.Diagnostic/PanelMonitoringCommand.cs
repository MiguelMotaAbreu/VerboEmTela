using VerboEmTela.Windows.Configuration;

namespace VerboEmTela.Diagnostic;

internal enum PanelMonitoringMode
{
    Visual,
    DiagnosticOcr,
    SilentStartup,
    VoiceStartup,
    Pilot,
    MutedTest,
}

internal sealed record PanelMonitoringCommand(PanelMonitoringMode Mode, string? ConfigurationPath = null, string? VoiceDirectory = null)
{
    public bool WaitForPanel => Mode is PanelMonitoringMode.SilentStartup or PanelMonitoringMode.VoiceStartup;
    public bool UsesOcr => Mode is not PanelMonitoringMode.Visual;
    public bool StartsPaused => Mode is PanelMonitoringMode.Pilot;

    public float GetAnnouncementVolume(MonitoringConfiguration configuration) =>
        Mode is PanelMonitoringMode.VoiceStartup or PanelMonitoringMode.Pilot ? configuration.GetAnnouncementVolume() : 0f;

    public Task RunOcrAsync(Func<Task> diagnose, Func<string, Task> announce) =>
        VoiceDirectory is { } directory ? announce(directory) : diagnose();

    public static PanelMonitoringCommand Parse(string[] arguments, string bundledVoiceDirectory) => arguments switch
    {
        [] => new(PanelMonitoringMode.Visual),
        [var option, var path] when string.Equals(option, "--config", StringComparison.OrdinalIgnoreCase) => new(PanelMonitoringMode.Visual, path),
        ["--diagnose-ocr", var path] => new(PanelMonitoringMode.DiagnosticOcr, path),
        ["--startup-monitor", var path] => new(PanelMonitoringMode.SilentStartup, path),
        ["--startup-voice", var path] => new(PanelMonitoringMode.VoiceStartup, path, bundledVoiceDirectory),
        ["--pilot-panel", var voice, "--config", var path] => new(PanelMonitoringMode.Pilot, path, voice),
        ["--test-panel", var voice, "--config", var path] => new(PanelMonitoringMode.MutedTest, path, voice),
        _ => throw new ConfigurationException(
            "Uso esperado: VerboEmTela.Diagnostic [--config <arquivo.json>], " +
            "VerboEmTela.Diagnostic --check-config <arquivo.json>, " +
            "VerboEmTela.Diagnostic --diagnose-ocr <arquivo.json>, " +
            "VerboEmTela.Diagnostic --prepare-startup <arquivo.json> <pasta-de-destino> [--with-voice], " +
            "VerboEmTela.Diagnostic --startup-monitor <arquivo.json>, " +
            "VerboEmTela.Diagnostic --startup-voice <arquivo.json>, " +
            "VerboEmTela.Diagnostic --test-panel <pasta-da-voz> --config <arquivo.json>, " +
            "VerboEmTela.Diagnostic --pilot-panel <pasta-da-voz> --config <arquivo.json> ou " +
            "VerboEmTela.Diagnostic --test-session <pasta-da-voz> [--config <arquivo.json>] [--mute | --simulate-audio]."),
    };
}
