using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FuturesRadar;

/// <summary>
/// 回测窗口：用和实盘一样的 4 个策略、一样的 K 线规则，回放历史。
/// 信号在已收完的 K 线上产生 → 下一根开盘价成交 → 止损/止盈/持有上限离场。
/// </summary>
public sealed class BacktestForm : Form
{
    private static readonly Color C_BG = Color.FromArgb(13, 17, 23);
    private static readonly Color C_PANEL = Color.FromArgb(22, 27, 34);
    private static readonly Color C_LINE = Color.FromArgb(48, 54, 61);
    private static readonly Color C_TXT = Color.FromArgb(230, 237, 243);
    private static readonly Color C_DIM = Color.FromArgb(139, 148, 158);
    private static readonly Color C_GREEN = Color.FromArgb(63, 185, 80);
    private static readonly Color C_RED = Color.FromArgb(248, 81, 73);

    private readonly int _top;
    private readonly string _interval;
    private readonly string _proxy;
    private readonly StrategyOptions _opts;

    private NumericUpDown _numBars = null!, _numHold = null!;
    private Button _btnRun = null!, _btnOpt = null!, _btnClose = null!;
    private Label _lblSummary = null!;
    private DataGridView _grid = null!;
    private TextBox _log = null!;
    private CheckBox _chkHtfBack = null!;
    private NumericUpDown _numMaxPos = null!;

    private CancellationTokenSource? _cts;
    private volatile bool _running;
    private List<(string Symbol, List<Kline> Bars)>? _cache;
    private readonly bool _htfDefault;
    private readonly int _maxPosDefault;

    public BacktestForm(int top, string interval, string proxy, StrategyOptions opts, int cooldownMin,
                        bool htf = true, int maxPositions = 10)
    {
        _top = top;
        _interval = interval;
        _proxy = proxy;
        _htfDefault = htf;
        _maxPosDefault = maxPositions;
        // 资金费率策略需要历史费率，回测里暂不参与
        _opts = new StrategyOptions
        {
            Trend = opts.Trend,
            Pullback = opts.Pullback,
            Rsi = opts.Rsi,
            Funding = false,
            Pattern = opts.Pattern,
            PatternMinConfidence = opts.PatternMinConfidence,
            MinRr = opts.MinRr,
            FundingThreshold = opts.FundingThreshold,
        };

        Text = $"回测 · 前 {_top} 名 · {_interval} · 同一套策略规则";
        Size = new Size(1080, 780);
        MinimumSize = new Size(880, 580);
        BackColor = C_BG;
        ForeColor = C_TXT;
        Font = new Font("Microsoft YaHei UI", 9f);
        StartPosition = FormStartPosition.CenterParent;

        BuildUi();
    }

    private void BuildUi()
    {
        _numBars = new NumericUpDown
        {
            Minimum = 300, Maximum = 1500, Value = 1000, Width = 70,
            BackColor = C_BG, ForeColor = C_TXT, BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(2, 4, 2, 2),
        };
        _numHold = new NumericUpDown
        {
            Minimum = 0, Maximum = 2000, Value = 0, Width = 60,
            BackColor = C_BG, ForeColor = C_TXT, BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(2, 4, 2, 2),
        };
        _chkHtfBack = new CheckBox
        {
            Text = "4h趋势过滤", Checked = _htfDefault, AutoSize = true,
            ForeColor = C_TXT, BackColor = C_PANEL,
            Margin = new Padding(8, 7, 2, 2),
        };
        _numMaxPos = new NumericUpDown
        {
            Minimum = 0, Maximum = 200, Value = Math.Clamp(_maxPosDefault, 0, 200), Width = 50,
            BackColor = C_BG, ForeColor = C_TXT, BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(2, 4, 2, 2),
        };
        _btnRun = new Button
        {
            Text = "▶ 开始回测", AutoSize = true, Height = 28,
            BackColor = C_GREEN, ForeColor = Color.Black, FlatStyle = FlatStyle.Flat,
            Margin = new Padding(8, 3, 2, 2), FlatAppearance = { BorderSize = 0 },
        };
        _btnOpt = new Button
        {
            Text = "🔬 参数对比", AutoSize = true, Height = 28,
            BackColor = Color.FromArgb(120, 80, 200), ForeColor = Color.White, FlatStyle = FlatStyle.Flat,
            Margin = new Padding(6, 3, 2, 2), FlatAppearance = { BorderSize = 0 },
        };
        _btnClose = new Button
        {
            Text = "关闭", AutoSize = true, Height = 28,
            BackColor = C_PANEL, ForeColor = C_TXT, FlatStyle = FlatStyle.Flat,
            Margin = new Padding(6, 3, 2, 2), FlatAppearance = { BorderSize = 0 },
        };

        _btnRun.Click += (_, _) => StartRun();
        _btnOpt.Click += (_, _) => StartOptimize();
        _btnClose.Click += (_, _) => Close();

        var top = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            BackColor = C_PANEL,
            Padding = new Padding(8, 4, 8, 4),
        };
        top.Controls.Add(Lbl($"前 {_top} 名 · {_interval}"));
        top.Controls.Add(Lbl("K线根数"));
        top.Controls.Add(_numBars);
        top.Controls.Add(Lbl("持有上限"));
        top.Controls.Add(_numHold);
        top.Controls.Add(Lbl("根(0=到止损/止盈)"));
        top.Controls.Add(_chkHtfBack);
        top.Controls.Add(Lbl("最大持仓"));
        top.Controls.Add(_numMaxPos);
        top.Controls.Add(Lbl("个(0=不限)"));
        top.Controls.Add(_btnRun);
        top.Controls.Add(_btnOpt);
        top.Controls.Add(_btnClose);
        top.Controls.Add(Lbl("资金费率不参与 · KlineWatch形态按主界面勾选"));

        _lblSummary = new Label
        {
            AutoSize = true,
            ForeColor = C_DIM,
            Text = "点「▶ 开始回测」。规则与实盘一致：信号收线后下一根开盘成交，持仓上限内止损/止盈/时间离场。",
            Padding = new Padding(8, 6, 8, 6),
        };

        _grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            BackgroundColor = C_BG,
            BorderStyle = BorderStyle.None,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            EnableHeadersVisualStyles = false,
            GridColor = C_LINE,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None,
            ColumnHeadersHeight = 30,
            RowTemplate = { Height = 26 },
            ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = C_PANEL, ForeColor = C_DIM,
                Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold),
            },
            DefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = C_BG, ForeColor = C_TXT,
                SelectionBackColor = Color.FromArgb(38, 64, 102),
                SelectionForeColor = C_TXT,
            },
        };
        AddCol("币种", 120);
        AddCol("交易数", 60);
        AddCol("胜率", 66);
        AddCol("总R", 70);
        AddCol("平均R", 70);
        AddCol("最大回撤R", 84);
        AddCol("多", 44);
        AddCol("空", 44);

        _log = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = C_PANEL,
            ForeColor = C_DIM,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Consolas", 9f),
        };

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = C_BG,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 110));
        root.Controls.Add(top, 0, 0);
        root.Controls.Add(_lblSummary, 0, 1);
        root.Controls.Add(_grid, 0, 2);
        root.Controls.Add(_log, 0, 3);
        Controls.Add(root);
    }

    private void AddCol(string header, int width)
    {
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = header,
            Width = width,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        });
    }

    private static Label Lbl(string s) => new()
    {
        Text = s, AutoSize = true, ForeColor = C_DIM,
        Margin = new Padding(8, 8, 2, 2),
    };

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        StartRun();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _cts?.Cancel();
        base.OnFormClosing(e);
    }

    private async void StartRun()
    {
        if (_running) return;
        if (!_opts.Trend && !_opts.Pullback && !_opts.Rsi && !_opts.Pattern)
        {
            MessageBox.Show(this,
                "没有可回测的策略。\n资金费率策略需要历史费率，暂不参与回测；请至少勾选趋势突破/均线回踩/RSI反转/KlineWatch形态之一。",
                "没有策略", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _running = true;
        _btnRun.Enabled = false;
        _grid.Rows.Clear();
        _lblSummary.Text = "回测中… 正在拉取前 N 名合约的历史 K 线";
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        int bars = (int)_numBars.Value;
        int hold = (int)_numHold.Value;
        bool useHtf = _chkHtfBack.Checked;
        int maxPos = (int)_numMaxPos.Value;

        try
        {
            var result = await Task.Run(() => Compute(bars, hold, useHtf, maxPos, ct), ct);
            if (result.Error is not null)
            {
                AddLog("回测失败：" + result.Error);
                _lblSummary.Text = "回测失败：" + result.Error;
                return;
            }
            _cache = result.Cache;
            Display(result.Stats, result.Trades, bars, hold, useHtf, maxPos);
        }
        catch (OperationCanceledException)
        {
            AddLog("回测已取消");
            _lblSummary.Text = "已取消";
        }
        catch (Exception ex)
        {
            AddLog("回测异常：" + ex.Message);
            _lblSummary.Text = "回测异常：" + ex.Message;
        }
        finally
        {
            _running = false;
            _btnRun.Enabled = true;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private (List<SymbolBacktest> Stats, List<TradeResult> Trades, string? Error, List<(string Symbol, List<Kline> Bars)> Cache) Compute(
        int bars, int hold, bool useHtf, int maxPositions, CancellationToken ct)
    {
        try
        {
            using var api = new BinanceFapi(_proxy);
            int limit = Math.Min(1500, Math.Max(300, bars) + 1);

            var perps = api.GetPerpetualSymbolsAsync(ct).GetAwaiter().GetResult();
            var vols = api.Get24hQuoteVolumeAsync(ct).GetAwaiter().GetResult();
            var symbols = perps.Where(vols.ContainsKey)
                .OrderByDescending(s => vols[s])
                .Take(_top)
                .ToList();

            var allTrades = new List<TradeResult>();
            var cache = new List<(string Symbol, List<Kline> Bars)>();
            int failed = 0;
            using var sem = new SemaphoreSlim(4);

            var tasks = symbols.Select(async sym =>
            {
                await sem.WaitAsync(ct);
                try
                {
                    var raw = api.GetKlinesAsync(sym, _interval, limit, ct).GetAwaiter().GetResult();
                    if (raw.Count >= 2) raw.RemoveAt(raw.Count - 1);   // 丢掉未收盘的当前 bar
                    if (raw.Count < 122) return;

                    List<Kline>? h4 = null;
                    if (useHtf)
                    {
                        var h4raw = api.GetKlinesAsync(sym, "4h", 200, ct).GetAwaiter().GetResult();
                        if (h4raw.Count >= 2) h4raw.RemoveAt(h4raw.Count - 1);
                        if (h4raw.Count >= 60) h4 = h4raw;
                    }

                    var trades = Backtester.Run(raw, sym, _opts, hold, 0.0005, h4, useHtf);
                    lock (cache)
                    {
                        allTrades.AddRange(trades);
                        cache.Add((sym, raw));
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { Interlocked.Increment(ref failed); }
                finally { sem.Release(); }
            }).ToList();

            Task.WhenAll(tasks).GetAwaiter().GetResult();

            // 最大持仓数：按交易时间重叠做近似（先到先得，满了就先跳过后来的）
            if (maxPositions > 0 && allTrades.Count > 0)
                allTrades = ApplyMaxPositions(allTrades, maxPositions);

            var bySym = allTrades.GroupBy(t => t.Symbol, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var stats = symbols.Select(sym => Backtester.Summarize(sym,
                    bySym.TryGetValue(sym, out var list) ? list : new List<TradeResult>()))
                .ToList();

            stats.Sort((a, b) => b.TotalR.CompareTo(a.TotalR));
            return (stats, allTrades, null, cache);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return (new List<SymbolBacktest>(), new List<TradeResult>(), ex.Message, new());
        }
    }

    private void Display(List<SymbolBacktest> stats, List<TradeResult> trades, int bars, int hold,
        bool useHtf, int maxPositions)
    {
        _grid.Columns[0].Width = 120;
        _grid.Rows.Clear();
        foreach (var s in stats.Where(s => s.Trades > 0))
        {
            int idx = _grid.Rows.Add(
                s.Symbol,
                s.Trades,
                $"{s.WinRate:0.0}%",
                s.TotalR.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture),
                s.AvgR.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture),
                s.MaxDdR.ToString("0.00", CultureInfo.InvariantCulture),
                s.Longs,
                s.Shorts);

            var row = _grid.Rows[idx];
            row.Cells[3].Style.ForeColor = s.TotalR >= 0 ? C_GREEN : C_RED;
            row.Cells[4].Style.ForeColor = s.AvgR >= 0 ? C_GREEN : C_RED;
        }

        var all = Backtester.Summarize("合计", trades);
        int withSignals = stats.Count(s => s.Trades > 0);

        var byStrategy = string.Join(" · ", trades
            .GroupBy(t => t.Strategy)
            .OrderByDescending(g => g.Sum(t => t.R))
            .Select(g =>
            {
                int n = g.Count();
                int w = g.Count(t => t.R > 0);
                return $"{g.Key} {n}笔 胜率 {w * 100.0 / n:0.0}% 总R {g.Sum(t => t.R):+0.00;-0.00;0.00}";
            }));

        string pf = double.IsInfinity(all.ProfitFactor) ? "∞" : all.ProfitFactor.ToString("0.00", CultureInfo.InvariantCulture);
        string holdText = hold <= 0 ? "到止损/止盈" : $"{hold} 根";

        _lblSummary.Text =
            $"交易 {all.Trades} 笔 · 胜率 {all.WinRate:0.0}% · 总R {all.TotalR:+0.00;-0.00;0.00} · " +
            $"平均 {all.AvgR:+0.00;-0.00;0.00}R · 最大回撤 {all.MaxDdR:0.00}R\n" +
            $"盈利 {all.Wins} 笔 · 亏损 {all.Trades - all.Wins} 笔 · 平均盈利 {all.AvgWin:+0.00;-0.00;0.00}R · " +
            $"平均亏损 {all.AvgLoss:+0.00;-0.00;0.00}R · 盈利因子 {pf}\n" +
            $"{(all.TotalR >= 0 ? "✅ 总R 为正" : "⚠ 总R 为负（亏）")} · 前 {_top} 名 · {_interval} · {bars} 根 K 线 · " +
            $"持有 {holdText} · {(useHtf ? "4h趋势过滤 开" : "4h趋势过滤 关")} · " +
            $"最大持仓 {(maxPositions > 0 ? maxPositions + "（按重叠近似）" : "不限")} · 有信号 {withSignals} 个币 · " +
            $"已扣 0.05%/边 · 资金费率未参与 · KlineWatch形态 {(_opts.Pattern ? $"开（置信度≥{_opts.PatternMinConfidence:0}）" : "关")}\n" +
            (byStrategy.Length > 0 ? "按策略：" + byStrategy : "无交易");

        AddLog($"回测完成：{trades.Count} 笔交易，{withSignals}/{stats.Count} 个币有信号。");
        if (trades.Count > 0)
        {
            var best = trades.OrderByDescending(t => t.R).Take(3);
            foreach (var t in best)
                AddLog($"  {t.Symbol} {(t.Direction > 0 ? "做多" : "做空")} {t.Strategy} {t.EntryTime:MM-dd HH:mm} " +
                       $"{t.Entry:0.######}→{t.Exit:0.######} {t.ExitReason} {t.R:+0.00;-0.00;0.00}R");
        }
    }

    // ------------------------------------------------------- 参数对比

    private sealed record OptRow(string Label, SymbolBacktest Agg);

    private async void StartOptimize()
    {
        if (_running) return;
        if (_cache is null || _cache.Count == 0)
        {
            MessageBox.Show(this, "先点「▶ 开始回测」拉一次数据 —— 参数对比会复用这份 K 线，不再重复下载。",
                "参数对比", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!_opts.Trend && !_opts.Pullback && !_opts.Rsi && !_opts.Pattern)
        {
            MessageBox.Show(this, "至少勾选一个策略。", "参数对比", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _running = true;
        _btnRun.Enabled = false;
        _btnOpt.Enabled = false;
        _grid.Columns[0].Width = 300;
        _grid.Rows.Clear();
        _lblSummary.Text = "参数对比中…（同一份 K 线，比较不同策略组合与持有上限）";
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var cache = _cache;

        try
        {
            var rows = await Task.Run(() => Optimize(cache, ct), ct);
            DisplayOptimize(rows, cache.Count);
        }
        catch (OperationCanceledException)
        {
            AddLog("参数对比已取消");
            _lblSummary.Text = "已取消";
        }
        catch (Exception ex)
        {
            AddLog("参数对比异常：" + ex.Message);
            _lblSummary.Text = "参数对比异常：" + ex.Message;
        }
        finally
        {
            _running = false;
            _btnRun.Enabled = true;
            _btnOpt.Enabled = true;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private List<OptRow> Optimize(List<(string Symbol, List<Kline> Bars)> cache, CancellationToken ct)
    {
        bool T = _opts.Trend, P = _opts.Pullback, R = _opts.Rsi, K = _opts.Pattern;
        var combos = new List<(string Name, bool T, bool P, bool R, bool K)>();
        if (T) combos.Add(("趋势突破", true, false, false, false));
        if (P) combos.Add(("均线回踩", false, true, false, false));
        if (R) combos.Add(("RSI反转", false, false, true, false));
        if (K) combos.Add(("KlineWatch形态", false, false, false, true));
        if (T && R) combos.Add(("趋势+RSI", true, false, true, false));
        if (T && P) combos.Add(("趋势+回踩", true, true, false, false));
        if (T && K) combos.Add(("趋势+KlineWatch", true, false, false, true));
        if (P && K) combos.Add(("回踩+KlineWatch", false, true, false, true));
        if (R && K) combos.Add(("RSI+KlineWatch", false, false, true, true));
        if (T && P && R) combos.Add(("全部", true, true, true, false));
        if (T && P && R && K) combos.Add(("全部+KlineWatch", true, true, true, true));

        int[] holds = { 0, 8, 16, 32 };
        var rows = new List<OptRow>();

        foreach (var (name, t, p, r, k) in combos)
        {
            var opt = new StrategyOptions
            {
                Trend = t, Pullback = p, Rsi = r, Pattern = k,
                PatternMinConfidence = _opts.PatternMinConfidence,
                Funding = false, MinRr = _opts.MinRr, FundingThreshold = _opts.FundingThreshold,
            };

            foreach (int hold in holds)
            {
                ct.ThrowIfCancellationRequested();
                var all = new List<TradeResult>();
                foreach (var (sym, bars) in cache)
                {
                    ct.ThrowIfCancellationRequested();
                    all.AddRange(Backtester.Run(bars, sym, opt, hold));
                }

                string h = hold == 0 ? "到止损/止盈" : $"持有{hold}根";
                rows.Add(new OptRow($"{name} · {h}", Backtester.Summarize("", all)));
            }
        }

        return rows.OrderByDescending(x => x.Agg.TotalR).ToList();
    }

    private void DisplayOptimize(List<OptRow> rows, int symbolCount)
    {
        _grid.Rows.Clear();
        foreach (var x in rows)
        {
            var s = x.Agg;
            int idx = _grid.Rows.Add(
                x.Label,
                s.Trades,
                $"{s.WinRate:0.0}%",
                s.TotalR.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture),
                s.AvgR.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture),
                s.MaxDdR.ToString("0.00", CultureInfo.InvariantCulture),
                s.Longs,
                s.Shorts);

            var row = _grid.Rows[idx];
            row.Cells[3].Style.ForeColor = s.TotalR >= 0 ? C_GREEN : C_RED;
            row.Cells[4].Style.ForeColor = s.AvgR >= 0 ? C_GREEN : C_RED;
        }

        var best = rows.FirstOrDefault();
        int positive = rows.Count(r => r.Agg.TotalR > 0);

        _lblSummary.Text =
            $"参数对比：{rows.Count} 组（同一份 K 线、{symbolCount} 个币）· 正收益 {positive} 组 · 按总R排序\n" +
            (best is not null
                ? $"最优：{best.Label} → {best.Agg.Trades} 笔 · 胜率 {best.Agg.WinRate:0.0}% · " +
                  $"总R {best.Agg.TotalR:+0.00;-0.00;0.00} · 平均 {best.Agg.AvgR:+0.00;-0.00;0.00}R · 最大回撤 {best.Agg.MaxDdR:0.00}R\n"
                : "") +
            "⚠ 这是在「同一段历史」里挑最优（样本内），实盘可能过拟合；换一段行情再看，或只用趋势更稳的那组。";

        AddLog($"参数对比完成：{rows.Count} 组，正收益 {positive} 组；最优 {best?.Label} 总R {best?.Agg.TotalR:+0.00;-0.00;0.00}。");
    }

    /// <summary>最大持仓数近似过滤：按开仓时间先后贪心，持仓时间重叠超过上限的新交易被跳过。</summary>
    private static List<TradeResult> ApplyMaxPositions(List<TradeResult> trades, int maxPositions)
    {
        var accepted = new List<TradeResult>();
        var open = new List<TradeResult>();

        foreach (var t in trades.OrderBy(t => t.EntryTime))
        {
            open.RemoveAll(x => x.ExitTime <= t.EntryTime);
            if (open.Count >= maxPositions) continue;
            accepted.Add(t);
            open.Add(t);
        }
        return accepted;
    }

    private void AddLog(string msg)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => AddLog(msg))); } catch { }
            return;
        }
        try
        {
            _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {msg}{Environment.NewLine}");
        }
        catch { }
    }
}
