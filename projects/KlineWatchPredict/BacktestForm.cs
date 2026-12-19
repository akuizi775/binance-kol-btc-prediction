using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace KlineWatch;

/// <summary>
/// 独立回测窗口：
///   · 形态：Gate 现货 K 线，按 KlineWatch 的形态置信度，下一根开盘入场、持有 N 根收盘离场
///   · ICT：币安现货 K 线，用 KlineWatch 原来的 Pipeline/BacktestEngine 完整撮合
/// </summary>
internal sealed class BacktestForm : Form
{
    private static readonly string[] Symbols =
    {
        "BTCUSDT", "ETHUSDT", "SOLUSDT", "XRPUSDT", "BNBUSDT",
        "DOGEUSDT", "ADAUSDT", "TRXUSDT", "LINKUSDT", "AVAXUSDT",
    };

    private readonly ComboBox _cmbMode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    private readonly ComboBox _cmbSymbol = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 };
    private readonly ComboBox _cmbInterval = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 64 };
    private readonly NumericUpDown _numBars = new() { Minimum = 200, Maximum = 1000, Value = 600, Width = 64 };
    private readonly NumericUpDown _numConf = new() { Minimum = 0, Maximum = 95, Value = 50, Width = 48 };
    private readonly NumericUpDown _numHold = new() { Minimum = 1, Maximum = 30, Value = 5, Width = 48 };
    private readonly Button _btnRun = new() { Text = "▶ 运行回测", Width = 100, Height = 28 };
    private readonly Label _lblSummary = new();
    private readonly Label _lblStatus = new();
    private readonly DataGridView _grid = new();
    private readonly TextBox _log = new();
    private CancellationTokenSource? _cts;
    private bool _busy;

    private sealed class BtRow
    {
        public string Time = "", Direction = "", Symbol = "", Entry = "", Exit = "", Hold = "", Ret = "", Pnl = "", Note = "";
    }

    public BacktestForm(string symbol = "BTCUSDT", string interval = "15m")
    {
        Text = "KlineWatch 回测 · 形态 / ICT";
        Width = 1180;
        Height = 760;
        MinimumSize = new Size(980, 600);
        Font = new Font("Microsoft YaHei UI", 9F);
        StartPosition = FormStartPosition.CenterParent;

        BuildUi();
        _cmbMode.Items.AddRange(new object[] { "形态（Gate现货）", "ICT（币安现货）" });
        _cmbMode.SelectedIndex = 0;
        _cmbSymbol.Items.AddRange(Symbols);
        _cmbSymbol.SelectedIndex = Math.Max(0, Array.IndexOf(Symbols, symbol));
        _cmbInterval.Items.AddRange(new object[] { "1m", "5m", "15m", "30m", "1h", "4h", "1d" });
        _cmbInterval.SelectedIndex = Math.Max(0, Array.IndexOf(new[] { "1m", "5m", "15m", "30m", "1h", "4h", "1d" }, interval));

        _btnRun.Click += async (_, _) => await RunAsync();
        _cmbMode.SelectedIndexChanged += (_, _) => UpdateModeUi();
        FormClosing += (_, _) => { try { _cts?.Cancel(); } catch { } };
        UpdateModeUi();
    }

    private void BuildUi()
    {
        var top = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, WrapContents = true,
            Padding = new Padding(8, 8, 8, 0),
        };
        top.Controls.Add(Lbl("策略"));
        top.Controls.Add(_cmbMode);
        top.Controls.Add(Lbl("币种"));
        top.Controls.Add(_cmbSymbol);
        top.Controls.Add(Lbl("周期"));
        top.Controls.Add(_cmbInterval);
        top.Controls.Add(Lbl("K线数"));
        top.Controls.Add(_numBars);
        top.Controls.Add(Lbl("置信度≥"));
        top.Controls.Add(_numConf);
        top.Controls.Add(Lbl("% 持有"));
        top.Controls.Add(_numHold);
        top.Controls.Add(Lbl("根"));
        top.Controls.Add(_btnRun);

        _lblSummary.Dock = DockStyle.Top;
        _lblSummary.Height = 46;
        _lblSummary.Text = "选择策略后点「运行回测」";
        _lblSummary.TextAlign = ContentAlignment.MiddleLeft;
        _lblSummary.Padding = new Padding(8, 0, 8, 0);
        _lblSummary.BackColor = Color.FromArgb(248, 248, 252);
        _lblSummary.BorderStyle = BorderStyle.FixedSingle;
        _lblSummary.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);

        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.RowHeadersVisible = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.BackgroundColor = SystemColors.Window;
        _grid.BorderStyle = BorderStyle.None;
        _grid.ColumnHeadersDefaultCellStyle.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
        _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;

        _lblStatus.Dock = DockStyle.Bottom;
        _lblStatus.Height = 22;
        _lblStatus.Text = "就绪";
        _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
        _lblStatus.Padding = new Padding(6, 0, 6, 0);

        _log.Dock = DockStyle.Bottom;
        _log.Height = 110;
        _log.Multiline = true;
        _log.ReadOnly = true;
        _log.ScrollBars = ScrollBars.Both;
        _log.WordWrap = false;
        _log.Font = new Font("Consolas", 8.5F);
        _log.BackColor = Color.FromArgb(24, 24, 28);
        _log.ForeColor = Color.Gainsboro;
        _log.BorderStyle = BorderStyle.None;

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(6) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 110));
        root.Controls.Add(top, 0, 0);
        root.Controls.Add(_lblSummary, 0, 1);
        root.Controls.Add(_grid, 0, 2);
        root.Controls.Add(_lblStatus, 0, 3);
        root.Controls.Add(_log, 0, 4);
        Controls.Add(root);
    }

    private static Label Lbl(string text) => new()
    {
        Text = text, AutoSize = true, Margin = new Padding(4, 7, 2, 0),
    };

    private void UpdateModeUi()
    {
        bool pattern = _cmbMode.SelectedIndex == 0;
        _numConf.Enabled = pattern;
        _numHold.Enabled = pattern;
        _lblSummary.Text = pattern
            ? "形态回测：信号后下一根开盘入场，持有 N 根收盘离场 · 20%权益 · 0.05%/边 · 无止损"
            : "ICT回测：扫单→MSS→OTE 完整撮合（止损/目标/时间止损/部分止盈）· 初始权益 10,000";
    }

    private async Task RunAsync()
    {
        if (_busy) return;
        _busy = true;
        _btnRun.Enabled = false;
        _cmbMode.Enabled = _cmbSymbol.Enabled = _cmbInterval.Enabled = _numBars.Enabled = false;
        _grid.Rows.Clear();
        _grid.Columns.Clear();
        _lblSummary.Text = "正在运行回测…";
        _lblStatus.Text = "请求行情 / 回测中…";
        _cts?.Cancel();
        _cts = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var ct = _cts.Token;

        try
        {
            string symbol = _cmbSymbol.Text;
            string interval = _cmbInterval.Text;
            int bars = (int)_numBars.Value;

            if (_cmbMode.SelectedIndex == 0)
                await RunPatternAsync(symbol, interval, bars, (int)_numConf.Value, (int)_numHold.Value, ct);
            else
                await RunIctAsync(symbol, interval, bars, ct);
        }
        catch (OperationCanceledException)
        {
            _lblStatus.Text = "回测已取消 / 超时";
        }
        catch (Exception ex)
        {
            _lblStatus.Text = "回测出错：" + ex.Message;
            Log("回测出错：" + ex);
        }
        finally
        {
            _busy = false;
            _btnRun.Enabled = true;
            _cmbMode.Enabled = _cmbSymbol.Enabled = _cmbInterval.Enabled = _numBars.Enabled = true;
            UpdateModeUiControlsOnly();
        }
    }

    private void UpdateModeUiControlsOnly()
    {
        bool pattern = _cmbMode.SelectedIndex == 0;
        _numConf.Enabled = pattern;
        _numHold.Enabled = pattern;
    }

    private async Task RunPatternAsync(string symbol, string interval, int bars, int threshold, int hold, CancellationToken ct)
    {
        var list = await PatternEngine.GetKlinesAsync(symbol, interval, bars, ct);
        if (list is null || list.Count < 150)
        {
            _lblStatus.Text = "形态回测：拿不到足够历史数据";
            Log("形态回测：K 线不足（至少 150 根）");
            return;
        }

        var rows = await Task.Run(() => BacktestPattern(symbol, interval, list, threshold, hold, ct), ct);
        const double fee = 0.0005;
        double eq = 10000, peak = eq, maxDd = 0;
        foreach (var r in rows)
        {
            eq += r.PnlUsdt;
            peak = Math.Max(peak, eq);
            maxDd = Math.Max(maxDd, peak > 0 ? (peak - eq) / peak * 100 : 0);
        }
        int wins = rows.Count(r => r.PnlUsdt > 0);
        double totalPnl = eq - 10000;
        double winRate = rows.Count > 0 ? wins * 100.0 / rows.Count : 0;

        if (rows.Count == 0)
        {
            _lblSummary.Text = "形态回测：没有产生交易（可降低置信度门槛或增加 K 线数）";
            SetPatternColumns();
            _lblStatus.Text = $"形态回测完成 · {symbol} {interval} · 0 笔";
            Log($"形态回测完成 {symbol} {interval}：0 笔（阈值 {threshold}%，持有 {hold} 根，手续费 {fee * 100:0.00}%/边）");
            return;
        }

        SetPatternColumns();
        foreach (var r in rows)
        {
            int idx = _grid.Rows.Add(r.Time, r.Symbol, r.Direction, r.Entry, r.Exit, r.Hold, r.Ret, r.Pnl, r.Note);
            var row = _grid.Rows[idx];
            row.Cells[2].Style.ForeColor = r.Direction == "做多" ? Color.FromArgb(200, 30, 60) : Color.FromArgb(0, 130, 70);
            row.Cells[7].Style.ForeColor = r.PnlUsdt >= 0 ? Color.FromArgb(200, 30, 60) : Color.FromArgb(0, 130, 70);
        }
        _lblSummary.Text =
            $"形态回测 · {symbol} {interval} · {rows.Count} 笔 · 胜率 {winRate:0.0}% · 总盈亏 {totalPnl:+0.00;-0.00} USDT · " +
            $"期末权益 {eq:N2} · 最大回撤 {maxDd:0.00}% · 置信度≥{threshold}% · 持有{hold}根";
        _lblStatus.Text = $"形态回测完成 · {symbol} {interval} · {rows.Count} 笔";
        Log($"形态回测完成 {symbol} {interval}：{rows.Count} 笔，胜率 {winRate:0.0}%，期末权益 {eq:N2} USDT（阈值 {threshold}%，持有 {hold} 根，窗口 300，20%权益，0.05%/边）");
    }

    private static List<PatternBtRow> BacktestPattern(string symbol, string interval, List<KBar> bars,
        int threshold, int hold, CancellationToken ct)
    {
        var rows = new List<PatternBtRow>();
        double equity = 10000;
        const double fee = 0.0005;
        int n = bars.Count;
        int i = 80;
        while (i + hold < n)
        {
            ct.ThrowIfCancellationRequested();
            int start = Math.Max(0, i - 299);
            var window = bars.GetRange(start, i - start + 1);
            PatternResult r;
            try { r = PatternEngine.Analyze(symbol, interval, window); }
            catch { i++; continue; }

            if (r.Direction == 0 || r.Confidence < threshold) { i++; continue; }

            int entryIdx = i + 1;
            int exitIdx = i + hold;
            if (entryIdx >= n || exitIdx >= n) break;
            double entry = bars[entryIdx].Open;
            double exit = bars[exitIdx].Close;
            if (entry <= 0 || exit <= 0) { i++; continue; }

            double ret = r.Direction * (exit - entry) / entry - fee * 2;
            double pnl = equity * 0.2 * ret;
            equity += pnl;

            rows.Add(new PatternBtRow
            {
                Time = DateTimeOffset.FromUnixTimeSeconds(bars[entryIdx].Time).LocalDateTime.ToString("MM-dd HH:mm"),
                Symbol = symbol,
                Direction = r.Direction > 0 ? "做多" : "做空",
                Entry = entry.ToString("0.########", CultureInfo.InvariantCulture),
                Exit = exit.ToString("0.########", CultureInfo.InvariantCulture),
                Hold = hold.ToString(),
                Ret = $"{ret * 100:+0.00;-0.00;0.00}%",
                PnlUsdt = Math.Round(pnl, 2),
                Pnl = $"{pnl:+0.00;-0.00;0.00}",
                Note = $"形态置信度 {r.Confidence}% · " + string.Join("、", r.Latest.Take(3).Select(h => h.Name)),
            });
            i = exitIdx + 1;
        }
        return rows;
    }

    private sealed class PatternBtRow
    {
        public string Time = "", Symbol = "", Direction = "", Entry = "", Exit = "", Hold = "", Ret = "", Pnl = "", Note = "";
        public double PnlUsdt;
    }

    private async Task RunIctAsync(string symbol, string interval, int bars, CancellationToken ct)
    {
        var (series, err) = await DataFeed.TryFetchBinanceAsync(symbol, interval, bars, null, 20);
        if (series is null || series.Count < 150)
        {
            _lblStatus.Text = "ICT回测：拿不到足够币安现货 K 线";
            Log("ICT回测数据失败：" + err);
            return;
        }

        var result = await Task.Run(() =>
        {
            var run = new RunConfig
            {
                Symbol = symbol, Interval = interval, Bars = series.Count,
                InitialEquity = 10000, OutDir = "",
            };
            return Pipeline.Run(series, run, null, null, null);
        }, ct);

        var trades = result.Result.Trades;
        if (trades.Count == 0)
        {
            _lblSummary.Text = $"ICT回测 · {symbol} {interval} · 0 笔（{series.Count} 根，扫单→MSS→OTE 没有触发交易）";
            _lblStatus.Text = "ICT回测完成 · 0 笔";
            Log($"ICT回测完成 {symbol} {interval}：0 笔；指标：总收益 {result.Metrics.TotalReturn * 100:0.00}%");
            return;
        }

        SetIctColumns();
        foreach (var t in trades)
        {
            int idx = _grid.Rows.Add(
                t.EntryTime, t.ExitTime, t.Direction == 1 ? "做多" : "做空", symbol,
                t.Entry.ToString("0.########", CultureInfo.InvariantCulture),
                t.Exit.ToString("0.########", CultureInfo.InvariantCulture),
                $"{t.R:+0.00;-0.00;0.00}",
                $"{t.Pnl:+0.00;-0.00;0.00}",
                ExitReasons.Describe(t) + (string.IsNullOrWhiteSpace(t.Reason) ? "" : " · " + t.Reason));
            var row = _grid.Rows[idx];
            row.Cells[2].Style.ForeColor = t.Direction == 1 ? Color.FromArgb(200, 30, 60) : Color.FromArgb(0, 130, 70);
            row.Cells[7].Style.ForeColor = t.Pnl >= 0 ? Color.FromArgb(200, 30, 60) : Color.FromArgb(0, 130, 70);
        }

        var m = result.Metrics;
        _lblSummary.Text =
            $"ICT回测 · {symbol} {interval} · {m.Trades} 笔 · 胜率 {m.WinRate * 100:0.0}% · 总收益 {m.TotalReturn * 100:+0.00;-0.00;0.00}% · " +
            $"最大回撤 {m.MaxDd * 100:0.00}% · 盈亏因子 {m.ProfitFactor:0.00} · 平均R {m.AvgR:+0.00;-0.00;0.00}";
        _lblStatus.Text = $"ICT回测完成 · {symbol} {interval} · {m.Trades} 笔";
        Log($"ICT回测完成 {symbol} {interval}：{m.Trades} 笔，胜率 {m.WinRate * 100:0.0}%，总收益 {m.TotalReturn * 100:0.00}%，最大回撤 {m.MaxDd * 100:0.00}%");
    }

    private void SetPatternColumns()
    {
        _grid.Columns.Clear();
        AddCol("入场时间", 105);
        AddCol("币种", 90);
        AddCol("方向", 55);
        AddCol("入场", 100);
        AddCol("离场", 100);
        AddCol("持有K", 55);
        AddCol("净收益%", 80);
        AddCol("盈亏(USDT)", 95);
        AddCall("说明", 260);
        _grid.Columns[^1].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
    }

    private void SetIctColumns()
    {
        _grid.Columns.Clear();
        AddCol("入场时间", 140);
        AddCol("离场时间", 140);
        AddCol("方向", 55);
        AddCol("币种", 90);
        AddCol("入场", 100);
        AddCol("离场", 100);
        AddCol("R", 65);
        AddCol("盈亏(USDT)", 95);
        AddCall("说明", 200);
        _grid.Columns[^1].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
    }

    private void AddCol(string header, int width) =>
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = header, Width = width, SortMode = DataGridViewColumnSortMode.NotSortable });

    private void AddCall(string header, int width) =>
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = header, Width = width, SortMode = DataGridViewColumnSortMode.NotSortable });

    private void Log(string msg)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(new Action(() => Log(msg))); return; }
        _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {msg}\r\n");
    }
}
