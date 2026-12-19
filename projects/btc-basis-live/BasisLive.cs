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

namespace BasisLive
{
    public class Config
    {
        public string Exchange = "binance";   // binance / gate
        public string Key = "";
        public string Secret = "";
        public string Pair = "BTCUSDT";       // 币安：现货与永续同名；Gate：BTC_USDT
        public int Leverage = 2;
        public double NotionalUsdt = 100;
        public double OpenFundingPct = 0.01;
        public double CloseFundingPct = 0.0;
        public double MaxBasisBps = 200;
        public bool Auto = false;
        public bool Live = false;
        public int PollMs = 3000;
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

    public static class Http
    {
        public static string Get(string url)
        {
            using (WebClient wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "Mozilla/5.0 BasisLive/2.0";
                wc.Encoding = Encoding.UTF8;
                return wc.DownloadString(url);
            }
        }

        public static string Send(string method, string url, string apiKey, string body)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = 8000;
            req.ReadWriteTimeout = 8000;
            req.ContentType = "application/json";
            req.UserAgent = "BasisLive/2.0";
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
                {
                    using (StreamReader sr = new StreamReader(we.Response.GetResponseStream(), Encoding.UTF8))
                        return "ERR:" + sr.ReadToEnd();
                }
                return "ERR:" + we.Message;
            }
        }
    }

    // ---------- 币安 ----------
    public class Binance
    {
        string key, secret;
        public Binance(string k, string s) { key = k; secret = s; }

        string Signed(string path, string query)
        {
            string ts = ((long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds).ToString();
            string qs = (query == null || query.Length == 0) ? "timestamp=" + ts : query + "&timestamp=" + ts;
            string sig;
            using (HMACSHA256 h = new HMACSHA256(Encoding.UTF8.GetBytes(secret)))
                sig = BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(qs))).Replace("-", "").ToLowerInvariant();
            return Http.Send("POST", "https://fapi.binance.com" + path + "?" + qs + "&signature=" + sig, key, null);
        }

        string SpotSigned(string side, string symbol, string qty, string price)
        {
            string ts = ((long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds).ToString();
            string qs = string.Format(CultureInfo.InvariantCulture,
                "symbol={0}&side={1}&type=LIMIT&timeInForce=IOC&quantity={2}&price={3}&timestamp={4}",
                symbol, side, qty, price, ts);
            string sig;
            using (HMACSHA256 h = new HMACSHA256(Encoding.UTF8.GetBytes(secret)))
                sig = BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(qs))).Replace("-", "").ToLowerInvariant();
            return Http.Send("POST", "https://api.binance.com/api/v3/order?" + qs + "&signature=" + sig, key, null);
        }

        string FuturesMarket(string side, string symbol, string qty)
        {
            string ts = ((long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds).ToString();
            string qs = string.Format(CultureInfo.InvariantCulture,
                "symbol={0}&side={1}&type=MARKET&quantity={2}&timestamp={3}", symbol, side, qty, ts);
            string sig;
            using (HMACSHA256 h = new HMACSHA256(Encoding.UTF8.GetBytes(secret)))
                sig = BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(qs))).Replace("-", "").ToLowerInvariant();
            return Http.Send("POST", "https://fapi.binance.com/fapi/v1/order?" + qs + "&signature=" + sig, key, null);
        }

        public void SetLeverage(string symbol, int lev) { Signed("/fapi/v1/leverage", "symbol=" + symbol + "&leverage=" + lev); }
        public string SpotBuy(string s, string q, string p) { return SpotSigned("BUY", s, q, p); }
        public string SpotSell(string s, string q, string p) { return SpotSigned("SELL", s, q, p); }
        public string FutShort(string s, string q) { return FuturesMarket("SELL", s, q); }
        public string FutLong(string s, string q) { return FuturesMarket("BUY", s, q); }

        public bool Quotes(string symbol, out double spot, out double sb, out double sa, out double perp, out double fund)
        {
            spot = sb = sa = perp = fund = double.NaN;
            try
            {
                Dictionary<string, object> s = J.D(J.S.DeserializeObject(Http.Get("https://api.binance.com/api/v3/ticker/bookTicker?symbol=" + symbol)));
                sb = J.N(s["bidPrice"]); sa = J.N(s["askPrice"]); spot = (sb + sa) / 2.0;

                Dictionary<string, object> p = J.D(J.S.DeserializeObject(Http.Get("https://fapi.binance.com/fapi/v1/premiumIndex?symbol=" + symbol)));
                double mark = J.N(p["markPrice"]);
                perp = mark > 0 ? mark : spot;
                fund = J.N(p["lastFundingRate"]) * 100.0;
                return spot > 0 && perp > 0;
            }
            catch { return false; }
        }
    }

    // ---------- Gate ----------
    public class GateApi
    {
        string key, secret;
        public GateApi(string k, string s) { key = k; secret = s; }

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
            using (HMACSHA512 h = new HMACSHA512(Encoding.UTF8.GetBytes(secret)))
                sig = BitConverter.ToString(h.ComputeHash(Encoding.UTF8.GetBytes(msg))).Replace("-", "").ToLowerInvariant();

            string url = "https://api.gateio.ws" + fullPath + (q.Length > 0 ? "?" + q : "");
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = 8000;
            req.Headers["KEY"] = key;
            req.Headers["Timestamp"] = ts;
            req.Headers["SIGN"] = sig;
            req.ContentType = "application/json";
            req.UserAgent = "BasisLive/2.0";
            if (b.Length > 0)
            {
                byte[] d = Encoding.UTF8.GetBytes(b);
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
                {
                    using (StreamReader sr = new StreamReader(we.Response.GetResponseStream(), Encoding.UTF8))
                        return "ERR:" + sr.ReadToEnd();
                }
                return "ERR:" + we.Message;
            }
        }

        public string SpotOrder(string pair, string side, string price, string amount)
        {
            string body = string.Format(CultureInfo.InvariantCulture,
                "{{\"currency_pair\":\"{0}\",\"type\":\"limit\",\"side\":\"{1}\",\"price\":\"{2}\",\"amount\":\"{3}\",\"time_in_force\":\"ioc\"}}",
                pair, side, price, amount);
            return Call("POST", "/spot/orders", "", body);
        }

        public string FutOrder(string contract, int size)
        {
            string body = string.Format(CultureInfo.InvariantCulture, "{{\"contract\":\"{0}\",\"size\":{1},\"price\":\"0\",\"tif\":\"ioc\"}}", contract, size);
            return Call("POST", "/futures/usdt/orders", "", body);
        }

        public bool Quotes(string pair, out double spot, out double sb, out double sa, out double perp, out double fund)
        {
            spot = sb = sa = perp = fund = double.NaN;
            try
            {
                object[] s = J.A(J.S.DeserializeObject(Http.Get("https://api.gateio.ws/api/v4/spot/tickers?currency_pair=" + pair)));
                Dictionary<string, object> sd = J.D(s[0]);
                spot = J.N(sd["last"]); sb = J.N(sd["highest_bid"]); sa = J.N(sd["lowest_ask"]);

                object[] f = J.A(J.S.DeserializeObject(Http.Get("https://api.gateio.ws/api/v4/futures/usdt/tickers?contract=" + pair)));
                Dictionary<string, object> fd = J.D(f[0]);
                perp = J.N(fd["last"]);
                fund = J.N(fd["funding_rate"]) * 100.0;
                return spot > 0 && perp > 0;
            }
            catch { return false; }
        }
    }

    public class BasisForm : Form
    {
        Config cfg;
        Binance bn;
        GateApi gt;
        System.Windows.Forms.Timer t;
        Label lblSpot, lblPerp, lblBasis, lblFund, lblPos, lblInfo;
        TextBox log;
        Button btnOpen, btnClose, btnAuto;
        bool inPos;
        double qty;
        double entryBasis;

        public BasisForm()
        {
            Text = "现货-永续基差 · 资金费率套利";
            Width = 800;
            Height = 640;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(24, 24, 28);
            Font = new Font("Microsoft YaHei UI", 9f);

            cfg = LoadCfg();
            bn = new Binance(cfg.Key, cfg.Secret);
            gt = new GateApi(cfg.Key, cfg.Secret);

            Label head = new Label();
            head.AutoSize = false;
            head.Size = new Size(760, 44);
            head.Location = new Point(12, 8);
            head.ForeColor = Color.Gainsboro;
            head.Text = string.Format("交易所 {0}　|　{1}　|　名义 {2} USDT　|　{3}x　|　费率阈值 {4}%　|　{5}",
                cfg.Exchange.ToUpper(), cfg.Pair, cfg.NotionalUsdt, cfg.Leverage, cfg.OpenFundingPct, cfg.Live ? "实盘" : "DryRun");
            Controls.Add(head);

            lblSpot = AddRow(56);
            lblPerp = AddRow(84);
            lblBasis = AddRow(112);
            lblFund = AddRow(140);
            lblPos = AddRow(168);
            lblInfo = AddRow(196);

            btnOpen = MakeBtn("开仓（买现货 + 空永续）", 12, 228, 210);
            btnOpen.Click += delegate { OpenPos(); };
            btnClose = MakeBtn("平仓", 232, 228, 90);
            btnClose.Click += delegate { ClosePos("手动"); };
            btnAuto = MakeBtn("自动模式：关", 332, 228, 140);
            btnAuto.Click += delegate
            {
                cfg.Auto = !cfg.Auto;
                btnAuto.Text = cfg.Auto ? "自动模式：开" : "自动模式：关";
                Log("自动模式 " + (cfg.Auto ? "开启" : "关闭"));
            };

            log = new TextBox();
            log.Multiline = true;
            log.ScrollBars = ScrollBars.Vertical;
            log.Location = new Point(12, 268);
            log.Size = new Size(760, 320);
            log.BackColor = Color.FromArgb(16, 16, 20);
            log.ForeColor = Color.Gainsboro;
            log.Font = new Font("Consolas", 9f);
            log.ReadOnly = true;
            Controls.Add(log);

            t = new System.Windows.Forms.Timer();
            t.Interval = cfg.PollMs;
            t.Tick += delegate { Tick(); };
            t.Start();
            Tick();
        }

        Label AddRow(int y)
        {
            Label l = new Label();
            l.AutoSize = false;
            l.Size = new Size(760, 24);
            l.Location = new Point(12, y);
            l.ForeColor = Color.Gainsboro;
            l.Text = "—";
            Controls.Add(l);
            return l;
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

        bool Quotes(out double spot, out double sb, out double sa, out double perp, out double fund)
        {
            if (cfg.Exchange == "binance") return bn.Quotes(cfg.Pair, out spot, out sb, out sa, out perp, out fund);
            return gt.Quotes(cfg.Pair, out spot, out sb, out sa, out perp, out fund);
        }

        void Tick()
        {
            try
            {
                double spot, sb, sa, perp, fund;
                if (!Quotes(out spot, out sb, out sa, out perp, out fund)) { lblSpot.Text = "行情获取失败"; return; }

                double basis = (perp / spot - 1.0) * 10000.0;
                lblSpot.Text = "现货价：" + spot.ToString("N2", CultureInfo.InvariantCulture) + "　（买一 " + sb.ToString("N2", CultureInfo.InvariantCulture) + " / 卖一 " + sa.ToString("N2", CultureInfo.InvariantCulture) + "）";
                lblPerp.Text = "永续价：" + perp.ToString("N2", CultureInfo.InvariantCulture);
                lblBasis.Text = string.Format(CultureInfo.InvariantCulture, "基差：{0:+0.0;-0.0} bps", basis);
                lblBasis.ForeColor = Math.Abs(basis) > 30 ? Color.Orange : Color.Gainsboro;
                lblFund.Text = string.Format(CultureInfo.InvariantCulture, "资金费率：{0:+0.0000;-0.0000}% / 8h　年化 {1:N1}%", fund, fund * 3 * 365);
                lblFund.ForeColor = fund > 0 ? Color.FromArgb(120, 220, 140) : Color.FromArgb(240, 120, 120);
                lblPos.Text = inPos
                    ? string.Format(CultureInfo.InvariantCulture, "持仓：现货多 {0} / 永续空 {0}　开仓基差 {1:+0.0} bps", qty, entryBasis)
                    : "持仓：无";
                lblInfo.Text = string.Format("规则：费率 ≥ {0}% 开仓；费率 < {1}% 平仓；基差 > {2} bps 不进场", cfg.OpenFundingPct, cfg.CloseFundingPct, cfg.MaxBasisBps);

                if (cfg.Auto && cfg.Live && !inPos && fund >= cfg.OpenFundingPct && Math.Abs(basis) <= cfg.MaxBasisBps)
                {
                    Log("自动开仓：费率 " + fund.ToString("0.0000") + "%");
                    OpenPos();
                }
                else if (cfg.Auto && cfg.Live && inPos && fund <= cfg.CloseFundingPct)
                {
                    Log("自动平仓：费率 " + fund.ToString("0.0000") + "%");
                    ClosePos("自动·费率转负");
                }
            }
            catch (Exception ex) { Log("异常：" + ex.Message); }
        }

        double LotStep
        {
            get
            {
                if (cfg.Exchange == "binance")
                {
                    if (cfg.Pair.StartsWith("BTC")) return 0.001;
                    if (cfg.Pair.StartsWith("ETH")) return 0.001;
                    return 1;
                }
                if (cfg.Pair.StartsWith("BTC")) return 0.0001;
                if (cfg.Pair.StartsWith("ETH")) return 0.01;
                return 1;
            }
        }

        void OpenPos()
        {
            if (inPos) { Log("已有持仓"); return; }
            double spot, sb, sa, perp, fund;
            if (!Quotes(out spot, out sb, out sa, out perp, out fund)) { Log("行情获取失败"); return; }

            double step = LotStep;
            qty = Math.Floor(cfg.NotionalUsdt / spot / step) * step;
            if (qty <= 0) { Log("数量不足最小单位"); return; }

            Log(string.Format(CultureInfo.InvariantCulture, "开仓：买现货 {0}，空永续同量（基差 {1:+0.0} bps）", qty, (perp / spot - 1) * 10000));
            if (!cfg.Live)
            {
                Log("[DryRun] 现货买 " + qty + " @" + sa + "；永续空 " + qty);
                inPos = true; entryBasis = (perp / spot - 1) * 10000;
                return;
            }

            string r1, r2;
            if (cfg.Exchange == "binance")
            {
                bn.SetLeverage(cfg.Pair, cfg.Leverage);
                r1 = bn.SpotBuy(cfg.Pair, qty.ToString("0.######", CultureInfo.InvariantCulture), sa.ToString("0.00", CultureInfo.InvariantCulture));
                Log("现货：" + (r1.Length > 200 ? r1.Substring(0, 200) : r1));
                if (r1.StartsWith("ERR:")) { Log("现货买入失败，放弃"); return; }
                r2 = bn.FutShort(cfg.Pair, qty.ToString("0.######", CultureInfo.InvariantCulture));
                Log("永续：" + (r2.Length > 200 ? r2.Substring(0, 200) : r2));
            }
            else
            {
                r1 = gt.SpotOrder(cfg.Pair, "buy", sa.ToString("0.##", CultureInfo.InvariantCulture), qty.ToString("0.######", CultureInfo.InvariantCulture));
                Log("现货：" + (r1.Length > 200 ? r1.Substring(0, 200) : r1));
                if (r1.StartsWith("ERR:")) { Log("现货买入失败，放弃"); return; }
                int size = (int)Math.Max(1, Math.Round(qty / step));
                r2 = gt.FutOrder(cfg.Pair, -size);
                Log("永续：" + (r2.Length > 200 ? r2.Substring(0, 200) : r2));
            }

            if (r2.StartsWith("ERR:")) { Log("永续开空失败！现货已买，需要手动处理"); return; }
            inPos = true;
            entryBasis = (perp / spot - 1) * 10000;
            Log("开仓完成，基差 " + entryBasis.ToString("0.0") + " bps");
        }

        void ClosePos(string why)
        {
            if (!inPos) { Log("没有持仓"); return; }
            double spot, sb, sa, perp, fund;
            if (!Quotes(out spot, out sb, out sa, out perp, out fund)) { Log("行情获取失败"); return; }

            Log("平仓（" + why + "）：卖现货 " + qty + "，平永续");
            if (!cfg.Live) { Log("[DryRun] 现货卖 " + qty + " @" + sb + "；永续平"); inPos = false; return; }

            string r1, r2;
            if (cfg.Exchange == "binance")
            {
                r1 = bn.SpotSell(cfg.Pair, qty.ToString("0.######", CultureInfo.InvariantCulture), sb.ToString("0.00", CultureInfo.InvariantCulture));
                Log("现货：" + (r1.Length > 160 ? r1.Substring(0, 160) : r1));
                r2 = bn.FutLong(cfg.Pair, qty.ToString("0.######", CultureInfo.InvariantCulture));
                Log("永续：" + (r2.Length > 160 ? r2.Substring(0, 160) : r2));
            }
            else
            {
                r1 = gt.SpotOrder(cfg.Pair, "sell", sb.ToString("0.##", CultureInfo.InvariantCulture), qty.ToString("0.######", CultureInfo.InvariantCulture));
                Log("现货：" + (r1.Length > 160 ? r1.Substring(0, 160) : r1));
                int size = (int)Math.Max(1, Math.Round(qty / LotStep));
                r2 = gt.FutOrder(cfg.Pair, size);
                Log("永续：" + (r2.Length > 160 ? r2.Substring(0, 160) : r2));
            }
            inPos = false;
            Log("平仓完成");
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
            Application.Run(new BasisForm());
        }
    }
}
