"""Generate an extended demo prediction set (20 KOLs, ~180 predictions).

The market fell hard from 2026-12-01 to 12-05 then bounced into 12-11, so each
KOL's accuracy is a consequence of WHEN they posted and WHICH side they took:
  * bears who called into the crash score high,
  * bulls who bought the bounce score high,
  * permabulls who kept calling longs through the crash score low.

All authors are fictional; timestamps and prices come from the real BTC window.
"""
import csv
import json
import os
import random
from datetime import datetime, timedelta, timezone

random.seed(20261211)

base = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
csv_path = os.path.join(base, "data", "BTCUSDT_1h.csv")

bars = []
with open(csv_path, newline="", encoding="utf-8") as f:
    for row in csv.DictReader(f):
        bars.append((row["time"], float(row["open"]), float(row["high"]),
                     float(row["low"]), float(row["close"])))

start = datetime.strptime(bars[0][0], "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=timezone.utc)
end = datetime.strptime(bars[-1][0], "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=timezone.utc)
last_publish = end - timedelta(hours=72)
total_hours = int((last_publish - start).total_seconds() // 3600)

# name, platform, bias(-1/0/+1), strength, count, post_window(fraction)
AUTHORS = [
    ("币圈老K",       "binance", -1, 0.86, 12, (0.45, 0.78)),
    ("波段女神",      "okx",     -1, 0.78, 11, (0.30, 0.85)),
    ("Altcoin猎手",   "okx",      0, 0.35, 10, (0.00, 1.00)),
    ("Gate量化小张",  "gate",     0, 0.30, 10, (0.00, 1.00)),
    ("分析师Mike",    "gate",     1, 0.82,  9, (0.72, 1.00)),
    ("多头信仰者",    "binance",  1, 0.88,  9, (0.00, 0.65)),
    ("链上数据老王",  "binance", -1, 0.75, 10, (0.40, 0.80)),
    ("山寨币狙击手",  "gate",     0, 0.40,  9, (0.20, 0.90)),
    ("合约老猫",      "okx",     -1, 0.70, 10, (0.35, 0.85)),
    ("定投君",        "binance",  1, 0.65,  8, (0.00, 1.00)),
    ("短线阿飞",      "gate",     0, 0.35, 10, (0.00, 1.00)),
    ("宏观观察员",    "okx",     -1, 0.72,  9, (0.50, 0.95)),
    ("情绪面达人",    "binance",  0, 0.30,  9, (0.00, 1.00)),
    ("量价齐升",      "gate",     1, 0.75,  8, (0.75, 1.00)),
    ("波浪理论派",    "okx",      0, 0.40,  8, (0.00, 1.00)),
    ("抄底冠军",      "binance",  1, 0.70,  9, (0.70, 1.00)),
    ("做空大师",      "okx",     -1, 0.80,  9, (0.40, 0.75)),
    ("跟单小助手",    "gate",     0, 0.30,  8, (0.00, 1.00)),
    ("币圈段子手",    "binance",  0, 0.25,  8, (0.00, 1.00)),
    ("稳健老张",      "okx",      0, 0.50,  8, (0.00, 1.00)),
]

BEAR_TEXT = [
    "日线跌破关键支撑，反弹无量，{h} 小时内继续看空，目标 {t}。",
    "4H 结构转空，前低被扫，{h} 小时内下看 {t}，止损 {s}。",
    "资金费率转负、持仓下降，空头占优，{h} 小时内目标 {t}。",
    "跌破 {s} 后回抽确认，{h} 小时内看 {t}，趋势向下。",
    "周线级别破位，{h} 小时内目标 {t}，反弹即空。",
    "链上大额转入交易所，抛压增加，{h} 小时内看 {t}。",
]
BULL_TEXT = [
    "底部放量，日线出现止跌信号，{h} 小时内反弹看 {t}。",
    "4H 双底成立，突破颈线，{h} 小时内目标 {t}，止损 {s}。",
    "空头拥挤度过高，反弹即将到来，{h} 小时内看 {t}。",
    "长期持有者持续吸筹，{h} 小时内回补至 {t}。",
    "插针洗盘结束，{h} 小时内反攻 {t}。",
    "恐慌指数触底，{h} 小时内修复性反弹至 {t}。",
]
NEUTRAL_BEAR = [
    "短线偏弱，{h} 小时内可能回踩 {t}，不破则观望。",
    "量能萎缩，倾向震荡下行，{h} 小时内关注 {t}。",
    "区间上沿受阻，{h} 小时内试 {t}，突破再看。",
]
NEUTRAL_BULL = [
    "短线超跌，{h} 小时内或有反弹至 {t}，逢低关注。",
    "区间下沿支撑，{h} 小时内尝试 {t}。",
    "缩量整理，{h} 小时内等方向，偏看 {t}。",
]


def price_at(dt):
    for t, o, h, l, c in bars:
        if datetime.strptime(t, "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=timezone.utc) >= dt:
            return o
    return bars[-1][4]


preds = []
for name, plat, bias, strength, count, (w0, w1) in AUTHORS:
    lo_h = int(total_hours * w0)
    hi_h = max(lo_h + 24, int(total_hours * w1))
    for k in range(count):
        slot = lo_h + (hi_h - lo_h) * (k + 0.5) / count
        hour_offset = max(0, min(total_hours - 1, int(slot + random.uniform(-8, 8))))
        published = (start + timedelta(hours=hour_offset)).replace(minute=0, second=0, microsecond=0)

        if bias == 0:
            direction = 1 if random.random() < 0.5 else -1
        else:
            direction = bias if random.random() < strength else -bias

        p = price_at(published)
        horizon = random.choice([48, 72])
        move = random.uniform(0.012, 0.040)
        target = round(p * (1 + direction * move), 2)
        stop = round(p * (1 - direction * move * 0.55), 2)

        pool = BEAR_TEXT if direction == -1 else BULL_TEXT
        if bias == 0 and random.random() < 0.5:
            pool = NEUTRAL_BEAR if direction == -1 else NEUTRAL_BULL

        preds.append({
            "author": name,
            "platform": plat,
            "published_at": published.strftime("%Y-%m-%dT%H:%M:%SZ"),
            "symbol": "BTCUSDT",
            "direction": direction,
            "target_price": target,
            "horizon_hours": horizon,
            "text": random.choice(pool).format(h=horizon, t=f"{target:,.0f}", s=f"{stop:,.0f}"),
        })

preds.sort(key=lambda x: x["published_at"])
out = os.path.join(base, "data", "demo_predictions.json")
with open(out, "w", encoding="utf-8") as f:
    json.dump(preds, f, ensure_ascii=False, indent=1)

print("predictions:", len(preds))
print("authors:", len({p["author"] for p in preds}))
print("range:", preds[0]["published_at"], "->", preds[-1]["published_at"])
