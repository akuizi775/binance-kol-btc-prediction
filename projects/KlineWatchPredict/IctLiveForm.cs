using System.Drawing;
using System.Media;
using System.Windows.Forms;

namespace KlineWatch;

/// <summary>
/// 保留的 ICT 盯盘：扫单 → MSS → OTE 回撤。
/// 每轮抓多个交易对的 K 线，用 ICT 结构引擎判断最后一根是「挂单 / 持仓 / 无信号」。
/// 只提示，不自动下单。
/// </summary>
internal sealed class IctLiveForm : Form
{
    private readonly TextBox _txtSymbols = new() { Text = "BTCUSDT,ETHUSDT", Width = 220 };
    private readonly ComboBox _cmbInterval = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 64 };
    private readonly ComboBox _cmbRefresh = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80 };
    private readonly Button _btnLive = new() { Text = "▶ 开始盯盘", Width = 108, Height = 26 };
    private readonly Button _btnOnce = new() { Text = "刷新一次", Width = 78, Height = 26 };
    private readonly CheckBox _chkSound = new() { Text = "提示音", Checked = true, AutoSize = true };
    private readonly CheckBox _chkVoice = new() { Text = "语音提示", Checked = true, AutoSize = true };

    private readonly Label _lblSignal = new()
    {
        Dock = DockStyle.Top,
        Height = 36,
        Text = "未开始 · 填交易对后点「开始盯盘」",
        TextAlign = ContentAlignment.MiddleLeft,
        Padding = new Padding(8, 0, 8, 0),
        BackColor = Color.FromArgb(248, 248, 252),
        BorderStyle = BorderStyle.FixedSingle,
        Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold),
    };

    private readonly Label _lblMeta = new()
    {
        Dock = DockStyle.Top,
        Height = 22,
        Text = "ICT 结构：扫单 → MSS → OTE 回撤",
        TextAlign = ContentAlignment.MiddleLeft,
        Padding = new Padding(8, 0, 8, 0),
    };

    private readonly DataGridView _grid = new();

    private readonly TextBox _log = new()
    {
        Dock = DockStyle.Fill,
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Both,
        WordWrap = false,
        Font = new Font("Consolas", 8.5F),
        BackColor = Color.FromArgb(24, 24, 28),
        ForeColor = Color.Gainsboro,
        BorderStyle = BorderStyle.None,
    };

    private readonly Label _status = new()
    {
        Dock = DockStyle.Top,
        Height = 22,
        Text = "未开始",
        TextAlign = ContentAlignment.MiddleLeft,
        Padding = new Padding(6, 0, 6, 0),
    };

    private readonly System.Windows.Forms.Timer _timer = new();
    private readonly Dictionary<string, LiveMonitor.Scan> _basket = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _alerted = new();
    private bool _on, _busy;

    public IctLiveForm()
    {
        Text = "ICT盯盘 · 扫单 → MSS → OTE";
        Width = 1100;
        Height = 720;
        MinimumSize = new Size(900, 580);
        Font = new Font("Microsoft YaHei UI", 9F);

        BuildUi();

        _cmbInterval.Items.AddRange(new object[] { "5m", "15m", "30m", "1h", "4h" });
        _cmbInterval.SelectedIndex = 1;
        _cmbRefresh.Items.AddRange(new object[] { "15 秒", "30 秒", "60 秒", "5 分钟" });
        _cmbRefresh.SelectedIndex = 1;

        _timer.Tick += async (_, _) => await RefreshAsync(false);

        _btnLive.Click += async (_, _) =>
        {
            if (_on)
            {
                _on = false;
                _timer.Stop();
                _btnLive.Text = "▶ 开始盯盘";
                _status.Text = "盯盘已停止";
                return;
            }

            _on = true;
            _btnLive.Text = "■ 停止盯盘";
            _timer.Interval = RefreshMs();
            _timer.Start();
            _status.Text = "盯盘中…";
            await RefreshAsync(true);
        };

        _btnOnce.Click += async (_, _) => await RefreshAsync(true);
        FormClosing += (_, _) => _timer.Stop();

        Log("ICT盯盘：扫单 → MSS → OTE 回撤；只提示挂单/持仓/无信号，不自动下单。");
        Log("数据：币安公开 K 线（自动探测本地代理）。多个交易对用逗号分隔。");
    }

    private void BuildUi()
    {
        var top = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            WrapContents = true,
            Padding = new Padding(8, 8, 8, 0),
        };
        top.Controls.Add(Lbl("盯盘自选"));
        top.Controls.Add(_txtSymbols);
        top.Controls.Add(Lbl("周期"));
        top.Controls.Add(_cmbInterval);
        top.Controls.Add(Lbl("间隔"));
        top.Controls.Add(_cmbRefresh);
        top.Controls.Add(_btnLive);
        top.Controls.Add(_btnOnce);
        top.Controls.Add(_chkSound);
        top.Controls.Add(_chkVoice);

        SetupGrid();

        var logPanel = new Panel { Dock = DockStyle.Fill };
        logPanel.Controls.Add(_log);
        logPanel.Controls.Add(_status);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(6),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 130));

        root.Controls.Add(top, 0, 0);
        root.Controls.Add(_lblSignal, 0, 1);
        root.Controls.Add(_lblMeta, 0, 2);
        root.Controls.Add(_grid, 0, 3);
        root.Controls.Add(logPanel, 0, 4);
        Controls.Add(root);
    }

    private void SetupGrid()
    {
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.RowHeadersVisible = false;
        _grid.AutoGenerateColumns = false;
        _grid.Dock = DockStyle.Fill;
        _grid.BackgroundColor = Color.White;
        _grid.BorderStyle = BorderStyle.None;
        _grid.RowTemplate.Height = 24;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;

        Add("symbol", "标的", 9);
        Add("state", "状态", 9);
        Add("price", "现价", 11);
        Add("entry", "挂单/入场", 12);
        Add("stop", "止损", 11);
        Add("target", "目标", 11);
        Add("rr", "RR", 6);
        Add("bars", "剩", 5);
        Add("note", "说明", 26);

        void Add(string name, string header, int weight) =>
            _grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = name,
                HeaderText = header,
                FillWeight = weight,
                SortMode = DataGridViewColumnSortMode.NotSortable,
                ReadOnly = true,
            });
    }

    private Label Lbl(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Margin = new Padding(8, 9, 2, 0),
    };

    private int RefreshMs() => _cmbRefresh.SelectedIndex switch
    {
        0 => 15_000,
        1 => 30_000,
        2 => 60_000,
        _ => 300_000,
    };

    private void Log(string s)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => Log(s))); } catch { }
            return;
        }
        _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {s}{Environment.NewLine}");
    }

    private async Task RefreshAsync(bool manual)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var symbols = _txtSymbols.Text
                .Split(new[] { ',', '，', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim().ToUpperInvariant())
                .Where(s => s.Length > 0)
                .Distinct()
                .ToList();

            if (symbols.Count == 0)
            {
                _lblSignal.Text = "先填盯盘交易对，例如 BTCUSDT,ETHUSDT";
                _lblSignal.ForeColor = Color.Red;
                return;
            }

            string interval = _cmbInterval.Text;
            var strat = new StrategyConfig();

            var basket = new Dictionary<string, LiveMonitor.Scan>(StringComparer.OrdinalIgnoreCase);
            var failures = new List<(string Symbol, string Error)>();

            for (int i = 0; i < symbols.Count; i++)
            {
                string sym = symbols[i];
                _lblSignal.ForeColor = Color.DimGray;
                _lblSignal.Text = symbols.Count > 1
                    ? $"扫描中 {i + 1}/{symbols.Count} · {sym} …"
                    : $"刷新中… {DateTime.Now:HH:mm:ss}";

                var scan = await new LiveMonitor(() => DataFeed.FetchBinanceAsync(sym, interval, 1500, null)).ScanAsync(strat);
                if (scan is null) failures.Add((sym, DataFeed.LastFetchError));
                else basket[sym] = scan;

                if (basket.Count == 0 && failures.Count >= 2) break;
            }

            UpdateGrid(basket, failures);

            if (basket.Count == 0)
            {
                string detail = failures.Count > 0 ? failures[0].Error : "无数据";
                Log("ICT盯盘失败：" + detail);
                _lblSignal.Text = "拿不到实时行情：" + detail;
                _lblSignal.ForeColor = Color.Red;
                _status.Text = "ICT盯盘：行情获取失败（详细原因见日志）";
                return;
            }

            var best = basket.Values.Where(s => s.Signal.Kind == "pending")
                           .OrderByDescending(s => s.Signal.Rr).FirstOrDefault()
                       ?? basket.Values.FirstOrDefault(s => s.Signal.Kind == "open")
                       ?? basket.Values.First();

            ShowSignal(best.Signal);

            var currentKeys = basket.Values.Select(s => s.Signal.Key).ToHashSet();
            _alerted.IntersectWith(currentKeys);

            var fresh = basket.Values
                .Where(s => s.Signal.HasAction && !_alerted.Contains(s.Signal.Key))
                .OrderByDescending(s => s.Signal.Kind == "pending" ? s.Signal.Rr : 0)
                .ToList();
            foreach (var s in fresh) _alerted.Add(s.Signal.Key);

            if (fresh.Count > 0)
            {
                foreach (var s in fresh) Log($"[ICT] {s.Signal.Symbol} {s.Signal.Summary}");
                _status.Text = "ICT盯盘：" + string.Join(" / ",
                    fresh.Select(s => $"{s.Signal.Symbol} {s.Signal.ActionText} {ChartRenderer.FmtPrice(s.Signal.Entry)}"));
                if (_chkSound.Checked)
                {
                    try { SystemSounds.Exclamation.Play(); } catch { }
                }
                if (_chkVoice.Checked)
                    Voice.Speak("ICT，" + string.Join("；", fresh.Select(s =>
                        $"{s.Signal.Symbol.Replace("USDT", "")}，{s.Signal.ActionText}")));
            }
            else if (manual)
            {
                int pendingCount = basket.Values.Count(s => s.Signal.Kind == "pending");
                int openCount = basket.Values.Count(s => s.Signal.Kind == "open");
                _status.Text = $"ICT盯盘 {DateTime.Now:HH:mm:ss} · 扫描 {basket.Count} 个标的 · 挂单 {pendingCount} · 持仓 {openCount} · 其余无信号";
            }

            if (failures.Count > 0)
                Log("部分失败：" + string.Join("；", failures.Select(f => f.Symbol + " " + f.Error)));
        }
        catch (Exception ex)
        {
            _lblSignal.Text = "ICT盯盘失败：" + ex.Message;
            _lblSignal.ForeColor = Color.Red;
        }
        finally { _busy = false; }
    }

    private void UpdateGrid(Dictionary<string, LiveMonitor.Scan> basket, List<(string Symbol, string Error)> failures)
    {
        _basket.Clear();
        foreach (var kv in basket) _basket[kv.Key] = kv.Value;

        _grid.Rows.Clear();
        foreach (var kv in basket.OrderBy(k => Rank(k.Value.Signal)).ThenBy(k => k.Key))
        {
            var sig = kv.Value.Signal;
            int idx = _grid.Rows.Add(
                sig.Symbol,
                StateText(sig),
                ChartRenderer.FmtPrice(sig.LastPrice),
                sig.Kind == "none" ? "" : ChartRenderer.FmtPrice(sig.Entry),
                sig.Kind == "none" ? "" : ChartRenderer.FmtPrice(sig.Stop),
                sig.Kind == "none" ? "" : ChartRenderer.FmtPrice(sig.Target),
                sig.Kind == "none" ? "" : $"{sig.Rr:0.0}",
                sig.Kind == "pending" ? sig.ExpiresInBars.ToString() : "",
                sig.Kind == "none" ? "无信号" : sig.Reason);
            _grid.Rows[idx].Cells[1].Style.ForeColor = sig.Kind switch
            {
                "pending" => Color.FromArgb(210, 153, 34),
                "open" => sig.Direction == 1 ? Color.FromArgb(0, 130, 70) : Color.FromArgb(200, 30, 60),
                _ => Color.Gray,
            };
        }

        foreach (var f in failures)
            _grid.Rows.Add(f.Symbol, "失败", "—", "—", "—", "—", "—", "", f.Error);
    }

    private void ShowSignal(LiveSignal sig)
    {
        var color = sig.Kind switch
        {
            "pending" => Color.FromArgb(180, 120, 20),
            "open" => sig.Direction == 1 ? Color.FromArgb(0, 130, 70) : Color.FromArgb(200, 30, 60),
            _ => Color.DimGray,
        };
        _lblSignal.ForeColor = color;

        _lblSignal.Text = sig.Kind switch
        {
            "pending" => $"{sig.ActionText}  {ChartRenderer.FmtPrice(sig.Entry)}" +
                         $"      止损 {ChartRenderer.FmtPrice(sig.Stop)}" +
                         $"      目标 {ChartRenderer.FmtPrice(sig.Target)}" +
                         $"      RR {sig.Rr:0.0}      剩 {sig.ExpiresInBars} 根",
            "open" => $"{sig.ActionText}  {ChartRenderer.FmtPrice(sig.Entry)}" +
                      $"      浮盈 {sig.UnrealizedR:+0.00;-0.00;0.00}R" +
                      $"      止损 {ChartRenderer.FmtPrice(sig.Stop)}" +
                      $"      目标 {ChartRenderer.FmtPrice(sig.Target)}",
            _ => $"无信号 · 现价 {ChartRenderer.FmtPrice(sig.LastPrice)} · 等 扫单 → MSS → OTE 回撤",
        };

        _lblMeta.Text = $"{(sig.IsStale || !_on ? "回放" : "实时")} {sig.BarTime:MM-dd HH:mm} UTC" +
                        $" · 现价 {ChartRenderer.FmtPrice(sig.LastPrice)}" +
                        (sig.DataNote.Length > 0 ? " · " + sig.DataNote : "");
    }

    private static int Rank(LiveSignal s) => s.Kind switch { "pending" => 0, "open" => 1, _ => 2 };

    private static string StateText(LiveSignal s) => s.Kind switch
    {
        "pending" => "挂单",
        "open" => s.Direction == 1 ? "持仓多" : "持仓空",
        _ => "无信号",
    };
}
