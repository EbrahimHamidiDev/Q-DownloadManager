using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace QDM.Views
{
    /// <summary>
    /// Draws the notification-area icon: the QDM logo, and while downloads are hidden a thin progress bar
    /// under it (green running, amber paused, red error) and the number of hidden downloads in a badge.
    /// One icon for any number of downloads.
    /// </summary>
    public sealed class TrayIconRenderer : IDisposable
    {
        public enum State { Running, Paused, Error }
        readonly Bitmap _logo;
        Icon _current;
        IntPtr _hicon;
        string _lastKey;

        public TrayIconRenderer(System.IO.Stream logoPng) { _logo = new Bitmap(logoPng); }

        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        /// <summary>Returns the icon for this state, or null when nothing changed since the last call.</summary>
        public Icon Render(int size, int count, double percent, State state)
        {
            int pct = (int)Math.Round(Math.Clamp(percent, 0, 100));
            var key = $"{size}|{count}|{pct}|{state}";
            if (key == _lastKey) return null;
            _lastKey = key;
            using var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                if (count <= 0) g.DrawImage(_logo, 0, 0, size, size);
                else
                {
                    // logo a little smaller to leave room for the bar
                    int bar = Math.Max(3, size / 8);
                    int logo = size - bar - 1;
                    g.DrawImage(_logo, (size - logo) / 2f, 0, logo, logo);
                    var track = new Rectangle(1, size - bar, size - 2, bar);
                    using (var tb = new SolidBrush(Color.FromArgb(150, 20, 24, 40))) g.FillRectangle(tb, track);
                    var c = state == State.Error ? Color.FromArgb(255, 92, 122) : state == State.Paused ? Color.FromArgb(255, 181, 71) : Color.FromArgb(43, 217, 159);
                    int w = (int)Math.Round((size - 2) * pct / 100.0);
                    if (w > 0) using (var fb = new SolidBrush(c)) g.FillRectangle(fb, new Rectangle(1, size - bar, w, bar));
                    // count badge, top right
                    var txt = count > 99 ? "99+" : count.ToString();
                    float fs = size * (txt.Length > 1 ? 0.30f : 0.36f);
                    using var f = new Font("Segoe UI", fs, FontStyle.Bold, GraphicsUnit.Pixel);
                    var ts = g.MeasureString(txt, f, PointF.Empty, StringFormat.GenericTypographic);
                    float bh = Math.Max(fs * 1.25f, size * 0.42f), bw = Math.Max(bh, ts.Width + size * 0.14f);
                    var br = new RectangleF(size - bw, 0, bw, bh);
                    using (var path = Pill(br)) using (var bb = new SolidBrush(Color.FromArgb(108, 123, 255))) g.FillPath(bb, path);
                    using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString(txt, f, Brushes.White, new RectangleF(br.X, br.Y + 0.5f, br.Width, br.Height), sf);
                }
            }
            var h = bmp.GetHicon();
            var icon = Icon.FromHandle(h);
            var old = _hicon; var oldIcon = _current;
            _hicon = h; _current = icon;
            if (old != IntPtr.Zero) { oldIcon?.Dispose(); DestroyIcon(old); }
            return icon;
        }

        public void Reset() => _lastKey = null;

        static GraphicsPath Pill(RectangleF r)
        {
            var p = new GraphicsPath();
            float d = r.Height;
            if (r.Width <= d) { p.AddEllipse(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 90, 180);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 180);
            p.CloseFigure();
            return p;
        }

        public void Dispose()
        {
            _logo.Dispose();
            if (_hicon != IntPtr.Zero) { _current?.Dispose(); DestroyIcon(_hicon); _hicon = IntPtr.Zero; }
        }
    }
}
