using System.Drawing.Imaging;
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

    private readonly ScreenPreview _primaryPreview = new();
    private readonly ScreenPreview _secondaryPreview = new();
    private readonly Label _primaryInfo = new();
    private readonly Label _secondaryInfo = new();
    private readonly Label _displaySummary = new();

    private readonly Label _imageName = new();
    private readonly Label _imageMeta = new();
    private readonly Label _outputPath = new();
    private readonly RoundedButton _applyButton = new();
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
    private Panel? _headerPanel;

    /// <summary>设计基准尺寸（96 DPI 下的逻辑像素）。AutoScaleMode.Dpi 会按实际 DPI 放大。</summary>
    private static readonly Size DesignClientSize = new(1120, 760);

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

        DragEnter += OnDragEnter;
        DragDrop += OnDragDrop;
        FormClosed += (_, _) => DisposeImages();
    }

    /// <summary>
    /// 高 DPI 下按设计尺寸放大后的窗口可能超过屏幕，这里收敛到工作区，避免窗口被裁掉。
    /// 必须在 AutoScale 之后执行，所以放在 OnShown 而不是 OnLoad。
    /// </summary>
    private void ClampToWorkArea()
    {
        Rectangle workArea = (Screen.FromControl(this) ?? Screen.PrimaryScreen)!.WorkingArea;
        int width = Math.Min(Width, (int)(workArea.Width * 0.96));
        int height = Math.Min(Height, (int)(workArea.Height * 0.94));
        if (width != Width || height != Height)
        {
            Size = new Size(width, height);
        }

        // 高 DPI 放大后可能压到屏幕边缘，把窗口整体挪回当前屏幕的工作区。
        int x = Math.Max(workArea.Left, Math.Min(Left, workArea.Right - Width));
        int y = Math.Max(workArea.Top, Math.Min(Top, workArea.Bottom - Height));
        if (x != Left || y != Top)
        {
            Location = new Point(x, y);
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        BeginInvoke(new Action(ClampToWorkArea));
        RefreshDisplays();
        UpdateComponentStatus();

        if (!string.IsNullOrWhiteSpace(_options.ImagePath))
        {
            LoadImage(_options.ImagePath!);
        }
        else
        {
            SetStatus("先选择一张壁纸原图，再查看双屏预览。也可以把图片直接拖进窗口。");
        }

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
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = UiTheme.Background,
            Padding = new Padding(20, 0, 20, 0),
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 48));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 52));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));

        root.Controls.Add(BuildHeader(), 0, 0);
        root.Controls.Add(BuildMonitorRow(), 0, 1);
        root.Controls.Add(BuildBottomRow(), 0, 2);
        root.Controls.Add(BuildStatusBar(), 0, 3);

        Controls.Add(root);
    }

    private Control BuildHeader()
    {
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Background, Margin = new Padding(0) };
        _headerPanel = panel;
        var title = new Label
        {
            Text = "双屏锁屏壁纸",
            Font = UiTheme.Title,
            ForeColor = UiTheme.Text,
            AutoSize = true,
            Location = new Point(2, 4),
        };
        var subtitle = new Label
        {
            Text = "Windows 11 · 扩展显示 · 时钟画面与密码框画面，副屏都要铺满",
            Font = UiTheme.Small,
            ForeColor = UiTheme.Muted,
            AutoSize = true,
            Location = new Point(4, 36),
        };
        _displaySummary.AutoSize = true;
        _displaySummary.Font = UiTheme.Small;
        _displaySummary.ForeColor = UiTheme.Muted;
        _displaySummary.Text = "检测显示器…";

        panel.Controls.Add(title);
        panel.Controls.Add(subtitle);
        panel.Controls.Add(_displaySummary);
        panel.Resize += (_, _) => PositionDisplaySummary();
        return panel;
    }

    /// <summary>右上角摘要按文字实际宽度贴右边，避免长文本被裁掉。</summary>
    private void PositionDisplaySummary()
    {
        if (_headerPanel is null)
        {
            return;
        }

        _displaySummary.Location = new Point(
            Math.Max(4, _headerPanel.ClientSize.Width - _displaySummary.Width - 2),
            18);
    }

    private Control BuildMonitorRow()
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = UiTheme.Background,
            Margin = new Padding(0),
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));

        CardPanel primaryCard = BuildMonitorCard(isPrimary: true);
        primaryCard.Margin = new Padding(0, 0, 8, 10);
        CardPanel secondaryCard = BuildMonitorCard(isPrimary: false);
        secondaryCard.Margin = new Padding(8, 0, 0, 10);

        row.Controls.Add(primaryCard, 0, 0);
        row.Controls.Add(secondaryCard, 1, 0);
        return row;
    }

    private CardPanel BuildMonitorCard(bool isPrimary)
    {
        var card = new CardPanel
        {
            Dock = DockStyle.Fill,
            Header = isPrimary ? "主屏" : "副屏",
            HeaderHint = isPrimary
                ? "Windows 原生锁屏 · 需手动设置"
                : "居中裁切副本 · 与写入的 PNG 同一套像素",
        };

        ScreenPreview preview = isPrimary ? _primaryPreview : _secondaryPreview;
        preview.Dock = DockStyle.Fill;
        preview.Margin = new Padding(0, 0, 0, 6);
        preview.Badge = isPrimary ? "原图 · 居中填充" : "裁切副本 · 铺满";
        preview.EmptyText = isPrimary ? "未选择壁纸" : "未检测到副屏";

        Label info = isPrimary ? _primaryInfo : _secondaryInfo;
        info.AutoSize = true;
        info.MaximumSize = new Size(360, 0);
        info.Font = UiTheme.Small;
        info.ForeColor = UiTheme.Muted;
        info.Margin = new Padding(2, 0, 0, 0);
        info.Text = "检测中…";

        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0),
        };
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(preview, 0, 0);
        table.Controls.Add(info, 0, 1);

        card.Controls.Add(table);
        return card;
    }

    private Control BuildBottomRow()
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = UiTheme.Background,
            Margin = new Padding(0),
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));

        CardPanel wallpaperCard = BuildWallpaperCard();
        wallpaperCard.Margin = new Padding(0, 0, 8, 0);
        CardPanel componentCard = BuildComponentCard();
        componentCard.Margin = new Padding(8, 0, 0, 0);

        row.Controls.Add(wallpaperCard, 0, 0);
        row.Controls.Add(componentCard, 1, 0);
        return row;
    }

    private CardPanel BuildWallpaperCard()
    {
        var card = new CardPanel
        {
            Dock = DockStyle.Fill,
            Header = "壁纸与输出",
            HeaderHint = "一张原图同时供两个阶段使用，副屏另存一份裁切副本",
        };

        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0),
        };
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var pickRow = new TableLayoutPanel
        {
            ColumnCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0, 0, 0, 2),
        };
        pickRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104));
        pickRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var pickButton = new RoundedButton { Text = "选择图片…", Filled = false, Width = 96, Height = 32, Margin = new Padding(0, 0, 8, 0) };
        pickButton.Click += (_, _) => PickImage();

        _imageName.AutoSize = false;
        _imageName.Dock = DockStyle.Fill;
        _imageName.AutoEllipsis = true;
        _imageName.TextAlign = ContentAlignment.MiddleLeft;
        _imageName.Font = UiTheme.BodyStrong;
        _imageName.ForeColor = UiTheme.Text;
        _imageName.Text = "未选择图片";
        _imageName.Margin = new Padding(0, 0, 0, 0);

        pickRow.Controls.Add(pickButton, 0, 0);
        pickRow.Controls.Add(_imageName, 1, 0);

        _imageMeta.AutoSize = true;
        _imageMeta.Font = UiTheme.Small;
        _imageMeta.ForeColor = UiTheme.Muted;
        _imageMeta.Text = "支持 PNG / JPG / BMP / GIF / TIFF，建议使用 16:9 原图";
        _imageMeta.Margin = new Padding(0, 2, 0, 0);

        _outputPath.AutoSize = true;
        _outputPath.MaximumSize = new Size(330, 0);
        _outputPath.Font = UiTheme.Small;
        _outputPath.ForeColor = UiTheme.Muted;
        _outputPath.Text = "副屏裁切输出：—";
        _outputPath.Margin = new Padding(0, 6, 0, 0);

        var actions = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0, 2, 0, 0),
            WrapContents = false,
        };

        _applyButton.Text = "应用到双屏";
        _applyButton.Width = 118;
        _applyButton.Height = 34;
        _applyButton.Filled = true;
        _applyButton.Enabled = false;
        _applyButton.Margin = new Padding(0, 0, 8, 0);
        _applyButton.Click += (_, _) => ApplyToBothScreens();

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
            SetStatus("已重新读取显示器信息。");
        };

        actions.Controls.Add(_applyButton);
        actions.Controls.Add(_lockButton);
        actions.Controls.Add(refreshButton);

        table.Controls.Add(pickRow, 0, 0);
        table.Controls.Add(_imageMeta, 0, 1);
        table.Controls.Add(_outputPath, 0, 2);
        var hint = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.BottomLeft,
            Font = UiTheme.Small,
            ForeColor = UiTheme.Idle,
            Text = "裁切算法与 Export-FittedWallpaper.ps1 一致：等比放大到刚好覆盖副屏，再居中裁掉溢出部分。",
            Margin = new Padding(0, 6, 0, 6),
        };
        table.Controls.Add(hint, 0, 3);
        table.Controls.Add(actions, 0, 4);

        card.Controls.Add(table);
        return card;
    }

    private CardPanel BuildComponentCard()
    {
        var card = new CardPanel
        {
            Dock = DockStyle.Fill,
            Header = "组件状态",
            HeaderHint = "只读检测，本工具不会启动或修改这两个上游程序",
        };

        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0),
        };
        // 上下各留一个百分比空行，让三组状态在卡片里垂直居中，避免底部出现大片空白。
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        table.Controls.Add(BuildComponentRow(_microDot, MicrozelloConfig.ComponentName, _microBadge, _microDetail,
            "刚锁屏的时钟画面：该程序用原图自己居中裁切并铺满副屏。"), 0, 1);
        table.Controls.Add(BuildComponentRow(_voidDot, VoidVolkerConfig.ComponentName, _voidBadge, _voidDetail,
            "呼出密码框后的画面：该程序用裁切成副屏比例的副本，避免等比缩放黑边。"), 0, 2);

        var primaryBlock = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0, 2, 0, 0),
        };
        primaryBlock.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        primaryBlock.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var primaryDetail = new Label();
        TableLayoutPanel primaryRow = BuildComponentRow(new StatusDot(), "主屏锁屏图（Windows 原生）", _primaryApiBadge, primaryDetail,
            "主屏由 Windows 锁屏界面绘制，本工具不会修改。");
        _primaryApiBadge.Text = "未验证";
        _primaryApiBadge.ForeColor = UiTheme.Idle;
        primaryDetail.Text = "由系统控制，需在「设置 → 个性化 → 锁屏界面」手动设置";

        var primaryActions = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            BackColor = UiTheme.Surface,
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
        _primarySettingsButton.Width = 156;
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
        table.Controls.Add(primaryBlock, 0, 3);

        card.Controls.Add(table);
        return card;
    }

    private static TableLayoutPanel BuildComponentRow(StatusDot dot, string title, Label badge, Label detail, string tooltip)
    {
        var row = new TableLayoutPanel
        {
            ColumnCount = 3,
            RowCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            BackColor = UiTheme.Surface,
            Margin = new Padding(0, 0, 0, 2),
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 22));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        dot.Margin = new Padding(0, 3, 0, 0);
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
        badge.Margin = new Padding(6, 2, 0, 0);

        detail.AutoSize = false;
        detail.Dock = DockStyle.Fill;
        detail.Height = 15;
        detail.AutoEllipsis = true;
        detail.Font = UiTheme.Small;
        detail.ForeColor = UiTheme.Muted;
        detail.Text = "检测中…";
        detail.Margin = new Padding(0, 1, 0, 0);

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
        var bar = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Background, Margin = new Padding(0) };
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
        _modeLabel.Width = 200;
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
        PositionDisplaySummary();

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

        _modeLabel.Text = $"{_context.ModeLabel} · 主屏需手动设置";
        _toolTip.SetToolTip(_modeLabel,
            "Microzello 配置：" + _paths.Format(_context.MicrozelloConfigPath)
            + "\nVoidVolker 配置：" + _paths.Format(_context.VoidVolkerConfigPath));
    }

    private string DescribeComponent(ComponentStatus status)
    {
        string path = _paths.Format(status.ConfigPath);
        return string.IsNullOrEmpty(status.Note) ? "配置：" + path : "配置：" + path + " · " + status.Note;
    }

    private void UpdatePreviewContent()
    {
        _primaryPreview.SetContent(_sourceImage, null);
        _secondaryPreview.SetContent(_secondary is null ? null : _sourceImage, _secondary is null ? null : _fittedImage);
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
            _outputPath.Text = "副屏裁切输出：选择图片后生成（文件名含原图指纹，换图不覆盖旧文件）";
            _toolTip.SetToolTip(_outputPath, string.Empty);
            return;
        }

        string fittedPath = _context.BuildFittedPath(_secondary, _imagePath);
        _outputPath.Text = "副屏裁切输出：" + _paths.Format(fittedPath);
        _toolTip.SetToolTip(_outputPath, _paths.Format(fittedPath));
    }

    private void UpdateActionState()
    {
        bool canApply = _sourceImage is not null && _secondary is not null && _secondaryCandidates.Count <= 1;
        _applyButton.Enabled = canApply;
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

        _imageName.Text = Path.GetFileName(_imagePath);
        _toolTip.SetToolTip(_imageName, _paths.Format(_imagePath));

        long bytes = new FileInfo(_imagePath).Length;
        _imageMeta.Text =
            $"{_sourceImage.Width} × {_sourceImage.Height} · {AspectText.Format(_sourceImage.Width, _sourceImage.Height)} · {FormatSize(bytes)}";

        RegenerateFitted();
        UpdatePreviewContent();
        UpdateOutputPath();
        UpdateActionState();
        SetStatus($"已载入 {Path.GetFileName(_imagePath)}，确认预览后点「应用到双屏」。");
    }

    private void ApplyToBothScreens()
    {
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

        if (outcome.Cancelled)
        {
            bool needsAttention = outcome.NotRestored.Count > 0 || outcome.NeedsManualCheck.Count > 0;
            SetStatus(outcome.Summary, needsAttention ? StatusTone.Warning : StatusTone.Idle);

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
            SetStatus(outcome.Summary, StatusTone.Ok);
            if (outcome.Warnings.Count > 0)
            {
                MessageBox.Show(this, string.Join("\n\n", outcome.Warnings), "应用成功，但有提醒",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        else
        {
            SetStatus(outcome.Summary, StatusTone.Warning);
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

    private void OnPrimaryProbeClicked(object? sender, EventArgs e)
    {
        PrimarySetResult result = PrimaryLockScreen.Probe();

        if (result.Available)
        {
            _primaryApiBadge.Text = "接口可用";
            _primaryApiBadge.ForeColor = UiTheme.Success;
            SetStatus("Windows 公开接口可用。", StatusTone.Ok);
            return;
        }

        _primaryApiBadge.Text = "接口不可用 · 需手动设置";
        _primaryApiBadge.ForeColor = UiTheme.Warning;
        SetStatus("Windows 公开接口不可用，请手动设置主屏锁屏图。", StatusTone.Warning);
        MessageBox.Show(this,
            "主屏需要手动设置。\n\n" + result.Message + "\n\n" + result.Detail +
            "\n\n请在「设置 → 个性化 → 锁屏界面」为主屏选择同一张原图。本工具不会绕过系统限制。",
            "主屏锁屏图", MessageBoxButtons.OK, MessageBoxIcon.Information);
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
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
        {
            e.Effect = DragDropEffects.Copy;
        }
    }

    private void OnDragDrop(object? sender, DragEventArgs e)
    {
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
        _sourceImage?.Dispose();
        _sourceImage = null;
        _fittedImage?.Dispose();
        _fittedImage = null;
        _primaryPreview.SetContent(null, null);
        _secondaryPreview.SetContent(null, null);
    }
}
