using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace Installer
{
    /// <summary>
    /// 候选区上方的封面预览条：左边 16:9 缩略图，右边 MOD 名 + 改动/体积/来源。
    /// 自绘而不是拼 PictureBox + 三个 Label —— 一个控件一次 SetBounds，排版跟着宽度走，
    /// 换主题也只是重画，不用同步一堆子控件的颜色。
    /// </summary>
    internal sealed class CoverPeek : Control
    {
        private Image img;
        private string title = "";
        private string meta = "";
        private string src = "";
        private string hint = "";
        private string info = "";        // 竖版才用：「标签\t值」若干行（\n 分隔，没有标签的行当说明文字）
        private string chips = "";       // 竖版才用：标题下那排胶囊，\t 分隔（替换层 / 大小 / 状态）
        private bool owned;                 // img 是不是自己 new 出来的（要自己释放）
        private int contentHeight;
        private int scrollOffset;
        private bool tall;

        public bool CanScroll { get { return tall && contentHeight > Height + 1; } }

        public CoverPeek()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.SurfaceAlt;
        }

        /// <summary>显示某个 MOD 的封面。imgPath 为 null 就画占位。</summary>
        public void Show(string name, string metaText, string srcText, string imgPath, string hintText, string infoText)
        {
            Image loaded = null;
            try
            {
                if (!string.IsNullOrEmpty(imgPath) && System.IO.File.Exists(imgPath))
                {
                    // 从文件流读一份自己的副本：缓存文件随时可能被清理，别把句柄留在磁盘上
                    byte[] raw = System.IO.File.ReadAllBytes(imgPath);
                    using (System.IO.MemoryStream ms = new System.IO.MemoryStream(raw))
                        using (Image im0 = Image.FromStream(ms)) loaded = WsThumb.Flatten(im0, im0.Width, im0.Height);   // 抄一份单帧，流关掉也能画
                }
            }
            catch { loaded = null; }

            Detach();
            img = loaded;
            owned = loaded != null;
            title = name ?? "";
            meta = metaText ?? "";
            src = srcText ?? "";
            hint = hintText ?? "";
            info = infoText ?? "";
            chips = "";
            ResetScroll();
            Invalidate();
        }

        /// <summary>同上，另给一排胶囊标签（"\t" 分隔：替换层 / 大小 / 状态）。</summary>
        public void Show(string name, string metaText, string srcText, string imgPath, string hintText, string infoText, string chipsText)
        {
            Show(name, metaText, srcText, imgPath, hintText, infoText);
            chips = chipsText ?? "";
            Invalidate();
        }

        /// <summary>
        /// 同一套排版，但图已经在内存里（工坊推荐区用：封面是网上下回来裁好的，没有磁盘路径）。
        /// 图归调用方所有（ImageList 还要继续用），这里不释放 —— owned=false。
        /// </summary>
        public void ShowImage(string name, string metaText, string srcText, Image image, string hintText, string infoText)
        {
            Detach();
            img = image;
            owned = false;
            title = name ?? "";
            meta = metaText ?? "";
            src = srcText ?? "";
            hint = hintText ?? "";
            info = infoText ?? "";
            chips = "";
            ResetScroll();
            Invalidate();
        }

        private void ResetScroll()
        {
            contentHeight = 0;
            scrollOffset = 0;
        }

        private int MaxScroll { get { return Math.Max(0, contentHeight - Height); } }

        private void ClampScroll()
        {
            int max = MaxScroll;
            int next = Math.Max(0, Math.Min(max, scrollOffset));
            if (next == scrollOffset) return;
            scrollOffset = next;
            Invalidate();
        }
        public void Clear(string hintText)
        {
            Detach();
            title = "";
            meta = "";
            src = "";
            hint = hintText ?? "";
            info = "";
            chips = "";
            ResetScroll();
            Invalidate();
        }

        private void Detach()
        {
            if (owned && img != null) { try { img.Dispose(); } catch { } }
            img = null;
            owned = false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Detach();
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            // 竖着用（右侧详情栏）：图在上、字在下；横着用（候选区顶上那条）：图在左、字在右
            tall = Height > Width * 8 / 10;
            if (tall) { PaintTall(g); return; }
            ResetScroll();

            Rectangle full = new Rectangle(0, 0, Width, Height);
            using (GraphicsPath bg = Round(full, Dpi.S(8)))
            {
                using (SolidBrush b = new SolidBrush(Theme.SurfaceAlt)) g.FillPath(b, bg);
                using (Pen p = new Pen(Theme.LineSoft)) g.DrawPath(p, bg);
            }

            int pad = Dpi.S(8);
            int th = Math.Max(Dpi.S(48), Height - pad * 2);
            int tw = th * 16 / 9;
            if (tw > Width / 2 - pad) { tw = Math.Max(Dpi.S(60), Width / 2 - pad); th = tw * 9 / 16; }
            Rectangle thumb = new Rectangle(pad, (Height - th) / 2, tw, th);

            using (GraphicsPath clip = Round(thumb, Dpi.S(6)))
            {
                GraphicsState st = g.Save();
                g.SetClip(clip);
                if (img != null)
                {
                    // cover：等比铺满，多出来的裁掉
                    float s = Math.Max((float)thumb.Width / img.Width, (float)thumb.Height / img.Height);
                    int dw = (int)Math.Ceiling(img.Width * s), dh = (int)Math.Ceiling(img.Height * s);
                    // 顶部对齐：封面多为人物/枪械，居中裁会把头/枪口切掉（用户反馈「预览图顶部被遮挡」）
                    g.DrawImage(img, new Rectangle(thumb.X + (thumb.Width - dw) / 2, thumb.Y, dw, dh));
                }
                else
                {
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(46, 50, 58)))
                        g.FillRectangle(b, thumb);
                    string ch = "";
                    if (title.Length > 0 && hint.Length == 0) ch = title.Substring(0, 1);
                    if (ch.Length > 0)
                    {
                        using (Font f = new Font(Theme.UIBold.FontFamily, Math.Max(11f, th / 4f), FontStyle.Bold))
                        using (SolidBrush b = new SolidBrush(Theme.Ink3))
                        {
                            SizeF sz = g.MeasureString(ch, f);
                            g.DrawString(ch, f, b, thumb.X + (thumb.Width - sz.Width) / 2,
                                         thumb.Y + (thumb.Height - sz.Height) / 2);
                        }
                    }
                    string tag = hint.Length > 0 ? hint : "包内无图";
                    using (Font f = new Font(Theme.UISmall.FontFamily, 7.5f))
                    using (SolidBrush b = new SolidBrush(Theme.Ink3))
                    {
                        SizeF sz = g.MeasureString(tag, f);
                        g.DrawString(tag, f, b, thumb.X + (thumb.Width - sz.Width) / 2,
                                     thumb.Y + thumb.Height - sz.Height - Dpi.S(3));
                    }
                }
                g.Restore(st);
            }
            using (Pen p = new Pen(Theme.LineSoft)) { using (GraphicsPath cp = Round(thumb, Dpi.S(6))) g.DrawPath(p, cp); }

            // 右侧文字
            int tx = thumb.Right + Dpi.S(10);
            int tw2 = Width - tx - pad;
            if (tw2 < Dpi.S(40)) return;

            if (title.Length == 0)
            {
                TextRenderer.DrawText(g, hint, Theme.UI, new Rectangle(tx, 0, tw2, Height),
                    Theme.Ink3, TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                return;
            }

            int line1 = Dpi.S(20), line2 = Dpi.S(18), line3 = Dpi.S(18);
            int top = (Height - (line1 + line2 + line3)) / 2;
            TextRenderer.DrawText(g, title, Theme.UIBold, new Rectangle(tx, top, tw2, line1),
                Theme.Ink, TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, meta, Theme.UISmall, new Rectangle(tx, top + line1, tw2, line2),
                Theme.Ink2, TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            // 来源徽标：有图才说得清这张图哪来的，没图就明说没有
            if (src.Length > 0)
            {
                bool has = img != null;
                Color ink = has ? Theme.Info : Theme.Ink3;
                Color bgb = has ? Color.FromArgb(27, 42, 58) : Color.FromArgb(42, 46, 53);
                Font f = Theme.UISmall;
                Size sz = TextRenderer.MeasureText(g, src, f);
                Rectangle badge = new Rectangle(tx, top + line1 + line2 + Dpi.S(1),
                                                Math.Min(tw2, sz.Width + Dpi.S(6)), Dpi.S(16));
                using (GraphicsPath bp = Round(badge, Dpi.S(3)))
                {
                    using (SolidBrush b = new SolidBrush(bgb)) g.FillPath(b, bp);
                }
                TextRenderer.DrawText(g, src, f, badge, ink,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        /// <summary>
        /// 竖版（右侧详情栏）：16:9 大图贴栏边在上，往下是标题 / 胶囊标签 / 键值两列。
        /// 键值两列的标签列固定 64px、右对齐，值列从 72px 起，行高 22。
        /// </summary>
        private void PaintTall(Graphics g)
        {
            using (SolidBrush b = new SolidBrush(Theme.Surface))
                g.FillRectangle(b, new Rectangle(0, 0, Width, Height));

            GraphicsState state = g.Save();
            g.SetClip(new Rectangle(0, 0, Width, Height));
            g.TranslateTransform(0, -scrollOffset);

            int pad = Dpi.S(12);
            int iw = Math.Max(Dpi.S(40), Width);
            int ih;
            if (img != null)
            {
                ih = iw * 9 / 16;
                int maxH = Math.Min(Dpi.S(280), Math.Max(Dpi.S(80), Height * 42 / 100));
                if (ih > maxH) { ih = maxH; iw = ih * 16 / 9; }
            }
            else
            {
                ih = Math.Min(Dpi.S(88), Math.Max(Dpi.S(56), Height * 18 / 100));
            }
            Rectangle thumb = new Rectangle((Width - iw) / 2, 0, iw, ih);

            if (img != null)
            {
                float s = Math.Max((float)thumb.Width / img.Width, (float)thumb.Height / img.Height);
                int dw = (int)Math.Ceiling(img.Width * s), dh = (int)Math.Ceiling(img.Height * s);
                g.DrawImage(img, new Rectangle(thumb.X + (thumb.Width - dw) / 2, thumb.Y, dw, dh));
            }
            else if (title.Length > 0)
            {
                using (SolidBrush b2 = new SolidBrush(Theme.SurfaceAlt)) g.FillRectangle(b2, thumb);
                // 无图时给一枚大字首字母，比只在正中写「包内无图」更像一张封面
                string ch0 = title.Substring(0, 1);
                using (Font bf = new Font(Theme.UIBold.FontFamily, Math.Max(14f, ih / 5f), FontStyle.Bold))
                using (SolidBrush bb = new SolidBrush(Theme.Ink3))
                {
                    SizeF bsz = g.MeasureString(ch0, bf);
                    g.DrawString(ch0, bf, bb, thumb.X + (thumb.Width - bsz.Width) / 2,
                                 thumb.Y + (thumb.Height - bsz.Height) / 2 - Dpi.S(8));
                }
                string tag = hint.Length > 0 ? hint : "包内无图";
                using (Font f = new Font(Theme.UISmall.FontFamily, 8.5f))
                using (SolidBrush b2 = new SolidBrush(Theme.Ink3))
                {
                    SizeF sz = g.MeasureString(tag, f);
                    g.DrawString(tag, f, b2, thumb.X + (thumb.Width - sz.Width) / 2,
                                 thumb.Bottom - sz.Height - Dpi.S(8));
                }
            }

            int tx = pad;
            int tw = Math.Max(Dpi.S(40), Width - pad * 2);
            int y = thumb.Bottom + Dpi.S(12);
            if (title.Length == 0)
            {
                TextRenderer.DrawText(g, hint, Theme.UI, new Rectangle(tx, y, tw, Math.Max(Dpi.S(40), Height - y)),
                    Theme.Ink3, TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                contentHeight = Height;
                g.Restore(state);
                ClampScroll();
                return;
            }

            using (Font tf = new Font(Theme.UIBold.FontFamily, 12.75f, FontStyle.Bold))
            {
                Size need = TextRenderer.MeasureText(g, title, tf, new Size(tw, int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                int titleH = Math.Max(Dpi.S(26), need.Height);
                TextRenderer.DrawText(g, title, tf, new Rectangle(tx, y, tw, titleH),
                    Theme.Ink, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak
                    | TextFormatFlags.NoPrefix);
                y += titleH + Dpi.S(12);
            }

            if (chips.Length > 0) y = PaintChips(g, y, tw, tx) + Dpi.S(12);
            if (info.Length > 0) y = PaintInfo(g, y, tx, tw);

            contentHeight = y + Dpi.S(8);
            g.Restore(state);
            ClampScroll();
            PaintScrollBar(g);
        }

        private void PaintScrollBar(Graphics g)
        {
            int max = MaxScroll;
            if (max <= 0) return;
            int trackTop = Dpi.S(6), trackH = Math.Max(Dpi.S(20), Height - trackTop * 2);
            int thumbH = Math.Max(Dpi.S(28), trackH * Height / Math.Max(Height, contentHeight));
            thumbH = Math.Min(trackH, thumbH);
            int y = trackTop + (trackH - thumbH) * scrollOffset / max;
            int x = Width - Dpi.S(5);
            using (SolidBrush track = new SolidBrush(Theme.LineSoft))
                g.FillRectangle(track, x, trackTop, Dpi.S(2), trackH);
            using (SolidBrush thumb = new SolidBrush(Theme.Ink3))
                g.FillRectangle(thumb, x, y, Dpi.S(2), thumbH);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (CanScroll)
            {
                int step = Math.Max(Dpi.S(24), Math.Abs(e.Delta) / 120 * Dpi.S(56));
                scrollOffset += e.Delta > 0 ? -step : step;
                ClampScroll();
            }
            base.OnMouseWheel(e);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ClampScroll();
        }

        /// <summary>一排胶囊标签：chips 用 "\t" 分隔，每个一条；一行放不下就把后面的省略掉。</summary>
        private int PaintChips(Graphics g, int y, int maxW, int tx)
        {
            int h = Dpi.S(20);
            int gap = Dpi.S(6);
            int x = 0;
            string[] parts = chips.Split('\t');
            for (int i = 0; i < parts.Length; i++)
            {
                string t = (parts[i] == null ? "" : parts[i]).Trim();
                if (t.Length == 0) continue;
                Size sz = TextRenderer.MeasureText(g, t, Theme.UISmall, Size.Empty, TextFormatFlags.NoPadding);
                int w = Math.Min(maxW, sz.Width + Dpi.S(16));
                if (x > 0 && x + w > maxW) { y += h + gap; x = 0; }
                Rectangle r = new Rectangle(tx + x, y, w, h);
                using (GraphicsPath p = Round(r, Dpi.S(4)))
                using (SolidBrush b = new SolidBrush(Theme.SurfaceAlt)) g.FillPath(b, p);
                TextRenderer.DrawText(g, t, Theme.UISmall, r, Theme.Ink3,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                x += w + gap;
            }
            return y + h;
        }

        /// <summary>
        /// 「标签 / 值」两列：标签列 64px、右对齐、11.5px 辅助色；值列从 72px 起、13.5px 正文色，行高 22。
        /// info 用 "\t" 分标签和值、"\n" 分条；没有 "\t" 的行当说明文字，通栏换行排在最后。
        /// </summary>
        private int PaintInfo(Graphics g, int y, int tx, int tw)
        {
            int gap = Dpi.S(8);
            int rowH = Dpi.S(22);
            // 标签列按最长的一条量：四字标签（改了什么 / 游戏里叫）不会再挤到值上
            int labelW = Dpi.S(48);
            {
                string[] labs = info.Replace("\r\n", "\n").Split('\n');
                for (int li = 0; li < labs.Length; li++)
                {
                    string ln = labs[li] == null ? "" : labs[li].Trim();
                    int tb = ln.IndexOf('\t');
                    if (tb <= 0) continue;
                    Size lw = TextRenderer.MeasureText(g, ln.Substring(0, tb).Trim(), Theme.UISmall,
                        Size.Empty, TextFormatFlags.NoPadding);
                    if (lw.Width + Dpi.S(4) > labelW) labelW = lw.Width + Dpi.S(4);
                }
                if (labelW > Dpi.S(88)) labelW = Dpi.S(88);
            }
            bool noteStarted = false;
            string[] lines = info.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i] == null ? "" : lines[i].Trim();
                if (line.Length == 0) continue;
                int tab = line.IndexOf('\t');
                if (tab < 0)
                {
                    if (!noteStarted) { noteStarted = true; y += Dpi.S(10); }   // 说明文字和键值对之间留一口气
                    Size noteNeed = TextRenderer.MeasureText(g, line, Theme.UISmall, new Size(tw, int.MaxValue),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                    TextRenderer.DrawText(g, line, Theme.UISmall, new Rectangle(tx, y, tw, noteNeed.Height),
                        Theme.Ink3, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak
                        | TextFormatFlags.NoPrefix);
                    y += noteNeed.Height + Dpi.S(4);
                    continue;
                }
                string label = line.Substring(0, tab).Trim();
                string value = line.Substring(tab + 1).Trim();
                int vx = tx + labelW + gap;
                int valueW = Math.Max(Dpi.S(24), tw - labelW - gap);
                // 文件名最长，硬折会把名字从中间劈开（「Dragon(AK47).vpk」单独掉到下一行）；
                // 这一行改用小一号字 + 单行省略，版式不会被撑歪
                bool fileRow = label == Lang.S("文件");
                Font vf = Theme.UI;
                Color vc = Theme.Ink;
                TextFormatFlags vflags = TextFormatFlags.Left | TextFormatFlags.Top
                    | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
                int height = rowH;
                if (fileRow)
                {
                    vf = Theme.UISmall;
                    vc = Theme.Ink2;
                    vflags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                        | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
                }
                else
                {
                    Size need = TextRenderer.MeasureText(g, value, vf, new Size(valueW, int.MaxValue),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                    height = Math.Max(rowH, need.Height);
                }
                TextRenderer.DrawText(g, label, Theme.UISmall, new Rectangle(tx, y, labelW, height), Theme.Ink3,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, value, vf, new Rectangle(vx, y, valueW, height), vc, vflags);
                y += height;
            }
            return y;
        }

        private static GraphicsPath Round(Rectangle r, int rad)
        {
            GraphicsPath p = new GraphicsPath();
            if (r.Width <= 0 || r.Height <= 0) { p.AddRectangle(r); return p; }
            int d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d <= 1) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
