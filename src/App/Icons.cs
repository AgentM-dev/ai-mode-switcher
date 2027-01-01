using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using ModeSwitcher.Core;

namespace ModeSwitcher.App;

/// <summary>로봇 아이콘. 일반은 두 눈을 뜨고, 게임은 한쪽 눈을 감고, 야간은 두 눈을 감고 달이 뜬다.</summary>
static class Icons
{
    static readonly Color Yellow = ColorTranslator.FromHtml("#FFD23F");

    static string ColorOf(string mode) => mode switch { Modes.Game => "#B8371B", Modes.Night => "#2B2358", _ => "#1F4FB8" };

    /// <param name="face">null이면 프로그램 파일에 넣는 대표 아이콘(파랑, 한쪽 눈 감음)</param>
    /// <param name="plain">정하면 이 색 하나와 흰색으로만 그린다. 고르지 않은 모드에 쓴다.</param>
    public static Bitmap Draw(string? face, int size, string? plain = null)
    {
        var b = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(b);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.ScaleTransform(size / 256f, size / 256f);
        var back = ColorTranslator.FromHtml(plain ?? ColorOf(face ?? Modes.Normal));
        var small = size < 28;                       // 트레이 크기에서는 눈을 키우고 귀를 뺀다
        using var bg = new SolidBrush(back);
        using var yellow = new SolidBrush(plain == null ? Yellow : Color.White);
        Fill(g, bg, 0, 0, 256, 256, 56);
        using (var line = new Pen(Color.White, small ? 20 : 13)) g.DrawLine(line, 128, 92, 128, 52);
        g.FillEllipse(face == Modes.Night ? Brushes.White : yellow, small ? 106 : 111, small ? 20 : 29, small ? 44 : 34, small ? 44 : 34);
        if (small) Fill(g, Brushes.White, 26, 82, 204, 146, 46);
        else
        {
            Fill(g, Brushes.White, 18, 130, 20, 46, 9);
            Fill(g, Brushes.White, 218, 130, 20, 46, 9);
            Fill(g, Brushes.White, 44, 84, 168, 134, 42);
        }
        if (face == Modes.Night)
        {
            using var moon = new GraphicsPath { FillMode = FillMode.Winding };
            float x = small ? 168 : 174, d = small ? 78 : 64;
            g.FillEllipse(yellow, x, 8, d, d);
            g.FillEllipse(bg, x - d * .32f, 8 - d * .14f, d * .88f, d * .88f);
        }
        Eye(g, back, 94 - (small ? 12 : 0), face == Modes.Night, small);
        Eye(g, back, 163 + (small ? 11 : 0), face != Modes.Normal, small);
        return b;
    }

    static void Eye(Graphics g, Color c, float x, bool closed, bool small)
    {
        float y = 150, r = small ? 27 : 19;
        if (!closed) { using var f = new SolidBrush(c); g.FillEllipse(f, x - r, y - r, 2 * r, 2 * r); return; }
        using var p = new Pen(c, small ? 24 : 15) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        var w = small ? 25 : 19;
        if (small) g.DrawLine(p, x - w, y + 3, x + w, y + 3);
        else g.DrawBezier(p, x - w, y - 4, x - w * .35f, y + 11, x + w * .35f, y + 11, x + w, y - 4);
    }

    static void Fill(Graphics g, Brush b, float x, float y, float w, float h, float r)
    {
        using var p = new GraphicsPath();
        var d = 2 * r;
        p.AddArc(x, y, d, d, 180, 90); p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90); p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        g.FillPath(b, p);
    }

    /// <summary>여러 크기를 담은 .ico</summary>
    public static byte[] Ico(string? face)
    {
        var images = new[] { 16, 20, 24, 32, 40, 48, 64, 128, 256 }.Select(n =>
        {
            using var b = Draw(face, n);
            using var m = new MemoryStream();
            b.Save(m, ImageFormat.Png);
            return (Size: n, Data: m.ToArray());
        }).ToList();
        using var s = new MemoryStream();
        using var w = new BinaryWriter(s);
        w.Write((short)0); w.Write((short)1); w.Write((short)images.Count);
        var at = 6 + 16 * images.Count;
        foreach (var (n, data) in images)
        {
            w.Write((byte)n); w.Write((byte)n); w.Write((short)0); w.Write((short)1); w.Write((short)32);
            w.Write(data.Length); w.Write(at);
            at += data.Length;
        }
        foreach (var (_, data) in images) w.Write(data);
        return s.ToArray();
    }

    public static System.Windows.Media.ImageSource Window(string face) =>
        System.Windows.Media.Imaging.BitmapFrame.Create(new MemoryStream(Ico(face)), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
}
