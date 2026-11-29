using VerboEmTela.Core.Announcements;
using VerboEmTela.Core.Processing;
using VerboEmTela.Core.Speech;
using VerboEmTela.Windows.Configuration;

namespace VerboEmTela.Diagnostic;

internal static class DiagnosticVoiceSession
{
    public static AnnouncementSessionRunner Create(
        CallFrameProcessor processor,
        ISpeechEngine speech,
        IAudioOutput output,
        MonitoringConfiguration configuration,
        int queueCapacity,
        DestinationPronunciationMap? fallbackPronunciations = null) =>
        new(
            processor, speech, output, queueCapacity,
            startDelay: TimeSpan.FromMilliseconds(configuration.AnnouncementDelayMilliseconds.GetValueOrDefault()),
            pronunciations: configuration.CreateDestinationPronunciationMap() ?? fallbackPronunciations,
            template: configuration.CreateAnnouncementTemplate(),
            speechSpeed: (float)configuration.AnnouncementSpeed);
}
