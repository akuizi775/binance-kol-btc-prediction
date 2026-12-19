using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Media;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace IctTrader;

/// <summary>Dark-themed desktop UI for the ICT backtest system.</summary>
public sealed class MainForm : Form
{
    // palette
    private static readonly Color C_BG = Color.FromArgb(13, 17, 23);
    private static readonly Color C_PANEL = Color.FromArgb(22, 27, 34);
    private static readonly Color C_LINE = Color.FromArgb(48, 54, 61);
    private static readonly Color C_TXT = Color.FromArgb(230, 237, 243);
    private static readonly Color C_DIM = Color.FromArgb(139, 148, 158);
    private static readonly Color C_GREEN = Color.FromArgb(63, 185, 80);
    private static readonly Color C_RED = Color.FromArgb(248, 81, 73);
    private static readonly Color C_BLUE = Color.FromArgb(88, 166, 255);
    private static readonly Color C_YELLOW = Color.FromArgb(210, 153, 34);

    private ComboBox _cmbSource = null!;
    private TextBox _txtSymbol = null!, _txtInterval = null!, _txtBars = null!,
                    _txtEquity = null!, _txtCsv = null!, _txtProxy = null!;
    private NumericUpDown _numRisk = null!, _numOteLow = null!, _numOteHigh = null!, _numMinRr = null!;
    private CheckBox _chkNoShort = null!, _chkFvg = null!, _chkOb = null!, _chkSwing = null!;
    private Button _btnRun = null!, _btnOpen = null!, _btnOutDir = null!, _btnSelftest = null!,
                   _btnChartPng = null!, _btnAllBars = null!, _btnFocusTrade = null!;
    private FlowLayoutPanel _cards = null!;
    private DataGridView _grid = null!;
    private SplitContainer _split = null!;
    private TextBox _log = null!;
    private Label _status = null!;
    private ChartPanel _chart = null!;
    private Label _chartHint = null!;
    private Button _btnLive = null!, _btnLiveOnce = null!;
    private ComboBox _cmbRefresh = null!;
    private CheckBox _chkSound = null!;
    private Label _lblLiveMeta = null!, _lblLiveSignal = null!;
    private Panel _liveStripe = null!;
    private NotifyIcon _notify = null!;
    private System.Windows.Forms.Timer _liveTimer = null!;
    private bool _liveOn, _liveBusy;
    private TextBox _txtWatch = null!;
    private TabControl _tabs = null!;
    private DataGridView _gridLive = null!;
    private readonly Dictionary<string, LiveMonitor.Scan> _basket = new();
    private readonly HashSet<string> _alertedKeys = new();
    private string? _pinnedSymbol;

    // paper trading (simulated account driven by the same live signals)
    private PaperTrader _paper = null!;
    private CheckBox _chkPaperAuto = null!;
    private Button _btnPaperReset = null!;
    private Label _lblPaperStats = null!, _lblPaperHead = null!, _lblPaperConfig = null!;
    private DataGridView _gridPaper = null!;

    private readonly List<(Label Value, string Key, Func<Metrics, string> Fmt, Func<Metrics, Color> Color)> _cardMap = new();

    private CandleSeries? _lastSeries;
    private IctContext? _lastCtx;
    private BacktestResult? _lastResult;
    private Metrics? _lastMetrics;
    private StrategyConfig _lastStrat = new();
    private string? _lastReport;
    private int _selectedTid = -1;
    private bool _syncing;

    public MainForm()
    {
        Text = "ICT 交易系统 · 回测工作台";
        Size = new Size(1360, 1000);
        MinimumSize = new Size(1100, 840);
        BackColor = C_BG;
        ForeColor = C_TXT;
        Font = new Font("Microsoft YaHei UI", 9f);
        StartPosition = FormStartPosition.CenterScreen;

        _notify = new NotifyIcon
        {
            Text = "ICT 盯盘",
            Icon = SystemIcons.Information,
            Visible = false,
        };
        _notify.BalloonTipClicked += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        };

        BuildUi();

        _paper = new PaperTrader(PaperConfig.From(CurrentStrategy(), ParseDouble(_txtEquity.Text, 10_000)));
        UpdatePaperUi();
    }

    // ------------------------------------------------------------------ UI
    private void BuildUi()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 7,
            BackColor = C_BG,
            Padding = new Padding(14),
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 118f)); // params
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 96f));  // cards
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 88f));  // live monitor
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64f));  // paper account
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));  // chart + grid
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 104f)); // log
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26f));  // status

        root.Controls.Add(BuildParams(), 0, 0);
        root.Controls.Add(BuildCards(), 0, 1);
        root.Controls.Add(BuildLiveBar(), 0, 2);
        root.Controls.Add(BuildPaperBar(), 0, 3);
        root.Controls.Add(BuildChartAndGrid(), 0, 4);
        root.Controls.Add(BuildLog(), 0, 5);
        root.Controls.Add(BuildStatus(), 0, 6);

        Controls.Add(root);
    }

    /// <summary>Top: the buy/sell logic chart. Bottom: trade table (selecting a row focuses the chart).</summary>
    private Control BuildChartAndGrid()
    {
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            BackColor = C_BG,
            SplitterWidth = 6,
            Panel1MinSize = 150,
            Panel2MinSize = 110,
        };
        _split = split;

        var host = new Panel { Dock = DockStyle.Fill, BackColor = C_PANEL, Padding = new Padding(1) };
        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 32,
            BackColor = C_PANEL,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(8, 4, 4, 0),
        };

        bar.Controls.Add(new Label
        {
            Text = "买卖点逻辑图", AutoSize = true, ForeColor = C_TXT,
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
            Padding = new Padding(0, 4, 8, 0),
        });

        _chartHint = new Label
        {
            Text = "滚轮缩放 · 拖拽平移 · 点 ▲▼ 选中该笔 · 双击还原",
            AutoSize = true, ForeColor = C_DIM,
            Font = new Font("Microsoft YaHei UI", 8f),
            Padding = new Padding(0, 6, 10, 0),
        };
        bar.Controls.Add(_chartHint);

        CheckBox Chk(string text, bool value, Action<bool> onChange)
        {
            var c = new CheckBox
            {
                Text = text, Checked = value, AutoSize = true, ForeColor = C_DIM,
                Font = new Font("Microsoft YaHei UI", 8.5f),
                Padding = new Padding(0, 6, 8, 0),
            };
            c.CheckedChanged += (_, _) => onChange(c.Checked);
            return c;
        }

        _chkFvg = Chk("FVG", true, v => _chart.ShowFvg = v);
        _chkOb = Chk("订单块", true, v => _chart.ShowOb = v);
        _chkSwing = Chk("摆动点", true, v => _chart.ShowSwing = v);
        bar.Controls.Add(_chkFvg);
        bar.Controls.Add(_chkOb);
        bar.Controls.Add(_chkSwing);

        _btnFocusTrade = MakeButton("🎯  当前单笔", C_PANEL, 104);
        _btnFocusTrade.FlatAppearance.BorderColor = C_LINE;
        _btnFocusTrade.Font = new Font("Microsoft YaHei UI", 8.5f);
        _btnFocusTrade.Height = 24;
        _btnFocusTrade.Click += (_, _) =>
        {
            var t = _lastResult?.Trades.FirstOrDefault(x => x.Tid == _selectedTid);
            if (t is not null) _chart.FocusTrade(t);
        };

        _btnAllBars = MakeButton("🌐  全部", C_PANEL, 74);
        _btnAllBars.FlatAppearance.BorderColor = C_LINE;
        _btnAllBars.Font = new Font("Microsoft YaHei UI", 8.5f);
        _btnAllBars.Height = 24;
        _btnAllBars.Click += (_, _) => _chart.ShowAll();

        _btnChartPng = MakeButton("📷  导出PNG", C_PANEL, 96);
        _btnChartPng.FlatAppearance.BorderColor = C_LINE;
        _btnChartPng.Font = new Font("Microsoft YaHei UI", 8.5f);
        _btnChartPng.Height = 24;
        _btnChartPng.Click += (_, _) => ExportChartPng();

        bar.Controls.Add(_btnFocusTrade);
        bar.Controls.Add(_btnAllBars);
        bar.Controls.Add(_btnChartPng);

        _chart = new ChartPanel { Dock = DockStyle.Fill };
        _chart.TradePicked += (_, tid) => SelectTradeRow(tid);

        host.Controls.Add(_chart);
        host.Controls.Add(bar);
        split.Panel1.Controls.Add(host);

        _tabs = new TabControl { Dock = DockStyle.Fill, Font = new Font("Microsoft YaHei UI", 9f) };

        var tradePage = new TabPage("交易明细") { BackColor = C_PANEL, ForeColor = C_TXT, Padding = new Padding(2) };
        tradePage.Controls.Add(BuildGrid());

        var livePage = new TabPage("盯盘篮子") { BackColor = C_PANEL, ForeColor = C_TXT, Padding = new Padding(2) };
        livePage.Controls.Add(BuildLiveGrid());

        var paperPage = new TabPage("模拟盘") { BackColor = C_PANEL, ForeColor = C_TXT, Padding = new Padding(2) };
        _lblPaperHead = new Label
        {
            Dock = DockStyle.Top,
            Height = 34,
            Text = "当前无模拟持仓、无挂单",
            ForeColor = C_DIM,
            BackColor = C_PANEL,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Microsoft YaHei UI", 8.8f),
            Padding = new Padding(8, 0, 8, 0),
        };
        _gridPaper = BuildPaperGrid();
        var paperHost = new Panel { Dock = DockStyle.Fill, BackColor = C_PANEL, Padding = new Padding(1) };
        paperHost.Controls.Add(_gridPaper);
        paperHost.Controls.Add(_lblPaperHead);
        paperPage.Controls.Add(paperHost);

        _tabs.TabPages.Add(tradePage);
        _tabs.TabPages.Add(livePage);
        _tabs.TabPages.Add(paperPage);

        var gridHost = new Panel { Dock = DockStyle.Fill, BackColor = C_PANEL, Padding = new Padding(1) };
        gridHost.Controls.Add(_tabs);
        split.Panel2.Controls.Add(gridHost);

        return split;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            int h = _split.Height;
            int max = h - _split.Panel2MinSize - _split.SplitterWidth;
            if (max > _split.Panel1MinSize)
                _split.SplitterDistance = Math.Clamp((int)(h * 0.60), _split.Panel1MinSize, max);
        }
        catch
        {
            // window too small yet; the default split stays
        }
    }

    private Panel BuildParams()
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = C_PANEL, Padding = new Padding(12) };

        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoScroll = true,
        };

        _cmbSource = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 130,
            BackColor = Color.FromArgb(30, 36, 45),
            ForeColor = C_TXT,
        };
        _cmbSource.Items.AddRange(new object[] { "本地 CSV", "币安接口" });
        _cmbSource.SelectedIndex = 1;   // 默认币安接口（实时）
        _cmbSource.SelectedIndexChanged += (_, _) => SyncSourceRow();

        _txtSymbol = MakeText("BTCUSDT", 110);
        _txtInterval = MakeText("15m", 60);
        _txtBars = MakeText("17280", 70);
        _txtEquity = MakeText("10000", 70);
        _txtCsv = MakeText(DataFeed.SampleRelativePath, 230);
        _txtProxy = MakeText("", 150);
        _txtProxy.PlaceholderText = "留空=系统代理，如 http://127.0.0.1:7897";
        _txtWatch = MakeText("ETHUSDT", 200);   // 只盯 BTC + ETH（BTC 来自「标的」）
        _txtWatch.PlaceholderText = "盯盘自选，逗号分隔";

        _numRisk = MakeNum(0.01m, 0.001m, 0.1m, 0.005m, 4);
        _numOteLow = MakeNum(0.62m, 0.3m, 0.9m, 0.01m, 2);
        _numOteHigh = MakeNum(0.79m, 0.4m, 0.95m, 0.01m, 2);
        _numMinRr = MakeNum(2.0m, 0.5m, 10m, 0.5m, 1);

        _chkNoShort = new CheckBox { Text = "只做多", ForeColor = C_TXT, AutoSize = true, Padding = new Padding(4, 4, 0, 0) };

        _btnRun = MakeButton("▶  运行回测", C_BLUE, 120);
        _btnRun.Click += async (_, _) => await RunAsync();

        _btnOpen = MakeButton("📄  打开报告", C_PANEL, 110);
        _btnOpen.FlatAppearance.BorderColor = C_LINE;
        _btnOpen.Click += (_, _) => OpenPath(_lastReport);

        _btnOutDir = MakeButton("📁  输出目录", C_PANEL, 110);
        _btnOutDir.FlatAppearance.BorderColor = C_LINE;
        _btnOutDir.Click += (_, _) => OpenPath(Path.Combine(AppContext.BaseDirectory, "out"));

        _btnSelftest = MakeButton("⚙  自检", C_PANEL, 80);
        _btnSelftest.FlatAppearance.BorderColor = C_LINE;
        _btnSelftest.Click += (_, _) => SelfTest();

        void Add(Control c, string? label = null)
        {
            if (label is null)
            {
                c.Margin = new Padding(0, 2, 8, 2);
                flow.Controls.Add(c);
                return;
            }

            // keep the caption glued to its input so wrapping never splits them
            var host = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight,
                Margin = new Padding(0, 2, 8, 2),
            };
            host.Controls.Add(new Label
            {
                Text = label, AutoSize = true, ForeColor = C_DIM,
                Padding = new Padding(6, 6, 2, 0),
                Margin = Padding.Empty,
            });
            c.Margin = Padding.Empty;
            host.Controls.Add(c);
            flow.Controls.Add(host);
        }

        Add(_cmbSource, "数据源");
        Add(_txtCsv, "CSV路径");
        Add(_txtSymbol, "标的");
        Add(_txtInterval, "周期");
        Add(_txtBars, "Bar数");
        Add(_txtEquity, "初始资金");
        Add(_numRisk, "风险%");
        Add(_numOteLow, "OTE低");
        Add(_numOteHigh, "OTE高");
        Add(_numMinRr, "最小RR");
        Add(_chkNoShort);
        Add(_btnRun);
        Add(_btnOpen);
        Add(_btnOutDir);
        Add(_btnSelftest);
        Add(_txtProxy, "代理");
        Add(_txtWatch, "盯盘自选");

        p.Controls.Add(flow);
        SyncSourceRow();
        return p;
    }

    /// <summary>Only the fields the picked source actually uses stay editable.</summary>
    private void SyncSourceRow()
    {
        bool csv = _cmbSource.SelectedIndex == 0;
        _txtCsv.Enabled = csv;
        _txtSymbol.Enabled = !csv;
        _txtInterval.Enabled = !csv;
        _txtBars.Enabled = !csv;
    }

    private Panel BuildCards()
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = C_BG };
        _cards = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoScroll = true,
            BackColor = C_BG,
        };

        void Card(string key, string title, Func<Metrics, string> fmt, Func<Metrics, Color> color)
        {
            var box = new Panel
            {
                Width = 146,
                Height = 82,
                BackColor = C_PANEL,
                Margin = new Padding(0, 0, 8, 0),
                Padding = new Padding(12, 8, 12, 8),
            };
            var lTitle = new Label { Text = title, ForeColor = C_DIM, Font = new Font("Microsoft YaHei UI", 8.5f), Dock = DockStyle.Top, Height = 18 };
            var lValue = new Label { Text = "—", ForeColor = C_TXT, Font = new Font("Microsoft YaHei UI", 14f, FontStyle.Bold), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
            box.Controls.Add(lValue);
            box.Controls.Add(lTitle);
            _cards.Controls.Add(box);
            _cardMap.Add((lValue, key, fmt, color));
        }

        Card("equity", "期末权益", m => $"{m.Final:N0}", _ => C_TXT);
        Card("ret", "总收益", m => Pct(m.TotalReturn), m => m.TotalReturn >= 0 ? C_GREEN : C_RED);
        Card("cagr", "年化", m => Pct(m.Cagr), m => m.Cagr >= 0 ? C_GREEN : C_RED);
        Card("dd", "最大回撤", m => $"{m.MaxDd * 100:0.00}%", _ => C_RED);
        Card("sharpe", "夏普", m => $"{m.Sharpe:0.00}", _ => C_TXT);
        Card("win", "胜率", m => $"{m.WinRate * 100:0.0}%", m => m.WinRate >= 0.5 ? C_GREEN : C_YELLOW);
        Card("pf", "盈亏比", m => double.IsInfinity(m.ProfitFactor) ? "∞" : $"{m.ProfitFactor:0.00}", m => m.ProfitFactor >= 1 ? C_GREEN : C_RED);
        Card("trades", "交易数", m => $"{m.Trades}", m => m.Trades > 0 ? C_BLUE : C_TXT);

        p.Controls.Add(_cards);
        return p;
    }

    /// <summary>实时盯盘条：轮询最新行情，回答「现在该挂什么单 / 是否持仓 / 有没有信号」。</summary>
    private Control BuildLiveBar()
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = C_PANEL, Padding = new Padding(12, 4, 12, 6) };

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = C_PANEL,
        };
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 26f));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 18f));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var top = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            BackColor = C_PANEL,
        };

        top.Controls.Add(new Label
        {
            Text = "实时盯盘", AutoSize = true, ForeColor = C_TXT,
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
            Padding = new Padding(0, 3, 10, 0),
        });

        _cmbRefresh = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 78,
            BackColor = Color.FromArgb(30, 36, 45),
            ForeColor = C_TXT,
        };
        _cmbRefresh.Items.AddRange(new object[] { "15 秒", "30 秒", "60 秒", "5 分钟" });
        _cmbRefresh.SelectedIndex = 1;
        _cmbRefresh.Margin = new Padding(0, 1, 8, 0);
        _cmbRefresh.SelectedIndexChanged += (_, _) =>
        {
            if (_liveOn) _liveTimer.Interval = RefreshMs();
        };

        _btnLive = MakeButton("●  开始盯盘", C_PANEL, 112);
        _btnLive.FlatAppearance.BorderColor = C_LINE;
        _btnLive.Font = new Font("Microsoft YaHei UI", 8.5f);
        _btnLive.Height = 23;
        _btnLive.Margin = new Padding(0, 0, 6, 0);
        _btnLive.Click += async (_, _) => await ToggleLiveAsync();

        _btnLiveOnce = MakeButton("刷新一次", C_PANEL, 78);
        _btnLiveOnce.FlatAppearance.BorderColor = C_LINE;
        _btnLiveOnce.Font = new Font("Microsoft YaHei UI", 8.5f);
        _btnLiveOnce.Height = 23;
        _btnLiveOnce.Margin = new Padding(0, 0, 10, 0);
        _btnLiveOnce.Click += async (_, _) => await RefreshLiveAsync(true);

        _chkSound = new CheckBox
        {
            Text = "声音+弹窗提示", Checked = true, AutoSize = true, ForeColor = C_DIM,
            Font = new Font("Microsoft YaHei UI", 8.5f),
            Padding = new Padding(0, 3, 10, 0),
        };

        top.Controls.Add(new Label
        {
            Text = "刷新", AutoSize = true, ForeColor = C_DIM,
            Padding = new Padding(0, 5, 4, 0),
        });
        top.Controls.Add(_cmbRefresh);
        top.Controls.Add(_btnLive);
        top.Controls.Add(_btnLiveOnce);
        top.Controls.Add(_chkSound);
        top.Controls.Add(new Label
        {
            Text = "（币安接口 = 实时行情，本地 CSV = 回放最后一根；出信号会写日志 + 托盘气泡）",
            AutoSize = true, ForeColor = Color.FromArgb(90, 100, 112),
            Font = new Font("Microsoft YaHei UI", 8f),
            Padding = new Padding(0, 5, 0, 0),
        });

        _lblLiveMeta = new Label
        {
            Dock = DockStyle.Fill,
            Text = "未开始 · 点「开始盯盘」按当前数据源轮询行情",
            ForeColor = Color.FromArgb(110, 120, 132),
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Microsoft YaHei UI", 8.3f),
            Padding = new Padding(8, 0, 0, 0),
        };

        var sigRow = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(17, 21, 27) };
        _lblLiveSignal = new Label
        {
            Dock = DockStyle.Fill,
            Text = "无信号 · 点「刷新一次」查看当前状态",
            ForeColor = C_DIM,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold),
            Padding = new Padding(8, 0, 0, 0),
        };
        _liveStripe = new Panel { Dock = DockStyle.Left, Width = 4, BackColor = C_LINE };

        sigRow.Controls.Add(_lblLiveSignal);
        sigRow.Controls.Add(_liveStripe);

        _liveTimer = new System.Windows.Forms.Timer();
        _liveTimer.Tick += async (_, _) => await RefreshLiveAsync(false);

        grid.Controls.Add(top, 0, 0);
        grid.Controls.Add(_lblLiveMeta, 0, 1);
        grid.Controls.Add(sigRow, 0, 2);
        p.Controls.Add(grid);
        return p;
    }

    /// <summary>模拟盘条：自动挂单、成交、止损/目标、时间止损，以及账户盈亏概览。</summary>
    private Control BuildPaperBar()
    {
        var back = Color.FromArgb(18, 24, 31);
        var p = new Panel { Dock = DockStyle.Fill, BackColor = back, Padding = new Padding(12, 4, 12, 5) };

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = back,
        };
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var top = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            BackColor = back,
        };

        top.Controls.Add(new Label
        {
            Text = "模拟盘", AutoSize = true, ForeColor = C_TXT,
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
            Padding = new Padding(0, 3, 12, 0),
        });

        _chkPaperAuto = new CheckBox
        {
            Text = "自动开新仓 · 自动止损/目标/时间止损",
            Checked = true,
            AutoSize = true,
            ForeColor = C_DIM,
            Font = new Font("Microsoft YaHei UI", 8.5f),
            Padding = new Padding(0, 4, 10, 0),
        };
        _chkPaperAuto.CheckedChanged += (_, _) => UpdatePaperUi();
        top.Controls.Add(_chkPaperAuto);

        _btnPaperReset = MakeButton("重置模拟盘", C_PANEL, 88);
        _btnPaperReset.FlatAppearance.BorderColor = C_LINE;
        _btnPaperReset.Font = new Font("Microsoft YaHei UI", 8.5f);
        _btnPaperReset.Height = 23;
        _btnPaperReset.Margin = new Padding(0, 0, 10, 0);
        _btnPaperReset.Click += (_, _) => ResetPaper();
        top.Controls.Add(_btnPaperReset);

        _lblPaperConfig = new Label
        {
            Text = "",
            AutoSize = true,
            ForeColor = Color.FromArgb(100, 112, 126),
            Font = new Font("Microsoft YaHei UI", 8f),
            Padding = new Padding(0, 4, 0, 0),
        };
        top.Controls.Add(_lblPaperConfig);

        _lblPaperStats = new Label
        {
            Dock = DockStyle.Fill,
            Text = "模拟盘：等待第一轮盯盘扫描",
            ForeColor = C_TXT,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Microsoft YaHei UI", 9.3f, FontStyle.Bold),
            Padding = new Padding(8, 0, 0, 0),
        };

        grid.Controls.Add(top, 0, 0);
        grid.Controls.Add(_lblPaperStats, 0, 1);
        p.Controls.Add(grid);
        return p;
    }

    private static string SignedMoney(double v) => v.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture);

    private void UpdatePaperUi()
    {
        if (_paper is null || _lblPaperStats is null) return;

        var cfg = _paper.Cfg;
        _lblPaperConfig.Text = $"本金 {cfg.InitialEquity:N0} USDT · 风险 {cfg.RiskPct * 100:0.##}% · 杠杆上限 {cfg.LeverageCap:0.#}x" +
                               $" · 手续费 {cfg.FeeBps:0.##}bp / 滑点 {cfg.SlippageBps:0.##}bp" +
                               (cfg.Tp1Frac > 0 ? $" · {cfg.Tp1R:0.#}R 减半仓" : "");
        string wr = _paper.TradeCount > 0 ? $"{_paper.WinRate * 100:0.#}%" : "--";
        string pf = _paper.TradeCount == 0
            ? "--"
            : double.IsInfinity(_paper.ProfitFactor) ? "∞" : _paper.ProfitFactor.ToString("0.00", CultureInfo.InvariantCulture);
        _lblPaperStats.Text =
            $"权益 {_paper.Equity:N2} USDT   已实现 {SignedMoney(_paper.RealizedPnl)}   浮动 {SignedMoney(_paper.FloatingPnl)}" +
            $"   总盈亏 {SignedMoney(_paper.TotalPnl)} ({_paper.ReturnPct * 100:+0.00;-0.00;0.00}%)" +
            $"   交易 {_paper.TradeCount}   胜率 {wr}   盈亏比 {pf}   挂单 {_paper.OpenOrderCount}   持仓 {_paper.OpenPositionCount}";
        _lblPaperStats.ForeColor = _paper.TotalPnl > 0 ? C_GREEN : _paper.TotalPnl < 0 ? C_RED : C_TXT;

        if (_lblPaperHead is not null)
        {
            var parts = new List<string>();
            foreach (var o in _paper.Orders.OrderBy(o => o.Symbol))
            {
                parts.Add($"挂单 {o.Symbol} {o.SideText} {ChartRenderer.FmtPrice(o.Limit)}" +
                          $" · 止损 {ChartRenderer.FmtPrice(o.Stop)} · 目标 {ChartRenderer.FmtPrice(o.Target)}");
            }
            foreach (var pos in _paper.Positions.OrderBy(p => p.Symbol))
            {
                parts.Add($"持仓 {pos.Symbol} {(pos.Direction == 1 ? "多单" : "空单")} {pos.Size * pos.Remaining:0.####}" +
                          $" @ {ChartRenderer.FmtPrice(pos.Entry)} · 现价 {ChartRenderer.FmtPrice(pos.MarkPrice)}" +
                          $" · 浮盈 {SignedMoney(pos.OpenPnl)} · 止损 {ChartRenderer.FmtPrice(pos.Stop)}" +
                          $" · 目标 {ChartRenderer.FmtPrice(pos.Target)}");
            }
            _lblPaperHead.Text = parts.Count == 0
                ? (_chkPaperAuto.Checked
                    ? "当前无模拟持仓、无挂单 · 等待下一轮挂单信号；成交后自动止损/目标/时间止损"
                    : "当前无模拟持仓、无挂单 · 自动开新仓已关闭（已有挂单和持仓仍会按规则管理）")
                : "当前：" + string.Join("  ｜  ", parts);
        }

        if (_gridPaper is not null)
        {
            _gridPaper.Rows.Clear();
            foreach (var t in _paper.Trades.OrderByDescending(t => t.Id))
            {
                int i = _gridPaper.Rows.Add(
                    t.Id,
                    t.Symbol,
                    t.Direction == 1 ? "做多" : "做空",
                    t.EntryTime.ToString("MM-dd HH:mm"),
                    t.Entry,
                    t.Exit,
                    t.Stop,
                    t.Target,
                    t.Size,
                    t.Pnl,
                    t.R,
                    t.Bars,
                    ExitReasons.Cn(t.ExitReason),
                    t.Reason);
                var row = _gridPaper.Rows[i];
                row.Cells["pdir"].Style.ForeColor = t.Direction == 1 ? C_GREEN : C_RED;
                row.Cells["ppnl"].Style.ForeColor = t.Pnl > 0 ? C_GREEN : t.Pnl < 0 ? C_RED : C_TXT;
                row.Cells["pr"].Style.ForeColor = t.R > 0 ? C_GREEN : t.R < 0 ? C_RED : C_TXT;
            }
        }
    }

    private void ResetPaper()
    {
        if (_paper.TradeCount > 0 || _paper.OpenPositionCount > 0 || _paper.OpenOrderCount > 0)
        {
            var answer = MessageBox.Show(this,
                "重置模拟盘会清空模拟成交、当前挂单和持仓，并按顶部的「初始资金 / 风险%」重新开始。",
                "重置模拟盘", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;
        }

        _paper = new PaperTrader(PaperConfig.From(CurrentStrategy(), ParseDouble(_txtEquity.Text, 10_000)));
        UpdatePaperUi();
        Log($"[模拟盘] 已重置：本金 {_paper.InitialEquity:N0} USDT，风险 {_paper.Cfg.RiskPct * 100:0.##}%");
        _status.Text = "模拟盘已重置";
    }

    private int RefreshMs() => _cmbRefresh.SelectedIndex switch
    {
        0 => 15_000,
        1 => 30_000,
        2 => 60_000,
        _ => 300_000,
    };

    private StrategyConfig CurrentStrategy() => new()
    {
        RiskPct = (double)_numRisk.Value,
        OteLow = (double)_numOteLow.Value,
        OteHigh = (double)_numOteHigh.Value,
        MinRr = (double)_numMinRr.Value,
        AllowShort = !_chkNoShort.Checked,
    };

    private async Task ToggleLiveAsync()
    {
        if (_liveOn)
        {
            _liveOn = false;
            _liveTimer.Stop();
            _btnLive.Text = "●  开始盯盘";
            _status.Text = "盯盘已停止";
            return;
        }

        _liveOn = true;
        _btnLive.Text = "■  停止盯盘";
        _liveTimer.Interval = RefreshMs();
        _liveTimer.Start();

        var source = _cmbSource.SelectedItem?.ToString() ?? "币安接口";
        _status.Text = $"盯盘中 · {source} · 每 {_cmbRefresh.SelectedItem}";
        await RefreshLiveAsync(true);
    }

    private async Task RefreshLiveAsync(bool manual)
    {
        if (_liveBusy) return;
        _liveBusy = true;

        try
        {
            string source = _cmbSource.SelectedItem?.ToString() ?? "币安接口";
            string interval = _txtInterval.Text.Trim();
            int bars = Math.Clamp(ParseInt(_txtBars.Text, 17280), 120, 1500);   // 盯盘只看最近 1500 根
            string csvPath = _txtCsv.Text.Trim();
            string proxy = _txtProxy.Text.Trim();
            var strat = CurrentStrategy();

            List<string> symbols;
            if (source == "本地 CSV")
            {
                if (string.IsNullOrWhiteSpace(csvPath))
                {
                    _lblLiveSignal.Text = "请先填写 CSV 路径";
                    _lblLiveSignal.ForeColor = C_RED;
                    return;
                }
                symbols = new List<string> { Path.GetFileNameWithoutExtension(csvPath) };
            }
            else
            {
                symbols = WatchSymbols();
            }

            if (symbols.Count == 0)
            {
                _lblLiveSignal.Text = "没有盯盘标的：在「标的」或「盯盘自选」里填 BTCUSDT 这种交易对";
                _lblLiveSignal.ForeColor = C_RED;
                return;
            }

            var basket = new Dictionary<string, LiveMonitor.Scan>();
            var failures = new List<(string Symbol, string Error)>();

            for (int i = 0; i < symbols.Count; i++)
            {
                string sym = symbols[i];
                _lblLiveSignal.ForeColor = C_DIM;
                _lblLiveSignal.Text = symbols.Count > 1
                    ? $"扫描中 {i + 1}/{symbols.Count} · {sym} …"
                    : $"刷新中… {DateTime.Now:HH:mm:ss}";

                Func<Task<CandleSeries?>> provider;
                if (source == "本地 CSV")
                {
                    provider = () => Task.Run(() => (CandleSeries?)DataFeed.LoadCsv(csvPath));
                }
                else
                {
                    var s = sym;
                    provider = () => DataFeed.FetchBinanceAsync(s, interval, bars, proxy);
                }

                var scan = await new LiveMonitor(provider).ScanAsync(strat);
                if (scan is null) failures.Add((sym, DataFeed.LastFetchError));
                else basket[sym] = scan;

                // 网络彻底不通时别把 13 个标的挨个超时一遍
                if (basket.Count == 0 && failures.Count >= 2) break;
            }

            UpdateBasketGrid(basket, failures);

            // 盯多个标的时，篮子表比单笔明细更有用
            if (symbols.Count > 1) _tabs.SelectedIndex = 1;

            if (basket.Count == 0)
            {
                string detail = failures.Count > 0 ? failures[0].Error : "无数据";
                Log($"盯盘失败：{detail}");
                _lblLiveSignal.Text = "拿不到实时行情：" + ShortError(detail);
                _lblLiveSignal.ForeColor = C_RED;
                _liveStripe.BackColor = C_RED;
                _status.Text = "盯盘：行情获取失败（详细原因见日志）";
                return;
            }

            var best = basket.Values.Where(s => s.Signal.Kind == "pending")
                           .OrderByDescending(s => s.Signal.Rr).FirstOrDefault()
                       ?? basket.Values.FirstOrDefault(s => s.Signal.Kind == "open")
                       ?? basket.Values.First();

            var viewScan = _pinnedSymbol is not null && basket.TryGetValue(_pinnedSymbol, out var pinned)
                ? pinned
                : best;
            ApplyLiveScan(viewScan);
            ShowLiveSignal(best.Signal, manual);

            // 模拟盘：用同一批实时信号自动挂单 / 成交 / 止损 / 目标 / 时间止损
            _paper.Cfg.RiskPct = (double)_numRisk.Value;
            var paperEvents = new List<PaperEvent>();
            foreach (var scan in basket.Values)
                paperEvents.AddRange(_paper.OnScan(scan.Ctx.Data, scan.Signal, _chkPaperAuto.Checked));
            if (paperEvents.Count > 0)
            {
                foreach (var ev in paperEvents) Log($"[模拟盘] {ev.Message}");
            }
            UpdatePaperUi();

            // 多标的新信号提醒（同价位只提醒一次，消失后再次出现会重新提醒）
            var currentKeys = basket.Values.Select(s => s.Signal.Key).ToHashSet();
            _alertedKeys.IntersectWith(currentKeys);

            var fresh = basket.Values
                .Where(s => s.Signal.HasAction && !_alertedKeys.Contains(s.Signal.Key))
                .OrderByDescending(s => s.Signal.Kind == "pending" ? s.Signal.Rr : 0)
                .ToList();

            foreach (var s in fresh) _alertedKeys.Add(s.Signal.Key);

            if (fresh.Count > 0)
            {
                foreach (var s in fresh)
                {
                    Log($"[盯盘] {s.Signal.Symbol} {s.Signal.Summary}");
                    Log($"[盯盘] {s.Signal.Symbol} · {BuildLiveMeta(s.Signal, "实时")}");
                }

                _status.Text = "盯盘：" + string.Join(" / ",
                    fresh.Select(s => $"{s.Signal.Symbol} {s.Signal.ActionText} {ChartRenderer.FmtPrice(s.Signal.Entry)}"));
                _tabs.SelectedIndex = 1;

                if (_chkSound.Checked)
                {
                    try { SystemSounds.Exclamation.Play(); } catch { /* no audio device */ }
                    ShowBasketBalloon(fresh);
                }
            }
            else if (manual)
            {
                int pendingCount = basket.Values.Count(s => s.Signal.Kind == "pending");
                int openCount = basket.Values.Count(s => s.Signal.Kind == "open");
                _status.Text = $"盯盘刷新 {DateTime.Now:HH:mm:ss} · 扫描 {basket.Count} 个标的" +
                               $" · 挂单 {pendingCount} · 持仓 {openCount} · 其余无信号";
            }

            // 模拟盘发生了成交/平仓时，即使没有新的盯盘信号也在状态栏提示一下
            var paperImportant = paperEvents.LastOrDefault(e => e.Kind == "filled" || e.Kind == "closed" || e.Kind == "tp1");
            if (fresh.Count == 0 && paperImportant is not null)
            {
                _status.Text = "模拟盘 · " + paperImportant.Message;
                if (_chkSound.Checked)
                {
                    try { SystemSounds.Exclamation.Play(); } catch { /* no audio device */ }
                }
            }
        }
        catch (Exception ex)
        {
            _lblLiveSignal.Text = "盯盘失败: " + ex.Message;
            _lblLiveSignal.ForeColor = C_RED;
            _liveStripe.BackColor = C_RED;
        }
        finally
        {
            _liveBusy = false;
        }
    }

    private void ShowLiveSignal(LiveSignal sig, bool manual)
    {
        bool replay = sig.IsStale || (manual && !_liveOn);
        _lblLiveMeta.Text = BuildLiveMeta(sig, replay ? "回放" : "实时");
        _lblLiveMeta.ForeColor = sig.IsStale ? C_YELLOW : Color.FromArgb(110, 120, 132);

        var color = sig.Kind switch
        {
            "pending" => C_YELLOW,
            "open" => sig.Direction == 1 ? C_GREEN : C_RED,
            _ => C_DIM,
        };
        _lblLiveSignal.ForeColor = color;
        _liveStripe.BackColor = color;

        _lblLiveSignal.Text = sig.Kind switch
        {
            "pending" => $"{sig.ActionText}  {ChartRenderer.FmtPrice(sig.Entry)}" +
                         $"     止损 {ChartRenderer.FmtPrice(sig.Stop)}" +
                         $"     目标 {ChartRenderer.FmtPrice(sig.Target)}" +
                         $"     RR {sig.Rr:0.0}     剩 {sig.ExpiresInBars} 根",
            "open" => $"{sig.ActionText}  {ChartRenderer.FmtPrice(sig.Entry)}" +
                      $"     浮盈 {sig.UnrealizedR:+0.00;-0.00;0.00}R" +
                      $"     止损 {ChartRenderer.FmtPrice(sig.Stop)}" +
                      $"     目标 {ChartRenderer.FmtPrice(sig.Target)}",
            _ => $"无信号 · 现价 {ChartRenderer.FmtPrice(sig.LastPrice)} · 行情正常，等 扫单 → MSS → OTE 回撤（出挂单会自动提示）",
        };
    }

    /// <summary>盯盘标的 = 顶部「标的」+ 「盯盘自选」里逗号分隔的那一串。</summary>
    private List<string> WatchSymbols()
    {
        var list = new List<string>();

        void Add(string raw)
        {
            var s = raw.Trim().ToUpperInvariant();
            if (s.Length == 0 || list.Contains(s)) return;
            list.Add(s);
        }

        Add(_txtSymbol.Text);
        foreach (var part in _txtWatch.Text.Split(new[] { ',', '，', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            Add(part);
        return list;
    }

    private void UpdateBasketGrid(Dictionary<string, LiveMonitor.Scan> basket,
                                  List<(string Symbol, string Error)> failures)
    {
        _basket.Clear();
        foreach (var kv in basket) _basket[kv.Key] = kv.Value;

        _gridLive.Rows.Clear();

        foreach (var kv in basket.OrderBy(k => Rank(k.Value.Signal)).ThenBy(k => k.Key))
        {
            var sig = kv.Value.Signal;
            bool quiet = sig.Kind == "none";
            int i = _gridLive.Rows.Add(
                kv.Key,
                StateText(sig),
                ChartRenderer.FmtPrice(sig.LastPrice),
                quiet ? "" : ChartRenderer.FmtPrice(sig.Entry),
                quiet ? "" : ChartRenderer.FmtPrice(sig.Stop),
                quiet ? "" : ChartRenderer.FmtPrice(sig.Target),
                quiet ? "" : $"{sig.Rr:0.0}",
                sig.Kind == "pending" ? $"{sig.ExpiresInBars}" : "",
                $"{sig.BarTime:MM-dd HH:mm}",
                sig.IsStale ? sig.DataNote
                    : sig.Kind == "open" ? $"浮盈 {sig.UnrealizedR:+0.00;-0.00}R"
                    : "");

            _gridLive.Rows[i].DefaultCellStyle.ForeColor = sig.Kind switch
            {
                "pending" => C_YELLOW,
                "open" => sig.Direction == 1 ? C_GREEN : C_RED,
                _ => Color.FromArgb(150, 158, 168),
            };
        }

        foreach (var (symbol, error) in failures)
        {
            int i = _gridLive.Rows.Add(symbol, "获取失败", "", "", "", "", "", "", "", ShortError(error));
            _gridLive.Rows[i].DefaultCellStyle.ForeColor = C_RED;
        }
    }

    private void PickBasketRow(int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= _gridLive.Rows.Count) return;
        var symbol = _gridLive.Rows[rowIndex].Cells["sym"].Value?.ToString() ?? "";
        if (!_basket.TryGetValue(symbol, out var scan)) return;

        _pinnedSymbol = symbol;          // 只切换图表，不改「标的」，避免把 BTC 从盯盘清单里挤掉
        ApplyLiveScan(scan);
        _status.Text = $"图表已切到 {symbol}（盯盘继续扫描全部标的）";
    }

    private static int Rank(LiveSignal s) => s.Kind switch { "pending" => 0, "open" => 1, _ => 2 };

    private static string StateText(LiveSignal s) => s.Kind switch
    {
        "pending" => s.Direction == 1 ? "买入挂单" : "卖出挂单",
        "open" => s.Direction == 1 ? "持多单" : "持空单",
        _ => "无信号",
    };

    private static string ShortError(string error)
    {
        var first = error.Split('|')[0].Trim();
        return first.Length > 60 ? first[..60] + "…" : first;
    }

    private void ShowBasketBalloon(List<LiveMonitor.Scan> fresh)
    {
        try
        {
            _notify.Visible = true;
            string title = fresh.Count == 1
                ? $"ICT 盯盘 · {fresh[0].Signal.Symbol} · {fresh[0].Signal.ActionText}"
                : $"ICT 盯盘 · {fresh.Count} 个标的出信号";
            string text = string.Join(Environment.NewLine, fresh.Take(4).Select(s =>
                $"{s.Signal.Symbol} {s.Signal.ActionText} {ChartRenderer.FmtPrice(s.Signal.Entry)}"));
            _notify.ShowBalloonTip(10_000, title, text, ToolTipIcon.Info);
        }
        catch
        {
            // 通知被禁用就静默
        }
    }

    /// <summary>盯盘每轮都会顺手做一次「最近 1500 根」的滚动回测，把图、表、指标都刷成最新。</summary>
    private void ApplyLiveScan(LiveMonitor.Scan scan)
    {
        _lastCtx = scan.Ctx;
        _lastResult = scan.Result;
        _lastMetrics = scan.Metrics;

        UpdateCards(scan.Metrics);
        UpdateGrid(scan.Result.Trades);
        _chart.SetData(scan.Ctx, scan.Result);

        int last = scan.Ctx.N - 1;
        int span = scan.Signal.Kind == "pending" ? 90 : 100;
        _chart.SetRange(Math.Max(0, last - span + 1), last + 1);
    }

    /// <summary>第二行元信息：时间/现价/标的、数据新鲜度、建议仓位、有效期。</summary>
    private string BuildLiveMeta(LiveSignal sig, string prefix)
    {
        string stamp = sig.BarTime.ToString("MM-dd HH:mm") + " UTC";
        var local = sig.BarTime.ToLocalTime();
        if (Math.Abs((local - sig.BarTime).TotalMinutes) > 1)
            stamp += $"（本地 {local:MM-dd HH:mm}）";

        string text = $"{prefix} {stamp} · 现价 {ChartRenderer.FmtPrice(sig.LastPrice)}" +
                      (sig.IsStale ? "" : " · ✔ 行情正常") +
                      $" · {sig.Symbol} {sig.Interval} · {_cmbSource.SelectedItem}";

        if (sig.IsStale)
            text += $"   ·   {sig.DataNote}";

        if (sig.Kind == "pending")
        {
            double equity = ParseDouble(_txtEquity.Text, 10000);
            double riskPct = (double)_numRisk.Value;
            var (size, notional) = sig.SuggestSize(equity, riskPct);
            if (size > 0)
                text += $"   ·   建议 {sig.SizeText(size)}（名义 {notional:N0} USDT，风险 {equity * riskPct:N0} USDT）";

            if (sig.ExpiresAt is { } at)
                text += $"   ·   挂单有效至 {at:MM-dd HH:mm}（剩 {sig.ExpiresInBars} 根）";
        }
        else if (sig.Kind == "open")
        {
            text += "   ·   已持仓，按止损/目标管理";
        }

        return text;
    }

    /// <summary>托盘气泡：窗口在后台/最小化时也能看到信号。</summary>
    private void ShowBalloon(LiveSignal sig)
    {
        try
        {
            _notify.Visible = true;
            _notify.ShowBalloonTip(10_000,
                $"ICT 盯盘 · {sig.Symbol} {sig.Interval} · {sig.ActionText}",
                sig.Summary,
                ToolTipIcon.Info);
        }
        catch
        {
            // 没有托盘/通知被禁用时静默跳过
        }
    }

    private Control BuildGrid()
    {
        _grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            BackgroundColor = C_PANEL,
            BorderStyle = BorderStyle.None,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            ReadOnly = true,
            RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            Font = new Font("Microsoft YaHei UI", 9f),
            GridColor = C_LINE,
            EnableHeadersVisualStyles = false,
        };
        _grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(30, 36, 45);
        _grid.ColumnHeadersDefaultCellStyle.ForeColor = C_DIM;
        _grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Color.FromArgb(30, 36, 45);
        _grid.ColumnHeadersDefaultCellStyle.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        _grid.ColumnHeadersHeight = 34;
        _grid.DefaultCellStyle.BackColor = C_PANEL;
        _grid.DefaultCellStyle.ForeColor = C_TXT;
        _grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(38, 79, 120);
        _grid.DefaultCellStyle.SelectionForeColor = C_TXT;
        _grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(18, 22, 28);

        void Col(string name, string header, int weight, string? format = null, bool left = false)
        {
            var c = new DataGridViewTextBoxColumn
            {
                Name = name, HeaderText = header, FillWeight = weight,
                DefaultCellStyle = { Alignment = left ? DataGridViewContentAlignment.MiddleLeft : DataGridViewContentAlignment.MiddleRight },
            };
            if (format is not null) c.DefaultCellStyle.Format = format;
            _grid.Columns.Add(c);
        }

        Col("tid", "#", 4);
        Col("dir", "方向", 8);
        Col("entryTime", "入场时间", 15, null, true);
        Col("entry", "入场", 10, "0.##");
        Col("exit", "出场", 10, "0.##");
        Col("stop", "止损", 10, "0.##");
        Col("target", "目标", 10, "0.##");
        Col("r", "R", 8, "+0.000;-0.000;0.000");
        Col("pnl", "盈亏", 11, "+0.00;-0.00;0.00");
        Col("bars", "持仓(根)", 6);
        Col("reason", "离场原因", 11, null, true);
        Col("conf", "共振", 20, null, true);

        _grid.SelectionChanged += (_, _) => OnGridSelectionChanged();
        return _grid;
    }

    private Control BuildLiveGrid()
    {
        _gridLive = new DataGridView
        {
            Dock = DockStyle.Fill,
            BackgroundColor = C_PANEL,
            BorderStyle = BorderStyle.None,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            ReadOnly = true,
            RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            Font = new Font("Microsoft YaHei UI", 9f),
            GridColor = C_LINE,
            EnableHeadersVisualStyles = false,
        };
        _gridLive.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(30, 36, 45);
        _gridLive.ColumnHeadersDefaultCellStyle.ForeColor = C_DIM;
        _gridLive.ColumnHeadersDefaultCellStyle.SelectionBackColor = Color.FromArgb(30, 36, 45);
        _gridLive.ColumnHeadersDefaultCellStyle.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        _gridLive.ColumnHeadersHeight = 34;
        _gridLive.DefaultCellStyle.BackColor = C_PANEL;
        _gridLive.DefaultCellStyle.ForeColor = C_TXT;
        _gridLive.DefaultCellStyle.SelectionBackColor = Color.FromArgb(38, 79, 120);
        _gridLive.DefaultCellStyle.SelectionForeColor = C_TXT;
        _gridLive.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(18, 22, 28);

        void Col(string name, string header, int weight, bool left = false)
        {
            _gridLive.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = name,
                HeaderText = header,
                FillWeight = weight,
                DefaultCellStyle =
                {
                    Alignment = left ? DataGridViewContentAlignment.MiddleLeft : DataGridViewContentAlignment.MiddleRight,
                },
            });
        }

        Col("sym", "标的", 11, true);
        Col("state", "状态", 10, true);
        Col("price", "现价", 10);
        Col("entry", "挂单/入场", 11);
        Col("stop", "止损", 10);
        Col("target", "目标", 10);
        Col("rr", "RR", 6);
        Col("left", "剩(根)", 7);
        Col("time", "最后一根", 15, true);
        Col("note", "备注", 18, true);

        _gridLive.CellClick += (_, e) => PickBasketRow(e.RowIndex);
        return _gridLive;
    }

    private DataGridView BuildPaperGrid()
    {
        var g = new DataGridView
        {
            Dock = DockStyle.Fill,
            BackgroundColor = C_PANEL,
            BorderStyle = BorderStyle.None,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            ReadOnly = true,
            RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            Font = new Font("Microsoft YaHei UI", 9f),
            GridColor = C_LINE,
            EnableHeadersVisualStyles = false,
        };
        g.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(30, 36, 45);
        g.ColumnHeadersDefaultCellStyle.ForeColor = C_DIM;
        g.ColumnHeadersDefaultCellStyle.SelectionBackColor = Color.FromArgb(30, 36, 45);
        g.ColumnHeadersDefaultCellStyle.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        g.ColumnHeadersHeight = 34;
        g.DefaultCellStyle.BackColor = C_PANEL;
        g.DefaultCellStyle.ForeColor = C_TXT;
        g.DefaultCellStyle.SelectionBackColor = Color.FromArgb(38, 79, 120);
        g.DefaultCellStyle.SelectionForeColor = C_TXT;
        g.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(18, 22, 28);

        void Col(string name, string header, int weight, string? format = null, bool left = false)
        {
            var c = new DataGridViewTextBoxColumn
            {
                Name = name,
                HeaderText = header,
                FillWeight = weight,
                DefaultCellStyle =
                {
                    Alignment = left ? DataGridViewContentAlignment.MiddleLeft : DataGridViewContentAlignment.MiddleRight,
                },
            };
            if (format is not null) c.DefaultCellStyle.Format = format;
            g.Columns.Add(c);
        }

        Col("pid", "#", 4);
        Col("psym", "标的", 9, null, true);
        Col("pdir", "方向", 6);
        Col("ptime", "入场时间", 13, null, true);
        Col("pentry", "入场", 9, "0.##");
        Col("pexit", "出场", 9, "0.##");
        Col("pstop", "止损", 9, "0.##");
        Col("ptarget", "目标", 9, "0.##");
        Col("psize", "数量", 8, "0.####");
        Col("ppnl", "盈亏", 10, "+0.00;-0.00;0.00");
        Col("pr", "R", 7, "+0.000;-0.000;0.000");
        Col("pbars", "持仓(根)", 6);
        Col("preason", "离场原因", 10, null, true);
        Col("pnote", "触发原因", 18, null, true);

        return g;
    }

    private void OnGridSelectionChanged()
    {
        if (_syncing || _grid.CurrentRow is null) return;
        if (!int.TryParse(_grid.CurrentRow.Cells["tid"].Value?.ToString(), out int tid)) return;
        if (tid == _selectedTid) return;
        _selectedTid = tid;
        var trade = _lastResult?.Trades.FirstOrDefault(t => t.Tid == tid);
        if (trade is not null) _chart.FocusTrade(trade);
    }

    private void SelectTradeRow(int tid)
    {
        var trade = _lastResult?.Trades.FirstOrDefault(t => t.Tid == tid);
        if (trade is null) return;

        if (_grid.Rows.Count > 0)
        {
            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (!int.TryParse(row.Cells["tid"].Value?.ToString(), out int id) || id != tid) continue;
                _syncing = true;
                _grid.CurrentCell = row.Cells["tid"];
                row.Selected = true;
                _syncing = false;
                break;
            }
        }

        _selectedTid = tid;
        _chart.FocusTrade(trade);
    }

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

    private Control BuildStatus()
    {
        _status = new Label
        {
            Dock = DockStyle.Fill,
            Text = "就绪 · 选择数据源后点「运行回测」",
            ForeColor = C_DIM,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        return _status;
    }

    // ------------------------------------------------------------- helpers
    private static TextBox MakeText(string text, int width) => new()
    {
        Text = text, Width = width,
        BackColor = Color.FromArgb(30, 36, 45), ForeColor = C_TXT,
        BorderStyle = BorderStyle.FixedSingle,
    };

    private static NumericUpDown MakeNum(decimal value, decimal min, decimal max, decimal step, int decimals) => new()
    {
        Value = value, Minimum = min, Maximum = max, Increment = step, DecimalPlaces = decimals,
        Width = 70, BackColor = Color.FromArgb(30, 36, 45), ForeColor = C_TXT,
        BorderStyle = BorderStyle.FixedSingle,
    };

    private static Button MakeButton(string text, Color back, int width) => new()
    {
        Text = text, Width = width, Height = 28,
        BackColor = back, ForeColor = C_TXT,
        FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
        Font = new Font("Microsoft YaHei UI", 9f),
    };

    private static string Pct(double v) => $"{v * 100:+0.00;-0.00;0.00}%";

    private void Log(string text)
    {
        _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {text}{Environment.NewLine}");
    }

    // ---------------------------------------------------------------- run
    private async Task RunAsync()
    {
        _btnRun.Enabled = false;
        _btnRun.Text = "运行中…";
        _status.Text = "回测运行中，请稍候…";
        _log.Clear();

        try
        {
            string source = _cmbSource.SelectedItem?.ToString() ?? "本地 CSV";
            string symbol = _txtSymbol.Text.Trim();
            string interval = _txtInterval.Text.Trim();
            int bars = ParseInt(_txtBars.Text, 17280);
            double equity = ParseDouble(_txtEquity.Text, 10000);

            var run = new RunConfig
            {
                Symbol = symbol, Interval = interval, Bars = bars,
                InitialEquity = equity, OutDir = "out",
            };

            var strat = CurrentStrategy();
            _pinnedSymbol = null;

            string csvPath = _txtCsv.Text.Trim();
            bool fromCsv = source == "本地 CSV";
            if (fromCsv && string.IsNullOrWhiteSpace(csvPath))
                throw new InvalidOperationException(
                    $"请填写 CSV 路径，例如内置真实样本 {DataFeed.SampleRelativePath}");

            Log(fromCsv ? $"读取 CSV: {csvPath}" : $"连接币安公开接口 · {symbol} {interval} · {bars} 根…");

            var (ctx, result, metrics, series, strat2) = await Task.Run(() =>
            {
                CandleSeries s;
                if (fromCsv)
                {
                    s = DataFeed.LoadCsv(csvPath);
                    run.Symbol = Path.GetFileNameWithoutExtension(csvPath);
                    run.Interval = s.Interval;
                    s.Symbol = run.Symbol;
                }
                else
                {
                    s = DataFeed.FetchBinanceAsync(symbol, interval, bars, _txtProxy.Text.Trim()).GetAwaiter().GetResult()
                        ?? throw new InvalidOperationException(
                            "无法连接币安接口。" + Environment.NewLine + DataFeed.LastFetchError +
                            Environment.NewLine + "可在顶部「代理」填 http://127.0.0.1:7897（Clash 默认）后重试，或改用本地 CSV。");
                }

                var (c, r, m) = Pipeline.Run(s, run, null, strat);
                return (c, r, m, s, strat);
            });

            ApplyResult(series, ctx, result, metrics, strat2);

            var paths = Pipeline.WriteOutputs(ctx, result, metrics, run, strat2);
            _lastReport = paths["report"];

            Log($"数据源 {series.Source} · {series.Count:N0} 根 K 线");
            Log($"结构: 摆动 {ctx.Swings.Count} · 扫单 {ctx.Sweeps.Count} · BOS {ctx.Events.Count(e => e.Kind == "BOS")} · MSS {ctx.Events.Count(e => e.Kind == "MSS")} · FVG {ctx.Fvgs.Count} · OB {ctx.OrderBlocks.Count}");
            Log($"订单: 创建 {result.OrdersCreated} · 过期 {result.OrdersExpired} · 成交 {result.Trades.Count}");
            if (result.Rejected.Count > 0)
                Log("过滤: " + string.Join(", ", result.Rejected.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key}×{kv.Value}")));
            Log($"报告已生成: {Path.GetFullPath(paths["report"])}");

            _status.Text = $"完成 · {metrics.Trades} 笔成交 · 总收益 {Pct(metrics.TotalReturn)} · 最大回撤 {metrics.MaxDd * 100:0.00}%";
        }
        catch (Exception ex)
        {
            Log($"错误: {ex.Message}");
            _status.Text = "运行失败，详见日志";
            MessageBox.Show(this, ex.Message, "回测失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _btnRun.Enabled = true;
            _btnRun.Text = "▶  运行回测";
        }
    }

    /// <summary>Push a finished backtest into every view (also used by the CLI screenshot mode).</summary>
    public void ApplyResult(CandleSeries series, IctContext ctx, BacktestResult result, Metrics metrics, StrategyConfig strat)
    {
        _lastSeries = series;
        _lastCtx = ctx;
        _lastResult = result;
        _lastMetrics = metrics;
        _lastStrat = strat;

        UpdateCards(metrics);
        _selectedTid = -1;
        _chart.SetData(ctx, result);
        UpdateGrid(result.Trades);
        if (_grid.Rows.Count > 0)
        {
            _grid.CurrentCell = _grid.Rows[0].Cells["tid"];
            _grid.Rows[0].Selected = true;
        }

        _status.Text = $"完成 · {metrics.Trades} 笔成交 · 总收益 {Pct(metrics.TotalReturn)} · 最大回撤 {metrics.MaxDd * 100:0.00}%";

        // 回测最后一根 K 线上，引擎处在什么状态（空仓 / 挂单待成交 / 持仓）
        var live = LiveMonitor.ToSignal(ctx, result);
        var liveColor = live.Kind switch
        {
            "pending" => C_YELLOW,
            "open" => live.Direction == 1 ? C_GREEN : C_RED,
            _ => C_DIM,
        };
        _lblLiveSignal.ForeColor = liveColor;
        _liveStripe.BackColor = liveColor;
        _lblLiveMeta.Text = BuildLiveMeta(live, "回测末根");
        _lblLiveSignal.Text = live.Kind switch
        {
            "pending" => $"{live.ActionText}  {ChartRenderer.FmtPrice(live.Entry)}" +
                         $"     止损 {ChartRenderer.FmtPrice(live.Stop)}" +
                         $"     目标 {ChartRenderer.FmtPrice(live.Target)}" +
                         $"     RR {live.Rr:0.0}     剩 {live.ExpiresInBars} 根",
            "open" => $"{live.ActionText}  {ChartRenderer.FmtPrice(live.Entry)}" +
                      $"     浮盈 {live.UnrealizedR:+0.00;-0.00;0.00}R" +
                      $"     止损 {ChartRenderer.FmtPrice(live.Stop)}" +
                      $"     目标 {ChartRenderer.FmtPrice(live.Target)}",
            _ => "无信号 · 等扫单 → MSS → OTE 回撤（回测末根为空仓）",
        };
        _alertedKeys.Clear();
    }

    /// <summary>Append one line to the run log (used by tests and the screenshot mode).</summary>
    public void AppendLog(string text) => Log(text);

    /// <summary>Select a trade row programmatically (mirrors a click on the chart marker).</summary>
    public void SelectTrade(int tid) => SelectTradeRow(tid);

    /// <summary>Point the UI at a CSV file (used by the screenshot mode).</summary>
    public void UseCsvSource(string path)
    {
        _cmbSource.SelectedIndex = 0;
        _txtCsv.Text = path;
    }

    /// <summary>One盯盘 refresh, for the screenshot mode / automated checks.</summary>
    public Task LiveRefreshOnceAsync() => RefreshLiveAsync(true);

    /// <summary>Switch the bottom tab (0 = 交易明细, 1 = 盯盘篮子).</summary>
    public void ShowTab(int index)
    {
        if (index >= 0 && index < _tabs.TabPages.Count) _tabs.SelectedIndex = index;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        try
        {
            _liveTimer?.Stop();
            if (_notify is not null)
            {
                _notify.Visible = false;
                _notify.Dispose();
            }
        }
        catch
        {
            // 关闭途中的异常忽略
        }
        base.OnFormClosed(e);
    }

    private void UpdateCards(Metrics m)
    {
        foreach (var (label, key, fmt, color) in _cardMap)
        {
            try
            {
                label.Text = fmt(m);
                label.ForeColor = color(m);
            }
            catch
            {
                label.Text = "—";
            }
        }
    }

    private void UpdateGrid(List<Trade> trades)
    {
        _grid.Rows.Clear();
        foreach (var t in trades)
        {
            int i = _grid.Rows.Add(
                t.Tid,
                t.Direction == 1 ? "做多" : "做空",
                t.EntryTime,
                t.Entry,
                t.Exit,
                t.Stop,
                t.Target,
                t.R,
                t.Pnl,
                t.Bars,
                ExitReasons.Describe(t),
                string.Join(" · ", t.Confluences));

            var row = _grid.Rows[i];
            row.DefaultCellStyle.ForeColor = t.Direction == 1 ? C_GREEN : C_RED;
            row.Cells["r"].Style.ForeColor = t.R >= 0 ? C_GREEN : C_RED;
            row.Cells["pnl"].Style.ForeColor = t.Pnl >= 0 ? C_GREEN : C_RED;
        }
    }

    private void ExportChartPng()
    {
        if (_lastCtx is null || _lastResult is null)
        {
            MessageBox.Show(this, "请先运行回测。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        try
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "out");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "chart.png");

            var view = new ChartView
            {
                Ctx = _lastCtx,
                Result = _lastResult,
                Start = _chart.View.Start,
                End = _chart.View.End,
                Focus = _chart.View.Focus,
                ShowFvg = _chkFvg.Checked,
                ShowOb = _chkOb.Checked,
                ShowSwing = _chkSwing.Checked,
            };

            using var bmp = new ChartRenderer().RenderToBitmap(view, 1600, 900);
            bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);

            Log($"图表已导出: {file}");
            _status.Text = "图表已导出到 out\\chart.png";
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log($"导出图表失败: {ex.Message}");
            MessageBox.Show(this, ex.Message, "导出失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void SelfTest()
    {
        try
        {
            Log("自检: 载入内置真实样本并回测…");
            var series = DataFeed.LoadBundledSample()
                         ?? throw new InvalidOperationException(
                             $"缺少内置样本 {DataFeed.SampleRelativePath}，无法自检。请检查 data 目录。");
            Log($"自检数据: {series.Source} · {series.Count} 根 · {series[0]:yyyy-MM-dd} → {series[series.Count - 1]:yyyy-MM-dd}");
            var run = new RunConfig
            {
                Symbol = series.Symbol, Interval = series.Interval, Bars = series.Count, OutDir = "out/selftest",
            };
            var (ctx, result, m) = Pipeline.Run(series, run, null, new StrategyConfig());
            var paths = Pipeline.WriteOutputs(ctx, result, m, run, new StrategyConfig());

            Log($"自检通过 · 结构 {ctx.Swings.Count}/{ctx.Fvgs.Count}/{ctx.Sweeps.Count} · 交易 {result.Trades.Count} · 收益 {Pct(m.TotalReturn)}");

            var trade = result.Trades.FirstOrDefault();
            if (trade is not null)
            {
                var (s, e) = ChartRenderer.WindowFor(ctx, trade);
                var view = new ChartView { Ctx = ctx, Result = result, Focus = trade, Start = s, End = e };
                string png = Path.Combine(Path.GetDirectoryName(paths["report"]) ?? ".", "selftest_chart.png");
                using var bmp = new ChartRenderer().RenderToBitmap(view, 1200, 700);
                bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                Log($"自检图表已渲染: {Path.GetFullPath(png)}");
            }

            Log($"自检报告: {Path.GetFullPath(paths["report"])}");
            _status.Text = "自检通过";
        }
        catch (Exception ex)
        {
            Log($"自检失败: {ex.Message}");
            MessageBox.Show(this, ex.Message, "自检失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void OpenPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            MessageBox.Show(this, "还没有生成报告，请先运行回测。", "提示",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var full = Path.IsPathRooted(path) ? path : Path.Combine(AppContext.BaseDirectory, path);
        if (!File.Exists(full) && !Directory.Exists(full))
        {
            MessageBox.Show(this, "还没有生成报告，请先运行回测。", "提示",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        Process.Start(new ProcessStartInfo(full) { UseShellExecute = true });
    }

    private static int ParseInt(string s, int d) => int.TryParse(s, out var v) ? v : d;

    private static double ParseDouble(string s, double d) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : d;
}
