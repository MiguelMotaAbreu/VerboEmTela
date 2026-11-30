using VerboEmTela.Core.Announcements;
using VerboEmTela.Core.Processing;

namespace VerboEmTela.Windows.Configuration;

public sealed record MonitoringConfiguration
{
    public const int CurrentSchemaVersion = 1;
    public const string TestProfile = "test";
    public const string ProductionProfile = "production";
    public const int SupportedWidth = 1920;
    public const int SupportedHeight = 1080;
    private const int WuxgaHeight = 1200;
    public const double DefaultFramesPerSecond = 5;
    public const double MaximumFramesPerSecond = 10;
    public const double MinimumAnnouncementSpeed = 0.5d;
    public const double MaximumAnnouncementSpeed = 2d;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public string Profile { get; init; } = TestProfile;

    public int RequiredWidth { get; init; } = SupportedWidth;

    public int RequiredHeight { get; init; } = SupportedHeight;

    public double FramesPerSecond { get; init; } = DefaultFramesPerSecond;

    public OcrRegionsConfiguration? OcrRegions { get; init; }

    public int? AnnouncementDelayMilliseconds { get; init; }

    public int AnnouncementVolumePercent { get; init; } = 100;

    public double AnnouncementSpeed { get; init; } = 1d;

    public string? AnnouncementVoiceId { get; init; }

    public IReadOnlyDictionary<string, string>? DestinationPronunciations { get; init; }

    public string? AnnouncementTemplate { get; init; }

    public static MonitoringConfiguration SafeDefault => new();

    public void RequireTestProfile()
    {
        if (Profile != TestProfile)
        {
            throw new ConfigurationException("Este ensaio exige o perfil Teste. No perfil Produção, use o diagnóstico silencioso.");
        }
    }

    public void RequirePilotProfile()
    {
        if (Profile != ProductionProfile)
        {
            throw new ConfigurationException("O piloto supervisionado exige o perfil Produção.");
        }
    }

    public CallRegionLayout? CreateOcrLayout() => OcrRegions?.CreateLayout(RequiredWidth, RequiredHeight);

    public float GetAnnouncementVolume() => AnnouncementVolumePercent / 100f;

    public DestinationPronunciationMap? CreateDestinationPronunciationMap()
    {
        if (DestinationPronunciations is null)
        {
            return null;
        }

        try
        {
            return new DestinationPronunciationMap(DestinationPronunciations);
        }
        catch (ArgumentException exception)
        {
            throw new ConfigurationException(
                "O campo destinationPronunciations exige destinos distintos e pronúncias válidas.", exception);
        }
    }

    public AnnouncementTemplate? CreateAnnouncementTemplate()
    {
        if (AnnouncementTemplate is null)
        {
            return null;
        }

        try
        {
            return new AnnouncementTemplate(AnnouncementTemplate);
        }
        catch (ArgumentException exception)
        {
            throw new ConfigurationException(
                "O campo announcementTemplate deve incluir {identificação} e {destino} e usar apenas esses marcadores.",
                exception);
        }
    }

    internal void Validate()
    {
        if (SchemaVersion != CurrentSchemaVersion)
        {
            throw new ConfigurationException(
                $"Versão de configuração incompatível: {SchemaVersion}. " +
                $"A versão suportada é {CurrentSchemaVersion}.");
        }

        if (Profile is not (TestProfile or ProductionProfile))
        {
            throw new ConfigurationException("O campo profile deve ser test ou production.");
        }

        if (RequiredWidth != SupportedWidth || RequiredHeight is not (SupportedHeight or WuxgaHeight))
        {
            throw new ConfigurationException(
                $"A resolução {RequiredWidth}x{RequiredHeight} não é compatível. " +
                $"Use {SupportedWidth}x{SupportedHeight} ou {SupportedWidth}x{WuxgaHeight}.");
        }

        if (double.IsNaN(FramesPerSecond) ||
            double.IsInfinity(FramesPerSecond) ||
            FramesPerSecond < DefaultFramesPerSecond ||
            FramesPerSecond > MaximumFramesPerSecond)
        {
            throw new ConfigurationException(
                $"A frequência deve estar entre {DefaultFramesPerSecond} e " +
                $"{MaximumFramesPerSecond} FPS.");
        }

        if (AnnouncementDelayMilliseconds is < 0)
        {
            throw new ConfigurationException("O campo announcementDelayMilliseconds deve ser um inteiro maior ou igual a zero.");
        }

        if (AnnouncementVolumePercent is < 0 or > 100)
        {
            throw new ConfigurationException("O campo announcementVolumePercent deve ser um inteiro entre 0 e 100.");
        }

        if (!double.IsFinite(AnnouncementSpeed) || AnnouncementSpeed is < MinimumAnnouncementSpeed or > MaximumAnnouncementSpeed)
        {
            throw new ConfigurationException("O campo announcementSpeed deve ser um número entre 0,5 e 2.");
        }

        if (AnnouncementVoiceId is not null && string.IsNullOrWhiteSpace(AnnouncementVoiceId))
        {
            throw new ConfigurationException("O campo announcementVoiceId deve identificar uma voz local.");
        }

        _ = CreateOcrLayout();
        _ = CreateDestinationPronunciationMap();
        _ = CreateAnnouncementTemplate();
    }
}
