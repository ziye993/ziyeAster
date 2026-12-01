using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.ServiceProcess;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ZiyeAster.Shared;
using ZiyeAster.Shared.Ipc;

namespace ZiyeAster.Panel;

public partial class MainWindow : Window
{
    private const string ServiceName = "ZiyeAster";
    private readonly ObservableCollection<DeviceRow> _devices = [];
    private readonly RawInputActivityMonitor _rawInput = new();
    private readonly DispatcherTimer _activityClearTimer;
    private AppConfig _config = new();
    private DeviceRow? _lastActiveRow;

    public MainWindow()
    {
        InitializeComponent();
        DevicesGrid.ItemsSource = _devices;
        _activityClearTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        _activityClearTimer.Tick += (_, _) =>
        {
            _activityClearTimer.Stop();
            ClearActiveRow();
        };

        Loaded += async (_, _) =>
        {
            try
            {
                _rawInput.Attach(this);
                _rawInput.DeviceActivity += OnRawDeviceActivity;
            }
            catch (Exception ex)
            {
                ErrorText.Text = $"设备高亮不可用：{ex.Message}";
            }

            await RefreshAsync();
        };
        Closed += async (_, _) =>
        {
            _rawInput.DeviceActivity -= OnRawDeviceActivity;
            _rawInput.Dispose();
            try
            {
                await WithClientAsync(c => c.SendAsync(new IpcRequest { Type = IpcRequestType.Disable }));
            }
            catch
            {
                // best-effort on exit
            }
        };
    }

    private void OnRawDeviceActivity(string normalizedRawName)
    {
        // Raw Input arrives on UI thread via HwndSource; still marshal for safety.
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnRawDeviceActivity(normalizedRawName));
            return;
        }

        DeviceRow? match = null;
        foreach (var row in _devices)
        {
            if (row.Kind is not (DeviceKind.Keyboard or DeviceKind.Mouse))
            {
                continue;
            }

            if (HardwareEnumerator.InstanceIdsMatch(row.InstanceId, normalizedRawName))
            {
                match = row;
                break;
            }
        }

        if (match is null)
        {
            return;
        }

        if (!ReferenceEquals(_lastActiveRow, match))
        {
            ClearActiveRow();
            match.IsActive = true;
            _lastActiveRow = match;
            DevicesGrid.ScrollIntoView(match);
        }
        else
        {
            match.IsActive = true;
        }

        ActivityHintText.Text = $"当前操作：{match.KindLabel} — {match.FriendlyName}";
        _activityClearTimer.Stop();
        _activityClearTimer.Start();
    }

    private void ClearActiveRow()
    {
        if (_lastActiveRow is not null)
        {
            _lastActiveRow.IsActive = false;
            _lastActiveRow = null;
        }

        if (ActivityHintText is not null)
        {
            ActivityHintText.Text = "移动鼠标或按键时，对应设备行会高亮";
        }
    }

    private async void RefreshButton_OnClick(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async void ConnectButton_OnClick(object sender, RoutedEventArgs e)
    {
        ConnectButton.IsEnabled = false;
        ErrorText.Text = "";
        StatusText.Text = "状态：正在连接服务…";
        try
        {
            var startMsg = await Task.Run(EnsureServiceRunning);
            if (!string.IsNullOrEmpty(startMsg))
            {
                StatusText.Text = $"状态：{startMsg}";
            }

            await RefreshAsync(connectTimeoutMs: 8000);
            if (StatusText.Text.Contains("服务未连接", StringComparison.Ordinal))
            {
                ErrorText.Text = "仍无法连接。请确认 ZiyeAster 服务已安装，或以管理员运行面板后再点「连接服务」。";
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "状态：服务未连接";
            ErrorText.Text = $"连接失败：{ex.Message}";
        }
        finally
        {
            ConnectButton.IsEnabled = true;
        }
    }

    private static string EnsureServiceRunning()
    {
        try
        {
            using var sc = new ServiceController(ServiceName);
            sc.Refresh();
            if (sc.Status is ServiceControllerStatus.Running or ServiceControllerStatus.StartPending)
            {
                if (sc.Status == ServiceControllerStatus.StartPending)
                {
                    sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15));
                }

                return "服务已在运行，正在握手…";
            }

            if (sc.Status is ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending)
            {
                if (sc.Status == ServiceControllerStatus.StopPending)
                {
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(15));
                }

                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20));
                return "服务已启动，正在握手…";
            }

            return $"服务状态为 {sc.Status}，尝试直接连接…";
        }
        catch (InvalidOperationException)
        {
            return "未找到 ZiyeAster 服务，请先运行 Install-Service.ps1";
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return $"无法启动服务（可能需要管理员权限）：{ex.Message}";
        }
    }

    private async void EnableButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (!await SaveLocalConfigAsync()) return;
        await RunActionAsync(IpcRequestType.Enable, includeConfig: true);
    }

    private async void DisableButton_OnClick(object sender, RoutedEventArgs e) =>
        await RunActionAsync(IpcRequestType.Disable);

    private async void SaveButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (!await SaveLocalConfigAsync()) return;
        await RunActionAsync(IpcRequestType.SaveConfig, includeConfig: true);
    }

    private async void ApplyButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (!await SaveLocalConfigAsync()) return;
        await RunActionAsync(IpcRequestType.ApplyAssignments, includeConfig: true);
    }

    private async Task RefreshAsync(int connectTimeoutMs = 4000)
    {
        ErrorText.Text = "";
        try
        {
            _config = ConfigStore.LoadOrCreate();
        }
        catch (Exception ex)
        {
            _config = new AppConfig();
            ErrorText.Text = $"读取配置失败：{ex.Message}";
        }

        Seat1UserBox.Text = _config.Seat1.UserName;
        Seat2UserBox.Text = _config.Seat2.UserName;
        EnsureDisplayModeCombo();
        SelectDisplayMode(_config.DisplayMode);

        ServiceStatus? status = null;
        var liveDevices = HardwareEnumerator.ListAssignableDevices().ToList();
        var displays = HardwareEnumerator.ListDisplays().ToList();

        try
        {
            using var client = new PanelClient();
            await client.ConnectAsync(connectTimeoutMs);
            var statusResp = await client.SendAsync(new IpcRequest { Type = IpcRequestType.GetStatus });
            var configResp = await client.SendAsync(new IpcRequest { Type = IpcRequestType.GetConfig });

            if (!statusResp.Ok)
            {
                ErrorText.Text = statusResp.Error;
            }

            status = statusResp.Status;
            if (configResp.Config is not null)
            {
                _config = configResp.Config;
                Seat1UserBox.Text = _config.Seat1.UserName;
                Seat2UserBox.Text = _config.Seat2.UserName;
                SelectDisplayMode(_config.DisplayMode);
            }

            ApplyStatus(status);
        }
        catch (Exception ex)
        {
            StatusText.Text = "状态：服务未连接（已用本机枚举填充列表）";
            ErrorText.Text = $"无法连接 ZiyeAster 服务：{ex.Message}";
        }

        var displayItems = displays.Select(d => new DisplayItem(d)).ToList();
        Seat1DisplayCombo.ItemsSource = displayItems;
        Seat2DisplayCombo.ItemsSource = displayItems;
        Seat1DisplayCombo.SelectedItem = displayItems.FirstOrDefault(d =>
                d.DeviceName.Equals(_config.Seat1.DisplayDeviceName, StringComparison.OrdinalIgnoreCase))
            ?? displayItems.FirstOrDefault(d => d.IsPrimary)
            ?? displayItems.FirstOrDefault();
        Seat2DisplayCombo.SelectedItem = displayItems.FirstOrDefault(d =>
                d.DeviceName.Equals(_config.Seat2.DisplayDeviceName, StringComparison.OrdinalIgnoreCase))
            ?? displayItems.FirstOrDefault(d => !d.IsPrimary)
            ?? displayItems.Skip(1).FirstOrDefault()
            ?? displayItems.FirstOrDefault();

        ClearActiveRow();
        _devices.Clear();
        foreach (var d in liveDevices)
        {
            var assigned = _config.Devices.FirstOrDefault(x =>
                x.InstanceId.Equals(d.InstanceId, StringComparison.OrdinalIgnoreCase));
            var seat = assigned?.SeatId ?? 1;
            _devices.Add(new DeviceRow
            {
                InstanceId = d.InstanceId,
                FriendlyName = d.FriendlyName,
                Kind = d.Kind,
                SeatId = seat
            });
        }
    }

    private async Task RunActionAsync(IpcRequestType type, bool includeConfig = false)
    {
        ErrorText.Text = "";
        try
        {
            var request = new IpcRequest { Type = type, Config = includeConfig ? _config : null };
            var resp = await WithClientAsync(c => c.SendAsync(request));
            if (!resp.Ok)
            {
                ErrorText.Text = resp.Error;
            }

            ApplyStatus(resp.Status);
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
            StatusText.Text = "状态：服务未连接";
        }
    }

    private Task<bool> SaveLocalConfigAsync()
    {
        _config.Seat1.UserName = Seat1UserBox.Text.Trim();
        _config.Seat2.UserName = Seat2UserBox.Text.Trim();
        _config.DisplayMode = GetSelectedDisplayMode();
        if (Seat1DisplayCombo.SelectedItem is DisplayItem s1)
        {
            _config.Seat1.DisplayDeviceName = s1.DeviceName;
        }

        if (Seat2DisplayCombo.SelectedItem is DisplayItem s2)
        {
            _config.Seat2.DisplayDeviceName = s2.DeviceName;
        }

        _config.Devices = _devices.Select(d => new DeviceAssignment
        {
            InstanceId = d.InstanceId,
            FriendlyName = d.FriendlyName,
            Kind = d.Kind,
            SeatId = d.SeatId
        }).ToList();

        // Same physical USB device often has multiple HID collections.
        DeviceSeatExpander.ExpandSeat2Siblings(_config.Devices);
        foreach (var row in _devices)
        {
            var updated = _config.Devices.FirstOrDefault(x =>
                x.InstanceId.Equals(row.InstanceId, StringComparison.OrdinalIgnoreCase));
            if (updated is not null)
            {
                row.SeatId = updated.SeatId;
            }
        }

        try
        {
            ConfigStore.Save(_config);
            var seat2Pass = Seat2PasswordBox.Password;
            if (!string.IsNullOrEmpty(seat2Pass))
            {
                CredentialStore.SavePassword(_config.Seat2.UserName, seat2Pass);
                Seat2PasswordBox.Clear();
            }
            else
            {
                // Keep existing DPAPI secret; optionally import installer seed.
                CredentialStore.ImportPlaintextSeedIfPresent();
            }

            return Task.FromResult(true);
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"保存配置失败：{ex.Message}（请用管理员重跑 Install-Service.ps1 以修复权限）";
            return Task.FromResult(false);
        }
    }

    private void EnsureDisplayModeCombo()
    {
        if (DisplayModeCombo.Items.Count > 0)
        {
            return;
        }

        DisplayModeCombo.Items.Add(new DisplayModeItem(SeatDisplayMode.GpuDirect, "GPU 直输模式（默认）"));
        DisplayModeCombo.Items.Add(new DisplayModeItem(SeatDisplayMode.Rdp, "RDP 模式（保留方案）"));
        DisplayModeCombo.DisplayMemberPath = nameof(DisplayModeItem.Label);
    }

    private void SelectDisplayMode(SeatDisplayMode mode)
    {
        EnsureDisplayModeCombo();
        DisplayModeCombo.SelectedItem = DisplayModeCombo.Items
            .OfType<DisplayModeItem>()
            .FirstOrDefault(x => x.Mode == mode)
            ?? DisplayModeCombo.Items.OfType<DisplayModeItem>().FirstOrDefault();
        UpdateDisplayModeUi();
    }

    private SeatDisplayMode GetSelectedDisplayMode()
    {
        if (DisplayModeCombo.SelectedItem is DisplayModeItem item)
        {
            return item.Mode;
        }

        return SeatDisplayMode.GpuDirect;
    }

    private void DisplayModeCombo_OnSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) =>
        UpdateDisplayModeUi();

    private void UpdateDisplayModeUi()
    {
        var mode = GetSelectedDisplayMode();
        var isRdp = mode == SeatDisplayMode.Rdp;
        Seat2PasswordPanel.Visibility = isRdp ? Visibility.Visible : Visibility.Collapsed;
        DisplayModeHint.Text = isRdp
            ? "RDP 模式：启用后用 localhost 全屏 RDP 把座位 2 桌面钉到副屏（需已登录 zwd + 密码）。"
            : "GPU 直输：经 DisplayBind 绑定物理输出。阶段2仅控制面（IOCTL）；Present 未实现前启用会提示「显示未绑定」，键鼠隔离仍可用。";
    }

    private void ApplyStatus(ServiceStatus? status)
    {
        if (status is null)
        {
            StatusText.Text = "状态：未知";
            return;
        }

        StatusText.Text =
            $"状态：{(status.Enabled ? "已启用" : "未启用")} | 驱动：{(status.DriverPresent ? status.DriverVersion : "未加载")} | {status.Message}";
    }

    private static async Task<IpcResponse> WithClientAsync(Func<PanelClient, Task<IpcResponse>> action)
    {
        using var client = new PanelClient();
        await client.ConnectAsync(4000);
        return await action(client);
    }

    private sealed class DisplayModeItem(SeatDisplayMode mode, string label)
    {
        public SeatDisplayMode Mode { get; } = mode;
        public string Label { get; } = label;
    }

    private sealed class DisplayItem
    {
        public DisplayItem(DisplayInfo info)
        {
            DeviceName = info.DeviceName;
            IsPrimary = info.IsPrimary;
            Label = $"{info.FriendlyName} ({info.DeviceName}) {info.Width}x{info.Height}" +
                    (info.IsPrimary ? " [主]" : "");
        }

        public string DeviceName { get; }
        public bool IsPrimary { get; }
        public string Label { get; }
    }

    private sealed class DeviceRow : INotifyPropertyChanged
    {
        private int _seatId = 1;
        private bool _isActive;

        public string InstanceId { get; set; } = "";
        public string FriendlyName { get; set; } = "";
        public DeviceKind Kind { get; set; }

        public string KindLabel => Kind switch
        {
            DeviceKind.Keyboard => "键盘",
            DeviceKind.Mouse => "鼠标",
            DeviceKind.AudioOut => "扬声器",
            DeviceKind.AudioIn => "麦克风",
            _ => "其他"
        };

        public bool IsActive
        {
            get => _isActive;
            set
            {
                if (_isActive == value) return;
                _isActive = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(RowBrush));
            }
        }

        // Frozen brush: same approach as panel_new (DataTrigger alone is often covered by cell chrome).
        private static readonly Brush ActiveBrush = CreateFrozen(0xFF, 0xD2, 0x7A);
        private static readonly Brush IdleBrush = Brushes.Transparent;

        public Brush RowBrush => IsActive ? ActiveBrush : IdleBrush;

        private static Brush CreateFrozen(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        public int SeatId
        {
            get => _seatId;
            set
            {
                if (_seatId == value) return;
                _seatId = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(Seat1Selected));
                OnPropertyChanged(nameof(Seat2Selected));
            }
        }

        public bool Seat1Selected
        {
            get => SeatId == 1;
            set
            {
                if (value) SeatId = 1;
            }
        }

        public bool Seat2Selected
        {
            get => SeatId == 2;
            set
            {
                if (value) SeatId = 2;
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
