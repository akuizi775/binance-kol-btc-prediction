using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Media;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FuturesRadar;

/// <summary>合约机会雷达主窗口：自动扫描币安 USDT 永续合约，出新信号就声音 + 托盘气泡 + 弹窗。</summary>
public sealed class MainForm : Form
{
    private static readonly Color C_BG = Color.FromArgb(13, 17, 23);
    private static readonly Color C_PANEL = Color.FromArgb(22, 27, 34);
    private static readonly Color C_LINE = Color.FromArgb(48, 54, 61);
    private static readonly Color C_TXT = Color.FromArgb(230, 237, 243);
    private static readonly Color C_DIM = Color.FromArgb(139, 148, 158);
    private static readonly Color C_GREEN = Color.FromArgb(63, 185, 80);
    private static readonly Color C_RED = Color.FromArgb(248, 81, 73);
    private static readonly Color C_YELLOW = Color.FromArgb(210, 153, 34);

    private NumericUpDown _numTop = null!, _numCooldown = null!;
    private ComboBox _cmbInterval = null!, _cmbRefresh = null!;
    private TextBox _txtProxy = null!;
    private CheckBox _chkSound = null!, _chkPopup = null!, _chkAuto = null!;
    private CheckBox _chkTrend = null!, _chkPullback = null!, _chkRsi = null!, _chkFunding = null!, _chkHtf = null!;
    private CheckBox _chkPattern = null!, _chkPatternOrder = null!;
    private CheckBox _chkScreener = null!, _chkQuant = null!, _chkOppsOrder = null!;
    private CheckBox _chkAi = null!, _chkAiOrder = null!;
    private NumericUpDown _numPatternConf = null!;
    private NumericUpDown _numMaxPositions = null!, _numDailyLoss = null!;
    private Button _btnStart = null!, _btnStop = null!, _btnClear = null!, _btnBacktest = null!;
    private Button _tabSignalsBtn = null!, _tabPosBtn = null!, _tabPatternBtn = null!;
    private Button _tabKwSpotBtn = null!, _tabKwAiBtn = null!, _tabKwIctBtn = null!;
    private Button _tabScreenBtn = null!, _tabQuantBtn = null!, _tabStatsBtn = null!, _tabAiBtn = null!;
    private Panel _signalsPanel = null!, _posPanel = null!, _patternPanel = null!;
    private Panel _kwSpotPanel = null!, _kwAiPanel = null!, _kwIctPanel = null!;
    private Panel _screenPanel = null!, _quantPanel = null!, _statsPanel = null!, _aiPanel = null!;
    private DataGridView _gridPos = null!, _gridPattern = null!, _gridKwSpot = null!, _gridKwAi = null!, _gridKwIct = null!;
    private DataGridView _gridScreen = null!, _gridQuant = null!, _gridStats = null!, _gridAi = null!;
    private Label _lblPosSummary = null!, _lblPatternSummary = null!, _lblSignalSummary = null!;
    private Label _lblKwSpotSummary = null!, _lblKwAiSummary = null!, _lblKwIctSummary = null!;
    private Label _lblScreenSummary = null!, _lblQuantSummary = null!, _lblStatsSummary = null!, _lblAiSummary = null!;
    private int _lastAiSignalCount;
    private DateTime _kwAiLastRefresh = DateTime.MinValue;
    private readonly Dictionary<string, PatternResult> _lastPatterns = new(StringComparer.OrdinalIgnoreCase);

    // 自动下单
    private TextBox _txtApiKey = null!, _txtApiSecret = null!;
    private CheckBox _chkLive = null!, _chkRememberKeys = null!;
    private NumericUpDown _numLeverage = null!;
    private Button _btnTest = null!;
    private bool _liveConfirmed;

    private DataGridView _grid = null!;
    private TextBox _log = null!;
    private Label _status = null!;
    private NotifyIcon _notify = null!;

    private CancellationTokenSource? _cts;
    private volatile bool _scanning;
    private bool _reallyExit;
    private int _alertCount;

    private readonly HashSet<string> _perps = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ProtectionRecord> _protection = new();
    private bool _protectionLoaded;
    private readonly List<SimPosition> _simOpen = new();
    private readonly List<SimClose> _simClosed = new();
    private bool _simLoaded;
    private readonly Dictionary<string, DateTime> _lastAlert = new();
    private readonly object _lock = new();

    private readonly string[] _intervals = { "5m", "15m", "30m", "1h", "4h" };
    private readonly int[] _refreshSeconds = { 30, 60, 120, 300 };
    private readonly string[] _refreshLabels = { "30 秒", "60 秒", "2 分钟", "5 分钟" };
    // KlineWatch 独立版的固定 10 币；合并版里的 KlineWatch 预测页把这个池补进显示
    private static readonly string[] KlineWatchSymbols =
    {
        "BTCUSDT", "ETHUSDT", "SOLUSDT", "XRPUSDT", "BNBUSDT",
        "DOGEUSDT", "ADAUSDT", "TRXUSDT", "LINKUSDT", "AVAXUSDT",
    };

    private sealed record ScanConfig(int Top, string Interval, int RefreshSec, int CooldownMin,
        StrategyOptions Opts, string Proxy, bool Live, string ApiKey, string ApiSecret, int Leverage,
        bool Htf, int MaxPositions, decimal DailyLossLimit, bool PatternOrder,
        bool Screener, bool Quant, bool OppsOrder, bool Ai, bool AiOrder);

    private sealed class UiSettings
    {
        public int Top { get; set; } = 30;
        public int IntervalIndex { get; set; } = 1;
        public int RefreshIndex { get; set; } = 1;
        public int Cooldown { get; set; } = 60;
        public string Proxy { get; set; } = "";
        public bool Sound { get; set; } = true;
        public bool Popup { get; set; } = true;
        public bool Trend { get; set; } = true;
        public bool Pullback { get; set; } = true;
        public bool Rsi { get; set; } = true;
        public bool Funding { get; set; } = true;
        public bool Pattern { get; set; }
        public int PatternConfidence { get; set; } = 55;
        public bool PatternOrder { get; set; }
        public bool Screener { get; set; } = true;
        public bool Quant { get; set; } = true;
        public bool OppsOrder { get; set; }
        public bool Ai { get; set; } = true;
        public bool AiOrder { get; set; }
        public bool AutoStart { get; set; } = true;
        public bool Live { get; set; }
        public int Leverage { get; set; } = 1;
        public bool RememberKeys { get; set; }
        public string ApiKey { get; set; } = "";
        public string ApiSecret { get; set; } = "";
        public bool Htf { get; set; } = false;
        public int MaxPositions { get; set; } = 10;
        public decimal DailyLossLimit { get; set; } = 20m;
    }

    public MainForm()
    {
        Text = "合约机会雷达 · 做多/做空 提醒";
        Size = new Size(1280, 840);
        MinimumSize = new Size(1040, 640);
        BackColor = C_BG;
        ForeColor = C_TXT;
        Font = new Font("Microsoft YaHei UI", 9f);
        StartPosition = FormStartPosition.CenterScreen;

        BuildUi();
        LoadSettings();
        LoadProtection();
        LoadSim();
        UpdateMethodStats();
        UpdateAiUi();

        _notify = new NotifyIcon
        {
            Icon = SystemIcons.Information,
            Text = "合约机会雷达",
            Visible = true,
        };
        var menu = new ContextMenuStrip();
        var miShow = new ToolStripMenuItem("显示主窗口");
        miShow.Click += (_, _) => ShowMain();
        var miExit = new ToolStripMenuItem("退出");
        miExit.Click += (_, _) => { _reallyExit = true; Close(); };
        menu.Items.Add(miShow);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(miExit);
        _notify.ContextMenuStrip = menu;
        _notify.DoubleClick += (_, _) => ShowMain();
    }

    // ------------------------------------------------------------------ UI

    private void BuildUi()
    {
        _numTop = Num(30, 5, 100, 56);
        _cmbInterval = Combo(_intervals, 1);
        _cmbRefresh = Combo(_refreshLabels, 1);
        _numCooldown = Num(60, 5, 1440, 62);
        _txtProxy = new TextBox
        {
            Width = 210,
            BackColor = C_BG,
            ForeColor = C_TXT,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(6, 6, 2, 2),
            PlaceholderText = "代理（可空）http://127.0.0.1:7897",
        };
        _chkSound = Chk("声音", true);
        _chkPopup = Chk("弹窗", true);
        _chkAuto = Chk("启动后自动盯盘", true);
        _chkTrend = Chk("趋势突破", true);
        _chkPullback = Chk("均线回踩", true);
        _chkRsi = Chk("RSI反转", true);
        _chkFunding = Chk("资金费率", true);
        _chkPattern = Chk("KlineWatch形态", false);
        _chkPatternOrder = Chk("KlineWatch参与下单", false);
        _numPatternConf = Num(55, 30, 95, 46);
        _chkScreener = Chk("快捷选标", true);
        _chkQuant = Chk("量化策略", true);
        _chkOppsOrder = Chk("选标/量化参与下单", false);
        _chkAi = Chk("AI综合", true);
        _chkAiOrder = Chk("AI参与下单", false);
        _chkHtf = Chk("4h趋势过滤", false);
        _numMaxPositions = Num(10, 1, 200, 50);
        _numDailyLoss = Num(20, 0, 100000, 70);

        _btnStart = Btn("▶ 开始盯盘", C_GREEN, Color.Black);
        _btnStop = Btn("■ 停止", C_RED, Color.White);
        _btnClear = Btn("清空", C_PANEL, C_TXT);
        _btnBacktest = Btn("📊 回测", Color.FromArgb(120, 80, 200), Color.White);
        _btnBacktest.Click += (_, _) => OpenBacktest();
        _btnStop.Enabled = false;

        _txtApiKey = new TextBox
        {
            Width = 190,
            BackColor = C_BG,
            ForeColor = C_TXT,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(2, 6, 2, 2),
            PlaceholderText = "API Key",
            UseSystemPasswordChar = true,
        };
        _txtApiSecret = new TextBox
        {
            Width = 190,
            BackColor = C_BG,
            ForeColor = C_TXT,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(2, 6, 2, 2),
            PlaceholderText = "API Secret",
            UseSystemPasswordChar = true,
        };
        _chkLive = Chk("实盘自动下单（不勾=只模拟）", false);
        _numLeverage = Num(1, 1, 50, 46);
        _chkRememberKeys = Chk("记住密钥", false);
        _btnTest = Btn("测试连接", Color.FromArgb(88, 166, 255), Color.White);
        _btnTest.Click += async (_, _) => await TestConnectionAsync();

        _btnStart.Click += (_, _) => StartScan();
        _btnStop.Click += (_, _) => StopScan();
        _btnClear.Click += (_, _) =>
        {
            _grid.Rows.Clear();
            lock (_lock) _lastAlert.Clear();
            _alertCount = 0;
            _status.Text = "已清空提示";
        };

        var top = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            BackColor = C_PANEL,
            Padding = new Padding(8, 5, 8, 5),
        };

        top.Controls.Add(Lbl("扫描前"));
        top.Controls.Add(_numTop);
        top.Controls.Add(Lbl("名"));
        top.Controls.Add(Lbl("周期"));
        top.Controls.Add(_cmbInterval);
        top.Controls.Add(Lbl("刷新"));
        top.Controls.Add(_cmbRefresh);
        top.Controls.Add(Lbl("冷却"));
        top.Controls.Add(_numCooldown);
        top.Controls.Add(Lbl("分钟"));
        top.Controls.Add(_chkSound);
        top.Controls.Add(_chkPopup);
        top.Controls.Add(_chkAuto);
        top.Controls.Add(_chkTrend);
        top.Controls.Add(_chkPullback);
        top.Controls.Add(_chkRsi);
        top.Controls.Add(_chkFunding);
        top.Controls.Add(_chkPattern);
        top.Controls.Add(Lbl("KlineWatch置信度≥"));
        top.Controls.Add(_numPatternConf);
        top.Controls.Add(_chkPatternOrder);
        top.Controls.Add(_chkScreener);
        top.Controls.Add(_chkQuant);
        top.Controls.Add(_chkOppsOrder);
        top.Controls.Add(_chkAi);
        top.Controls.Add(_chkAiOrder);
        top.Controls.Add(_chkHtf);
        top.Controls.Add(Lbl("代理"));
        top.Controls.Add(_txtProxy);
        top.Controls.Add(_btnStart);
        top.Controls.Add(_btnStop);
        top.Controls.Add(_btnClear);
        top.Controls.Add(_btnBacktest);

        // ---- 自动下单栏
        var trade = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true,
            BackColor = C_PANEL,
            Padding = new Padding(8, 4, 8, 4),
        };
        trade.Controls.Add(Lbl("自动下单"));
        trade.Controls.Add(_chkLive);
        trade.Controls.Add(Lbl("API Key"));
        trade.Controls.Add(_txtApiKey);
        trade.Controls.Add(Lbl("Secret"));
        trade.Controls.Add(_txtApiSecret);
        trade.Controls.Add(Lbl("杠杆"));
        trade.Controls.Add(_numLeverage);
        trade.Controls.Add(Lbl("倍"));
        trade.Controls.Add(Lbl("最大持仓"));
        trade.Controls.Add(_numMaxPositions);
        trade.Controls.Add(Lbl("个"));
        trade.Controls.Add(Lbl("当日亏损上限"));
        trade.Controls.Add(_numDailyLoss);
        trade.Controls.Add(Lbl("USDT(0=不限)"));
        trade.Controls.Add(_chkRememberKeys);
        trade.Controls.Add(_btnTest);
        trade.Controls.Add(Lbl("每单 = 交易所最小名义价值（市价）"));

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

        AddCol("时间", 108);
        AddCol("币种", 132);
        AddCol("方向", 56);
        AddCol("策略", 84);
        AddCol("入场", 96);
        AddCol("止损", 96);
        AddCol("目标", 96);
        AddCol("盈亏比", 70);
        AddCol("下单", 96);
        AddCol("盈亏", 120);
        var reason = new DataGridViewTextBoxColumn
        {
            HeaderText = "说明",
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        };
        _grid.Columns.Add(reason);

        _status = new Label
        {
            Dock = DockStyle.Top,
            Height = 22,
            ForeColor = C_DIM,
            Text = "就绪 · 点「▶ 开始盯盘」",
            TextAlign = ContentAlignment.MiddleLeft,
        };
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
        var bottom = new Panel { Dock = DockStyle.Fill, BackColor = C_BG, Padding = new Padding(6) };
        bottom.Controls.Add(_log);
        bottom.Controls.Add(_status);

        // ---- 持仓页（填了 API Key 后每轮刷新）
        _lblPosSummary = new Label
        {
            Dock = DockStyle.Top,
            Height = 24,
            ForeColor = C_DIM,
            Text = "持仓：填 API Key 后显示（每轮扫描刷新）",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _gridPos = new DataGridView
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
        AddPosCol("币种", 130);
        AddPosCol("方向", 50);
        AddPosCol("数量", 100);
        AddPosCol("开仓价", 100);
        AddPosCol("标记价", 100);
        AddPosCol("未实现盈亏", 110);
        AddPosCol("收益率", 80);
        AddPosCol("杠杆", 50);
        AddPosCol("强平价", 100);

        // ---- 形态明细页（合并自 KlineWatch：每轮扫描的最新形态命中 + 历史胜率）
        _lblPatternSummary = new Label
        {
            Dock = DockStyle.Top,
            Height = 24,
            ForeColor = C_DIM,
            Text = "KlineWatch永续：每轮自动显示（KlineWatch 形态引擎，数据=币安USDT永续）",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _gridPattern = new DataGridView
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
        AddPatternCol("币种", 105);
        AddPatternCol("周期", 45);
        AddPatternCol("最新价", 95);
        AddPatternCol("最近一根%", 92);
        AddPatternCol("预测", 55);
        AddPatternCol("置信度", 60);
        _gridPattern.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "近期形态",
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        });
        AddPatternCol("历史胜率", 75);
        AddPatternCol("样本", 55);
        AddPatternCol("来源", 85);

        // ---- KlineWatch 现货预测 / AI推荐 / ICT盯盘（都是只读展示页）
        _lblKwSpotSummary = new Label
        {
            Dock = DockStyle.Top, Height = 24, ForeColor = C_DIM,
            Text = "KlineWatch现货：每轮自动显示（KlineWatch 形态引擎，数据=Gate现货）",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _gridKwSpot = NewAuxGrid();
        AddKwPredictionCols(_gridKwSpot);

        _lblKwAiSummary = new Label
        {
            Dock = DockStyle.Top, Height = 24, ForeColor = C_DIM,
            Text = "KlineWatch AI推荐：多周期 15m/1h/4h 形态加权，每 5 分钟自动分析（数据=Gate现货）",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _gridKwAi = NewAuxGrid();
        AddAuxCol(_gridKwAi, "币种", 95);
        AddAuxCol(_gridKwAi, "推荐", 60);
        AddAuxCol(_gridKwAi, "置信度", 65);
        AddAuxCol(_gridKwAi, "评分", 70);
        AddAuxCol(_gridKwAi, "15m", 140);
        AddAuxCol(_gridKwAi, "1h", 140);
        AddAuxCol(_gridKwAi, "4h", 140);
        AddAuxCol(_gridKwAi, "理由", -1);
        AddAuxCol(_gridKwAi, "来源", 100);

        _lblKwIctSummary = new Label
        {
            Dock = DockStyle.Top, Height = 24, ForeColor = C_DIM,
            Text = "KlineWatch ICT：扫单→MSS→OTE · 默认篮子 BTCUSDT,ETHUSDT · 数据=币安现货",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _gridKwIct = NewAuxGrid();
        AddAuxCol(_gridKwIct, "币种", 95);
        AddAuxCol(_gridKwIct, "周期", 45);
        AddAuxCol(_gridKwIct, "状态", 70);
        AddAuxCol(_gridKwIct, "方向", 50);
        AddAuxCol(_gridKwIct, "入场/挂单", 95);
        AddAuxCol(_gridKwIct, "止损", 95);
        AddAuxCol(_gridKwIct, "目标", 95);
        AddAuxCol(_gridKwIct, "盈亏比", 60);
        AddAuxCol(_gridKwIct, "剩K", 50);
        AddAuxCol(_gridKwIct, "说明", -1);
        AddAuxCol(_gridKwIct, "来源", 95);

        // ---- 快捷选标页（手机端「交易机会」里的量价/指标筛选规则）
        _lblScreenSummary = new Label
        {
            Dock = DockStyle.Top,
            Height = 24,
            ForeColor = C_DIM,
            Text = "快捷选标：开始盯盘后每轮扫描显示",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _gridScreen = NewAuxGrid();
        AddAuxCol(_gridScreen, "快捷选标规则", 270);
        AddAuxCol(_gridScreen, "方向", 50);
        AddAuxCol(_gridScreen, "标的（24h 涨跌）", -1);
        AddAuxCol(_gridScreen, "说明", 290);

        // ---- 量化策略页（因子/组合优化，权重和为 1，余下为现金）
        _lblQuantSummary = new Label
        {
            Dock = DockStyle.Top,
            Height = 24,
            ForeColor = C_DIM,
            Text = "量化策略：开始盯盘后每轮扫描显示",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _gridQuant = NewAuxGrid();
        AddAuxCol(_gridQuant, "量化策略", 320);
        AddAuxCol(_gridQuant, "方向", 50);
        AddAuxCol(_gridQuant, "标的（权重%）", -1);
        AddAuxCol(_gridQuant, "说明", 290);

        // ---- 方法成绩单（模拟盘已平仓，按策略汇总胜率/平均R）
        _lblStatsSummary = new Label
        {
            Dock = DockStyle.Top,
            Height = 24,
            ForeColor = C_DIM,
            Text = "方法成绩单：只统计模拟盘已平仓且记录了策略的交易 · 至少每策略 30 笔再参考",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _gridStats = NewAuxGrid();
        AddAuxCol(_gridStats, "策略", 190);
        AddAuxCol(_gridStats, "已平", 55);
        AddAuxCol(_gridStats, "胜率", 70);
        AddAuxCol(_gridStats, "平均R", 80);
        AddAuxCol(_gridStats, "总R", 80);
        AddAuxCol(_gridStats, "盈亏因子", 80);
        AddAuxCol(_gridStats, "累计盈亏", 105);
        AddAuxCol(_gridStats, "持仓", 60);
        AddAuxCol(_gridStats, "说明", -1);

        // ---- AI综合（自适应集成：按已平模拟成绩动态调权重）
        _lblAiSummary = new Label
        {
            Dock = DockStyle.Top,
            Height = 24,
            ForeColor = C_DIM,
            Text = "AI综合：权重按已平模拟交易自动更新（需要每方法≥30笔再参考）",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _gridAi = NewAuxGrid();
        AddAuxCol(_gridAi, "方法", 150);
        AddAuxCol(_gridAi, "权重", 70);
        AddAuxCol(_gridAi, "最近模拟笔数", 90);
        AddAuxCol(_gridAi, "最近模拟均值R", 105);
        AddAuxCol(_gridAi, "先验均值R", 85);
        AddAuxCol(_gridAi, "收缩均值R", 85);
        AddAuxCol(_gridAi, "参与", 55);
        AddAuxCol(_gridAi, "说明", -1);

        _lblSignalSummary = new Label
        {
            Dock = DockStyle.Top,
            Height = 24,
            ForeColor = C_DIM,
            Text = "盈亏合计：—（每轮刷新；同一币种多个策略行只算一次）",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        var signalsPanel = new Panel { Dock = DockStyle.Fill, BackColor = C_BG };
        signalsPanel.Controls.Add(_grid);
        signalsPanel.Controls.Add(_lblSignalSummary);
        _signalsPanel = signalsPanel;

        _posPanel = new Panel { Dock = DockStyle.Fill, BackColor = C_BG, Visible = false };
        _posPanel.Controls.Add(_gridPos);
        _posPanel.Controls.Add(_lblPosSummary);

        _patternPanel = new Panel { Dock = DockStyle.Fill, BackColor = C_BG, Visible = false };
        _patternPanel.Controls.Add(_gridPattern);
        _patternPanel.Controls.Add(_lblPatternSummary);

        _kwSpotPanel = new Panel { Dock = DockStyle.Fill, BackColor = C_BG, Visible = false };
        _kwSpotPanel.Controls.Add(_gridKwSpot);
        _kwSpotPanel.Controls.Add(_lblKwSpotSummary);

        _kwAiPanel = new Panel { Dock = DockStyle.Fill, BackColor = C_BG, Visible = false };
        _kwAiPanel.Controls.Add(_gridKwAi);
        _kwAiPanel.Controls.Add(_lblKwAiSummary);

        _kwIctPanel = new Panel { Dock = DockStyle.Fill, BackColor = C_BG, Visible = false };
        _kwIctPanel.Controls.Add(_gridKwIct);
        _kwIctPanel.Controls.Add(_lblKwIctSummary);

        _screenPanel = new Panel { Dock = DockStyle.Fill, BackColor = C_BG, Visible = false };
        _screenPanel.Controls.Add(_gridScreen);
        _screenPanel.Controls.Add(_lblScreenSummary);

        _quantPanel = new Panel { Dock = DockStyle.Fill, BackColor = C_BG, Visible = false };
        _quantPanel.Controls.Add(_gridQuant);
        _quantPanel.Controls.Add(_lblQuantSummary);

        _statsPanel = new Panel { Dock = DockStyle.Fill, BackColor = C_BG, Visible = false };
        _statsPanel.Controls.Add(_gridStats);
        _statsPanel.Controls.Add(_lblStatsSummary);

        _aiPanel = new Panel { Dock = DockStyle.Fill, BackColor = C_BG, Visible = false };
        _aiPanel.Controls.Add(_gridAi);
        _aiPanel.Controls.Add(_lblAiSummary);

        var content = new Panel { Dock = DockStyle.Fill, BackColor = C_BG };
        content.Controls.Add(signalsPanel);
        content.Controls.Add(_posPanel);
        content.Controls.Add(_patternPanel);
        content.Controls.Add(_kwSpotPanel);
        content.Controls.Add(_kwAiPanel);
        content.Controls.Add(_kwIctPanel);
        content.Controls.Add(_screenPanel);
        content.Controls.Add(_quantPanel);
        content.Controls.Add(_statsPanel);
        content.Controls.Add(_aiPanel);

        _tabSignalsBtn = TabBtn("信号提醒", true);
        _tabPosBtn = TabBtn("当前持仓", false);
        _tabPatternBtn = TabBtn("KlineWatch永续", false);
        _tabPatternBtn.Width = 156;
        _tabKwSpotBtn = TabBtn("KlineWatch现货", false);
        _tabKwSpotBtn.Width = 156;
        _tabKwAiBtn = TabBtn("KlineWatch AI", false);
        _tabKwAiBtn.Width = 128;
        _tabKwIctBtn = TabBtn("KlineWatch ICT", false);
        _tabKwIctBtn.Width = 128;
        _tabScreenBtn = TabBtn("快捷选标", false);
        _tabQuantBtn = TabBtn("量化策略", false);
        _tabAiBtn = TabBtn("AI综合", false);
        _tabStatsBtn = TabBtn("方法成绩单", false);
        _tabSignalsBtn.Click += (_, _) => SelectTab(0);
        _tabPosBtn.Click += (_, _) => SelectTab(1);
        _tabPatternBtn.Click += (_, _) => SelectTab(2);
        _tabKwSpotBtn.Click += (_, _) => SelectTab(3);
        _tabKwAiBtn.Click += (_, _) => SelectTab(4);
        _tabKwIctBtn.Click += (_, _) => SelectTab(5);
        _tabScreenBtn.Click += (_, _) => SelectTab(6);
        _tabQuantBtn.Click += (_, _) => SelectTab(7);
        _tabAiBtn.Click += (_, _) => SelectTab(8);
        _tabStatsBtn.Click += (_, _) => SelectTab(9);

        var tabBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 30,
            BackColor = C_BG,
            Padding = new Padding(4, 3, 4, 0),
            WrapContents = false,
            Margin = new Padding(0),
        };
        tabBar.Controls.Add(_tabSignalsBtn);
        tabBar.Controls.Add(_tabPosBtn);
        tabBar.Controls.Add(_tabPatternBtn);
        tabBar.Controls.Add(_tabKwSpotBtn);
        tabBar.Controls.Add(_tabKwAiBtn);
        tabBar.Controls.Add(_tabKwIctBtn);
        tabBar.Controls.Add(_tabScreenBtn);
        tabBar.Controls.Add(_tabQuantBtn);
        tabBar.Controls.Add(_tabAiBtn);
        tabBar.Controls.Add(_tabStatsBtn);

        var contentWrap = new Panel { Dock = DockStyle.Fill, BackColor = C_BG };
        contentWrap.Controls.Add(content);
        contentWrap.Controls.Add(tabBar);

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
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 180));
        root.Controls.Add(top, 0, 0);
        root.Controls.Add(trade, 0, 1);
        root.Controls.Add(contentWrap, 0, 2);
        root.Controls.Add(bottom, 0, 3);
        Controls.Add(root);
    }

    private static Button TabBtn(string text, bool active) => new()
    {
        Text = text,
        AutoSize = false,
        Width = 104,
        Height = 24,
        FlatStyle = FlatStyle.Flat,
        BackColor = active ? C_PANEL : C_BG,
        ForeColor = active ? C_TXT : C_DIM,
        Margin = new Padding(0, 0, 2, 0),
        FlatAppearance = { BorderSize = 0 },
    };

    /// <summary>
    /// 0 = 信号提醒，1 = 持仓，2 = KlineWatch永续，3 = KlineWatch现货，
    /// 4 = KlineWatch AI，5 = KlineWatch ICT，6 = 快捷选标，7 = 量化策略，8 = AI综合，9 = 方法成绩单。
    /// </summary>
    private void SelectTab(int tab)
    {
        _signalsPanel.Visible = tab == 0;
        _posPanel.Visible = tab == 1;
        _patternPanel.Visible = tab == 2;
        _kwSpotPanel.Visible = tab == 3;
        _kwAiPanel.Visible = tab == 4;
        _kwIctPanel.Visible = tab == 5;
        _screenPanel.Visible = tab == 6;
        _quantPanel.Visible = tab == 7;
        _aiPanel.Visible = tab == 8;
        _statsPanel.Visible = tab == 9;

        var buttons = new[]
        {
            _tabSignalsBtn, _tabPosBtn, _tabPatternBtn, _tabKwSpotBtn, _tabKwAiBtn,
            _tabKwIctBtn, _tabScreenBtn, _tabQuantBtn, _tabAiBtn, _tabStatsBtn,
        };
        for (int i = 0; i < buttons.Length; i++)
        {
            bool active = i == tab;
            buttons[i].BackColor = active ? C_PANEL : C_BG;
            buttons[i].ForeColor = active ? C_TXT : C_DIM;
        }
    }

    private static DataGridView NewAuxGrid() => new()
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
        RowTemplate = { Height = 28 },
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

    private static void AddAuxCol(DataGridView grid, string header, int width)
    {
        var col = new DataGridViewTextBoxColumn
        {
            HeaderText = header,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        };
        if (width <= 0) col.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        else col.Width = width;
        grid.Columns.Add(col);
    }

    private void AddPatternCol(string header, int width)
    {
        _gridPattern.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = header,
            Width = width,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        });
    }

    private void AddPosCol(string header, int width)
    {
        _gridPos.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = header,
            Width = width,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        });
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

    private static NumericUpDown Num(decimal value, decimal min, decimal max, int width) => new()
    {
        Minimum = min, Maximum = max, Value = value, Width = width,
        BackColor = C_BG, ForeColor = C_TXT, BorderStyle = BorderStyle.FixedSingle,
        Margin = new Padding(2, 6, 2, 2),
    };

    private static ComboBox Combo(string[] items, int selected) => new ComboBox
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        BackColor = C_BG, ForeColor = C_TXT,
        FlatStyle = FlatStyle.Flat,
        Width = 78,
        Margin = new Padding(2, 6, 2, 2),
    }.Also(c =>
    {
        foreach (var it in items) c.Items.Add(it);
        c.SelectedIndex = selected;
    });

    private static CheckBox Chk(string text, bool value) => new ReadableCheckBox
    {
        Text = text, Checked = value, AutoSize = true,
        ForeColor = C_TXT, BackColor = C_PANEL,
        Margin = new Padding(8, 7, 2, 2),
    };

    private static Button Btn(string text, Color back, Color fore) => new()
    {
        Text = text,
        BackColor = back,
        ForeColor = fore,
        FlatStyle = FlatStyle.Flat,
        Height = 30,
        AutoSize = true,
        Margin = new Padding(6, 4, 2, 2),
        Padding = new Padding(8, 0, 8, 0),
        FlatAppearance = { BorderSize = 0 },
    };

    // ------------------------------------------------------------- lifecycle

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_chkAuto.Checked)
            BeginInvoke(new Action(StartScan));
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_reallyExit)
        {
            e.Cancel = true;
            SaveSettings();
            Hide();
            try
            {
                _notify.ShowBalloonTip(3000, "合约机会雷达",
                    "已最小化到托盘，仍在扫描。双击托盘图标恢复窗口。", ToolTipIcon.Info);
            }
            catch { }
            return;
        }

        _cts?.Cancel();
        SaveSettings();
        _notify.Visible = false;
        base.OnFormClosing(e);
    }

    private void ShowMain()
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(new Action(ShowMain));
            return;
        }
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
    }

    // ---------------------------------------------------------------- control

    private void StartScan()
    {
        if (_scanning) return;

        if (!_chkTrend.Checked && !_chkPullback.Checked && !_chkRsi.Checked && !_chkFunding.Checked
            && !_chkPattern.Checked && !_chkScreener.Checked && !_chkQuant.Checked)
        {
            MessageBox.Show(this, "至少勾选一个策略。", "没有策略", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        string apiKey = _txtApiKey.Text.Trim();
        string apiSecret = _txtApiSecret.Text.Trim();
        bool live = _chkLive.Checked;
        int leverage = (int)_numLeverage.Value;

        if (live)
        {
            if (apiKey.Length == 0 || apiSecret.Length == 0)
            {
                MessageBox.Show(this, "勾了「实盘自动下单」，请先填 API Key 和 Secret。",
                    "缺少密钥", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!_liveConfirmed)
            {
                var r = MessageBox.Show(this,
                    "将用你的 API Key 自动市价开仓：\n" +
                    "· 每单按交易所最小名义价值计算数量\n" +
                    $"· 杠杆 {leverage}x\n" +
                    "· 已持仓的币种跳过，同一币种每轮只下一单\n\n" +
                    "确定开启实盘自动下单？",
                    "确认实盘", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (r != DialogResult.Yes) return;
                _liveConfirmed = true;
            }
        }

        var cfg = new ScanConfig(
            (int)_numTop.Value,
            _cmbInterval.SelectedItem?.ToString() ?? "15m",
            _refreshSeconds[Math.Clamp(_cmbRefresh.SelectedIndex, 0, _refreshSeconds.Length - 1)],
            (int)_numCooldown.Value,
            new StrategyOptions
            {
                Trend = _chkTrend.Checked,
                Pullback = _chkPullback.Checked,
                Rsi = _chkRsi.Checked,
                Funding = _chkFunding.Checked,
                Pattern = _chkPattern.Checked,
                PatternMinConfidence = (int)_numPatternConf.Value,
            },
            _txtProxy.Text.Trim(),
            live,
            apiKey,
            apiSecret,
            leverage,
            _chkHtf.Checked,
            (int)_numMaxPositions.Value,
            _numDailyLoss.Value,
            _chkPatternOrder.Checked,
            _chkScreener.Checked,
            _chkQuant.Checked,
            _chkOppsOrder.Checked,
            _chkAi.Checked,
            _chkAiOrder.Checked);

        _cts = new CancellationTokenSource();
        _scanning = true;
        _btnStart.Enabled = false;
        _btnStop.Enabled = true;
        SetConfigEnabled(false);
        _status.Text = "正在启动…";
        Log($"开始盯盘：前 {cfg.Top} 名 · {cfg.Interval} · 每 {cfg.RefreshSec} 秒扫一次 · 冷却 {cfg.CooldownMin} 分钟");
        Log(live
            ? $"【实盘自动下单】已开启 · 杠杆 {leverage}x · 每单=交易所最小名义价值（市价）"
            : "【模拟盘】未勾实盘：自动模拟开仓/止损/止盈，记录模拟盈亏（不发真实订单）");
        if (cfg.Opts.Pattern)
            Log($"KlineWatch形态：置信度 ≥ {(int)cfg.Opts.PatternMinConfidence}% · {(cfg.PatternOrder ? "参与自动下单" : "仅提示，不下单")} · 数据=币安永续（与雷达同一份 K 线）");
        if (cfg.Screener || cfg.Quant)
            Log($"快捷选标{(cfg.Screener ? "开" : "关")} / 量化策略{(cfg.Quant ? "开" : "关")}：每轮各取前 5 条进信号提醒 · {(cfg.OppsOrder ? "参与自动下单" : "仅提示，不下单")}");
        if (cfg.Ai)
            Log($"AI综合：开 · 按已平模拟成绩学习方法权重 · 出信号门槛 ≥2 个方法且权重≥30% · {(cfg.AiOrder ? "参与自动下单" : "仅提示，不下单")}");
        Log("KlineWatch现货预测 / AI推荐 / ICT盯盘：只展示，不参与信号和下单 · 现货/AI=Gate现货 · ICT=币安现货（默认篮子 BTCUSDT,ETHUSDT）");
        _gridPattern.Rows.Clear();
        _lblPatternSummary.Text = "KlineWatch永续：等待本轮扫描…";
        _gridKwSpot.Rows.Clear();
        _lblKwSpotSummary.Text = "KlineWatch现货：等待本轮扫描…";
        _gridKwAi.Rows.Clear();
        _lblKwAiSummary.Text = "KlineWatch AI推荐：等待分析…";
        _gridKwIct.Rows.Clear();
        _lblKwIctSummary.Text = "KlineWatch ICT：等待本轮扫描…";
        _kwAiLastRefresh = DateTime.MinValue;
        _gridScreen.Rows.Clear();
        _gridQuant.Rows.Clear();
        _lblScreenSummary.Text = "快捷选标：等待本轮扫描…";
        _lblQuantSummary.Text = "量化策略：等待本轮扫描…";
        _lblSignalSummary.Text = "盈亏合计：等待本轮刷新…";
        _lblSignalSummary.ForeColor = C_DIM;
        _lastAiSignalCount = 0;
        UpdateAiUi();
        _tabPosBtn.Text = live ? "当前持仓" : "模拟持仓";
        if (!live) { try { UpdateSimUi(); } catch { } }

        var ct = _cts.Token;
        _ = Task.Run(() => ScanLoopAsync(cfg, ct));
    }

    private void StopScan()
    {
        if (!_scanning) return;
        _cts?.Cancel();
        _status.Text = "正在停止…";
    }

    private void SetConfigEnabled(bool on)
    {
        _numTop.Enabled = on;
        _cmbInterval.Enabled = on;
        _cmbRefresh.Enabled = on;
        _numCooldown.Enabled = on;
        _txtProxy.Enabled = on;
        _chkTrend.Enabled = on;
        _chkPullback.Enabled = on;
        _chkRsi.Enabled = on;
        _chkFunding.Enabled = on;
        _chkPattern.Enabled = on;
        _numPatternConf.Enabled = on;
        _chkPatternOrder.Enabled = on;
        _chkScreener.Enabled = on;
        _chkQuant.Enabled = on;
        _chkOppsOrder.Enabled = on;
        _chkAi.Enabled = on;
        _chkAiOrder.Enabled = on;
        _chkHtf.Enabled = on;
        _numMaxPositions.Enabled = on;
        _numDailyLoss.Enabled = on;
        _chkAuto.Enabled = on;
        _txtApiKey.Enabled = on;
        _txtApiSecret.Enabled = on;
        _chkLive.Enabled = on;
        _numLeverage.Enabled = on;
        _chkRememberKeys.Enabled = on;
        _btnTest.Enabled = on;
    }

    // ----------------------------------------------------------------- scan

    private async Task ScanLoopAsync(ScanConfig cfg, CancellationToken ct)
    {
        BinanceFapi? api = null;
        try
        {
            api = new BinanceFapi(cfg.Proxy, cfg.ApiKey, cfg.ApiSecret);

            if (cfg.Live)
            {
                try
                {
                    var (acc, accErr) = await api.GetAccountAsync(ct);
                    if (acc is null) Log($"⚠ 账户连接失败（Key 无效或权限不足）：{accErr}");
                    else
                        Log($"账户就绪：钱包 {acc.TotalWalletBalance:0.##} USDT · 可用 {acc.AvailableBalance:0.##} · " +
                            $"可交易 {acc.CanTrade} · 持仓 {acc.OpenPositions} 个");
                }
                catch (Exception ex) { Log($"⚠ 账户检查失败：{ex.Message}"); }
            }

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (_perps.Count == 0)
                    {
                        var ps = await api.GetPerpetualSymbolsAsync(ct);
                        if (ps.Count > 0)
                        {
                            foreach (var s in ps) _perps.Add(s);
                            Log($"已加载 {_perps.Count} 个 USDT 永续合约");
                        }
                    }

                    if (_perps.Count > 0) await ScanOnceAsync(api, cfg, ct);
                    else Log("获取永续合约列表为空，稍后重试");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Log($"本轮扫描失败：{ex.Message}"); }

                await Task.Delay(TimeSpan.FromSeconds(cfg.RefreshSec), ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log($"扫描错误：{ex.Message}");
        }
        finally
        {
            api?.Dispose();
            try
            {
                if (IsHandleCreated && !IsDisposed)
                    BeginInvoke(new Action(() =>
                    {
                        _scanning = false;
                        _btnStart.Enabled = true;
                        _btnStop.Enabled = false;
                        SetConfigEnabled(true);
                    }));
            }
            catch { }
        }
    }

    private async Task ScanOnceAsync(BinanceFapi api, ScanConfig cfg, CancellationToken ct)
    {
        var stats = await api.Get24hStatsAsync(ct);
        var fund = await api.GetFundingAsync(ct);

        var symbols = _perps.Where(s => stats.ContainsKey(s))
            .OrderByDescending(s => stats[s].QuoteVolume)
            .Take(cfg.Top)
            .ToList();
        if (symbols.Count == 0)
        {
            Log("没有可扫描的合约（接口返回异常）");
            return;
        }

        var signals = new List<ScanSignal>();
        var patterns = new Dictionary<string, PatternResult>(StringComparer.OrdinalIgnoreCase);
        var universe = new List<MarketSnapshot>();
        int failed = 0, scanned = 0, filtered = 0;
        using var sem = new SemaphoreSlim(4);
        var tasks = symbols.Select(async sym =>
        {
            await sem.WaitAsync(ct);
            try
            {
                var bars = await api.GetKlinesAsync(sym, cfg.Interval, 300, ct);
                // 币安返回的最后一根是还没收盘的当前 K 线，丢掉它，只看已收完的
                if (bars.Count >= 121) bars.RemoveAt(bars.Count - 1);
                if (bars.Count < 120) return;

                double fr = fund.TryGetValue(sym, out var f) ? f : 0;
                stats.TryGetValue(sym, out var ticker);
                lock (universe)
                    universe.Add(new MarketSnapshot
                    {
                        Symbol = sym,
                        Bars = bars,
                        QuoteVolume24h = ticker?.QuoteVolume ?? 0,
                        Change24hPct = ticker?.ChangePct ?? 0,
                        FundingRate = fr,
                    });
                var ss = Strategies.Evaluate(sym, bars, cfg.Opts, fr);
                // KlineWatch 预测页始终显示全量预测；是否成为策略信号仍由 cfg.Opts.Pattern 控制
                var kwPr = PatternEngine.Analyze(sym, cfg.Interval, bars);
                lock (patterns) patterns[sym] = kwPr;
                int removed = 0;

                // 4h 趋势过滤：只留和 4h 趋势（收盘 vs EMA50）同向的信号
                if (cfg.Htf && ss.Count > 0)
                {
                    var h4 = await api.GetKlinesAsync(sym, "4h", 200, ct);
                    if (h4.Count >= 2) h4.RemoveAt(h4.Count - 1);   // 未收盘的 4h 丢掉
                    if (h4.Count >= 60)
                    {
                        var hc = new double[h4.Count];
                        for (int k = 0; k < h4.Count; k++) hc[k] = h4[k].Close;
                        var ema50 = Indicators.Ema(hc, 50);
                        int bias = hc[^1] >= ema50[^1] ? 1 : -1;
                        int before = ss.Count;
                        ss = ss.Where(x => x.Direction == bias).ToList();
                        removed = before - ss.Count;
                    }
                }

                lock (signals)
                {
                    scanned++;
                    filtered += removed;
                    signals.AddRange(ss);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { Interlocked.Increment(ref failed); }
            finally { sem.Release(); }
        }).ToList();

        await Task.WhenAll(tasks);
        if (ct.IsCancellationRequested) return;

        // KlineWatch 独立版的固定 10 币：不在扫描前 N 名时也补算预测，只用于 KlineWatch预测页，
        // 不进信号表、不进快捷选标/量化/AI 的信号生成
        var kwMissing = KlineWatchSymbols
            .Where(s => _perps.Contains(s) && !patterns.ContainsKey(s))
            .ToList();
        if (kwMissing.Count > 0)
        {
            using var kwSem = new SemaphoreSlim(4);
            await Task.WhenAll(kwMissing.Select(async sym =>
            {
                await kwSem.WaitAsync(ct);
                try
                {
                    var kb = await api.GetKlinesAsync(sym, cfg.Interval, 300, ct);
                    if (kb.Count >= 121) kb.RemoveAt(kb.Count - 1);
                    if (kb.Count < 120) return;
                    var pr = PatternEngine.Analyze(sym, cfg.Interval, kb);
                    lock (patterns) patterns[sym] = pr;
                }
                catch (OperationCanceledException) { throw; }
                catch { }
                finally { kwSem.Release(); }
            }));
        }
        if (ct.IsCancellationRequested) return;

        // KlineWatch 其余预测：现货形态、AI推荐（多周期）、ICT。都是展示页，不参与信号/下单。
        var kwExtra = await FetchKlineWatchExtraAsync(cfg, ct);
        if (ct.IsCancellationRequested) return;

        // 快捷选标 + 量化策略：用同一轮已经下载好的 K 线做横截面筛选/组合；
        // 勾选后它们各取前 5 个候选，合成「快捷选标」「量化策略」信号，进入信号表/提醒/风控
        List<ScreenerResult> screenerResults;
        List<QuantResult> quantResults;
        var oppSignals = new List<ScanSignal>();
        try
        {
            var snapshots = universe.OrderByDescending(x => x.QuoteVolume24h).ToList();
            screenerResults = ScreenerEngine.Run(snapshots);
            quantResults = QuantEngine.Run(snapshots, cfg.Interval);
            if (cfg.Screener) oppSignals.AddRange(ScreenerEngine.ToSignals(screenerResults, snapshots));
            if (cfg.Quant) oppSignals.AddRange(QuantEngine.ToSignals(quantResults, snapshots));
        }
        catch (Exception ex)
        {
            screenerResults = new List<ScreenerResult>();
            quantResults = new List<QuantResult>();
            oppSignals.Clear();
            Log($"快捷选标/量化策略计算失败：{ex.Message}");
        }
        if (oppSignals.Count > 0)
            lock (signals) signals.AddRange(oppSignals);

        // AI 综合：用已平模拟成绩算出的方法权重，对当前勾选方法的信号做加权投票
        List<SimClose> closedSnapshot;
        lock (_lock) closedSnapshot = _simClosed.ToList();
        var activeMethods = ActiveMethodNames(cfg);
        var aiWeights = AiEngine.ComputeWeights(closedSnapshot, activeMethods);
        var aiSignals = new List<ScanSignal>();
        if (cfg.Ai)
            aiSignals = AiEngine.BuildSignals(signals, aiWeights);
        if (aiSignals.Count > 0)
            lock (signals) signals.AddRange(aiSignals);

        var info = $"扫描 {scanned}/{symbols.Count} 个 · 信号 {signals.Count} 个 · 失败 {failed}" +
                   (cfg.Htf ? $" · 4h过滤 {filtered}" : "") +
                   $" · 选标 {screenerResults.Count} 条 · 量化 {quantResults.Count} 个 · AI {aiSignals.Count} 个";
        if (IsHandleCreated && !IsDisposed)
            BeginInvoke(new Action(() =>
            {
                UpdatePatternDetail(patterns);
                UpdateKwSpot(kwExtra.SpotPatterns);
                if (kwExtra.AiPicks is not null) UpdateKwAi(kwExtra.AiPicks);
                UpdateKwIct(kwExtra.IctSignals, cfg.Interval);
                UpdateOpportunities(screenerResults, quantResults);
                UpdateAiUi(aiWeights, aiSignals.Count);
                HandleSignals(signals, cfg, info);
            }));

        if (!cfg.Live)
        {
            // 模拟盘：用公开行情更新模拟持仓的浮动盈亏，触及止损/目标时自动平仓
            await UpdateSimAsync(api, ct);
        }
        // 刷新持仓与浮盈（实盘 + 填了 Key 才读得到）
        else if (!string.IsNullOrWhiteSpace(cfg.ApiKey) && !string.IsNullOrWhiteSpace(cfg.ApiSecret))
        {
            try
            {
                var (pos, perr) = await api.GetPositionsAsync(ct);
                if (pos is not null)
                {
                    if (IsHandleCreated && !IsDisposed)
                        BeginInvoke(new Action(() => UpdatePositions(pos)));

                    // 之前没挂上（或还没挂）的止损/止盈，按 protection.json 补挂
                    await EnsureProtectionAsync(api, pos, ct);
                }
                else if (IsHandleCreated && !IsDisposed)
                {
                    BeginInvoke(new Action(() => _lblPosSummary.Text = "读取持仓失败：" + perr));
                }
            }
            catch (Exception ex)
            {
                if (IsHandleCreated && !IsDisposed)
                    BeginInvoke(new Action(() => _lblPosSummary.Text = "读取持仓异常：" + ex.Message));
            }
        }
    }

    // ----------------------------------------------------- KlineWatch spot/AI/ICT

    /// <summary>
    /// KlineWatch 独立版里的现货形态预测、AI推荐（15m/1h/4h）、ICT盯盘。
    /// 这里只取数/计算并返回给 UI；不产生 ScanSignal，不参与信号表/AI综合/下单。
    /// </summary>
    private async Task<(
        Dictionary<string, PatternResult> SpotPatterns,
        List<KwIctSignal> IctSignals,
        List<KwAiPick>? AiPicks)> FetchKlineWatchExtraAsync(ScanConfig cfg, CancellationToken ct)
    {
        var spotPatterns = new Dictionary<string, PatternResult>(StringComparer.OrdinalIgnoreCase);
        var ictSignals = new List<KwIctSignal>();
        List<KwAiPick>? aiPicks = null;
        // KlineWatch 的形态预测和 AI推荐用 Gate 现货；ICT 用币安现货（和独立版一致）
        using var gate = new GateSpot(cfg.Proxy);
        using var binanceSpot = new BinanceSpot(cfg.Proxy);

        bool aiDue = DateTime.Now - _kwAiLastRefresh >= TimeSpan.FromMinutes(5);
        Task<List<KwAiPick>>? aiTask = aiDue
            ? KlineWatchAi.AnalyzeAsync(gate, KlineWatchSymbols, ct)
            : null;

        // 现货形态：KlineWatch 固定 10 币，当前周期，300 根已收线
        using var sem = new SemaphoreSlim(4);
        var patternTasks = KlineWatchSymbols.Select(async sym =>
        {
            await sem.WaitAsync(ct);
            try
            {
                var bars = await gate.GetClosedKlinesAsync(sym, cfg.Interval, 300, ct);
                if (bars is null || bars.Count < 120) return;
                var pr = PatternEngine.Analyze(sym, cfg.Interval, bars);
                lock (spotPatterns) spotPatterns[sym] = pr;
            }
            catch (OperationCanceledException) { throw; }
            catch { }
            finally { sem.Release(); }
        }).ToList();

        // ICT：KlineWatch 独立版的默认篮子；含当前 K 线的 1500 根窗口
        var ictTasks = KlineWatchIct.Basket.Select(async sym =>
        {
            try
            {
                var sig = await KlineWatchIct.AnalyzeAsync(binanceSpot, sym, cfg.Interval, ct);
                return sig ?? new KwIctSignal
                {
                    Symbol = sym, Interval = cfg.Interval, State = "数据不足",
                    Detail = "K 线不足 120 根，暂不判断",
                };
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                return new KwIctSignal
                {
                    Symbol = sym, Interval = cfg.Interval, State = "数据失败",
                    Detail = ex.Message,
                };
            }
        }).ToList();

        await Task.WhenAll(patternTasks.Cast<Task>().Concat(ictTasks));
        ictSignals.AddRange(await Task.WhenAll(ictTasks));

        if (aiTask is not null)
        {
            try { aiPicks = await aiTask; }
            catch (OperationCanceledException) { throw; }
            catch { aiPicks = new List<KwAiPick>(); }
            _kwAiLastRefresh = DateTime.Now;
        }

        return (spotPatterns, ictSignals, aiPicks);
    }

    // ----------------------------------------------------------- positions

    /// <summary>刷新「当前持仓」页签 + 信号表的「盈亏」列（UI 线程调用）。</summary>
    private void UpdatePositions(List<PositionInfo> positions)
    {
        if (IsDisposed) return;

        _gridPos.Rows.Clear();
        decimal total = 0m;

        foreach (var p in positions.OrderByDescending(x => x.UnrealizedProfit))
        {
            total += p.UnrealizedProfit;
            double pct = p.Notional > 0m ? (double)(p.UnrealizedProfit / p.Notional * 100m) : 0;

            int idx = _gridPos.Rows.Add(
                p.Symbol,
                p.IsLong ? "多" : "空",
                Math.Abs(p.PositionAmt).ToString("0.########"),
                P((double)p.EntryPrice),
                P((double)p.MarkPrice),
                $"{p.UnrealizedProfit:+0.##;-0.##;0}",
                $"{pct:+0.00;-0.00;0}%",
                p.Leverage.ToString(),
                P((double)p.LiquidationPrice));

            var row = _gridPos.Rows[idx];
            var pnlColor = p.UnrealizedProfit >= 0 ? C_GREEN : C_RED;
            row.Cells[1].Style.ForeColor = p.IsLong ? C_GREEN : C_RED;
            row.Cells[5].Style.ForeColor = pnlColor;
            row.Cells[6].Style.ForeColor = pnlColor;
        }

        _lblPosSummary.Text = positions.Count == 0
            ? "当前没有持仓（有 Key 时每轮刷新）"
            : $"持仓 {positions.Count} 个 · 合计未实现盈亏 {total:+0.00;-0.00;0} USDT";

        // 信号表「盈亏」列：按币种汇总该币当前持仓的浮盈
        var bySym = new Dictionary<string, (decimal Pnl, decimal Notional)>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in positions)
        {
            var old = bySym.TryGetValue(p.Symbol, out var v) ? v : (0m, 0m);
            bySym[p.Symbol] = (old.Item1 + p.UnrealizedProfit, old.Item2 + p.Notional);
        }

        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.Tag is not ScanSignal s) continue;
            if (bySym.TryGetValue(s.Symbol, out var v) && v.Notional > 0m)
            {
                double pct = (double)(v.Pnl / v.Notional * 100m);
                row.Cells[9].Value = $"{v.Pnl:+0.00;-0.00;0} ({pct:+0.0;-0.0;0}%)";
                row.Cells[9].Style.ForeColor = v.Pnl >= 0 ? C_GREEN : C_RED;
            }
            else
            {
                row.Cells[9].Value = "—";
                row.Cells[9].Style.ForeColor = C_DIM;
            }
        }

        // 信号表顶部的「盈亏」合计：按币种去重，避免同一持仓的多个策略行重复相加
        int heldSymbols = bySym.Count(x => x.Value.Notional > 0m);
        _lblSignalSummary.Text = heldSymbols == 0
            ? "盈亏合计：0.00 USDT（当前无持仓）"
            : $"盈亏合计（实盘浮动）：{total:+0.00;-0.00;0} USDT · {heldSymbols} 个持仓币种（同一币种多个策略行只算一次）";
        _lblSignalSummary.ForeColor = heldSymbols == 0 ? C_DIM : total >= 0 ? C_GREEN : C_RED;
    }

    private static void AddKwPredictionCols(DataGridView grid)
    {
        AddAuxCol(grid, "币种", 105);
        AddAuxCol(grid, "周期", 45);
        AddAuxCol(grid, "最新价", 95);
        AddAuxCol(grid, "最近一根%", 92);
        AddAuxCol(grid, "预测", 55);
        AddAuxCol(grid, "置信度", 60);
        AddAuxCol(grid, "近期形态", -1);
        AddAuxCol(grid, "历史胜率", 75);
        AddAuxCol(grid, "样本", 55);
        AddAuxCol(grid, "来源", 95);
    }

    /// <summary>KlineWatch永续预测页：所有币的最新预测（扫描前 N + KlineWatch 固定 10 币）逐行显示（UI 线程调用）。</summary>
    private void UpdatePatternDetail(Dictionary<string, PatternResult> patterns)
    {
        if (IsDisposed) return;
        _lastPatterns.Clear();
        foreach (var kv in patterns) _lastPatterns[kv.Key] = kv.Value;
        FillKwPredictionGrid(_gridPattern, _lblPatternSummary, patterns,
            "KlineWatch永续", "（扫描池+KlineWatch固定10币）", "KlineWatch", "币安USDT永续", "");
    }

    /// <summary>KlineWatch现货预测页：固定 10 币的现货形态预测（UI 线程调用）。</summary>
    private void UpdateKwSpot(Dictionary<string, PatternResult> patterns)
    {
        if (IsDisposed) return;
        FillKwPredictionGrid(_gridKwSpot, _lblKwSpotSummary, patterns,
            "KlineWatch现货", "（KlineWatch固定10币）", "KlineWatch现货", "Gate现货", "仅展示，不参与信号/下单 · ");
    }

    private void FillKwPredictionGrid(DataGridView grid, Label summary, Dictionary<string, PatternResult> patterns,
        string title, string scope, string sourceLabel, string dataLabel, string extraNote)
    {
        grid.Rows.Clear();
        int bull = 0, bear = 0, neutral = 0, strongBull = 0, strongBear = 0, withHits = 0;
        foreach (var pr in patterns.Values
                     .OrderByDescending(p => p.Direction != 0)
                     .ThenByDescending(p => p.Confidence)
                     .ThenBy(p => p.Symbol, StringComparer.Ordinal))
        {
            if (pr.Direction > 0) bull++;
            else if (pr.Direction < 0) bear++;
            else neutral++;
            if (pr.Direction > 0 && pr.Confidence >= 50) strongBull++;
            if (pr.Direction < 0 && pr.Confidence >= 50) strongBear++;
            if (pr.Latest.Count > 0) withHits++;

            string dirText = pr.Direction > 0 ? "看涨" : pr.Direction < 0 ? "看跌" : "中性";
            string names = pr.Latest.Count > 0
                ? string.Join("、", pr.Latest.Take(4).Select(h => h.Name))
                : "—";
            if (pr.Latest.Count > 4) names += " 等";

            double wrSum = 0;
            int samples = 0;
            if (pr.Direction != 0)
            {
                foreach (var h in pr.Latest)
                {
                    if (h.Count <= 0 || h.Dir != pr.Direction) continue;
                    wrSum += h.WinRate * h.Count;
                    samples += h.Count;
                }
            }

            int idx = grid.Rows.Add(
                pr.Symbol,
                pr.Interval,
                P(pr.Price),
                $"{pr.ChangePct:+0.00;-0.00;0.00}%",
                dirText,
                pr.Direction == 0 ? "—" : pr.Confidence + "%",
                names,
                samples > 0 ? (wrSum / samples * 100).ToString("0") + "%" : "—",
                samples > 0 ? samples.ToString() : "—",
                sourceLabel);
            var row = grid.Rows[idx];
            row.Cells[4].Style.ForeColor = pr.Direction > 0 ? C_GREEN : pr.Direction < 0 ? C_RED : C_DIM;
            row.Cells[4].ToolTipText = pr.Reason;
            row.Cells[6].ToolTipText = pr.Latest.Count == 0
                ? "最新K线上没有识别到形态"
                : string.Join("\n", pr.Latest.Select(h =>
                    $"{h.Name}（{(h.Dir > 0 ? "看涨" : "看跌")}）· 历史胜率 {(h.Count > 0 ? h.WinRate * 100 : 0):0}% / {h.Count} 笔样本 · {h.Desc}"));
        }

        summary.Text = patterns.Count == 0
            ? $"{title}：等待本轮扫描…"
            : $"{title}：{patterns.Count} 个币{scope} · 看涨 {bull} / 看跌 {bear} / 中性 {neutral} · " +
              $"看涨≥50% {strongBull} / 看跌≥50% {strongBear} · {withHits} 个有命中形态 · 引擎=KlineWatch · 数据={dataLabel} · {extraNote}每轮自动刷新 · {DateTime.Now:HH:mm:ss}";
    }

    private void UpdateKwAi(List<KwAiPick> picks)
    {
        if (IsDisposed) return;
        _gridKwAi.Rows.Clear();
        foreach (var p in picks)
        {
            string rec = p.Dir > 0 ? "做多" : p.Dir < 0 ? "做空" : "观望";
            int idx = _gridKwAi.Rows.Add(
                p.Symbol,
                rec,
                $"{p.Confidence}%",
                $"{p.Score:+0.00;-0.00;0.00}",
                p.Tf15,
                p.Tf1h,
                p.Tf4h,
                p.Reason,
                "KlineWatch AI");
            var row = _gridKwAi.Rows[idx];
            row.Cells[1].Style.ForeColor = p.Dir > 0 ? C_GREEN : p.Dir < 0 ? C_RED : C_DIM;
            row.Cells[7].ToolTipText = p.Reason;
        }

        int longs = picks.Count(p => p.Dir > 0);
        int shorts = picks.Count(p => p.Dir < 0);
        int waits = picks.Count(p => p.Dir == 0);
        _lblKwAiSummary.Text = picks.Count == 0
            ? "KlineWatch AI推荐：本轮没有拿到 Gate 现货数据或正在分析…"
            : $"KlineWatch AI推荐：做多 {longs} / 做空 {shorts} / 观望 {waits} · 权重 15m/1h/4h=0.30/0.35/0.35 · |分数|≥0.08 才给方向 · 数据=Gate现货 · 仅展示，不参与信号/下单 · 每5分钟自动分析 · 上次 {_kwAiLastRefresh:HH:mm:ss}";
    }

    private void UpdateKwIct(List<KwIctSignal> signals, string interval)
    {
        if (IsDisposed) return;
        _gridKwIct.Rows.Clear();
        foreach (var s in signals)
        {
            string why = s.Detail;
            if (!string.IsNullOrWhiteSpace(s.Reason)) why += " · " + s.Reason;
            if (!string.IsNullOrWhiteSpace(s.Tags)) why += " · " + s.Tags;
            string entry = s.Entry > 0 ? KlineWatchIct.F(s.Entry) : "—";
            string stop = s.Stop > 0 ? KlineWatchIct.F(s.Stop) : "—";
            string target = s.Target > 0 ? KlineWatchIct.F(s.Target) : "—";
            int idx = _gridKwIct.Rows.Add(
                s.Symbol,
                s.Interval,
                s.State,
                s.DirectionText,
                entry,
                stop,
                target,
                s.Rr > 0 ? s.Rr.ToString("0.0") : "—",
                s.ExpiresInBars > 0 ? s.ExpiresInBars.ToString() : "—",
                why,
                "KlineWatch ICT");
            var row = _gridKwIct.Rows[idx];
            row.Cells[2].Style.ForeColor = s.State switch
            {
                "挂单" => C_YELLOW,
                "持仓" => s.Direction > 0 ? C_GREEN : C_RED,
                "数据失败" or "数据不足" => C_RED,
                _ => C_DIM,
            };
            if (s.Direction != 0)
                row.Cells[3].Style.ForeColor = s.Direction > 0 ? C_GREEN : C_RED;
        }

        int pending = signals.Count(x => x.State == "挂单");
        int open = signals.Count(x => x.State == "持仓");
        int failed = signals.Count(x => x.State == "数据失败" || x.State == "数据不足");
        _lblKwIctSummary.Text = signals.Count == 0
            ? "KlineWatch ICT：等待本轮扫描 / 拿不到币安现货数据…"
            : $"KlineWatch ICT：默认篮子 BTCUSDT,ETHUSDT · 挂单 {pending} / 持仓 {open} / 无信号 {signals.Count - pending - open - failed} / 数据问题 {failed} · 扫单→MSS→OTE · 数据=币安现货 {interval} · 仅展示，不参与信号/下单 · 每轮自动刷新 · {DateTime.Now:HH:mm:ss}";
    }

    /// <summary>刷新「快捷选标」「量化策略」两个只读页（UI 线程调用）。</summary>
    private void UpdateOpportunities(List<ScreenerResult> screeners, List<QuantResult> quants)
    {
        if (IsDisposed) return;

        _gridScreen.Rows.Clear();
        int totalHits = 0;
        foreach (var r in screeners)
        {
            totalHits += r.Matches.Count;
            string full = string.Join(" · ", r.Matches.Select(m => $"{ShortSymbol(m.Symbol)} {m.ChangePct:+0.00;-0.00;0}%"));
            string shown = string.Join(" · ", r.Matches.Take(6).Select(m => $"{ShortSymbol(m.Symbol)} {m.ChangePct:+0.00;-0.00;0}%"));
            if (r.Matches.Count > 6) shown += $" …等 {r.Matches.Count} 个";

            int idx = _gridScreen.Rows.Add(r.Name, r.DirectionText, shown, r.Desc);
            var row = _gridScreen.Rows[idx];
            row.Cells[1].Style.ForeColor = r.Direction > 0 ? C_GREEN : r.Direction < 0 ? C_RED : C_DIM;
            row.Cells[2].ToolTipText = full;
            row.Cells[3].ToolTipText = r.Desc;
        }
        _lblScreenSummary.Text = screeners.Count == 0
            ? $"快捷选标：本轮没有规则命中 · {DateTime.Now:HH:mm:ss}"
            : $"快捷选标：{screeners.Count} 条规则命中 · {totalHits} 个标的 · {(_chkScreener.Checked ? "前5条已进信号提醒" : "未进信号提醒")} · {DateTime.Now:HH:mm:ss}";

        _gridQuant.Rows.Clear();
        foreach (var q in quants)
        {
            string full = string.Join(" · ", q.Holdings.Select(h =>
                $"{ShortSymbol(h.Symbol)} {h.Weight * 100:0.0}%（24h {h.Change24hPct:+0.00;-0.00;0}%）"));
            string shown = string.Join(" · ", q.Holdings.Take(6).Select(h => $"{ShortSymbol(h.Symbol)} {h.Weight * 100:0.0}%"));
            if (q.Holdings.Count > 6) shown += $" …等 {q.Holdings.Count} 个";

            string desc = q.Desc;
            if (q.GrossExposure < 0.999) desc += $" · 合计仓位 {q.GrossExposure * 100:0}%";
            int idx = _gridQuant.Rows.Add(q.Name, q.DirectionText, shown, desc);
            var row = _gridQuant.Rows[idx];
            row.Cells[1].Style.ForeColor = C_GREEN;
            row.Cells[2].ToolTipText = full;
            row.Cells[3].ToolTipText = desc;
        }
        _lblQuantSummary.Text = quants.Count == 0
            ? $"量化策略：本轮没有组合结果 · {DateTime.Now:HH:mm:ss}"
            : $"量化策略：{quants.Count} 个组合 · 权重为占总资产比例（不满 100% 为现金）· {(_chkQuant.Checked ? "前5个标的已进信号提醒" : "未进信号提醒")} · {DateTime.Now:HH:mm:ss}";
    }

    private static string ShortSymbol(string s)
        => s.EndsWith("USDT", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s;

    // ------------------------------------------------------------- backtest

    private void OpenBacktest()
    {
        var opts = new StrategyOptions
        {
            Trend = _chkTrend.Checked,
            Pullback = _chkPullback.Checked,
            Rsi = _chkRsi.Checked,
            Funding = _chkFunding.Checked,
            Pattern = _chkPattern.Checked,
            PatternMinConfidence = (int)_numPatternConf.Value,
        };

        var form = new BacktestForm(
            (int)_numTop.Value,
            _cmbInterval.SelectedItem?.ToString() ?? "15m",
            _txtProxy.Text.Trim(),
            opts,
            (int)_numCooldown.Value,
            _chkHtf.Checked,
            (int)_numMaxPositions.Value);
        form.Show(this);
    }

    // --------------------------------------------------------------- signals

    private void HandleSignals(List<ScanSignal> all, ScanConfig cfg, string scanInfo)
    {
        if (IsDisposed) return;

        var fresh = new List<ScanSignal>();
        foreach (var s in all.OrderBy(x => StrategyRank(x.Strategy)).ThenBy(x => x.Symbol))
        {
            var key = $"{s.Symbol}|{s.Strategy}|{s.Direction}";
            bool skip;
            lock (_lock)
            {
                skip = _lastAlert.TryGetValue(key, out var t)
                       && (DateTime.Now - t).TotalMinutes < cfg.CooldownMin;
                if (!skip) _lastAlert[key] = DateTime.Now;
            }
            if (!skip) fresh.Add(s);
        }

        foreach (var s in fresh) AddRow(s);
        _alertCount += fresh.Count;

        if (fresh.Count == 0)
        {
            _status.Text = $"{DateTime.Now:HH:mm:ss} · {scanInfo} · 无新信号 · 累计 {_alertCount}";
            return;
        }

        _status.Text = $"{DateTime.Now:HH:mm:ss} · {scanInfo} · 新提示 {fresh.Count} · 累计 {_alertCount}";

        foreach (var s in fresh)
            Log($"🔔 {s.DirectionText} {s.Symbol} · {StrategyLabel(s.Strategy)} · 入场 {P(s.Entry)} 止损 {P(s.Stop)} 目标 {P(s.Target)} · RR {s.Rr:0.0} · {s.Reason}");

        try { if (_chkSound.Checked) SystemSounds.Exclamation.Play(); } catch { }
        if (_chkPopup.Checked) ShowMain();

        try
        {
            if (fresh.Count <= 3)
            {
                foreach (var s in fresh)
                    _notify.ShowBalloonTip(6000,
                        $"合约 · {s.DirectionText} {s.Symbol}",
                        Cut($"策略：{StrategyLabel(s.Strategy)}\n入场 {P(s.Entry)} · 止损 {P(s.Stop)} · 目标 {P(s.Target)}\n盈亏比 {s.Rr:0.0} · {s.Reason}", 240),
                        ToolTipIcon.Info);
            }
            else
            {
                var lines = fresh.Take(4).Select(s => $"{s.DirectionText} {s.Symbol}（{StrategyLabel(s.Strategy)}）");
                _notify.ShowBalloonTip(6000,
                    $"合约机会 · {fresh.Count} 个新信号",
                    Cut(string.Join("\n", lines) + (fresh.Count > 4 ? $"\n…还有 {fresh.Count - 4} 个" : ""), 240),
                    ToolTipIcon.Info);
            }
        }
        catch { }

        // 自动下单：同一币种本轮只处理一次（多个策略同时出信号时取排在前面的）
        StartOrders(fresh, cfg);
    }

    // ----------------------------------------------------------- auto trading

    private void StartOrders(List<ScanSignal> fresh, ScanConfig cfg)
    {
        // 同一币种只处理一条，并且按优先级顺序「串行」下单：
        // 这样后一单能读到前一单成交后的持仓数，最大持仓数限制才准确。
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<ScanSignal>();
        foreach (var s in fresh)
        {
            // 形态默认只提示不下单（勾「形态参与下单」才进入下单队列）
            // 快捷选标 / 量化策略 也一样（勾「选标/量化参与下单」才下单）
            bool alertOnly = (s.Strategy == "K线形态" && !cfg.PatternOrder)
                             || ((s.Strategy == "快捷选标" || s.Strategy == "量化策略") && !cfg.OppsOrder)
                             || (s.Strategy == "AI综合" && !cfg.AiOrder);
            if (alertOnly)
            {
                UpdateOrderCell(s, "仅提示", C_DIM);
                continue;
            }

            // 同一币种本轮只处理优先级最高的一条，其余在表里标清楚原因
            if (!seen.Add(s.Symbol))
            {
                UpdateOrderCell(s, "同轮仅1单", C_DIM);
                continue;
            }
            list.Add(s);
        }
        if (list.Count == 0) return;

        _ = Task.Run(async () =>
        {
            foreach (var s in list)
            {
                try { await ExecuteOrderAsync(s, cfg); }
                catch (Exception ex) { Log($"❌ 下单异常 {s.Symbol}：{ex.Message}"); }
            }
        });
    }

    private async Task ExecuteOrderAsync(ScanSignal s, ScanConfig cfg)
    {
        try
        {
            using var api = new BinanceFapi(cfg.Proxy, cfg.ApiKey, cfg.ApiSecret);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var ct = cts.Token;

            var filters = await api.GetSymbolFiltersAsync(ct);
            if (!filters.TryGetValue(s.Symbol, out var f))
            {
                Log($"{s.Symbol} 取不到下单规则，跳过");
                UpdateOrderCell(s, "无规则", C_RED);
                return;
            }

            decimal price = await api.GetTickerPriceAsync(s.Symbol, ct);
            if (price <= 0) price = (decimal)s.Entry;
            decimal qty = OrderSizing.MinQty(f, price);
            if (qty <= 0)
            {
                UpdateOrderCell(s, "数量 0", C_RED);
                return;
            }
            decimal notional = qty * price;

            if (!cfg.Live)
            {
                string skip = "", skipLabel = "跳过";
                lock (_lock)
                {
                    var exist = _simOpen.FirstOrDefault(x => x.Symbol.Equals(s.Symbol, StringComparison.OrdinalIgnoreCase));
                    if (exist is not null)
                    {
                        skip = $"⏭ [模拟] {s.Symbol} 已有模拟持仓 {exist.Qty:0.########}，跳过";
                        skipLabel = "已持仓";
                    }
                    else if (cfg.MaxPositions > 0 && _simOpen.Count >= cfg.MaxPositions)
                    {
                        skip = $"⏹ [模拟] 已有 {_simOpen.Count} 个模拟持仓，达到最大持仓数 {cfg.MaxPositions}，跳过 {s.Symbol}";
                        skipLabel = "持仓已满";
                    }
                    else if (cfg.DailyLossLimit > 0m && SimTodayRealized() <= -cfg.DailyLossLimit)
                    {
                        skip = $"⛔ [模拟] 今日已实现 {SimTodayRealized():+0.00;-0.00;0.00} USDT，触及亏损上限 -{cfg.DailyLossLimit:0.##}，暂停开新仓（{s.Symbol}）";
                        skipLabel = "当日限额";
                    }
                    else
                    {
                        _simOpen.Add(new SimPosition
                        {
                            Symbol = s.Symbol,
                            Direction = s.Direction,
                            Entry = price,
                            Stop = (decimal)s.Stop,
                            Target = (decimal)s.Target,
                            Qty = qty,
                            Notional = notional,
                            Strategy = s.Strategy,
                            OpenedAt = DateTime.Now,
                        });
                    }
                }

                if (skip.Length > 0)
                {
                    Log(skip);
                    UpdateOrderCell(s, skipLabel, C_YELLOW);
                    return;
                }

                SaveSim();
                Log($"[模拟] 开{(s.Direction > 0 ? "多" : "空")} {s.Symbol} @ {P((double)price)} · 数量 {qty:0.########} · 名义 {notional:0.##} USDT · 止损 {P((double)s.Stop)} · 目标 {P((double)s.Target)}");
                UpdateOrderCell(s, "模拟开仓", C_GREEN);

                try { UpdateSimUi(await api.GetAllPricesAsync(ct)); }
                catch { UpdateSimUi(); }
                return;
            }

            // 持仓检查：已有该币持仓跳过；达到最大持仓数跳过；当日亏损到上限跳过
            var (positions, posErr) = await api.GetPositionsAsync(ct);
            if (positions is not null)
            {
                var mine = positions.FirstOrDefault(x => x.Symbol.Equals(s.Symbol, StringComparison.OrdinalIgnoreCase));
                if (mine is not null && Math.Abs(mine.PositionAmt) > 0)
                {
                    Log($"⏭ {s.Symbol} 已有持仓 {Math.Abs(mine.PositionAmt):0.########}，跳过下单");
                    UpdateOrderCell(s, "已持仓", C_YELLOW);
                    return;
                }

                if (cfg.MaxPositions > 0 && positions.Count >= cfg.MaxPositions)
                {
                    Log($"⏹ 已有 {positions.Count} 个持仓，达到最大持仓数 {cfg.MaxPositions}，跳过 {s.Symbol}");
                    UpdateOrderCell(s, "持仓已满", C_YELLOW);
                    return;
                }

                if (cfg.DailyLossLimit > 0m)
                {
                    decimal todayPnl = await TodayPnlAsync(api, positions, ct);
                    if (todayPnl <= -cfg.DailyLossLimit)
                    {
                        Log($"⛔ 当日盈亏 {todayPnl:+0.00;-0.00;0.00} USDT，触及亏损上限 -{cfg.DailyLossLimit:0.##}，暂停开新仓（{s.Symbol}）");
                        UpdateOrderCell(s, "当日限额", C_YELLOW);
                        return;
                    }
                }
            }
            else
            {
                Log($"⚠ 读取持仓失败（继续检查）：{posErr}");
            }

            var lev = await api.SetLeverageAsync(s.Symbol, cfg.Leverage, ct);
            if (!lev.Ok) Log($"  设置杠杆 {cfg.Leverage}x 失败（继续下单）：{lev.Error}");

            string side = s.Direction > 0 ? "BUY" : "SELL";
            bool hedge = await api.IsHedgeModeAsync(ct);
            var (ok, body, err) = await api.PlaceMarketOrderAsync(s.Symbol, side, qty, hedge, ct);

            // 市价跑到信号价外面（做多时市价更低 / 做空时市价更高）导致名义不足 -4164：
            // 一律按当前市价重新算数量再下，不用信号价纠结
            if (!ok && (err.Contains("-4164") || err.Contains("notional", StringComparison.OrdinalIgnoreCase)))
            {
                var price2 = await api.GetTickerPriceAsync(s.Symbol, ct);
                if (price2 > 0) price = price2;
                var qty2 = OrderSizing.MinQty(f, price, 1.08m);
                if (qty2 > qty)
                {
                    Log($"  {s.Symbol} 名义不足（市价 {price:0.########}），数量 {qty:0.########} → {qty2:0.########} 重试");
                    var r2 = await api.PlaceMarketOrderAsync(s.Symbol, side, qty2, hedge, ct);
                    if (r2.Ok)
                    {
                        ok = true;
                        body = r2.Body;
                        err = "";
                        qty = qty2;
                        notional = qty * price;
                    }
                    else
                    {
                        err = r2.Error;
                    }
                }
            }

            if (!ok)
            {
                string extra = err.Contains("-2015")
                    ? "（需在币安 API 管理开启「启用合约」权限，并把当前 IP 加入白名单）"
                    : "";
                Log($"❌ 下单失败 {s.Symbol}：{err}{extra}");
                UpdateOrderCell(s, "❌ 失败", C_RED);
                return;
            }

            string orderId = "", status = "", avg = "";
            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (root.TryGetProperty("orderId", out var oi)) orderId = oi.ToString();
                if (root.TryGetProperty("status", out var st)) status = st.GetString() ?? "";
                if (root.TryGetProperty("avgPrice", out var ap)) avg = ap.GetString() ?? "";
            }
            catch { }

            Log($"✅ 已下单(市价) {s.DirectionText} {s.Symbol} · 数量 {qty:0.########} · 名义 {notional:0.##} USDT · 订单 {orderId} · {status} · 均价 {avg}");
            UpdateOrderCell(s, status == "FILLED" ? "✅ 成交" : "✅ 已下", C_GREEN);

            // ---------------- 交易所侧止损 / 止盈 ----------------
            // 成交后立刻挂 STOP_MARKET + TAKE_PROFIT_MARKET（closePosition，整仓平，标记价触发），
            // 即使软件关掉，币安那边也会执行。
            try
            {
                decimal mark = 0m;
                try { mark = await api.GetTickerPriceAsync(s.Symbol, ct); } catch { }

                bool pastStop = mark > 0m && (s.Direction > 0 ? mark <= (decimal)s.Stop : mark >= (decimal)s.Stop);
                bool pastTarget = mark > 0m && (s.Direction > 0 ? mark >= (decimal)s.Target : mark <= (decimal)s.Target);
                string closeSide = side == "BUY" ? "SELL" : "BUY";

                if (pastStop || pastTarget)
                {
                    // 刚成交价格就已经越过止损/目标：挂 closePosition 会被拒（立即触发），直接市价平掉
                    var close = await api.ClosePositionMarketAsync(s.Symbol, closeSide, qty, hedge, ct);
                    if (close.Ok)
                    {
                        Log($"⚠ {s.Symbol} 成交后价格已{(pastStop ? "到止损" : "到目标")}（现价 {mark:0.########}），已直接市价平仓");
                        UpdateOrderCell(s, "已平", C_YELLOW);
                    }
                    else
                    {
                        Log($"⚠ {s.Symbol} 成交后价格已{(pastStop ? "到止损" : "到目标")}，但市价平仓失败：{close.Error}");
                        UpdateOrderCell(s, "⚠ 已开·平仓失败", C_RED);
                    }
                    return;
                }

                decimal stopPx = OrderSizing.RoundToTick((decimal)s.Stop, f.Tick);
                decimal targetPx = OrderSizing.RoundToTick((decimal)s.Target, f.Tick);

                var sl = await api.PlaceCloseOrderAsync(s.Symbol, closeSide, "STOP_MARKET", stopPx, hedge, ct);
                var tp = await api.PlaceCloseOrderAsync(s.Symbol, closeSide, "TAKE_PROFIT_MARKET", targetPx, hedge, ct);

                if (sl.Ok && tp.Ok)
                {
                    Log($"🛡 已挂交易所止损 {stopPx:0.########} / 止盈 {targetPx:0.########}（{s.Symbol}，closePosition·标记价触发）");
                    UpdateOrderCell(s, "✅ 成交·SL/TP", C_GREEN);
                    RememberProtection(s.Symbol, s.Direction, s.Stop, s.Target, true, true);
                }
                else
                {
                    if (!sl.Ok) Log($"❌ 止损挂单失败 {s.Symbol}：{sl.Error}");
                    if (!tp.Ok) Log($"❌ 止盈挂单失败 {s.Symbol}：{tp.Error}");
                    UpdateOrderCell(s, "⚠ 成交·SLTP失败", C_RED);
                    RememberProtection(s.Symbol, s.Direction, s.Stop, s.Target, sl.Ok, tp.Ok);
                }
            }
            catch (Exception ex)
            {
                Log($"❌ 挂止损止盈异常 {s.Symbol}：{ex.Message}");
                UpdateOrderCell(s, "⚠ 成交·SLTP异常", C_RED);
                RememberProtection(s.Symbol, s.Direction, s.Stop, s.Target, false, false);
            }
        }
        catch (Exception ex)
        {
            Log($"❌ 下单异常 {s.Symbol}：{ex.Message}");
            UpdateOrderCell(s, "❌ 异常", C_RED);
        }
    }

    /// <summary>今日已实现盈亏（含手续费/资金费）+ 当前持仓未实现盈亏。</summary>
    private async Task<decimal> TodayPnlAsync(BinanceFapi api, List<PositionInfo> positions, CancellationToken ct)
    {
        try
        {
            long startMs = new DateTimeOffset(DateTime.Today).ToUnixTimeMilliseconds();
            var (income, err) = await api.GetIncomeSinceAsync(startMs, ct);
            decimal unreal = positions.Sum(x => x.UnrealizedProfit);
            return income + unreal;
        }
        catch
        {
            return 0m;
        }
    }

    // ----------------------------------------------- protection (SL/TP) state

    private string ProtectionPath => Path.Combine(AppContext.BaseDirectory, "protection.json");

    private void LoadProtection()
    {
        if (_protectionLoaded) return;
        _protectionLoaded = true;
        try
        {
            if (!File.Exists(ProtectionPath)) return;
            var list = JsonSerializer.Deserialize<List<ProtectionRecord>>(File.ReadAllText(ProtectionPath));
            if (list is not null) _protection.AddRange(list);
        }
        catch { }
    }

    private void SaveProtection()
    {
        try
        {
            lock (_lock)
            {
                File.WriteAllText(ProtectionPath,
                    JsonSerializer.Serialize(_protection, new JsonSerializerOptions { WriteIndented = true }));
            }
        }
        catch { }
    }

    private void RememberProtection(string symbol, int direction, double stop, double target, bool stopPlaced, bool targetPlaced)
    {
        lock (_lock)
        {
            var rec = _protection.FirstOrDefault(x =>
                x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.Direction == direction);
            if (rec is null)
            {
                rec = new ProtectionRecord { Symbol = symbol, Direction = direction, Time = DateTime.Now.ToString("o") };
                _protection.Add(rec);
            }
            rec.Stop = stop;
            rec.Target = target;
            rec.StopPlaced = stopPlaced;
            rec.TargetPlaced = targetPlaced;
            rec.Protected = stopPlaced && targetPlaced;
            rec.Attempts = 0;
        }
        SaveProtection();
    }

    /// <summary>对还没挂上止损/止盈的持仓（含重启前的记录），每轮重试，直到都挂上。</summary>
    private async Task EnsureProtectionAsync(BinanceFapi api, List<PositionInfo> positions, CancellationToken ct)
    {
        List<ProtectionRecord> snapshot;
        lock (_lock) snapshot = _protection.Where(x => !x.Protected && x.Attempts < 5).ToList();
        if (snapshot.Count == 0) return;

        bool changed = false;
        Dictionary<string, SymbolFilter>? filters = null;

        foreach (var rec in snapshot)
        {
            if (ct.IsCancellationRequested) break;

            var p = positions.FirstOrDefault(x => x.Symbol.Equals(rec.Symbol, StringComparison.OrdinalIgnoreCase));
            if (p is null) continue;                         // 已无持仓
            if ((rec.Direction > 0) != p.IsLong) continue;   // 方向不符

            bool wasProtected = rec.Protected;

            try
            {
                bool hedge = await api.IsHedgeModeAsync(ct);
                filters ??= await api.GetSymbolFiltersAsync(ct);
                if (!filters.TryGetValue(rec.Symbol, out var f)) { rec.Attempts++; changed = true; continue; }

                decimal stopPx = OrderSizing.RoundToTick((decimal)rec.Stop, f.Tick);
                decimal targetPx = OrderSizing.RoundToTick((decimal)rec.Target, f.Tick);
                string closeSide = p.IsLong ? "SELL" : "BUY";
                bool aborted = false;

                // 只补「还没挂上」的那一边，避免重复下同一类型的单
                if (!rec.StopPlaced)
                {
                    var sl = await api.PlaceCloseOrderAsync(rec.Symbol, closeSide, "STOP_MARKET", stopPx, hedge, ct);
                    if (sl.Ok) { rec.StopPlaced = true; changed = true; }
                    else if (IsImmediateTrigger(sl.Error))
                    {
                        Log($"⚠ {rec.Symbol} 价格已越过止损（{stopPx:0.#####}），止损单会立即触发、补挂不了 —— 请手动处理这个持仓");
                        rec.Attempts = 5;
                        changed = true;
                        aborted = true;
                    }
                    else
                    {
                        rec.Attempts++;
                        changed = true;
                        Log($"❌ 补挂止损失败 {rec.Symbol}：{sl.Error}");
                    }
                }

                if (!aborted && !rec.TargetPlaced)
                {
                    var tp = await api.PlaceCloseOrderAsync(rec.Symbol, closeSide, "TAKE_PROFIT_MARKET", targetPx, hedge, ct);
                    if (tp.Ok) { rec.TargetPlaced = true; changed = true; }
                    else if (IsImmediateTrigger(tp.Error))
                    {
                        Log($"⚠ {rec.Symbol} 价格已越过目标（{targetPx:0.#####}），止盈单会立即触发、补挂不了");
                        rec.Attempts = 5;
                        changed = true;
                        aborted = true;
                    }
                    else
                    {
                        rec.Attempts++;
                        changed = true;
                        Log($"❌ 补挂止盈失败 {rec.Symbol}：{tp.Error}");
                    }
                }

                if (!aborted)
                {
                    rec.Protected = rec.StopPlaced && rec.TargetPlaced;
                    if (!wasProtected && rec.Protected)
                        Log($"🛡 补挂成功 {rec.Symbol}：止损 {stopPx:0.#####} / 止盈 {targetPx:0.#####}（closePosition）");
                    else if (rec.Attempts >= 5)
                        Log($"⏹ {rec.Symbol} 补挂 {rec.Attempts} 次都失败，先停止重试");
                }
            }
            catch (Exception ex)
            {
                rec.Attempts++;
                changed = true;
                Log($"❌ 补挂止损止盈异常 {rec.Symbol}：{ex.Message}");
            }
        }

        if (changed) SaveProtection();
    }

    private static bool IsImmediateTrigger(string err) =>
        err.Contains("-2021") || err.Contains("immediately trigger", StringComparison.OrdinalIgnoreCase);

    // --------------------------------------------------------------- 模拟盘

    private string SimPath => Path.Combine(AppContext.BaseDirectory, "sim_positions.json");

    private void LoadSim()
    {
        if (_simLoaded) return;
        _simLoaded = true;
        try
        {
            if (!File.Exists(SimPath)) return;
            var st = JsonSerializer.Deserialize<SimState>(File.ReadAllText(SimPath));
            if (st?.Open is not null) _simOpen.AddRange(st.Open);
            if (st?.Closed is not null) _simClosed.AddRange(st.Closed);
        }
        catch { }
    }

    private void SaveSim()
    {
        try
        {
            lock (_lock)
            {
                File.WriteAllText(SimPath, JsonSerializer.Serialize(
                    new SimState { Open = _simOpen, Closed = _simClosed },
                    new JsonSerializerOptions { WriteIndented = true }));
            }
        }
        catch { }
    }

    private decimal SimTodayRealized()
    {
        var today = DateTime.Today;
        lock (_lock) return _simClosed.Where(x => x.ClosedAt.Date == today).Sum(x => x.Pnl);
    }

    /// <summary>每轮扫描：用最新价更新模拟持仓，触及止损/目标就按该价平仓。</summary>
    private async Task UpdateSimAsync(BinanceFapi api, CancellationToken ct)
    {
        Dictionary<string, decimal> prices;
        try { prices = await api.GetAllPricesAsync(ct); }
        catch { return; }

        bool changed = false;
        lock (_lock)
        {
            foreach (var pos in _simOpen.ToList())
            {
                if (!prices.TryGetValue(pos.Symbol, out var mark)) continue;
                bool hitStop = pos.Direction > 0 ? mark <= pos.Stop : mark >= pos.Stop;
                bool hitTarget = pos.Direction > 0 ? mark >= pos.Target : mark <= pos.Target;
                if (!hitStop && !hitTarget) continue;

                decimal exit = hitStop ? pos.Stop : pos.Target;    // 同一根同时触及，止损优先（保守）
                decimal pnl = (exit - pos.Entry) * pos.Qty * pos.Direction;
                decimal riskPerUnit = Math.Abs(pos.Entry - pos.Stop);
                decimal rGross = riskPerUnit > 0 ? (exit - pos.Entry) * pos.Direction / riskPerUnit : 0m;
                decimal rFee = riskPerUnit > 0 ? pos.Entry * 0.0005m * 2 / riskPerUnit : 0m;   // 估算 0.05%/边
                decimal rNet = rGross - rFee;
                _simClosed.Add(new SimClose
                {
                    Symbol = pos.Symbol,
                    Direction = pos.Direction,
                    Entry = pos.Entry,
                    Exit = exit,
                    Qty = pos.Qty,
                    Pnl = pnl,
                    ClosedAt = DateTime.Now,
                    Strategy = pos.Strategy,
                    RGross = rGross,
                    RNet = rNet,
                });
                _simOpen.Remove(pos);
                changed = true;
                Log($"{(hitStop ? "🛑" : "🎯")} [模拟] {(hitStop ? "止损" : "止盈")}平仓 {pos.Symbol} @ {P((double)exit)} · 盈亏 {pnl:+0.00;-0.00;0} USDT · 策略 {StrategyLabel(pos.Strategy)} · R {rNet:+0.00;-0.00;0.00}");
            }
        }
        if (changed) SaveSim();

        if (IsHandleCreated && !IsDisposed)
        {
            try { BeginInvoke(new Action(() => UpdateSimUi(prices))); } catch { }
        }
    }

    /// <summary>刷新模拟持仓页、汇总行和信号表「盈亏」列。</summary>
    private void UpdateSimUi(Dictionary<string, decimal>? prices = null)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => UpdateSimUi(prices))); } catch { }
            return;
        }

        prices ??= new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        List<SimPosition> open;
        List<SimClose> closed;
        lock (_lock)
        {
            open = _simOpen.ToList();
            closed = _simClosed.ToList();
        }

        _gridPos.Rows.Clear();
        decimal unrealTotal = 0m;
        var bySym = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in open.OrderByDescending(x => x.OpenedAt))
        {
            decimal mark = prices.TryGetValue(p.Symbol, out var m) ? m : p.Entry;
            decimal pnl = (mark - p.Entry) * p.Qty * p.Direction;
            decimal pct = p.Notional > 0m ? pnl / p.Notional * 100m : 0m;
            unrealTotal += pnl;
            bySym[p.Symbol] = pnl;

            int idx = _gridPos.Rows.Add(
                p.Symbol,
                p.Direction > 0 ? "多" : "空",
                p.Qty.ToString("0.########"),
                P((double)p.Entry),
                P((double)mark),
                $"{pnl:+0.##;-0.##;0}",
                $"{pct:+0.00;-0.00;0}%",
                "模拟",
                "—");
            var row = _gridPos.Rows[idx];
            var col = pnl >= 0 ? C_GREEN : C_RED;
            row.Cells[1].Style.ForeColor = p.Direction > 0 ? C_GREEN : C_RED;
            row.Cells[5].Style.ForeColor = col;
            row.Cells[6].Style.ForeColor = col;
        }

        decimal realizedToday = closed.Where(x => x.ClosedAt.Date == DateTime.Today).Sum(x => x.Pnl);
        decimal realizedTotal = closed.Sum(x => x.Pnl);
        _lblPosSummary.Text =
            $"【模拟盘】持仓 {open.Count} 个 · 浮动盈亏 {unrealTotal:+0.00;-0.00;0} USDT · " +
            $"今日已实现 {realizedToday:+0.00;-0.00;0} · 累计已实现 {realizedTotal:+0.00;-0.00;0} USDT（已平 {closed.Count} 笔）";

        // 信号表顶部的「盈亏」合计（模拟盘）
        _lblSignalSummary.Text = open.Count == 0
            ? $"盈亏合计（模拟）：0.00 USDT（当前无持仓）· 今日已实现 {realizedToday:+0.00;-0.00;0} USDT · 累计已实现 {realizedTotal:+0.00;-0.00;0} USDT"
            : $"盈亏合计（模拟浮动）：{unrealTotal:+0.00;-0.00;0} USDT · {open.Count} 个持仓币种（同一币种只算一次）· " +
              $"今日已实现 {realizedToday:+0.00;-0.00;0} · 累计已实现 {realizedTotal:+0.00;-0.00;0} USDT";
        _lblSignalSummary.ForeColor = open.Count == 0 ? C_DIM : unrealTotal >= 0 ? C_GREEN : C_RED;

        // 信号表「盈亏」列也填上模拟盈亏
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.Tag is not ScanSignal s) continue;
            if (bySym.TryGetValue(s.Symbol, out var pnl))
            {
                row.Cells[9].Value = $"{pnl:+0.00;-0.00;0} (模拟)";
                row.Cells[9].Style.ForeColor = pnl >= 0 ? C_GREEN : C_RED;
                continue;
            }
            var lastClose = closed.LastOrDefault(x => x.Symbol.Equals(s.Symbol, StringComparison.OrdinalIgnoreCase));
            if (lastClose is not null)
            {
                row.Cells[9].Value = $"{lastClose.Pnl:+0.00;-0.00;0} 已平";
                row.Cells[9].Style.ForeColor = lastClose.Pnl >= 0 ? C_GREEN : C_RED;
            }
            else
            {
                row.Cells[9].Value = "—";
                row.Cells[9].Style.ForeColor = C_DIM;
            }
        }

        UpdateMethodStats(open, closed);
        UpdateAiUi();
    }

    private HashSet<string> ActiveMethodNamesFromUi()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_chkTrend.Checked) set.Add("趋势突破");
        if (_chkPullback.Checked) set.Add("均线回踩");
        if (_chkRsi.Checked) set.Add("RSI反转");
        if (_chkFunding.Checked) set.Add("资金费率");
        if (_chkPattern.Checked) set.Add("K线形态");
        if (_chkScreener.Checked) set.Add("快捷选标");
        if (_chkQuant.Checked) set.Add("量化策略");
        return set;
    }

    private static HashSet<string> ActiveMethodNames(ScanConfig cfg)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (cfg.Opts.Trend) set.Add("趋势突破");
        if (cfg.Opts.Pullback) set.Add("均线回踩");
        if (cfg.Opts.Rsi) set.Add("RSI反转");
        if (cfg.Opts.Funding) set.Add("资金费率");
        if (cfg.Opts.Pattern) set.Add("K线形态");
        if (cfg.Screener) set.Add("快捷选标");
        if (cfg.Quant) set.Add("量化策略");
        return set;
    }

    /// <summary>AI综合页签：展示每个方法当前学到的权重与最近模拟成绩；UI 线程调用。</summary>
    private void UpdateAiUi(List<AiMethodWeight>? weights = null, int? count = null)
    {
        if (IsDisposed) return;
        if (count.HasValue) _lastAiSignalCount = count.Value;
        if (weights is null)
        {
            List<SimClose> closed;
            lock (_lock) closed = _simClosed.ToList();
            weights = AiEngine.ComputeWeights(closed, ActiveMethodNamesFromUi());
        }

        _gridAi.Rows.Clear();
        foreach (var w in weights)
        {
            string recentMean = w.RecentSamples > 0 ? w.RecentMeanR.ToString("+0.00;-0.00;0.00") : "—";
            int idx = _gridAi.Rows.Add(
                StrategyLabel(w.Method),
                (w.Weight * 100).ToString("0.0") + "%",
                w.RecentSamples,
                recentMean,
                w.PriorMeanR.ToString("+0.00;-0.00;0.00"),
                w.ShrunkMeanR.ToString("+0.00;-0.00;0.00"),
                w.Active ? "是" : "否",
                w.Active ? "计入本轮共识" : "未勾选，AI不使用");
            var row = _gridAi.Rows[idx];
            row.Cells[3].Style.ForeColor = w.RecentSamples == 0 ? C_DIM : w.RecentMeanR >= 0 ? C_GREEN : C_RED;
            row.Cells[5].Style.ForeColor = w.ShrunkMeanR >= 0 ? C_GREEN : C_RED;
        }

        _lblAiSummary.Text =
            $"AI综合：{(_chkAi.Checked ? "开" : "关")} · 权重=exp({AiEngine.Exponent:0}×收缩R)，" +
            $"收缩R=({AiEngine.PriorSamples}×先验+最近≤{AiEngine.RecentWindow}笔模拟)/({AiEngine.PriorSamples}+笔数)，单方法≤{AiEngine.MaxWeight:P0} · " +
            $"门槛≥{AiEngine.MinAgreeing}个方法且按已勾选方法归一权重≥{AiEngine.ConfidenceThreshold:P0} · " +
            $"本轮AI信号 {_lastAiSignalCount} 个 · AI参与下单：{(_chkAiOrder.Checked ? "开" : "关")} · 至少每方法30笔再参考";
    }

    /// <summary>方法成绩单：只统计模拟盘已平仓（有策略名/R 的记录），按策略汇总；UI 线程调用。</summary>
    private void UpdateMethodStats(List<SimPosition>? open = null, List<SimClose>? closed = null)
    {
        if (IsDisposed) return;
        if (open is null || closed is null)
        {
            lock (_lock)
            {
                open = _simOpen.ToList();
                closed = _simClosed.ToList();
            }
        }

        var names = new List<string> { "趋势突破", "均线回踩", "RSI反转", "资金费率", "K线形态", "快捷选标", "量化策略", "AI综合" };
        var seen = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        foreach (var s in closed.Where(c => !string.IsNullOrWhiteSpace(c.Strategy)).Select(c => c.Strategy)
                     .Concat(open.Select(o => o.Strategy)))
        {
            if (seen.Add(s)) names.Add(s);
        }

        _gridStats.Rows.Clear();
        int recorded = 0;
        foreach (var name in names)
        {
            var cs = closed.Where(c => string.Equals(c.Strategy, name, StringComparison.OrdinalIgnoreCase)).ToList();
            int openCount = open.Count(o => string.Equals(o.Strategy, name, StringComparison.OrdinalIgnoreCase));
            recorded += cs.Count;

            if (cs.Count == 0)
            {
                _gridStats.Rows.Add(StrategyLabel(name), 0, "—", "—", "—", "—", "—", openCount,
                    openCount > 0 ? "只有持仓，尚无平仓样本" : "暂无平仓样本");
                continue;
            }

            int n = cs.Count;
            int wins = cs.Count(c => c.RNet > 0);
            double winRate = wins * 100.0 / n;
            double totalR = (double)cs.Sum(c => c.RNet);
            double avgR = totalR / n;
            decimal pnl = cs.Sum(c => c.Pnl);
            double grossProfit = (double)cs.Where(c => c.RNet > 0).Sum(c => c.RNet);
            double grossLoss = -(double)cs.Where(c => c.RNet < 0).Sum(c => c.RNet);
            string pf = grossLoss > 0
                ? (grossProfit / grossLoss).ToString("0.00")
                : (grossProfit > 0 ? "∞" : "—");

            int idx = _gridStats.Rows.Add(
                StrategyLabel(name), n, winRate.ToString("0.0") + "%", avgR.ToString("+0.00;-0.00;0.00"),
                totalR.ToString("+0.00;-0.00;0.00"), pf, pnl.ToString("+0.00;-0.00;0.00"), openCount,
                n < 30 ? "样本少，仅供参考" : "—");
            var row = _gridStats.Rows[idx];
            row.Cells[3].Style.ForeColor = avgR >= 0 ? C_GREEN : C_RED;
            row.Cells[4].Style.ForeColor = totalR >= 0 ? C_GREEN : C_RED;
            row.Cells[6].Style.ForeColor = pnl >= 0 ? C_GREEN : C_RED;
        }

        int old = closed.Count(c => string.IsNullOrWhiteSpace(c.Strategy));
        if (old > 0)
        {
            decimal oldPnl = closed.Where(c => string.IsNullOrWhiteSpace(c.Strategy)).Sum(c => c.Pnl);
            int idx = _gridStats.Rows.Add("旧记录（无策略）", old, "—", "—", "—", "—",
                oldPnl.ToString("+0.00;-0.00;0.00"), 0, "升级前的模拟平仓没有策略/R，未计入方法成绩");
            _gridStats.Rows[idx].Cells[6].Style.ForeColor = oldPnl >= 0 ? C_GREEN : C_RED;
        }

        _lblStatsSummary.Text = closed.Count == 0
            ? "方法成绩单：还没有模拟平仓记录 · 每个策略至少 30 笔再参考"
            : $"方法成绩单：模拟已平 {closed.Count} 笔（有策略 {recorded} 笔、旧记录 {old} 笔未计入）· 胜率 = 净R>0 的占比 · 净R 按 0.05%/边估算手续费 · 至少每策略 30 笔再参考 · {DateTime.Now:HH:mm:ss}";
    }

    private void UpdateOrderCell(ScanSignal s, string text, Color color)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => UpdateOrderCell(s, text, color))); } catch { }
            return;
        }
        try
        {
            foreach (DataGridViewRow r in _grid.Rows)
            {
                if (ReferenceEquals(r.Tag, s))
                {
                    r.Cells[8].Value = text;
                    r.Cells[8].Style.ForeColor = color;
                    break;
                }
            }
        }
        catch { }
    }

    private async Task TestConnectionAsync()
    {
        var key = _txtApiKey.Text.Trim();
        var sec = _txtApiSecret.Text.Trim();
        if (key.Length == 0 || sec.Length == 0)
        {
            MessageBox.Show(this, "先填 API Key 和 Secret。", "测试连接",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _btnTest.Enabled = false;
        Log("正在测试 API Key…");
        try
        {
            using var api = new BinanceFapi(_txtProxy.Text.Trim(), key, sec);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var (info, err) = await api.GetAccountAsync(cts.Token);
            if (info is null)
            {
                Log($"❌ 测试失败：{err}");
                MessageBox.Show(this, $"连接失败：\n{err}", "测试连接",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                Log($"✅ 连接成功：钱包 {info.TotalWalletBalance:0.##} USDT · 可用 {info.AvailableBalance:0.##} · " +
                    $"可交易 {info.CanTrade} · 持仓 {info.OpenPositions} 个");
                if (!info.CanTrade)
                    Log("⚠ 该 API Key 没有开启合约交易权限（需要在币安 API 管理里勾选「启用合约」）");
            }
        }
        catch (Exception ex)
        {
            Log($"❌ 测试异常：{ex.Message}");
        }
        finally
        {
            _btnTest.Enabled = true;
        }
    }

    /// <summary>界面显示用：K线形态（KlineWatch 引擎）明确标成 KlineWatch。</summary>
    private static string StrategyLabel(string s) => s == "K线形态" ? "KlineWatch" : s;

    private static int StrategyRank(string s) => s switch
    {
        "趋势突破" => 0,
        "均线回踩" => 1,
        "RSI反转" => 2,
        "资金费率" => 3,
        "K线形态" => 4,
        "快捷选标" => 5,
        "量化策略" => 6,
        "AI综合" => -1,
        _ => 9,
    };

    private void AddRow(ScanSignal s)
    {
        _grid.Rows.Insert(0, new object[]
        {
            s.DetectedAt.ToString("MM-dd HH:mm"),
            s.Symbol,
            s.DirectionText,
            StrategyLabel(s.Strategy),
            P(s.Entry),
            P(s.Stop),
            P(s.Target),
            s.Rr.ToString("0.0"),
            "…",
            "—",
            s.Reason,
        });

        var row = _grid.Rows[0];
        row.Tag = s;
        row.Cells[2].Style.ForeColor = s.Direction > 0 ? C_GREEN : C_RED;
        row.Cells[2].Style.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);

        if (_grid.Rows.Count > 500)
            _grid.Rows.RemoveAt(_grid.Rows.Count - 1);
    }

    private static string P(double v) => v >= 100 ? v.ToString("0.##") : v.ToString("0.######");

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    // ------------------------------------------------------------------- log

    private void Log(string msg)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => Log(msg))); } catch { }
            return;
        }
        try
        {
            _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {msg}{Environment.NewLine}");
        }
        catch { }
    }

    // -------------------------------------------------------------- settings

    private void LoadSettings()
    {
        try
        {
            var p = Path.Combine(AppContext.BaseDirectory, "settings.json");
            if (!File.Exists(p)) return;
            var s = JsonSerializer.Deserialize<UiSettings>(File.ReadAllText(p));
            if (s is null) return;

            _numTop.Value = Math.Clamp(s.Top, 5, 100);
            _cmbInterval.SelectedIndex = Math.Clamp(s.IntervalIndex, 0, _cmbInterval.Items.Count - 1);
            _cmbRefresh.SelectedIndex = Math.Clamp(s.RefreshIndex, 0, _cmbRefresh.Items.Count - 1);
            _numCooldown.Value = Math.Clamp(s.Cooldown, 5, 1440);
            _txtProxy.Text = s.Proxy ?? "";
            _chkSound.Checked = s.Sound;
            _chkPopup.Checked = s.Popup;
            _chkTrend.Checked = s.Trend;
            _chkPullback.Checked = s.Pullback;
            _chkRsi.Checked = s.Rsi;
            _chkFunding.Checked = s.Funding;
            _chkPattern.Checked = s.Pattern;
            _numPatternConf.Value = Math.Clamp(s.PatternConfidence, 30, 95);
            _chkPatternOrder.Checked = s.PatternOrder;
            _chkScreener.Checked = s.Screener;
            _chkQuant.Checked = s.Quant;
            _chkOppsOrder.Checked = s.OppsOrder;
            _chkAi.Checked = s.Ai;
            _chkAiOrder.Checked = s.AiOrder;
            _chkAuto.Checked = s.AutoStart;
            _chkHtf.Checked = s.Htf;
            _numMaxPositions.Value = Math.Clamp(s.MaxPositions, 1, 200);
            _numDailyLoss.Value = Math.Clamp(s.DailyLossLimit, 0, 100000);
            _txtApiKey.Text = s.ApiKey ?? "";
            _txtApiSecret.Text = s.ApiSecret ?? "";
            _chkLive.Checked = s.Live;
            _numLeverage.Value = Math.Clamp(s.Leverage, 1, 50);
            _chkRememberKeys.Checked = s.RememberKeys;
        }
        catch { }
    }

    private void SaveSettings()
    {
        try
        {
            var s = new UiSettings
            {
                Top = (int)_numTop.Value,
                IntervalIndex = _cmbInterval.SelectedIndex,
                RefreshIndex = _cmbRefresh.SelectedIndex,
                Cooldown = (int)_numCooldown.Value,
                Proxy = _txtProxy.Text.Trim(),
                Sound = _chkSound.Checked,
                Popup = _chkPopup.Checked,
                Trend = _chkTrend.Checked,
                Pullback = _chkPullback.Checked,
                Rsi = _chkRsi.Checked,
                Funding = _chkFunding.Checked,
                Pattern = _chkPattern.Checked,
                PatternConfidence = (int)_numPatternConf.Value,
                PatternOrder = _chkPatternOrder.Checked,
                Screener = _chkScreener.Checked,
                Quant = _chkQuant.Checked,
                OppsOrder = _chkOppsOrder.Checked,
                Ai = _chkAi.Checked,
                AiOrder = _chkAiOrder.Checked,
                AutoStart = _chkAuto.Checked,
                Htf = _chkHtf.Checked,
                MaxPositions = (int)_numMaxPositions.Value,
                DailyLossLimit = _numDailyLoss.Value,
                Live = _chkLive.Checked,
                Leverage = (int)_numLeverage.Value,
                RememberKeys = _chkRememberKeys.Checked,
                ApiKey = _chkRememberKeys.Checked ? _txtApiKey.Text.Trim() : "",
                ApiSecret = _chkRememberKeys.Checked ? _txtApiSecret.Text.Trim() : "",
            };
            var p = Path.Combine(AppContext.BaseDirectory, "settings.json");
            File.WriteAllText(p, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}

/// <summary>对象式小扩展（用于 Inline 初始化 ComboBox）。</summary>
internal static class UiExtensions
{
    public static T Also<T>(this T self, Action<T> act)
    {
        act(self);
        return self;
    }
}
