using DualLockScreen.Core;

namespace DualLockScreen.Ui;

/// <summary>
/// 应用前的确认窗口：按屏列出「换成什么 / 保持当前」，点取消则一个字节都不写。
/// 只有被改动的屏幕才会进入写入流程，确认框也只列出该侧的目标文件。
/// </summary>
internal sealed class ConfirmDialog : Form
{
    public ConfirmDialog(ApplyRequest request, PathDisplay paths)
    {
        Text = request.TemporaryConfig ? "确认验证临时配置" : "确认应用到双屏";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = UiTheme.Surface;
        Font = UiTheme.Body;
        ClientSize = new Size(680, 520);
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
            Text = request.TemporaryConfig ? "即将写入临时配置" : "即将应用以下设置",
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

        AddRow(rows, "模式", request.SeparateMode ? "分别设置（两屏可不同图）" : "两屏同图");
        AddRow(rows, "主屏", ScreenLine(
            request.ApplyPrimary,
            request.PrimaryImagePath,
            request.PrimaryCurrent,
            "Windows 锁屏图 ← ",
            request.TemporaryConfig ? "（写模拟状态，不改真实锁屏图）" : "（Windows LockScreen 接口）"));
        AddRow(rows, "副屏", ScreenLine(
            request.ApplySecondary,
            request.SecondaryImagePath,
            request.SecondaryCurrent,
            "时钟原图 + 密码框裁切副本 ← ",
            string.Empty));

        if (request.Plan is ApplyPlan plan)
        {
            AddRow(rows, "副屏原图尺寸", $"{plan.SourceWidth} × {plan.SourceHeight} · {AspectText.Format(plan.SourceWidth, plan.SourceHeight)}");
            AddRow(rows, "副屏显示器", $"{plan.Secondary.Title} · {plan.Secondary.Summary} · {plan.Secondary.ConfigKey}");
            AddRow(rows, "副屏裁切图", paths.Format(plan.FittedPath));
            AddRow(rows, "Microzello", paths.Format(plan.MicrozelloConfigPath) + "（时钟阶段用副屏原图）");
            AddRow(rows, "VoidVolker", paths.Format(plan.VoidVolkerConfigPath) + "（密码框用同一原图的裁切副本）");
        }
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
            MaximumSize = new Size(600, 0),
            Font = UiTheme.Small,
            ForeColor = UiTheme.Subtle,
            Text = BuildNote(request),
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
        var confirm = new RoundedButton { Text = request.TemporaryConfig ? "开始验证" : "确认应用", Width = 112, Filled = true, DialogResult = DialogResult.OK };
        var cancel = new RoundedButton { Text = "取消", Width = 88, Filled = false, DialogResult = DialogResult.Cancel };
        buttons.Controls.Add(confirm);
        buttons.Controls.Add(cancel);
        root.Controls.Add(buttons, 0, 4);

        Controls.Add(root);
        AcceptButton = confirm;
        CancelButton = cancel;
    }

    private static string ScreenLine(
        bool changed, string? imagePath, string current, string prefix, string suffix)
    {
        if (!changed)
        {
            return "保持当前（" + current + "）· 不写入";
        }

        string name = imagePath is null ? "未命名图片" : Path.GetFileName(imagePath);
        return prefix + name + suffix;
    }

    private static string BuildNote(ApplyRequest request)
    {
        var lines = new List<string>
        {
            "· 只对有改动的屏幕写入；标为「保持当前」的一侧不写文件、不调用接口。",
            "· 副屏的时钟与密码框都来自同一张副屏原图：Microzello 用原图，VoidVolker 用按副屏比例裁切的副本。",
            "· 取消本对话框、切换模式或关闭窗口都不会写入任何配置。",
        };

        if (request.ApplySecondary)
        {
            lines.Add("· 写入前会读取并保存两份配置原文；任一步失败自动回滚，原配置保持可用。");
            lines.Add("· VoidVolker 配置在 ProgramData 下，写入时可能弹出管理员授权；拒绝授权则副屏整体取消。");
        }

        if (request.TemporaryConfig)
        {
            lines.Add("· 临时测试配置：副屏只写临时目录；主屏写模拟状态文件，不修改真实 Windows 锁屏图。");
        }
        else if (request.ApplyPrimary)
        {
            lines.Add("· 主屏通过 Windows LockScreen 接口设置；只有读回路径一致才算成功。");
        }

        lines.Add("· 某一屏成功、另一屏失败或待确认时保留成功结果，点「重试未完成」只重试未完成的那一屏。");
        return string.Join(Environment.NewLine, lines);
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
            MaximumSize = new Size(490, 0),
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
