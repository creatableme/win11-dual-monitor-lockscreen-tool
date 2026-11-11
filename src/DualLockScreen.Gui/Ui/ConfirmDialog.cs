using DualLockScreen.Core;

namespace DualLockScreen.Ui;

/// <summary>应用前的确认窗口：把"会写哪些文件"摊开给用户看，点取消则一个字节都不写。</summary>
internal sealed class ConfirmDialog : Form
{
    public ConfirmDialog(ApplyPlan plan, bool temporaryConfig, PathDisplay paths)
    {
        Text = temporaryConfig ? "确认验证临时副屏配置" : "确认应用到双屏";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = UiTheme.Surface;
        Font = UiTheme.Body;
        ClientSize = new Size(660, 448);
        AutoScaleMode = AutoScaleMode.Dpi;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(24, 20, 24, 18),
            BackColor = UiTheme.Surface,
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var title = new Label
        {
            Text = temporaryConfig ? "即将写入临时副屏配置" : "即将应用以下设置",
            Font = UiTheme.CardHeader,
            ForeColor = UiTheme.Text,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 4),
        };
        root.Controls.Add(title, 0, 0);

        var rows = new TableLayoutPanel
        {
            ColumnCount = 2,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 8, 0, 8),
        };
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 108));
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        AddRow(rows, "原图", paths.Format(plan.SourceImagePath));
        AddRow(rows, "原图尺寸", $"{plan.SourceWidth} × {plan.SourceHeight} · {AspectText.Format(plan.SourceWidth, plan.SourceHeight)}");
        AddRow(rows, "主屏", temporaryConfig
            ? "跳过（临时配置模式，不改真实主屏）"
            : "Windows 锁屏图 ← 同一张原图（自动设置）");
        AddRow(rows, "副屏", $"{plan.Secondary.Title} · {plan.Secondary.Summary} · {plan.Secondary.ConfigKey}");
        AddRow(rows, "副屏裁切图", paths.Format(plan.FittedPath));
        AddRow(rows, "Microzello", paths.Format(plan.MicrozelloConfigPath));
        AddRow(rows, "VoidVolker", paths.Format(plan.VoidVolkerConfigPath));
        root.Controls.Add(rows, 0, 1);

        var notePanel = new Panel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = UiTheme.AccentSoft,
            Padding = new Padding(14, 12, 14, 12),
            Margin = new Padding(0, 6, 0, 10),
        };
        var note = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            MaximumSize = new Size(588, 0),
            Font = UiTheme.Small,
            ForeColor = Color.FromArgb(30, 64, 175),
            Text =
                "· 写入前会读取并保存两份配置原文；任一步失败自动回滚，原配置保持可用。" + Environment.NewLine +
                "· 取消本对话框不会写入任何文件。" + Environment.NewLine +
                (temporaryConfig
                    ? "· 临时测试配置：只写临时目录里的两份副屏配置，不会修改真实主屏锁屏图。" + Environment.NewLine
                    : "· 主屏锁屏图会通过 Windows LockScreen 接口自动设置为同一张原图；只有读回路径一致才算成功，主屏失败或无法确认时副屏配置保持已应用。" + Environment.NewLine) +
                "· Microzello 使用原图（由它自己裁切），VoidVolker 使用裁切副本（避免等比缩放黑边）。" + Environment.NewLine +
                "· VoidVolker 配置在 ProgramData 下，写入时可能弹出管理员授权；拒绝授权则整体取消，原配置与原壁纸不变。",
        };
        notePanel.Controls.Add(note);
        root.Controls.Add(notePanel, 0, 2);
        root.Controls.Add(new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Surface, Margin = new Padding(0) }, 0, 3);

        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = new Padding(0),
        };
        var confirm = new RoundedButton { Text = temporaryConfig ? "开始验证" : "确认应用", Width = 112, Filled = true, DialogResult = DialogResult.OK };
        var cancel = new RoundedButton { Text = "取消", Width = 88, Filled = false, DialogResult = DialogResult.Cancel };
        buttons.Controls.Add(confirm);
        buttons.Controls.Add(cancel);
        root.Controls.Add(buttons, 0, 4);

        Controls.Add(root);
        AcceptButton = confirm;
        CancelButton = cancel;
    }

    private static void AddRow(TableLayoutPanel table, string label, string value)
    {
        var caption = new Label
        {
            Text = label,
            AutoSize = true,
            ForeColor = UiTheme.Muted,
            Font = UiTheme.Small,
            Margin = new Padding(0, 4, 8, 4),
        };
        var content = new Label
        {
            Text = value,
            AutoSize = true,
            MaximumSize = new Size(470, 0),
            ForeColor = UiTheme.Text,
            Font = UiTheme.Small,
            Margin = new Padding(0, 4, 0, 4),
        };
        int row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(caption, 0, row);
        table.Controls.Add(content, 1, row);
    }
}
