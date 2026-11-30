using VerboEmTela.Core.Application;
using VerboEmTela.Windows.Application;
using VerboEmTela.Windows.Configuration;

namespace VerboEmTela.Diagnostic;

internal static class DiagnosticConsole
{
    public static void WriteProfile(string profile)
    {
        var name = profile == MonitoringConfiguration.ProductionProfile ? "Produção" : "Teste";
        Console.WriteLine($"Perfil de operação — {name}");
    }

    public static void WriteApplicationStatus(ApplicationStatus status)
    {
        var name = ApplicationStateLabels.NameOf(status.State);
        var description = status.ErrorReason is { } reason ? $"{name} — {reason}" : name;

        Console.WriteLine($"Estado da aplicação: {description}");
    }

    public static void WriteResourceUsage(ProcessResourceUsage? usage, long? peakPrivateMemoryBytes = null)
    {
        const double bytesPerMiB = 1024.0 * 1024.0;
        if (usage is { } sample)
        {
            var cpu = sample.AverageCpuPercent is { } percent ? $"{percent:F1}%" : "indisponível";
            Console.WriteLine(
                $"Medição de {sample.Elapsed:hh\\:mm\\:ss} | CPU média {cpu} | " +
                $"Memória privada {sample.PrivateMemoryBytes / bytesPerMiB:F1} MiB");
        }
        else
        {
            Console.WriteLine("CPU e memória privada indisponíveis nesta consulta.");
        }

        if (peakPrivateMemoryBytes is { } peak)
        {
            Console.WriteLine($"Maior memória privada amostrada — {peak / bytesPerMiB:F1} MiB");
        }
    }
}
