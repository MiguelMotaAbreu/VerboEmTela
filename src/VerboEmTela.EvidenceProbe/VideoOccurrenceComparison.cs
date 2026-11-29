using VerboEmTela.Core.Detection;

namespace VerboEmTela.EvidenceProbe;

internal enum VideoOccurrenceResult
{
    Missing,
    Match,
    Mismatch,
}

internal sealed class VideoOccurrenceComparison(IReadOnlyList<ExpectedVideoOccurrence> expected)
{
    private readonly VideoOccurrenceResult[] _results = new VideoOccurrenceResult[expected.Count];

    public IReadOnlyList<VideoOccurrenceResult> Results => _results;
    public int UnexpectedCount { get; private set; }

    public void Observe(DetectedCall call)
    {
        var index = FindOccurrence(call.VisualStartedAt.TotalMilliseconds);
        if (index < 0 || _results[index] is not VideoOccurrenceResult.Missing)
        {
            UnexpectedCount++;
            return;
        }

        var occurrence = expected[index];
        var matches = occurrence.IdentityKind == call.IdentityKind &&
            string.Equals(occurrence.Identity, call.Identity, StringComparison.Ordinal) &&
            string.Equals(occurrence.Destination, call.Destination, StringComparison.Ordinal);
        _results[index] = matches ? VideoOccurrenceResult.Match : VideoOccurrenceResult.Mismatch;
    }

    private int FindOccurrence(double milliseconds)
    {
        var low = 0;
        var high = expected.Count - 1;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            var occurrence = expected[middle];
            if (milliseconds < occurrence.StartMilliseconds)
            {
                high = middle - 1;
            }
            else if (milliseconds >= occurrence.EndMilliseconds)
            {
                low = middle + 1;
            }
            else
            {
                return middle;
            }
        }

        return -1;
    }
}
