using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace BTCWatcher
{
    public class Row
    {
        public string Name;
        public string Flag;
        public string Market;
        public double Price = double.NaN;
        public double Pct = double.NaN;
        public double Usd = double.NaN;
        public bool Ok;
        public string Err;
    }

    public class NewsItem
    {
        public string Text;
        public string Url;
    }

    public class TimeoutWebClient : WebClient
    {
        public int TimeoutMs = 8000;
        protected override WebRequest GetWebRequest(Uri address)
        {
            WebRequest r = base.GetWebRequest(address);
            if (r != null) r.Timeout = TimeoutMs;
            return r;
        }
    }

    public class Fetcher
    {
        static JavaScriptSerializer js = new JavaScriptSerializer();
        public static double KrwPerUsd = 0;
        public static double JpyPerUsd = 0;
        public static double UsdtUsd = 1.0;

        static string Get(string url)
        {
            using (TimeoutWebClient wc = new TimeoutWebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) BTCWatcher/4.0";
                wc.Encoding = System.Text.Encoding.UTF8;
                return wc.DownloadString(url);
            }
        }

        static Dictionary<string, object> D(object o) { return (Dictionary<string, object>)o; }
        static object[] A(object o) { return (object[])o; }

        static double N(object o)
        {
            if (o == null) return double.NaN;
            if (o is double) return (double)o;
            if (o is decimal) return (double)(decimal)o;
            if (o is int) return (int)o;
            if (o is long) return (long)o;
            double v;
            string s = Convert.ToString(o, CultureInfo.InvariantCulture);
            if (double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out v)) return v;
            return double.NaN;
        }

        static Row Wrap(string name, string flag, string market, Func<Row> f)
        {
            Row r;
            try
            {
                r = f();
                r.Name = name; r.Flag = flag; r.Market = market;
                r.Ok = !double.IsNaN(r.Price);
                if (!r.Ok) r.Err = "无数据";
            }
            catch (Exception ex)
            {
                r = new Row();
                r.Name = name; r.Flag = flag; r.Market = market;
                string m = ex.Message;
                if (m.Length > 34) m = m.Substring(0, 34);
                r.Err = m;
                r.Ok = false;
            }
            return r;
        }

        static Row Feed(string code)
        {
            switch (code)
            {
                case "binance":
                    {
                        Row r = new Row();
                        Dictionary<string, object> o = D(js.DeserializeObject(Get("https://api.binance.com/api/v3/ticker/24hr?symbol=BTCUSDT")));
                        r.Price = N(o["lastPrice"]); r.Pct = N(o["priceChangePercent"]);
                        return r;
                    }
                case "okx":
                    {
                        Row r = new Row();
                        Dictionary<string, object> o = D(js.DeserializeObject(Get("https://www.okx.com/api/v5/market/ticker?instId=BTC-USDT")));
                        Dictionary<string, object> t = D(A(o["data"])[0]);
                        r.Price = N(t["last"]);
                        double open = N(t["open24h"]);
                        if (open > 0) r.Pct = (r.Price / open - 1.0) * 100.0;
                        return r;
                    }
                case "gate":
                    {
                        Row r = new Row();
                        object[] arr = A(js.DeserializeObject(Get("https://api.gateio.ws/api/v4/spot/tickers?currency_pair=BTC_USDT")));
                        Dictionary<string, object> t = D(arr[0]);
                        r.Price = N(t["last"]); r.Pct = N(t["change_percentage"]);
                        return r;
                    }
                case "bybit":
                    {
                        Row r = new Row();
                        Dictionary<string, object> o = D(js.DeserializeObject(Get("https://api.bybit.com/v5/market/tickers?category=spot&symbol=BTCUSDT")));
                        Dictionary<string, object> t = D(A(D(o["result"])["list"])[0]);
                        r.Price = N(t["lastPrice"]); r.Pct = N(t["price24hPcnt"]) * 100.0;
                        return r;
                    }
                case "kucoin":
                    {
                        Row r = new Row();
                        Dictionary<string, object> o = D(js.DeserializeObject(Get("https://api.kucoin.com/api/v1/market/stats?symbol=BTC-USDT")));
                        Dictionary<string, object> t = D(o["data"]);
                        r.Price = N(t["last"]); r.Pct = N(t["changeRate"]) * 100.0;
                        return r;
                    }
                case "bitget":
                    {
                        Row r = new Row();
                        Dictionary<string, object> o = D(js.DeserializeObject(Get("https://api.bitget.com/api/v2/spot/market/tickers?symbol=BTCUSDT")));
                        Dictionary<string, object> t = D(A(o["data"])[0]);
                        r.Price = N(t["lastPr"]); r.Pct = N(t["change24h"]) * 100.0;
                        return r;
                    }
                case "coinbase":
                    {
                        Row r = new Row();
                        Dictionary<string, object> o = D(js.DeserializeObject(Get("https://api.exchange.coinbase.com/products/BTC-USD/stats")));
                        r.Price = N(o["last"]);
                        double open = N(o["open"]);
                        if (open > 0) r.Pct = (r.Price / open - 1.0) * 100.0;
                        return r;
                    }
                case "kraken":
                    {
                        Row r = new Row();
                        Dictionary<string, object> o = D(js.DeserializeObject(Get("https://api.kraken.com/0/public/Ticker?pair=XBTUSD")));
                        Dictionary<string, object> t = D(D(o["result"])["XXBTZUSD"]);
                        r.Price = N(A(t["c"])[0]);
                        r.Pct = Pct24("kraken", r.Price, delegate { return KrakenRef(); });
                        return r;
                    }
                case "cryptocom":
                    {
                        Row r = new Row();
                        Dictionary<string, object> o = D(js.DeserializeObject(Get("https://api.crypto.com/exchange/v1/public/get-tickers?instrument_name=BTC_USDT")));
                        object[] arr = A(D(o["result"])["data"]);
                        Dictionary<string, object> t = D(arr[0]);
                        r.Price = N(t["k"]);
                        return r;
                    }
                case "mexc":
                    {
                        Row r = new Row();
                        Dictionary<string, object> o = D(js.DeserializeObject(Get("https://api.mexc.com/api/v3/ticker/24hr?symbol=BTCUSDT")));
                        r.Price = N(o["lastPrice"]);
                        // MEXC 的 priceChangePercent 是小数（-0.1256 表示 -12.56%）
                        r.Pct = N(o["priceChangePercent"]) * 100.0;
                        return r;
                    }
                case "bitstamp":
                    {
                        Row r = new Row();
                        Dictionary<string, object> o = D(js.DeserializeObject(Get("https://www.bitstamp.net/api/v2/ticker/btcusd/")));
                        r.Price = N(o["last"]);
                        r.Pct = Pct24("bitstamp", r.Price, delegate { return BitstampRef(); });
                        return r;
                    }
                case "gemini":
                    {
                        Row r = new Row();
                        Dictionary<string, object> o = D(js.DeserializeObject(Get("https://api.gemini.com/v1/pubticker/btcusd")));
                        r.Price = N(o["last"]);
                        return r;
                    }
                case "htx":
                    {
                        Row r = new Row();
                        Dictionary<string, object> o = D(js.DeserializeObject(Get("https://api.huobi.pro/market/detail/merged?symbol=btcusdt")));
                        Dictionary<string, object> t = D(o["tick"]);
                        r.Price = N(t["close"]);
                        double open = N(t["open"]);
                        if (open > 0) r.Pct = (r.Price / open - 1.0) * 100.0;
                        return r;
                    }
                case "upbit":
                    {
                        Row r = new Row();
                        object[] arr = A(js.DeserializeObject(Get("https://api.upbit.com/v1/ticker?markets=KRW-BTC")));
                        Dictionary<string, object> t = D(arr[0]);
                        r.Price = N(t["trade_price"]); r.Pct = N(t["signed_change_rate"]) * 100.0;
                        return r;
                    }
                case "bithumb":
                    {
                        Row r = new Row();
                        Dictionary<string, object> o = D(js.DeserializeObject(Get("https://api.bithumb.com/public/ticker/BTC_KRW")));
                        Dictionary<string, object> t = D(o["data"]);
                        r.Price = N(t["closing_price"]); r.Pct = N(t["fluctate_rate_24H"]);
                        return r;
                    }
                case "bitflyer":
                    {
                        Row r = new Row();
                        Dictionary<string, object> o = D(js.DeserializeObject(Get("https://api.bitflyer.com/v1/getticker?product_code=BTC_JPY")));
                        r.Price = N(o["ltp"]);
                        return r;
                    }
                case "coincheck":
                    {
                        Row r = new Row();
                        Dictionary<string, object> o = D(js.DeserializeObject(Get("https://coincheck.com/api/ticker")));
                        r.Price = N(o["last"]);
                        return r;
                    }
            }
            throw new Exception("未知数据源");
        }

        static Dictionary<string, KeyValuePair<DateTime, double>> refCache = new Dictionary<string, KeyValuePair<DateTime, double>>();

        // 有些所只给"当日开盘价"，算出来的涨跌和"24 小时"不是一回事，这里用 K 线取真正的 24h 前价格（缓存 60 秒）
        static double Pct24(string key, double last, Func<double> fetchRef)
        {
            if (double.IsNaN(last) || last <= 0) return double.NaN;
            try
            {
                KeyValuePair<DateTime, double> kv;
                if (refCache.TryGetValue(key, out kv) && (DateTime.Now - kv.Key).TotalSeconds < 60 && kv.Value > 0)
                    return (last / kv.Value - 1.0) * 100.0;

                double refP = fetchRef();
                if (refP > 0)
                {
                    refCache[key] = new KeyValuePair<DateTime, double>(DateTime.Now, refP);
                    return (last / refP - 1.0) * 100.0;
                }
            }
            catch { }
            return double.NaN;
        }

        static double KrakenRef()
        {
            Dictionary<string, object> o = D(js.DeserializeObject(Get("https://api.kraken.com/0/public/OHLC?pair=XBTUSD&interval=60")));
            object[] rows = A(D(o["result"])["XXBTZUSD"]);
            if (rows.Length >= 25)
            {
                object[] row = A(rows[rows.Length - 25]);
                return N(row[4]);
            }
            return double.NaN;
        }

        static double BitstampRef()
        {
            Dictionary<string, object> o = D(js.DeserializeObject(Get("https://www.bitstamp.net/api/v2/ohlc/btcusd/?step=3600&limit=26")));
            object[] rows = A(D(o["data"])["ohlc"]);
            if (rows.Length > 0)
            {
                Dictionary<string, object> row = D(rows[0]);
                return N(row["close"]);
            }
            return double.NaN;
        }

        public static Dictionary<string, Row> FetchAll()
        {
            string[,] defs = new string[,] {
                {"binance","币安","GL","BTC/USDT"},
                {"okx","欧易","GL","BTC/USDT"},
                {"gate","芝麻","GL","BTC/USDT"},
                {"bybit","Bybit","AE","BTC/USDT"},
                {"kucoin","库币","GL","BTC/USDT"},
                {"bitget","Bitget","GL","BTC/USDT"},
                {"coinbase","Coinbase","US","BTC/USD"},
                {"kraken","Kraken","US","BTC/USD"},
                {"cryptocom","Crypto.com","MT","BTC/USDT"},
                {"mexc","MEXC","GL","BTC/USDT"},
                {"bitstamp","Bitstamp","LU","BTC/USD"},
                {"gemini","Gemini","US","BTC/USD"},
                {"htx","HTX","GL","BTC/USDT"},
                {"upbit","Upbit","KR","BTC/KRW"},
                {"bithumb","Bithumb","KR","BTC/KRW"},
                {"bitflyer","bitFlyer","JP","BTC/JPY"},
                {"coincheck","Coincheck","JP","BTC/JPY"}
            };

            int n = defs.GetLength(0);
            List<Task<Row>> tasks = new List<Task<Row>>();
            for (int i = 0; i < n; i++)
            {
                string code = defs[i, 0];
                string name = defs[i, 1];
                string flag = defs[i, 2];
                string market = defs[i, 3];
                tasks.Add(Task.Factory.StartNew<Row>(delegate
                {
                    return Wrap(name, flag, market, delegate { return Feed(code); });
                }));
            }

            Task fx = Task.Factory.StartNew(delegate
            {
                try
                {
                    Dictionary<string, object> o = D(js.DeserializeObject(Get("https://open.er-api.com/v6/latest/USD")));
                    Dictionary<string, object> rates = D(o["rates"]);
                    KrwPerUsd = N(rates["KRW"]);
                    JpyPerUsd = N(rates["JPY"]);
                }
                catch
                {
                    try
                    {
                        Dictionary<string, object> o2 = D(js.DeserializeObject(Get("https://api.frankfurter.app/latest?from=USD&to=KRW,JPY")));
                        Dictionary<string, object> rates2 = D(o2["rates"]);
                        KrwPerUsd = N(rates2["KRW"]);
                        JpyPerUsd = N(rates2["JPY"]);
                    }
                    catch { }
                }
            });

            try { Task.WaitAll(tasks.ToArray(), 12000); } catch { }
            try { fx.Wait(5000); } catch { }

            try
            {
                Dictionary<string, object> o = D(js.DeserializeObject(Get("https://api.kraken.com/0/public/Ticker?pair=USDTZUSD")));
                Dictionary<string, object> t = D(D(o["result"])["USDTZUSD"]);
                double p = N(A(t["c"])[0]);
                if (p > 0.5 && p < 1.5) UsdtUsd = p;
            }
            catch { }

            Dictionary<string, Row> map = new Dictionary<string, Row>();
            for (int i = 0; i < tasks.Count; i++)
            {
                if (tasks[i].Status == TaskStatus.RanToCompletion) map[tasks[i].Result.Name] = tasks[i].Result;
            }
            return map;
        }

        public static double UsdFactor(Row r)
        {
            if (r == null) return 1.0;
            if (r.Market.IndexOf("KRW") >= 0) return KrwPerUsd > 0 ? 1.0 / KrwPerUsd : double.NaN;
            if (r.Market.IndexOf("JPY") >= 0) return JpyPerUsd > 0 ? 1.0 / JpyPerUsd : double.NaN;
            if (r.Market.IndexOf("USDT") >= 0) return UsdtUsd;
            return 1.0;
        }

        public static void ToUsd(Row r)
        {
            if (r == null || double.IsNaN(r.Price)) return;
            double f = UsdFactor(r);
            if (double.IsNaN(f)) return;
            r.Usd = r.Price * f;
        }

        public static List<NewsItem> FetchNews()
        {
            List<NewsItem> items = new List<NewsItem>();
            AddRss(items, "https://news.google.com/rss/search?q=%E6%AF%94%E7%89%B9%E5%B8%81&hl=zh-CN&gl=CN&ceid=CN:zh-Hans", "", 10);
            AddRss(items, "https://news.google.com/rss/search?q=%E5%8A%A0%E5%AF%86%E8%B4%A7%E5%B8%81&hl=zh-CN&gl=CN&ceid=CN:zh-Hans", "", 6);

            List<NewsItem> result = new List<NewsItem>();
            HashSet<string> seen = new HashSet<string>();
            foreach (NewsItem it in items)
            {
                if (it == null || it.Text == null) continue;
                string t = it.Text.Trim();
                if (t.Length < 6) continue;
                if (!Regex.IsMatch(t, "[\\u4e00-\\u9fa5]")) continue;
                if (seen.Contains(t)) continue;
                seen.Add(t);
                result.Add(it);
                if (result.Count >= 12) break;
            }
            if (result.Count == 0)
            {
                NewsItem d = new NewsItem();
                d.Text = "【提示】中文新闻源暂不可达，检查网络 / 代理";
                d.Url = "";
                result.Add(d);
            }
            return result;
        }

        static void AddRss(List<NewsItem> items, string url, string tag, int max)
        {
            try
            {
                string xml = Get(url);
                MatchCollection ms = Regex.Matches(xml, "<item>(.*?)</item>", RegexOptions.Singleline);
                int n = 0;
                foreach (Match m in ms)
                {
                    string block = m.Groups[1].Value;
                    Match mt = Regex.Match(block, "<title>(.*?)</title>", RegexOptions.Singleline);
                    Match ml = Regex.Match(block, "<link>(.*?)</link>", RegexOptions.Singleline);
                    if (!mt.Success) continue;
                    string t = mt.Groups[1].Value;
                    t = Regex.Replace(t, "<!\\[CDATA\\[(.*?)\\]\\]>", "$1");
                    t = Regex.Replace(t, "<.*?>", "");
                    t = WebUtility.HtmlDecode(t).Trim();
                    if (t.Length == 0 || !Regex.IsMatch(t, "[\\u4e00-\\u9fa5]")) continue;
                    string link = ml.Success ? Regex.Replace(ml.Groups[1].Value, "<!\\[CDATA\\[(.*?)\\]\\]>", "$1") : "";
                    link = link.Trim();
                    if (link.Length == 0) continue;
                    NewsItem it = new NewsItem();
                    it.Text = tag + t;
                    it.Url = link;
                    items.Add(it);
                    n++;
                    if (n >= max) break;
                }
            }
            catch { }
        }
    }

    public class MainForm : Form
    {
        DataGridView grid;
        Label lblBottom;
        Label lblTitle;
        CheckBox chkUnify;
        Panel pnlNews;
        Label lblTag;
        Timer timer;
        Timer newsTimer;
        Timer scrollTimer;
        bool busy;
        bool newsBusy;
        bool paused;
        Dictionary<string, double> lastPrice = new Dictionary<string, double>();
        Dictionary<string, DateTime> lastChange = new Dictionary<string, DateTime>();
        Dictionary<string, List<KeyValuePair<DateTime, double>>> hist = new Dictionary<string, List<KeyValuePair<DateTime, double>>>();
        Dictionary<string, List<double>> retSeries = new Dictionary<string, List<double>>();
        Dictionary<string, double> lastUsd = new Dictionary<string, double>();
        List<double> marketRet = new List<double>();
        Dictionary<string, double> snapUsd = new Dictionary<string, double>();
        double snapMedian = double.NaN;
        Button btnLeader;
        Button btnPaper;
        LeaderForm leaderForm;
        PaperForm paperForm;
        List<LinkLabel> newsLabels = new List<LinkLabel>();

        static readonly string[,] Defs = new string[,] {
            {"币安","GL","BTC/USDT"},
            {"欧易","GL","BTC/USDT"},
            {"芝麻","GL","BTC/USDT"},
            {"Bybit","AE","BTC/USDT"},
            {"库币","GL","BTC/USDT"},
            {"Bitget","GL","BTC/USDT"},
            {"Coinbase","US","BTC/USD"},
            {"Kraken","US","BTC/USD"},
            {"Crypto.com","MT","BTC/USDT"},
            {"MEXC","GL","BTC/USDT"},
            {"Bitstamp","LU","BTC/USD"},
            {"Gemini","US","BTC/USD"},
            {"HTX","GL","BTC/USDT"},
            {"Upbit","KR","BTC/KRW"},
            {"Bithumb","KR","BTC/KRW"},
            {"bitFlyer","JP","BTC/JPY"},
            {"Coincheck","JP","BTC/JPY"}
        };

        public MainForm()
        {
            Text = "BTC 实时比价 · 17 家交易所（韩 / 日 / 全球）";
            Width = 1040;
            Height = 700;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9f);
            BackColor = Color.FromArgb(24, 24, 28);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;

            lblTitle = new Label();
            lblTitle.Text = "BTC 多所实时比价   （每 1 秒刷新 · 溢价以全球美元市场中位数为基准）";
            lblTitle.ForeColor = Color.WhiteSmoke;
            lblTitle.Font = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold);
            lblTitle.AutoSize = true;
            lblTitle.Location = new Point(12, 10);
            Controls.Add(lblTitle);

            chkUnify = new CheckBox();
            chkUnify.Text = "价格统一为 USDT";
            chkUnify.AutoSize = true;
            chkUnify.ForeColor = Color.Gainsboro;
            chkUnify.Location = new Point(830, 12);
            chkUnify.Checked = true;
            chkUnify.CheckedChanged += delegate { ApplyUnify(); };
            Controls.Add(chkUnify);

            btnLeader = new Button();
            btnLeader.Text = "领先榜";
            btnLeader.Size = new Size(72, 26);
            btnLeader.Location = new Point(652, 8);
            btnLeader.FlatStyle = FlatStyle.Flat;
            btnLeader.ForeColor = Color.Gainsboro;
            btnLeader.BackColor = Color.FromArgb(45, 45, 55);
            btnLeader.Click += delegate
            {
                if (leaderForm != null && !leaderForm.IsDisposed) { leaderForm.Activate(); return; }
                leaderForm = new LeaderForm(this);
                leaderForm.Show(this);
            };
            Controls.Add(btnLeader);

            btnPaper = new Button();
            btnPaper.Text = "实盘套利";
            btnPaper.Size = new Size(82, 26);
            btnPaper.Location = new Point(730, 8);
            btnPaper.FlatStyle = FlatStyle.Flat;
            btnPaper.ForeColor = Color.Gainsboro;
            btnPaper.BackColor = Color.FromArgb(45, 45, 55);
            btnPaper.Click += delegate
            {
                try
                {
                    string exe = Path.GetFullPath(Path.Combine(Application.StartupPath, @"..\btc-live\BTCLive.exe"));
                    if (!File.Exists(exe))
                    {
                        MessageBox.Show("找不到实盘程序：" + exe);
                        return;
                    }
                    Process.Start(exe);
                }
                catch (Exception ex) { MessageBox.Show("启动失败：" + ex.Message); }
            };
            Controls.Add(btnPaper);

            int n = Defs.GetLength(0);
            grid = new DataGridView();
            grid.Location = new Point(12, 40);
            grid.Size = new Size(996, 450);
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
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
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(55, 55, 70);
            grid.DefaultCellStyle.SelectionForeColor = Color.White;
            grid.RowTemplate.Height = 23;
            grid.ScrollBars = ScrollBars.Vertical;

            grid.Columns.Add("f", "国旗");
            grid.Columns.Add("n", "交易所");
            grid.Columns.Add("m", "原币对");
            grid.Columns.Add("p", "最新价 (原币)");
            grid.Columns.Add("d", "1s / 3s / 6s (USDT)");
            grid.Columns.Add("u", "折合 USDT");
            grid.Columns.Add("pr", "溢价");
            grid.Columns.Add("c", "24h 涨跌");
            grid.Columns.Add("s", "状态");

            foreach (DataGridViewColumn c in grid.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            grid.Columns[0].AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            grid.Columns[0].Width = 40;
            grid.Columns[1].FillWeight = 62;
            grid.Columns[2].FillWeight = 58;
            grid.Columns[3].FillWeight = 92;
            grid.Columns[4].FillWeight = 110;
            grid.Columns[5].FillWeight = 78;
            grid.Columns[6].FillWeight = 62;
            grid.Columns[7].FillWeight = 68;
            grid.Columns[8].FillWeight = 80;

            grid.CellPainting += delegate(object s, DataGridViewCellPaintingEventArgs e)
            {
                if (e.RowIndex < 0 || e.ColumnIndex != 0) return;
                e.PaintBackground(e.CellBounds, true);
                Rectangle r = new Rectangle(e.CellBounds.X + 8, e.CellBounds.Y + (e.CellBounds.Height - 14) / 2, 22, 14);
                DrawFlag(e.Graphics, r, Convert.ToString(e.Value));
                e.Handled = true;
            };
            Controls.Add(grid);

            for (int i = 0; i < n; i++) grid.Rows.Add(Defs[i, 1], Defs[i, 0], Defs[i, 2], "...", "", "", "", "", "等待");

            lblBottom = new Label();
            lblBottom.ForeColor = Color.Silver;
            lblBottom.AutoSize = false;
            lblBottom.Location = new Point(12, 496);
            lblBottom.Size = new Size(996, 22);
            lblBottom.Text = "正在拉取数据...";
            Controls.Add(lblBottom);

            pnlNews = new Panel();
            pnlNews.Location = new Point(12, 522);
            pnlNews.Size = new Size(996, 44);
            pnlNews.BackColor = Color.FromArgb(16, 16, 20);
            pnlNews.BorderStyle = BorderStyle.FixedSingle;
            pnlNews.MouseLeave += delegate { paused = false; };
            Controls.Add(pnlNews);

            lblTag = new Label();
            lblTag.Text = "快讯";
            lblTag.AutoSize = false;
            lblTag.Size = new Size(46, 42);
            lblTag.TextAlign = ContentAlignment.MiddleCenter;
            lblTag.BackColor = Color.FromArgb(45, 45, 55);
            lblTag.ForeColor = Color.Orange;
            lblTag.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            lblTag.Location = new Point(0, 0);
            pnlNews.Controls.Add(lblTag);

            Label hint = new Label();
            hint.Text = "鼠标移入暂停 · 单击打开原文　|　⚡ 表示 6 秒内短线异动";
            hint.AutoSize = false;
            hint.Size = new Size(996, 18);
            hint.Location = new Point(12, 570);
            hint.ForeColor = Color.FromArgb(110, 110, 120);
            Controls.Add(hint);

            timer = new Timer();
            timer.Interval = 1000;
            timer.Tick += delegate { Refresh_(); };
            timer.Start();

            newsTimer = new Timer();
            newsTimer.Interval = 300000;
            newsTimer.Tick += delegate { RefreshNews(); };
            newsTimer.Start();

            scrollTimer = new Timer();
            scrollTimer.Interval = 40;
            scrollTimer.Tick += delegate { ScrollNews(); };
            scrollTimer.Start();

            ApplyUnify();
            Refresh_();
            RefreshNews();

            this.FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                Program.LogText("FormClosing reason=" + e.CloseReason + " cancel=" + e.Cancel);
            };
        }

        static void DrawFlag(Graphics g, Rectangle r, string code)
        {
            if (code == null) code = "";
            using (SolidBrush white = new SolidBrush(Color.White)) g.FillRectangle(white, r);

            if (code == "JP")
            {
                using (SolidBrush red = new SolidBrush(Color.FromArgb(188, 0, 45)))
                    g.FillEllipse(red, r.X + r.Width / 2 - 4, r.Y + r.Height / 2 - 4, 8, 8);
            }
            else if (code == "KR")
            {
                using (SolidBrush red = new SolidBrush(Color.FromArgb(205, 46, 58)))
                    g.FillPie(red, r.X + 4, r.Y + 1, 12, 12, 180, 180);
                using (SolidBrush blue = new SolidBrush(Color.FromArgb(0, 71, 160)))
                    g.FillPie(blue, r.X + 4, r.Y + 1, 12, 12, 0, 180);
            }
            else if (code == "US")
            {
                using (SolidBrush red = new SolidBrush(Color.FromArgb(178, 34, 52)))
                {
                    for (int i = 0; i < 7; i++) g.FillRectangle(red, r.X, r.Y + i * 2, r.Width, 1);
                }
                using (SolidBrush blue = new SolidBrush(Color.FromArgb(60, 59, 110)))
                    g.FillRectangle(blue, r.X, r.Y, r.Width / 2, r.Height / 2);
            }
            else if (code == "AE")
            {
                using (SolidBrush red = new SolidBrush(Color.FromArgb(255, 0, 0)))
                    g.FillRectangle(red, r.X, r.Y, 6, r.Height);
                using (SolidBrush green = new SolidBrush(Color.FromArgb(0, 115, 47)))
                    g.FillRectangle(green, r.X + 6, r.Y, r.Width - 6, r.Height / 3);
                using (SolidBrush black = new SolidBrush(Color.Black))
                    g.FillRectangle(black, r.X + 6, r.Y + 2 * r.Height / 3, r.Width - 6, r.Height / 3);
            }
            else if (code == "MT")
            {
                using (SolidBrush white2 = new SolidBrush(Color.White)) g.FillRectangle(white2, r);
                using (SolidBrush red = new SolidBrush(Color.FromArgb(207, 20, 43)))
                    g.FillRectangle(red, r.X, r.Y, r.Width / 3, r.Height);
            }
            else if (code == "LU")
            {
                using (SolidBrush red = new SolidBrush(Color.FromArgb(237, 41, 57)))
                {
                    g.FillRectangle(red, r.X, r.Y, r.Width, r.Height / 2);
                    g.FillRectangle(red, r.X, r.Y + r.Height / 2, r.Width, r.Height / 2);
                }
                using (SolidBrush white2 = new SolidBrush(Color.White))
                    g.FillRectangle(white2, r.X, r.Y + r.Height / 2 - 3, r.Width, 6);
            }
            else
            {
                using (SolidBrush bg = new SolidBrush(Color.FromArgb(28, 36, 48))) g.FillRectangle(bg, r);
                using (Pen p = new Pen(Color.FromArgb(90, 160, 220)))
                {
                    g.DrawEllipse(p, r.X + 3, r.Y + 2, r.Width - 8, r.Height - 4);
                    g.DrawLine(p, r.X + 3, r.Y + r.Height / 2, r.X + r.Width - 5, r.Y + r.Height / 2);
                    g.DrawEllipse(p, r.X + 7, r.Y + 2, 8, r.Height - 4);
                }
            }

            using (Pen border = new Pen(Color.FromArgb(80, 80, 90))) g.DrawRectangle(border, r);
        }

        static void OpenUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return;
            url = WebUtility.HtmlDecode(url).Trim();
            if (url.Length == 0) return;
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = url;
            psi.UseShellExecute = true;
            Process.Start(psi);
        }

        void ApplyUnify()
        {
            bool on = chkUnify.Checked;
            grid.Columns[3].HeaderText = on ? "最新价 (USDT)" : "最新价 (原币)";
            grid.Columns[5].Visible = !on;
        }

        void RefreshNews()
        {
            if (newsBusy) return;
            newsBusy = true;
            Task.Factory.StartNew(delegate
            {
                List<NewsItem> items = Fetcher.FetchNews();
                try { BeginInvoke(new Action(delegate { BuildNews(items); })); }
                catch { }
            });
        }

        void BuildNews(List<NewsItem> items)
        {
            try
            {
                foreach (LinkLabel old in newsLabels) { pnlNews.Controls.Remove(old); old.Dispose(); }
                newsLabels.Clear();

                int x = 52;
                foreach (NewsItem it in items)
                {
                    LinkLabel l = new LinkLabel();
                    l.AutoSize = true;
                    l.Text = it.Text + "　　·　　";
                    l.LinkColor = Color.Gainsboro;
                    l.ActiveLinkColor = Color.Orange;
                    l.VisitedLinkColor = Color.Gainsboro;
                    l.LinkBehavior = LinkBehavior.HoverUnderline;
                    l.BackColor = Color.Transparent;
                    l.Font = new Font("Microsoft YaHei UI", 9f);
                    l.Tag = it.Url;
                    l.TabStop = false;
                    l.Location = new Point(x, 11);
                    l.LinkClicked += delegate(object s, LinkLabelLinkClickedEventArgs e)
                    {
                        LinkLabel ll = (LinkLabel)s;
                        try { ll.LinkVisited = true; OpenUrl(Convert.ToString(ll.Tag)); }
                        catch { }
                        try
                        {
                            BeginInvoke(new Action(delegate { try { Activate(); BringToFront(); } catch { } }));
                        }
                        catch { }
                    };
                    l.MouseEnter += delegate { paused = true; };
                    pnlNews.Controls.Add(l);
                    newsLabels.Add(l);
                    x += l.Width;
                }
                paused = false;
            }
            finally { newsBusy = false; }
        }

        void ScrollNews()
        {
            if (paused || newsLabels.Count == 0) return;
            for (int i = 0; i < newsLabels.Count; i++) newsLabels[i].Left -= 2;

            LinkLabel first = newsLabels[0];
            if (first.Right < 46)
            {
                LinkLabel last = newsLabels[newsLabels.Count - 1];
                first.Left = last.Right + 40;
                newsLabels.RemoveAt(0);
                newsLabels.Add(first);
            }
        }

        void Refresh_()
        {
            if (busy) return;
            busy = true;
            Task.Factory.StartNew(delegate
            {
                Dictionary<string, Row> map = Fetcher.FetchAll();
                try { BeginInvoke(new Action(delegate { Apply(map); })); }
                catch { }
            });
        }

        void Apply(Dictionary<string, Row> map)
        {
            try
            {
                // 先把所有价格折成 USD/USDT
                foreach (KeyValuePair<string, Row> kv in map)
                {
                    if (kv.Value != null) Fetcher.ToUsd(kv.Value);
                }

                // 基准：只看美元/稳定币市场，取中位数（排除韩日溢价污染）
                List<double> basePrices = new List<double>();
                foreach (KeyValuePair<string, Row> kv in map)
                {
                    Row rr = kv.Value;
                    if (rr == null || !rr.Ok || double.IsNaN(rr.Usd)) continue;
                    if (rr.Market.IndexOf("KRW") >= 0 || rr.Market.IndexOf("JPY") >= 0) continue;
                    basePrices.Add(rr.Usd);
                }
                basePrices.Sort();
                double median = basePrices.Count > 0 ? basePrices[basePrices.Count / 2] : double.NaN;

                double min = double.MaxValue, max = double.MinValue;
                string minName = "", maxName = "";
                double bestPrem = double.MinValue;
                string bestPremName = "";
                int okCount = 0;
                int maxIdx = -1;
                Dictionary<string, double> tickRet = new Dictionary<string, double>();

                for (int i = 0; i < Defs.GetLength(0); i++)
                {
                    string name = Defs[i, 0];
                    string flag = Defs[i, 1];
                    DataGridViewRow gr = grid.Rows[i];
                    gr.Cells[0].Value = flag;

                    Row r;
                    if (!map.TryGetValue(name, out r) || r == null)
                    {
                        gr.Cells[3].Value = "—"; gr.Cells[4].Value = "—";
                        gr.Cells[5].Value = "—"; gr.Cells[6].Value = "—";
                        gr.Cells[7].Value = "—"; gr.Cells[8].Value = "无数据";
                        continue;
                    }

                    gr.Cells[2].Value = r.Market;

                    if (!r.Ok || double.IsNaN(r.Price))
                    {
                        gr.Cells[3].Value = "—"; gr.Cells[4].Value = "—";
                        gr.Cells[5].Value = "—"; gr.Cells[6].Value = "—";
                        gr.Cells[7].Value = "—";
                        gr.Cells[8].Value = r.Err == null ? "请求失败" : r.Err;
                        gr.Cells[3].Style.ForeColor = Color.Gray;
                        gr.Cells[4].Style.ForeColor = Color.Gray;
                        gr.Cells[6].Style.ForeColor = Color.Gray;
                        gr.Cells[7].Style.ForeColor = Color.Gray;
                        gr.Cells[8].Style.ForeColor = Color.Gray;
                        continue;
                    }

                    okCount++;

                    // ---- 与上一次比 ----
                    double delta = double.NaN;
                    double prev;
                    if (lastPrice.TryGetValue(name, out prev) && !double.IsNaN(prev))
                    {
                        double f = Fetcher.UsdFactor(r);
                        if (!double.IsNaN(f)) delta = (r.Price - prev) * f;
                    }

                    // ---- 记录变化时间与最近 10 秒轨迹 ----
                    bool changed = !lastPrice.ContainsKey(name) || Math.Abs(r.Price - lastPrice[name]) > 1e-9;
                    if (changed) lastChange[name] = DateTime.Now;
                    lastPrice[name] = r.Price;

                    // 1 秒收益率（USD 口径），用于领先榜
                    double pu;
                    if (!double.IsNaN(delta) && lastUsd.TryGetValue(name, out pu) && pu > 0 && !double.IsNaN(r.Usd) && r.Usd > 0)
                        tickRet[name] = (r.Usd - pu) / pu;
                    if (!double.IsNaN(r.Usd)) lastUsd[name] = r.Usd;

                    List<KeyValuePair<DateTime, double>> h;
                    if (!hist.TryGetValue(name, out h)) { h = new List<KeyValuePair<DateTime, double>>(); hist[name] = h; }
                    h.Add(new KeyValuePair<DateTime, double>(DateTime.Now, r.Usd));
                    DateTime cutoff = DateTime.Now.AddSeconds(-10);
                    while (h.Count > 0 && h[0].Key < cutoff) h.RemoveAt(0);

                    // ---- 6 秒内异动 ----
                    double spike = 0; double spikeSec = 0;
                    if (!double.IsNaN(r.Usd) && h.Count > 1)
                    {
                        for (int k = 0; k < h.Count - 1; k++)
                        {
                            double age = (DateTime.Now - h[k].Key).TotalSeconds;
                            if (age <= 6.0)
                            {
                                spike = r.Usd - h[k].Value;
                                spikeSec = age;
                                break;
                            }
                        }
                    }

                    // ---- 显示价格 ----
                    bool unify = chkUnify.Checked;
                    if (unify && !double.IsNaN(r.Usd))
                        gr.Cells[3].Value = r.Usd.ToString("N2", CultureInfo.InvariantCulture);
                    else
                        gr.Cells[3].Value = r.Price.ToString("N2", CultureInfo.InvariantCulture);

                    Color priceColor = Color.WhiteSmoke;
                    if (!double.IsNaN(delta))
                    {
                        if (delta > 0) priceColor = Color.FromArgb(80, 220, 120);
                        else if (delta < 0) priceColor = Color.FromArgb(240, 100, 100);
                    }
                    gr.Cells[3].Style.ForeColor = priceColor;

                    // ---- 多窗口短线走势：1 秒 / 3 秒 / 6 秒 ----
                    double d3 = double.NaN, d6 = double.NaN;
                    if (!double.IsNaN(r.Usd))
                    {
                        for (int k = 0; k < h.Count - 1; k++)
                        {
                            double age = (DateTime.Now - h[k].Key).TotalSeconds;
                            if (double.IsNaN(d3) && age >= 2.5 && age <= 4.5) d3 = r.Usd - h[k].Value;
                            if (double.IsNaN(d6) && age >= 5.0 && age <= 7.5) d6 = r.Usd - h[k].Value;
                        }
                    }

                    if (double.IsNaN(delta))
                    {
                        gr.Cells[4].Value = "—";
                        gr.Cells[4].Style.ForeColor = Color.Gray;
                        gr.Cells[4].Style.BackColor = Color.FromArgb(32, 32, 38);
                    }
                    else
                    {
                        string t1 = delta >= 0 ? "+" : "-";
                        string t3 = double.IsNaN(d3) ? "—" : (d3 >= 0 ? "+" : "-") + Math.Abs(d3).ToString("N0", CultureInfo.InvariantCulture);
                        string t6 = double.IsNaN(d6) ? "—" : (d6 >= 0 ? "+" : "-") + Math.Abs(d6).ToString("N0", CultureInfo.InvariantCulture);
                        string txt = t1 + Math.Abs(delta).ToString("N0", CultureInfo.InvariantCulture) + " / " + t3 + " / " + t6;

                        double th = Math.Max(12.0, (!double.IsNaN(r.Usd) ? r.Usd : 44000) * 0.0006);
                        bool isSpike = Math.Abs(spike) >= th && spikeSec >= 2.0;
                        if (isSpike)
                        {
                            txt += " ⚡";
                            gr.Cells[4].Style.BackColor = spike > 0 ? Color.FromArgb(24, 60, 34) : Color.FromArgb(66, 24, 24);
                            gr.Cells[4].Style.SelectionBackColor = gr.Cells[4].Style.BackColor;
                        }
                        else
                        {
                            gr.Cells[4].Style.BackColor = Color.FromArgb(32, 32, 38);
                        }

                        gr.Cells[4].Value = txt;
                        gr.Cells[4].Style.ForeColor = delta > 0 ? Color.FromArgb(80, 220, 120)
                                                  : (delta < 0 ? Color.FromArgb(240, 100, 100) : Color.Gainsboro);
                    }

                    // ---- 折合 USDT ----
                    gr.Cells[5].Value = double.IsNaN(r.Usd) ? "—" : r.Usd.ToString("N2", CultureInfo.InvariantCulture);

                    // ---- 溢价 ----
                    if (!double.IsNaN(median) && median > 0 && !double.IsNaN(r.Usd))
                    {
                        double prem = (r.Usd / median - 1.0) * 100.0;
                        gr.Cells[6].Value = (prem >= 0 ? "+" : "-") + Math.Abs(prem).ToString("0.00", CultureInfo.InvariantCulture) + "%";
                        gr.Cells[6].Style.ForeColor = prem > 0.05 ? Color.Orange : (prem < -0.05 ? Color.FromArgb(120, 180, 240) : Color.Gainsboro);
                        if (prem > bestPrem) { bestPrem = prem; bestPremName = name; maxIdx = i; }
                    }
                    else
                    {
                        gr.Cells[6].Value = "—";
                        gr.Cells[6].Style.ForeColor = Color.Gray;
                    }

                    // ---- 24h ----
                    if (double.IsNaN(r.Pct))
                    {
                        gr.Cells[7].Value = "—";
                        gr.Cells[7].Style.ForeColor = Color.Gray;
                    }
                    else
                    {
                        string ps = r.Pct >= 0 ? "+" : "-";
                        gr.Cells[7].Value = ps + Math.Abs(r.Pct).ToString("0.00", CultureInfo.InvariantCulture) + "%";
                        gr.Cells[7].Style.ForeColor = r.Pct >= 0 ? Color.FromArgb(80, 220, 120) : Color.FromArgb(240, 100, 100);
                    }

                    // ---- 状态：按数据本身变没变 ----
                    DateTime lc;
                    if (!lastChange.TryGetValue(name, out lc)) lc = DateTime.Now;
                    double age2 = (DateTime.Now - lc).TotalSeconds;
                    if (age2 < 1.8)
                    {
                        gr.Cells[8].Value = "● 更新";
                        gr.Cells[8].Style.ForeColor = Color.FromArgb(80, 220, 120);
                    }
                    else if (age2 < 30)
                    {
                        gr.Cells[8].Value = ((int)age2) + "s 未变";
                        gr.Cells[8].Style.ForeColor = Color.Silver;
                    }
                    else if (age2 < 120)
                    {
                        gr.Cells[8].Value = ((int)age2) + "s 停滞";
                        gr.Cells[8].Style.ForeColor = Color.Orange;
                    }
                    else
                    {
                        gr.Cells[8].Value = ((int)(age2 / 60)) + "m 无变化";
                        gr.Cells[8].Style.ForeColor = Color.FromArgb(200, 120, 120);
                    }

                    if (!double.IsNaN(r.Usd))
                    {
                        if (r.Usd < min) { min = r.Usd; minName = name; }
                        if (r.Usd > max) { max = r.Usd; maxName = name; }
                    }
                }

                // 记录每秒收益率序列，供领先榜做滞后相关
                for (int i = 0; i < Defs.GetLength(0); i++)
                {
                    string nm = Defs[i, 0];
                    List<double> s;
                    if (!retSeries.TryGetValue(nm, out s)) { s = new List<double>(); retSeries[nm] = s; }
                    double v;
                    s.Add(tickRet.TryGetValue(nm, out v) ? v : double.NaN);
                    if (s.Count > 240) s.RemoveAt(0);
                }
                List<double> mv = new List<double>(tickRet.Values);
                mv.Sort();
                marketRet.Add(mv.Count > 0 ? mv[mv.Count / 2] : double.NaN);
                if (marketRet.Count > 240) marketRet.RemoveAt(0);

                snapUsd.Clear();
                for (int i = 0; i < Defs.GetLength(0); i++)
                {
                    Row rr;
                    if (map.TryGetValue(Defs[i, 0], out rr) && rr != null && rr.Ok && !double.IsNaN(rr.Usd))
                        snapUsd[Defs[i, 0]] = rr.Usd;
                }
                snapMedian = median;

                // 溢价最高的行加粗提示
                if (maxIdx >= 0)
                {
                    grid.Rows[maxIdx].Cells[6].Style.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
                }

                if (okCount == 0)
                {
                    lblBottom.Text = "全部请求失败 —— 检查代理 / 网络";
                    lblBottom.ForeColor = Color.OrangeRed;
                }
                else if (min < double.MaxValue && max > double.MinValue)
                {
                    double spread = max - min;
                    double pct = min > 0 ? spread / min * 100.0 : 0;
                    lblBottom.Text = string.Format(CultureInfo.InvariantCulture,
                        "最低 {0} {1:N0}　最高 {2} {3:N0}　价差 {4:N0} USDT ({5:N2}%)　|　溢价最高 {6} {7:+0.00;-0.00}%　|　USDT {8:F4}　KRW {9:N2}　JPY {10:N2}　{11:HH:mm:ss}",
                        minName, min, maxName, max, spread, pct,
                        bestPremName, bestPrem,
                        Fetcher.UsdtUsd, Fetcher.KrwPerUsd, Fetcher.JpyPerUsd, DateTime.Now);
                    lblBottom.ForeColor = Color.Silver;
                }
            }
            catch (Exception ex)
            {
                lblBottom.Text = "更新出错：" + ex.Message;
            }
            finally
            {
                busy = false;
            }
        }

        public void GetSnapshot(out Dictionary<string, double> s, out double med)
        {
            s = new Dictionary<string, double>(snapUsd);
            med = snapMedian;
        }

        public List<LeaderRow> GetBoard()
        {
            List<LeaderRow> list = new List<LeaderRow>();
            for (int i = 0; i < Defs.GetLength(0); i++)
            {
                string nm = Defs[i, 0];
                List<double> s;
                if (!retSeries.TryGetValue(nm, out s) || s.Count < 8) continue;

                List<double> xs = new List<double>();
                List<double> ys = new List<double>();
                int n = Math.Min(s.Count - 1, marketRet.Count - 1);
                for (int k = 0; k < n; k++)
                {
                    double a = s[k];
                    double b = marketRet[k + 1];
                    if (double.IsNaN(a) || double.IsNaN(b)) continue;
                    xs.Add(a); ys.Add(b);
                }
                if (xs.Count < 8) continue;

                double mx = 0, my = 0;
                for (int k = 0; k < xs.Count; k++) { mx += xs[k]; my += ys[k]; }
                mx /= xs.Count; my /= ys.Count;

                double num = 0, dx = 0, dy = 0;
                for (int k = 0; k < xs.Count; k++)
                {
                    double ux = xs[k] - mx, uy = ys[k] - my;
                    num += ux * uy; dx += ux * ux; dy += uy * uy;
                }
                double corr = (dx > 0 && dy > 0) ? num / Math.Sqrt(dx * dy) : 0;

                int hit = 0, tot = 0;
                for (int k = 0; k < xs.Count; k++)
                {
                    if (Math.Abs(xs[k]) < 1e-9 || Math.Abs(ys[k]) < 1e-9) continue;
                    tot++;
                    if (Math.Sign(xs[k]) == Math.Sign(ys[k])) hit++;
                }

                LeaderRow r = new LeaderRow();
                r.Name = nm;
                r.Corr = corr;
                r.Hit = tot > 0 ? (double)hit / tot * 100.0 : 0;
                r.N = xs.Count;
                list.Add(r);
            }
            list.Sort(delegate(LeaderRow a, LeaderRow b) { return b.Corr.CompareTo(a.Corr); });
            return list;
        }
    }

    public class LeaderRow
    {
        public string Name;
        public double Corr;
        public double Hit;
        public int N;
    }

    public class LeaderForm : Form
    {
        DataGridView g;
        Timer t;
        MainForm owner;

        public LeaderForm(MainForm o)
        {
            owner = o;
            Text = "领先榜 · 谁最先动";
            Width = 470;
            Height = 350;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(o.Location.X + o.Width + 8, o.Location.Y);
            BackColor = Color.FromArgb(24, 24, 28);
            Font = new Font("Microsoft YaHei UI", 9f);

            Label lbl = new Label();
            lbl.Text = "领先分 = 本所 1 秒收益率 与 市场 1 秒后收益率 的相关系数（近 4 分钟）";
            lbl.ForeColor = Color.Silver;
            lbl.AutoSize = false;
            lbl.Size = new Size(440, 36);
            lbl.Location = new Point(8, 6);
            Controls.Add(lbl);

            g = new DataGridView();
            g.Location = new Point(8, 44);
            g.Size = new Size(438, 250);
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
            g.Columns.Add("r", "#");
            g.Columns.Add("n", "交易所");
            g.Columns.Add("c", "领先分");
            g.Columns.Add("h", "同向率");
            g.Columns.Add("s", "样本");
            foreach (DataGridViewColumn c in g.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            g.Columns[0].FillWeight = 30;
            g.Columns[1].FillWeight = 90;
            g.Columns[2].FillWeight = 70;
            g.Columns[3].FillWeight = 70;
            g.Columns[4].FillWeight = 50;
            Controls.Add(g);

            t = new Timer();
            t.Interval = 1000;
            t.Tick += delegate { RefreshBoard(); };
            t.Start();
            RefreshBoard();
        }

        void RefreshBoard()
        {
            try
            {
                List<LeaderRow> list = owner.GetBoard();
                g.Rows.Clear();
                for (int i = 0; i < list.Count && i < 8; i++)
                {
                    LeaderRow r = list[i];
                    g.Rows.Add((i + 1).ToString(),
                        r.Name,
                        r.Corr.ToString("+0.000;-0.000", CultureInfo.InvariantCulture),
                        r.Hit.ToString("0.0", CultureInfo.InvariantCulture) + "%",
                        r.N.ToString());
                }
                if (g.Rows.Count > 0)
                {
                    g.Rows[0].DefaultCellStyle.ForeColor = Color.Orange;
                    g.Rows[0].DefaultCellStyle.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
                }
            }
            catch { }
        }
    }

    public class PaperForm : Form
    {
        MainForm owner;
        Timer t;
        Label lblDev, lblPos, lblStats;
        DataGridView g;

        // ==== 策略参数（改这里就能调）====
        const double TriggerBps = 15.0;   // 偏离阈值（基点）
        const int PersistSec = 2;          // 持续秒数
        const double ExitBps = 3.0;        // 收敛到多少基点止盈
        const double StopLossPct = -0.30;  // 硬止损 %
        const int TimeStopSec = 30;        // 超时平仓（秒）
        const double FeePct = 0.12;        // 双边成本 %
        const double Notional = 1000.0;    // 每笔名义本金 USDT

        bool inPos;
        int dir;
        double entryPrice;
        DateTime entryTime;
        double entryDev;
        int devCount;

        double equity = 1000.0;
        int wins, losses;
        List<string[]> tradeRows = new List<string[]>();

        public PaperForm(MainForm o)
        {
            owner = o;
            Text = "模拟套利 · 纸面交易（不下真单）";
            Width = 660;
            Height = 500;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(o.Location.X + 40, o.Location.Y + 60);
            BackColor = Color.FromArgb(24, 24, 28);
            Font = new Font("Microsoft YaHei UI", 9f);

            Label head = new Label();
            head.Text = "标的：芝麻(Gate) BTC/USDT\n信号：相对 17 所中位数偏离 ≥ 15bps 持续 2 秒　|　止盈 3bps　超时 30s　止损 -0.3%　成本 0.12%";
            head.ForeColor = Color.Silver;
            head.AutoSize = false;
            head.Size = new Size(620, 40);
            head.Location = new Point(10, 8);
            Controls.Add(head);

            lblDev = new Label();
            lblDev.AutoSize = false;
            lblDev.Size = new Size(620, 20);
            lblDev.Location = new Point(10, 52);
            lblDev.ForeColor = Color.Gainsboro;
            lblDev.Text = "偏离：—";
            Controls.Add(lblDev);

            lblPos = new Label();
            lblPos.AutoSize = false;
            lblPos.Size = new Size(620, 20);
            lblPos.Location = new Point(10, 74);
            lblPos.ForeColor = Color.Gainsboro;
            lblPos.Text = "持仓：无";
            Controls.Add(lblPos);

            lblStats = new Label();
            lblStats.AutoSize = false;
            lblStats.Size = new Size(620, 20);
            lblStats.Location = new Point(10, 96);
            lblStats.ForeColor = Color.Gainsboro;
            lblStats.Text = "权益：1000.00 USDT";
            Controls.Add(lblStats);

            g = new DataGridView();
            g.Location = new Point(10, 124);
            g.Size = new Size(624, 330);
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
            g.Columns.Add("t", "时间");
            g.Columns.Add("d", "方向");
            g.Columns.Add("e", "入场偏离");
            g.Columns.Add("p", "毛利%");
            g.Columns.Add("n", "净利%");
            g.Columns.Add("r", "原因");
            foreach (DataGridViewColumn c in g.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            Controls.Add(g);

            t = new Timer();
            t.Interval = 1000;
            t.Tick += delegate { TickOnce(); };
            t.Start();
            TickOnce();
        }

        void TickOnce()
        {
            try
            {
                Dictionary<string, double> s;
                double med;
                owner.GetSnapshot(out s, out med);
                double gate;
                if (med <= 0 || !s.TryGetValue("芝麻", out gate) || gate <= 0)
                {
                    lblDev.Text = "偏离：等待数据…";
                    return;
                }

                double dev = (gate / med - 1.0) * 10000.0;
                lblDev.Text = string.Format(CultureInfo.InvariantCulture,
                    "偏离：{0:+0.0;-0.0} bps　{1}　（持续 {2} 秒 / 需要 {3} 秒）",
                    dev, dev < 0 ? "Gate 偏低 → 偏多" : "Gate 偏高 → 偏空", devCount, PersistSec);
                lblDev.ForeColor = Math.Abs(dev) >= TriggerBps ? Color.Orange : Color.Gainsboro;

                if (!inPos)
                {
                    if (Math.Abs(dev) >= TriggerBps) devCount++;
                    else devCount = 0;

                    if (devCount >= PersistSec)
                    {
                        inPos = true;
                        dir = dev < 0 ? 1 : -1;
                        entryPrice = gate;
                        entryTime = DateTime.Now;
                        entryDev = dev;
                        devCount = 0;
                        lblPos.Text = string.Format(CultureInfo.InvariantCulture,
                            "持仓：{0} @ {1:N2}　入场偏离 {2:+0.0;-0.0} bps",
                            dir > 0 ? "做多" : "做空", entryPrice, entryDev);
                        lblPos.ForeColor = dir > 0 ? Color.FromArgb(120, 220, 140) : Color.FromArgb(240, 120, 120);
                    }
                    else
                    {
                        lblPos.Text = "持仓：无（等待信号）";
                        lblPos.ForeColor = Color.Gainsboro;
                    }
                }
                else
                {
                    double pnlPct = dir * (gate / entryPrice - 1.0) * 100.0;
                    double elapsed = (DateTime.Now - entryTime).TotalSeconds;

                    string reason = null;
                    if (Math.Abs(dev) <= ExitBps) reason = "收敛";
                    else if (elapsed >= TimeStopSec) reason = "超时";
                    else if (pnlPct <= StopLossPct) reason = "止损";

                    lblPos.Text = string.Format(CultureInfo.InvariantCulture,
                        "持仓：{0} @ {1:N2}　浮动 {2:+0.00;-0.00}%　已持 {3:N0}s",
                        dir > 0 ? "做多" : "做空", entryPrice, pnlPct, elapsed);
                    lblPos.ForeColor = pnlPct >= 0 ? Color.FromArgb(120, 220, 140) : Color.FromArgb(240, 120, 120);

                    if (reason != null)
                    {
                        double netPct = pnlPct - FeePct;
                        double pnlUsd = Notional * netPct / 100.0;
                        equity += pnlUsd;
                        if (netPct >= 0) wins++; else losses++;

                        string[] row = new string[] {
                            entryTime.ToString("HH:mm:ss"),
                            dir > 0 ? "做多" : "做空",
                            entryDev.ToString("+0.0;-0.0", CultureInfo.InvariantCulture),
                            pnlPct.ToString("0.00", CultureInfo.InvariantCulture),
                            netPct.ToString("0.00", CultureInfo.InvariantCulture),
                            reason
                        };
                        tradeRows.Add(row);
                        g.Rows.Insert(0, row);
                        g.Rows[0].DefaultCellStyle.ForeColor = netPct >= 0 ? Color.FromArgb(120, 220, 140) : Color.FromArgb(240, 120, 120);
                        if (g.Rows.Count > 200) g.Rows.RemoveAt(g.Rows.Count - 1);

                        int total = wins + losses;
                        lblStats.Text = string.Format(CultureInfo.InvariantCulture,
                            "权益：{0:N2} USDT　|　交易 {1} 笔　胜率 {2:N1}%　累计 {3:+0.00;-0.00}%",
                            equity, total, total > 0 ? (double)wins / total * 100.0 : 0, (equity / 1000.0 - 1.0) * 100.0);
                        lblStats.ForeColor = equity >= 1000 ? Color.FromArgb(120, 220, 140) : Color.FromArgb(240, 120, 120);

                        inPos = false;
                    }
                }
            }
            catch { }
        }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            try
            {
                ServicePointManager.SecurityProtocol =
                    (SecurityProtocolType)3072 | (SecurityProtocolType)768 | (SecurityProtocolType)12288;
            }
            catch
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
            }
            ServicePointManager.DefaultConnectionLimit = 64;
            ServicePointManager.Expect100Continue = false;

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e)
            {
                LogErr(e.Exception);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                LogErr(e.ExceptionObject as Exception);
            };

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                Application.Run(new MainForm());
            }
            catch (Exception ex)
            {
                LogErr(ex);
            }
            finally
            {
                LogText("Application.Run returned");
            }
        }

        public static void LogText(string s)
        {
            try
            {
                string p = Path.Combine(Path.GetTempPath(), "BTCWatcher.err.log");
                File.AppendAllText(p, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + s + Environment.NewLine);
            }
            catch { }
        }

        static void LogErr(Exception ex)
        {
            try
            {
                string p = Path.Combine(Path.GetTempPath(), "BTCWatcher.err.log");
                File.AppendAllText(p, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + (ex == null ? "unknown" : ex.ToString()) + Environment.NewLine);
            }
            catch { }
        }
    }
}
