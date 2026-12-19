"""Single-file HTML report: stat cards, equity curve, ICT chart, trade log."""

from __future__ import annotations

import json
import math
import os
from datetime import datetime, timezone

import numpy as np

from .backtest import Result, Trade
from .config import RunConfig, StrategyConfig
from .ict import ICTContext
from .metrics import Metrics, drawdown_series, trades_by_month

# ---------------------------------------------------------------------------
# formatting helpers
# ---------------------------------------------------------------------------
def pct(v: float, digits: int = 2) -> str:
    return f"{v * 100:,.{digits}f}%"


def money(v: float, digits: int = 2) -> str:
    return f"{v:,.{digits}f}"


def num(v: float, digits: int = 2) -> str:
    if not math.isfinite(v):
        return "∞"
    return f"{v:,.{digits}f}"


def _sign_class(v: float) -> str:
    return "up" if v > 0 else ("down" if v < 0 else "flat")


# ---------------------------------------------------------------------------
# payload
# ---------------------------------------------------------------------------
def _ms(index) -> list[int]:
    """Epoch milliseconds for any pandas datetime resolution (s/ms/us/ns)."""
    try:
        return index.as_unit("ms").asi8.tolist()
    except AttributeError:  # pragma: no cover - older pandas
        return (index.astype("int64") // 1_000_000).tolist()


def build_payload(
    ctx: ICTContext,
    result: Result,
    metrics: Metrics,
    run: RunConfig,
    strategy_cfg: StrategyConfig,
) -> dict:
    n = ctx.n
    keep_from = max(0, n - 900)

    fvgs = [
        [f.start_idx, f.filled_idx if f.filled_idx >= 0 else n - 1, round(f.top, 4), round(f.bottom, 4), f.kind]
        for f in ctx.fvgs
        if f.idx >= keep_from
    ]
    obs = [
        [ob.idx, ob.mitigated_idx if ob.mitigated_idx >= 0 else min(n - 1, ob.idx + 120), round(ob.top, 4), round(ob.bottom, 4), ob.kind]
        for ob in ctx.order_blocks
        if ob.idx >= keep_from
    ]
    liq = []
    for l in ctx.liquidity:
        if l.idx < keep_from:
            continue
        end = l.swept_idx if l.swept_idx >= 0 else n - 1
        liq.append([l.idx, end, round(l.price, 4), l.kind, l.source])

    events = [
        [e.idx, e.kind, e.direction, round(e.displacement, 2)]
        for e in ctx.events
        if e.idx >= keep_from
    ]
    sweeps = [
        [s.idx, s.liq.kind, s.liq.source, round(s.depth, 2)]
        for s in ctx.sweeps
        if s.idx >= keep_from
    ]

    trades = [
        [
            t.tid,
            t.direction,
            t.entry_idx,
            t.exit_idx,
            round(t.entry, 4),
            round(t.exit, 4),
            round(t.stop, 4),
            round(t.target, 4),
            round(t.r, 3),
            round(t.pnl, 2),
            t.exit_reason,
        ]
        for t in result.trades
    ]

    eq = np.round(result.equity, 2)
    dd = np.round(drawdown_series(result.equity) * 100, 3)

    payload = {
        "meta": {
            "symbol": run.symbol,
            "interval": run.interval,
            "source": str(ctx.df.attrs.get("source", "")),
            "bars": n,
            "start": str(ctx.t[0]),
            "end": str(ctx.t[-1]),
            "seed": run.seed,
            "equity0": result.initial_equity,
            "sessions": list(strategy_cfg.sessions),
            "ote": [strategy_cfg.ote_low, strategy_cfg.ote_high],
        },
        "candles": {
            "t": _ms(ctx.t),
            "o": np.round(ctx.o, 4).tolist(),
            "h": np.round(ctx.h, 4).tolist(),
            "l": np.round(ctx.l, 4).tolist(),
            "c": np.round(ctx.c, 4).tolist(),
            "v": np.round(ctx.v, 2).tolist(),
        },
        "fvgs": fvgs,
        "obs": obs,
        "liq": liq,
        "events": events,
        "sweeps": sweeps,
        "trades": trades,
        "equity": eq.tolist(),
        "dd": dd.tolist(),
        "stats": {
            "total_return": metrics.total_return,
            "max_dd": metrics.max_dd,
            "win_rate": metrics.win_rate,
            "trades": metrics.trades,
        },
    }
    return payload


# ---------------------------------------------------------------------------
# html fragments
# ---------------------------------------------------------------------------
def _cards(m: Metrics) -> str:
    items = [
        ("总收益", pct(m.total_return), _sign_class(m.total_return), f"期末 {money(m.final)} USDT"),
        ("年化收益", pct(m.cagr), _sign_class(m.cagr), f"{m.bars} 根 K 线"),
        ("最大回撤", pct(m.max_dd), "down", f"最长水下 {m.dd_bars} 根"),
        ("夏普比率", num(m.sharpe), _sign_class(m.sharpe), f"Sortino {num(m.sortino)}"),
        ("胜率", pct(m.win_rate, 1), _sign_class(m.win_rate - 0.5), f"{m.wins} 胜 / {m.losses} 负"),
        ("盈亏比", num(m.profit_factor), _sign_class(m.profit_factor - 1), f"平均 {num(m.avg_r)} R"),
        ("交易数", str(m.trades), "flat", f"持仓时间 {pct(m.exposure, 1)}"),
        ("期望R", num(m.avg_r), _sign_class(m.avg_r), f"最好 {num(m.best_r)} / 最差 {num(m.worst_r)}"),
    ]
    out = []
    for label, value, cls, sub in items:
        out.append(
            f'<div class="card"><div class="card-label">{label}</div>'
            f'<div class="card-value {cls}">{value}</div>'
            f'<div class="card-sub">{sub}</div></div>'
        )
    return "\n".join(out)


def _trades_table(trades: list[Trade], limit: int = 200) -> str:
    if not trades:
        return '<p class="muted">没有成交记录。</p>'
    rows = []
    for t in trades[-limit:][::-1]:
        side = "多" if t.direction == 1 else "空"
        side_cls = "up" if t.direction == 1 else "down"
        conf = " · ".join(t.confluences)
        rows.append(
            "<tr>"
            f"<td class='mono'>{t.tid}</td>"
            f"<td class='{side_cls}'>{side}</td>"
            f"<td class='mono'>{t.entry_time[5:16]}</td>"
            f"<td class='mono'>{money(t.entry)}</td>"
            f"<td class='mono muted'>{money(t.stop)}</td>"
            f"<td class='mono muted'>{money(t.target)}</td>"
            f"<td class='mono'>{money(t.exit)}</td>"
            f"<td class='mono {_sign_class(t.r)}'>{t.r:+.2f}R</td>"
            f"<td class='mono {_sign_class(t.pnl)}'>{t.pnl:+,.2f}</td>"
            f"<td class='mono'>{t.bars}</td>"
            f"<td><span class='tag'>{t.exit_reason}</span> {conf}</td>"
            "</tr>"
        )
    head = (
        "<div class='table-wrap'><table class='trades'>"
        "<thead><tr><th>#</th><th>方向</th><th>入场时间</th><th>入场</th><th>止损</th>"
        "<th>目标</th><th>出场</th><th>R</th><th>盈亏</th><th>持仓</th><th>共振 / 离场</th></tr></thead>"
        "<tbody>" + "".join(rows) + "</tbody></table></div>"
    )
    return head


def _monthly_table(equity: np.ndarray, index, trades: list[Trade]) -> str:
    import pandas as pd

    s = pd.Series(equity, index=index)
    monthly = s.resample("ME").last()
    counts = trades_by_month(trades)
    if monthly.empty:
        return ""
    rows = []
    prev = float(s.iloc[0])
    for ts, val in monthly.items():
        ret = float(val / prev - 1.0) if prev else 0.0
        key = ts.strftime("%Y-%m")
        rows.append(
            f"<tr><td class='mono'>{key}</td>"
            f"<td class='mono {_sign_class(ret)}'>{pct(ret)}</td>"
            f"<td class='mono'>{money(float(val))}</td>"
            f"<td class='mono'>{counts.get(key, 0)}</td></tr>"
        )
        prev = float(val)
    return (
        "<div class='table-wrap'><table class='trades'><thead><tr>"
        "<th>月份</th><th>收益</th><th>期末权益</th><th>交易数</th></tr></thead><tbody>"
        + "".join(rows)
        + "</tbody></table></div>"
    )


def _funnel(ctx: ICTContext, result: Result, m: Metrics) -> str:
    stats = ctx.stats()
    counts = [
        ("流动性扫描 (Sweep)", stats["sweeps"]),
        ("结构突破 (BOS/MSS)", stats["events"]),
        ("失衡 (FVG)", stats["fvgs"]),
        ("订单块 (OB)", stats["order_blocks"]),
        ("挂单 (订单)", result.orders_created),
        ("成交 (交易)", len(result.trades)),
    ]
    peak = max(c[1] for c in counts) or 1
    bars = []
    for label, value in counts:
        width = max(2.0, value / peak * 100)
        bars.append(
            f"<div class='funnel-row'><span class='funnel-label'>{label}</span>"
            f"<span class='funnel-bar'><i style='width:{width:.1f}%'></i></span>"
            f"<span class='funnel-value mono'>{value}</span></div>"
        )
    rej = ""
    if result.rejected:
        rows = "".join(
            f"<span class='pill'>{k} × {v}</span>" for k, v in sorted(result.rejected.items(), key=lambda kv: -kv[1])
        )
        rej = f"<div class='pills'>{rows}</div>"
    return "".join(bars) + rej


def _legend() -> str:
    items = [
        ("sw", "看涨 FVG"),
        ("sr", "看跌 FVG"),
        ("ob", "订单块"),
        ("lq", "流动性池"),
        ("en", "入场"),
        ("ex", "出场"),
    ]
    classes = {"sw": "lg-bull", "sr": "lg-bear", "ob": "lg-ob", "lq": "lg-liq", "en": "lg-entry", "ex": "lg-exit"}
    return "".join(f"<span class='legend-item'><i class='{classes[k]}'></i>{label}</span>" for k, label in items)


# ---------------------------------------------------------------------------
# template
# ---------------------------------------------------------------------------
CSS = """
:root{
  --bg:#080b12; --panel:#0e1420; --panel2:#111a29; --line:#1e2b3f;
  --txt:#e6edf7; --muted:#8296b0; --up:#2ee6a8; --down:#ff5c7a;
  --accent:#4cc9ff; --gold:#f5c451; --bear:#ff8fb1;
}
*{box-sizing:border-box}
body{margin:0;background:radial-gradient(1200px 600px at 20% -10%,#12203a 0%,var(--bg) 55%) fixed;
  color:var(--txt);font-family:"Segoe UI","Microsoft YaHei",system-ui,sans-serif;font-size:14px}
.mono{font-family:"JetBrains Mono","Cascadia Mono",Consolas,monospace;font-variant-numeric:tabular-nums}
.up{color:var(--up)} .down{color:var(--down)} .flat{color:var(--txt)}
.muted{color:var(--muted)}
header{padding:26px 28px 10px;max-width:1480px;margin:0 auto}
h1{margin:0;font-size:22px;letter-spacing:.5px;font-weight:600}
h1 span{color:var(--accent)}
.sub{margin-top:6px;color:var(--muted);font-size:12.5px}
.sub b{color:var(--txt);font-weight:500}
main{max-width:1480px;margin:0 auto;padding:0 28px 60px}
.cards{display:grid;grid-template-columns:repeat(8,minmax(0,1fr));gap:10px;margin:18px 0 6px}
@media (max-width:1200px){.cards{grid-template-columns:repeat(4,1fr)}}
@media (max-width:700px){.cards{grid-template-columns:repeat(2,1fr)}}
.card{background:linear-gradient(180deg,var(--panel2),var(--panel));border:1px solid var(--line);
  border-radius:10px;padding:12px 13px;min-height:86px}
.card-label{color:var(--muted);font-size:11.5px;letter-spacing:.6px}
.card-value{font-size:21px;font-weight:600;margin-top:6px;font-variant-numeric:tabular-nums}
.card-sub{color:var(--muted);font-size:11px;margin-top:6px}
.panel{background:linear-gradient(180deg,rgba(18,26,41,.9),rgba(12,18,29,.9));border:1px solid var(--line);
  border-radius:12px;padding:16px 18px 18px;margin-top:14px}
.panel h2{margin:0 0 12px;font-size:14px;font-weight:600;letter-spacing:.4px;color:#cfdcec}
.hint{color:var(--muted);font-weight:400;font-size:11.5px;margin-left:8px}
canvas{display:block;width:100%}
#chart{height:560px;cursor:crosshair}
#equity{height:220px}
.chart-wrap{position:relative}
.tip{position:absolute;pointer-events:none;background:rgba(8,12,20,.94);border:1px solid var(--line);
  border-radius:8px;padding:8px 10px;font-size:11.5px;line-height:1.55;color:var(--txt);display:none;
  box-shadow:0 8px 24px rgba(0,0,0,.5);white-space:nowrap;z-index:5}
.toolbar{display:flex;gap:8px;align-items:center;flex-wrap:wrap;margin-bottom:10px}
button{background:#16233a;color:var(--txt);border:1px solid var(--line);border-radius:7px;
  padding:5px 11px;font-size:12px;cursor:pointer;transition:.15s}
button:hover{background:#1d2f4d;border-color:#2b4463}
button.active{background:#173a52;border-color:var(--accent);color:#dff6ff}
select{background:#16233a;color:var(--txt);border:1px solid var(--line);border-radius:7px;
  padding:5px 8px;font-size:12px;max-width:340px}
.table-wrap{overflow:auto;max-height:520px;border:1px solid var(--line);border-radius:10px}
table{border-collapse:collapse;width:100%;font-size:12px}
th{position:sticky;top:0;background:#152135;color:var(--muted);font-weight:500;text-align:left;
  padding:8px 10px;border-bottom:1px solid var(--line);white-space:nowrap;z-index:2}
td{padding:7px 10px;border-bottom:1px solid rgba(30,43,63,.55);white-space:nowrap}
tbody tr:hover{background:rgba(76,201,255,.05)}
.tag{display:inline-block;background:#1a2a42;border:1px solid #263d5c;border-radius:5px;
  padding:1px 6px;font-size:10.5px;color:#9fc4e8}
.funnel-row{display:grid;grid-template-columns:190px 1fr 70px;align-items:center;gap:12px;margin:7px 0}
.funnel-label{color:var(--muted);font-size:12px}
.funnel-bar{background:#101b2b;border-radius:6px;height:9px;overflow:hidden;border:1px solid #17263c}
.funnel-bar i{display:block;height:100%;background:linear-gradient(90deg,#2ee6a8,#4cc9ff);border-radius:6px}
.funnel-value{text-align:right;color:#cfe6ff}
.pills{display:flex;flex-wrap:wrap;gap:6px;margin-top:12px}
.pill{background:#131f31;border:1px solid var(--line);border-radius:20px;padding:3px 10px;
  font-size:11px;color:#9db2cc}
.legend{display:flex;gap:16px;flex-wrap:wrap;margin:2px 0 8px;font-size:11.5px;color:var(--muted)}
.legend-item{display:flex;align-items:center;gap:6px}
.legend-item i{width:12px;height:9px;border-radius:2px;display:inline-block;border:1px solid}
.lg-bull{background:rgba(46,230,168,.25);border-color:#2ee6a8}
.lg-bear{background:rgba(255,92,122,.25);border-color:#ff5c7a}
.lg-ob{background:rgba(245,196,81,.22);border-color:#f5c451}
.lg-liq{background:transparent;border-top:1px dashed #8296b0;border-radius:0;height:0;margin-top:4px}
.lg-entry{background:#4cc9ff;border-color:#4cc9ff;width:8px;height:8px;border-radius:50%}
.lg-exit{background:#e6edf7;border-color:#e6edf7;width:8px;height:8px;border-radius:1px}
.grid2{display:grid;grid-template-columns:1.25fr 1fr;gap:14px}
@media (max-width:1000px){.grid2{grid-template-columns:1fr}}
footer{max-width:1480px;margin:0 auto;padding:10px 28px 40px;color:#5c718c;font-size:11.5px;line-height:1.8}
code{background:#131f31;border:1px solid var(--line);border-radius:4px;padding:1px 5px;font-size:11.5px}
"""

JS = r"""
(function(){
const DATA = __PAYLOAD__;
const C = DATA.candles;
const N = C.c.length;
const X = DATA;
const PX = (function(){
  const p = C.c[N-1] || 1;
  if (p >= 1000) return 1;
  if (p >= 10) return 2;
  if (p >= 1) return 3;
  return 5;
})();
function fmtP(v){ return v.toLocaleString('en-US',{minimumFractionDigits:PX,maximumFractionDigits:PX}); }
function fmtN(v,d){ return v.toLocaleString('en-US',{minimumFractionDigits:d,maximumFractionDigits:d}); }
function fmtVol(v){ return v>=1000? (v/1000).toFixed(1)+'k' : v.toFixed(0); }
function fmtTime(ms){ const d=new Date(ms); const p=n=>String(n).padStart(2,'0');
  return `${p(d.getMonth()+1)}/${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}`; }

function fit(cv){
  const dpr = window.devicePixelRatio || 1;
  const w = cv.clientWidth, h = cv.clientHeight;
  if (cv.width !== Math.round(w*dpr) || cv.height !== Math.round(h*dpr)){
    cv.width = Math.round(w*dpr); cv.height = Math.round(h*dpr);
  }
  const g = cv.getContext('2d');
  g.setTransform(dpr,0,0,dpr,0,0);
  return {g,w,h};
}

// ---------------- price chart ----------------
const chart = {cv:document.getElementById('chart'), start:Math.max(0,N-200), count:Math.min(200,N),
               hover:-1, dragging:false, dragX:0, dragStart:0};
const tip = document.getElementById('tip');

function drawChart(){
  const {g,w,h} = fit(chart.cv);
  g.clearRect(0,0,w,h);
  const padL=8, padR=70, padT=14, padB=26;
  const s = Math.max(0, Math.min(chart.start, N-1));
  const cnt = Math.max(20, Math.min(chart.count, N));
  const e = Math.min(N, s+cnt);
  chart.start = Math.min(s, N-cnt);

  let lo=Infinity, hi=-Infinity;
  for(let i=s;i<e;i++){ if(C.l[i]<lo) lo=C.l[i]; if(C.h[i]>hi) hi=C.h[i]; }
  if(!isFinite(lo)||!isFinite(hi)){ return; }
  const padRange=(hi-lo)*0.07 || hi*0.01;
  lo-=padRange; hi+=padRange;
  const plotW = w-padL-padR, plotH = h-padT-padB;
  const bw = plotW/(e-s);
  const xAt = i => padL + (i-s+0.5)*bw;
  const yAt = p => padT + (hi-p)/(hi-lo)*plotH;

  // grid + price axis
  g.font='11px Consolas,monospace';
  g.textBaseline='middle';
  for(let k=0;k<=5;k++){
    const y = padT + plotH*k/5;
    g.strokeStyle='rgba(30,43,63,.65)'; g.lineWidth=1;
    g.beginPath(); g.moveTo(padL,y); g.lineTo(w-padR,y); g.stroke();
    const price = hi-(hi-lo)*k/5;
    g.fillStyle='#6d829e'; g.textAlign='left';
    g.fillText(fmtP(price), w-padR+8, y);
  }

  // FVG boxes
  for(const f of X.fvgs){
    const [a,b0,top,bot,kind]=f;
    const b = Math.min(b0, a+110);
    if(b<s||a>=e) continue;
    const x0=xAt(Math.max(a,s))-bw*0.5, x1=xAt(Math.min(b,e-1))+bw*0.5;
    g.fillStyle = kind==='bull' ? 'rgba(46,230,168,.07)' : 'rgba(255,92,122,.07)';
    g.fillRect(x0, yAt(top), Math.max(1,x1-x0), Math.max(1,yAt(bot)-yAt(top)));
    g.strokeStyle = kind==='bull' ? 'rgba(46,230,168,.38)' : 'rgba(255,92,122,.38)';
    g.lineWidth=1; g.strokeRect(x0, yAt(top), Math.max(1,x1-x0), Math.max(1,yAt(bot)-yAt(top)));
  }
  // order blocks
  for(const o of X.obs){
    const [a,b0,top,bot,kind]=o;
    const b = Math.min(b0, a+70);
    if(b<s||a>=e) continue;
    const x0=xAt(Math.max(a,s))-bw*0.5, x1=xAt(Math.min(b,e-1))+bw*0.5;
    g.fillStyle='rgba(245,196,81,.06)';
    g.fillRect(x0,yAt(top),Math.max(1,x1-x0),Math.max(1,yAt(bot)-yAt(top)));
    g.setLineDash([3,3]);
    g.strokeStyle='rgba(245,196,81,.34)';
    g.strokeRect(x0,yAt(top),Math.max(1,x1-x0),Math.max(1,yAt(bot)-yAt(top)));
    g.setLineDash([]);
  }
    // liquidity levels
    for(const q of X.liq){
    const [a,b,price,kind,src]=q;
    if(b<s||a>=e) continue;
    if(price<lo||price>hi) continue;
    const x0=xAt(Math.max(a,s)), x1=xAt(Math.min(b,e-1));
    if(x1-x0 < 6) continue;
    const col = kind==='high' ? 'rgba(255,143,177,.16)' : 'rgba(76,201,255,.16)';
    g.strokeStyle=col; g.lineWidth=1; g.setLineDash([2,4]);
    g.beginPath(); g.moveTo(x0,yAt(price)); g.lineTo(Math.max(x0+1,x1),yAt(price)); g.stroke();
    g.setLineDash([]);
    if((src.indexOf('pd')===0||src.indexOf('asia')===0) && x1-x0 > 30){
      g.fillStyle = kind==='high' ? 'rgba(255,143,177,.60)' : 'rgba(76,201,255,.60)';
      g.textAlign='left'; g.font='9px Consolas,monospace';
      g.fillText(src.toUpperCase(), x0+3, yAt(price)-6);
    }
  }

  // candles
  const bodyW = Math.max(1, Math.min(bw*0.66, 14));
  for(let i=s;i<e;i++){
    const o=C.o[i], c=C.c[i], hh=C.h[i], ll=C.l[i];
    const up = c>=o;
    const col = up ? '#2ee6a8' : '#ff5c7a';
    const x = xAt(i);
    g.strokeStyle=col; g.lineWidth=Math.max(1,Math.min(bw*0.12,1.4));
    g.beginPath(); g.moveTo(x, yAt(hh)); g.lineTo(x, yAt(ll)); g.stroke();
    const y1=yAt(Math.max(o,c)), y2=yAt(Math.min(o,c));
    g.fillStyle=col;
    g.fillRect(x-bodyW/2, y1, bodyW, Math.max(1, y2-y1));
  }

  // trades
  for(const t of X.trades){
    const [tid,dir,ei,xi,entry,exit,stop,target,r,pnl,reason]=t;
    if(xi<s||ei>=e) continue;
    const x0=xAt(ei), x1=xAt(Math.max(ei,Math.min(xi,e-1)));
    // stop / target lines
    g.setLineDash([4,4]); g.lineWidth=1;
    g.strokeStyle='rgba(255,92,122,.55)';
    g.beginPath(); g.moveTo(x0,yAt(stop)); g.lineTo(x1,yAt(stop)); g.stroke();
    g.strokeStyle='rgba(46,230,168,.55)';
    g.beginPath(); g.moveTo(x0,yAt(target)); g.lineTo(x1,yAt(target)); g.stroke();
    g.setLineDash([]);
    // entry marker
    const ey=yAt(entry), ey2=ey + (dir===1? 10 : -10);
    g.fillStyle='#4cc9ff';
    g.beginPath();
    g.moveTo(x0,ey); g.lineTo(x0-4.5,ey2); g.lineTo(x0+4.5,ey2); g.closePath(); g.fill();
    // exit marker
    g.fillStyle='#e6edf7';
    g.fillRect(x1-3, yAt(exit)-3, 6, 6);
    if(r>=2){ g.fillStyle='rgba(46,230,168,.9)'; g.font='9px Consolas'; g.textAlign='center';
      g.fillText('+'+r.toFixed(1)+'R', x1, yAt(exit)-9); }
  }

  // time axis
  g.fillStyle='#6d829e'; g.textAlign='center'; g.font='10.5px Consolas,monospace';
  const ticks=6;
  for(let k=0;k<=ticks;k++){
    const i=Math.min(e-1, Math.round(s+(e-1-s)*k/ticks));
    g.textAlign = k===0 ? 'left' : (k===ticks ? 'right' : 'center');
    const xx = k===0 ? xAt(i)-bw*0.5 : (k===ticks ? xAt(i)+bw*0.5 : xAt(i));
    g.fillText(fmtTime(C.t[i]), xx, h-padB/2-2);
  }

  // crosshair
  if(chart.hover>=s && chart.hover<e){
    const i=chart.hover, x=xAt(i);
    g.strokeStyle='rgba(140,170,205,.35)'; g.setLineDash([3,3]); g.lineWidth=1;
    g.beginPath(); g.moveTo(x,padT); g.lineTo(x,h-padB); g.stroke();
    g.beginPath(); g.moveTo(padL,yAt(C.c[i])); g.lineTo(w-padR,yAt(C.c[i])); g.stroke();
    g.setLineDash([]);
    g.fillStyle='rgba(76,201,255,.9)';
    const yl=yAt(C.c[i]);
    g.fillRect(w-padR+4, yl-9, 62, 18);
    g.fillStyle='#04121c'; g.textAlign='left'; g.font='11px Consolas,monospace';
    g.fillText(fmtP(C.c[i]), w-padR+8, yl);
  }
  chart._geo = {s,e,bw,padL,padR,xAt,yAt,plotH,padT,padB,w,h};
}

function showTip(i){
  if(!chart._geo) return;
  const {xAt,padT,w}=chart._geo;
  const evs = X.events.filter(v=>v[0]===i).map(v=>(v[1]==='MSS'?'<span style="color:#f5c451">MSS</span>':'<span style="color:#7fd6ff">BOS</span>')+` ${v[2]>0?'↑':'↓'} ${v[3]}×ATR`);
  const sws = X.sweeps.filter(v=>v[0]===i).map(v=>`<span style="color:#ff8fb1">扫单</span> ${v[2]} (${v[3]}×ATR)`);
  const trs = X.trades.filter(v=>v[2]===i||v[3]===i).map(v=>`<span style="color:#4cc9ff">${v[2]===i?'开仓':'平仓'}</span> ${fmtP(v[2]===i?v[4]:v[5])}`);
  const o=C.o[i],h=C.h[i],l=C.l[i],c=C.c[i];
  const up = c>=o;
  tip.innerHTML =
    `<div class="mono" style="color:#8296b0">${fmtTime(C.t[i])}</div>` +
    `<div class="mono">O <b>${fmtP(o)}</b> H <b>${fmtP(h)}</b></div>` +
    `<div class="mono">L <b>${fmtP(l)}</b> C <b class="${up?'up':'down'}">${fmtP(c)}</b></div>` +
    `<div class="mono" style="color:#8296b0">量 ${fmtVol(C.v[i])}</div>` +
    (sws.length? `<div style="margin-top:4px">${sws.join('<br>')}</div>`:'') +
    (evs.length? `<div style="margin-top:4px">${evs.join('<br>')}</div>`:'') +
    (trs.length? `<div style="margin-top:4px">${trs.join('<br>')}</div>`:'');
  const x = xAt(i);
  tip.style.display='block';
  const tw = tip.offsetWidth, th = tip.offsetHeight;
  tip.style.left = (x + 16 + tw > w ? x - tw - 16 : x + 16) + 'px';
  tip.style.top = (padT + 6) + 'px';
}

chart.cv.addEventListener('mousemove', ev=>{
  const geo = chart._geo; if(!geo) return;
  if(chart.dragging){
    const dx = ev.clientX - chart.dragX;
    const shift = Math.round(-dx/geo.bw);
    chart.start = Math.max(0, Math.min(N-chart.count, chart.dragStart+shift));
    drawChart(); return;
  }
  const rect = chart.cv.getBoundingClientRect();
  const mx = ev.clientX-rect.left;
  const i = Math.floor((mx-geo.padL)/geo.bw)+geo.s;
  if(i>=geo.s && i<geo.e){ chart.hover=i; drawChart(); showTip(i); }
  else { chart.hover=-1; tip.style.display='none'; drawChart(); }
});
chart.cv.addEventListener('mouseleave', ()=>{ chart.hover=-1; tip.style.display='none'; drawChart(); });
chart.cv.addEventListener('mousedown', ev=>{
  chart.dragging=true; chart.dragX=ev.clientX; chart.dragStart=chart.start;
  chart.cv.style.cursor='grabbing';
});
window.addEventListener('mouseup', ()=>{ chart.dragging=false; chart.cv.style.cursor='crosshair'; });
chart.cv.addEventListener('wheel', ev=>{
  ev.preventDefault();
  const geo=chart._geo; if(!geo) return;
  const rect=chart.cv.getBoundingClientRect();
  const mx=ev.clientX-rect.left;
  const frac=Math.max(0,Math.min(1,(mx-geo.padL)/(geo.w-geo.padL-geo.padR)));
  const anchor = chart.start + frac*chart.count;
  const factor = ev.deltaY>0 ? 1.18 : 1/1.18;
  const newCount = Math.max(40, Math.min(N, Math.round(chart.count*factor)));
  chart.count = newCount;
  chart.start = Math.max(0, Math.min(N-newCount, Math.round(anchor - frac*newCount)));
  drawChart();
}, {passive:false});

function focusLastTrade(){
  chart.count = Math.min(N, 200);
  if(!X.trades.length){ chart.start = Math.max(0, N-chart.count); return; }
  const entryIdx = X.trades[X.trades.length-1][2];
  chart.start = Math.max(0, Math.min(N-chart.count, entryIdx - Math.round(chart.count*0.55)));
}

document.querySelectorAll('[data-zoom]').forEach(btn=>{
  btn.addEventListener('click', ()=>{
    const v = btn.getAttribute('data-zoom');
    document.querySelectorAll('[data-zoom]').forEach(b=>b.classList.remove('active'));
    btn.classList.add('active');
    if(v==='all'){ chart.count=N; chart.start=0; }
    else if(v==='last'){ focusLastTrade(); }
    else { chart.count=Math.min(N,parseInt(v,10)); chart.start=Math.max(0,N-chart.count); }
    drawChart();
  });
});
document.querySelectorAll('[data-zoom="last"]').forEach(b=>b.classList.add('active'));

const jump = document.getElementById('jump');
if(jump){
  jump.addEventListener('change', ()=>{
    const v = parseInt(jump.value,10);
    if(!isFinite(v)) return;
    const t = X.trades.find(t=>t[0]===v);
    if(!t) return;
    chart.count = Math.min(N, 150);
    chart.start = Math.max(0, Math.min(N-chart.count, t[2]-Math.round(chart.count*0.6)));
    drawChart();
  });
}

// ---------------- equity chart ----------------
function drawEquity(){
  const cv=document.getElementById('equity');
  const {g,w,h}=fit(cv);
  g.clearRect(0,0,w,h);
  const padL=8,padR=70,padT=12,padB=22;
  const eq=X.equity, dd=X.dd;
  let lo=Math.min(...eq), hi=Math.max(...eq);
  const pad=(hi-lo)*0.08||1; lo-=pad; hi+=pad;
  const plotW=w-padL-padR, plotH=h-padT-padB;
  const xAt=i=>padL+i/(N-1)*plotW;
  const yAt=v=>padT+(hi-v)/(hi-lo)*plotH;

  // drawdown shading
  const dmax = Math.min(...dd, -1e-9);
  for(let i=0;i<N-1;i++){
    if(dd[i]<0){
      const x0=xAt(i), x1=xAt(i+1);
      const yy = padT + (hi-eq[i])/(hi-lo)*plotH;
      const hh = Math.abs(dd[i]/100)*plotH*0.9;
      g.fillStyle='rgba(255,92,122,.10)';
      g.fillRect(x0, yy, Math.max(1,x1-x0), hh);
    }
  }
  // equity line
  g.beginPath();
  for(let i=0;i<N;i++){ const x=xAt(i), y=yAt(eq[i]); i? g.lineTo(x,y): g.moveTo(x,y); }
  g.strokeStyle='#4cc9ff'; g.lineWidth=1.6; g.stroke();
  g.lineTo(xAt(N-1), padT+plotH); g.lineTo(xAt(0), padT+plotH); g.closePath();
  const grd=g.createLinearGradient(0,padT,0,padT+plotH);
  grd.addColorStop(0,'rgba(76,201,255,.22)'); grd.addColorStop(1,'rgba(76,201,255,0)');
  g.fillStyle=grd; g.fill();

  g.font='10.5px Consolas,monospace'; g.textAlign='left'; g.fillStyle='#6d829e';
  for(let k=0;k<=4;k++){
    const y=padT+plotH*k/4;
    g.strokeStyle='rgba(30,43,63,.6)'; g.beginPath(); g.moveTo(padL,y); g.lineTo(w-padR,y); g.stroke();
    g.fillText(fmtN(hi-(hi-lo)*k/4,0), w-padR+8, y+3);
  }
  // trade markers
  for(const t of X.trades){
    const x=xAt(t[3]);
    g.fillStyle = t[9]>=0 ? 'rgba(46,230,168,.85)' : 'rgba(255,92,122,.85)';
    g.beginPath(); g.arc(x, yAt(eq[t[3]]), 2.2, 0, Math.PI*2); g.fill();
  }
}

function drawAll(){ drawChart(); drawEquity(); }
window.addEventListener('resize', ()=>{ drawAll(); });
focusLastTrade();
drawAll();
})();
"""

TEMPLATE = """<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>__TITLE__</title>
<style>__CSS__</style>
</head>
<body>
<header>
  <h1>ICT 交易系统 · <span>模拟炒币</span>回测报告</h1>
  <div class="sub">__SUBTITLE__</div>
</header>
<main>
  <section class="cards">__CARDS__</section>
  <section class="panel">
    <h2>权益曲线 <span class="hint">红线阴影 = 回撤</span></h2>
    <canvas id="equity"></canvas>
  </section>
  <section class="panel">
    <div class="panel-head">
      <h2>K 线与 ICT 结构 <span class="hint">滚轮缩放 · 拖拽平移 · 悬停查看扫单/结构事件</span></h2>
      <div class="toolbar">
        <button data-zoom="all">全部</button>
        <button data-zoom="500">最近 500</button>
        <button data-zoom="200">最近 200</button>
        <button data-zoom="last">最近一笔</button>
        <select id="jump"><option value="">跳转到交易…</option>__JUMP__</select>
      </div>
    </div>
    <div class="legend">__LEGEND__</div>
    <div class="chart-wrap"><canvas id="chart"></canvas><div class="tip" id="tip"></div></div>
  </section>
  <div class="grid2">
    <section class="panel">
      <h2>信号漏斗 <span class="hint">从流动性事件到成交</span></h2>
      __FUNNEL__
    </section>
    <section class="panel">
      <h2>月度收益</h2>
      __MONTHLY__
    </section>
  </div>
  <section class="panel">
    <h2>交易明细 <span class="hint">最近 __NTABLE__ 笔（倒序）</span></h2>
    __TRADES__
  </section>
</main>
<footer>
  __FOOTER__
</footer>
<script>__JS__</script>
</body>
</html>
"""


def build_html(
    ctx: ICTContext,
    result: Result,
    metrics: Metrics,
    run: RunConfig,
    strategy_cfg: StrategyConfig,
    out_path: str,
) -> str:
    payload = build_payload(ctx, result, metrics, run, strategy_cfg)
    title = f"{run.symbol} · ICT 模拟炒币回测"
    subtitle = (
        f"<b>{run.symbol}</b> · {run.interval} · {ctx.n} 根 K 线 · "
        f"{str(ctx.t[0])[:16]} → {str(ctx.t[-1])[:16]} · "
        f"数据源 <b>{ctx.df.attrs.get('source','')}</b> · "
        f"初始资金 <b>{money(run.initial_equity,0)} USDT</b> · "
        f"风控 <b>{pct(strategy_cfg.risk_pct,1)}/笔</b> · "
        f"时段 <b>{', '.join(strategy_cfg.sessions)}</b>"
    )

    jump = "".join(
        f'<option value="{t.tid}">#{t.tid} {"多" if t.direction==1 else "空"} {t.entry_time[5:16]} {t.r:+.1f}R</option>'
        for t in result.trades[-100:]
    )
    footer = (
        "本报告由 <code>ict-crypto-sim</code> 生成 · "
        f"生成时间 {datetime.now(timezone.utc).strftime('%Y-%m-%d %H:%M UTC')} · "
        "ICT 概念：流动性扫单 / 市场结构转换 / 订单块 / 公允价值缺口 / OTE 回撤。<br>"
        "回测基于模拟或历史数据，含手续费与滑点假设，不代表未来收益，不构成投资建议。"
    )

    html = (
        TEMPLATE.replace("__TITLE__", title)
        .replace("__CSS__", CSS)
        .replace("__SUBTITLE__", subtitle)
        .replace("__CARDS__", _cards(metrics))
        .replace("__LEGEND__", _legend())
        .replace("__JUMP__", jump)
        .replace("__FUNNEL__", _funnel(ctx, result, metrics))
        .replace("__MONTHLY__", _monthly_table(result.equity, ctx.t, result.trades))
        .replace("__TRADES__", _trades_table(result.trades))
        .replace("__NTABLE__", str(min(len(result.trades), 200)))
        .replace("__FOOTER__", footer)
        .replace("__JS__", JS.replace("__PAYLOAD__", json.dumps(payload, ensure_ascii=False, separators=(",", ":"), default=float)))
    )

    os.makedirs(os.path.dirname(os.path.abspath(out_path)), exist_ok=True)
    with open(out_path, "w", encoding="utf-8") as fh:
        fh.write(html)
    return out_path
