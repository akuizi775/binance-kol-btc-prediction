using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PredictionBacktester;

/// <summary>Dark desktop UI: grade KOL predictions and rank authors by accuracy.</summary>
public sealed class MainForm : Form
{
    private static readonly Color C_BG = Color.FromArgb(13, 17, 23);
    private static readonly Color C_PANEL = Color.FromArgb(22, 27, 34);
    private static readonly Color C_LINE = Color.FromArgb(48, 54, 61);
    private static readonly Color C_TXT = Color.FromArgb(230, 237, 243);
    private static readonly Color C_DIM = Color.FromArgb(139, 148, 158);
    private static readonly Color C_GREEN = Color.FromArgb(63, 185, 80);
    private static readonly Color C_RED = Color.FromArgb(248, 81, 73);
    private static readonly Color C_BLUE = Color.FromArgb(88, 166, 255);
    private static readonly Color C_YELLOW = Color.FromArgb(210, 153, 34);

    private ComboBox _cmbPreset = null!;
    private TextBox _txtPredPath = null!, _txtCandlePath = null!;
    private NumericUpDown _numMinSamples = null!, _numHorizon = null!;
    private Button _btnRun = null!, _btnExport = null!, _btnTemplate = null!, _btnPickPred = null!,
                   _btnPickCandle = null!, _btnCollect = null!, _btnWatchlist = null!, _btnTrack = null!,
                   _btnRefreshCandles = null!;
    private DataGridView _gridAuthors = null!, _gridDetail = null!;
    private Label _lblLatestTitle = null!, _lblLatestMeta = null!, _lblLatestText = null!,
                  _lblLatestVerdict = null!;
    private TextBox _log = null!;
    private Label _status = null!;

    private readonly List<AuthorStat> _stats = new();
    private List<Bar> _bars = new();
    private List<PredictionOutcome> _outcomes = new();
    private AuthorStat? _selected;
    private SplitContainer _split = null!;

    public MainForm()
    {
        Text = "预测回测器 · 交易所 KOL 预测准确率 ｜ 学习交流 QQ1515236183 微信akuizi775 飞机@akuizi775";
        Size = new Size(1320, 904);
        MinimumSize = new Size(1100, 744);
        BackColor = C_BG;
        ForeColor = C_TXT;
        Font = new Font("Microsoft YaHei UI", 9f);
        StartPosition = FormStartPosition.CenterScreen;
        BuildUi();
        LoadDefaults();
    }

    private void LoadDefaults()
    {
        _txtPredPath.Text = Market.DefaultPredictionsPath();
        _txtCandlePath.Text = Market.DefaultCandlesPath();
        Log($"演示预测：{Market.DefaultPredictionsPath()}");
        Log($"内置行情：{Market.DefaultCandlesPath()}");
        Log("公开版不含真实用户采集数据与浏览器登录态；真实数据请用「采集」自行获取。");
    }

    // ------------------------------------------------------------------ UI
    private void BuildUi()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            BackColor = C_BG,
            Padding = new Padding(12),
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 92f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 110f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 26f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 24f));

        root.Controls.Add(BuildToolbar(), 0, 0);
        root.Controls.Add(BuildCenter(), 0, 1);
        root.Controls.Add(BuildLog(), 0, 2);
        root.Controls.Add(BuildStatus(), 0, 3);
        root.Controls.Add(BuildContact(), 0, 4);
        Controls.Add(root);
    }

    private Panel BuildToolbar()
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = C_PANEL, Padding = new Padding(10) };
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoScroll = true,
        };

        _cmbPreset = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 170,
            BackColor = Color.FromArgb(30, 36, 45),
            ForeColor = C_TXT,
        };
        BuildPresetItems();
        _cmbPreset.SelectedIndex = 6;   // 默认：虚构演示（公开版不含真实采集数据）
        _cmbPreset.SelectedIndexChanged += (_, _) =>
        {
            if (_txtPredPath is null || _btnPickPred is null) return;   // 控件还没建好
            bool custom = _cmbPreset.SelectedIndex == 7;
            _txtPredPath.Enabled = custom;
            _btnPickPred.Enabled = custom;
            _txtPredPath.Text = _cmbPreset.SelectedIndex switch
            {
                0 => "（广场全量 + 盯盘积累，自动合并）",
                1 => Market.DefaultBinancePath(),
                2 => Path.Combine(Market.DataDir(), "binance_positions_as_preds.json"),
                3 => Path.Combine(Market.DataDir(), "binance_top_authors_all.json"),
                4 => Path.Combine(Market.DataDir(), "binance_watch.json"),
                5 => Market.DefaultRealtimePath(),
                6 => Market.DefaultPredictionsPath(),
                _ => _txtPredPath.Text,
            };
        };

        _txtPredPath = MakeText("", 250);
        _txtCandlePath = MakeText("", 250);
        _btnPickPred = MakeButton("...", C_PANEL, 30);
        _btnPickPred.Click += (_, _) => PickFile(_txtPredPath, "预测文件|*.json;*.csv|所有文件|*.*");
        _btnPickCandle = MakeButton("...", C_PANEL, 30);
        _btnPickCandle.Click += (_, _) => PickFile(_txtCandlePath, "行情 CSV|*.csv|所有文件|*.*");

        _numMinSamples = new NumericUpDown
        {
            Minimum = 1, Maximum = 50, Value = 1, Width = 55,
            BackColor = Color.FromArgb(30, 36, 45), ForeColor = C_TXT,
            BorderStyle = BorderStyle.FixedSingle,
        };

        _numHorizon = new NumericUpDown
        {
            Minimum = 1, Maximum = 720, Value = 6, Width = 60,
            BackColor = Color.FromArgb(30, 36, 45), ForeColor = C_TXT,
            BorderStyle = BorderStyle.FixedSingle,
            Increment = 4,
        };

        _btnRun = MakeButton("▶  运行回测", C_BLUE, 120);
        _btnRun.Click += async (_, _) => await RunAsync();

        _btnExport = MakeButton("💾  导出结果", C_PANEL, 110);
        _btnExport.FlatAppearance.BorderColor = C_LINE;
        _btnExport.Click += (_, _) => ExportResults();

        _btnTemplate = MakeButton("模板 CSV", C_PANEL, 90);
        _btnTemplate.FlatAppearance.BorderColor = C_LINE;
        _btnTemplate.Click += (_, _) => WriteTemplate();

        _btnRefreshCandles = MakeButton("🔄  更新行情", Color.FromArgb(40, 130, 90), 120);
        _btnRefreshCandles.Height = 30;
        _btnRefreshCandles.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        _btnRefreshCandles.Click += async (_, _) => await RefreshCandlesAsync();

        _btnCollect = MakeButton("🌐  采集", C_YELLOW, 100);
        _btnCollect.Height = 30;
        _btnCollect.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        _btnCollect.Click += (_, _) => OpenCollector();

        _btnTrack = MakeButton("👁  盯人", Color.FromArgb(120, 80, 200), 90);
        _btnTrack.Height = 30;
        _btnTrack.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        _btnTrack.Click += (_, _) => OpenTracker();

        _btnWatchlist = MakeButton("⭐  关注名单", C_PANEL, 110);
        _btnWatchlist.FlatAppearance.BorderColor = C_LINE;
        _btnWatchlist.Click += (_, _) => GenerateWatchlist();

        void Add(Control c, string? label = null)
        {
            if (label is not null)
                flow.Controls.Add(new Label
                {
                    Text = label, AutoSize = true, ForeColor = C_DIM,
                    Padding = new Padding(6, 6, 2, 0),
                });
            flow.Controls.Add(c);
        }

        Add(_cmbPreset, "数据源");
        Add(_btnCollect);
        Add(_btnTrack);
        Add(_btnRun);
        Add(_txtPredPath, "预测文件");
        Add(_btnPickPred);
        Add(_txtCandlePath, "行情 CSV");
        Add(_btnPickCandle);
        Add(_numMinSamples, "最低样本");
        Add(_numHorizon, "窗口(h)");
        Add(_btnWatchlist);
        Add(_btnExport);
        Add(_btnTemplate);
        Add(_btnRefreshCandles);

        p.Controls.Add(flow);
        return p;
    }

    private Control BuildCenter()
    {
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            BackColor = C_LINE,
            SplitterWidth = 6,
        };
        _split = split;
        Shown += (_, _) =>
        {
            int w = split.Width;
            int desired = Math.Max(420, Math.Min(640, w - 660));
            try
            {
                split.SplitterDistance = desired;
                split.Panel1MinSize = 380;
                split.Panel2MinSize = 560;
            }
            catch
            {
                // keep default layout if the window is unusually small
            }
        };

        // ---- left: leaderboard
        var left = new Panel { Dock = DockStyle.Fill, BackColor = C_PANEL, Padding = new Padding(10) };
        var leftTitle = new Label
        {
            Text = "作者排行榜 · 按准确率排序",
            Dock = DockStyle.Top, Height = 26, ForeColor = C_DIM,
            Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold),
        };
        _gridAuthors = MakeGrid();
        _gridAuthors.Columns.AddRange(
            Col("rank", "#", 4),
            Col("author", "作者", 18, left: true),
            Col("platform", "平台", 10, left: true),
            Col("total", "样本", 8),
            Col("correct", "正确", 8),
            Col("rate", "准确率", 11),
            Col("avg", "平均收益", 12),
            Col("last", "最近预测", 16, left: true));
        _gridAuthors.SelectionChanged += (_, _) => OnAuthorSelected();

        // 右键菜单：把这几个作者填进盯人名单
        var authorMenu = new ContextMenuStrip();
        var miFill = new ToolStripMenuItem("填入盯人（选中的作者）");
        miFill.Click += (_, _) => FillTrackerFromSelection();
        authorMenu.Items.Add(miFill);
        var miClear = new ToolStripMenuItem("清空盯人名单");
        miClear.Click += (_, _) => ClearTrackerList();
        authorMenu.Items.Add(new ToolStripSeparator());
        authorMenu.Items.Add(miClear);
        _gridAuthors.ContextMenuStrip = authorMenu;

        left.Controls.Add(_gridAuthors);
        left.Controls.Add(leftTitle);

        // ---- right: latest prediction + detail
        var right = new Panel { Dock = DockStyle.Fill, BackColor = C_BG };

        var latest = new Panel
        {
            Dock = DockStyle.Top,
            Height = 150,
            BackColor = C_PANEL,
            Padding = new Padding(14),
        };
        _lblLatestTitle = new Label
        {
            Dock = DockStyle.Top, Height = 22, ForeColor = C_TXT,
            Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold),
            Text = "最新预测：",
        };
        _lblLatestMeta = new Label
        {
            Dock = DockStyle.Top, Height = 22, ForeColor = C_DIM,
            Font = new Font("Microsoft YaHei UI", 9f),
        };
        _lblLatestVerdict = new Label
        {
            Dock = DockStyle.Top, Height = 22, ForeColor = C_YELLOW,
            Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold),
        };
        _lblLatestText = new Label
        {
            Dock = DockStyle.Fill, ForeColor = C_TXT,
            Font = new Font("Microsoft YaHei UI", 9.5f),
            Text = "",
        };
        latest.Controls.Add(_lblLatestText);
        latest.Controls.Add(_lblLatestVerdict);
        latest.Controls.Add(_lblLatestMeta);
        latest.Controls.Add(_lblLatestTitle);

        _gridDetail = MakeGrid();
        _gridDetail.Columns.AddRange(
            Col("time", "时间", 14, left: true),
            Col("dir", "方向", 7),
            Col("win", "窗口", 7),
            Col("entry", "入场", 11),
            Col("exit", "出场", 11),
            Col("ret", "收益", 10),
            Col("result", "结果", 10),
            Col("text", "原文", 32, left: true));

        right.Controls.Add(_gridDetail);
        right.Controls.Add(latest);

        _gridDetail.CellDoubleClick += (_, e) => ShowPredictionDetail(e.RowIndex);

        split.Panel1.Controls.Add(left);
        split.Panel2.Controls.Add(right);
        return split;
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
            Text = "就绪 · 点「运行回测」开始验证预测",
            ForeColor = C_DIM,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        return _status;
    }

    private Control BuildContact()
    {
        var lbl = new Label
        {
            Dock = DockStyle.Fill,
            Text = "学习交流  ·  QQ 1515236183   |   微信 akuizi775   |   飞机（Telegram）@akuizi775",
            ForeColor = C_BLUE,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            Font = new Font("Microsoft YaHei UI", 9f),
        };
        return lbl;
    }

    // ------------------------------------------------------------- helpers
    private static DataGridView MakeGrid()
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
            AllowUserToResizeRows = false,
        };
        g.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(30, 36, 45);
        g.ColumnHeadersDefaultCellStyle.ForeColor = C_DIM;
        g.ColumnHeadersDefaultCellStyle.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        g.ColumnHeadersDefaultCellStyle.SelectionBackColor = Color.FromArgb(30, 36, 45);
        g.ColumnHeadersHeight = 32;
        g.DefaultCellStyle.BackColor = C_PANEL;
        g.DefaultCellStyle.ForeColor = C_TXT;
        g.DefaultCellStyle.SelectionBackColor = Color.FromArgb(38, 79, 120);
        g.DefaultCellStyle.SelectionForeColor = C_TXT;
        g.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(18, 22, 28);
        return g;
    }

    private static DataGridViewTextBoxColumn Col(string name, string header, int weight, bool left = false)
    {
        var c = new DataGridViewTextBoxColumn
        {
            Name = name,
            HeaderText = header,
            FillWeight = weight,
            DefaultCellStyle = new DataGridViewCellStyle
            {
                Alignment = left ? DataGridViewContentAlignment.MiddleLeft : DataGridViewContentAlignment.MiddleRight,
            },
        };
        return c;
    }

    private static TextBox MakeText(string text, int width) => new()
    {
        Text = text, Width = width,
        BackColor = Color.FromArgb(30, 36, 45), ForeColor = C_TXT,
        BorderStyle = BorderStyle.FixedSingle,
    };

    private static Button MakeButton(string text, Color back, int width) => new()
    {
        Text = text, Width = width, Height = 28,
        BackColor = back, ForeColor = C_TXT,
        FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
        Font = new Font("Microsoft YaHei UI", 9f),
    };

    private void Log(string text)
    {
        _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {text}{Environment.NewLine}");
    }

    private void PickFile(TextBox target, string filter)
    {
        using var dlg = new OpenFileDialog { Filter = filter };
        if (dlg.ShowDialog(this) == DialogResult.OK) target.Text = dlg.FileName;
    }

    // ---------------------------------------------------------------- run
    private async Task RunAsync(List<Prediction>? provided = null)
    {
        _btnRun.Enabled = false;
        _btnRun.Text = "回测中…";
        _status.Text = "正在加载行情与预测…";
        _log.Clear();

        try
        {
            int preset = _cmbPreset.SelectedIndex;
            string predPath = preset switch
            {
                0 => "（合并）",
                1 => Market.DefaultBinancePath(),
                2 => Path.Combine(Market.DataDir(), "binance_positions_as_preds.json"),
                3 => Path.Combine(Market.DataDir(), "binance_top_authors_all.json"),
                4 => Path.Combine(Market.DataDir(), "binance_watch.json"),
                5 => Market.DefaultRealtimePath(),
                6 => Market.DefaultPredictionsPath(),
                _ => _txtPredPath.Text.Trim(),
            };
            string candlePath = _txtCandlePath.Text.Trim();

            var result = await Task.Run(() =>
            {
                // 加载 BTC 主行情 + data/candles/ 下所有其他币的行情
                var barsBySymbol = new Dictionary<string, List<Bar>>(StringComparer.OrdinalIgnoreCase);
                var btcBars = Market.LoadCsv(candlePath);
                if (btcBars.Count > 0) barsBySymbol["BTCUSDT"] = btcBars;

                var candlesDir = Path.Combine(Market.DataDir(), "candles");
                int extra = 0;
                if (Directory.Exists(candlesDir))
                {
                    foreach (var f in Directory.GetFiles(candlesDir, "*_1h.csv"))
                    {
                        var sym = Path.GetFileName(f).Replace("_1h.csv", "").ToUpperInvariant();
                        if (sym.Length == 0 || barsBySymbol.ContainsKey(sym)) continue;
                        try
                        {
                            var bb = Market.LoadCsv(f);
                            if (bb.Count >= 2) { barsBySymbol[sym] = bb; extra++; }
                        }
                        catch { }
                    }
                }

                var preds = provided ?? (preset == 0
                    ? LoadMerged()
                    : Predictions.LoadFromFile(predPath));

                // 界面上的「窗口(h)」覆盖数据文件里的 horizon_hours
                int horizon = (int)_numHorizon.Value;
                foreach (var p in preds) p.HorizonHours = horizon;

                Log(preset == 0
                    ? $"数据源：广场全量 + 盯盘积累合并 → {preds.Count} 条（窗口 {horizon}h）"
                    : $"数据源：{Path.GetFileName(predPath)} → {preds.Count} 条（窗口 {horizon}h）");
                Log($"行情：BTC {btcBars.Count} 根 + 其他 {extra} 个币");

                var outcomes = Evaluator.Evaluate(preds, barsBySymbol, out var warnings, "BTCUSDT");
                var stats = Evaluator.Aggregate(outcomes);
                return (btcBars, barsBySymbol, preds, outcomes, stats, warnings);
            });

            _bars = result.btcBars;
            _outcomes = result.outcomes;
            _stats.Clear();
            _stats.AddRange(result.stats);

            // 已打开的采集/盯人窗口同步最新排行榜（不用重开窗口）
            var snapshot = StatsSnapshot();
            if (_collectForm is { IsDisposed: false }) _collectForm.UpdateStats(snapshot);
            if (_trackForm is { IsDisposed: false }) _trackForm.UpdateStats(snapshot);

            Log($"行情：{Path.GetFileName(candlePath)} · {_bars.Count} 根 K 线 · " +
                $"{_bars[0].Time:yyyy-MM-dd HH:mm} → {_bars[^1].Time:yyyy-MM-dd HH:mm}");
            Log($"预测：{result.preds.Count} 条 · {_stats.Count} 位作者");
            foreach (var w in result.warnings) Log($"! {w}");

            FillLeaderboard();
            SelectBestAuthor();
            UpdateStatus();
        }
        catch (Exception ex)
        {
            Log($"错误：{ex.Message}");
            _status.Text = "运行失败，详见日志";
            MessageBox.Show(this, ex.Message, "回测失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _btnRun.Enabled = true;
            _btnRun.Text = "▶  运行回测";
        }
    }

    private void FillLeaderboard()
    {
        _gridAuthors.Rows.Clear();
        int minSamples = (int)_numMinSamples.Value;

        for (int i = 0; i < _stats.Count; i++)
        {
            var s = _stats[i];
            var row = _gridAuthors.Rows[_gridAuthors.Rows.Add(
                i + 1,
                s.Author,
                Predictions.PlatformLabel(s.Platform),
                s.Total,
                s.Correct,
                $"{s.HitRate * 100:0.0}%",
                $"{s.AvgReturn:+0.00;-0.00;0.00}%",
                s.LastPublished.ToString("MM-dd HH:mm"))];

            row.Tag = s;
            bool qualified = s.Total >= minSamples;
            row.DefaultCellStyle.ForeColor = qualified ? C_TXT : C_DIM;

            var rateCell = row.Cells["rate"];
            rateCell.Style.ForeColor = s.HitRate >= 0.5
                ? (qualified ? C_GREEN : Color.FromArgb(90, 140, 95))
                : (qualified ? C_RED : Color.FromArgb(140, 80, 76));
        }

        if (_gridAuthors.Rows.Count > 0)
            _gridAuthors.Rows[0].Selected = true;
    }

    private void SelectBestAuthor()
    {
        int minSamples = (int)_numMinSamples.Value;
        var best = _stats
            .Where(s => s.Total >= minSamples)
            .OrderByDescending(s => Evaluator.Score(s))
            .FirstOrDefault() ?? _stats.FirstOrDefault();

        if (best is null) return;
        _selected = best;

        foreach (DataGridViewRow row in _gridAuthors.Rows)
        {
            if (ReferenceEquals(row.Tag, best))
            {
                row.Selected = true;
                _gridAuthors.CurrentCell = row.Cells[0];
                break;
            }
        }
        ShowDetail(best);
    }

    private void OnAuthorSelected()
    {
        if (_gridAuthors.SelectedRows.Count == 0) return;
        if (_gridAuthors.SelectedRows[0].Tag is not AuthorStat s) return;
        _selected = s;
        ShowDetail(s);
    }

    private void ShowDetail(AuthorStat s)
    {
        var latestOutcome = s.Outcomes
            .Where(o => o.Evaluated)
            .OrderByDescending(o => o.P.PublishedAt)
            .FirstOrDefault();
        var latest = s.Latest ?? latestOutcome?.P;

        if (latest is null)
        {
            _lblLatestTitle.Text = "最新预测：";
            _lblLatestMeta.Text = "";
            _lblLatestVerdict.Text = "";
            _lblLatestText.Text = "";
        }
        else
        {
            _lblLatestTitle.Text =
                $"最新预测：{s.Author} · {Predictions.PlatformLabel(s.Platform)} · " +
                $"{latest.PublishedAt:yyyy-MM-dd HH:mm} UTC";
            _lblLatestMeta.Text =
                $"方向 {latest.DirectionLabel} · 目标 {(latest.TargetPrice > 0 ? latest.TargetPrice.ToString("0.##") : "未给")} " +
                $"· 验证窗口 {latest.HorizonHours}h · 该作者准确率 {s.HitRate * 100:0.0}%（{s.Correct}/{s.Total}）";
            _lblLatestText.Text = string.IsNullOrWhiteSpace(latest.Text) ? "（无正文）" : $"「{latest.Text}」";

            if (latestOutcome is not null)
            {
                string colored = latestOutcome.Verdict switch
                {
                    "target_hit" => "✅ 命中目标",
                    "correct" => "✅ 方向正确",
                    "wrong" => "❌ 方向错误",
                    _ => "— 无法验证",
                };
                _lblLatestVerdict.Text = $"{colored} · 收益 {latestOutcome.ReturnPct:+0.00;-0.00;0.00}% " +
                                         $"（入场 {latestOutcome.EntryPrice:0.##} → 出场 {latestOutcome.ExitPrice:0.##}）";
                _lblLatestVerdict.ForeColor = latestOutcome.Verdict switch
                {
                    "target_hit" => C_GREEN,
                    "correct" => C_GREEN,
                    "wrong" => C_RED,
                    _ => C_DIM,
                };
            }
            else
            {
                _lblLatestVerdict.Text = "（该预测尚无可验证的行情窗口）";
                _lblLatestVerdict.ForeColor = C_DIM;
            }
        }

        _gridDetail.Rows.Clear();
        foreach (var o in s.Outcomes.OrderByDescending(x => x.P.PublishedAt))
        {
            var p = o.P;
            int ri = _gridDetail.Rows.Add(
                p.PublishedAt.ToString("MM-dd HH:mm"),
                p.DirectionLabel,
                $"{p.HorizonHours}h",
                o.Evaluated ? o.EntryPrice.ToString("0.##") : "—",
                o.Evaluated ? o.ExitPrice.ToString("0.##") : "—",
                o.Evaluated ? $"{o.ReturnPct:+0.00;-0.00;0.00}%" : "—",
                o.VerdictLabel,
                p.Text);

            var row = _gridDetail.Rows[ri];
            row.Tag = o;   // 双击时用
            if (!o.Evaluated)
            {
                row.DefaultCellStyle.ForeColor = C_DIM;
                continue;
            }
            row.Cells["dir"].Style.ForeColor = p.Direction > 0 ? C_GREEN : C_RED;
            row.Cells["ret"].Style.ForeColor = o.ReturnPct >= 0 ? C_GREEN : C_RED;
            row.Cells["result"].Style.ForeColor = o.Verdict == "wrong" ? C_RED : C_GREEN;
        }
    }

    /// <summary>双击明细行：弹出这条预测的完整信息和原文（带「查看原文」按钮）。</summary>
    private void ShowPredictionDetail(int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= _gridDetail.Rows.Count) return;
        var row = _gridDetail.Rows[rowIndex];
        if (row.Tag is not PredictionOutcome o) return;

        using var dlg = new PredictionDetailForm(o);
        dlg.ShowDialog(this);
    }

    /// <summary>
    /// 手动更新行情：从币安拉最新 1h K 线，合并进当前 CSV（按时间戳去重）。
    private async Task RefreshCandlesAsync()
    {
        var btcPath = _txtCandlePath.Text.Trim();
        if (string.IsNullOrWhiteSpace(btcPath))
        {
            btcPath = Path.Combine(Market.DataDir(), "BTCUSDT_1h.csv");
            _txtCandlePath.Text = btcPath;
        }

        _btnRefreshCandles.Enabled = false;
        var oldText = _btnRefreshCandles.Text;
        _btnRefreshCandles.Text = "更新中…";

        try
        {
            // 1. 从盯盘数据里收集所有出现过的币种
            var symbols = new SortedSet<string> { "BTCUSDT" };
            var dataDir = Market.DataDir();
            foreach (var f in new[] { "binance_watch.json", "binance_square_real.json" })
            {
                var wp = Path.Combine(dataDir, f);
                if (!File.Exists(wp)) continue;
                try
                {
                    using var wdoc = JsonDocument.Parse(File.ReadAllText(wp));
                    foreach (var e in wdoc.RootElement.EnumerateArray())
                    {
                        if (!e.TryGetProperty("symbol", out var s)) continue;
                        var sym = (s.GetString() ?? "").Trim().ToUpperInvariant();
                        if (sym.Length >= 4 && sym.EndsWith("USDT")) symbols.Add(sym);
                    }
                }
                catch { }
            }

            // 全量更新：以前只取字母序前 60 个，XAUUSDT 这类靠后的币永远轮不到
            var list = symbols.ToList();
            Log($"正在拉取 {list.Count} 个币种的 K 线…");

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
            http.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0");

            var candlesDir = Path.Combine(dataDir, "candles");
            Directory.CreateDirectory(candlesDir);

            int okCount = 0, failCount = 0;
            DateTime? latestOverall = null;

            foreach (var sym in list)
            {
                try
                {
                    // 合约优先（这些预测多是 USDT 永续，XAU/山寨币只在合约），失败再试现货
                    string? json = null;
                    foreach (var baseUrl in new[]
                             {
                                 "https://fapi.binance.com/fapi/v1",
                                 "https://api.binance.com/api/v3",
                             })
                    {
                        try
                        {
                            var u = $"{baseUrl}/klines?symbol={sym}&interval=1h&limit=1000";
                            var resp = await http.GetStringAsync(u);
                            if (!string.IsNullOrWhiteSpace(resp) && resp.TrimStart().StartsWith("["))
                            {
                                json = resp;
                                break;
                            }
                        }
                        catch { }
                    }
                    if (json is null) { failCount++; continue; }

                    using var doc = JsonDocument.Parse(json);

                    // 每个币存到 data/candles/{SYMBOL}_1h.csv（BTC 同时更新主 CSV）
                    var symPath = sym == "BTCUSDT"
                        ? btcPath
                        : Path.Combine(candlesDir, $"{sym}_1h.csv");

                    var rows = new SortedDictionary<DateTime, (double O, double H, double L, double C, double V)>();
                    if (File.Exists(symPath))
                    {
                        foreach (var line in File.ReadLines(symPath).Skip(1))
                        {
                            var parts = line.Split(',');
                            if (parts.Length < 5) continue;
                            if (!DateTime.TryParseExact(parts[0], "yyyy-MM-ddTHH:mm:ssZ",
                                    System.Globalization.CultureInfo.InvariantCulture,
                                    System.Globalization.DateTimeStyles.AdjustToUniversal, out var t)) continue;
                            if (!double.TryParse(parts[1], out var o)) continue;
                            if (!double.TryParse(parts[2], out var h)) continue;
                            if (!double.TryParse(parts[3], out var l)) continue;
                            if (!double.TryParse(parts[4], out var c)) continue;
                            double v = parts.Length > 5 && double.TryParse(parts[5], out var vv) ? vv : 0;
                            rows[t] = (o, h, l, c, v);
                        }
                    }

                    foreach (var k in doc.RootElement.EnumerateArray())
                    {
                        var ms = k[0].GetInt64();
                        var t = DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
                        var o = double.Parse(k[1].GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                        var h = double.Parse(k[2].GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                        var l = double.Parse(k[3].GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                        var c = double.Parse(k[4].GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                        var v = double.Parse(k[5].GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                        rows[t] = (o, h, l, c, v);
                        if (latestOverall is null || t > latestOverall) latestOverall = t;
                    }

                    if (rows.Count == 0) { failCount++; continue; }

                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine("time,open,high,low,close,volume");
                    foreach (var kv in rows)
                    {
                        sb.AppendLine(string.Join(",",
                            kv.Key.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                            kv.Value.O.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture),
                            kv.Value.H.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture),
                            kv.Value.L.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture),
                            kv.Value.C.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture),
                            kv.Value.V.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture)));
                    }
                    File.WriteAllText(symPath, sb.ToString());
                    okCount++;
                }
                catch { failCount++; }

                int processed = okCount + failCount;
                if (processed % 25 == 0) Log($"  … 行情更新进度 {processed}/{list.Count}");
            }

            Log($"✅ 行情已更新：{okCount} 个币成功，{failCount} 个失败");
            if (latestOverall is DateTime lt)
                Log($"   最新数据时间：{lt:yyyy-MM-dd HH:mm} UTC");
            Log($"   BTC 存 {btcPath}");
            Log($"   其他币存 {candlesDir}\\{{SYMBOL}}_1h.csv");

            _status.Text = $"行情已更新 · {okCount} 个币 · 最新 {latestOverall:MM-dd HH:mm} UTC · 正在重算…";
            await RunAsync();
        }
        catch (Exception ex)
        {
            Log($"❌ 更新行情失败：{ex.Message}");
            _status.Text = "行情更新失败";
        }
        finally
        {
            _btnRefreshCandles.Enabled = true;
            _btnRefreshCandles.Text = oldText;
        }
    }

    /// <summary>
    /// 右键「填入盯人」：把选中的作者写进 data/watch_list.json，
    /// 盯人窗口的「自定义名单」模式就用这批人循环采集。
    /// </summary>
    private void FillTrackerFromSelection()
    {
        if (_gridAuthors.SelectedRows.Count == 0)
        {
            MessageBox.Show(this, "先在排行榜里选中要盯的作者（可按住 Ctrl 多选）。",
                "没选中", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var names = new List<string>();
        foreach (DataGridViewRow row in _gridAuthors.SelectedRows)
        {
            var name = row.Cells["author"].Value?.ToString()?.Trim() ?? "";
            if (name.Length > 0 && !names.Contains(name)) names.Add(name);
        }
        if (names.Count == 0) return;

        var path = Path.Combine(Market.DataDir(), "watch_list.json");
        var existing = new List<string>();
        if (File.Exists(path))
        {
            try
            {
                existing = System.Text.Json.JsonSerializer.Deserialize<List<string>>(
                    File.ReadAllText(path)) ?? new();
            }
            catch { existing = new(); }
        }

        int added = 0;
        var dup = new List<string>();
        foreach (var n in names)
        {
            if (existing.Any(x => string.Equals(x.Trim(), n, StringComparison.OrdinalIgnoreCase)))
                dup.Add(n);
            else
            {
                existing.Add(n);
                added++;
            }
        }

        File.WriteAllText(path,
            System.Text.Json.JsonSerializer.Serialize(existing,
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));

        if (added > 0)
        {
            Log($"→ 新增 {added} 位作者（名单共 {existing.Count} 位）");
            if (dup.Count > 0)
                Log($"   {dup.Count} 位本来就在名单里：{string.Join("、", dup.Take(5))}");
            _status.Text = $"盯人名单：{existing.Count} 位（新增 {added}）· 点「👁 盯人」→「自定义名单」";
        }
        else
        {
            Log($"这些作者都已经在名单里了（共 {existing.Count} 位）：{string.Join("、", dup.Take(5))}");
            _status.Text = $"名单没变，还是 {existing.Count} 位（选中的都已在名单里）";
        }
    }

    private void ClearTrackerList()
    {
        var path = Path.Combine(Market.DataDir(), "watch_list.json");
        try { if (File.Exists(path)) File.Delete(path); } catch { }
        Log("盯人名单已清空");
        _status.Text = "盯人名单已清空";
    }

    private void UpdateStatus()
    {
        int qualified = _stats.Count(s => s.Total >= (int)_numMinSamples.Value);
        int total = _outcomes.Count(o => o.Evaluated);
        string best = _stats
            .Where(s => s.Total >= (int)_numMinSamples.Value)
            .OrderByDescending(s => Evaluator.Score(s))
            .Select(s => $"{s.Author} {s.HitRate * 100:0.0}%")
            .FirstOrDefault() ?? "—";

        _status.Text = $"完成 · {total} 条已验证 · {qualified}/{_stats.Count} 位作者达标 · 最稳：{best}";
    }

    private void ExportResults()
    {
        if (_outcomes.Count == 0)
        {
            MessageBox.Show(this, "先运行回测再导出。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var path = Path.Combine(Market.DataDir(), $"prediction_results_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
        var sb = new StringBuilder();
        sb.AppendLine("author,platform,published_at,symbol,direction,target_price,horizon_hours,entry,exit,return_pct,direction_correct,target_hit,verdict,text");
        foreach (var o in _outcomes.OrderByDescending(x => x.P.PublishedAt))
        {
            var p = o.P;
            sb.AppendLine(string.Join(",",
                Q(p.Author), Q(Predictions.PlatformLabel(p.Platform)),
                p.PublishedAt.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                Q(p.Symbol), p.Direction > 0 ? "long" : "short",
                p.TargetPrice.ToString("0.##", CultureInfo.InvariantCulture),
                p.HorizonHours.ToString(),
                o.Evaluated ? o.EntryPrice.ToString("0.##", CultureInfo.InvariantCulture) : "",
                o.Evaluated ? o.ExitPrice.ToString("0.##", CultureInfo.InvariantCulture) : "",
                o.Evaluated ? o.ReturnPct.ToString("0.00", CultureInfo.InvariantCulture) : "",
                o.Evaluated ? (o.DirectionCorrect ? "1" : "0") : "",
                o.Evaluated ? (o.TargetHit ? "1" : "0") : "",
                o.Verdict, Q(p.Text)));
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        Log($"已导出：{path}");
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    private static string Q(string s) => $"\"{s.Replace("\"", "\"\"")}\"";

    private void WriteTemplate()
    {
        var path = Path.Combine(Market.DataDir(), "predictions_template.csv");
        Predictions.WriteTemplate(path);
        Log($"已生成模板：{path}");
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    private AuthorTrackForm? _collectForm, _trackForm;

    /// <summary>当前回测排行榜快照，传给采集/盯人窗口。</summary>
    private List<(string Author, int Correct, int Total, double Rate)> StatsSnapshot() =>
        _stats.Select(s => (s.Author, s.Correct, s.Total, s.HitRate * 100)).ToList();

    /// <summary>打开采集窗口——复用盯人窗口（广场推荐流模式），非模态，可以和盯人同时开。</summary>
    private void OpenCollector()
    {
        if (_collectForm is { IsDisposed: false })
        {
            _collectForm.Activate();
            return;
        }

        _collectForm = new AuthorTrackForm(new SquareCollector(AppContext.BaseDirectory), 9333, initialMode: 1, stats: StatsSnapshot());
        _collectForm.FormClosed += (_, _) => _collectForm = null;
        _collectForm.Show();   // 非模态：不挡住主界面
    }

    /// <summary>数据源下拉的条目在打开时按实际文件统计，盯盘数据涨了能直接看到。</summary>
    private void BuildPresetItems()
    {
        var square = CountJson("binance_square_real.json");
        var watch = CountJson("binance_watch.json");

        _cmbPreset.Items.Clear();
        _cmbPreset.Items.Add($"全部数据（合并 {square + watch} 条）");
        _cmbPreset.Items.Add($"币安广场 真实数据（{square} 条）");
        _cmbPreset.Items.Add($"币安操盘数据（{CountJson("binance_positions_as_preds.json")} 笔）");
        _cmbPreset.Items.Add($"高准确率作者全部帖子（{CountJson("binance_top_authors_all.json")} 条）");
        _cmbPreset.Items.Add($"盯盘实时采集（{watch} 条）");
        _cmbPreset.Items.Add($"StockTwits 真实数据（{CountJson("stocktwits_predictions.json")} 条）");
        _cmbPreset.Items.Add($"虚构演示（{CountJson("demo_predictions.json")} 条）");
        _cmbPreset.Items.Add("自定义预测文件");
    }

    /// <summary>合并「广场全量」和「盯盘积累」两份数据，按作者+正文去重。</summary>
    private static List<Prediction> LoadMerged()
    {
        var result = new List<Prediction>();
        var seen = new HashSet<string>();

        foreach (var file in new[] { "binance_square_real.json", "binance_watch.json" })
        {
            try
            {
                var path = Path.Combine(Market.DataDir(), file);
                if (!File.Exists(path)) continue;
                foreach (var p in Predictions.LoadFromFile(path))
                {
                    var key = p.Author + "|" + p.Text.Trim();
                    if (seen.Add(key)) result.Add(p);
                }
            }
            catch { }
        }
        return result;
    }

    private static int CountJson(string fileName)
    {
        try
        {
            var path = Path.Combine(Market.DataDir(), fileName);
            if (!File.Exists(path)) return 0;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array
                ? doc.RootElement.GetArrayLength()
                : 0;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>打开盯人窗口：实时抓作者主页，有新帖语音提醒。非模态，可以和采集同时开。</summary>
    private void OpenTracker()
    {
        // 盯人必须基于最新回测结果，没回测就先提示
        if (_stats.Count == 0)
        {
            MessageBox.Show(this,
                "还没有回测结果，无法确定要盯谁。\n\n请先做这两步：\n" +
                "① 点「🔄  更新行情」拉到最新 K 线\n" +
                "② 点「▶  运行回测」生成作者排行\n\n" +
                "然后再点「👁  盯人」，会自动盯排行榜前 N 名。",
                "先回测再盯人", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (_trackForm is { IsDisposed: false })
        {
            _trackForm.Activate();
            return;
        }

        // 把当前回测排行榜传进去，盯人排的「前 N 名」和界面上看到的完全一致
        _trackForm = new AuthorTrackForm(new SquareCollector(AppContext.BaseDirectory), 9333, 0, StatsSnapshot());
        _trackForm.FormClosed += (_, _) => _trackForm = null;
        _trackForm.Show();   // 非模态
    }

    /// <summary>把当前回测里准确率达标的人写入 watchlist.json，供日常「只看最新」使用。</summary>
    private void GenerateWatchlist()
    {
        if (_stats.Count == 0)
        {
            MessageBox.Show(this, "先跑一次回测再生成关注名单。", "提示",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        int minSamples = Math.Max(3, (int)_numMinSamples.Value);
        const double minRate = 0.55;
        const int top = 20;

        var picked = _stats
            .Where(s => s.Total >= minSamples && s.HitRate >= minRate)
            .OrderByDescending(s => Evaluator.Score(s))
            .ThenByDescending(s => s.Total)
            .Take(top)
            .ToList();

        var doc = new
        {
            generated_at = DateTime.UtcNow.ToString("O"),
            criteria = new { minSamples, minRate, top, source = "PredictionBacktester" },
            totalAuthors = _stats.Count,
            authors = picked.Select(s => new
            {
                author = s.Author,
                username = s.Author,
                samples = s.Total,
                correct = s.Correct,
                hitRate = Math.Round(s.HitRate, 4),
            }).ToList(),
        };

        var path = Path.Combine(Market.DataDir(), "watchlist.json");
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(doc,
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true }),
            new UTF8Encoding(false));

        Log($"关注名单已生成：{path}");
        Log($"  条件：样本 ≥ {minSamples} 且准确率 ≥ {minRate * 100:0}% · 入选 {picked.Count}/{_stats.Count}");
        foreach (var s in picked.Take(8))
            Log($"    {s.Author,-18} {s.Correct}/{s.Total}  {s.HitRate * 100:0.0}%");

        if (picked.Count == 0)
        {
            MessageBox.Show(this,
                $"没有作者达标（样本 ≥ {minSamples} 且准确率 ≥ {minRate * 100:0}%）。\n\n"
                + "真实数据里很多人只有 1~2 条预测，可以把「最低样本」调小一点再试。",
                "关注名单为空", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        else
        {
            _status.Text = $"关注名单已生成：{picked.Count} 位作者 · 之后用「采集」→「只看关注名单最新」";
        }
    }
}
