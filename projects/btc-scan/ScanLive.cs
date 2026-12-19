using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Web.Script.Serialization;

namespace ScanLive
{
    public class Config
    {
        public string Key = "";
        public string Secret = "";
        public string Passphrase = "";
        public int Leverage = 2;
        public double NotionalUsdt = 30;
        public int MaxConcurrent = 3;
        public double MinVolUsdt = 5000000;   // 24h 成交额门槛
        public double MaxSpreadBps = 10;      // 点差上限
        public double ExitBps = 3;
        public int TimeStopSec = 120;
        public double StopLossPct = -1.0;
        public double TrailingStartPct = 0.3;   // 浮盈超过此值后启用移动止损
        public double TrailingGapPct = 0.15;    // 止损与最高点的距离
        public bool UseNativeTrailing = true;   // 用交易所原生移动止损
        public double FeeBps = 5;
        public double SlippageBps = 2;
        public double MarginBps = 10;
        public bool Auto = false;
        public bool Live = false;
        public int ScanMs = 2000;
        public int FastMs = 300;      // 持仓管理刷新间隔
        public int CooldownSec = 600; // 同币平仓后的冷却时间
        public int MinOpenGapSec = 60; // 全局两次开仓的最小间隔
        public int StopMoveGapSec = 3; // 止损上移的最小间隔
        public string FixedSymbols = "";          // 只做这些币，逗号分隔；空=全市场
        public Dictionary<string, double> SymbolThresholds = new Dictionary<string, double>();
        public int ShowTop = 40;
    }

    public static class J
    {
        public static JavaScriptSerializer S = new JavaScriptSerializer();
        public static Dictionary<string, object> D(object o) { return (Dictionary<string, object>)o; }
        public static object[] A(object o) { return (object[])o; }
        public static double N(object o)
        {
            if (o == null) return double.NaN;
            if (o is double) return (double)o;
            if (o is decimal) return (double)(decimal)o;
            if (o is int) return (int)o;
            if (o is long) return (long)o;
            double v;
            if (double.TryParse(Convert.ToString(o, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out v)) return v;
            return double.NaN;
        }
        public static string S2(object o) { return o == null ? "" : Convert.ToString(o); }
    }

    public static class Get
    {
        public static string Url(string u)
        {
            using (WebClient wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "Mozilla/5.0 ScanLive/1.0";
                wc.Encoding = Encoding.UTF8;
                return wc.DownloadString(u);
            }
        }
    }

    public class Quote
    {
        public string Coin;
        public string OkxId;
        public double Last, Bid, Ask, VolUsdt;
        public double Median;
        public double Dev;
        public double Spread;
        public double Threshold;
    }

    public class Pos
    {
        public string Id;
        public string Coin;
        public int Dir;
        public double Entry;
        public DateTime Time;
        public double Qty;
        public double Best;
        public double Stop;
        public bool Trailing;
        public string AlgoId = "";
        public DateTime OpenedAt = DateTime.MinValue;
        public int ZeroCount = 0;
        public DateTime LastStopMove = DateTime.MinValue;
        public string RealPnl = "";
    }

    public class OkxApi
    {
        string key, secret, pass;
        public OkxApi(string k, string s, string p) { key = k; secret = s; pass = p; }

        string Call(string method, string path, string query, string body)
        {
            string ts = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            string qs = string.IsNullOrEmpty(query) ? "" : "?" + query;
            string msg = ts + method + path + qs + (body ?? "");
            string sign;
            using (var h = new System.Security.Cryptography.HMACSHA256(System.Text.Encoding.UTF8.GetBytes(secret)))
                sign = Convert.ToBase64String(h.ComputeHash(System.Text.Encoding.UTF8.GetBytes(msg)));

            HttpWebRequest req = (HttpWebRequest)WebRequest.Create("https://www.okx.com" + path + qs);
            req.Method = method;
            req.Timeout = 8000;
            req.ContentType = "application/json";
            req.Headers["OK-ACCESS-KEY"] = key;
            req.Headers["OK-ACCESS-SIGN"] = sign;
            req.Headers["OK-ACCESS-TIMESTAMP"] = ts;
            req.Headers["OK-ACCESS-PASSPHRASE"] = pass;
            if (!string.IsNullOrEmpty(body))
            {
                byte[] d = System.Text.Encoding.UTF8.GetBytes(body);
                req.ContentLength = d.Length;
                using (var s = req.GetRequestStream()) s.Write(d, 0, d.Length);
            }
            try
            {
                using (var r = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(r.GetResponseStream(), System.Text.Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch (WebException we)
            {
                if (we.Response != null)
                    using (var sr = new StreamReader(we.Response.GetResponseStream(), System.Text.Encoding.UTF8))
                        return "ERR:" + sr.ReadToEnd();
                return "ERR:" + we.Message;
            }
        }

        public string SetLeverage(string instId, int lev)
        {
            return Call("POST", "/api/v5/account/set-leverage", "", "{\"instId\":\"" + instId + "\",\"lever\":\"" + lev + "\",\"mgnMode\":\"cross\"}");
        }

        public string Market(string instId, int dir, double qty, string szCcy)
        {
            string side = dir > 0 ? "buy" : "sell";
            string body = "{\"instId\":\"" + instId + "\",\"tdMode\":\"cross\",\"side\":\"" + side + "\",\"ordType\":\"market\",\"sz\":\"" +
                          qty.ToString("0.####", CultureInfo.InvariantCulture) + "\"}";
            return Call("POST", "/api/v5/trade/order", "", body);
        }

        public List<string[]> AllPositions()
        {
            List<string[]> res = new List<string[]>();
            try
            {
                string r = Call("GET", "/api/v5/account/positions", "", "");
                if (r.StartsWith("ERR:")) return res;
                Dictionary<string, object> o = J.D(J.S.DeserializeObject(r));
                foreach (object it in J.A(o["data"]))
                {
                    Dictionary<string, object> p = J.D(it);
                    string id = J.S2(p["instId"]);
                    double v = J.N(p["pos"]);
                    if (Math.Abs(v) < 0.0001) continue;
                    string side = J.S2(p["posSide"]);
                    if (side == "short") v = -Math.Abs(v);
                    if (side == "long") v = Math.Abs(v);
                    res.Add(new string[] { id, v.ToString("0.####", CultureInfo.InvariantCulture), J.S2(p["avgPx"]) });
                }
            }
            catch { }
            return res;
        }

        public double Ticker(string instId)
        {
            try
            {
                string r = Get.Url("https://www.okx.com/api/v5/market/ticker?instId=" + instId);
                Dictionary<string, object> o = J.D(J.S.DeserializeObject(r));
                object[] arr = J.A(o["data"]);
                if (arr.Length == 0) return 0;
                return J.N(J.D(arr[0])["last"]);
            }
            catch { return 0; }
        }
        public string PlaceStop(string instId, string side, double sz, double triggerPx)
        {
            string body = string.Format(CultureInfo.InvariantCulture,
                "{{\"instId\":\"{0}\",\"tdMode\":\"cross\",\"side\":\"{1}\",\"ordType\":\"trigger\",\"sz\":\"{2}\",\"triggerPx\":\"{3}\",\"orderPx\":\"-1\",\"reduceOnly\":true}}",
                instId, side, sz.ToString("0.####", CultureInfo.InvariantCulture), triggerPx.ToString("0.########", CultureInfo.InvariantCulture));
            return Call("POST", "/api/v5/trade/order-algo", "", body);
        }
        public string PlaceTrailing(string instId, string side, double sz, double ratio)
        {
            string body = string.Format(CultureInfo.InvariantCulture,
                "{{\"instId\":\"{0}\",\"tdMode\":\"cross\",\"side\":\"{1}\",\"ordType\":\"move_order_stop\",\"sz\":\"{2}\",\"callbackRatio\":\"{3}\",\"reduceOnly\":true}}",
                instId, side, sz.ToString("0.####", CultureInfo.InvariantCulture), ratio.ToString("0.####", CultureInfo.InvariantCulture));
            return Call("POST", "/api/v5/trade/order-algo", "", body);
        }

        public string CancelAlgo(string instId, string algoId)
        {
            string body = "[{\"instId\":\"" + instId + "\",\"algoId\":\"" + algoId + "\"}]";
            return Call("POST", "/api/v5/trade/cancel-algos", "", body);
        }

        public string PosInfo(string instId)
        {
            try
            {
                string r = Call("GET", "/api/v5/account/positions", "instId=" + instId, "");
                if (r.StartsWith("ERR:")) return "";
                Dictionary<string, object> o = J.D(J.S.DeserializeObject(r));
                object[] arr = J.A(o["data"]);
                if (arr.Length == 0) return "";
                Dictionary<string, object> p = J.D(arr[0]);
                return J.S2(p["pos"]) + "|" + J.S2(p["avgPx"]);
            }
            catch { return ""; }
        }
        public string LastFill(string instId)
        {
            try
            {
                string r = Call("GET", "/api/v5/trade/fills", "instType=SWAP&instId=" + instId + "&limit=1", "");
                if (r.StartsWith("ERR:")) return r;
                Dictionary<string, object> o = J.D(J.S.DeserializeObject(r));
                object[] arr = J.A(o["data"]);
                if (arr.Length == 0) return "";
                Dictionary<string, object> d = J.D(arr[0]);
                return J.S2(d["fillPnl"]) + "|" + J.S2(d["fillPx"]) + "|" + J.S2(d["side"]);
            }
            catch { return ""; }
        }
        public Dictionary<string, double> PositionsAll()
        {
            try
            {
                string r = Call("GET", "/api/v5/account/positions", "", "");
                if (r.StartsWith("ERR:")) return null;
                Dictionary<string, object> o = J.D(J.S.DeserializeObject(r));
                if (J.S2(o["code"]) != "0") return null;
                Dictionary<string, double> m = new Dictionary<string, double>();
                foreach (object it in J.A(o["data"]))
                {
                    Dictionary<string, object> p = J.D(it);
                    double v = J.N(p["pos"]);
                    if (Math.Abs(v) < 0.0000001) continue;
                    string side = J.S2(p["posSide"]);
                    if (side == "short") v = -Math.Abs(v);
                    if (side == "long") v = Math.Abs(v);
                    m[J.S2(p["instId"])] = v;
                }
                return m;
            }
            catch { return null; }
        }
        public double Position(string instId)
        {
            try
            {
                string r = Call("GET", "/api/v5/account/positions", "instId=" + instId, "");
                if (r.StartsWith("ERR:")) return 0;
                Dictionary<string, object> o = J.D(J.S.DeserializeObject(r));
                object[] arr = J.A(o["data"]);
                if (arr.Length == 0) return 0;
                Dictionary<string, object> p = J.D(arr[0]);
                double v = J.N(p["pos"]);
                if (J.S2(p["posSide"]) == "short") v = -v;
                return v;
            }
            catch { return 0; }
        }
    }
    public class ScanForm : Form
    {
        Config cfg;
        OkxApi api;
        System.Windows.Forms.Timer t;
        System.Windows.Forms.Timer fastTimer;
        Dictionary<string, double> fastPx = new Dictionary<string, double>();
        Dictionary<string, DateTime> coolUntil = new Dictionary<string, DateTime>();
        DateTime lastOpenAt = DateTime.MinValue;
        Dictionary<string, double> posSnap = null;
        DataGridView gridScan, gridPos;
        TextBox log;
        Label lblHead, lblStat;
        Button btnStart, btnStop, btnAuto;

        Dictionary<string, Quote> quotes = new Dictionary<string, Quote>();
        Dictionary<string, Pos> pos = new Dictionary<string, Pos>();
        Dictionary<string, double> ctVals = new Dictionary<string, double>();
        Dictionary<string, double> ctMin = new Dictionary<string, double>();
        Dictionary<string, double> ctStep = new Dictionary<string, double>();
        int lastVisible = 0, lastHidden = 0;
        bool running;
        double totalPnl;
        double realizedUsdt;
        int trades, wins;

        public ScanForm()
        {
            Text = "全市场扫描 · OKX SWAP（自动阈值 / 多空）";
            Width = 1200;
            Height = 820;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(24, 24, 28);
            Font = new Font("Microsoft YaHei UI", 9f);

            cfg = LoadCfg();
            api = new OkxApi(cfg.Key, cfg.Secret, cfg.Passphrase);

            lblHead = new Label();
            lblHead.AutoSize = false;
            lblHead.Size = new Size(1170, 22);
            lblHead.Location = new Point(10, 8);
            lblHead.ForeColor = cfg.Live ? Color.OrangeRed : Color.Gainsboro;
            lblHead.Text = string.Format("{0}　|　最多 {1} 仓　|　单笔 {2} USDT　|　成交额≥{3:N0}　点差≤{4}bps",
                cfg.Live ? "实盘" : "DryRun", cfg.MaxConcurrent, cfg.NotionalUsdt, cfg.MinVolUsdt, cfg.MaxSpreadBps);
            Controls.Add(lblHead);

            lblStat = new Label();
            lblStat.AutoSize = false;
            lblStat.Size = new Size(1170, 20);
            lblStat.Location = new Point(10, 30);
            lblStat.ForeColor = Color.Gainsboro;
            lblStat.Text = "扫描中…";
            Controls.Add(lblStat);

            gridScan = MakeGrid(56, 330);
            gridScan.Columns.Add("c", "币种");
            gridScan.Columns.Add("p", "OKX 价格");
            gridScan.Columns.Add("m", "中位");
            gridScan.Columns.Add("d", "偏离 bps");
            gridScan.Columns.Add("t", "阈值");
            gridScan.Columns.Add("s", "点差");
            gridScan.Columns.Add("v", "24h成交额");
            Controls.Add(gridScan);

            Label l2 = new Label();
            l2.AutoSize = false;
            l2.Size = new Size(1170, 20);
            l2.Location = new Point(10, 392);
            l2.ForeColor = Color.Silver;
            l2.Text = "当前持仓";
            Controls.Add(l2);

            gridPos = MakeGrid(414, 120);
            gridPos.Columns.Add("c", "币种");
            gridPos.Columns.Add("d", "方向");
            gridPos.Columns.Add("e", "开仓价");
            gridPos.Columns.Add("p", "浮动%");
            gridPos.Columns.Add("u", "盈亏 USDT");
            gridPos.Columns.Add("s", "止损价");
            gridPos.Columns.Add("t", "已持秒");
            Controls.Add(gridPos);

            btnStart = MakeBtn("开始扫描", 10, 542, 110);
            btnStart.Click += delegate { running = true; Log("开始扫描"); };
            btnStop = MakeBtn("停止", 128, 542, 90);
            btnStop.Click += delegate { running = false; Log("已停止"); };
            btnAuto = MakeBtn(cfg.Auto ? "自动交易：开" : "自动交易：关", 226, 542, 140);
            btnAuto.Click += delegate
            {
                cfg.Auto = !cfg.Auto;
                btnAuto.Text = cfg.Auto ? "自动交易：开" : "自动交易：关";
                Log("自动交易 " + (cfg.Auto ? "开启" : "关闭"));
            };
            Button btnFlat = MakeBtn("全部平仓", 374, 542, 110);
            btnFlat.Click += delegate { FlatAll(); };

            log = new TextBox();
            log.Multiline = true;
            log.ScrollBars = ScrollBars.Vertical;
            log.Location = new Point(10, 578);
            log.Size = new Size(1170, 170);
            log.BackColor = Color.FromArgb(16, 16, 20);
            log.ForeColor = Color.Gainsboro;
            log.Font = new Font("Consolas", 9f);
            log.ReadOnly = true;
            Controls.Add(log);

            try
            {
                List<string[]> existing = api.AllPositions();
                foreach (string[] e in existing)
                {
                    if (!e[0].EndsWith("-USDT-SWAP")) continue;
                    string coin = Strip(e[0]);
                    double sz = double.Parse(e[1], CultureInfo.InvariantCulture);
                    double avg = double.Parse(e[2], CultureInfo.InvariantCulture);
                    Pos p = new Pos();
                    p.Coin = coin; p.Id = e[0]; p.Dir = sz > 0 ? 1 : -1;
                    p.Entry = avg; p.Time = DateTime.Now; p.Qty = Math.Abs(sz);
                    p.OpenedAt = DateTime.Now;
                    p.Best = avg;
                    p.Stop = p.Dir > 0 ? avg * (1 + cfg.StopLossPct / 100.0) : avg * (1 - cfg.StopLossPct / 100.0);
                    pos[coin] = p;
                    Log("接管已有持仓：" + coin + " " + (p.Dir > 0 ? "多" : "空") + " " + p.Qty + " 张 @ " + avg);
                }
            }
            catch { }

            t = new System.Windows.Forms.Timer();
            t.Interval = cfg.ScanMs;
            t.Tick += delegate { Scan(); };
            t.Start();

            fastTimer = new System.Windows.Forms.Timer();
            fastTimer.Interval = cfg.FastMs;
            fastTimer.Tick += delegate
            {
                if (!running) return;
                if (pos.Count == 0) return;
                try
                {
                    Dictionary<string, double> snap = api.PositionsAll();
                    if (snap == null) return;          // 请求失败：本轮跳过，不误判平仓
                    posSnap = snap;

                    foreach (KeyValuePair<string, Pos> kv in pos)
                    {
                        double px = api.Ticker(kv.Value.Id);
                        if (px > 0) fastPx[kv.Key] = px;
                    }
                    AutoTrade(false);
                }
                catch { }
            };
            fastTimer.Start();
        }

        DataGridView MakeGrid(int y, int h)
        {
            DataGridView g = new DataGridView();
            g.Location = new Point(10, y);
            g.Size = new Size(1170, h);
            g.AllowUserToAddRows = false;
            g.ReadOnly = true;
            g.RowHeadersVisible = false;
            g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            g.BackgroundColor = Color.FromArgb(32, 32, 38);
            g.GridColor = Color.FromArgb(60, 60, 70);
            g.EnableHeadersVisualStyles = false;
            g.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(45, 45, 55);
            g.ColumnHeadersDefaultCellStyle.ForeColor = Color.WhiteSmoke;
            g.DefaultCellStyle.BackColor = Color.FromArgb(32, 32, 38);
            g.DefaultCellStyle.ForeColor = Color.Gainsboro;
            return g;
        }

        Button MakeBtn(string text, int x, int y, int w)
        {
            Button b = new Button();
            b.Text = text;
            b.Location = new Point(x, y);
            b.Size = new Size(w, 28);
            b.FlatStyle = FlatStyle.Flat;
            b.ForeColor = Color.Gainsboro;
            b.BackColor = Color.FromArgb(45, 45, 55);
            Controls.Add(b);
            return b;
        }

        Config LoadCfg()
        {
            try
            {
                string p = Path.Combine(Application.StartupPath, "config.json");
                if (File.Exists(p))
                {
                    Config c = J.S.Deserialize<Config>(File.ReadAllText(p, Encoding.UTF8));
                    if (c != null) return c;
                }
            }
            catch { }
            return new Config();
        }

        void Log(string s)
        {
            log.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + s + Environment.NewLine);
        }

        // ===== 批量行情 =====
        static string Strip(string s)
        {
            s = s.Replace("-USDT-SWAP", "").Replace("_USDT", "").Replace("USDT", "");
            s = s.Replace("-", "").Replace("_", "");
            return s;
        }

        void Scan()
        {
            if (!running) return;
            try
            {
                Dictionary<string, double> okxLast = new Dictionary<string, double>();
                Dictionary<string, double[]> okxBidAsk = new Dictionary<string, double[]>();
                Dictionary<string, double> okxVol = new Dictionary<string, double>();
                Dictionary<string, List<double>> others = new Dictionary<string, List<double>>();

                if (ctVals.Count == 0)
                {
                    try
                    {
                        Dictionary<string, object> ins = J.D(J.S.DeserializeObject(Get.Url("https://www.okx.com/api/v5/public/instruments?instType=SWAP")));
                        foreach (object it in J.A(ins["data"]))
                        {
                            Dictionary<string, object> d = J.D(it);
                            string iid = J.S2(d["instId"]);
                            ctVals[iid] = J.N(d["ctVal"]);
                            ctMin[iid] = J.N(d["minSz"]);
                            ctStep[iid] = J.N(d["lotSz"]);
                        }
                    }
                    catch { }
                }

                // OKX 全量
                Dictionary<string, object> okx = J.D(J.S.DeserializeObject(Get.Url("https://www.okx.com/api/v5/market/tickers?instType=SWAP")));
                foreach (object it in J.A(okx["data"]))
                {
                    Dictionary<string, object> d = J.D(it);
                    string id = J.S2(d["instId"]);
                    if (!id.EndsWith("-USDT-SWAP")) continue;
                    string coin = Strip(id);
                    okxLast[coin] = J.N(d["last"]);
                    okxBidAsk[coin] = new double[] { J.N(d["bidPx"]), J.N(d["askPx"]) };
                    double vol = J.N(d["volCcy24h"]) * J.N(d["last"]);
                    okxVol[coin] = vol;
                }

                // 其他所（用于中位）
                try
                {
                    object[] bn = J.A(J.S.DeserializeObject(Get.Url("https://fapi.binance.com/fapi/v1/ticker/price")));
                    foreach (object it in bn)
                    {
                        Dictionary<string, object> d = J.D(it);
                        string sym = J.S2(d["symbol"]);
                        if (!sym.EndsWith("USDT")) continue;
                        string coin = Strip(sym);
                        double v = J.N(d["price"]);
                        if (v > 0) { List<double> l; if (!others.TryGetValue(coin, out l)) { l = new List<double>(); others[coin] = l; } l.Add(v); }
                    }
                }
                catch { }

                try
                {
                    Dictionary<string, object> by = J.D(J.S.DeserializeObject(Get.Url("https://api.bybit.com/v5/market/tickers?category=linear")));
                    foreach (object it in J.A(J.D(by["result"])["list"]))
                    {
                        Dictionary<string, object> d = J.D(it);
                        string sym = J.S2(d["symbol"]);
                        if (!sym.EndsWith("USDT")) continue;
                        string coin = Strip(sym);
                        double v = J.N(d["lastPrice"]);
                        if (v > 0) { List<double> l; if (!others.TryGetValue(coin, out l)) { l = new List<double>(); others[coin] = l; } l.Add(v); }
                    }
                }
                catch { }

                try
                {
                    object[] gt = J.A(J.S.DeserializeObject(Get.Url("https://api.gateio.ws/api/v4/futures/usdt/tickers")));
                    foreach (object it in gt)
                    {
                        Dictionary<string, object> d = J.D(it);
                        string sym = J.S2(d["contract"]);
                        if (!sym.EndsWith("_USDT")) continue;
                        string coin = Strip(sym);
                        double v = J.N(d["last"]);
                        if (v > 0) { List<double> l; if (!others.TryGetValue(coin, out l)) { l = new List<double>(); others[coin] = l; } l.Add(v); }
                    }
                }
                catch { }

                Dictionary<string, Quote> q = new Dictionary<string, Quote>();
                foreach (KeyValuePair<string, double> kv in okxLast)
                {
                    string coin = kv.Key;
                    double last = kv.Value;
                    if (last <= 0) continue;
                    double[] ba = okxBidAsk[coin];
                    double bid = ba[0], ask = ba[1];
                    if (bid <= 0 || ask <= 0) continue;

                    List<double> pool = new List<double>();
                    if (others.ContainsKey(coin)) pool.AddRange(others[coin]);
                    if (pool.Count < 3) continue;   // 至少三家参与才算中位，过滤薄盘假信号
                    pool.Sort();
                    double med = pool[pool.Count / 2];
                    if (med <= 0) continue;

                    double spread = (ask - bid) / ((ask + bid) / 2.0) * 10000.0;
                    double dev = (last / med - 1.0) * 10000.0;
                    double thr = 2 * cfg.FeeBps + spread + cfg.SlippageBps + cfg.ExitBps + cfg.MarginBps;
                    if (thr < 8) thr = 8;

                    Quote qq = new Quote();
                    qq.Coin = coin; qq.OkxId = coin + "-USDT-SWAP";
                    qq.Last = last; qq.Bid = bid; qq.Ask = ask;
                    qq.VolUsdt = okxVol.ContainsKey(coin) ? okxVol[coin] : 0;
                    qq.Median = med; qq.Dev = dev; qq.Spread = spread; qq.Threshold = Math.Ceiling(thr);
                    q.Add(coin, qq);
                }

                // 固定币种模式：只保留指定币，并用配置阈值
                if (!string.IsNullOrEmpty(cfg.FixedSymbols))
                {
                    Dictionary<string, Quote> keep = new Dictionary<string, Quote>();
                    foreach (string nm in cfg.FixedSymbols.Split(','))
                    {
                        string c2 = nm.Trim().ToUpperInvariant();
                        Quote qq2;
                        if (!q.TryGetValue(c2, out qq2)) continue;
                        double th;
                        if (cfg.SymbolThresholds != null && cfg.SymbolThresholds.TryGetValue(c2, out th) && th > 0)
                            qq2.Threshold = th;
                        keep[c2] = qq2;
                    }
                    q = keep;
                }

                quotes = q;
                RenderScan();

                double floatingUsdt = 0;
                foreach (KeyValuePair<string, Pos> kv in pos)
                {
                    Quote qq;
                    if (quotes.TryGetValue(kv.Key, out qq))
                        floatingUsdt += kv.Value.Dir * (qq.Last / kv.Value.Entry - 1.0) * cfg.NotionalUsdt;
                }
                lblStat.Text = string.Format("扫描 {0} 个　|　可交易 {1} 个　|　持仓 {2}/{3}　|　交易 {4} 笔　胜 {5}　|　已实现 {6:+0.00;-0.00} USDT　|　浮动 {7:+0.00;-0.00} USDT",
                    q.Count, lastVisible, pos.Count, cfg.MaxConcurrent, trades, wins, realizedUsdt, floatingUsdt);

                if (cfg.Auto) AutoTrade();
            }
            catch (Exception ex) { Log("扫描异常：" + ex.Message); }
        }

        void RenderScan()
        {
            List<Quote> list = new List<Quote>();
            int dead = 0;
            foreach (Quote q in quotes.Values)
            {
                if (q.VolUsdt < cfg.MinVolUsdt) { dead++; continue; }   // 成交额不足的直接隐藏
                list.Add(q);
            }
            list.Sort(delegate(Quote a, Quote b) { return Math.Abs(b.Dev).CompareTo(Math.Abs(a.Dev)); });

            lastVisible = list.Count; lastHidden = dead;
            int n = Math.Min(cfg.ShowTop, list.Count);
            gridScan.Rows.Clear();
            for (int i = 0; i < n; i++)
            {
                Quote q = list[i];
                bool ok = q.Spread <= cfg.MaxSpreadBps;
                gridScan.Rows.Add(q.Coin,
                    q.Last.ToString("0.#####", CultureInfo.InvariantCulture),
                    q.Median.ToString("0.#####", CultureInfo.InvariantCulture),
                    q.Dev.ToString("+0.0;-0.0", CultureInfo.InvariantCulture),
                    q.Threshold.ToString("0", CultureInfo.InvariantCulture),
                    q.Spread.ToString("0.0", CultureInfo.InvariantCulture),
                    (q.VolUsdt / 1000000).ToString("0.#", CultureInfo.InvariantCulture) + "M");
                bool trig = Math.Abs(q.Dev) >= q.Threshold && ok;
                gridScan.Rows[i].DefaultCellStyle.ForeColor = trig
                    ? (q.Dev > 0 ? Color.FromArgb(240, 130, 130) : Color.FromArgb(120, 220, 140))
                    : (ok ? Color.Gainsboro : Color.Gray);
            }
            RenderPos();
        }

        void RenderPos()
        {
            gridPos.Rows.Clear();
            foreach (KeyValuePair<string, Pos> kv in pos)
            {
                Pos p = kv.Value;
                Quote q;
                if (!quotes.TryGetValue(p.Coin, out q)) continue;
                double pnl = p.Dir * (q.Last / p.Entry - 1.0) * 100.0;
                double pnlUsdt = p.Dir * (q.Last / p.Entry - 1.0) * cfg.NotionalUsdt;
                gridPos.Rows.Add(p.Coin, p.Dir > 0 ? "多" : "空",
                    p.Entry.ToString("0.#####", CultureInfo.InvariantCulture),
                    pnl.ToString("+0.00;-0.00", CultureInfo.InvariantCulture),
                    pnlUsdt.ToString("+0.000;-0.000", CultureInfo.InvariantCulture),
                    (!string.IsNullOrEmpty(p.AlgoId) ? ("原生 " + cfg.TrailingGapPct.ToString("0.##") + "%") : (p.Stop.ToString("0.#####", CultureInfo.InvariantCulture) + (p.Trailing ? " ↑追踪" : " 初始"))),
                    ((DateTime.Now - p.Time).TotalSeconds).ToString("0"));
            }
        }

        void AutoTrade()
        {
            AutoTrade(true);
        }

        void AutoTrade(bool allowOpen)
        {
            List<string> closedNow = new List<string>();

            // ① 管理仓位：更新峰值 → 上移交易所止损单
            foreach (KeyValuePair<string, Pos> kv in pos)
            {
                Pos p = kv.Value;
                Quote q;
                bool hasQ = quotes.TryGetValue(p.Coin, out q);
                if (!hasQ) continue;

                double ex = 0;
                bool flat = posSnap == null ? false : (posSnap.TryGetValue(p.Id, out ex) ? Math.Abs(ex) < 1e-9 : true);
                if (flat)
                {
                    p.ZeroCount++;
                    if ((DateTime.Now - p.OpenedAt).TotalSeconds > 5 && p.ZeroCount >= 3)
                    {
                        string fr = api.LastFill(p.Id);
                        p.RealPnl = fr;
                        Log("[" + p.Coin + "] 仓位已在交易所平掉　成交:" + fr);
                        closedNow.Add(p.Coin);
                    }
                    continue;
                }
                p.ZeroCount = 0;

                double px = q.Last;
                double fpx;
                if (fastPx.TryGetValue(p.Coin, out fpx) && fpx > 0) px = fpx;

                double pnl = p.Dir * (px / p.Entry - 1.0) * 100.0;

                // 更新峰值
                if (p.Dir > 0) { if (px > p.Best) p.Best = px; }
                else { if (px < p.Best) p.Best = px; }

                // 目标止损价
                double want = p.Dir > 0
                    ? p.Best * (1 - cfg.TrailingGapPct / 100.0)
                    : p.Best * (1 + cfg.TrailingGapPct / 100.0);

                bool improve = p.Dir > 0 ? (want > p.Stop) : (want < p.Stop);
                if (improve && Math.Abs(want - p.Stop) / px > 0.0008
                    && (DateTime.Now - p.LastStopMove).TotalSeconds >= cfg.StopMoveGapSec)
                {
                    p.LastStopMove = DateTime.Now;
                    double oldStop = p.Stop;
                    p.Stop = want;
                    if (cfg.Live && cfg.UseNativeTrailing)
                    {
                        if (!string.IsNullOrEmpty(p.AlgoId)) api.CancelAlgo(p.Id, p.AlgoId);
                        string tr = api.PlaceStop(p.Id, p.Dir > 0 ? "sell" : "buy", p.Qty, p.Stop);
                        int ai = tr.IndexOf("\"algoId\":\"");
                        if (ai > 0)
                        {
                            int s2 = ai + 10;
                            int e2 = tr.IndexOf('"', s2);
                            p.AlgoId = tr.Substring(s2, e2 - s2);
                        }
                        Log(string.Format(CultureInfo.InvariantCulture, "[{0}] 止损上移 {1} → {2}　浮盈 {3:+0.00}%",
                            p.Coin, oldStop.ToString("0.########"), p.Stop.ToString("0.########"), pnl));
                    }
                }

                // 兜底：没挂上交易所止损时，用本地判断
                if (string.IsNullOrEmpty(p.AlgoId))
                {
                    bool hit = p.Dir > 0 ? (px <= p.Stop) : (px >= p.Stop);
                    double el = (DateTime.Now - p.Time).TotalSeconds;
                    if (hit) closedNow.Add("");   // 占位，下面单独处理
                    if (hit) { ClosePos(p.Coin, "本地止损"); }
                    else if (el >= cfg.TimeStopSec && pnl < cfg.TrailingStartPct) ClosePos(p.Coin, "超时");
                }
            }

            foreach (string c in closedNow)
            {
                if (string.IsNullOrEmpty(c)) continue;
                if (!pos.ContainsKey(c)) continue;
                Pos p = pos[c];
                double pnl = 0;
                double realUsdt = 0;
                bool fromExchange = false;

                if (!string.IsNullOrEmpty(p.RealPnl))
                {
                    string[] parts = p.RealPnl.Split('|');
                    double rp;
                    if (parts.Length >= 1 && double.TryParse(parts[0], NumberStyles.Any, CultureInfo.InvariantCulture, out rp))
                    {
                        realUsdt = rp;   // 交易所已实现盈亏（USDT）
                        pnl = realUsdt / cfg.NotionalUsdt * 100.0;
                        fromExchange = true;
                    }
                }
                if (!fromExchange)
                {
                    Quote q2; double px = p.Entry;
                    if (quotes.TryGetValue(c, out q2)) px = q2.Last;
                    pnl = p.Dir * (px / p.Entry - 1.0) * 100.0 - 0.10;
                    realUsdt = cfg.NotionalUsdt * pnl / 100.0;
                }
                totalPnl += realUsdt;
                realizedUsdt += realUsdt;
                trades++;
                if (pnl >= 0) wins++;
                pos.Remove(c);
                coolUntil[c] = DateTime.Now.AddSeconds(cfg.CooldownSec);
                Log(string.Format(CultureInfo.InvariantCulture, "[{0}] 平仓完成，净利 {1:+0.00}%（{2} USDT {3}），冷却 {4} 分钟", c, pnl, realUsdt.ToString("+0.000;-0.000"), fromExchange ? "交易所" : "估算", cfg.CooldownSec / 60));
            }

            if (!allowOpen) return;
            if (pos.Count >= cfg.MaxConcurrent) return;
            if ((DateTime.Now - lastOpenAt).TotalSeconds < cfg.MinOpenGapSec) return;

            List<Quote> list = new List<Quote>();
            foreach (Quote q in quotes.Values)
                if (q.VolUsdt >= cfg.MinVolUsdt) list.Add(q);
            list.Sort(delegate(Quote a, Quote b) { return Math.Abs(b.Dev).CompareTo(Math.Abs(a.Dev)); });

            foreach (Quote q in list)
            {
                if (pos.Count >= cfg.MaxConcurrent) break;
                if (pos.ContainsKey(q.Coin)) continue;
                DateTime cu;
                if (coolUntil.TryGetValue(q.Coin, out cu) && DateTime.Now < cu) continue;
                if (q.Spread > cfg.MaxSpreadBps) continue;
                if (Math.Abs(q.Dev) < q.Threshold) continue;
                OpenPos(q);
            }
        }
        void OpenPos(Quote q)
        {
            int dir = q.Dev > 0 ? -1 : 1;   // 偏高做空，偏低做多
            double ctVal = 1;
            if (ctVals.ContainsKey(q.OkxId) && ctVals[q.OkxId] > 0) ctVal = ctVals[q.OkxId];
            double step = 0.01, mn = 0.01;
            if (ctStep.ContainsKey(q.OkxId) && ctStep[q.OkxId] > 0) step = ctStep[q.OkxId];
            if (ctMin.ContainsKey(q.OkxId) && ctMin[q.OkxId] > 0) mn = ctMin[q.OkxId];

            double rawQty = cfg.NotionalUsdt / q.Last / ctVal;
            double qty = Math.Floor(rawQty / step) * step;
            if (qty < mn) qty = mn;   // 小数张（BTC/ETH 支持 0.01 张）
            Log(string.Format("[{0}] {1} 偏离 {2:+0.0} 阈值 {3:N0} 点差 {4:N1}{5}", q.Coin,
                dir > 0 ? "做多" : "做空", q.Dev, q.Threshold, q.Spread, cfg.Live ? "" : "（纸上）"));

            if (cfg.Live)
            {
                string r = api.Market(q.OkxId, dir, qty, "contracts");
                Log("  下单返回：" + (r.Length > 200 ? r.Substring(0, 200) : r));
                if (r.StartsWith("ERR:") || r.IndexOf("\"code\":\"0\"") < 0) { Log("  下单失败"); return; }
            }

            Pos p = new Pos();
            p.Coin = q.Coin; p.Id = p.Coin + "-USDT-SWAP";
            p.Dir = dir; p.Entry = q.Last; p.Time = DateTime.Now; p.Qty = qty;
            p.OpenedAt = DateTime.Now;
            p.ZeroCount = 0;
            p.Best = q.Last;
            p.Stop = dir > 0 ? q.Last * (1 + cfg.StopLossPct / 100.0) : q.Last * (1 - cfg.StopLossPct / 100.0);

            if (cfg.Live && cfg.UseNativeTrailing)
            {
                string tr = api.PlaceStop(q.OkxId, dir > 0 ? "sell" : "buy", qty, p.Stop);
                int ai = tr.IndexOf("\"algoId\":\"");
                if (ai > 0)
                {
                    int s2 = ai + 10;
                    int e2 = tr.IndexOf('"', s2);
                    p.AlgoId = tr.Substring(s2, e2 - s2);
                    Log("  已挂交易所止损 " + p.AlgoId + " @ " + p.Stop.ToString("0.########"));
                }
                else
                {
                    Log("  止损挂单失败：" + (tr.Length > 220 ? tr.Substring(0, 220) : tr));
                }
            }
            if (cfg.Live)
            {
                System.Threading.Thread.Sleep(250);
                string pi = api.PosInfo(q.OkxId);
                string[] pp = pi.Split('|');
                if (pp.Length == 2)
                {
                    double apx;
                    if (double.TryParse(pp[1], NumberStyles.Any, CultureInfo.InvariantCulture, out apx) && apx > 0)
                    {
                        p.Entry = apx;
                        p.Best = apx;
                        p.Stop = dir > 0 ? apx * (1 - cfg.TrailingGapPct / 100.0) : apx * (1 + cfg.TrailingGapPct / 100.0);
                    }
                }
            }
            pos[q.Coin] = p;
            lastOpenAt = DateTime.Now;
        }

        void ClosePos(string coin, string why)
        {
            Pos p;
            if (!pos.TryGetValue(coin, out p)) return;
            Quote q;
            double pnl = 0;
            if (quotes.TryGetValue(coin, out q)) pnl = p.Dir * (q.Last / p.Entry - 1.0) * 100.0 - 0.10;
            totalPnl += cfg.NotionalUsdt * pnl / 100.0;
            trades++;
            if (pnl >= 0) wins++;
            if (cfg.Live)
            {
                if (!string.IsNullOrEmpty(p.AlgoId))
                {
                    string cr = api.CancelAlgo(p.Id, p.AlgoId);
                    Log("  撤销原生止损：" + (cr.Length > 120 ? cr.Substring(0, 120) : cr));
                }
                string r = api.Market(p.Id, -p.Dir, p.Qty, "contracts");
                Log(string.Format("[{0}] 平仓单：{1}", coin, r.Length > 160 ? r.Substring(0, 160) : r));
            }
            pos.Remove(coin);
            coolUntil[coin] = DateTime.Now.AddSeconds(cfg.CooldownSec);
            Log(string.Format("[{0}] 平仓（{1}）净利 {2:+0.00}%，冷却 {3} 分钟", coin, why, pnl, cfg.CooldownSec / 60));
        }

        void FlatAll()
        {
            Log("开始全部平仓…");
            List<string> keys = new List<string>(pos.Keys);
            foreach (string k in keys) ClosePos(k, "手动平仓");
            pos.Clear();
            Log("全部平仓完成");
        }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)12288; }
            catch { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new ScanForm());
        }
    }
}
