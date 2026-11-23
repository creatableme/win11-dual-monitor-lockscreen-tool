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

    private string? _imagePath;
    private Image? _sourceImage;
    private Bitmap? _fittedImage;

    // 启动时只读读到的“当前配置”；与 _sourceImage（待应用）分开保存。
    private CurrentConfigSnapshot? _currentSnapshot;
    private Image? _currentPrimaryImage;
    private Image? _currentClockImage;
    private Image? _currentPasswordImage;
    private string? _currentPrimaryError;
    private string? _currentClockError;
    private string? _currentPasswordError;
    private bool _hasPendingSelection;
    private int _configReadGeneration;
    private bool _startupReady;

    // 应用结果按副屏 / 主屏分开记录：副屏写入成功但主屏失败时，界面不重开也能看清各自状态。
    private string? _lastAppliedPath;
    private bool _secondaryAppliedForPending;
    private bool _primaryNeedsRetry;
    private int _primarySetAttempts;

    private readonly ScreenPreview _primaryPreview = new();
    private readonly ScreenPreview _secondaryPreview = new();
    private readonly ScreenPreview _secondaryPasswordPreview = new();
    private readonly Label _primaryState = new();
    private readonly Label _secondaryState = new();
    private readonly LinkLabel _primaryPick = new();
    private readonly LinkLabel _secondaryPick = new();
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

    /// <summary>设计基准尺寸（96 DPI 下的逻辑像素）。AutoScaleMode.Dpi 会按实际 DPI 放大。</summary>
    private static readonly Size DesignClientSize = new(1120, 560);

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
        _context = new ConfigContext(options.ConfigRoot);
        _applyService = new ApplyService(_context);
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
        if (IsDisposed || !IsHandleCreated || WindowState != FormWindowState.Normal)
        {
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
            Size target = new(Math.Min(Width, (int)(workArea.Width * 0.96)), Math.Min(Height, (int)(workArea.Height * 0.94)));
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
        // 缩放前先静默：这段时间里不要再改预览高度，否则每次排版都会被缩放打断重来。
        _guardNotBefore = Environment.TickCount64 + 400;

        SuspendLayout();
        SuspendTree(this);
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

            ResumeTree(this);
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

    /// <summary>缩放期间把整棵控件树的布局都挂起，避免每个子控件各自排一次版。</summary>
    private static void SuspendTree(Control root)
    {
        foreach (Control child in root.Controls)
        {
            child.SuspendLayout();
            SuspendTree(child);
        }
    }

    private static void ResumeTree(Control root)
    {
        foreach (Control child in root.Controls)
        {
            ResumeTree(child);
            child.ResumeLayout(false);
        }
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

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        // 首次显示时窗口已按当前 DPI 缩放，可能超出工作区：先直接校正。
        ClampIfSettled();
        RefreshDisplays();
        UpdateComponentStatus();
        RunStartupCheck();

        if (!string.IsNullOrWhiteSpace(_options.ImagePath))
        {
            LoadImage(_options.ImagePath!);
        }
        else
        {
            _ = RestoreCurrentConfigAsync();
        }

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

        var mode = new Label
        {
            Text = "两屏同图",
            Font = UiTheme.BodyStrong,
            ForeColor = UiTheme.Text,
            AutoSize = true,
            Margin = new Padding(0, 2, 12, 0),
        };
        _toolTip.SetToolTip(mode, "两块屏幕使用同一张原图。分别设置图片将在下一轮提供。");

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

        line.Controls.Add(mode, 0, 0);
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

        LinkLabel pick = isPrimary ? _primaryPick : _secondaryPick;
        pick.Text = "换图";
        pick.AutoSize = true;
        pick.Font = UiTheme.Link;
        pick.LinkColor = UiTheme.Text;
        pick.ActiveLinkColor = UiTheme.Text;
        pick.VisitedLinkColor = UiTheme.Text;
        pick.LinkBehavior = LinkBehavior.HoverUnderline;
        pick.Anchor = AnchorStyles.Right;
        pick.Margin = new Padding(0);
        pick.LinkArea = new LinkArea(0, pick.Text.Length);
        pick.Cursor = Cursors.Hand;
        pick.Click += (_, _) => PickImage();
        _toolTip.SetToolTip(pick, "选择一张原图，同时用于主屏和副屏");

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
        primaryDetail.Text = "应用时自动设置为同一张原图（LockScreen API）";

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
            else if (_hasPendingSelection)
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
        bool simulateNoSecondary = string.Equals(
            _options.TestStartup, "no-secondary", StringComparison.OrdinalIgnoreCase);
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

        _modeLabel.Text = _context.IsTemporary
            ? $"{_context.ModeLabel} · 主屏不改动"
            : $"{_context.ModeLabel} · 主屏自动换图";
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
        if (_hasPendingSelection)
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
            if (IsDisposed || generation != _configReadGeneration || _hasPendingSelection)
            {
                return;
            }
            _configStatus.Text = "当前配置读取失败：" + ex.Message;
            SetStatus("读取当前配置失败；仍可点「换图」选择原图。", StatusTone.Warning);
            return;
        }

        if (IsDisposed || generation != _configReadGeneration || _hasPendingSelection)
        {
            // 读取期间用户已经选了新图：保留“待应用”，不能被旧配置覆盖。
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
        _primaryPreview.EmptyText = snapshot.IsTemporary ? "临时模式不读取主屏" : "未读到主屏锁屏图";
        _secondaryPreview.EmptyText = "未读到时钟阶段图片";
        _secondaryPasswordPreview.EmptyText = "未读到密码框阶段图片";
        _imageName.Text = any ? "当前配置（只读）" : "未读到当前配置";
        _imageMeta.Text = any
            ? "以下是系统当前配置；选择新图片后才进入「待应用」并允许写入"
            : "没有读到可显示的当前配置；仍可选择新图片";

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
                ? "已读取临时配置（主屏不读取）；点「换图」选择一张原图后可应用。"
                : any
                    ? "已读取当前配置（只读）；点「换图」选择一张原图后可应用。"
                    : "没有读到当前配置；点「换图」选择原图，或检查组件配置。";
        SetStatus(status, problem ? StatusTone.Warning : StatusTone.Idle);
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
        if (_secondaryAppliedForPending)
        {
            // 副屏已写入本次图片，但主屏未完成：此时“当前配置”已不是启动时读到的旧值，
            // 不再展示旧快照，避免把应用前的配置当成当前配置。
            _configStatus.Text = "副屏配置已写入本次图片；主屏尚未完成。"
                + Environment.NewLine
                + "主屏重试成功后会重新只读读取当前配置。";
            _toolTip.SetToolTip(_configStatus, _imagePath is null ? string.Empty : _paths.Format(_imagePath));
            return;
        }

        if (_currentSnapshot is null)
        {
            _configStatus.Text = _hasPendingSelection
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
            lines.Add("注意：副屏两阶段当前不是同一张原图，已分别显示；应用后会统一为待应用原图。");
        }
        if (_currentPasswordImage is not null && _secondary is not null
            && (_currentPasswordImage.Width != _secondary.Width || _currentPasswordImage.Height != _secondary.Height))
        {
            lines.Add($"注意：密码框图片为 {_currentPasswordImage.Width}×{_currentPasswordImage.Height}，"
                + $"与副屏 {_secondary.Width}×{_secondary.Height} 不一致。");
        }
        if (_hasPendingSelection && _imagePath is not null)
        {
            lines.Add("待应用：" + Path.GetFileName(_imagePath) + "（尚未写入）");
        }

        _configStatus.Text = string.Join(Environment.NewLine, lines);
        _toolTip.SetToolTip(_configStatus, BuildConfigTooltip());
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
        if (_hasPendingSelection && _sourceImage is not null)
        {
            _primaryState.Text = "待应用";
            _primaryState.ForeColor = UiTheme.Text;
            _primaryPreview.SetContent(_sourceImage, null);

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
                _secondaryState.Text = "待应用";
                _secondaryState.ForeColor = UiTheme.Text;
                _secondaryPreview.SetContent(_sourceImage, _fittedImage);
                _secondaryPasswordPreview.SetContent(null, _fittedImage);
                _secondaryHint.Text = string.Empty;
                _secondaryHint.Visible = false;
            }

            _secondaryPick.Visible = _secondary is not null;

            _imageName.Text = "待应用：" + (_imagePath is null ? "未命名图片" : Path.GetFileName(_imagePath));
            if (_imagePath is not null)
            {
                long bytes = new FileInfo(_imagePath).Length;
                _imageMeta.Text =
                    $"{_sourceImage.Width} × {_sourceImage.Height} · {AspectText.Format(_sourceImage.Width, _sourceImage.Height)} · {FormatSize(bytes)} · 尚未写入";
            }

            _toolTip.SetToolTip(_primaryState, _imagePath is null ? string.Empty : _paths.Format(_imagePath));
            _toolTip.SetToolTip(_primaryPreview, _imagePath is null ? string.Empty : _paths.Format(_imagePath));
            return;
        }

        bool primaryReadable = _currentPrimaryImage is not null;
        bool clockReadable = _currentClockImage is not null;
        bool passwordReadable = _currentPasswordImage is not null;
        bool any = primaryReadable || clockReadable || passwordReadable;
        bool stagesDiffer = _currentSnapshot?.SourceMismatch == true;
        bool temporary = _currentSnapshot?.IsTemporary == true;

        if (temporary)
        {
            _primaryState.Text = "临时模式 · 未读取";
            _primaryState.ForeColor = UiTheme.Subtle;
        }
        else if (primaryReadable)
        {
            _primaryState.Text = "当前壁纸";
            _primaryState.ForeColor = UiTheme.Subtle;
        }
        else
        {
            _primaryState.Text = "无法确认";
            _primaryState.ForeColor = UiTheme.Warning;
        }
        _primaryPreview.SetContent(_currentPrimaryImage, null);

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

        _imageName.Text = any ? "当前壁纸（只读）" : "未读取到当前壁纸";
        _imageMeta.Text = any
            ? "系统当前配置；选择新图片后才进入「待应用」并允许写入"
            : "没有读到可显示的当前壁纸；仍可选择新图片";

        _toolTip.SetToolTip(_primaryState, _currentSnapshot is null ? string.Empty : BuildConfigTooltip());
        _toolTip.SetToolTip(_secondaryState, _currentSnapshot is null ? string.Empty : BuildConfigTooltip());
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

        if (_imagePath is null)
        {
            if (_lastAppliedPath is not null)
            {
                string appliedPath = _context.BuildFittedPath(_secondary, _lastAppliedPath);
                _outputPath.Text = "副屏裁切输出（当前配置）：" + _paths.Format(appliedPath);
                _toolTip.SetToolTip(_outputPath, _paths.Format(appliedPath));
                return;
            }

            _outputPath.Text = "副屏裁切输出：当前配置只读，选择新图片后才生成";
            _toolTip.SetToolTip(_outputPath, string.Empty);
            return;
        }

        string fittedPath = _context.BuildFittedPath(_secondary, _imagePath);
        _outputPath.Text = "副屏裁切输出：" + _paths.Format(fittedPath);
        _toolTip.SetToolTip(_outputPath, _paths.Format(fittedPath));
    }

    private void UpdateActionState()
    {
        bool retryMode = _primaryNeedsRetry
            && _secondaryAppliedForPending
            && _hasPendingSelection
            && _imagePath is not null;

        bool canApply = !_applying
            && _startupReady
            && _hasPendingSelection
            && !_secondaryAppliedForPending
            && _sourceImage is not null
            && _secondary is not null
            && _secondaryCandidates.Count <= 1;

        // 应用/重试期间锁住换图与拖图：等主屏接口返回时旧操作仍在收尾，
        // 这时换图会被完成逻辑误当成“本次待应用”清掉。
        _primaryPick.Enabled = !_applying;
        _secondaryPick.Enabled = !_applying;
        AllowDrop = !_applying;

        _applyButton.Text = retryMode
            ? "重试主屏"
            : _secondaryAppliedForPending ? "副屏已应用" : "应用";
        _applyButton.Enabled = !_applying && (retryMode || canApply);
    }

    private void RegenerateFitted()
    {
        _fittedImage?.Dispose();
        _fittedImage = null;

        if (_sourceImage is null || _secondary is null)
        {
            return;
        }

        try
        {
            _fittedImage = WallpaperFit.RenderFitted(_sourceImage, _secondary.Width, _secondary.Height);
        }
        catch (Exception ex)
        {
            SetStatus("生成副屏预览失败：" + ex.Message, StatusTone.Warning);
        }
    }

    // ---------------------------------------------------------------- 交互

    private void PickImage()
    {
        if (_applying)
        {
            SetStatus("正在应用或重试主屏，完成前不能更换图片。", StatusTone.Warning);
            return;
        }

        using var dialog = new OpenFileDialog
        {
            Title = "选择壁纸原图",
            Filter = "图片 (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tiff)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tiff|所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            LoadImage(dialog.FileName);
        }
    }

    private void LoadImage(string path)
    {
        if (_applying)
        {
            // 拖图/程序化选图也走这里；按钮禁用只是第一层，这里再兜一层。
            SetStatus("正在应用或重试主屏，完成前不能更换图片。", StatusTone.Warning);
            return;
        }

        Image loaded;
        try
        {
            loaded = WallpaperFit.LoadUnlocked(path);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "无法读取这张图片：\n" + ex.Message, "图片读取失败",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            SetStatus("图片读取失败，未改变任何设置。", StatusTone.Warning);
            return;
        }

        _sourceImage?.Dispose();
        _sourceImage = loaded;
        _imagePath = Path.GetFullPath(path);
        _hasPendingSelection = true;
        _configReadGeneration++;

        // 新选图片重新走完整流程：上一次“副屏已应用 / 主屏待重试”的状态不再适用。
        _secondaryAppliedForPending = false;
        _primaryNeedsRetry = false;
        _primarySetAttempts = 0;
        _applyButton.Text = "应用";
        _applyResults.Visible = false;

        _imageName.Text = "待应用：" + Path.GetFileName(_imagePath);
        _toolTip.SetToolTip(_imageName, _paths.Format(_imagePath));

        long bytes = new FileInfo(_imagePath).Length;
        _imageMeta.Text =
            $"{_sourceImage.Width} × {_sourceImage.Height} · {AspectText.Format(_sourceImage.Width, _sourceImage.Height)} · {FormatSize(bytes)} · 尚未写入";

        RegenerateFitted();
        UpdatePreviewContent();
        UpdateOutputPath();
        UpdateConfigStatus();
        UpdateActionState();
        SetStatus(
            _startupReady
                ? $"已载入 {Path.GetFileName(_imagePath)}（待应用，尚未写入），确认预览后点「应用」。"
                : $"已载入 {Path.GetFileName(_imagePath)}（待应用，尚未写入）；当前环境未就绪，请按顶部提示处理后点「重新检查环境」。",
            _startupReady ? StatusTone.Idle : StatusTone.Warning);

        // 选图后状态行与诊断内容会变高，补一次停稳布局。
        ApplySettledLayout();
    }

    private void OnApplyButtonClicked()
    {
        if (_primaryNeedsRetry && _secondaryAppliedForPending)
        {
            _ = RetryPrimaryAsync();
            return;
        }

        ApplyToBothScreens();
    }

    private async void ApplyToBothScreens()
    {
        if (_applying)
        {
            return;
        }

        if (_sourceImage is null || _imagePath is null)
        {
            SetStatus("请先选择一张原图。", StatusTone.Warning);
            return;
        }

        IReadOnlyList<string> problems = _applyService.Preflight(_secondary, _secondaryCandidates);
        if (problems.Count > 0)
        {
            MessageBox.Show(this,
                "应用前检查未通过，未写入任何配置：\n\n· " + string.Join("\n· ", problems),
                "无法应用", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            SetStatus("应用前检查未通过，未写入任何配置。", StatusTone.Warning);
            return;
        }

        ApplyPlan? plan = _applyService.BuildPlan(_imagePath, _secondary!);
        if (plan is null)
        {
            SetStatus("无法读取原图，已中止。", StatusTone.Warning);
            return;
        }

        using (var dialog = new ConfirmDialog(plan, _context.IsTemporary, _paths))
        {
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                SetStatus("已取消，未写入任何配置。");
                return;
            }
        }

        _applying = true;
        _applyButton.Enabled = false;
        _lockButton.Enabled = false;
        UpdateActionState();

        try
        {
            ApplyOutcome outcome;
            UseWaitCursor = true;
            try
            {
                outcome = _applyService.Apply(plan, _ => true);
            }
            finally
            {
                UseWaitCursor = false;
            }

            UpdateComponentStatus();
            UpdateOutputPath();

            bool temporary = _context.IsTemporary;
            PrimarySetResult? primary = null;
            if (outcome.Success)
            {
                // 临时配置默认不碰真实主屏；只有显式测试开关才模拟主屏结果。
                if (!temporary || _options.PrimarySetTestMode is not null)
                {
                    primary = await RunPrimarySetAsync(plan.SourceImagePath);
                    if (IsDisposed)
                    {
                        return;
                    }
                }
            }

            if (outcome.Cancelled)
            {
                bool needsAttention = outcome.NotRestored.Count > 0 || outcome.NeedsManualCheck.Count > 0;
                SetStatus(outcome.Summary, needsAttention ? StatusTone.Warning : StatusTone.Idle);
                SetApplyResults(
                    needsAttention ? "副屏：未完成，需人工检查" : "副屏：未应用（已取消）",
                    "主屏：未尝试",
                    needsAttention ? StatusTone.Warning : StatusTone.Idle,
                    StatusTone.Idle);

                string body = outcome.Summary;
                if (outcome.NotRestored.Count > 0)
                {
                    body += "\n\n以下配置未能恢复，请手动检查：\n· " + string.Join("\n· ", outcome.NotRestored);
                }
                if (outcome.NeedsManualCheck.Count > 0)
                {
                    body += "\n\n以下配置状态无法确认，请人工检查：\n· " + string.Join("\n· ", outcome.NeedsManualCheck);
                }

                MessageBox.Show(this, body, needsAttention ? "已取消，但有未恢复的配置" : "已取消",
                    MessageBoxButtons.OK, needsAttention ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
                return;
            }

            if (outcome.Success)
            {
                var messages = new List<string>();
                string? dialogTitle = null;
                MessageBoxIcon dialogIcon = MessageBoxIcon.Information;

                if (temporary && primary is null)
                {
                    // 临时配置只验证副屏，绝不碰真实主屏锁屏图。
                    _primaryApiBadge.Text = "临时跳过";
                    _primaryApiBadge.ForeColor = UiTheme.Idle;
                    SetApplyResults(
                        "副屏：已应用（临时验证）",
                        "主屏：临时配置跳过",
                        StatusTone.Ok,
                        StatusTone.Idle);

                    await CompleteApplyAndRefreshAsync(
                        "已应用：副屏配置已生效（临时模式未改主屏）；界面已刷新为当前配置。");
                }
                else if (primary is { State: PrimarySetState.Success })
                {
                    _primaryApiBadge.Text = "已同步";
                    _primaryApiBadge.ForeColor = UiTheme.Success;
                    SetApplyResults("副屏：已应用", "主屏：已同步", StatusTone.Ok, StatusTone.Ok);

                    await CompleteApplyAndRefreshAsync(
                        "已应用：副屏与主屏均已生效；界面已刷新为当前配置。");
                }
                else
                {
                    // 副屏成功、主屏未完成：保留本次待应用图片与“重试主屏”入口，
                    // 不清空预览，也不谎报整体成功。
                    bool unconfirmed = primary is { State: PrimarySetState.Unconfirmed };
                    _secondaryAppliedForPending = true;
                    _primaryNeedsRetry = true;
                    _primaryApiBadge.Text = unconfirmed ? "待确认" : "设置失败";
                    _primaryApiBadge.ForeColor = UiTheme.Warning;
                    SetApplyResults(
                        "副屏：已应用（时钟原图 / 密码框裁切副本）",
                        unconfirmed ? "主屏：待确认（可重试）" : "主屏：设置失败（可重试）",
                        StatusTone.Ok,
                        StatusTone.Warning);

                    _imageName.Text = "已应用副屏，主屏待重试：" + Path.GetFileName(_imagePath);
                    _imageMeta.Text = "副屏配置已写入；主屏未完成，点「重试主屏」不会重写副屏";
                    UpdateConfigStatus();
                    UpdateActionState();
                    SetStatus(
                        unconfirmed
                            ? "副屏已应用；主屏待确认，可点「重试主屏」。"
                            : "副屏已应用；主屏设置失败，可点「重试主屏」。",
                        StatusTone.Warning);

                    dialogTitle = unconfirmed ? "副屏已应用，主屏待确认" : "副屏已应用，主屏未完成";
                    dialogIcon = MessageBoxIcon.Warning;
                    messages.Add((primary?.Message ?? "主屏接口没有返回结果")
                        + "\n" + (primary?.Detail ?? string.Empty)
                        + "\n\n副屏配置已经生效；点「重试主屏」只重试主屏，不会重写副屏。"
                        + "也可以在「设置 → 个性化 → 锁屏界面」手动选择同一张原图。");
                }

                messages.AddRange(outcome.Warnings);
                if (messages.Count > 0)
                {
                    MessageBox.Show(this, string.Join("\n\n", messages),
                        dialogTitle ?? "应用成功，但有提醒",
                        MessageBoxButtons.OK,
                        dialogTitle is null ? MessageBoxIcon.Information : dialogIcon);
                }
            }
            else
            {
                bool needsAttention = outcome.NotRestored.Count > 0 || outcome.NeedsManualCheck.Count > 0;
                SetStatus(outcome.Summary, StatusTone.Warning);
                SetApplyResults(
                    needsAttention ? "副屏：未完成，需人工检查" : "副屏：未应用（已回滚）",
                    "主屏：未尝试（副屏未成功）",
                    needsAttention ? StatusTone.Warning : StatusTone.Idle,
                    StatusTone.Idle);

                string body = outcome.Summary;
                if (outcome.NotRestored.Count > 0)
                {
                    body += "\n\n以下配置未能恢复，请手动检查：\n· " + string.Join("\n· ", outcome.NotRestored);
                }
                if (outcome.NeedsManualCheck.Count > 0)
                {
                    body += "\n\n以下配置读不到或状态无法确认，请人工检查：\n· " + string.Join("\n· ", outcome.NeedsManualCheck);
                }
                if (outcome.Steps.Count > 0)
                {
                    body += "\n\n" + string.Join("\n", outcome.Steps);
                }
                MessageBox.Show(this, body, "应用未完成", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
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
            }
        }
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
    /// 调用主屏设置。临时配置目录下可用 --primary-set-test 模拟失败/待确认，
    /// 只影响界面状态机验证，不会调用真实锁屏接口。
    /// </summary>
    private async Task<PrimarySetResult> RunPrimarySetAsync(string imagePath)
    {
        UseWaitCursor = true;
        try
        {
            string? testMode = _context.IsTemporary ? _options.PrimarySetTestMode : null;
            if (!string.IsNullOrWhiteSpace(testMode))
            {
                _primarySetAttempts++;
                ScheduleTestSelectionDuringApply();
                await Task.Delay(Math.Max(0, _options.PrimarySetDelayMs));
                return SimulatePrimaryResult(testMode!, _primarySetAttempts);
            }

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

    private static PrimarySetResult SimulatePrimaryResult(string mode, int attempt)    {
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

    /// <summary>
    /// 副屏已写入、主屏失败或待确认时的重试入口：只重试主屏，不重写副屏配置。
    /// </summary>
    private async Task RetryPrimaryAsync()
    {
        if (_applying || !_primaryNeedsRetry || !_secondaryAppliedForPending || _imagePath is null)
        {
            return;
        }

        _applying = true;
        _applyButton.Enabled = false;
        _lockButton.Enabled = false;
        UpdateActionState();

        try
        {
            PrimarySetResult result = await RunPrimarySetAsync(_imagePath);
            if (IsDisposed)
            {
                return;
            }

            if (result.IsSuccess)
            {
                _primaryApiBadge.Text = "已同步";
                _primaryApiBadge.ForeColor = UiTheme.Success;
                SetApplyResults("副屏：已应用", "主屏：已同步（重试）", StatusTone.Ok, StatusTone.Ok);
                await CompleteApplyAndRefreshAsync(
                    "主屏重试成功：副屏与主屏均已生效；界面已刷新为当前配置。");
                return;
            }

            _primaryApiBadge.Text = result.IsUnconfirmed ? "待确认" : "设置失败";
            _primaryApiBadge.ForeColor = UiTheme.Warning;
            SetApplyResults(
                "副屏：已应用",
                result.IsUnconfirmed ? "主屏：仍待确认（可重试）" : "主屏：重试失败（可重试）",
                StatusTone.Ok,
                StatusTone.Warning);
            SetStatus(
                (result.IsUnconfirmed ? "主屏仍未确认：" : "主屏重试失败：")
                + result.Message + "。可再次点「重试主屏」。",
                StatusTone.Warning);
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
            {
                SetStatus("重试主屏时出现异常：" + ex.Message + "；可再次点「重试主屏」。", StatusTone.Warning);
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
            }
        }
    }

    /// <summary>
    /// 应用全部完成后：清除「待应用」，释放待应用图片，再只读刷新当前配置。
    /// 不关闭窗口、不重开界面。
    /// </summary>
    private async Task CompleteApplyAndRefreshAsync(string successStatus)
    {
        _lastAppliedPath = _imagePath;
        _hasPendingSelection = false;
        _secondaryAppliedForPending = false;
        _primaryNeedsRetry = false;

        // 先解除三个预览控件对图片的引用，再释放；否则读回期间的重绘会碰到
        // 已释放的 Image。随后主动重绘一次，把“读回期间重绘”变成每次应用都会走的路径。
        _primaryPreview.SetContent(null, null);
        _secondaryPreview.SetContent(null, null);
        _secondaryPasswordPreview.SetContent(null, null);
        Invalidate(true);
        Update();

        _fittedImage?.Dispose();
        _fittedImage = null;
        _sourceImage?.Dispose();
        _sourceImage = null;
        _imagePath = null;

        // 先让界面脱离「待应用」，再异步读回；读回期间也不会闪回旧图片。
        _imageName.Text = "当前配置（只读）";
        _imageMeta.Text = "以下是系统当前配置；选择新图片后才进入「待应用」并允许写入";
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
            SetStatus("正在应用或重试主屏，完成前不能更换图片。", StatusTone.Warning);
            return;
        }

        if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            LoadImage(files[0]);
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

        _sourceImage?.Dispose();
        _sourceImage = null;
        _fittedImage?.Dispose();
        _fittedImage = null;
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
