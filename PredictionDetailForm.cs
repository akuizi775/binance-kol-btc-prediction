using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace PredictionBacktester;

/// <summary>
/// 预测详情窗：显示完整信息、原文、以及原文地址（可直接选中复制）。
/// 两种构造：回测明细（PredictionOutcome）和盯人列表（AuthorPost）。
/// </summary>
public sealed class PredictionDetailForm : Form
{
    private static readonly Color C_BG = Color.FromArgb(22, 25, 31);
    private static readonly Color C_PANEL = Color.FromArgb(30, 34, 41);
    private static readonly Color C_TXT = Color.FromArgb(230, 236, 244);
    private static readonly Color C_LINK = Color.FromArgb(120, 180, 255);
    private static readonly Color C_BLUE = Color.FromArgb(56, 132, 255);

    private string _url = "";
    private string _urlHint = "";

    public PredictionDetailForm(PredictionOutcome o)
        : this(
            title: $"预测详情 · {o.P.Author}",
            meta: BuildMeta(o),
            text: o.P.Text,
            url: o.P.Url,
            urlHint: "（这条没有保存原文链接 —— 老数据或采集时没拿到帖子 ID）")
    { }

    public PredictionDetailForm(AuthorPost p)
        : this(
            title: $"帖子详情 · {p.Author}",
            meta: BuildMeta(p),
            text: p.Text,
            url: string.IsNullOrEmpty(p.PostId)
                ? ""
                : $"https://www.binance.com/zh-CN/square/post/{p.PostId}",
            urlHint: "（这条帖子没抓到帖子 ID，无法拼出原文地址）")
    { }

    private PredictionDetailForm(string title, string meta, string text, string url, string urlHint)
    {
        _url = url ?? "";
        _urlHint = urlHint;

        Text = title;
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(760, 660);
        MinimumSize = new Size(560, 440);
        BackColor = C_BG;
        ForeColor = C_TXT;
        Font = new Font("微软雅黑", 9f);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = C_BG,
            Padding = new Padding(12),
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));

        // ---- 元信息
        var lblMeta = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(700, 0),
            ForeColor = C_TXT,
            Padding = new Padding(0, 0, 0, 8),
            Text = meta,
        };
        root.Controls.Add(lblMeta, 0, 0);

        // ---- 正文
        var body = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = Color.FromArgb(18, 21, 26),
            ForeColor = C_TXT,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("微软雅黑", 9.5f),
            Text = text,
        };
        root.Controls.Add(body, 0, 1);

        // ---- 原文地址（可选中复制）
        var urlRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = C_BG,
            Margin = new Padding(0, 4, 0, 0),
        };
        urlRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 68));
        urlRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        urlRow.Controls.Add(new Label
        {
            Text = "原文地址：",
            ForeColor = Color.FromArgb(130, 139, 150),
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoSize = false,
        }, 0, 0);

        var txtUrl = new TextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.FromArgb(18, 21, 26),
            ForeColor = HasPostLink ? C_LINK : Color.FromArgb(130, 139, 150),
            Font = new Font("Consolas", 9f),
            Text = HasPostLink ? _url : _urlHint,
        };
        // 点击时全选，方便 Ctrl+C
        txtUrl.Enter += (_, _) => txtUrl.SelectAll();
        txtUrl.MouseUp += (_, _) => { if (HasPostLink) txtUrl.SelectAll(); };
        urlRow.Controls.Add(txtUrl, 1, 0);

        root.Controls.Add(urlRow, 0, 2);

        // ---- 按钮
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            BackColor = C_BG,
            Padding = new Padding(0, 8, 0, 0),
        };

        var btnClose = new Button
        {
            Text = "关闭",
            Width = 90,
            Height = 30,
            FlatStyle = FlatStyle.Flat,
            BackColor = C_PANEL,
            ForeColor = C_TXT,
            FlatAppearance = { BorderColor = Color.FromArgb(60, 66, 74) },
        };
        btnClose.Click += (_, _) => Close();
        bar.Controls.Add(btnClose);

        var btnCopy = new Button
        {
            Text = "复制地址",
            Width = 100,
            Height = 30,
            FlatStyle = FlatStyle.Flat,
            BackColor = C_PANEL,
            ForeColor = C_TXT,
            FlatAppearance = { BorderColor = Color.FromArgb(60, 66, 74) },
            Enabled = HasPostLink,
        };
        btnCopy.Click += (_, _) => CopyUrl();
        bar.Controls.Add(btnCopy);

        var btnOpen = new Button
        {
            Text = "浏览器打开",
            Width = 110,
            Height = 30,
            FlatStyle = FlatStyle.Flat,
            BackColor = HasPostLink ? C_BLUE : C_PANEL,
            ForeColor = Color.White,
            FlatAppearance = { BorderSize = 0 },
            Enabled = HasPostLink,
        };
        btnOpen.Click += (_, _) => OpenUrl();
        bar.Controls.Add(btnOpen);

        root.Controls.Add(bar, 0, 3);
        Controls.Add(root);
    }

    private bool HasPostLink =>
        !string.IsNullOrWhiteSpace(_url) && _url.Contains("/post/", StringComparison.Ordinal);

    private static string BuildMeta(PredictionOutcome o)
    {
        var p = o.P;
        var dirs = p.Direction > 0 ? "看涨" : p.Direction < 0 ? "看跌" : "无方向";
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"作者：{p.Author}    平台：{p.Platform}");
        sb.AppendLine($"发布时间：{p.PublishedAt.ToLocalTime():yyyy-MM-dd HH:mm}（UTC {p.PublishedAt:yyyy-MM-dd HH:mm}）");
        sb.AppendLine($"方向：{dirs}    币种：{p.Symbol}    窗口：{p.HorizonHours} 小时");
        if (!string.IsNullOrEmpty(p.Symbols) && p.Symbols.Contains(','))
            sb.AppendLine($"文中提到的币种：{p.Symbols}");
        if (o.Evaluated)
            sb.AppendLine($"入场 {o.EntryPrice:0.##} → 出场 {o.ExitPrice:0.##}    收益 {o.ReturnPct:+0.00;-0.00;0.00}%    结果：{o.VerdictLabel}");
        else
            sb.AppendLine("（这条没有可验证的行情窗口）");
        return sb.ToString();
    }

    private static string BuildMeta(AuthorPost p)
    {
        var dirs = p.Direction > 0 ? "看涨" : p.Direction < 0 ? "看跌" : "无方向";
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"作者：{p.Author}");
        sb.AppendLine($"原文标注时间：{p.TimeText}");
        if (p.PublishedAt is DateTime dt)
            sb.AppendLine($"换算时间：{dt.ToLocalTime():yyyy-MM-dd HH:mm}（UTC {dt:yyyy-MM-dd HH:mm}）");
        sb.AppendLine($"方向：{dirs}    币种：{(string.IsNullOrEmpty(p.Symbol) ? "—" : p.Symbol)}");
        if (!string.IsNullOrEmpty(p.PositionText))
            sb.AppendLine($"持仓：{p.PositionText}");
        return sb.ToString();
    }

    private void CopyUrl()
    {
        if (!HasPostLink) return;
        try
        {
            Clipboard.SetText(_url);
            MessageBox.Show(this, "地址已复制到剪贴板。", "已复制",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"复制失败：{ex.Message}", "错误",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void OpenUrl()
    {
        if (!HasPostLink)
        {
            MessageBox.Show(this, _urlHint, "没有原文链接",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(_url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            // 打不开就退回到复制
            try { Clipboard.SetText(_url); } catch { }
            MessageBox.Show(this,
                $"打不开链接：{ex.Message}\n\n地址已复制到剪贴板，可以手动粘贴到浏览器：\n{_url}",
                "已复制地址", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
            int dark = 1;
            DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        }
        catch { }
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
