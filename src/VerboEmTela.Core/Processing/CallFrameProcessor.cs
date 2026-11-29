using VerboEmTela.Core.Detection;
using VerboEmTela.Core.Frames;
using VerboEmTela.Core.Imaging;
using VerboEmTela.Core.Layout;

namespace VerboEmTela.Core.Processing;

public sealed class CallFrameProcessor
{
    private readonly IPanelLayoutRecognizer _layoutRecognizer;
    private readonly IFrameTextExtractor _textExtractor;
    private readonly CallDetector _callDetector;
    private readonly CallFrameProcessorOptions _options;
    private TimeSpan? _lastFrameTime;
    private TimeSpan? _invalidLayoutSince;
    private bool _invalidLayoutConfirmed;

    public CallFrameProcessor(
        IPanelLayoutRecognizer layoutRecognizer,
        IFrameTextExtractor textExtractor,
        CallDetector? callDetector = null,
        CallFrameProcessorOptions? options = null)
    {
        _layoutRecognizer = layoutRecognizer ?? throw new ArgumentNullException(nameof(layoutRecognizer));
        _textExtractor = textExtractor ?? throw new ArgumentNullException(nameof(textExtractor));
        _callDetector = callDetector ?? new CallDetector();
        _options = options ?? new CallFrameProcessorOptions();
        _options.Validate();
    }

    public FrameProcessingResult Process(Rgb24Frame frame, TimeSpan observedAt) =>
        Process(new CapturedFrame(frame, observedAt));

    public FrameProcessingResult Process(CapturedFrame capturedFrame)
    {
        ArgumentNullException.ThrowIfNull(capturedFrame);
        var observedAt = capturedFrame.ObservedAt;
        EnsureMonotonicTime(observedAt);

        var layout = _layoutRecognizer.Recognize(capturedFrame.Frame);

        if (layout.Mode is PanelMode.Invalid)
        {
            return HandleInvalidLayout(layout, observedAt);
        }

        var panelLost = ConfirmExpiredInvalidLayout(observedAt);
        ClearInvalidLayoutTransition();

        if (layout.Mode is PanelMode.Dashboard)
        {
            _callDetector.Process(PanelObservation.Dashboard(observedAt));
            return Result(layout, FrameProcessingStatus.DashboardObserved, panelLost, capturedFrame.Timestamp);
        }

        if (!_callDetector.IsArmed)
        {
            return Result(layout, FrameProcessingStatus.IgnoredUntilDashboard, panelLost);
        }

        var extraction = _textExtractor.ExtractCall(capturedFrame);
        var sector = Clean(extraction.Sector);
        var destination = Clean(extraction.Destination);
        var name = Clean(extraction.Name);
        var password = Clean(extraction.Password);

        if (sector is null || destination is null || (name is null && password is null))
        {
            _callDetector.ObserveIncompleteFullScreen(observedAt, capturedFrame.Timestamp);
            return Result(layout, FrameProcessingStatus.IncompleteCall);
        }

        var identityKind = name is not null
            ? IdentityKind.Name
            : IdentityKind.Password;
        var identity = name ?? password!;

        var detectedCall = _callDetector.Process(
            PanelObservation.FullScreenCall(
                observedAt,
                sector,
                identityKind,
                identity,
                destination),
            capturedFrame.Timestamp);

        return new FrameProcessingResult(
            layout.Mode,
            detectedCall is null
                ? FrameProcessingStatus.CallObserved
                : FrameProcessingStatus.CallDetected,
            layout.RejectionReason,
            detectedCall);
    }

    public void Reset()
    {
        _lastFrameTime = null;
        ClearInvalidLayoutTransition();
        _callDetector.Reset();
    }

    private FrameProcessingResult HandleInvalidLayout(
        LayoutRecognition layout,
        TimeSpan observedAt)
    {
        _callDetector.DiscardPendingCandidate();
        _invalidLayoutSince ??= observedAt;

        var panelLost = ConfirmExpiredInvalidLayout(observedAt);
        return Result(
            layout,
            _invalidLayoutConfirmed
                ? FrameProcessingStatus.InvalidLayout
                : FrameProcessingStatus.LayoutTransitionObserved,
            panelLost);
    }

    private bool ConfirmExpiredInvalidLayout(TimeSpan observedAt)
    {
        if (!_invalidLayoutConfirmed &&
            _invalidLayoutSince is not null &&
            observedAt - _invalidLayoutSince.Value >=
                _options.InvalidLayoutGracePeriod)
        {
            var wasArmed = _callDetector.IsArmed;
            _callDetector.Process(PanelObservation.Invalid(observedAt));
            _invalidLayoutConfirmed = true;
            return wasArmed;
        }

        return false;
    }

    private void ClearInvalidLayoutTransition()
    {
        _invalidLayoutSince = null;
        _invalidLayoutConfirmed = false;
    }

    private static FrameProcessingResult Result(
        LayoutRecognition layout,
        FrameProcessingStatus status,
        bool panelLost = false,
        MonotonicTimestamp? dashboardTimestamp = null)
    {
        return new FrameProcessingResult(
            layout.Mode,
            status,
            layout.RejectionReason,
            null)
        {
            PanelLost = panelLost,
            DashboardTimestamp = dashboardTimestamp,
        };
    }

    private static string? Clean(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private void EnsureMonotonicTime(TimeSpan observedAt)
    {
        if (observedAt < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(observedAt));
        }

        if (_lastFrameTime is not null && observedAt < _lastFrameTime)
        {
            throw new ArgumentException(
                "Frames must be processed in chronological order.",
                nameof(observedAt));
        }

        _lastFrameTime = observedAt;
    }
}
