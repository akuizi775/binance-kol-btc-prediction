using System.Drawing;
using System.Windows.Forms;

namespace FuturesRadar;

/// <summary>
/// 深色主题复选框：Windows 默认的禁用态文字在深色背景上几乎看不见，
/// 这里自己画方框 + 对勾 + 文字，禁用时用可读的灰色。
/// </summary>
internal sealed class ReadableCheckBox : CheckBox
{
    private static readonly Color BoxBg = Color.FromArgb(13, 17, 23);
    private static readonly Color BoxBorder = Color.FromArgb(139, 148, 158);
    private static readonly Color CheckColor = Color.FromArgb(63, 185, 80);
    private static readonly Color TextDisabled = Color.FromArgb(139, 148, 158);
    private static readonly Color TextEnabled = Color.FromArgb(230, 237, 243);

    public ReadableCheckBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var s = base.GetPreferredSize(proposedSize);
        return new Size(s.Width + 12, s.Height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var back = BackColor;
        g.Clear(back);

        int box = 15;
        var rect = new Rectangle(1, Math.Max(0, (Height - box) / 2), box, box);
        using (var fill = new SolidBrush(BoxBg)) g.FillRectangle(fill, rect);
        using (var pen = new Pen(BoxBorder)) g.DrawRectangle(pen, rect);

        if (Checked)
        {
            using var check = new Pen(CheckColor, 2f);
            var pts = new[]
            {
                new Point(rect.Left + 3, rect.Top + 7),
                new Point(rect.Left + 7, rect.Top + 11),
                new Point(rect.Left + 12, rect.Top + 4),
            };
            g.DrawLines(check, pts);
        }

        var color = Enabled ? TextEnabled : TextDisabled;
        var textRect = new Rectangle(21, 0, Math.Max(0, Width - 21), Height);
        TextRenderer.DrawText(g, Text, Font, textRect, color, back,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
    }
}
