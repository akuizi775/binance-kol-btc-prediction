using System.Drawing;
using System.Windows.Forms;

namespace KlineWatch;

/// <summary>
/// K线形态预测 + 模拟盘：
///   1) 用 Gate 现货 K 线识别截图里那些形态（K线形态 + 图形形态）
///   2) 在所选币/周期上统计每个形态的历史胜率、平均收益
///   3) 综合近期命中的形态 → 看涨/看跌/中性 + 置信度
///   4) 附带模拟盘：可手动做多/做空/平仓，也可勾选“自动跟信号”
/// 多个币种（10 个）都在同一个窗口里看，选哪个就观察/模拟哪个。
/// </summary>
internal sealed class PatternForm : Form
{
    private static readonly string[] Symbols =
    {
        "BTCUSDT", "ETHUSDT", "SOLUSDT", "XRPUSDT", "BNBUSDT",
        "DOGEUSDT", "ADAUSDT", "TRXUSDT", "LINKUSDT", "AVAXUSDT",
    };

    private readonly ComboBox _cmbSymbol = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 };
    private readonly ComboBox _cmbInterval = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 60 };
    private readonly Button _btnRefresh = new() { Text = "刷新", Width = 64, Height = 26 };
    private readonly CheckBox _chkAutoRefresh = new() { Text = "自动刷新(2分钟)", AutoSize = true, Checked = true };
    private readonly CheckBox _chkRealtime = new() { Text = "实时盯盘", AutoSize = true, Checked = true };
    private readonly NumericUpDown _numRealtime = new() { Minimum = 10, Maximum = 600, Value = 20, Width = 46 };
    private readonly NumericUpDown _numConf = new() { Minimum = 0, Maximum = 95, Value = 0, Width = 46 };
    private readonly Button _btnReset = new() { Text = "重置", Width = 64, Height = 26 };
    private readonly Button _btnIct = new() { Text = "ICT盯盘", Width = 86, Height = 26 };
    private readonly Button _btnAi = new() { Text = "AI推荐", Width = 86, Height = 26 };
    private readonly Button _btnBacktest = new() { Text = "回测", Width = 64, Height = 26 };
    private readonly Button _btnLong = new() { Text = "模拟做多", Width = 78, Height = 26 };
    private readonly Button _btnShort = new() { Text = "模拟做空", Width = 78, Height = 26 };
    private readonly Button _btnClose = new() { Text = "模拟平仓", Width = 78, Height = 26 };
    private readonly CheckBox _chkVoice = new() { Text = "语音提示", AutoSize = true, Checked = true };

    private readonly Label _lblPredict = new()
    {
        Dock = DockStyle.Top,
        Height = 50,
        Text = "正在加载…",
        TextAlign = ContentAlignment.MiddleLeft,
        Padding = new Padding(8, 0, 8, 0),
        BackColor = Color.FromArgb(248, 248, 252),
        BorderStyle = BorderStyle.FixedSingle,
        Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold),
    };

    private readonly Label _lblPaper = new()
    {
        Dock = DockStyle.Fill,
        Height = 46,
        Text = "模拟盘",
        TextAlign = ContentAlignment.MiddleLeft,
        Padding = new Padding(8, 0, 8, 0),
        BorderStyle = BorderStyle.FixedSingle,
    };

    private readonly DataGridView _gridAll = new();
    private readonly DataGridView _gridStats = new();
    private readonly DataGridView _gridTrades = new();
    private PaperTrade? _openTrade;

    /// <summary>一笔模拟交易（用于「模拟交易记录」表格和日志）。</summary>
    private sealed class PaperTrade
    {
        public DateTime OpenTime;
        public string Symbol = "";
        public int Dir;
        public double Entry;
        public string Why = "";
    }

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

    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 120000 };
    private readonly System.Windows.Forms.Timer _realtimeTimer = new() { Interval = 20000 };
    private readonly CancellationTokenSource _cts = new();

    private readonly Dictionary<string, PatternResult> _results = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _lastSignalKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _lastBarKey = new(StringComparer.OrdinalIgnoreCase);
    private bool _busy;
    private bool _suppress;

    // ---- 模拟盘状态（同一个窗口，一次只持有一个所选币的仓位） ----
    private double _cash = 10000;
    private int _posDir;          // +1 多 / -1 空 / 0 无
    private double _posQty;
    private double _posEntry;
    private string _posSymbol = "";
    private int _trades;
    private int _wins;
    private double _realized;
    private double _lastPrice;

    public PatternForm()
    {
        Text = "KlineWatch预测 · 形态/AI/ICT · 模拟交易";
        Width = 1160;
        Height = 860;
        MinimumSize = new Size(980, 700);
        Font = new Font("Microsoft YaHei UI", 9F);

        BuildUi();

        _cmbSymbol.Items.AddRange(Symbols);
        _cmbInterval.Items.AddRange(new object[] { "1m", "5m", "15m", "30m", "1h", "4h", "1d" });
        _cmbSymbol.SelectedIndex = 0;
        _cmbInterval.SelectedIndex = 2; // 默认 15m，适合实时盯盘

        _btnRefresh.Click += async (_, _) => await RefreshAsync();
        _cmbSymbol.SelectedIndexChanged += (_, _) =>
        {
            if (_suppress) return;
            if (_posDir != 0 && _posSymbol != _cmbSymbol.Text) ClosePosition(_lastPrice, "切换币种");
            if (_results.TryGetValue(_cmbSymbol.Text, out var r)) ShowDetail(r, false);
        };
        _cmbInterval.SelectedIndexChanged += async (_, _) =>
        {
            if (!IsHandleCreated) return;
            await RefreshAsync();
        };
        _chkAutoRefresh.CheckedChanged += (_, _) => _timer.Enabled = _chkAutoRefresh.Checked;
        _timer.Tick += async (_, _) => await RefreshAsync();

        _chkRealtime.CheckedChanged += (_, _) =>
        {
            _realtimeTimer.Interval = (int)_numRealtime.Value * 1000;
            _realtimeTimer.Enabled = _chkRealtime.Checked;
        };
        _numRealtime.ValueChanged += (_, _) => _realtimeTimer.Interval = (int)_numRealtime.Value * 1000;
        _realtimeTimer.Tick += async (_, _) => await RefreshRealtimeAsync();

        _btnIct.Click += (_, _) => new IctLiveForm().Show(this);
        _btnAi.Click += (_, _) => new AiForm(this).Show(this);
        _btnBacktest.Click += (_, _) => new BacktestForm(_cmbSymbol.Text, _cmbInterval.Text).Show(this);
        _btnLong.Click += (_, _) =>
        {
            if (_posDir != 0) { Log("模拟盘已有持仓，先平仓或重置。"); return; }
            if (_lastPrice <= 0) { Log("行情还没加载，先点刷新。"); return; }
            _posSymbol = _cmbSymbol.Text;
            OpenPosition(1, _lastPrice, "手动做多");
        };
        _btnShort.Click += (_, _) =>
        {
            if (_posDir != 0) { Log("模拟盘已有持仓，先平仓或重置。"); return; }
            if (_lastPrice <= 0) { Log("行情还没加载，先点刷新。"); return; }
            _posSymbol = _cmbSymbol.Text;
            OpenPosition(-1, _lastPrice, "手动做空");
        };
        _btnClose.Click += (_, _) =>
        {
            if (_posDir == 0) { Log("当前没有模拟持仓。"); return; }
            ClosePosition(_lastPrice, "手动平仓");
        };
        _btnReset.Click += (_, _) =>
        {
            if (_posDir != 0) ClosePosition(_lastPrice, "重置前平仓");
            _cash = 10000; _trades = 0; _wins = 0; _realized = 0;
            _openTrade = null;
            _gridTrades.Rows.Clear();
            Log("模拟盘已重置：资金 10,000 USDT。");
            UpdatePaperLabel(_lastPrice);
        };

        Shown += async (_, _) =>
        {
            _timer.Enabled = _chkAutoRefresh.Checked;
            _realtimeTimer.Interval = (int)_numRealtime.Value * 1000;
            _realtimeTimer.Enabled = _chkRealtime.Checked;
            await RefreshAsync();
        };
        FormClosing += (_, _) => { _timer.Stop(); _realtimeTimer.Stop(); _cts.Cancel(); };

        Log("说明：形态按截图的规则用 K 线做近似识别；历史胜率 = 该币/该周期过去 300 根 K 线里此形态出现后 5 根 K 线的胜率。");
        Log("胜率/平均收益只是历史样本，不是未来保证。模拟盘 1 倍、每次 20% 权益、手续费 0.05%。");
        Log("全程自动：无需手动操作。新收线出现形态且置信度≥阈值 → 自动入场做多/做空；反向形态 → 自动反手；形态消失 → 自动离场。");
        Log("你只需要看「模拟交易记录」和盈亏；点「重置」可清空模拟盘重新开始。");
        Log("右上角「ICT盯盘」保留了原来的 ICT 结构盯盘（扫单 → MSS → OTE，多标的篮子）。");
        Log("右上角「AI推荐」：多周期（15m/1h/4h）形态 + 历史胜率加权，给出做多/做空/观望 + 置信度 + 理由；双击或「跟单」可接入模拟盘。");
        Log("新增：「回测」支持 形态/ICT 两种策略；「模拟做多/模拟做空/模拟平仓」可手动操作；勾选「语音提示」会在新信号时用系统语音播报。");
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
        top.Controls.Add(Lbl("币种"));
        top.Controls.Add(_cmbSymbol);
        top.Controls.Add(Lbl("周期"));
        top.Controls.Add(_cmbInterval);
        top.Controls.Add(_btnRefresh);
        top.Controls.Add(_chkAutoRefresh);
        top.Controls.Add(_chkRealtime);
        top.Controls.Add(_numRealtime);
        top.Controls.Add(Lbl("秒"));
        top.Controls.Add(Lbl("置信度≥"));
        top.Controls.Add(_numConf);
        top.Controls.Add(Lbl("%"));
        top.Controls.Add(_btnReset);
        top.Controls.Add(_btnLong);
        top.Controls.Add(_btnShort);
        top.Controls.Add(_btnClose);
        top.Controls.Add(Lbl("|"));
        top.Controls.Add(_btnIct);
        top.Controls.Add(_btnAi);
        top.Controls.Add(_btnBacktest);
        top.Controls.Add(_chkVoice);

        SetupAllGrid();
        SetupStatsGrid();
        SetupTradesGrid();

        var paperPanel = new Panel { Dock = DockStyle.Fill, Height = 46 };
        paperPanel.Controls.Add(_lblPaper);

        var statsLabel = new Label
        {
            Text = "形态明细（近期命中；若近期无命中则显示历史统计）",
            AutoSize = true,
            Margin = new Padding(8, 6, 2, 0),
        };

        var tradesLabel = new Label
        {
            Text = "模拟交易记录（时间 / 币种 / 方向 / 开仓价 / 离场价 / 盈亏）",
            AutoSize = true,
            Margin = new Padding(8, 6, 2, 0),
        };

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 9,
            Padding = new Padding(6),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 200));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 130));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 110));

        root.Controls.Add(top, 0, 0);
        root.Controls.Add(_lblPredict, 0, 1);
        root.Controls.Add(_gridAll, 0, 2);
        root.Controls.Add(statsLabel, 0, 3);
        root.Controls.Add(_gridStats, 0, 4);
        root.Controls.Add(tradesLabel, 0, 5);
        root.Controls.Add(_gridTrades, 0, 6);
        root.Controls.Add(paperPanel, 0, 7);
        root.Controls.Add(_log, 0, 8);
        Controls.Add(root);
    }

    private void SetupAllGrid()
    {
        InitGrid(_gridAll);
        AddCol(_gridAll, "symbol", "币种", 14);
        AddCol(_gridAll, "price", "最新价", 14);
        AddCol(_gridAll, "chg", "最近一根%", 11);
        AddCol(_gridAll, "pred", "预测", 11);
        AddCol(_gridAll, "conf", "置信度", 10);
        AddCol(_gridAll, "hits", "近期形态", 40);
        _gridAll.CellClick += (_, e) =>
        {
            if (e.RowIndex < 0) return;
            if (_gridAll.Rows[e.RowIndex].Tag is string sym && _cmbSymbol.Items.Contains(sym))
                _cmbSymbol.SelectedItem = sym;
        };
    }

    private void SetupStatsGrid()
    {
        InitGrid(_gridStats);
        AddCol(_gridStats, "name", "形态", 16);
        AddCol(_gridStats, "dir", "方向", 9);
        AddCol(_gridStats, "win", "历史胜率", 12);
        AddCol(_gridStats, "avg", "平均收益", 12);
        AddCol(_gridStats, "cnt", "出现次数", 10);
        AddCol(_gridStats, "desc", "说明", 41);
    }

    private void SetupTradesGrid()
    {
        InitGrid(_gridTrades);
        AddCol(_gridTrades, "time", "时间", 10);
        AddCol(_gridTrades, "symbol", "币种", 11);
        AddCol(_gridTrades, "dir", "方向", 9);
        AddCol(_gridTrades, "entry", "开仓价", 11);
        AddCol(_gridTrades, "last", "最新价", 11);
        AddCol(_gridTrades, "exit", "离场价", 11);
        AddCol(_gridTrades, "pnl", "盈亏(USDT)", 13);
        AddCol(_gridTrades, "note", "说明", 24);
    }

    private static void InitGrid(DataGridView g)
    {
        g.ReadOnly = true;
        g.AllowUserToAddRows = false;
        g.AllowUserToDeleteRows = false;
        g.RowHeadersVisible = false;
        g.AutoGenerateColumns = false;
        g.Dock = DockStyle.Fill;
        g.BackgroundColor = Color.White;
        g.BorderStyle = BorderStyle.None;
        g.RowTemplate.Height = 24;
        g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        g.MultiSelect = false;
        g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
    }

    private static void AddCol(DataGridView g, string name, string header, int weight)
    {
        g.Columns.Add(new DataGridViewTextBoxColumn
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

    // ============================ 刷新 ============================

    private async Task RefreshAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            string interval = _cmbInterval.Text;
            string selected = _cmbSymbol.Text;
            var symbols = Symbols.ToList();

            var tasks = symbols.Select(s => PatternEngine.GetKlinesAsync(s, interval, 300, _cts.Token)).ToArray();
            var bars = await Task.WhenAll(tasks);

            var results = await Task.Run(() =>
            {
                var list = new List<PatternResult>();
                for (int k = 0; k < symbols.Count; k++)
                {
                    var b = bars[k];
                    if (b is null) continue;
                    try { list.Add(PatternEngine.Analyze(symbols[k], interval, b)); }
                    catch { }
                }
                return list;
            }, _cts.Token);

            _results.Clear();
            foreach (var r in results) _results[r.Symbol] = r;

            _gridAll.Rows.Clear();
            foreach (var r in results)
            {
                string hit = r.Latest.Count > 0 ? string.Join("、", r.Latest.Take(3).Select(h => h.Name)) : "—";
                int idx = _gridAll.Rows.Add(
                    r.Symbol,
                    r.Price.ToString("N2"),
                    $"{r.ChangePct:+0.00;-0.00;0.00}%",
                    DirText(r.Direction),
                    r.Direction == 0 ? "—" : r.Confidence + "%",
                    hit);
                var row = _gridAll.Rows[idx];
                row.Tag = r.Symbol;
                row.Cells[3].Style.ForeColor = DirColor(r.Direction);
                row.Cells[3].Style.Font = new Font(_gridAll.Font, FontStyle.Bold);
            }

            if (_results.TryGetValue(selected, out var sel)) ShowDetail(sel);
            else
            {
                _lblPredict.Text = $"{selected} · {interval}：数据获取失败（Gate K 线接口）";
                _gridStats.Rows.Clear();
            }

            if (results.Count == 0) Log($"{interval} 周期：K 线全部获取失败，稍后重试。");
            else Log($"{interval} 周期已刷新：{results.Count} 个币。");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log("刷新出错：" + ex.Message); }
        finally { _busy = false; }
    }

    private void ShowDetail(PatternResult r, bool allowAuto = true)
    {
        string dirText = DirText(r.Direction);
        _lblPredict.Text = r.Symbol + " · " + r.Interval + " · 最新价 " + r.Price.ToString("N2") +
                           " · 预测：" + dirText + (r.Direction == 0 ? "" : $"（置信度 {r.Confidence}%）") +
                           "\n依据：" + (string.IsNullOrEmpty(r.Reason) ? "—" : r.Reason + "（历史胜率/平均收益见下表）");
        _lblPredict.ForeColor = r.Direction > 0 ? Color.FromArgb(200, 30, 60)
            : r.Direction < 0 ? Color.FromArgb(0, 130, 70)
            : Color.DimGray;

        _gridStats.Rows.Clear();
        var items = r.Latest.Count > 0 ? r.Latest : r.Stats;
        foreach (var h in items.Take(30))
        {
            int idx = _gridStats.Rows.Add(
                h.Name,
                DirText(h.Dir),
                h.Count > 0 ? (h.WinRate * 100).ToString("0.0") + "%" : "—",
                h.Count > 0 ? $"{h.AvgReturn:+0.00;-0.00}%" : "—",
                h.Count,
                string.IsNullOrEmpty(h.Desc) ? "历史统计" : h.Desc);
            var row = _gridStats.Rows[idx];
            row.Cells[1].Style.ForeColor = DirColor(h.Dir);
        }

        _lastPrice = r.Price;
        UpdatePaperLabel(_lastPrice);

        if (!allowAuto || r.Bars.Count == 0) return;

        string barId = r.Bars[^1].Time.ToString();
        string signalKey = r.Direction == 0 ? "none" : $"{barId}|{r.Direction}";
        bool newSignal = signalKey != "none" &&
                         (!_lastSignalKey.TryGetValue(r.Symbol, out var oldKey) || oldKey != signalKey);
        _lastSignalKey[r.Symbol] = signalKey;

        bool newBar = !_lastBarKey.TryGetValue(r.Symbol, out var lastBar) || lastBar != barId;
        _lastBarKey[r.Symbol] = barId;

        if (newSignal)
        {
            string names = string.Join("、", r.Latest.Select(h => h.Name));
            Log($"[信号] {r.Symbol} {r.Interval}：{DirText(r.Direction)}，置信度 {r.Confidence}%（{names}）");
            if (_chkVoice.Checked)
                Voice.Speak($"{r.Symbol.Replace("USDT", "")}，{DirText(r.Direction)}，置信度 {r.Confidence}%");
        }

        // 全自动：每根新收线的 K 线处理一次（同一根 K 线反复刷新不重复操作）
        if (!newBar) return;

        int target = 0;
        if (r.Direction != 0 && r.Confidence >= (int)_numConf.Value) target = r.Direction;

        if (target == _posDir) return;

        if (_posDir != 0)
        {
            string why = target == 0 ? "形态消失 自动离场" : "反向形态 自动离场";
            ClosePosition(_lastPrice, why);
        }

        if (target != 0)
        {
            _posSymbol = r.Symbol;
            OpenPosition(target, _lastPrice, "形态信号 自动入场");
        }
    }

    /// <summary>实时盯盘：只刷新所选币/所选周期，发现新形态信号就按方向自动开仓/反手。</summary>
    private async Task RefreshRealtimeAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            string sym = _cmbSymbol.Text;
            string interval = _cmbInterval.Text;
            var bars = await PatternEngine.GetKlinesAsync(sym, interval, 300, _cts.Token);
            if (bars is null) return;

            var r = await Task.Run(() => PatternEngine.Analyze(sym, interval, bars), _cts.Token);
            _results[sym] = r;

            foreach (DataGridViewRow row in _gridAll.Rows)
            {
                if (row.Tag is not string s || s != sym) continue;
                row.Cells[1].Value = r.Price.ToString("N2");
                row.Cells[2].Value = $"{r.ChangePct:+0.00;-0.00;0.00}%";
                row.Cells[3].Value = DirText(r.Direction);
                row.Cells[3].Style.ForeColor = DirColor(r.Direction);
                row.Cells[4].Value = r.Direction == 0 ? "—" : r.Confidence + "%";
                row.Cells[5].Value = r.Latest.Count > 0 ? string.Join("、", r.Latest.Take(3).Select(h => h.Name)) : "—";
                break;
            }

            ShowDetail(r);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log("实时刷新出错：" + ex.Message); }
        finally { _busy = false; }
    }

    private static string DirText(int dir) => dir > 0 ? "看涨" : dir < 0 ? "看跌" : "中性";

    private static Color DirColor(int dir) =>
        dir > 0 ? Color.FromArgb(200, 30, 60) : dir < 0 ? Color.FromArgb(0, 130, 70) : Color.DimGray;

    // ============================ 模拟盘 ============================

    /// <summary>
    /// AI 推荐跟单：切换币种并在模拟盘开仓；同时暂停原来的实时形态自动交易，避免被覆盖。
    /// </summary>
    public void ApplyAiRecommendation(string symbol, int dir, double price, string reason, string why = "AI推荐")
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => ApplyAiRecommendation(symbol, dir, price, reason, why)));
            return;
        }
        if (dir == 0 || price <= 0) return;

        // 模拟盘一次只持有一个仓位：已有持仓时不再自动换仓，避免“开仓价=平仓价”来回切换、纯亏手续费
        if (_posDir != 0)
        {
            if (_posDir == dir && _posSymbol == symbol)
            {
                Log($"[AI] 已持有 {symbol} 同方向仓位，保持。");
                return;
            }
            Log($"[AI] 已有 {_posSymbol} 持仓，未换仓（避免来回切换白付手续费）。要跟这条推荐，请先点「重置」模拟盘。");
            return;
        }

        if (_cmbSymbol.Items.Contains(symbol))
        {
            _suppress = true;
            _cmbSymbol.SelectedItem = symbol;
            _suppress = false;
        }

        if (_posDir == dir && _posSymbol == symbol)
        {
            Log($"[AI] 已持有 {symbol} 同方向仓位，保持。");
            return;
        }

        _chkRealtime.Checked = false;
        _lastPrice = price;
        _posSymbol = symbol;
        OpenPosition(dir, price, $"{why}：{reason}");
        Log("[AI] 已暂停原实时形态自动交易（避免覆盖 AI 仓位）；想恢复就重新勾选「实时盯盘」。");
    }

    private void OpenPosition(int dir, double price, string why)
    {
        if (price <= 0 || _posDir != 0) return;
        double notional = _cash * 0.2;
        if (notional < 10) { Log("余额不足，无法开仓。"); return; }
        double qty = notional / price;
        double fee = notional * 0.0005;
        _cash -= fee;
        _posDir = dir;
        _posQty = qty;
        _posEntry = price;
        if (string.IsNullOrEmpty(_posSymbol)) _posSymbol = _cmbSymbol.Text;

        var trade = new PaperTrade
        {
            OpenTime = DateTime.Now,
            Symbol = _posSymbol,
            Dir = dir,
            Entry = price,
            Why = why,
        };
        _openTrade = trade;

        string dirTxt = dir > 0 ? "做多" : "做空";
        _gridTrades.Rows.Insert(0,
            trade.OpenTime.ToString("HH:mm:ss"), trade.Symbol, dirTxt,
            price.ToString("N2"), price.ToString("N2"), "—", "持仓中", why);
        var row = _gridTrades.Rows[0];
        row.Tag = trade;
        row.Cells[2].Style.ForeColor = dir > 0 ? Color.FromArgb(200, 30, 60) : Color.FromArgb(0, 130, 70);

        Log($"[模拟盘] {why}{(dir > 0 ? "做多" : "做空")} {qty:0.######} @ {price:N2}，名义 {notional:N0} USDT，手续费 {fee:N2}");
        UpdatePaperLabel(price);
    }

    private void ClosePosition(double price, string why)
    {
        if (_posDir == 0 || price <= 0) return;
        double gross = _posDir * (price - _posEntry) * _posQty;
        double fee = price * _posQty * 0.0005;
        double pnl = gross - fee;
        _cash += pnl;
        _realized += pnl;
        _trades++;
        if (pnl > 0) _wins++;

        string sym = _posSymbol;
        int dir = _posDir;

        if (_openTrade is not null)
        {
            foreach (DataGridViewRow r in _gridTrades.Rows)
            {
                if (!ReferenceEquals(r.Tag, _openTrade)) continue;
                r.Cells[4].Value = price.ToString("N2");                 // 最新价
                r.Cells[5].Value = price.ToString("N2");                 // 离场价
                r.Cells[6].Value = $"{pnl:+0.00;-0.00}";
                r.Cells[6].Style.ForeColor = pnl >= 0 ? Color.FromArgb(200, 30, 60) : Color.FromArgb(0, 130, 70);
                r.Cells[7].Value = why;
                break;
            }
            _openTrade = null;
        }

        Log($"[模拟盘] {why}：平{(_posDir > 0 ? "多" : "空")} @ {price:N2}，盈亏 {pnl:+0.00;-0.00} USDT（手续费 {fee:N2}）");
        // 记录行：时间 · 币种 · 最新价 · 做多/做空 · 离场价 · 盈亏
        Log($"时间 {DateTime.Now:HH:mm:ss} · {sym} 最新价 {price:N2} · {(dir > 0 ? "做多" : "做空")} · 离场 {price:N2} · 盈亏 {pnl:+0.00;-0.00} USDT");

        _posDir = 0; _posQty = 0; _posEntry = 0; _posSymbol = "";
        UpdatePaperLabel(price);
    }

    private void UpdatePaperLabel(double price)
    {
        if (IsDisposed) return;
        double eq = _cash;
        string posTxt = "无";
        if (_posDir != 0 && price > 0)
        {
            double upnl = _posDir * (price - _posEntry) * _posQty;
            eq += upnl;
            posTxt = $"{(_posDir > 0 ? "多" : "空")} {_posQty:0.######} @ {_posEntry:N2}，浮盈 {upnl:+0.00;-0.00}";

            if (_openTrade is not null)
            {
                foreach (DataGridViewRow r in _gridTrades.Rows)
                {
                    if (!ReferenceEquals(r.Tag, _openTrade)) continue;
                    r.Cells[4].Value = price.ToString("N2");                       // 最新价
                    r.Cells[6].Value = $"浮盈 {upnl:+0.00;-0.00}";                 // 浮动盈亏
                    r.Cells[6].Style.ForeColor = upnl >= 0 ? Color.FromArgb(200, 30, 60) : Color.FromArgb(0, 130, 70);
                    break;
                }
            }
        }
        string wr = _trades > 0 ? (_wins * 100.0 / _trades).ToString("0.#") + "%" : "—";
        _lblPaper.Text = $"模拟盘（1x · 每次 20% 权益 · 手续费 0.05%）  余额 {_cash:N2} USDT · 权益 {eq:N2} · 持仓 {posTxt} · " +
                         $"已实现 {_realized:+0.00;-0.00} · 交易 {_trades} 笔 · 胜率 {wr}";
    }
}
