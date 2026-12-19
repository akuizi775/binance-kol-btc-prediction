using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Web;

namespace KlineWatch;

/// <summary>Single-file HTML report: metric cards, equity curve, candles, trades.</summary>
public static class ReportBuilder
{
    public static void BuildHtml(IctContext ctx, BacktestResult result, Metrics m,
                                 RunConfig run, StrategyConfig strat, string path)
    {
        var culture = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();

        sb.Append("<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
        sb.Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        sb.Append($"<title>ICT 回测 · {HttpUtility.HtmlEncode(run.Symbol)} {run.Interval}</title>");
        sb.Append(@"<style>
:root{--bg:#0d1117;--panel:#161b22;--line:#30363d;--txt:#e6edf3;--dim:#8b949e;
--green:#3fb950;--red:#f85149;--blue:#58a6ff;--purple:#bc8cff;--yellow:#d29922}
*{box-sizing:border-box}
body{margin:0;padding:24px;background:var(--bg);color:var(--txt);
font:14px/1.6 -apple-system,'Segoe UI','Microsoft YaHei',sans-serif}
h1{font-size:20px;margin:0 0 4px}
.sub{color:var(--dim);font-size:12px;margin-bottom:20px}
.cards{display:grid;grid-template-columns:repeat(auto-fit,minmax(160px,1fr));gap:12px;margin-bottom:20px}
.card{background:var(--panel);border:1px solid var(--line);border-radius:10px;padding:14px 16px}
.card .k{color:var(--dim);font-size:12px}
.card .v{font-size:22px;font-weight:600;margin-top:4px;font-variant-numeric:tabular-nums}
.pos{color:var(--green)}.neg{color:var(--red)}
.panel{background:var(--panel);border:1px solid var(--line);border-radius:10px;padding:16px;margin-bottom:20px}
.panel h2{font-size:14px;margin:0 0 12px;color:var(--dim);font-weight:600;letter-spacing:.04em}
canvas{display:block;width:100%}
table{width:100%;border-collapse:collapse;font-size:12.5px;font-variant-numeric:tabular-nums}
th,td{padding:7px 10px;text-align:right;border-bottom:1px solid var(--line);white-space:nowrap}
th{color:var(--dim);font-weight:600;text-align:right;position:sticky;top:0;background:var(--panel)}
td:first-child,th:first-child{text-align:left}
tbody tr:hover{background:#1c2330}
.tag{display:inline-block;padding:1px 7px;border-radius:5px;font-size:11px;margin-right:4px}
.buy{background:rgba(63,185,80,.15);color:var(--green)}
.sell{background:rgba(248,81,73,.15);color:var(--red)}
.funnel{display:flex;flex-wrap:wrap;gap:10px}
.fstep{background:#11161d;border:1px solid var(--line);border-radius:8px;padding:8px 12px;min-width:110px}
.fstep .n{font-size:18px;font-weight:600}
.fstep .l{font-size:11px;color:var(--dim)}
.scroll{max-height:520px;overflow:auto}
</style></head><body>");

        // ---- header ------------------------------------------------------
        string first = ctx.T[0].ToString("yyyy-MM-dd HH:mm");
        string last = ctx.T[^1].ToString("yyyy-MM-dd HH:mm");
        sb.Append($"<h1>{HttpUtility.HtmlEncode(run.Symbol)} · {HttpUtility.HtmlEncode(run.Interval)} · ICT 回测报告</h1>");
        sb.Append($"<div class=\"sub\">{first} → {last} &nbsp;·&nbsp; {ctx.N:N0} 根 K 线 &nbsp;·&nbsp; ");
        sb.Append($"数据源 {HttpUtility.HtmlEncode(ctx.Data.Source)} &nbsp;·&nbsp; 初始权益 {m.Initial:N2} USDT</div>");

        // ---- metric cards -----------------------------------------------
        sb.Append("<div class=\"cards\">");
        void Card(string k, string v, string cls = "")
            => sb.Append($"<div class=\"card\"><div class=\"k\">{k}</div><div class=\"v {cls}\">{v}</div></div>");

        string Pct(double v) => $"{(v * 100):+0.00;-0.00;0.00}%";
        string Sign(double v)
        {
            if (v > 0) return "pos";
            if (v < 0) return "neg";
            return "";
        }

        Card("期末权益", $"{m.Final:N2}");
        Card("总收益", Pct(m.TotalReturn), Sign(m.TotalReturn));
        Card("年化收益", Pct(m.Cagr), Sign(m.Cagr));
        Card("最大回撤", $"{m.MaxDd * 100:0.00}%", "neg");
        Card("夏普比率", $"{m.Sharpe:0.00}");
        Card("胜率", $"{m.WinRate * 100:0.0}%");
        Card("盈亏比", double.IsInfinity(m.ProfitFactor) ? "∞" : $"{m.ProfitFactor:0.00}");
        Card("交易数", $"{m.Trades}");
        sb.Append("</div>");

        // ---- equity curve ------------------------------------------------
        var (eqLabels, eqVals) = Downsample(ctx.T, result.Equity, 1500);
        sb.Append("<div class=\"panel\"><h2>权益曲线</h2><canvas id=\"equity\" height=\"260\"></canvas></div>");

        // ---- signal funnel -----------------------------------------------
        var st = ctx.Stats();
        sb.Append("<div class=\"panel\"><h2>结构统计与信号漏斗</h2><div class=\"funnel\">");
        void F(string n, string l)
            => sb.Append($"<div class=\"fstep\"><div class=\"n\">{n}</div><div class=\"l\">{l}</div></div>");
        F(ctx.Swings.Count.ToString(), "摆动点");
        F(ctx.Sweeps.Count.ToString(), "扫单");
        F(st["bos"].ToString(), "BOS");
        F(st["mss"].ToString(), "MSS");
        F(ctx.Fvgs.Count.ToString(), "FVG");
        F(ctx.OrderBlocks.Count.ToString(), "订单块");
        F(ctx.Liquidity.Count.ToString(), "流动性");
        F(result.OrdersCreated.ToString(), "挂单");
        F(result.Trades.Count.ToString(), "成交");
        sb.Append("</div>");

        if (result.Rejected.Count > 0)
        {
            sb.Append("<div class=\"sub\" style=\"margin-top:12px\">过滤原因：");
            sb.Append(string.Join(" &nbsp; ",
                result.Rejected.OrderByDescending(kv => kv.Value).Select(kv =>
                    $"{HttpUtility.HtmlEncode(kv.Key)} ×{kv.Value}")));
            sb.Append("</div>");
        }
        sb.Append("</div>");

        // ---- candle chart with annotations -------------------------------
        int from = Math.Max(0, ctx.N - 600);
        sb.Append("<div class=\"panel\"><h2>K 线图（最近 600 根 · FVG / OB / 流动性 / 成交）</h2>");
        sb.Append("<canvas id=\"candles\" height=\"420\"></canvas></div>");

        // ---- monthly returns --------------------------------------------
        var months = MetricsCalculator.MonthlyReturns(result.Equity, result.Times);
        if (months.Count > 0)
        {
            sb.Append("<div class=\"panel\"><h2>月度收益</h2><table><thead><tr>");
            sb.Append("<th>月份</th><th>收益率</th><th>期末权益</th></tr></thead><tbody>");
            foreach (var row in months)
            {
                string cls = row.Return > 0 ? "pos" : (row.Return < 0 ? "neg" : "");
                sb.Append($"<tr><td>{row.Month}</td><td class=\"{cls}\">{Pct(row.Return)}</td>");
                sb.Append($"<td>{row.Equity:N2}</td></tr>");
            }
            sb.Append("</tbody></table></div>");
        }

        // ---- trades table ------------------------------------------------
        sb.Append("<div class=\"panel\"><h2>交易明细</h2><div class=\"scroll\"><table><thead><tr>");
        sb.Append("<th>#</th><th>方向</th><th>入场时间</th><th>出场时间</th><th>入场</th><th>出场</th>");
        sb.Append("<th>止损</th><th>目标</th><th>R</th><th>盈亏</th><th>持仓</th><th>离场</th><th>共振</th></tr></thead><tbody>");

        foreach (var t in result.Trades)
        {
            string dir = t.Direction == 1
                ? "<span class=\"tag buy\">LONG</span>"
                : "<span class=\"tag sell\">SHORT</span>";
            string rCls = t.R > 0 ? "pos" : (t.R < 0 ? "neg" : "");
            string pCls = t.Pnl > 0 ? "pos" : (t.Pnl < 0 ? "neg" : "");
            sb.Append("<tr>");
            sb.Append($"<td>{t.Tid}</td><td>{dir}</td>");
            sb.Append($"<td>{t.EntryTime}</td><td>{t.ExitTime}</td>");
            sb.Append($"<td>{t.Entry:0.##}</td><td>{t.Exit:0.##}</td>");
            sb.Append($"<td>{t.Stop:0.##}</td><td>{t.Target:0.##}</td>");
            sb.Append($"<td class=\"{rCls}\">{t.R:+0.000;-0.000;0.000}</td>");
            sb.Append($"<td class=\"{pCls}\">{t.Pnl:+0.00;-0.00;0.00}</td>");
            sb.Append($"<td>{t.Bars}</td><td>{ExitReasons.Describe(t)}</td>");
            sb.Append($"<td style=\"text-align:left;color:#8b949e\">{HttpUtility.HtmlEncode(string.Join(" · ", t.Confluences))}</td>");
            sb.Append("</tr>");
        }

        if (result.Trades.Count == 0)
            sb.Append("<tr><td colspan=\"13\" style=\"text-align:center;color:#8b949e\">没有成交</td></tr>");

        sb.Append("</tbody></table></div></div>");

        // ---- embedded data + charts -------------------------------------
        var candleData = BuildCandleData(ctx, from);
        var tradeData = result.Trades.Where(t => t.EntryIdx >= from)
            .Select(t => new
            {
                e = t.EntryIdx - from,
                x = t.ExitIdx - from,
                d = t.Direction,
                en = Math.Round(t.Entry, 2),
                ex = Math.Round(t.Exit, 2),
                st = Math.Round(t.Stop, 2),
                tg = Math.Round(t.Target, 2),
                r = Math.Round(t.R, 3),
            }).ToList();

        var fvgData = ctx.Fvgs.Where(f => f.Idx >= from)
            .Select(f => new { a = f.StartIdx - from, b = f.Idx - from, k = f.Kind,
                               t = Math.Round(f.Top, 2), bo = Math.Round(f.Bottom, 2),
                               fi = f.FilledIdx >= from ? f.FilledIdx - from : -1 }).ToList();
        var obData = ctx.OrderBlocks.Where(o => o.Idx >= from)
            .Select(o => new { a = o.Idx - from, k = o.Kind,
                               t = Math.Round(o.Top, 2), bo = Math.Round(o.Bottom, 2) }).ToList();
        var liqData = ctx.Liquidity.Where(l => l.Idx >= from)
            .Select(l => new { a = l.Idx - from, p = Math.Round(l.Price, 2), k = l.Kind }).ToList();

        var opts = new JsonSerializerOptions { PropertyNamingPolicy = null };
        string jEq = JsonSerializer.Serialize(new { labels = eqLabels, vals = eqVals.Select(v => Math.Round(v, 2)) }, opts);
        string jCandles = JsonSerializer.Serialize(candleData, opts);
        string jTrades = JsonSerializer.Serialize(tradeData, opts);
        string jFvg = JsonSerializer.Serialize(fvgData, opts);
        string jOb = JsonSerializer.Serialize(obData, opts);
        string jLiq = JsonSerializer.Serialize(liqData, opts);

        sb.Append("<script>");
        sb.Append("const EQ=").Append(jEq).Append(';');
        sb.Append("const CANDLES=").Append(jCandles).Append(';');
        sb.Append("const TRADES=").Append(jTrades).Append(';');
        sb.Append("const FVGS=").Append(jFvg).Append(';');
        sb.Append("const OBS=").Append(jOb).Append(';');
        sb.Append("const LIQS=").Append(jLiq).Append(';');
        sb.Append(@"const CSS={bg:'#0d1117',grid:'#21262d',txt:'#8b949e',green:'#3fb950',red:'#f85149',blue:'#58a6ff',purple:'#bc8cff',yellow:'#d29922'};
function fit(c){const r=c.getBoundingClientRect();const d=window.devicePixelRatio||1;
c.width=r.width*d;c.height=parseInt(c.getAttribute('height'))*d;c.style.height=c.getAttribute('height')+'px';
const x=c.getContext('2d');x.setTransform(d,0,0,d,0,0);return [x,r.width,parseInt(c.getAttribute('height'))];}
function niceTicks(lo,hi,n){const span=hi-lo;const step=Math.pow(10,Math.floor(Math.log10(span/n)));
const err=span/n/step;const mult=err>=7.5?10:err>=3.5?5:err>=1.5?2:1;const s=step*mult;const out=[];
for(let v=Math.ceil(lo/s)*s;v<=hi;v+=s)out.push(v);return out;}

function drawEquity(){const c=document.getElementById('equity');if(!c)return;
const [g,W,H]=fit(c);const pad={l:64,r:16,t:14,b:26};
const vals=EQ.vals;const lo=Math.min(...vals),hi=Math.max(...vals);
const span=hi-lo||1;const y0=pad.t,y1=H-pad.b;const x0=pad.l,x1=W-pad.r;
g.clearRect(0,0,W,H);
const ty=niceTicks(lo,hi,5);
g.font='11px sans-serif';g.fillStyle=CSS.txt;g.strokeStyle=CSS.grid;g.lineWidth=1;
ty.forEach(v=>{const y=y1-(v-lo)/span*(y1-y0);g.beginPath();g.moveTo(x0,y);g.lineTo(x1,y);g.stroke();
g.textAlign='right';g.fillText(v.toFixed(0),x0-8,y+4);});
const n=vals.length;const X=i=>x0+(n<=1?0:i/(n-1)*(x1-x0));const Y=v=>y1-(v-lo)/span*(y1-y0);
g.beginPath();g.moveTo(X(0),Y(vals[0]));
for(let i=1;i<n;i++)g.lineTo(X(i),Y(vals[i]));
g.strokeStyle=CSS.blue;g.lineWidth=1.6;g.stroke();
g.lineTo(X(n-1),y1);g.lineTo(X(0),y1);g.closePath();
const grad=g.createLinearGradient(0,y0,0,y1);grad.addColorStop(0,'rgba(88,166,255,.25)');
grad.addColorStop(1,'rgba(88,166,255,0)');g.fillStyle=grad;g.fill();
const t0=EQ.labels[0],t1=EQ.labels[n-1];
g.fillStyle=CSS.txt;g.textAlign='left';g.fillText(t0,x0,H-8);g.textAlign='right';g.fillText(t1,x1,H-8);}

function drawCandles(){const c=document.getElementById('candles');if(!c)return;
const [g,W,H]=fit(c);const pad={l:8,r:64,t:12,b:24};
const n=CANDLES.length;if(!n)return;
const lo=Math.min(...CANDLES.map(k=>k.l)),hi=Math.max(...CANDLES.map(k=>k.h));
const span=hi-lo||1;const x0=pad.l,x1=W-pad.r,y0=pad.t,y1=H-pad.b;
g.clearRect(0,0,W,H);
const bw=Math.max(1,(x1-x0)/n*0.62);const cx=i=>x0+(i+0.5)/n*(x1-x0);
const Y=v=>y1-(v-lo)/span*(y1-y0);
g.font='11px sans-serif';g.fillStyle=CSS.txt;g.strokeStyle=CSS.grid;g.lineWidth=1;
niceTicks(lo,hi,6).forEach(v=>{const y=Y(v);g.beginPath();g.moveTo(x0,y);g.lineTo(x1,y);g.stroke();
g.textAlign='left';g.fillText(v.toFixed(0),x1+8,y+4);});
// FVGs
FVGS.forEach(f=>{const yt=Y(f.t),yb=Y(f.bo);
g.fillStyle=f.k==='bull'?'rgba(63,185,80,.10)':'rgba(248,81,73,.10)';
g.fillRect(cx(f.a),yt,cx(f.b)-cx(f.a),yb-yt);});
// order blocks
OBS.forEach(o=>{const yt=Y(o.t),yb=Y(o.bo);
g.strokeStyle=o.k==='bull'?'rgba(63,185,80,.55)':'rgba(248,81,73,.55)';
g.setLineDash([3,3]);g.strokeRect(cx(o.a),yt,cx(o.a+4)-cx(o.a),yb-yt);g.setLineDash([]);});
// liquidity levels
LIQS.forEach(l=>{g.strokeStyle='rgba(210,153,34,.28)';g.beginPath();
g.moveTo(cx(l.a),Y(l.p));g.lineTo(x1,Y(l.p));g.stroke();});
// candles
CANDLES.forEach((k,i)=>{const up=k.c>=k.o;g.strokeStyle=up?CSS.green:CSS.red;
g.fillStyle=up?CSS.green:CSS.red;const x=cx(i);
g.beginPath();g.moveTo(x,Y(k.h));g.lineTo(x,Y(k.l));g.stroke();
g.fillRect(x-bw/2,Math.min(Y(k.o),Y(k.c)),bw,Math.max(1,Math.abs(Y(k.o)-Y(k.c))));});
// trades
TRADES.forEach(t=>{const x=cx(t.e);const col=t.d===1?CSS.green:CSS.red;
g.fillStyle=col;g.beginPath();
if(t.d===1){g.moveTo(x,Y(t.en)-9);g.lineTo(x-5,Y(t.en)+1);g.lineTo(x+5,Y(t.en)+1);}
else{g.moveTo(x,Y(t.en)+9);g.lineTo(x-5,Y(t.en)-1);g.lineTo(x+5,Y(t.en)-1);}
g.closePath();g.fill();
g.strokeStyle=col;g.globalAlpha=.45;g.setLineDash([2,3]);
g.beginPath();g.moveTo(x,Y(t.st));g.lineTo(x,Y(t.en));g.stroke();
g.beginPath();g.moveTo(x,Y(t.en));g.lineTo(x,Y(t.tg));g.stroke();
g.globalAlpha=1;g.setLineDash([]);
g.fillRect(cx(t.x)-3,Y(t.ex)-3,6,6);});}

drawEquity();drawCandles();window.addEventListener('resize',()=>{drawEquity();drawCandles();});
");
        sb.Append("</script></body></html>");

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    private static (List<string> Labels, List<double> Vals) Downsample(DateTime[] times, double[] equity, int max)
    {
        int n = equity.Length;
        if (n <= max)
            return (times.Select(t => t.ToString("MM-dd HH:mm")).ToList(), equity.ToList());

        var labels = new List<string>(max);
        var vals = new List<double>(max);
        int step = (int)Math.Ceiling((double)n / max);
        for (int i = 0; i < n; i += step)
        {
            labels.Add(times[i].ToString("MM-dd HH:mm"));
            vals.Add(equity[i]);
        }
        if (vals[^1] != equity[^1])
        {
            labels.Add(times[^1].ToString("MM-dd HH:mm"));
            vals.Add(equity[^1]);
        }
        return (labels, vals);
    }

    private static List<object> BuildCandleData(IctContext ctx, int from)
    {
        var list = new List<object>(ctx.N - from);
        for (int i = from; i < ctx.N; i++)
        {
            list.Add(new
            {
                o = Math.Round(ctx.O[i], 2),
                h = Math.Round(ctx.H[i], 2),
                l = Math.Round(ctx.L[i], 2),
                c = Math.Round(ctx.C[i], 2),
            });
        }
        return list;
    }
}
