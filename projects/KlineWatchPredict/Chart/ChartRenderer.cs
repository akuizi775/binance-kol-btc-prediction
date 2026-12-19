using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Linq;

namespace KlineWatch;

/// <summary>Colours shared by the chart control and the PNG export.</summary>
public sealed class ChartPalette
{
    public Color Bg = Color.FromArgb(13, 17, 23);
    public Color Panel = Color.FromArgb(22, 27, 34);
    public Color Grid = Color.FromArgb(33, 38, 45);
    public Color Axis = Color.FromArgb(48, 54, 61);
    public Color Text = Color.FromArgb(230, 237, 243);
    public Color Dim = Color.FromArgb(139, 148, 158);
    public Color Green = Color.FromArgb(63, 185, 80);
    public Color Red = Color.FromArgb(248, 81, 73);
    public Color Blue = Color.FromArgb(88, 166, 255);
    public Color Gold = Color.FromArgb(210, 153, 34);
    public Color Purple = Color.FromArgb(188, 140, 255);
    public Color Cyan = Color.FromArgb(86, 212, 221);
}

/// <summary>What the chart should show: a bar window plus the focused trade.</summary>
public sealed class ChartView
{
    public IctContext? Ctx;
    public BacktestResult? Result;
    public int Start;
    public int End;
    public Trade? Focus;
    public int HoverBar = -1;

    public bool ShowFvg = true;
    public bool ShowOb = true;
    public bool ShowSwing = true;
    public bool ShowLiquidity = false;
    public bool ShowTrace = true;
    public bool ShowHeader = true;   // title + subtitle row (off when embedded in the app)

    public int Count => Math.Max(0, End - Start);
}

/// <summary>
/// Draws the ICT buy/sell logic on a candle chart:
/// ① liquidity raid → ② MSS displacement → ③ OTE band → ④ fill → ⑤ exit,
/// with stop / target / TP1 rails and the per-trade explanation card.
/// </summary>
public sealed class ChartRenderer
{
    public ChartPalette P = new();

    private readonly Font _title = new("Microsoft YaHei UI", 10.5f, FontStyle.Bold);
    private readonly Font _body = new("Microsoft YaHei UI", 8.5f);
    private readonly Font _small = new("Microsoft YaHei UI", 7.8f);
    private readonly Font _num = new("Consolas", 8f);

    private const float PadL = 10f, PadR = 84f, PadT = 42f, PadB = 26f;

    private float _x0, _x1, _y0, _y1;
    private double _lo, _hi;
    private int _start, _end, _n;
    private float _barW;
    private IctContext _ctx = null!;
    private ChartView _v = null!;
    private readonly List<RectangleF> _labels = new();

    // ---------------------------------------------------------------- public
    public void Draw(Graphics g, Rectangle bounds, ChartView view)
    {
        _v = view;
        var ctx = view.Ctx;
        if (ctx is null || ctx.N == 0 || view.Result is null) return;

        _ctx = ctx;
        _n = ctx.N;
        _start = Math.Clamp(view.Start, 0, _n - 2);
        _end = Math.Clamp(view.End, _start + 2, _n);
        _barW = 0f;
        _labels.Clear();

        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.PixelOffsetMode = PixelOffsetMode.Half;

        using (var bg = new SolidBrush(P.Bg)) g.FillRectangle(bg, bounds);

        // ---- price window ------------------------------------------------
        double cLo = double.PositiveInfinity, cHi = double.NegativeInfinity;
        for (int i = _start; i < _end; i++)
        {
            if (ctx.L[i] < cLo) cLo = ctx.L[i];
            if (ctx.H[i] > cHi) cHi = ctx.H[i];
        }

        var focus = view.Focus;
        bool focusVisible = focus is not null && Overlaps(FocusFrom(focus), FocusTo(focus));

        double lo = cLo, hi = cHi;
        if (focusVisible && focus is not null)
        {
            double fLo = double.PositiveInfinity, fHi = double.NegativeInfinity;
            void Add(double p)
            {
                if (!double.IsFinite(p) || p <= 0) return;
                fLo = Math.Min(fLo, p);
                fHi = Math.Max(fHi, p);
            }

            Add(focus.Stop);
            Add(focus.Target);
            Add(focus.OteLo);
            Add(focus.OteHi);
            Add(focus.LiqPrice);
            Add(focus.SweepPrice);
            if (focus.Tp1Price > 0) Add(focus.Tp1Price);

            if (double.IsFinite(fLo) && double.IsFinite(fHi))
            {
                // rail values may sit far away: stretch at most 35% of the candle range
                double spanC = Math.Max(cHi - cLo, 1e-9);
                double allow = 0.35 * spanC;
                lo = Math.Min(cLo, Math.Max(fLo, cLo - allow));
                hi = Math.Max(cHi, Math.Min(fHi, cHi + allow));
            }
        }

        if (!double.IsFinite(lo) || !double.IsFinite(hi) || hi <= lo)
        {
            lo = hi - 1;
            hi = lo + 2;
        }
        double span = hi - lo;
        lo -= span * 0.03;
        hi += span * 0.03;
        _lo = lo;
        _hi = hi;

        _x0 = bounds.Left + PadL;
        _x1 = bounds.Right - PadR;
        _y0 = bounds.Top + (view.ShowHeader ? PadT : 22f);
        _y1 = bounds.Bottom - PadB;
        if (_x1 <= _x0 + 20 || _y1 <= _y0 + 20) return;
        _barW = (_x1 - _x0) / (_end - _start);

        DrawGrid(g);

        var clipState = g.Save();
        g.SetClip(new RectangleF(_x0 - 1f, _y0 - 1f, _x1 - _x0 + 2f, _y1 - _y0 + 2f));
        DrawZones(g);
        DrawCandles(g);
        if (view.ShowTrace) DrawFocusLogic(g, focus);
        DrawTradeMarkers(g);
        DrawSwingMarkers(g);
        if (view.HoverBar >= _start && view.HoverBar < _end) DrawHover(g);
        g.Restore(clipState);

        DrawHeader(g, bounds);
        if (view.ShowTrace) DrawTradeCard(g, bounds, focusVisible ? focus : null);
        DrawBorder(g, bounds);
    }

    /// <summary>Off-screen render used by the CLI <c>chart</c> command and PNG export.</summary>
    public Bitmap RenderToBitmap(ChartView view, int width, int height)
    {
        var bmp = new Bitmap(width, height);
        bmp.SetResolution(96, 96);
        using var g = Graphics.FromImage(bmp);
        Draw(g, new Rectangle(0, 0, width, height), view);
        return bmp;
    }

    /// <summary>Bar window that frames a whole trade (raid → exit), weighted to the setup.</summary>
    public static (int Start, int End) WindowFor(IctContext ctx, Trade t)
    {
        int n = ctx.N;
        int from = t.SweepIdx >= 0 ? Math.Min(t.SweepIdx, t.EntryIdx) : t.EntryIdx;
        int to = Math.Max(t.ExitIdx, t.EntryIdx);
        int len = to - from;

        int before = Math.Max(18, len / 2);
        int after = Math.Max(8, len / 3);

        int start = Math.Max(0, from - before);
        int end = Math.Min(n, to + after);

        const int minBars = 50;
        if (end - start < minBars)
        {
            int need = minBars - (end - start);
            int growLeft = Math.Min(start, need);
            start -= growLeft;
            need -= growLeft;
            end = Math.Min(n, end + need);
            start = Math.Max(0, end - minBars);
        }
        return (start, end);
    }

    /// <summary>Bar index under a pixel x (same layout math as <see cref="Draw"/>).</summary>
    public static int BarAtX(Rectangle bounds, ChartView view, float x)
    {
        var ctx = view.Ctx;
        if (ctx is null || ctx.N == 0) return -1;
        int n = ctx.N;
        int start = Math.Clamp(view.Start, 0, n - 2);
        int end = Math.Clamp(view.End, start + 2, n);
        float x0 = bounds.Left + PadL, x1 = bounds.Right - PadR;
        if (x1 <= x0) return -1;
        float bw = (x1 - x0) / (end - start);
        int idx = start + (int)((x - x0) / bw);
        return Math.Clamp(idx, start, end - 1);
    }

    /// <summary>Pixel centre of a bar index (same layout math as <see cref="Draw"/>).</summary>
    public static float XOf(Rectangle bounds, ChartView view, int idx)
    {
        var ctx = view.Ctx;
        if (ctx is null) return 0f;
        int n = Math.Max(2, ctx.N);
        int start = Math.Clamp(view.Start, 0, n - 2);
        int end = Math.Clamp(view.End, start + 2, n);
        float x0 = bounds.Left + PadL, x1 = bounds.Right - PadR;
        return x0 + (idx - start + 0.5f) * (x1 - x0) / (end - start);
    }

    // ---------------------------------------------------------------- scales
    private float X(int idx) => _x0 + (idx - _start + 0.5f) * _barW;
    private float Y(double price) => (float)(_y1 - (price - _lo) / (_hi - _lo) * (_y1 - _y0));

    private static int FocusFrom(Trade t) => t.SweepIdx >= 0 ? Math.Min(t.SweepIdx, t.EntryIdx) : t.EntryIdx;
    private static int FocusTo(Trade t) => Math.Max(t.ExitIdx, t.EntryIdx);

    private bool Overlaps(int from, int to) => to >= _start - 2 && from < _end + 2;

    // ---------------------------------------------------------------- chrome
    private void DrawBorder(Graphics g, Rectangle b)
    {
        using var pen = new Pen(P.Axis);
        g.DrawRectangle(pen, b.Left, b.Top, b.Width - 1, b.Height - 1);
    }

    private void DrawGrid(Graphics g)
    {
        using var gridPen = new Pen(P.Grid);
        using var text = new SolidBrush(P.Dim);

        // price levels
        int ticks = Math.Max(4, Math.Min(7, (int)((_y1 - _y0) / 56)));
        for (int k = 0; k <= ticks; k++)
        {
            double price = _lo + (_hi - _lo) * k / ticks;
            float y = Y(price);
            g.DrawLine(gridPen, _x0, y, _x1, y);
            g.DrawString(FmtPrice(price), _num, text, _x1 + 6f, y - 8f);
        }

        // time ticks
        var (from, to) = (_ctx.T[_start], _ctx.T[_end - 1]);
        var spanT = to - from;
        int step = TimeStep(_end - _start);
        using var axisPen = new Pen(P.Axis);
        for (int i = _start; i < _end; i += step)
        {
            float x = X(i);
            g.DrawLine(axisPen, x, _y1, x, _y1 + 4f);
            var label = FmtTime(_ctx.T[i], spanT);
            var sz = g.MeasureString(label, _small);
            float tx = Math.Clamp(x - sz.Width / 2f, _x0, _x1 - sz.Width);
            g.DrawString(label, _small, text, tx, _y1 + 6f);
        }
        g.DrawLine(axisPen, _x0, _y1, _x1, _y1);
        g.DrawLine(axisPen, _x1, _y0, _x1, _y1);
    }

    private static int TimeStep(int bars)
    {
        int target = Math.Max(2, bars / 7);
        foreach (int s in new[] { 1, 2, 3, 4, 6, 8, 12, 16, 24, 32, 48, 64, 96, 128, 192, 256, 384, 512 })
            if (s >= target) return s;
        return 512;
    }

    private void DrawHeader(Graphics g, Rectangle b)
    {
        var ctx = _ctx;
        using var text = new SolidBrush(P.Text);
        using var dim = new SolidBrush(P.Dim);

        float legendY = b.Top + 6f;
        if (_v.ShowHeader)
        {
            g.DrawString($"{ctx.Data.Symbol} · {ctx.Data.Interval} · 买卖点逻辑图", _title, text, b.Left + 10f, b.Top + 7f);

            string sub = $"显示 {_start}–{_end - 1} / {_n} 根 · {ctx.T[_start]:MM-dd HH:mm} → {ctx.T[_end - 1]:MM-dd HH:mm}";
            g.DrawString(sub, _small, dim, b.Left + 12f, b.Top + 25f);
            legendY = b.Top + 10f;
        }

        // legend, laid out right-to-left
        var items = new (string Glyph, string Label, Color C)[]
        {
            ("▲", "多单入场", P.Green),
            ("▼", "空单入场", P.Red),
            ("■", "离场", P.Text),
            ("①", "扫单", P.Gold),
            ("②", "MSS", P.Purple),
            ("③", "OTE带", P.Gold),
        };
        float right = _x1;
        for (int i = items.Length - 1; i >= 0; i--)
        {
            var (glyph, label, c) = items[i];
            var lw = g.MeasureString(label, _small).Width;
            var gw = g.MeasureString(glyph, _small).Width;
            float total = lw + gw + 16f;
            right -= total;
            using (var br = new SolidBrush(c)) g.DrawString(glyph, _small, br, right, legendY);
            g.DrawString(label, _small, dim, right + gw + 2f, legendY);
            right -= 6f;
        }
    }

    // ---------------------------------------------------------------- zones
    private void DrawZones(Graphics g)
    {
        // zoomed far out the gaps collapse into stripes — skip them instead of muddying the chart
        if (_barW < 1.4f) return;

        var ctx = _ctx;
        var focus = _v.Focus;

        // with a focused trade, only the imbalance blocks that belong to this setup
        int from = 0, to = _n;
        if (focus is not null)
        {
            from = (focus.SweepIdx >= 0 ? Math.Min(focus.SweepIdx, focus.EntryIdx) : focus.EntryIdx) - 4;
            to = focus.ExitIdx + 2;
        }

        if (_v.ShowFvg)
        {
            // 没有选中单笔时只画最近的一批，避免整屏横条
            var fvgs = focus is null
                ? ctx.Fvgs.AsEnumerable().Reverse().Where(f => f.Idx < _end && f.Idx >= _start).Take(12)
                : ctx.Fvgs.Where(f => f.Idx < to && f.Idx >= from);

            foreach (var f in fvgs)
            {
                if (f.Idx >= to || (f.FilledIdx >= 0 && f.FilledIdx < _start)) continue;
                if (focus is not null && (f.Idx < from || f.Idx > to)) continue;
                if (f.Idx >= _end) continue;
                int a = Math.Max(f.Idx, _start);
                int bb = Math.Min(f.FilledIdx >= 0 ? f.FilledIdx : _end - 1, _end - 1);
                if (bb <= a) bb = Math.Min(a + 1, _end - 1);
                float yt = Y(f.Top), yb = Y(f.Bottom);
                var col = f.Kind == "bull" ? P.Green : P.Red;
                using var fill = new SolidBrush(Color.FromArgb(18, col));
                g.FillRectangle(fill, X(a) - _barW / 2f, Math.Min(yt, yb),
                    Math.Max(1f, X(bb) - X(a) + _barW), Math.Abs(yb - yt));
            }
        }

        if (_v.ShowOb)
        {
            var obs = focus is null
                ? ctx.OrderBlocks.AsEnumerable().Reverse().Where(o => o.Idx < _end && o.Idx >= _start).Take(8)
                : ctx.OrderBlocks.Where(o => o.Idx < to && o.Idx >= from);

            foreach (var ob in obs)
            {
                if (ob.Idx >= _end || (ob.MitigatedIdx >= 0 && ob.MitigatedIdx < _start)) continue;
                if (focus is not null && (ob.Idx < from || ob.Idx > to)) continue;
                int a = Math.Max(ob.Idx, _start);
                int bb = Math.Min(ob.MitigatedIdx >= 0 ? ob.MitigatedIdx : ob.Idx + 6, _end - 1);
                float yt = Y(ob.Top), yb = Y(ob.Bottom);
                var col = ob.Kind == "bull" ? P.Green : P.Red;
                using var pen = new Pen(Color.FromArgb(120, col)) { DashStyle = DashStyle.Dot };
                using var fill = new SolidBrush(Color.FromArgb(16, col));
                var rect = new RectangleF(X(a) - _barW / 2f, Math.Min(yt, yb),
                    Math.Max(2f, X(bb) - X(a) + _barW), Math.Max(1f, Math.Abs(yb - yt)));
                g.FillRectangle(fill, rect);
                g.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
            }
        }
    }

    private void DrawCandles(Graphics g)
    {
        var ctx = _ctx;
        float body = Math.Max(1f, _barW * 0.62f);
        using var upPen = new Pen(P.Green);
        using var downPen = new Pen(P.Red);
        using var upBrush = new SolidBrush(P.Green);
        using var downBrush = new SolidBrush(P.Red);

        for (int i = _start; i < _end; i++)
        {
            bool rising = ctx.C[i] >= ctx.O[i];
            var pen = rising ? upPen : downPen;
            var brush = rising ? upBrush : downBrush;
            float x = X(i);
            float yh = Y(ctx.H[i]), yl = Y(ctx.L[i]);
            float yo = Y(ctx.O[i]), yc = Y(ctx.C[i]);

            if (_barW < 2.2f)
            {
                g.DrawLine(pen, x, yh, x, yl);
                g.DrawLine(pen, x - 0.5f, yo, x + 0.5f, yc);
            }
            else
            {
                g.DrawLine(pen, x, yh, x, yl);
                float top = Math.Min(yo, yc);
                float h = Math.Max(1f, Math.Abs(yo - yc));
                g.FillRectangle(brush, x - body / 2f, top, body, h);
            }
        }
    }

    // ------------------------------------------------------------ the logic
    private void DrawFocusLogic(Graphics g, Trade? t)
    {
        if (t is null) return;
        int from = FocusFrom(t), to = FocusTo(t);
        if (!Overlaps(from, to)) return;

        int xa = Math.Max(from, _start);
        int xb = Math.Min(to + Math.Max(4, (int)((_end - _start) * 0.04)), _end - 1);
        float left = X(xa) - _barW / 2f;
        float right = X(xb) + _barW / 2f;

        // ③ OTE retracement band
        if (t.OteHi > 0 && t.OteLo > 0)
        {
            float yt = Y(Math.Max(t.OteHi, t.OteLo)), yb = Y(Math.Min(t.OteHi, t.OteLo));
            using var fill = new SolidBrush(Color.FromArgb(26, P.Gold));
            using var pen = new Pen(Color.FromArgb(150, P.Gold)) { DashStyle = DashStyle.Dash, Width = 1f };
            var rect = new RectangleF(left, yt, Math.Max(2f, right - left), Math.Max(1f, yb - yt));
            g.FillRectangle(fill, rect);
            g.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);

            using var gold = new SolidBrush(P.Gold);
            float midY = (yt + yb) / 2f;
            string ote = "OTE 回撤带";
            float lw = g.MeasureString(ote, _small).Width + 8f;
            float lt = Math.Abs(yb - yt) > 18f ? midY - 7f : yt - 15f;
            bool leftFree = !RegionHasPrice(left + 3f, lt, lw, 14f);
            float lx = leftFree ? left + 4f : Math.Max(_x0 + 2f, right - lw - 4f);
            LabelAt(g, ote, lx, lt, P.Gold);
        }

        // displacement leg: raid extreme → structure extreme, plus the 50% line
        if (t.SweepPrice > 0 && t.LegHigh > 0 && t.LegLow > 0)
        {
            float lx1 = X(Math.Clamp(t.SweepIdx, _start, _end - 1));
            float lx2 = X(Math.Clamp(t.MssIdx >= 0 ? t.MssIdx : from, _start, _end - 1));
            double legEnd = t.Direction == 1 ? t.LegHigh : t.LegLow;
            using var legPen = new Pen(Color.FromArgb(160, P.Purple)) { DashStyle = DashStyle.Dash, Width = 1.2f };
            g.DrawLine(legPen, lx1, Y(t.SweepPrice), lx2, Y(legEnd));

            double mid = 0.5 * (t.LegHigh + t.LegLow);
            using var midPen = new Pen(Color.FromArgb(60, P.Dim)) { DashStyle = DashStyle.Dot };
            g.DrawLine(midPen, left, Y(mid), right, Y(mid));

            Label(g, "位移腿", (lx1 + lx2) / 2f, (Y(t.SweepPrice) + Y(legEnd)) / 2f - 15f, P.Purple);
        }

        // the liquidity pool that the raid took out
        if (t.LiqPrice > 0 && t.SweepIdx >= 0)
        {
            float y = Y(t.LiqPrice);
            if (y > _y0 + 6 && y < _y1 - 6)
            {
                using var liqPen = new Pen(Color.FromArgb(170, P.Cyan)) { DashStyle = DashStyle.DashDot, Width = 1f };
                g.DrawLine(liqPen, left, y, right, y);
                using var liqBrush = new SolidBrush(P.Cyan);
                g.FillEllipse(liqBrush, X(Math.Clamp(t.SweepIdx, _start, _end - 1)) - 2.5f, y - 2.5f, 5f, 5f);
                LabelAt(g, "流动性池", Math.Max(_x0 + 2f, right - 74f), y + 3f, P.Cyan);
            }
        }

        // ④ entry / stop / target / tp1 rails
        float railL = X(Math.Clamp(t.OrderIdx >= 0 ? t.OrderIdx : t.EntryIdx, _start, _end - 1)) - _barW / 2f;
        float railR = right;
        DrawRail(g, railL, railR, t.Entry, P.Blue, "入场", DashStyle.Solid, 1.4f);
        DrawRail(g, railL, railR, t.Stop, P.Red, "止损", DashStyle.Dash, 1.1f);
        DrawRail(g, railL, railR, t.Target, P.Green, "目标", DashStyle.Dash, 1.1f);
        if (t.Tp1Price > 0 && Math.Abs(t.Tp1Price - t.Entry) > 1e-9 && Math.Abs(t.Tp1Price - t.Target) > 1e-9)
            DrawRail(g, railL, railR, t.Tp1Price, P.Gold, "TP1", DashStyle.Dot, 1f);

        // actual result box: entry → exit, green for a winner, red for a loser
        float ex = X(Math.Clamp(t.EntryIdx, _start, _end - 1));
        float xx = X(Math.Clamp(t.ExitIdx, _start, _end - 1));
        float yEntry = Math.Clamp(Y(t.Entry), _y0 + 1, _y1 - 1);
        float yExitC = Math.Clamp(Y(t.Exit), _y0 + 1, _y1 - 1);
        var resultColor = t.Pnl >= 0 ? P.Green : P.Red;
        using (var box = new SolidBrush(Color.FromArgb(26, resultColor)))
        using (var boxPen = new Pen(Color.FromArgb(90, resultColor)))
        {
            float bx = Math.Min(ex, xx), bw = Math.Max(2f, Math.Abs(xx - ex));
            float by = Math.Min(yEntry, yExitC), bh = Math.Max(1f, Math.Abs(yExitC - yEntry));
            g.FillRectangle(box, bx, by, bw, bh);
            g.DrawRectangle(boxPen, bx, by, bw, bh);
        }

        // markers
        DrawSweepMarker(g, t);
        DrawMssMarker(g, t);
        DrawEntryMarker(g, t);
        DrawExitMarker(g, t);
    }

    private void DrawRail(Graphics g, float x1, float x2, double price, Color color, string label,
                          DashStyle dash, float width)
    {
        if (!double.IsFinite(price)) return;
        float y = Y(price);

        // rail sits outside the visible price window: pin a badge to the edge instead
        if (y < _y0 || y > _y1)
        {
            string tip = $"{label} {FmtPrice(price)} " + (y < _y0 ? "↑" : "↓");
            var size = g.MeasureString(tip, _small);
            float bx = _x1 - size.Width - 10f;
            float by = y < _y0 ? _y0 + 3f : _y1 - size.Height - 3f;
            using var badgeBg = new SolidBrush(Color.FromArgb(230, P.Panel));
            using var border = new Pen(Color.FromArgb(150, color));
            g.FillRectangle(badgeBg, bx - 4f, by - 1f, size.Width + 8f, size.Height + 2f);
            g.DrawRectangle(border, bx - 4f, by - 1f, size.Width + 8f, size.Height + 2f);
            using var badgeBrush = new SolidBrush(color);
            g.DrawString(tip, _small, badgeBrush, bx, by);
            return;
        }

        using var pen = new Pen(color, width) { DashStyle = dash };
        g.DrawLine(pen, x1, y, x2, y);

        var sz = g.MeasureString(label, _small);
        float lx = Math.Min(x2 + 4f, _x1 - sz.Width - 6f);
        LabelAt(g, label, lx, y - 8f, color);
    }

    private void DrawSweepMarker(Graphics g, Trade t)
    {
        if (t.SweepIdx < _start || t.SweepIdx >= _end || t.SweepPrice <= 0) return;
        float x = X(t.SweepIdx);
        float y = Y(t.SweepPrice);
        float dy = t.Direction == 1 ? 12f : -12f;
        y = Math.Clamp(y + dy, _y0 + 8f, _y1 - 8f);
        Diamond(g, x, y, 6f, P.Gold);
        Label(g, "①扫单", x, y + (t.Direction == 1 ? 8f : -20f), P.Gold);
    }

    private void DrawMssMarker(Graphics g, Trade t)
    {
        if (t.MssIdx < _start || t.MssIdx >= _end) return;
        float x = X(t.MssIdx);
        float y = Math.Clamp(Y(_ctx.C[t.MssIdx]), _y0 + 8f, _y1 - 8f);
        using var brush = new SolidBrush(P.Purple);
        g.FillEllipse(brush, x - 4f, y - 4f, 8f, 8f);
        Label(g, "②MSS", x, y - 22f, P.Purple);
    }

    private void DrawEntryMarker(Graphics g, Trade t)
    {
        if (t.EntryIdx < _start || t.EntryIdx >= _end) return;
        float x = X(t.EntryIdx);
        float y = Y(t.Entry);
        bool up = t.Direction == 1;
        var col = up ? P.Green : P.Red;
        Arrow(g, x, up ? y + 6f : y - 6f, 11f, up, col);
        LabelAt(g, up ? "▲ 买入" : "▼ 卖出", x + 9f, up ? y + 5f : y - 16f, col);
    }

    private void DrawExitMarker(Graphics g, Trade t)
    {
        if (t.ExitIdx < _start || t.ExitIdx >= _end) return;
        float x = X(t.ExitIdx);
        float y = Math.Clamp(Y(t.Exit), _y0 + 5f, _y1 - 5f);
        using var pen = new Pen(P.Text, 1.6f);
        using var fill = new SolidBrush(t.Pnl >= 0 ? P.Green : P.Red);
        g.FillRectangle(fill, x - 5f, y - 5f, 10f, 10f);
        g.DrawRectangle(pen, x - 5f, y - 5f, 10f, 10f);
        Label(g, $"⑤离场·{ExitReasons.Cn(t.ExitReason)}", x, y + 10f, P.Text);
    }

    private void DrawTradeMarkers(Graphics g)
    {
        var result = _v.Result;
        if (result is null) return;
        var focus = _v.Focus;

        foreach (var t in result.Trades)
        {
            if (ReferenceEquals(t, focus)) continue;
            if (t.EntryIdx >= _start && t.EntryIdx < _end)
            {
                float x = X(t.EntryIdx);
                float y = Y(t.Entry);
                bool up = t.Direction == 1;
                Arrow(g, x, up ? y + 4f : y - 4f, 7f, up, Color.FromArgb(120, up ? P.Green : P.Red));
                if (t.ExitIdx >= _start && t.ExitIdx < _end)
                {
                    using var dot = new SolidBrush(Color.FromArgb(120, t.Pnl >= 0 ? P.Green : P.Red));
                    g.FillEllipse(dot, X(t.ExitIdx) - 2.5f, Y(t.Exit) - 2.5f, 5f, 5f);
                }
            }
        }
    }

    private void DrawSwingMarkers(Graphics g)
    {
        if (!_v.ShowSwing) return;
        foreach (var s in _ctx.Swings)
        {
            if (s.Idx < _start || s.Idx >= _end) continue;
            float x = X(s.Idx);
            float y = Y(s.Price);
            using var pen = new Pen(Color.FromArgb(90, P.Dim), 1f);
            if (s.Kind == "H")
            {
                g.DrawLine(pen, x - 2f, y, x + 2f, y);
                g.DrawLine(pen, x, y, x, y - 4f);
            }
            else
            {
                g.DrawLine(pen, x - 2f, y, x + 2f, y);
                g.DrawLine(pen, x, y, x, y + 4f);
            }
        }
    }

    // ------------------------------------------------------------- overlays
    private void DrawHover(Graphics g)
    {
        int i = _v.HoverBar;
        float x = X(i);
        using var pen = new Pen(Color.FromArgb(120, P.Dim)) { DashStyle = DashStyle.Dash };
        g.DrawLine(pen, x, _y0, x, _y1);

        var lines = new List<(string, Color)>
        {
            (_ctx.T[i].ToString("yyyy-MM-dd HH:mm"), P.Text),
            ($"开 {FmtPrice(_ctx.O[i])}  高 {FmtPrice(_ctx.H[i])}", P.Dim),
            ($"低 {FmtPrice(_ctx.L[i])}  收 {FmtPrice(_ctx.C[i])}", P.Dim),
        };
        if (_ctx.SweepsByBar.TryGetValue(i, out var sws))
            foreach (var s in sws)
                lines.Add(($"扫单 {s.Liq.Source} {FmtPrice(s.Liq.Price)}", P.Gold));
        if (_ctx.EventsByBar.TryGetValue(i, out var evs))
            foreach (var e in evs)
            {
                string dirText = e.Direction == 1 ? "看涨" : e.Direction == -1 ? "看跌" : "";
                lines.Add(($"{e.Kind} {dirText} {e.Displacement:F1}×ATR", P.Purple));
            }

        float w = 0;
        foreach (var (text, _) in lines) w = Math.Max(w, g.MeasureString(text, _small).Width);
        w += 16f;
        float h = lines.Count * 15f + 10f;
        float bx = Math.Min(_x1 - w - 6f, x + 12f);
        if (bx < _x0 + 4f) bx = x - w - 12f;
        float by = _y0 + 6f;

        using var bg = new SolidBrush(Color.FromArgb(235, P.Panel));
        using var border = new Pen(P.Axis);
        g.FillRectangle(bg, bx, by, w, h);
        g.DrawRectangle(border, bx, by, w, h);
        float ty = by + 5f;
        foreach (var (text, col) in lines)
        {
            using var br = new SolidBrush(col);
            g.DrawString(text, _small, br, bx + 7f, ty);
            ty += 15f;
        }
    }

    /// <summary>The "why this trade" card: ① raid ② MSS ③ OTE ④ fill ⑤ exit.</summary>
    private void DrawTradeCard(Graphics g, Rectangle b, Trade? t)
    {
        if (t is null) return;

        bool up = t.Direction == 1;
        var head = $"#{t.Tid}  {(up ? "LONG 多单" : "SHORT 空单")}   {t.EntryTime}";
        var lines = new List<(string Text, Color C)>
        {
            ($"① 扫单  {FmtPrice(t.SweepPrice)}  ({t.LiquiditySource}) · 深 {t.SweepDepth:0.0}×ATR", P.Gold),
            ($"② MSS   {t.MssDisplacement:0.0}×ATR 位移 · {ConfluenceText(t)}", P.Purple),
            ($"③ OTE   {FmtPrice(Math.Min(t.OteLo, t.OteHi))} – {FmtPrice(Math.Max(t.OteLo, t.OteHi))} 回撤带", P.Gold),
            ($"④ 成交  {FmtPrice(t.Entry)} · 持仓 {t.Bars} 根（{ExitReasons.Duration(t.HoldMinutes)}）· 挂单 {Math.Max(0, t.EntryIdx - t.OrderIdx)} 根", P.Blue),
            ($"⑤ 离场  {FmtPrice(t.Exit)} ({ExitReasons.Describe(t)}) · {t.R:+0.00;-0.00;0.00}R · 盈亏 {t.Pnl:+#,##0.00;-#,##0.00;0}", t.Pnl >= 0 ? P.Green : P.Red),
        };

        float w = g.MeasureString(head, _body, int.MaxValue, StringFormat.GenericTypographic).Width;
        foreach (var (text, _) in lines) w = Math.Max(w, g.MeasureString(text, _small).Width);
        w = Math.Min(w + 22f, (_x1 - _x0) * 0.62f);
        float h = 24f + lines.Count * 16f + 8f;

        var (bx, by) = CardCorner(g, w, h);

        using var bg = new SolidBrush(Color.FromArgb(232, P.Panel));
        using var border = new Pen(Color.FromArgb(160, up ? P.Green : P.Red));
        var rect = new RectangleF(bx, by, w, h);
        g.FillRectangle(bg, rect);
        g.DrawRectangle(border, rect.X, rect.Y, rect.Width, rect.Height);

        using var headBrush = new SolidBrush(up ? P.Green : P.Red);
        g.DrawString(head, _body, headBrush, bx + 11f, by + 5f);

        float ty = by + 24f;
        foreach (var (text, col) in lines)
        {
            using var br = new SolidBrush(col);
            g.DrawString(text, _small, br, bx + 11f, ty);
            ty += 16f;
        }
    }

    /// <summary>Place the card in whichever corner covers the fewest candles.</summary>
    private (float X, float Y) CardCorner(Graphics g, float w, float h)
    {
        float padX = 10f, padY = 10f;
        float rightInset = 34f; // keep the stop/target rail labels readable
        var candidates = new (float X, float Y)[]
        {
            (_x0 + padX, _y0 + padY),                   // top-left
            (_x0 + padX, _y1 - h - padY),               // bottom-left
            (_x1 - w - rightInset, _y0 + padY),         // top-right
            (_x1 - w - rightInset, _y1 - h - padY),     // bottom-right
        };

        float bestX = candidates[0].X, bestY = candidates[0].Y;
        int bestScore = int.MaxValue;
        foreach (var (cx, cy) in candidates)
        {
            if (cx < _x0 || cx + w > _x1 || cy < _y0 || cy + h > _y1) continue;
            int score = 0;
            for (int i = _start; i < _end; i++)
            {
                float x = X(i);
                if (x < cx || x > cx + w) continue;
                float y = Y(_ctx.C[i]);
                if (y >= cy - 30f && y <= cy + h + 30f) score++;
            }
            if (score < bestScore)
            {
                bestScore = score;
                bestX = cx;
                bestY = cy;
            }
        }
        return (bestX, bestY);
    }

    private static string ConfluenceText(Trade t)
    {
        if (t.Confluences.Length == 0) return "—";
        bool fvg = t.Confluences.Any(c => c.Contains("FVG"));
        bool ob = t.Confluences.Any(c => c.Contains("OB"));
        if (!fvg && !ob) return t.Confluences[0];
        var parts = new List<string>();
        if (fvg) parts.Add("FVG");
        if (ob) parts.Add("OB");
        return string.Join("+", parts);
    }

    // ------------------------------------------------------------- primitives
    private void Arrow(Graphics g, float x, float tipY, float size, bool up, Color color)
    {
        using var brush = new SolidBrush(color);
        var pts = up
            ? new[] { new PointF(x, tipY), new PointF(x - size * 0.55f, tipY + size), new PointF(x + size * 0.55f, tipY + size) }
            : new[] { new PointF(x, tipY), new PointF(x - size * 0.55f, tipY - size), new PointF(x + size * 0.55f, tipY - size) };
        g.FillPolygon(brush, pts);
    }

    private void Diamond(Graphics g, float x, float y, float r, Color color)
    {
        using var brush = new SolidBrush(color);
        var pts = new[]
        {
            new PointF(x, y - r), new PointF(x + r, y), new PointF(x, y + r), new PointF(x - r, y),
        };
        g.FillPolygon(brush, pts);
        using var pen = new Pen(Color.FromArgb(220, P.Bg), 1f);
        g.DrawPolygon(pen, pts);
    }

    private void Label(Graphics g, string text, float x, float y, Color color, bool bold = false)
    {
        var font = bold ? _body : _small;
        var sz = g.MeasureString(text, font);
        float lx = Math.Clamp(x - sz.Width / 2f, _x0 + 2f, _x1 - sz.Width - 2f);
        LabelAt(g, text, lx, y, color);
    }

    /// <summary>
    /// Left-anchored label with a dark plate. When <paramref name="avoid"/> is set the label is
    /// nudged vertically until it no longer overlaps an already drawn label.
    /// </summary>
    private void LabelAt(Graphics g, string text, float x, float y, Color color, bool avoid = true)
    {
        var sz = g.MeasureString(text, _small);
        float maxX = _x1 - sz.Width - 3f;
        float lx = Math.Clamp(x, _x0 + 2f, Math.Max(_x0 + 2f, maxX));
        var rect = new RectangleF(lx - 2f, y - 1f, sz.Width + 5f, sz.Height);

        if (avoid)
        {
            foreach (float dy in new[] { 0f, 14f, -14f, 28f, -28f, 42f, -42f })
            {
                var candidate = new RectangleF(rect.X, rect.Y + dy, rect.Width, rect.Height);
                if (candidate.Top < _y0 + 1f || candidate.Bottom > _y1 - 1f) continue;
                bool hit = false;
                foreach (var other in _labels)
                {
                    if (other.IntersectsWith(candidate)) { hit = true; break; }
                }
                if (hit) continue;
                rect = candidate;
                break;
            }
        }

        using (var bg = new SolidBrush(Color.FromArgb(205, P.Bg)))
            g.FillRectangle(bg, rect);
        using (var br = new SolidBrush(color))
            g.DrawString(text, _small, br, rect.X, rect.Y);
        _labels.Add(rect);
    }

    /// <summary>True when any visible candle trades through the given screen rect.</summary>
    private bool RegionHasPrice(float x, float y, float w, float h)
    {
        for (int i = _start; i < _end; i++)
        {
            float px = X(i);
            if (px < x - _barW || px > x + w + _barW) continue;
            float hi = Y(_ctx.H[i]), lo = Y(_ctx.L[i]);
            if (!(hi > y + h || lo < y)) return true;
        }
        return false;
    }

    // ------------------------------------------------------------- formatting
    public static string FmtPrice(double v)
    {
        double a = Math.Abs(v);
        if (a >= 1000) return v.ToString("#,##0.##", CultureInfo.InvariantCulture);
        if (a >= 10) return v.ToString("0.00", CultureInfo.InvariantCulture);
        if (a >= 1) return v.ToString("0.0000", CultureInfo.InvariantCulture);
        return v.ToString("0.000000", CultureInfo.InvariantCulture);
    }

    private static string FmtTime(DateTime t, TimeSpan span)
    {
        if (span.TotalDays >= 3) return t.ToString("MM-dd");
        if (span.TotalDays >= 0.5) return t.ToString("MM-dd HH:mm");
        return t.ToString("HH:mm");
    }
}
