using System;
using System.Diagnostics;
using System.Threading;
using S7.Net;
using S7Plc = global::S7.Net.Plc;
using Vision.Core;

namespace Vision.IO.Plc.Db1121;

/// <summary>
/// Mapping for DB1121.ReservedForPublic bytes 114..127 (PC ↔ PLC handshake).
///
/// Control bits (PC->PLC): DBX114.0..7
/// Status bits  (PLC->PC): DBX115.0..7
/// Optional params:
///   DBD116 REAL StepMm
///   DBW120 INT  MaxStepsPerReq
///   DBD124 TIME ReqTimeout (TIME = DINT milliseconds)
/// </summary>
public sealed class CamCorrDb1121_Batch
{
    private readonly S7Plc _plc;
    public int Db { get; }

    private const int BASE = 114;
    private const int LEN = 14; // 114..127 inclusive

    // cache (updated by Refresh)
    private byte _in114_cache;
    private byte _out115_cache;
    private float _stepMm_cache;
    private short _maxSteps_cache;
    private int _reqTimeoutMs_cache;

    public CamCorrDb1121_Batch(S7Plc plc, int db = 1121)
    {
        _plc = plc ?? throw new ArgumentNullException(nameof(plc));
        Db = db;
    }

    private static bool GetBit(byte b, int bit) => ((b >> bit) & 0x01) == 1;
    private static byte SetBit(byte b, int bit, bool value)
        => value ? (byte)(b | (1 << bit)) : (byte)(b & ~(1 << bit));

    /// <summary>Reads DB bytes 114..127 (14 bytes) and updates cache.</summary>
    public void Refresh()
    {
        var buf = (byte[])_plc.ReadBytes(DataType.DataBlock, Db, BASE, LEN);

        _in114_cache = buf[0];   // DBB114
        _out115_cache = buf[1];  // DBB115

        // 116..119 => buf[2..5] REAL
        var tmp4 = new byte[4];
        Array.Copy(buf, 2, tmp4, 0, 4);
        _stepMm_cache = S7.Net.Types.Real.FromByteArray(tmp4);

        // 120..121 => buf[6..7] INT
        var tmp2 = new byte[2];
        Array.Copy(buf, 6, tmp2, 0, 2);
        _maxSteps_cache = S7.Net.Types.Int.FromByteArray(tmp2);

        // 124..127 => buf[10..13] TIME = DINT ms
        Array.Copy(buf, 10, tmp4, 0, 4);
        _reqTimeoutMs_cache = S7.Net.Types.DInt.FromByteArray(tmp4);
    }

    // ===========================
    // Read-only view (from cache)
    // ===========================

    // IN (control) – Enable typically controlled by PLC/HMI (PC reads it)
    public bool Enable => GetBit(_in114_cache, 0);
    public bool Req => GetBit(_in114_cache, 1);
    public bool ModeAutoAllowed => GetBit(_in114_cache, 2);
    public bool LeftPlus => GetBit(_in114_cache, 3);
    public bool LeftMinus => GetBit(_in114_cache, 4);
    public bool RightPlus => GetBit(_in114_cache, 5);
    public bool RightMinus => GetBit(_in114_cache, 6);
    public bool Reset => GetBit(_in114_cache, 7);

    // OUT (status)
    public bool PlcReady => GetBit(_out115_cache, 0);
    public bool Ack => GetBit(_out115_cache, 1);
    public bool Busy => GetBit(_out115_cache, 2);
    public bool Done => GetBit(_out115_cache, 3);
    public bool Nok => GetBit(_out115_cache, 4);
    public bool Timeout => GetBit(_out115_cache, 5);
    public bool Conflict => GetBit(_out115_cache, 6);

    // Optional params
    public float StepMm => _stepMm_cache;
    public short MaxSteps => _maxSteps_cache;
    public int ReqTimeoutMs => _reqTimeoutMs_cache;

    // ===================================
    // Writes (RMW on DBB114 to avoid clobbering bit0 Enable if PLC/HMI changes it)
    // ===================================
    private byte ReadIn114Byte()
        => ((byte[])_plc.ReadBytes(DataType.DataBlock, Db, 114, 1))[0];

    private void WriteIn114Byte(byte b)
        => _plc.WriteBytes(DataType.DataBlock, Db, 114, new[] { b });

    private void WriteInBitRmw(int bit, bool value)
    {
        var b = ReadIn114Byte();
        b = SetBit(b, bit, value);
        WriteIn114Byte(b);
        _in114_cache = b; // keep cache consistent
    }

    private void PulseInBitRmw(int bit, int ms)
    {
        WriteInBitRmw(bit, true);
        Thread.Sleep(ms);
        WriteInBitRmw(bit, false);
    }

    // Control setters used by PC
    public void SetReq(bool v) => WriteInBitRmw(1, v);
    public void SetModeAutoAllowed(bool v) => WriteInBitRmw(2, v);

    public void SetLeftPlus(bool v) => WriteInBitRmw(3, v);
    public void SetLeftMinus(bool v) => WriteInBitRmw(4, v);
    public void SetRightPlus(bool v) => WriteInBitRmw(5, v);
    public void SetRightMinus(bool v) => WriteInBitRmw(6, v);

    public void ClearDirectionBits()
    {
        SetLeftPlus(false);
        SetLeftMinus(false);
        SetRightPlus(false);
        SetRightMinus(false);
    }

    public void ClearReqAndDirections()
    {
        SetReq(false);
        ClearDirectionBits();
    }

    public void PulseReset(int ms = 120) => PulseInBitRmw(7, ms);
}

/// <summary>
/// Handshake implementation according to Elvac spec:
/// - wait Enable+PlcReady
/// - set Req + exactly one direction bit (LEVEL, not pulse)
/// - wait Ack/Busy
/// - wait Done OR (NOK/Timeout/Conflict)
/// - always cleanup: clear Req+direction, optionally Reset pulse
/// - enforce PC watchdog (longer than PLC watchdog)
/// </summary>
public static class CamCorrHandshake
{
    public enum Direction
    {
        LeftPlus,
        LeftMinus,
        RightPlus,
        RightMinus
    }

    public static bool ExecuteOneStep(CamCorrDb1121_Batch db, Direction dir, PlcHandshakeTimings t, CancellationToken ct)
    {
        if (db is null) throw new ArgumentNullException(nameof(db));
        if (t is null) throw new ArgumentNullException(nameof(t));

        var sw = Stopwatch.StartNew();

        // Read PLC params (incl optional ReqTimeoutMs)
        db.Refresh();

        var plcWdMs = db.ReqTimeoutMs > 0 ? db.ReqTimeoutMs : 2000;
        var pcWdMs = Math.Max(t.PcWatchdogMs, plcWdMs + t.WatchdogSafetyMarginMs);

        bool PcWatchdogExpired() => sw.ElapsedMilliseconds >= pcWdMs;

        void SleepPoll()
        {
            ct.ThrowIfCancellationRequested();
            Thread.Sleep(Math.Max(1, t.PollMs));
        }

        bool HasErrorFlags() => db.Nok || db.Timeout || db.Conflict;

        void Cleanup(bool pulseReset)
        {
            try { db.ClearReqAndDirections(); } catch { }
            if (pulseReset)
            {
                try { db.PulseReset(t.ResetPulseMs); } catch { }
            }
        }

        try
        {
            // Always start from clean request state
            Cleanup(pulseReset: t.PulseResetAtStart);

            // Re-read after reset
            db.Refresh();

            // Wait for Enable=1 and PlcReady=1 (IDLE precondition)
            var readyStart = sw.ElapsedMilliseconds;
            while (sw.ElapsedMilliseconds - readyStart < t.WaitPlcReadyMs)
            {
                if (PcWatchdogExpired())
                {
                    Cleanup(pulseReset: true);
                    return false;
                }

                db.Refresh();
                if (HasErrorFlags())
                {
                    Cleanup(pulseReset: true);
                    return false;
                }

                if (db.Enable && db.PlcReady && !db.Busy)
                    break;

                SleepPoll();
            }

            db.Refresh();
            if (!(db.Enable && db.PlcReady) || db.Busy)
            {
                Cleanup(pulseReset: false);
                return false;
            }

            // Prepare request bits
            db.SetModeAutoAllowed(t.ModeAutoAllowed);

            // Ensure exactly one direction bit is active
            db.ClearDirectionBits();
            switch (dir)
            {
                case Direction.LeftPlus: db.SetLeftPlus(true); break;
                case Direction.LeftMinus: db.SetLeftMinus(true); break;
                case Direction.RightPlus: db.SetRightPlus(true); break;
                case Direction.RightMinus: db.SetRightMinus(true); break;
                default: throw new ArgumentOutOfRangeException(nameof(dir), dir, null);
            }

            // Start transaction
            db.SetReq(true);

            // Wait for Ack
            var ackStart = sw.ElapsedMilliseconds;
            while (sw.ElapsedMilliseconds - ackStart < t.WaitAckMs)
            {
                if (PcWatchdogExpired())
                {
                    Cleanup(pulseReset: true);
                    return false;
                }

                db.Refresh();
                if (HasErrorFlags())
                {
                    Cleanup(pulseReset: true);
                    return false;
                }

                if (db.Ack)
                    break;

                SleepPoll();
            }

            db.Refresh();
            if (!db.Ack)
            {
                Cleanup(pulseReset: true);
                return false;
            }

            // Wait for Done
            var doneStart = sw.ElapsedMilliseconds;
            while (sw.ElapsedMilliseconds - doneStart < t.WaitDoneMs)
            {
                if (PcWatchdogExpired())
                {
                    Cleanup(pulseReset: true);
                    return false;
                }

                db.Refresh();
                if (HasErrorFlags())
                {
                    Cleanup(pulseReset: true);
                    return false;
                }

                if (db.Done)
                    break;

                // If PLC dropped Busy without Done, treat as abort
                if (!db.Busy && !db.Done)
                {
                    Cleanup(pulseReset: true);
                    return false;
                }

                SleepPoll();
            }

            db.Refresh();
            var ok = db.Done && !HasErrorFlags();

            // Finish: clear Req + direction; reset recommended (clears Done/NOK/Timeout/Conflict latches)
            Cleanup(pulseReset: t.SendResetAfterFinish);
            return ok;
        }
        catch (OperationCanceledException)
        {
            Cleanup(pulseReset: false);
            return false;
        }
        catch
        {
            Cleanup(pulseReset: true);
            return false;
        }
    }
}
