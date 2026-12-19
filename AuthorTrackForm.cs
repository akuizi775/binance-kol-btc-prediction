using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PredictionBacktester;

/// <summary>
/// 盯人窗口：每 15 秒抓一次指定作者主页，出现新帖就语音播报。
/// </summary>
public sealed class AuthorTrackForm : Form
{
    private static readonly Color C_BG = Color.FromArgb(22, 25, 31);
    private static readonly Color C_PANEL = Color.FromArgb(30, 34, 41);
    private static readonly Color C_TXT = Color.FromArgb(230, 236, 244);
    private static readonly Color C_DIM = Color.FromArgb(130, 139, 150);
    private static readonly Color C_GREEN = Color.FromArgb(60, 200, 120);
    private static readonly Color C_RED = Color.FromArgb(232, 90, 90);
    private static readonly Color C_BLUE = Color.FromArgb(56, 132, 255);
    private static readonly Color C_LINE = Color.FromArgb(52, 59, 70);

    private readonly SquareCollector _collector;
    private ComboBox _txtUrl = null!;
    private TextBox _txtLog = null!;
    private Button _btnStart = null!;
    private Button _btnStop = null!;
    private CheckBox _chkVoice = null!;
    private Label _lblStatus = null!;
    private ListView _list = null!;
    private NumericUpDown _numPort = null!;
    private NumericUpDown _numTopN = null!;
    private NumericUpDown _numMaxAge = null!;   // 只收这个分钟数内的帖子
    private Button _btnFillProfiles = null!;    // 自动补全缺失的作者主页
    private Label _lblTopNHint = null!, _lblTopNUnit = null!;
    private Label _lblMaxAgeHint = null!, _lblMaxAgeUnit = null!;
    private ComboBox _cmbMode = null!;

    private readonly HashSet<string> _seen = new();
    private readonly Dictionary<string, AuthorPost> _postMap = new();
    private readonly List<(string Name, string Url)> _authors = new();
    private CancellationTokenSource? _cts;
    private int _round;
    private string _profileUrl = "";
    private readonly bool _isCollectMode;   // 由主界面「采集」按钮打开（抓数据入库，不是盯新帖）

    /// <summary>
    /// 主界面当前回测的排行榜快照。有它就用它排前 N 名，
    /// 这样盯人和界面上看到的排行完全一致（窗口/h 也一致）。
    /// </summary>
    private readonly List<(string Author, int Correct, int Total, double Rate)> _stats;

    public AuthorTrackForm(
        SquareCollector collector,
        int port,
        int initialMode = 0,
        IReadOnlyList<(string Author, int Correct, int Total, double Rate)>? stats = null)
    {
        _collector = collector;
        _collector.Port = port;
        _isCollectMode = initialMode == 1;
        _stats = stats is null
            ? new()
            : stats.OrderByDescending(s => s.Rate)
                   .ThenByDescending(s => s.Total)
                   .ToList();

        Text = initialMode == 1 ? "采集 · 广场推荐流实时抓取" : "盯人 · 作者主页实时监控";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1000, 700);
        MinimumSize = new Size(820, 560);
        BackColor = C_BG;
        ForeColor = C_TXT;
        Font = new Font("微软雅黑", 9f);

        BuildUi();

        // 采集按钮进来的直接切到广场推荐流模式
        if (initialMode == 1 && _cmbMode.Items.Count > 1)
        {
            _cmbMode.SelectedIndex = 1;
            _txtUrl.Text = "https://www.binance.com/zh-CN/square";
            _chkVoice.Checked = false;
            _chkVoice.Visible = false;   // 采集模式不显示语音开关

            // 采集（广场）= 全量扫，不需要作者数/时间限制
            _lblTopNHint.Visible = false;
            _numTopN.Visible = false;
            _lblTopNUnit.Visible = false;
            _lblMaxAgeHint.Visible = false;
            _numMaxAge.Visible = false;
            _lblMaxAgeUnit.Visible = false;
        }

        // 采集窗口是「攒数据」用的：高准确率作者模式默认收全部历史帖（0=不限），
        // 否则默认只看近 10 分钟会一条都采集不到。盯人窗口仍保留 10 分钟只看新帖。
        if (_isCollectMode && _numMaxAge.Value == 10) _numMaxAge.Value = 0;

        if (_stats.Count > 0) Log($"已载入回测排行榜：{_stats.Count} 位作者");
        if (_isCollectMode) Log("采集模式：只看近 = 0（不限时间，历史帖也收）");
    }

    /// <summary>主界面重新回测后，把新的排行榜同步给已打开的采集/盯人窗口。</summary>
    public void UpdateStats(IReadOnlyList<(string Author, int Correct, int Total, double Rate)> stats)
    {
        _stats.Clear();
        _stats.AddRange(stats.OrderByDescending(s => s.Rate).ThenByDescending(s => s.Total));
        Log($"已同步回测排行榜：{_stats.Count} 位作者");
    }

    private void BuildUi()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = C_BG,
            Padding = new Padding(10),
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 120));

        // ---- 顶部：URL + 控制
        var top = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 6,
            RowCount = 2,
            BackColor = C_BG,
        };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 52));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 86));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        top.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        top.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));

        top.Controls.Add(Lbl("主页"), 0, 0);
        _txtUrl = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDown,
            AutoCompleteMode = AutoCompleteMode.SuggestAppend,
            AutoCompleteSource = AutoCompleteSource.ListItems,
            BackColor = C_PANEL,
            ForeColor = C_TXT,
            FlatStyle = FlatStyle.Flat,
            Text = "https://www.binance.com/zh-CN/square/profile/",
        };
        LoadKnownAuthors();
        top.Controls.Add(_txtUrl, 1, 0);

        // 模式下拉：作者主页 / 广场推荐流（含操盘分享）
        _cmbMode = new ComboBox
        {
            Width = 150,
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = C_PANEL,
            ForeColor = C_TXT,
            FlatStyle = FlatStyle.Flat,
            Anchor = AnchorStyles.Left,
        };
        _cmbMode.Items.AddRange(new object[]
        {
            "作者主页",
            "广场推荐流",
            "高准确率作者(≥50%)",
            "新闻快讯",
            "自定义名单",
        });
        _cmbMode.SelectedIndex = 0;
        _cmbMode.SelectedIndexChanged += (_, _) =>
        {
            bool author = _cmbMode.SelectedIndex == 0;
            _txtUrl.Enabled = author;
            if (_cmbMode.SelectedIndex == 1) _txtUrl.Text = "https://www.binance.com/zh-CN/square";
            if (_cmbMode.SelectedIndex == 2) _txtUrl.Text = $"（自动加载准确率 ≥50% 的作者）";
            if (_cmbMode.SelectedIndex == 3) _txtUrl.Text = "（新闻快讯：Binance News / PANews / Odaily / 吴说 / 深潮）";
            if (_cmbMode.SelectedIndex == 4) _txtUrl.Text = "（自定义名单：排行榜右键「填入盯人」添加）";

            // 广场采集和新闻快讯都是扫频道，不需要「排行榜前 N」；
            // 自定义名单也不需要（名单里几个就盯几个）
            bool showTopN = _cmbMode.SelectedIndex is not (1 or 3 or 4);
            _lblTopNHint.Visible = showTopN;
            _numTopN.Visible = showTopN;
            _lblTopNUnit.Visible = showTopN;

            bool showAge = _cmbMode.SelectedIndex != 1;
            _lblMaxAgeHint.Visible = showAge;
            _numMaxAge.Visible = showAge;
            _lblMaxAgeUnit.Visible = showAge;
        };
        top.Controls.Add(_cmbMode, 5, 0);

        top.Controls.Add(Lbl("节奏"), 0, 1);

        var pacePanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            BackColor = C_BG,
            WrapContents = false,
            Padding = new Padding(0, 4, 0, 0),
        };
        pacePanel.Controls.Add(new Label
        {
            Text = "连续采集 · 无间隔",
            ForeColor = C_GREEN,
            AutoSize = true,
            Font = new Font("微软雅黑", 9f, FontStyle.Bold),
            Padding = new Padding(0, 4, 12, 0),
        });
        _lblTopNHint = new Label
        {
            Text = "排行榜前",
            ForeColor = C_TXT,
            AutoSize = true,
            Padding = new Padding(0, 4, 4, 0),
        };
        pacePanel.Controls.Add(_lblTopNHint);
        _numTopN = new NumericUpDown
        {
            Minimum = 1,
            Maximum = 500,
            Value = 30,
            Width = 62,
            BackColor = C_PANEL,
            ForeColor = C_TXT,
            BorderStyle = BorderStyle.FixedSingle,
        };
        pacePanel.Controls.Add(_numTopN);
        _lblTopNUnit = new Label
        {
            Text = "名",
            ForeColor = C_TXT,
            AutoSize = true,
            Padding = new Padding(4, 4, 14, 0),
        };
        pacePanel.Controls.Add(_lblTopNUnit);
        _lblMaxAgeHint = new Label
        {
            Text = "只看近",
            ForeColor = C_TXT,
            AutoSize = true,
            Padding = new Padding(0, 4, 4, 0),
        };
        pacePanel.Controls.Add(_lblMaxAgeHint);
        _numMaxAge = new NumericUpDown
        {
            Minimum = 0,          // 0 = 不限时间（全部都要）
            Maximum = 100000,
            Value = 10,           // 默认 10 分钟
            Width = 66,
            BackColor = C_PANEL,
            ForeColor = C_TXT,
            BorderStyle = BorderStyle.FixedSingle,
        };
        pacePanel.Controls.Add(_numMaxAge);
        _lblMaxAgeUnit = new Label
        {
            Text = "分钟内（0=全部）",
            ForeColor = C_TXT,
            AutoSize = true,
            Padding = new Padding(4, 4, 0, 0),
        };
        pacePanel.Controls.Add(_lblMaxAgeUnit);
        top.Controls.Add(pacePanel, 1, 1);
        top.SetColumnSpan(pacePanel, 2);

        _chkVoice = new CheckBox
        {
            Text = "语音提醒",
            Checked = true,
            ForeColor = C_TXT,
            BackColor = C_BG,
            AutoSize = true,
            Padding = new Padding(6, 6, 0, 0),
        };
        top.Controls.Add(_chkVoice, 2, 1);

        _btnStart = MkBtn("开始监控", C_BLUE);
        _btnStart.Click += async (_, _) => await StartAsync();
        top.Controls.Add(_btnStart, 3, 1);

        _btnStop = MkBtn("停止", C_PANEL);
        _btnStop.Click += (_, _) => Stop();
        top.Controls.Add(_btnStop, 4, 1);

        _btnFillProfiles = MkBtn("补全主页", Color.FromArgb(40, 130, 90));
        _btnFillProfiles.Font = new Font("微软雅黑", 9f, FontStyle.Bold);
        _btnFillProfiles.Click += async (_, _) => await FillMissingProfilesAsync();
        top.Controls.Add(_btnFillProfiles, 4, 0);

        top.Controls.Add(Lbl("端口"), 5, 1);
        _numPort = new NumericUpDown
        {
            Minimum = 1024, Maximum = 65535, Value = _collector.Port, Width = 74,
            BackColor = C_PANEL, ForeColor = C_TXT, BorderStyle = BorderStyle.FixedSingle,
            Anchor = AnchorStyles.Left,
        };
        // 端口挪到第二行右侧，用一个小容器
        var portBox = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = C_BG };
        portBox.Controls.Add(Lbl("端口"));
        portBox.Controls.Add(_numPort);
        top.Controls.Add(portBox, 5, 1);

        root.Controls.Add(top, 0, 0);

        // ---- 中间：列表
        _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = false,
            BackColor = C_PANEL,
            ForeColor = C_TXT,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("微软雅黑", 9f),
        };
        _list.Columns.Add("作者", 110);
        _list.Columns.Add("胜率", 90);
        _list.Columns.Add("时间", 80);
        _list.Columns.Add("方向", 50);
        _list.Columns.Add("币种", 90);
        _list.Columns.Add("持仓", 150);
        _list.Columns.Add("内容", 340);
        _list.DoubleClick += (_, _) => ShowDetail();
        root.Controls.Add(_list, 0, 1);

        LoadWinrates();

        // ---- 底部：状态 + 日志
        var bottom = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = C_BG,
        };
        bottom.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _lblStatus = new Label
        {
            Text = "未开始 · 填好主页地址后点「开始监控」",
            Dock = DockStyle.Fill,
            ForeColor = C_DIM,
        };
        bottom.Controls.Add(_lblStatus, 0, 0);

        _txtLog = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = Color.FromArgb(18, 21, 26),
            ForeColor = Color.FromArgb(150, 220, 180),
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Consolas", 8.5f),
        };
        bottom.Controls.Add(_txtLog, 0, 1);

        root.Controls.Add(bottom, 0, 2);
        Controls.Add(root);

        _btnStop.Enabled = false;
    }

    /// <summary>把已知作者的主页地址灌进下拉，方便直接选。</summary>
    private void LoadKnownAuthors()
    {
        try
        {
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, "data", "authors_with_profiles.json");
            if (!System.IO.File.Exists(path)) return;

            using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(path));
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.TryGetProperty("url", out var u) && u.GetString() is string url)
                    _txtUrl.Items.Add(url);
            }
        }
        catch { }
    }

    private readonly Dictionary<string, (int Ok, int N, double Rate)> _winrate = new();

    /// <summary>加载作者历史胜率（来自 authors_winrate.json）。</summary>
    private void LoadWinrates()
    {
        try
        {
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, "data", "authors_winrate.json");
            if (!System.IO.File.Exists(path)) return;

            using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(path));
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                var v = prop.Value;
                _winrate[prop.Name] = (
                    v.GetProperty("correct").GetInt32(),
                    v.GetProperty("samples").GetInt32(),
                    v.GetProperty("winrate").GetDouble());
            }
            Log($"已加载 {_winrate.Count} 位作者的胜率");
        }
        catch { }
    }

    private string WinrateText(string author)
    {
        // 优先用主界面当前回测的结果（和排行榜完全一致），
        // 没有才退回静态文件 authors_winrate.json
        var hit = _stats.FirstOrDefault(s =>
            string.Equals(s.Author.Trim(), author.Trim(), StringComparison.OrdinalIgnoreCase));
        if (hit.Author is not null && hit.Total > 0)
            return $"{hit.Rate:F0}% ({hit.Correct}/{hit.Total})";

        if (_winrate.TryGetValue(author, out var w))
            return $"{w.Rate:F0}% ({w.Ok}/{w.N})";
        return "—";
    }

    private static Label Lbl(string text) => new()
    {
        Text = text,
        ForeColor = C_DIM,
        AutoSize = false,
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft,
    };

    private static Button MkBtn(string text, Color back) => new()
    {
        Text = text,
        Dock = DockStyle.Fill,
        FlatStyle = FlatStyle.Flat,
        BackColor = back,
        ForeColor = C_TXT,
        FlatAppearance = { BorderSize = 0 },
        Cursor = Cursors.Hand,
    };

    private void Log(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        if (_txtLog.TextLength > 60000) _txtLog.Text = _txtLog.Text[^30000..];
        _txtLog.AppendText(line + Environment.NewLine);
    }

    private async Task StartAsync()
    {
        var url = _cmbMode.SelectedIndex == 1
            ? "https://www.binance.com/zh-CN/square"
            : _txtUrl.Text.Trim();

        // 作者主页模式：地址不完整就自动改用「排行榜前 N 名」模式
        if (_cmbMode.SelectedIndex == 0)
        {
            var tail = url.TrimEnd('/');
            bool incomplete = !url.StartsWith("http")
                              || tail.EndsWith("/profile")
                              || tail.EndsWith("/square/profile");

            if (incomplete)
            {
                int n = (int)_numTopN.Value;
                var top = LoadTopAuthors(n);
                if (top.Count > 0)
                {
                    _cmbMode.SelectedIndex = 2;   // 切到排行榜模式
                    Log($"主页地址不完整，自动改用「排行榜前 {n} 名」模式（找到 {top.Count} 位作者）");
                }
                else
                {
                    MessageBox.Show(this,
                        "主页地址不完整，而且排行榜是空的。\n\n请二选一：\n" +
                        "① 填完整的主页地址，例如：\n" +
                        "   https://www.binance.com/zh-CN/square/profile/abab23899\n\n" +
                        "② 先跑一次回测，生成胜率表后再用「高准确率作者」模式",
                        "缺少用户名", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
        }

        // 排行榜模式必须基于回测结果，否则不知道该盯谁
        if (_cmbMode.SelectedIndex == 2 && _stats.Count == 0)
        {
            MessageBox.Show(this,
                "还没有回测结果。\n\n请回主界面：点「🔄 更新行情」→「▶ 运行回测」，再回来盯人。",
                "先回测再盯人", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _collector.Port = (int)_numPort.Value;

        // 端口写错/浏览器重启后端口变了都很常见，这里自动找一次
        if (!await _collector.IsPortAliveAsync())
        {
            Log($"端口 {_collector.Port} 没监听，自动探测…");
            var found = await _collector.DetectBrowserPortAsync();
            if (found is int p)
            {
                _collector.Port = p;
                _numPort.Value = p;
                Log($"找到可用的浏览器端口：{p}");
            }
            else
            {
                Log("没找到任何在监听的浏览器。请先启动浏览器：");
                Log("  · 双击程序目录里的「启动采集浏览器.cmd」");
                Log("  · 或在「采集」窗口点「① 启动浏览器」");
                _lblStatus.Text = "浏览器未就绪";
                return;
            }
        }

        _profileUrl = url;
        _seen.Clear();
        _list.Items.Clear();
        _round = 0;
        _btnStart.Enabled = false;
        _btnStop.Enabled = true;

        // 每个窗口用独立标签页，这样「采集」和「盯人」可以同时跑、互不抢页面
        if (string.IsNullOrEmpty(_collector.TargetId))
        {
            var tabUrl = _cmbMode.SelectedIndex == 1
                ? "https://www.binance.com/zh-CN/square"
                : "https://www.binance.com/zh-CN";
            var tid = await CdpClient.NewTabAsync(_collector.Port, tabUrl);
            if (!string.IsNullOrEmpty(tid))
            {
                _collector.TargetId = tid;
                Log($"已开独立标签：{tid[..Math.Min(8, tid.Length)]}…（与其他窗口互不干扰）");
            }
            else
            {
                Log("没开成独立标签，退回共用页面（和其他窗口可能互相打断）");
            }
        }

        // 组装本次要盯的目标
        _authors.Clear();
        if (_cmbMode.SelectedIndex == 2)
        {
            int topN = (int)_numTopN.Value;
            var top = LoadTopAuthors(topN);
            if (top.Count == 0)
            {
                Log("没找到排行榜作者。先跑一次回测，或确认 data/authors_with_profiles.json 存在。");
                _lblStatus.Text = "缺少作者列表";
                _btnStart.Enabled = true;
                _btnStop.Enabled = false;
                return;
            }
            _authors.AddRange(top);
            Log($"加载排行榜前 {top.Count} 位作者的主页");
            foreach (var (nm, _) in top.Take(5)) Log($"  · {nm}");
            if (top.Count > 5) Log($"  … 还有 {top.Count - 5} 位");
        }
        else if (_cmbMode.SelectedIndex == 3)
        {
            var news = LoadNewsSources();
            if (news.Count == 0)
            {
                Log("没找到新闻源主页。请确认 data/authors_with_profiles.json 里含 Binance News / PANews 等。");
                _lblStatus.Text = "缺少新闻源";
                _btnStart.Enabled = true;
                _btnStop.Enabled = false;
                return;
            }
            _authors.AddRange(news);
            Log($"加载 {news.Count} 个新闻快讯源：");
            foreach (var (nm, _) in news) Log($"  · {nm}");
        }
        else if (_cmbMode.SelectedIndex == 4)
        {
            var custom = LoadWatchList();
            if (custom.Count == 0)
            {
                Log("自定义名单是空的。回主界面 → 排行榜里右键 → 「填入盯人」。");
                _lblStatus.Text = "名单为空";
                _btnStart.Enabled = true;
                _btnStop.Enabled = false;
                return;
            }
            _authors.AddRange(custom);
            Log($"加载自定义名单 {custom.Count} 位作者：");
            foreach (var (nm, _) in custom.Take(10)) Log($"  · {nm}");
            if (custom.Count > 10) Log($"  … 还有 {custom.Count - 10} 位");
        }
        else
        {
            _authors.Add((_cmbMode.SelectedIndex == 1 ? "广场推荐流" : "作者主页", url));
        }

        _cts = new CancellationTokenSource();
        Log("开始循环采集（一轮结束立即开始下一轮，不再按固定间隔）");
        _lblStatus.Text = "循环采集中…";
        _ = LoopAsync(_cts.Token);
    }

    /// <summary>
    /// 按胜率排名取前 N 位作者，并匹配到主页地址。
    /// 优先用主界面当前回测的排行榜（和界面所见完全一致），
    /// 没有时才退回 data/authors_winrate.json。
    /// </summary>
    /// <summary>
    /// 新闻快讯源：从主页库取出这些媒体账号的主页地址。
    /// 它们发的是快讯（Saylor、ETF、交易所公告这类），适合单独盯。
    /// </summary>
    private List<(string Name, string Url)> LoadNewsSources()
    {
        var wanted = new[]
        {
            "Binance News",
            "Odaily星球日报",
            "PANews",
            "吴说区块链",
            "深潮 TechFlow",
            "Foresight_News",
        };

        var result = new List<(string, string)>();
        try
        {
            var dataDir = System.IO.Path.Combine(AppContext.BaseDirectory, "data");
            var profPath = System.IO.Path.Combine(dataDir, "authors_with_profiles.json");
            if (!System.IO.File.Exists(profPath)) return result;

            var by = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(profPath)))
                foreach (var e in doc.RootElement.EnumerateArray())
                    if (e.TryGetProperty("name", out var n) && e.TryGetProperty("url", out var u))
                    {
                        var nm = (n.GetString() ?? "").Trim();
                        var ul = (u.GetString() ?? "").Trim();
                        if (nm.Length > 0 && ul.Length > 0) by[nm] = ul;
                    }

            foreach (var name in wanted)
                if (by.TryGetValue(name, out var url))
                    result.Add((name, url));
        }
        catch (Exception ex)
        {
            Log($"读取新闻源失败：{ex.Message}");
        }
        return result;
    }

    /// <summary>
    /// 自定义名单：读 data/watch_list.json（回测排行榜右键「填入盯人」写入），
    /// 匹配到主页地址后返回。
    /// </summary>
    private List<(string Name, string Url)> LoadWatchList()
    {
        var result = new List<(string, string)>();
        try
        {
            var dataDir = System.IO.Path.Combine(AppContext.BaseDirectory, "data");
            var listPath = System.IO.Path.Combine(dataDir, "watch_list.json");
            var profPath = System.IO.Path.Combine(dataDir, "authors_with_profiles.json");
            if (!System.IO.File.Exists(listPath) || !System.IO.File.Exists(profPath)) return result;

            var names = System.Text.Json.JsonSerializer.Deserialize<List<string>>(
                System.IO.File.ReadAllText(listPath)) ?? new();
            if (names.Count == 0) return result;

            var by = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(profPath)))
                foreach (var e in doc.RootElement.EnumerateArray())
                    if (e.TryGetProperty("name", out var n) && e.TryGetProperty("url", out var u))
                    {
                        var nm = (n.GetString() ?? "").Trim();
                        var ul = (u.GetString() ?? "").Trim();
                        if (nm.Length > 0 && ul.Length > 0) by[nm] = ul;
                    }

            int miss = 0;
            foreach (var raw in names)
            {
                var nm = (raw ?? "").Trim();
                if (nm.Length == 0) continue;
                if (by.TryGetValue(nm, out var url)) result.Add((nm, url));
                else miss++;
            }
            if (miss > 0) Log($"名单里 {miss} 位缺主页（可点「补全主页」补）");
        }
        catch (Exception ex)
        {
            Log($"读取自定义名单失败：{ex.Message}");
        }
        return result;
    }

    private List<(string Name, string Url)> LoadTopAuthors(int topN)
    {
        var result = new List<(string, string)>();
        try
        {
            var dataDir = System.IO.Path.Combine(AppContext.BaseDirectory, "data");
            var profPath = System.IO.Path.Combine(dataDir, "authors_with_profiles.json");
            if (!System.IO.File.Exists(profPath)) return result;

            // 作者名 → 主页地址（去掉首尾空格，两边对得上）
            var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(profPath)))
                foreach (var e in doc.RootElement.EnumerateArray())
                    if (e.TryGetProperty("name", out var n) && e.TryGetProperty("url", out var u))
                    {
                        var nm = (n.GetString() ?? "").Trim();
                        var ul = u.GetString() ?? "";
                        if (nm.Length > 0 && ul.Length > 0) byName[nm] = ul;
                    }

            // 排名来源：优先当前回测结果
            List<(string Author, double Rate, int Samples)> ranked = new();

            if (_stats.Count > 0)
            {
                foreach (var s in _stats)
                    ranked.Add((s.Author, s.Rate, s.Total));
                Log($"排名来源：当前回测结果（{ranked.Count} 位作者）");
            }
            else
            {
                var wrPath = System.IO.Path.Combine(dataDir, "authors_winrate.json");
                if (System.IO.File.Exists(wrPath))
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(wrPath));
                    foreach (var prop in doc.RootElement.EnumerateObject())
                    {
                        var v = prop.Value;
                        double rate = 0; int samples = 0;
                        if (v.TryGetProperty("winrate", out var r) && r.TryGetDouble(out var rv)) rate = rv;
                        if (v.TryGetProperty("samples", out var s) && s.TryGetInt32(out var sv)) samples = sv;
                        ranked.Add((prop.Name, rate, samples));
                    }
                    Log($"排名来源：data/authors_winrate.json（{ranked.Count} 位作者）");
                }
                else
                {
                    var topPath = System.IO.Path.Combine(dataDir, "top_accuracy_authors.json");
                    if (!System.IO.File.Exists(topPath)) return result;
                    using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(topPath));
                    foreach (var e in doc.RootElement.EnumerateArray())
                    {
                        var name = e.TryGetProperty("author", out var a) ? (a.GetString() ?? "") : "";
                        double rate = e.TryGetProperty("accuracy", out var r) && r.TryGetDouble(out var rv) ? rv : 0;
                        int samples = e.TryGetProperty("samples", out var s) && s.TryGetInt32(out var sv) ? sv : 0;
                        if (name.Length > 0) ranked.Add((name, rate, samples));
                    }
                    Log($"排名来源：data/top_accuracy_authors.json（{ranked.Count} 位作者）");
                }
            }

            int missing = 0;
            var missingNames = new List<string>();
            // 取前 topN 名；缺主页的先跳过，后面用下一名补位，保证凑够 topN 个目标
            var all = ranked
                .OrderByDescending(x => x.Rate)
                .ThenByDescending(x => x.Samples)
                .ToList();

            foreach (var (name, _, _) in all.Take(Math.Max(1, topN)))
            {
                if (byName.TryGetValue(name.Trim(), out var url))
                    result.Add((name, url));
                else
                {
                    missing++;
                    missingNames.Add(name);
                }
            }

            // 补位：继续往后找，直到凑满 topN
            if (result.Count < topN)
            {
                int filled = 0;
                foreach (var (name, _, _) in all.Skip(topN))
                {
                    if (result.Count >= topN) break;
                    if (result.Any(x => x.Item1 == name)) continue;
                    if (byName.TryGetValue(name.Trim(), out var url))
                    {
                        result.Add((name, url));
                        filled++;
                    }
                }
                if (filled > 0)
                    Log($"前 {topN} 名里有 {missing} 位缺主页，已用下一名补 {filled} 位，凑满 {result.Count} 个目标");
            }

            if (missing > 0)
            {
                Log($"以下 {missing} 位缺主页（已跳过）：");
                foreach (var nm in missingNames.Take(10)) Log($"  · {nm}");
                if (missingNames.Count > 10) Log($"  … 还有 {missingNames.Count - 10} 位");
            }
        }
        catch (Exception ex)
        {
            Log($"读取排行榜失败：{ex.Message}");
        }
        return result;
    }

    /// <summary>核心循环：一个目标采完立刻下一个，一轮结束立刻下一轮。</summary>
    private async Task LoopAsync(CancellationToken ct)
    {
        // 每个目标各自记录「上一次是否已经滚到底」——底了就重新加载一次
        var needReload = _authors.ToDictionary(a => a.Url, _ => true);

        try
        {
            while (!ct.IsCancellationRequested)
            {
                _round++;

                // 每轮开始前刷新一次自定义名单：新加的人当轮就跟上，
                // 这样名单 5 位 + 新增 1 位 = 下一轮就是 6 个目标
                if (_cmbMode.SelectedIndex == 4)
                    AppendNewFromWatchList(needReload);

                Log($"===== 第 {_round} 轮开始（{_authors.Count} 个目标）=====");

                // 用索引遍历，方便中途 Count 变大时继续跑
                for (int idx = 0; idx < _authors.Count; idx++)
                {
                    if (ct.IsCancellationRequested) break;

                    var (name, url) = _authors[idx];
                    Log($"  → [{idx + 1}/{_authors.Count}] {name}");
                    try
                    {
                        bool reload = needReload.TryGetValue(url, out var r) && r;
                        // 采集窗口多滚几屏，多抓些历史帖；盯人窗口只抓最新
                        int scrolls = _isCollectMode ? 4 : 1;
                        var posts = await _collector.CollectAuthorPostsAsync(
                            url, scrolls, _ => { }, ct, navigate: reload);

                        int added = HandlePosts(name, posts);
                        // 本轮没新数据 → 说明滚到底了，下一轮重新加载页面
                        needReload[url] = added == 0;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { Log($"  {name} 抓取失败：{ex.Message}"); }
                }

                if (ct.IsCancellationRequested) break;
                Log($"===== 第 {_round} 轮结束，立即开始下一轮 =====");
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (InvokeRequired) BeginInvoke(() => { _btnStart.Enabled = true; _btnStop.Enabled = false; _lblStatus.Text = "已停止"; });
        }
    }

    /// <summary>
    /// 运行中动态追加：重新读 watch_list.json，把新加的作者塞进当前 _authors，
    /// 这样不用停掉盯人也能立刻生效。
    /// </summary>
    private void AppendNewFromWatchList(Dictionary<string, bool> needReload)
    {
        try
        {
            var fresh = LoadWatchList();
            var existUrls = new HashSet<string>(_authors.Select(a => a.Url), StringComparer.OrdinalIgnoreCase);
            var existNames = new HashSet<string>(_authors.Select(a => a.Name.Trim()), StringComparer.OrdinalIgnoreCase);

            var newOnes = fresh
                .Where(x => !existUrls.Contains(x.Url) && !existNames.Contains(x.Name.Trim()))
                .ToList();
            if (newOnes.Count == 0) return;

            foreach (var (nm, url) in newOnes) needReload[url] = true;
            _authors.AddRange(newOnes);

            Log($"★ 名单有更新：新增 {newOnes.Count} 位作者，已加入本轮末尾");
            foreach (var (nm, _) in newOnes) Log($"  + {nm}");
            Log($"  当前目标数：{_authors.Count}");
        }
        catch (Exception ex)
        {
            Log($"追加名单出错：{ex.Message}");
        }
    }

    /// <summary>
    /// 处理一批抓到的帖子：去重、插列表、语音。返回新增条数。
    /// 广场采集（推荐流）全量收、不限时间；
    /// 盯人（作者主页）只收「只看近 N 分钟内」的，避免历史帖刷屏。
    /// </summary>
    private int HandlePosts(string source, List<AuthorPost> posts)
    {
        var now = DateTime.UtcNow;
        bool isFeedMode = _cmbMode.SelectedIndex == 1;   // 广场模式不限时间
        double maxAge = (double)_numMaxAge.Value;
        var fresh = new List<AuthorPost>();
        int skippedOld = 0;

        foreach (var p in posts)
        {
            if (!_seen.Add(p.Key)) continue;   // 见过的直接跳

            bool ok;
            if (isFeedMode || maxAge <= 0)
            {
                ok = true;   // 广场模式 / 0 = 不限时间，全部收
            }
            else
            {
                ok = p.PublishedAt is DateTime dt
                     && (now - dt).TotalMinutes >= 0
                     && (now - dt).TotalMinutes <= maxAge;
            }

            if (ok) fresh.Add(p);
            else skippedOld++;
        }

        if (skippedOld > 0)
            Log($"[{source}] 跳过 {skippedOld} 条历史帖（超过 {maxAge:0} 分钟）");

        if (fresh.Count == 0) return 0;

        if (InvokeRequired)
        {
            BeginInvoke(() => InsertAndSpeak(source, fresh));
        }
        else
        {
            InsertAndSpeak(source, fresh);
        }
        return fresh.Count;
    }

    private void InsertAndSpeak(string source, List<AuthorPost> fresh)
    {
        var now = DateTime.UtcNow;
        var newest = new List<AuthorPost>();   // 10 分钟内的新帖

        foreach (var p in fresh.OrderByDescending(x => x.PublishedAt ?? DateTime.MinValue))
        {
            double maxAge = (double)_numMaxAge.Value;
            bool inRange = maxAge <= 0
                           || (p.PublishedAt is DateTime dt0
                               && (now - dt0).TotalMinutes >= 0
                               && (now - dt0).TotalMinutes <= maxAge);
            if (inRange) newest.Add(p);

            // 「新帖」高亮/语音固定按 10 分钟算，不受「只看近」影响
            bool isNew = p.PublishedAt is DateTime dt1
                         && (now - dt1).TotalMinutes is >= 0 and <= 10;

            var item = new ListViewItem(p.Author) { ForeColor = C_TXT };
            item.SubItems.Add(WinrateText(p.Author));
            item.SubItems.Add(p.TimeText);
            item.SubItems.Add(p.DirectionLabel);
            item.SubItems.Add(string.IsNullOrEmpty(p.Symbols) ? p.Symbol : p.Symbols);
            item.SubItems.Add(p.PositionText);
            item.SubItems.Add(p.Text.Replace('\n', ' '));

            // 胜率着色：≥60% 绿，<40% 红（优先用当前回测结果）
            var statHit = _stats.FirstOrDefault(s =>
                string.Equals(s.Author.Trim(), p.Author.Trim(), StringComparison.OrdinalIgnoreCase));
            if (statHit.Author is not null && statHit.Total > 0)
            {
                item.SubItems[1].ForeColor = statHit.Rate >= 60 ? C_GREEN
                    : statHit.Rate < 40 ? C_RED
                    : C_DIM;
            }
            else if (_winrate.TryGetValue(p.Author, out var w))
            {
                item.SubItems[1].ForeColor = w.Rate >= 60 ? C_GREEN
                    : w.Rate < 40 ? C_RED
                    : C_DIM;
            }
            if (p.Direction > 0) item.SubItems[3].ForeColor = C_GREEN;
            else if (p.Direction < 0) item.SubItems[3].ForeColor = C_RED;

            // 10 分钟内的新帖：整行高亮
            if (isNew)
            {
                item.BackColor = Color.FromArgb(38, 78, 52);   // 深绿底
                item.ForeColor = Color.FromArgb(235, 255, 240);
                item.SubItems[2].Text = $"{p.TimeText} 🆕";
                item.SubItems[2].ForeColor = Color.FromArgb(120, 255, 160);
                item.SubItems[2].Font = new Font("微软雅黑", 9f, FontStyle.Bold);
            }

            item.Tag = p.Key;
            _postMap[p.Key] = p;
            _list.Items.Insert(0, item);
        }

        Log($"[{source}] 发现 {fresh.Count} 条新帖" + (newest.Count > 0 ? $"，其中 {newest.Count} 条在 10 分钟内" : ""));
        _lblStatus.Text = $"循环采集中 · 累计 {_seen.Count} 条 · 最近更新 {DateTime.Now:HH:mm:ss}";

        SavePosts(fresh);

        // 只有 10 分钟内的新帖才播报（广场模式默认不播）
        bool isFeedMode = _cmbMode.SelectedIndex == 1;
        if (_chkVoice.Checked && !isFeedMode && newest.Count > 0)
        {
            var p = newest.OrderByDescending(x => x.PublishedAt ?? DateTime.MinValue).First();
            var dir = p.Direction > 0 ? "看涨" : p.Direction < 0 ? "看跌" : "没方向";
            var coin = string.IsNullOrEmpty(p.Symbol) ? "" : p.Symbol + " ";
            var pos = string.IsNullOrEmpty(p.PositionText) ? "" : p.PositionText + "，";
            var body = p.Text.Length > 60 ? p.Text[..60] : p.Text;
            Speech.Speak($"{p.Author} 刚刚发了新帖，{pos}{coin}{dir}。{body}");
        }
    }

    /// <summary>把 PascalCase 转成 snake_case，和现有数据文件格式保持一致。</summary>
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

    /// <summary>双击一行：弹出详情窗（带「查看原文」按钮）。</summary>
    private void ShowDetail()
    {
        if (_list.SelectedItems.Count == 0) return;
        var item = _list.SelectedItems[0];

        if (item.Tag is string key && _postMap.TryGetValue(key, out var p))
        {
            using var dlg = new PredictionDetailForm(p);
            dlg.ShowDialog(this);
            return;
        }

        MessageBox.Show(this, item.SubItems[6].Text, "内容", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private static readonly System.Text.Json.JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = new SnakeCasePolicy(),
        IncludeFields = true,       // Prediction 用的是 public 字段，不是属性
        WriteIndented = true,
    };

    /// <summary>
    /// 归一化正文：去空白、去数字。
    /// 币安帖子里的价格/盈亏数字每轮都在变，但文字骨架不变，靠这个才能识别重复。
    /// </summary>
    private static string NormText(string text)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(text ?? "", @"[\s\u3000]+", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"[\d,.]+", "");
        return s;
    }

    /// <summary>
    /// 帖子指纹：作者 + 发布时间 + 正文前 20 字（去空白）。
    /// 同一帖子可能一次只抓到标题、一次抓到全文，用这个能认出来。
    /// </summary>
    private static string PostFingerprint(string author, DateTime publishedAt, string text)
    {
        var flat = System.Text.RegularExpressions.Regex.Replace(text ?? "", @"[\s\u3000]+", "");
        var head = flat.Length > 20 ? flat[..20] : flat;
        return author + "|" + publishedAt.ToString("yyyy-MM-dd HH") + "|" + head;
    }

    /// <summary>把盯盘抓到的新帖追加到 data/binance_watch.json，供主界面回测。</summary>
    private void SavePosts(List<AuthorPost> fresh)
    {
        try
        {
            var dir = System.IO.Path.Combine(AppContext.BaseDirectory, "data");
            System.IO.Directory.CreateDirectory(dir);
            var path = System.IO.Path.Combine(dir, "binance_watch.json");

            List<Prediction> list = new();
            if (System.IO.File.Exists(path))
            {
                try
                {
                    list = System.Text.Json.JsonSerializer.Deserialize<List<Prediction>>(
                        System.IO.File.ReadAllText(path), JsonOpts) ?? new();
                }
                catch { list = new(); }
            }

            // 去重：有帖子 ID 用 ID；没有则用「作者+小时+正文前20字」，
            // 这样同一帖子只抓到标题、下一次抓到全文也能认出来。
            var seen = new HashSet<string>(
                list.Select(p => string.IsNullOrEmpty(p.Url)
                    ? PostFingerprint(p.Author, p.PublishedAt, p.Text)
                    : p.Url));
            int added = 0;
            foreach (var a in fresh)
            {
                if (a.Direction == 0) continue;      // 无方向的不能回测，不入库

                var pub = a.PublishedAt ?? DateTime.UtcNow;
                var url = string.IsNullOrEmpty(a.PostId)
                    ? ""
                    : $"https://www.binance.com/zh-CN/square/post/{a.PostId}";
                var key = string.IsNullOrEmpty(url)
                    ? PostFingerprint(a.Author, pub, a.Text)
                    : url;
                if (!seen.Add(key)) continue;

                // 正文里提到的所有币种（$CL、$BZ 这类都认）
                var symbols = SquareCollector.ExtractAllSymbols(a.Text);
                if (symbols.Count == 0 && !string.IsNullOrEmpty(a.Symbol))
                    symbols.Add(a.Symbol);

                list.Add(new Prediction
                {
                    Author = a.Author,
                    Platform = "binance-watch",
                    PublishedAt = pub,
                    Symbol = symbols.Count > 0 ? symbols[0] : "BTCUSDT",
                    Symbols = string.Join(",", symbols),
                    Direction = a.Direction,
                    TargetPrice = 0,
                    HorizonHours = 24,
                    Text = a.Text,
                    Url = url,
                });
                added++;
            }

            if (added == 0) return;
            list.Sort((x, y) => x.PublishedAt.CompareTo(y.PublishedAt));
            System.IO.File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(list, JsonOpts));
            Log($"→ 已存入数据源：新增 {added} 条（累计 {list.Count} 条）");

            // 顺手把「作者 → 主页」存进主页库，以后盯人就不用再手动补了
            SaveAuthorProfiles(fresh);
        }
        catch (Exception ex)
        {
            Log($"保存失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 采集时抓到的作者主页地址，合并进 data/authors_with_profiles.json。
    /// 只加新作者，已有的不覆盖（避免把好好的链接改坏）。
    /// </summary>
    private void SaveAuthorProfiles(List<AuthorPost> fresh)
    {
        try
        {
            var dir = System.IO.Path.Combine(AppContext.BaseDirectory, "data");
            var path = System.IO.Path.Combine(dir, "authors_with_profiles.json");
            if (!System.IO.File.Exists(path)) return;

            var withUrl = fresh
                .Where(p => !string.IsNullOrWhiteSpace(p.AuthorUrl)
                            && p.AuthorUrl.Contains("/square/profile/", StringComparison.Ordinal)
                            && !string.IsNullOrWhiteSpace(p.Author))
                .GroupBy(p => p.Author.Trim())
                .Select(g => g.First())
                .ToList();
            if (withUrl.Count == 0) return;

            string raw;
            try { raw = System.IO.File.ReadAllText(path); }
            catch { return; }

            using var doc = System.Text.Json.JsonDocument.Parse(raw);
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in doc.RootElement.EnumerateArray())
                if (e.TryGetProperty("name", out var n))
                {
                    var nm = (n.GetString() ?? "").Trim();
                    if (nm.Length > 0) existing.Add(nm);
                }

            var toAdd = withUrl.Where(p => !existing.Contains(p.Author.Trim())).ToList();
            if (toAdd.Count == 0) return;

            // 用文本方式追加，保留原文件格式
            var trimmed = raw.TrimEnd();
            var insertPos = trimmed.LastIndexOf(']');
            if (insertPos < 0) return;

            var sb = new System.Text.StringBuilder();
            sb.Append(trimmed[..insertPos].TrimEnd());
            if (!sb.ToString().TrimEnd().EndsWith('['))
                sb.Append(',');
            sb.Append('\n');
            for (int i = 0; i < toAdd.Count; i++)
            {
                var nm = System.Text.Json.JsonSerializer.Serialize(toAdd[i].Author.Trim());
                var ul = System.Text.Json.JsonSerializer.Serialize(toAdd[i].AuthorUrl);
                sb.Append($"  {{\"name\": {nm}, \"url\": {ul}}}");
                if (i < toAdd.Count - 1) sb.Append(',');
                sb.Append('\n');
            }
            sb.Append("]\n");
            System.IO.File.WriteAllText(path, sb.ToString());

            Log($"→ 已补 {toAdd.Count} 位作者主页到主页库");
        }
        catch { /* 主页库更新失败不影响主流程 */ }
    }

    /// <summary>
    /// 自动补全缺失的作者主页：
    /// 从当前排行榜前 N 名里找出没有主页的，逐个用币安搜索页搜出来，写回主页库。
    /// </summary>
    private async Task FillMissingProfilesAsync()
    {
        if (_btnFillProfiles.Tag as string == "busy") return;

        _btnFillProfiles.Tag = "busy";
        var oldText = _btnFillProfiles.Text;
        _btnFillProfiles.Text = "补全中…";
        _btnFillProfiles.Enabled = false;

        try
        {
            int topN = (int)_numTopN.Value;
            var ranked = _stats
                .OrderByDescending(x => x.Rate)
                .ThenByDescending(x => x.Total)
                .Take(Math.Max(1, topN))
                .ToList();

            if (ranked.Count == 0)
            {
                Log("没有回测结果，无法确定要补谁。先跑一次回测。");
                return;
            }

            var dataDir = System.IO.Path.Combine(AppContext.BaseDirectory, "data");
            var profPath = System.IO.Path.Combine(dataDir, "authors_with_profiles.json");
            if (!System.IO.File.Exists(profPath))
            {
                Log($"找不到主页库：{profPath}");
                return;
            }

            var byName = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(profPath)))
                foreach (var e in doc.RootElement.EnumerateArray())
                    if (e.TryGetProperty("name", out var n) && e.TryGetProperty("url", out var u))
                    {
                        var nm = (n.GetString() ?? "").Trim();
                        var ul = u.GetString() ?? "";
                        if (nm.Length > 0 && ul.Length > 0) byName.Add(nm);
                    }

            var missing = ranked
                .Where(x => !byName.Contains(x.Author.Trim()))
                .Select(x => x.Author.Trim())
                .Distinct()
                .ToList();

            if (missing.Count == 0)
            {
                Log($"前 {topN} 名全部有主页，不用补。");
                return;
            }

            // 端口没通就先探测
            if (!await _collector.IsPortAliveAsync(_collector.Port))
            {
                var found = await _collector.DetectBrowserPortAsync();
                if (found is int pp) { _collector.Port = pp; _numPort.Value = pp; }
                else { Log("浏览器没起来，无法搜索主页。"); return; }
            }

            Log($"前 {topN} 名里缺主页 {missing.Count} 位，开始逐个搜索…");

            var found2 = new List<(string Name, string Url)>();
            int i = 0;
            foreach (var name in missing)
            {
                i++;
                Log($"  [{i}/{missing.Count}] 搜索 {name} …");
                string? url = null;
                try { url = await _collector.SearchAuthorProfileAsync(name); }
                catch (Exception ex) { Log($"    出错：{ex.Message}"); }

                if (!string.IsNullOrWhiteSpace(url))
                {
                    found2.Add((name, url!));
                    Log($"    ✓ {url}");
                }
                else
                {
                    Log("    ✗ 没搜到");
                }
            }

            if (found2.Count == 0)
            {
                Log("一个都没搜到。");
                return;
            }

            // 写回主页库
            try
            {
                var raw = System.IO.File.ReadAllText(profPath).TrimEnd();
                var insertPos = raw.LastIndexOf(']');
                if (insertPos < 0) return;

                var sb = new System.Text.StringBuilder();
                sb.Append(raw[..insertPos].TrimEnd());
                if (!sb.ToString().TrimEnd().EndsWith('[')) sb.Append(',');
                sb.Append('\n');
                for (int k = 0; k < found2.Count; k++)
                {
                    var nm = System.Text.Json.JsonSerializer.Serialize(found2[k].Name);
                    var ul = System.Text.Json.JsonSerializer.Serialize(found2[k].Url);
                    sb.Append($"  {{\"name\": {nm}, \"url\": {ul}}}");
                    if (k < found2.Count - 1) sb.Append(',');
                    sb.Append('\n');
                }
                sb.Append("]\n");
                System.IO.File.WriteAllText(profPath, sb.ToString());

                Log($"✅ 补全完成：{found2.Count}/{missing.Count} 位已写入主页库");
                Log("   下次点「开始监控」，这些人就能被盯到了。");
            }
            catch (Exception ex)
            {
                Log($"写主页库失败：{ex.Message}");
            }
        }
        catch (Exception ex)
        {
            Log($"补全主页出错：{ex.Message}");
        }
        finally
        {
            _btnFillProfiles.Tag = null;
            _btnFillProfiles.Text = oldText;
            _btnFillProfiles.Enabled = true;
        }
    }

    private void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _btnStart.Enabled = true;
        _btnStop.Enabled = false;
        _lblStatus.Text = "已停止";
        Log("已停止监控");
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _cts?.Cancel();
        base.OnFormClosing(e);
    }
}
