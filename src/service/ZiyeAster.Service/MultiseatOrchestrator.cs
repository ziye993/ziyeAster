using ZiyeAster.Shared;
using ZiyeAster.Shared.Driver;
using ZiyeAster.Shared.Ipc;
using ZiyeAster.Service.Display;

namespace ZiyeAster.Service;

public sealed class MultiseatOrchestrator
{
    private readonly ILogger<MultiseatOrchestrator> _logger;
    private readonly DriverClient _driver = new();
    private readonly SeatSessionManager _sessions;
    private readonly object _gate = new();
    private bool _enabled;
    private CancellationTokenSource? _relayCts;
    private Task? _relayTask;
    private ISeatDisplayBackend? _displayBackend;

    public MultiseatOrchestrator(ILogger<MultiseatOrchestrator> logger, SeatSessionManager sessions)
    {
        _logger = logger;
        _sessions = sessions;
    }

    public ServiceStatus GetStatus()
    {
        var driverPresent = _driver.IsOpen || _driver.TryOpen();
        var version = "";
        if (driverPresent)
        {
            try
            {
                var v = _driver.GetVersion();
                version = $"{v.Major}.{v.Minor}";
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to query driver version");
            }
        }

        var displayHealth = _displayBackend?.GetHealth();
        var message = _enabled
            ? (string.IsNullOrWhiteSpace(displayHealth)
                ? "双坐席已启用（键鼠隔离 + 副屏）"
                : $"双坐席已启用（键鼠隔离 + {displayHealth}）")
            : "未启用（驱动透传）";

        return new ServiceStatus
        {
            Enabled = _enabled,
            DriverPresent = driverPresent,
            DriverVersion = version,
            Seat2SessionId = _sessions.Seat2SessionId,
            Message = message
        };
    }

    public AppConfig GetConfig() => ConfigStore.LoadOrCreate();

    public void SaveConfig(AppConfig config)
    {
        ConfigStore.Save(config);
        if (_enabled)
        {
            ApplyPolicy(config, enabled: true);
        }
    }

    public ServiceStatus Enable()
    {
        lock (_gate)
        {
            var config = ConfigStore.LoadOrCreate();
            ValidateConfig(config);

            if (!_driver.IsOpen && !_driver.TryOpen())
            {
                throw new InvalidOperationException(
                    "打不开驱动控制设备 \\\\.\\ZiyeAsterControl。请先安装并加载 ZiyeAsterHidFilter。");
            }

            CredentialStore.ImportPlaintextSeedIfPresent();
            var seat2Password = CredentialStore.TryGetPassword(config.Seat2.UserName);
            var attach = _sessions.EnsureSeat2Ready(
                config.Seat2.UserName,
                seat2Password,
                allowRdpAutoLogon: config.AutoLogonSeat2ViaRdp);
            if (!attach.Ok)
            {
                throw new InvalidOperationException(attach.Message);
            }

            ApplyPolicy(config, enabled: true);
            StartRelay();

            StopDisplayBackend();
            var backend = SeatDisplayBackendFactory.Create(config.DisplayMode, _sessions, _logger);
            _displayBackend = backend;

            var seat2SessionId = _sessions.Seat2SessionId
                ?? throw new InvalidOperationException("座位 2 会话 ID 无效。");

            var display = backend.Start(config, seat2SessionId, seat2Password);
            if (!display.Ok &&
                config.DisplayMode == SeatDisplayMode.GpuDirect &&
                config.GpuDirect.AllowFallbackToRdp)
            {
                _logger.LogWarning(
                    "GpuDirect display failed ({Message}); falling back to RDP because AllowFallbackToRdp=true",
                    display.Message);
                backend.Stop();
                backend = new RdpDisplayBackend(_sessions, _logger);
                _displayBackend = backend;
                display = backend.Start(config, seat2SessionId, seat2Password);
            }

            _enabled = true;
            if (!display.Ok)
            {
                _logger.LogWarning("Seat2 display not started: {Message}", display.Message);
                var status = GetStatus();
                status.Message = $"键鼠已启用，但显示未绑定：{display.Message}";
                return status;
            }

            _logger.LogInformation(
                "Multiseat enabled. Mode={Mode}. Seat2 session={SessionId}. {Display}",
                config.DisplayMode,
                seat2SessionId,
                display.Message);
            var ok = GetStatus();
            ok.Message = $"双坐席已启用（键鼠隔离 + {display.Message}）";
            return ok;
        }
    }

    public ServiceStatus Disable()
    {
        lock (_gate)
        {
            // Display first (CLEAR_BINDING / stop DisplayHost), then HID / agent.
            StopDisplayBackend();
            StopRelay();
            try
            {
                if (_driver.IsOpen || _driver.TryOpen())
                {
                    ApplyPolicy(ConfigStore.LoadOrCreate(), enabled: false);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to clear driver policy during disable");
            }

            _sessions.DetachSeat2();
            _enabled = false;
            _logger.LogInformation("Multiseat disabled");
            return GetStatus();
        }
    }

    private void StopDisplayBackend()
    {
        try
        {
            _displayBackend?.Stop();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Display backend Stop failed");
        }
        finally
        {
            _displayBackend = null;
        }
    }

    private void ApplyPolicy(AppConfig config, bool enabled)
    {
        // Sibling HID collections (same VID/PID) must share seat — otherwise keyboard
        // isolates while the real pointer collection stays on seat 1.
        DeviceSeatExpander.ExpandSeat2Siblings(config.Devices);

        // Seat2 mappings FIRST so they are never truncated if count > max.
        var mappings = config.Devices
            .Where(d => d.SeatId is 1 or 2 && d.Kind is DeviceKind.Keyboard or DeviceKind.Mouse)
            .OrderByDescending(d => d.SeatId) // 2 before 1
            .ThenBy(d => d.Kind)
            .Select(d => new DriverClient.DeviceMapping(
                d.InstanceId,
                d.SeatId,
                d.Kind))
            .ToList();

        _driver.SetPolicy(enabled, mappings);
        _logger.LogInformation(
            "Policy applied enabled={Enabled} mappings={Count} seat2={Seat2}",
            enabled,
            mappings.Count,
            mappings.Count(m => m.SeatId == 2));

        try
        {
            var stats = _driver.GetStats();
            _logger.LogInformation(
                "Driver stats: filters={Filters} hooked={Hooked} divert={Divert} pass={Pass} miss={Miss} map={Map}",
                stats.FilterDeviceCount,
                stats.ConnectHookedCount,
                stats.DivertEnqueueCount,
                stats.PassthroughCount,
                stats.LookupMissCount,
                stats.MappingCount);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "GET_STATS failed (old driver?)");
        }
    }

    private static void ValidateConfig(AppConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.Seat1.DisplayDeviceName) ||
            string.IsNullOrWhiteSpace(config.Seat2.DisplayDeviceName))
        {
            throw new InvalidOperationException("请先为两个座位指定显示器。");
        }

        var k1 = config.Devices.Count(d => d.SeatId == 1 && d.Kind == DeviceKind.Keyboard);
        var m1 = config.Devices.Count(d => d.SeatId == 1 && d.Kind == DeviceKind.Mouse);
        var k2 = config.Devices.Count(d => d.SeatId == 2 && d.Kind == DeviceKind.Keyboard);
        var m2 = config.Devices.Count(d => d.SeatId == 2 && d.Kind == DeviceKind.Mouse);
        if (k1 < 1 || m1 < 1 || k2 < 1 || m2 < 1)
        {
            throw new InvalidOperationException("每个座位至少需要指定 1 个键盘和 1 个鼠标。");
        }
    }

    private void StartRelay()
    {
        StopRelay();
        _relayCts = new CancellationTokenSource();
        var token = _relayCts.Token;
        _relayTask = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var any = false;
                    while (_driver.TryDequeueInput(out var evt))
                    {
                        any = true;
                        await _sessions.ForwardInputToSeat2Async(evt, token).ConfigureAwait(false);
                    }

                    await Task.Delay(any ? 1 : 8, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Input relay loop error");
                    await Task.Delay(100, token).ConfigureAwait(false);
                }
            }
        }, token);
    }

    private void StopRelay()
    {
        try
        {
            _relayCts?.Cancel();
            _relayTask?.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // ignore shutdown races
        }
        finally
        {
            _relayCts?.Dispose();
            _relayCts = null;
            _relayTask = null;
        }
    }
}
