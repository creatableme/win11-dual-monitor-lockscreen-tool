using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using DualLockScreen.Core;
using DualLockScreen.Ui;

namespace DualLockScreen;

public sealed class MainForm : Form
{
    private readonly CliOptions _options;
    private readonly ConfigContext _context;
    private readonly ApplyService _applyService;
    private readonly PathDisplay _paths;

    private IReadOnlyList<DisplayInfo> _displays = Array.Empty<DisplayInfo>();
    private DisplayInfo? _primary;
    private DisplayInfo? _secondary;
    private IReadOnlyList<DisplayInfo> _secondaryCandidates = Array.Empty<DisplayInfo>();

    // 每屏的「待应用」状态彼此独立：分别设置下主屏与副屏可以有不同原图，
    // 一屏成功、另一屏失败时也只重试未完成的一侧。
    private readonly ScreenSelection _primarySel = new();
    private readonly ScreenSelection _secondarySel = new();
    private SelectionMode _mode = SelectionMode.Same;

    // 启动时只读读到的「当前配置」；与待应用图片分开保存。
    private CurrentConfigSnapshot? _currentSnapshot;
    private Image? _currentPrimaryImage;
    private Image? _currentClockImage;
    private Image? _currentPasswordImage;
    private string? _currentPrimaryError;
    private string? _currentClockError;
    private string? _currentPasswordError;
    private int _configReadGeneration;
    private bool _startupReady;

    /// <summary>上一轮副屏返回 Cancelled：本轮已整体结束，主屏「未尝试」，不进入重试模式。</summary>
    private bool _lastPassCancelled;

#if TEST_INJECTION
    // 仅验证用：一轮部分成功后自动只给未完成的一侧改选一次，模拟用户点该屏「换图」。
    private bool _reselectAfterPass;
    private bool _testReselectDone;
#endif

    // 启动首次读回时，若主屏与副屏本来就是两张不同图，自动落在「分别设置」；
    // 用户之后手动切换模式就不再自动改，避免和用户意图打架。
    private bool _allowStartupModeDetect = true;

    private readonly ScreenPreview _primaryPreview = new();
    private readonly ScreenPreview _secondaryPreview = new();
    private readonly ScreenPreview _secondaryPasswordPreview = new();
    private readonly Label _primaryState = new();
    private readonly Label _secondaryState = new();
    private readonly TextLink _primaryPick = new();
    private readonly TextLink _secondaryPick = new();
    private readonly ModeSwitch _modeSwitch = new();
    private readonly Label _secondaryHint = new();
    private readonly TableLayoutPanel _previewRow = new();
    private readonly TableLayoutPanel _primaryColumn = new();
    private readonly TableLayoutPanel _secondaryColumn = new();
    private readonly Label _primaryInfo = new();
    private readonly Label _secondaryInfo = new();
    private readonly Label _displaySummary = new();

    private readonly StatusDot _startupDot = new();
    private readonly Label _startupStatus = new();
    private readonly Label _startupDetail = new();
    private readonly Label _startupDetails = new();
    private string? _displayLoadError;

    private readonly DisclosureAction _diagnosticsToggle = new();
    private readonly TableLayoutPanel _diagnosticsCard = new();

    private readonly Label _imageName = new();
    private readonly Label _imageMeta = new();
    private readonly Label _configStatus = new();
    private readonly Label _fitHint = new();
    private readonly Label _outputPath = new();
    private readonly TableLayoutPanel _applyResults = new();
    private readonly Label _resultSecondary = new();
    private readonly Label _resultPrimary = new();
    private readonly RoundedButton _applyButton = new();
    private readonly TextAction _lockButton = new();
    private readonly ToolTip _toolTip = new();

    private readonly StatusDot _microDot = new();
    private readonly Label _microBadge = new();
    private readonly Label _microDetail = new();
    private readonly StatusDot _voidDot = new();
    private readonly Label _voidBadge = new();
    private readonly Label _voidDetail = new();
    private readonly Label _primaryApiBadge = new();
    private readonly RoundedButton _primaryProbeButton = new();
    private readonly RoundedButton _primarySettingsButton = new();

    private readonly Label _statusLabel = new();
    private readonly Label _modeLabel = new();
    private Panel? _scroll;
    private TableLayoutPanel? _content;
    private TableLayoutPanel? _footerHost;

    /// <summary>窗口校正的防抖计时器：动作停止后才动窗口，拖动过程中不触发。</summary>
    private readonly System.Windows.Forms.Timer _windowGuard = new() { Interval = 180 };
    private bool _adjustingWindow;
    private bool _wasMaximized;
    private bool _applying;
    private long _guardNotBefore;

    /// <summary>
    /// 跨屏 DPI 变化后要恢复的逻辑客户区尺寸（96 DPI 基准）。
    /// WinForms 缩放窗口时按「整窗 × 比例」处理，非客户区在不同 DPI 下并不等比，
    /// 200% → 100% 回程会得到 1123×564（原生 1136×599），内容被裁。
    /// 进入 OnDpiChanged 时客户区还是旧 DPI 的像素，这里记下逻辑尺寸，停稳后按新 DPI 还原。
    /// </summary>
    private Size _dpiRestoreClientDip = Size.Empty;
    private bool _dpiRestorePending;

    /// <summary>设计基准尺寸（96 DPI 下的逻辑像素）。AutoScaleMode.Dpi 会按实际 DPI 放大。</summary>
    private static readonly Size DesignClientSize = new(1120, 560);

    private enum SelectionMode
    {
        /// <summary>选一次图，主屏和副屏一起更新。</summary>
        Same,

        /// <summary>每屏各自选图，互不影响。</summary>
        Separate,
    }

    /// <summary>
    /// 单屏的一次选图。Path/Image 是待应用内容；Applied 与 NeedsRetry 记录本轮应用的分屏结果。
    /// Done 表示这一屏已经成功写入、退出待写清单：不再参与后续写入，但保留实际图片供预览。
    /// 两屏各持一份，避免「同图模式」下任何一侧的状态被另一侧覆盖。
    /// </summary>
    private sealed class ScreenSelection
    {
        public string? Path;
        public Image? Image;
        public Bitmap? Fitted;
        public bool HasPending;
        public bool Applied;
        public bool NeedsRetry;
        public bool Done;
        public string? LastAppliedPath;
        public int Attempts;

        /// <summary>本轮写入成功：退出待写清单，保留 Path/Image 作为实际预览。</summary>
        public void MarkDone()
        {
            HasPending = false;
            Applied = true;
            NeedsRetry = false;
            Done = true;
        }

        public void ClearPending()
        {
            Path = null;
            Image = null;
            Fitted = null;
            HasPending = false;
            Applied = false;
            NeedsRetry = false;
            Done = false;
            Attempts = 0;
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == SingleInstance.ActivateMessage)
        {
            RestoreAndActivate();
            return;
        }

        base.WndProc(ref m);
    }

    /// <summary>托盘再次打开时恢复已存在的窗口，不新建第二个界面。</summary>
    private void RestoreAndActivate()
    {
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        Show();
        Activate();
        BringToFront();
        SetForegroundWindow(Handle);
    }

    public MainForm(CliOptions options)
    {
        _options = options;
        _context = new ConfigContext(options.ConfigRoot, options.PrimaryStatePath);
        _applyService = CreateApplyService(options);
        _paths = new PathDisplay(options.DemoPaths, _context.RootOverride);

        Text = "双屏锁屏壁纸";
        Font = UiTheme.Body;
        BackColor = UiTheme.Background;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = DesignClientSize;
        MinimumSize = new Size(860, 520);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        DoubleBuffered = true;
        AllowDrop = true;

        BuildUi();

        _windowGuard.Tick += (_, _) =>
        {
            _windowGuard.Stop();
            if (IsWindowBusy())
            {
                ScheduleWindowGuard();
                return;
            }

            ApplySettledLayout();
        };

        DragEnter += OnDragEnter;
        DragDrop += OnDragDrop;
        FormClosed += (_, _) => DisposeImages();
    }

    /// <summary>
    /// 正式运行一律使用真实提权链路。只有「临时配置 + 显式 --test-elevation」才注入模拟替身，
    /// 用于验收拒绝 UAC、回滚异常、副屏首次失败等分支；生产模式不受这些开关影响。
    /// </summary>
    private ApplyService CreateApplyService(CliOptions options)
    {
#if TEST_INJECTION
        if (_context.IsTemporary && !string.IsNullOrWhiteSpace(options.ElevationTestMode))
        {
            return options.ElevationTestMode switch
            {
                "cancel-rollback-fail" => new ApplyService(
                    _context, new CancelWithRollbackFailureRunner(_context.MicrozelloConfigPath), _ => true),
                "fail-once" => new ApplyService(_context, new FailOnceElevationRunner(_context), _ => true),
                _ => new ApplyService(_context, new CancelElevationRunner(), _ => true),
            };
        }
#endif

        return new ApplyService(_context);
    }

    /// <summary>
    /// 申请一次延迟校正。防抖：拖动过程中不执行，等动作停下来再说。
    /// <paramref name="delayMs"/> 用于跨屏缩放：WinForms 的 DPI 缩放要好几帧才落完，
    /// 在中间插进去改尺寸会被它的缩放二次覆盖（窗口曾因此缩到最小尺寸）。
    /// </summary>
    private void ScheduleWindowGuard(int delayMs = 0)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        if (delayMs > 0)
        {
            _guardNotBefore = Environment.TickCount64 + delayMs;
        }

        _windowGuard.Stop();
        _windowGuard.Start();
    }

    /// <summary>窗口是否正处于「用户还在拖」或「跨屏缩放还没落完」的状态。</summary>
    private bool IsWindowBusy()
    {
        if ((Control.MouseButtons & MouseButtons.Left) != 0)
        {
            return true;
        }

        return Environment.TickCount64 < _guardNotBefore;
    }

    /// <summary>
    /// 把一次「停稳布局」排到当前消息之后。最大化和初次显示都是单次状态变化，
    /// 直接用一次延迟消息就够了，不必等窗口防抖计时器，也不会变成每次 Resize 都重排。
    /// </summary>
    private void QueueSettledLayout()
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        BeginInvoke(new Action(() =>
        {
            if (!IsDisposed && IsHandleCreated)
            {
                ApplySettledLayout();
            }
        }));
    }

    /// <summary>
    /// 校正一次普通窗口：按所在屏幕的工作区收尺寸（不超过 96% × 94%），
    /// 再把窗口整体挪回屏内，保证下沿和底部状态栏完整可见。
    /// 最大化/最小化交给系统；内容区的纵向滚动不受影响，这里只动窗口本身。
    /// </summary>
    private void ClampIfSettled()
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        if (WindowState != FormWindowState.Normal)
        {
            // 最大化/最小化时不做客户区恢复；丢掉待恢复标记，避免还原后套用跨屏前的旧尺寸。
            _dpiRestorePending = false;
            return;
        }

        if (IsWindowBusy())
        {
            ScheduleWindowGuard();
            return;
        }

        // 缩放过程中控件尺寸会出现一帧的中间值，这时算出来的目标尺寸是假的，等下一拍。
        if (Width < MinimumSize.Width || Height < MinimumSize.Height)
        {
            ScheduleWindowGuard();
            return;
        }

        Rectangle workArea = (Screen.FromControl(this) ?? Screen.PrimaryScreen)!.WorkingArea;

        // 收尺寸会让滚动容器把焦点控件滚进视野，看起来像内容被顶走；这里记下原位置，布局后还回去。
        Point scroll = _scroll is null
            ? Point.Empty
            : new Point(-_scroll.AutoScrollPosition.X, -_scroll.AutoScrollPosition.Y);

        _adjustingWindow = true;
        try
        {
            Size target = Size;

            // 跨屏缩放后把客户区恢复成跨屏前的逻辑尺寸：WinForms 按整窗等比缩放，
            // 非客户区不随比例走，200% → 100% 会少 13×35 像素，右侧状态和底部按钮因此被裁。
            if (_dpiRestorePending && _dpiRestoreClientDip.Width > 0 && _dpiRestoreClientDip.Height > 0)
            {
                _dpiRestorePending = false;

                int ncWidth = Math.Max(0, Width - ClientSize.Width);
                int ncHeight = Math.Max(0, Height - ClientSize.Height);
                Size wanted = ScaleDip(_dpiRestoreClientDip, DeviceDpi);
                int clientWidth = Math.Clamp(wanted.Width, 1, Math.Max(1, workArea.Width - ncWidth));
                int clientHeight = Math.Clamp(wanted.Height, 1, Math.Max(1, workArea.Height - ncHeight));
                target = new Size(clientWidth + ncWidth, clientHeight + ncHeight);
                _dpiRestoreClientDip = Size.Empty;
            }

            // 再叠加「不超过工作区 96% × 94%」的常规上限。
            target = new Size(
                Math.Min(target.Width, (int)(workArea.Width * 0.96)),
                Math.Min(target.Height, (int)(workArea.Height * 0.94)));

            bool resized = target != Size;
            if (resized)
            {
                Size = target;
            }

            int x = Math.Max(workArea.Left, Math.Min(Left, workArea.Right - Width));
            int y = Math.Max(workArea.Top, Math.Min(Top, workArea.Bottom - Height));
            if (x != Left || y != Top)
            {
                Location = new Point(x, y);
            }

            if (resized && _scroll is not null)
            {
                BeginInvoke(new Action(() =>
                {
                    if (_scroll is not null && !_scroll.IsDisposed)
                    {
                        _scroll.AutoScrollPosition = scroll;
                    }
                }));
            }
        }
        finally
        {
            _adjustingWindow = false;
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        // 进入回调时客户区还是旧 DPI 的像素值（DeviceDpi 已切成新值），按旧 DPI 换算成逻辑尺寸。
        // 连续跨屏时保留第一次记下的基准，避免来回拖动把尺寸越缩越小。
        if (!_dpiRestorePending && ClientSize.Width > 0 && ClientSize.Height > 0)
        {
            _dpiRestoreClientDip = new Size(
                (int)Math.Round(ClientSize.Width * 96.0 / e.DeviceDpiOld),
                (int)Math.Round(ClientSize.Height * 96.0 / e.DeviceDpiOld));
        }

        _dpiRestorePending = true;

        // 缩放前先静默：这段时间里不要再改预览高度，否则每次排版都会被缩放打断重来。
        _guardNotBefore = Environment.TickCount64 + 400;

        // 这里刻意不对整棵控件树 SuspendLayout：嵌套 TableLayoutPanel 里的 AutoSize 标签
        // 会因此跳过一次重算，DPI 缩小后尺寸只剩一半（「主屏」「待应用」文字被裁）。
        // 实测不挂起时 base.OnDpiChanged 本身仍只需 ~25ms，性能不受影响。
        SuspendLayout();
        bool autoScroll = _scroll?.AutoScroll ?? false;
        if (_scroll is not null)
        {
            // 自动滚动容器在缩放期间会反复重算滚动范围，实测占了缩放耗时的大头。
            _scroll.AutoScroll = false;
        }

        try
        {
            base.OnDpiChanged(e);
        }
        finally
        {
            if (_scroll is not null)
            {
                _scroll.AutoScroll = autoScroll;
            }

            ResumeLayout(false);
        }

        // 跨屏后 WinForms 会按新 DPI 放大窗口，且缩放要几帧才落完：
        // 等它彻底结束再校正一次。
        ScheduleWindowGuard(delayMs: 400);
    }

    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);

        // 拖动或拉伸结束（WM_EXITSIZEMOVE）：松手了，稍等一拍再复核。
        ScheduleWindowGuard(delayMs: 120);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);

        if (_adjustingWindow)
        {
            return;
        }

        if (WindowState == FormWindowState.Maximized)
        {
            if (!_wasMaximized)
            {
                _wasMaximized = true;
                // 最大化只发生一次 Resize，必须在这里排一次预览排版；
                // 交给防抖计时器要等 180ms，画面会先停在基准高度再跳一下。
                QueueSettledLayout();
            }

            return;
        }

        if (WindowState != FormWindowState.Normal)
        {
            return;
        }

        // 任何普通窗口的尺寸变化都排一次停稳布局：用户拖边、最大化还原、
        // 以及程序化改尺寸（测试/截图）都要重新按列宽计算预览高度。
        // 计时器在拖动期间会反复重置，松手后才真正执行。
        _wasMaximized = false;
        ScheduleWindowGuard();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams parameters = base.CreateParams;
            // 整窗合成：缩放 / 最大化时不会把中间布局直接画到屏幕上（分块、错位）。
            parameters.ExStyle |= 0x02000000; // WS_EX_COMPOSITED
            return parameters;
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);

        // WinForms 在非 96 DPI 首次创建窗口时，客户区会比设计尺寸略小（实测 200% 下少 20×64），
        // 窗口偏小会让预览底部「换图」行贴边、回程后更明显。这里先把客户区拉回设计尺寸，
        // 后面的跨屏恢复才有正确基准。100% 下本来就是设计尺寸，不会产生变化。
        ClientSize = ScaleDip(DesignClientSize, DeviceDpi);
    }

    /// <summary>把 96 DPI 基准的逻辑尺寸换算成当前 DPI 的像素尺寸。</summary>
    private static Size ScaleDip(Size dip, int dpi)
    {
        return new Size(
            (int)Math.Round(dip.Width * dpi / 96.0),
            (int)Math.Round(dip.Height * dpi / 96.0));
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        // 首次显示时窗口已按当前 DPI 缩放，可能超出工作区：先直接校正。
        ClampIfSettled();
        RefreshDisplays();
        UpdateComponentStatus();
        RunStartupCheck();

        ApplyStartupImagePreset();

        // 首次显示没有 Resize 可用：这里主动排一次，让预览从基准高度撑到窗口高度；
        // 再补一拍，等窗口最终落位、滚动条出现后复核。
        ApplySettledLayout();
        BeginInvoke(new Action(ApplySettledLayout));

        if (!string.IsNullOrWhiteSpace(_options.ScreenshotPath))
        {
            var timer = new System.Windows.Forms.Timer { Interval = _options.ScreenshotDelayMs };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                try
                {
                    CaptureTo(_options.ScreenshotPath!);
                }
                finally
                {
                    Close();
                }
            };
            timer.Start();
        }

        if (!string.IsNullOrWhiteSpace(_options.DiagnosticsScreenshotPath))
        {
            var timer = new System.Windows.Forms.Timer { Interval = Math.Max(700, _options.ScreenshotDelayMs) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                timer.Dispose();
                try
                {
                    SetDiagnosticsExpanded(true);
                    ApplySettledLayout();
                    _content?.PerformLayout();
                    _diagnosticsCard.PerformLayout();

                    string path = Path.GetFullPath(_options.DiagnosticsScreenshotPath!);
                    string? directory = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(directory))
                    {
                        Directory.CreateDirectory(directory);
                    }

                    using var bitmap = new Bitmap(
                        Math.Max(1, _diagnosticsCard.Width),
                        Math.Max(1, _diagnosticsCard.Height));
                    _diagnosticsCard.DrawToBitmap(
                        bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                    bitmap.Save(path, ImageFormat.Png);
                }
                finally
                {
                    Close();
                }
            };
            timer.Start();
        }
    }

    /// <summary>
    /// 启动时的选图预设。生产模式只认 --image；临时配置下还可以直接指定模式与 A/B 两张图，
    /// 方便自动化验收不经过文件对话框就把界面摆到目标状态。这里只是「待应用」，不写任何配置。
    /// </summary>
    private void ApplyStartupImagePreset()
    {
        bool temporary = _context.IsTemporary;
#if TEST_INJECTION
        if (temporary && _options.TestModeSeparate)
        {
            _mode = SelectionMode.Separate;
            _modeSwitch.SelectedIndex = 1;
        }
#endif

        if (temporary)
        {
            bool loaded = false;
#if TEST_INJECTION
            if (!string.IsNullOrWhiteSpace(_options.TestPrimaryImagePath))
            {
                LoadImageFor(primary: true, _options.TestPrimaryImagePath!);
                loaded = true;
            }
            if (!string.IsNullOrWhiteSpace(_options.TestSecondaryImagePath))
            {
                LoadImageFor(primary: false, _options.TestSecondaryImagePath!);
                loaded = true;
            }
#endif
            if (!loaded && !string.IsNullOrWhiteSpace(_options.ImagePath))
            {
                LoadImage(_options.ImagePath!);
                loaded = true;
            }
            if (!loaded)
            {
                _ = RestoreCurrentConfigAsync();
            }
            return;
        }

        if (!string.IsNullOrWhiteSpace(_options.ImagePath))
        {
            LoadImage(_options.ImagePath!);
        }
        else
        {
            _ = RestoreCurrentConfigAsync();
        }
    }

    // ---------------------------------------------------------------- 界面构建

    private void BuildUi()
    {
        _scroll = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BackColor = UiTheme.Background,
        };

        _content = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            BackColor = UiTheme.Background,
            Margin = new Padding(0),
            Padding = new Padding(26, 16, 26, 14),
        };
        _content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++)
        {
            _content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        _content.Controls.Add(BuildHeader(), 0, 0);
        _content.Controls.Add(BuildPreviewRow(), 0, 1);
        _content.Controls.Add(BuildDiagnosticsCard(), 0, 2);

        _scroll.Controls.Add(_content);

        // 底部操作条固定在窗口下沿：预览区再矮也不会把「应用」挤出视口。
        _footerHost = BuildFooterHost();

        Controls.Add(_scroll);
        Controls.Add(_footerHost);

        if (_options.ExpandDiagnostics)
        {
            SetDiagnosticsExpanded(true);
        }
    }

    /// <summary>
    /// 停稳后一次性做完「窗口落位 + 预览高度同步」。
    /// 只由状态变化（最大化 / 还原 / 拖边结束 / 跨屏缩放 / 初次显示）触发。
    /// </summary>
    private void ApplySettledLayout()
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        ClampIfSettled();
        SyncPreviewHeightCore();
        UpdateWrapWidths();
    }

    /// <summary>
    /// 两张预览是界面主体：列宽按各自屏幕比例分配、高度相同，预览正好铺满单元格。
    /// 窗口变窄时整体缩小，不被裁切。
    /// </summary>
    private void SyncPreviewHeightCore()
    {
        double scale = DeviceDpi / 96.0;
        double a1 = AspectOf(_primary);
        double a2 = AspectOf(_secondary);

        int gap = Math.Max(12, (int)Math.Round(20 * scale));
        int available = _previewRow.Width;
        if (available < 200)
        {
            available = (_scroll?.ClientSize.Width ?? ClientSize.Width)
                - (_content?.Padding.Horizontal ?? 0);
        }
        available = Math.Max(320, available - gap);

        int height = (int)Math.Round(available / (a1 + a2));
        height = Math.Clamp(height, (int)Math.Round(140 * scale), (int)Math.Round(560 * scale));

        float percent1 = (float)Math.Round(a1 / (a1 + a2) * 100.0, 2);
        percent1 = Math.Clamp(percent1, 20f, 80f);
        if (Math.Abs(_previewRow.ColumnStyles[0].Width - percent1) > 0.1f)
        {
            _previewRow.ColumnStyles[0] = new ColumnStyle(SizeType.Percent, percent1);
            _previewRow.ColumnStyles[1] = new ColumnStyle(SizeType.Absolute, gap);
            _previewRow.ColumnStyles[2] = new ColumnStyle(SizeType.Percent, 100f - percent1);
        }

        if (_primaryPreview.Height != height)
        {
            _primaryPreview.Height = height;
        }
        if (_secondaryPreview.Height != height)
        {
            _secondaryPreview.Height = height;
        }
    }

    private static double AspectOf(DisplayInfo? display)
    {
        if (display is null || display.Height <= 0)
        {
            return 16.0 / 9.0;
        }
        return Math.Clamp((double)display.Width / display.Height, 1.0, 3.0);
    }

    /// <summary>按窗口宽度更新自动换行标签的上限，避免长路径撑出内容区。</summary>
    private void UpdateWrapWidths()
    {
        if (IsDisposed)
        {
            return;
        }

        double scale = DeviceDpi / 96.0;
        int contentWidth = Math.Max(
            (int)Math.Round(320 * scale),
            ClientSize.Width - (int)Math.Round(52 * scale));
        _startupDetail.MaximumSize = new Size(contentWidth, 0);
        _startupDetails.MaximumSize = new Size(contentWidth, 0);
        _configStatus.MaximumSize = new Size(contentWidth, 0);
        _fitHint.MaximumSize = new Size(contentWidth, 0);
        _secondaryHint.MaximumSize = new Size(
            Math.Max(180, contentWidth / 2 - (int)Math.Round(24 * scale)), 0);
    }

    private Control BuildHeader()
    {
        var head = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 2,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = UiTheme.Background,
            Margin = new Padding(0, 0, 0, 14),
        };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        head.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var line = new TableLayoutPanel
        {
            ColumnCount = 3,
            RowCount = 1,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = UiTheme.Background,
            Margin = new Padding(0),
        };
        line.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        line.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        line.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        line.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // 两段式模式切换取代原来的静态标签：同一个位置、同样的字号，视觉不重排。
        _modeSwitch.Size = new Size(160, 28);
        _modeSwitch.Margin = new Padding(0, 0, 12, 0);
        _modeSwitch.SelectedIndexChanged += OnModeSwitchChanged;
        _toolTip.SetToolTip(_modeSwitch,
            "两屏同图：选一次图，两块屏幕一起更新。分别设置：每屏各自选图、各自写入。\n" +
            "Tab 到这里后用左右键选择、Enter 或空格切换；切换模式不会写入任何配置。");

        var status = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            BackColor = UiTheme.Background,
            Margin = new Padding(0),
        };

        _startupDot.Size = new Size(8, 8);
        _startupDot.Margin = new Padding(0, 7, 6, 0);
        _startupDot.Tone = StatusTone.Idle;

        _startupStatus.AutoSize = true;
        _startupStatus.Font = UiTheme.Body;
        _startupStatus.ForeColor = UiTheme.Muted;
        _startupStatus.Text = "正在检查…";
        _startupStatus.Margin = new Padding(0, 3, 0, 0);

        status.Controls.Add(_startupStatus);
        status.Controls.Add(_startupDot);

        line.Controls.Add(_modeSwitch, 0, 0);
        line.Controls.Add(new Panel { BackColor = UiTheme.Background, Margin = new Padding(0), Height = 1 }, 1, 0);
        line.Controls.Add(status, 2, 0);

        _startupDetail.AutoSize = true;
        _startupDetail.Font = UiTheme.Small;
        _startupDetail.ForeColor = UiTheme.Warning;
        _startupDetail.Text = "正在只读检查双屏与组件…";
        _startupDetail.Margin = new Padding(0, 4, 0, 0);

        head.Controls.Add(line, 0, 0);
        head.Controls.Add(_startupDetail, 0, 1);
        return head;
    }

    private Control BuildPreviewRow()
    {
        _previewRow.ColumnCount = 3;
        _previewRow.RowCount = 1;
        _previewRow.Dock = DockStyle.Top;
        _previewRow.AutoSize = true;
        _previewRow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _previewRow.BackColor = UiTheme.Background;
        _previewRow.Margin = new Padding(0);
        _previewRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _previewRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 20));
        _previewRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _previewRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _previewRow.Controls.Add(BuildMonitorColumn(isPrimary: true), 0, 0);
        _previewRow.Controls.Add(new Panel { BackColor = UiTheme.Background, Margin = new Padding(0) }, 1, 0);
        _previewRow.Controls.Add(BuildMonitorColumn(isPrimary: false), 2, 0);
        return _previewRow;
    }

    private Control BuildMonitorColumn(bool isPrimary)
    {
        TableLayoutPanel column = isPrimary ? _primaryColumn : _secondaryColumn;
        column.ColumnCount = 1;
        column.RowCount = isPrimary ? 3 : 4;
        column.Dock = DockStyle.Top;
        column.AutoSize = true;
        column.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        column.BackColor = UiTheme.Background;
        column.Margin = new Padding(0);
        column.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < column.RowCount; i++)
        {
            column.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        var caption = new Label
        {
            Text = isPrimary ? "主屏" : "副屏",
            Font = UiTheme.Caption,
            ForeColor = UiTheme.Text,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 6),
        };

        ScreenPreview preview = isPrimary ? _primaryPreview : _secondaryPreview;
        preview.Height = 220;
        preview.Dock = DockStyle.Top;
        preview.Margin = new Padding(0);
        preview.EmptyText = isPrimary ? "未读到主屏锁屏图" : "未读到时钟阶段图片";
        preview.MissingText = isPrimary ? "未检测到显示器" : "未检测到副屏";

        var stateRow = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = UiTheme.Background,
            Margin = new Padding(0, 6, 0, 0),
        };
        stateRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        stateRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        stateRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        Label state = isPrimary ? _primaryState : _secondaryState;
        state.AutoSize = true;
        state.Font = UiTheme.Body;
        state.ForeColor = UiTheme.Subtle;
        state.Text = "正在读取…";
        state.Margin = new Padding(0, 0, 8, 0);

        TextLink pick = isPrimary ? _primaryPick : _secondaryPick;
        pick.Text = "换图";
        pick.Size = new Size(48, 28);
        pick.Anchor = AnchorStyles.Right;
        pick.Margin = new Padding(0);
        pick.AccessibleName = isPrimary ? "为主屏换图" : "为副屏换图";
        pick.Click += (_, _) => PickImageFor(isPrimary);
        _toolTip.SetToolTip(pick,
            "Tab 可聚焦，Enter 或空格触发。两屏同图时选一次图两块屏幕一起更新；" +
            "分别设置时只更换当前这一屏。");

        stateRow.Controls.Add(state, 0, 0);
        stateRow.Controls.Add(pick, 1, 0);

        column.Controls.Add(caption, 0, 0);
        column.Controls.Add(preview, 0, 1);
        column.Controls.Add(stateRow, 0, 2);

        if (!isPrimary)
        {
            _secondaryHint.AutoSize = true;
            _secondaryHint.Font = UiTheme.Small;
            _secondaryHint.ForeColor = UiTheme.Warning;
            _secondaryHint.Visible = false;
            _secondaryHint.MaximumSize = new Size(420, 0);
            _secondaryHint.Margin = new Padding(0, 4, 0, 0);
            column.Controls.Add(_secondaryHint, 0, 3);
        }

        return column;
    }

    private TableLayoutPanel BuildFooterHost()
    {
        var host = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            ColumnCount = 1,
            RowCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = UiTheme.Background,
            Margin = new Padding(0),
            Padding = new Padding(26, 0, 26, 0),
        };
        host.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        host.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        host.RowStyles.Add(new RowStyle(SizeType.Absolute, 1));
        host.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));

        _statusLabel.Dock = DockStyle.Fill;
        _statusLabel.AutoSize = false;
        _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
        _statusLabel.Font = UiTheme.Small;
        _statusLabel.ForeColor = UiTheme.Muted;
        _statusLabel.AutoEllipsis = true;
        _statusLabel.Margin = new Padding(0, 0, 0, 4);
        _statusLabel.Text = string.Empty;

        var divider = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Divider,
            Margin = new Padding(0),
            Height = 1,
        };

        host.Controls.Add(_statusLabel, 0, 0);
        host.Controls.Add(divider, 0, 1);
        host.Controls.Add(BuildFooterRow(), 0, 2);
        return host;
    }

    private Control BuildFooterRow()
    {
        var row = new TableLayoutPanel
        {
            ColumnCount = 3,
            RowCount = 1,
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Background,
            Margin = new Padding(0),
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _diagnosticsToggle.Text = "诊断详情";
        _diagnosticsToggle.Size = new Size(96, 38);
        _diagnosticsToggle.Anchor = AnchorStyles.Left;
        _diagnosticsToggle.Margin = new Padding(0);
        _diagnosticsToggle.Click += (_, _) => SetDiagnosticsExpanded(!_diagnosticsCard.Visible);

        var actions = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            BackColor = UiTheme.Background,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0),
        };

        _lockButton.Text = "锁屏测试";
        _lockButton.Size = new Size(92, 38);
        _lockButton.Margin = new Padding(0, 0, 18, 0);
        _lockButton.Click += (_, _) => RunLockScreenTest();

        // 主界面唯一实心按钮：应用。
        _applyButton.Text = "应用";
        _applyButton.Filled = true;
        _applyButton.Size = new Size(96, 38);
        _applyButton.Enabled = false;
        _applyButton.Margin = new Padding(0);
        _applyButton.Click += (_, _) => OnApplyButtonClicked();

        actions.Controls.Add(_lockButton);
        actions.Controls.Add(_applyButton);

        row.Controls.Add(_diagnosticsToggle, 0, 0);
        row.Controls.Add(new Panel { BackColor = UiTheme.Background, Margin = new Padding(0) }, 1, 0);
        row.Controls.Add(actions, 2, 0);
        return row;
    }

    private void SetDiagnosticsExpanded(bool expanded)
    {
        if (IsDisposed)
        {
            return;
        }

        _diagnosticsCard.Visible = expanded;
        _diagnosticsToggle.Expanded = expanded;
        QueueSettledLayout();

        if (expanded && _scroll is not null && IsHandleCreated)
        {
            BeginInvoke(new Action(() =>
            {
                if (!IsDisposed && _diagnosticsCard.Visible)
                {
                    _scroll.ScrollControlIntoView(_diagnosticsCard);
                }
            }));
        }
    }

    private Control BuildDiagnosticsCard()
    {
        _diagnosticsCard.ColumnCount = 1;
        _diagnosticsCard.RowCount = 0;
        _diagnosticsCard.Dock = DockStyle.Top;
        _diagnosticsCard.AutoSize = true;
        _diagnosticsCard.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _diagnosticsCard.BackColor = UiTheme.Background;
        _diagnosticsCard.Margin = new Padding(0);
        _diagnosticsCard.Padding = new Padding(0, 6, 0, 2);
        _diagnosticsCard.Visible = false;

        _startupDetails.AutoSize = true;
        _startupDetails.Font = UiTheme.Small;
        _startupDetails.ForeColor = UiTheme.Muted;
        _startupDetails.Text = "启动预检：正在读取…";
        _startupDetails.Margin = new Padding(0, 0, 0, 2);

        _applyResults.ColumnCount = 1;
        _applyResults.RowCount = 3;
        _applyResults.Dock = DockStyle.Top;
        _applyResults.AutoSize = true;
        _applyResults.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _applyResults.BackColor = UiTheme.Background;
        _applyResults.Margin = new Padding(0, 8, 0, 0);
        _applyResults.Visible = false;
        _applyResults.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++)
        {
            _applyResults.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        var applyTitle = new Label
        {
            Text = "上次应用结果",
            AutoSize = true,
            Font = UiTheme.Section,
            ForeColor = UiTheme.Muted,
            Margin = new Padding(0, 0, 0, 2),
        };

        _resultSecondary.AutoSize = true;
        _resultSecondary.Font = UiTheme.Small;
        _resultSecondary.ForeColor = UiTheme.Muted;
        _resultSecondary.Text = "副屏：—";
        _resultSecondary.Margin = new Padding(0, 0, 0, 2);

        _resultPrimary.AutoSize = true;
        _resultPrimary.Font = UiTheme.Small;
        _resultPrimary.ForeColor = UiTheme.Muted;
        _resultPrimary.Text = "主屏：—";
        _resultPrimary.Margin = new Padding(0);

        _applyResults.Controls.Add(applyTitle, 0, 0);
        _applyResults.Controls.Add(_resultSecondary, 0, 1);
        _applyResults.Controls.Add(_resultPrimary, 0, 2);

        _displaySummary.AutoSize = true;
        _displaySummary.Font = UiTheme.Small;
        _displaySummary.ForeColor = UiTheme.Muted;
        _displaySummary.Text = "检测显示器…";
        _displaySummary.Margin = new Padding(0, 0, 0, 3);

        _primaryInfo.AutoSize = true;
        _primaryInfo.Font = UiTheme.Small;
        _primaryInfo.ForeColor = UiTheme.Muted;
        _primaryInfo.Text = "检测中…";
        _primaryInfo.Margin = new Padding(0, 0, 0, 2);

        _secondaryInfo.AutoSize = true;
        _secondaryInfo.Font = UiTheme.Small;
        _secondaryInfo.ForeColor = UiTheme.Muted;
        _secondaryInfo.Text = "检测中…";
        _secondaryInfo.Margin = new Padding(0, 0, 0, 2);

        _configStatus.AutoSize = true;
        _configStatus.Font = UiTheme.Small;
        _configStatus.ForeColor = UiTheme.Muted;
        _configStatus.Text = "当前配置：启动时只读读取…";
        _configStatus.Margin = new Padding(0, 4, 0, 2);

        _imageName.AutoSize = true;
        _imageName.Font = UiTheme.BodyStrong;
        _imageName.ForeColor = UiTheme.Text;
        _imageName.Text = "当前壁纸（只读）";
        _imageName.Margin = new Padding(0, 4, 0, 2);

        _imageMeta.AutoSize = true;
        _imageMeta.Font = UiTheme.Small;
        _imageMeta.ForeColor = UiTheme.Muted;
        _imageMeta.Text = "启动时只读读取；选择新图片后才写入";
        _imageMeta.Margin = new Padding(0, 0, 0, 2);

        _outputPath.AutoSize = true;
        _outputPath.Font = UiTheme.Small;
        _outputPath.ForeColor = UiTheme.Muted;
        _outputPath.Text = "副屏裁切输出：—";
        _outputPath.Margin = new Padding(0, 4, 0, 2);

        _fitHint.AutoSize = true;
        _fitHint.Font = UiTheme.Small;
        _fitHint.ForeColor = UiTheme.Idle;
        _fitHint.Text = "裁切算法：等比放大到刚好覆盖副屏，再居中裁掉溢出部分。";
        _fitHint.Margin = new Padding(0, 0, 0, 2);

        _modeLabel.AutoSize = true;
        _modeLabel.Font = UiTheme.Small;
        _modeLabel.ForeColor = UiTheme.Muted;
        _modeLabel.Margin = new Padding(0, 4, 0, 0);

        AddDiagnosticsRow(_startupDetails);
        AddDiagnosticsRow(_applyResults);
        AddDiagnosticsSection("组件");
        AddDiagnosticsRow(BuildComponentRow(_microDot, MicrozelloConfig.ComponentName, _microBadge, _microDetail,
            "刚锁屏的时钟画面：该程序用原图自己居中裁切并铺满副屏。"));
        AddDiagnosticsRow(BuildComponentRow(_voidDot, VoidVolkerConfig.ComponentName, _voidBadge, _voidDetail,
            "呼出密码框后的画面：该程序用裁切成副屏比例的副本，避免等比缩放黑边。"));
        AddDiagnosticsSection("主屏");
        AddDiagnosticsRow(BuildPrimaryApiBlock());
        AddDiagnosticsSection("显示器与裁切");
        AddDiagnosticsRow(_displaySummary);
        AddDiagnosticsRow(_primaryInfo);
        AddDiagnosticsRow(_secondaryInfo);
        AddDiagnosticsRow(_configStatus);
        AddDiagnosticsRow(_imageName);
        AddDiagnosticsRow(_imageMeta);
        AddDiagnosticsRow(_outputPath);
        AddDiagnosticsRow(_fitHint);
        AddDiagnosticsRow(_modeLabel);
        AddDiagnosticsSection("密码框阶段");
        AddDiagnosticsRow(BuildPasswordStageBlock());
        AddDiagnosticsRow(BuildDiagnosticsActions());
        return _diagnosticsCard;
    }

    private void AddDiagnosticsRow(Control control)
    {
        int row = _diagnosticsCard.RowStyles.Count;
        _diagnosticsCard.RowCount = row + 1;
        _diagnosticsCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        control.Dock = DockStyle.Top;
        _diagnosticsCard.Controls.Add(control, 0, row);
    }

    private void AddDiagnosticsSection(string title)
    {
        AddDiagnosticsRow(new Label
        {
            Text = title,
            AutoSize = true,
            Font = UiTheme.Section,
            ForeColor = UiTheme.Muted,
            Margin = new Padding(0, 12, 0, 2),
        });
    }

    private Control BuildPrimaryApiBlock()
    {
        var block = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 2,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = UiTheme.Background,
            Margin = new Padding(0, 2, 0, 0),
        };
        block.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        block.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        block.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var primaryDetail = new Label();
        TableLayoutPanel primaryRow = BuildComponentRow(new StatusDot(), "主屏锁屏图（Windows 原生）", _primaryApiBadge, primaryDetail,
            "主屏由 Windows 锁屏界面绘制，应用时由本工具自动设置为同一张原图。");
        _primaryApiBadge.Text = "未验证";
        _primaryApiBadge.ForeColor = UiTheme.Idle;
        primaryDetail.Text = "应用时只对本次改动的屏幕写入；未改动的一侧保持当前（LockScreen API）";

        var actions = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            BackColor = UiTheme.Background,
            Margin = new Padding(20, 4, 0, 0),
            WrapContents = false,
        };

        _primaryProbeButton.Text = "验证主屏接口";
        _primaryProbeButton.Width = 124;
        _primaryProbeButton.Height = 30;
        _primaryProbeButton.Filled = false;
        _primaryProbeButton.Margin = new Padding(0, 0, 8, 0);
        _primaryProbeButton.Click += OnPrimaryProbeClicked;

        _primarySettingsButton.Text = "打开 Windows 锁屏设置";
        _primarySettingsButton.Width = 168;
        _primarySettingsButton.Height = 30;
        _primarySettingsButton.Filled = false;
        _primarySettingsButton.Margin = new Padding(0, 0, 8, 0);
        _primarySettingsButton.Click += (_, _) =>
        {
            if (PrimaryLockScreen.OpenWindowsLockScreenSettings())
            {
                SetStatus("已打开「设置 → 个性化 → 锁屏界面」，请为主屏选择同一张原图。", StatusTone.Warning);
            }
            else
            {
                SetStatus("无法打开系统设置，请手动打开「设置 → 个性化 → 锁屏界面」。", StatusTone.Warning);
            }
        };

        actions.Controls.Add(_primaryProbeButton);
        actions.Controls.Add(_primarySettingsButton);

        block.Controls.Add(primaryRow, 0, 0);
        block.Controls.Add(actions, 0, 1);
        return block;
    }

    private Control BuildPasswordStageBlock()
    {
        var block = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 1,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = UiTheme.Background,
            Margin = new Padding(0, 2, 0, 0),
        };
        block.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        block.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _secondaryPasswordPreview.Size = new Size(264, 165);
        _secondaryPasswordPreview.Margin = new Padding(0, 0, 12, 0);
        _secondaryPasswordPreview.EmptyText = "未读到密码框阶段图片";
        _secondaryPasswordPreview.MissingText = "未检测到副屏";

        var flow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            BackColor = UiTheme.Background,
            Margin = new Padding(0),
            WrapContents = false,
        };

        var hint = new Label
        {
            Text = "仅在诊断里显示。主界面在时钟与密码框一致时只显示一张；不一致时会给出提示。",
            AutoSize = true,
            Font = UiTheme.Small,
            ForeColor = UiTheme.Muted,
            MaximumSize = new Size(420, 0),
            Margin = new Padding(0, 4, 0, 0),
        };

        flow.Controls.Add(_secondaryPasswordPreview);
        flow.Controls.Add(hint);
        block.Controls.Add(flow, 0, 0);
        return block;
    }

    private Control BuildDiagnosticsActions()
    {
        var flow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            BackColor = UiTheme.Background,
            Margin = new Padding(0, 8, 0, 0),
            WrapContents = false,
        };

        var check = new RoundedButton
        {
            Text = "重新检查环境",
            Width = 124,
            Height = 30,
            Filled = false,
            Margin = new Padding(0, 0, 8, 0),
        };
        check.Click += (_, _) =>
        {
            if (_applying)
            {
                SetStatus("正在应用或重试主屏，完成后再重新检查环境。", StatusTone.Warning);
                return;
            }

            RefreshDisplays();
            UpdateComponentStatus();
            RunStartupCheck();
            if (!_startupReady)
            {
                SetStatus(_startupDetail.Text, StatusTone.Warning);
            }
            else if (HasAnyPending())
            {
                SetStatus("已重新检查；待应用图片保持不变。");
            }
            else
            {
                _ = RestoreCurrentConfigAsync();
            }
        };

        flow.Controls.Add(check);
        return flow;
    }

    private static TableLayoutPanel BuildComponentRow(StatusDot dot, string title, Label badge, Label detail, string tooltip)
    {
        var row = new TableLayoutPanel
        {
            ColumnCount = 3,
            RowCount = 2,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = UiTheme.Background,
            Margin = new Padding(0, 2, 0, 2),
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 20));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        dot.Margin = new Padding(0, 5, 0, 0);
        dot.Anchor = AnchorStyles.Left | AnchorStyles.Top;

        var name = new Label
        {
            Text = title,
            AutoSize = true,
            Font = UiTheme.BodyStrong,
            ForeColor = UiTheme.Text,
            Margin = new Padding(0, 0, 6, 0),
        };

        badge.AutoSize = true;
        badge.Font = UiTheme.Small;
        badge.ForeColor = UiTheme.Idle;
        badge.Margin = new Padding(6, 3, 0, 0);

        detail.AutoSize = true;
        detail.Font = UiTheme.Small;
        detail.ForeColor = UiTheme.Muted;
        detail.Text = "检测中…";
        detail.Margin = new Padding(0, 2, 0, 0);

        var tip = new ToolTip();
        tip.SetToolTip(name, tooltip);
        tip.SetToolTip(detail, tooltip);

        row.Controls.Add(dot, 0, 0);
        row.Controls.Add(name, 1, 0);
        row.Controls.Add(badge, 2, 0);
        row.Controls.Add(detail, 1, 1);
        row.SetColumnSpan(detail, 2);
        return row;
    }

    // ---------------------------------------------------------------- 数据刷新

    private void RefreshDisplays()
    {
        _displayLoadError = null;
        try
        {
            _displays = DisplayLayout.Load();
        }
        catch (Exception ex)
        {
            _displays = Array.Empty<DisplayInfo>();
            _displayLoadError = ex.Message;
        }

        (_primary, _secondary, _secondaryCandidates) = DisplayLayout.Split(_displays);

        // 仅验证用：不拔屏，直接模拟“未检测到副屏”，用于启动预检文案验收。
        bool simulateNoSecondary = false;
#if TEST_INJECTION
        simulateNoSecondary = string.Equals(
            _options.TestStartup, "no-secondary", StringComparison.OrdinalIgnoreCase);
#endif
        if (simulateNoSecondary)
        {
            _secondary = null;
            _secondaryCandidates = Array.Empty<DisplayInfo>();
        }

        _primaryPreview.Display = _primary;
        _secondaryPreview.Display = _secondary;
        _secondaryPasswordPreview.Display = _secondary;

        _primaryInfo.Text = _displayLoadError is not null
            ? "无法确认显示器状态：" + _displayLoadError
            : _primary is null
                ? "未检测到显示器"
                : $"{_primary.Title} · {_primary.Summary}  ·  {_primary.ConfigKey}";

        if (_displayLoadError is not null)
        {
            _secondaryInfo.Text = "无法确认显示器状态：" + _displayLoadError;
        }
        else if (simulateNoSecondary)
        {
            _secondaryInfo.Text = "测试模式：模拟未检测到副屏";
        }
        else if (_secondary is null)
        {
            _secondaryInfo.Text = "未检测到副屏，请在「设置 → 系统 → 显示」选择「扩展这些显示器」";
        }
        else if (_secondaryCandidates.Count > 1)
        {
            _secondaryInfo.Text = $"{_secondary.Title} · {_secondary.Summary} · 共 {_secondaryCandidates.Count} 台副屏，第一轮仅支持单副屏";
        }
        else
        {
            _secondaryInfo.Text = $"{_secondary.Title} · {_secondary.Summary}  ·  {_secondary.ConfigKey}";
        }

        _displaySummary.Text = _displayLoadError is not null
            ? "显示器：无法确认（" + _displayLoadError + "）"
            : simulateNoSecondary
                ? "显示器：测试模式模拟未检测到副屏 · " + ComponentInspector.DescribeWindows()
                : _displays.Count == 0
                    ? "未检测到显示器"
                    : $"{_displays.Count} 台显示器 · {(_displays.Count > 1 ? "扩展模式" : "单屏模式")} · {ComponentInspector.DescribeWindows()}";

        RegenerateFitted();
        UpdatePreviewContent();
        UpdateOutputPath();
        UpdateActionState();
    }

    private void RunStartupCheck()
    {
        StartupCheckResult result = StartupCheck.Run(
            _context, _displays, _primary, _secondary, _secondaryCandidates, _displayLoadError);

        bool ready = result.State == StartupCheckState.Ready;
        _startupDot.Tone = ready ? StatusTone.Ok : StatusTone.Warning;
        _startupStatus.Text = result.Summary;
        // 就绪时文字用灰色，只让绿点承担“正常”的信号；异常时才用警示色。
        _startupStatus.ForeColor = ready ? UiTheme.Muted : UiTheme.Warning;

        // 第二行只在异常时出现：具体原因在右上角，这里给下一步；就绪时不留空行。
        _startupDetail.Text = result.Detail;
        _startupDetail.ForeColor = UiTheme.Warning;
        _startupDetail.Visible = !ready;

        var lines = new List<string>
        {
            result.State == StartupCheckState.Ready
                ? "启动预检：通过（不代表已验证换图或锁屏效果）"
                : "启动预检：" + result.Summary,
        };
        lines.AddRange(result.Details);
        lines.Add("检查方式：只读；未写入配置、未生成裁切图、未弹 UAC、未启动组件、未锁屏。");
        if (result.Issues.Count > 0)
        {
            lines.Add("处理建议：" + string.Join(
                "；",
                result.Issues.Select(issue => issue.Area + "：" + issue.NextStep)));
        }

        _startupDetails.Text = string.Join(Environment.NewLine, lines);
        _startupReady = ready;
        UpdateActionState();
        UpdateWrapWidths();
    }

    private void UpdateComponentStatus()
    {
        ComponentStatus micro = ComponentInspector.InspectMicrozello(_context);
        _microDot.Tone = micro.Tone;
        _microBadge.Text = micro.Badge;
        _microBadge.ForeColor = UiTheme.ToneColor(micro.Tone);
        _microDetail.Text = DescribeComponent(micro);
        _toolTip.SetToolTip(_microDetail, micro.Stage + "\n" + _paths.Format(micro.ConfigPath) + "\n" + micro.Note);

        ComponentStatus voidVolker = ComponentInspector.InspectVoidVolker(_context);
        _voidDot.Tone = voidVolker.Tone;
        _voidBadge.Text = voidVolker.Badge;
        _voidBadge.ForeColor = UiTheme.ToneColor(voidVolker.Tone);
        _voidDetail.Text = DescribeComponent(voidVolker);
        _toolTip.SetToolTip(_voidDetail, voidVolker.Stage + "\n" + _paths.Format(voidVolker.ConfigPath) + "\n" + voidVolker.Note);

        _modeLabel.Text =
            $"{_context.ModeLabel} · {(_mode == SelectionMode.Same ? "两屏同图" : "分别设置")}"
#if TEST_INJECTION
            + (_context.IsTemporary ? " · 主屏写模拟状态" : " · 主屏写 Windows 锁屏图");
#else
            + " · 主屏写 Windows 锁屏图";
#endif
        _toolTip.SetToolTip(_modeLabel,
            "Microzello 配置：" + _paths.Format(_context.MicrozelloConfigPath)
            + "\nVoidVolker 配置：" + _paths.Format(_context.VoidVolkerConfigPath));
    }

    private string DescribeComponent(ComponentStatus status)
    {
        string path = _paths.Format(status.ConfigPath);
        return string.IsNullOrEmpty(status.Note) ? "配置：" + path : "配置：" + path + " · " + status.Note;
    }

    private async Task RestoreCurrentConfigAsync(string? completedStatus = null)
    {
        if (HasAnyPending())
        {
            return;
        }

        int generation = ++_configReadGeneration;
        _configStatus.Text = "当前配置：正在只读读取…";
        SetStatus("正在只读读取当前配置（不会写入系统设置）…");

        CurrentConfigSnapshot snapshot;
        try
        {
            snapshot = await CurrentConfigReader.ReadAsync(_context, _secondary);
        }
        catch (Exception ex)
        {
            if (IsDisposed || generation != _configReadGeneration || HasAnyPending())
            {
                return;
            }
            _configStatus.Text = "当前配置读取失败：" + ex.Message;
            SetStatus("读取当前配置失败；仍可点「换图」选择原图。", StatusTone.Warning);
            return;
        }

        if (IsDisposed || generation != _configReadGeneration || HasAnyPending())
        {
            // 读取期间用户已经选了新图：保留「待应用」，不能被旧配置覆盖。
            return;
        }

        ApplyCurrentSnapshot(snapshot);

        if (completedStatus is not null)
        {
            // 应用完成后的收尾：刷新成功也要如实标出读回异常，不能把警告盖成成功。
            bool problem = HasCurrentConfigProblem();
            SetStatus(
                problem ? completedStatus + " 但读取当前配置时发现异常，请查看上方说明。" : completedStatus,
                problem ? StatusTone.Warning : StatusTone.Ok);
        }
    }

    private bool HasCurrentConfigProblem()
    {
        if (_currentSnapshot is null)
        {
            return true;
        }

        // 临时配置模式本来就不读取真实主屏，这是预期状态，不算读取异常。
        bool primaryProblem = !_currentSnapshot.IsTemporary
            && (_currentSnapshot.Primary.Error is not null || _currentPrimaryError is not null);

        return primaryProblem
            || _currentSnapshot.Clock.Error is not null
            || _currentSnapshot.Password.Error is not null
            || _currentClockError is not null
            || _currentPasswordError is not null;
    }

    private void ApplyCurrentSnapshot(CurrentConfigSnapshot snapshot)
    {
        // 先加载新图，再替换并重绘，最后释放旧图；避免绘制线程碰到已释放的 Image。
        Image? newPrimary = LoadCurrentImage(snapshot.Primary, out string? primaryError);
        Image? newClock = LoadCurrentImage(snapshot.Clock, out string? clockError);
        Image? newPassword = LoadCurrentImage(snapshot.Password, out string? passwordError);

        Image? oldPrimary = _currentPrimaryImage;
        Image? oldClock = _currentClockImage;
        Image? oldPassword = _currentPasswordImage;

        _currentSnapshot = snapshot;
        _currentPrimaryImage = newPrimary;
        _currentClockImage = newClock;
        _currentPasswordImage = newPassword;
        _currentPrimaryError = primaryError;
        _currentClockError = clockError;
        _currentPasswordError = passwordError;

        bool any = snapshot.Primary.HasImage || snapshot.Clock.HasImage || snapshot.Password.HasImage;
        _primaryPreview.EmptyText = "未读到主屏锁屏图";
        _secondaryPreview.EmptyText = "未读到时钟阶段图片";
        _secondaryPasswordPreview.EmptyText = "未读到密码框阶段图片";
        _imageName.Text = any ? "当前配置（只读）" : "未读到当前配置";
        _imageMeta.Text = any
            ? "以下是系统当前配置；选择新图片后才进入「待应用」并允许写入"
            : "没有读到可显示的当前配置；仍可选择新图片";

        // 关闭重开时按真实配置选模式：主屏与副屏本来就是两张不同图，
        // 不能让顶部停在「两屏同图」把 A/B 说成同一张。只在首次读回时判断一次。
        if (_allowStartupModeDetect)
        {
            _allowStartupModeDetect = false;
            if (_mode == SelectionMode.Same && CurrentConfigUsesDifferentImages(snapshot))
            {
                _mode = SelectionMode.Separate;
                // _mode 已经先改好，SelectedIndexChanged 会直接返回，不会清 pending 或递归读回。
                _modeSwitch.SelectedIndex = 1;
                UpdateComponentStatus();
            }
        }

        UpdateConfigStatus();
        UpdatePreviewContent();
        UpdateOutputPath();
        UpdateActionState();
        ApplySettledLayout();

        oldPrimary?.Dispose();
        oldClock?.Dispose();
        oldPassword?.Dispose();

        // 临时配置本来就不读主屏，Primary.Error 是预期说明而不是读取失败。
        bool problem = snapshot.Clock.Error is not null
            || snapshot.Password.Error is not null
            || clockError is not null
            || passwordError is not null
            || (!snapshot.IsTemporary && (snapshot.Primary.Error is not null || primaryError is not null));
        string status = problem
            ? "配置已读取，但部分壁纸无法确认（详情见诊断）；可点「换图」重新选择。"
            : snapshot.IsTemporary
#if TEST_INJECTION
                ? "已读取临时配置（主屏读模拟状态）；点「换图」选择原图后可应用。"
#else
                ? "已读取临时配置（只读）；正式构建不做主屏模拟，请用 --apply-check 自检。"
#endif
                : any
                    ? "已读取当前配置（只读）；点「换图」选择一张原图后可应用。"
                    : "没有读到当前配置；点「换图」选择原图，或检查组件配置。";
        SetStatus(status, problem ? StatusTone.Warning : StatusTone.Idle);
    }

    /// <summary>主屏与副屏时钟是否指向两张不同的图（路径相同视为同图，内容相同也视为同图）。</summary>
    private static bool CurrentConfigUsesDifferentImages(CurrentConfigSnapshot snapshot)
    {
        string? primary = snapshot.Primary.ImagePath;
        string? clock = snapshot.Clock.ImagePath;
        if (string.IsNullOrWhiteSpace(primary) || string.IsNullOrWhiteSpace(clock))
        {
            return false;
        }
        if (string.Equals(primary, clock, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            return !string.Equals(
                Hashing.ShortSha256File(primary),
                Hashing.ShortSha256File(clock),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            // 读不到内容时按「不同」处理：宁可如实显示分别设置，也不谎称两屏同图。
            return true;
        }
    }

    private static Image? LoadCurrentImage(CurrentStageConfig stage, out string? error)
    {
        error = null;
        if (!stage.HasImage)
        {
            if (!string.IsNullOrWhiteSpace(stage.Error))
            {
                error = stage.Error;
            }
            return null;
        }

        string path = stage.ImagePath!;
        if (!File.Exists(path))
        {
            error = "文件不存在：" + path;
            return null;
        }

        try
        {
            return WallpaperFit.LoadUnlocked(path);
        }
        catch (Exception ex)
        {
            error = "读取失败：" + ex.Message;
            return null;
        }
    }

    private void UpdateConfigStatus()
    {
        if (_lastPassCancelled)
        {
            // 取消后启动时的旧快照仍有效，但本轮结论必须单独写明：主屏未尝试。
            _configStatus.Text = string.Join(Environment.NewLine, new[]
            {
                "副屏：已取消，未写入（回滚结果见提示）",
                "主屏：未尝试，未调用接口",
                "本次操作已结束；待应用选图保留，可重新点「应用」。",
            });
            _toolTip.SetToolTip(_configStatus, BuildPendingTooltip());
            return;
        }

        if (_primarySel.NeedsRetry || _secondarySel.NeedsRetry
            || _primarySel.Done || _secondarySel.Done)
        {
            // 一轮结束后启动时的旧快照已经不代表现状，按屏如实列出，不合并成一句话。
            var results = new List<string>
            {
                "主屏：" + DescribePendingResult(_primarySel),
                "副屏：" + DescribePendingResult(_secondarySel),
            };
            results.Add(_primarySel.NeedsRetry || _secondarySel.NeedsRetry
                ? "已成功的一侧保持已应用结果；点「重试未完成」只重试另一侧，或只给该侧「换图」。"
                : "已写入的一侧退出待写清单，预览按实际图片显示。");
            _configStatus.Text = string.Join(Environment.NewLine, results);
            _toolTip.SetToolTip(_configStatus, BuildPendingTooltip());
            return;
        }

        if (_currentSnapshot is null)
        {
            _configStatus.Text = HasAnyPending()
                ? "当前配置：本次直接打开待应用图片，未读取系统当前配置。"
                : "当前配置：尚未读取。";
            return;
        }

        var lines = new List<string>();
        lines.Add("主屏：" + DescribeStage(_currentSnapshot.Primary, _currentPrimaryError));
        lines.Add("副屏时钟：" + DescribeStage(_currentSnapshot.Clock, _currentClockError));
        lines.Add("密码框：" + DescribeStage(_currentSnapshot.Password, _currentPasswordError));

        if (_currentSnapshot.SourceMismatch
            && _currentClockImage is not null
            && _currentPasswordImage is not null)
        {
            lines.Add("注意：副屏两阶段当前不是同一张原图，已分别显示；应用副屏后会统一为所选副屏原图。");
        }
        if (_currentPasswordImage is not null && _secondary is not null
            && (_currentPasswordImage.Width != _secondary.Width || _currentPasswordImage.Height != _secondary.Height))
        {
            lines.Add($"注意：密码框图片为 {_currentPasswordImage.Width}×{_currentPasswordImage.Height}，"
                + $"与副屏 {_secondary.Width}×{_secondary.Height} 不一致。");
        }
        if (_primarySel.HasPending && _primarySel.Path is not null)
        {
            lines.Add("主屏待应用：" + Path.GetFileName(_primarySel.Path) + "（尚未写入）");
        }
        if (_secondarySel.HasPending && _secondarySel.Path is not null)
        {
            lines.Add("副屏待应用：" + Path.GetFileName(_secondarySel.Path) + "（尚未写入）");
        }

        _configStatus.Text = string.Join(Environment.NewLine, lines);
        _toolTip.SetToolTip(_configStatus, BuildConfigTooltip());
    }

    private static string DescribePendingResult(ScreenSelection selection)
    {
        if (selection.Done)
        {
            return "本次图片已写入、退出待写清单"
                + (selection.Path is null ? string.Empty : "（" + Path.GetFileName(selection.Path) + "）");
        }
        if (selection.NeedsRetry)
        {
            return "本次未成功，待重试" + (selection.Path is null ? string.Empty : "（" + Path.GetFileName(selection.Path) + "）");
        }
        if (selection.HasPending)
        {
            return "待应用：" + (selection.Path is null ? "未命名图片" : Path.GetFileName(selection.Path)) + "（尚未写入）";
        }
        if (selection.Applied)
        {
            return "本次图片已写入" + (selection.Path is null ? string.Empty : "（" + Path.GetFileName(selection.Path) + "）");
        }
        return "保持当前，不写入";
    }

    private string BuildPendingTooltip()
    {
        var parts = new List<string>();
        if (_primarySel.HasPending && _primarySel.Path is not null)
        {
            parts.Add("主屏待应用：" + _paths.Format(_primarySel.Path));
        }
        if (_secondarySel.HasPending && _secondarySel.Path is not null)
        {
            parts.Add("副屏待应用：" + _paths.Format(_secondarySel.Path));
        }
        if (_primarySel.Done && _primarySel.Path is not null)
        {
            parts.Add("主屏已应用（不重写）：" + _paths.Format(_primarySel.Path));
        }
        if (_secondarySel.Done && _secondarySel.Path is not null)
        {
            parts.Add("副屏已应用（不重写）：" + _paths.Format(_secondarySel.Path));
        }
        return string.Join(Environment.NewLine, parts);
    }

    private string BuildConfigTooltip()
    {
        if (_currentSnapshot is null)
        {
            return string.Empty;
        }

        var parts = new List<string>();
        AddTooltip(parts, "主屏", _currentSnapshot.Primary.ImagePath);
        AddTooltip(parts, "时钟", _currentSnapshot.Clock.ImagePath);
        AddTooltip(parts, "密码框", _currentSnapshot.Password.ImagePath);
        return string.Join(Environment.NewLine, parts);

        static void AddTooltip(List<string> target, string label, string? path)
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                target.Add(label + "：" + path);
            }
        }
    }

    private static string DescribeStage(CurrentStageConfig stage, string? loadError)
    {
        if (!string.IsNullOrWhiteSpace(stage.Error))
        {
            return stage.Error!;
        }
        if (!stage.HasImage)
        {
            return "未配置";
        }
        if (!string.IsNullOrWhiteSpace(loadError))
        {
            return loadError!.StartsWith("文件不存在：", StringComparison.Ordinal)
                ? "文件不存在：" + Path.GetFileName(stage.ImagePath)
                : loadError!;
        }

        string name = Path.GetFileName(stage.ImagePath!);
        return string.IsNullOrWhiteSpace(stage.Source) ? name : $"{name}（{stage.Source}）";
    }

    private void UpdatePreviewContent()
    {
        UpdatePrimaryPreviewContent();
        UpdateSecondaryPreviewContent();
        UpdateImageLabels();
    }

    /// <summary>主屏预览只看主屏自己的待应用状态，不受副屏选图影响。</summary>
    private void UpdatePrimaryPreviewContent()
    {
        // 本轮已写入：不再是待应用项，但预览继续显示这次真正写入的图片，
        // 不回退到启动时的旧快照。
        if (_primarySel.Done && _primarySel.Image is not null)
        {
            _primaryState.Text = "当前壁纸";
            _primaryState.ForeColor = UiTheme.Subtle;
            _primaryPreview.SetContent(_primarySel.Image, null);
            _toolTip.SetToolTip(_primaryState, _primarySel.Path is null ? string.Empty : _paths.Format(_primarySel.Path));
            _toolTip.SetToolTip(_primaryPreview, _primarySel.Path is null ? string.Empty : _paths.Format(_primarySel.Path));
            return;
        }

        if (_primarySel.HasPending && _primarySel.Image is not null)
        {
            _primaryState.Text = _primarySel.Applied ? "已应用" : _primarySel.NeedsRetry ? "待重试" : "待应用";
            _primaryState.ForeColor = _primarySel.NeedsRetry ? UiTheme.Warning : UiTheme.Text;
            _primaryPreview.SetContent(_primarySel.Image, null);
            _toolTip.SetToolTip(_primaryState, _primarySel.Path is null ? string.Empty : _paths.Format(_primarySel.Path));
            _toolTip.SetToolTip(_primaryPreview, _primarySel.Path is null ? string.Empty : _paths.Format(_primarySel.Path));
            return;
        }

        if (_primarySel.Applied || _primarySel.NeedsRetry)
        {
            _primaryState.Text = _primarySel.NeedsRetry ? "待重试" : "已应用";
            _primaryState.ForeColor = _primarySel.NeedsRetry ? UiTheme.Warning : UiTheme.Subtle;
            _primaryPreview.SetContent(_currentPrimaryImage, null);
            return;
        }

        bool primaryReadable = _currentPrimaryImage is not null;
        _primaryState.Text = primaryReadable ? "当前壁纸" : "无法确认";
        _primaryState.ForeColor = primaryReadable ? UiTheme.Subtle : UiTheme.Warning;
        _primaryPreview.SetContent(_currentPrimaryImage, null);
        _toolTip.SetToolTip(_primaryState, _currentSnapshot is null ? string.Empty : BuildConfigTooltip());
    }

    /// <summary>
    /// 副屏预览只看副屏自己的待应用状态。待应用时时钟阶段与密码框阶段都来自同一张副屏原图，
    /// 密码框继续显示按副屏比例裁切后的副本。
    /// </summary>
    private void UpdateSecondaryPreviewContent()
    {
        // 本轮已写入：退出待写清单，时钟与密码框预览仍是这次写入的原图/裁切副本。
        if (_secondarySel.Done && _secondarySel.Image is not null)
        {
            _secondaryState.Text = "当前壁纸";
            _secondaryState.ForeColor = UiTheme.Subtle;
            _secondaryPreview.SetContent(_secondarySel.Image, _secondarySel.Fitted);
            _secondaryPasswordPreview.SetContent(null, _secondarySel.Fitted);
            _secondaryHint.Text = string.Empty;
            _secondaryHint.Visible = false;
            _secondaryPick.Visible = _secondary is not null;
            _toolTip.SetToolTip(_secondaryState, _secondarySel.Path is null ? string.Empty : _paths.Format(_secondarySel.Path));
            return;
        }

        if (_secondarySel.HasPending && _secondarySel.Image is not null)
        {
            if (_secondary is null)
            {
                _secondaryState.Text = "未检测到副屏";
                _secondaryState.ForeColor = UiTheme.Warning;
                _secondaryPreview.SetContent(null, null);
                _secondaryPasswordPreview.SetContent(null, null);
                _secondaryHint.Text = "无法生成副屏裁切副本。";
                _secondaryHint.Visible = true;
            }
            else
            {
                _secondaryState.Text = _secondarySel.Applied ? "已应用" : _secondarySel.NeedsRetry ? "待重试" : "待应用";
                _secondaryState.ForeColor = _secondarySel.NeedsRetry ? UiTheme.Warning : UiTheme.Text;
                _secondaryPreview.SetContent(_secondarySel.Image, _secondarySel.Fitted);
                _secondaryPasswordPreview.SetContent(null, _secondarySel.Fitted);
                _secondaryHint.Text = string.Empty;
                _secondaryHint.Visible = false;
            }

            _secondaryPick.Visible = _secondary is not null;
            _toolTip.SetToolTip(_secondaryState, _secondarySel.Path is null ? string.Empty : _paths.Format(_secondarySel.Path));
            return;
        }

        bool clockReadable = _currentClockImage is not null;
        bool passwordReadable = _currentPasswordImage is not null;
        bool stagesDiffer = _currentSnapshot?.SourceMismatch == true;

        if (_secondary is null)
        {
            _secondaryState.Text = "未检测到副屏";
            _secondaryState.ForeColor = UiTheme.Warning;
        }
        else if (_currentSnapshot is null || (!clockReadable && !passwordReadable))
        {
            _secondaryState.Text = "无法确认";
            _secondaryState.ForeColor = UiTheme.Warning;
        }
        else if (!clockReadable || !passwordReadable)
        {
            _secondaryState.Text = "部分阶段无法确认";
            _secondaryState.ForeColor = UiTheme.Warning;
        }
        else
        {
            _secondaryState.Text = "当前壁纸";
            _secondaryState.ForeColor = UiTheme.Subtle;
        }

        _secondaryPreview.SetContent(_currentClockImage, null);
        _secondaryPasswordPreview.SetContent(null, _currentPasswordImage);
        _secondaryPick.Visible = _secondary is not null;

        var hints = new List<string>();
        if (_secondary is null)
        {
            hints.Add("未检测到副屏；请切换到「扩展这些显示器」。");
        }
        else if (_currentSnapshot is null)
        {
            hints.Add("副屏两阶段当前无法读取，详情见诊断。");
        }
        else if (!clockReadable && !passwordReadable)
        {
            hints.Add("副屏两阶段当前都无法读取，详情见诊断。");
        }
        else if (!clockReadable)
        {
            hints.Add("时钟阶段当前无法读取；密码框阶段见诊断。");
        }
        else if (!passwordReadable)
        {
            hints.Add("密码框阶段当前无法读取，详情见诊断。");
        }
        else if (stagesDiffer)
        {
            hints.Add("两阶段不是同一张原图：主界面显示时钟阶段，密码框见诊断。");
        }

        if (passwordReadable && _secondary is not null
            && (_currentPasswordImage!.Width != _secondary.Width || _currentPasswordImage.Height != _secondary.Height))
        {
            hints.Add($"密码框图片为 {_currentPasswordImage.Width}×{_currentPasswordImage.Height}，"
                + $"与副屏 {_secondary.Width}×{_secondary.Height} 不一致。");
        }

        _secondaryHint.Text = string.Join("；", hints);
        _secondaryHint.Visible = hints.Count > 0;

        _toolTip.SetToolTip(_secondaryState, _currentSnapshot is null ? string.Empty : BuildConfigTooltip());
    }

    /// <summary>诊断里的图片摘要：A/B 两张图按屏分别列出，不合并成一张。</summary>
    private void UpdateImageLabels()
    {
        bool pendingPrimary = _primarySel.HasPending;
        bool pendingSecondary = _secondarySel.HasPending;
        if (pendingPrimary || pendingSecondary)
        {
            var names = new List<string>();
            if (pendingPrimary)
            {
                names.Add("主屏 " + ShortName(_primarySel.Path));
            }
            if (pendingSecondary)
            {
                names.Add("副屏 " + ShortName(_secondarySel.Path));
            }
            _imageName.Text = "待应用：" + string.Join(" / ", names);

            var meta = new List<string>();
            if (pendingPrimary)
            {
                meta.Add("主屏 " + DescribePendingImage(_primarySel));
            }
            if (pendingSecondary)
            {
                meta.Add("副屏 " + DescribePendingImage(_secondarySel));
            }
            _imageMeta.Text = string.Join(" · ", meta) + " · 尚未写入";
            return;
        }

        bool any = _currentPrimaryImage is not null || _currentClockImage is not null || _currentPasswordImage is not null;
        _imageName.Text = any ? "当前壁纸（只读）" : "未读取到当前壁纸";
        _imageMeta.Text = any
            ? "系统当前配置；选择新图片后才进入「待应用」并允许写入"
            : "没有读到可显示的当前壁纸；仍可选择新图片";
    }

    private static string ShortName(string? path) => path is null ? "未命名图片" : Path.GetFileName(path);

    private static string DescribePendingImage(ScreenSelection selection)
    {
        if (selection.Image is null)
        {
            return ShortName(selection.Path);
        }

        string size = string.Empty;
        try
        {
            if (selection.Path is not null)
            {
                size = " · " + FormatSize(new FileInfo(selection.Path).Length);
            }
        }
        catch
        {
            // 文件信息读不到时只显示尺寸，不影响主流程。
        }

        return $"{selection.Image.Width} × {selection.Image.Height} · "
            + AspectText.Format(selection.Image.Width, selection.Image.Height) + size;
    }

    private void UpdateOutputPath()
    {
        if (_secondary is null)
        {
            _outputPath.Text = "副屏裁切输出：未检测到副屏";
            return;
        }
        if (_secondaryCandidates.Count > 1)
        {
            _outputPath.Text = "副屏裁切输出：检测到多台副屏，第一轮仅支持单副屏，已停止写入";
            return;
        }

        if (_secondarySel.Path is null)
        {
            if (_secondarySel.LastAppliedPath is not null)
            {
                string appliedPath = _context.BuildFittedPath(_secondary, _secondarySel.LastAppliedPath);
                _outputPath.Text = "副屏裁切输出（当前配置）：" + _paths.Format(appliedPath);
                _toolTip.SetToolTip(_outputPath, _paths.Format(appliedPath));
                return;
            }

            _outputPath.Text = "副屏裁切输出：当前配置只读，选择新图片后才生成";
            _toolTip.SetToolTip(_outputPath, string.Empty);
            return;
        }

        string fittedPath = _context.BuildFittedPath(_secondary, _secondarySel.Path);
        _outputPath.Text = "副屏裁切输出：" + _paths.Format(fittedPath);
        _toolTip.SetToolTip(_outputPath, _paths.Format(fittedPath));
    }

    private void UpdateActionState()
    {
        bool retryMode = _primarySel.NeedsRetry || _secondarySel.NeedsRetry;
        bool anyPending = _primarySel.HasPending || _secondarySel.HasPending;

        bool canApply = !_applying
            && !retryMode
            && _startupReady
            && anyPending
            && (_primarySel.Image is not null || _secondarySel.Image is not null);

        // 只有副屏有改动时才需要副屏与它的两份配置就绪；只换主屏不依赖副屏。
        if (_secondarySel.HasPending)
        {
            canApply &= _secondarySel.Image is not null
                && _secondary is not null
                && _secondaryCandidates.Count <= 1;
        }

        // 应用/重试期间锁住换图与拖图：等接口返回时旧操作仍在收尾，
        // 这时换图会被完成逻辑误当成「本次待应用」清掉。
        _primaryPick.Enabled = !_applying;
        _secondaryPick.Enabled = !_applying;
        _modeSwitch.Enabled = !_applying && !retryMode;
        AllowDrop = !_applying;

        _applyButton.Text = retryMode ? "重试未完成" : "应用";
        _applyButton.Enabled = !_applying && (retryMode || canApply);
    }

    private bool HasAnyPending() => _primarySel.HasPending || _secondarySel.HasPending;

    private void RegenerateFitted()
    {
        _secondarySel.Fitted?.Dispose();
        _secondarySel.Fitted = null;

        if (_secondarySel.Image is null || _secondary is null)
        {
            return;
        }

        try
        {
            _secondarySel.Fitted = WallpaperFit.RenderFitted(_secondarySel.Image, _secondary.Width, _secondary.Height);
        }
        catch (Exception ex)
        {
            SetStatus("生成副屏预览失败：" + ex.Message, StatusTone.Warning);
        }
    }

    // ---------------------------------------------------------------- 交互

    private void PickImageFor(bool primary)
    {
        if (_applying)
        {
            SetStatus("正在应用或重试，完成前不能更换图片。", StatusTone.Warning);
            return;
        }

        using var dialog = new OpenFileDialog
        {
            Title = _mode == SelectionMode.Same
                ? "选择壁纸原图（两屏同图）"
                : primary ? "为主屏选择壁纸原图" : "为副屏选择壁纸原图",
            Filter = "图片 (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tiff)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tiff|所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            // 两屏同图：一次选图同时更新两个预览；分别设置：只更新被点击的那一屏。
            SelectImage(primary, dialog.FileName, syncBoth: _mode == SelectionMode.Same);
        }
        // 点取消：不动任何待应用状态，更不会写入配置。
    }

    /// <summary>--image 预载：沿用原来的「一张图给两屏」语义。</summary>
    private void LoadImage(string path) => SelectImage(primary: true, path, syncBoth: true);

    /// <summary>仅验证用：把指定图片预载到指定屏，不联动另一侧。</summary>
    private void LoadImageFor(bool primary, string path) => SelectImage(primary, path, syncBoth: false);

    private void SelectImage(bool primary, string path, bool syncBoth)
    {
        if (_applying)
        {
            // 拖图/程序化选图也走这里；按钮禁用只是第一层，这里再兜一层。
            SetStatus("正在应用或重试，完成前不能更换图片。", StatusTone.Warning);
            return;
        }

        string fullPath = Path.GetFullPath(path);
        Image? loaded = null;
        Image? second = null;
        try
        {
            loaded = WallpaperFit.LoadUnlocked(fullPath);
            // 两屏同图时各自持有一份 Image，释放时互不牵连。
            if (syncBoth)
            {
                second = WallpaperFit.LoadUnlocked(fullPath);
            }
        }
        catch (Exception ex)
        {
            loaded?.Dispose();
            second?.Dispose();
            MessageBox.Show(this, "无法读取这张图片：\n" + ex.Message, "图片读取失败",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            SetStatus("图片读取失败，未改变任何设置。", StatusTone.Warning);
            return;
        }

        // 先断开三个预览对旧图的引用，再释放，避免重绘碰到已 Dispose 的 Image。
        _primaryPreview.SetContent(null, null);
        _secondaryPreview.SetContent(null, null);
        _secondaryPasswordPreview.SetContent(null, null);
        Invalidate(true);
        Update();

        // 新一次选图让上一次「已应用 / 待重试」的分屏结果作废；
        // 已写入的配置不回滚，但不再把旧结果带到新一轮。
        ResetApplyResults();
        _configReadGeneration++;

        if (syncBoth)
        {
            AssignSelection(_primarySel, fullPath, loaded!);
            AssignSelection(_secondarySel, fullPath, second!);
        }
        else
        {
            AssignSelection(primary ? _primarySel : _secondarySel, fullPath, loaded!);
            // 另一侧若仍有未应用的选图（分别设置下先选了一屏），原样保留。
        }

        RegenerateFitted();
        UpdatePreviewContent();
        UpdateOutputPath();
        UpdateConfigStatus();
        UpdateActionState();

        string what;
        if (syncBoth)
        {
            what = $"已载入 {Path.GetFileName(fullPath)}（两屏同图，待应用，尚未写入）";
        }
        else if (_primarySel.HasPending && _secondarySel.HasPending)
        {
            what = $"待应用：主屏 {ShortName(_primarySel.Path)} / 副屏 {ShortName(_secondarySel.Path)}（尚未写入）";
        }
        else
        {
            what = $"已为{(primary ? "主屏" : "副屏")}载入 {Path.GetFileName(fullPath)}"
                + "（待应用，尚未写入；另一侧保持当前）";
        }
        SetStatus(
            _startupReady ? what + "，确认预览后点「应用」。" : what + "；当前环境未就绪，请按顶部提示处理后点「重新检查环境」。",
            _startupReady ? StatusTone.Idle : StatusTone.Warning);

        ApplySettledLayout();
    }

    private static void AssignSelection(ScreenSelection selection, string path, Image image)
    {
        selection.Image?.Dispose();
        selection.Fitted?.Dispose();
        selection.Path = path;
        selection.Image = image;
        selection.Fitted = null;
        selection.HasPending = true;
        selection.Applied = false;
        selection.NeedsRetry = false;
        selection.Done = false;
        selection.Attempts = 0;
    }

    private void ResetApplyResults()
    {
        // 新一轮选图：清掉「待重试 / 已取消」标记；已经成功写入的一侧保持 Done，
        // 不因为另一侧改选而复活成待写项，也不丢弃它的实际预览。
        foreach (ScreenSelection selection in new[] { _primarySel, _secondarySel })
        {
            if (!selection.Done)
            {
                selection.Applied = false;
            }
            selection.NeedsRetry = false;
            selection.Attempts = 0;
        }
        _lastPassCancelled = false;
        _applyResults.Visible = false;
    }

    private static void ReleaseSelection(ScreenSelection selection)
    {
        selection.Image?.Dispose();
        selection.Fitted?.Dispose();
        selection.ClearPending();
    }

    /// <summary>
    /// 切换模式只改界面状态：放弃尚未应用的选图并重新只读显示当前配置，
    /// 不写任何文件、不调用主屏接口。有未完成的重试时禁止切换，避免丢掉待重试的那一屏。
    /// </summary>
    private void OnModeSwitchChanged(object? sender, EventArgs e)
    {
        SelectionMode next = _modeSwitch.SelectedIndex == 1 ? SelectionMode.Separate : SelectionMode.Same;
        if (next == _mode)
        {
            return;
        }

        if (_applying || _primarySel.NeedsRetry || _secondarySel.NeedsRetry)
        {
            _modeSwitch.SelectedIndex = _mode == SelectionMode.Same ? 0 : 1;
            SetStatus("有未完成的应用结果，请先点「重试未完成」；切换模式不会写入任何配置。", StatusTone.Warning);
            return;
        }

        bool hadPending = HasAnyPending();
        _mode = next;
        _allowStartupModeDetect = false;
        _primaryPreview.SetContent(null, null);
        _secondaryPreview.SetContent(null, null);
        _secondaryPasswordPreview.SetContent(null, null);
        Invalidate(true);
        Update();
        ReleaseSelection(_primarySel);
        ReleaseSelection(_secondarySel);
        ResetApplyResults();

        UpdateComponentStatus();
        UpdatePreviewContent();
        UpdateConfigStatus();
        UpdateOutputPath();
        UpdateActionState();
        ApplySettledLayout();

        _ = RestoreCurrentConfigAsync(hadPending
            ? "已切换模式：未应用的选图已放弃，未写入任何配置；界面已按当前配置重新显示。"
            : "已切换模式，未写入任何配置；界面已按当前配置重新显示。");
    }

    private void OnApplyButtonClicked()
    {
        if (_primarySel.NeedsRetry || _secondarySel.NeedsRetry)
        {
            _ = RetryPendingAsync();
            return;
        }

        _ = ApplyPendingAsync();
    }

    /// <summary>
    /// 确认框先把「主屏换成什么 / 副屏换成什么 / 没改的保持当前」列清楚，
    /// 用户确认后才按屏写入：主屏走 Windows 锁屏接口，副屏走现有两份配置 + 裁切流程。
    /// </summary>
    private async Task ApplyPendingAsync()
    {
        if (_applying)
        {
            return;
        }

        bool doPrimary = _primarySel.HasPending && _primarySel.Path is not null;
        bool doSecondary = _secondarySel.HasPending && _secondarySel.Path is not null;
        if (!doPrimary && !doSecondary)
        {
            SetStatus("没有待应用的改动；请先点对应屏幕下方的「换图」。", StatusTone.Warning);
            return;
        }

        ApplyPlan? plan = null;
        if (doSecondary)
        {
            plan = BuildSecondaryPlan();
            if (plan is null)
            {
                return;
            }
        }

        var request = new ApplyRequest
        {
            ApplyPrimary = doPrimary,
            ApplySecondary = doSecondary,
            SeparateMode = _mode == SelectionMode.Separate,
            TemporaryConfig = _context.IsTemporary,
            PrimaryImagePath = _primarySel.Path,
            SecondaryImagePath = _secondarySel.Path,
            PrimaryCurrent = DescribeCurrentPrimary(),
            SecondaryCurrent = DescribeCurrentSecondary(),
            Plan = plan,
        };

        using (var dialog = new ConfirmDialog(request, _paths))
        {
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                SetStatus("已取消，未写入任何配置。");
                return;
            }
        }

        await RunPassAsync(doPrimary, doSecondary, plan, retry: false);
    }

    /// <summary>只重试未完成的那一屏；已成功的一侧不重写、不重新确认。</summary>
    private async Task RetryPendingAsync()
    {
        if (_applying)
        {
            return;
        }

        bool doPrimary = _primarySel.NeedsRetry && _primarySel.Path is not null;
        bool doSecondary = _secondarySel.NeedsRetry && _secondarySel.Path is not null;
        if (!doPrimary && !doSecondary)
        {
            return;
        }

        ApplyPlan? plan = null;
        if (doSecondary)
        {
            plan = BuildSecondaryPlan();
            if (plan is null)
            {
                return;
            }
        }

        await RunPassAsync(doPrimary, doSecondary, plan, retry: true);
    }

    /// <summary>副屏计划：预检 + 裁切路径。只在副屏确有改动时调用。</summary>
    private ApplyPlan? BuildSecondaryPlan()
    {
        IReadOnlyList<string> problems = _applyService.Preflight(_secondary, _secondaryCandidates);
        if (problems.Count > 0)
        {
            MessageBox.Show(this,
                "应用前检查未通过，未写入任何配置：\n\n· " + string.Join("\n· ", problems),
                "无法应用", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            SetStatus("应用前检查未通过，未写入任何配置。", StatusTone.Warning);
            return null;
        }

        ApplyPlan? plan = _applyService.BuildPlan(_secondarySel.Path!, _secondary!);
        if (plan is null)
        {
            SetStatus("无法读取副屏原图，已中止，未写入任何配置。", StatusTone.Warning);
        }
        return plan;
    }

    /// <summary>
    /// 确认框里「保持当前」那一侧的描述。启动时读到的旧快照在一轮成功后已经过期，
    /// 已写入的一侧直接按本次实际图片描述，避免把旧图说成当前壁纸。
    /// </summary>
    private string DescribeCurrentPrimary() => _primarySel.Done && _primarySel.Path is not null
        ? Path.GetFileName(_primarySel.Path) + "（本次已应用）"
        : _currentSnapshot is null
            ? "未读取到当前配置"
            : DescribeStage(_currentSnapshot.Primary, _currentPrimaryError);

    private string DescribeCurrentSecondary() => _secondarySel.Done && _secondarySel.Path is not null
        ? Path.GetFileName(_secondarySel.Path) + "（本次已应用）"
        : _currentSnapshot is null
            ? "未读取到当前配置"
            : DescribeStage(_currentSnapshot.Clock, _currentClockError);

    /// <summary>
    /// 执行一「轮」写入。两屏结果分开记录：成功的保留，失败/待确认的标成可重试，
    /// 没有参与本轮的一侧既不会写文件也不会调用接口。
    /// </summary>
    private async Task RunPassAsync(bool doPrimary, bool doSecondary, ApplyPlan? plan, bool retry)
    {
        if (_applying)
        {
            return;
        }

        _applying = true;
        _lastPassCancelled = false;
#if TEST_INJECTION
        _reselectAfterPass = false;
#endif
        _applyButton.Enabled = false;
        _lockButton.Enabled = false;
        UpdateActionState();

        try
        {
            ApplyOutcome? outcome = null;
            if (doSecondary)
            {
                if (plan is null)
                {
                    SetStatus("副屏计划丢失，未写入任何配置。", StatusTone.Warning);
                    return;
                }

                UseWaitCursor = true;
                try
                {
                    outcome = _applyService.Apply(plan, _ => true);
                }
                finally
                {
                    UseWaitCursor = false;
                }
            }

            // 副屏被取消（例如拒绝 UAC）：本次操作到此结束。
            // 主屏显示「未尝试」，绝不调用主屏接口，也不进入「重试未完成」模式。
            // 回滚成功与否按 ApplyOutcome 如实提示，不笼统声称"已恢复"。
            if (outcome?.Cancelled == true)
            {
                _lastPassCancelled = true;
                _secondarySel.Applied = false;
                _secondarySel.NeedsRetry = false;
                if (doPrimary)
                {
                    _primarySel.Applied = false;
                    _primarySel.NeedsRetry = false;
                }

                UpdateComponentStatus();
                UpdateOutputPath();
                ShowCancelledResults(doPrimary, outcome);
                UpdateConfigStatus();
                UpdatePreviewContent();
                SetStatus(BuildCancelledStatus(outcome), StatusTone.Warning);
                ShowCancelledMessage(doPrimary, outcome);
                return;
            }

            PrimarySetResult? primary = null;
            if (doPrimary && _primarySel.Path is not null)
            {
                primary = await RunPrimarySetAsync(_primarySel.Path);
                if (IsDisposed)
                {
                    return;
                }
            }

            UpdateComponentStatus();
            UpdateOutputPath();

            if (doSecondary)
            {
                _secondarySel.Applied = outcome?.Success == true;
                _secondarySel.NeedsRetry = !_secondarySel.Applied;
                if (_secondarySel.Applied)
                {
                    // 已写入的一侧退出待写清单：后续改选另一侧时不会把它再写一遍，
                    // 但保留本次 Image/Fitted 作为实际预览，不回退到启动时的旧图。
                    _secondarySel.MarkDone();
                }
            }
            if (doPrimary)
            {
                _primarySel.Applied = primary?.IsSuccess == true;
                _primarySel.NeedsRetry = !_primarySel.Applied;
                if (_primarySel.Applied)
                {
                    _primarySel.MarkDone();
                }
            }

            ShowPassResults(doPrimary, doSecondary, outcome, primary);

            if (!_primarySel.NeedsRetry && !_secondarySel.NeedsRetry)
            {
                await CompleteApplyAndRefreshAsync(BuildSuccessStatus(doPrimary, doSecondary, retry));
            }
            else
            {
                // 部分成功：成功的那一屏已退出待写清单并保留实际预览；
                // 只重试未完成的一屏，或只给未完成的一屏「换图」后重新应用。
                UpdateConfigStatus();
                UpdatePreviewContent();
                _imageName.Text = "部分完成：" + BuildPendingName();
                _imageMeta.Text = "已成功的一侧保持已应用结果；点「重试未完成」，或只给未成功的一侧「换图」后重新应用。";
                SetStatus(BuildRetryStatus(), StatusTone.Warning);
#if TEST_INJECTION
                _reselectAfterPass = true;
#endif
            }

            ShowPassMessages(doPrimary, doSecondary, outcome, primary);
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                SetStatus("应用过程中出现异常：" + ex.Message, StatusTone.Warning);
                MessageBox.Show(this, "应用过程中出现异常，副屏配置可能未完成，请检查：\n\n" + ex.Message,
                    "应用异常", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        finally
        {
            _applying = false;
            if (!IsDisposed)
            {
                UseWaitCursor = false;
                _lockButton.Enabled = true;
                UpdateActionState();
#if TEST_INJECTION
                ApplyTestReselection();
#endif
            }
        }
    }

#if TEST_INJECTION
    /// <summary>
    /// 仅验证用：一轮部分成功后，模拟用户点未完成那一屏的「换图」。
    /// 调用的是与界面「换图」完全相同的 SelectImage 路径，只执行一次；
    /// 生产模式、没有 --config-root 时不会触发。
    /// </summary>
    private void ApplyTestReselection()
    {
        if (!_reselectAfterPass || _testReselectDone || !_context.IsTemporary)
        {
            return;
        }

        _reselectAfterPass = false;
        _testReselectDone = true;
        if (!string.IsNullOrWhiteSpace(_options.ReselectPrimaryPath))
        {
            LoadImageFor(primary: true, _options.ReselectPrimaryPath!);
        }
        else if (!string.IsNullOrWhiteSpace(_options.ReselectSecondaryPath))
        {
            LoadImageFor(primary: false, _options.ReselectSecondaryPath!);
        }
    }

#endif

    /// <summary>副屏取消：主屏明确写「未尝试」，回滚有问题也不粉饰。</summary>
    private void ShowCancelledResults(bool doPrimary, ApplyOutcome outcome)
    {
        bool restoreProblem = outcome.NotRestored.Count > 0 || outcome.NeedsManualCheck.Count > 0;
        string secondary = restoreProblem
            ? "副屏：已取消（回滚未完成，需人工检查）"
            : "副屏：已取消（未写入，配置已恢复）";
        string primary = doPrimary
            ? "主屏：未尝试（副屏已取消，未调用接口）"
            : "主屏：保持当前（未改动）";

        SetApplyResults(secondary, primary, StatusTone.Warning,
            doPrimary ? StatusTone.Warning : StatusTone.Idle);
        _primaryApiBadge.Text = doPrimary ? "未尝试" : "保持当前";
        _primaryApiBadge.ForeColor = doPrimary ? UiTheme.Warning : UiTheme.Idle;
    }

    private static string BuildCancelledStatus(ApplyOutcome outcome)
    {
        bool restoreProblem = outcome.NotRestored.Count > 0 || outcome.NeedsManualCheck.Count > 0;
        return restoreProblem
            ? "已取消：未获得管理员授权，本次操作结束；主屏未尝试、未调用接口。副屏回滚未完成，请按提示手动检查。"
            : "已取消：未获得管理员授权，本次操作结束；主屏未尝试、未调用接口，副屏配置已恢复。可重新点「应用」。";
    }

    private void ShowCancelledMessage(bool doPrimary, ApplyOutcome outcome)
    {
        var messages = new List<string>();
        if (doPrimary)
        {
            messages.Add("副屏被取消，本次操作立即结束：主屏未尝试，未调用主屏接口。");
        }
        messages.Add(BuildOutcomeDetail(outcome));
        messages.AddRange(outcome.Warnings);
        MessageBox.Show(this, string.Join("\n\n", messages), "应用已取消",
            MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    /// <summary>把回滚结论、未恢复文件、待确认文件、执行步骤原样拼出来，不省略异常。</summary>
    private static string BuildOutcomeDetail(ApplyOutcome outcome)
    {
        string body = outcome.Summary;
        if (outcome.NotRestored.Count > 0)
        {
            body += "\n\n以下配置未能恢复，请手动检查：\n· " + string.Join("\n· ", outcome.NotRestored);
        }
        if (outcome.NeedsManualCheck.Count > 0)
        {
            body += "\n\n以下配置状态无法确认，请人工检查：\n· " + string.Join("\n· ", outcome.NeedsManualCheck);
        }
        if (outcome.Steps.Count > 0)
        {
            body += "\n\n" + string.Join("\n", outcome.Steps);
        }
        return body;
    }

    private static string ResultLine(string label, bool attempted, ScreenSelection selection, string? detail = null)
    {
        if (!attempted)
        {
            return label + (selection.Done
                ? "：保持当前（本次已应用，不重写）"
                : "：保持当前（未改动）");
        }
        if (selection.Applied)
        {
            return label + "：已" + (label == "主屏" ? "同步" : "应用");
        }
        return label + "：" + (detail ?? "未完成（可重试）");
    }

    private void ShowPassResults(bool doPrimary, bool doSecondary, ApplyOutcome? outcome, PrimarySetResult? primary)
    {
        string? secondaryDetail = null;
        if (doSecondary && outcome is not null)
        {
            secondaryDetail = outcome.Cancelled
                ? "未应用（已取消，可重试）"
                : outcome.NotRestored.Count > 0 || outcome.NeedsManualCheck.Count > 0
                    ? "未完成，需人工检查（可重试）"
                    : "未应用（已回滚，可重试）";
        }

        string? primaryDetail = null;
        if (doPrimary && primary is not null)
        {
            primaryDetail = primary.IsUnconfirmed ? "待确认（可重试）" : "设置失败（可重试）";
        }

        SetApplyResults(
            ResultLine("副屏", doSecondary, _secondarySel, secondaryDetail),
            ResultLine("主屏", doPrimary, _primarySel, primaryDetail),
            !doSecondary ? StatusTone.Idle : _secondarySel.Applied ? StatusTone.Ok : StatusTone.Warning,
            !doPrimary ? StatusTone.Idle : _primarySel.Applied ? StatusTone.Ok : StatusTone.Warning);

        if (doPrimary)
        {
            _primaryApiBadge.Text = _primarySel.Applied ? "已同步" : primary?.IsUnconfirmed == true ? "待确认" : "设置失败";
            _primaryApiBadge.ForeColor = _primarySel.Applied ? UiTheme.Success : UiTheme.Warning;
        }
        else
        {
            _primaryApiBadge.Text = "保持当前";
            _primaryApiBadge.ForeColor = UiTheme.Idle;
        }
    }

    private void ShowPassMessages(bool doPrimary, bool doSecondary, ApplyOutcome? outcome, PrimarySetResult? primary)
    {
        var messages = new List<string>();
        bool needsAttention = false;

        if (doSecondary && outcome is not null && !outcome.Success)
        {
            needsAttention = true;
            messages.Add(BuildOutcomeDetail(outcome));
        }

        if (doPrimary && primary is not null && !primary.IsSuccess)
        {
            needsAttention = true;
            messages.Add(primary.Message + "\n" + primary.Detail
                + "\n\n点「重试未完成」只重试主屏，不会重写已经成功的副屏。"
                + "也可以在「设置 → 个性化 → 锁屏界面」手动选择这张原图。");
        }

        if (outcome is not null)
        {
            messages.AddRange(outcome.Warnings);
        }

        if (messages.Count > 0)
        {
            MessageBox.Show(this, string.Join("\n\n", messages),
                needsAttention ? "应用部分完成" : "应用成功，但有提醒",
                MessageBoxButtons.OK,
                needsAttention ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }
    }

    private string BuildSuccessStatus(bool doPrimary, bool doSecondary, bool retry)
    {
        string prefix = retry ? "重试成功：" : "已应用：";
        if (doPrimary && doSecondary)
        {
            return prefix + "主屏与副屏均已生效；界面已按当前配置刷新。";
        }
        if (doPrimary)
        {
            return prefix + "仅主屏已生效，副屏配置未改动（未调用副屏写入）；界面已按当前配置刷新。";
        }
        return prefix + "仅副屏已生效，未调用主屏接口；界面已按当前配置刷新。";
    }

    private string BuildPendingName()
    {
        var names = new List<string>();
        if (_primarySel.HasPending && _primarySel.Path is not null)
        {
            names.Add("主屏 " + Path.GetFileName(_primarySel.Path));
        }
        if (_secondarySel.HasPending && _secondarySel.Path is not null)
        {
            names.Add("副屏 " + Path.GetFileName(_secondarySel.Path));
        }
        return names.Count == 0 ? "本次改动" : string.Join(" / ", names);
    }

    private string BuildRetryStatus()
    {
        var pending = new List<string>();
        if (_primarySel.NeedsRetry)
        {
            pending.Add("主屏");
        }
        if (_secondarySel.NeedsRetry)
        {
            pending.Add("副屏");
        }
        var done = new List<string>();
        if (_primarySel.Applied)
        {
            done.Add("主屏");
        }
        if (_secondarySel.Applied)
        {
            done.Add("副屏");
        }
        return "部分完成：" + (done.Count == 0 ? "没有成功的屏幕" : string.Join("、", done) + " 已成功并保持结果")
            + "；点「重试未完成」只重试 " + string.Join("、", pending) + "。";
    }

    private void SetApplyResults(string secondary, string primary, StatusTone secondaryTone, StatusTone primaryTone)
    {
        _resultSecondary.Text = secondary;
        _resultSecondary.ForeColor = UiTheme.ToneColor(secondaryTone);
        _resultPrimary.Text = primary;
        _resultPrimary.ForeColor = UiTheme.ToneColor(primaryTone);
        _applyResults.Visible = true;
        QueueSettledLayout();
    }

    /// <summary>
    /// 调用主屏设置。临时配置下不会碰真实锁屏图：改用 --test-primary-state 记录模拟状态，
    /// 并用 --test-primary-call-log 记录每一次调用，便于确认「只换副屏」确实没有调用主屏接口。
    /// --primary-set-test 可模拟失败 / 待确认 / 首次失败后重试成功。
    /// </summary>
    private async Task<PrimarySetResult> RunPrimarySetAsync(string imagePath)
    {
        UseWaitCursor = true;
        try
        {
#if TEST_INJECTION
            if (_context.IsTemporary)
            {
                _primarySel.Attempts++;
                AppendPrimaryCallLog(imagePath);
                ScheduleTestSelectionDuringApply();
                await Task.Delay(Math.Max(0, _options.PrimarySetDelayMs));

                string? testMode = _options.PrimarySetTestMode;
                PrimarySetResult result = string.IsNullOrWhiteSpace(testMode)
                    ? new PrimarySetResult(
                        PrimarySetState.Success,
                        "模拟主屏设置成功",
                        "临时配置：未调用真实锁屏接口，已写入模拟状态供关闭重开读回。")
                    : SimulatePrimaryResult(testMode!, _primarySel.Attempts);

                if (result.IsSuccess)
                {
                    WritePrimaryState(imagePath);
                }
                return result;
            }
#else
            if (_context.IsTemporary)
            {
                // 正式构建不编入模拟主屏写入：临时配置下既不碰真实锁屏接口，也不伪造成功。
                return new PrimarySetResult(
                    PrimarySetState.Error,
                    "正式构建不支持临时配置下的界面写入",
                    "临时配置只用于测试构建的界面验收；正式构建请直接使用真实配置，或用 --apply-check 无界面自检。");
            }
#endif

            return await PrimaryLockScreen.SetImageAsync(imagePath);
        }
        finally
        {
            if (!IsDisposed)
            {
                UseWaitCursor = false;
            }
        }
    }

#if TEST_INJECTION
    /// <summary>仅验证用：记录主屏接口的每次调用（临时配置下即模拟调用）。</summary>
    private void AppendPrimaryCallLog(string imagePath)
    {
        string? path = _options.PrimaryCallLogPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.AppendAllText(path,
                $"{DateTime.Now:O}\tPRIMARY_SET\t{imagePath}{Environment.NewLine}");
        }
        catch
        {
            // 记录失败不影响应用流程；验收时以日志文件不存在 / 无新增为准。
        }
    }

#endif

#if TEST_INJECTION
    /// <summary>仅验证用：把「当前主屏锁屏图」写进模拟状态文件，供关闭重开读回 A 图。</summary>
    private void WritePrimaryState(string imagePath)
    {
        string? path = _context.TestPrimaryStatePath;
        if (path is null)
        {
            return;
        }

        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(path, Path.GetFullPath(imagePath));
        }
        catch (Exception ex)
        {
            SetStatus("写入主屏模拟状态失败，重开后可能读不到 A 图：" + ex.Message, StatusTone.Warning);
        }
    }

#endif

#if TEST_INJECTION
    /// <summary>
    /// 仅验证用：在主屏等待期间延迟调用一次 LoadImage，模拟用户此时选图/拖图。
    /// 正常运行时没有 --test-select-during-apply，不会启动计时器。
    /// </summary>
    private void ScheduleTestSelectionDuringApply()
    {
        string? path = _context.IsTemporary ? _options.TestSelectDuringApplyPath : null;
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var timer = new System.Windows.Forms.Timer { Interval = 250 };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            timer.Dispose();
            if (!IsDisposed && _applying)
            {
                LoadImage(path);
            }
        };
        timer.Start();
    }

#endif

#if TEST_INJECTION
    private static PrimarySetResult SimulatePrimaryResult(string mode, int attempt)
    {
        bool success = mode switch
        {
            "fail-once" => attempt > 1,
            "unconfirmed-once" => attempt > 1,
            _ => false,
        };

        if (success)
        {
            return new PrimarySetResult(
                PrimarySetState.Success,
                "模拟主屏设置成功",
                "测试模式：未调用真实锁屏接口。");
        }

        return mode.StartsWith("unconfirmed", StringComparison.OrdinalIgnoreCase)
            ? new PrimarySetResult(
                PrimarySetState.Unconfirmed,
                "模拟主屏待确认",
                "测试模式：未调用真实锁屏接口，读回无法确认。")
            : new PrimarySetResult(
                PrimarySetState.Error,
                "模拟主屏设置失败",
                "测试模式：未调用真实锁屏接口。");
    }

#endif

    /// <summary>
    /// 全部成功后：清理两侧「待应用」，释放待应用图片，再只读刷新当前配置。
    /// 主屏与副屏分别来自各自的真实来源，关闭重开也不会合并成一张图。
    /// </summary>
    private async Task CompleteApplyAndRefreshAsync(string successStatus)
    {
        if (_primarySel.Path is not null)
        {
            _primarySel.LastAppliedPath = _primarySel.Path;
        }
        if (_secondarySel.Path is not null)
        {
            _secondarySel.LastAppliedPath = _secondarySel.Path;
        }

        // 先解除三个预览控件对图片的引用，再释放；否则读回期间的重绘会碰到已释放的 Image。
        _primaryPreview.SetContent(null, null);
        _secondaryPreview.SetContent(null, null);
        _secondaryPasswordPreview.SetContent(null, null);
        Invalidate(true);
        Update();

        ReleaseSelection(_primarySel);
        ReleaseSelection(_secondarySel);

        // 先让界面脱离「待应用」，再异步读回；读回期间也不会闪回旧图片。
        _imageName.Text = "当前配置（只读）";
        _imageMeta.Text = "以下是系统当前配置；主屏与副屏分别读取，互不合并";
        _configStatus.Text = "当前配置：正在只读读取…";
        UpdateOutputPath();
        UpdateActionState();

        await RestoreCurrentConfigAsync(successStatus);
    }

    private async void OnPrimaryProbeClicked(object? sender, EventArgs e)
    {
        _primaryProbeButton.Enabled = false;
        try
        {
            PrimarySetResult result = await PrimaryLockScreen.ProbeAsync();
            if (IsDisposed)
            {
                return;
            }

            if (result.IsSuccess)
            {
                _primaryApiBadge.Text = "接口可读";
                _primaryApiBadge.ForeColor = UiTheme.Success;
                _toolTip.SetToolTip(_primaryApiBadge, result.Detail);
                SetStatus("已读取当前主屏锁屏图（仅读取，未测试写入）。", StatusTone.Ok);
                return;
            }

            _primaryApiBadge.Text = "读取失败";
            _primaryApiBadge.ForeColor = UiTheme.Warning;
            SetStatus("读取当前主屏锁屏图失败。", StatusTone.Warning);
            MessageBox.Show(this,
                "读取当前主屏锁屏图失败。\n\n" + result.Message + "\n" + result.Detail +
                "\n\n这只说明当前读不到锁屏图路径；应用时仍会实际尝试设置，失败会单独提示。",
                "主屏锁屏图", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            if (!IsDisposed)
            {
                _primaryProbeButton.Enabled = true;
            }
        }
    }

    private void RunLockScreenTest()
    {
        DialogResult confirm = MessageBox.Show(this,
            "将立即锁定当前会话（等同 Win+L），需要重新登录。\n\n" +
            "锁定后：先看副屏是否显示壁纸（时钟画面），再按空格呼出密码框，确认第二个阶段同样铺满。\n\n" +
            "现在锁定？",
            "锁屏测试", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);

        if (confirm != DialogResult.OK)
        {
            SetStatus("已取消锁屏测试。");
            return;
        }

        if (!NativeMethods.Lock())
        {
            SetStatus("调用锁屏失败，请手动按 Win+L 验证。", StatusTone.Warning);
        }
    }

    private void OnDragEnter(object? sender, DragEventArgs e)
    {
        if (_applying)
        {
            e.Effect = DragDropEffects.None;
            return;
        }

        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
        {
            e.Effect = DragDropEffects.Copy;
        }
    }

    private void OnDragDrop(object? sender, DragEventArgs e)
    {
        if (_applying)
        {
            SetStatus("正在应用或重试，完成前不能更换图片。", StatusTone.Warning);
            return;
        }

        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0)
        {
            return;
        }

        if (_mode == SelectionMode.Same)
        {
            SelectImage(primary: true, files[0], syncBoth: true);
            return;
        }

        // 分别设置：拖到哪一屏的预览列，就只换哪一屏；落在空白处不猜测，给出明确提示。
        var point = new Point(e.X, e.Y);
        bool onPrimary = _primaryColumn.RectangleToScreen(_primaryColumn.ClientRectangle).Contains(point);
        bool onSecondary = _secondaryColumn.RectangleToScreen(_secondaryColumn.ClientRectangle).Contains(point);
        if (onSecondary && !onPrimary)
        {
            SelectImage(primary: false, files[0], syncBoth: false);
        }
        else if (onPrimary)
        {
            SelectImage(primary: true, files[0], syncBoth: false);
        }
        else
        {
            SetStatus("分别设置模式下请把图片拖到对应屏幕的预览上，或点该屏下方的「换图」。", StatusTone.Warning);
        }
    }

    // ---------------------------------------------------------------- 辅助

    private void SetStatus(string text, StatusTone tone = StatusTone.Idle)
    {
        _statusLabel.Text = text;
        _statusLabel.ForeColor = tone switch
        {
            StatusTone.Ok => UiTheme.Success,
            StatusTone.Warning => UiTheme.Warning,
            _ => UiTheme.Muted,
        };
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 => $"{bytes / 1024.0 / 1024.0:0.0} MB",
        >= 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B",
    };

    private void CaptureTo(string path)
    {
        CaptureWindow(Handle, Size, path);
    }

    private static void CaptureWindow(IntPtr handle, Size size, string path)
    {
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var bitmap = new Bitmap(size.Width, size.Height);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            IntPtr hdc = graphics.GetHdc();
            bool ok;
            try
            {
                ok = NativeMethods.PrintWindow(handle, hdc, NativeMethods.PrintWindowRenderFullContent);
            }
            finally
            {
                graphics.ReleaseHdc(hdc);
            }

            if (!ok)
            {
                graphics.CopyFromScreen(Point.Empty, Point.Empty, size);
            }
        }

        bitmap.Save(path, ImageFormat.Png);
    }

    private void DisposeImages()
    {
        // 与 CompleteApplyAndRefreshAsync 同序：先断开控件引用，再释放图片。
        _primaryPreview.SetContent(null, null);
        _secondaryPreview.SetContent(null, null);
        _secondaryPasswordPreview.SetContent(null, null);

        ReleaseSelection(_primarySel);
        ReleaseSelection(_secondarySel);
        DisposeCurrentImages();
    }

    private void DisposeCurrentImages()
    {
        _currentPrimaryImage?.Dispose();
        _currentPrimaryImage = null;
        _currentClockImage?.Dispose();
        _currentClockImage = null;
        _currentPasswordImage?.Dispose();
        _currentPasswordImage = null;
        _currentPrimaryError = null;
        _currentClockError = null;
        _currentPasswordError = null;
    }

}
