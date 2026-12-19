using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace IctTrader;

/// <summary>
/// Interactive canvas for <see cref="ChartRenderer"/>: wheel = zoom at cursor,
/// drag = pan, click a marker = focus that trade, double-click = show everything.
/// </summary>
public sealed class ChartPanel : Control
{
    private static readonly Color C_BG = Color.FromArgb(13, 17, 23);

    private readonly ChartRenderer _renderer = new();
    private readonly ChartView _view = new();
    private readonly ToolTip _tip = new() { InitialDelay = 400, ReshowDelay = 100 };

    private bool _dragging;
    private bool _moved;
    private Point _dragOrigin;
    private int _dragStartBar;

    /// <summary>Raised when the user clicks a trade marker (trade id).</summary>
    public event EventHandler<int>? TradePicked;

    public ChartPanel()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                 ControlStyles.Selectable, true);
        BackColor = C_BG;
        TabStop = true;
        _view.ShowHeader = false;   // the host panel already has a title bar
    }

    public ChartView View => _view;

    public bool ShowFvg
    {
        get => _view.ShowFvg;
        set { _view.ShowFvg = value; Invalidate(); }
    }

    public bool ShowOb
    {
        get => _view.ShowOb;
        set { _view.ShowOb = value; Invalidate(); }
    }

    public bool ShowSwing
    {
        get => _view.ShowSwing;
        set { _view.ShowSwing = value; Invalidate(); }
    }

    // ------------------------------------------------------------------ data
    public void SetData(IctContext ctx, BacktestResult result)
    {
        _view.Ctx = ctx;
        _view.Result = result;
        _view.HoverBar = -1;
        if (result.Trades.Count > 0) FocusTrade(result.Trades[0]);
        else ShowAll();
        Invalidate();
    }

    public void Clear()
    {
        _view.Ctx = null;
        _view.Result = null;
        _view.Focus = null;
        _view.HoverBar = -1;
        Invalidate();
    }

    /// <summary>Zoom to the bar window that contains the whole trade logic.</summary>
    public void FocusTrade(Trade? t)
    {
        _view.Focus = t;
        if (_view.Ctx is null) { Invalidate(); return; }
        if (t is null) { ShowAll(); return; }

        var (start, end) = ChartRenderer.WindowFor(_view.Ctx, t);
        _view.Start = start;
        _view.End = end;
        Invalidate();
    }

    public void ShowAll()
    {
        _view.Focus = null;
        _view.Start = 0;
        _view.End = _view.Ctx?.N ?? 0;
        Invalidate();
    }

    /// <summary>Force a bar window (used by the live monitor to follow the newest bars).</summary>
    public void SetRange(int start, int end)
    {
        if (_view.Ctx is null) return;
        int n = _view.Ctx.N;
        start = Math.Clamp(start, 0, Math.Max(0, n - 2));
        end = Math.Clamp(end, start + 2, n);
        _view.Start = start;
        _view.End = end;

        // 选中的那一笔已经不在窗口里就把高亮/卡片清掉，免得残留
        if (_view.Focus is { } t && (t.ExitIdx < start || t.EntryIdx >= end))
            _view.Focus = null;

        Invalidate();
    }

    // ----------------------------------------------------------------- paint
    protected override void OnPaint(PaintEventArgs e)
    {
        if (_view.Ctx is null || _view.Result is null)
        {
            using var bg = new SolidBrush(C_BG);
            e.Graphics.FillRectangle(bg, ClientRectangle);
            using var dim = new SolidBrush(Color.FromArgb(139, 148, 158));
            using var font = new Font("Microsoft YaHei UI", 9f);
            using var sf = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
            };
            e.Graphics.DrawString("点「运行回测」看历史每笔买卖点，或点「● 开始盯盘」——盯盘会顺带把最近 1,500 根的走势和买卖点画在这里",
                font, dim, ClientRectangle, sf);
            return;
        }

        _renderer.Draw(e.Graphics, ClientRectangle, _view);
    }

    // ------------------------------------------------------------ interaction
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_view.Ctx is null) return;

        int n = _view.Ctx.N;
        int start = Math.Clamp(_view.Start, 0, n - 2);
        int end = Math.Clamp(_view.End, start + 2, n);
        int len = end - start;

        double factor = e.Delta > 0 ? 0.8 : 1.25;
        int newLen = Math.Clamp((int)Math.Round(len * factor), 40, n);
        if (newLen == len) return;

        int anchor = ChartRenderer.BarAtX(ClientRectangle, _view, e.X);
        if (anchor < 0) anchor = start + len / 2;
        double ratio = (anchor - start) / (double)len;

        int newStart = (int)Math.Round(anchor - ratio * newLen);
        newStart = Math.Clamp(newStart, 0, Math.Max(0, n - newLen));

        _view.Start = newStart;
        _view.End = Math.Min(n, newStart + newLen);
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left || _view.Ctx is null) return;
        _dragging = true;
        _moved = false;
        _dragOrigin = e.Location;
        _dragStartBar = _view.Start;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_view.Ctx is null) return;

        if (_dragging)
        {
            if (Math.Abs(e.X - _dragOrigin.X) > 3) _moved = true;
            int len = _view.End - _view.Start;
            float plotW = Math.Max(1f, (ClientRectangle.Width - 84f - 10f));
            int shift = (int)Math.Round((_dragOrigin.X - e.X) / plotW * len);
            int n = _view.Ctx.N;
            int newStart = Math.Clamp(_dragStartBar + shift, 0, Math.Max(0, n - len));
            if (newStart != _view.Start)
            {
                _view.Start = newStart;
                _view.End = Math.Min(n, newStart + len);
                Cursor = Cursors.SizeWE;
                Invalidate();
            }
            return;
        }

        int bar = ChartRenderer.BarAtX(ClientRectangle, _view, e.X);
        bool inside = e.X >= 10 && e.X <= ClientRectangle.Width - 84 &&
                      e.Y >= 42 && e.Y <= ClientRectangle.Height - 26;
        int hover = inside ? bar : -1;
        if (hover != _view.HoverBar)
        {
            _view.HoverBar = hover;
            if (hover >= 0) SetTip(hover);
            else _tip.Hide(this);
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        Cursor = Cursors.Default;
        if (!_dragging) return;
        _dragging = false;
        if (_moved || e.Button != MouseButtons.Left) return;

        int tid = HitTestTrade(e.Location);
        if (tid > 0)
        {
            TradePicked?.Invoke(this, tid);
            var t = _view.Result?.Trades.FirstOrDefault(x => x.Tid == tid);
            if (t is not null) FocusTrade(t);
        }
    }

    protected override void OnDoubleClick(EventArgs e)
    {
        base.OnDoubleClick(e);
        if (_view.Focus is not null) FocusTrade(_view.Focus);
        else ShowAll();
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_view.Ctx is null) return;
        int n = _view.Ctx.N;
        int len = _view.End - _view.Start;
        int shift = e.KeyCode switch
        {
            Keys.Left => -Math.Max(1, len / 10),
            Keys.Right => Math.Max(1, len / 10),
            Keys.OemMinus or Keys.Subtract => 0,
            Keys.Oemplus or Keys.Add => 0,
            _ => int.MinValue,
        };
        if (shift == int.MinValue) return;

        if (shift == 0)
        {
            int newLen = Math.Clamp(e.KeyCode is Keys.OemMinus or Keys.Subtract ? len + len / 5 : len - len / 5, 40, n);
            int mid = _view.Start + len / 2;
            _view.Start = Math.Clamp(mid - newLen / 2, 0, Math.Max(0, n - newLen));
            _view.End = Math.Min(n, _view.Start + newLen);
        }
        else
        {
            int start = Math.Clamp(_view.Start + shift, 0, Math.Max(0, n - len));
            _view.Start = start;
            _view.End = Math.Min(n, start + len);
        }
        Invalidate();
    }

    private int HitTestTrade(Point p)
    {
        var result = _view.Result;
        if (result is null) return -1;

        int best = -1;
        double bestDist = double.MaxValue;
        foreach (var t in result.Trades)
        {
            if (t.EntryIdx < _view.Start || t.EntryIdx >= _view.End) continue;
            float x = ChartRenderer.XOf(ClientRectangle, _view, t.EntryIdx);
            double d = Math.Abs(x - p.X);
            if (d < bestDist && d <= 14)
            {
                bestDist = d;
                best = t.Tid;
            }
        }
        return best;
    }

    private void SetTip(int bar)
    {
        if (_view.Ctx is null) return;
        var ctx = _view.Ctx;
        var text = $"{ctx.T[bar]:MM-dd HH:mm}  开 {ChartRenderer.FmtPrice(ctx.O[bar])}  " +
                   $"高 {ChartRenderer.FmtPrice(ctx.H[bar])}  低 {ChartRenderer.FmtPrice(ctx.L[bar])}  " +
                   $"收 {ChartRenderer.FmtPrice(ctx.C[bar])}";
        var trade = _view.Result?.Trades.FirstOrDefault(t => bar >= t.EntryIdx && bar <= t.ExitIdx);
        if (trade is not null)
            text += $"\n持仓中 · #{trade.Tid} {(trade.Direction == 1 ? "多" : "空")} · R {trade.R:+0.00;-0.00}";
        _tip.Show(text, this, PointToClient(Cursor.Position).X + 16, PointToClient(Cursor.Position).Y + 20, 6000);
    }
}
