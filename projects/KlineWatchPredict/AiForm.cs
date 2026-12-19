using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace KlineWatch;

/// <summary>
/// AI 推荐窗口：多周期（15m/1h/4h）形态信号加权，给出每个币的做多/做空推荐、置信度和理由。
/// 权重来自各周期形态的历史胜率（PatternEngine 计算），不是固定拍脑袋。
/// </summary>
internal sealed class AiForm : Form
{
    private static readonly string[] Symbols =
    {
        "BTCUSDT", "ETHUSDT", "SOLUSDT", "XRPUSDT", "BNBUSDT",
        "DOGEUSDT", "ADAUSDT", "TRXUSDT", "LINKUSDT", "AVAXUSDT",
    };
    private static readonly string[] Tfs = { "15m", "1h", "4h" };
    private static readonly double[] Weights = { 0.30, 0.35, 0.35 };
    private const double Threshold = 0.08;

    private readonly PatternForm _owner;
    private readonly Button _btnRefresh = new() { Text = "重新分析", Width = 96, Height = 26 };
    private readonly Button _btnFollow = new() { Text = "跟单（模拟盘）", Width = 126, Height = 26 };
    private readonly CheckBox _chkAuto = new() { Text = "每 5 分钟自动分析", AutoSize = true, Checked = true };
    private readonly CheckBox _chkVoice = new() { Text = "语音提示", AutoSize = true, Checked = true };
    private string _lastVoiceKey = "";
    private readonly Label _lblTop = new();
    private readonly Label _lblStatus = new();
    private readonly DataGridView _grid = new();
    private readonly TextBox _log = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 300000 };
    private readonly CancellationTokenSource _cts = new();
    private bool _busy;
    private List<AiPick> _picks = new();

    private sealed class AiPick
    {
        public string Symbol = "";
        public double Score;
        public int Dir;
        public int Confidence;
        public string Tf15 = "", Tf1h = "", Tf4h = "";
        public string Reason = "";
        public double Price;
    }

    public AiForm(PatternForm owner)
    {
        _owner = owner;
        Text = "AI 推荐 · 多周期形态 + 历史胜率加权";
        Width = 1180;
        Height = 700;
        MinimumSize = new Size(980, 560);
        Font = new Font("Microsoft YaHei UI", 9F);

        BuildUi();

        _btnRefresh.Click += async (_, _) => await AnalyzeAsync();
        _btnFollow.Click += (_, _) => FollowSelected();
        _chkAuto.CheckedChanged += (_, _) => _timer.Enabled = _chkAuto.Checked;
        _timer.Tick += async (_, _) => await AnalyzeAsync();

        Shown += async (_, _) =>
        {
            _timer.Enabled = _chkAuto.Checked;
            await AnalyzeAsync();
        };
        FormClosing += (_, _) => { _timer.Stop(); _cts.Cancel(); };
    }

    private void BuildUi()
    {
        var top = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            WrapContents = true,
            Padding = new Padding(4),
        };
        top.Controls.Add(new Label { Text = "AI 推荐", AutoSize = true, Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold), Margin = new Padding(4, 6, 8, 0) });
        top.Controls.Add(_btnRefresh);
        top.Controls.Add(_btnFollow);
        top.Controls.Add(_chkAuto);
        top.Controls.Add(_chkVoice);

        _lblTop.Dock = DockStyle.Top;
        _lblTop.Height = 46;
        _lblTop.Text = "等待分析…";
        _lblTop.TextAlign = ContentAlignment.MiddleLeft;
        _lblTop.Padding = new Padding(8, 0, 8, 0);
        _lblTop.BackColor = Color.FromArgb(248, 248, 252);
        _lblTop.BorderStyle = BorderStyle.FixedSingle;
        _lblTop.Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold);

        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.RowHeadersVisible = false;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _grid.BackgroundColor = SystemColors.Window;
        _grid.BorderStyle = BorderStyle.None;
        _grid.ColumnHeadersDefaultCellStyle.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
        _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;

        AddCol("symbol", "币种", 11);
        AddCol("rec", "推荐", 8);
        AddCol("conf", "置信度", 8);
        AddCol("score", "评分", 7);
        AddCol("tf15", "15m", 15);
        AddCol("tf1h", "1h", 15);
        AddCol("tf4h", "4h", 15);
        AddCol("reason", "理由", 21);
        _grid.Columns["reason"]!.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        _grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCells;
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0) FollowSelected();
        };

        _lblStatus.Dock = DockStyle.Bottom;
        _lblStatus.Height = 22;
        _lblStatus.Text = "";
        _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
        _lblStatus.Padding = new Padding(6, 0, 6, 0);

        _log.Dock = DockStyle.Bottom;
        _log.Height = 96;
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
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));
        root.Controls.Add(top, 0, 0);
        root.Controls.Add(_lblTop, 0, 1);
        root.Controls.Add(_grid, 0, 2);
        root.Controls.Add(_lblStatus, 0, 3);
        root.Controls.Add(_log, 0, 4);
        Controls.Add(root);
    }

    private void AddCol(string name, string header, int weight)
    {
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = name,
            HeaderText = header,
            FillWeight = weight,
            SortMode = DataGridViewColumnSortMode.NotSortable,
        });
    }

    private async Task AnalyzeAsync()
    {
        if (_busy || IsDisposed) return;
        _busy = true;
        try
        {
            _lblStatus.Text = "正在分析（10 个币 × 15m/1h/4h）…";
            var picks = new List<AiPick>();

            foreach (var sym in Symbols)
            {
                var tfTxt = new string[3];
                var contrib = new double[3];
                var dirs = new int[3];
                double price = 0;

                for (int i = 0; i < 3; i++)
                {
                    var bars = await PatternEngine.GetKlinesAsync(sym, Tfs[i], 300, _cts.Token);
                    if (bars is null || bars.Count < 30)
                    {
                        tfTxt[i] = "无数据";
                        continue;
                    }
                    var r = await Task.Run(() => PatternEngine.Analyze(sym, Tfs[i], bars), _cts.Token);
                    price = r.Price;
                    dirs[i] = r.Direction;
                    contrib[i] = r.Direction * (r.Confidence / 100.0) * Weights[i];
                    string names = string.Join("、", r.Latest.Take(2).Select(h => h.Name));
                    string dirTxt = r.Direction > 0 ? "多" : r.Direction < 0 ? "空" : "中";
                    tfTxt[i] = names.Length > 0 ? $"{dirTxt}{r.Confidence}% {names}" : $"{dirTxt}{r.Confidence}%";
                }

                double score = contrib.Sum();
                int conf = (int)Math.Round(Math.Min(100, Math.Abs(score) * 100));
                int dir = Math.Abs(score) >= Threshold ? (score > 0 ? 1 : -1) : 0;
                if (dir == 0) conf = Math.Min(conf, 3);

                picks.Add(new AiPick
                {
                    Symbol = sym,
                    Dir = dir,
                    Confidence = conf,
                    Score = score,
                    Tf15 = tfTxt[0],
                    Tf1h = tfTxt[1],
                    Tf4h = tfTxt[2],
                    Reason = $"15m：{tfTxt[0]}；1h：{tfTxt[1]}；4h：{tfTxt[2]}",
                    Price = price,
                });
            }

            _picks = picks.OrderByDescending(p => Math.Abs(p.Score)).ToList();
            FillGrid();

            if (_chkVoice.Checked)
            {
                var top = _picks.Where(p => p.Dir != 0).Take(2).ToList();
                string key = string.Join("|", top.Select(p => $"{p.Symbol}:{p.Dir}:{p.Confidence}"));
                if (top.Count > 0 && key != _lastVoiceKey)
                {
                    _lastVoiceKey = key;
                    Voice.Speak("AI推荐，"
                        + string.Join("；", top.Select(p => $"{p.Symbol.Replace("USDT", "")}{(p.Dir > 0 ? "做多" : "做空")}，置信度{p.Confidence}%")));
                }
            }

            var longs = _picks.Where(p => p.Dir > 0).Take(3).ToList();
            var shorts = _picks.Where(p => p.Dir < 0).Take(3).ToList();
            string l = longs.Count == 0 ? "无" : string.Join("、", longs.Select(p => $"{p.Symbol}({p.Confidence}%)"));
            string s = shorts.Count == 0 ? "无" : string.Join("、", shorts.Select(p => $"{p.Symbol}({p.Confidence}%)"));
            _lblTop.Text = $"推荐做多：{l}    推荐做空：{s}    观望：{_picks.Count(p => p.Dir == 0)} 个";
            _lblStatus.Text = $"分析完成 {DateTime.Now:HH:mm:ss} · 多周期形态 + 历史胜率加权";
            Log($"[AI] {DateTime.Now:HH:mm:ss} 分析完成：做多 {longs.Count}、做空 {shorts.Count}、观望 {_picks.Count(p => p.Dir == 0)}");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _lblStatus.Text = "分析出错：" + ex.Message;
            Log("[AI] 出错：" + ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    private void FillGrid()
    {
        _grid.Rows.Clear();
        foreach (var p in _picks)
        {
            string rec = p.Dir > 0 ? "做多" : p.Dir < 0 ? "做空" : "观望";
            int idx = _grid.Rows.Add(p.Symbol, rec, $"{p.Confidence}%", $"{p.Score:+0.00;-0.00}",
                p.Tf15, p.Tf1h, p.Tf4h, p.Reason);
            var row = _grid.Rows[idx];
            row.Tag = p;
            row.Cells["rec"].Style.ForeColor = p.Dir > 0
                ? Color.FromArgb(200, 30, 60)
                : p.Dir < 0 ? Color.FromArgb(0, 130, 70) : Color.DimGray;
        }
    }

    private void FollowSelected()
    {
        if (_grid.CurrentRow?.Tag is not AiPick p)
        {
            Log("先选一行。");
            return;
        }
        if (p.Dir == 0)
        {
            Log($"{p.Symbol} 现在是观望，不做单。");
            return;
        }
        if (p.Price <= 0)
        {
            Log("没有价格，先重新分析。");
            return;
        }
        _owner.ApplyAiRecommendation(p.Symbol, p.Dir, p.Price, p.Reason, "AI推荐");
        Log($"[AI] 跟单：{p.Symbol} {(p.Dir > 0 ? "做多" : "做空")} @ {p.Price:N2}（模拟盘）");
    }

    private void Log(string msg)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(new Action(() => Log(msg))); return; }
        _log.AppendText($"[{DateTime.Now:HH:mm:ss}] {msg}\r\n");
    }
}
