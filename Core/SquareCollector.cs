using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PredictionBacktester;

public enum CollectMode
{
    Feed,     // 推荐流：发现作者
    Authors,  // 按作者主页深采：建仓
    Latest,   // 只看 watchlist 的最新
}

/// <summary>
/// 币安广场采集器：启动一个独立 Edge 实例，通过 CDP 截获页面自己发出的
/// feed 请求（带浏览器指纹），再解析成 Prediction。
/// </summary>
public sealed class SquareCollector : IDisposable
{
    public int Port { get; set; } = 9333;

    /// <summary>
    /// 本实例独占的标签 id。为空时用浏览器第一个页面（老行为）；
    /// 采集和盯人各设一个，就能同时跑、互不抢页面。
    /// </summary>
    public string? TargetId { get; set; }
    public string ProfileDir { get; }

    private Process? _browser;

    public SquareCollector(string appDir)
    {
        ProfileDir = Path.Combine(appDir, "browser-profile");
    }

    // ---------------------------------------------------------------- browser
    public static string? FindBrowser()
    {
        var candidates = new[]
        {
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>启动一个独立 profile 的浏览器（不干扰用户已在用的窗口）。</summary>
    public string? StartBrowser(string startUrl = "https://www.binance.com/zh-CN/square")
    {
        var exe = FindBrowser();
        if (exe is null) return null;

        Directory.CreateDirectory(ProfileDir);
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            // 只用必要的参数：--disable-gpu / --disable-background-networking 会让
            // 币安广场这种 SPA 渲染成白屏；--disable-blink-features 可能触发反爬
            Arguments =
                $"--remote-debugging-port={Port} " +
                $"--user-data-dir=\"{ProfileDir}\" " +
                "--no-first-run --no-default-browser-check " +
                "--window-size=1440,900 " +
                $"\"{startUrl}\"",
        };
        try
        {
            _browser = Process.Start(psi);
        }
        catch
        {
            return null;
        }
        return exe;
    }

    /// <summary>给用户看的手动启动命令（自动启动失败时兜底）。</summary>
    public string ManualLaunchHint()
    {
        var exe = FindBrowser() ?? @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";
        return $"\"{exe}\" --remote-debugging-port={Port} --user-data-dir=\"{ProfileDir}\" \"https://www.binance.com/zh-CN/square\"";
    }

    /// <summary>端口是否已经有可用的浏览器在监听。</summary>
    public Task<bool> IsPortAliveAsync(CancellationToken ct = default) => IsPortAliveAsync(Port, ct);

    public async Task<bool> IsPortAliveAsync(int port, CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        try
        {
            var s = await http.GetStringAsync($"http://127.0.0.1:{port}/json/version", ct);
            return !string.IsNullOrWhiteSpace(s);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 自动找一个在监听的浏览器调试端口。
    /// 顺序：当前设置 → DSH 浏览器 browser.json → 常见端口。
    /// </summary>
    public async Task<int?> DetectBrowserPortAsync(CancellationToken ct = default)
    {
        var candidates = new List<int>();

        // DSH 管理的浏览器端口写在 browser.json，每次启动可能不同
        try
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var bj = Path.Combine(local, "ego-lite-linux", "browser.json");
            if (File.Exists(bj))
            {
                var m = System.Text.RegularExpressions.Regex.Match(
                    File.ReadAllText(bj), "\"port\"\\s*:\\s*(\\d+)");
                if (m.Success) candidates.Add(int.Parse(m.Groups[1].Value));
            }
        }
        catch { }

        candidates.Add(Port);
        candidates.Add(9333);
        candidates.Add(9222);
        candidates.Add(9223);
        candidates.Add(9515);

        foreach (var p in candidates.Distinct())
        {
            if (await IsPortAliveAsync(p, ct)) return p;
        }
        return null;
    }

    public async Task<bool> WaitForPortAsync(int timeoutMs, CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var s = await http.GetStringAsync($"http://127.0.0.1:{Port}/json/version", ct);
                if (!string.IsNullOrWhiteSpace(s)) return true;
            }
            catch { /* 还没起来 */ }
            await Task.Delay(600, ct);
        }
        return false;
    }

    // ---------------------------------------------------------------- collect
    /// <summary>
    /// 页面内解析脚本：从渲染后的可见文本提取帖子。
    /// 之所以不走 CDP 读响应体：币安的 feed 接口在多数环境下
    /// Network/Fetch.getResponseBody 都返回 "No data found"，只有 DOM 是可靠的。
    /// </summary>
    /// <summary>
    /// 采集用的解析脚本——和盯人（AuthorPostScript）用同一套容器解析，
    /// 这样能拿到帖子 ID（contentId），去重才准。
    /// </summary>
    private const string ParseScript = @"(() => {
  const all = [...document.querySelectorAll('div, article, section, li')];
  const cand = all.filter(el => {
    const t = el.innerText || '';
    return t.includes('·') && t.length > 80 && t.length < 4000;
  });
  const inner = cand.filter(el =>
    ![...el.children].some(c => cand.indexOf(c) !== -1)
  );

  const out = [];
  const seen = new Set();
  for (const el of inner) {
    const html = el.innerHTML || '';
    let id = '';
    const lm = html.match(/\/square\/post\/(\d{10,})/);
    if (lm) id = lm[1];
    if (!id) {
      const cm = html.match(/contentId[=""':\s]+(\d{10,})/);
      if (cm) id = cm[1];
    }
    if (!id) {
      // 兜底：币安帖子 ID 都是 39 开头 19 位数字
      const gm = html.match(/\b(39\d{13})\b/);
      if (gm) id = gm[1];
    }

    const lines = (el.innerText || '').split('\n').map(s => s.trim()).filter(Boolean);
    let author = '', time = '', dir = 0, body = [];
    for (let i = 0; i < lines.length - 2; i++) {
      if (lines[i + 1] !== '·') continue;
      const t = lines[i + 2] || '';
      if (!/(分钟|小时|天|周|\d+月\d+日|昨天|前天)/.test(t)) continue;
      author = lines[i];
      time = t;
      let j = i + 3;
      if (lines[j] === '看涨') { dir = 1; j++; }
      else if (lines[j] === '看跌') { dir = -1; j++; }
      body = lines.slice(j).filter(function (s) {
        return !/^(关注|已关注|对这篇文章不感兴趣|举报|屏蔽用户|复制链接|展开|收起|查看翻译|分享|评论|点赞|收藏|更多)$/.test(s);
      });
      break;
    }
    if (!author || !body.length) continue;

    const key = id ? ('id:' + id) : ('t:' + author + '|' + body.join('\n').slice(0, 120));
    if (seen.has(key)) continue;
    seen.add(key);

    out.push({ id: id, a: author, t: time, d: dir, x: body.join(' ').slice(0, 500) });
  }
  return JSON.stringify(out);
})()";

    public async Task<List<Prediction>> CollectAsync(
        CollectMode mode,
        IReadOnlyList<string> targets,
        int scrolls,
        int horizonHours,
        int minDirection,
        Action<string> log,
        CancellationToken ct = default)
    {
        await using var cdp = await CdpClient.ConnectAsync(Port, TargetId, ct);
        await cdp.SendAsync("Page.enable", null, ct);

        // 先确认登录状态：未登录只能拿到推荐流，且会弹出注册引导
        if (!await IsLoggedInAsync(cdp, ct))
        {
            log("检测到浏览器里**未登录**。");
            log("请在那个浏览器窗口里完成币安登录（扫码或账号密码），登录成功后我会自动开始采集。");
            log("等待中…（最多 5 分钟）");

            bool ok = false;
            for (int i = 0; i < 60; i++)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(5000, ct);
                if (await IsLoggedInAsync(cdp, ct))
                {
                    ok = true;
                    break;
                }
                if ((i + 1) % 6 == 0) log($"  仍在等待登录… 已等 {(i + 1) * 5} 秒");
            }

            if (!ok)
                throw new InvalidOperationException(
                    "等了 5 分钟仍未检测到登录。请登录后重试，或把滚动次数调小先看看推荐流。");

            log("检测到已登录，开始采集！");
            await Task.Delay(2500, ct);
        }
        else
        {
            log("已登录，直接开始采集。");
        }

        var found = new Dictionary<string, Prediction>();

        async Task HarvestAsync(int round)
        {
            var r = await cdp.SendAsync("Runtime.evaluate", new
            {
                expression = ParseScript,
                returnByValue = true,
            }, ct);

            if (!r.TryGetProperty("result", out var res)) return;
            if (!res.TryGetProperty("value", out var val) || val.ValueKind != JsonValueKind.String) return;

            var json = val.GetString() ?? "[]";
            using var doc = JsonDocument.Parse(json);
            int added = 0;
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                var pr = ToPrediction(e, horizonHours, minDirection);
                if (pr is null) continue;
                var key = pr.Author + "|" + pr.PublishedAt.ToString("yyyy-MM-dd HH");
                if (found.ContainsKey(key)) continue;
                found[key] = pr;
                added++;
            }
            if (round % 3 == 0 || added > 0)
                log($"  第 {round} 轮：新增 {added}，累计 {found.Count}");
        }

        async Task ScrollOnceAsync()
        {
            await cdp.SendAsync("Runtime.evaluate", new
            {
                expression = "window.scrollBy(0, window.innerHeight * 1.3); 'ok'",
                returnByValue = true,
            }, ct);
            await Task.Delay(1600 + Random.Shared.Next(800), ct);
        }

        if (mode == CollectMode.Feed)
        {
            log("导航到推荐流…");
            await cdp.SendAsync("Page.navigate", new { url = "https://www.binance.com/zh-CN/square" }, ct);
            await Task.Delay(9000, ct);

            for (int i = 1; i <= scrolls; i++)
            {
                ct.ThrowIfCancellationRequested();
                await HarvestAsync(i);
                await ScrollOnceAsync();
            }
            await HarvestAsync(scrolls + 1);
        }
        else
        {
            var list = targets.Count > 0 ? targets : new List<string>();
            for (int k = 0; k < list.Count; k++)
            {
                ct.ThrowIfCancellationRequested();
                var name = list[k];
                var url = $"https://www.binance.com/zh-CN/square/profile/{Uri.EscapeDataString(name)}";
                log($"[{k + 1}/{list.Count}] 打开 {name} 的主页");
                await cdp.SendAsync("Page.navigate", new { url }, ct);
                await Task.Delay(7000, ct);

                for (int i = 1; i <= scrolls; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    await HarvestAsync(i);
                    await ScrollOnceAsync();
                }
                await HarvestAsync(scrolls + 1);
                if (k + 1 < list.Count) await Task.Delay(3000, ct);
            }
        }

        var preds = found.Values.OrderBy(p => p.PublishedAt).ToList();
        log($"共 {preds.Count} 条（{preds.Select(p => p.Author).Distinct().Count()} 位作者）");
        return preds;
    }

    private static async Task ScrollAsync(CdpClient cdp, int rounds, Action<string> log, CancellationToken ct)
    {
        var rnd = new Random();
        for (int i = 0; i < rounds; i++)
        {
            ct.ThrowIfCancellationRequested();
            await cdp.SendAsync("Runtime.evaluate", new
            {
                expression = "window.scrollBy(0, window.innerHeight * 1.6); 'ok'",
                returnByValue = true,
            }, ct);
            await Task.Delay(1300 + rnd.Next(900), ct);
            if ((i + 1) % 5 == 0) log($"  已滚动 {i + 1}/{rounds}");
        }
    }

    // ---------------------------------------------------------------- parsing
    private static string PostId(JsonElement o)
    {
        if (o.TryGetProperty("id", out var id)) return id.ToString();
        if (o.TryGetProperty("contentId", out var cid)) return cid.ToString();
        return "";
    }

    private static string Str(JsonElement o, params string[] names)
    {
        foreach (var n in names)
        {
            if (o.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String)
            {
                var s = v.GetString();
                if (!string.IsNullOrWhiteSpace(s)) return s!;
            }
        }
        return "";
    }

    private static bool IsPost(JsonElement o)
    {
        if (o.ValueKind != JsonValueKind.Object) return false;
        bool body = o.TryGetProperty("bodyTextOnly", out _) || o.TryGetProperty("body", out _);
        bool id = o.TryGetProperty("id", out _) || o.TryGetProperty("contentId", out _);
        bool author = o.TryGetProperty("username", out _)
                   || o.TryGetProperty("displayName", out _)
                   || o.TryGetProperty("authorName", out _);
        return body && id && author;
    }

    private static void Harvest(JsonElement node, Action<JsonElement> sink, int depth = 0)
    {
        if (depth > 14) return;
        switch (node.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var n in node.EnumerateArray()) Harvest(n, sink, depth + 1);
                return;
            case JsonValueKind.Object:
                if (IsPost(node)) { sink(node); return; }
                foreach (var p in node.EnumerateObject()) Harvest(p.Value, sink, depth + 1);
                return;
        }
    }

    private static DateTime? ToTime(JsonElement o)
    {
        foreach (var name in new[]
                 { "createTime", "firstReleaseTime", "latestReleaseTime", "date", "publishTime", "updateTime" })
        {
            if (!o.TryGetProperty(name, out var v)) continue;
            double n = 0;
            if (v.ValueKind == JsonValueKind.Number) n = v.GetDouble();
            else if (v.ValueKind == JsonValueKind.String &&
                     double.TryParse(v.GetString(), out var d)) n = d;
            if (n <= 0) continue;
            var ms = n < 1e12 ? n * 1000 : n;   // < 1e12 视为秒
            var dt = DateTimeOffset.FromUnixTimeMilliseconds((long)ms).UtcDateTime;
            if (dt.Year < 2000) continue;
            return dt;
        }
        return null;
    }

    private static int DetectDirection(JsonElement o)
    {
        foreach (var f in new[] { "tradeTag", "tradingSignal", "contentLabel", "tendency" })
        {
            if (!o.TryGetProperty(f, out var v)) continue;
            var s = (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString()).ToLowerInvariant();
            if (s.Contains("long") || s.Contains("buy") || s.Contains("bull") || s.Contains("看涨") || s.Contains("做多"))
                return 1;
            if (s.Contains("short") || s.Contains("sell") || s.Contains("bear") || s.Contains("看跌") || s.Contains("做空"))
                return -1;
        }

        double bull = 0, bear = 0;
        if (o.TryGetProperty("bullishRatio", out var b) && b.ValueKind == JsonValueKind.Number) bull = b.GetDouble();
        if (o.TryGetProperty("bearishRatio", out var r) && r.ValueKind == JsonValueKind.Number) bear = r.GetDouble();
        if (bull != bear && (bull > 0 || bear > 0)) return bull > bear ? 1 : -1;

        var text = (Str(o, "bodyTextOnly", "body")).ToLowerInvariant();
        int up = CountAny(text, "看涨", "做多", "抄底", "反弹", "利多", "买入", "加仓", "梭哈", "牛市", "看多");
        int down = CountAny(text, "看跌", "做空", "暴跌", "利空", "卖出", "清仓", "归零", "熊市", "看空");
        if (up > down) return 1;
        if (down > up) return -1;
        return 0;
    }

    private static int CountAny(string text, params string[] words)
    {
        int n = 0;
        foreach (var w in words)
        {
            int idx = 0;
            while ((idx = text.IndexOf(w, idx, StringComparison.Ordinal)) >= 0) { n++; idx += w.Length; }
        }
        return n;
    }

    private static string ExtractSymbol(JsonElement o, string fallback)
    {
        if (o.TryGetProperty("coinPairList", out var cp) && cp.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in cp.EnumerateArray())
            {
                var s = (e.GetString() ?? "").TrimStart('$').ToUpperInvariant();
                if (s.Contains("USDT")) return s;
                if (IsMajor(s)) return s + "USDT";
            }
        }
        if (o.TryGetProperty("tradingPairs", out var tp) && tp.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in tp.EnumerateArray())
            {
                var s = Str(e, "symbol").ToUpperInvariant();
                if (s.Contains("USDT")) return s;
            }
        }
        return fallback;
    }

    private static bool IsMajor(string s) =>
        s is "BTC" or "ETH" or "SOL" or "BNB" or "XRP" or "DOGE" or "ZEC" or "ADA" or "LTC";

    private static Prediction? Normalize(JsonElement o, int horizon, int minDirection)
    {
        var body = Str(o, "bodyTextOnly", "body").Trim();
        if (body.Length < 10) return null;

        var dt = ToTime(o);
        if (dt is null) return null;

        int dir = DetectDirection(o);
        if (minDirection > 0 && dir == 0) return null;

        var author = Str(o, "displayName", "username", "authorName");
        if (string.IsNullOrWhiteSpace(author)) author = "unknown";

        return new Prediction
        {
            Author = author,
            Platform = "binance",
            PublishedAt = dt.Value,
            Symbol = ExtractSymbol(o, "BTCUSDT"),
            Direction = dir,
            TargetPrice = 0,
            HorizonHours = horizon,
            Text = body.Length > 600 ? body[..600] : body,
            Url = $"https://www.binance.com/zh-CN/square/post/{PostId(o)}",
        };
    }

    /// <summary>检测浏览器里的币安广场是否已登录。</summary>
    public async Task<bool> IsLoggedInAsync(CancellationToken ct = default)
    {
        await using var cdp = await CdpClient.ConnectAsync(Port, TargetId, ct);
        return await IsLoggedInAsync(cdp, ct);
    }

    private static async Task<bool> IsLoggedInAsync(CdpClient cdp, CancellationToken ct)
    {
        // 未登录时页面会出现「注册即可赚取奖励」「邮箱/手机号码」这些引导
        const string js = @"(() => {
  try {
    const t = document.body.innerText || '';
    if (/注册即可赚取奖励/.test(t)) return false;
    if (/加入币安广场，与全球加密货币用户互动/.test(t)) return false;
    if (/邮箱\/手机号码/.test(t)) return false;
    return true;
  } catch (e) { return false; }
})()";

        try
        {
            var r = await cdp.SendAsync("Runtime.evaluate", new
            {
                expression = js,
                returnByValue = true,
            }, ct);

            if (r.TryGetProperty("result", out var res)
                && res.TryGetProperty("value", out var v)
                && v.ValueKind == JsonValueKind.True)
                return true;
        }
        catch { /* 页面还没就绪 */ }
        return false;
    }

    /// <summary>把页面解析出的一个对象转成 Prediction（含相对时间换算）。</summary>
    private static Prediction? ToPrediction(JsonElement e, int horizon, int minDirection)
    {
        var postId = e.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
        var author = e.TryGetProperty("a", out var a) ? a.GetString() ?? "" : "";
        var timeText = e.TryGetProperty("t", out var t) ? t.GetString() ?? "" : "";
        var text = e.TryGetProperty("x", out var x) ? x.GetString() ?? "" : "";
        int dir = e.TryGetProperty("d", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt32() : 0;

        if (string.IsNullOrWhiteSpace(author)) return null;
        if (text.Trim().Length < 8) return null;
        if (text.Contains("直播中") || text.Contains("人收听")) return null;

        var published = ParseRelativeTime(timeText);
        if (published is null) return null;

        if (dir == 0) dir = DetectDirectionFromText(text);
        if (minDirection > 0 && dir == 0) return null;

        // 有帖子 ID 就拼成真实链接，去重靠它
        var url = string.IsNullOrEmpty(postId)
            ? "https://www.binance.com/zh-CN/square"
            : $"https://www.binance.com/zh-CN/square/post/{postId}";

        // 正文里提到的所有币种（$CL、$BZ、CLUSDT 这类都算）
        var symbols = ExtractAllSymbols(text);

        return new Prediction
        {
            Author = author,
            Platform = "binance",
            PublishedAt = published.Value,
            Symbol = symbols.Count > 0 ? symbols[0] : "BTCUSDT",
            Symbols = string.Join(",", symbols),
            Direction = dir,
            TargetPrice = 0,
            HorizonHours = horizon,
            Text = text.Length > 600 ? text[..600] : text,
            Url = url,
        };
    }

    /// <summary>从正文里抓出所有币种代码（去重、保持出现顺序）。</summary>
    public static List<string> ExtractAllSymbols(string text)
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string code)
        {
            var c = code.ToUpperInvariant();
            if (c.Length < 2 || c.Length > 12) return;
            // 过滤掉明显的非币种词
            if (c is "USDT" or "USDC" or "BUSD" or "USD" or "TA" or "THE" or "AND") return;
            if (seen.Add(c)) found.Add(c);
        }

        // $CL / $BZ
        foreach (System.Text.RegularExpressions.Match m in
                 System.Text.RegularExpressions.Regex.Matches(text, @"\$([A-Za-z][A-Za-z0-9]{1,11})\b"))
            Add(m.Groups[1].Value);

        // CLUSDT / BZUSDT
        foreach (System.Text.RegularExpressions.Match m in
                 System.Text.RegularExpressions.Regex.Matches(text, @"\b([A-Z][A-Z0-9]{1,10})(USDT|USDC)\b"))
            Add(m.Groups[1].Value);

        return found.Select(c => c.EndsWith("USDT") || c.EndsWith("USDC") ? c : c + "USDT").ToList();
    }

    /// <summary>把「12月8日 / 10小时 / 30分钟 / 昨天」换算成 UTC 时间。</summary>
    private static DateTime? ParseRelativeTime(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        var now = DateTime.Now;

        var m = System.Text.RegularExpressions.Regex.Match(s, @"^(\d+)(分钟|小时|天|周)$");
        if (m.Success)
        {
            int n = int.Parse(m.Groups[1].Value);
            DateTime t = m.Groups[2].Value switch
            {
                "分钟" => now.AddMinutes(-n),
                "小时" => now.AddHours(-n),
                "天" => now.AddDays(-n),
                "周" => now.AddDays(-7 * n),
                _ => now,
            };
            return t.ToUniversalTime();
        }

        m = System.Text.RegularExpressions.Regex.Match(s, @"^(\d+)月(\d+)日$");
        if (m.Success)
        {
            int mo = int.Parse(m.Groups[1].Value);
            int day = int.Parse(m.Groups[2].Value);
            if (mo < 1 || mo > 12 || day < 1 || day > 31) return null;
            var t = new DateTime(now.Year, mo, day, 12, 0, 0);
            if (t > now) t = t.AddYears(-1);
            return t.ToUniversalTime();
        }

        if (s == "昨天") return now.AddDays(-1).ToUniversalTime();
        if (s == "前天") return now.AddDays(-2).ToUniversalTime();
        return null;
    }

    /// <summary>纯文本方向判断。</summary>
    private static int DetectDirectionFromText(string text)
    {
        var t = text.ToLowerInvariant();
        int up = CountAny(t, "看涨", "做多", "抄底", "反弹", "利多", "买入", "加仓", "梭哈", "牛市", "看多", "追多", "开多");
        int down = CountAny(t, "看跌", "做空", "暴跌", "利空", "卖出", "清仓", "归零", "熊市", "看空", "追空", "开空", "跌破");
        if (up > down) return 1;
        if (down > up) return -1;
        return 0;
    }

    /// <summary>抓取某个作者主页的最新帖子（用于盯人追踪）。</summary>
    public async Task<List<AuthorPost>> CollectAuthorPostsAsync(
        string profileUrl, int scrolls, Action<string> log, CancellationToken ct = default,
        bool navigate = true)
    {
        await using var cdp = await CdpClient.ConnectAsync(Port, TargetId, ct);
        await cdp.SendAsync("Page.enable", null, ct);

        if (navigate)
        {
            log($"打开主页：{profileUrl}");
            await cdp.SendAsync("Page.navigate", new { url = profileUrl }, ct);
            await Task.Delay(9000, ct);
        }
        else
        {
            log("页面不刷新，继续向下滚动读取…");
        }

        var found = new Dictionary<string, AuthorPost>();
        for (int i = 1; i <= scrolls; i++)
        {
            ct.ThrowIfCancellationRequested();
            var batch = await ExtractAuthorPostsAsync(cdp, ct);
            int added = 0;
            foreach (var p in batch)
                if (found.TryAdd(p.Key, p)) added++;
            if (added > 0) log($"  第 {i} 轮：新增 {added}，累计 {found.Count}");

            await cdp.SendAsync("Runtime.evaluate", new
            {
                expression = "window.scrollBy(0, window.innerHeight * 1.4); 'ok'",
                returnByValue = true,
            }, ct);
            await Task.Delay(1400 + Random.Shared.Next(600), ct);
        }

        var list = found.Values
            .OrderByDescending(p => p.PublishedAt ?? DateTime.MinValue)
            .ToList();
        log($"共抓到 {list.Count} 条");
        return list;
    }

    private const string AuthorPostScript = @"(() => {
  // 遍历所有「像帖子」的容器，而不是只找带 /square/post/ 链接的。
  // 币安很多帖子没有链接，只有 contentId 属性。
  const all = [...document.querySelectorAll('div, article, section, li')];
  const cand = all.filter(el => {
    const t = el.innerText || '';
    return t.includes('·') && t.length > 80 && t.length < 4000;
  });
  // 只留最内层（子元素都不满足条件的那批），避免同一帖子被多层容器重复算
  const inner = cand.filter(el =>
    ![...el.children].some(c => cand.indexOf(c) !== -1)
  );

  const out = [];
  const seen = new Set();
  for (const el of inner) {
    const html = el.innerHTML || '';
    let id = '';
    const lm = html.match(/\/square\/post\/(\d{10,})/);
    if (lm) id = lm[1];
    if (!id) {
      const cm = html.match(/contentId[=""':\s]+(\d{10,})/);
      if (cm) id = cm[1];
    }
    if (!id) {
      // 兜底：币安帖子 ID 都是 39 开头 19 位数字
      const gm = html.match(/\b(39\d{13})\b/);
      if (gm) id = gm[1];
    }

    const lines = (el.innerText || '').split('\n').map(s => s.trim()).filter(Boolean);
    let author = '', time = '', dir = 0, body = [];
    for (let i = 0; i < lines.length - 2; i++) {
      if (lines[i + 1] !== '·') continue;
      const t = lines[i + 2] || '';
      if (!/(分钟|小时|天|周|\d+月\d+日|昨天|前天)/.test(t)) continue;
      author = lines[i];
      time = t;
      let j = i + 3;
      if (lines[j] === '看涨') { dir = 1; j++; }
      else if (lines[j] === '看跌') { dir = -1; j++; }
      body = lines.slice(j).filter(function (s) {
        return !/^(关注|已关注|对这篇文章不感兴趣|举报|屏蔽用户|复制链接|展开|收起|查看翻译|分享|评论|点赞|收藏|更多)$/.test(s);
      });
      break;
    }
    if (!author || !body.length) continue;

    // 作者主页链接（容器里第一个 profile 链接通常就是作者本人）
    let authorUrl = '';
    const am = html.match(/\/square\/profile\/([A-Za-z0-9_-]+)/);
    if (am) authorUrl = 'https://www.binance.com/zh-CN/square/profile/' + am[1];

    // 没 ID 就用「作者+正文」当兜底键，避免完全相同的块重复入列
    const key = id ? ('id:' + id) : ('t:' + author + '|' + body.join('\n').slice(0, 120));
    if (seen.has(key)) continue;
    seen.add(key);

    out.push({ id: id, a: author, u: authorUrl, t: time, d: dir, x: body.join('\n').slice(0, 800) });
  }
  return JSON.stringify(out);
})()";

    private static async Task<List<AuthorPost>> ExtractAuthorPostsAsync(CdpClient cdp, CancellationToken ct)
    {
        var result = new List<AuthorPost>();
        try
        {
            var r = await cdp.SendAsync("Runtime.evaluate", new
            {
                expression = AuthorPostScript,
                returnByValue = true,
            }, ct);

            if (!r.TryGetProperty("result", out var res)) return result;
            if (!res.TryGetProperty("value", out var val) || val.ValueKind != JsonValueKind.String) return result;

            using var doc = JsonDocument.Parse(val.GetString() ?? "[]");
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                var p = ToAuthorPost(e);
                if (p is not null) result.Add(p);
            }
        }
        catch { }
        return result;
    }

    private static AuthorPost? ToAuthorPost(JsonElement e)
    {
        var postId = e.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
        var author = e.TryGetProperty("a", out var a) ? a.GetString() ?? "" : "";
        var authorUrl = e.TryGetProperty("u", out var uEl) ? uEl.GetString() ?? "" : "";
        var timeText = e.TryGetProperty("t", out var t) ? t.GetString() ?? "" : "";
        var text = e.TryGetProperty("x", out var x) ? x.GetString() ?? "" : "";
        int dir = e.TryGetProperty("d", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt32() : 0;

        if (string.IsNullOrWhiteSpace(author)) return null;
        if (text.Trim().Length < 5) return null;

        var published = ParseRelativeTime(timeText);

        // 正文里提到的所有币种（$BTC / $ETH / $WBTC 这类都认）
        var allSyms = ExtractAllSymbols(text);
        string symbol = allSyms.Count > 0 ? allSyms[0] : "";

        var pm = System.Text.RegularExpressions.Regex.Match(
            text, @"([A-Z0-9]{2,15}USDT)\s*永续\s*(正在做多|正在做空|已平多|已平空)");
        string position = "";
        if (pm.Success)
        {
            position = pm.Groups[2].Value + " " + pm.Groups[1].Value;
            if (string.IsNullOrEmpty(symbol)) symbol = pm.Groups[1].Value;
        }

        if (dir == 0)
        {
            var low = text.ToLowerInvariant();
            int up = CountAny(low, "看涨", "做多", "抄底", "反弹", "买入", "看多", "突破");
            int down = CountAny(low, "看跌", "做空", "暴跌", "卖出", "看空", "跌破", "抛售");
            if (up > down) dir = 1;
            else if (down > up) dir = -1;
        }

        return new AuthorPost
        {
            PostId = postId,
            Author = author,
            AuthorUrl = authorUrl,
            TimeText = timeText,
            PublishedAt = published,
            Direction = dir,
            Symbol = symbol,
            Symbols = string.Join(",", allSyms),
            Text = text.Length > 500 ? text[..500] : text,
            PositionText = position,
        };
    }

    /// <summary>
    /// 在币安广场搜索一个作者，返回他的主页地址（找不到返回 null）。
    /// 搜索页的正确参数是 ?s=名字，不是 ?q= 或 ?keyword=。
    /// 全名搜不到时，会自动换几个变体重试（去掉 Btc/0x 前缀、去掉尾部数字等）。
    /// </summary>
    public async Task<string?> SearchAuthorProfileAsync(string authorName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(authorName)) return null;

        var full = authorName.Trim();
        var variants = new List<string> { full };

        // 变体 1：去掉常见前缀（Btc / BTC / btc / 0x / $）
        var noPrefix = System.Text.RegularExpressions.Regex.Replace(full, @"^(btc|BTC|Btc|bTc|0x|0X|\$)", "");
        if (noPrefix.Length >= 2 && noPrefix != full) variants.Add(noPrefix);

        // 变体 2：去掉尾部纯数字
        var noTailNum = System.Text.RegularExpressions.Regex.Replace(full, @"\d{2,}$", "");
        if (noTailNum.Length >= 2 && noTailNum != full) variants.Add(noTailNum);

        // 变体 3：组合（去前缀 + 去尾数字）
        var both = System.Text.RegularExpressions.Regex.Replace(noPrefix, @"\d{2,}$", "");
        if (both.Length >= 2 && !variants.Contains(both)) variants.Add(both);

        await using var cdp = await CdpClient.ConnectAsync(Port, TargetId, ct);
        await cdp.SendAsync("Page.enable", null, ct);

        foreach (var variant in variants)
        {
            ct.ThrowIfCancellationRequested();

            var url = "https://www.binance.com/zh-CN/square/search?s=" + Uri.EscapeDataString(variant);
            try
            {
                await cdp.SendAsync("Page.navigate", new { url }, ct);
                await Task.Delay(3200, ct);

                var expr = @"(() => {
  const target = " + System.Text.Json.JsonSerializer.Serialize(full) + @";
  const targetLower = target.toLowerCase();
  const links = [...document.querySelectorAll('a[href*=""/square/profile/""]')];
  // 先找完全同名的
  for (const a of links) {
    const txt = (a.innerText || '').trim();
    if (txt === target && a.href) return a.href;
  }
  // 再找仅大小写不同的
  for (const a of links) {
    const txt = (a.innerText || '').trim();
    if (txt.toLowerCase() === targetLower && a.href) return a.href;
  }
  return '';
})()";

                var r = await cdp.SendAsync("Runtime.evaluate", new
                {
                    expression = expr,
                    returnByValue = true,
                    awaitPromise = false,
                }, ct);

                if (r.TryGetProperty("result", out var res)
                    && res.TryGetProperty("value", out var v)
                    && v.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    var found = v.GetString() ?? "";
                    if (!string.IsNullOrWhiteSpace(found)) return found;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }

        return null;
    }

    public void Dispose()
    {
        try { _browser?.Dispose(); } catch { }
    }
}
