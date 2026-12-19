using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace BTCLive
{
    public class SymOverride
    {
        public string Symbol = "";
        public double TriggerBps = 0;
        public double ExitBps = 0;
        public double StopLossPct = 0;
    }

    public class VenueConf
    {
        public string Exchange = "gate";     // gate / binance / okx
        public string Key = "";
        public string Secret = "";
        public string Passphrase = "";       // OKX 需要
        public string Symbols = "";
        public bool Enabled = true;
    }

    public class Config
    {
        public string Exchange = "gate";
        public string Key = "";
        public string Secret = "";
        public string Passphrase = "";
        public string Symbols = "BTC_USDT,ETH_USDT,SOL_USDT,LINK_USDT,AVAX_USDT,LTC_USDT";
        public string Side = "both";
        public int Leverage = 2;
        public bool HasOverride = false;
        public DateTime LastAutoCalc = DateTime.MinValue;
        public double TriggerBps = 25;
        public int PersistSec = 3;
        public double ExitBps = 3;
        public int TimeStopSec = 120;
        public double StopLossPct = -0.8;
        public double NotionalUsdt = 50;
        public int MaxTradesPerDay = 6;
        public double DailyMaxLossUsdt = 5;
        public int CooldownSec = 120;
        public bool Live = false;
        public int TickMs = 250;
        public int MedianMs = 1000;
        public int MakerWaitSec = 5;
        public int ExitWaitSec = 2;
        public string EntryMode = "maker";
        public string Baseline = "usd5";
        public string Title = "";
        public List<SymOverride> Overrides = new List<SymOverride>();
        public bool AutoTrigger = true;      // 按每个币的点差自动算触发阈值
        public double FeeBps = 5;            // 单边手续费（bps）
        public double SlippageBps = 2;       // 预估滑点（bps）
        public double TriggerMarginBps = 10; // 安全垫（bps）
    }

    public static class Js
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

    // ================= 交易所抽象 =================
    public static class Ex
    {
        public static WebClient New()
        {
            WebClient wc = new WebClient();
            wc.Headers[HttpRequestHeader.UserAgent] = "Mozilla/5.0 BTCLive/6.0";
            wc.Encoding = Encoding.UTF8;
            return wc;
        }

        static string HmacHex(string msg, string secret, HashAlgorithmName alg)
        {
            using (HMAC h = alg == HashAlgorithmName.SHA256
                ? (HMAC)new HMACSHA256(Encoding.UTF8.GetBytes(secret))
                : new HMACSHA512(Encoding.UTF8.GetBytes(secret)))
            {
                byte[] b = h.ComputeHash(Encoding.UTF8.GetBytes(msg));
                return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();
            }
        }

        static string HmacB64(string msg, string secret)
        {
            using (HMACSHA256 h = new HMACSHA256(Encoding.UTF8.GetBytes(secret)))
                return Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(msg)));
        }

        static string Http(string method, string url, string signHeaders, string body)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = 8000;
            req.ReadWriteTimeout = 8000;
            req.Accept = "application/json";
            req.ContentType = "application/json";
            if (signHeaders != null)
            {
                foreach (string line in signHeaders.Split('\n'))
                {
                    int i = line.IndexOf(':');
                    if (i > 0) req.Headers[line.Substring(0, i)] = line.Substring(i + 1);
                }
            }
            if (!string.IsNullOrEmpty(body))
            {
                byte[] data = Encoding.UTF8.GetBytes(body);
                req.ContentLength = data.Length;
                using (Stream s = req.GetRequestStream()) s.Write(data, 0, data.Length);
            }
            try
            {
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch (WebException we)
            {
                if (we.Response != null)
                {
                    using (StreamReader sr = new StreamReader(we.Response.GetResponseStream(), Encoding.UTF8))
                        return "ERR:" + sr.ReadToEnd();
                }
                return "ERR:" + we.Message;
            }
        }

        public static string PublicGet(string url) { return Http("GET", url, null, null); }

        // ---------- Gate ----------
        static string GateSign(string method, string path, string query, string body, string ts, string secret)
        {
            string bodyHash;
            using (SHA512 sha = SHA512.Create())
                bodyHash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(body == null ? "" : body))).Replace("-", "").ToLowerInvariant();
            string msg = method + "\n" + path + "\n" + query + "\n" + bodyHash + "\n" + ts;
            return HmacHex(msg, secret, HashAlgorithmName.SHA512);
        }

        static string GateCall(VenueConf v, string method, string path, string query, string body)
        {
            string ts = ((long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds).ToString();
            string fullPath = "/api/v4" + path;
            string url = "https://api.gateio.ws" + fullPath + (query.Length > 0 ? "?" + query : "");
            string h = "KEY:" + v.Key + "\nTimestamp:" + ts + "\nSIGN:" + GateSign(method, fullPath, query, body, ts, v.Secret);
            return Http(method, url, h, body);
        }

        // ---------- Binance ----------
        static string BinCall(VenueConf v, string method, string path, string query, string body)
        {
            string qs = query ?? "";
            string ts = ((long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds).ToString();
            qs = qs.Length > 0 ? qs + "&timestamp=" + ts : "timestamp=" + ts;
            string sig = HmacHex(qs, v.Secret, HashAlgorithmName.SHA256);
            string url = "https://fapi.binance.com" + path + "?" + qs + "&signature=" + sig;
            return Http(method, url, "X-MBX-APIKEY:" + v.Key, body);
        }

        // ---------- OKX ----------
        static string OkxCall(VenueConf v, string method, string path, string query, string body)
        {
            string ts = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            string qs = string.IsNullOrEmpty(query) ? "" : "?" + query;
            string msg = ts + method + path + qs + (body ?? "");
            string sign = HmacB64(msg, v.Secret);
            string h = "OK-ACCESS-KEY:" + v.Key + "\nOK-ACCESS-SIGN:" + sign + "\nOK-ACCESS-TIMESTAMP:" + ts +
                       "\nOK-ACCESS-PASSPHRASE:" + v.Passphrase + "\nx-simulated-trading:0";
            return Http(method, "https://www.okx.com" + path + qs, h, body);
        }

        public static string TestAccount(VenueConf v)
        {
            if (v.Exchange == "gate") return GateCall(v, "GET", "/futures/usdt/accounts", "", null);
            if (v.Exchange == "binance") return BinCall(v, "GET", "/fapi/v2/account", "", null);
            return OkxCall(v, "GET", "/api/v5/account/balance", "", null);
        }

        // ================= 行情 =================
        public static Dictionary<string, double[]> Tickers(VenueConf v, List<string> syms)
        {
            Dictionary<string, double[]> map = new Dictionary<string, double[]>();
            try
            {
                if (v.Exchange == "gate")
                {
                    object[] arr = Js.A(Js.S.DeserializeObject(PublicGet("https://api.gateio.ws/api/v4/futures/usdt/tickers")));
                    foreach (object o in arr)
                    {
                        Dictionary<string, object> d = Js.D(o);
                        map[Js.S2(d["contract"])] = new double[] { Js.N(d["last"]), Js.N(d["highest_bid"]), Js.N(d["lowest_ask"]), Js.N(d["quanto_multiplier"]) };
                    }
                }
                else if (v.Exchange == "binance")
                {
                    object[] arr = Js.A(Js.S.DeserializeObject(PublicGet("https://fapi.binance.com/fapi/v1/ticker/bookTicker")));
                    Dictionary<string, double[]> mids = new Dictionary<string, double[]>();
                    foreach (object o in arr)
                    {
                        Dictionary<string, object> d = Js.D(o);
                        double bid = Js.N(d["bidPrice"]), ask = Js.N(d["askPrice"]);
                        mids[Js.S2(d["symbol"])] = new double[] { (bid + ask) / 2.0, bid, ask, 1.0 };
                    }
                    foreach (string s in syms) if (mids.ContainsKey(s)) map[s] = mids[s];
                }
                else if (v.Exchange == "okx")
                {
                    Dictionary<string, object> o = Js.D(Js.S.DeserializeObject(PublicGet("https://www.okx.com/api/v5/market/tickers?instType=SWAP")));
                    foreach (object it in Js.A(o["data"]))
                    {
                        Dictionary<string, object> d = Js.D(it);
                        double last = Js.N(d["last"]);
                        double bid = Js.N(d["bidPx"]), ask = Js.N(d["askPx"]);
                        map[Js.S2(d["instId"])] = new double[] { last, bid, ask, 0 };
                    }
                    // 合约面值
                    Dictionary<string, object> ins = Js.D(Js.S.DeserializeObject(PublicGet("https://www.okx.com/api/v5/public/instruments?instType=SWAP")));
                    foreach (object it in Js.A(ins["data"]))
                    {
                        Dictionary<string, object> d = Js.D(it);
                        string id = Js.S2(d["instId"]);
                        if (map.ContainsKey(id)) map[id][3] = Js.N(d["ctVal"]);
                    }
                }
            }
            catch { }
            return map;
        }

        // ================= 账户/交易 =================
        public static void SetLeverage(VenueConf v, string sym, int lev)
        {
            try
            {
                if (v.Exchange == "gate") GateCall(v, "POST", "/futures/usdt/positions/" + sym + "/leverage", "leverage=" + lev, "");
                else if (v.Exchange == "binance") BinCall(v, "POST", "/fapi/v1/leverage", "symbol=" + sym + "&leverage=" + lev, null);
                else if (v.Exchange == "okx")
                    OkxCall(v, "POST", "/api/v5/account/set-leverage", "", "{\"instId\":\"" + sym + "\",\"lever\":\"" + lev + "\",\"mgnMode\":\"cross\"}");
            }
            catch { }
        }

        public static double PositionSize(VenueConf v, string sym)
        {
            try
            {
                if (v.Exchange == "gate")
                {
                    string r = GateCall(v, "GET", "/futures/usdt/positions/" + sym, "", null);
                    if (r.StartsWith("ERR:")) return 0;
                    Dictionary<string, object> p = null;
                    object parsed = Js.S.DeserializeObject(r);
                    object[] arr = parsed as object[];
                    if (arr != null) { if (arr.Length == 0) return 0; p = Js.D(arr[0]); }
                    else p = parsed as Dictionary<string, object>;
                    return p == null ? 0 : Js.N(p["size"]);
                }
                if (v.Exchange == "binance")
                {
                    string r = BinCall(v, "GET", "/fapi/v2/positionRisk", "symbol=" + sym, null);
                    if (r.StartsWith("ERR:")) return 0;
                    object[] arr = Js.A(Js.S.DeserializeObject(r));
                    if (arr.Length == 0) return 0;
                    double amt = Js.N(Js.D(arr[0])["positionAmt"]);
                    return amt;
                }
                if (v.Exchange == "okx")
                {
                    string r = OkxCall(v, "GET", "/api/v5/account/positions", "instId=" + sym, null);
                    if (r.StartsWith("ERR:")) return 0;
                    Dictionary<string, object> o = Js.D(Js.S.DeserializeObject(r));
                    object[] arr = Js.A(o["data"]);
                    if (arr.Length == 0) return 0;
                    Dictionary<string, object> p = Js.D(arr[0]);
                    double pos = Js.N(p["pos"]);
                    if (Js.S2(p["posSide"]) == "short") pos = -pos;
                    return pos;
                }
            }
            catch { }
            return 0;
        }

        public static double EntryPrice(VenueConf v, string sym)
        {
            try
            {
                if (v.Exchange == "gate")
                {
                    string r = GateCall(v, "GET", "/futures/usdt/positions/" + sym, "", null);
                    if (r.StartsWith("ERR:")) return 0;
                    Dictionary<string, object> p = null;
                    object parsed = Js.S.DeserializeObject(r);
                    object[] arr = parsed as object[];
                    if (arr != null) { if (arr.Length == 0) return 0; p = Js.D(arr[0]); }
                    else p = parsed as Dictionary<string, object>;
                    return p == null ? 0 : Js.N(p["entry_price"]);
                }
                if (v.Exchange == "binance")
                {
                    string r = BinCall(v, "GET", "/fapi/v2/positionRisk", "symbol=" + sym, null);
                    if (r.StartsWith("ERR:")) return 0;
                    object[] arr = Js.A(Js.S.DeserializeObject(r));
                    if (arr.Length == 0) return 0;
                    return Js.N(Js.D(arr[0])["entryPrice"]);
                }
                if (v.Exchange == "okx")
                {
                    string r = OkxCall(v, "GET", "/api/v5/account/positions", "instId=" + sym, null);
                    if (r.StartsWith("ERR:")) return 0;
                    Dictionary<string, object> o = Js.D(Js.S.DeserializeObject(r));
                    object[] arr = Js.A(o["data"]);
                    if (arr.Length == 0) return 0;
                    return Js.N(Js.D(arr[0])["avgPx"]);
                }
            }
            catch { }
            return 0;
        }

        // size: 正=多 负=空（单位：张/币，按各所的约定）
        public static string Market(VenueConf v, string sym, double size, bool reduceOnly)
        {
            if (v.Exchange == "gate")
            {
                string body = string.Format(CultureInfo.InvariantCulture,
                    "{{\"contract\":\"{0}\",\"size\":{1},\"price\":\"0\",\"tif\":\"ioc\"{2}}}",
                    sym, (int)size, reduceOnly ? ",\"reduce_only\":true" : "");
                return GateCall(v, "POST", "/futures/usdt/orders", "", body);
            }
            if (v.Exchange == "binance")
            {
                string side = size > 0 ? "BUY" : "SELL";
                string q = string.Format(CultureInfo.InvariantCulture,
                    "symbol={0}&side={1}&type=MARKET&quantity={2}{3}", sym, side, Math.Abs(size).ToString("0.####", CultureInfo.InvariantCulture), reduceOnly ? "&reduceOnly=true" : "");
                return BinCall(v, "POST", "/fapi/v1/order", q, null);
            }
            if (v.Exchange == "okx")
            {
                string side = size > 0 ? "buy" : "sell";
                string body = string.Format(CultureInfo.InvariantCulture,
                    "{{\"instId\":\"{0}\",\"tdMode\":\"cross\",\"side\":\"{1}\",\"ordType\":\"market\",\"sz\":\"{2}\"{3}}}",
                    sym, side, Math.Abs(size).ToString("0.####", CultureInfo.InvariantCulture), reduceOnly ? ",\"reduceOnly\":true" : "");
                return OkxCall(v, "POST", "/api/v5/trade/order", "", body);
            }
            return "ERR:unknown venue";
        }

        static double ParseFill(string r, double fallback)
        {
            try
            {
                if (r.StartsWith("ERR:")) return fallback;
                if (r.IndexOf("\"fill_price\"") >= 0)
                {
                    Dictionary<string, object> o = Js.D(Js.S.DeserializeObject(r));
                    double f = Js.N(o["fill_price"]);
                    if (f > 0) return f;
                }
                if (r.IndexOf("\"avgPrice\"") >= 0)
                {
                    Dictionary<string, object> o = Js.D(Js.S.DeserializeObject(r));
                    double f = Js.N(o["avgPrice"]);
                    if (f > 0) return f;
                }
                if (r.IndexOf("\"avgPx\"") >= 0)
                {
                    Dictionary<string, object> o = Js.D(Js.S.DeserializeObject(r));
                    object[] arr = Js.A(o["data"]);
                    if (arr.Length > 0)
                    {
                        double f = Js.N(Js.D(arr[0])["avgPx"]);
                        if (f > 0) return f;
                    }
                }
            }
            catch { }
            return fallback;
        }
    }

    public class SymState
    {
        public string Name;
        public string Coin;
        public string Venue;
        public VenueConf Conf;
        public double Gate = double.NaN, Median = double.NaN, Dev = double.NaN;
        public double GateLat, MedLat, Bid = double.NaN, Ask = double.NaN;
        public bool InPos;
        public int Dir;
        public double EntryPrice, EntryDev;
        public DateTime EntryTime = DateTime.MinValue;
        public int DevCount;
        public int Trades;
        public double Pnl;
        public double Multiplier = 1;
        public DateTime LastClose = DateTime.MinValue;
        public DateTime LastMedFetch = DateTime.MinValue;
        public bool HasOverride = false;
        public DateTime LastAutoCalc = DateTime.MinValue;
        public double TriggerBps = 25;
        public double ExitBps = 3;
        public double StopLossPct = -0.8;
    }

    public class LiveForm : Form
    {
        Config cfg;
        List<VenueConf> venues = new List<VenueConf>();
        List<SymState> syms = new List<SymState>();
        readonly object st = new object();
        Thread worker;
        volatile bool engineOn;
        volatile bool medianBusy;
        System.Windows.Forms.Timer ui;
        double totalPnl;
        int totalTrades, totalLong, totalShort;

        Label lblMode, lblStats;
        DataGridView gridLive, gridTrades;
        TextBox log;

        public LiveForm()
        {
            Text = "实盘机器人 · 多交易所（Gate / Binance / OKX）";
            
            Width = 1060;
            Height = 780;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(24, 24, 28);
            Font = new Font("Microsoft YaHei UI", 9f);

            cfg = LoadConfig();
            if (!string.IsNullOrEmpty(cfg.Title)) Text = cfg.Title;
            LoadVenues();

            foreach (VenueConf v in venues)
            {
                foreach (string s in v.Symbols.Split(','))
                {
                    string nm = s.Trim();
                    if (nm.Length == 0) continue;
                    SymState ss = new SymState();
                    ss.Name = nm;
                    ss.Venue = v.Exchange;
                    ss.Conf = v;
                    ss.Coin = CoinOf(nm);
                    ss.TriggerBps = cfg.TriggerBps;
                    ss.ExitBps = cfg.ExitBps;
                    ss.StopLossPct = cfg.StopLossPct;
                    bool exist = false;
                    foreach (SymState x in syms) if (x.Venue == v.Exchange && x.Name == nm) exist = true;
                    if (!exist) syms.Add(ss);
                }
            }

            if (cfg.Overrides != null)
            {
                foreach (SymOverride o in cfg.Overrides)
                {
                    foreach (SymState s2 in syms)
                    {
                        if (s2.Name == o.Symbol)
                        {
                            if (o.TriggerBps > 0) { s2.TriggerBps = o.TriggerBps; s2.HasOverride = true; }
                            if (o.ExitBps > 0) s2.ExitBps = o.ExitBps;
                            if (o.StopLossPct < 0) s2.StopLossPct = o.StopLossPct;
                        }
                    }
                }
            }

            lblMode = new Label();
            lblMode.AutoSize = false;
            lblMode.Size = new Size(660, 22);
            lblMode.Location = new Point(12, 10);
            lblMode.ForeColor = cfg.Live ? Color.OrangeRed : Color.Gainsboro;
            lblMode.Text = string.Format("模式：{0}　|　{1} 个标的　|　杠杆 {2}x　|　{3}　|　单笔 {4} USDT　|　触发 {5}bps/{6}s　止盈 {7}bps　|　{8}",
                cfg.Live ? "实盘" : "DryRun", syms.Count, cfg.Leverage, cfg.Side, cfg.NotionalUsdt,
                cfg.TriggerBps, cfg.PersistSec, cfg.ExitBps, "市价单");
            Controls.Add(lblMode);

            lblStats = new Label();
            lblStats.AutoSize = false;
            lblStats.Size = new Size(1030, 20);
            lblStats.Location = new Point(12, 34);
            lblStats.ForeColor = Color.Gainsboro;
            lblStats.Text = "今日交易：0 笔";
            Controls.Add(lblStats);

            int bx = 690;
            foreach (VenueConf v in venues)
            {
                VenueConf vv = v;
                Button b = new Button();
                b.Text = v.Exchange == "gate" ? "芝麻" : (v.Exchange == "binance" ? "币安" : "欧易");
                b.Size = new Size(88, 26);
                b.Location = new Point(bx, 8);
                b.FlatStyle = FlatStyle.Flat;
                b.BackColor = v.Enabled ? Color.FromArgb(40, 90, 50) : Color.FromArgb(45, 45, 55);
                b.ForeColor = v.Enabled ? Color.WhiteSmoke : Color.Gray;
                b.Click += delegate
                {
                    vv.Enabled = !vv.Enabled;
                    b.BackColor = vv.Enabled ? Color.FromArgb(40, 90, 50) : Color.FromArgb(45, 45, 55);
                    b.ForeColor = vv.Enabled ? Color.WhiteSmoke : Color.Gray;
                    Log(vv.Exchange + (vv.Enabled ? " 已启用" : " 已停用"));
                };
                Controls.Add(b);
                bx += 94;
            }

            gridLive = MakeGrid(58, 260);
            gridLive.Columns.Add("v", "交易所");
            gridLive.Columns.Add("s", "标的");
            gridLive.Columns.Add("g", "最新价");
            gridLive.Columns.Add("m", "中位");
            gridLive.Columns.Add("d", "偏离 bps");
            gridLive.Columns.Add("thr", "阈值 bps");
            gridLive.Columns.Add("o", "持仓");
            gridLive.Columns.Add("f", "浮动 %");
            Controls.Add(gridLive);

            gridTrades = MakeGrid(326, 170);
            gridTrades.Columns.Add("t", "时间");
            gridTrades.Columns.Add("v", "交易所");
            gridTrades.Columns.Add("s", "标的");
            gridTrades.Columns.Add("d", "方向");
            gridTrades.Columns.Add("e", "入场偏离");
            gridTrades.Columns.Add("p", "毛利%");
            gridTrades.Columns.Add("n", "净利%");
            Controls.Add(gridTrades);

            Button bTest = MakeButton("测试连接", 12, 504, 100);
            bTest.Click += delegate { TestAll(); };
            Button bStart = MakeButton("开始", 120, 504, 90);
            bStart.Click += delegate { OnStart(); };
            Button bStop = MakeButton("停止", 218, 504, 90);
            bStop.Click += delegate { engineOn = false; Log("引擎停止"); };
            Button bFlat = MakeButton("全部平仓", 316, 504, 110);
            bFlat.Click += delegate { FlatAll(); };
            Button bReload = MakeButton("重载配置", 432, 504, 100);
            bReload.Click += delegate
            {
                Log("正在重载配置…");
                Application.Restart();
            };

            log = new TextBox();
            log.Multiline = true;
            log.ScrollBars = ScrollBars.Vertical;
            log.Location = new Point(12, 540);
            log.Size = new Size(1020, 190);
            log.BackColor = Color.FromArgb(16, 16, 20);
            log.ForeColor = Color.Gainsboro;
            log.Font = new Font("Consolas", 9f);
            log.ReadOnly = true;
            Controls.Add(log);

            ui = new System.Windows.Forms.Timer();
            ui.Interval = 400;
            ui.Tick += delegate { Render(); };
            ui.Start();
            RefreshQuotes();
        }

        static string CoinOf(string sym)
        {
            string s = sym.Replace("-USDT-SWAP", "").Replace("_USDT", "").Replace("USDT", "");
            s = s.Replace("-", "");
            return s;
        }

        void LoadVenues()
        {
            string p = Path.Combine(Application.StartupPath, "venues.json");
            try
            {
                if (File.Exists(p))
                {
                    List<VenueConf> list = Js.S.Deserialize<List<VenueConf>>(File.ReadAllText(p, Encoding.UTF8));
                    if (list != null) venues = list;
                }
            }
            catch { }
            if (venues.Count == 0)
            {
                VenueConf v = new VenueConf();
                v.Exchange = cfg.Exchange;
                v.Key = cfg.Key; v.Secret = cfg.Secret; v.Passphrase = cfg.Passphrase;
                v.Symbols = cfg.Symbols;
                venues.Add(v);
            }
            // 兼容 key.txt（Gate）
            try
            {
                string kp = Path.Combine(Application.StartupPath, "key.txt");
                if (File.Exists(kp))
                {
                    string[] lines = File.ReadAllLines(kp, Encoding.UTF8);
                    List<string> v2 = new List<string>();
                    foreach (string s in lines) { string x = s.Trim(); if (x.Length > 0) v2.Add(x); }
                    if (v2.Count >= 2)
                        foreach (VenueConf v in venues)
                            if (v.Exchange == "gate" && (v.Key.Length == 0)) { v.Key = v2[0]; v.Secret = v2[1]; }
                }
            }
            catch { }
        }

        Config LoadConfig()
        {
            string p = Path.Combine(Application.StartupPath, "config.json");
            try
            {
                if (File.Exists(p))
                {
                    Config c = Js.S.Deserialize<Config>(File.ReadAllText(p, Encoding.UTF8));
                    if (c != null) return c;
                }
            }
            catch (Exception ex) { MessageBox.Show("config.json 解析失败：" + ex.Message); }
            return new Config();
        }

        DataGridView MakeGrid(int y, int h)
        {
            DataGridView g = new DataGridView();
            g.Location = new Point(12, y);
            g.Size = new Size(1020, h);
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

        Button MakeButton(string text, int x, int y, int w)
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

        void Log(string s)
        {
            if (IsDisposed) return;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    log.AppendText(DateTime.Now.ToString("HH:mm:ss.fff") + "  " + s + Environment.NewLine);
                }));
            }
            catch { }
        }

        void RefreshQuotes()
        {
            Task.Factory.StartNew(delegate
            {
                try
                {
                    foreach (SymState ss in syms)
                    {
                        double lat;
                        double m = Med.Median(ss.Coin, cfg.Baseline, out lat);
                        if (!double.IsNaN(m) && m > 0) lock (st) { ss.Median = m; }
                    }
                    Dictionary<string, Dictionary<string, double[]>> q = new Dictionary<string, Dictionary<string, double[]>>();
                    foreach (VenueConf v in venues)
                    {
                        List<string> names = new List<string>();
                        foreach (SymState s in syms) if (s.Venue == v.Exchange) names.Add(s.Name);
                        if (names.Count > 0) q[v.Exchange] = Ex.Tickers(v, names);
                    }
                    foreach (SymState ss in syms)
                    {
                        Dictionary<string, double[]> dq;
                        double[] p;
                        if (q.TryGetValue(ss.Venue, out dq) && dq.TryGetValue(ss.Name, out p) && p[0] > 0)
                            lock (st) { ss.Gate = p[0]; ss.Bid = p[1]; ss.Ask = p[2]; if (p[3] > 0) ss.Multiplier = p[3]; }
                    }
                }
                catch { }
            });
        }

        void TestAll()
        {
            Task.Factory.StartNew(delegate
            {
                foreach (VenueConf v in venues)
                {
                    string r = Ex.TestAccount(v);
                    if (r.StartsWith("ERR:"))
                        Log(v.Exchange + " 鉴权失败 → " + (r.Length > 180 ? r.Substring(0, 180) : r));
                    else
                    {
                        Log(v.Exchange + " 鉴权成功 → " + (r.Length > 120 ? r.Substring(0, 120) : r));
                        RefreshQuotes();
                    }
                }
            });
        }

        void OnStart()
        {
            engineOn = true;
            worker = new Thread(Loop);
            worker.IsBackground = true;
            worker.Start();
            Log("引擎启动：" + syms.Count + " 个标的，交易所 " + venues.Count + " 家");

            Task.Factory.StartNew(delegate
            {
                foreach (SymState ss in syms)
                {
                    Ex.SetLeverage(ss.Conf, ss.Name, cfg.Leverage);
                    double pos = Ex.PositionSize(ss.Conf, ss.Name);
                    if (Math.Abs(pos) > 0.0001)
                    {
                        double epx = Ex.EntryPrice(ss.Conf, ss.Name);
                        lock (st)
                        {
                            ss.InPos = true;
                            ss.Dir = pos > 0 ? 1 : -1;
                            ss.EntryPrice = epx;
                            ss.EntryTime = DateTime.Now;
                        }
                        Log(ss.Venue + " " + ss.Name + " 已有持仓 " + pos);
                    }
                }
            });
        }

        void Loop()
        {
            while (engineOn)
            {
                Stopwatch sw = Stopwatch.StartNew();
                try { TickAll(); }
                catch (Exception ex) { Log("循环异常：" + ex.Message); }
                int rest = cfg.TickMs - (int)sw.ElapsedMilliseconds;
                if (rest < 20) rest = 20;
                Thread.Sleep(rest);
            }
        }

        void TickAll()
        {
            // 中位数轮转
            if (!medianBusy)
            {
                SymState oldest = null;
                foreach (SymState s in syms) if (oldest == null || s.LastMedFetch < oldest.LastMedFetch) oldest = s;
                if (oldest != null && (DateTime.Now - oldest.LastMedFetch).TotalMilliseconds >= cfg.MedianMs)
                {
                    medianBusy = true;
                    oldest.LastMedFetch = DateTime.Now;
                    SymState t = oldest;
                    Task.Factory.StartNew(delegate
                    {
                        double lat;
                        double m = Med.Median(t.Coin, cfg.Baseline, out lat);
                        if (!double.IsNaN(m) && m > 0) lock (st) { t.Median = m; t.MedLat = lat; }
                        medianBusy = false;
                    });
                }
            }

            // 各交易所行情
            Dictionary<string, Dictionary<string, double[]>> quotes = new Dictionary<string, Dictionary<string, double[]>>();
            foreach (VenueConf v in venues)
            {
                List<string> names = new List<string>();
                if (!v.Enabled) continue;
                foreach (SymState s in syms) if (s.Venue == v.Exchange) names.Add(s.Name);
                if (names.Count == 0) continue;
                quotes[v.Exchange] = Ex.Tickers(v, names);
            }

            foreach (SymState ss in syms)
            {
                if (!ss.Conf.Enabled) continue;
                Dictionary<string, double[]> q;
                double[] price;
                if (!quotes.TryGetValue(ss.Venue, out q) || !q.TryGetValue(ss.Name, out price) || price[0] <= 0) continue;

                double gate = price[0], bid = price[1], ask = price[2];
                double mult = price[3] > 0 ? price[3] : ss.Multiplier;
                double med;
                lock (st) { ss.Gate = gate; ss.Bid = bid; ss.Ask = ask; ss.Multiplier = mult; med = ss.Median; }
                if (double.IsNaN(med) || med <= 0) continue;

                double dev = (gate / med - 1.0) * 10000.0;
                lock (st) { ss.Dev = dev; }

                // 自动阈值：双边手续费 + 点差 + 滑点 + 止盈 + 安全垫
                if (cfg.AutoTrigger && !ss.HasOverride && bid > 0 && ask > 0 &&
                    (DateTime.Now - ss.LastAutoCalc).TotalSeconds > 60)
                {
                    double spreadBps = (ask - bid) / ((ask + bid) / 2.0) * 10000.0;
                    double calc = 2 * cfg.FeeBps + spreadBps + cfg.SlippageBps + ss.ExitBps + cfg.TriggerMarginBps;
                    if (calc < 8) calc = 8;
                    calc = Math.Ceiling(calc);
                    double oldT;
                    lock (st) { oldT = ss.TriggerBps; ss.TriggerBps = calc; ss.LastAutoCalc = DateTime.Now; }
                    if (Math.Abs(oldT - calc) >= 1)
                        Log(string.Format(CultureInfo.InvariantCulture,
                            "[{0}] {1} 阈值自动设为 {2:N0} bps（点差 {3:N1} + 手续费 {4:N0} + 滑点 {5:N0} + 止盈 {6:N0} + 安全垫 {7:N0}）",
                            ss.Venue, ss.Name, calc, spreadBps, 2 * cfg.FeeBps, cfg.SlippageBps, ss.ExitBps, cfg.TriggerMarginBps));
                }

                bool inPos; int dir; double ep; DateTime et; int dc;
                lock (st)
                {
                    inPos = ss.InPos; dir = ss.Dir; ep = ss.EntryPrice; et = ss.EntryTime;
                    if (!inPos)
                    {
                        if (Math.Abs(dev) >= ss.TriggerBps) ss.DevCount++;
                        else ss.DevCount = 0;
                    }
                    dc = ss.DevCount;
                }

                if (!inPos)
                {
                    if (dc * cfg.TickMs / 1000.0 >= cfg.PersistSec) TryOpen(ss, dev);
                }
                else
                {
                    double pnlPct = dir * (gate / ep - 1.0) * 100.0;
                    double el = (DateTime.Now - et).TotalSeconds;
                    string why = null;
                    if (Math.Abs(dev) <= ss.ExitBps) why = "收敛";
                    else if (el >= cfg.TimeStopSec) why = "超时";
                    else if (pnlPct <= ss.StopLossPct) why = "止损";
                    if (why != null) TryClose(ss, why);
                }
            }
        }

        double SizeOf(SymState ss, double price)
        {
            double qty = cfg.NotionalUsdt / price / ss.Multiplier;
            if (ss.Venue == "binance")
                return Math.Floor(qty * 1000) / 1000.0;   // 币安按币数，步进 0.001
            double n = Math.Round(qty);
            return n < 1 ? 1 : n;
        }

        void TryOpen(SymState ss, double dev)
        {
            if ((DateTime.Now - ss.LastClose).TotalSeconds < cfg.CooldownSec) return;
            if (ss.Trades >= cfg.MaxTradesPerDay) return;
            if (totalPnl <= -Math.Abs(cfg.DailyMaxLossUsdt)) return;

            int d = dev < 0 ? 1 : -1;
            if (cfg.Side == "long_only" && d < 0) return;
            if (cfg.Side == "short_only" && d > 0) return;

            double size = SizeOf(ss, ss.Gate);
            if (size <= 0) return;

            if (!cfg.Live) { Log(string.Format("[{0} {1}] DryRun 开仓 {2} 偏离 {3:+0.0;-0.0}", ss.Venue, ss.Name, d > 0 ? "多" : "空", dev)); lock (st) { ss.DevCount = 0; } return; }

            string r = Ex.Market(ss.Conf, ss.Name, d * size, false);
            if (r.StartsWith("ERR:")) { Log(ss.Venue + " " + ss.Name + " 开仓失败：" + r); lock (st) { ss.DevCount = 0; } return; }

            lock (st)
            {
                ss.InPos = true; ss.Dir = d; ss.EntryPrice = ss.Gate; ss.EntryTime = DateTime.Now;
                ss.EntryDev = dev; ss.DevCount = 0; ss.Trades++; totalTrades++;
                if (d > 0) totalLong++; else totalShort++;
            }
            Log(string.Format(CultureInfo.InvariantCulture, "[{0} {1}] 开仓 {2} {3} @ {4:N2}  偏离 {5:+0.0;-0.0}", ss.Venue, ss.Name, d > 0 ? "多" : "空", size, ss.Gate, dev));
        }

        void TryClose(SymState ss, string why)
        {
            double pos = Ex.PositionSize(ss.Conf, ss.Name);
            if (Math.Abs(pos) < 0.0001)
            {
                lock (st) { ss.InPos = false; ss.LastClose = DateTime.Now; }
                return;
            }
            if (!cfg.Live) { lock (st) { ss.InPos = false; } return; }

            string r = Ex.Market(ss.Conf, ss.Name, -pos, true);
            if (r.StartsWith("ERR:")) { Log(ss.Venue + " " + ss.Name + " 平仓失败：" + r); return; }

            double ep; int dir;
            lock (st) { ep = ss.EntryPrice; dir = ss.Dir; }
            double pnlPct;
            if (ep <= 0 || double.IsNaN(ep)) pnlPct = 0;
            else pnlPct = dir * (ss.Gate / ep - 1.0) * 100.0;
            if (double.IsInfinity(pnlPct) || double.IsNaN(pnlPct)) pnlPct = 0;
            double net = pnlPct - 0.10;
            lock (st)
            {
                ss.InPos = false; ss.LastClose = DateTime.Now;
                ss.Pnl += cfg.NotionalUsdt * net / 100.0;
                totalPnl += cfg.NotionalUsdt * net / 100.0;
            }
            AddRow(ss, pnlPct, net, why);
        }

        void AddRow(SymState ss, double pnlPct, double net, string why)
        {
            string[] row = new string[] {
                DateTime.Now.ToString("HH:mm:ss"), ss.Venue, ss.Name,
                ss.Dir > 0 ? "多" : "空",
                ss.EntryDev.ToString("+0.0;-0.0", CultureInfo.InvariantCulture),
                (double.IsInfinity(pnlPct) || double.IsNaN(pnlPct)) ? "未知" : pnlPct.ToString("0.00", CultureInfo.InvariantCulture),
                (double.IsInfinity(net) || double.IsNaN(net)) ? "未知" : net.ToString("0.00", CultureInfo.InvariantCulture)
            };
            try
            {
                BeginInvoke(new Action(delegate
                {
                    gridTrades.Rows.Insert(0, row);
                    gridTrades.Rows[0].DefaultCellStyle.ForeColor = net >= 0 ? Color.FromArgb(120, 220, 140) : Color.FromArgb(240, 120, 120);
                    if (gridTrades.Rows.Count > 200) gridTrades.Rows.RemoveAt(gridTrades.Rows.Count - 1);
                }));
            }
            catch { }
        }

        void FlatAll()
        {
            engineOn = false;
            foreach (SymState ss in syms)
            {
                double pos = Ex.PositionSize(ss.Conf, ss.Name);
                if (Math.Abs(pos) < 0.0001) continue;
                if (!cfg.Live) continue;
                Log(ss.Venue + " " + ss.Name + " 平仓 → " + Ex.Market(ss.Conf, ss.Name, -pos, true));
                lock (st) { ss.InPos = false; }
            }
        }

        void Render()
        {
            try
            {
                List<SymState> vis = new List<SymState>();
                foreach (SymState ss in syms) if (ss.Conf.Enabled) vis.Add(ss);

                if (gridLive.Rows.Count != vis.Count)
                {
                    gridLive.Rows.Clear();
                    foreach (SymState ss in vis) gridLive.Rows.Add(ss.Venue, ss.Name, "—", "—", "—", "—", "—", "—");
                }
                for (int i = 0; i < vis.Count; i++)
                {
                    SymState ss = vis[i];
                    double gate, med, dev;
                    bool inPos; int dir; double ep;
                    lock (st) { gate = ss.Gate; med = ss.Median; dev = ss.Dev; inPos = ss.InPos; dir = ss.Dir; ep = ss.EntryPrice; }
                    if (double.IsNaN(dev) && gate > 0 && med > 0) dev = (gate / med - 1.0) * 10000.0;
                    DataGridViewRow r = gridLive.Rows[i];
                    r.Cells[2].Value = double.IsNaN(gate) ? "—" : gate.ToString("0.####", CultureInfo.InvariantCulture);
                    r.Cells[3].Value = double.IsNaN(med) ? "—" : med.ToString("0.####", CultureInfo.InvariantCulture);
                    r.Cells[4].Value = double.IsNaN(dev) ? "—" : dev.ToString("+0.0;-0.0", CultureInfo.InvariantCulture);
                    r.Cells[4].Style.ForeColor = !double.IsNaN(dev) && Math.Abs(dev) >= ss.TriggerBps ? Color.Orange : Color.Gainsboro;
                    r.Cells[5].Value = ss.TriggerBps.ToString("0", CultureInfo.InvariantCulture);
                    r.Cells[5].Style.ForeColor = Color.Silver;

                    if (inPos)
                    {
                        double p2 = dir * (gate / ep - 1.0) * 100.0;
                        r.Cells[6].Value = dir > 0 ? "多" : "空";
                        r.Cells[6].Style.ForeColor = dir > 0 ? Color.FromArgb(120, 220, 140) : Color.FromArgb(240, 120, 120);
                        r.Cells[7].Value = p2.ToString("+0.00;-0.00", CultureInfo.InvariantCulture);
                        r.Cells[7].Style.ForeColor = p2 >= 0 ? Color.FromArgb(120, 220, 140) : Color.FromArgb(240, 120, 120);
                    }
                    else
                    {
                        r.Cells[6].Value = "无";
                        r.Cells[6].Style.ForeColor = Color.Gainsboro;
                        r.Cells[7].Value = "—";
                        r.Cells[7].Style.ForeColor = Color.Gray;
                    }
                }
                lblStats.Text = string.Format(CultureInfo.InvariantCulture,
                    "启用 {4}/{5} 标的　|　今日交易：{0} 笔（多 {1} / 空 {2}）　今日盈亏：{3:+0.00;-0.00} USDT", totalTrades, totalLong, totalShort, totalPnl, vis.Count, syms.Count);
            }
            catch { }
        }
    }

    // 5 所中位数（与交易所无关）
    public static class Med
    {
        public static double GetNum(string url, string path)
        {
            try
            {
                using (WebClient wc = Ex.New())
                {
                    object o = Js.S.DeserializeObject(wc.DownloadString(url));
                    string[] parts = path.Split('.');
                    for (int i = 0; i < parts.Length; i++)
                    {
                        string p = parts[i];
                        if (p.EndsWith("[]"))
                        {
                            string key = p.Substring(0, p.Length - 2);
                            o = Js.A(Js.D(o)[key])[0];
                        }
                        else
                        {
                            Dictionary<string, object> d = o as Dictionary<string, object>;
                            if (d == null) return double.NaN;
                            o = d[p];
                        }
                    }
                    return Js.N(o);
                }
            }
            catch { return double.NaN; }
        }

        public static double KrakenLast(string coin)
        {
            try
            {
                string pair = coin == "BTC" ? "XBTUSD" : (coin == "DOGE" ? "XDGUSD" : coin + "USD");
                using (WebClient wc = Ex.New())
                {
                    Dictionary<string, object> o = Js.D(Js.S.DeserializeObject(wc.DownloadString("https://api.kraken.com/0/public/Ticker?pair=" + pair)));
                    Dictionary<string, object> res = Js.D(o["result"]);
                    foreach (KeyValuePair<string, object> kv in res)
                    {
                        Dictionary<string, object> t = kv.Value as Dictionary<string, object>;
                        if (t == null) continue;
                        return Js.N(Js.A(t["c"])[0]);
                    }
                }
            }
            catch { }
            return double.NaN;
        }

        public static double Median(string coin, string mode, out double latencyMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            List<Task<double>> tasks = new List<Task<double>>();
            string c = coin;
            tasks.Add(Task.Factory.StartNew<double>(delegate { return GetNum("https://api.binance.com/api/v3/ticker/price?symbol=" + c + "USDT", "price"); }));
            tasks.Add(Task.Factory.StartNew<double>(delegate { return GetNum("https://www.okx.com/api/v5/market/ticker?instId=" + c + "-USDT", "data[].last"); }));
            tasks.Add(Task.Factory.StartNew<double>(delegate { return GetNum("https://api.exchange.coinbase.com/products/" + c + "-USD/ticker", "price"); }));
            tasks.Add(Task.Factory.StartNew<double>(delegate { return GetNum("https://api.bybit.com/v5/market/tickers?category=spot&symbol=" + c + "USDT", "result.list[].lastPrice"); }));
            tasks.Add(Task.Factory.StartNew<double>(delegate { return KrakenLast(c); }));
            try { Task.WaitAll(tasks.ToArray(), 3000); } catch { }
            List<double> v = new List<double>();
            foreach (Task<double> x in tasks) { try { if (x.Status == TaskStatus.RanToCompletion && x.Result > 0) v.Add(x.Result); } catch { } }
            v.Sort();
            latencyMs = sw.Elapsed.TotalMilliseconds;
            return v.Count >= 3 ? v[v.Count / 2] : double.NaN;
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
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e) { Err(e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Err(e.ExceptionObject as Exception); };
            try { Application.Run(new LiveForm()); }
            catch (Exception ex) { Err(ex); }
        }

        static void Err(Exception ex)
        {
            try
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "BTCLive.err.log"),
                    DateTime.Now.ToString("HH:mm:ss") + "  " + (ex == null ? "null" : ex.ToString()) + Environment.NewLine);
            }
            catch { }
        }
    }
}
