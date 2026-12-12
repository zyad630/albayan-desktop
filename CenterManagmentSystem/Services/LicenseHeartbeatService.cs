using System.Threading;

namespace CenterManagmentSystem.Services;

public interface ILicenseHeartbeatService
{
    void Start();
    void Stop();
}

public sealed class LicenseHeartbeatService : ILicenseHeartbeatService, IDisposable
{
    private readonly ILicenseService _licenseService;
    private readonly TimeSpan _interval;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Timer? _timer;

    public LicenseHeartbeatService(ILicenseService licenseService)
    {
        _licenseService = licenseService;
        _interval = TimeSpan.FromMinutes(2);
    }

    public void Start()
    {
        if (_timer != null) return;

        _timer = new Timer(async _ => await TickAsync(), null, _interval, _interval);
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private async Task TickAsync()
    {
        if (!await _gate.WaitAsync(0)) return;

        try
        {
            // This updates LicensedDevices.LastSeenUtc when the device is activated.
            await _licenseService.IsActivatedAsync();
        }
        catch
        {
            // Silent: licensing heartbeat should never disrupt the user.
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        Stop();
        // Do not dispose _gate to avoid races with in-flight timer callbacks.
    }
}
