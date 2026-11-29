using System.ComponentModel;
using System.Diagnostics;

namespace VerboEmTela.Windows.Application;

public readonly record struct ProcessResourceUsage(
    TimeSpan Elapsed,
    double? AverageCpuPercent,
    long PrivateMemoryBytes);

public sealed class ProcessResourceMonitor
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(5);

    private readonly object _sync = new();
    private readonly Func<(TimeSpan CpuTime, long PrivateBytes)?> _readCounters;
    private readonly TimeProvider _clock;
    private readonly int _processorCount;
    private readonly TimeSpan? _initialCpuTime;
    private readonly long _startedAt;
    private long _lastSampleAt;
    private long? _peakPrivateMemoryBytes;

    internal ProcessResourceMonitor(
        Func<(TimeSpan CpuTime, long PrivateBytes)?> readCounters,
        TimeProvider clock,
        int processorCount)
    {
        _readCounters = readCounters;
        _clock = clock;
        _processorCount = processorCount;
        var initial = readCounters();
        _initialCpuTime = initial?.CpuTime;
        _peakPrivateMemoryBytes = initial?.PrivateBytes;
        _startedAt = clock.GetTimestamp();
        _lastSampleAt = _startedAt;
    }

    public static ProcessResourceMonitor Start() =>
        new(ReadProcessCounters, TimeProvider.System, Environment.ProcessorCount);

    public long? PeakPrivateMemoryBytes
    {
        get
        {
            lock (_sync)
            {
                return _peakPrivateMemoryBytes;
            }
        }
    }

    public void SampleIfDue()
    {
        lock (_sync)
        {
            if (_clock.GetElapsedTime(_lastSampleAt) >= SampleInterval)
            {
                _ = ReadUsage();
            }
        }
    }

    public ProcessResourceUsage? Read()
    {
        lock (_sync)
        {
            return ReadUsage();
        }
    }

    private ProcessResourceUsage? ReadUsage()
    {
        var sample = _readCounters();
        _lastSampleAt = _clock.GetTimestamp();
        if (sample is not { } counters)
        {
            return null;
        }

        _peakPrivateMemoryBytes = Math.Max(_peakPrivateMemoryBytes.GetValueOrDefault(), counters.PrivateBytes);
        var elapsed = _clock.GetElapsedTime(_startedAt, _lastSampleAt);
        double? cpuPercent = null;
        if (elapsed > TimeSpan.Zero && _initialCpuTime is { } initialCpuTime && counters.CpuTime >= initialCpuTime)
        {
            var cpuTime = counters.CpuTime - initialCpuTime;
            cpuPercent = 100.0 * cpuTime.TotalSeconds / (elapsed.TotalSeconds * _processorCount);
        }

        return new ProcessResourceUsage(elapsed, cpuPercent, counters.PrivateBytes);
    }

    private static (TimeSpan CpuTime, long PrivateBytes)? ReadProcessCounters()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            return (process.TotalProcessorTime, process.PrivateMemorySize64);
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }
}
