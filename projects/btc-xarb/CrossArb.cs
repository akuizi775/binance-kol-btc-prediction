using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using System.Web.Script.Serialization;

namespace CrossArb
{
    public class Config
    {
        public string OkxKey = "", OkxSecret = "", OkxPass = "";
        public string GateKey = "", GateSecret = "";
        public double NotionalUsdt = 10;
        public int Leverage = 3;

        // ---- 成本口径（bps，单腿单边 taker）----
        public double FeeOkx = 5;          // 欧易永续 taker 0.05%
        public double FeeGate = 5;         // 芝麻永续 taker 0.05%
        public double SlippageBps = 2;     // 四次过盘口的总滑点（开2次+平2次）
        public double FundingBpsPer8h = 0; // 持仓穿过资金费结算点时按这个估

        public double EnterNetBps = 12;    // 扣掉往返成本后，净利≥此值才开仓
        public double TargetNetBps = 8;    // 收敛到目标净利就落袋
        public double ExitResidualBps = 1; // 残留价差收到这个值也算收敛
        public double MinVolUsdt = 5000000;
        public double MaxGrossBps = 120;   // 毛差超过此值视为同名不同币，跳过
        public double MaxSpreadBps = 15;
        public int TimeoutSec = 300;
        public double StopLossPct = 0;     // 0 = 关闭强平（按"取消限制"的要求）
        public bool Auto = false;
        public bool Live = false;
        public int ScanMs = 2000;
        public int CooldownSec = 0;        // 0 = 不做单币冷却
        public int MinOpenGapSec = 0;      // 0 = 不限开仓间隔

        // 往返总成本 = 开仓两腿 + 平仓两腿 + 滑点
        public double RoundTripCostBps()
        {
            return 2.0 * (FeeOkx + FeeGate) + SlippageBps;
        }
        // —— 下面两个只是为了兼容旧字段名 ——
        public double CostBps() { return RoundTripCostBps(); }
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

    public static class H
    {
        public static string Get(string url)
        {
            using (WebClient wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "Mozilla/5.0 CrossArb/1.0";
                wc.Encoding = Encoding.UTF8;
                return wc.DownloadString(url);
            }
        }

        public static string Send(string method, string url, string apiKey, string body)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = 8000;
            req.ContentType = "application/json";
            req.UserAgent = "CrossArb/1.0";
            if (!string.IsNullOrEmpty(apiKey)) req.Headers["X-MBX-APIKEY"] = apiKey;
            if (!string.IsNullOrEmpty(body))
            {
                byte[] d = Encoding.UTF8.GetBytes(body);
                req.ContentLength = d.Length;
                using (Stream s = req.GetRequestStream()) s.Write(d, 0, d.Length);
            }
            try
            {
                using (HttpWebResponse r = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch (WebException we)
            {
                if (we.Response != null)
                    using (StreamReader sr = new StreamReader(we.Response.GetResponseStream(), Encoding.UTF8))
                        return "ERR:" + sr.ReadToEnd();
                return "ERR:" + we.Message;
            }
        }
    }

    public class Okx
    {
        string k, s, p;
        public Okx(string k, string s, string p) { this.k = k; this.s = s; this.p = p; }

        public string Call(string method, string path, string query, string body)
        {
            string ts = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            string qs = string.IsNullOrEmpty(query) ? "" : "?" + query;
            string msg = ts + method + path + qs + (body ?? "");
            string sign;
            using (var h = new HMACSHA256(Encoding.UTF8.GetBytes(s)))
                sign = Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(msg)));
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create("https://www.okx.com" + path + qs);
            req.Method = method;
            req.Timeout = 8000;
            req.ContentType = "application/json";
            req.Headers["OK-ACCESS-KEY"] = k;
            req.Headers["OK-ACCESS-SIGN"] = sign;
            req.Headers["OK-ACCESS-TIMESTAMP"] = ts;
            req.Headers["OK-ACCESS-PASSPHRASE"] = p;
            if (!string.IsNullOrEmpty(body))
            {
                byte[] d = Encoding.UTF8.GetBytes(body);
                req.ContentLength = d.Length;
                using (var st = req.GetRequestStream()) st.Write(d, 0, d.Length);
            }
            try
            {
                using (var r = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch (WebException we)
            {
                if (we.Response != null)
                    using (var sr = new StreamReader(we.Response.GetResponseStream(), Encoding.UTF8))
                        return "ERR:" + sr.ReadToEnd();
                return "ERR:" + we.Message;
            }
        }

        public string Order(string instId, string side, double sz)
        {
            string body = string.Format(CultureInfo.InvariantCulture,
                "{{\"instId\":\"{0}\",\"tdMode\":\"cross\",\"side\":\"{1}\",\"ordType\":\"market\",\"sz\":\"{2}\"}}",
                instId, side, sz.ToString("0.####", CultureInfo.InvariantCulture));
            return Call("POST", "/api/v5/trade/order", "", body);
        }

        public string SetLev(string instId, int lev)
        {
            return Call("POST", "/api/v5/account/set-leverage", "", "{\"instId\":\"" + instId + "\",\"lever\":\"" + lev + "\",\"mgnMode\":\"cross\"}");
        }

        public double AvailUsdt()
        {
            try
            {
                string r = Call("GET", "/api/v5/account/balance", "ccy=USDT", "");
                if (r.StartsWith("ERR:")) return double.NaN;
                Dictionary<string, object> o = J.D(J.S.DeserializeObject(r));
                object[] arr = J.A(o["data"]);
                if (arr.Length == 0) return double.NaN;
                foreach (object it in J.A(J.D(arr[0])["details"]))
                {
                    Dictionary<string, object> d = J.D(it);
                    if (J.S2(d["ccy"]) == "USDT") return J.N(d["availBal"]);
                }
                return double.NaN;
            }
            catch { return double.NaN; }
        }

        public double Pos(string instId)
        {
            try
            {
                string r = Call("GET", "/api/v5/account/positions", "instId=" + instId, "");
                if (r.StartsWith("ERR:")) return double.NaN;
                Dictionary<string, object> o = J.D(J.S.DeserializeObject(r));
                foreach (object it in J.A(o["data"]))
                {
                    Dictionary<string, object> p2 = J.D(it);
                    double v = J.N(p2["pos"]);
                    if (Math.Abs(v) < 1e-12) continue;
                    if (J.S2(p2["posSide"]) == "short") return -Math.Abs(v);
                    return Math.Abs(v);
                }
                return 0;
            }
            catch { return double.NaN; }
        }
    }

    public class Gate
    {
        string k, s;
        public Gate(string k, string s) { this.k = k; this.s = s; }

        public string Call(string method, string path, string query, string body)
        {
            string ts = ((long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds).ToString();
            string fullPath = "/api/v4" + path;
            string q = query ?? "", b = body ?? "";
            string bh;
            using (SHA512 sha = SHA512.Create())
                bh = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(b))).Replace("-", "").ToLowerInvariant();
            string msg = method + "\n" + fullPath + "\n" + q + "\n" + bh + "\n" + ts;
            string sig;
            using (HMACSHA512 h = new HMACSHA512(Encoding.UTF8.GetBytes(s)))
                sig = BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(msg))).Replace("-", "").ToLowerInvariant();
            string url = "https://api.gateio.ws" + fullPath + (q.Length > 0 ? "?" + q : "");
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = 8000;
            req.Headers["KEY"] = k;
            req.Headers["Timestamp"] = ts;
            req.Headers["SIGN"] = sig;
            req.ContentType = "application/json";
            req.UserAgent = "CrossArb/1.0";
            if (b.Length > 0)
            {
                byte[] d = Encoding.UTF8.GetBytes(b);
                req.ContentLength = d.Length;
                using (var st = req.GetRequestStream()) st.Write(d, 0, d.Length);
            }
            try
            {
                using (var r = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch (WebException we)
            {
                if (we.Response != null)
                    using (var sr = new StreamReader(we.Response.GetResponseStream(), Encoding.UTF8))
                        return "ERR:" + sr.ReadToEnd();
                return "ERR:" + we.Message;
            }
        }

        public string Order(string contract, int size)
        {
            return OrderLimit(contract, size, 0);
        }

        public string OrderLimit(string contract, int size, double price)
        {
            string body = string.Format(CultureInfo.InvariantCulture,
                "{{\"contract\":\"{0}\",\"size\":{1},\"price\":\"{2}\",\"tif\":\"ioc\"}}",
                contract, size, price > 0 ? price.ToString("0.########", CultureInfo.InvariantCulture) : "0");
            return Call("POST", "/futures/usdt/orders", "", body);
        }

        public string SetLev(string contract, int lev)
        {
            return Call("POST", "/futures/usdt/positions/" + contract + "/leverage", "leverage=" + lev, "");
        }

        public double Pos(string contract)
        {
            try
            {
                string r = Call("GET", "/futures/usdt/positions/" + contract, "", null);
                if (r.StartsWith("ERR:")) return double.NaN;
                object parsed = J.S.DeserializeObject(r);
                Dictionary<string, object> p2 = null;
                object[] arr = parsed as object[];
                if (arr != null) { if (arr.Length == 0) return 0; p2 = J.D(arr[0]); }
                else p2 = parsed as Dictionary<string, object>;
                return p2 == null ? 0 : J.N(p2["size"]);
            }
            catch { return double.NaN; }
        }
    }

    public class Arb
    {
        public string Coin;
        public string BuyVenue, SellVenue;
        public double BuyPx, SellPx;
        public double Gross, Cost, Net;
        public double OkxBid, OkxAsk, GateBid, GateAsk;
        public double OkxVol, GateVol;
    }

    public class Deal
    {
        public string Coin;
        public string BuyVenue, SellVenue;
        public double BuyEntry, SellEntry;
        public double Qty;          // 币数
        public double OkxSz, GateSz;
        public double EntryGross;   // 开仓时的毛差 bps
        public double EntryCost;    // 开仓时锁定的往返成本 bps
        public double EntryNet;     // 开仓时的预估净利 bps
        public DateTime OpenAt;
    }

    public class Form1 : Form
    {
        Config cfg;
        Okx okx;
        Gate gate;
        System.Windows.Forms.Timer t;
        DataGridView grid, gridPos;
        TextBox log;
        Label stat;
        Button btnAuto;
        bool running;
        List<Arb> last = new List<Arb>();
        Deal deal = null;
        Dictionary<string, double> ctVal = new Dictionary<string, double>();
        Dictionary<string, double> ctMin = new Dictionary<string, double>();
        Dictionary<string, double> ctStep = new Dictionary<string, double>();
        Dictionary<string, double> gateMult = new Dictionary<string, double>();
        DateTime lastClose = DateTime.MinValue;
        DateTime lastOpen = DateTime.MinValue;
        Dictionary<string, DateTime> coinCool = new Dictionary<string, DateTime>();
        double realized = 0;
        int trades = 0, wins = 0;

        public Form1()
        {
            Text = "跨所价差套利 · 欧易 ↔ 芝麻";
            Width = 1220;
            Height = 820;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(24, 24, 28);
            Font = new Font("Microsoft YaHei UI", 9f);

            cfg = LoadCfg();
            LoadKeys();
            okx = new Okx(cfg.OkxKey, cfg.OkxSecret, cfg.OkxPass);
            gate = new Gate(cfg.GateKey, cfg.GateSecret);

            Label head = new Label();
            head.AutoSize = false;
            head.Size = new Size(1190, 22);
            head.Location = new Point(10, 8);
            head.ForeColor = cfg.Live ? Color.OrangeRed : Color.Gainsboro;
            head.Text = string.Format(
                "{0}　|　单笔 {1} USDT　|　往返成本 {2} bps（开{3}+平{3}+滑点{4}）　|　开仓需净利 ≥{5} bps（毛差 ≥{6}）　|　目标净利 {7} bps　|　超时 {8}s　|　止损 {9}",
                cfg.Live ? "实盘" : "DryRun", cfg.NotionalUsdt, cfg.RoundTripCostBps(), cfg.FeeOkx + cfg.FeeGate,
                cfg.SlippageBps, cfg.EnterNetBps, cfg.RoundTripCostBps() + cfg.EnterNetBps,
                cfg.TargetNetBps, cfg.TimeoutSec, cfg.StopLossPct > 0 ? cfg.StopLossPct + "%" : "关");
            Controls.Add(head);

            stat = new Label();
            stat.AutoSize = false;
            stat.Size = new Size(1190, 20);
            stat.Location = new Point(10, 30);
            stat.ForeColor = Color.Gainsboro;
            stat.Text = "未开始";
            Controls.Add(stat);

            grid = MakeGrid(56, 330);
            grid.Columns.Add("c", "币种");
            grid.Columns.Add("bv", "买入所");
            grid.Columns.Add("bp", "买入价");
            grid.Columns.Add("sv", "卖出所");
            grid.Columns.Add("sp", "卖出价");
            grid.Columns.Add("g", "毛差 bps");
            grid.Columns.Add("cost", "往返成本 bps");
            grid.Columns.Add("n", "净利 bps");
            grid.Columns.Add("u", "净利 USDT");
            grid.Columns.Add("v", "成交额");
            Controls.Add(grid);

            Label l2 = new Label();
            l2.AutoSize = false;
            l2.Size = new Size(1190, 20);
            l2.Location = new Point(10, 392);
            l2.ForeColor = Color.Silver;
            l2.Text = "当前套利仓位";
            Controls.Add(l2);

            gridPos = MakeGrid(414, 120);
            gridPos.Columns.Add("c", "币种");
            gridPos.Columns.Add("b", "腿1");
            gridPos.Columns.Add("s", "腿2");
            gridPos.Columns.Add("g0", "开仓毛差");
            gridPos.Columns.Add("g1", "当前毛差");
            gridPos.Columns.Add("cp", "已收敛 bps");
            gridPos.Columns.Add("nt", "预计净利 bps");
            gridPos.Columns.Add("t", "已持秒");
            Controls.Add(gridPos);

            Button bs = MakeBtn("开始扫描", 10, 542, 110);
            bs.Click += delegate { running = true; Log("开始扫描"); };
            Button bt = MakeBtn("停止", 128, 542, 90);
            bt.Click += delegate { running = false; Log("已停止"); };
            btnAuto = MakeBtn(cfg.Auto ? "自动交易：开" : "自动交易：关", 226, 542, 140);
            btnAuto.Click += delegate
            {
                cfg.Auto = !cfg.Auto;
                btnAuto.Text = cfg.Auto ? "自动交易：开" : "自动交易：关";
                Log("自动交易 " + (cfg.Auto ? "开启" : "关闭"));
            };
            Button bf = MakeBtn("全部平仓", 374, 542, 110);
            bf.Click += delegate { CloseDeal("手动"); };
            Button btest = MakeBtn("测试鉴权", 492, 542, 100);
            btest.Click += delegate { TestAuth(); };

            log = new TextBox();
            log.Multiline = true;
            log.ScrollBars = ScrollBars.Vertical;
            log.Location = new Point(10, 578);
            log.Size = new Size(1190, 170);
            log.BackColor = Color.FromArgb(16, 16, 20);
            log.ForeColor = Color.Gainsboro;
            log.Font = new Font("Consolas", 9f);
            log.ReadOnly = true;
            Controls.Add(log);

            if (pendingLog.Length > 0) { log.AppendText(pendingLog); pendingLog = ""; }
            Log(string.Format("密钥：欧易 {0}　芝麻 {1}",
                cfg.OkxKey.Length > 0 ? "已填(" + cfg.OkxKey.Length + "位)" : "空",
                cfg.GateKey.Length > 0 ? "已填(" + cfg.GateKey.Length + "位)" : "空"));

            t = new System.Windows.Forms.Timer();
            t.Interval = cfg.ScanMs;
            t.Tick += delegate { Scan(); };
            t.Start();
        }

        DataGridView MakeGrid(int y, int h)
        {
            DataGridView g = new DataGridView();
            g.Location = new Point(10, y);
            g.Size = new Size(1190, h);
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

        void LoadKeys()
        {
            try
            {
                string p = Path.Combine(Application.StartupPath, "keys.txt");
                if (!File.Exists(p)) return;
                List<string> v = new List<string>();
                foreach (string line in File.ReadAllLines(p, Encoding.UTF8))
                {
                    string x = line.Trim();
                    if (x.Length > 0 && !x.StartsWith("#")) v.Add(x);
                }
                if (v.Count >= 5)
                {
                    cfg.OkxKey = v[0]; cfg.OkxSecret = v[1]; cfg.OkxPass = v[2];
                    cfg.GateKey = v[3]; cfg.GateSecret = v[4];
                    Log("已从 keys.txt 读取密钥");
                }
            }
            catch { }
        }

        string pendingLog = "";
        void Log(string s)
        {
            string line = DateTime.Now.ToString("HH:mm:ss") + "  " + s + Environment.NewLine;
            if (log == null) { pendingLog += line; return; }
            log.AppendText(line);
        }

        static string Coin(string sym)
        {
            string x = sym.Replace("-USDT-SWAP", "").Replace("_USDT", "").Replace("USDT", "");
            return x.Replace("-", "").Replace("_", "");
        }

        void LoadSpecs()
        {
            if (ctVal.Count > 0) return;
            try
            {
                Dictionary<string, object> o = J.D(J.S.DeserializeObject(H.Get("https://www.okx.com/api/v5/public/instruments?instType=SWAP")));
                foreach (object it in J.A(o["data"]))
                {
                    Dictionary<string, object> d = J.D(it);
                    string id = J.S2(d["instId"]);
                    ctVal[id] = J.N(d["ctVal"]);
                    ctMin[id] = J.N(d["minSz"]);
                    ctStep[id] = J.N(d["lotSz"]);
                }
            }
            catch { }
        }

        void TestAuth()
        {
            System.Threading.Tasks.Task.Factory.StartNew(delegate
            {
                string r1 = okx.Call("GET", "/api/v5/account/balance", "", "");
                BeginInvoke(new Action(delegate
                {
                    Log("欧易：" + (r1.StartsWith("ERR:") ? "失败 " + r1.Substring(0, Math.Min(160, r1.Length)) : "成功 " + r1.Substring(0, Math.Min(120, r1.Length))));
                }));

                string r2 = gate.Call("GET", "/futures/usdt/accounts", "", null);
                BeginInvoke(new Action(delegate
                {
                    Log("芝麻：" + (r2.StartsWith("ERR:") ? "失败 " + r2.Substring(0, Math.Min(160, r2.Length)) : "成功 " + r2.Substring(0, Math.Min(120, r2.Length))));
                }));
            });
        }

        void Scan()
        {
            if (!running) return;
            try
            {
                LoadSpecs();
                Dictionary<string, Arb> map = new Dictionary<string, Arb>();

                Dictionary<string, double[]> okxQ = new Dictionary<string, double[]>();
                try
                {
                    Dictionary<string, object> o = J.D(J.S.DeserializeObject(H.Get("https://www.okx.com/api/v5/market/tickers?instType=SWAP")));
                    foreach (object it in J.A(o["data"]))
                    {
                        Dictionary<string, object> d = J.D(it);
                        string id = J.S2(d["instId"]);
                        if (!id.EndsWith("-USDT-SWAP")) continue;
                        string c = Coin(id);
                        okxQ[c] = new double[] { J.N(d["bidPx"]), J.N(d["askPx"]), J.N(d["volCcy24h"]) * J.N(d["last"]) };
                    }
                }
                catch (Exception ex) { Log("欧易行情失败：" + ex.Message); return; }

                Dictionary<string, double[]> gateQ = new Dictionary<string, double[]>();
                try
                {
                    object[] arr = J.A(J.S.DeserializeObject(H.Get("https://api.gateio.ws/api/v4/futures/usdt/tickers")));
                    foreach (object it in arr)
                    {
                        Dictionary<string, object> d = J.D(it);
                        string sym = J.S2(d["contract"]);
                        if (!sym.EndsWith("_USDT")) continue;
                        string c = Coin(sym);
                        gateQ[c] = new double[] { J.N(d["highest_bid"]), J.N(d["lowest_ask"]), J.N(d["volume_24h_quote"]), J.N(d["quanto_multiplier"]) };
                    }
                }
                catch (Exception ex) { Log("芝麻行情失败：" + ex.Message); return; }

                double cost = cfg.RoundTripCostBps();   // 开仓两腿 + 平仓两腿 + 滑点
                List<Arb> list = new List<Arb>();

                foreach (KeyValuePair<string, double[]> kv in okxQ)
                {
                    string c = kv.Key;
                    if (!gateQ.ContainsKey(c)) continue;
                    double[] o = kv.Value, g = gateQ[c];
                    if (o[0] <= 0 || o[1] <= 0 || g[0] <= 0 || g[1] <= 0) continue;

                    double g1 = (g[0] / o[1] - 1) * 10000;   // 欧易买、芝麻卖
                    double g2 = (o[0] / g[1] - 1) * 10000;   // 芝麻买、欧易卖

                    Arb a = null;
                    if (g1 >= g2)
                    {
                        a = new Arb();
                        a.BuyVenue = "欧易"; a.SellVenue = "芝麻";
                        a.BuyPx = o[1]; a.SellPx = g[0]; a.Gross = g1;
                    }
                    else
                    {
                        a = new Arb();
                        a.BuyVenue = "芝麻"; a.SellVenue = "欧易";
                        a.BuyPx = g[1]; a.SellPx = o[0]; a.Gross = g2;
                    }
                    if (a.Gross > cfg.MaxGrossBps) continue;   // 同名不同币，跳过
                    a.Coin = c;
                    a.Cost = cost;
                    a.Net = a.Gross - cost;
                    a.OkxBid = o[0]; a.OkxAsk = o[1]; a.OkxVol = o[2];
                    a.GateBid = g[0]; a.GateAsk = g[1]; a.GateVol = g[2];
                    if (gateMult.ContainsKey(c) == false && g.Length > 3) gateMult[c] = g[3];
                    list.Add(a);
                }

                List<Arb> show = new List<Arb>();
                foreach (Arb a in list) if (a.OkxVol >= cfg.MinVolUsdt && a.GateVol >= cfg.MinVolUsdt) show.Add(a);
                show.Sort(delegate(Arb x, Arb y) { return y.Net.CompareTo(x.Net); });
                last = list;
                list = show;
                Render(list);

                int ok = 0;
                foreach (Arb a in list) if (a.Net >= cfg.EnterNetBps && a.OkxVol >= cfg.MinVolUsdt && a.GateVol >= cfg.MinVolUsdt) ok++;
                stat.Text = string.Format(CultureInfo.InvariantCulture,
                    "比对 {0} 个币　|　净利≥{1}bps 达标：{2} 个　|　{3}　|　已平 {4} 笔 胜 {5}　|　已实现 {6:0.0000} USDT",
                    list.Count, cfg.EnterNetBps, ok, deal == null ? "无持仓" : "持仓中", trades, wins, realized);

                if (cfg.Auto) AutoTrade(list);
            }
            catch (Exception ex) { Log("异常：" + ex.Message); }
        }

        void Render(List<Arb> list)
        {
            grid.Rows.Clear();
            int n = Math.Min(40, list.Count);
            for (int i = 0; i < n; i++)
            {
                Arb a = list[i];
                grid.Rows.Add(a.Coin, a.BuyVenue, a.BuyPx.ToString("0.########", CultureInfo.InvariantCulture),
                    a.SellVenue, a.SellPx.ToString("0.########", CultureInfo.InvariantCulture),
                    a.Gross.ToString("0.0", CultureInfo.InvariantCulture),
                    a.Cost.ToString("0.0", CultureInfo.InvariantCulture),
                    a.Net.ToString("0.0", CultureInfo.InvariantCulture),
                    (a.Net / 10000.0 * cfg.NotionalUsdt).ToString("0.0000", CultureInfo.InvariantCulture),
                    (Math.Min(a.OkxVol, a.GateVol) / 1000000).ToString("0.#", CultureInfo.InvariantCulture) + "M");
                bool good = a.Net >= cfg.EnterNetBps && a.OkxVol >= cfg.MinVolUsdt && a.GateVol >= cfg.MinVolUsdt;
                grid.Rows[i].DefaultCellStyle.ForeColor = good ? Color.FromArgb(120, 220, 140) : Color.Gainsboro;
            }

            gridPos.Rows.Clear();
            if (deal != null)
            {
                Arb cur = null;
                foreach (Arb a in list) if (a.Coin == deal.Coin) { cur = a; break; }
                string curGross = "—", capture = "—", netNow = "—";
                if (cur != null)
                {
                    double cap = deal.EntryGross - cur.Gross;
                    double nw = cap - deal.EntryCost;
                    curGross = cur.Gross.ToString("0.0", CultureInfo.InvariantCulture);
                    capture = cap.ToString("+0.0;-0.0", CultureInfo.InvariantCulture);
                    netNow = nw.ToString("+0.0;-0.0", CultureInfo.InvariantCulture);
                }
                gridPos.Rows.Add(deal.Coin, deal.BuyVenue + " 多", deal.SellVenue + " 空",
                    deal.EntryGross.ToString("0.0", CultureInfo.InvariantCulture),
                    curGross, capture, netNow,
                    ((DateTime.Now - deal.OpenAt).TotalSeconds).ToString("0"));
                gridPos.Rows[0].DefaultCellStyle.ForeColor = Color.FromArgb(120, 220, 140);
            }
        }

        void AutoTrade(List<Arb> list)
        {
            if (deal != null)
            {
                Arb cur = null;
                foreach (Arb a in list) if (a.Coin == deal.Coin) { cur = a; break; }
                if (cur == null) return;

                double el = (DateTime.Now - deal.OpenAt).TotalSeconds;
                double buyNow = deal.BuyVenue == "欧易" ? cur.OkxAsk : cur.GateAsk;
                double sellNow = deal.SellVenue == "欧易" ? cur.OkxBid : cur.GateBid;
                double pnlPct = ((sellNow / deal.SellEntry) - (buyNow / deal.BuyEntry)) * 100.0;

                // 关键修正：赚的是「收敛量」= 开仓毛差 − 当前毛差，
                // 不是「当前净差」。旧写法在净差降到 2bps 时就平，等于只吃到 10bps
                // 收敛却付了 20bps 手续费，必亏。
                double capture = deal.EntryGross - cur.Gross;
                double netNow = capture - deal.EntryCost;

                if (capture >= deal.EntryCost + cfg.TargetNetBps)
                    CloseDeal(string.Format(CultureInfo.InvariantCulture,
                        "达标 收敛{0:0.0}bps 净{1:0.0}bps", capture, netNow));
                else if (cur.Gross <= cfg.ExitResidualBps)
                    CloseDeal(string.Format(CultureInfo.InvariantCulture,
                        "收敛 残留{0:0.0}bps 净{1:0.0}bps", cur.Gross, netNow));
                else if (el >= cfg.TimeoutSec)
                    CloseDeal(string.Format(CultureInfo.InvariantCulture,
                        "超时 收敛{0:0.0}bps 净{1:0.0}bps", capture, netNow));
                else if (cfg.StopLossPct > 0 && pnlPct <= -cfg.StopLossPct) CloseDeal("止损");
                return;
            }

            if ((DateTime.Now - lastOpen).TotalSeconds < cfg.MinOpenGapSec) return;

            foreach (Arb a in list)
            {
                if (a.Net < cfg.EnterNetBps) continue;
                DateTime cu;
                if (coinCool.TryGetValue(a.Coin, out cu) && DateTime.Now < cu) continue;
                if (a.OkxVol < cfg.MinVolUsdt || a.GateVol < cfg.MinVolUsdt) continue;
                OpenDeal(a);
                return;
            }
        }

        double OkxSz(string instId, double price, double notional)
        {
            double cv = ctVal.ContainsKey(instId) ? ctVal[instId] : 1;
            double step = ctStep.ContainsKey(instId) ? ctStep[instId] : 0.01;
            double mn = ctMin.ContainsKey(instId) ? ctMin[instId] : 0.01;
            double q = notional / price / cv;
            q = Math.Floor(q / step) * step;
            if (q < mn) q = mn;
            return q;
        }

        int GateSz(string coin, double price, double notional)
        {
            double m = gateMult.ContainsKey(coin) ? gateMult[coin] : 1;
            double q = notional / price / m;
            int n = (int)Math.Round(q);
            return n < 1 ? 1 : n;
        }

        void OpenDeal(Arb a)
        {
            string okxId = a.Coin + "-USDT-SWAP";
            string gateId = a.Coin + "_USDT";

            double buyPx = a.BuyPx, sellPx = a.SellPx;
            double okxQty = OkxSz(okxId, a.OkxAsk, cfg.NotionalUsdt);
            double gateQty = GateSz(a.Coin, a.GateAsk, cfg.NotionalUsdt);

            Log(string.Format(CultureInfo.InvariantCulture,
                "[{0}] 毛差 {1:0.0} bps − 成本 {2:0.0} = 净利 {3:0.0} bps（{4:0.0000} USDT）　{5} 买 @ {6}　{7} 卖 @ {8}",
                a.Coin, a.Gross, a.Cost, a.Net, a.Net / 10000.0 * cfg.NotionalUsdt,
                a.BuyVenue, buyPx.ToString("0.########"), a.SellVenue, sellPx.ToString("0.########")));

            if (!cfg.Live)
            {
                Log(string.Format("  [DryRun] 欧易 sz={0}　芝麻 size={1} 张", okxQty, gateQty));
                return;
            }

            okx.SetLev(okxId, cfg.Leverage);
            gate.SetLev(gateId, cfg.Leverage);

            double needMargin = cfg.NotionalUsdt / cfg.Leverage;
            double avail = okx.AvailUsdt();
            if (!double.IsNaN(avail) && avail < needMargin * 1.15)
            {
                Log(string.Format(CultureInfo.InvariantCulture, "  欧易可用 {0:N2} USDT，不足需要 {1:N2}，跳过", avail, needMargin));
                return;
            }

            string r1, r2;
            if (a.BuyVenue == "欧易")
                r1 = okx.Order(okxId, "buy", okxQty);
            else
                r1 = gate.OrderLimit(gateId, (int)gateQty, a.BuyPx);

            if (IsErr(r1))
            {
                Log("  腿1失败：" + Trim(r1) + "　放弃");
                return;
            }

            if (a.SellVenue == "欧易")
                r2 = okx.Order(okxId, "sell", okxQty);
            else
                r2 = gate.OrderLimit(gateId, -(int)gateQty, a.SellPx);

            if (IsErr(r2))
            {
                Log("  腿2失败：" + Trim(r2) + "　立即平掉腿1");
                if (a.BuyVenue == "欧易")
                    Log("   回滚欧易：" + Trim(okx.Order(okxId, "sell", okxQty)));
                else
                    Log("   回滚芝麻：" + Trim(gate.OrderLimit(gateId, -(int)gateQty, a.BuyPx * 0.995)));
                return;
            }

            deal = new Deal();
            deal.Coin = a.Coin; deal.BuyVenue = a.BuyVenue; deal.SellVenue = a.SellVenue;
            deal.BuyEntry = buyPx; deal.SellEntry = sellPx;
            deal.OkxSz = okxQty; deal.GateSz = gateQty;
            deal.EntryGross = a.Gross; deal.EntryCost = a.Cost;
            deal.EntryNet = a.Net; deal.OpenAt = DateTime.Now;
            lastOpen = DateTime.Now;
            Log(string.Format("  开仓完成，净差 {0:N1} bps", a.Net));
        }

        bool IsErr(string r)
        {
            if (string.IsNullOrEmpty(r)) return true;
            if (r.StartsWith("ERR:")) return true;
            if (r.IndexOf("\"label\"") >= 0) return true;          // 芝麻错误
            if (r.IndexOf("\"code\":\"1\"") >= 0) return true;      // 欧易错误
            if (r.IndexOf("\"sCode\":\"0\"") < 0 && r.IndexOf("\"id\"") < 0 && r.IndexOf("\"ordId\"") < 0) return true;
            return false;
        }

        string Trim(string s)
        {
            return s.Length > 200 ? s.Substring(0, 200) : s;
        }

        void CloseDeal(string why)
        {
            if (deal == null) return;
            Log("平仓（" + why + "）" + deal.Coin);

            if (cfg.Live)
            {
                string okxId = deal.Coin + "-USDT-SWAP";
                string gateId = deal.Coin + "_USDT";
                double okxPos = okx.Pos(okxId);
                double gatePos = gate.Pos(gateId);

                if (!double.IsNaN(okxPos) && Math.Abs(okxPos) > 1e-12)
                    Log("  欧易平：" + Trim(okx.Order(okxId, okxPos > 0 ? "sell" : "buy", Math.Abs(okxPos))));
                if (!double.IsNaN(gatePos) && Math.Abs(gatePos) > 1e-9)
                    Log("  芝麻平：" + Trim(gate.Order(gateId, (int)-gatePos)));
            }

            Arb cur = null;
            foreach (Arb a in last) if (a.Coin == deal.Coin) { cur = a; break; }

            double capture = 0, netBps = 0, usdt = 0;
            if (cur != null)
            {
                capture = deal.EntryGross - cur.Gross;
                netBps = capture - deal.EntryCost;
                usdt = netBps / 10000.0 * cfg.NotionalUsdt;
                realized += usdt;
                if (netBps > 0) wins++;

                Log(string.Format(CultureInfo.InvariantCulture,
                    "  开仓毛差 {0:0.0} → 平仓毛差 {1:0.0}，收敛 {2:0.0} bps，扣成本 {3:0.0} → 净 {4:0.0} bps = {5:0.0000} USDT",
                    deal.EntryGross, cur.Gross, capture, deal.EntryCost, netBps, usdt));

                try
                {
                    string csv = Path.Combine(Application.StartupPath, "deals.csv");
                    if (!File.Exists(csv))
                        File.AppendAllText(csv, "时间,币种,买入腿,卖出腿,开仓毛差bps,平仓毛差bps,收敛bps,成本bps,净利bps,净利USDT,原因\r\n", Encoding.UTF8);
                    File.AppendAllText(csv, string.Format(CultureInfo.InvariantCulture,
                        "{0},{1},{2},{3},{4:0.0},{5:0.0},{6:0.0},{7:0.0},{8:0.0},{9:0.0000},{10}\r\n",
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), deal.Coin, deal.BuyVenue, deal.SellVenue,
                        deal.EntryGross, cur.Gross, capture, deal.EntryCost, netBps, usdt, why), Encoding.UTF8);
                }
                catch { }
            }

            trades++;
            Log(string.Format(CultureInfo.InvariantCulture,
                "  累计：{0} 笔，胜 {1}，已实现 {2:0.0000} USDT", trades, wins, realized));

            string cc = deal.Coin;
            if (cfg.CooldownSec > 0)
            {
                coinCool[cc] = DateTime.Now.AddSeconds(cfg.CooldownSec);
                Log("  " + cc + " 冷却 " + cfg.CooldownSec + " 秒");
            }
            deal = null;
            lastClose = DateTime.Now;
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            if (args != null && args.Length > 0 && args[0] == "--selftest")
            {
                SelfTest();
                return;
            }
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)12288; }
            catch { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e)
            {
                try { File.AppendAllText(Path.Combine(Application.StartupPath, "err.log"), DateTime.Now.ToString("HH:mm:ss") + " " + e.Exception + Environment.NewLine); } catch { }
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                try { File.AppendAllText(Path.Combine(Application.StartupPath, "err.log"), DateTime.Now.ToString("HH:mm:ss") + " " + e.ExceptionObject + Environment.NewLine); } catch { }
            };
            Application.Run(new Form1());
        }

        // 离线自检：只算钱，不联网、不下单
        static void SelfTest()
        {
            StringBuilder sb = new StringBuilder();
            Config c = new Config();
            string p = Path.Combine(Application.StartupPath, "config.json");
            try
            {
                if (File.Exists(p))
                    c = J.S.Deserialize<Config>(File.ReadAllText(p, Encoding.UTF8));
            }
            catch { }

            double buy = 140.66, sell = 141.04;
            double gross = (sell / buy - 1) * 10000.0;
            double cost = c.RoundTripCostBps();
            double net = gross - cost;
            double n = c.NotionalUsdt;

            sb.AppendLine("=== 价差成本自检 ===");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "欧易买 {0} / 芝麻卖 {1}   毛差 = {2:0.00} bps", buy, sell, gross));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "往返成本 = 2*(欧易 {0} + 芝麻 {1}) + 滑点 {2} = {3:0.0} bps",
                c.FeeOkx, c.FeeGate, c.SlippageBps, cost));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "净利 = {0:0.00} bps   （单笔 {1} USDT → {2:0.0000} USDT）", net, n, net / 10000.0 * n));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "开仓门槛：净利 ≥{0} bps → 毛差需 ≥{1:0.0} bps；本例 {2}",
                c.EnterNetBps, cost + c.EnterNetBps,
                gross >= cost + c.EnterNetBps ? "会开仓" : "不会开仓"));

            sb.AppendLine();
            sb.AppendLine("=== 平仓规则对比（假设毛差 34 bps 开仓，成本 " + cost.ToString("0.0") + " bps）===");
            double entry = 34.0;
            double[] exits = new double[] { 24.0, 0.0 };
            string[] tags = new string[] { "旧规则: 净差<=2bps 就平", "新规则: 收敛到 0" };
            for (int i = 0; i < exits.Length; i++)
            {
                double cap = entry - exits[i];
                double nt = cap - cost;
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,-22} 收敛 {1,5:0.0} bps  净 {2,6:0.0} bps  {3} USDT 下 {4:0.0000}",
                    tags[i], cap, nt, n, nt / 10000.0 * n));
            }

            sb.AppendLine();
            sb.AppendLine("=== 不同费率口径下同一笔 27 bps 的结果 ===");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "永续 taker 双边 : 成本 {0,5:0.0} bps  净 {1,6:0.0} bps",
                2 * (5 + 5) + 2.0, gross - (2 * (5 + 5) + 2.0)));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "永续 maker 双边 : 成本 {0,5:0.0} bps  净 {1,6:0.0} bps",
                2 * (2 + 1.5) + 2.0, gross - (2 * (2 + 1.5) + 2.0)));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "现货 taker 双边 : 成本 {0,5:0.0} bps  净 {1,6:0.0} bps",
                2 * (10 + 20) + 2.0, gross - (2 * (10 + 20) + 2.0)));

            File.WriteAllText(Path.Combine(Application.StartupPath, "selftest.log"), sb.ToString(), Encoding.UTF8);
        }
    }
}
