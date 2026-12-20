using DualAudio.Windows.DeviceManager;

namespace DualAudio.Windows.App.Services;

public sealed class DeviceEnumerationService : IDisposable
{
    private readonly WasapiEndpointEnumerator _enumerator = new();
    private readonly object _gate = new();
    private bool _disposed;

    public event EventHandler? DevicesChanged;

    public DeviceEnumerationService()
    {
        _enumerator.EndpointsChanged += (_, _) =>
        {
            // Marshal to app dispatcher by consumers; event is raised on MM notification thread.
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        };
        try { _enumerator.RegisterNotifications(); } catch { /* best effort; Refresh still works */ }
    }

    public IReadOnlyList<AudioEndpointInfo> GetActiveRenderEndpoints()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            return _enumerator.GetActiveRenderEndpoints();
        }
    }

    public string? GetDefaultRenderEndpointId()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            return _enumerator.TryGetDefaultRenderId();
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(DeviceEnumerationService));
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _enumerator.Dispose();
        }
    }
}
