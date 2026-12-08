using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Installer
{
    /// <summary>
    /// 一张"内容正在路上"的占位：骨架块 + 扫光。所有动画共用一个 33ms 定时器，
    /// 谁要动就 Watch 一下，隐藏时 Forget —— 不给每个控件各开一个 Timer。
    /// </summary>
    internal static class Pulse
    {
        private static readonly List<Control> targets = new List<Control>();
        private static readonly Timer timer = new Timer();
        private static int tick;

        static Pulse()
        {
            timer.Interval = 33;
            timer.Tick += delegate
            {
                tick++;
                for (int i = targets.Count - 1; i >= 0; i--)
                {
                    Control c = targets[i];
                    if (c == null || c.IsDisposed) { targets.RemoveAt(i); continue; }
                    if (!c.Visible) continue;
                    c.Invalidate();
                }
                if (targets.Count == 0) timer.Stop();
            };
        }

        /// <summary>关掉"减少动效"时只画静态骨架，不扫光。</summary>
        public static bool Animating { get { return !Core.Cfg.ReduceMotion; } }

        public static void Watch(Control c)
        {
            if (c == null) return;
            if (!targets.Contains(c)) targets.Add(c);
            if (Animating && !timer.Enabled) timer.Start();
        }

        public static void Forget(Control c)
        {
            if (c == null) return;
            targets.Remove(c);
            if (targets.Count == 0) timer.Stop();
        }

        /// <summary>0..1 循环，一次扫光 1.6 秒（48 帧 × 33ms，配方里的基础值）。</summary>
        public static float Phase { get { return (tick % 48) / 48f; } }

        // 扫光带缓存：一屏几十张卡、每帧都新建渐变笔刷太费，按卡宽生成一张 1px 高的带子，之后直接贴图。
        private static readonly Dictionary<int, Bitmap> sheenBands = new Dictionary<int, Bitmap>();

        /// <summary>在给定矩形上刷一道柔光（调用方负责裁剪，卡片才不会画出圆角）。</summary>
        public static void PaintSheen(Graphics g, Rectangle r)
        {
            if (!Animating || r.Width <= 0 || r.Height <= 0) return;
            // 最基础的骨架扫光：40% 卡宽的柔光从卡片左外侧平移到右外侧，1.6 秒一轮，无限循环。
            // 所有骨架共用同一个相位（整面墙一起扫）；错开相位会变成"一排卡依次亮"，那是多余的动效。
            int band = Math.Max(Dpi.S(48), r.Width * 2 / 5);
            float ph = Phase;
            float e = ph < 0.5f ? 2f * ph * ph : 1f - 2f * (1f - ph) * (1f - ph);   // ease-in-out：起止慢、中间快
            int x = r.X - band + (int)((r.Width + band) * e);
            Bitmap bmp = BandOf(band);
            if (bmp == null) return;
            try { g.DrawImage(bmp, new Rectangle(x, r.Y, band, r.Height)); }
            catch { }
        }

        /// <summary>按宽度取一张渐变带（缓存，卡宽变了才重建；最多留 6 种宽度）。</summary>
        private static Bitmap BandOf(int band)
        {
            Bitmap b;
            if (sheenBands.TryGetValue(band, out b)) return b;
            try
            {
                b = new Bitmap(band, 1, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (Graphics gb = Graphics.FromImage(b))
                using (LinearGradientBrush br = new LinearGradientBrush(
                    new Rectangle(0, 0, band, 1), Color.Transparent, Color.Transparent, LinearGradientMode.Horizontal))
                {
                    ColorBlend blend = new ColorBlend(3);
                    blend.Colors = new Color[] { Color.Transparent, Color.FromArgb(26, 255, 255, 255), Color.Transparent };
                    blend.Positions = new float[] { 0f, 0.5f, 1f };
                    br.InterpolationColors = blend;
                    gb.FillRectangle(br, 0, 0, band, 1);
                }
                if (sheenBands.Count >= 6)
                {
                    foreach (Bitmap old0 in sheenBands.Values) { try { old0.Dispose(); } catch { } }
                    sheenBands.Clear();
                }
                sheenBands[band] = b;
                return b;
            }
            catch { return null; }
        }
    }

    /// <summary>
    /// 悬停确认（hover intent）：鼠标在同一项上停稳约 220ms 才算"用户想看它"，
    /// 快速横穿列表/卡片墙时不触发。2026-12-08 用户反馈：以前指到就换右侧详情，
    /// 从左边挪到右侧详情区、或去点右栏那几个按钮的途中会扫过别的 MOD，
    /// 详情连换好几轮，按钮的作用对象也跟着变。
    /// 状态各管各的：一个控件一个实例，不做全局单例。
    /// </summary>
    internal sealed class HoverGate
    {
        /// <summary>停稳多久算数（毫秒）。定时器 50ms 一跳，实际生效最多再多 50ms。</summary>
        public const int DwellMs = 220;
        private const int StillPx = 8;          // 相对"上次计时的位置"挪动超过这个数就算还在走，重新计时
        private readonly Control host;
        private readonly Action<int> onCommit;
        private readonly Timer timer = new Timer();
        private int pending = -1;               // 鼠标现在停在哪一项（还没确认）
        private int shown = -1;                 // 右侧内容已经显示的是哪一项（同一项不再触发）
        private int stillSince;                 // 这一轮"停稳"从什么时候开始算
        private int anchorX, anchorY;           // 这一轮的基准点
        private bool inside;                    // 鼠标还在控件里（离开就撤掉待定）

        public HoverGate(Control host, Action<int> onCommit)
        {
            this.host = host;
            this.onCommit = onCommit;
            timer.Interval = 50;
            timer.Tick += delegate { Tick(); };
        }

        /// <summary>鼠标在这上面移动：idx = 命中的项，-1 = 不在任何项上。</summary>
        public void Move(int idx, Point pt)
        {
            inside = true;
            if (idx != pending)
            {
                pending = idx;
                stillSince = Environment.TickCount;      // 换项那一刻起算
                anchorX = pt.X; anchorY = pt.Y;
                if (idx < 0) { Stop(); return; }
            }
            else if (Math.Abs(pt.X - anchorX) + Math.Abs(pt.Y - anchorY) >= StillPx)
            {
                stillSince = Environment.TickCount;      // 还在走：重新计时
                anchorX = pt.X; anchorY = pt.Y;
            }
            if (pending >= 0 && pending != shown && !timer.Enabled) timer.Start();
        }

        /// <summary>鼠标离开控件：撤掉待定，但不动已经显示的详情 —— 离开不该换内容。</summary>
        public void Leave()
        {
            inside = false;
            pending = -1;
            Stop();
        }

        /// <summary>右侧已经显示这一项了（点选/刷新时同步），同一项不再等一次。</summary>
        public void Shown(int idx)
        {
            shown = idx;
            if (idx == pending) Stop();
        }

        /// <summary>数据整批换了（重搜/翻页/换筛选）：清掉待定与已显示标记。</summary>
        public void Reset()
        {
            pending = -1;
            shown = -1;
            inside = false;
            Stop();
        }

        private void Tick()
        {
            if (!inside || pending < 0 || pending == shown) { Stop(); return; }
            if (host != null && (host.IsDisposed || !host.Visible)) { pending = -1; Stop(); return; }
            if (Environment.TickCount - stillSince < DwellMs) return;
            shown = pending;
            Stop();
            if (onCommit != null) onCommit(shown);
        }

        private void Stop()
        {
            if (timer.Enabled) timer.Stop();
        }

        /// <summary>
        /// 自检（并进 --layoutself）：停稳才认、快速穿过不认、离开不认。返回 null = 通过。
        /// host 传 null：不判可见性，纯算术 + 定时器。
        /// </summary>
        public static string Verify()
        {
            int got = -99, hits = 0;
            HoverGate g = new HoverGate(null, delegate(int i) { got = i; hits++; });
            try
            {
                Point pt = new Point(10, 10);
                g.Move(0, pt);
                if (!PumpUntil(700, delegate { return hits == 1; }))
                    return "停稳 700ms 没等到确认（hits=" + hits + "，got=" + got + "）";
                if (got != 0) return "停稳后确认的项不对（got=" + got + "）";

                g.Move(1, new Point(pt.X + 30, pt.Y));
                g.Move(2, new Point(pt.X + 60, pt.Y));
                Pump(140);
                if (hits != 1) return "快速穿过时换了详情（hits=" + hits + "，应为 1）";

                g.Move(3, new Point(pt.X + 90, pt.Y));
                Pump(40);
                g.Leave();
                Pump(320);
                if (hits != 1) return "鼠标离开后仍换了详情（hits=" + hits + "）";

                g.Move(4, new Point(pt.X + 120, pt.Y));
                if (!PumpUntil(700, delegate { return hits == 2; }))
                    return "停下后再悬停没换详情（hits=" + hits + "，got=" + got + "）";
                if (got != 4) return "停下后确认的项不对（got=" + got + "）";
                return null;
            }
            finally { g.Dispose(); }
        }

        /// <summary>自检用：转消息循环，直到条件成立或超时。慢机器（wine / CI）的定时器会晚跳，别把等待写死成 320ms。</summary>
        private static bool PumpUntil(int ms, Func<bool> cond)
        {
            int end = Environment.TickCount + ms;
            while (Environment.TickCount < end)
            {
                Application.DoEvents();
                if (cond()) return true;
                System.Threading.Thread.Sleep(10);
            }
            return cond();
        }

        /// <summary>自检用：转一会儿消息循环，让 50ms 定时器真的跳。</summary>
        private static void Pump(int ms)
        {
            int end = Environment.TickCount + ms;
            while (Environment.TickCount < end)
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(10);
            }
        }

        public void Dispose()
        {
            Stop();
            timer.Dispose();
        }
    }

    /// <summary>
    /// 右栏的加载占位。两种形态：
    ///  · 全屏（内容还是空的）：标题 + 骨架块，告诉用户"在读了，别急着关"；
    ///  · 细条（已经有内容，只是在重扫）：顶部一条进度光带，不遮住现有内容。
    /// </summary>
    internal sealed class LoadingPane : Control
    {
        private string title = "";
        private string hint = "";
        private bool fullMode = true;
        private int startedAt;

        public LoadingPane()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Surface;
            Visible = false;
        }

        /// <summary>显示占位。fullMode=true 时铺满父容器，false 时只占顶部细条。</summary>
        public void ShowLoad(string text, string sub, bool fullMode)
        {
            title = text ?? "";
            hint = sub ?? "";
            this.fullMode = fullMode;
            startedAt = Environment.TickCount;
            Control p = Parent;
            if (fullMode)
            {
                Dock = DockStyle.Fill;
            }
            else
            {
                Dock = DockStyle.None;
                SetBounds(0, 0, p != null ? p.ClientSize.Width : Width, Dpi.S(26));
            }
            Visible = true;
            BringToFront();
            Pulse.Watch(this);
            Invalidate();
        }

        public void HideLoad()
        {
            if (!Visible) return;
            Visible = false;
            Pulse.Forget(this);
        }

        /// <summary>不转圈的静态说明（失败/空库这类终态）：占满面板，但没有"还在加载"的暗示。</summary>
        public void ShowMessage(string text, string sub)
        {
            title = text ?? "";
            hint = sub ?? "";
            fullMode = true;
            startedAt = Environment.TickCount;
            Dock = DockStyle.Fill;
            Visible = true;
            BringToFront();
            Pulse.Forget(this);
            Invalidate();
        }

        protected override void OnParentChanged(EventArgs e)
        {
            base.OnParentChanged(e);
            if (Parent != null) Parent.SizeChanged += ParentResized;
        }

        private void ParentResized(object sender, EventArgs e)
        {
            if (!Visible || fullMode || Parent == null) return;
            SetBounds(0, 0, Parent.ClientSize.Width, Dpi.S(26));
        }

        /// <summary>画一行字：GDI+ 的 DrawString，不受 TextRenderer 在本条路径上的裁切影响。</summary>
        private static void DrawText(Graphics g, string text, Font font, Rectangle rect, Color color,
            StringAlignment align, StringAlignment line)
        {
            if (string.IsNullOrEmpty(text) || rect.Width <= 0 || rect.Height <= 0) return;
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = align;
                sf.LineAlignment = line;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                using (SolidBrush b = new SolidBrush(color))
                    g.DrawString(text, font, b, rect, sf);
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) Pulse.Watch(this); else Pulse.Forget(this);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Render(e.Graphics);
        }

        /// <summary>把整块占位画到给定 Graphics 上。OnPaint 和诊断截图共用这一份。</summary>
        internal void Render(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // GDI+ 画字：TextRenderer 走 GDI，在这种"直接画进位图"的路径上会被上下裁掉
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.Clear(Theme.Surface);

            int elapsed = Math.Max(0, (Environment.TickCount - startedAt) / 1000);
            string clock = elapsed >= 2 ? " · " + elapsed + " s" : "";

            if (!fullMode)
            {
                PaintStrip(g, clock);
                return;
            }
            PaintFull(g, clock);
        }

        /// <summary>细条：左边一句「在做什么」，底部一条走动的光带。</summary>
        private void PaintStrip(Graphics g, string clock)
        {
            Rectangle r = ClientRectangle;
            DrawText(g, title + clock, Theme.UISmall,
                new Rectangle(Dpi.S(2), 0, Math.Max(0, r.Width - Dpi.S(4)), Math.Max(0, r.Height - Dpi.S(4))),
                Theme.Ink3, StringAlignment.Near, StringAlignment.Center);

            Rectangle track = new Rectangle(0, r.Height - Dpi.S(2), r.Width, Dpi.S(2));
            using (SolidBrush b = new SolidBrush(Theme.Chip)) g.FillRectangle(b, track);
            int seg = Math.Max(Dpi.S(60), r.Width / 4);
            int x = (int)((r.Width + seg) * (Pulse.Animating ? Pulse.Phase : 0.5f)) - seg;
            using (SolidBrush b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, x, track.Y, seg, track.Height);
        }

        /// <summary>
        /// 启动占位：品牌 + 真实步骤 + 不确定进度条。
        ///
        /// 这里以前铺的是骨架卡 + 扫光 —— 那套是给"内容形状已经确定、只等填数据"的场景（比如工坊卡片墙）。
        /// 启动阶段连最后显示成方案树还是卡片墙都不知道，铺一墙卡片形状是假信息：
        /// 用户会以为马上要出一堆卡。所以改成"说清正在做什么"，进度不可测就用不确定进度条。
        /// </summary>
        private void PaintFull(Graphics g, string clock)
        {
            Rectangle r = ClientRectangle;
            int pad = Dpi.S(24);
            int w = Math.Max(0, r.Width - pad * 2);

            string step = (Core.Phase ?? "").Trim();
            if (step.Length == 0) step = title;      // 还没进到具体阶段：退回调用方给的标题

            int hBrand = Dpi.S(24);
            int hStep = Dpi.S(22);
            int hBar = Dpi.S(3);
            int hHint = hint.Length > 0 || clock.Length > 0 ? Dpi.S(18) : 0;
            int gapBrand = Dpi.S(12), gapBar = Dpi.S(18), gapHint = Dpi.S(16);

            int blockH = hBrand + gapBrand + hStep + gapBar + hBar + (hHint > 0 ? gapHint + hHint : 0);
            int top = Math.Max(pad, (r.Height - blockH) / 2 - Dpi.S(36));   // 略高于正中：视觉重心更稳

            // 信息优先级：正在做什么 > 提示 > 应用名。
            // 品牌是标识不是标题，用小字；步骤才是这段时间里唯一在变的东西，放大。
            string ver = VersionLabel();
            string brandText = ver.Length > 0 ? "L4D2 MOD 管理工具  ·  " + ver : "L4D2 MOD 管理工具";
            DrawText(g, brandText, Theme.UISmall, new Rectangle(pad, top, w, Dpi.S(16)), Theme.Ink3,
                StringAlignment.Center, StringAlignment.Near);

            int y = top + hBrand + gapBrand;
            DrawText(g, step, Theme.H2, new Rectangle(pad, y - Dpi.S(2), w, hStep + Dpi.S(4)), Theme.Ink,
                StringAlignment.Center, StringAlignment.Near);

            // 不确定进度：一段亮条在轨道里来回走。进度本来就测不出来，就不假装有百分比。
            y += hStep + gapBar;
            int barW = Math.Min(Dpi.S(340), Math.Max(Dpi.S(180), w / 3));
            Rectangle track = new Rectangle((r.Width - barW) / 2, y, barW, hBar);
            using (GraphicsPath p = Theme.Round(track, Dpi.S(2)))
            using (SolidBrush b = new SolidBrush(Theme.Chip))
                g.FillPath(b, p);

            float trip = Pulse.Animating ? Trip() : 0.5f;
            int segW = Math.Max(Dpi.S(48), barW / 3);
            int sx = track.X + (int)((barW - segW) * trip);
            using (GraphicsPath p = Theme.Round(new Rectangle(sx, track.Y, segW, track.Height), Dpi.S(2)))
            using (SolidBrush b = new SolidBrush(Theme.Accent))
                g.FillPath(b, p);

            if (hHint > 0)
            {
                string sub = hint + clock;
                DrawText(g, sub, Theme.UISmall,
                    new Rectangle(pad, y + hBar + gapHint, w, hHint), Theme.Ink3,
                    StringAlignment.Center, StringAlignment.Near);
            }
        }

        /// <summary>来回往返：0→1→0，避免光条"跳回左边"。</summary>
        private static float Trip()
        {
            float t = Pulse.Phase;
            return t < 0.5f ? t * 2f : (1f - t) * 2f;
        }

        /// <summary>标题旁边的小版本号，和主窗口标题同源，不另写一份。</summary>
        private static string VersionLabel()
        {
            try
            {
                Version v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
                return v.Build > 0 ? "v" + v.Major + "." + v.Minor + "." + v.Build
                                   : "v" + v.Major + "." + v.Minor;
            }
            catch { return ""; }
        }
    }
}
