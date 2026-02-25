using System;
using System.Threading;
using System.Threading.Tasks;
using S7.Net;
using S7Plc = global::S7.Net.Plc;
using Vision.Core;
using Vision.IO.Plc.Db1121;

namespace Vision.IO.Plc;

/// <summary>
/// Thin async-friendly wrapper over S7NetPlus (which is synchronous).
///
/// Goals:
/// - never block UI thread (Open/Refresh/handshake runs on ThreadPool)
/// - cap blocking operations by timeout
/// - serialize PLC I/O (no overlapping Refresh + Step)
/// - implement Elvac CamCorr handshake (Req/Ack/Busy/Done + watchdog + cleanup)
/// </summary>
public sealed class S7NetPlcClient : IPlcClient, IDisposable
{
    private const int CONNECT_TIMEOUT_MS = 1500; // cap blocking Open()
    private const int IO_TIMEOUT_MS = 300;       // cap blocking Refresh()/Reset etc.

    private readonly string _ip;
    private readonly short _rack;
    private readonly short _slot;
    private readonly int _dbNumber;
    private readonly PlcHandshakeTimings _timings;

    // Serialize all PLC I/O so operations never overlap.
    private readonly SemaphoreSlim _ioGate = new(1, 1);

    private S7Plc? _plc;
    private CamCorrDb1121_Batch? _cam;

    public S7NetPlcClient(
        string ip,
        short rack = 0,
        short slot = 2,
        int dbNumber = 1121,
        PlcHandshakeTimings? timings = null)
    {
        _ip = ip;
        _rack = rack;
        _slot = slot;
        _dbNumber = dbNumber;
        _timings = timings ?? new PlcHandshakeTimings();
    }

    public async Task ConnectAsync(CancellationToken ct)
    {
        // IMPORTANT: never throw from ConnectAsync (UI/engine must work without PLC connected)
        if (!await TryEnterGateAsync(ct).ConfigureAwait(false))
            return;

        try
        {
            // Close previous connection (if any)
            try { if (_plc is { IsConnected: true }) _plc.Close(); } catch { }
            _plc = null;
            _cam = null;

            var plc = new S7Plc(CpuType.S7300, _ip, _rack, _slot);

            // Open() is synchronous -> run off caller thread + cap with timeout
            var openTask = Task.Run(() =>
            {
                try { plc.Open(); } catch { }
            }, CancellationToken.None);

            var completed = await Task.WhenAny(openTask, Task.Delay(CONNECT_TIMEOUT_MS, ct)).ConfigureAwait(false);
            if (completed != openTask || !plc.IsConnected)
            {
                _ = openTask.ContinueWith(_ =>
                {
                    try { plc.Close(); } catch { }
                }, TaskScheduler.Default);

                return;
            }

            _plc = plc;
            _cam = new CamCorrDb1121_Batch(plc, _dbNumber);

            // Elvac recommendation: after (re)connect send Reset pulse as the first action.
            await RunIoNoThrowAsync(() =>
            {
                _cam.Refresh();
                _cam.PulseReset(_timings.ResetPulseMs);
                _cam.Refresh();
            }, IO_TIMEOUT_MS + _timings.ResetPulseMs + 50, ct).ConfigureAwait(false);
        }
        catch
        {
            try { if (_plc is { IsConnected: true }) _plc.Close(); } catch { }
            _plc = null;
            _cam = null;
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public async Task DisconnectAsync(CancellationToken ct)
    {
        if (!await TryEnterGateAsync(ct).ConfigureAwait(false))
            return;

        try
        {
            try { if (_plc is { IsConnected: true }) _plc.Close(); } catch { }
            _plc = null;
            _cam = null;
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public async Task ResetHandshakeAsync(CancellationToken ct)
    {
        if (_plc is null || !_plc.IsConnected || _cam is null)
            return;

        await RunIoNoThrowAsync(() =>
        {
            _cam.Refresh();
            _cam.PulseReset(_timings.ResetPulseMs);
            _cam.Refresh();
        }, IO_TIMEOUT_MS + _timings.ResetPulseMs + 50, ct).ConfigureAwait(false);
    }

    public async Task<PlcStatus> ReadStatusAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;

        if (_plc is null || !_plc.IsConnected || _cam is null)
        {
            return new PlcStatus(
                Connected: false,
                PlcReady: false,
                Ack: false,
                Busy: false,
                Done: false,
                Nok: false,
                Timeout: false,
                Conflict: false,
                Timestamp: now
            );
        }

        var ok = await RunIoNoThrowAsync(() =>
        {
            _cam.Refresh();
        }, IO_TIMEOUT_MS, ct).ConfigureAwait(false);

        if (!ok)
        {
            // drop connection so future polls are fast and safe
            try { if (_plc is { IsConnected: true }) _plc.Close(); } catch { }
            _plc = null;
            _cam = null;

            return new PlcStatus(false, false, false, false, false, false, false, false, now);
        }

        return new PlcStatus(
            Connected: true,
            PlcReady: _cam.PlcReady,
            Ack: _cam.Ack,
            Busy: _cam.Busy,
            Done: _cam.Done,
            Nok: _cam.Nok,
            Timeout: _cam.Timeout,
            Conflict: _cam.Conflict,
            Timestamp: now
        );
    }

    public async Task<bool> ExecuteStepAsync(StepAction action, int overallTimeoutMs, CancellationToken ct)
    {
        if (_plc is null || !_plc.IsConnected || _cam is null)
            return false;

        var dir = action switch
        {
            StepAction.LeftPlus => CamCorrHandshake.Direction.LeftPlus,
            StepAction.LeftMinus => CamCorrHandshake.Direction.LeftMinus,
            StepAction.RightPlus => CamCorrHandshake.Direction.RightPlus,
            StepAction.RightMinus => CamCorrHandshake.Direction.RightMinus,
            _ => CamCorrHandshake.Direction.LeftPlus
        };

        var t = _timings.Clone();
        if (overallTimeoutMs > 0)
            t.PcWatchdogMs = overallTimeoutMs;

        // ExecuteOneStep does multiple IO operations (Refresh + RMW writes + sleeps),
        // so run it through the IO gate (serialized) and off the caller thread.
        var timeoutMs = Math.Max(t.PcWatchdogMs, overallTimeoutMs);
        timeoutMs = Math.Max(timeoutMs, 1000);

        return await RunIoAsync(() => CamCorrHandshake.ExecuteOneStep(_cam, dir, t, ct), timeoutMs + 200, ct)
            .ConfigureAwait(false);
    }

    public void Dispose()
    {
        try { if (_plc is { IsConnected: true }) _plc.Close(); } catch { }
        _plc = null;
        _cam = null;

        try { _ioGate.Dispose(); } catch { }
    }

    // ============================================================
    // Helpers
    // ============================================================

    private async Task<bool> TryEnterGateAsync(CancellationToken ct)
    {
        try
        {
            await _ioGate.WaitAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task<T> RunIoAsync<T>(Func<T> work, int timeoutMs, CancellationToken ct)
    {
        if (!await TryEnterGateAsync(ct).ConfigureAwait(false))
            return default!;

        try
        {
            var task = Task.Run(() =>
            {
                try { return work(); }
                catch { return default!; }
            }, CancellationToken.None);

            var completed = await Task.WhenAny(task, Task.Delay(timeoutMs, ct)).ConfigureAwait(false);
            if (completed != task)
                return default!;

            return await task.ConfigureAwait(false);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    private async Task<bool> RunIoNoThrowAsync(Action work, int timeoutMs, CancellationToken ct)
    {
        var ok = await RunIoAsync(() =>
        {
            work();
            return true;
        }, timeoutMs, ct).ConfigureAwait(false);

        return ok;
    }
}
