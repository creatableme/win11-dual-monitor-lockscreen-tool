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

    // 应用结果按副屏 / 主屏分开记录：副屏写入成功但主屏失败时，界面不重开也能看清各自状态。
    private string? _lastAppliedPath;
    private bool _secondaryAppliedForPending;
    private bool _primaryNeedsRetry;
    private int _primarySetAttempts;

    private readonly ScreenPreview _primaryPreview = new();
    private readonly ScreenPreview _secondaryPreview = new();
    private readonly ScreenPreview _secondaryPasswordPreview = new();
    private readonly TableLayoutPanel _secondaryStageRow = new();
    private readonly Label _primaryInfo = new();
    private readonly Label _secondaryInfo = new();
    private readonly Label _displaySummary = new();

    private readonly Label _imageName = new();
    private readonly Label _imageMeta = new();
    private readonly Label _configStatus = new();
    private readonly Label _fitHint = new();
    private readonly Label _outputPath = new();
    private readonly TableLayoutPanel _applyResults = new();
    private readonly Label _resultSecondary = new();
    private readonly Label _resultPrimary = new();
    private readonly RoundedButton _pickButton = new();
    private readonly RoundedButton _applyButton = new();
    private readonly RoundedButton _retryPrimaryButton = new();
    private readonly RoundedButton _lockButton = new();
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
    private Control? _statusBar;

    /// <summary>窗口校正的防抖计时器：动作停止后才动窗口，拖动过程中不触发。</summary>
    private readonly System.Windows.Forms.Timer _windowGuard = new() { Interval = 180 };
    private bool _adjustingWindow;
    private bool _wasMaximized;
    private bool _applying;
    private long _guardNotBefore;

    /// <summary>设计基准尺寸（96 DPI 下的逻辑像素）。AutoScaleMode.Dpi 会按实际 DPI 放大。</summary>
    private static readonly Size DesignClientSize = new(1120, 760);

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

        Text = "Windows 11 双屏锁屏壁纸";
        Font = UiTheme.Body;
        BackColor = UiTheme.Background;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = DesignClientSize;
        MinimumSize = new Size(780, 420);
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

        // 最大化还原后窗口会回到最大化前的尺寸；此外 DPI 缩放可能晚于布局一步落地，
        // 这两种情况都复核一遍，只有真的超出工作区才排队校正（不溢出就完全不碰窗口）。
        bool restored = _wasMaximized;
        _wasMaximized = false;
        if (restored || !FitsCurrentWorkArea())
        {
            ScheduleWindowGuard();
        }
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

    private bool FitsCurrentWorkArea()
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return true;
        }

        Rectangle workArea = (Screen.FromControl(this) ?? Screen.PrimaryScreen)!.WorkingArea;
        return Left >= workArea.Left && Top >= workArea.Top
            && Right <= workArea.Right && Bottom <= workArea.Bottom;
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
    }

    // ---------------------------------------------------------------- 界面构建

    private void BuildUi()
    {
        _statusBar = BuildStatusBar();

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
            Padding = new Padding(20, 6, 20, 10),
        };
        _content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _content.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _content.Controls.Add(BuildHeader(), 0, 0);
        _content.Controls.Add(BuildMonitorRow(), 0, 1);
        _content.Controls.Add(BuildBottomRow(), 0, 2);

        _scroll.Controls.Add(_content);

        Controls.Add(_scroll);
        Controls.Add(_statusBar);
    }

    /// <summary>
    /// 停稳后一次性做完「窗口落位 + 预览高度同步」。
    /// 改预览高度会让 AutoSize 容器重新测量子控件，走一次正常的布局级联；
    /// 不能把整棵树挂起——挂起期间 AutoSize 不会重新测量，预览会被父容器按旧高度裁掉。
    /// 只由状态变化（最大化 / 还原 / 拖边结束 / 跨屏缩放 / 初次显示）触发，
    /// 不挂在 Resize 上，避免退回每次缩放都重排的旧逻辑。
    /// </summary>
    private void ApplySettledLayout()
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        ClampIfSettled();
        SyncPreviewHeightCore();
    }

    /// <summary>
    /// 预览高度自适应：窗口富余时放大（填满），空间不足时回到基准高度，
    /// 这时由滚动容器出滚动条——内容不会被压缩或裁切。
    /// 内容高度交给 TableLayoutPanel(Dock=Top + AutoSize) 自己算，避免手工测量的偏差。
    /// </summary>
    private void SyncPreviewHeightCore()
    {
        double scale = DeviceDpi / 96.0;
        // 显示应用结果时底部卡片会多出两行，预览基准高度相应让位，避免结果被状态栏挡住。
        int basePreview = _applyResults.Visible ? 168 : 210;
        int minPreview = (int)Math.Round(basePreview * scale);
        int maxPreview = (int)Math.Round(520 * scale);

        int slack = _scroll!.ClientSize.Height - _content!.Height;
        int target = Math.Clamp(_primaryPreview.Height + slack, minPreview, maxPreview);

        // 死区，避免"改高度→重排→再改高度"来回抖动。
        if (Math.Abs(target - _primaryPreview.Height) >= 4)
        {
            _primaryPreview.Height = target;
            _secondaryPreview.Height = target;
            _secondaryPasswordPreview.Height = target;
        }

    }

    private Control BuildHeader()
    {
        var head = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 3,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = UiTheme.Background,
            Margin = new Padding(0, 0, 0, 8),
        };
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        head.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        head.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        head.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var title = new Label
        {
            Text = "双屏锁屏壁纸",
            Font = UiTheme.Title,
            ForeColor = UiTheme.Text,
            AutoSize = true,
            Margin = new Padding(2, 0, 0, 2),
        };
        var subtitle = new Label
        {
            Text = "Windows 11 · 扩展显示 · 时钟画面与密码框画面，副屏都要铺满",
            Font = UiTheme.Small,
            ForeColor = UiTheme.Muted,
            AutoSize = true,
            Margin = new Padding(4, 0, 0, 0),
        };

        _displaySummary.AutoSize = true;
        _displaySummary.Font = UiTheme.Small;
        _displaySummary.ForeColor = UiTheme.Idle;
        _displaySummary.Text = "检测显示器…";
        _displaySummary.Margin = new Padding(4, 2, 0, 0);

        head.Controls.Add(title, 0, 0);
        head.Controls.Add(subtitle, 0, 1);
        head.Controls.Add(_displaySummary, 0, 2);
        return head;
    }

    private Control BuildMonitorRow()
    {
        var row = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = UiTheme.Background,
            Margin = new Padding(0, 0, 0, 8),
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        CardPanel primaryCard = BuildMonitorCard(isPrimary: true);
        primaryCard.Margin = new Padding(0, 0, 6, 0);
        CardPanel secondaryCard = BuildMonitorCard(isPrimary: false);
        secondaryCard.Margin = new Padding(6, 0, 0, 0);

        row.Controls.Add(primaryCard, 0, 0);
        row.Controls.Add(secondaryCard, 1, 0);
        return row;
    }

    private CardPanel BuildMonitorCard(bool isPrimary)
    {
        var card = new CardPanel
        {
            Dock = DockStyle.Top,
            Header = isPrimary ? "主屏" : "副屏",
            HeaderHint = isPrimary
                ? "Windows 原生锁屏 · 自动换图"
                : "时钟 / 密码框两阶段 · 当前配置只读",
        };

        ScreenPreview preview = isPrimary ? _primaryPreview : _secondaryPreview;
        preview.Height = 210;
        preview.Margin = new Padding(0, 0, 0, 8);
        preview.Badge = isPrimary ? "原图 · 居中填充" : "当前 · 时钟阶段";
        preview.EmptyText = isPrimary ? "未读到主屏锁屏图" : "未读到时钟阶段图片";
        preview.MissingText = isPrimary ? "未检测到显示器" : "未检测到副屏";

        Label info = isPrimary ? _primaryInfo : _secondaryInfo;
        info.AutoSize = true;
        info.Font = UiTheme.Small;
        info.ForeColor = UiTheme.Muted;
        info.Margin = new Padding(2, 0, 0, 0);
        info.Text = "检测中…";

        if (isPrimary)
        {
            card.AddRow(preview);
        }
        else
        {
            _secondaryPasswordPreview.Height = 210;
            _secondaryPasswordPreview.Margin = new Padding(0, 0, 0, 8);
            _secondaryPasswordPreview.Badge = "当前 · 密码框阶段";
            _secondaryPasswordPreview.EmptyText = "未读到密码框阶段图片";
            _secondaryPasswordPreview.MissingText = "未检测到副屏";
            _secondaryPasswordPreview.Visible = false;

            _secondaryStageRow.ColumnCount = 2;
            _secondaryStageRow.RowCount = 1;
            _secondaryStageRow.Dock = DockStyle.Top;
            _secondaryStageRow.AutoSize = true;
            _secondaryStageRow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _secondaryStageRow.BackColor = UiTheme.Surface;
            _secondaryStageRow.Margin = new Padding(0);
            _secondaryStageRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _secondaryStageRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _secondaryStageRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 0));
            preview.Dock = DockStyle.Fill;
            _secondaryPasswordPreview.Dock = DockStyle.Fill;
            _secondaryStageRow.Controls.Add(preview, 0, 0);
            _secondaryStageRow.Controls.Add(_secondaryPasswordPreview, 1, 0);
            _secondaryStageRow.SetColumnSpan(preview, 2);
            card.AddRow(_secondaryStageRow);
        }

        card.AddRow(info);
        return card;
    }

    private Control BuildBottomRow()
    {
        var row = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = UiTheme.Background,
            Margin = new Padding(0),
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        CardPanel wallpaperCard = BuildWallpaperCard();
        wallpaperCard.Margin = new Padding(0, 0, 6, 0);
        CardPanel componentCard = BuildComponentCard();
        componentCard.Margin = new Padding(6, 0, 0, 0);

        row.Controls.Add(wallpaperCard, 0, 0);
        row.Controls.Add(componentCard, 1, 0);
        return row;
    }

    private CardPanel BuildWallpaperCard()
    {
        var card = new CardPanel
        {
            Dock = DockStyle.Top,
            Header = "壁纸与输出",
            HeaderHint = "一张原图同时供两个阶段使用，副屏另存一份裁切副本",
        };

        var pickRow = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0, 0, 0, 4),
        };
        pickRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pickRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pickRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _pickButton.Text = "选择图片…";
        _pickButton.Filled = false;
        _pickButton.Width = 96;
        _pickButton.Height = 32;
        _pickButton.Margin = new Padding(0, 0, 10, 0);
        _pickButton.Click += (_, _) => PickImage();

        _imageName.AutoSize = true;
        _imageName.Dock = DockStyle.Fill;
        _imageName.TextAlign = ContentAlignment.MiddleLeft;
        _imageName.Font = UiTheme.BodyStrong;
        _imageName.ForeColor = UiTheme.Text;
        _imageName.Text = "未选择图片";
        _imageName.Margin = new Padding(0);

        pickRow.Controls.Add(_pickButton, 0, 0);
        pickRow.Controls.Add(_imageName, 1, 0);

        _imageMeta.AutoSize = true;
        _imageMeta.Font = UiTheme.Small;
        _imageMeta.ForeColor = UiTheme.Muted;
        _imageMeta.Text = "打开界面只读读取；选择新图片后才写入";
        _imageMeta.Margin = new Padding(0, 0, 0, 2);

        _configStatus.AutoSize = true;
        _configStatus.MaximumSize = new Size(540, 0);
        _configStatus.Font = UiTheme.Small;
        _configStatus.ForeColor = UiTheme.Muted;
        _configStatus.Text = "当前配置：启动时只读读取…";
        _configStatus.Margin = new Padding(0, 0, 0, 6);

        _outputPath.AutoSize = true;
        _outputPath.Font = UiTheme.Small;
        _outputPath.ForeColor = UiTheme.Muted;
        _outputPath.Text = "副屏裁切输出：—";
        _outputPath.Margin = new Padding(0, 0, 0, 8);

        // 应用结果分两行：副屏与主屏各自独立，避免“副屏成功、主屏失败”被一句总述掩盖。
        _applyResults.ColumnCount = 1;
        _applyResults.RowCount = 2;
        _applyResults.Dock = DockStyle.Top;
        _applyResults.AutoSize = true;
        _applyResults.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _applyResults.BackColor = UiTheme.Surface;
        _applyResults.Margin = new Padding(0, 0, 0, 8);
        _applyResults.Visible = false;
        _applyResults.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _applyResults.RowStyles.Add(new RowStyle(SizeType.AutoSize));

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

        _applyResults.Controls.Add(_resultSecondary, 0, 0);
        _applyResults.Controls.Add(_resultPrimary, 0, 1);

        var actions = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0),
            WrapContents = false,
        };

        _applyButton.Text = "应用到双屏";
        _applyButton.Width = 118;
        _applyButton.Height = 34;
        _applyButton.Filled = true;
        _applyButton.Enabled = false;
        _applyButton.Margin = new Padding(0, 0, 8, 0);
        _applyButton.Click += (_, _) => ApplyToBothScreens();

        _retryPrimaryButton.Text = "重试主屏";
        _retryPrimaryButton.Width = 98;
        _retryPrimaryButton.Height = 34;
        _retryPrimaryButton.Filled = true;
        _retryPrimaryButton.Visible = false;
        _retryPrimaryButton.Margin = new Padding(0, 0, 8, 0);
        _retryPrimaryButton.Click += (_, _) => _ = RetryPrimaryAsync();

        _lockButton.Text = "锁屏测试";
        _lockButton.Width = 94;
        _lockButton.Height = 34;
        _lockButton.Filled = false;
        _lockButton.Margin = new Padding(0, 0, 8, 0);
        _lockButton.Click += (_, _) => RunLockScreenTest();

        var refreshButton = new RoundedButton { Text = "刷新显示器", Width = 98, Height = 34, Filled = false };
        refreshButton.Click += (_, _) =>
        {
            RefreshDisplays();
            UpdateComponentStatus();
            if (_hasPendingSelection)
            {
                SetStatus("已重新读取显示器信息；待应用图片保持不变。");
            }
            else
            {
                _ = RestoreCurrentConfigAsync();
            }
        };

        actions.Controls.Add(_applyButton);
        actions.Controls.Add(_retryPrimaryButton);
        actions.Controls.Add(_lockButton);
        actions.Controls.Add(refreshButton);

        _fitHint.AutoSize = true;
        _fitHint.Font = UiTheme.Small;
        _fitHint.ForeColor = UiTheme.Idle;
        _fitHint.Text = "裁切算法与 Export-FittedWallpaper.ps1 一致：等比放大到刚好覆盖副屏，再居中裁掉溢出部分。";
        _fitHint.Margin = new Padding(0, 0, 0, 8);
        _fitHint.Visible = false;

        card.AddRow(pickRow);
        card.AddRow(_imageMeta);
        card.AddRow(_configStatus);
        card.AddRow(_outputPath);
        card.AddRow(_applyResults);
        card.AddRow(_fitHint);
        card.AddRow(actions);
        return card;
    }

    private CardPanel BuildComponentCard()
    {
        var card = new CardPanel
        {
            Dock = DockStyle.Top,
            Header = "组件状态",
            HeaderHint = "只读检测，本工具不会启动或修改这两个上游程序",
        };

        card.AddRow(BuildComponentRow(_microDot, MicrozelloConfig.ComponentName, _microBadge, _microDetail,
            "刚锁屏的时钟画面：该程序用原图自己居中裁切并铺满副屏。"));
        card.AddRow(BuildComponentRow(_voidDot, VoidVolkerConfig.ComponentName, _voidBadge, _voidDetail,
            "呼出密码框后的画面：该程序用裁切成副屏比例的副本，避免等比缩放黑边。"));

        var primaryBlock = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 2,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0, 2, 0, 0),
        };
        primaryBlock.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        primaryBlock.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        primaryBlock.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var primaryDetail = new Label();
        TableLayoutPanel primaryRow = BuildComponentRow(new StatusDot(), "主屏锁屏图（Windows 原生）", _primaryApiBadge, primaryDetail,
            "主屏由 Windows 锁屏界面绘制，应用时由本工具自动设置为同一张原图。");
        _primaryApiBadge.Text = "未验证";
        _primaryApiBadge.ForeColor = UiTheme.Idle;
        primaryDetail.Text = "应用时自动设置为同一张原图（LockScreen API）";

        var primaryActions = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            BackColor = UiTheme.Surface,
            Margin = new Padding(20, 6, 0, 0),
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

        primaryActions.Controls.Add(_primaryProbeButton);
        primaryActions.Controls.Add(_primarySettingsButton);

        primaryBlock.Controls.Add(primaryRow, 0, 0);
        primaryBlock.Controls.Add(primaryActions, 0, 1);
        card.AddRow(primaryBlock);

        return card;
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
            BackColor = UiTheme.Surface,
            Margin = new Padding(0, 0, 0, 8),
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 22));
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

    private Control BuildStatusBar()
    {
        var bar = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 30,
            BackColor = UiTheme.Background,
            Padding = new Padding(20, 0, 20, 0),
        };
        bar.Paint += (_, e) =>
        {
            using var pen = new Pen(UiTheme.Border);
            e.Graphics.DrawLine(pen, 0, 0, bar.Width, 0);
        };

        _statusLabel.AutoSize = false;
        _statusLabel.Dock = DockStyle.Fill;
        _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
        _statusLabel.Font = UiTheme.Small;
        _statusLabel.ForeColor = UiTheme.Muted;
        _statusLabel.AutoEllipsis = true;
        _statusLabel.Padding = new Padding(2, 0, 8, 0);
        _statusLabel.Text = "就绪";

        _modeLabel.AutoSize = false;
        _modeLabel.Dock = DockStyle.Right;
        _modeLabel.Width = 220;
        _modeLabel.TextAlign = ContentAlignment.MiddleRight;
        _modeLabel.Font = UiTheme.Small;
        _modeLabel.ForeColor = UiTheme.Idle;
        _modeLabel.AutoEllipsis = true;

        bar.Controls.Add(_statusLabel);
        bar.Controls.Add(_modeLabel);
        return bar;
    }

    // ---------------------------------------------------------------- 数据刷新

    private void RefreshDisplays()
    {
        _displays = DisplayLayout.Load();
        (_primary, _secondary, _secondaryCandidates) = DisplayLayout.Split(_displays);

        _primaryPreview.Display = _primary;
        _secondaryPreview.Display = _secondary;
        _secondaryPasswordPreview.Display = _secondary;

        _primaryInfo.Text = _primary is null
            ? "未检测到显示器"
            : $"{_primary.Title} · {_primary.Summary}  ·  {_primary.ConfigKey}";

        if (_secondary is null)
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

        _displaySummary.Text = _displays.Count == 0
            ? "未检测到显示器"
            : $"{_displays.Count} 台显示器 · {(_displays.Count > 1 ? "扩展模式" : "单屏模式")} · {ComponentInspector.DescribeWindows()}";

        RegenerateFitted();
        UpdatePreviewContent();
        UpdateOutputPath();
        UpdateActionState();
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
            SetStatus("读取当前配置失败；仍可选择新图片。", StatusTone.Warning);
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

        bool problem = snapshot.Primary.Error is not null
            || snapshot.Clock.Error is not null
            || snapshot.Password.Error is not null
            || primaryError is not null
            || clockError is not null
            || passwordError is not null;
        SetStatus(
            snapshot.IsTemporary
                ? "已读取临时配置（主屏不读取）；选择新图片后可应用。"
                : any
                    ? "已读取当前配置（只读）；选择新图片后可应用。"
                    : "没有读到当前配置；请选择新图片或检查组件配置。",
            problem && !snapshot.IsTemporary ? StatusTone.Warning : StatusTone.Idle);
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
        _fitHint.Visible = _hasPendingSelection;
        if (_hasPendingSelection && _sourceImage is not null)
        {
            _primaryPreview.Badge = "待应用 · 原图";
            _secondaryPreview.Badge = "待应用 · 裁切副本";
            _primaryPreview.SetContent(_sourceImage, null);
            _secondaryPreview.SetContent(_secondary is null ? null : _sourceImage, _secondary is null ? null : _fittedImage);
            ShowSecondaryPasswordPreview(false);
            return;
        }

        _primaryPreview.Badge = _currentPrimaryImage is not null
            ? "当前配置"
            : _currentSnapshot?.IsTemporary == true ? "临时跳过" : "未读到";
        _primaryPreview.SetContent(_currentPrimaryImage, null);

        bool showTwo = _currentSnapshot?.StagesDiffer == true;
        _secondaryPreview.Badge = _currentSnapshot is null
            ? "未读到"
            : showTwo ? "当前 · 时钟阶段" : "当前配置";
        _secondaryPreview.SetContent(_currentClockImage, null);

        _secondaryPasswordPreview.Badge = "当前 · 密码框阶段";
        _secondaryPasswordPreview.SetContent(null, _currentPasswordImage);
        ShowSecondaryPasswordPreview(showTwo);
    }

    private void ShowSecondaryPasswordPreview(bool show)
    {
        _secondaryPasswordPreview.Visible = show;
        _secondaryStageRow.SetColumnSpan(_secondaryPreview, show ? 1 : 2);
        if (_secondaryStageRow.ColumnStyles.Count >= 2)
        {
            _secondaryStageRow.ColumnStyles[0].Width = show ? 50F : 100F;
            _secondaryStageRow.ColumnStyles[1].Width = show ? 50F : 0F;
        }
        _secondaryStageRow.PerformLayout();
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
        bool canApply = !_applying
            && _hasPendingSelection
            && !_secondaryAppliedForPending
            && _sourceImage is not null
            && _secondary is not null
            && _secondaryCandidates.Count <= 1;
        _applyButton.Enabled = canApply;

        // 应用/重试期间锁住选图与拖图：等主屏接口返回时旧操作仍在收尾，
        // 这时换图会被完成逻辑误当成“本次待应用”清掉。
        _pickButton.Enabled = !_applying;
        AllowDrop = !_applying;

        _retryPrimaryButton.Visible = _primaryNeedsRetry && _hasPendingSelection;
        _retryPrimaryButton.Enabled = !_applying
            && _primaryNeedsRetry
            && _hasPendingSelection
            && _imagePath is not null;
        _applyButton.Text = _secondaryAppliedForPending ? "副屏已应用" : "应用到双屏";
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
        _applyButton.Text = "应用到双屏";
        _retryPrimaryButton.Visible = false;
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
        SetStatus($"已载入 {Path.GetFileName(_imagePath)}（待应用，尚未写入），确认预览后点「应用到双屏」。");

        // 选图后文件名、尺寸、输出路径都会变，底部卡片随之变高；
        // 这里补一次停稳布局，让预览让出空间，避免把底部卡片挤出视口。
        ApplySettledLayout();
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
        _retryPrimaryButton.Enabled = false;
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
