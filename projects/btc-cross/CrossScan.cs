using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Windows.Forms;
using System.Web.Script.Serialization;

namespace CrossScan
{
    public class Config
    {
        public double FeeBinance = 5;   // taker bps
        public double FeeOkx = 5;
        public double FeeGate = 5;
        public double SlippageBps = 2;  // 预估滑点
        public double MinVolUsdt = 5000000;
        public double MaxSpreadBps = 10;
        public double MinNetBps = 3;    // 净差超过此值才显示
        public int ScanMs = 2000;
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

    public static class Http
    {
        public static string Get(string url)
        {
            using (WebClient wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "Mozilla/5.0 CrossScan/1.0";
                wc.Encoding = Encoding.UTF8;
                return wc.DownloadString(url);
            }
        }
    }

    public class Book
    {
        public string Coin;
        public string Venue;   // binance / okx / gate
        public double Bid, Ask, Vol;
        public string Symbol;
    }

    public class Opp
    {
        public string Coin;
        public string BuyVenue, SellVenue;
        public double BuyAsk, SellBid;
        public double GrossBps, FeeBps, NetBps;
        public double BuyVol, SellVol;
    }

    public class Form1 : Form
    {
        Config cfg;
        System.Windows.Forms.Timer t;
        DataGridView grid;
        Label head, stat;
        TextBox log;
        Dictionary<string, Book> books = new Dictionary<string, Book>();
        List<Opp> last = new List<Opp>();
        bool running;

        public Form1()
        {
            Text = "跨所搬砖扫描 · 币安 / 欧易 / 芝麻";
            Width = 1200;
            Height = 760;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(24, 24, 28);
            Font = new Font("Microsoft YaHei UI", 9f);

            cfg = LoadCfg();

            head = new Label();
            head.AutoSize = false;
            head.Size = new Size(1170, 22);
            head.Location = new Point(10, 8);
            head.ForeColor = Color.Gainsboro;
            head.Text = string.Format("手续费 币安{0}/欧易{1}/芝麻{2} bps　|　滑点{3} bps　|　成交额≥{4:N0}　|　点差≤{5} bps　|　净差≥{6} bps",
                cfg.FeeBinance, cfg.FeeOkx, cfg.FeeGate, cfg.SlippageBps, cfg.MinVolUsdt, cfg.MaxSpreadBps, cfg.MinNetBps);
            Controls.Add(head);

            stat = new Label();
            stat.AutoSize = false;
            stat.Size = new Size(1170, 20);
            stat.Location = new Point(10, 30);
            stat.ForeColor = Color.Gainsboro;
            stat.Text = "未开始";
            Controls.Add(stat);

            grid = new DataGridView();
            grid.Location = new Point(10, 56);
            grid.Size = new Size(1170, 420);
            grid.AllowUserToAddRows = false;
            grid.ReadOnly = true;
            grid.RowHeadersVisible = false;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.BackgroundColor = Color.FromArgb(32, 32, 38);
            grid.GridColor = Color.FromArgb(60, 60, 70);
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(45, 45, 55);
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.WhiteSmoke;
            grid.DefaultCellStyle.BackColor = Color.FromArgb(32, 32, 38);
            grid.DefaultCellStyle.ForeColor = Color.Gainsboro;
            grid.Columns.Add("c", "币种");
            grid.Columns.Add("b", "买入所");
            grid.Columns.Add("bp", "买入价");
            grid.Columns.Add("s", "卖出所");
            grid.Columns.Add("sp", "卖出价");
            grid.Columns.Add("g", "毛差 bps");
            grid.Columns.Add("f", "费用 bps");
            grid.Columns.Add("n", "净差 bps");
            grid.Columns.Add("v", "最小成交额");
            Controls.Add(grid);

            Button bs = new Button();
            bs.Text = "开始扫描";
            bs.Location = new Point(10, 490);
            bs.Size = new Size(110, 28);
            bs.FlatStyle = FlatStyle.Flat;
            bs.ForeColor = Color.Gainsboro;
            bs.BackColor = Color.FromArgb(45, 45, 55);
            bs.Click += delegate { running = true; Log("开始扫描"); };
            Controls.Add(bs);

            Button bt = new Button();
            bt.Text = "停止";
            bt.Location = new Point(128, 490);
            bt.Size = new Size(90, 28);
            bt.FlatStyle = FlatStyle.Flat;
            bt.ForeColor = Color.Gainsboro;
            bt.BackColor = Color.FromArgb(45, 45, 55);
            bt.Click += delegate { running = false; Log("已停止"); };
            Controls.Add(bt);

            log = new TextBox();
            log.Multiline = true;
            log.ScrollBars = ScrollBars.Vertical;
            log.Location = new Point(10, 526);
            log.Size = new Size(1170, 190);
            log.BackColor = Color.FromArgb(16, 16, 20);
            log.ForeColor = Color.Gainsboro;
            log.Font = new Font("Consolas", 9f);
            log.ReadOnly = true;
            Controls.Add(log);

            t = new System.Windows.Forms.Timer();
            t.Interval = cfg.ScanMs;
            t.Tick += delegate { Scan(); };
            t.Start();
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

        static string Coin(string sym)
        {
            string s = sym.Replace("-USDT-SWAP", "").Replace("_USDT", "").Replace("USDT", "");
            return s.Replace("-", "").Replace("_", "");
        }

        void Scan()
        {
            if (!running) return;
            try
            {
                Dictionary<string, Book> bk = new Dictionary<string, Book>();

                // 币安
                try
                {
                    object[] arr = J.A(J.S.DeserializeObject(Http.Get("https://fapi.binance.com/fapi/v1/ticker/bookTicker")));
                    Dictionary<string, double> vol = new Dictionary<string, double>();
                    try
                    {
                        object[] v2 = J.A(J.S.DeserializeObject(Http.Get("https://fapi.binance.com/fapi/v1/ticker/24hr")));
                        foreach (object o in v2)
                        {
                            Dictionary<string, object> d = J.D(o);
                            vol[J.S2(d["symbol"])] = J.N(d["quoteVolume"]);
                        }
                    }
                    catch { }
                    foreach (object o in arr)
                    {
                        Dictionary<string, object> d = J.D(o);
                        string sym = J.S2(d["symbol"]);
                        if (!sym.EndsWith("USDT")) continue;
                        double bid = J.N(d["bidPrice"]), ask = J.N(d["askPrice"]);
                        if (bid <= 0 || ask <= 0) continue;
                        Book b = new Book();
                        b.Coin = Coin(sym); b.Venue = "币安"; b.Symbol = sym;
                        b.Bid = bid; b.Ask = ask;
                        b.Vol = vol.ContainsKey(sym) ? vol[sym] : 0;
                        bk["币安|" + b.Coin] = b;
                    }
                }
                catch (Exception ex) { Log("币安失败：" + ex.Message); }

                // 欧易
                try
                {
                    Dictionary<string, object> o = J.D(J.S.DeserializeObject(Http.Get("https://www.okx.com/api/v5/market/tickers?instType=SWAP")));
                    foreach (object it in J.A(o["data"]))
                    {
                        Dictionary<string, object> d = J.D(it);
                        string id = J.S2(d["instId"]);
                        if (!id.EndsWith("-USDT-SWAP")) continue;
                        double bid = J.N(d["bidPx"]), ask = J.N(d["askPx"]);
                        if (bid <= 0 || ask <= 0) continue;
                        Book b = new Book();
                        b.Coin = Coin(id); b.Venue = "欧易"; b.Symbol = id;
                        b.Bid = bid; b.Ask = ask;
                        b.Vol = J.N(d["volCcy24h"]) * J.N(d["last"]);
                        bk["欧易|" + b.Coin] = b;
                    }
                }
                catch (Exception ex) { Log("欧易失败：" + ex.Message); }

                // 芝麻
                try
                {
                    object[] arr = J.A(J.S.DeserializeObject(Http.Get("https://api.gateio.ws/api/v4/futures/usdt/tickers")));
                    foreach (object it in arr)
                    {
                        Dictionary<string, object> d = J.D(it);
                        string sym = J.S2(d["contract"]);
                        if (!sym.EndsWith("_USDT")) continue;
                        double bid = J.N(d["highest_bid"]), ask = J.N(d["lowest_ask"]);
                        if (bid <= 0 || ask <= 0) continue;
                        Book b = new Book();
                        b.Coin = Coin(sym); b.Venue = "芝麻"; b.Symbol = sym;
                        b.Bid = bid; b.Ask = ask;
                        b.Vol = J.N(d["volume_24h_quote"]);
                        bk["芝麻|" + b.Coin] = b;
                    }
                }
                catch (Exception ex) { Log("芝麻失败：" + ex.Message); }

                books = bk;

                // 找机会
                List<Opp> opps = new List<Opp>();
                List<string> coins = new List<string>();
                foreach (Book b in bk.Values) if (!coins.Contains(b.Coin)) coins.Add(b.Coin);

                string[] venues = new string[] { "币安", "欧易", "芝麻" };
                foreach (string c in coins)
                {
                    List<Book> list = new List<Book>();
                    foreach (string v in venues)
                    {
                        Book b;
                        if (bk.TryGetValue(v + "|" + c, out b)) list.Add(b);
                    }
                    if (list.Count < 2) continue;

                    foreach (Book buy in list)
                    {
                        foreach (Book sell in list)
                        {
                            if (buy.Venue == sell.Venue) continue;
                            if (sell.Bid <= 0 || buy.Ask <= 0) continue;

                            double gross = (sell.Bid / buy.Ask - 1.0) * 10000.0;
                            double fee = Fee(buy.Venue) + Fee(sell.Venue) + cfg.SlippageBps;
                            double net = gross - fee;
                            if (net < cfg.MinNetBps) continue;
                            if (buy.Vol < cfg.MinVolUsdt || sell.Vol < cfg.MinVolUsdt) continue;

                            double sp1 = (buy.Ask - buy.Bid) / buy.Ask * 10000.0;
                            if (sp1 > cfg.MaxSpreadBps) continue;

                            Opp o = new Opp();
                            o.Coin = c; o.BuyVenue = buy.Venue; o.SellVenue = sell.Venue;
                            o.BuyAsk = buy.Ask; o.SellBid = sell.Bid;
                            o.GrossBps = gross; o.FeeBps = fee; o.NetBps = net;
                            o.BuyVol = buy.Vol; o.SellVol = sell.Vol;
                            opps.Add(o);
                        }
                    }
                }

                opps.Sort(delegate(Opp a, Opp b) { return b.NetBps.CompareTo(a.NetBps); });
                last = opps;
                Render(opps);
                stat.Text = string.Format("扫描 {0} 个币　|　找到 {1} 个可操作机会（净差≥{2} bps）", coins.Count, opps.Count, cfg.MinNetBps);
            }
            catch (Exception ex) { Log("扫描异常：" + ex.Message); }
        }

        double Fee(string venue)
        {
            if (venue == "币安") return cfg.FeeBinance;
            if (venue == "欧易") return cfg.FeeOkx;
            return cfg.FeeGate;
        }

        void Render(List<Opp> opps)
        {
            grid.Rows.Clear();
            int n = Math.Min(cfg.ShowTop, opps.Count);
            for (int i = 0; i < n; i++)
            {
                Opp o = opps[i];
                grid.Rows.Add(o.Coin, o.BuyVenue,
                    o.BuyAsk.ToString("0.########", CultureInfo.InvariantCulture),
                    o.SellVenue,
                    o.SellBid.ToString("0.########", CultureInfo.InvariantCulture),
                    o.GrossBps.ToString("0.0", CultureInfo.InvariantCulture),
                    o.FeeBps.ToString("0.0", CultureInfo.InvariantCulture),
                    o.NetBps.ToString("0.0", CultureInfo.InvariantCulture),
                    (Math.Min(o.BuyVol, o.SellVol) / 1000000).ToString("0.#", CultureInfo.InvariantCulture) + "M");
                grid.Rows[i].DefaultCellStyle.ForeColor = o.NetBps >= 10 ? Color.FromArgb(120, 220, 140) : Color.Gainsboro;
            }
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
            Application.Run(new Form1());
        }
    }
}
