using System;
using System.Collections.Generic;

namespace PredictionBacktester;

/// <summary>One OHLCV bar (UTC).</summary>
public sealed class Bar
{
    public DateTime Time;
    public double Open, High, Low, Close, Volume;

    public Bar(DateTime time, double o, double h, double l, double c, double v)
    {
        Time = time; Open = o; High = h; Low = l; Close = c; Volume = v;
    }
}

/// <summary>A KOL prediction scraped from / imported for an exchange square.</summary>
public sealed class Prediction
{
    public string Author = "";
    public string Platform = "";
    public DateTime PublishedAt;
    public string Symbol = "BTCUSDT";
    public string Symbols = "";    // 正文里提到的所有币种（逗号分隔），用于展示
    public int Direction;          // +1 long / -1 short
    public double TargetPrice;     // 0 = not specified
    public int HorizonHours = 24;  // validation window
    public string Text = "";
    public string Url = "";

    public string DirectionLabel => Direction > 0 ? "看涨" : "看跌";
}

/// <summary>作者主页上的一条帖子（用于盯人追踪）。</summary>
public sealed class AuthorPost
{
    public string PostId = "";      // 币安帖子 ID，去重用
    public string Author = "";
    public string AuthorUrl = "";   // 作者主页地址，采集时顺手存进主页库
    public string TimeText = "";
    public DateTime? PublishedAt;
    public int Direction;          // +1 / -1 / 0
    public string Symbol = "";
    public string Symbols = "";    // 正文里提到的所有币种（逗号分隔）
    public string Text = "";
    public string PositionText = "";   // 例如 "正在做多 ANTUSDT 未实现盈亏 +331,479"

    public string DirectionLabel => Direction > 0 ? "看涨" : Direction < 0 ? "看跌" : "—";

    /// <summary>
    /// 去重键。
    /// 有帖子 ID 就用 ID（最准）；
    /// 没有 ID 时只用「作者+正文」——绝不能带 TimeText，
    /// 因为它是「14小时」这种相对时间，每轮都会变。
    /// </summary>
    public string Key => !string.IsNullOrEmpty(PostId)
        ? "id:" + PostId
        : Author + "|" + Text.Trim();
}

/// <summary>Result of grading one prediction against the market.</summary>
public sealed class PredictionOutcome
{
    public Prediction P = null!;
    public bool Evaluated;
    public double EntryPrice;
    public double ExitPrice;
    public double ReturnPct;
    public bool DirectionCorrect;
    public bool TargetHit;
    public double MaxFavorablePct;
    public double MaxAdversePct;
    public int HorizonUsed;              // 实际用到的窗口小时数（数据不够时会被截短）
    public string Verdict = "no_data";   // target_hit | correct | wrong | no_data | no_symbol
    public string Note = "";

    public string VerdictLabel => Verdict switch
    {
        "target_hit" => "命中目标",
        "correct" => "方向正确",
        "wrong" => "方向错误",
        "no_symbol" => "无行情",
        _ => "数据不足",
    };
}

/// <summary>Aggregated accuracy for one author on one platform.</summary>
public sealed class AuthorStat
{
    public string Author = "";
    public string Platform = "";
    public int Total;
    public int Correct;
    public int TargetHits;
    public double HitRate;
    public double AvgReturn;
    public double BestReturn;
    public double WorstReturn;
    public DateTime FirstPublished;
    public DateTime LastPublished;
    public Prediction? Latest;

    public List<PredictionOutcome> Outcomes = new();
}
