using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PredictionBacktester;

/// <summary>
/// 采集对话框：在 exe 内部启动/管理浏览器，通过 CDP 采集币安广场帖子。
/// 完成后把结果交回 MainForm 直接回测。
/// </summary>
public sealed class CollectorForm : Form
{
    private static readonly Color C_BG = Color.FromArgb(13, 17, 23);
    private static readonly Color C_PANEL = Color.FromArgb(22, 27, 34);
    private static readonly Color C_LINE = Color.FromArgb(48, 54, 61);
    private static readonly Color C_TXT = Color.FromArgb(230, 237, 243);
    private static readonly Color C_DIM = Color.FromArgb(139, 148, 158);
    private static readonly Color C_GREEN = Color.FromArgb(63, 185, 80);
    private static readonly Color C_RED = Color.FromArgb(248, 81, 73);
    private static readonly Color C_BLUE = Color.FromArgb(88, 166, 255);

    // 禁用态：不用 Enabled=false（系统会画成几乎看不见的深灰），
    // 改成自控底色 + 仍可读的中灰文字
    private static readonly Color C_BTN_OFF = Color.FromArgb(30, 34, 41);
    private static readonly Color C_TXT_OFF = Color.FromArgb(130, 139, 150);
    private static readonly Color C_LINE_OFF = Color.FromArgb(60, 66, 74);

    private readonly HashSet<Button> _off = new();

    private ComboBox _cmbMode = null!;
    private NumericUpDown _numScrolls = null!, _numHorizon = null!, _numPort = null!;
    private TextBox _txtAuthors = null!;
    private Button _btnBrowser = null!, _btnStart = null!, _btnStop = null!, _btnUse = null!, _btnOpenProfile = null!;
    private TextBox _log = null!;
    private Label _status = null!;

    private readonly SquareCollector _collector;
    private CancellationTokenSource? _cts;
    private bool _running;

    public List<Prediction> Result { get; } = new();

    public CollectorForm(string appDir)
    {
        _collector = new SquareCollector(appDir);
        Text = "采集币安广场";
        Size = new Size(860, 640);
        MinimumSize = new Size(720, 520);
        BackColor = C_BG;
        ForeColor = C_TXT;
        Font = new Font("Microsoft YaHei UI", 9f);
        StartPosition = FormStartPosition.CenterParent;
        BuildUi();
        Log("提示：采集需要浏览器。点「启动浏览器」会开一个独立窗口（不影响你正在用的 Edge）。");
        Log("第一次请在那个窗口里登录币安，之后采集会复用登录态。");
    }

    private void BuildUi()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(12),
            BackColor = C_BG,
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 150f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26f));

        root.Controls.Add(BuildTop(), 0, 0);
        root.Controls.Add(BuildLog(), 0, 1);
        root.Controls.Add(BuildBottom(), 0, 2);
        root.Controls.Add(BuildStatus(), 0, 3);
        Controls.Add(root);
    }

    private Panel BuildTop()
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = C_PANEL, Padding = new Padding(10) };

        _cmbMode = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 260,
            BackColor = Color.FromArgb(30, 36, 45),
            ForeColor = C_TXT,
        };
        _cmbMode.Items.AddRange(new object[]
        {
            "推荐流（发现作者）",
            "按作者主页深采（建仓）",
            "只看关注名单最新（日常）",
        });
        _cmbMode.SelectedIndex = 0;
        _cmbMode.SelectedIndexChanged += (_, _) => SyncModeUi();

        _numScrolls = new NumericUpDown
        {
            Minimum = 1, Maximum = 60, Value = 12, Width = 60,
            BackColor = Color.FromArgb(30, 36, 45), ForeColor = C_TXT,
            BorderStyle = BorderStyle.FixedSingle,
        };
        _numHorizon = new NumericUpDown
        {
            Minimum = 1, Maximum = 168, Value = 24, Width = 60,
            BackColor = Color.FromArgb(30, 36, 45), ForeColor = C_TXT,
            BorderStyle = BorderStyle.FixedSingle,
        };

        _numPort = new NumericUpDown
        {
            Minimum = 1024, Maximum = 65535, Value = 9333, Width = 76,
            BackColor = Color.FromArgb(30, 36, 45), ForeColor = C_TXT,
            BorderStyle = BorderStyle.FixedSingle,
        };

        _txtAuthors = new TextBox
        {
            Multiline = true,
            ScrollBars = ScrollBars.Vertical,
            Width = 520,
            Height = 54,
            BackColor = Color.FromArgb(30, 36, 45),
            ForeColor = C_TXT,
            BorderStyle = BorderStyle.FixedSingle,
            PlaceholderText = "每行一个 username，例如 gzsq1234（也可用作者显示名）",
            Enabled = false,
        };

        var row1 = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 34,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
        };
        row1.Controls.Add(Lbl("模式"));
        row1.Controls.Add(_cmbMode);
        row1.Controls.Add(Lbl("滚动"));
        row1.Controls.Add(_numScrolls);
        row1.Controls.Add(Lbl("验证窗口(h)"));
        row1.Controls.Add(_numHorizon);
        row1.Controls.Add(Lbl("端口"));
        row1.Controls.Add(_numPort);

        var row2 = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 62,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
        };
        row2.Controls.Add(Lbl("作者"));
        row2.Controls.Add(_txtAuthors);

        p.Controls.Add(row2);
        p.Controls.Add(row1);
        return p;
    }

    private static Label Lbl(string text) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = C_DIM,
        Padding = new Padding(8, 6, 2, 0),
    };

    private Control BuildLog()
    {
        _log = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = Color.FromArgb(16, 20, 26),
            ForeColor = C_DIM,
            BorderStyle = BorderStyle.None,
            Font = new Font("Consolas", 9f),
            WordWrap = false,
        };
        return _log;
    }

    private Control BuildBottom()
    {
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(0, 8, 0, 0),
        };

        _btnBrowser = Btn("① 启动浏览器", C_PANEL, 130);
        _btnBrowser.Click += async (_, _) =>
        {
            if (!IsOn(_btnBrowser)) return;
            await StartBrowserAsync();
        };

        _btnStart = Btn("② 开始采集", C_BLUE, 120);
        _btnStart.Click += async (_, _) =>
        {
            if (!IsOn(_btnStart)) return;
            await StartCollectAsync();
        };

        _btnStop = Btn("停止", C_PANEL, 70);
        SetButtonState(_btnStop, false);
        _btnStop.Click += (_, _) =>
        {
            if (!IsOn(_btnStop)) return;
            _cts?.Cancel();
        };

        _btnUse = Btn("③ 用这些数据回测", C_PANEL, 150);
        SetButtonState(_btnUse, false);
        _btnUse.Click += (_, _) =>
        {
            if (!IsOn(_btnUse)) return;
            DialogResult = DialogResult.OK;
            Close();
        };

        _btnOpenProfile = Btn("数据目录", C_PANEL, 90);
        _btnOpenProfile.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(_collector.ProfileDir);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_collector.ProfileDir)
                { UseShellExecute = true });
            }
            catch { }
        };

        flow.Controls.Add(_btnBrowser);
        flow.Controls.Add(_btnStart);
        flow.Controls.Add(_btnStop);
        flow.Controls.Add(_btnUse);
        flow.Controls.Add(_btnOpenProfile);
        return flow;
    }

    private Control BuildStatus()
    {
        _status = new Label
        {
            Dock = DockStyle.Fill,
            Text = "就绪",
            ForeColor = C_DIM,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        return _status;
    }

    private Button Btn(string text, Color back, int width)
    {
        var b = new Button
        {
            Text = text,
            Width = width,
            Height = 30,
            BackColor = back,
            ForeColor = C_TXT,
            FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand,
            Font = new Font("Microsoft YaHei UI", 9f),
            Tag = back,   // 记住正常底色，切换禁用时用它恢复
        };
        b.FlatAppearance.BorderColor = C_LINE;
        b.FlatAppearance.BorderSize = 1;
        return b;
    }

    /// <summary>视觉禁用：不设 Enabled=false，避免系统把文字画成看不清的深灰。</summary>
    private void SetButtonState(Button b, bool on)
    {
        if (on) _off.Remove(b);
        else _off.Add(b);

        b.BackColor = on && b.Tag is Color normal ? normal : C_BTN_OFF;
        b.ForeColor = on ? C_TXT : C_TXT_OFF;
        b.FlatAppearance.BorderColor = on ? C_LINE : C_LINE_OFF;
        b.Cursor = on ? Cursors.Hand : Cursors.Default;
        b.Refresh();
    }

    private bool IsOn(Button b) => !_off.Contains(b);

    private void SyncModeUi()
    {
        bool authors = _cmbMode.SelectedIndex == 1;
        // 用 ReadOnly + 底色变化代替 Enabled=false，保持文字可读
        _txtAuthors.ReadOnly = !authors;
        _txtAuthors.BackColor = authors
            ? Color.FromArgb(30, 36, 45)
            : Color.FromArgb(24, 28, 34);
        if (authors)
            _txtAuthors.PlaceholderText = "每行一个 username";
        else if (_cmbMode.SelectedIndex == 2)
            _numScrolls.Value = Math.Min(3, _numScrolls.Value);
    }

    private void Log(string text)
    {
        if (_log.InvokeRequired)
        {
            _log.BeginInvoke(() => Log(text));
            return;
        }
        _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {text}{Environment.NewLine}");
    }

    private void SetStatus(string text, Color? color = null)
    {
        if (_status.InvokeRequired)
        {
            _status.BeginInvoke(() => SetStatus(text, color));
            return;
        }
        _status.Text = text;
        _status.ForeColor = color ?? C_DIM;
    }

    // ---------------------------------------------------------------- actions
    private async Task StartBrowserAsync()
    {
        SetButtonState(_btnBrowser, false);
        _collector.Port = (int)_numPort.Value;
        try
        {
            // 端口已经通了（用户手动启动过，或上次实例还在）→ 直接用
            if (await _collector.IsPortAliveAsync())
            {
                Log($"端口 {_collector.Port} 已有浏览器在监听，直接复用。");
                SetStatus("浏览器已就绪，可以采集", C_GREEN);
                return;
            }

            var exe = SquareCollector.FindBrowser();
            if (exe is null)
            {
                MessageBox.Show(this,
                    "没找到 Edge 或 Chrome。请先安装 Microsoft Edge（Windows 一般自带）。",
                    "找不到浏览器", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            Log($"启动浏览器：{exe}");
            if (_collector.StartBrowser() is null)
            {
                Log("启动失败。可以手动执行：");
                Log($"  {_collector.ManualLaunchHint()}");
                SetStatus("浏览器启动失败", C_RED);
                return;
            }

            SetStatus("等待浏览器调试端口…");
            var ok = await _collector.WaitForPortAsync(25000);
            if (ok)
            {
                Log($"浏览器就绪（端口 {_collector.Port}）。第一次请在这个窗口登录币安广场，之后会复用登录态。");
                SetStatus("浏览器已就绪，可以采集", C_GREEN);
            }
            else
            {
                Log("等不到调试端口。请改用下面两种方式之一：");
                Log("  ① 双击程序目录里的「启动采集浏览器.cmd」——它会打开带调试端口的币安广场，登录后回这里点「开始采集」");
                Log("  ② 或手动执行：");
                Log($"     {_collector.ManualLaunchHint()}");
                SetStatus("浏览器未就绪，试试「启动采集浏览器.cmd」", C_RED);
            }
        }
        finally
        {
            SetButtonState(_btnBrowser, true);
        }
    }

    private async Task StartCollectAsync()
    {
        if (_running) return;

        CollectMode mode = _cmbMode.SelectedIndex switch
        {
            1 => CollectMode.Authors,
            2 => CollectMode.Latest,
            _ => CollectMode.Feed,
        };

        var authors = new List<string>();
        if (mode == CollectMode.Authors)
        {
            authors = _txtAuthors.Text
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => s.Length > 0 && !s.StartsWith("#"))
                .ToList();
            if (authors.Count == 0)
            {
                MessageBox.Show(this, "请先填作者列表（每行一个 username）。", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
        }
        else if (mode == CollectMode.Latest)
        {
            var wl = Path.Combine(Market.DataDir(), "watchlist.json");
            if (!File.Exists(wl))
            {
                MessageBox.Show(this,
                    "还没有关注名单。\n\n先做一次历史采集 → 回测 → 用「生成关注名单」把准确率高的人存下来。",
                    "缺少 watchlist", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(wl));
                var arr = doc.RootElement.ValueKind == JsonValueKind.Array
                    ? doc.RootElement
                    : doc.RootElement.GetProperty("authors");
                foreach (var e in arr.EnumerateArray())
                {
                    if (e.ValueKind == JsonValueKind.String) authors.Add(e.GetString()!);
                    else
                    {
                        if (e.TryGetProperty("username", out var u) && !string.IsNullOrWhiteSpace(u.GetString()))
                            authors.Add(u.GetString()!);
                        else if (e.TryGetProperty("author", out var a) && !string.IsNullOrWhiteSpace(a.GetString()))
                            authors.Add(a.GetString()!);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"读 watchlist 失败：{ex.Message}", "错误",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (authors.Count == 0)
            {
                MessageBox.Show(this, "watchlist 是空的。", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
        }

        _running = true;
        _collector.Port = (int)_numPort.Value;
        SetButtonState(_btnStart, false);
        SetButtonState(_btnBrowser, false);
        SetButtonState(_btnUse, false);
        SetButtonState(_btnStop, true);
        _cts = new CancellationTokenSource();

        // 采集前先确认浏览器在监听；端口写错/浏览器重启后端口变了都能自动纠正
        if (!await _collector.IsPortAliveAsync(_cts.Token))
        {
            Log($"端口 {_collector.Port} 没监听，自动探测…");
            var found = await _collector.DetectBrowserPortAsync(_cts.Token);
            if (found is int p)
            {
                _collector.Port = p;
                _numPort.Value = p;
                Log($"找到可用的浏览器端口：{p}");
            }
            else
            {
                Log("没找到任何在监听的浏览器。请先启动浏览器：");
                Log("  ① 双击程序目录里的「启动采集浏览器.cmd」，登录后回到这里点「开始采集」");
                Log("  ② 或手动执行：");
                Log($"     {_collector.ManualLaunchHint()}");
                SetStatus("等待浏览器就绪", C_RED);
                _running = false;
                SetButtonState(_btnStart, true);
                SetButtonState(_btnBrowser, true);
                SetButtonState(_btnStop, false);
                _cts.Dispose();
                _cts = null;
                return;
            }
        }

        try
        {
            SetStatus("持续采集中…");
            Log($"模式：{_cmbMode.Text} · 每轮滚动 {_numScrolls.Value} 次 · 窗口 {_numHorizon.Value}h");
            Log("一轮采完立即开始下一轮，点「停止」结束。");

            int round = 0;
            while (!_cts!.IsCancellationRequested)
            {
                round++;
                Log($"===== 第 {round} 轮开始 =====");

                var preds = await _collector.CollectAsync(
                    mode, authors, (int)_numScrolls.Value, (int)_numHorizon.Value, 1, Log, _cts.Token);

                if (preds.Count > 0)
                {
                    Result.Clear();
                    Result.AddRange(preds);
                    int added = SaveToWatch(preds);
                    Log($"本轮 {preds.Count} 条，新增入库 {added} 条");
                    SetButtonState(_btnUse, true);
                    SetStatus($"持续采集中 · 第 {round} 轮 · 本轮 {preds.Count} 条 · 新增 {added}", C_GREEN);
                }
                else
                {
                    Log("本轮没采到有方向的帖子");
                    SetStatus($"持续采集中 · 第 {round} 轮 · 无新数据", C_DIM);
                }

                if (_cts.IsCancellationRequested) break;
                Log($"===== 第 {round} 轮结束，立即开始下一轮 =====");
            }
        }
        catch (OperationCanceledException)
        {
            SetStatus("已停止", C_DIM);
            Log("持续采集已停止。");
        }
        catch (Exception ex)
        {
            SetStatus("采集失败", C_RED);
            Log($"错误：{ex.Message}");
        }
        finally
        {
            _running = false;
            SetButtonState(_btnStart, true);
            SetButtonState(_btnBrowser, true);
            SetButtonState(_btnStop, false);
            _cts?.Dispose();
            _cts = null;
        }
    }

    private static readonly System.Text.Json.JsonSerializerOptions WatchJsonOpts = new()
    {
        PropertyNamingPolicy = new SnakeCasePolicy(),
        IncludeFields = true,
        WriteIndented = true,
    };

    /// <summary>把采集结果追加到 data/binance_watch.json，和盯人共用一个数据源。</summary>
    private int SaveToWatch(List<Prediction> preds)
    {
        try
        {
            var path = Path.Combine(Market.DataDir(), "binance_watch.json");
            var list = new List<Prediction>();
            if (File.Exists(path))
            {
                try
                {
                    list = System.Text.Json.JsonSerializer.Deserialize<List<Prediction>>(
                        File.ReadAllText(path), WatchJsonOpts) ?? new();
                }
                catch { list = new(); }
            }

            var seen = new HashSet<string>(
                list.Select(p => string.IsNullOrEmpty(p.Url) ? p.Author + "|" + p.Text : p.Url));

            int added = 0;
            foreach (var p in preds)
            {
                var key = string.IsNullOrEmpty(p.Url) ? p.Author + "|" + p.Text : p.Url;
                if (!seen.Add(key)) continue;
                list.Add(p);
                added++;
            }

            if (added == 0) return 0;
            list.Sort((x, y) => x.PublishedAt.CompareTo(y.PublishedAt));
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(list, WatchJsonOpts));
            Log($"→ 已存入数据源，累计 {list.Count} 条");
            return added;
        }
        catch (Exception ex)
        {
            Log($"保存失败：{ex.Message}");
            return 0;
        }
    }

    /// <summary>PascalCase → snake_case，和数据文件格式保持一致。</summary>
    private sealed class SnakeCasePolicy : System.Text.Json.JsonNamingPolicy
    {
        public override string ConvertName(string name)
        {
            var sb = new System.Text.StringBuilder(name.Length + 4);
            for (int i = 0; i < name.Length; i++)
            {
                var c = name[i];
                if (char.IsUpper(c) && i > 0) sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }
    }

    private static string Trunc(string s, int n) =>
        string.IsNullOrEmpty(s) ? "" : (s.Length <= n ? s : s[..n].Replace('\n', ' ') + "…");

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _cts?.Cancel();
        _collector.Dispose();
        base.OnFormClosing(e);
    }
}
