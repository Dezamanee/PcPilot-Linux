namespace PcPilot.Server;

internal sealed class ScreenHub
{
    private readonly object _lock = new();
    private byte[]? _last;
    private DateTime _lastUtc = DateTime.MinValue;
    private long _seq;
    private string _report = "";
    private DateTime _reportUtc = DateTime.MinValue;

    public void Push(byte[] jpeg)
    {
        if (jpeg == null || jpeg.Length == 0) return;
        lock (_lock)
        {
            _last = jpeg;
            _lastUtc = DateTime.UtcNow;
            _seq++;
            Monitor.PulseAll(_lock);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _last = null;
            _lastUtc = DateTime.MinValue;
            Monitor.PulseAll(_lock);
        }
    }

    public void KeepAlive()
    {
        lock (_lock)
        {
            if (_last != null) _lastUtc = DateTime.UtcNow;
        }
    }

    public void Report(string text)
    {
        lock (_lock)
        {
            _report = text.Length > 500 ? text.Substring(0, 500) : text;
            _reportUtc = DateTime.UtcNow;
        }
    }

    public (string Text, int AgeMs) GetReport()
    {
        lock (_lock)
        {
            int age = _reportUtc == DateTime.MinValue
                ? -1
                : (int)(DateTime.UtcNow - _reportUtc).TotalMilliseconds;
            return (_report, age);
        }
    }

    public (byte[]? Jpeg, int AgeMs) GetLatest()
    {
        lock (_lock)
        {
            int age = _lastUtc == DateTime.MinValue
                ? -1
                : (int)(DateTime.UtcNow - _lastUtc).TotalMilliseconds;
            return (_last, age);
        }
    }

    public (byte[]? Jpeg, long Seq, int AgeMs) GetLatestFrame()
    {
        lock (_lock)
        {
            int age = _lastUtc == DateTime.MinValue
                ? -1
                : (int)(DateTime.UtcNow - _lastUtc).TotalMilliseconds;
            return (_last, _seq, age);
        }
    }

    public (byte[]? Jpeg, long Seq, int AgeMs, bool HasNew) WaitForFrame(long afterSeq, int timeoutMs)
    {
        lock (_lock)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(Math.Max(0, timeoutMs));
            while (true)
            {
                int age = _lastUtc == DateTime.MinValue
                    ? -1
                    : (int)(DateTime.UtcNow - _lastUtc).TotalMilliseconds;
                bool fresh = _last != null && age >= 0 && age <= 3000;
                if (fresh && (afterSeq < 0 || _seq != afterSeq))
                    return (_last, _seq, age, true);
                if (afterSeq < 0 && !fresh)
                    return (null, _seq, age, false);
                int remain = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                if (remain <= 0)
                    return (fresh ? _last : null, _seq, age, false);
                Monitor.Wait(_lock, remain);
            }
        }
    }
}
