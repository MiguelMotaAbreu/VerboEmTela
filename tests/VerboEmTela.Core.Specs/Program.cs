using System.Buffers.Binary;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using NAudio;
using VerboEmTela.Core.Announcements;
using VerboEmTela.Core.Application;
using VerboEmTela.Core.Detection;
using VerboEmTela.Core.Frames;
using VerboEmTela.Core.Imaging;
using VerboEmTela.Core.Layout;
using VerboEmTela.Core.Ocr;
using VerboEmTela.Core.Processing;
using VerboEmTela.Core.Speech;
using VerboEmTela.Core.Specs.TestData;
using VerboEmTela.Diagnostic;
using VerboEmTela.EvidenceProbe;
using VerboEmTela.Ocr.Tesseract;
using VerboEmTela.Speech.SherpaOnnx;
using VerboEmTela.Windows.Application;
using VerboEmTela.Windows.Audio;
using VerboEmTela.Windows.Capture;
using VerboEmTela.Windows.Configuration;

if (args is ["--compare-windows-ocr"])
{
#if COMPARE_WINDOWS_OCR
    return CompareWindowsOcr();
#else
    Console.Error.WriteLine("Build the specs with -p:CompareWindowsOcr=true to run the comparison.");
    return 2;
#endif
}

if (args is [("--synthesize-faber" or "--warm-up-faber"), var modelDirectory])
{
    VerifyFaberSynthesis(modelDirectory, warmUp: args[0] == "--warm-up-faber");
    return 0;
}

if (args is ["--play-faber", ..])
{
    if (!TryReadFaberPlaybackOptions(args, out var volumePercent, out var delayMilliseconds))
    {
        Console.Error.WriteLine("Usage: --play-faber <model-directory> [--volume <0-100>] [--delay-ms <milliseconds>]");
        return 2;
    }

    PlayFaberPreviewAsync(args[1], volumePercent / 100f, TimeSpan.FromMilliseconds(delayMilliseconds))
        .GetAwaiter().GetResult();
    return 0;
}

if (args is ["--check-audio-device"])
{
    VerifyWindowsAudioDeviceAsync().GetAwaiter().GetResult();
    return 0;
}

if (args is ["--check-status-icon"])
{
    VerifyStatusIconAsync().GetAwaiter().GetResult();
    return 0;
}

if (args is ["--check-startup-mode", ("silent" or "voice") and var expected, var mode, var startupConfig])
{
    var configuration = new MonitoringConfigurationLoader().LoadFile(startupConfig);
    ChecksStartupAudioAsync(mode, startupConfig, configuration, expectVoice: expected == "voice").GetAwaiter().GetResult();
    Console.WriteLine($"PASS Startup mode with simulated audio: {mode}");
    return 0;
}

if (args is ["--check-integrated-matrix"])
{
    VerifyIntegratedCallMatrixAsync().GetAwaiter().GetResult();
    return 0;
}

var specifications = new (string Name, Action Run)[]
{
    ("waits only the remaining configured delay from visual start", () => WaitsForNativeCallDelayAsync().GetAwaiter().GetResult()),
    ("discards an announcement if its delayed start reaches expiry", () => ExpiredBeforeScheduledPlaybackAsync().GetAwaiter().GetResult()),
    ("cancels an announcement before its scheduled start", () => CancelsScheduledPlaybackAsync().GetAwaiter().GetResult()),
    ("reports audio unavailability and retries with the same synthesized speech", () => RetriesUnavailableAudioDeviceAsync().GetAwaiter().GetResult()),
    ("measures from visual onset to playback start through an audio retry", () => MeasuresPlaybackStartLatencyAsync().GetAwaiter().GetResult()),
    ("stops retrying an unavailable output at the announcement deadline", () => ExpiresDuringAudioDeviceFailureAsync().GetAwaiter().GetResult()),
    ("cancels an announcement during the audio retry delay", () => CancelsAudioRetryDelayAsync().GetAwaiter().GetResult()),
    ("plays queued announcements sequentially in insertion order", () => PlaysQueuedAnnouncementsInOrderAsync().GetAwaiter().GetResult()),
    ("wakes continuous playback and accepts new calls while audio is busy", () => PlaysAnnouncementsContinuouslyAsync().GetAwaiter().GetResult()),
    ("cancels continuous playback while waiting on an empty queue", () => CancelsContinuousPlaybackAsync(withAudio: false).GetAwaiter().GetResult()),
    ("cancels continuous playback while an announcement is playing", () => CancelsContinuousPlaybackAsync(withAudio: true).GetAwaiter().GetResult()),
    ("reports rearming on panel loss and plays only fresh calls after recovery", () => SessionStopsPlaybackOnPanelLossAsync().GetAwaiter().GetResult()),
    ("pauses playback, clears pending calls, and rearms after resume", () => SessionPausesAndResumesAsync().GetAwaiter().GetResult()),
    ("keeps a session started in pause idle until explicit resume", () => StartsSessionPausedAsync().GetAwaiter().GetResult()),
    ("dispatches silent and voiced startup with a fictitious call and simulated audio", () => ChecksStartupModesAsync().GetAwaiter().GetResult()),
    ("stopping the session cancels an active audio test", () => StopsActiveAudioTestAsync().GetAwaiter().GetResult()),
    ("stops capture and propagates a terminal audio error", () => SessionStopsCaptureOnAudioFailureAsync().GetAwaiter().GetResult()),
    ("skips announcements that expire while the output is occupied", () => SkipsExpiredQueuedAnnouncementsAsync().GetAwaiter().GetResult()),
    ("keeps remaining announcements after a playback failure", () => ContinuesQueueAfterPlaybackFailureAsync().GetAwaiter().GetResult()),
    ("keeps accepted announcements in FIFO order when the queue fills", QueuesAnnouncementsInOrder),
    ("prunes expired announcements anywhere in the queue at the deadline", PrunesExpiredAnnouncements),
    ("clears pending announcements and allows new ones", ClearsPendingAnnouncements),
    ("enforces queue capacity under concurrent submissions", EnforcesConcurrentQueueCapacity),
    ("reports fresh pending announcements and peak queue occupancy", ReportsQueueOccupancy),
    ("discards an announcement at the fifteen-second limit", () => ExpiresBeforeSynthesisAsync().GetAwaiter().GetResult()),
    ("discards audio that expires during synthesis", () => ExpiresDuringSynthesisAsync().GetAwaiter().GetResult()),
    ("discards audio when synthesis was canceled", () => CancelsBeforeAnnouncementPlaybackAsync().GetAwaiter().GetResult()),
    ("stops Windows audio before releasing canceled playback", () => CancelsWindowsPlaybackAsync().GetAwaiter().GetResult()),
    ("reports Windows audio failures and allows the next playback", () => RecoversWindowsPlaybackAsync().GetAwaiter().GetResult()),
    ("scales only announcement samples at the configured volume", () => ScalesWindowsPlaybackVolumeAsync().GetAwaiter().GetResult()),
    ("an audible test preserves silent captured playback", () => AudioTestPreservesMutedPlaybackAsync().GetAwaiter().GetResult()),
    ("rejects invalid Windows playback volumes", RejectsInvalidPlaybackVolume),
    ("refuses an incomplete local Faber voice package", RejectsIncompleteFaberPackage),
    ("lists complete local pt-BR voices and rejects missing selections", ChecksLocalVoiceCatalog),
    ("formats a named call with its literal destination", FormatsNamedCallUtterance),
    ("spells out each password character and preserves leading zeroes", FormatsPasswordCallUtterance),
    ("refuses an incomplete call or a malformed password", RejectsIncompleteUtterance),
    ("uses a destination pronunciation only for an exact normalized match", FormatsMappedDestination),
    ("rejects invalid or duplicate destination mappings", RejectsInvalidDestinationMappings),
    ("does not announce content already visible at startup", DoesNotAnnounceVisibleContentAtStartup),
    ("emits one event after a stable full-screen call", EmitsAfterStableFullScreenCall),
    ("does not duplicate an event while the call remains visible", DoesNotDuplicateWhileCallRemainsVisible),
    ("emits an identical recall after returning to the dashboard", EmitsIdenticalRecallAfterDashboard),
    ("requires a dashboard after the panel becomes invalid", RequiresDashboardAfterInvalidPanel),
    ("emits a distinct stable replacement without a dashboard", EmitsDistinctStableReplacement),
    ("rejects observations that arrive out of order", RejectsOutOfOrderObservations),
    ("recognizes the three-section dashboard", RecognizesDashboard),
    ("merges small internal gaps in real dashboard bands", MergesSmallInternalDashboardBandGaps),
    ("recognizes a full-screen call", RecognizesFullScreenCall),
    ("rejects an unexpected resolution", RejectsUnexpectedResolution),
    ("rejects a narrow green banner from another screen", RejectsNarrowGreenBanner),
    ("rejects an incomplete two-band layout", RejectsIncompleteLayout),
    ("rejects a substantially occluded panel", RejectsOccludedPanel),
    ("tolerates a moderate variation of the panel green", ToleratesGreenVariation),
    ("does not extract text from a call already visible at startup", DoesNotExtractStartupCall),
    ("selects the name before the password from the same frame", SelectsNameBeforePassword),
    ("uses a password when a name is absent", UsesPasswordWhenNameIsAbsent),
    ("waits for complete text without disarming the detector", WaitsForCompleteText),
    ("restarts stability after an incomplete OCR frame", RestartsStabilityAfterIncompleteText),
    ("does not reemit a detected call after incomplete OCR", DoesNotReemitAfterIncompleteText),
    ("preserves arming across a brief invalid transition", PreservesArmingAcrossBriefInvalidTransition),
    ("restarts stability after a brief invalid transition", RestartsStabilityAfterBriefInvalidTransition),
    ("disarms the frame pipeline when the layout becomes invalid", PipelineDisarmsOnInvalidLayout),
    ("disarms before a call after a long invalid sampling gap", DisarmsBeforeCallAfterLongInvalidGap),
    ("detects an identical recall through the frame pipeline", PipelineDetectsIdenticalRecall),
    ("processes a timed frame sequence in order", () => RunnerProcessesTimedSequence().GetAwaiter().GetResult()),
    ("summarizes confirmed calls, incomplete periods and panel recovery without call content", CountsOcrMonitoringResults),
    ("preserves capture timestamps from visual onset through enqueue", () => QueuesTimedScreenCall().GetAwaiter().GetResult()),
    ("rejects queued calls without timestamps from the queue clock", RejectsUnalignedCallTimestamps),
    ("queues detected calls and clears them after confirmed panel loss", () => MonitoringQueuesCallsUntilPanelLoss().GetAwaiter().GetResult()),
    ("clears pending calls on cancellation and rearms on restart", () => InterruptedMonitoringClearsPendingCalls(failCapture: false).GetAwaiter().GetResult()),
    ("clears pending calls and reports a capture failure", () => InterruptedMonitoringClearsPendingCalls(failCapture: true).GetAwaiter().GetResult()),
    ("resets processing state after a sequence ends", () => RunnerResetsAfterSequence().GetAwaiter().GetResult()),
    ("rejects an out-of-order frame sequence", RejectsOutOfOrderFrameSequence),
    ("resets processing state when a sequence is cancelled", () => CancelledRunnerResetsState().GetAwaiter().GetResult()),
    ("converts padded BGR pixels into packed RGB", ConvertsPaddedBgrToPackedRgb),
    ("converts BGRA video pixels into packed RGB", ConvertsBgraVideoPixelsToPackedRgb),
    ("crops an RGB frame into independent memory", CropsFrameIntoIndependentMemory),
    ("rejects invalid frame crop regions", RejectsInvalidFrameRegions),
    ("extracts associated call regions from one captured frame", ExtractsAssociatedCallRegions),
    ("rejects a call region layout outside the frame", RejectsCallRegionLayoutOutsideFrame),
    ("converts RGB colors to deterministic luminance", ConvertsRgbToDeterministicLuminance),
    ("prepares associated call regions as luminance", PreparesAssociatedLuminanceRegions),
    ("reads each OCR field from its associated region", ReadsEachOcrFieldFromAssociatedRegion),
    ("rejects invalid OCR confidence", RejectsInvalidOcrConfidence),
    ("normalizes OCR whitespace while preserving accents", NormalizesOcrWhitespaceAndAccents),
    ("rejects incomplete or unsafe OCR text", RejectsIncompleteOrUnsafeOcrText),
    ("applies character rules for each OCR field", AppliesOcrFieldCharacterRules),
    ("does not expose rejected OCR field text", DoesNotExposeRejectedOcrFieldText),
    ("reads the synthetic OCR field matrix with packaged Portuguese profiles", ReadsSyntheticOcrMatrixWithPackagedProfiles),
    ("extracts one full synthetic call category cycle with packaged OCR", ExtractsSyntheticCallCategoryCycleWithPackagedOcr),
    ("extracts one reduced-contrast call category cycle with packaged OCR", ExtractsReducedContrastCallCategoryCycleWithPackagedOcr),
    ("extracts one noisy call category cycle with packaged OCR", ExtractsNoisyCallCategoryCycleWithPackagedOcr),
    ("extracts one block-resampled call category cycle with packaged OCR", ExtractsBlockResampledCallCategoryCycleWithPackagedOcr),
    ("extracts one wrapped-name call category cycle with packaged OCR", ExtractsWrappedNameCallCategoryCycleWithPackagedOcr),
    ("extracts one reduced-font call category cycle with packaged OCR", ExtractsReducedFontCallCategoryCycleWithPackagedOcr),
    ("extracts one three-line-name call category cycle with packaged OCR", ExtractsThreeLineNameCallCategoryCycleWithPackagedOcr),
    ("extracts one position-shifted call category cycle with packaged OCR", ExtractsPositionShiftedCallCategoryCycleWithPackagedOcr),
    ("extracts one enlarged-font call category cycle with packaged OCR", ExtractsEnlargedFontCallCategoryCycleWithPackagedOcr),
    ("processes one temporally jittered call category cycle with packaged OCR", ProcessesTemporallyJitteredCallCategoryCycleWithPackagedOcr),
    ("extracts one associated synthetic call with packaged OCR profiles", ExtractsAssociatedSyntheticCallWithPackagedOcrProfiles),
    ("emits one stable call from packaged OCR profiles", EmitsStableCallFromPackagedOcrProfiles),
    ("emits one stable password-only call from packaged OCR profiles", EmitsStablePasswordOnlyCallFromPackagedOcrProfiles),
    ("resets packaged OCR stability across a mixed transition", ResetsPackagedOcrStabilityAcrossMixedTransition),
    ("rejects packaged OCR text ending in ellipsis", RejectsPackagedOcrTextEndingInEllipsis),
    ("rejects OCR text touching the crop boundary", RejectsOcrTextTouchingCropBoundary),
    ("validates the pinned OCR component inventory", ValidatesOcrComponentInventory),
    ("streams screen frames from an explicit region", () => StreamsScreenFrames().GetAwaiter().GetResult()),
    ("pauses capture until explicitly resumed", () => PausesFrameCapture().GetAwaiter().GetResult()),
    ("cancels capture while paused", () => CancelsPausedFrameCapture().GetAwaiter().GetResult()),
    ("selects the only monitor containing the panel", SelectsUniquePanelMonitor),
    ("reports when no monitor contains the panel", ReportsNoPanelMonitor),
    ("rejects an ambiguous panel monitor selection", RejectsAmbiguousPanelMonitors),
    ("reports when Windows exposes no monitors", ReportsNoAvailableMonitors),
    ("reports layout changes without repeating stable frames", () => ReportsOnlyLayoutChanges().GetAwaiter().GetResult()),
    ("refuses a second application instance", RefusesSecondApplicationInstance),
    ("uses safe monitoring configuration defaults", UsesSafeConfigurationDefaults),
    ("restricts audio test commands to the test profile", RestrictsAudioTestsToTestProfile),
    ("places the status window outside the captured monitor", PlacesStatusWindowOutsidePanel),
    ("startup polls until a unique panel is visible", () => StartupWaitsForPanelAsync().GetAwaiter().GetResult()),
    ("measures average CPU and private memory from the start of a test", MeasuresProcessResources),
    ("samples memory at intervals and preserves the highest observed value", SamplesPeakPrivateMemory),
    ("reads private memory from the current Windows process", ReadsCurrentProcessMemory),
    ("startup stops waiting for the panel when canceled", () => CancelsStartupPanelWaitAsync().GetAwaiter().GetResult()),
    ("loads a valid monitoring configuration", LoadsValidMonitoringConfiguration),
    ("saves only audio settings and preserves the configuration on a failed write", SavesOnlyOperationalAudioSettings),
    ("saves destination pronunciation edits without overwriting other settings or concurrent edits", SavesDestinationPronunciationEdits),
    ("rejects unsafe or unknown configuration values", RejectsUnsafeMonitoringConfiguration),
    ("rejects ambiguous or invalid configured destination pronunciations", RejectsInvalidConfiguredDestinationPronunciations),
    ("rejects malformed or incomplete announcement templates in configuration", RejectsInvalidAnnouncementTemplates),
    ("loads configured OCR regions at frame boundaries", LoadsConfiguredOcrRegions),
    ("rejects incomplete or out-of-frame OCR regions", RejectsInvalidOcrRegions),
    ("detects a stable screen call using OCR regions from configuration", () => DetectsScreenCallUsingConfiguredOcrAsync().GetAwaiter().GetResult()),
    ("reports one completed playback from configured screen OCR", () => DetectsScreenCallUsingConfiguredOcrAsync(withPlayback: true).GetAwaiter().GetResult()),
    ("follows valid application state transitions", FollowsValidApplicationStateTransitions),
    ("rejects invalid application state transitions", RejectsInvalidApplicationStateTransitions),
    ("clears transient content on safety transitions", ClearsTransientContentOnSafetyTransitions),
    ("defines one hundred synthetic call cases", DefinesSyntheticCallMatrix),
    ("covers the confirmed spoken destination references", CoversConfirmedSpokenDestinationReferences),
    ("contains only explicitly fictitious identities", SyntheticMatrixContainsOnlyFictitiousIdentities),
    ("processes the complete synthetic call matrix", ProcessesSyntheticCallMatrix),
    ("validates privacy-safe video evidence metadata", ValidatesVideoEvidenceMetadata),
    ("validates privacy-safe video layout observations", ValidatesVideoLayoutEvidence),
    ("loads ordered video expectations and rejects mismatched or invalid references without exposing values", ValidatesVideoExpectations),
    ("compares video occurrences by visual onset and keeps mismatches, missing calls and extras separate", ComparesVideoOccurrences),
};

var failures = new List<string>();

foreach (var specification in specifications)
{
    try
    {
        specification.Run();
        Console.WriteLine($"PASS  {specification.Name}");
    }
    catch (Exception exception)
    {
        failures.Add(specification.Name);
        Console.Error.WriteLine($"FAIL  {specification.Name}");
        Console.Error.WriteLine($"      {exception.Message}");
    }
}

Console.WriteLine();
Console.WriteLine($"{specifications.Length - failures.Count}/{specifications.Length} specifications passed.");

return failures.Count == 0 ? 0 : 1;

static void DoesNotAnnounceVisibleContentAtStartup()
{
    var detector = new CallDetector();

    var events = ObserveStableCall(detector, 0, "CADASTRO", "PESSOA TESTE", "RECEPÇÃO 1");

    Equal(0, events.Count, "Startup content must be ignored until a dashboard is observed.");
    False(detector.IsArmed, "The detector must remain disarmed.");
}

static void EmitsAfterStableFullScreenCall()
{
    var detector = ArmedDetector();

    var events = ObserveStableCall(detector, 1_000, "CADASTRO", "PESSOA TESTE", "RECEPÇÃO 1");

    Equal(1, events.Count, "A stable call must produce one event.");
    Equal("CADASTRO", events[0].Sector, "Sector mismatch.");
    Equal("PESSOA TESTE", events[0].Identity, "Identity mismatch.");
    Equal("RECEPÇÃO 1", events[0].Destination, "Destination mismatch.");
}

static void DoesNotDuplicateWhileCallRemainsVisible()
{
    var detector = ArmedDetector();
    var events = ObserveStableCall(detector, 1_000, "CADASTRO", "PESSOA TESTE", "RECEPÇÃO 1");

    events.AddRange(ObserveStableCall(detector, 2_000, "CADASTRO", "PESSOA TESTE", "RECEPÇÃO 1"));

    Equal(1, events.Count, "A persistent call must not be emitted twice.");
}

static void EmitsIdenticalRecallAfterDashboard()
{
    var detector = ArmedDetector();
    var events = ObserveStableCall(detector, 1_000, "CADASTRO", "PESSOA TESTE", "RECEPÇÃO 1");

    detector.Process(PanelObservation.Dashboard(Ms(2_000)));
    events.AddRange(ObserveStableCall(detector, 3_000, "CADASTRO", "PESSOA TESTE", "RECEPÇÃO 1"));

    Equal(2, events.Count, "An identical call after a dashboard return is a legitimate recall.");
}

static void RequiresDashboardAfterInvalidPanel()
{
    var detector = ArmedDetector();
    detector.Process(PanelObservation.Invalid(Ms(1_000)));

    var ignored = ObserveStableCall(detector, 2_000, "ATENDIMENTO MÉDICO", "PESSOA TESTE", "SALA 6");
    Equal(0, ignored.Count, "Calls must be ignored while the detector is disarmed.");

    detector.Process(PanelObservation.Dashboard(Ms(3_000)));
    var accepted = ObserveStableCall(detector, 4_000, "ATENDIMENTO MÉDICO", "PESSOA TESTE", "SALA 6");
    Equal(1, accepted.Count, "A dashboard observation must rearm the detector.");
}

static void EmitsDistinctStableReplacement()
{
    var detector = ArmedDetector();
    var events = ObserveStableCall(detector, 1_000, "CADASTRO", "PESSOA A", "RECEPÇÃO 1");

    events.AddRange(ObserveStableCall(detector, 2_000, "ATENDIMENTO MÉDICO", "PESSOA B", "ODONTOLOGIA"));

    Equal(2, events.Count, "A different stable call may replace another full-screen call.");
    Equal("PESSOA B", events[1].Identity, "The replacement event was not emitted.");
    Equal(Ms(2_000), events[1].VisualStartedAt, "A replacement must use its own first observation.");
    Equal(Ms(2_600), events[1].DetectedAt, "Detection must still use the stable confirmation time.");
}

static void RejectsOutOfOrderObservations()
{
    var detector = new CallDetector();
    detector.Process(PanelObservation.Dashboard(Ms(1_000)));

    Throws<ArgumentException>(
        () => detector.Process(PanelObservation.Dashboard(Ms(999))),
        "Out-of-order observations must fail fast.");
}

static void RecognizesDashboard()
{
    var recognition = TestLayoutRecognizer().Recognize(
        SyntheticFrame((25, 5, 0.90), (52, 5, 0.90), (79, 5, 0.90)));

    Equal(PanelMode.Dashboard, recognition.Mode, "The three-section layout was not recognized.");
    Equal(3, recognition.GreenBands.Count, "The dashboard must expose three structural bands.");
    Equal(LayoutRejectionReason.None, recognition.RejectionReason, "A valid panel cannot be rejected.");
}

static void MergesSmallInternalDashboardBandGaps()
{
    const int width = 1920;
    const int height = 1080;
    var pixels = FilledPixels(width, height, 245, 245, 245);

    FillCenteredGreenBand(pixels, width, top: 182, height: 47, widthRatio: 0.80);
    FillCenteredGreenBand(pixels, width, top: 449, height: 42, widthRatio: 0.80);
    FillCenteredGreenBand(pixels, width, top: 769, height: 16, widthRatio: 0.79);
    FillCenteredGreenBand(pixels, width, top: 799, height: 12, widthRatio: 0.86);

    var recognition = new PanelLayoutRecognizer().Recognize(
        new Rgb24Frame(width, height, pixels));

    Equal(
        PanelMode.Dashboard,
        recognition.Mode,
        "A dashboard band split by the observed 14-pixel gap must remain one logical band.");
    Equal(
        3,
        recognition.GreenBands.Count,
        "Internal gaps must not create extra dashboard sections.");
    Equal(
        42,
        recognition.GreenBands[2].Height,
        "The merged band must span both green fragments and their internal gap.");
}

static void RecognizesFullScreenCall()
{
    var recognition = TestLayoutRecognizer().Recognize(
        SyntheticFrame((22, 6, 0.90)));

    Equal(PanelMode.FullScreenCall, recognition.Mode, "The full-screen call was not recognized.");
    Equal(1, recognition.GreenBands.Count, "A full-screen call must expose one structural band.");
}

static void RejectsUnexpectedResolution()
{
    var frame = SolidFrame(191, 108, 245, 245, 245);
    var recognition = TestLayoutRecognizer().Recognize(frame);

    Equal(PanelMode.Invalid, recognition.Mode, "An unexpected resolution must be rejected.");
    Equal(
        LayoutRejectionReason.UnexpectedDimensions,
        recognition.RejectionReason,
        "Resolution rejection reason mismatch.");
}

static void RejectsNarrowGreenBanner()
{
    var recognition = TestLayoutRecognizer().Recognize(
        SyntheticFrame((22, 6, 0.50)));

    Equal(PanelMode.Invalid, recognition.Mode, "A narrow banner cannot identify the SoulMV panel.");
    Equal(
        LayoutRejectionReason.UnexpectedGreenBandCount,
        recognition.RejectionReason,
        "Narrow-banner rejection reason mismatch.");
}

static void RejectsIncompleteLayout()
{
    var recognition = TestLayoutRecognizer().Recognize(
        SyntheticFrame((25, 5, 0.90), (52, 5, 0.90)));

    Equal(PanelMode.Invalid, recognition.Mode, "A two-section fragment must not be accepted.");
}

static void RejectsOccludedPanel()
{
    var recognition = TestLayoutRecognizer().Recognize(
        SyntheticFrame((25, 5, 0.60), (52, 5, 0.60), (79, 5, 0.60)));

    Equal(PanelMode.Invalid, recognition.Mode, "A substantially occluded panel must be rejected.");
}

static void ToleratesGreenVariation()
{
    var recognition = TestLayoutRecognizer().Recognize(
        SyntheticFrameWithGreen((61, 112, 46), (22, 6, 0.90)));

    Equal(PanelMode.FullScreenCall, recognition.Mode, "A moderate color variation must remain recognizable.");
}

static void DoesNotExtractStartupCall()
{
    var extractor = CompleteExtractor();
    var processor = TestFrameProcessor(extractor);

    var result = processor.Process(SyntheticFrame((22, 6, 0.90)), Ms(1_000));

    Equal(
        FrameProcessingStatus.IgnoredUntilDashboard,
        result.Status,
        "Startup content must be ignored until a dashboard is seen.");
    Equal(0, extractor.InvocationCount, "Ignored startup content must not be sent to OCR.");
}

static void SelectsNameBeforePassword()
{
    var extractor = new StubTextExtractor(new ExtractedCallText(
        "CADASTRO",
        "PESSOA TESTE",
        "PUC0073",
        "RECEPÇÃO 1"));
    var processor = TestFrameProcessor(extractor);

    processor.Process(DashboardFrame(), TimeSpan.Zero);
    var detected = ProcessStableFrameCall(processor, 1_000);

    NotNull(detected, "A complete stable call must be detected.");
    Equal(IdentityKind.Name, detected.IdentityKind, "Name must have priority over password.");
    Equal("PESSOA TESTE", detected.Identity, "Selected identity mismatch.");
    Equal(
        Ms(1_600),
        extractor.LastObservedAt!.Value,
        "The extractor must receive the original frame timestamp.");
}

static void UsesPasswordWhenNameIsAbsent()
{
    var extractor = new StubTextExtractor(new ExtractedCallText(
        "CADASTRO",
        null,
        "PUC0073",
        "RECEPÇÃO 1"));
    var processor = TestFrameProcessor(extractor);

    processor.Process(DashboardFrame(), TimeSpan.Zero);
    var detected = ProcessStableFrameCall(processor, 1_000);

    NotNull(detected, "A password-only call must be detected.");
    Equal(IdentityKind.Password, detected.IdentityKind, "Password identity kind mismatch.");
    Equal("PUC0073", detected.Identity, "Password value mismatch.");
}

static void WaitsForCompleteText()
{
    var extractor = new StubTextExtractor(new ExtractedCallText(
        "CADASTRO",
        "PESSOA TESTE",
        null,
        null));
    var processor = TestFrameProcessor(extractor);
    var callFrame = SyntheticFrame((22, 6, 0.90));

    processor.Process(DashboardFrame(), TimeSpan.Zero);
    var first = processor.Process(callFrame, Ms(1_000));
    var second = processor.Process(callFrame, Ms(1_300));

    Equal(FrameProcessingStatus.IncompleteCall, first.Status, "Missing destination must reject the frame.");
    Equal(FrameProcessingStatus.IncompleteCall, second.Status, "Incomplete frames must remain rejected.");

    extractor.Result = new ExtractedCallText(
        "CADASTRO",
        "PESSOA TESTE",
        null,
        "RECEPÇÃO 1");

    var detected = ProcessStableFrameCall(processor, 1_600);
    NotNull(detected, "Complete frames after a partial reading must still be accepted.");
    Equal(Ms(1_000), detected.VisualStartedAt, "An initial full-screen frame may mark onset before OCR is complete.");
    Equal(Ms(2_200), detected.DetectedAt, "Incomplete frames must not advance OCR stability.");
}

static void RestartsStabilityAfterIncompleteText()
{
    var extractor = CompleteExtractor();
    var processor = TestFrameProcessor(extractor);
    var callFrame = SyntheticFrame((22, 6, 0.90));

    processor.Process(DashboardFrame(), TimeSpan.Zero);
    Equal(
        FrameProcessingStatus.CallObserved,
        processor.Process(callFrame, Ms(1_000)).Status,
        "The first complete frame must start a candidate.");
    Equal(
        FrameProcessingStatus.CallObserved,
        processor.Process(callFrame, Ms(1_300)).Status,
        "The second complete frame must remain pending.");

    extractor.Result = new ExtractedCallText(
        "CADASTRO",
        "PESSOA TESTE",
        null,
        null);
    Equal(
        FrameProcessingStatus.IncompleteCall,
        processor.Process(callFrame, Ms(1_600)).Status,
        "An incomplete OCR frame must reject the current composition.");

    extractor.Result = new ExtractedCallText(
        "CADASTRO",
        "PESSOA TESTE",
        null,
        "RECEPÇÃO 1");
    var restartedFirst = processor.Process(callFrame, Ms(1_900));
    var restartedSecond = processor.Process(callFrame, Ms(2_200));
    var restartedThird = processor.Process(callFrame, Ms(2_500));

    Equal(
        FrameProcessingStatus.CallObserved,
        restartedFirst.Status,
        "The first frame after an incomplete reading must restart stability.");
    Equal(
        FrameProcessingStatus.CallObserved,
        restartedSecond.Status,
        "The restarted candidate must still require the full stable window.");
    Equal(
        FrameProcessingStatus.CallDetected,
        restartedThird.Status,
        "Only three new coherent frames may emit after an incomplete reading.");
    NotNull(
        restartedThird.DetectedCall,
        "The detector must remain armed after discarding an incomplete candidate.");
}

static void DoesNotReemitAfterIncompleteText()
{
    var extractor = CompleteExtractor();
    var processor = TestFrameProcessor(extractor);
    var callFrame = SyntheticFrame((22, 6, 0.90));

    processor.Process(DashboardFrame(), TimeSpan.Zero);
    NotNull(
        ProcessStableFrameCall(processor, 1_000),
        "The initial stable call must be detected.");

    extractor.Result = new ExtractedCallText(
        "CADASTRO",
        "PESSOA TESTE",
        null,
        null);
    Equal(
        FrameProcessingStatus.IncompleteCall,
        processor.Process(callFrame, Ms(1_900)).Status,
        "An incomplete frame after emission must remain rejected.");

    extractor.Result = new ExtractedCallText(
        "CADASTRO",
        "PESSOA TESTE",
        null,
        "RECEPÇÃO 1");
    foreach (var observedAt in new[] { 2_200, 2_500, 2_800 })
    {
        var result = processor.Process(callFrame, Ms(observedAt));
        Equal(
            FrameProcessingStatus.CallObserved,
            result.Status,
            "The already emitted call must remain suppressed without a dashboard return.");
        True(
            result.DetectedCall is null,
            "An incomplete frame must not make persistent content emit twice.");
    }
}

static void PipelineDisarmsOnInvalidLayout()
{
    var extractor = CompleteExtractor();
    var processor = TestFrameProcessor(extractor);

    processor.Process(DashboardFrame(), TimeSpan.Zero);
    var transition = processor.Process(SolidFrame(192, 108, 40, 40, 40), Ms(1_000));
    var invalid = processor.Process(SolidFrame(192, 108, 40, 40, 40), Ms(1_800));
    var ignored = processor.Process(SyntheticFrame((22, 6, 0.90)), Ms(2_000));

    Equal(
        FrameProcessingStatus.LayoutTransitionObserved,
        transition.Status,
        "The first invalid frame must remain a pending transition.");
    Equal(FrameProcessingStatus.InvalidLayout, invalid.Status, "Invalid layout status mismatch.");
    True(!transition.PanelLost && invalid.PanelLost && !ignored.PanelLost, "Loss must be reported only when confirmed.");
    Equal(
        FrameProcessingStatus.IgnoredUntilDashboard,
        ignored.Status,
        "A call after an invalid layout must wait for a dashboard.");
    Equal(0, extractor.InvocationCount, "Disarmed calls must not be extracted.");
}

static void PreservesArmingAcrossBriefInvalidTransition()
{
    var extractor = CompleteExtractor();
    var processor = TestFrameProcessor(extractor);
    var invalidFrame = SolidFrame(192, 108, 40, 40, 40);

    processor.Process(DashboardFrame(), TimeSpan.Zero);

    foreach (var observedAt in new[] { 1_000, 1_200, 1_400 })
    {
        var transition = processor.Process(invalidFrame, Ms(observedAt));
        Equal(
            FrameProcessingStatus.LayoutTransitionObserved,
            transition.Status,
            "A sub-800-ms invalid sequence must remain a transition.");
    }

    Equal(0, extractor.InvocationCount, "Transition frames must never be sent to OCR.");

    var detected = ProcessStableFrameCall(processor, 1_600);

    NotNull(detected, "A stable call after the observed brief transition must be detected.");
    Equal(3, extractor.InvocationCount, "Only stable call frames may reach extraction.");
}

static void RestartsStabilityAfterBriefInvalidTransition()
{
    var extractor = CompleteExtractor();
    var processor = TestFrameProcessor(extractor);
    var callFrame = SyntheticFrame((22, 6, 0.90));
    var invalidFrame = SolidFrame(192, 108, 40, 40, 40);

    processor.Process(DashboardFrame(), TimeSpan.Zero);
    _ = processor.Process(callFrame, Ms(1_000));
    _ = processor.Process(callFrame, Ms(1_300));
    Equal(
        FrameProcessingStatus.LayoutTransitionObserved,
        processor.Process(invalidFrame, Ms(1_400)).Status,
        "A brief invalid frame must remain inside the grace period.");

    var restartedFirst = processor.Process(callFrame, Ms(1_600));
    var restartedSecond = processor.Process(callFrame, Ms(1_900));
    var restartedThird = processor.Process(callFrame, Ms(2_200));

    Equal(
        FrameProcessingStatus.CallObserved,
        restartedFirst.Status,
        "The first valid frame after a visual transition must restart stability.");
    Equal(
        FrameProcessingStatus.CallObserved,
        restartedSecond.Status,
        "A brief invalid transition must not preserve partial observations.");
    Equal(
        FrameProcessingStatus.CallDetected,
        restartedThird.Status,
        "Only a new uninterrupted stable window may emit the call.");
    NotNull(
        restartedThird.DetectedCall,
        "A brief invalid transition must preserve arming while resetting stability.");
}

static void DisarmsBeforeCallAfterLongInvalidGap()
{
    var extractor = CompleteExtractor();
    var processor = TestFrameProcessor(extractor);

    processor.Process(DashboardFrame(), TimeSpan.Zero);
    processor.Process(SolidFrame(192, 108, 40, 40, 40), Ms(1_000));
    var ignored = processor.Process(
        SyntheticFrame((22, 6, 0.90)),
        Ms(1_800));

    Equal(
        FrameProcessingStatus.IgnoredUntilDashboard,
        ignored.Status,
        "A call arriving after the grace period must require a new dashboard.");
    Equal(0, extractor.InvocationCount, "A call after confirmed loss must not reach OCR.");
    True(ignored.PanelLost, "The first valid frame after the grace period must also report the loss.");
}

static void PipelineDetectsIdenticalRecall()
{
    var extractor = CompleteExtractor();
    var processor = TestFrameProcessor(extractor);

    processor.Process(DashboardFrame(), TimeSpan.Zero);
    var first = ProcessStableFrameCall(processor, 1_000);
    processor.Process(DashboardFrame(), Ms(2_000));
    var recall = ProcessStableFrameCall(processor, 3_000);

    NotNull(first, "The first occurrence must be detected.");
    NotNull(recall, "The identical recall must be detected after the dashboard return.");
    Equal(first.Identity, recall.Identity, "Recall identity mismatch.");
    Equal(first.Destination, recall.Destination, "Recall destination mismatch.");
    Equal(Ms(1_000), first.VisualStartedAt, "The first call must use the first full-screen frame.");
    Equal(Ms(3_000), recall.VisualStartedAt, "The dashboard return must reset the visual start even for the same content.");
}

static async Task RunnerProcessesTimedSequence()
{
    var extractor = CompleteExtractor();
    var processor = TestFrameProcessor(extractor);
    var runner = new FrameProcessingRunner(processor);
    var source = StableCallSequence();

    var results = await CollectAsync(runner.RunAsync(source));
    var calls = results
        .Where(result => result.DetectedCall is not null)
        .Select(result => result.DetectedCall!)
        .ToArray();

    Equal(4, results.Count, "Every source frame must produce one processing result.");
    Equal(1, calls.Length, "The timed sequence must produce one detected call.");
    Equal("PESSOA TESTE", calls[0].Identity, "Detected identity mismatch.");
}

static async Task QueuesTimedScreenCall()
{
    var clock = new ManualTimestampProvider();
    clock.Advance(TimeSpan.FromSeconds(43));
    var captureStartedAt = clock.GetTimestamp();
    var extractor = CompleteExtractor();
    var complete = extractor.Result;
    var dashboard = DashboardFrame();
    var fullScreen = SyntheticFrame((22, 6, 0.90));
    var capture = new StubScreenPixelCapture(index =>
    {
        clock.Advance(Ms(300));
        extractor.Result = index == 2 ? complete with { Destination = null } : complete;
        return index == 1 ? dashboard : fullScreen;
    });
    var source = new ScreenFrameSource(capture, new ScreenFrameSourceOptions
    {
        Region = new ScreenRegion(0, 0, 192, 108),
    }, clock);
    var runner = new FrameProcessingRunner(TestFrameProcessor(extractor));
    var results = await TakeAsync(runner.RunAsync(source), count: 5);

    Equal(FrameProcessingStatus.IncompleteCall, results[1].Status, "The first call frame must have incomplete OCR.");
    Equal(1, results.Count(result => result.DetectedCall is not null), "Only the stable call must be detected.");
    var call = results[4].DetectedCall;
    NotNull(call, "The final frame must confirm the call after OCR stabilizes.");
    Equal(Ms(600), call.VisualStartedAt, "The visual start must retain the incomplete frame's relative time.");
    Equal(Ms(1_500), call.DetectedAt, "Detection must retain the confirming frame's relative time.");

    clock.Advance(TimeSpan.FromSeconds(2));
    var queue = new AnnouncementQueue(capacity: 1, clock);
    var configuration = new MonitoringConfigurationLoader().Parse(
        """
        {
          "destinationPronunciations": { " recepção  1 ": "recepção um" },
          "announcementTemplate": "Atenção, {identificação}. Seu destino é {destino}."
        }
        """);
    var pronunciations = configuration.CreateDestinationPronunciationMap();
    NotNull(pronunciations, "The configured pronunciation map must be loaded.");
    var template = configuration.CreateAnnouncementTemplate();
    NotNull(template, "The configured announcement template must be loaded.");
    Equal(AnnouncementEnqueueResult.Accepted, queue.Enqueue(call, pronunciations, template), "The queue must accept a call from its clock.");
    var announcement = queue.Dequeue();
    NotNull(announcement, "The call must be queued for playback.");
    Equal("Atenção, PESSOA TESTE. Seu destino é recepção um.", announcement.Text, "Queueing must apply the template and the mapped pronunciation.");
    Equal(captureStartedAt + Ms(600).Ticks, announcement.VisualStartTimestamp, "The visual timestamp must come from the first call frame.");
    Equal(captureStartedAt + Ms(1_500).Ticks, announcement.DetectedTimestamp, "The detection timestamp must come from the confirming frame.");

    clock.Advance(TimeSpan.FromSeconds(13));
    Equal(AnnouncementEnqueueResult.Expired, queue.Enqueue(call), "A call must expire 15 seconds after detection.");
    True(queue.Dequeue() is null, "The expired call must not reach playback.");
}

static void RejectsUnalignedCallTimestamps()
{
    var clock = new ManualTimestampProvider();
    var otherClock = new ManualTimestampProvider();
    var queue = new AnnouncementQueue(capacity: 1, clock);
    var replay = new DetectedCall("CADASTRO", IdentityKind.Name, "PESSOA TESTE", "RECEPÇÃO 1", TimeSpan.Zero);
    var validTimestamp = new MonotonicTimestamp(clock, clock.GetTimestamp());
    var unrelatedTimestamp = new MonotonicTimestamp(otherClock, otherClock.GetTimestamp());

    Throws<ArgumentException>(() => queue.Enqueue(replay), "Relative replay times cannot be used for live announcements.");
    Throws<ArgumentException>(
        () => queue.Enqueue(replay with { VisualStartTimestamp = unrelatedTimestamp, DetectionTimestamp = validTimestamp }),
        "The first frame must come from the queue clock.");
    Throws<ArgumentException>(
        () => queue.Enqueue(replay with { VisualStartTimestamp = validTimestamp, DetectionTimestamp = unrelatedTimestamp }),
        "The confirming frame must come from the queue clock.");
    True(queue.Dequeue() is null, "Invalid clock metadata must not modify the queue.");
}

static void CountsOcrMonitoringResults()
{
    var statistics = new OcrMonitoringStatistics();
    statistics.Observe(FrameProcessingStatus.IgnoredUntilDashboard, panelLost: false);
    statistics.Observe(FrameProcessingStatus.DashboardObserved, panelLost: false);
    statistics.Observe(FrameProcessingStatus.IncompleteCall, panelLost: false);
    statistics.Observe(FrameProcessingStatus.IncompleteCall, panelLost: false);
    statistics.Observe(FrameProcessingStatus.CallObserved, panelLost: false);
    statistics.Observe(FrameProcessingStatus.CallDetected, panelLost: false);
    statistics.Observe(FrameProcessingStatus.CallObserved, panelLost: false);
    Equal(1L, statistics.ConfirmedCalls, "Only emitted occurrences should be counted.");
    Equal(1L, statistics.IncompleteReadPeriods, "Consecutive incomplete frames form one period.");
    Equal(0L, statistics.Recoveries, "Initial arming is not a recovery.");

    statistics.Observe(FrameProcessingStatus.IncompleteCall, panelLost: false);
    statistics.Observe(FrameProcessingStatus.LayoutTransitionObserved, panelLost: false);
    statistics.Observe(FrameProcessingStatus.DashboardObserved, panelLost: true);
    statistics.Observe(FrameProcessingStatus.DashboardObserved, panelLost: false);
    statistics.Observe(FrameProcessingStatus.CallDetected, panelLost: false);
    statistics.Observe(FrameProcessingStatus.InvalidLayout, panelLost: true);
    statistics.Observe(FrameProcessingStatus.InvalidLayout, panelLost: false);
    statistics.Observe(FrameProcessingStatus.IgnoredUntilDashboard, panelLost: false);
    Equal(2L, statistics.ConfirmedCalls, "A subsequent confirmed occurrence must increment the total.");
    Equal(2L, statistics.IncompleteReadPeriods, "A separate incomplete period should increment the total.");
    Equal(2L, statistics.PanelLosses, "Only confirmed losses should be counted.");
    Equal(1L, statistics.Recoveries, "Loss and return can share one observation and must count once.");

    statistics.Observe(FrameProcessingStatus.DashboardObserved, panelLost: false);
    Equal(2L, statistics.Recoveries, "The second recovery requires a dashboard after the loss.");
}

static async Task MonitoringQueuesCallsUntilPanelLoss()
{
    var clock = new ManualTimestampProvider();
    clock.Advance(Ms(4_000));
    var queue = new AnnouncementQueue(capacity: 1, clock);
    _ = queue.Enqueue("Anúncio pendente anterior.", clock.GetTimestamp());
    var runner = new AnnouncementMonitoringRunner(TestFrameProcessor(CompleteExtractor()), queue);

    var dashboard = DashboardFrame();
    var call = SyntheticFrame((22, 6, 0.90));
    var invalid = SolidFrame(192, 108, 40, 40, 40);
    var source = new FrameSequenceSource(new (Rgb24Frame Frame, int At)[]
    {
        (call, 0),
        (dashboard, 100),
        (call, 200), (call, 500), (call, 800),
        (invalid, 900), (dashboard, 1_000),
        (call, 1_100), (call, 1_400), (call, 1_700),
        (invalid, 1_800), (dashboard, 2_600),
        (call, 2_700), (call, 3_000), (call, 3_300),
    }.Select(sample => new CapturedFrame(
        sample.Frame, Ms(sample.At), new MonotonicTimestamp(clock, Ms(sample.At).Ticks))));

    var results = await CollectAsync(runner.RunAsync(source));

    Equal(FrameProcessingStatus.IgnoredUntilDashboard, results[0].Status, "Content already on-screen at startup must be ignored.");
    True(results[4].EnqueueResult is AnnouncementEnqueueResult.Accepted, "The first new call must fit after stale contents are cleared.");
    True(results[9].EnqueueResult is AnnouncementEnqueueResult.Full, "A brief layout transition must preserve the pending call.");
    True(!results[5].PanelLost && !results[6].PanelLost && !results[10].PanelLost, "An unconfirmed transition must not signal a loss.");
    True(results[11].PanelLost, "A dashboard returning after the grace period must signal the preceding loss.");
    Equal(FrameProcessingStatus.DashboardObserved, results[11].Status, "The returning dashboard must also rearm detection.");
    True(results[14].EnqueueResult is AnnouncementEnqueueResult.Accepted, "Recovery must leave space for a new call.");
    Equal(3, results.Count(result => result.EnqueueResult.HasValue), "Only confirmed detections may reach the queue.");
    True(queue.Dequeue() is null, "Ending monitoring must clear pending announcements.");
}

static async Task InterruptedMonitoringClearsPendingCalls(bool failCapture)
{
    var clock = new ManualTimestampProvider();
    var dashboard = DashboardFrame();
    var call = SyntheticFrame((22, 6, 0.90));
    var capture = new StubScreenPixelCapture(index =>
    {
        if (failCapture && index == 5)
        {
            throw new IOException("The synthetic capture failed.");
        }

        clock.Advance(Ms(300));
        return index == 1 ? dashboard : call;
    });
    var source = new ScreenFrameSource(capture, new ScreenFrameSourceOptions
    {
        Region = new ScreenRegion(0, 0, 192, 108),
    }, clock);
    var queue = new AnnouncementQueue(capacity: 1, clock);
    var runner = new AnnouncementMonitoringRunner(TestFrameProcessor(CompleteExtractor()), queue);
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));

    var accepted = false;
    var interrupted = false;
    try
    {
        await foreach (var result in runner.RunAsync(source, cancellation.Token))
        {
            if (result.EnqueueResult is AnnouncementEnqueueResult.Accepted)
            {
                accepted = true;
                if (!failCapture)
                {
                    cancellation.Cancel();
                }
            }
        }
    }
    catch (OperationCanceledException) when (!failCapture && cancellation.IsCancellationRequested)
    {
        interrupted = true;
    }
    catch (IOException) when (failCapture)
    {
        interrupted = true;
    }

    True(accepted && interrupted, "The interruption must reach the caller after the call was queued.");
    True(queue.Dequeue() is null, "The interruption must drop the pending call.");

    var restarted = new FrameSequenceSource([new CapturedFrame(call, TimeSpan.Zero)]);
    var restartResult = (await CollectAsync(runner.RunAsync(restarted))).Single();
    Equal(FrameProcessingStatus.IgnoredUntilDashboard, restartResult.Status, "After restarting, a visible call must not be treated as new.");
    True(restartResult.EnqueueResult is null, "Restarting must not restore any existing audio.");
}

static async Task RunnerResetsAfterSequence()
{
    var extractor = CompleteExtractor();
    var processor = TestFrameProcessor(extractor);
    var runner = new FrameProcessingRunner(processor);

    _ = await CollectAsync(runner.RunAsync(StableCallSequence()));

    var resultAfterCompletion = processor.Process(
        SyntheticFrame((22, 6, 0.90)),
        Ms(3_000));

    Equal(
        FrameProcessingStatus.IgnoredUntilDashboard,
        resultAfterCompletion.Status,
        "A completed run must not leave the processor armed.");
}

static void RejectsOutOfOrderFrameSequence()
{
    var callFrame = SyntheticFrame((22, 6, 0.90));

    Throws<ArgumentException>(
        () => _ = new FrameSequenceSource(new[]
        {
            new CapturedFrame(callFrame, Ms(1_000)),
            new CapturedFrame(callFrame, Ms(999)),
        }),
        "An out-of-order frame sequence must be rejected before processing.");
}

static async Task CancelledRunnerResetsState()
{
    var extractor = CompleteExtractor();
    var processor = TestFrameProcessor(extractor);
    var runner = new FrameProcessingRunner(processor);
    using var cancellation = new CancellationTokenSource();
    var cancellationObserved = false;

    try
    {
        await foreach (var result in runner.RunAsync(StableCallSequence(), cancellation.Token))
        {
            Equal(
                FrameProcessingStatus.DashboardObserved,
                result.Status,
                "The first replay frame must be the dashboard.");
            cancellation.Cancel();
        }
    }
    catch (OperationCanceledException)
    {
        cancellationObserved = true;
    }

    True(cancellationObserved, "Cancellation must stop sequence processing.");

    var resultAfterCancellation = processor.Process(
        SyntheticFrame((22, 6, 0.90)),
        Ms(3_000));

    Equal(
        FrameProcessingStatus.IgnoredUntilDashboard,
        resultAfterCancellation.Status,
        "Cancellation must clear the armed state.");
}

static void ConvertsPaddedBgrToPackedRgb()
{
    var source = new byte[]
    {
        30, 20, 10,
        60, 50, 40,
        0, 0,
    };

    var converted = PixelBufferConverter.PaddedBgr24ToRgb24(
        source,
        width: 2,
        height: 1,
        sourceStride: 8);

    SequenceEqual(
        new byte[] { 10, 20, 30, 40, 50, 60 },
        converted,
        "BGR to RGB conversion mismatch.");
}

static void ConvertsBgraVideoPixelsToPackedRgb()
{
    var source = new byte[]
    {
        30, 20, 10, 255,
        60, 50, 40, 128,
        0, 0, 0, 0,
        90, 80, 70, 255,
        120, 110, 100, 255,
        0, 0, 0, 0,
    };

    var converted = PixelBufferConverter.Bgra32ToRgb24(
        source,
        width: 2,
        height: 2,
        sourceStride: 12);

    SequenceEqual(
        new byte[]
        {
            10, 20, 30,
            40, 50, 60,
            70, 80, 90,
            100, 110, 120,
        },
        converted,
        "BGRA rows must become packed RGB without alpha or padding.");
}

static void CropsFrameIntoIndependentMemory()
{
    const int width = 4;
    const int height = 3;
    var sourcePixels = new byte[width * height * 3];

    for (var y = 0; y < height; y++)
    {
        for (var x = 0; x < width; x++)
        {
            var pixel = ((y * width) + x) * 3;
            var value = (byte)((y * 10) + x);
            sourcePixels[pixel] = value;
            sourcePixels[pixel + 1] = (byte)(value + 100);
            sourcePixels[pixel + 2] = (byte)(value + 200);
        }
    }

    var frame = new Rgb24Frame(width, height, sourcePixels);
    var cropped = frame.Crop(new FrameRegion(left: 1, top: 1, width: 2, height: 2));
    var expected = new byte[]
    {
        11, 111, 211,
        12, 112, 212,
        21, 121, 221,
        22, 122, 222,
    };

    Equal(2, cropped.Width, "The cropped width is incorrect.");
    Equal(2, cropped.Height, "The cropped height is incorrect.");
    SequenceEqual(expected, cropped.PixelData.ToArray(), "The cropped pixels are incorrect.");

    Array.Fill(sourcePixels, (byte)0);
    SequenceEqual(
        expected,
        cropped.PixelData.ToArray(),
        "A crop must not retain the source frame buffer.");
}

static void RejectsInvalidFrameRegions()
{
    var frame = SolidFrame(4, 3, 10, 20, 30);

    Throws<ArgumentOutOfRangeException>(
        () => new FrameRegion(-1, 0, 1, 1),
        "A negative left coordinate must be rejected.");
    Throws<ArgumentOutOfRangeException>(
        () => new FrameRegion(0, -1, 1, 1),
        "A negative top coordinate must be rejected.");
    Throws<ArgumentOutOfRangeException>(
        () => new FrameRegion(0, 0, 0, 1),
        "A zero-width region must be rejected.");
    Throws<ArgumentOutOfRangeException>(
        () => new FrameRegion(0, 0, 1, 0),
        "A zero-height region must be rejected.");
    Throws<OverflowException>(
        () => new FrameRegion(int.MaxValue, 0, 1, 1),
        "A region whose right edge overflows must be rejected.");
    Throws<ArgumentException>(
        () => frame.Crop(default),
        "A default empty region must be rejected.");
    Throws<ArgumentException>(
        () => frame.Crop(new FrameRegion(3, 0, 2, 1)),
        "A region beyond the right edge must be rejected.");
    Throws<ArgumentException>(
        () => frame.Crop(new FrameRegion(0, 2, 1, 2)),
        "A region beyond the bottom edge must be rejected.");
}

static void ExtractsAssociatedCallRegions()
{
    const int width = 8;
    const int height = 4;
    var pixels = FilledPixels(width, height, 245, 245, 245);
    FillRectangle(pixels, width, 0, 0, 4, 2, 200, 10, 10);
    FillRectangle(pixels, width, 4, 0, 4, 2, 10, 200, 10);
    FillRectangle(pixels, width, 0, 2, 4, 2, 10, 10, 200);
    FillRectangle(pixels, width, 4, 2, 4, 2, 200, 200, 10);
    var capturedFrame = new CapturedFrame(
        new Rgb24Frame(width, height, pixels),
        Ms(1_234));
    var extractor = new CallFrameRegionExtractor(new CallRegionLayout(
        sector: new FrameRegion(0, 0, 4, 2),
        name: new FrameRegion(4, 0, 4, 2),
        password: new FrameRegion(0, 2, 4, 2),
        destination: new FrameRegion(4, 2, 4, 2)));

    var regions = extractor.Extract(capturedFrame);

    Equal(Ms(1_234), regions.ObservedAt, "The source frame timestamp must be preserved.");
    SequenceEqual(
        FilledPixels(4, 2, 200, 10, 10),
        regions.Sector.PixelData.ToArray(),
        "The sector region came from the wrong area.");
    SequenceEqual(
        FilledPixels(4, 2, 10, 200, 10),
        regions.Name.PixelData.ToArray(),
        "The name region came from the wrong area.");
    SequenceEqual(
        FilledPixels(4, 2, 10, 10, 200),
        regions.Password.PixelData.ToArray(),
        "The password region came from the wrong area.");
    SequenceEqual(
        FilledPixels(4, 2, 200, 200, 10),
        regions.Destination.PixelData.ToArray(),
        "The destination region came from the wrong area.");
}

static void RejectsCallRegionLayoutOutsideFrame()
{
    var validRegion = new FrameRegion(0, 0, 1, 1);

    Throws<ArgumentException>(
        () => new CallRegionLayout(
            default,
            validRegion,
            validRegion,
            validRegion),
        "A default unconfigured call region must be rejected.");

    var extractor = new CallFrameRegionExtractor(new CallRegionLayout(
        validRegion,
        validRegion,
        validRegion,
        new FrameRegion(3, 2, 2, 1)));
    var capturedFrame = new CapturedFrame(
        SolidFrame(4, 3, 245, 245, 245),
        TimeSpan.Zero);

    Throws<ArgumentException>(
        () => extractor.Extract(capturedFrame),
        "A call region outside the captured frame must reject the whole batch.");
}

static void ConvertsRgbToDeterministicLuminance()
{
    var frame = new Rgb24Frame(
        width: 5,
        height: 1,
        new byte[]
        {
            0, 0, 0,
            255, 255, 255,
            255, 0, 0,
            0, 255, 0,
            0, 0, 255,
        });

    var luminance = Rgb24LuminanceConverter.Convert(frame);

    Equal(5, luminance.Width, "The luminance width was not preserved.");
    Equal(1, luminance.Height, "The luminance height was not preserved.");
    SequenceEqual(
        new byte[] { 0, 255, 77, 149, 29 },
        luminance.PixelData.ToArray(),
        "RGB colors were converted with unexpected luminance weights.");
    Throws<ArgumentException>(
        () => new Luminance8Frame(2, 2, new byte[3]),
        "A luminance frame with incomplete pixels must be rejected.");
}

static void PreparesAssociatedLuminanceRegions()
{
    const int width = 4;
    const int height = 4;
    var pixels = FilledPixels(width, height, 0, 0, 0);
    FillRectangle(pixels, width, 0, 0, 2, 2, 255, 0, 0);
    FillRectangle(pixels, width, 2, 0, 2, 2, 0, 255, 0);
    FillRectangle(pixels, width, 0, 2, 2, 2, 0, 0, 255);
    FillRectangle(pixels, width, 2, 2, 2, 2, 255, 255, 255);
    var regions = new CallFrameRegionExtractor(new CallRegionLayout(
        sector: new FrameRegion(0, 0, 2, 2),
        name: new FrameRegion(2, 0, 2, 2),
        password: new FrameRegion(0, 2, 2, 2),
        destination: new FrameRegion(2, 2, 2, 2)))
        .Extract(new CapturedFrame(
            new Rgb24Frame(width, height, pixels),
            Ms(2_345)));

    var prepared = new CallRegionLuminancePreprocessor().Prepare(regions);

    Equal(Ms(2_345), prepared.ObservedAt, "Preprocessing must preserve the timestamp.");
    SequenceEqual(
        new byte[] { 77, 77, 77, 77 },
        prepared.Sector.PixelData.ToArray(),
        "The sector luminance came from the wrong region.");
    SequenceEqual(
        new byte[] { 149, 149, 149, 149 },
        prepared.Name.PixelData.ToArray(),
        "The name luminance came from the wrong region.");
    SequenceEqual(
        new byte[] { 29, 29, 29, 29 },
        prepared.Password.PixelData.ToArray(),
        "The password luminance came from the wrong region.");
    SequenceEqual(
        new byte[] { 255, 255, 255, 255 },
        prepared.Destination.PixelData.ToArray(),
        "The destination luminance came from the wrong region.");
}

static void ReadsEachOcrFieldFromAssociatedRegion()
{
    const int width = 4;
    const int height = 4;
    var pixels = FilledPixels(width, height, 0, 0, 0);
    FillRectangle(pixels, width, 0, 0, 2, 2, 255, 0, 0);
    FillRectangle(pixels, width, 2, 0, 2, 2, 0, 255, 0);
    FillRectangle(pixels, width, 0, 2, 2, 2, 0, 0, 255);
    FillRectangle(pixels, width, 2, 2, 2, 2, 255, 255, 255);
    var reader = new RecordingOcrRegionReader(new Dictionary<OcrFieldKind, OcrRegionRead>
    {
        [OcrFieldKind.Sector] = new OcrRegionRead("CLASSIFICAÇÃO", 0.91),
        [OcrFieldKind.Name] = new OcrRegionRead("  PESSOA FICTÍCIA\r\nTESTE  ", 0.88),
        [OcrFieldKind.Password] = new OcrRegionRead("TST0001", 0.94),
        [OcrFieldKind.Destination] = new OcrRegionRead("CONSULT. 03", 0.89),
    });
    var extractor = new CallRegionTextExtractor(
        new CallRegionLayout(
            sector: new FrameRegion(0, 0, 2, 2),
            name: new FrameRegion(2, 0, 2, 2),
            password: new FrameRegion(0, 2, 2, 2),
            destination: new FrameRegion(2, 2, 2, 2)),
        reader);

    var extracted = extractor.ExtractCall(new CapturedFrame(
        new Rgb24Frame(width, height, pixels),
        Ms(3_456)));

    Equal("CLASSIFICAÇÃO", extracted.Sector!, "The sector OCR text was not preserved.");
    Equal("PESSOA FICTÍCIA TESTE", extracted.Name!, "The name OCR text was not preserved.");
    Equal("TST0001", extracted.Password!, "The password OCR text was not preserved.");
    Equal("CONSULT. 03", extracted.Destination!, "The destination OCR text was not preserved.");
    Equal(4, reader.Invocations.Count, "Every OCR field must be read exactly once.");
    Equal(OcrFieldKind.Sector, reader.Invocations[0].Field, "Sector OCR order mismatch.");
    Equal((byte)77, reader.Invocations[0].FirstPixel, "Sector received the wrong region.");
    Equal(OcrFieldKind.Name, reader.Invocations[1].Field, "Name OCR order mismatch.");
    Equal((byte)149, reader.Invocations[1].FirstPixel, "Name received the wrong region.");
    Equal(OcrFieldKind.Password, reader.Invocations[2].Field, "Password OCR order mismatch.");
    Equal((byte)29, reader.Invocations[2].FirstPixel, "Password received the wrong region.");
    Equal(OcrFieldKind.Destination, reader.Invocations[3].Field, "Destination OCR order mismatch.");
    Equal((byte)255, reader.Invocations[3].FirstPixel, "Destination received the wrong region.");
}

static void RejectsInvalidOcrConfidence()
{
    var valid = new OcrRegionRead("texto bruto", 0.85);

    Equal("texto bruto", valid.Text!, "OCR text must remain unmodified.");
    Equal(0.85, valid.Confidence!.Value, "Valid OCR confidence was not preserved.");
    Throws<ArgumentOutOfRangeException>(
        () => new OcrRegionRead("texto", -0.01),
        "Negative OCR confidence must be rejected.");
    Throws<ArgumentOutOfRangeException>(
        () => new OcrRegionRead("texto", 1.01),
        "OCR confidence above one must be rejected.");
    Throws<ArgumentOutOfRangeException>(
        () => new OcrRegionRead("texto", double.NaN),
        "NaN OCR confidence must be rejected.");
}

static void NormalizesOcrWhitespaceAndAccents()
{
    var result = OcrTextNormalizer.Normalize(new OcrRegionRead(
        "  PESSOA\r\nFICTI\u0301CIA\t TESTE  ",
        confidence: 0.01));

    True(result.IsAccepted, "Valid low-confidence text must remain eligible for validation.");
    Equal(
        OcrTextRejectionReason.None,
        result.RejectionReason,
        "Valid text must not have a rejection reason.");
    Equal(
        "PESSOA FICTÍCIA TESTE",
        result.Text!,
        "Whitespace must collapse and decomposed accents must use Unicode Form C.");

    var abbreviation = OcrTextNormalizer.Normalize(
        new OcrRegionRead("CONSULT. 03"));
    True(abbreviation.IsAccepted, "A single abbreviation period must not be treated as ellipsis.");
    Equal("CONSULT. 03", abbreviation.Text!, "Valid punctuation must be preserved.");
}

static void RejectsIncompleteOrUnsafeOcrText()
{
    AssertOcrRejection(null, OcrTextRejectionReason.Missing);
    AssertOcrRejection("  \r\n\t  ", OcrTextRejectionReason.Missing);
    AssertOcrRejection("PESSOA TESTE...", OcrTextRejectionReason.Ellipsis);
    AssertOcrRejection("PESSOA TESTE…", OcrTextRejectionReason.Ellipsis);
    AssertOcrRejection("PESSOA\u0001TESTE", OcrTextRejectionReason.InvalidCharacters);
    AssertOcrRejection("PESSOA\u200BTESTE", OcrTextRejectionReason.InvalidCharacters);
    AssertOcrRejection("PESSOA\uFFFDTESTE", OcrTextRejectionReason.InvalidCharacters);

    var boundary = OcrTextNormalizer.Normalize(new OcrRegionRead(
        "PESSOA TESTE",
        confidence: 0.99,
        touchesBoundary: true));
    False(boundary.IsAccepted, "Text touching a crop boundary must be rejected.");
    Equal(
        OcrTextRejectionReason.TouchesBoundary,
        boundary.RejectionReason,
        "Boundary rejection reason mismatch.");
    True(boundary.Text is null, "Rejected OCR text must not escape validation.");
}

static void AppliesOcrFieldCharacterRules()
{
    var password = OcrTextNormalizer.Normalize(
        OcrFieldKind.Password,
        new OcrRegionRead("TST0001"));
    True(password.IsAccepted, "An alphanumeric password must be accepted.");

    var punctuatedPassword = OcrTextNormalizer.Normalize(
        OcrFieldKind.Password,
        new OcrRegionRead("TST-0001"));
    False(punctuatedPassword.IsAccepted, "Password punctuation must be rejected.");
    Equal(
        OcrTextRejectionReason.InvalidCharacters,
        punctuatedPassword.RejectionReason,
        "Password punctuation rejection reason mismatch.");

    var destination = OcrTextNormalizer.Normalize(
        OcrFieldKind.Destination,
        new OcrRegionRead("CONSULT. 03-A"));
    True(destination.IsAccepted, "Destination punctuation must remain available.");
    Equal(
        "CONSULT. 03-A",
        destination.Text!,
        "Valid destination punctuation must be preserved.");

    foreach (var field in Enum.GetValues<OcrFieldKind>())
    {
        var symbol = OcrTextNormalizer.Normalize(
            field,
            new OcrRegionRead("TESTE 🚨"));
        False(symbol.IsAccepted, $"Symbols must be rejected for {field}.");
        True(symbol.Text is null, $"Rejected {field} text must not escape validation.");
    }
}

static void DoesNotExposeRejectedOcrFieldText()
{
    var reader = new RecordingOcrRegionReader(new Dictionary<OcrFieldKind, OcrRegionRead>
    {
        [OcrFieldKind.Sector] = new OcrRegionRead("CLASSIFICAÇÃO"),
        [OcrFieldKind.Name] = new OcrRegionRead("PESSOA FICTÍCIA"),
        [OcrFieldKind.Password] = new OcrRegionRead("TST-0001"),
        [OcrFieldKind.Destination] = new OcrRegionRead("CONSULT. 03"),
    });
    var extractor = new CallRegionTextExtractor(
        new CallRegionLayout(
            sector: new FrameRegion(0, 0, 1, 1),
            name: new FrameRegion(1, 0, 1, 1),
            password: new FrameRegion(0, 1, 1, 1),
            destination: new FrameRegion(1, 1, 1, 1)),
        reader);

    var extracted = extractor.ExtractCall(new CapturedFrame(
        new Rgb24Frame(2, 2, FilledPixels(2, 2, 255, 255, 255)),
        Ms(4_000)));

    Equal("PESSOA FICTÍCIA", extracted.Name!, "Valid name text must be preserved.");
    True(extracted.Password is null, "Rejected password text must not leave the extractor.");
    Equal("CONSULT. 03", extracted.Destination!, "Valid destination must be preserved.");
}

#if COMPARE_WINDOWS_OCR
static int CompareWindowsOcr()
{
    var windows = WindowsOcrRegionReader.TryCreate();
    if (windows is null)
    {
        Console.Error.WriteLine("Windows OCR pt-BR is unavailable in this environment.");
        return 2;
    }

    using var tesseract = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));
    var cases = SyntheticOcrMatrix.Create();
    var destination = cases.Single(testCase => testCase.Id == "OCR-006");
    var probes = cases.Select(testCase => (Case: testCase, ExpectText: true))
        .Append((destination with { Id = "OCR-CLIPPED", Left = -12 }, false))
        .Append((destination with { Id = "OCR-BLANK", RenderedText = string.Empty }, false));

    var mismatches = 0;
    Console.WriteLine("Case | Tesseract pt | Windows OCR pt-BR");
    foreach (var (testCase, expectText) in probes)
    {
        CompareRead(
            testCase.Id,
            testCase.Field,
            RenderSyntheticText(testCase),
            expectText ? testCase.ExpectedText : null);
    }

    var unstablePassword = SyntheticCallMatrix.Create().Single(testCase => testCase.Id == "SYN-092");
    var sample = 0;
    foreach (var (layout, frame) in TemporallyJitteredOcrFixtures(unstablePassword))
    {
        sample++;
        CompareRead(
            $"SYN-092-{sample}",
            OcrFieldKind.Password,
            Rgb24LuminanceConverter.Convert(frame.Crop(layout.Password)),
            unstablePassword.Password);
    }

    return mismatches == 0 ? 0 : 1;

    void CompareRead(string id, OcrFieldKind field, Luminance8Frame frame, string? expected)
    {
        var baseline = ScoreRead(tesseract, field, frame, expected);
        var candidate = ScoreRead(windows, field, frame, expected);
        if (baseline == "incorrect" || candidate == "incorrect")
        {
            mismatches++;
        }

        Console.WriteLine($"{id} | {baseline} | {candidate}");
    }
}

static string ScoreRead(
    IOcrRegionReader reader,
    OcrFieldKind field,
    Luminance8Frame frame,
    string? expected)
{
    var result = OcrTextNormalizer.Normalize(field, reader.Read(field, frame));
    if (!result.IsAccepted)
    {
        return $"rejected ({result.RejectionReason})";
    }

    return string.Equals(result.Text, expected, StringComparison.Ordinal)
        ? "exact"
        : "incorrect";
}
#endif

static void RejectsIncompleteFaberPackage()
{
    Throws<FileNotFoundException>(
        () => new PiperSpeechEngine(AppContext.BaseDirectory),
        "A missing local model must fail before invoking the native engine.");
}

static void ChecksLocalVoiceCatalog()
{
    const string alternate = "pt_BR-alternativa-medium";
    var root = Directory.CreateTempSubdirectory("VerboEmTela-voices-").FullName;
    try
    {
        var defaultVoice = Path.Combine(root, "package", "faber");
        var configurationPath = Path.Combine(root, "settings", "monitoring.json");
        var voiceRoot = Path.Combine(Path.GetDirectoryName(configurationPath)!, "vozes");
        CreateVoiceFiles(defaultVoice, PiperSpeechEngine.DefaultVoiceId);
        var installed = Path.Combine(voiceRoot, alternate);
        CreateVoiceFiles(installed, alternate);
        CreateVoiceFiles(Path.Combine(voiceRoot, "en_US-example-medium"), "en_US-example-medium");
        Directory.CreateDirectory(Path.Combine(voiceRoot, "pt_BR-incompleta-medium"));

        var catalog = new LocalVoiceCatalog(defaultVoice, configurationPath);
        SequenceEqual(new[] { PiperSpeechEngine.DefaultVoiceId, alternate }, catalog.VoiceIds,
            "List Faber first and include only complete local pt-BR alternatives.");
        catalog.EnsureAvailable(null);
        catalog.EnsureAvailable(alternate);
        Throws<FileNotFoundException>(() => catalog.Open("../pt_BR-alternativa-medium"), "Selections cannot escape the local catalog.");
        File.Delete(Path.Combine(installed, "tokens.txt"));
        Throws<FileNotFoundException>(() => catalog.Open(alternate), "A removed model must fail instead of silently choosing Faber.");
        SequenceEqual(new[] { PiperSpeechEngine.DefaultVoiceId }, new LocalVoiceCatalog(defaultVoice, null).VoiceIds,
            "Retain the default voice when running without a configuration file.");
    }
    finally
    {
        Directory.Delete(root, recursive: true);
    }

    static void CreateVoiceFiles(string directory, string id)
    {
        var phonemes = Directory.CreateDirectory(Path.Combine(directory, "espeak-ng-data"));
        File.WriteAllText(Path.Combine(directory, $"{id}.onnx"), "fixture");
        File.WriteAllText(Path.Combine(directory, "tokens.txt"), "fixture");
        File.WriteAllText(Path.Combine(phonemes.FullName, "phontab"), "fixture");
    }
}

static async Task WaitsForNativeCallDelayAsync()
{
    var configuration = new MonitoringConfigurationLoader().Parse(
        """{ "announcementDelayMilliseconds": 2000, "announcementSpeed": 1.25 }""");
    var startDelay = TimeSpan.FromMilliseconds(configuration.AnnouncementDelayMilliseconds!.Value);
    var clock = new ManualTimestampProvider(suspendTimers: true);
    var visualStart = clock.GetTimestamp();
    clock.Advance(TimeSpan.FromMilliseconds(600));
    var queue = new AnnouncementQueue(capacity: 1, clock);
    _ = queue.Enqueue("Sala extra.", clock.GetTimestamp(), visualStart);
    clock.Advance(TimeSpan.FromMilliseconds(200));
    var speech = new StubSpeechEngine(() =>
    {
        clock.Advance(TimeSpan.FromMilliseconds(200));
        return new SynthesizedSpeech(new[] { 0.5f }, 22_050);
    });
    var output = new StubAudioOutput();
    var player = new AnnouncementQueuePlayer(queue, speech, output, startDelay, (float)configuration.AnnouncementSpeed);

    var playback = player.PlayNextAsync();
    Equal(1.25f, speech.LastSpeed, "The configured speed must be passed to synthesis before applying the remaining delay.");
    Equal(0, output.PlayCount, "Playback must wait for the native sound window.");
    Equal(TimeSpan.FromSeconds(1), clock.LastTimerDelay.GetValueOrDefault(), "The delay must discount detection, queueing and synthesis.");
    clock.Advance(TimeSpan.FromSeconds(1));
    clock.FireSuspendedTimer();

    Equal(AnnouncementPlaybackResult.Played, await playback.WaitAsync(TimeSpan.FromSeconds(2)), "Playback must start once the configured delay has elapsed.");
    Equal(1, output.PlayCount, "The announcement must reach the output exactly once.");
}

static async Task ExpiredBeforeScheduledPlaybackAsync()
{
    var clock = new ManualTimestampProvider();
    var visualStart = clock.GetTimestamp();
    clock.Advance(TimeSpan.FromSeconds(1));
    var queue = new AnnouncementQueue(capacity: 1, clock);
    _ = queue.Enqueue("Sala extra.", clock.GetTimestamp(), visualStart);
    var speech = new StubSpeechEngine(() => throw new InvalidOperationException("This announcement cannot be played in time."));
    var output = new StubAudioOutput();
    var player = new AnnouncementQueuePlayer(queue, speech, output, startDelay: TimeSpan.FromSeconds(16));

    Equal(AnnouncementPlaybackResult.Expired, await player.PlayNextAsync(), "An announcement cannot begin at its exact expiry.");
    Equal(0, output.PlayCount, "An announced delay must not extend validity.");
    Equal(new AnnouncementStatistics(1, 0, 1, 0), queue.Statistics, "A scheduled announcement that cannot play in time must be counted as expired once.");
}

static async Task CancelsScheduledPlaybackAsync()
{
    var clock = new ManualTimestampProvider(suspendTimers: true);
    var queue = new AnnouncementQueue(capacity: 1, clock);
    _ = queue.Enqueue("Sala extra.", clock.GetTimestamp());
    var speech = new StubSpeechEngine(() => new SynthesizedSpeech(new[] { 0.5f }, 22_050));
    var output = new StubAudioOutput();
    var player = new AnnouncementQueuePlayer(queue, speech, output, startDelay: TimeSpan.FromSeconds(2));
    using var cancellation = new CancellationTokenSource();
    var playback = player.PlayNextAsync(cancellation.Token);
    False(playback.IsCompleted, "A delayed announcement must wait before playback.");

    cancellation.Cancel();
    try
    {
        await playback.WaitAsync(TimeSpan.FromSeconds(2));
        throw new InvalidOperationException("Canceled playback reported success.");
    }
    catch (OperationCanceledException) when (playback.IsCanceled)
    {
        Equal(0, output.PlayCount, "Canceled announcements must not start output.");
    }
}

static async Task RetriesUnavailableAudioDeviceAsync()
{
    var clock = new ManualTimestampProvider();
    var queue = new AnnouncementQueue(capacity: 2, clock);
    _ = queue.Enqueue("Sala um.", clock.GetTimestamp());
    _ = queue.Enqueue("Sala dois.", clock.GetTimestamp());
    var unavailable = new StubWavePlayer { InitializationError = new MmException(MmResult.NoDriver, "waveOutOpen") };
    var busy = new StubWavePlayer { InitializationError = new MmException(MmResult.AlreadyAllocated, "waveOutOpen") };
    var recovered = new StubWavePlayer { CompleteOnPlay = true };
    var devices = new Queue<StubWavePlayer>([unavailable, busy, recovered]);
    var availability = new List<AudioDeviceAvailability>();
    var output = new DefaultWindowsAudioOutput(() => devices.Dequeue(), onDeviceAvailabilityChanged: availability.Add);
    Equal(AudioDeviceAvailability.Unknown, output.DeviceAvailability, "The device must start unverified.");
    var audio = new SynthesizedSpeech(new[] { 0.5f }, 22_050);
    var synthesisCount = 0;
    var speech = new StubSpeechEngine(() =>
    {
        synthesisCount++;
        return audio;
    });
    var player = new AnnouncementQueuePlayer(queue, speech, output);

    Equal(AnnouncementPlaybackResult.Played, await player.PlayNextAsync().WaitAsync(TimeSpan.FromSeconds(3)), "The first announcement must play after the output recovers.");
    Equal("Sala um.", speech.LastText!, "Recovery must keep the first announcement.");
    Equal(1, synthesisCount, "Retrying playback must reuse the synthesized samples.");
    True(unavailable.Disposed && busy.Disposed && recovered.Disposed, "Every device handle must be released.");
    SequenceEqual(new[] { AudioDeviceAvailability.Unavailable, AudioDeviceAvailability.Available }, availability,
        "Repeated open failures must produce one warning, followed by recovery when playback starts.");
    Equal(AudioDeviceAvailability.Available, output.DeviceAvailability, "A successful playback must update the last observed availability.");
    var remaining = queue.Dequeue();
    NotNull(remaining, "The next announcement must still be pending.");
    Equal("Sala dois.", remaining.Text, "The retry must preserve the next queued announcement.");
}

static async Task MeasuresPlaybackStartLatencyAsync()
{
    var clock = new ManualTimestampProvider(suspendTimers: true);
    var queue = new AnnouncementQueue(capacity: 1, clock);
    var visualStart = clock.GetTimestamp();
    clock.Advance(Ms(250));
    Equal(AnnouncementEnqueueResult.Accepted, queue.Enqueue("Sala um.", clock.GetTimestamp(), visualStart),
        "The queue must preserve the visual timestamp separately from detection.");
    clock.Advance(Ms(150));
    var speech = new StubSpeechEngine(() =>
    {
        clock.Advance(Ms(200));
        return new SynthesizedSpeech(new[] { 0.5f }, 22_050);
    });
    var failedDevice = new StubWavePlayer { InitializationError = new MmException(MmResult.NoDriver, "waveOutOpen") };
    var recoveredDevice = new StubWavePlayer();
    var devices = new Queue<StubWavePlayer>([failedDevice, recoveredDevice]);
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var output = new DefaultWindowsAudioOutput(
        () =>
        {
            clock.Advance(Ms(50));
            return devices.Dequeue();
        },
        onPlaybackActiveChanged: active =>
        {
            if (active)
            {
                started.TrySetResult();
            }
        });
    var player = new AnnouncementQueuePlayer(queue, speech, output);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

    var playback = player.PlayNextAsync(timeout.Token);
    True(player.LastPlaybackStartLatency is null, "A failed device open must not count as a start.");
    Equal(Ms(500), clock.LastTimerDelay!.Value, "The failed attempt must wait before retrying.");
    clock.Advance(Ms(500));
    clock.FireSuspendedTimer();
    await started.Task.WaitAsync(timeout.Token);
    False(playback.IsCompleted, "The start metric must be available while playback is active.");
    Equal(Ms(1_200), player.LastPlaybackStartLatency!.Value,
        "Measure from visual onset through detection, queueing, synthesis and both device attempts.");

    clock.Advance(Ms(800));
    recoveredDevice.Complete();
    Equal(AnnouncementPlaybackResult.Played, await playback, "The recovered playback must complete.");
    Equal(Ms(1_200), player.LastPlaybackStartLatency!.Value, "Playback duration must not be added to start latency.");
}

static async Task ExpiresDuringAudioDeviceFailureAsync()
{
    var clock = new ManualTimestampProvider();
    var detected = clock.GetTimestamp();
    clock.Advance(TimeSpan.FromSeconds(14));
    var audio = new SynthesizedSpeech(new[] { 0.5f }, 22_050);
    var output = new StubAudioOutput(_ =>
    {
        clock.Advance(TimeSpan.FromSeconds(1));
        return Task.FromException(new AudioOutputUnavailableException(new IOException("Simulated unavailable device.")));
    });
    var playback = new AnnouncementPlayback(new StubSpeechEngine(() => audio), output, clock);

    False(await playback.PlayIfFreshAsync("Sala extra.", detected), "The announcement must expire at the original deadline.");
    Equal(1, output.PlayCount, "There must be no retry after the deadline.");
}

static async Task CancelsAudioRetryDelayAsync()
{
    var clock = new ManualTimestampProvider(suspendTimers: true);
    var audio = new SynthesizedSpeech(new[] { 0.5f }, 22_050);
    var output = new StubAudioOutput(_ =>
        Task.FromException(new AudioOutputUnavailableException(new IOException("Simulated unavailable device."))));
    var playback = new AnnouncementPlayback(new StubSpeechEngine(() => audio), output, clock);
    using var cancellation = new CancellationTokenSource();
    var result = playback.PlayIfFreshAsync("Sala extra.", clock.GetTimestamp(), cancellation.Token);
    False(result.IsCompleted, "A fresh announcement must wait to retry an unavailable output.");

    cancellation.Cancel();
    try
    {
        await result.WaitAsync(TimeSpan.FromSeconds(2));
        throw new InvalidOperationException("Canceled retry reported success.");
    }
    catch (OperationCanceledException) when (result.IsCanceled)
    {
        Equal(1, output.PlayCount, "Cancellation must prevent the next output attempt.");
    }
}

static async Task PlaysQueuedAnnouncementsInOrderAsync()
{
    var clock = new ManualTimestampProvider();
    var queue = new AnnouncementQueue(capacity: 2, clock);
    _ = queue.Enqueue("Sala um.", clock.GetTimestamp());
    _ = queue.Enqueue("Sala dois.", clock.GetTimestamp());
    var audio = new SynthesizedSpeech(new[] { 0.5f }, 22_050);
    var speech = new StubSpeechEngine(() => audio);
    var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var output = new StubAudioOutput(token => stopped.Task.WaitAsync(token));
    var player = new AnnouncementQueuePlayer(queue, speech, output);
    var first = player.PlayNextAsync();
    try
    {
        Equal("Sala um.", speech.LastText!, "The first queued announcement must be synthesized first.");
        False(first.IsCompleted, "Playback must wait for the output to finish.");
        var concurrent = await player.PlayNextAsync().WaitAsync(TimeSpan.FromSeconds(2));
        Equal(AnnouncementPlaybackResult.Busy, concurrent, "A concurrent consumer must not remove another announcement.");
        Equal(1, output.PlayCount, "Only one announcement may reach the output while it is busy.");
    }
    finally
    {
        stopped.SetResult();
    }

    Equal(AnnouncementPlaybackResult.Played, await first.WaitAsync(TimeSpan.FromSeconds(2)), "The first announcement must complete.");
    Equal(AnnouncementPlaybackResult.Played, await player.PlayNextAsync(), "The second announcement must still be pending.");
    Equal("Sala dois.", speech.LastText!, "The second announcement must be synthesized next.");
    Equal(2, output.PlayCount, "Two accepted announcements must play once each.");
    Equal(AnnouncementPlaybackResult.NoPendingAnnouncement, await player.PlayNextAsync(), "An empty queue must not synthesize.");
}

static async Task PlaysAnnouncementsContinuouslyAsync()
{
    var clock = new ManualTimestampProvider();
    var queue = new AnnouncementQueue(capacity: 2, clock);
    var speech = new StubSpeechEngine(() => new SynthesizedSpeech(new[] { 0.5f }, 22_050));
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var output = new StubAudioOutput(token =>
    {
        started.TrySetResult();
        return finished.Task.WaitAsync(token);
    });
    var player = new AnnouncementQueuePlayer(queue, speech, output);
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    await using var stream = player.PlayContinuouslyAsync(deadline.Token).GetAsyncEnumerator();
    var first = stream.MoveNextAsync().AsTask();

    try
    {
        False(first.IsCompleted, "Continuous playback must wait on an empty queue.");
        Equal(AnnouncementPlaybackResult.Busy, await player.PlayNextAsync(), "A continuous consumer must reserve the player while waiting.");
        Equal(AnnouncementEnqueueResult.Accepted, queue.Enqueue("Sala um.", clock.GetTimestamp()), "The first announcement must fit.");
        await started.Task.WaitAsync(deadline.Token);
        Equal("Sala um.", speech.LastText!, "Enqueueing must wake the player without an explicit playback request.");

        Equal(AnnouncementEnqueueResult.Accepted, queue.Enqueue("Sala dois.", clock.GetTimestamp()), "The second call must be queued while audio is busy.");
        Equal(AnnouncementEnqueueResult.Accepted, queue.Enqueue("Sala três.", clock.GetTimestamp()), "The third call must be queued while audio is busy.");
        Equal(1, output.PlayCount, "The calls arriving during playback must wait their turn.");
    }
    finally
    {
        finished.SetResult();
        await first;
    }

    True(await first, "The first playback must produce a result.");
    Equal(AnnouncementPlaybackResult.Played, stream.Current, "The first announcement must finish playing.");
    True(await stream.MoveNextAsync(), "The second announcement must play automatically.");
    Equal(AnnouncementPlaybackResult.Played, stream.Current, "The second announcement must finish playing.");
    Equal("Sala dois.", speech.LastText!, "The second announcement must keep its position.");
    True(await stream.MoveNextAsync(), "The third announcement must play automatically.");
    Equal(AnnouncementPlaybackResult.Played, stream.Current, "The third announcement must finish playing.");
    Equal("Sala três.", speech.LastText!, "The third announcement must keep its position.");
    Equal(3, output.PlayCount, "Each queued announcement must play exactly once.");
}

static async Task CancelsContinuousPlaybackAsync(bool withAudio)
{
    var clock = new ManualTimestampProvider();
    var queue = new AnnouncementQueue(capacity: 1, clock);
    var speech = new StubSpeechEngine(() => new SynthesizedSpeech(new[] { 0.5f }, 22_050));
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var output = new StubAudioOutput(token => withAudio && started.TrySetResult()
        ? Task.Delay(Timeout.InfiniteTimeSpan, token)
        : Task.CompletedTask);
    var player = new AnnouncementQueuePlayer(queue, speech, output);
    using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    await using var stream = player.PlayContinuouslyAsync(cancellation.Token).GetAsyncEnumerator();
    var pending = stream.MoveNextAsync().AsTask();

    if (withAudio)
    {
        _ = queue.Enqueue("Sala anterior.", clock.GetTimestamp());
        await started.Task.WaitAsync(cancellation.Token);
    }

    cancellation.Cancel();
    try
    {
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
    }
    catch (OperationCanceledException) when (pending.IsCanceled && cancellation.IsCancellationRequested)
    {
    }

    True(pending.IsCanceled, "Continuous playback must stop when canceled.");
    Equal(withAudio ? 1 : 0, output.PlayCount, "Cancellation must not start any additional audio.");

    _ = queue.Enqueue("Sala atual.", clock.GetTimestamp());
    Equal(AnnouncementPlaybackResult.Played, await player.PlayNextAsync(), "Cancellation must release the player for the next call.");
    Equal("Sala atual.", speech.LastText!, "A later call must start normally.");
}

static async Task SessionStopsPlaybackOnPanelLossAsync()
{
    var clock = new ManualTimestampProvider();
    clock.Advance(Ms(4_000));
    var extractor = CompleteExtractor();
    var completeCall = extractor.Result;
    var dashboard = DashboardFrame();
    var call = SyntheticFrame((22, 6, 0.90));
    var invalid = SolidFrame(192, 108, 40, 40, 40);
    var speech = new StubSpeechEngine(() => new SynthesizedSpeech(new[] { 0.5f }, 22_050));
    var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var firstStopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var freshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var output = new StubAudioOutput(async token =>
    {
        switch (speech.LastText)
        {
            case "Destino RECEPÇÃO 1. Chamada para PESSOA TESTE.":
                firstStarted.SetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
                }
                finally
                {
                    clock.Advance(Ms(125));
                    firstStopped.SetResult();
                }

                break;
            case "Destino RECEPÇÃO 1. Chamada para PESSOA NOVA.":
                freshStarted.SetResult();
                break;
            default:
                throw new InvalidOperationException("A stale or unexpected announcement reached the output.");
        }
    });
    var template = new AnnouncementTemplate("Destino {destino}. Chamada para {identificação}.");
    var runner = new AnnouncementSessionRunner(
        TestFrameProcessor(extractor), speech, output, queueCapacity: 2, clock: clock, template: template, speechSpeed: 0.75f);
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
    var armedStates = new List<bool>();

    await runner.RunAsync(new ScriptedFrameSource(ReadFrames), deadline.Token, onPanelArmedChanged: armedStates.Add);
    SequenceEqual(
        new[] { true, false, true }, armedStates,
        "The startup dashboard must arm once, brief transitions must preserve arming, and confirmed loss must be reported before rearming.");
    Equal(2, output.PlayCount, "Only the interrupted announcement and a new one may reach the output.");
    Equal(0.75f, speech.LastSpeed, "The configured synthesis speed must carry over after recovery.");
    Equal(Ms(1_725), runner.LastPanelRearmDuration!.Value,
        "Measure from the dashboard captured at 2400 ms through playback shutdown at 4125 ms.");

    async IAsyncEnumerable<CapturedFrame> ReadFrames([EnumeratorCancellation] CancellationToken token)
    {
        yield return StampFrame(dashboard, 0, clock);
        True(runner.LastPanelRearmDuration is null, "Startup must not count as a recovery after loss.");
        yield return StampFrame(call, 100, clock);
        yield return StampFrame(call, 400, clock);
        yield return StampFrame(call, 700, clock);
        await firstStarted.Task.WaitAsync(token);

        yield return StampFrame(dashboard, 800, clock);
        extractor.Result = completeCall with { Name = "PESSOA PENDENTE" };
        yield return StampFrame(call, 900, clock);
        yield return StampFrame(call, 1_200, clock);
        yield return StampFrame(call, 1_500, clock);
        False(firstStopped.Task.IsCompleted, "Capture must accept another stable call during playback.");

        yield return StampFrame(invalid, 1_600, clock);
        False(firstStopped.Task.IsCompleted, "A brief layout transition must preserve ongoing audio.");
        True(runner.LastPanelRearmDuration is null, "A layout transition alone must not record a recovery.");
        yield return StampFrame(dashboard, 2_400, clock);
        True(firstStopped.Task.IsCompleted, "The returning dashboard must stop the previous playback before capturing again.");

        extractor.Result = completeCall with { Name = "PESSOA NOVA" };
        yield return StampFrame(call, 2_500, clock);
        yield return StampFrame(call, 2_800, clock);
        yield return StampFrame(call, 3_100, clock);
        await freshStarted.Task.WaitAsync(token);
    }
}

static async Task ChecksStartupModesAsync()
{
    var configuration = new MonitoringConfiguration { Profile = MonitoringConfiguration.ProductionProfile, AnnouncementVolumePercent = 60 };
    const string path = "monitoring com espaços.json";
    await ChecksStartupAudioAsync("--startup-monitor", path, configuration, expectVoice: false);
    await ChecksStartupAudioAsync("--startup-voice", path, configuration, expectVoice: true);

    var pilot = PanelMonitoringCommand.Parse(["--pilot-panel", "faber", "--config", path], "bundled");
    True(pilot.StartsPaused && !pilot.WaitForPanel, "Keep the supervised pilot paused on launch.");
    var mutedTest = PanelMonitoringCommand.Parse(["--test-panel", "faber", "--config", path], "bundled");
    Equal(0f, mutedTest.GetAnnouncementVolume(configuration), "Keep integrated test playback muted.");
}

static async Task ChecksStartupAudioAsync(string mode, string path, MonitoringConfiguration configuration, bool expectVoice)
{
    const string bundled = "bundled-faber";
    var launch = PanelMonitoringCommand.Parse([mode, path], bundled);
    Equal(expectVoice ? PanelMonitoringMode.VoiceStartup : PanelMonitoringMode.SilentStartup, launch.Mode, "Resolve the mode selected by the shortcut.");
    Equal(path, launch.ConfigurationPath!, "Pass through the external configuration path, including spaces.");
    True(launch.WaitForPanel && launch.UsesOcr && !launch.StartsPaused, "Both startup modes must wait for a panel and arm automatically.");

    var extractor = CompleteExtractor();
    var processor = TestFrameProcessor(extractor);
    var confirmed = 0;
    var openedDevices = 0;
    var player = new StubWavePlayer { CompleteOnPlay = true };
    var speech = new StubSpeechEngine(() => new SynthesizedSpeech(new[] { 0.5f }, 22_050));
    var played = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var source = new ScriptedFrameSource(ReadFrames);
    await launch.RunOcrAsync(
        async () =>
        {
            var diagnostic = new FrameProcessingRunner(processor);
            await foreach (var result in diagnostic.RunAsync(source, deadline.Token))
            {
                if (result.Status is FrameProcessingStatus.CallDetected)
                {
                    confirmed++;
                }
            }
        },
        async voiceDirectory =>
        {
            Equal(bundled, voiceDirectory, "Start with the model packaged alongside the executable.");
            var output = new DefaultWindowsAudioOutput(() =>
            {
                openedDevices++;
                return player;
            }, launch.GetAnnouncementVolume(configuration));
            var session = DiagnosticVoiceSession.Create(processor, speech, output, configuration, queueCapacity: 8);
            var commands = Channel.CreateUnbounded<AnnouncementSessionCommand>();
            await AnnouncementSessionController.RunAsync(
                token => session.RunAsync(source, token, result =>
                {
                    if (result is AnnouncementPlaybackResult.Played)
                    {
                        played.TrySetResult();
                    }
                }),
                commands.Reader.ReadAsync, _ => { }, deadline.Token, startPaused: launch.StartsPaused);
            Equal(1L, session.Statistics.Played, "Play the new call exactly once.");
        });

    Equal(expectVoice ? 0 : 1, confirmed, "The silent diagnostic must still detect the new fictitious call.");
    Equal(expectVoice ? 1 : 0, openedDevices, "Use the simulated output only when the startup shortcut requests voice.");
    if (expectVoice)
    {
        Equal("PESSOA NOVA, dirija-se para RECEPÇÃO 1.", speech.LastText!, "Ignore content already visible before arming.");
        var bytes = new byte[2];
        Equal(bytes.Length, player.Source!.Read(bytes, 0, bytes.Length), "One PCM sample must reach the simulated device.");
        var expectedSample = short.MaxValue * 0.5f * configuration.GetAnnouncementVolume();
        True(Math.Abs(BinaryPrimitives.ReadInt16LittleEndian(bytes) - expectedSample) <= 1f, "Use the operational volume from the external JSON.");
    }
    else
    {
        True(speech.LastText is null && player.Source is null, "Silent OCR must bypass synthesis and audio altogether.");
    }

    async IAsyncEnumerable<CapturedFrame> ReadFrames([EnumeratorCancellation] CancellationToken token)
    {
        const int lastFrameMilliseconds = 1_400;
        var clock = TimeProvider.System;
        var lastFrameTimestamp = clock.GetTimestamp();
        var call = SyntheticFrame((22, 6, 0.90));
        yield return FrameAt(call, 0);
        yield return FrameAt(call, 300);
        yield return FrameAt(call, 600);
        yield return FrameAt(DashboardFrame(), 700);
        extractor.Result = extractor.Result with { Name = "PESSOA NOVA" };
        yield return FrameAt(call, 800);
        yield return FrameAt(call, 1_100);
        yield return FrameAt(call, lastFrameMilliseconds);
        if (expectVoice)
        {
            await played.Task.WaitAsync(token);
        }

        CapturedFrame FrameAt(Rgb24Frame frame, int milliseconds)
        {
            var age = (lastFrameMilliseconds - milliseconds) * clock.TimestampFrequency / 1_000;
            return new CapturedFrame(frame, Ms(milliseconds), new MonotonicTimestamp(clock, lastFrameTimestamp - age));
        }
    }
}

static async Task SessionPausesAndResumesAsync()
{
    var clock = new ManualTimestampProvider();
    clock.Advance(Ms(4_000));
    var extractor = CompleteExtractor();
    var complete = extractor.Result;
    var dashboard = DashboardFrame();
    var call = SyntheticFrame((22, 6, 0.90));
    var commands = Channel.CreateUnbounded<AnnouncementSessionCommand>();
    var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var firstStopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var queued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var audioTestFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var freshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var spoken = new List<string>();
    var reports = new List<string>();
    var runs = 0;
    var audioTests = 0;
    var speech = new StubSpeechEngine(() => new SynthesizedSpeech(new[] { 0.5f }, 22_050));
    var output = new StubAudioOutput(async token =>
    {
        spoken.Add(speech.LastText!);
        if (spoken.Count == 1)
        {
            firstStarted.SetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            finally
            {
                firstStopped.SetResult();
            }
        }
        else
        {
            freshStarted.TrySetResult();
        }
    });
    var runner = new AnnouncementSessionRunner(TestFrameProcessor(extractor), speech, output, queueCapacity: 2, clock: clock);
    var source = new ScriptedFrameSource(ReadFrames);
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
    var controlled = AnnouncementSessionController.RunAsync(
        token => runner.RunAsync(source, token, onPanelArmedChanged: armed => reports.Add(armed ? "Monitorando" : "Armando")),
        commands.Reader.ReadAsync,
        isPaused =>
        {
            reports.Add(isPaused ? "Pausado" : "Armando");
            if (isPaused)
            {
                paused.SetResult();
            }
        },
        deadline.Token,
        playAudioTest: _ =>
        {
            audioTests++;
            return Task.CompletedTask;
        },
        reportAudioTestActive: active =>
        {
            if (!active)
            {
                audioTestFinished.TrySetResult();
            }
        });

    await queued.Task.WaitAsync(deadline.Token);
    await commands.Writer.WriteAsync(AnnouncementSessionCommand.TestAudio, deadline.Token);
    await commands.Writer.WriteAsync(AnnouncementSessionCommand.Pause, deadline.Token);
    await paused.Task.WaitAsync(deadline.Token);
    True(firstStopped.Task.IsCompleted, "Pause must wait for active playback to stop.");
    Equal(1, runs, "Capture must stay stopped until resumed.");
    Equal(new AnnouncementStatistics(2, 0, 0, 0), runner.Statistics, "Pause must preserve admission totals without counting canceled announcements as expired.");
    Equal(0, runner.GetQueueSnapshot().Pending, "Pausing must empty the pending queue.");
    Equal(1, runner.GetQueueSnapshot().PeakPending, "Pausing must preserve the session peak.");
    Equal(0, audioTests, "An audio test cannot run during live capture.");
    await commands.Writer.WriteAsync(AnnouncementSessionCommand.TestAudio, deadline.Token);
    await audioTestFinished.Task.WaitAsync(deadline.Token);
    Equal(1, audioTests, "A paused session must allow the audio test.");
    await commands.Writer.WriteAsync(AnnouncementSessionCommand.Resume, deadline.Token);
    await freshStarted.Task.WaitAsync(deadline.Token);
    await commands.Writer.WriteAsync(AnnouncementSessionCommand.Stop, deadline.Token);
    await controlled;
    Equal(new AnnouncementStatistics(3, 0, 0, 1), runner.Statistics, "The new announcement must add to the same session totals after resume.");
    True(runner.LastPanelRearmDuration is null, "A manual pause and resume must not count as recovery after loss.");

    SequenceEqual(new[]
    {
        "PESSOA TESTE, dirija-se para RECEPÇÃO 1.",
        "PESSOA NOVA, dirija-se para RECEPÇÃO 1.",
    }, spoken, "Neither the pending nor the already visible call may be played after resume.");
    SequenceEqual(new[] { "Monitorando", "Pausado", "Armando", "Monitorando" }, reports,
        "Resume must report rearming before the new dashboard can enable announcements.");

    async IAsyncEnumerable<CapturedFrame> ReadFrames([EnumeratorCancellation] CancellationToken token)
    {
        if (++runs == 1)
        {
            yield return StampFrame(dashboard, 0, clock);
            yield return StampFrame(call, 100, clock);
            yield return StampFrame(call, 400, clock);
            yield return StampFrame(call, 700, clock);
            await firstStarted.Task.WaitAsync(token);
            yield return StampFrame(dashboard, 800, clock);
            extractor.Result = complete with { Name = "PESSOA PENDENTE" };
            yield return StampFrame(call, 900, clock);
            yield return StampFrame(call, 1_200, clock);
            yield return StampFrame(call, 1_500, clock);
            queued.SetResult();
        }
        else
        {
            yield return StampFrame(call, 0, clock);
            yield return StampFrame(call, 300, clock);
            yield return StampFrame(call, 600, clock);
            yield return StampFrame(dashboard, 700, clock);
            extractor.Result = complete with { Name = "PESSOA NOVA" };
            yield return StampFrame(call, 800, clock);
            yield return StampFrame(call, 1_100, clock);
            yield return StampFrame(call, 1_400, clock);
        }

        await Task.Delay(Timeout.InfiniteTimeSpan, token);
    }
}

static async Task StartsSessionPausedAsync()
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var commands = Channel.CreateUnbounded<AnnouncementSessionCommand>();
    var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var pausedStates = new List<bool>();

    var controlled = AnnouncementSessionController.RunAsync(async token =>
    {
        started.SetResult();
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        }
        finally
        {
            stopped.SetResult();
        }
    }, commands.Reader.ReadAsync, pausedStates.Add, deadline.Token, startPaused: true);

    SequenceEqual(new[] { true }, pausedStates, "The session must report its initial pause before reading commands.");
    False(started.Task.IsCompleted, "Capture and playback must wait for an explicit resume.");
    await commands.Writer.WriteAsync(AnnouncementSessionCommand.Resume, deadline.Token);
    await started.Task.WaitAsync(deadline.Token);
    SequenceEqual(new[] { true, false }, pausedStates, "Resume must restore the arming state before the session runs.");
    await commands.Writer.WriteAsync(AnnouncementSessionCommand.Stop, deadline.Token);
    await controlled.WaitAsync(deadline.Token);
    True(stopped.Task.IsCompleted, "Stopping the pilot must cancel and await active work.");
}

static async Task StopsActiveAudioTestAsync()
{
    var commands = Channel.CreateUnbounded<AnnouncementSessionCommand>();
    var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var testStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var testStopped = false;
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var controlled = AnnouncementSessionController.RunAsync(
        token => Task.Delay(Timeout.InfiniteTimeSpan, token),
        commands.Reader.ReadAsync,
        _ => paused.SetResult(),
        deadline.Token,
        playAudioTest: async token =>
        {
            testStarted.SetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            finally
            {
                testStopped = token.IsCancellationRequested;
            }
        });

    await commands.Writer.WriteAsync(AnnouncementSessionCommand.Pause, deadline.Token);
    await paused.Task.WaitAsync(deadline.Token);
    await commands.Writer.WriteAsync(AnnouncementSessionCommand.TestAudio, deadline.Token);
    await testStarted.Task.WaitAsync(deadline.Token);
    await commands.Writer.WriteAsync(AnnouncementSessionCommand.Stop, deadline.Token);
    await controlled.WaitAsync(deadline.Token);
    True(testStopped, "Ending the session must cancel and await the audio test.");
}

static async Task SessionStopsCaptureOnAudioFailureAsync()
{
    var clock = new ManualTimestampProvider();
    clock.Advance(Ms(2_000));
    var dashboard = DashboardFrame();
    var call = SyntheticFrame((22, 6, 0.90));
    var awaitingCapture = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var captureCancelled = false;
    var speech = new StubSpeechEngine(() => new SynthesizedSpeech(new[] { 0.5f }, 22_050));
    var failure = new IOException("Simulated terminal audio failure.");
    var output = new StubAudioOutput(async token =>
    {
        await awaitingCapture.Task.WaitAsync(token);
        throw failure;
    });
    var runner = new AnnouncementSessionRunner(TestFrameProcessor(CompleteExtractor()), speech, output, queueCapacity: 2, clock: clock);
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));

    try
    {
        await runner.RunAsync(new ScriptedFrameSource(ReadFrames), deadline.Token);
        throw new InvalidOperationException("The session did not report the audio failure.");
    }
    catch (IOException error) when (ReferenceEquals(error, failure))
    {
        True(captureCancelled, "An audio failure must cancel and finish the waiting capture.");
        False(deadline.IsCancellationRequested, "Audio must halt the capture before the test deadline.");
    }

    async IAsyncEnumerable<CapturedFrame> ReadFrames([EnumeratorCancellation] CancellationToken token)
    {
        yield return StampFrame(dashboard, 0, clock);
        yield return StampFrame(call, 100, clock);
        yield return StampFrame(call, 400, clock);
        yield return StampFrame(call, 700, clock);
        awaitingCapture.SetResult();
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        }
        finally
        {
            captureCancelled = token.IsCancellationRequested;
        }
    }
}

static CapturedFrame StampFrame(Rgb24Frame frame, int observedMilliseconds, TimeProvider clock)
{
    var observedAt = Ms(observedMilliseconds);
    return new CapturedFrame(frame, observedAt, new MonotonicTimestamp(clock, observedAt.Ticks));
}

static async Task SkipsExpiredQueuedAnnouncementsAsync()
{
    var clock = new ManualTimestampProvider();
    var queue = new AnnouncementQueue(capacity: 3, clock);
    _ = queue.Enqueue("Sala um.", clock.GetTimestamp());
    _ = queue.Enqueue("Sala que vai vencer.", clock.GetTimestamp());
    var audio = new SynthesizedSpeech(new[] { 0.5f }, 22_050);
    var speech = new StubSpeechEngine(() => audio);
    var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var output = new StubAudioOutput(token => stopped.Task.WaitAsync(token));
    var player = new AnnouncementQueuePlayer(queue, speech, output);
    var first = player.PlayNextAsync();
    clock.Advance(TimeSpan.FromSeconds(15));
    _ = queue.Enqueue("Sala atual.", clock.GetTimestamp());
    stopped.SetResult();

    Equal(AnnouncementPlaybackResult.Played, await first.WaitAsync(TimeSpan.FromSeconds(2)), "A started announcement must complete normally.");
    Equal(AnnouncementPlaybackResult.Played, await player.PlayNextAsync(), "The current announcement must still play.");
    Equal("Sala atual.", speech.LastText!, "An expired pending announcement must not be synthesized.");
    Equal(2, output.PlayCount, "Only the started and current announcements may reach the device.");
    Equal(new AnnouncementStatistics(3, 0, 1, 2), queue.Statistics, "The expired pending announcement must be counted without a playback callback.");
}

static async Task ContinuesQueueAfterPlaybackFailureAsync()
{
    var clock = new ManualTimestampProvider();
    var queue = new AnnouncementQueue(capacity: 2, clock);
    _ = queue.Enqueue("Sala um.", clock.GetTimestamp());
    _ = queue.Enqueue("Sala dois.", clock.GetTimestamp());
    var audio = new SynthesizedSpeech(new[] { 0.5f }, 22_050);
    var speech = new StubSpeechEngine(() => audio);
    var attempts = 0;
    var output = new StubAudioOutput(_ =>
        ++attempts == 1 ? Task.FromException(new IOException("Simulated audio failure.")) : Task.CompletedTask);
    var player = new AnnouncementQueuePlayer(queue, speech, output);

    Throws<IOException>(
        () => player.PlayNextAsync().GetAwaiter().GetResult(),
        "The consumer must report an audio failure.");
    Equal(AnnouncementPlaybackResult.Played, await player.PlayNextAsync(), "A failure must not block the next queued announcement.");
    Equal("Sala dois.", speech.LastText!, "The remaining announcement must preserve its position.");
}

static void QueuesAnnouncementsInOrder()
{
    var clock = new ManualTimestampProvider();
    var queue = new AnnouncementQueue(capacity: 2, clock);
    var firstAt = clock.GetTimestamp();
    Equal(AnnouncementEnqueueResult.Accepted, queue.Enqueue("Sala um.", firstAt), "First announcement must fit.");
    clock.Advance(TimeSpan.FromSeconds(1));
    var secondAt = clock.GetTimestamp();
    Equal(AnnouncementEnqueueResult.Accepted, queue.Enqueue("Sala dois.", secondAt), "Second announcement must fit.");
    Equal(AnnouncementEnqueueResult.Full, queue.Enqueue("Sala três.", secondAt), "A full queue must refuse the newcomer.");

    var first = queue.Dequeue();
    NotNull(first, "The oldest announcement must still be pending.");
    Equal("Sala um.", first.Text, "The oldest announcement must come first.");
    Equal(firstAt, first.DetectedTimestamp, "Enqueueing must preserve the original detection timestamp.");
    var second = queue.Dequeue();
    NotNull(second, "The second accepted announcement must still be pending.");
    Equal("Sala dois.", second.Text, "The next announcement must keep its original position.");
    True(queue.Dequeue() is null, "The rejected newcomer must not be pending.");
}

static void PrunesExpiredAnnouncements()
{
    var clock = new ManualTimestampProvider();
    var queue = new AnnouncementQueue(capacity: 2, clock);
    var early = clock.GetTimestamp();
    clock.Advance(TimeSpan.FromSeconds(5));
    var later = clock.GetTimestamp();
    _ = queue.Enqueue("Sala um.", later);
    _ = queue.Enqueue("Sala antiga.", early);

    clock.Advance(TimeSpan.FromSeconds(10));
    Equal(AnnouncementEnqueueResult.Expired, queue.Enqueue("Sala vencida.", early), "Age includes time before enqueueing.");
    Equal(AnnouncementEnqueueResult.Accepted, queue.Enqueue("Sala dois.", clock.GetTimestamp()), "An expired item behind the head must free capacity.");

    clock.Advance(TimeSpan.FromSeconds(5));
    var fresh = queue.Dequeue();
    NotNull(fresh, "A fresh announcement must survive cleanup.");
    Equal("Sala dois.", fresh.Text, "Dequeueing must skip the item that just expired.");
    True(queue.Dequeue() is null, "Expired announcements must not be returned later.");
    Equal(new AnnouncementStatistics(3, 0, 3, 0), queue.Statistics, "Count late arrivals and removals during enqueue or dequeue once each.");
}

static void ClearsPendingAnnouncements()
{
    var clock = new ManualTimestampProvider();
    var queue = new AnnouncementQueue(capacity: 1, clock);
    _ = queue.Enqueue("Sala anterior.", clock.GetTimestamp());
    queue.Clear();
    True(queue.Dequeue() is null, "Clearing the queue must drop every pending announcement.");

    Equal(AnnouncementEnqueueResult.Accepted, queue.Enqueue("Sala atual.", clock.GetTimestamp()), "The queue must accept new announcements after being cleared.");
    var current = queue.Dequeue();
    NotNull(current, "The new announcement must be pending.");
    Equal("Sala atual.", current.Text, "Only subsequent announcements may remain.");
}

static void EnforcesConcurrentQueueCapacity()
{
    var clock = new ManualTimestampProvider();
    var queue = new AnnouncementQueue(capacity: 4, clock);
    var accepted = 0;
    Parallel.For(0, 32, index =>
    {
        if (queue.Enqueue($"Sala fictícia {index}.", clock.GetTimestamp()) == AnnouncementEnqueueResult.Accepted)
        {
            Interlocked.Increment(ref accepted);
        }
    });

    Equal(4, accepted, "Concurrent submissions must not exceed the configured capacity.");
    Equal(new AnnouncementStatistics(4, 28, 0, 0), queue.Statistics, "Concurrent admissions must count every accepted and refused announcement.");
    for (var index = 0; index < accepted; index++)
    {
        True(queue.Dequeue() is not null, "Every accepted announcement must be available once.");
    }

    True(queue.Dequeue() is null, "No extra announcement may remain.");
}

static void ReportsQueueOccupancy()
{
    var clock = new ManualTimestampProvider();
    var queue = new AnnouncementQueue(capacity: 3, clock);
    Equal(new AnnouncementQueueSnapshot(default, 0, 0, 3), queue.GetSnapshot(), "A new queue must start empty.");

    _ = queue.Enqueue("Sala anterior.", clock.GetTimestamp());
    clock.Advance(TimeSpan.FromSeconds(1));
    _ = queue.Enqueue("Sala um.", clock.GetTimestamp());
    _ = queue.Enqueue("Sala dois.", clock.GetTimestamp());
    Equal(new AnnouncementQueueSnapshot(new AnnouncementStatistics(3, 0, 0, 0), 3, 3, 3), queue.GetSnapshot(),
        "All three admissions must be counted at peak occupancy.");

    clock.Advance(TimeSpan.FromSeconds(14));
    Equal(new AnnouncementQueueSnapshot(new AnnouncementStatistics(3, 0, 0, 0), 2, 3, 3), queue.GetSnapshot(),
        "The snapshot must omit expired announcements without mutating counters.");
    Equal("Sala um.", queue.Dequeue()!.Text, "Reading occupancy must not change delivery order.");
    Equal(new AnnouncementQueueSnapshot(new AnnouncementStatistics(3, 0, 1, 0), 1, 3, 3), queue.GetSnapshot(),
        "A dequeued announcement must stop occupying the pending queue and expiration must be counted once.");

    queue.Clear();
    Equal(new AnnouncementQueueSnapshot(new AnnouncementStatistics(3, 0, 1, 0), 0, 3, 3), queue.GetSnapshot(),
        "Clearing pending announcements must preserve the session peak and totals.");
}

static async Task ExpiresBeforeSynthesisAsync()
{
    var clock = new ManualTimestampProvider();
    var detected = clock.GetTimestamp();
    var synthesisCalls = 0;
    var audio = new SynthesizedSpeech(new float[] { 0.5f }, 22_050);
    var speech = new StubSpeechEngine(() =>
    {
        synthesisCalls++;
        return audio;
    });
    var output = new StubAudioOutput();
    var playback = new AnnouncementPlayback(speech, output, clock);

    clock.Advance(TimeSpan.FromMilliseconds(14_999));
    True(await playback.PlayIfFreshAsync("Pessoa fictícia, sala extra.", detected), "A fresh announcement must play.");
    True(ReferenceEquals(audio, output.LastSpeech), "Playback must receive the audio from the speech engine.");

    clock.Advance(TimeSpan.FromMilliseconds(1));
    False(await playback.PlayIfFreshAsync("Pessoa fictícia, sala extra.", detected), "The deadline is exclusive.");
    Equal(1, synthesisCalls, "An expired announcement must not invoke synthesis.");
    Equal(1, output.PlayCount, "Only the fresh announcement may play.");
}

static async Task ExpiresDuringSynthesisAsync()
{
    var clock = new ManualTimestampProvider();
    var detected = clock.GetTimestamp();
    clock.Advance(TimeSpan.FromSeconds(14));
    var speech = new StubSpeechEngine(() =>
    {
        clock.Advance(TimeSpan.FromSeconds(2));
        return new SynthesizedSpeech(new float[] { 0.5f }, 22_050);
    });
    var output = new StubAudioOutput();
    var playback = new AnnouncementPlayback(speech, output, clock);

    False(await playback.PlayIfFreshAsync("Pessoa fictícia, sala extra.", detected), "A late synthesis must be discarded.");
    Equal(0, output.PlayCount, "Expired audio must not reach the device.");
}

static async Task CancelsBeforeAnnouncementPlaybackAsync()
{
    var clock = new ManualTimestampProvider();
    using var cancellation = new CancellationTokenSource();
    var speech = new StubSpeechEngine(() =>
    {
        cancellation.Cancel();
        return new SynthesizedSpeech(new float[] { 0.5f }, 22_050);
    });
    var output = new StubAudioOutput();
    var playback = new AnnouncementPlayback(speech, output, clock);
    var result = playback.PlayIfFreshAsync("Pessoa fictícia, sala extra.", clock.GetTimestamp(), cancellation.Token);
    try
    {
        await result;
        throw new InvalidOperationException("Canceled synthesis must not lead to playback.");
    }
    catch (OperationCanceledException) when (result.IsCanceled)
    {
        Equal(0, output.PlayCount, "Canceled synthesis must not reach the device.");
    }
}

static async Task VerifyWindowsAudioDeviceAsync()
{
    const int sampleRate = 22_050;
    var playbackStates = new List<bool>();
    var availability = new List<AudioDeviceAvailability>();
    var output = new DefaultWindowsAudioOutput(
        onPlaybackActiveChanged: playbackStates.Add, onDeviceAvailabilityChanged: availability.Add);
    await output.PlayAsync(new SynthesizedSpeech(new float[sampleRate / 5], sampleRate))
        .WaitAsync(TimeSpan.FromSeconds(5));

    using var cancellation = new CancellationTokenSource();
    var playback = output.PlayAsync(new SynthesizedSpeech(new float[sampleRate * 2], sampleRate), cancellation.Token);
    cancellation.CancelAfter(TimeSpan.FromMilliseconds(100));
    try
    {
        await playback.WaitAsync(TimeSpan.FromSeconds(5));
        throw new InvalidOperationException("The device completed instead of acknowledging cancellation.");
    }
    catch (OperationCanceledException) when (playback.IsCanceled)
    {
        SequenceEqual(new[] { true, false, true, false }, playbackStates, "The actual device must report both playback intervals.");
        SequenceEqual(new[] { AudioDeviceAvailability.Available }, availability,
            "Starting playback on the actual device must report availability once.");
        Console.WriteLine("PASS Windows audio device: silent playback completed and canceled.");
    }
}

static async Task VerifyStatusIconAsync()
{
    var timeout = TimeSpan.FromSeconds(5);
    var icon = await NotificationAreaStatus.OpenAsync(ApplicationState.Starting).WaitAsync(timeout);
    try
    {
        Equal((true, "VerboEmTela — Iniciando"), await icon.ReadIconAsync().WaitAsync(timeout),
            "The icon must start with the current status.");
        icon.SetState(ApplicationState.Monitoring);
        Equal((true, "VerboEmTela — Monitorando"), await icon.ReadIconAsync().WaitAsync(timeout),
            "The icon must reflect when monitoring starts.");
        icon.SetState(ApplicationState.Paused);
        Equal((true, "VerboEmTela — Pausado"), await icon.ReadIconAsync().WaitAsync(timeout),
            "The icon must reflect pausing.");
    }
    finally
    {
        await icon.DisposeAsync().AsTask().WaitAsync(timeout);
    }

    Console.WriteLine("PASS Windows status icon: created, updated and disposed.");
    var windowChecked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var configurationPath = Path.GetTempFileName();
    var thread = new Thread(() =>
    {
        try
        {
            var machine = new ApplicationStateMachine(new CountingContentCleaner());
            machine.CompleteStartup();
            machine.ConfirmPanelReady();
            var monitor = new DisplayMonitor("MONITOR DE TESTE", new ScreenRegion(0, 0, 1920, 1080), isPrimary: true);
            var commands = new List<AnnouncementSessionCommand>();
            var testingAudio = false;
            var audioTestEnabled = false;
            const string alternate = "pt_BR-alternativa-medium";
            var audioSettings = new PanelAudioSettings(75, 1.15m, PiperSpeechEngine.DefaultVoiceId);
            var saved = new List<PanelAudioSettings>();
            File.WriteAllText(configurationPath, """{ "destinationPronunciations": { "SALA 2": "sala dois" } }""");
            using var window = new PanelStatusWindow(
                monitor,
                new System.Drawing.Rectangle(0, 0, 1920, 1080),
                new System.Drawing.Rectangle(-500, 12, 460, 380),
                () => new PanelStatusSnapshot(
                    machine.Current, new AnnouncementStatistics(7, 3, 2, 4), "Áudio disponível.",
                    audioTestEnabled, testingAudio, AudioSettings: audioSettings,
                    VoiceOptions: [new(PiperSpeechEngine.DefaultVoiceId, "Faber"), new(alternate, "Alternativa")]),
                commands.Add,
                settings => audioSettings = settings,
                saved.Add,
                configurationPath);

            var displayed = window.Controls.OfType<System.Windows.Forms.Label>().Single().Text;
            foreach (var fragment in new[] { "Monitorando", "MONITOR DE TESTE", "Áudio disponível.", "Aceitas — 7", "fila cheia — 3", "Expiradas — 2", "Reproduzidas — 4" })
            {
                True(displayed.Contains(fragment, StringComparison.Ordinal), $"The status window must show {fragment}.");
            }

            var controls = window.Controls.OfType<System.Windows.Forms.FlowLayoutPanel>()
                .SelectMany(panel => panel.Controls.Cast<System.Windows.Forms.Control>()).ToArray();
            var buttons = controls.OfType<System.Windows.Forms.Button>()
                .ToDictionary(button => button.Text, StringComparer.Ordinal);
            var volume = controls.OfType<System.Windows.Forms.NumericUpDown>()
                .Single(control => control.AccessibleName == "Volume em porcentagem");
            var speed = controls.OfType<System.Windows.Forms.NumericUpDown>()
                .Single(control => control.AccessibleName == "Velocidade da voz");
            var voice = controls.OfType<System.Windows.Forms.ComboBox>().Single();
            var editor = window.Controls.OfType<DestinationPronunciationsEditor>().Single();
            var editorLayout = editor.Controls.OfType<System.Windows.Forms.TableLayoutPanel>().Single();
            var grid = editorLayout.Controls.OfType<System.Windows.Forms.DataGridView>().Single();
            var editButtons = editorLayout.Controls.OfType<System.Windows.Forms.FlowLayoutPanel>().Single().Controls
                .OfType<System.Windows.Forms.Button>().ToDictionary(button => button.Text, StringComparer.Ordinal);
            Equal(75m, volume.Value, "Initialize preview volume from the session options.");
            Equal(1.15m, speed.Value, "Initialize preview speed from the session options.");
            Equal(PiperSpeechEngine.DefaultVoiceId, ((PanelVoiceOption)voice.SelectedItem!).Id, "Initialize the voice selection from the session options.");
            True(!volume.Enabled && !speed.Enabled && !voice.Enabled, "Keep the preview controls disabled while monitoring.");
            True(buttons["Pausar"].Enabled && !buttons["Retomar"].Enabled && buttons["Encerrar"].Enabled,
                "Monitoring must allow pause and stop.");
            using var clicks = new StatusWindowClickProbe();
            clicks.SendClick(buttons["Salvar ajustes"]);
            Equal(0, saved.Count, "Ignore stale save commands while monitoring.");
            False(buttons["Editar destinos"].Enabled, "Begin destination edits only while paused.");
            clicks.SendClick(buttons["Editar destinos"]);
            Equal(1, grid.Rows.Count, "A click while monitoring must not load the destination editor.");
            clicks.SendClick(buttons["Pausar"]);
            machine.Pause();
            window.RefreshStatus();
            True(!buttons["Pausar"].Enabled && buttons["Retomar"].Enabled && buttons["Encerrar"].Enabled,
                "A paused session must allow resume and stop.");
            False(buttons["Testar áudio"].Enabled, "A profile without the test feature must keep it disabled.");
            audioTestEnabled = true;
            window.RefreshStatus();
            True(buttons["Testar áudio"].Enabled, "The test profile must allow preview while paused.");
            True(volume.Enabled && speed.Enabled && voice.Enabled, "Enable the preview settings while paused in test mode.");
            volume.Value = 40;
            speed.Value = 1.35m;
            voice.SelectedIndex = 1;
            window.RefreshStatus();
            Equal(new PanelAudioSettings(40, 1.35m, alternate), audioSettings, "Send all chosen values without resetting them on refresh.");
            Equal(0, saved.Count, "Editing the controls must not save the configuration.");
            clicks.SendClick(buttons["Salvar ajustes"]);
            SequenceEqual(new[] { new PanelAudioSettings(40, 1.35m, alternate) }, saved, "Save only on an explicit request with the selected values.");
            clicks.SendClick(buttons["Testar áudio"]);
            testingAudio = true;
            window.RefreshStatus();
            True(!buttons["Testar áudio"].Enabled && !buttons["Retomar"].Enabled && buttons["Encerrar"].Enabled,
                "During the audio test, only stopping must remain available.");
            True(!volume.Enabled && !speed.Enabled && !voice.Enabled, "Keep the preview settings fixed during an active test.");
            False(buttons["Salvar ajustes"].Enabled, "Do not save while the audio test is playing.");
            False(buttons["Editar destinos"].Enabled, "Do not edit destinations during the audio test.");
            testingAudio = false;
            window.RefreshStatus();
            clicks.SendClick(buttons["Editar destinos"]);
            Equal("SALA 2", (string)grid.Rows[0].Cells[0].Value!, "Load the mappings from the external configuration.");
            grid.Rows[0].Cells[1].Value = "rascunho descartado";
            clicks.SendClick(editButtons["Cancelar"]);
            clicks.SendClick(buttons["Editar destinos"]);
            Equal("sala dois", (string)grid.Rows[0].Cells[1].Value!, "Cancel must discard the draft.");
            grid.CurrentCell = grid.Rows[0].Cells[0];
            clicks.SendClick(editButtons["Remover linha"]);
            Equal(1, grid.Rows.Count, "Only the placeholder remains after removal.");
            grid.Rows.Add("SALA EXTRA", "sala extra");
            grid.Rows.Add(" sala  extra ", "ambígua");
            clicks.SendClick(editButtons["Salvar destinos"]);
            True(editorLayout.Controls.OfType<System.Windows.Forms.Label>().Single().Text.Contains("distintos", StringComparison.Ordinal),
                "Show the validation error while keeping the draft open.");
            grid.CurrentCell = grid.Rows[1].Cells[0];
            clicks.SendClick(editButtons["Remover linha"]);
            clicks.SendClick(editButtons["Salvar destinos"]);
            var reloaded = new MonitoringConfigurationLoader().LoadFile(configurationPath).DestinationPronunciations!;
            Equal(1, reloaded.Count, "Save only the edited destination mapping.");
            Equal("sala extra", reloaded["SALA EXTRA"], "Save the new destination exactly once.");
            True(window.Controls.OfType<System.Windows.Forms.Label>().Single().Text.Contains("Destinos salvos", StringComparison.Ordinal),
                "Return to the status view with a save confirmation.");
            clicks.SendClick(buttons["Retomar"]);
            machine.Resume();
            window.RefreshStatus();
            True(buttons["Pausar"].Enabled && !buttons["Retomar"].Enabled, "Rearming must allow pause again.");
            clicks.SendClick(buttons["Encerrar"]);
            _ = window.Handle;
            window.Close();
            True(window.IsDisposed, "Closing the window must dispose its controls.");
            SequenceEqual(new[]
            {
                AnnouncementSessionCommand.Pause, AnnouncementSessionCommand.TestAudio,
                AnnouncementSessionCommand.Resume, AnnouncementSessionCommand.Stop,
            }, commands, "The buttons must send the corresponding commands and closing the window must add none.");

            windowChecked.SetResult();
        }
        catch (Exception exception)
        {
            windowChecked.SetException(exception);
        }
    }) { IsBackground = true };
    thread.SetApartmentState(ApartmentState.STA);
    try
    {
        thread.Start();
        await windowChecked.Task.WaitAsync(timeout);
    }
    finally
    {
        File.Delete(configurationPath);
    }

    Console.WriteLine("PASS Windows status window: synthetic status, commands, audio settings and destination editing.");
}

static async Task CancelsWindowsPlaybackAsync()
{
    var player = new StubWavePlayer();
    var playbackStates = new List<bool>();
    var output = new DefaultWindowsAudioOutput(() => player, onPlaybackActiveChanged: playbackStates.Add);
    var speech = new SynthesizedSpeech(new[] { 0f, 0.5f, -0.5f }, 22_050);
    using var cancellation = new CancellationTokenSource();
    var playback = output.PlayAsync(speech, cancellation.Token);

    False(playback.IsCompleted, "Playback must await the device completion event.");
    SequenceEqual(new[] { true }, playbackStates, "Playback must be indicated after the device starts.");
    Equal(22_050, player.OutputWaveFormat.SampleRate, "Playback must preserve sample rate.");
    Equal(1, player.OutputWaveFormat.Channels, "Faber output must play in mono.");
    Equal(16, player.OutputWaveFormat.BitsPerSample, "Samples must be converted to PCM16.");
    Throws<InvalidOperationException>(
        () => output.PlayAsync(speech).GetAwaiter().GetResult(),
        "Overlapping playback on the same output must be refused.");

    cancellation.Cancel();
    await player.StopRequested.Task.WaitAsync(TimeSpan.FromSeconds(2));
    False(player.Disposed, "The device must acknowledge stopping before it can be disposed.");
    SequenceEqual(new[] { true }, playbackStates, "A cancel request must await device confirmation before reporting the end.");
    player.Complete();

    try
    {
        await playback.WaitAsync(TimeSpan.FromSeconds(2));
        throw new InvalidOperationException("Canceled playback reported success.");
    }
    catch (OperationCanceledException) when (playback.IsCanceled)
    {
        True(player.Disposed, "Canceled playback must release the device.");
        SequenceEqual(new[] { true, false }, playbackStates, "Confirmed cancellation must end the playback indication.");
    }
}

static async Task RecoversWindowsPlaybackAsync()
{
    var unavailable = new StubWavePlayer { InitializationError = new IOException("Simulated unavailable device.") };
    var disconnected = new StubWavePlayer();
    var recovered = new StubWavePlayer();
    var devices = new Queue<StubWavePlayer>([unavailable, disconnected, recovered]);
    var playbackStates = new List<bool>();
    var output = new DefaultWindowsAudioOutput(() => devices.Dequeue(), onPlaybackActiveChanged: playbackStates.Add);
    var speech = new SynthesizedSpeech(new[] { 0.5f }, 22_050);

    Throws<IOException>(
        () => output.PlayAsync(speech).GetAwaiter().GetResult(),
        "An unavailable default device must report failure.");
    True(unavailable.Disposed, "A failed initialization must release the device.");
    Equal(0, playbackStates.Count, "An initialization failure must not be reported as playback.");

    var interrupted = output.PlayAsync(speech);
    disconnected.Complete(new MmException(MmResult.NoDriver, "waveOutWrite"));
    Throws<MmException>(
        () => interrupted.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult(),
        "A failure after playback started must keep its original type.");
    True(disconnected.Disposed, "A failed playback must release the device.");
    SequenceEqual(new[] { true, false }, playbackStates, "A device failure during playback must end its indication.");

    var next = output.PlayAsync(speech);
    recovered.Complete();
    await next.WaitAsync(TimeSpan.FromSeconds(2));
    True(recovered.Disposed, "Successful playback must release the device.");
    SequenceEqual(new[] { true, false, true, false }, playbackStates, "The indication must follow successful playback after recovery.");
}

static async Task ScalesWindowsPlaybackVolumeAsync()
{
    var samples = new[] { 0.75f, -0.75f };
    var speech = new SynthesizedSpeech(samples, 22_050);
    var loader = new MonitoringConfigurationLoader();
    var full = await ReadPlaybackSamplesAsync(loader.Parse("{}").GetAnnouncementVolume());
    var half = await ReadPlaybackSamplesAsync(loader.Parse("""{ "announcementVolumePercent": 50 }""").GetAnnouncementVolume());
    var muted = await ReadPlaybackSamplesAsync(loader.Parse("""{ "announcementVolumePercent": 0 }""").GetAnnouncementVolume());

    True(full.Positive > 0 && full.Negative < 0, "Full volume must preserve both sample polarities.");
    True(Math.Abs(full.Positive - 2 * half.Positive) <= 1, "Half volume must halve positive amplitude.");
    True(Math.Abs(full.Negative - 2 * half.Negative) <= 1, "Half volume must halve negative amplitude.");
    Equal(((short)0, (short)0), muted, "Zero volume must produce silence.");
    Equal(0.75f, samples[0], "Playback volume must not overwrite the synthesized positive sample.");
    Equal(-0.75f, samples[1], "Playback volume must not overwrite the synthesized negative sample.");

    async Task<(short Positive, short Negative)> ReadPlaybackSamplesAsync(float volume)
    {
        var player = new StubWavePlayer { Volume = 0.8f };
        var output = new DefaultWindowsAudioOutput(() => player, volume);
        var playback = output.PlayAsync(speech);
        var bytes = new byte[4];
        try
        {
            Equal(4, player.Source!.Read(bytes, 0, bytes.Length), "Every input sample must be played.");
            Equal(0, player.Source.Read(bytes, 0, bytes.Length), "The stream must end at the same position.");
            Equal(0.8f, player.Volume, "The adjustment must not change the device volume.");
            return (
                BinaryPrimitives.ReadInt16LittleEndian(bytes),
                BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(2)));
        }
        finally
        {
            player.Complete();
            await playback.WaitAsync(TimeSpan.FromSeconds(2));
        }
    }
}

static async Task AudioTestPreservesMutedPlaybackAsync()
{
    var preview = new StubWavePlayer { CompleteOnPlay = true };
    var captured = new StubWavePlayer { CompleteOnPlay = true };
    var devices = new Queue<StubWavePlayer>([preview, captured]);
    var output = new DefaultWindowsAudioOutput(() => devices.Dequeue(), volume: 0f);
    var speech = new SynthesizedSpeech(new[] { 0.5f }, 22_050);

    await output.PlayAtVolumeAsync(speech, volume: 0.5f);
    await output.PlayAsync(speech);

    var sample = new byte[2];
    Equal(2, preview.Source!.Read(sample, 0, sample.Length), "The preview must reach the PCM output.");
    True(BinaryPrimitives.ReadInt16LittleEndian(sample) > 0, "The preview may use the configured audible volume.");
    Equal(2, captured.Source!.Read(sample, 0, sample.Length), "Captured playback must still reach the output afterward.");
    Equal((short)0, BinaryPrimitives.ReadInt16LittleEndian(sample), "A preview must not change captured playback volume.");
}

static void RejectsInvalidPlaybackVolume()
{
    foreach (var volume in new[] { -0.01f, 1.01f, float.NaN, float.PositiveInfinity })
    {
        Throws<ArgumentOutOfRangeException>(
            () => new DefaultWindowsAudioOutput(volume),
            "Volume must be a finite fraction between zero and one.");
    }
}

static string FaberTestUtterance() =>
    CallUtteranceFormatter.Format(new DetectedCall(
        "ATENDIMENTO MÉDICO",
        IdentityKind.Name,
        "Pessoa Fictícia Teste",
        "sala extra",
        TimeSpan.Zero));

static bool TryReadFaberPlaybackOptions(string[] args, out int volumePercent, out int delayMilliseconds)
{
    volumePercent = 100;
    delayMilliseconds = 0;
    if (args.Length < 2 || args.Length % 2 != 0)
    {
        return false;
    }

    for (var index = 2; index < args.Length; index += 2)
    {
        if (!int.TryParse(args[index + 1], out var value) || value < 0)
        {
            return false;
        }

        switch (args[index])
        {
            case "--volume" when value <= 100:
                volumePercent = value;
                break;
            case "--delay-ms":
                delayMilliseconds = value;
                break;
            default:
                return false;
        }
    }

    return true;
}

static async Task PlayFaberPreviewAsync(string modelDirectory, float volume, TimeSpan startDelay)
{
    using var cancellation = new CancellationTokenSource();
    void Cancel(object? sender, ConsoleCancelEventArgs args)
    {
        args.Cancel = true;
        cancellation.Cancel();
    }

    Console.CancelKeyPress += Cancel;
    try
    {
        using var speech = new PiperSpeechEngine(modelDirectory);
        var clock = TimeProvider.System;
        var queue = new AnnouncementQueue(capacity: 1, clock);
        var player = new AnnouncementQueuePlayer(queue, speech, new DefaultWindowsAudioOutput(volume), startDelay);
        _ = queue.Enqueue(FaberTestUtterance(), clock.GetTimestamp());
        if (await player.PlayNextAsync(cancellation.Token) != AnnouncementPlaybackResult.Played)
        {
            Console.WriteLine("The test announcement expired before playback.");
        }
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
    {
        Console.WriteLine("Playback canceled.");
    }
    finally
    {
        Console.CancelKeyPress -= Cancel;
    }
}

static void VerifyFaberSynthesis(string modelDirectory, bool warmUp)
{
    var utterance = FaberTestUtterance();
    var elapsed = Stopwatch.StartNew();
    using var speech = new PiperSpeechEngine(modelDirectory);
    var initialization = elapsed.Elapsed;
    if (warmUp)
    {
        elapsed.Restart();
        True(speech.WarmUp(), "A fresh engine must perform warm-up.");
        elapsed.Stop();
        Console.WriteLine($"Faber warm-up: {elapsed.Elapsed.TotalMilliseconds:F0} ms.");
        False(speech.WarmUp(), "Warm-up must not run again on the same engine.");
    }

    elapsed.Restart();
    var audio = speech.Synthesize(utterance);
    elapsed.Stop();

    Equal(22_050, audio.SampleRate, "The Faber model must return its native sample rate.");
    True(audio.Samples.Length > 0, "Synthesis must produce samples.");
    var peak = 0f;
    foreach (var sample in audio.Samples.Span)
    {
        if (!float.IsFinite(sample))
        {
            throw new InvalidOperationException("Synthesis returned a non-finite sample.");
        }

        peak = Math.Max(peak, Math.Abs(sample));
    }

    True(peak > 0.001f, "The synthesized phrase must not be silent.");
    False(speech.WarmUp(), "An engine that has already synthesized speech must be warm.");
    var duration = audio.Samples.Length / (double)audio.SampleRate;
    Console.WriteLine(
        $"PASS Faber: {audio.SampleRate} Hz, {duration:F2} s, " +
        $"initialization {initialization.TotalMilliseconds:F0} ms, " +
        $"synthesis {elapsed.Elapsed.TotalMilliseconds:F0} ms.");

    if (warmUp)
    {
        var slow = speech.Synthesize(utterance, speed: 0.75f);
        var fast = speech.Synthesize(utterance, speed: 1.25f);
        Equal(audio.SampleRate, slow.SampleRate, "Slow speech must preserve the native sample rate.");
        Equal(audio.SampleRate, fast.SampleRate, "Fast speech must preserve the native sample rate.");
        True(
            slow.Samples.Length > audio.Samples.Length && audio.Samples.Length > fast.Samples.Length,
            "Speech duration must decrease as the requested speed increases.");

        var slowDuration = slow.Samples.Length / (double)slow.SampleRate;
        var fastDuration = fast.Samples.Length / (double)fast.SampleRate;
        Console.WriteLine($"PASS Faber speed: 0.75x {slowDuration:F2} s, 1x {duration:F2} s, 1.25x {fastDuration:F2} s.");

        foreach (var invalidSpeed in new[] { 0.49f, 2.01f, float.NaN, float.PositiveInfinity })
        {
            Throws<ArgumentOutOfRangeException>(
                () => speech.Synthesize(utterance, invalidSpeed),
                "Invalid speeds must be rejected before invoking the native engine.");
        }
    }
}

static void FormatsNamedCallUtterance()
{
    var call = new DetectedCall(
        "CADASTRO",
        IdentityKind.Name,
        "  PESSOA FICTÍCIA TESTE  ",
        "  SALA DE OBSERVAÇÃO.  ",
        TimeSpan.Zero);

    Equal(
        "PESSOA FICTÍCIA TESTE, dirija-se para SALA DE OBSERVAÇÃO.",
        CallUtteranceFormatter.Format(call),
        "Named calls must preserve the destination and the name's accents.");
}

static void FormatsPasswordCallUtterance()
{
    var call = new DetectedCall(
        "CLASSIFICAÇÃO",
        IdentityKind.Password,
        "tST001",
        "SALA 1",
        TimeSpan.Zero);

    Equal(
        "tê, esse, tê, zero, zero, um, dirija-se para SALA 1.",
        CallUtteranceFormatter.Format(call),
        "Each password character must be spelled separately.");

    var template = new AnnouncementTemplate("Dirija-se para {destino}. Senha {identificação}.");
    Equal(
        "Dirija-se para SALA 1. Senha tê, esse, tê, zero, zero, um.",
        CallUtteranceFormatter.Format(call with { Destination = "SALA 1." }, template: template),
        "A custom template must preserve password spelling and avoid a second period.");
}

static void RejectsIncompleteUtterance()
{
    var call = new DetectedCall(
        "CLASSIFICAÇÃO",
        IdentityKind.Password,
        "TST001",
        "SALA 1",
        TimeSpan.Zero);

    Throws<ArgumentException>(
        () => CallUtteranceFormatter.Format(call with { Destination = " " }),
        "A call without a destination must not produce a phrase.");
    Throws<ArgumentException>(
        () => CallUtteranceFormatter.Format(call with { Identity = "" }),
        "A call without an identity must not produce a phrase.");
    Throws<ArgumentException>(
        () => CallUtteranceFormatter.Format(call with { Identity = "TST-001" }),
        "A malformed password must not produce a phrase.");
}

static void FormatsMappedDestination()
{
    var pronunciations = new DestinationPronunciationMap(new Dictionary<string, string>
    {
        ["GUICHÊ 03"] = "guichê três",
    });
    var call = new DetectedCall(
        "CADASTRO",
        IdentityKind.Name,
        "PESSOA FICTÍCIA",
        "guiche\u0302  03",
        TimeSpan.Zero);

    Equal(
        "PESSOA FICTÍCIA, dirija-se para guichê três.",
        CallUtteranceFormatter.Format(call, pronunciations),
        "The mapping must match after normalizing case, whitespace and Unicode representation.");

    foreach (var literal in new[] { "GUICHÊ 3", "GUICHE 03", "SALA DE OBSERVAÇÃO" })
    {
        Equal(
            $"PESSOA FICTÍCIA, dirija-se para {literal}.",
            CallUtteranceFormatter.Format(call with { Destination = literal }, pronunciations),
            "A destination outside the mapping must be spoken literally.");
    }
}

static void RejectsInvalidDestinationMappings()
{
    Throws<ArgumentException>(
        () => new DestinationPronunciationMap(new Dictionary<string, string>
        {
            ["GUICHÊ 03"] = "guichê três",
            [" guichê  03 "] = "guichê quatro",
        }),
        "Equivalent keys must be rejected to prevent ambiguous pronunciation.");
    Throws<ArgumentException>(
        () => new DestinationPronunciationMap(new Dictionary<string, string> { [" "] = "guichê três" }),
        "A blank destination key must not be accepted.");
    Throws<ArgumentException>(
        () => new DestinationPronunciationMap(new Dictionary<string, string> { ["GUICHÊ 03"] = " " }),
        "A blank pronunciation must not be accepted.");
}

static void ReadsSyntheticOcrMatrixWithPackagedProfiles()
{
    using var reader = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));
    var matrix = SyntheticOcrMatrix.Create();

    Equal(10, matrix.Count, "The synthetic OCR matrix size changed unexpectedly.");
    True(
        matrix
            .Where(testCase => testCase.Field is OcrFieldKind.Name)
            .All(testCase => testCase.RenderedText.StartsWith(
                "PESSOA FICTÍCIA",
                StringComparison.Ordinal)),
        "Every synthetic OCR name must be explicitly fictitious.");
    True(
        matrix
            .Where(testCase => testCase.Field is OcrFieldKind.Password)
            .All(testCase => testCase.RenderedText.StartsWith(
                "TST",
                StringComparison.Ordinal)),
        "Every synthetic OCR password must use the reserved TST prefix.");

    var exactMatches = 0;
    var unexpectedMismatches = new List<string>();

    foreach (var testCase in matrix)
    {
        var read = reader.Read(
            testCase.Field,
            RenderSyntheticText(testCase));
        var normalized = OcrTextNormalizer.Normalize(
            testCase.Field,
            read);

        if (normalized.IsAccepted &&
            string.Equals(
                testCase.ExpectedText,
                normalized.Text,
                StringComparison.Ordinal))
        {
            exactMatches++;
        }
        else
        {
            unexpectedMismatches.Add(
                $"{testCase.Id} expected '{testCase.ExpectedText}' " +
                $"but read '{normalized.Text ?? "<rejected>"}'");
        }

        True(
            read.Confidence is >= 0 and <= 1,
            $"{testCase.Id} confidence must remain a normalized auxiliary signal.");
        False(
            read.TouchesBoundary,
            $"{testCase.Id} must not be classified as touching the crop boundary.");
    }

    Equal(
        0,
        unexpectedMismatches.Count,
        $"Unexpected OCR mismatches: {string.Join(", ", unexpectedMismatches)}.");
    True(
        exactMatches == matrix.Count,
        $"Every synthetic OCR case must match exactly; actual: {exactMatches} of {matrix.Count}.");
}

static void ExtractsSyntheticCallCategoryCycleWithPackagedOcr()
{
    var cases = SyntheticCallMatrix.Create()
        .Take(Enum.GetValues<SyntheticEventKind>().Length)
        .ToArray();

    Equal(10, cases.Length, "The packaged OCR category cycle must contain ten cases.");
    Equal(
        10,
        cases.Select(testCase => testCase.Kind).Distinct().Count(),
        "The packaged OCR category cycle must cover every synthetic event kind once.");

    using var reader = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));

    foreach (var testCase in cases)
    {
        AssertSyntheticCallOcrExtraction(reader, testCase);
    }
}

static void ExtractsReducedContrastCallCategoryCycleWithPackagedOcr()
{
    var cases = SyntheticCallMatrix.Create()
        .Skip(Enum.GetValues<SyntheticEventKind>().Length)
        .Take(Enum.GetValues<SyntheticEventKind>().Length)
        .ToArray();

    Equal(10, cases.Length, "The reduced-contrast OCR cycle must contain ten cases.");
    Equal(
        10,
        cases.Select(testCase => testCase.Kind).Distinct().Count(),
        "The reduced-contrast OCR cycle must cover every synthetic event kind once.");

    using var reader = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));

    foreach (var testCase in cases)
    {
        AssertSyntheticCallOcrExtraction(
            reader,
            testCase,
            darkestIntensity: 45,
            lightestIntensity: 210);
    }
}

static void ExtractsNoisyCallCategoryCycleWithPackagedOcr()
{
    var kinds = Enum.GetValues<SyntheticEventKind>();
    var cases = SyntheticCallMatrix.Create()
        .Skip(kinds.Length * 2)
        .Take(kinds.Length)
        .ToArray();

    Equal(10, cases.Length, "The noisy OCR cycle must contain ten cases.");
    Equal(
        10,
        cases.Select(testCase => testCase.Kind).Distinct().Count(),
        "The noisy OCR cycle must cover every synthetic event kind once.");

    using var reader = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));

    foreach (var testCase in cases)
    {
        AssertSyntheticCallOcrExtraction(
            reader,
            testCase,
            noiseAmplitude: 18);
    }
}

static void ExtractsBlockResampledCallCategoryCycleWithPackagedOcr()
{
    var kinds = Enum.GetValues<SyntheticEventKind>();
    var cases = SyntheticCallMatrix.Create()
        .Skip(kinds.Length * 3)
        .Take(kinds.Length)
        .ToArray();

    Equal(10, cases.Length, "The block-resampled OCR cycle must contain ten cases.");
    Equal(
        10,
        cases.Select(testCase => testCase.Kind).Distinct().Count(),
        "The block-resampled OCR cycle must cover every synthetic event kind once.");

    using var reader = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));

    var detectedCount = 0;

    foreach (var testCase in cases)
    {
        if (AssertSyntheticCallOcrExtraction(
                reader,
                testCase,
                averagingBlockSize: 2,
                allowSafeRejection: true))
        {
            detectedCount++;
        }
    }

    Equal(
        7,
        detectedCount,
        "The block-resampled cycle must safely reject only the ambiguous password call.");
}

static void ExtractsWrappedNameCallCategoryCycleWithPackagedOcr()
{
    var kinds = Enum.GetValues<SyntheticEventKind>();
    var cases = SyntheticCallMatrix.Create()
        .Skip(kinds.Length * 4)
        .Take(kinds.Length)
        .ToArray();

    Equal(10, cases.Length, "The wrapped-name OCR cycle must contain ten cases.");
    Equal(
        10,
        cases.Select(testCase => testCase.Kind).Distinct().Count(),
        "The wrapped-name OCR cycle must cover every synthetic event kind once.");
    True(
        cases.Count(testCase => testCase.Name is not null) >= 7,
        "The wrapped-name OCR cycle must exercise multiple named calls.");

    using var reader = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));

    var detectedCount = 0;

    foreach (var testCase in cases)
    {
        if (AssertSyntheticCallOcrExtraction(
                reader,
                testCase,
                allowSafeRejection: true,
                nameLineCount: 2))
        {
            detectedCount++;
        }
    }

    Equal(
        7,
        detectedCount,
        "The wrapped-name cycle must safely reject only the ambiguous accented name.");
}

static void ExtractsReducedFontCallCategoryCycleWithPackagedOcr()
{
    var kinds = Enum.GetValues<SyntheticEventKind>();
    var cases = SyntheticCallMatrix.Create()
        .Skip(kinds.Length * 5)
        .Take(kinds.Length)
        .ToArray();

    Equal(10, cases.Length, "The reduced-font OCR cycle must contain ten cases.");
    Equal(
        10,
        cases.Select(testCase => testCase.Kind).Distinct().Count(),
        "The reduced-font OCR cycle must cover every synthetic event kind once.");

    using var reader = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));

    var detectedCount = 0;

    foreach (var testCase in cases)
    {
        if (AssertSyntheticCallOcrExtraction(
                reader,
                testCase,
                allowSafeRejection: true,
                fontScale: 0.85))
        {
            detectedCount++;
        }
    }

    Equal(
        7,
        detectedCount,
        "The reduced-font cycle must safely reject only the ambiguous destination.");
}

static void ExtractsThreeLineNameCallCategoryCycleWithPackagedOcr()
{
    var kinds = Enum.GetValues<SyntheticEventKind>();
    var cases = SyntheticCallMatrix.Create()
        .Skip(kinds.Length * 6)
        .Take(kinds.Length)
        .ToArray();

    Equal(10, cases.Length, "The three-line-name OCR cycle must contain ten cases.");
    Equal(
        10,
        cases.Select(testCase => testCase.Kind).Distinct().Count(),
        "The three-line-name OCR cycle must cover every synthetic event kind once.");
    True(
        cases.Count(testCase => testCase.Name is not null) >= 7,
        "The three-line-name OCR cycle must exercise multiple named calls.");

    using var reader = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));

    var detectedCount = 0;

    foreach (var testCase in cases)
    {
        if (AssertSyntheticCallOcrExtraction(
                reader,
                testCase,
                allowSafeRejection: true,
                nameLineCount: 3))
        {
            detectedCount++;
        }
    }

    Equal(
        7,
        detectedCount,
        "The three-line-name cycle must safely reject only the ambiguous accented name.");
}

static void ExtractsPositionShiftedCallCategoryCycleWithPackagedOcr()
{
    var kinds = Enum.GetValues<SyntheticEventKind>();
    var cases = SyntheticCallMatrix.Create()
        .Skip(kinds.Length * 7)
        .Take(kinds.Length)
        .ToArray();

    Equal(10, cases.Length, "The position-shifted OCR cycle must contain ten cases.");
    Equal(
        10,
        cases.Select(testCase => testCase.Kind).Distinct().Count(),
        "The position-shifted OCR cycle must cover every synthetic event kind once.");

    using var reader = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));

    var detectedCount = 0;
    var safelyRejectedDetectableIds = new List<string>();

    foreach (var testCase in cases)
    {
        var detected = AssertSyntheticCallOcrExtraction(
                reader,
                testCase,
                allowSafeRejection: true,
                textLeft: 34,
                textTop: 12);
        if (detected)
        {
            detectedCount++;
        }
        else if (testCase.ExpectedOutcome is SyntheticExpectedOutcome.Detect)
        {
            safelyRejectedDetectableIds.Add(testCase.Id);
        }
    }

    Equal(
        7,
        detectedCount,
        "The position-shifted cycle must safely reject only the ambiguous password-only call.");
    Equal(
        "SYN-072",
        string.Join(',', safelyRejectedDetectableIds),
        "The position-shifted cycle rejected an unexpected detectable case.");
}

static void ExtractsEnlargedFontCallCategoryCycleWithPackagedOcr()
{
    var kinds = Enum.GetValues<SyntheticEventKind>();
    var cases = SyntheticCallMatrix.Create()
        .Skip(kinds.Length * 8)
        .Take(kinds.Length)
        .ToArray();

    Equal(10, cases.Length, "The enlarged-font OCR cycle must contain ten cases.");
    Equal(
        10,
        cases.Select(testCase => testCase.Kind).Distinct().Count(),
        "The enlarged-font OCR cycle must cover every synthetic event kind once.");

    using var reader = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));

    var detectedCount = 0;
    var safelyRejectedDetectableIds = new List<string>();

    foreach (var testCase in cases)
    {
        var detected = AssertSyntheticCallOcrExtraction(
            reader,
            testCase,
            allowSafeRejection: true,
            fontScale: 1.15);
        if (detected)
        {
            detectedCount++;
        }
        else if (testCase.ExpectedOutcome is SyntheticExpectedOutcome.Detect)
        {
            safelyRejectedDetectableIds.Add(testCase.Id);
        }
    }

    Equal(
        7,
        detectedCount,
        "The enlarged-font cycle must safely reject only the ambiguous long-name call.");
    Equal(
        "SYN-087",
        string.Join(',', safelyRejectedDetectableIds),
        "The enlarged-font cycle rejected an unexpected detectable case.");
}

static void ProcessesTemporallyJitteredCallCategoryCycleWithPackagedOcr()
{
    var kinds = Enum.GetValues<SyntheticEventKind>();
    var cases = SyntheticCallMatrix.Create()
        .Skip(kinds.Length * 9)
        .Take(kinds.Length)
        .ToArray();
    Equal(10, cases.Length, "The temporally jittered OCR cycle must contain ten cases.");
    Equal(
        10,
        cases.Select(testCase => testCase.Kind).Distinct().Count(),
        "The temporally jittered OCR cycle must cover every synthetic event kind once.");

    using var reader = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));
    var detectedCount = 0;
    var safelyRejectedDetectableIds = new List<string>();

    foreach (var testCase in cases)
    {
        var fixtures = TemporallyJitteredOcrFixtures(testCase).ToArray();
        var layoutRecognizer = new FixedPanelLayoutRecognizer(PanelMode.Dashboard);
        var processor = new CallFrameProcessor(
            layoutRecognizer,
            new CallRegionTextExtractor(fixtures[0].Layout, reader));

        _ = processor.Process(fixtures[0].Frame, TimeSpan.Zero);
        layoutRecognizer.Mode = PanelMode.FullScreenCall;
        var results = fixtures
            .Select((fixture, index) => processor.Process(
                fixture.Frame,
                Ms(1_000 + (index * 300))))
            .ToArray();
        var detectedCalls = results
            .Where(result => result.DetectedCall is not null)
            .Select(result => result.DetectedCall!)
            .ToArray();

        if (testCase.ExpectedOutcome is SyntheticExpectedOutcome.Reject)
        {
            Equal(
                0,
                detectedCalls.Length,
                $"{testCase.Id} invalid or incomplete jittered call must remain rejected.");
            continue;
        }

        if (detectedCalls.Length == 0)
        {
            safelyRejectedDetectableIds.Add(testCase.Id);
            continue;
        }

        Equal(
            1,
            detectedCalls.Length,
            $"{testCase.Id} jittered call must emit exactly once.");
        var detectedCall = detectedCalls[0];
        Equal(testCase.Sector!, detectedCall.Sector, $"{testCase.Id} jittered sector mismatch.");
        Equal(
            testCase.ExpectedIdentityKind!.Value,
            detectedCall.IdentityKind,
            $"{testCase.Id} jittered identity kind mismatch.");
        Equal(
            testCase.ExpectedIdentity!,
            detectedCall.Identity,
            $"{testCase.Id} jittered identity mismatch.");
        Equal(
            testCase.Destination!,
            detectedCall.Destination,
            $"{testCase.Id} jittered destination mismatch.");
        detectedCount++;
    }

    Equal(
        "SYN-092",
        string.Join(',', safelyRejectedDetectableIds),
        "The temporally jittered cycle safely rejected a detectable case.");
    Equal(
        7,
        detectedCount,
        "The temporally jittered cycle must safely reject only the unstable password-only call.");
}

static IEnumerable<(CallRegionLayout Layout, Rgb24Frame Frame)> TemporallyJitteredOcrFixtures(
    SyntheticCallCase testCase)
{
    yield return SyntheticCallOcrFixture(testCase, textLeft: 20, textTop: 20);
    yield return SyntheticCallOcrFixture(testCase, textLeft: 24, textTop: 16);
    yield return SyntheticCallOcrFixture(testCase, textLeft: 16, textTop: 24);
}

static bool AssertSyntheticCallOcrExtraction(
    TesseractOcrRegionReader reader,
    SyntheticCallCase testCase,
    byte darkestIntensity = 0,
    byte lightestIntensity = 255,
    byte noiseAmplitude = 0,
    int averagingBlockSize = 1,
    bool allowSafeRejection = false,
    int nameLineCount = 1,
    double fontScale = 1,
    double textLeft = 20,
    double textTop = 20)
{
    var fixture = SyntheticCallOcrFixture(
        testCase,
        darkestIntensity,
        lightestIntensity,
        noiseAmplitude,
        averagingBlockSize,
        nameLineCount,
        fontScale,
        textLeft,
        textTop);
    var extracted = new CallRegionTextExtractor(fixture.Layout, reader)
        .ExtractCall(new CapturedFrame(fixture.Frame, Ms(6_000)));

    if (testCase.ExpectedOutcome is SyntheticExpectedOutcome.Detect)
    {
        if (allowSafeRejection)
        {
            EqualExpectedTextOrMissing(
                testCase.Sector,
                extracted.Sector,
                $"{testCase.Id} sector OCR mismatch.");
            EqualExpectedTextOrMissing(
                testCase.Name,
                extracted.Name,
                $"{testCase.Id} name OCR mismatch.");
            EqualExpectedTextOrMissing(
                testCase.Password,
                extracted.Password,
                $"{testCase.Id} password OCR mismatch.");
            EqualExpectedTextOrMissing(
                testCase.Destination,
                extracted.Destination,
                $"{testCase.Id} destination OCR mismatch.");

            return extracted.Sector is not null &&
                   extracted.Destination is not null &&
                   (extracted.Name is not null || extracted.Password is not null);
        }

        EqualOptionalText(
            testCase.Sector,
            extracted.Sector,
            $"{testCase.Id} sector OCR mismatch.");
        EqualOptionalText(
            testCase.Name,
            extracted.Name,
            $"{testCase.Id} name OCR mismatch.");
        EqualOptionalText(
            testCase.Password,
            extracted.Password,
            $"{testCase.Id} password OCR mismatch.");
        EqualOptionalText(
            testCase.Destination,
            extracted.Destination,
            $"{testCase.Id} destination OCR mismatch.");
        return true;
    }

    True(
        extracted.Sector is null ||
        extracted.Destination is null ||
        (extracted.Name is null && extracted.Password is null),
        $"{testCase.Id} invalid synthetic OCR case became complete.");

    if (testCase.Sector is null)
    {
        True(extracted.Sector is null, $"{testCase.Id} blank sector produced OCR text.");
    }

    if (testCase.Name is null)
    {
        True(extracted.Name is null, $"{testCase.Id} blank name produced OCR text.");
    }

    if (testCase.Password is null)
    {
        True(extracted.Password is null, $"{testCase.Id} blank password produced OCR text.");
    }

    if (testCase.Destination is null)
    {
        True(extracted.Destination is null, $"{testCase.Id} blank destination produced OCR text.");
    }

    return false;
}

static void EqualExpectedTextOrMissing(
    string? expected,
    string? actual,
    string message)
{
    if (actual is null)
    {
        return;
    }

    EqualOptionalText(expected, actual, message);
}

static void RejectsOcrTextTouchingCropBoundary()
{
    using var reader = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));
    var clippedDestination = new SyntheticOcrCase(
        "OCR-BOUNDARY-001",
        OcrFieldKind.Destination,
        "CONSULTÓRIO 03",
        "CONSULTÓRIO 03",
        720,
        120,
        58,
        Left: -12);

    var read = reader.Read(
        clippedDestination.Field,
        RenderSyntheticText(clippedDestination));
    var normalized = OcrTextNormalizer.Normalize(
        clippedDestination.Field,
        read);

    True(read.TouchesBoundary, "Clipped OCR text must report contact with the crop boundary.");
    False(normalized.IsAccepted, "Clipped OCR text must not pass deterministic validation.");
    Equal(
        OcrTextRejectionReason.TouchesBoundary,
        normalized.RejectionReason,
        "Clipped OCR rejection reason mismatch.");
    True(normalized.Text is null, "Rejected clipped OCR text must not escape validation.");
}

static void RejectsPackagedOcrTextEndingInEllipsis()
{
    using var reader = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));
    var incompleteName = new SyntheticOcrCase(
        "OCR-ELLIPSIS-001",
        OcrFieldKind.Name,
        "PESSOA FICTÍCIA...",
        "PESSOA FICTÍCIA...",
        900,
        120,
        58);

    var read = reader.Read(
        incompleteName.Field,
        RenderSyntheticText(incompleteName));
    var normalized = OcrTextNormalizer.Normalize(
        incompleteName.Field,
        read);

    False(normalized.IsAccepted, "OCR text ending in ellipsis must not be accepted.");
    Equal(
        OcrTextRejectionReason.Ellipsis,
        normalized.RejectionReason,
        "Packaged OCR ellipsis rejection reason mismatch.");
    True(normalized.Text is null, "Rejected ellipsis OCR text must not escape validation.");
}

static void ExtractsAssociatedSyntheticCallWithPackagedOcrProfiles()
{
    var fixture = AssociatedSyntheticCallFixture();

    using var reader = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));
    var extractor = new CallRegionTextExtractor(fixture.Layout, reader);
    var extracted = extractor.ExtractCall(new CapturedFrame(
        fixture.Frame,
        Ms(5_000)));

    Equal("CLASSIFICAÇÃO", extracted.Sector!, "Associated sector OCR mismatch.");
    Equal(
        "PESSOA FICTÍCIA DA SILVA TESTE",
        extracted.Name!,
        "Associated multiline name OCR mismatch.");
    Equal("TST0001", extracted.Password!, "Associated password OCR mismatch.");
    Equal("GUICHÊ 03", extracted.Destination!, "Associated destination OCR mismatch.");
}

static void EmitsStableCallFromPackagedOcrProfiles()
{
    var fixture = AssociatedSyntheticCallFixture();
    var layoutRecognizer = new FixedPanelLayoutRecognizer(PanelMode.Dashboard);

    using var reader = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));
    var processor = new CallFrameProcessor(
        layoutRecognizer,
        new CallRegionTextExtractor(fixture.Layout, reader));

    var dashboard = processor.Process(fixture.Frame, TimeSpan.Zero);
    layoutRecognizer.Mode = PanelMode.FullScreenCall;
    var first = processor.Process(fixture.Frame, Ms(1_000));
    var second = processor.Process(fixture.Frame, Ms(1_300));
    var third = processor.Process(fixture.Frame, Ms(1_600));
    var persistent = processor.Process(fixture.Frame, Ms(1_900));

    Equal(FrameProcessingStatus.DashboardObserved, dashboard.Status, "Dashboard must arm the OCR pipeline.");
    Equal(FrameProcessingStatus.CallObserved, first.Status, "First OCR observation must start stability.");
    Equal(FrameProcessingStatus.CallObserved, second.Status, "Second OCR observation must remain pending.");
    Equal(FrameProcessingStatus.CallDetected, third.Status, "Third stable OCR observation must emit the call.");
    NotNull(third.DetectedCall, "Stable packaged OCR readings must produce a detected call.");
    Equal("CLASSIFICAÇÃO", third.DetectedCall.Sector, "Detected OCR sector mismatch.");
    Equal(IdentityKind.Name, third.DetectedCall.IdentityKind, "Detected OCR identity kind mismatch.");
    Equal(
        "PESSOA FICTÍCIA DA SILVA TESTE",
        third.DetectedCall.Identity,
        "Detected OCR identity mismatch.");
    Equal("GUICHÊ 03", third.DetectedCall.Destination, "Detected OCR destination mismatch.");
    Equal(FrameProcessingStatus.CallObserved, persistent.Status, "Persistent OCR content must not emit twice.");
    True(persistent.DetectedCall is null, "Persistent OCR content produced a duplicate call.");
}

static void EmitsStablePasswordOnlyCallFromPackagedOcrProfiles()
{
    var fixture = AssociatedSyntheticCallFixture(name: string.Empty);
    var layoutRecognizer = new FixedPanelLayoutRecognizer(PanelMode.Dashboard);

    using var reader = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));
    var processor = new CallFrameProcessor(
        layoutRecognizer,
        new CallRegionTextExtractor(fixture.Layout, reader));

    _ = processor.Process(fixture.Frame, TimeSpan.Zero);
    layoutRecognizer.Mode = PanelMode.FullScreenCall;
    var first = processor.Process(fixture.Frame, Ms(1_000));
    var second = processor.Process(fixture.Frame, Ms(1_300));
    var third = processor.Process(fixture.Frame, Ms(1_600));

    Equal(
        FrameProcessingStatus.CallObserved,
        first.Status,
        "First password-only OCR observation must start stability.");
    Equal(
        FrameProcessingStatus.CallObserved,
        second.Status,
        "Second password-only OCR observation must remain pending.");
    Equal(
        FrameProcessingStatus.CallDetected,
        third.Status,
        "Third stable password-only OCR observation must emit the call.");
    NotNull(
        third.DetectedCall,
        "Stable password-only OCR readings must produce a detected call.");
    Equal(
        IdentityKind.Password,
        third.DetectedCall.IdentityKind,
        "Password-only OCR identity kind mismatch.");
    Equal(
        "TST0001",
        third.DetectedCall.Identity,
        "Password-only OCR identity mismatch.");
    Equal(
        "GUICHÊ 03",
        third.DetectedCall.Destination,
        "Password-only OCR destination mismatch.");
}

static void ResetsPackagedOcrStabilityAcrossMixedTransition()
{
    const string secondName = "PESSOA FICTÍCIA TESTE B";
    const string secondDestination = "GUICHÊ 04";
    var firstCall = AssociatedSyntheticCallFixture();
    var mixedTransition = AssociatedSyntheticCallFixture(
        name: secondName);
    var secondCall = AssociatedSyntheticCallFixture(
        name: secondName,
        destination: secondDestination);
    var layoutRecognizer = new FixedPanelLayoutRecognizer(PanelMode.Dashboard);

    using var reader = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));
    var processor = new CallFrameProcessor(
        layoutRecognizer,
        new CallRegionTextExtractor(firstCall.Layout, reader));

    _ = processor.Process(firstCall.Frame, TimeSpan.Zero);
    layoutRecognizer.Mode = PanelMode.FullScreenCall;
    var first = processor.Process(firstCall.Frame, Ms(1_000));
    var second = processor.Process(firstCall.Frame, Ms(1_300));
    var mixed = processor.Process(mixedTransition.Frame, Ms(1_600));
    var replacementFirst = processor.Process(secondCall.Frame, Ms(1_900));
    var replacementSecond = processor.Process(secondCall.Frame, Ms(2_200));
    var replacementThird = processor.Process(secondCall.Frame, Ms(2_500));

    foreach (var pending in new[]
             {
                 first,
                 second,
                 mixed,
                 replacementFirst,
                 replacementSecond,
             })
    {
        Equal(
            FrameProcessingStatus.CallObserved,
            pending.Status,
            "A transient or not-yet-stable OCR composition must remain pending.");
        True(
            pending.DetectedCall is null,
            "A transient or not-yet-stable OCR composition produced a call.");
    }

    Equal(
        FrameProcessingStatus.CallDetected,
        replacementThird.Status,
        "Only three coherent replacement frames may emit the new call.");
    NotNull(
        replacementThird.DetectedCall,
        "The coherent replacement OCR sequence must produce a call.");
    Equal(
        secondName,
        replacementThird.DetectedCall.Identity,
        "Replacement OCR identity mismatch.");
    Equal(
        secondDestination,
        replacementThird.DetectedCall.Destination,
        "Replacement OCR destination mismatch.");
    Equal(
        Ms(1_900),
        replacementThird.DetectedCall.VisualStartedAt,
        "The replacement must not inherit the onset of the earlier or conflicting OCR reading.");
}

static void ValidatesOcrComponentInventory()
{
    var inventoryPath = Path.Combine(
        AppContext.BaseDirectory,
        "ocr-components.v1.json");
    var passwordModelPath = Path.Combine(
        AppContext.BaseDirectory,
        "tessdata",
        "por.traineddata");
    var linguisticModelPath = Path.Combine(
        AppContext.BaseDirectory,
        "tessdata_best",
        "por.traineddata");
    using var inventory = JsonDocument.Parse(File.ReadAllText(inventoryPath));
    var root = inventory.RootElement;
    var wrapper = root.GetProperty("wrapper");
    var models = root.GetProperty("languageModels");
    var passwordModel = models[0];
    var linguisticModel = models[1];
    var upstream = root.GetProperty("upstreamComparison");

    Equal(1, root.GetProperty("schemaVersion").GetInt32(), "OCR inventory schema mismatch.");
    Equal("5.2.0", wrapper.GetProperty("version").GetString()!, "Wrapper version mismatch.");
    Equal("Apache-2.0", wrapper.GetProperty("license").GetString()!, "Wrapper license mismatch.");
    Equal(
        "202D82FC7C7D8384DF7DA57206D5E1F456CCDABD648C46E67CDFAA3A911D4795",
        wrapper.GetProperty("sha256").GetString()!,
        "Wrapper package hash mismatch.");
    Equal(2, models.GetArrayLength(), "OCR model profile count mismatch.");
    Equal("password", passwordModel.GetProperty("profile").GetString()!, "Password model profile mismatch.");
    Equal("por", passwordModel.GetProperty("language").GetString()!, "Password OCR language mismatch.");
    Equal(
        "87416418657359cb625c412a48b6e1d6d41c29bd",
        passwordModel.GetProperty("commit").GetString()!,
        "Password OCR model commit mismatch.");
    Equal(
        "C4932B937207A9514B7514D518B931A99938C02A28A5A5A553F8599ED58B7DEB",
        passwordModel.GetProperty("sha256").GetString()!,
        "Password OCR model hash mismatch.");
    Equal(1_982_756L, passwordModel.GetProperty("sizeBytes").GetInt64(), "Password OCR model size mismatch.");
    Equal("Apache-2.0", passwordModel.GetProperty("license").GetString()!, "Password OCR model license mismatch.");
    Equal(1_982_756L, new FileInfo(passwordModelPath).Length, "Packaged password OCR model size mismatch.");
    Equal(
        passwordModel.GetProperty("sha256").GetString()!,
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(passwordModelPath))),
        "Packaged password OCR model hash mismatch.");
    Equal("linguistic", linguisticModel.GetProperty("profile").GetString()!, "Linguistic model profile mismatch.");
    Equal("por", linguisticModel.GetProperty("language").GetString()!, "Linguistic OCR language mismatch.");
    Equal(
        "e12c65a915945e4c28e237a9b52bc4a8f39a0cec",
        linguisticModel.GetProperty("commit").GetString()!,
        "Linguistic OCR model commit mismatch.");
    Equal(
        "711DE9DBB8052067BD42F16B9119967F30BADA80D57E2EF24F65D09F531ADB04",
        linguisticModel.GetProperty("sha256").GetString()!,
        "Linguistic OCR model hash mismatch.");
    Equal(8_159_939L, linguisticModel.GetProperty("sizeBytes").GetInt64(), "Linguistic OCR model size mismatch.");
    Equal("Apache-2.0", linguisticModel.GetProperty("license").GetString()!, "Linguistic OCR model license mismatch.");
    Equal(8_159_939L, new FileInfo(linguisticModelPath).Length, "Packaged linguistic OCR model size mismatch.");
    Equal(
        linguisticModel.GetProperty("sha256").GetString()!,
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(linguisticModelPath))),
        "Packaged linguistic OCR model hash mismatch.");
    Equal(
        "pending",
        upstream.GetProperty("distributionDecision").GetString()!,
        "The newer upstream distribution decision must remain explicit.");
}

static Luminance8Frame RenderSyntheticText(SyntheticOcrCase testCase)
{
    var width = testCase.Width;
    var height = testCase.Height;
    var visual = new System.Windows.Media.DrawingVisual();

    using (var drawing = visual.RenderOpen())
    {
        drawing.DrawRectangle(
            System.Windows.Media.Brushes.White,
            null,
            new System.Windows.Rect(0, 0, width, height));
        var formatted = new System.Windows.Media.FormattedText(
            testCase.RenderedText,
            System.Globalization.CultureInfo.GetCultureInfo("pt-BR"),
            System.Windows.FlowDirection.LeftToRight,
            new System.Windows.Media.Typeface("Arial"),
            testCase.FontSize,
            System.Windows.Media.Brushes.Black,
            1);
        drawing.DrawText(formatted, new System.Windows.Point(testCase.Left, testCase.Top));
    }

    var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
        width,
        height,
        96,
        96,
        System.Windows.Media.PixelFormats.Pbgra32);
    bitmap.Render(visual);
    var stride = width * 4;
    var bgra = new byte[stride * height];
    bitmap.CopyPixels(bgra, stride, 0);
    var luminance = new byte[width * height];

    for (var pixel = 0; pixel < luminance.Length; pixel++)
    {
        luminance[pixel] = bgra[(pixel * 4) + 2];
    }

    return new Luminance8Frame(width, height, luminance);
}

static (CallRegionLayout Layout, Rgb24Frame Frame) AssociatedSyntheticCallFixture(
    string? name = null,
    string? destination = null)
{
    const int frameWidth = 1_440;
    const int frameHeight = 430;
    var layout = new CallRegionLayout(
        sector: new FrameRegion(0, 0, 760, 120),
        name: new FrameRegion(0, 120, 920, 190),
        password: new FrameRegion(920, 120, 520, 120),
        destination: new FrameRegion(0, 310, 600, 120));
    var cases = SyntheticOcrMatrix.Create().ToDictionary(
        testCase => testCase.Id,
        StringComparer.Ordinal);
    var nameCase = cases["OCR-003"];
    var destinationCase = cases["OCR-009"];

    if (name is not null)
    {
        nameCase = nameCase with
        {
            RenderedText = name,
            ExpectedText = name,
        };
    }

    if (destination is not null)
    {
        destinationCase = destinationCase with
        {
            RenderedText = destination,
            ExpectedText = destination,
        };
    }

    var pixels = FilledPixels(
        frameWidth,
        frameHeight,
        red: 255,
        green: 255,
        blue: 255);

    BlitLuminanceRegion(
        pixels,
        frameWidth,
        layout.Sector,
        RenderSyntheticText(cases["OCR-001"]));
    BlitLuminanceRegion(
        pixels,
        frameWidth,
        layout.Name,
        RenderSyntheticText(nameCase));
    BlitLuminanceRegion(
        pixels,
        frameWidth,
        layout.Password,
        RenderSyntheticText(cases["OCR-005"]));
    BlitLuminanceRegion(
        pixels,
        frameWidth,
        layout.Destination,
        RenderSyntheticText(destinationCase));

    return (
        layout,
        new Rgb24Frame(frameWidth, frameHeight, pixels));
}

static (CallRegionLayout Layout, Rgb24Frame Frame) SyntheticCallOcrFixture(
    SyntheticCallCase testCase,
    byte darkestIntensity = 0,
    byte lightestIntensity = 255,
    byte noiseAmplitude = 0,
    int averagingBlockSize = 1,
    int nameLineCount = 1,
    double fontScale = 1,
    double textLeft = 20,
    double textTop = 20)
{
    if (!double.IsFinite(fontScale) || fontScale <= 0)
    {
        throw new ArgumentOutOfRangeException(nameof(fontScale));
    }

    if (nameLineCount is < 1 or > 3)
    {
        throw new ArgumentOutOfRangeException(nameof(nameLineCount));
    }

    if (!double.IsFinite(textLeft))
    {
        throw new ArgumentOutOfRangeException(nameof(textLeft));
    }

    if (!double.IsFinite(textTop))
    {
        throw new ArgumentOutOfRangeException(nameof(textTop));
    }

    const int frameWidth = 1_920;
    const int frameHeight = 430;
    var layout = new CallRegionLayout(
        sector: new FrameRegion(0, 0, 900, 120),
        name: new FrameRegion(0, 120, 1_400, 190),
        password: new FrameRegion(1_400, 120, 520, 120),
        destination: new FrameRegion(0, 310, 1_400, 120));
    var pixels = FilledPixels(
        frameWidth,
        frameHeight,
        red: 255,
        green: 255,
        blue: 255);

    BlitSyntheticOcrField(
        pixels,
        frameWidth,
        layout.Sector,
        testCase.Id,
        OcrFieldKind.Sector,
        testCase.Sector,
        fontSize: 52 * fontScale,
        textLeft: textLeft,
        textTop: textTop);
    BlitSyntheticOcrField(
        pixels,
        frameWidth,
        layout.Name,
        testCase.Id,
        OcrFieldKind.Name,
        nameLineCount switch
        {
            2 => WrapTextAcrossTwoLines(testCase.Name),
            3 => WrapTextAcrossThreeLines(testCase.Name),
            _ => testCase.Name,
        },
        fontSize: 44 * fontScale,
        textLeft: textLeft,
        textTop: textTop);
    BlitSyntheticOcrField(
        pixels,
        frameWidth,
        layout.Password,
        testCase.Id,
        OcrFieldKind.Password,
        testCase.Password,
        fontSize: 64 * fontScale,
        textLeft: textLeft,
        textTop: textTop);
    BlitSyntheticOcrField(
        pixels,
        frameWidth,
        layout.Destination,
        testCase.Id,
        OcrFieldKind.Destination,
        testCase.Destination,
        fontSize: 48 * fontScale,
        textLeft: textLeft,
        textTop: textTop);

    RemapRgbIntensityRange(
        pixels,
        darkestIntensity,
        lightestIntensity);
    AddSparseDeterministicLuminanceNoise(
        pixels,
        noiseAmplitude);
    ApplyBlockAveraging(
        pixels,
        frameWidth,
        frameHeight,
        averagingBlockSize);

    return (
        layout,
        new Rgb24Frame(frameWidth, frameHeight, pixels));
}

static string? WrapTextAcrossTwoLines(string? text)
{
    if (text is null)
    {
        return null;
    }

    var midpoint = text.Length / 2;
    var splitAt = -1;
    var shortestDistance = int.MaxValue;

    for (var index = 0; index < text.Length; index++)
    {
        if (text[index] != ' ')
        {
            continue;
        }

        var distance = Math.Abs(index - midpoint);
        if (distance < shortestDistance)
        {
            splitAt = index;
            shortestDistance = distance;
        }
    }

    return splitAt < 0
        ? text
        : text[..splitAt] + "\n" + text[(splitAt + 1)..];
}

static string? WrapTextAcrossThreeLines(string? text)
{
    if (text is null)
    {
        return null;
    }

    var words = text.Split(
        ' ',
        StringSplitOptions.RemoveEmptyEntries);
    if (words.Length < 3)
    {
        return text;
    }

    var firstLineWordCount = (words.Length + 2) / 3;
    var remainingWordCount = words.Length - firstLineWordCount;
    var secondLineWordCount = (remainingWordCount + 1) / 2;

    return string.Join(' ', words.Take(firstLineWordCount)) + "\n" +
           string.Join(' ', words
               .Skip(firstLineWordCount)
               .Take(secondLineWordCount)) + "\n" +
           string.Join(' ', words.Skip(firstLineWordCount + secondLineWordCount));
}

static void ApplyBlockAveraging(
    byte[] pixels,
    int width,
    int height,
    int blockSize)
{
    ArgumentNullException.ThrowIfNull(pixels);

    if (width <= 0 || height <= 0)
    {
        throw new ArgumentOutOfRangeException(
            nameof(width),
            "Image dimensions must be positive.");
    }

    if (blockSize <= 0)
    {
        throw new ArgumentOutOfRangeException(nameof(blockSize));
    }

    var expectedLength = checked(width * height * 3);
    if (pixels.Length != expectedLength)
    {
        throw new ArgumentException(
            $"Packed RGB data must contain exactly {expectedLength} bytes.",
            nameof(pixels));
    }

    if (blockSize == 1)
    {
        return;
    }

    for (var blockTop = 0; blockTop < height; blockTop += blockSize)
    {
        var blockBottom = Math.Min(blockTop + blockSize, height);

        for (var blockLeft = 0; blockLeft < width; blockLeft += blockSize)
        {
            var blockRight = Math.Min(blockLeft + blockSize, width);
            var redSum = 0;
            var greenSum = 0;
            var blueSum = 0;
            var pixelCount = 0;

            for (var y = blockTop; y < blockBottom; y++)
            {
                for (var x = blockLeft; x < blockRight; x++)
                {
                    var offset = ((y * width) + x) * 3;
                    redSum += pixels[offset];
                    greenSum += pixels[offset + 1];
                    blueSum += pixels[offset + 2];
                    pixelCount++;
                }
            }

            for (var y = blockTop; y < blockBottom; y++)
            {
                for (var x = blockLeft; x < blockRight; x++)
                {
                    var offset = ((y * width) + x) * 3;
                    pixels[offset] = (byte)((redSum + (pixelCount / 2)) / pixelCount);
                    pixels[offset + 1] = (byte)((greenSum + (pixelCount / 2)) / pixelCount);
                    pixels[offset + 2] = (byte)((blueSum + (pixelCount / 2)) / pixelCount);
                }
            }
        }
    }
}

static void AddSparseDeterministicLuminanceNoise(
    byte[] pixels,
    byte amplitude)
{
    ArgumentNullException.ThrowIfNull(pixels);

    if (pixels.Length % 3 != 0)
    {
        throw new ArgumentException(
            "Packed RGB data must contain three bytes per pixel.",
            nameof(pixels));
    }

    if (amplitude == 0)
    {
        return;
    }

    const int pixelPeriod = 37;
    var pixelCount = pixels.Length / 3;

    for (var pixel = 0; pixel < pixelCount; pixel += pixelPeriod)
    {
        var offset = pixel * 3;
        var signedAmplitude = (pixel / pixelPeriod) % 2 == 0
            ? amplitude
            : -amplitude;
        var noisyIntensity = Math.Clamp(
            pixels[offset] + signedAmplitude,
            byte.MinValue,
            byte.MaxValue);

        pixels[offset] = (byte)noisyIntensity;
        pixels[offset + 1] = (byte)noisyIntensity;
        pixels[offset + 2] = (byte)noisyIntensity;
    }
}

static void RemapRgbIntensityRange(
    byte[] pixels,
    byte darkestIntensity,
    byte lightestIntensity)
{
    ArgumentNullException.ThrowIfNull(pixels);

    if (darkestIntensity >= lightestIntensity)
    {
        throw new ArgumentException(
            "The darkest intensity must be lower than the lightest intensity.");
    }

    if (darkestIntensity == 0 && lightestIntensity == 255)
    {
        return;
    }

    var intensityRange = lightestIntensity - darkestIntensity;

    for (var index = 0; index < pixels.Length; index++)
    {
        pixels[index] = (byte)(
            darkestIntensity +
            ((pixels[index] * intensityRange + 127) / 255));
    }
}

static void BlitSyntheticOcrField(
    byte[] destinationPixels,
    int destinationWidth,
    FrameRegion destinationRegion,
    string caseId,
    OcrFieldKind field,
    string? text,
    double fontSize,
    double textLeft,
    double textTop)
{
    var renderedText = text ?? string.Empty;
    var rendered = RenderSyntheticText(new SyntheticOcrCase(
        $"{caseId}-{field}",
        field,
        renderedText,
        renderedText,
        destinationRegion.Width,
        destinationRegion.Height,
        fontSize,
        Left: textLeft,
        Top: textTop));

    BlitLuminanceRegion(
        destinationPixels,
        destinationWidth,
        destinationRegion,
        rendered);
}

static void BlitLuminanceRegion(
    byte[] destinationPixels,
    int destinationWidth,
    FrameRegion destinationRegion,
    Luminance8Frame source)
{
    if (source.Width != destinationRegion.Width ||
        source.Height != destinationRegion.Height)
    {
        throw new InvalidOperationException(
            "Synthetic OCR source dimensions must match the destination region.");
    }

    var sourcePixels = source.PixelData.Span;

    for (var y = 0; y < source.Height; y++)
    {
        for (var x = 0; x < source.Width; x++)
        {
            var luminance = sourcePixels[(y * source.Width) + x];
            var destinationIndex =
                ((((destinationRegion.Top + y) * destinationWidth) +
                  destinationRegion.Left + x) * 3);
            destinationPixels[destinationIndex] = luminance;
            destinationPixels[destinationIndex + 1] = luminance;
            destinationPixels[destinationIndex + 2] = luminance;
        }
    }
}

static void AssertOcrRejection(
    string? text,
    OcrTextRejectionReason expectedReason)
{
    var result = OcrTextNormalizer.Normalize(new OcrRegionRead(text));

    False(result.IsAccepted, $"OCR text must be rejected as {expectedReason}.");
    Equal(expectedReason, result.RejectionReason, "OCR rejection reason mismatch.");
    True(result.Text is null, "Rejected OCR text must not expose normalized content.");
}

static void EqualOptionalText(
    string? expected,
    string? actual,
    string message)
{
    if (!string.Equals(expected, actual, StringComparison.Ordinal))
    {
        throw new InvalidOperationException(
            $"{message} Expected: {expected ?? "<null>"}. Actual: {actual ?? "<null>"}.");
    }
}

static async Task StreamsScreenFrames()
{
    var capture = new StubScreenPixelCapture();
    var region = new ScreenRegion(-192, 20, 192, 108);
    var source = new ScreenFrameSource(
        capture,
        new ScreenFrameSourceOptions
        {
            Region = region,
            FramesPerSecond = 60,
        });

    var frames = await TakeAsync(source.ReadFramesAsync(), count: 3);

    Equal(3, frames.Count, "The screen source must produce the requested frames.");
    Equal(3, capture.InvocationCount, "The screen must be captured once per emitted frame.");
    Equal(region, capture.LastRegion, "The configured screen region was not preserved.");
    True(
        frames[0].ObservedAt <= frames[1].ObservedAt &&
        frames[1].ObservedAt <= frames[2].ObservedAt,
        "Screen frame timestamps must be monotonic.");
    True(
        frames.All(frame => frame.Frame.Width == 192 && frame.Frame.Height == 108),
        "Captured frame dimensions must match the configured region.");
}

static async Task PausesFrameCapture()
{
    var capture = new StubScreenPixelCapture();
    var gate = new FrameCaptureGate();
    True(gate.Pause(), "The first pause request must close the capture gate.");
    False(gate.Pause(), "A repeated pause request must not change the gate.");

    var source = new ScreenFrameSource(
        capture,
        new ScreenFrameSourceOptions
        {
            Region = new ScreenRegion(0, 0, 192, 108),
            FramesPerSecond = 60,
        },
        captureGate: gate);
    await using var frames = source.ReadFramesAsync().GetAsyncEnumerator();

    var pendingFrame = frames.MoveNextAsync().AsTask();

    False(pendingFrame.IsCompleted, "A paused source must wait before capturing.");
    Equal(0, capture.InvocationCount, "A paused source must not capture a frame.");
    True(gate.IsPaused, "The capture gate must report its paused state.");

    True(gate.Resume(), "Resume must reopen the capture gate.");
    True(await pendingFrame, "The source must emit a frame after resume.");
    Equal(1, capture.InvocationCount, "Resume must allow exactly one pending capture.");
    False(gate.IsPaused, "The capture gate must report its resumed state.");
    False(gate.Resume(), "A repeated resume request must not change the gate.");
}

static async Task CancelsPausedFrameCapture()
{
    var capture = new StubScreenPixelCapture();
    var gate = new FrameCaptureGate();
    gate.Pause();
    using var cancellation = new CancellationTokenSource();
    var source = new ScreenFrameSource(
        capture,
        new ScreenFrameSourceOptions
        {
            Region = new ScreenRegion(0, 0, 192, 108),
            FramesPerSecond = 60,
        },
        captureGate: gate);
    await using var frames = source
        .ReadFramesAsync(cancellation.Token)
        .GetAsyncEnumerator();
    var pendingFrame = frames.MoveNextAsync().AsTask();

    cancellation.Cancel();
    var cancellationObserved = false;

    try
    {
        await pendingFrame;
    }
    catch (OperationCanceledException)
    {
        cancellationObserved = true;
    }

    True(cancellationObserved, "Cancellation must unblock a paused capture source.");
    Equal(0, capture.InvocationCount, "Cancellation while paused must not capture a frame.");
}

static void SelectsUniquePanelMonitor()
{
    var primary = new DisplayMonitor(
        @"\\.\DISPLAY1",
        new ScreenRegion(0, 0, 192, 108),
        isPrimary: true);
    var panel = new DisplayMonitor(
        @"\\.\DISPLAY2",
        new ScreenRegion(-192, 0, 192, 108),
        isPrimary: false);
    var capture = new MappedScreenPixelCapture(new Dictionary<ScreenRegion, Rgb24Frame>
    {
        [primary.Bounds] = SolidFrame(192, 108, 30, 30, 30),
        [panel.Bounds] = DashboardFrame(),
    });
    var selector = new PanelMonitorSelector(
        new StubDisplayMonitorProvider(primary, panel),
        capture,
        TestLayoutRecognizer());

    var result = selector.Select();

    Equal(
        PanelMonitorSelectionStatus.Selected,
        result.Status,
        "Exactly one recognized panel must be selected.");
    var selectedMonitor = result.Monitor;
    NotNull(selectedMonitor, "A successful selection must expose its monitor.");
    Equal(panel, selectedMonitor, "The monitor containing the panel was not selected.");
    Equal(2, result.ScannedMonitorCount, "Every available monitor must be scanned.");
    Equal(1, result.MatchingMonitorCount, "Exactly one monitor must match.");
    SequenceEqual(
        new[] { primary.Bounds, panel.Bounds },
        capture.CapturedRegions,
        "Each monitor must be captured once in provider order.");
}

static void ReportsNoPanelMonitor()
{
    var first = new DisplayMonitor(
        @"\\.\DISPLAY1",
        new ScreenRegion(0, 0, 192, 108),
        isPrimary: true);
    var second = new DisplayMonitor(
        @"\\.\DISPLAY2",
        new ScreenRegion(192, 0, 192, 108),
        isPrimary: false);
    var capture = new MappedScreenPixelCapture(new Dictionary<ScreenRegion, Rgb24Frame>
    {
        [first.Bounds] = SolidFrame(192, 108, 30, 30, 30),
        [second.Bounds] = SolidFrame(192, 108, 245, 245, 245),
    });
    var selector = new PanelMonitorSelector(
        new StubDisplayMonitorProvider(first, second),
        capture,
        TestLayoutRecognizer());

    var result = selector.Select();

    Equal(
        PanelMonitorSelectionStatus.NoPanelFound,
        result.Status,
        "An unrecognized desktop must not be selected.");
    True(result.Monitor is null, "A failed selection must not expose a monitor.");
    Equal(2, result.ScannedMonitorCount, "Every available monitor must be scanned.");
    Equal(0, result.MatchingMonitorCount, "No monitor should match.");
}

static void RejectsAmbiguousPanelMonitors()
{
    var first = new DisplayMonitor(
        @"\\.\DISPLAY1",
        new ScreenRegion(0, 0, 192, 108),
        isPrimary: true);
    var second = new DisplayMonitor(
        @"\\.\DISPLAY2",
        new ScreenRegion(-192, 0, 192, 108),
        isPrimary: false);
    var capture = new MappedScreenPixelCapture(new Dictionary<ScreenRegion, Rgb24Frame>
    {
        [first.Bounds] = DashboardFrame(),
        [second.Bounds] = SyntheticFrame((22, 6, 0.90)),
    });
    var selector = new PanelMonitorSelector(
        new StubDisplayMonitorProvider(first, second),
        capture,
        TestLayoutRecognizer());

    var result = selector.Select();

    Equal(
        PanelMonitorSelectionStatus.MultiplePanelsFound,
        result.Status,
        "Multiple recognized panels must make the selection ambiguous.");
    True(result.Monitor is null, "An ambiguous selection must not choose a monitor.");
    Equal(2, result.MatchingMonitorCount, "Both recognized panels must be reported.");
}

static void ReportsNoAvailableMonitors()
{
    var capture = new MappedScreenPixelCapture(
        new Dictionary<ScreenRegion, Rgb24Frame>());
    var selector = new PanelMonitorSelector(
        new StubDisplayMonitorProvider(),
        capture,
        TestLayoutRecognizer());

    var result = selector.Select();

    Equal(
        PanelMonitorSelectionStatus.NoMonitorsAvailable,
        result.Status,
        "The absence of monitors must be explicit.");
    Equal(0, result.ScannedMonitorCount, "No monitor should be scanned.");
    Equal(0, capture.InvocationCount, "Screen capture must not run without monitors.");
}

static async Task ReportsOnlyLayoutChanges()
{
    var dashboard = DashboardFrame();
    var call = SyntheticFrame((22, 6, 0.90));
    var darkInvalid = SolidFrame(192, 108, 30, 30, 30);
    var lightInvalid = SolidFrame(192, 108, 245, 245, 245);
    var source = new FrameSequenceSource(new[]
    {
        new CapturedFrame(dashboard, Ms(0)),
        new CapturedFrame(dashboard, Ms(200)),
        new CapturedFrame(call, Ms(400)),
        new CapturedFrame(call, Ms(600)),
        new CapturedFrame(darkInvalid, Ms(800)),
        new CapturedFrame(lightInvalid, Ms(1_000)),
    });
    var runner = new LayoutMonitoringRunner(TestLayoutRecognizer());

    var events = await CollectAsync(runner.RunAsync(source));

    Equal(4, events.Count, "Only layout state changes must be reported.");
    Equal(PanelMode.Dashboard, events[0].Mode, "The initial dashboard was not reported.");
    Equal(Ms(0), events[0].ObservedAt, "The initial timestamp was not preserved.");
    Equal(PanelMode.FullScreenCall, events[1].Mode, "The call transition was not reported.");
    Equal(Ms(400), events[1].ObservedAt, "The call timestamp was not preserved.");
    Equal(PanelMode.Invalid, events[2].Mode, "The invalid transition was not reported.");
    Equal(
        LayoutRejectionReason.InsufficientLightBackground,
        events[2].RejectionReason,
        "The first invalid reason was not preserved.");
    Equal(PanelMode.Invalid, events[3].Mode, "A changed invalid reason must be reported.");
    Equal(
        LayoutRejectionReason.UnexpectedGreenBandCount,
        events[3].RejectionReason,
        "The changed invalid reason was not preserved.");
}

static void RefusesSecondApplicationInstance()
{
    var instanceName = $@"Local\VerboEmTela.Specs.{Guid.NewGuid():N}";
    var first = SingleInstanceLease.TryAcquire(instanceName);

    NotNull(first, "The first application instance must acquire the lease.");

    try
    {
        using var second = SingleInstanceLease.TryAcquire(instanceName);
        True(second is null, "A second application instance must be refused.");
    }
    finally
    {
        first.Dispose();
    }

    using var reacquired = SingleInstanceLease.TryAcquire(instanceName);
    NotNull(reacquired, "The lease must be available after the first instance exits.");
}

static void UsesSafeConfigurationDefaults()
{
    var configuration = new MonitoringConfigurationLoader().Parse("{}");

    Equal(1, configuration.SchemaVersion, "The safe schema version was not applied.");
    Equal(MonitoringConfiguration.TestProfile, configuration.Profile, "Existing test configurations must remain usable.");
    Equal(1920, configuration.RequiredWidth, "The safe width was not applied.");
    Equal(1080, configuration.RequiredHeight, "The safe height was not applied.");
    Equal(5d, configuration.FramesPerSecond, "The safe frame rate was not applied.");
    True(configuration.CreateOcrLayout() is null, "Visual-only configurations must remain valid without OCR regions.");
    True(configuration.AnnouncementDelayMilliseconds is null, "The delay must remain unspecified in existing configurations.");
    Equal(1f, configuration.GetAnnouncementVolume(), "Existing configurations must keep full announcement amplitude.");
    Equal(1d, configuration.AnnouncementSpeed, "Existing configurations must keep the standard speech speed.");
    True(configuration.CreateDestinationPronunciationMap() is null, "Existing configurations must not require destination mappings.");
    True(configuration.CreateAnnouncementTemplate() is null, "Existing configurations must keep the default announcement.");
}

static void MeasuresProcessResources()
{
    var clock = new ManualTimestampProvider();
    (TimeSpan CpuTime, long PrivateBytes)? counters = (TimeSpan.FromSeconds(10), 100_000_000);
    var monitor = new ProcessResourceMonitor(() => counters, clock, processorCount: 4);

    True(monitor.Read() is { AverageCpuPercent: null }, "No CPU average exists before time has elapsed.");

    clock.Advance(TimeSpan.FromSeconds(2));
    counters = (TimeSpan.FromSeconds(12), 150_000_000);
    Equal(new ProcessResourceUsage(TimeSpan.FromSeconds(2), 25, 150_000_000), monitor.Read()!.Value,
        "Two CPU seconds over two elapsed seconds consume a quarter of four processors.");

    counters = null;
    True(monitor.Read() is null, "An unavailable sample must not be reported as zero usage.");

    clock.Advance(TimeSpan.FromSeconds(6));
    counters = (TimeSpan.FromSeconds(14), 140_000_000);
    Equal(new ProcessResourceUsage(TimeSpan.FromSeconds(8), 12.5, 140_000_000), monitor.Read()!.Value,
        "The CPU baseline stays fixed and private memory reflects the latest sample.");
}

static void SamplesPeakPrivateMemory()
{
    var clock = new ManualTimestampProvider();
    (TimeSpan CpuTime, long PrivateBytes)? counters = (TimeSpan.Zero, 100_000_000);
    var reads = 0;
    var monitor = new ProcessResourceMonitor(() =>
    {
        reads++;
        return counters;
    }, clock, processorCount: 4);

    Equal(100_000_000L, monitor.PeakPrivateMemoryBytes!.Value, "Include the initial memory reading.");
    counters = (TimeSpan.FromSeconds(1), 150_000_000);
    clock.Advance(Ms(4_999));
    monitor.SampleIfDue();
    Equal(1, reads, "Avoid sampling again before five seconds have elapsed.");

    clock.Advance(Ms(1));
    monitor.SampleIfDue();
    Equal(2, reads, "Sample at the five-second boundary.");
    Equal(150_000_000L, monitor.PeakPrivateMemoryBytes!.Value, "Keep the highest memory reading.");

    counters = null;
    clock.Advance(Ms(5_000));
    monitor.SampleIfDue();
    monitor.SampleIfDue();
    Equal(3, reads, "A failed sample must still respect the sampling interval.");

    counters = (TimeSpan.FromSeconds(2), 120_000_000);
    Equal(120_000_000L, monitor.Read()!.Value.PrivateMemoryBytes, "Show the current reading at the end of the session.");
    Equal(150_000_000L, monitor.PeakPrivateMemoryBytes!.Value, "Preserve the peak after a failure or a lower final reading.");
}

static void ReadsCurrentProcessMemory()
{
    var sample = ProcessResourceMonitor.Start().Read();
    True(sample is { PrivateMemoryBytes: > 0 }, "The current Windows process reports private bytes.");
}

static async Task StartupWaitsForPanelAsync()
{
    var monitor = new DisplayMonitor("MONITOR DE TESTE", new ScreenRegion(0, 0, 192, 108), isPrimary: true);
    var empty = SolidFrame(192, 108, 255, 255, 255);
    var dashboard = DashboardFrame();
    var capture = new StubScreenPixelCapture(index => index == 1 ? empty : dashboard);
    var selector = new PanelMonitorSelector(
        new StubDisplayMonitorProvider(monitor),
        capture,
        new PanelLayoutRecognizer(new PanelLayoutRecognizerOptions { RequiredWidth = 192, RequiredHeight = 108 }));
    var clock = new ManualTimestampProvider(suspendTimers: true);
    var waiting = selector.WaitForPanelAsync(clock: clock);

    False(waiting.IsCompleted, "Startup must wait if the desktop is visible before the panel opens.");
    Equal(TimeSpan.FromSeconds(2), clock.LastTimerDelay.GetValueOrDefault(), "Startup must wait between scans.");
    clock.FireSuspendedTimer();
    var selection = await waiting.WaitAsync(TimeSpan.FromSeconds(2));
    Equal(PanelMonitorSelectionStatus.Selected, selection.Status, "Startup must proceed when one panel appears.");
    Equal(monitor, selection.Monitor!, "Startup must use the monitor selected by the ordinary detector.");
    Equal(2, capture.InvocationCount, "Only the failed and successful scans should be needed.");
}

static async Task CancelsStartupPanelWaitAsync()
{
    var selector = new PanelMonitorSelector(
        new StubDisplayMonitorProvider(),
        new StubScreenPixelCapture(),
        new PanelLayoutRecognizer());
    var clock = new ManualTimestampProvider(suspendTimers: true);
    using var cancellation = new CancellationTokenSource();
    var waiting = selector.WaitForPanelAsync(cancellation.Token, clock);

    False(waiting.IsCompleted, "Startup must wait while Windows exposes no monitors.");
    cancellation.Cancel();
    try
    {
        await waiting.WaitAsync(TimeSpan.FromSeconds(2));
    }
    catch (OperationCanceledException) when (waiting.IsCanceled)
    {
    }

    True(waiting.IsCanceled, "Cancellation must interrupt the startup wait.");
}

static void PlacesStatusWindowOutsidePanel()
{
    var panel = new System.Drawing.Rectangle(0, 0, 1920, 1080);
    var panelWorkArea = new System.Drawing.Rectangle(0, 0, 1920, 1040);
    var otherWorkArea = new System.Drawing.Rectangle(-1280, 0, 1280, 980);
    var smallArea = new System.Drawing.Rectangle(1920, 0, 320, 240);

    True(PanelStatusWindow.SelectWindowBounds(panel, [panelWorkArea, smallArea]) is null,
        "The window must stay closed if all work areas overlap the panel or are too small.");
    var selected = PanelStatusWindow.SelectWindowBounds(panel, [panelWorkArea, smallArea, otherWorkArea]);
    True(selected is { } bounds && otherWorkArea.Contains(bounds) && !panel.IntersectsWith(bounds),
        "The window must fit entirely on the secondary monitor, including monitors with negative coordinates.");
}

static void RestrictsAudioTestsToTestProfile()
{
    var loader = new MonitoringConfigurationLoader();
    var test = loader.Parse("""{ "profile": "test" }""");
    var production = loader.Parse("""{ "profile": "production" }""");

    test.RequireTestProfile();
    Equal(MonitoringConfiguration.ProductionProfile, production.Profile, "Production must be a valid profile for silent diagnostics.");
    Throws<ConfigurationException>(
        production.RequireTestProfile,
        "The production profile must refuse audio tests.");
    production.RequirePilotProfile();
    Throws<ConfigurationException>(test.RequirePilotProfile, "The supervised pilot must require an explicit production profile.");
    Throws<ConfigurationException>(
        () => loader.Parse("""{ "profile": "pilot" }"""),
        "An unknown profile must not enable audio tests.");
    Throws<ConfigurationException>(
        () => loader.Parse("""{ "profile": 0 }"""),
        "A numeric profile must not enable audio tests.");
}

static void LoadsValidMonitoringConfiguration()
{
    var configuration = new MonitoringConfigurationLoader().Parse(
        """
        {
          "schemaVersion": 1,
          "requiredWidth": 1920,
          "requiredHeight": 1080,
          "framesPerSecond": 8,
          "announcementDelayMilliseconds": 1500
        }
        """);

    Equal(8d, configuration.FramesPerSecond, "The configured frame rate was not loaded.");
    Equal(1500, configuration.AnnouncementDelayMilliseconds!.Value, "The delay must be loaded in milliseconds.");
}

static void SavesOnlyOperationalAudioSettings()
{
    const string original = """
        {
          "schemaVersion": 1,
          "profile": "production",
          "announcementDelayMilliseconds": 2500,
          "AnnouncementVolumePercent": 80,
          "AnnouncementSpeed": 1.1,
          "destinationPronunciations": { "SALA EXTRA": "sala extra" }
        }
        """;
    var directory = Directory.CreateTempSubdirectory("VerboEmTela-audio-settings-");
    var path = Path.Combine(directory.FullName, "monitoring.json");
    try
    {
        File.WriteAllText(path, original);
        var editor = new MonitoringConfigurationEditor();
        const string alternate = "pt_BR-alternativa-medium";
        editor.SaveAudioSettings(path, 40, 1.35m, alternate);

        var reloaded = new MonitoringConfigurationLoader().LoadFile(path);
        Equal(40, reloaded.AnnouncementVolumePercent, "Apply the saved volume on the next load.");
        Equal(1.35d, reloaded.AnnouncementSpeed, "Apply the saved speed on the next load.");
        True(reloaded.AnnouncementVoiceId == alternate, "Load the saved voice on the next run.");
        var saved = File.ReadAllText(path);
        var expected = JsonNode.Parse(original)!.AsObject();
        expected.Remove("AnnouncementVolumePercent");
        expected.Remove("AnnouncementSpeed");
        expected["announcementVolumePercent"] = 40;
        expected["announcementSpeed"] = 1.35m;
        expected["announcementVoiceId"] = alternate;
        True(JsonNode.DeepEquals(expected, JsonNode.Parse(saved)), "Preserve every field except the audio edits.");

        Throws<ConfigurationException>(() => editor.SaveAudioSettings(path, 101, 1.35m), "Reject out-of-range values.");
        Throws<ConfigurationException>(() => editor.SaveAudioSettings(path, 40, 1.35m, " "), "Reject a blank voice ID.");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Throws<ConfigurationException>(() => editor.SaveAudioSettings(path, 60, 1.35m), "Report a sharing failure without replacing the file.");
        }

        Equal(saved, File.ReadAllText(path), "Keep the saved configuration after a failed write.");
        SequenceEqual(new[] { path }, Directory.GetFiles(directory.FullName), "Clean up the staged file on success or failure.");
    }
    finally
    {
        File.Delete(path);
        directory.Delete();
    }
}

static void SavesDestinationPronunciationEdits()
{
    var path = Path.GetTempFileName();
    try
    {
        File.WriteAllText(path, """
            {
              "profile": "production",
              "DestinationPronunciations": { "SALA 2": "sala dois", "SALA 3": "sala três" },
              "announcementVolumePercent": 80
            }
            """);
        var loader = new MonitoringConfigurationLoader();
        var editor = new MonitoringConfigurationEditor();
        var baseline = loader.LoadFile(path).DestinationPronunciations;
        editor.SaveAudioSettings(path, 55, 1.15m);
        var audioChanged = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var edits = new[] { KeyValuePair.Create("SALA EXTRA", "sala extra"), KeyValuePair.Create("SALA 3", "consultório três") };
        editor.SaveDestinationPronunciations(path, baseline, edits);

        var saved = File.ReadAllText(path);
        audioChanged.Remove("DestinationPronunciations");
        audioChanged["destinationPronunciations"] = new JsonObject { ["SALA EXTRA"] = "sala extra", ["SALA 3"] = "consultório três" };
        True(JsonNode.DeepEquals(audioChanged, JsonNode.Parse(saved)), "Apply only destination edits and retain the latest audio changes.");

        var reloaded = loader.LoadFile(path);
        var map = reloaded.CreateDestinationPronunciationMap();
        var call = new DetectedCall("ATENDIMENTO", IdentityKind.Name, "PESSOA FICTÍCIA", "Sala 3", TimeSpan.Zero);
        Equal("PESSOA FICTÍCIA, dirija-se para consultório três.", CallUtteranceFormatter.Format(call, map),
            "Use the saved pronunciation in an announcement.");
        Equal("PESSOA FICTÍCIA, dirija-se para SALA 9.", CallUtteranceFormatter.Format(call with { Destination = "SALA 9" }, map),
            "Destinations outside the configured mappings can still be announced.");

        Throws<ConfigurationException>(() => editor.SaveDestinationPronunciations(path, baseline, []), "Reject stale edits to the same map.");
        Throws<ConfigurationException>(() => editor.SaveDestinationPronunciations(path, reloaded.DestinationPronunciations,
            [KeyValuePair.Create("SALA 3", "sala três"), KeyValuePair.Create(" sala  3 ", "consultório três")]), "Reject equivalent keys.");
        Throws<ConfigurationException>(() => editor.SaveDestinationPronunciations(path, reloaded.DestinationPronunciations,
            [KeyValuePair.Create("SALA 3", " ")]), "Reject an incomplete mapping.");
        Equal(saved, File.ReadAllText(path), "Rejected changes must preserve the file.");
        editor.SaveDestinationPronunciations(path, reloaded.DestinationPronunciations, []);
        True(loader.LoadFile(path).DestinationPronunciations is { Count: 0 }, "Allow the operator to clear every mapping.");
    }
    finally
    {
        File.Delete(path);
    }
}

static void RejectsUnsafeMonitoringConfiguration()
{
    var loader = new MonitoringConfigurationLoader();

    Throws<ConfigurationException>(
        () => loader.Parse("""{ "schemaVersion": 2 }"""),
        "An incompatible schema version must be rejected.");
    Throws<ConfigurationException>(
        () => loader.Parse("""{ "requiredWidth": 1280, "requiredHeight": 720 }"""),
        "An unvalidated resolution must be rejected.");
    Throws<ConfigurationException>(
        () => loader.Parse("""{ "framesPerSecond": 4 }"""),
        "A frame rate below the safe range must be rejected.");
    Throws<ConfigurationException>(
        () => loader.Parse("""{ "framesPerSecond": 11 }"""),
        "A frame rate above the safe range must be rejected.");
    Throws<ConfigurationException>(
        () => loader.Parse("""{ "framesPerSecond": 5, "framePerSecond": 6 }"""),
        "An unknown property must be rejected.");
    Throws<ConfigurationException>(
        () => loader.Parse("""{ "announcementDelayMilliseconds": -1 }"""),
        "A negative announcement delay must be rejected.");
    Throws<ConfigurationException>(
        () => loader.Parse("""{ "announcementDelayMilliseconds": 0.5 }"""),
        "The delay must be a whole number of milliseconds.");
    Throws<ConfigurationException>(
        () => loader.Parse("""{ "announcementVolumePercent": -1 }"""),
        "A negative announcement volume must be rejected.");
    Throws<ConfigurationException>(
        () => loader.Parse("""{ "announcementVolumePercent": 101 }"""),
        "An announcement volume over 100 percent must be rejected.");
    Throws<ConfigurationException>(
        () => loader.Parse("""{ "announcementVolumePercent": 0.5 }"""),
        "The volume must be a whole percentage.");
    Throws<ConfigurationException>(
        () => loader.Parse("""{ "announcementSpeed": 0.49 }"""),
        "An announcement speed below the Faber range must be rejected.");
    Throws<ConfigurationException>(
        () => loader.Parse("""{ "announcementSpeed": 2.01 }"""),
        "An announcement speed above the Faber range must be rejected.");
    Throws<ConfigurationException>(
        () => loader.Parse("""{ "announcementSpeed": 1e400 }"""),
        "A non-finite announcement speed must be rejected.");
    Throws<ConfigurationException>(
        () => loader.Parse("{ invalid json"),
        "Malformed JSON must be rejected.");
}

static void RejectsInvalidConfiguredDestinationPronunciations()
{
    var loader = new MonitoringConfigurationLoader();
    var invalidMappings = new[]
    {
        """{ "SALA 3": "sala três", "SALA 3": "sala quatro" }""",
        """{ "SALA 3": "sala três", " sala  3 ": "sala quatro" }""",
        """{ " ": "sala três" }""",
        """{ "SALA 3": " " }""",
        """{ "SALA 3": null }""",
        """{ "SALA 3": "sala..." }""",
    };

    foreach (var map in invalidMappings)
    {
        Throws<ConfigurationException>(
            () => loader.Parse($$"""{ "destinationPronunciations": {{map}} }"""),
            $"An invalid configured pronunciation was accepted: {map}");
    }
}

static void RejectsInvalidAnnouncementTemplates()
{
    var loader = new MonitoringConfigurationLoader();
    foreach (var template in new[]
    {
        " ",
        "Atenção, {identificação}.",
        "Dirija-se a {destino}.",
        "{identificação}, vá para {destino} às {hora}.",
        "{identificação}, vá para {{destino}}.",
        "{identificação}, vá para {destino}. {desti{identificação}no}",
        "{identificação}\0, vá para {destino}.",
    })
    {
        var json = JsonSerializer.Serialize(new { announcementTemplate = template });
        Throws<ConfigurationException>(
            () => loader.Parse(json),
            "An announcement template must preserve both call fields and use valid placeholders.");
    }
}

static void LoadsConfiguredOcrRegions()
{
    var configuration = new MonitoringConfigurationLoader().Parse(
        MonitoringJsonWithOcr("""{ "left": 1140, "top": 950, "width": 780, "height": 130 }"""));
    var layout = configuration.CreateOcrLayout();

    NotNull(layout, "A full set of configured regions must produce a call layout.");
    Equal(new FrameRegion(0, 0, 680, 110), layout.Sector, "Zero offsets must be accepted for the sector.");
    Equal(new FrameRegion(40, 340, 1300, 130), layout.Name, "The identity region must match the configuration.");
    Equal(new FrameRegion(1430, 340, 400, 130), layout.Password, "The password region must match the configuration.");
    Equal(new FrameRegion(1140, 950, 780, 130), layout.Destination, "A region may extend to the right and bottom frame edges.");
}

static void RejectsInvalidOcrRegions()
{
    var loader = new MonitoringConfigurationLoader();
    Throws<ConfigurationException>(
        () => loader.Parse("""{ "ocrRegions": {} }"""),
        "If OCR regions are configured, all four fields are required.");

    var invalidDestinations = new[]
    {
        "null",
        """{ "left": 0, "width": 100, "height": 100 }""",
        """{ "left": -1, "top": 0, "width": 100, "height": 100 }""",
        """{ "left": 0, "top": 0, "width": 0, "height": 100 }""",
        """{ "left": 1800, "top": 0, "width": 121, "height": 100 }""",
        """{ "left": 0, "top": 1000, "width": 100, "height": 81 }""",
        """{ "left": 2147483647, "top": 0, "width": 100, "height": 100 }""",
        """{ "left": 0, "top": 0, "width": 100, "height": 100, "extra": 1 }""",
    };

    foreach (var destination in invalidDestinations)
    {
        Throws<ConfigurationException>(
            () => loader.Parse(MonitoringJsonWithOcr(destination)),
            $"Invalid OCR destination region was accepted: {destination}");
    }
}

static string MonitoringJsonWithOcr(string destination) =>
    $$"""
    {
      "ocrRegions": {
        "sector": { "left": 0, "top": 0, "width": 680, "height": 110 },
        "name": { "left": 40, "top": 340, "width": 1300, "height": 130 },
        "password": { "left": 1430, "top": 340, "width": 400, "height": 130 },
        "destination": {{destination}}
      }
    }
    """;

static async Task DetectsScreenCallUsingConfiguredOcrAsync(bool withPlayback = false)
{
    var configuration = SyntheticScreenConfiguration();
    var regions = configuration.CreateOcrLayout();
    NotNull(regions, "The configuration must provide regions for the OCR pipeline.");
    var width = configuration.RequiredWidth;
    var height = configuration.RequiredHeight;
    var expected = SyntheticCallMatrix.Create()[0];
    var call = SyntheticOcrScreenCall(expected, width, height);
    var dashboard = SyntheticOcrScreenDashboard(width, height);
    var clock = new ManualTimestampProvider();
    var capture = new StubScreenPixelCapture(index =>
    {
        clock.Advance(Ms(300));
        return index == 2 ? dashboard : call;
    });
    var source = new ScreenFrameSource(capture, new ScreenFrameSourceOptions
    {
        Region = new ScreenRegion(0, 0, width, height),
        FramesPerSecond = configuration.FramesPerSecond,
    }, clock);
    using var reader = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));
    var processor = new CallFrameProcessor(new PanelLayoutRecognizer(), new CallRegionTextExtractor(regions, reader));
    if (withPlayback)
    {
        var speech = new StubSpeechEngine(() => new SynthesizedSpeech(new[] { 0.5f }, 22_050));
        var output = new StubAudioOutput();
        var completedPlayback = new TaskCompletionSource<AnnouncementPlaybackResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var armedStates = new List<bool>();
        var session = new AnnouncementSessionRunner(processor, speech, output, queueCapacity: 8, clock: clock);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await session.RunAsync(
            new ScriptedFrameSource(ReadUntilPlaybackCompletes),
            deadline.Token,
            onPlaybackResult: result => completedPlayback.SetResult(result),
            onPanelArmedChanged: armed => armedStates.Add(armed));

        SequenceEqual(new[] { true }, armedStates, "Only the dashboard may arm the session when it starts on a call.");
        Equal(AnnouncementPlaybackResult.Played, await completedPlayback.Task, "The callback must report completed audio.");
        Equal(1, output.PlayCount, "Only the new stable call may reach playback.");
        Equal($"{expected.Name}, dirija-se para {expected.Destination}.", speech.LastText!, "Screen OCR must provide the correct announcement.");
        return;

        async IAsyncEnumerable<CapturedFrame> ReadUntilPlaybackCompletes([EnumeratorCancellation] CancellationToken token)
        {
            await foreach (var frame in source.ReadFramesAsync(token))
            {
                yield return frame;
                if (capture.InvocationCount == 6)
                {
                    break;
                }
            }

            await completedPlayback.Task.WaitAsync(token);
        }
    }

    var runner = new FrameProcessingRunner(processor);
    var results = await TakeAsync(runner.RunAsync(source), count: 6);

    Equal(FrameProcessingStatus.IgnoredUntilDashboard, results[0].Status, "The initial full-screen content must be ignored.");
    Equal(FrameProcessingStatus.DashboardObserved, results[1].Status, "The dashboard must arm the OCR diagnostic.");
    Equal(1, results.Count(result => result.Status is FrameProcessingStatus.CallDetected), "A stable call must be recorded once.");
    var detected = results[4].DetectedCall;
    NotNull(detected, "The third stable sample must confirm the call.");
    Equal(expected.Sector!, detected.Sector, "The configured sector crop must be used.");
    Equal(expected.Name!, detected.Identity, "The configured name crop must be used.");
    Equal(expected.Destination!, detected.Destination, "The configured destination crop must be used.");
}

static MonitoringConfiguration SyntheticScreenConfiguration() =>
    new MonitoringConfigurationLoader().Parse(
        """
        {
          "ocrRegions": {
            "sector": { "left": 0, "top": 220, "width": 900, "height": 120 },
            "name": { "left": 0, "top": 340, "width": 1400, "height": 190 },
            "password": { "left": 1400, "top": 340, "width": 520, "height": 120 },
            "destination": { "left": 0, "top": 530, "width": 1400, "height": 120 }
          }
        }
        """);

static Rgb24Frame SyntheticOcrScreenCall(SyntheticCallCase call, int width, int height)
{
    var pixels = FilledPixels(width, height, 255, 255, 255);
    SyntheticCallOcrFixture(call).Frame.PixelData.CopyTo(pixels.AsMemory(width * 220 * 3));
    FillCenteredGreenBand(pixels, width, top: 120, height: 44, widthRatio: 0.9);
    return new Rgb24Frame(width, height, pixels);
}

static Rgb24Frame SyntheticOcrScreenDashboard(int width, int height)
{
    var pixels = FilledPixels(width, height, 255, 255, 255);
    foreach (var top in new[] { 120, 450, 760 })
    {
        FillCenteredGreenBand(pixels, width, top, height: 44, widthRatio: 0.9);
    }

    return new Rgb24Frame(width, height, pixels);
}

static void FollowsValidApplicationStateTransitions()
{
    var machine = new ApplicationStateMachine(new CountingContentCleaner());

    Equal(ApplicationState.Starting, machine.Current.State, "The initial state must be Starting.");
    Equal(ApplicationState.Arming, machine.CompleteStartup().State, "Startup must enter Arming.");
    Equal(
        ApplicationState.Monitoring,
        machine.ConfirmPanelReady().State,
        "A ready panel must enter Monitoring.");
    Equal(ApplicationState.Speaking, machine.BeginSpeaking().State, "Speech must enter Speaking.");
    Equal(
        ApplicationState.Monitoring,
        machine.CompleteSpeaking().State,
        "Completed speech must return to Monitoring.");
    Equal(ApplicationState.Paused, machine.Pause().State, "Pause must enter Paused.");
    Equal(ApplicationState.Arming, machine.Resume().State, "Resume must re-enter Arming.");
    machine.ConfirmPanelReady();
    Equal(
        ApplicationState.Arming,
        machine.ReportPanelLost().State,
        "Panel loss must re-enter Arming.");

    var failure = machine.Fail("  dispositivo de áudio indisponível  ");
    Equal(ApplicationState.Error, failure.State, "Failure must enter Error.");
    Equal(
        "dispositivo de áudio indisponível",
        failure.ErrorReason!,
        "The current error reason must be trimmed and exposed.");
    var recovered = machine.Recover();
    Equal(ApplicationState.Arming, recovered.State, "Recovery must re-enter Arming.");
    True(recovered.ErrorReason is null, "Recovery must clear the current error reason.");
    Equal(ApplicationState.Stopped, machine.Stop().State, "Stop must be terminal.");
}

static void RejectsInvalidApplicationStateTransitions()
{
    var machine = new ApplicationStateMachine(new CountingContentCleaner());

    Throws<InvalidOperationException>(
        () => machine.ConfirmPanelReady(),
        "Starting must not jump directly to Monitoring.");
    Throws<InvalidOperationException>(
        () => machine.BeginSpeaking(),
        "Starting must not jump directly to Speaking.");

    machine.CompleteStartup();
    Throws<InvalidOperationException>(
        () => machine.CompleteSpeaking(),
        "Arming must not complete speech.");

    machine.Stop();
    Throws<InvalidOperationException>(
        () => machine.Resume(),
        "A stopped application must not resume.");
    Throws<InvalidOperationException>(
        () => machine.Fail("late failure"),
        "A stopped application must remain terminal.");
    Throws<ArgumentException>(
        () => new ApplicationStateMachine(new CountingContentCleaner()).Fail("  "),
        "An empty error reason must be rejected.");
}

static void ClearsTransientContentOnSafetyTransitions()
{
    var cleaner = new CountingContentCleaner();
    var machine = new ApplicationStateMachine(cleaner);

    machine.CompleteStartup();
    machine.ConfirmPanelReady();
    machine.BeginSpeaking();
    machine.CompleteSpeaking();
    Equal(0, cleaner.InvocationCount, "Ordinary progress must not clear transient content.");

    machine.Pause();
    machine.Resume();
    machine.ConfirmPanelReady();
    machine.ReportPanelLost();
    machine.Fail("capture unavailable");
    machine.Recover();
    machine.Stop();

    Equal(
        6,
        cleaner.InvocationCount,
        "Pause, resume, panel loss, error, recovery and stop must each clear content.");
}

static void DefinesSyntheticCallMatrix()
{
    var matrix = SyntheticCallMatrix.Create();

    Equal(100, matrix.Count, "The synthetic matrix must contain exactly 100 cases.");
    Equal(
        100,
        matrix.Select(testCase => testCase.Id).Distinct().Count(),
        "Every synthetic case must have a unique identifier.");

    foreach (var kind in Enum.GetValues<SyntheticEventKind>())
    {
        Equal(
            10,
            matrix.Count(testCase => testCase.Kind == kind),
            $"Synthetic category {kind} must contain ten cases.");
    }

    Equal(
        80,
        matrix.Count(testCase =>
            testCase.ExpectedOutcome is SyntheticExpectedOutcome.Detect),
        "The matrix must contain 80 complete detectable cases.");
    Equal(
        20,
        matrix.Count(testCase =>
            testCase.ExpectedOutcome is SyntheticExpectedOutcome.Reject),
        "The matrix must contain 20 intentionally rejected cases.");
    SequenceEqual(
        new[] { "ATENDIMENTO MÉDICO", "CADASTRO", "CLASSIFICAÇÃO" },
        matrix
            .Where(testCase => testCase.Sector is not null)
            .Select(testCase => testCase.Sector!)
            .Distinct()
            .Order()
            .ToArray(),
        "The matrix must cover all three panel sectors.");
}

static void CoversConfirmedSpokenDestinationReferences()
{
    var routes = ReferenceDestinationCatalog.Routes;

    Equal(14, routes.Count, "The confirmed destination catalog size changed unexpectedly.");
    Equal(14, routes.Distinct().Count(), "Confirmed sector-destination routes must be unique.");
    SequenceEqual(
        new[] { "ATENDIMENTO MÉDICO", "CADASTRO", "CLASSIFICAÇÃO" },
        routes
            .Select(route => route.Sector)
            .Distinct()
            .Order()
            .ToArray(),
        "The confirmed destination catalog must cover the three panel fields.");

    var operationalCases = SyntheticCallMatrix.Create()
        .Where(testCase =>
            testCase.ExpectedOutcome is SyntheticExpectedOutcome.Detect &&
            testCase.Kind is not SyntheticEventKind.MappedDestination &&
            testCase.Kind is not SyntheticEventKind.LiteralDestination)
        .ToArray();

    True(
        operationalCases.All(testCase =>
            ReferenceDestinationCatalog.Contains(
                testCase.Sector!,
                testCase.Destination!)),
        "Standard synthetic calls must cover the confirmed sector-destination references.");

    True(
        SyntheticCallMatrix.Create()
            .Where(testCase =>
                testCase.Kind is SyntheticEventKind.LiteralDestination &&
                testCase.Sector is not null &&
                testCase.Destination is not null)
            .Any(testCase =>
                !ReferenceDestinationCatalog.Contains(
                    testCase.Sector!,
                    testCase.Destination!)),
        "The reference catalog must not block valid literal destinations outside the list.");
}

static void SyntheticMatrixContainsOnlyFictitiousIdentities()
{
    var matrix = SyntheticCallMatrix.Create();

    True(
        matrix.All(testCase =>
            testCase.Name is null ||
            testCase.Name.StartsWith(
                "PESSOA FICTÍCIA",
                StringComparison.Ordinal)),
        "Every synthetic name must be explicitly marked as fictitious.");
    True(
        matrix.All(testCase =>
            testCase.Password is null ||
            testCase.Password.StartsWith("TST", StringComparison.Ordinal)),
        "Every synthetic password must use the reserved TST prefix.");
}

static void ProcessesSyntheticCallMatrix()
{
    foreach (var testCase in SyntheticCallMatrix.Create())
    {
        var extractor = new StubTextExtractor(new ExtractedCallText(
            testCase.Sector,
            testCase.Name,
            testCase.Password,
            testCase.Destination));
        var processor = TestFrameProcessor(extractor);
        processor.Process(DashboardFrame(), TimeSpan.Zero);
        DetectedCall? detected;

        switch (testCase.Kind)
        {
            case SyntheticEventKind.InvalidScreen:
                var invalidFrame = SolidFrame(192, 108, 30, 30, 30);
                var transition = processor.Process(
                    invalidFrame,
                    Ms(1_000));
                var invalid = processor.Process(invalidFrame, Ms(1_800));
                detected = invalid.DetectedCall;
                Equal(
                    FrameProcessingStatus.LayoutTransitionObserved,
                    transition.Status,
                    $"{testCase.Id} must first enter the invalid-layout grace period.");
                Equal(
                    FrameProcessingStatus.InvalidLayout,
                    invalid.Status,
                    $"{testCase.Id} must be rejected as an invalid screen.");
                Equal(
                    0,
                    extractor.InvocationCount,
                    $"{testCase.Id} must not invoke text extraction.");
                break;

            case SyntheticEventKind.RecallAfterDashboard:
                NotNull(
                    ProcessStableFrameCall(processor, 1_000),
                    $"{testCase.Id} setup call was not detected.");
                processor.Process(DashboardFrame(), Ms(2_000));
                detected = ProcessStableFrameCall(processor, 3_000);
                break;

            case SyntheticEventKind.RapidConsecutiveCall:
                extractor.Result = new ExtractedCallText(
                    testCase.Sector,
                    $"PESSOA FICTÍCIA ANTERIOR {testCase.Id}",
                    null,
                    "CONSULTÓRIO 9");
                NotNull(
                    ProcessStableFrameCall(processor, 1_000),
                    $"{testCase.Id} preceding call was not detected.");
                extractor.Result = new ExtractedCallText(
                    testCase.Sector,
                    testCase.Name,
                    testCase.Password,
                    testCase.Destination);
                detected = ProcessStableFrameCall(processor, 2_000);
                break;

            default:
                detected = ProcessStableFrameCall(processor, 1_000);
                break;
        }

        if (testCase.ExpectedOutcome is SyntheticExpectedOutcome.Reject)
        {
            True(
                detected is null,
                $"{testCase.Id} must not produce a detected call.");
            continue;
        }

        NotNull(detected, $"{testCase.Id} must produce one detected call.");
        Equal(testCase.Sector!, detected.Sector, $"{testCase.Id} sector mismatch.");
        Equal(
            testCase.ExpectedIdentityKind!.Value,
            detected.IdentityKind,
            $"{testCase.Id} identity kind mismatch.");
        Equal(
            testCase.ExpectedIdentity!,
            detected.Identity,
            $"{testCase.Id} identity mismatch.");
        Equal(
            testCase.Destination!,
            detected.Destination,
            $"{testCase.Id} destination mismatch.");
    }
}

static async Task VerifyIntegratedCallMatrixAsync()
{
    var configuration = SyntheticScreenConfiguration();
    var width = configuration.RequiredWidth;
    var height = configuration.RequiredHeight;
    var dashboard = SyntheticOcrScreenDashboard(width, height);
    var invalid = SolidFrame(width, height, 30, 30, 30);
    var regions = configuration.CreateOcrLayout()!;
    using var reader = new TesseractOcrRegionReader(
        Path.Combine(AppContext.BaseDirectory, "tessdata"),
        Path.Combine(AppContext.BaseDirectory, "tessdata_best"));
    var processor = new CallFrameProcessor(new PanelLayoutRecognizer(), new CallRegionTextExtractor(regions, reader));
    var clock = new ManualTimestampProvider();
    clock.Advance(Ms(4_000));
    var queue = new AnnouncementQueue(capacity: 8, clock);
    var pronunciation = new DestinationPronunciationMap([KeyValuePair.Create("CONSULT. 03", "consultório três")]);
    var monitor = new AnnouncementMonitoringRunner(processor, queue, pronunciation);
    var speech = new StubSpeechEngine(() => new SynthesizedSpeech(new[] { 0.5f }, 22_050));
    var output = new StubAudioOutput();
    var player = new AnnouncementQueuePlayer(queue, speech, output);
    var matrix = SyntheticCallMatrix.Create();
    var misses = new List<string>();
    var detectable = 0;
    var detected = 0;
    var recallBaselines = 0;
    var recallsPlayed = 0;

    foreach (var testCase in matrix)
    {
        var targetFrame = testCase.Kind is SyntheticEventKind.InvalidScreen
            ? invalid
            : SyntheticOcrScreenCall(testCase, width, height);
        var setup = testCase.Kind switch
        {
            SyntheticEventKind.RecallAfterDashboard => testCase,
            SyntheticEventKind.RapidConsecutiveCall => testCase with
            {
                Name = "PESSOA FICTÍCIA ANTERIOR",
                Destination = "SALA 1",
            },
            _ => null,
        };
        var frames = new List<Rgb24Frame> { dashboard };
        if (setup is not null)
        {
            var setupFrame = ReferenceEquals(setup, testCase) ? targetFrame : SyntheticOcrScreenCall(setup, width, height);
            frames.AddRange(Enumerable.Repeat(setupFrame, 4));
            if (testCase.Kind is SyntheticEventKind.RecallAfterDashboard)
            {
                frames.Add(dashboard);
            }
        }

        var targetIndex = frames.Count;
        frames.AddRange(Enumerable.Repeat(targetFrame, 4));
        var source = new FrameSequenceSource(frames.Select((frame, index) => StampFrame(frame, index * 300, clock)));
        var setupText = setup is null ? null : ExpectedUtterance(setup);
        var targetText = testCase.ExpectedOutcome is SyntheticExpectedOutcome.Detect ? ExpectedUtterance(testCase) : null;
        var played = new HashSet<bool>();
        var sampleIndex = 0;

        await foreach (var result in monitor.RunAsync(source))
        {
            var isTarget = sampleIndex++ >= targetIndex;
            if (result.EnqueueResult is not { } admission)
            {
                continue;
            }

            var expectedText = isTarget ? targetText : setupText;
            NotNull(expectedText, $"{testCase.Id} must not announce an incomplete or invalid presentation.");
            True(played.Add(isTarget), $"{testCase.Id} must not emit a duplicate within one presentation.");
            Equal(AnnouncementEnqueueResult.Accepted, admission, $"{testCase.Id} must preserve a valid admission.");
            Equal(AnnouncementPlaybackResult.Played, await player.PlayNextAsync(), $"{testCase.Id} must reach the simulated audio output.");
            Equal(expectedText, speech.LastText!, $"{testCase.Id} must preserve association and wording.");
        }

        if (targetText is not null)
        {
            detectable++;
            if (played.Contains(true))
            {
                detected++;
            }
            else
            {
                misses.Add(testCase.Id);
            }
        }

        if (testCase.Kind is SyntheticEventKind.RecallAfterDashboard && played.Contains(false))
        {
            recallBaselines++;
            True(played.Contains(true), $"{testCase.Id} must repeat an observed call after its return to the dashboard.");
            recallsPlayed++;
        }
    }

    Equal(100, matrix.Count, "The integrated check must cover the entire 100-case matrix.");
    Equal((long)output.PlayCount, queue.Statistics.Played, "The queue and simulated device must report the same total.");
    Console.WriteLine($"Matriz integrada — {detected}/{detectable} chamadas esperadas reproduzidas ({detected / (double)detectable:P2}).");
    Console.WriteLine($"Casos inválidos ou incompletos rejeitados: {matrix.Count - detectable}.");
    Console.WriteLine($"Rechamadas após uma apresentação reconhecida: {recallsPlayed}/{recallBaselines}.");
    Console.WriteLine($"Chamadas esperadas sem reprodução: {(misses.Count == 0 ? "nenhuma" : string.Join(", ", misses))}.");

    static string ExpectedUtterance(SyntheticCallCase testCase)
    {
        var destination = testCase.Destination == "CONSULT. 03" ? "consultório três" : testCase.Destination!;
        return CallUtteranceFormatter.Format(new DetectedCall(
            testCase.Sector!, testCase.ExpectedIdentityKind!.Value, testCase.ExpectedIdentity!, destination, TimeSpan.Zero));
    }
}

static void ValidatesVideoEvidenceMetadata()
{
    var evidencePath = Path.Combine(
        AppContext.BaseDirectory,
        "Evidence",
        "video-evidence.v1.json");
    var manifest = JsonSerializer.Deserialize<VideoEvidenceManifest>(
        File.ReadAllText(evidencePath),
        new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        });

    NotNull(manifest, "The video evidence manifest must be readable.");
    Equal(1, manifest.SchemaVersion, "The evidence schema version is incompatible.");
    Equal("EV-001", manifest.EvidenceId, "The evidence identifier changed unexpectedly.");
    True(
        manifest.Sha256.Length == 64 && manifest.Sha256.All(Uri.IsHexDigit),
        "The evidence hash must be a complete SHA-256 value.");
    Equal(3_574_090L, manifest.SizeBytes, "The recorded video size changed unexpectedly.");
    Equal(60d, manifest.DurationSeconds, "The recorded duration is incorrect.");
    Equal(1920, manifest.Video.Width, "The recorded video width is incorrect.");
    Equal(1080, manifest.Video.Height, "The recorded video height is incorrect.");
    Equal(60d, manifest.Video.FramesPerSecond, "The recorded frame rate is incorrect.");
    Equal(444, manifest.Video.DataRateKbps, "The recorded video data rate is incorrect.");
    Equal(
        "{34363248-0000-0010-8000-00AA00389B71}",
        manifest.Video.CodecIdentifier,
        "The raw video codec identifier changed unexpectedly.");
    True(manifest.Audio.Present, "The Windows metadata indicates an audio track.");
    Equal(14, manifest.Audio.BitRateKbps, "The recorded audio bit rate is incorrect.");
    False(
        manifest.Audio.CodecIdentified,
        "The audio codec must remain explicitly unidentified until verified.");
}

static void ValidatesVideoLayoutEvidence()
{
    var evidencePath = Path.Combine(
        AppContext.BaseDirectory,
        "Evidence",
        "video-layout-evidence.v1.json");
    var manifest = JsonSerializer.Deserialize<VideoLayoutEvidenceManifest>(
        File.ReadAllText(evidencePath),
        new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        });

    NotNull(manifest, "The video layout evidence manifest must be readable.");
    Equal(1, manifest.SchemaVersion, "The layout evidence schema is incompatible.");
    Equal("EV-001", manifest.EvidenceId, "The layout evidence source changed.");
    Equal(
        "9A8254E100860649D276AD9498A5C822A2708F004676B715E045449B8981EFCF",
        manifest.SourceSha256,
        "The layout observations must remain bound to the recorded video hash.");
    Equal(200, manifest.SampleIntervalMilliseconds, "The evidence must use the planned 5 FPS.");
    Equal(300, manifest.SampleCount, "The one-minute evidence must contain 300 samples.");
    Equal(3, manifest.AnalysisPassCount, "The evidence must preserve all analysis passes.");
    Equal(
        200,
        manifest.MaximumObservedTransitionVarianceMilliseconds,
        "Decoder transition uncertainty must remain explicit.");
    True(
        manifest.ObservedPeakWorkingSetMiB > 0 &&
        manifest.ObservedPeakWorkingSetMiB < 1_024,
        "The observed incremental probe must remain below the one-GiB budget.");
    False(manifest.FramesPersisted, "Video frames must not be persisted.");
    False(manifest.TextExtracted, "The layout probe must not extract patient text.");
    True(
        manifest.SyntheticTextInjected,
        "Structural detection must remain explicitly bound to fictitious text.");
    Equal(
        3,
        manifest.StructuralDetectedCallCount,
        "The structural pipeline must preserve all three calls in the recording.");
    Equal(9, manifest.Runs.Count, "The observed layout run count changed unexpectedly.");
    Equal(
        manifest.SampleCount,
        manifest.Runs.Sum(run => run.SampleCount),
        "Every sampled frame must belong to exactly one summarized run.");
    Equal(
        3,
        manifest.Runs.Count(run => run.Mode == "FullScreenCall"),
        "The evidence must preserve the three observed full-screen calls.");
    Equal(
        4,
        manifest.Runs.Count(run => run.Mode == "Dashboard"),
        "The evidence must preserve the four observed dashboard runs.");
    True(
        manifest.Runs
            .Where(run => run.Mode is not "Invalid")
            .Sum(run => run.SampleCount) >= 295,
        "At least 295 of 300 evidence samples must identify a known panel mode.");
    True(
        manifest.Runs
            .Where(run => run.Mode == "Invalid")
            .All(run => run.RejectionReason == "UnexpectedGreenBandCount"),
        "Every invalid run must preserve its observed rejection reason.");
    True(
        manifest.Runs.Zip(manifest.Runs.Skip(1))
            .All(pair => pair.First.EndMilliseconds < pair.Second.StartMilliseconds),
        "Layout evidence runs must be chronological and non-overlapping.");
}

static void ValidatesVideoExpectations()
{
    var directory = Directory.CreateTempSubdirectory("VerboEmTela-video-expectations-");
    var video = Path.Combine(directory.FullName, "video-fixture");
    var reference = Path.Combine(directory.FullName, "esperado.json");
    try
    {
        var videoBytes = "video sintético para testar o vínculo"u8.ToArray();
        File.WriteAllBytes(video, videoBytes);
        var hash = Convert.ToHexString(SHA256.HashData(videoBytes)).ToLowerInvariant();
        var valid = $$"""
            {
              "schemaVersion": 1,
              "videoSha256": "{{hash}}",
              "occurrences": [
                { "startMilliseconds": 100, "endMilliseconds": 1200, "identityKind": "name",
                  "identity": "  PESSOA  FICTI\u0301CIA ", "destination": " SALA EXTRA " },
                { "startMilliseconds": 1200, "endMilliseconds": 2400, "identityKind": "name",
                  "identity": "PESSOA FICTÍCIA", "destination": "SALA EXTRA" },
                { "startMilliseconds": 3000, "endMilliseconds": 3500, "identityKind": "password",
                  "identity": "AB007", "destination": "RECEPÇÃO 2" }
              ]
            }
            """;

        var loaded = Load(valid);
        Equal(3, loaded.Occurrences.Length, "Keep two occurrences with the same identity and destination in their own windows.");
        Equal(loaded.Occurrences[0].EndMilliseconds, loaded.Occurrences[1].StartMilliseconds, "Adjacent windows may share a boundary.");
        Equal("PESSOA FICTÍCIA", loaded.Occurrences[0].Identity, "Apply the same Unicode and whitespace normalization used by OCR.");
        Equal("SALA EXTRA", loaded.Occurrences[0].Destination, "Retain the visible destination rather than applying speech mappings.");
        Equal(IdentityKind.Password, loaded.Occurrences[2].IdentityKind, "Load the expected identity type.");
        Equal("AB007", loaded.Occurrences[2].Identity, "Preserve the original password, including its zeroes.");
        Equal(0, Load($$"""{ "schemaVersion": 1, "videoSha256": "{{hash}}", "occurrences": [] }""").Occurrences.Length,
            "Allow a video with no expected calls.");

        Reject(valid.Replace("1200, \"endMilliseconds\": 2400", "1199, \"endMilliseconds\": 2400", StringComparison.Ordinal), "sem sobreposição");
        Reject(valid.Replace("3000, \"endMilliseconds\": 3500", "3000, \"endMilliseconds\": 3000", StringComparison.Ordinal), "janela positiva");
        Reject(valid.Replace("\"password\"", "1", StringComparison.Ordinal), "formato esperado");
        Reject(valid.Replace("AB007", "AB 007", StringComparison.Ordinal), "identificação e um destino válidos");
        Reject(valid.Replace("RECEPÇÃO 2", "RECEPÇÃO...", StringComparison.Ordinal), "identificação e um destino válidos");
        Reject(valid.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 1, \"schemaVersion\": 1", StringComparison.Ordinal), "formato esperado");
        Reject(valid.Replace("\"destination\": \" SALA EXTRA \"", "\"VALOR_RESERVADO\": \"SALA EXTRA\"", StringComparison.Ordinal), "formato esperado");
        Reject(valid.Replace(hash, new string('0', 64), StringComparison.Ordinal), "não corresponde ao vídeo");

        VideoExpectations Load(string json)
        {
            File.WriteAllText(reference, json);
            return VideoExpectationsLoader.LoadAsync(video, reference).GetAwaiter().GetResult();
        }

        void Reject(string json, string diagnostic)
        {
            try
            {
                _ = Load(json);
            }
            catch (ConfigurationException exception)
            {
                True(exception.Message.Contains(diagnostic, StringComparison.Ordinal), "Explain the reference rejection without repeating its contents.");
                False(exception.ToString().Contains("VALOR_RESERVADO", StringComparison.Ordinal), "Do not expose keys derived from the input, even in the exception chain.");
                return;
            }

            throw new InvalidOperationException("An invalid video reference was accepted.");
        }
    }
    finally
    {
        File.Delete(video);
        File.Delete(reference);
        directory.Delete();
    }
}

static void ComparesVideoOccurrences()
{
    var comparison = new VideoOccurrenceComparison([
        Window(100, 200, IdentityKind.Name),
        Window(200, 300, IdentityKind.Name),
        Window(400, 500, IdentityKind.Name),
        Window(600, 700, IdentityKind.Password, "AB007"),
        Window(800, 900, IdentityKind.Name),
        Window(1_000, 1_100, IdentityKind.Name),
    ]);

    Observe(99);
    Observe(100);
    Observe(200);
    Observe(400, destination: "SALA 8");
    Observe(450);
    Observe(600, identity: "AB007");
    Observe(800, identity: "PESSOA FICTÍCIA B");
    Observe(1_100);

    SequenceEqual(new[]
    {
        VideoOccurrenceResult.Match,
        VideoOccurrenceResult.Match,
        VideoOccurrenceResult.Mismatch,
        VideoOccurrenceResult.Mismatch,
        VideoOccurrenceResult.Mismatch,
        VideoOccurrenceResult.Missing,
    }, comparison.Results, "Use half-open onset windows, compare all fields and treat a recall as a separate occurrence.");
    Equal(3, comparison.UnexpectedCount, "Count detections outside a window or after its first detection as unexpected.");

    void Observe(int start, string identity = "PESSOA FICTÍCIA", string destination = "SALA EXTRA") =>
        comparison.Observe(new DetectedCall("ATENDIMENTO", IdentityKind.Name, identity, destination, Ms(start + 600))
        {
            VisualStartedAt = Ms(start),
        });

    static ExpectedVideoOccurrence Window(int start, int end, IdentityKind kind, string identity = "PESSOA FICTÍCIA") => new()
    {
        StartMilliseconds = start,
        EndMilliseconds = end,
        IdentityKind = kind,
        Identity = identity,
        Destination = "SALA EXTRA",
    };
}

static CallDetector ArmedDetector()
{
    var detector = new CallDetector();
    detector.Process(PanelObservation.Dashboard(TimeSpan.Zero));
    return detector;
}

static List<DetectedCall> ObserveStableCall(
    CallDetector detector,
    int startMilliseconds,
    string sector,
    string identity,
    string destination)
{
    var events = new List<DetectedCall>();

    foreach (var offset in new[] { 0, 300, 600 })
    {
        var detected = detector.Process(
            PanelObservation.FullScreenCall(
                Ms(startMilliseconds + offset),
                sector,
                identity,
                destination));

        if (detected is not null)
        {
            events.Add(detected);
        }
    }

    return events;
}

static TimeSpan Ms(int milliseconds) => TimeSpan.FromMilliseconds(milliseconds);

static PanelLayoutRecognizer TestLayoutRecognizer()
{
    return new PanelLayoutRecognizer(new PanelLayoutRecognizerOptions
    {
        RequiredWidth = 192,
        RequiredHeight = 108,
        MinimumBandHeightRatio = 0.02,
    });
}

static CallFrameProcessor TestFrameProcessor(StubTextExtractor extractor)
{
    return new CallFrameProcessor(TestLayoutRecognizer(), extractor);
}

static StubTextExtractor CompleteExtractor()
{
    return new StubTextExtractor(new ExtractedCallText(
        "CADASTRO",
        "PESSOA TESTE",
        null,
        "RECEPÇÃO 1"));
}

static FrameSequenceSource StableCallSequence()
{
    var dashboard = DashboardFrame();
    var call = SyntheticFrame((22, 6, 0.90));

    return new FrameSequenceSource(new[]
    {
        new CapturedFrame(dashboard, TimeSpan.Zero),
        new CapturedFrame(call, Ms(1_000)),
        new CapturedFrame(call, Ms(1_300)),
        new CapturedFrame(call, Ms(1_600)),
    });
}

static async Task<List<T>> CollectAsync<T>(IAsyncEnumerable<T> source)
{
    var items = new List<T>();

    await foreach (var item in source)
    {
        items.Add(item);
    }

    return items;
}

static async Task<List<T>> TakeAsync<T>(IAsyncEnumerable<T> source, int count)
{
    var items = new List<T>(count);

    await foreach (var item in source)
    {
        items.Add(item);
        if (items.Count == count)
        {
            break;
        }
    }

    return items;
}

static Rgb24Frame DashboardFrame()
{
    return SyntheticFrame((25, 5, 0.90), (52, 5, 0.90), (79, 5, 0.90));
}

static DetectedCall? ProcessStableFrameCall(CallFrameProcessor processor, int startMilliseconds)
{
    DetectedCall? detected = null;
    var callFrame = SyntheticFrame((22, 6, 0.90));

    foreach (var offset in new[] { 0, 300, 600 })
    {
        var result = processor.Process(callFrame, Ms(startMilliseconds + offset));
        detected ??= result.DetectedCall;
    }

    return detected;
}

static Rgb24Frame SyntheticFrame(params (int Top, int Height, double WidthRatio)[] bands)
{
    return SyntheticFrameWithGreen((50, 90, 30), bands);
}

static Rgb24Frame SyntheticFrameWithGreen(
    (byte Red, byte Green, byte Blue) green,
    params (int Top, int Height, double WidthRatio)[] bands)
{
    const int width = 192;
    const int height = 108;
    var pixels = FilledPixels(width, height, 245, 245, 245);

    foreach (var band in bands)
    {
        var bandWidth = (int)Math.Floor(width * band.WidthRatio);
        var left = (width - bandWidth) / 2;

        FillRectangle(
            pixels,
            width,
            left,
            band.Top,
            bandWidth,
            band.Height,
            green.Red,
            green.Green,
            green.Blue);
    }

    return new Rgb24Frame(width, height, pixels);
}

static void FillCenteredGreenBand(
    byte[] pixels,
    int frameWidth,
    int top,
    int height,
    double widthRatio)
{
    var bandWidth = (int)Math.Floor(frameWidth * widthRatio);
    var left = (frameWidth - bandWidth) / 2;
    FillRectangle(
        pixels,
        frameWidth,
        left,
        top,
        bandWidth,
        height,
        red: 50,
        green: 90,
        blue: 30);
}

static Rgb24Frame SolidFrame(
    int width,
    int height,
    byte red,
    byte green,
    byte blue)
{
    return new Rgb24Frame(width, height, FilledPixels(width, height, red, green, blue));
}

static byte[] FilledPixels(
    int width,
    int height,
    byte red,
    byte green,
    byte blue)
{
    var pixels = new byte[width * height * 3];

    for (var index = 0; index < pixels.Length; index += 3)
    {
        pixels[index] = red;
        pixels[index + 1] = green;
        pixels[index + 2] = blue;
    }

    return pixels;
}

static void FillRectangle(
    byte[] pixels,
    int frameWidth,
    int left,
    int top,
    int width,
    int height,
    byte red,
    byte green,
    byte blue)
{
    for (var y = top; y < top + height; y++)
    {
        for (var x = left; x < left + width; x++)
        {
            var index = ((y * frameWidth) + x) * 3;
            pixels[index] = red;
            pixels[index + 1] = green;
            pixels[index + 2] = blue;
        }
    }
}

static void Equal<T>(T expected, T actual, string message)
    where T : notnull
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException($"{message} Expected: {expected}. Actual: {actual}.");
    }
}

static void SequenceEqual<T>(
    IReadOnlyList<T> expected,
    IReadOnlyList<T> actual,
    string message)
{
    if (!expected.SequenceEqual(actual))
    {
        throw new InvalidOperationException(message);
    }
}

static void False(bool value, string message)
{
    if (value)
    {
        throw new InvalidOperationException(message);
    }
}

static void True(bool value, string message)
{
    if (!value)
    {
        throw new InvalidOperationException(message);
    }
}

static void NotNull([NotNull] object? value, string message)
{
    if (value is null)
    {
        throw new InvalidOperationException(message);
    }
}

static void Throws<TException>(Action action, string message)
    where TException : Exception
{
    try
    {
        action();
    }
    catch (TException)
    {
        return;
    }

    throw new InvalidOperationException(message);
}

sealed class StatusWindowClickProbe : System.Windows.Forms.Control
{
    public void SendClick(System.Windows.Forms.Button button) => InvokeOnClick(button, EventArgs.Empty);
}

sealed class StubTextExtractor : IFrameTextExtractor
{
    public StubTextExtractor(ExtractedCallText result)
    {
        Result = result;
    }

    public ExtractedCallText Result { get; set; }

    public int InvocationCount { get; private set; }

    public TimeSpan? LastObservedAt { get; private set; }

    public ExtractedCallText ExtractCall(CapturedFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        InvocationCount++;
        LastObservedAt = frame.ObservedAt;
        return Result;
    }
}

sealed class FixedPanelLayoutRecognizer : IPanelLayoutRecognizer
{
    public FixedPanelLayoutRecognizer(PanelMode mode)
    {
        Mode = mode;
    }

    public PanelMode Mode { get; set; }

    public LayoutRecognition Recognize(Rgb24Frame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        return new LayoutRecognition(
            Mode,
            Array.Empty<HorizontalBand>(),
            Mode is PanelMode.Invalid
                ? LayoutRejectionReason.UnexpectedGreenBandCount
                : LayoutRejectionReason.None);
    }
}

sealed record RecordedOcrInvocation(
    OcrFieldKind Field,
    int Width,
    int Height,
    byte FirstPixel);

sealed class RecordingOcrRegionReader : IOcrRegionReader
{
    private readonly IReadOnlyDictionary<OcrFieldKind, OcrRegionRead> _results;

    public RecordingOcrRegionReader(
        IReadOnlyDictionary<OcrFieldKind, OcrRegionRead> results)
    {
        _results = results;
    }

    public List<RecordedOcrInvocation> Invocations { get; } = new();

    public OcrRegionRead Read(
        OcrFieldKind field,
        Luminance8Frame frame)
    {
        Invocations.Add(new RecordedOcrInvocation(
            field,
            frame.Width,
            frame.Height,
            frame.PixelData.Span[0]));

        return _results[field];
    }
}

sealed class StubScreenPixelCapture(Func<int, Rgb24Frame>? produceFrame = null) : IScreenPixelCapture
{
    public int InvocationCount { get; private set; }

    public ScreenRegion LastRegion { get; private set; }

    public Rgb24Frame Capture(ScreenRegion region)
    {
        InvocationCount++;
        LastRegion = region;
        if (produceFrame is not null)
        {
            return produceFrame(InvocationCount);
        }

        var pixels = new byte[checked(region.Width * region.Height * 3)];
        Array.Fill(pixels, (byte)245);
        return new Rgb24Frame(region.Width, region.Height, pixels);
    }
}

sealed class StubDisplayMonitorProvider : IDisplayMonitorProvider
{
    private readonly IReadOnlyList<DisplayMonitor> _monitors;

    public StubDisplayMonitorProvider(params DisplayMonitor[] monitors)
    {
        _monitors = monitors;
    }

    public IReadOnlyList<DisplayMonitor> GetMonitors() => _monitors;
}

sealed class MappedScreenPixelCapture : IScreenPixelCapture
{
    private readonly IReadOnlyDictionary<ScreenRegion, Rgb24Frame> _frames;

    public MappedScreenPixelCapture(
        IReadOnlyDictionary<ScreenRegion, Rgb24Frame> frames)
    {
        _frames = frames;
    }

    public int InvocationCount => CapturedRegions.Count;

    public List<ScreenRegion> CapturedRegions { get; } = new();

    public Rgb24Frame Capture(ScreenRegion region)
    {
        CapturedRegions.Add(region);

        if (!_frames.TryGetValue(region, out var frame))
        {
            throw new InvalidOperationException(
                $"No synthetic frame was configured for {region}.");
        }

        return frame;
    }
}

sealed class CountingContentCleaner : ITransientContentCleaner
{
    public int InvocationCount { get; private set; }

    public void Clear()
    {
        InvocationCount++;
    }
}
