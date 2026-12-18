namespace PcPilot.Server;

internal sealed class PhonePresence : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(12);

    private readonly object _lock = new();
    private readonly CancellationTokenSource _cts = new();
    private DateTime _lastSeenUtc = DateTime.MinValue;
    private string _name = "";
    private string _appVersion = "";
    private bool _online;

    public bool Online
    {
        get { lock (_lock) return _online; }
    }

    public string Name
    {
        get { lock (_lock) return _name; }
    }

    public string AppVersion
    {
        get { lock (_lock) return _appVersion; }
    }

    public void Seen(string? name, string? version = null)
    {
        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(name)) _name = name!.Trim();
            if (!string.IsNullOrWhiteSpace(version)) _appVersion = version!.Trim();
            _lastSeenUtc = DateTime.UtcNow;
            _online = true;
        }
    }

    public void Offline()
    {
        lock (_lock) _online = false;
    }

    public void Start() => _ = Task.Run(WatchAsync);

    private async Task WatchAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(1000, _cts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            lock (_lock)
            {
                if (_online && DateTime.UtcNow - _lastSeenUtc > Timeout)
                    _online = false;
            }
        }
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        _cts.Dispose();
    }
}
