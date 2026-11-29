namespace VerboEmTela.Core.Processing;

public sealed class OcrMonitoringStatistics
{
    private FrameProcessingStatus? _previousStatus;
    private bool _waitingForRecovery;

    public long ConfirmedCalls { get; private set; }
    public long IncompleteReadPeriods { get; private set; }
    public long PanelLosses { get; private set; }
    public long Recoveries { get; private set; }

    public void Observe(FrameProcessingStatus status, bool panelLost)
    {
        if (panelLost)
        {
            PanelLosses++;
            _waitingForRecovery = true;
        }

        switch (status)
        {
            case FrameProcessingStatus.CallDetected:
                ConfirmedCalls++;
                break;
            case FrameProcessingStatus.IncompleteCall when _previousStatus is not FrameProcessingStatus.IncompleteCall:
                IncompleteReadPeriods++;
                break;
            case FrameProcessingStatus.DashboardObserved when _waitingForRecovery:
                Recoveries++;
                _waitingForRecovery = false;
                break;
        }

        _previousStatus = status;
    }
}
