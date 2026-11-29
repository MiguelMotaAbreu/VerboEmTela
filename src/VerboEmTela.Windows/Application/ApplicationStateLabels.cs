using VerboEmTela.Core.Application;

namespace VerboEmTela.Windows.Application;

public static class ApplicationStateLabels
{
    public static string NameOf(ApplicationState state) => state switch
    {
        ApplicationState.Starting => "Iniciando",
        ApplicationState.Arming => "Armando",
        ApplicationState.Monitoring => "Monitorando",
        ApplicationState.Speaking => "Falando",
        ApplicationState.Paused => "Pausado",
        ApplicationState.Error => "Erro",
        ApplicationState.Stopped => "Encerrado",
        _ => "Desconhecido",
    };
}
