// Gate.io（芝麻）现货三角套利机器人 —— C# / WinForms 单文件版
// 编译：build.ps1 或 csc.exe /target:winexe /out:GateTriArb.exe GateTriArb.cs
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace GateTriArb
{
    // ---------------------------------------------------------------- 配置
    public class Config
    {
        public string ApiKey = "";
        public string ApiSecret = "";
        public string Hub = "USDT";
        public double Budget = 100;          // 每轮投入 hub 数量
        public double MinNetBps = 65;        // 净收益率门槛（bps，1bp = 0.01%）
        public double SlippageBps = 4;       // 限价让价
        public int ScanMs = 800;
        public int MaxCandidates = 6;
        public double DefaultTakerBps = 20;  // 拉不到费率时的兜底
        public bool DryRun = true;           // true = 只算不下单
        public int Levels = 20;
        public int BookTimeoutMs = 8000;     // 单个盘口请求超时，别让一轮卡几分钟
        public int RateLimitPerSec = 8;      // 公共接口自查限速（次/秒），低于交易所上限才不会被 429
        public int RateLimitBackoffMs = 3000;// 被 429 之后全局暂停多久
    }

    public static class Num
    {
        public static decimal D(object o)
        {
            if (o == null) return 0m;
            if (o is decimal) return (decimal)o;
            if (o is double) return (decimal)(double)o;
            if (o is int) return (decimal)(int)o;
            if (o is long) return (decimal)(long)o;
            decimal v;
            if (decimal.TryParse(Convert.ToString(o, CultureInfo.InvariantCulture),
                NumberStyles.Any, CultureInfo.InvariantCulture, out v)) return v;
            return 0m;
        }
        public static string S(object o) { return o == null ? "" : Convert.ToString(o, CultureInfo.InvariantCulture); }
        public static decimal Pow10(int n) { decimal r = 1m; for (int i = 0; i < n; i++) r *= 10m; return r; }
        public static decimal FloorTo(decimal v, int prec)
        {
            if (prec < 0) prec = 0;
            decimal p = Pow10(prec);
            return Math.Floor(v * p) / p;
        }
        public static decimal CeilTo(decimal v, int prec)
        {
            if (prec < 0) prec = 0;
            decimal p = Pow10(prec);
            return Math.Ceiling(v * p) / p;
        }
        public static string F(decimal v, int digits) { return v.ToString("F" + digits, CultureInfo.InvariantCulture); }
    }

    public static class J
    {
        public static JavaScriptSerializer S = new JavaScriptSerializer();
        public static Dictionary<string, object> D(object o) { return (Dictionary<string, object>)o; }
        public static object[] A(object o) { return (object[])o; }
        public static object[] Inner(object o) { return (object[])o; }
    }

    // ---------------------------------------------------------------- 模型
    public class Level
    {
        public decimal P, A;
        public Level(decimal p, decimal a) { P = p; A = a; }
    }

    public class Book
    {
        public List<Level> Bids = new List<Level>();
        public List<Level> Asks = new List<Level>();
    }

    public class PairInfo
    {
        public string Id, Base, Quote;
        public int PricePrec, AmountPrec;
        public decimal MinBase, MinQuote;
    }

    public class Triangle
    {
        public string Hub, A, B;
        public PairInfo PAH, PAB, PBH;   // a/Hub, a/b, b/Hub
        public int Direction;            // 1: 买a → 卖a/b → 卖b  2: 买a → 买b/a → 卖b
        public string Key { get { return A + ">" + B + "#" + Direction; } }
        public string PathText()
        {
            if (Direction == 1)
                return Hub + "→" + A + "→" + B + "→" + Hub;
            return Hub + "→" + A + "→" + B + "→" + Hub;
        }
        public string LegText()
        {
            if (Direction == 1)
                return PAH.Id + " 买 | " + PAB.Id + " 卖 | " + PBH.Id + " 卖";
            return PAH.Id + " 买 | " + PAB.Id + " 买 | " + PBH.Id + " 卖";
        }
    }

    public class Plan
    {
        public Triangle Tri;
        public decimal Start, Final;
        public decimal FeeCost;              // 三腿手续费折算成 hub
        public List<string> LegText = new List<string>();
        public decimal ProfitPct { get { return Final / Start - 1m; } }
        public decimal ProfitBps { get { return ProfitPct * 10000m; } }
        public decimal GrossBps;             // 未扣费的毛收益
    }

    // ---------------------------------------------------------------- Gate API
    public class GateApi
    {
        public string Host = "https://api.gateio.ws";
        string key, secret;
        public string LastError = "";

        public GateApi(string k, string s) : this(k, s, 8, 3000) { }

        public GateApi(string k, string s, int ratePerSec, int backoffMs)
        {
            key = k == null ? "" : k.Trim();
            secret = s == null ? "" : s.Trim();
            this.ratePerSec = ratePerSec < 1 ? 1 : ratePerSec;
            this.backoffMs = backoffMs < 0 ? 0 : backoffMs;
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            ServicePointManager.Expect100Continue = false;
            ServicePointManager.DefaultConnectionLimit = 64;
            string proxy = null;
            string[] names = new string[] { "HTTPS_PROXY", "https_proxy", "HTTP_PROXY", "http_proxy", "ALL_PROXY", "all_proxy" };
            foreach (string n in names)
            {
                string v = Environment.GetEnvironmentVariable(n);
                if (!string.IsNullOrEmpty(v)) { proxy = v; break; }
            }
            if (!string.IsNullOrEmpty(proxy))
            {
                try { WebRequest.DefaultWebProxy = new WebProxy(proxy); } catch { }
            }
        }

        int ratePerSec = 8, backoffMs = 3000;
        DateTime _nextAllowed = DateTime.MinValue;
        DateTime _blockedUntil = DateTime.MinValue;
        readonly object _gate = new object();
        public int RateLimitHits;
        public DateTime LastRateLimit;

        // 客户端自查限速：把请求按固定间隔排队，别让并发瞬间打满交易所配额
        void ThrottlePublic()
        {
            int waitMs;
            lock (_gate)
            {
                DateTime now = DateTime.UtcNow;
                DateTime start = now < _blockedUntil ? _blockedUntil : now;
                if (start < _nextAllowed) start = _nextAllowed;
                _nextAllowed = start.AddMilliseconds(1000.0 / ratePerSec);
                waitMs = (int)(start - now).TotalMilliseconds;
            }
            if (waitMs > 0) Thread.Sleep(waitMs);
        }

        // 给自检用的探针：连续取 count 个令牌，返回耗时
        public int ThrottleProbe(int count)
        {
            DateTime t0 = DateTime.Now;
            for (int i = 0; i < count; i++) ThrottlePublic();
            return (int)(DateTime.Now - t0).TotalMilliseconds;
        }

        // 收到 429 就全局暂停一段时间，让交易所的计数窗口滑过去
        void BlockOn429()
        {
            lock (_gate)
            {
                DateTime until = DateTime.UtcNow.AddMilliseconds(backoffMs);
                if (until > _blockedUntil) _blockedUntil = until;
                _nextAllowed = _blockedUntil;
                RateLimitHits++;
                LastRateLimit = DateTime.Now;
            }
        }

        public bool HasKey { get { return key.Length > 0 && secret.Length > 0; } }

        static string Sha512Hex(string s)
        {
            using (SHA512 sha = SHA512.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(s == null ? "" : s));
                StringBuilder sb = new StringBuilder(h.Length * 2);
                foreach (byte b in h) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        string Sign(string method, string path, string query, string body)
        {
            string ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            string msg = method + "\n" + path + "\n" + query + "\n" + Sha512Hex(body) + "\n" + ts;
            using (HMACSHA512 hmac = new HMACSHA512(Encoding.UTF8.GetBytes(secret)))
            {
                byte[] h = hmac.ComputeHash(Encoding.UTF8.GetBytes(msg));
                StringBuilder sb = new StringBuilder(h.Length * 2);
                foreach (byte b in h) sb.Append(b.ToString("x2"));
                return "KEY: " + key + "\r\nTimestamp: " + ts + "\r\nSIGN: " + sb.ToString() + "\r\n";
            }
        }

        string Request(string method, string path, string query, string body, bool auth, int timeoutMs)
        {
            string full = "/api/v4" + path;
            string url = Host + full + (string.IsNullOrEmpty(query) ? "" : "?" + query);

            // 签名带时间戳：重试时必须重新签，所以整套请求都放在循环里重建
            string signHeader = auth ? Sign(method, full, query, body) : null;

            if (method == "GET") ThrottlePublic();

            int attempts = method == "GET" ? 3 : 1;   // POST 绝不重试，避免重复下单
            for (int attempt = 1; ; attempt++)
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = method;
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.KeepAlive = true;
                req.UserAgent = "GateTriArb/1.0";
                req.Accept = "application/json";
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;

                if (auth)
                {
                    req.Headers["KEY"] = key;
                    foreach (string line in signHeader.Split(new string[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (line.StartsWith("Timestamp: ")) req.Headers["Timestamp"] = line.Substring(11);
                        else if (line.StartsWith("SIGN: ")) req.Headers["SIGN"] = line.Substring(6);
                    }
                }
                try
                {
                    if (!string.IsNullOrEmpty(body))
                    {
                        byte[] data = Encoding.UTF8.GetBytes(body);
                        req.ContentType = "application/json";
                        req.ContentLength = data.Length;
                        using (Stream st = req.GetRequestStream()) st.Write(data, 0, data.Length);
                    }
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        return sr.ReadToEnd();
                    }
                }
                catch (WebException ex)
                {
                    try { req.Abort(); } catch { }

                    string text = "";
                    int code = 0;
                    try
                    {
                        if (ex.Response != null)
                        {
                            HttpWebResponse hr = ex.Response as HttpWebResponse;
                            if (hr != null) code = (int)hr.StatusCode;
                            using (StreamReader sr = new StreamReader(ex.Response.GetResponseStream(), Encoding.UTF8))
                                text = sr.ReadToEnd();
                        }
                    }
                    catch { }

                    // 429 不能重试：越重试越久被封。直接全局暂停，让窗口滑过去
                    if (code == 429)
                    {
                        BlockOn429();
                        throw new Exception("RATE_LIMIT " + url + " " + text);
                    }

                    // SendFailure / Timeout 多半是复用了服务端已关闭的空闲长连接，
                    // 换一条新连接重试通常就好了
                    if (attempt < attempts)
                    {
                        Thread.Sleep(120 * attempt);
                        continue;
                    }
                    throw new Exception(ex.Status.ToString() + "/HTTP" + code + " " + url + " " + text);
                }
            }
        }

        public string Get(string path) { return Request("GET", path, "", "", false, 20000); }
        public string Get(string path, string query) { return Request("GET", path, query, "", false, 20000); }
        public string Get(string path, string query, int timeoutMs) { return Request("GET", path, query, "", false, timeoutMs); }
        public string GetAuth(string path, string query) { return Request("GET", path, query, "", true, 20000); }
        public string PostAuth(string path, string body) { return Request("POST", path, "", body, true, 20000); }
    }

    // ---------------------------------------------------------------- 引擎
    public class Engine
    {
        public Config Cfg;
        GateApi api;
        public Dictionary<string, PairInfo> Pairs = new Dictionary<string, PairInfo>();
        public List<Triangle> Tris = new List<Triangle>();
        Dictionary<string, decimal> feeCache = new Dictionary<string, decimal>();
        Dictionary<string, DateTime> feeTs = new Dictionary<string, DateTime>();
        public ConcurrentQueue<string> Logs = new ConcurrentQueue<string>();

        public volatile bool Running;
        public volatile string Status = "待启动";
        public int ScanRounds;
        public int TrianglesCount { get { return Tris.Count; } }
        public decimal BestBps = 0m;
        public int Trades, Wins;
        public decimal TotalPnl;
        public DateTime DayStart = DateTime.Today;
        public int RateLimitHits { get { return api.RateLimitHits; } }

        public Engine(Config c)
        {
            Cfg = c;
            api = new GateApi(c.ApiKey, c.ApiSecret, c.RateLimitPerSec, c.RateLimitBackoffMs);
        }

        public bool HasKey { get { return api.HasKey; } }

        public void Log(string s)
        {
            Logs.Enqueue(DateTime.Now.ToString("HH:mm:ss.fff") + "  " + s);
        }

        decimal Taker(string pair) { return Taker(pair, true); }

        decimal Taker(string pair, bool allowFetch)
        {
            decimal cached;
            DateTime ts;
            if (feeCache.TryGetValue(pair, out cached) && feeTs.TryGetValue(pair, out ts)
                && (DateTime.UtcNow - ts).TotalSeconds < 3600) return cached;

            decimal fee = (decimal)(Cfg.DefaultTakerBps / 10000.0);
            if (allowFetch && api.HasKey)
            {
                try
                {
                    Dictionary<string, object> d = J.D(J.S.DeserializeObject(
                        api.GetAuth("/spot/fee", "currency_pair=" + Uri.EscapeDataString(pair))));
                    if (d.ContainsKey("taker_fee")) fee = Num.D(d["taker_fee"]);
                }
                catch { }
                feeCache[pair] = fee;
                feeTs[pair] = DateTime.UtcNow;
            }
            return fee;
        }

        // ---------------- 载入交易对 ----------------
        public void LoadPairs()
        {
            string json = api.Get("/spot/currency_pairs");
            Dictionary<string, PairInfo> map = new Dictionary<string, PairInfo>();
            foreach (object o in J.A(J.S.DeserializeObject(json)))
            {
                Dictionary<string, object> d = J.D(o);
                string st = d.ContainsKey("trade_status") ? Num.S(d["trade_status"]) : "";
                if (st != "tradable") continue;
                PairInfo p = new PairInfo();
                p.Id = Num.S(d["id"]);
                p.Base = Num.S(d["base"]);
                p.Quote = Num.S(d["quote"]);
                p.PricePrec = (int)Num.D(d.ContainsKey("precision") ? d["precision"] : 0);
                p.AmountPrec = (int)Num.D(d.ContainsKey("amount_precision") ? d["amount_precision"] : 0);
                p.MinBase = Num.D(d.ContainsKey("min_base_amount") ? d["min_base_amount"] : 0);
                p.MinQuote = Num.D(d.ContainsKey("min_quote_amount") ? d["min_quote_amount"] : 0);
                map[p.Id] = p;
            }
            Pairs = map;

            // 稳定币之间不套（只影响中间交叉腿，不影响 hub 腿）
            HashSet<string> stable = new HashSet<string> { "USDT", "USDC", "DAI", "TUSD", "FDUSD", "USDP", "GUSD" };

            Dictionary<string, PairInfo> hubMap = new Dictionary<string, PairInfo>();
            foreach (PairInfo p in Pairs.Values)
                if (p.Quote == Cfg.Hub) hubMap[p.Base] = p;

            List<Triangle> tris = new List<Triangle>();
            foreach (PairInfo p in Pairs.Values)
            {
                if (p.Quote == Cfg.Hub || p.Base == Cfg.Hub) continue;
                if (stable.Contains(p.Base) || stable.Contains(p.Quote)) continue;
                PairInfo ah, bh;
                if (!hubMap.TryGetValue(p.Base, out ah)) continue;
                if (!hubMap.TryGetValue(p.Quote, out bh)) continue;

                Triangle t1 = new Triangle();
                t1.Hub = Cfg.Hub; t1.A = p.Base; t1.B = p.Quote;
                t1.PAH = ah; t1.PAB = p; t1.PBH = bh; t1.Direction = 1;
                tris.Add(t1);

                Triangle t2 = new Triangle();
                t2.Hub = Cfg.Hub; t2.A = p.Quote; t2.B = p.Base;
                t2.PAH = bh; t2.PAB = p; t2.PBH = ah; t2.Direction = 2;
                tris.Add(t2);
            }
            Tris = tris;
            Log("载入 " + Pairs.Count + " 个现货对，" + Tris.Count + " 个三角（hub=" + Cfg.Hub + "）");
        }

        // ---------------- 盘口 ----------------
        Book FetchBook(string pair)
        {
            try
            {
                string json = api.Get("/spot/order_book", "currency_pair=" + Uri.EscapeDataString(pair) + "&limit=" + Cfg.Levels, Cfg.BookTimeoutMs);
            Dictionary<string, object> d = J.D(J.S.DeserializeObject(json));
            Book b = new Book();
            if (d.ContainsKey("bids"))
                foreach (object lv in J.A(d["bids"]))
                {
                    object[] a = J.Inner(lv);
                    decimal p = Num.D(a[0]), amt = Num.D(a[1]);
                    if (amt > 0) b.Bids.Add(new Level(p, amt));
                }
            if (d.ContainsKey("asks"))
                foreach (object lv in J.A(d["asks"]))
                {
                    object[] a = J.Inner(lv);
                    decimal p = Num.D(a[0]), amt = Num.D(a[1]);
                    if (amt > 0) b.Asks.Add(new Level(p, amt));
                }
            return b;
            }
            catch (Exception ex)
            {
                throw new Exception("(" + pair + ") " + ex.Message);
            }
        }

        static decimal BuyBase(List<Level> asks, decimal budget, out decimal spent, out decimal worst, out bool dry)
        {
            decimal left = budget, baseGot = 0m, w = 0m;
            foreach (Level lv in asks)
            {
                decimal cost = lv.P * lv.A;
                if (cost <= left) { baseGot += lv.A; left -= cost; w = lv.P; }
                else { baseGot += left / lv.P; w = lv.P; left = 0m; break; }
            }
            spent = budget - left; worst = w; dry = left > 0;
            return baseGot;
        }

        static decimal SellQuote(List<Level> bids, decimal baseAmt, out decimal filled, out decimal worst, out bool dry)
        {
            decimal left = baseAmt, quote = 0m, w = 0m;
            foreach (Level lv in bids)
            {
                decimal take = lv.A < left ? lv.A : left;
                quote += take * lv.P; left -= take; w = lv.P;
                if (left <= 0) break;
            }
            filled = baseAmt - left; worst = w; dry = left > 0;
            return quote;
        }

        // ---------------- 精算（毛 / 净 两条链，差额就是成本） ----------------
        Plan Evaluate(Triangle t, Book ah, Book ab, Book bh, decimal start)
        {
            decimal s1, w1, s2, w2, f2, w3;
            bool d1, d2, d3;

            // ---- 毛收益：完全不扣费 ----
            decimal gA, gB, gF;
            if (t.Direction == 1)
            {
                gA = BuyBase(ah.Asks, start, out s1, out w1, out d1);
                if (d1 || gA <= 0) return null;
                gB = SellQuote(ab.Bids, gA, out s2, out w2, out d2);
                if (d2 || gB <= 0) return null;
                gF = SellQuote(bh.Bids, gB, out f2, out w3, out d3);
                if (d3 || gF <= 0) return null;
            }
            else
            {
                gA = BuyBase(ah.Asks, start, out s1, out w1, out d1);
                if (d1 || gA <= 0) return null;
                gB = BuyBase(ab.Asks, gA, out s2, out w2, out d2);
                if (d2 || gB <= 0) return null;
                gF = SellQuote(bh.Bids, gB, out f2, out w3, out d3);
                if (d3 || gF <= 0) return null;
            }

            // ---- 净收益：每一腿按收到币种扣 taker ----
            decimal f1 = Taker(t.PAH.Id), f2r = Taker(t.PAB.Id), f3 = Taker(t.PBH.Id);
            decimal nA = gA * (1m - f1);
            decimal nB, nF;
            if (t.Direction == 1)
            {
                nB = SellQuote(ab.Bids, nA, out s2, out w2, out d2) * (1m - f2r);
                nF = SellQuote(bh.Bids, nB, out f2, out w3, out d3) * (1m - f3);
            }
            else
            {
                nB = BuyBase(ab.Asks, nA, out s2, out w2, out d2) * (1m - f2r);
                nF = SellQuote(bh.Bids, nB, out f2, out w3, out d3) * (1m - f3);
            }

            Plan p = new Plan();
            p.Tri = t;
            p.Start = start;
            p.Final = nF;
            p.GrossBps = gF / start * 10000m - 10000m;
            p.FeeCost = gF - nF;                    // 三腿手续费合计（折成 hub）
            p.LegText.Add("买 " + t.PAH.Id + " " + Num.F(nA, 8));
            p.LegText.Add((t.Direction == 1 ? "卖 " : "买 ") + t.PAB.Id + " " + Num.F(nB, 8));
            p.LegText.Add("卖 " + t.PBH.Id + " " + Num.F(nF, 8));
            return p;
        }

        // ---------------- 一轮扫描 ----------------
        public List<Plan> ScanOnce(out int scored)
        {
            scored = 0;
            string json = api.Get("/spot/tickers", "", 30000);
            Dictionary<string, Dictionary<string, object>> ticks =
                new Dictionary<string, Dictionary<string, object>>();
            foreach (object o in J.A(J.S.DeserializeObject(json)))
            {
                Dictionary<string, object> d = J.D(o);
                ticks[Num.S(d["currency_pair"])] = d;
            }

            List<KeyValuePair<decimal, Triangle>> scoredList = new List<KeyValuePair<decimal, Triangle>>();
            foreach (Triangle t in Tris)
            {
                Dictionary<string, object> tah, tab, tbh;
                if (!ticks.TryGetValue(t.PAH.Id, out tah)) continue;
                if (!ticks.TryGetValue(t.PAB.Id, out tab)) continue;
                if (!ticks.TryGetValue(t.PBH.Id, out tbh)) continue;

                decimal s = (decimal)Cfg.Budget;
                decimal f1 = Taker(t.PAH.Id, false), f2 = Taker(t.PAB.Id, false), f3 = Taker(t.PBH.Id, false);
                decimal fin;
                try
                {
                    if (t.Direction == 1)
                    {
                        decimal askAH = Num.D(tah["lowest_ask"]);
                        decimal bidAB = Num.D(tab["highest_bid"]);
                        decimal bidBH = Num.D(tbh["highest_bid"]);
                        if (askAH <= 0 || bidAB <= 0 || bidBH <= 0) continue;
                        decimal a = (s / askAH) * (1m - f1);
                        decimal b = (a * bidAB) * (1m - f2);
                        fin = (b * bidBH) * (1m - f3);
                    }
                    else
                    {
                        decimal askAH = Num.D(tah["lowest_ask"]);
                        decimal askAB = Num.D(tab["lowest_ask"]);
                        decimal bidBH = Num.D(tbh["highest_bid"]);
                        if (askAH <= 0 || askAB <= 0 || bidBH <= 0) continue;
                        decimal a = (s / askAH) * (1m - f1);
                        decimal b = (a / askAB) * (1m - f2);
                        fin = (b * bidBH) * (1m - f3);
                    }
                }
                catch { continue; }
                scoredList.Add(new KeyValuePair<decimal, Triangle>(fin / s - 1m, t));
            }
            scored = scoredList.Count;
            scoredList.Sort(delegate(KeyValuePair<decimal, Triangle> x, KeyValuePair<decimal, Triangle> y)
            {
                return y.Key.CompareTo(x.Key);
            });

            List<Plan> plans = new List<Plan>();
            int take = Math.Min(Cfg.MaxCandidates, scoredList.Count);

            // 候选需要的交易对先去重，再并发拉盘口：串行拉 30 多个太慢，也更容易撞上超时
            HashSet<string> needed = new HashSet<string>();
            for (int i = 0; i < take; i++)
            {
                Triangle t0 = scoredList[i].Value;
                needed.Add(t0.PAH.Id);
                needed.Add(t0.PAB.Id);
                needed.Add(t0.PBH.Id);
            }

            ConcurrentDictionary<string, Book> cache = new ConcurrentDictionary<string, Book>();
            ConcurrentQueue<string> failLog = new ConcurrentQueue<string>();
            Parallel.ForEach(needed, new ParallelOptions { MaxDegreeOfParallelism = 6 }, delegate(string pair)
            {
                try { cache[pair] = FetchBook(pair); }
                catch (Exception ex) { failLog.Enqueue("盘口失败 " + pair + ": " + ex.Message); }
            });
            string fit;
            while (failLog.TryDequeue(out fit)) Log(fit);

            for (int i = 0; i < take; i++)
            {
                Triangle t = scoredList[i].Value;
                Book ah, ab, bh;
                if (!cache.TryGetValue(t.PAH.Id, out ah)) continue;
                if (!cache.TryGetValue(t.PAB.Id, out ab)) continue;
                if (!cache.TryGetValue(t.PBH.Id, out bh)) continue;
                Plan p = Evaluate(t, ah, ab, bh, (decimal)Cfg.Budget);
                if (p != null) plans.Add(p);
            }
            plans.Sort(delegate(Plan x, Plan y) { return y.ProfitPct.CompareTo(x.ProfitPct); });
            return plans;
        }

        // ---------------- 下单 ----------------
        decimal QuoteAvailable(string cur)
        {
            foreach (object o in J.A(J.S.DeserializeObject(api.GetAuth("/spot/accounts", ""))))
            {
                Dictionary<string, object> d = J.D(o);
                if (Num.S(d["currency"]) == cur) return Num.D(d["available"]);
            }
            return 0m;
        }

        OrderResult BuyWithQuote(PairInfo info, decimal quoteAmt)
        {
            decimal buffer = (decimal)(Cfg.SlippageBps / 10000.0);
            Book bk = FetchBook(info.Id);
            if (bk.Asks.Count == 0) throw new Exception(info.Id + " 卖盘为空");
            decimal price = Num.CeilTo(bk.Asks[0].P * (1m + buffer), info.PricePrec);
            decimal amount = Num.FloorTo(quoteAmt / price, info.AmountPrec);
            if (amount <= 0) throw new Exception(info.Id + " 买入数量取整为 0");
            if (info.MinBase > 0 && amount < info.MinBase) throw new Exception(info.Id + " 低于最小下单量");
            return Place(info, "buy", amount, price);
        }

        OrderResult SellForQuote(PairInfo info, decimal baseAmt)
        {
            decimal buffer = (decimal)(Cfg.SlippageBps / 10000.0);
            Book bk = FetchBook(info.Id);
            if (bk.Bids.Count == 0) throw new Exception(info.Id + " 买盘为空");
            decimal amount = Num.FloorTo(baseAmt, info.AmountPrec);
            if (amount <= 0) throw new Exception(info.Id + " 卖出数量取整为 0");
            if (info.MinBase > 0 && amount < info.MinBase) throw new Exception(info.Id + " 低于最小下单量");
            decimal price = Num.FloorTo(bk.Bids[0].P * (1m - buffer), info.PricePrec);
            return Place(info, "sell", amount, price);
        }

        public class OrderResult
        {
            public decimal FilledBase, FilledQuote;
            public string Status;
        }

        OrderResult Place(PairInfo info, string side, decimal amount, decimal price)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["currency_pair"] = info.Id;
            body["type"] = "limit";
            body["side"] = side;
            body["amount"] = amount.ToString(CultureInfo.InvariantCulture);
            body["price"] = price.ToString(CultureInfo.InvariantCulture);
            body["time_in_force"] = "ioc";
            body["account"] = "spot";
            string json = api.PostAuth("/spot/orders", J.S.Serialize(body));
            Dictionary<string, object> o = J.D(J.S.DeserializeObject(json));
            OrderResult r = new OrderResult();
            r.FilledBase = Num.D(o["amount"]) - Num.D(o["left"]);
            r.FilledQuote = Num.D(o.ContainsKey("filled_total") ? o["filled_total"] : 0);
            r.Status = Num.S(o.ContainsKey("status") ? o["status"] : "");
            return r;
        }

        public string Execute(Plan plan, bool dry)
        {
            Triangle t = plan.Tri;
            decimal start = (decimal)Cfg.Budget;
            if (dry)
            {
                decimal bp = plan.ProfitBps;
                return "[模拟] " + t.PathText() + "  投入 " + Num.F(start, 2) + " → 回收 "
                     + Num.F(plan.Final, 4) + "  净 " + Num.F(bp, 2) + " bps";
            }
            if (!api.HasKey) throw new Exception("实盘需要 API Key");

            decimal avail = QuoteAvailable(Cfg.Hub);
            if (avail <= 0) throw new Exception(Cfg.Hub + " 可用余额为 0");
            decimal budget = Math.Min(start, avail);
            DateTime t0 = DateTime.Now;

            if (t.Direction == 1)
            {
                OrderResult r1 = BuyWithQuote(t.PAH, budget);
                if (r1.FilledBase <= 0) throw new Exception("腿1 未成交");
                decimal a = r1.FilledBase * (1m - Taker(t.PAH.Id));
                Log("腿1 买 " + t.PAH.Id + " 成交 " + Num.F(r1.FilledBase, 8));

                OrderResult r2 = SellForQuote(t.PAB, a);
                if (r2.FilledQuote <= 0) throw new Exception("腿2 未成交");
                decimal b = r2.FilledQuote * (1m - Taker(t.PAB.Id));
                Log("腿2 卖 " + t.PAB.Id + " 成交 " + Num.F(r2.FilledBase, 8));

                OrderResult r3 = SellForQuote(t.PBH, b);
                if (r3.FilledQuote <= 0) throw new Exception("腿3 未成交");
                decimal fin = r3.FilledQuote * (1m - Taker(t.PBH.Id));
                decimal pnl = fin - budget;
                Trades++; if (pnl > 0) Wins++; TotalPnl += pnl;
                return string.Format(CultureInfo.InvariantCulture,
                    "完成 {0}  投入 {1:F2} → 回收 {2:F4}  净利 {3:+0.000000;-0.000000} ({4:F2} bps)  用时 {5:F0}ms",
                    t.PathText(), budget, fin, pnl, pnl / budget * 10000m, (DateTime.Now - t0).TotalMilliseconds);
            }
            else
            {
                OrderResult r1 = BuyWithQuote(t.PAH, budget);
                if (r1.FilledBase <= 0) throw new Exception("腿1 未成交");
                decimal a = r1.FilledBase * (1m - Taker(t.PAH.Id));

                OrderResult r2 = BuyWithQuote(t.PAB, a);
                if (r2.FilledBase <= 0) throw new Exception("腿2 未成交");
                decimal b = r2.FilledBase * (1m - Taker(t.PAB.Id));

                OrderResult r3 = SellForQuote(t.PBH, b);
                if (r3.FilledQuote <= 0) throw new Exception("腿3 未成交");
                decimal fin = r3.FilledQuote * (1m - Taker(t.PBH.Id));
                decimal pnl = fin - budget;
                Trades++; if (pnl > 0) Wins++; TotalPnl += pnl;
                return string.Format(CultureInfo.InvariantCulture,
                    "完成 {0}  投入 {1:F2} → 回收 {2:F4}  净利 {3:+0.000000;-0.000000} ({4:F2} bps)  用时 {5:F0}ms",
                    t.PathText(), budget, fin, pnl, pnl / budget * 10000m, (DateTime.Now - t0).TotalMilliseconds);
            }
        }

        // ---------------- 离线自检：不联网，验证精度与三腿精算 ----------------
        static int CmpTol(StringBuilder sb, string name, decimal got, decimal want, decimal tol)
        {
            bool ok = Math.Abs(got - want) <= tol;
            sb.AppendLine((ok ? "  [OK ] " : "  [FAIL] ") + name +
                "   got=" + got.ToString("0.######", CultureInfo.InvariantCulture) +
                "  want=" + want.ToString("0.######", CultureInfo.InvariantCulture));
            return ok ? 0 : 1;
        }
        static int Cmp(StringBuilder sb, string name, decimal got, decimal want)
        {
            return CmpTol(sb, name, got, want, 0.000001m);
        }

        public string OfflineSelfTest()
        {
            StringBuilder sb = new StringBuilder();
            int fails = 0;

            sb.AppendLine("精度取整");
            fails += Cmp(sb, "floor_to(1.23456789,2)", Num.FloorTo(1.23456789m, 2), 1.23m);
            fails += Cmp(sb, "ceil_to(1.23000001,2)", Num.CeilTo(1.23000001m, 2), 1.24m);
            fails += Cmp(sb, "floor_to(0.00000199,6)", Num.FloorTo(0.00000199m, 6), 0.000001m);

            sb.AppendLine("盘口 VWAP");
            List<Level> asks = new List<Level>();
            asks.Add(new Level(3000m, 10m));
            asks.Add(new Level(3010m, 10m));
            decimal spent, worst; bool dry;
            decimal baseGot = BuyBase(asks, 45000m, out spent, out worst, out dry);
            fails += CmpTol(sb, "买 45000 得 base", baseGot, 14.98338870m, 0.00000002m);
            fails += Cmp(sb, "实际花费", spent, 45000m);
            fails += Cmp(sb, "最差价", worst, 3010m);
            fails += Cmp(sb, "深度未耗尽", dry ? 1m : 0m, 0m);

            List<Level> bids = new List<Level>();
            bids.Add(new Level(2990m, 5m));
            bids.Add(new Level(2980m, 50m));
            decimal filled;
            decimal quote = SellQuote(bids, 6m, out filled, out worst, out dry);
            fails += Cmp(sb, "卖 6 得 quote", quote, 2990m * 5m + 2980m);
            fails += Cmp(sb, "成交 base", filled, 6m);

            sb.AppendLine("三角精算（方向 1：USDT→ETH→BTC→USDT，费率 20bps）");
            PairInfo ethUsdt = new PairInfo();
            ethUsdt.Id = "ETH_USDT"; ethUsdt.Base = "ETH"; ethUsdt.Quote = "USDT";
            ethUsdt.PricePrec = 2; ethUsdt.AmountPrec = 6;
            PairInfo btcUsdt = new PairInfo();
            btcUsdt.Id = "BTC_USDT"; btcUsdt.Base = "BTC"; btcUsdt.Quote = "USDT";
            btcUsdt.PricePrec = 2; btcUsdt.AmountPrec = 6;
            PairInfo ethBtc = new PairInfo();
            ethBtc.Id = "ETH_BTC"; ethBtc.Base = "ETH"; ethBtc.Quote = "BTC";
            ethBtc.PricePrec = 6; ethBtc.AmountPrec = 6;

            Triangle t = new Triangle();
            t.Hub = "USDT"; t.A = "ETH"; t.B = "BTC"; t.Direction = 1;
            t.PAH = ethUsdt; t.PAB = ethBtc; t.PBH = btcUsdt;

            Book b1 = new Book(); b1.Bids.Add(new Level(3000m, 100m)); b1.Asks.Add(new Level(3000m, 100m));
            Book b2 = new Book(); b2.Bids.Add(new Level(0.05m, 100m)); b2.Asks.Add(new Level(0.0501m, 100m));
            Book b3 = new Book(); b3.Bids.Add(new Level(64000m, 100m)); b3.Asks.Add(new Level(64010m, 100m));

            Plan p = Evaluate(t, b1, b2, b3, 100m);
            if (p == null) { sb.AppendLine("  [FAIL] 没有生成计划"); fails++; }
            else
            {
                fails += CmpTol(sb, "毛收益 bps", Math.Round(p.GrossBps, 2), 666.67m, 0.05m);
                fails += CmpTol(sb, "净收益 bps", Math.Round(p.ProfitBps, 2), 602.79m, 0.05m);
                fails += CmpTol(sb, "三腿手续费(USDT)", Math.Round(p.FeeCost, 4), 0.6388m, 0.0002m);
                sb.AppendLine("  路径 " + p.Tri.PathText() + "  [" + p.Tri.LegText() + "]");
            }

            Book bad = new Book(); bad.Bids.Add(new Level(59000m, 100m)); bad.Asks.Add(new Level(59010m, 100m));
            Plan pBad = Evaluate(t, b1, b2, bad, 100m);
            bool negOk = pBad != null && pBad.ProfitBps < 0m;
            sb.AppendLine((negOk ? "  [OK ] " : "  [FAIL] ") + "亏钱场景判为负  净=" +
                (pBad == null ? "null" : pBad.ProfitBps.ToString("F2")) + " bps");
            if (!negOk) fails++;

            sb.AppendLine("限速器（10 次/秒，连取 11 个令牌应耗时约 1000ms）");
            GateApi probe = new GateApi("", "", 10, 100);
            int elapsed = probe.ThrottleProbe(11);
            bool rateOk = elapsed >= 700 && elapsed <= 2500;
            sb.AppendLine((rateOk ? "  [OK ] " : "  [FAIL] ") + "令牌间隔  " + elapsed + " ms");
            if (!rateOk) fails++;

            sb.AppendLine();
            sb.AppendLine(fails == 0 ? "离线自检全部通过" : ("离线自检有 " + fails + " 项未通过"));
            return sb.ToString();
        }

        public void CheckApi()
        {            string t = api.Get("/spot/time");
            Log("公共接口正常：" + t);
            if (!api.HasKey) { Log("未填 API Key，只能扫描/模拟，不能实盘"); return; }
            try
            {
                decimal q = QuoteAvailable(Cfg.Hub);
                Log("私有接口正常，" + Cfg.Hub + " 可用 " + Num.F(q, 4));
            }
            catch (Exception ex) { Log("私有接口失败：" + ex.Message); }
        }
    }

    // ---------------------------------------------------------------- 界面
    public class Form1 : Form
    {
        Config cfg;
        Engine eng;
        DataGridView gridOpp, gridDeal;
        Label head, stat;
        TextBox log;
        Button btnApi, btnStart, btnStop, btnOne;
        System.Windows.Forms.Timer ui;
        Thread worker;
        volatile bool stopFlag;
        bool live;

        public Form1()
        {
            cfg = LoadCfg();
            Text = "芝麻三角套利 · Gate 现货（全自动 · 无冷却）";
            Width = 1230;
            Height = 780;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(24, 24, 28);
            Font = new Font("Microsoft YaHei UI", 9f);

            head = new Label();
            head.AutoSize = false;
            head.Size = new Size(1190, 22);
            head.Location = new Point(10, 8);
            head.ForeColor = Color.FromArgb(255, 150, 60);
            Controls.Add(head);

            stat = new Label();
            stat.AutoSize = false;
            stat.Size = new Size(1190, 20);
            stat.Location = new Point(10, 30);
            stat.ForeColor = Color.Gainsboro;
            stat.Text = "待启动";
            Controls.Add(stat);

            gridOpp = MakeGrid(new Point(10, 56), new Size(1190, 300));
            gridOpp.Columns.Add("path", "三角路径");
            gridOpp.Columns.Add("legs", "三条腿");
            gridOpp.Columns.Add("g", "毛 bps");
            gridOpp.Columns.Add("n", "净 bps");
            gridOpp.Columns.Add("s", "投入");
            gridOpp.Columns.Add("f", "预估回收");
            Controls.Add(gridOpp);

            gridDeal = MakeGrid(new Point(10, 364), new Size(1190, 190));
            gridDeal.Columns.Add("t", "时间");
            gridDeal.Columns.Add("p", "三角路径");
            gridDeal.Columns.Add("in", "投入");
            gridDeal.Columns.Add("out", "回收");
            gridDeal.Columns.Add("pnl", "净利");
            gridDeal.Columns.Add("bps", "净 bps");
            gridDeal.Columns.Add("note", "备注");
            Controls.Add(gridDeal);

            btnApi = MakeButton("检查 API", new Point(10, 562), new Size(100, 28));
            btnApi.Click += delegate { OnCheck(); };
            Controls.Add(btnApi);

            btnStart = MakeButton("开始扫描", new Point(118, 562), new Size(100, 28));
            btnStart.Click += delegate { OnStart(false); };
            Controls.Add(btnStart);

            btnOne = MakeButton("模拟一笔", new Point(226, 562), new Size(100, 28));
            btnOne.Click += delegate { OnStart(true); };
            Controls.Add(btnOne);

            btnStop = MakeButton("停止", new Point(334, 562), new Size(90, 28));
            btnStop.Click += delegate { OnStop(); };
            Controls.Add(btnStop);

            log = new TextBox();
            log.Multiline = true;
            log.ScrollBars = ScrollBars.Vertical;
            log.Location = new Point(10, 598);
            log.Size = new Size(1190, 130);
            log.BackColor = Color.FromArgb(16, 16, 20);
            log.ForeColor = Color.Gainsboro;
            log.Font = new Font("Consolas", 9f);
            log.ReadOnly = true;
            Controls.Add(log);

            eng = new Engine(cfg);
            RefreshHead();

            ui = new System.Windows.Forms.Timer();
            ui.Interval = 300;
            ui.Tick += delegate { PumpUi(); };
            ui.Start();

            FormClosing += delegate { stopFlag = true; };

            AppendLog("配置：" + Path.Combine(Application.StartupPath, "config.json"));
            if (!cfg.DryRun && cfg.ApiKey.Length == 0) AppendLog("当前是实盘模式但没填 API Key，开始后会报错");
        }

        void RefreshHead()
        {
            head.Text = string.Format(CultureInfo.InvariantCulture,
                "模式: {0}  |  hub {1}  |  单轮 {2}  |  净利门槛 {3:F0} bps  |  taker 兜底 {4:F0} bps  |  滑点 {5:F0} bps  |  无冷却 / 无移动止损 / 无跟单",
                cfg.DryRun ? "模拟" : "实盘", cfg.Hub, cfg.Budget, cfg.MinNetBps, cfg.DefaultTakerBps, cfg.SlippageBps);
        }

        DataGridView MakeGrid(Point loc, Size size)
        {
            DataGridView g = new DataGridView();
            g.Location = loc;
            g.Size = size;
            g.AllowUserToAddRows = false;
            g.ReadOnly = true;
            g.RowHeadersVisible = false;
            g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            g.BackgroundColor = Color.FromArgb(32, 32, 38);
            g.GridColor = Color.FromArgb(60, 60, 70);
            g.EnableHeadersVisualStyles = false;
            g.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(45, 45, 55);
            g.ColumnHeadersDefaultCellStyle.ForeColor = Color.WhiteSmoke;
            g.DefaultCellStyle.BackColor = Color.FromArgb(32, 32, 38);
            g.DefaultCellStyle.ForeColor = Color.Gainsboro;
            g.DefaultCellStyle.SelectionBackColor = Color.FromArgb(60, 80, 120);
            g.DefaultCellStyle.SelectionForeColor = Color.White;
            return g;
        }

        Button MakeButton(string text, Point loc, Size size)
        {
            Button b = new Button();
            b.Text = text;
            b.Location = loc;
            b.Size = size;
            b.FlatStyle = FlatStyle.Flat;
            b.ForeColor = Color.Gainsboro;
            b.BackColor = Color.FromArgb(45, 45, 55);
            b.FlatAppearance.BorderColor = Color.FromArgb(70, 70, 85);
            return b;
        }

        Config LoadCfg()
        {
            string p = Path.Combine(Application.StartupPath, "config.json");
            try
            {
                if (File.Exists(p))
                {
                    Config c = J.S.Deserialize<Config>(File.ReadAllText(p, Encoding.UTF8));
                    if (c != null) return c;
                }
            }
            catch { }
            Config def = new Config();
            try { File.WriteAllText(p, J.S.Serialize(def), Encoding.UTF8); } catch { }
            return def;
        }

        void AppendLog(string s)
        {
            log.AppendText(s + Environment.NewLine);
        }

        void PumpUi()
        {
            string line;
            int n = 0;
            while (n < 60 && eng.Logs.TryDequeue(out line))
            {
                AppendLog(line);
                n++;
            }
            if (log.TextLength > 200000) log.Text = log.Text.Substring(log.TextLength - 100000);

            stat.Text = string.Format(CultureInfo.InvariantCulture,
                "扫描 {0} 轮  |  三角 {1}  |  最优净收益 {2:F1} bps  |  今日成交 {3} 笔 (胜 {4})  |  今日盈亏 {5:+0.0000;-0.0000} {6}  |  {7}{8}",
                eng.ScanRounds, eng.TrianglesCount, eng.BestBps, eng.Trades, eng.Wins, eng.TotalPnl, cfg.Hub, eng.Status,
                eng.RateLimitHits > 0 ? ("  |  限频 " + eng.RateLimitHits + " 次") : "");
        }

        void OnCheck()
        {
            Thread t = new Thread(delegate ()
            {
                try { eng.CheckApi(); }
                catch (Exception ex) { eng.Log("检查失败：" + ex.Message); }
            });
            t.IsBackground = true;
            t.Start();
        }

        void OnStop()
        {
            stopFlag = true;
            eng.Running = false;
            eng.Status = "已停止";
            eng.Log("已停止");
        }

        void OnStart(bool single)
        {
            if (worker != null && worker.IsAlive)
            {
                eng.Log("上一轮还在跑（" + eng.Status + "），先点停止，等它退出再开");
                return;
            }
            live = !cfg.DryRun;
            stopFlag = false;
            eng.Running = true;
            eng.Status = single ? "单次执行" : (live ? "实盘运行" : "模拟运行");
            eng.Log(single ? "单次执行：忽略门槛，直接打最优一条" : "开始扫描");

            worker = new Thread(delegate ()
            {
                try
                {
                    eng.LoadPairs();
                    do
                    {
                        int scanned;
                        DateTime t0 = DateTime.Now;
                        List<Plan> plans = eng.ScanOnce(out scanned);
                        eng.ScanRounds++;
                        if (plans.Count > 0)
                        {
                            Plan best = plans[0];
                            eng.BestBps = best.ProfitBps;
                            ShowPlans(plans);
                            bool fire = single || best.ProfitBps >= (decimal)cfg.MinNetBps;
                            if (fire)
                            {
                                string msg = eng.Execute(best, !live);
                                eng.Log(msg);
                                AddDeal(best, msg);
                                if (single) break;
                            }
                            else
                            {
                                eng.Status = "等待机会（最优 " + Num.F(best.ProfitBps, 1) + " bps < " + cfg.MinNetBps + "）";
                            }
                        }
                        else
                        {
                            eng.Status = "本轮无可用三角";
                        }
                        if (single) break;
                        int cost = (int)(DateTime.Now - t0).TotalMilliseconds;
                        int sleep = cfg.ScanMs - cost;
                        if (sleep > 0) Thread.Sleep(sleep);
                    } while (!stopFlag);
                }
                catch (Exception ex)
                {
                    eng.Log("主循环异常：" + ex.Message);
                    eng.Status = "异常停止";
                }
                finally
                {
                    eng.Running = false;
                }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        void ShowPlans(List<Plan> plans)
        {
            if (InvokeRequired) { BeginInvoke((MethodInvoker)delegate { ShowPlans(plans); }); return; }
            gridOpp.SuspendLayout();
            gridOpp.Rows.Clear();
            foreach (Plan p in plans.Take(30))
            {
                int i = gridOpp.Rows.Add(
                    p.Tri.PathText(),
                    p.Tri.LegText(),
                    Num.F(p.GrossBps, 2),
                    Num.F(p.ProfitBps, 2),
                    Num.F(p.Start, 2),
                    Num.F(p.Final, 4));
                gridOpp.Rows[i].DefaultCellStyle.ForeColor =
                    p.ProfitBps >= (decimal)cfg.MinNetBps ? Color.FromArgb(120, 220, 140) : Color.Gainsboro;
            }
            gridOpp.ResumeLayout();
        }

        void AddDeal(Plan p, string msg)
        {
            if (InvokeRequired) { BeginInvoke((MethodInvoker)delegate { AddDeal(p, msg); }); return; }
            gridDeal.Rows.Insert(0,
                DateTime.Now.ToString("HH:mm:ss"),
                p.Tri.PathText(),
                Num.F(p.Start, 2),
                Num.F(p.Final, 4),
                Num.F(p.Final - p.Start, 6),
                Num.F(p.ProfitBps, 2),
                msg.StartsWith("[模拟]") ? "模拟" : "实盘");
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                if (args.Length > 0 && args[0] == "--selftest")
                {
                    SelfTest();
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new Form1());
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.ToString(), "启动失败");
            }
        }

        // 无界面自检：先跑离线精算，再试联网行情
        static void SelfTest()
        {
            StringBuilder sb = new StringBuilder();
            Config cfg = new Config();
            try
            {
                string p = Path.Combine(Application.StartupPath, "config.json");
                if (File.Exists(p))
                    cfg = J.S.Deserialize<Config>(File.ReadAllText(p, Encoding.UTF8));

                Engine e = new Engine(cfg);
                sb.AppendLine("=== 离线精算 ===");
                sb.AppendLine(e.OfflineSelfTest());
                sb.AppendLine("=== 联网 ===");
                sb.AppendLine("hub=" + cfg.Hub + "  budget=" + cfg.Budget + "  minNetBps=" + cfg.MinNetBps);
                try
                {
                    e.LoadPairs();
                    sb.AppendLine("pairs=" + e.Pairs.Count + "  triangles=" + e.Tris.Count);
                    for (int i = 0; i < 2; i++)
                    {
                        int scored;
                        List<Plan> plans = e.ScanOnce(out scored);
                        sb.AppendLine("round" + i + "  scored=" + scored + "  plans=" + plans.Count);
                        if (plans.Count > 0)
                        {
                            Plan b = plans[0];
                            sb.AppendLine("  best " + b.Tri.PathText() + "  [" + b.Tri.LegText() + "]");
                            sb.AppendLine("  毛 " + b.GrossBps.ToString("F2") + " bps   净 " + b.ProfitBps.ToString("F2")
                                + " bps   三腿手续费 " + b.FeeCost.ToString("F6") + " " + cfg.Hub);
                            foreach (string leg in b.LegText) sb.AppendLine("    " + leg);
                        }
                    }
                }
                catch (Exception ex)
                {
                    sb.AppendLine("联网失败：" + ex.Message);
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("EX: " + ex);
            }
            File.WriteAllText(Path.Combine(Application.StartupPath, "selftest.log"), sb.ToString(), Encoding.UTF8);
        }
    }
}
