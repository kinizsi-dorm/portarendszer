namespace JantarAC.Service.Hardware;

/// <summary>Queues a clock job every 300 s and a status read every 60 s (spec section 6, "Clock sync").
/// The startup clock sync and status reads are queued by the <see cref="HardwareWorker"/> itself when it starts.</summary>
public sealed class ClockSync(HardwareWorker worker, Audit audit, TechLog log) : IHostedService, IDisposable
{
    private CancellationTokenSource? _cts;
    private Task? _clockLoop;
    private Task? _statusLoop;

    /// <summary>Clock sync interval (300 s).</summary>
    internal TimeSpan ClockInterval { get; set; } = TimeSpan.FromSeconds(300);

    /// <summary>Status read interval for the door states, clock and model (60 s).</summary>
    internal TimeSpan StatusInterval { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Manual "Sync clocks now": queues the clock job for all enabled controllers and writes CLOCK_SYNC.</summary>
    public void SyncNow(Actor by)
    {
        _ = worker.QueueClockSync();
        audit.Write(by, "CLOCK_SYNC");
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_cts != null) return Task.CompletedTask;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _clockLoop = Loop(ClockInterval, () => worker.QueueClockSync(), token);
        _statusLoop = Loop(StatusInterval, () => worker.QueueStatusRead(), token);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_cts == null) return;
        await _cts.CancelAsync();
        foreach (var t in new[] { _clockLoop, _statusLoop })
        {
            if (t == null) continue;
            try { await t; } catch (OperationCanceledException) { }
        }
        _cts.Dispose();
        _cts = null;
    }

    public void Dispose() => _cts?.Cancel();

    private async Task Loop(TimeSpan interval, Func<Task> queue, CancellationToken token)
    {
        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(token))
        {
            try
            {
                _ = queue();
            }
            catch (Exception ex)
            {
                log.Write(1, $"clock sync timer: {ex.Message}");
            }
        }
    }
}
