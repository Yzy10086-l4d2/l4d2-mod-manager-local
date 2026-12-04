using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Installer
{
    /// <summary>三套深色底盘。名字沿用 ThemeMode，语义是「底盘色调」，不是明暗。</summary>
    internal enum ThemeMode { Graphite = 0, Blue = 1, Warm = 2 }

    /// <summary>
    /// 一套配色。浅色、深色各一份，字段同名，界面代码只认 Theme.Xxx，不关心当前是哪套。
    /// 深色取「近黑画布 + 少量亮度台阶」的做法：层级靠 1px 线和 2% 的明度差，
    /// 不靠阴影；红色只留给错误与破坏性操作。
    /// </summary>
    internal sealed class Palette
    {
        public Color Bg, Surface, SurfaceAlt, BtnHover, BtnDown;
        public Color Chip, ChipHover, ChipDown;
        public Color Line, LineSoft;
        public Color Ink, Ink2, Ink3;
        public Color Primary, PrimaryHover, PrimaryDown, PrimaryInk;   // 主操作：浅色近黑，深色近白
        public Color Mark;                                             // 非破坏性强调：选中条、状态点、开关
        public Color Accent, AccentHover, AccentDown, DangerHover, DangerDown;
        public Color Warn, Ok, Info;
        public Color RowOn, RowOff, RowGame;
        public Color CardEdge, SegTrack, SegEdge, TrackOff, TrackEdge, ThumbOn;
        public Color TreeBg, TreeSel, TreeHover, TreeBranch;   // 左侧方案树

        private static Color C(int r, int g, int b) { return Color.FromArgb(r, g, b); }

        /// <summary>复制一份再改几个值：三套底盘共用同一批文字/主色/状态色，改一处三套都跟。
        /// 用 MemberwiseClone 而不是手抄 40 行，免得以后加字段时三份漏改。</summary>
        public Palette With(Action<Palette> f)
        {
            Palette c = (Palette)MemberwiseClone();
            f(c);
            return c;
        }

        // 2026-11-27：浅色那一套整块删掉。它在真实窗口里怎么调都不成立（总览的暖白字、白底上
        // 三层结构糊成一片），留半套代码只会让人以为还支持浅色。深色是唯一一套；
        // 老的 light / system 配置在 Theme.Parse 里被钳成深色，不做迁移。

        public static readonly Palette Graphite = new Palette
        {
            // 2026-12-04：底盘从纯中性灰（R=G=B）换成带蓝的冷灰，取自 USB 版 v2.63 那套
            // （画布 #1E2126 / 树 #181A1E / 更深 #0F1114）。明度秩序保持不变：画布最暗、卡片亮一档、
            // 胶囊与输入再亮一档 —— 只换色相，不动层次，所以所有既有绘制代码不用改。
            Bg = C(24, 27, 32),          // #181B20 画布：比卡片暗 6 档，卡片才浮得起来
            Surface = C(30, 33, 38),     // #1E2126 卡片 / 面板（USB 版的主底色）
            SurfaceAlt = C(42, 46, 53),  // #2A2E35 输入框与胶囊：比卡片亮一档，一眼看得出能打字
            BtnHover = C(48, 53, 61),
            BtnDown = C(57, 62, 71),
            Chip = C(44, 48, 56),
            ChipHover = C(53, 58, 67),
            ChipDown = C(62, 68, 78),
            Line = C(48, 52, 60),        // #30343C 结构线
            LineSoft = C(38, 42, 49),
            Ink = C(233, 236, 239),
            Ink2 = C(150, 158, 169),     // #969EA9 次要字（对卡片 6.7:1）
            Ink3 = C(139, 149, 162),      // 对卡片 5.97:1；对选中行底(TreeSel) 4.61:1、对胶囊 5.04:1
                                          // （原来 139,147,158 在选中行只有 4.02、胶囊 4.39，不到 AA 的 4.5）
            // 深底上的主按钮用饱和度更高的红，白字 5.9:1；悬停提亮、按下压深
            Primary = C(224, 74, 50),
            PrimaryHover = C(255, 95, 69),
            PrimaryDown = C(180, 60, 40),
            PrimaryInk = C(255, 255, 255),
            Mark = C(236, 238, 241),
            Accent = C(240, 112, 106),    // 深底上把红提亮，小字也读得清
            AccentHover = C(248, 132, 126),
            AccentDown = C(214, 88, 82),
            DangerHover = C(58, 36, 34),
            DangerDown = C(69, 41, 38),
            Warn = C(230, 168, 60),
            Ok = C(67, 192, 138),
            Info = C(90, 160, 255),
            RowOn = C(27, 42, 31),
            RowOff = C(44, 39, 24),
            RowGame = C(27, 38, 50),
            CardEdge = C(48, 52, 60),
            SegTrack = C(44, 48, 56),
            SegEdge = C(62, 68, 78),
            TrackOff = C(62, 68, 78),
            TrackEdge = C(110, 116, 124),   // 对卡片 3.42:1：轨道本身太暗，靠这一圈 1px 边交代「这是个可点的开关」
            ThumbOn = C(22, 25, 29),
        
            TreeBg = C(28, 31, 36),
            TreeSel = C(45, 30, 31),
            TreeHover = C(40, 44, 51),
            TreeBranch = C(72, 78, 88),
        };

        /// <summary>蓝黑：偏藏青的底盘，其余色沿用石墨。</summary>
        public static readonly Palette Blue = Graphite.With(delegate(Palette p)
        {
            p.Bg = C(11, 16, 23);
            p.Surface = C(18, 24, 34);
            p.SurfaceAlt = C(24, 31, 42);
            p.BtnHover = C(33, 42, 55);
            p.BtnDown = C(41, 51, 66);
            p.Chip = C(29, 37, 50);
            p.ChipHover = C(38, 47, 62);
            p.ChipDown = C(47, 57, 74);
            p.Line = C(35, 45, 60);
            p.LineSoft = C(24, 31, 42);
            p.CardEdge = C(35, 45, 60);
            p.SegTrack = C(29, 37, 50);
            p.SegEdge = C(48, 59, 76);
            p.TrackOff = C(48, 57, 70);
            p.TreeBg = C(15, 21, 30);
            p.TreeHover = C(27, 35, 47);
        });

        /// <summary>暖黑：偏棕的底盘，其余色沿用石墨。</summary>
        public static readonly Palette Warm = Graphite.With(delegate(Palette p)
        {
            p.Bg = C(18, 15, 12);
            p.Surface = C(26, 22, 18);
            p.SurfaceAlt = C(33, 28, 23);
            p.BtnHover = C(42, 36, 30);
            p.BtnDown = C(51, 44, 37);
            p.Chip = C(38, 33, 27);
            p.ChipHover = C(47, 41, 34);
            p.ChipDown = C(57, 50, 42);
            p.Line = C(44, 38, 32);
            p.LineSoft = C(33, 28, 23);
            p.CardEdge = C(44, 38, 32);
            p.SegTrack = C(38, 33, 27);
            p.SegEdge = C(58, 51, 43);
            p.TrackOff = C(57, 50, 43);
            p.TreeBg = C(22, 19, 15);
            p.TreeHover = C(35, 30, 25);
        });
    }

    /// <summary>
    /// 视觉 token。所有颜色/字号/间距/圆角只在这里定义一次，
    /// 界面代码只引用，不再写字面量。
    /// </summary>
    internal static class Theme
    {
        // ---- 调色板：浅 / 深两套。字段名一个不改，界面代码照旧写 Theme.Bg ----
        private static Palette pal = Palette.Graphite;
        private static Palette prevPal = Palette.Graphite;
        private static ThemeMode mode = ThemeMode.Graphite;
        private static Color[] mapFrom = new Color[0];
        private static Color[] mapTo = new Color[0];
        private static int version = 1;

        // 表面
        public static Color Bg { get { return pal.Bg; } }                    // 窗口底
        public static Color Surface { get { return pal.Surface; } }          // 卡片
        public static Color SurfaceAlt { get { return pal.SurfaceAlt; } }

        /// <summary>
        /// 骨架占位专用两档灰。不直接借 SurfaceAlt / Chip：那两个为了「不抢眼」只差 2% 明度，
        /// 铺成一面墙时和背景几乎同色，看着像白板 —— 占位块必须看得出形状，才能说明「在加载」。
        /// </summary>
        public static Color SkeletonFill
        {
            get { return Lift(pal.SurfaceAlt, 18); }   // 跟着底盘走：蓝黑/暖黑那两套不会再闪一下冷灰
        }

        public static Color SkeletonBar
        {
            get { return Lift(pal.SurfaceAlt, 34); }
        }

        private static Color Lift(Color c, int d)
        {
            return Color.FromArgb(Math.Min(255, c.R + d), Math.Min(255, c.G + d), Math.Min(255, c.B + d));
        }
        public static Color BtnHover { get { return pal.BtnHover; } }
        public static Color BtnDown { get { return pal.BtnDown; } }
        // 浅灰胶囊按钮（iOS 的 gray tinted 次要操作）
        /// <summary>分段控件里被选中那一段的底色。必须比轨道亮一档 —— 用 Surface 的话它和卡片同色，
        /// 看起来就像轨道被挖掉一块、选中项掉到控件外面去了。</summary>
        public static Color SegThumb { get { return Lift(pal.SegTrack, 14); } }
        public static Color Chip { get { return pal.Chip; } }
        public static Color ChipHover { get { return pal.ChipHover; } }
        public static Color ChipDown { get { return pal.ChipDown; } }

        // 结构线（只用于分割与状态，不做装饰）
        public static Color Line { get { return pal.Line; } }
        public static Color LineSoft { get { return pal.LineSoft; } }

        // 文字三级
        public static Color Ink { get { return pal.Ink; } }      // 正文 / 值
        public static Color Ink2 { get { return pal.Ink2; } }    // 标签 / 次级
        public static Color Ink3 { get { return pal.Ink3; } }    // 提示 / 占位

        /// <summary>
        /// 分类胶囊的颜色：按「大类」给一个固定色相（2026-12-04 用户要求：下载页每张卡右下角要能一眼看出归到哪类）。
        /// 只用于「18% 同色底 + 同色文字/描边」的胶囊，不当主色、不参与状态语义（绿/黄/红仍是状态专用）。
        /// 大类名以 Catalog.CAT_* 为准，认不出的走灰蓝。
        /// </summary>
        internal static Color CatColor(string cat)
        {
            switch ((cat ?? "").Trim())
            {
                case "枪械": return Color.FromArgb(90, 160, 255);      // 蓝（= Theme.Info 的色相，和其他地方一致）
                case "僵尸": return Color.FromArgb(224, 112, 106);     // 红（特感/僵尸）
                case "人物": return Color.FromArgb(192, 139, 255);     // 紫（幸存者）
                case "地图": return Color.FromArgb(71, 192, 138);      // 绿
                case "药品": return Color.FromArgb(79, 195, 217);      // 青
                case "喷漆": return Color.FromArgb(240, 168, 96);      // 橙
                case "前置底座": return Color.FromArgb(230, 200, 96);  // 黄（不是警告，只是这类最扎眼）
                case "杂项": return Color.FromArgb(150, 158, 169);     // 灰
                default: return Color.FromArgb(139, 149, 162);         // 未归类：辅助灰
            }
        }

        // 主操作：近黑（深色主题下自动反过来变近白），不再用品牌红
        public static Color Primary { get { return pal.Primary; } }
        public static Color PrimaryHover { get { return pal.PrimaryHover; } }
        public static Color PrimaryDown { get { return pal.PrimaryDown; } }
        public static Color PrimaryInk { get { return pal.PrimaryInk; } }
        // 非破坏性的强调：选中条、状态点、开关。「重要但没危险」都用它
        public static Color Mark { get { return pal.Mark; } }

        // 强调：只给错误提示与破坏性操作（一键还原、删除）
        public static Color Accent { get { return pal.Accent; } }
        public static Color AccentHover { get { return pal.AccentHover; } }
        public static Color AccentDown { get { return pal.AccentDown; } }
        public static Color DangerHover { get { return pal.DangerHover; } }
        public static Color DangerDown { get { return pal.DangerDown; } }
        public static Color Warn { get { return pal.Warn; } }
        public static Color Ok { get { return pal.Ok; } }
        // 信息蓝：表示「这里有可叠加的东西」，中性提示，不用红
        public static Color Info { get { return pal.Info; } }

        // 列表行的状态底色：一眼扫过去就能分清「装没装」，不用逐行读字
        public static Color TreeBg { get { return pal.TreeBg; } }
        public static Color TreeSel { get { return pal.TreeSel; } }
        public static Color TreeHover { get { return pal.TreeHover; } }
        public static Color TreeBranch { get { return pal.TreeBranch; } }

        public static Color RowOn { get { return pal.RowOn; } }      // 已装·开
        public static Color RowOff { get { return pal.RowOff; } }    // 已装·关
        public static Color RowGame { get { return pal.RowGame; } }  // 游戏里本来就有

        public static ThemeMode Mode { get { return mode; } }

        /// <summary>
        /// 调色板版本号。自绘控件把自己缓存的颜色记在某个版本上，
        /// 发现版本变了就重算——不然切主题后按钮会拿着旧的白色底继续画。
        /// </summary>
        public static int Version { get { return version; } }

        /// <summary>启动时读配置 + 系统偏好。必须在任何窗口创建之前调用。</summary>
        /// <summary>
        /// 按当前字体实测文字宽度，加左右内边距，再换回设计坐标；结果不小于 minW。
        /// 用在「宽度写死」的胶囊 / 按钮上：用户把系统字号调大后，固定宽会把「另存」压成「另…」
        /// （2026-12-01 用户截图反馈）。返回设计坐标，物理场景请再套 Dpi.S()。
        /// </summary>
        public static int FitW(string text, Font font, int minW, int padX)
        {
            int tw = 0;
            try { if (text != null && text.Length > 0) tw = TextRenderer.MeasureText(text, font).Width; }
            catch { }
            int need = Dpi.Un(tw) + padX;
            return need > minW ? need : minW;
        }

        public static void Init()
        {
            mode = Parse(Core.Cfg == null ? "" : Core.Cfg.Appearance);
            pal = Resolve(mode);
            prevPal = pal;
            Native.SetAppMode(true);
        }

        /// <summary>三条键：graphite / blue / warm。老配置里的 light、system、dark 都落到默认那套，
        /// 不迁移、不报错。</summary>
        public static ThemeMode Parse(string s)
        {
            if (string.Equals(s, "blue", StringComparison.OrdinalIgnoreCase)) return ThemeMode.Blue;
            if (string.Equals(s, "warm", StringComparison.OrdinalIgnoreCase)) return ThemeMode.Warm;
            return ThemeMode.Graphite;
        }

        public static string ModeKey
        {
            get { return mode == ThemeMode.Blue ? "blue" : (mode == ThemeMode.Warm ? "warm" : "graphite"); }
        }

        public static string ModeLabel
        {
            get { return mode == ThemeMode.Blue ? "蓝黑" : (mode == ThemeMode.Warm ? "暖黑" : "石墨"); }
        }

        private static Palette Resolve(ThemeMode m)
        {
            if (m == ThemeMode.Blue) return Palette.Blue;
            if (m == ThemeMode.Warm) return Palette.Warm;
            return Palette.Graphite;
        }

        /// <summary>只切调色板并记下旧的一套（给 Remap 用）。写配置由调用方负责。</summary>
        public static bool SetMode(ThemeMode m)
        {
            ThemeMode old = mode;
            mode = m;
            Palette next = Resolve(m);
            if (ReferenceEquals(next, pal)) return old != m;
            prevPal = pal;
            pal = next;
            version++;
            BuildMap();
            Native.SetAppMode(true);
            try { Core.Log("INFO", "THEME 切到 " + ModeLabel); } catch { }
            return old != m;
        }

        /// <summary>把旧调色板里的每个色对应到新的一套，界面上的字色/底色就能整体迁移。</summary>
        private static void BuildMap()
        {
            Color[] a = new Color[40];
            Color[] b = new Color[40];
            int n = 0;
            Action<Color, Color> add = delegate(Color x, Color y)
            {
                if (x.ToArgb() == y.ToArgb()) return;
                for (int i = 0; i < n; i++) if (a[i].ToArgb() == x.ToArgb()) return;   // 同色只映射一次
                a[n] = x; b[n] = y; n++;
            };
            add(prevPal.Bg, pal.Bg);
            add(prevPal.Surface, pal.Surface);
            add(prevPal.SurfaceAlt, pal.SurfaceAlt);
            add(prevPal.BtnHover, pal.BtnHover);
            add(prevPal.BtnDown, pal.BtnDown);
            add(prevPal.Chip, pal.Chip);
            add(prevPal.ChipHover, pal.ChipHover);
            add(prevPal.ChipDown, pal.ChipDown);
            add(prevPal.Line, pal.Line);
            add(prevPal.LineSoft, pal.LineSoft);
            add(prevPal.Ink, pal.Ink);
            add(prevPal.Ink2, pal.Ink2);
            add(prevPal.Ink3, pal.Ink3);
            add(prevPal.Primary, pal.Primary);
            add(prevPal.PrimaryHover, pal.PrimaryHover);
            add(prevPal.PrimaryDown, pal.PrimaryDown);
            add(prevPal.PrimaryInk, pal.PrimaryInk);
            add(prevPal.Mark, pal.Mark);
            add(prevPal.Accent, pal.Accent);
            add(prevPal.AccentHover, pal.AccentHover);
            add(prevPal.AccentDown, pal.AccentDown);
            add(prevPal.DangerHover, pal.DangerHover);
            add(prevPal.DangerDown, pal.DangerDown);
            add(prevPal.Warn, pal.Warn);
            add(prevPal.Ok, pal.Ok);
            add(prevPal.Info, pal.Info);
            add(prevPal.RowOn, pal.RowOn);
            add(prevPal.RowOff, pal.RowOff);
            add(prevPal.RowGame, pal.RowGame);
            add(prevPal.CardEdge, pal.CardEdge);
            add(prevPal.SegTrack, pal.SegTrack);
            add(prevPal.SegEdge, pal.SegEdge);
            add(prevPal.TrackOff, pal.TrackOff);
            add(prevPal.TrackEdge, pal.TrackEdge);
            add(prevPal.ThumbOn, pal.ThumbOn);
            // 切回浅色时，「白」不能变成别的颜色。
            mapFrom = new Color[n];
            mapTo = new Color[n];
            int k = 0;
            for (int i = 0; i < n; i++)
            {
                mapFrom[k] = a[i];
                mapTo[k] = b[i];
                k++;
            }
            Array.Resize(ref mapFrom, k);
            Array.Resize(ref mapTo, k);
        }

        private static Color Remap(Color c)
        {
            if (c.A != 255) return c;
            int v = c.ToArgb();
            for (int i = 0; i < mapFrom.Length; i++)
                if (mapFrom[i].ToArgb() == v) return mapTo[i];
            return c;
        }

        /// <summary>递归把已有控件的字色/底色迁移到新调色板。自绘控件重画时会自己读 Theme，不用管。</summary>
        public static void ApplyTo(Control root)
        {
            if (root == null || root.IsDisposed) return;
            try
            {
                if (root.BackColor.A == 255) root.BackColor = Remap(root.BackColor);
                if (root.ForeColor.A == 255) root.ForeColor = Remap(root.ForeColor);
                CatTree t = root as CatTree;
                if (t != null) t.OnThemeChanged();
                ListView lv = root as ListView;
                if (lv != null) RemapRows(lv);
                root.Invalidate(true);
                for (int i = 0; i < root.Controls.Count; i++) ApplyTo(root.Controls[i]);
            }
            catch { }
        }

        /// <summary>
        /// 列表行的底色/字色是建行时算好塞进 ListViewItem 的，不是控件的属性，
        /// ApplyTo 走不到；切主题后这些行会留着旧配色（深色下出现浅绿底）。
        /// </summary>
        private static void RemapRows(ListView lv)
        {
            for (int i = 0; i < lv.Items.Count; i++)
            {
                ListViewItem it = lv.Items[i];
                if (it.BackColor.A == 255) it.BackColor = Remap(it.BackColor);
                if (it.ForeColor.A == 255) it.ForeColor = Remap(it.ForeColor);
                for (int s = 0; s < it.SubItems.Count; s++)
                {
                    ListViewItem.ListViewSubItem sub = it.SubItems[s];
                    if (sub.BackColor.A == 255) sub.BackColor = Remap(sub.BackColor);
                    if (sub.ForeColor.A == 255) sub.ForeColor = Remap(sub.ForeColor);
                }
            }
        }

        /// <summary>把当前主题套到所有已打开的窗口上（设置页里切换外观时用）。</summary>
        public static void ApplyToOpenForms()
        {
            FormCollection fs = Application.OpenForms;
            for (int i = 0; i < fs.Count; i++) ApplyTo(fs[i]);
            Native.SetAppMode(true);      // 进程级深浅先定下来，下面的主题句柄才跟着走
            for (int i = 0; i < fs.Count; i++) { ApplyChrome(fs[i]); DeepNative(fs[i]); }
            // 主题句柄刚换过，原生控件不会自己知道要重刷，整窗强推一次
            for (int i = 0; i < fs.Count; i++)
            {
                Form f = fs[i];
                if (f == null || f.IsDisposed || !f.IsHandleCreated) continue;
                f.Invalidate(true);
                f.Update();
            }
        }

        /// <summary>
        /// 让窗体按「设计值 × DPI 比例」缩放子控件。
        /// 用 Dpi 模式而不是 Font 模式：这个程序的坐标全是 96dpi 下量出来的像素，
        /// 基线和比例都应当是纯几何的（实际 DPI / 96）；Font 模式按字体度量算因子，
        /// 算出来往往不是 1.25 / 1.5 这种整比例，坐标会整体偏几个像素。
        /// 字体本身是按 point 声明的，系统会自己按 DPI 放大，和这里缩放后的控件大小正好配套。
        /// </summary>
        public static void UseDpi(Form f)
        {
            if (f == null) return;
            f.AutoScaleDimensions = new SizeF(96F, 96F);
            f.AutoScaleMode = AutoScaleMode.Dpi;
        }

        /// <summary>
        /// 把独立窗口换成主窗口那套自绘窗框：去掉系统标题栏，右上角一个关闭键，
        /// 窗口顶部 44px 可拖动，Shown 时补 DWM 投影（无边框窗口默认没有阴影）。
        /// 只用于固定尺寸的对话框；可缩放窗口还要自己处理四条边，别直接套。
        /// </summary>
        public static CaptionButton BorderlessChrome(Form f)
        {
            if (f == null) return null;
            f.FormBorderStyle = FormBorderStyle.None;
            CaptionButton close = new CaptionButton();
            close.Button = CaptionButton.Kind.Close;
            close.SetBounds(f.ClientSize.Width - 44, 0, 44, 30);
            close.Click += delegate { f.Close(); };
            f.Controls.Add(close);
            f.Resize += delegate { close.Left = f.ClientSize.Width - 44; };   // 可缩放窗口跟着右边缘走
            f.MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && e.Y < Dpi.S(44)) Native.DragMove(f.Handle);
            };
            f.Shown += delegate
            {
                close.BringToFront();
                Native.AddShadow(f.Handle);
            };
            return close;         // 交给调用方：需要时把它改画成「← 返回」（下载页就是）
        }

        /// <summary>同上，但窗口自带一条 34px 标题条（标题文字 + 底部 1px 线）。内容要自己整体下移 34px。</summary>
        public static CaptionButton BorderlessChrome(Form f, bool withTitle, bool withMax = false)
        {
            CaptionButton close = BorderlessChrome(f);
            if (withMax)
            {
                CaptionButton max = new CaptionButton();
                max.Button = CaptionButton.Kind.Max;
                max.SetBounds(f.ClientSize.Width - 88, 0, 44, 30);
                max.Click += delegate
                {
                    f.WindowState = f.WindowState == FormWindowState.Maximized
                        ? FormWindowState.Normal : FormWindowState.Maximized;
                };
                f.Controls.Add(max);
                max.BringToFront();
                f.Resize += delegate { max.Left = f.ClientSize.Width - 88; };
            }
            if (!withTitle) return close;
            Label t = new Label();
            t.Text = f.Text;
            t.Font = Theme.UI;
            t.ForeColor = Theme.Ink;
            t.BackColor = Color.Transparent;
            t.TextAlign = ContentAlignment.MiddleLeft;
            t.SetBounds(Dpi.S(16), 0, Math.Max(120, f.ClientSize.Width - Dpi.S(200)), Dpi.S(33));
            t.MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) Native.DragMove(f.Handle);
            };
            f.Controls.Add(t);
            Panel line = new Panel();
            line.BackColor = Theme.Line;
            line.SetBounds(0, Dpi.S(33), f.ClientSize.Width, 1);
            f.Controls.Add(line);
            f.Resize += delegate
            {
                t.Width = Math.Max(120, f.ClientSize.Width - Dpi.S(200));
                line.Width = f.ClientSize.Width;
            };
            return close;
        }

        /// <summary>
        /// 独立窗口的任务栏图标：红底圆角方块 + 白色符号，跟主界面徽标一路。
        /// 32×32 画，Windows 缩到 16 也认得出；不新增 .ico 文件，改符号只改这里。
        /// </summary>
        public static Icon WindowIcon(string kind)
        {
            using (Bitmap b = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    using (GraphicsPath p = Round(new Rectangle(1, 1, 30, 30), 8))
                    using (SolidBrush bg = new SolidBrush(Primary)) g.FillPath(bg, p);
                    using (Pen pen = new Pen(Color.White, 2.6f))
                    {
                        pen.StartCap = LineCap.Round;
                        pen.EndCap = LineCap.Round;
                        if (kind == "down")
                        {
                            g.DrawLine(pen, 16, 8, 16, 20);       // 向下箭头
                            g.DrawLine(pen, 10, 14, 16, 21);
                            g.DrawLine(pen, 22, 14, 16, 21);
                            g.DrawLine(pen, 9, 25, 23, 25);       // 托盘
                        }
                        else if (kind == "grid")
                        {
                            using (Pen gp = new Pen(Color.White, 2.0f))   // 四宫格：方案总览
                            {
                                gp.LineJoin = LineJoin.Round;
                                g.DrawRectangle(gp, 8, 8, 6.6f, 6.6f);
                                g.DrawRectangle(gp, 17.4f, 8, 6.6f, 6.6f);
                                g.DrawRectangle(gp, 8, 17.4f, 6.6f, 6.6f);
                                g.DrawRectangle(gp, 17.4f, 17.4f, 6.6f, 6.6f);
                            }
                        }
                        else
                        {
                            g.DrawEllipse(pen, 8, 8, 12, 12);     // 放大镜
                            g.DrawLine(pen, 19, 19, 24, 24);
                        }
                    }
                }
                IntPtr h = b.GetHicon();
                try
                {
                    using (Icon tmp = Icon.FromHandle(h)) return (Icon)tmp.Clone();
                }
                finally { DestroyIcon(h); }
            }
        }

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr h);

        /// <summary>无边框窗口的四边拉伸：在 WndProc 里调，返回 true 表示已处理。</summary>
        public static bool ResizeHit(Form f, ref Message m)
        {
            if (m.Msg != 0x0084 || f.WindowState != FormWindowState.Normal) return false;
            int sx = unchecked((short)(long)m.LParam);
            int sy = unchecked((short)((long)m.LParam >> 16));
            Point p = f.PointToClient(new Point(sx, sy));
            int b = Dpi.S(6);
            bool l = p.X <= b, r = p.X >= f.ClientSize.Width - b;
            bool t = p.Y <= b, bo = p.Y >= f.ClientSize.Height - b;
            int hit = 0;
            if (t && l) hit = 13; else if (t && r) hit = 14;
            else if (bo && l) hit = 16; else if (bo && r) hit = 17;
            else if (l) hit = 10; else if (r) hit = 11;
            else if (t) hit = 12; else if (bo) hit = 15;
            if (hit == 0) return false;
            m.Result = (IntPtr)hit;
            return true;
        }

        /// <summary>标题栏跟主题走 + Win11 圆角。Win10 上这两个属性会静默失败，不影响功能。</summary>
        public static void ApplyChrome(Form f)
        {
            if (f == null || f.IsDisposed || !f.IsHandleCreated) return;
            Native.DarkTitleBar(f.Handle, true);
            Native.RoundCorners(f.Handle);
        }

        /// <summary>
        /// 新建窗口统一装扮：字体、底色、标题栏、原生控件皮肤，一次挂好。
        /// 以前每个窗口各写一半 —— 有的只设了 BackColor，标题栏还是系统白；
        /// 有的整窗忘了上色，深色界面里弹出一张白纸。构造函数最后调这一句就不会漏。
        /// </summary>
        public static void DressForm(Form f)
        {
            if (f == null) return;
            if (f.Font == null || f.Font.Name != UI.Name) f.Font = UI;
            // 只兜系统默认底色：调用方自己指定过的颜色不动（比如卡片区用 Surface）
            if (f.BackColor == SystemColors.Control) f.BackColor = Bg;
            if (f.ForeColor == SystemColors.ControlText) f.ForeColor = Ink;
            f.HandleCreated += delegate { ApplyChrome(f); };
            f.Load += delegate { ApplyTo(f); ApplyChrome(f); };
            f.Shown += delegate
            {
                ApplyTo(f);
                ApplyChrome(f);
                DeepNative(f);
                // 表头 / 滚动条这些子窗口是 Show 之后才陆续建出来的，Shown 这一刻可能还没有句柄；
                // 再排一次到消息队列尾部补一遍，列表头的深色才不会漏（实测 AddonSwitch 的列头就是漏在这里）。
                try
                {
                    f.BeginInvoke((MethodInvoker)delegate
                    {
                        if (f.IsDisposed) return;
                        ApplyChrome(f);
                        DeepNative(f);
                    });
                }
                catch { }
            };
        }

        /// <summary>
        /// 列表统一外观：自绘每一行。原生 ListBox 的选中色是系统蓝，跟这套配色打架；
        /// 自绘之后选中 = 树里那套 TreeSel，未选中 = Surface，和方案树看起来是一家。
        /// </summary>
        public static void StyleList(ListBox lb)
        {
            if (lb == null) return;
            lb.DrawMode = DrawMode.OwnerDrawFixed;
            lb.ItemHeight = 22;
            lb.BorderStyle = BorderStyle.None;      // 原生边框改不掉颜色，边框交给 Frame()
            lb.BackColor = Surface;
            lb.ForeColor = Ink;
            lb.IntegralHeight = false;
            lb.DrawItem += ListRowPaint;
        }

        private static void ListRowPaint(object sender, DrawItemEventArgs e)
        {
            ListBox lb = sender as ListBox;
            if (lb == null || e.Index < 0) return;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (SolidBrush bg = new SolidBrush(sel ? TreeSel : Surface))
                e.Graphics.FillRectangle(bg, e.Bounds);
            string txt = lb.Items[e.Index] == null ? "" : lb.Items[e.Index].ToString();
            Rectangle r = e.Bounds;
            r.X += 8;
            r.Width = Math.Max(0, r.Width - 12);
            TextRenderer.DrawText(e.Graphics, txt, lb.Font, r, Ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        /// <summary>
        /// 详情列表（非 CheckBoxes 的 ListView）改成自绘行。
        /// 原生选中高亮在深色下会画成一块白（或系统亮蓝），跟这套配色完全对不上；
        /// 自绘之后选中 = TreeSel，行色仍按调用方给 item/subitem 设的 ForeColor/BackColor 走，
        /// 所以「失败=红、已下载=灰」这些语义色不会丢。
        /// </summary>
        /// <summary>按 α 打折一个颜色（骨架整块淡入用）：255 原样，0 全透明。</summary>
        internal static Color Aa(Color c, int alpha)
        {
            if (alpha >= 255) return c;
            if (alpha <= 0) return Color.FromArgb(0, c.R, c.G, c.B);
            return Color.FromArgb(c.A * alpha / 255, c.R, c.G, c.B);
        }

        /// <summary>
        /// 骨架卡（画廊与推荐区共用一份，避免两边长得不一样）：
        /// 圆角底 + 封面灰块 + 两条标题灰条 + 一道按相位移动的扫光。
        /// </summary>
        internal static void PaintCardSkeleton(Graphics g, Rectangle r, int idx, int imgH, int animMs, int alpha)
        {
            using (System.Drawing.Drawing2D.GraphicsPath p = Round(r, Dpi.S(10)))
            {
                using (SolidBrush b = new SolidBrush(Aa(Surface, alpha))) g.FillPath(b, p);
                using (Pen pen = new Pen(Aa(CardEdge, alpha))) g.DrawPath(pen, p);
            }
            Rectangle ir = new Rectangle(r.X + 1, r.Y + 1, r.Width - 2, Math.Min(imgH, r.Height - 2));
            using (SolidBrush b = new SolidBrush(Aa(SkeletonFill, alpha))) g.FillRectangle(b, ir);
            int tx = r.X + Dpi.S(10), w = r.Width - Dpi.S(20);
            int[] pct = new int[] { 64 + (idx * 13) % 24, 38 + (idx * 17) % 26 };
            using (SolidBrush b = new SolidBrush(Aa(SkeletonBar, alpha)))
            {
                int y = ir.Bottom + Dpi.S(5);
                g.FillRectangle(b, tx, y, Math.Max(Dpi.S(20), w * pct[0] / 100), Dpi.S(8));
                g.FillRectangle(b, tx, y + Dpi.S(13), Math.Max(Dpi.S(18), w * pct[1] / 100), Dpi.S(8));
            }
            if (animMs < 0) return;                 // 不扫的时候直接不画渐变
            using (System.Drawing.Drawing2D.GraphicsPath p = Round(r, Dpi.S(10)))
            {
                Region old = g.Clip;
                g.SetClip(p);
                int bw = Math.Max(Dpi.S(40), r.Width / 3);
                // 2026-12-04（用户定）：参数是「骨架已经挂了多久（毫秒）」。每张卡自己 1.6 秒扫一遍、
                // 扫完立刻从头再来（内容没出来就一直扫，不断档）；相邻卡只是起步时间顺延 90ms，
                // 不做相位取模 —— 那样序号大的卡会「从半路冒出」，看着像闪一下。
                int t0 = animMs - idx * 90;
                if (t0 < 0) return;                       // 还没轮到这张，先不画光
                int phPm = (int)((long)(t0 % 1600) * 1000 / 1600);
                int sx = r.X + (int)((long)phPm * (r.Width + bw) / 1000) - bw;
                Rectangle band = new Rectangle(sx, r.Y - Dpi.S(8), bw, r.Height + Dpi.S(16));
                using (System.Drawing.Drawing2D.LinearGradientBrush lg = new System.Drawing.Drawing2D.LinearGradientBrush(
                           band, Color.Transparent, Color.Transparent, System.Drawing.Drawing2D.LinearGradientMode.Horizontal))
                {
                    System.Drawing.Drawing2D.ColorBlend cb = new System.Drawing.Drawing2D.ColorBlend(3);
                    cb.Colors = new Color[] { Color.FromArgb(0, 120, 136, 152), Color.FromArgb(44 * alpha / 255, 120, 136, 152), Color.FromArgb(0, 120, 136, 152) };
                    cb.Positions = new float[] { 0f, 0.5f, 1f };
                    lg.InterpolationColors = cb;
                    g.FillRectangle(lg, band);
                }
                g.Clip = old;
            }
        }

        public static void StyleListRows(ListView lv)
        {
            if (lv == null || lv.CheckBoxes) return;      // 带勾选框的不能自绘，否则勾没了
            lv.OwnerDraw = true;
            lv.DrawColumnHeader += delegate(object s, DrawListViewColumnHeaderEventArgs e)
            {
                using (SolidBrush b = new SolidBrush(SurfaceAlt)) e.Graphics.FillRectangle(b, e.Bounds);
                using (Pen p = new Pen(LineSoft))
                    e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                Rectangle r = e.Bounds;
                r.X += 10;
                r.Width = Math.Max(0, r.Width - 14);
                TextRenderer.DrawText(e.Graphics, e.Header == null ? "" : e.Header.Text, UISmall, r, Ink3,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
            lv.DrawItem += delegate(object s, DrawListViewItemEventArgs e)
            {
                // 行背景统一在 DrawSubItem 里铺（见下），这里不画，避免覆盖子项文字
            };
            lv.DrawSubItem += delegate(object s, DrawListViewSubItemEventArgs e)
            {
                bool sel = e.Item.Selected;
                Color bg = sel ? TreeSel
                    : (e.Item.BackColor.A == 255 && e.Item.BackColor != SystemColors.Window ? e.Item.BackColor : Surface);
                using (SolidBrush b = new SolidBrush(bg)) e.Graphics.FillRectangle(b, e.Bounds);

                Color fg;
                if (e.SubItem != null && e.SubItem.ForeColor.A == 255) fg = e.SubItem.ForeColor;
                else if (e.Item.ForeColor.A == 255 && e.Item.ForeColor != SystemColors.WindowText) fg = e.Item.ForeColor;
                else fg = Ink;

                Rectangle r = e.Bounds;
                r.X += 10;
                r.Width = Math.Max(0, r.Width - 14);
                // 有缩略图的列表（下载管理）：第 0 列先把封面铺在左边，文字往右让位
                if (e.ColumnIndex == 0 && e.Item != null && e.Item.ImageIndex >= 0 && lv.SmallImageList != null)
                {
                    try
                    {
                        Image im = lv.SmallImageList.Images[e.Item.ImageIndex];
                        if (im != null)
                        {
                            int iw = lv.SmallImageList.ImageSize.Width;
                            int ih = lv.SmallImageList.ImageSize.Height;
                            Rectangle ir = new Rectangle(e.Bounds.Left + 8, e.Bounds.Top + Math.Max(0, (e.Bounds.Height - ih) / 2), iw, ih);
                            e.Graphics.DrawImage(im, ir);
                            r.X = ir.Right + 8;
                            r.Width = Math.Max(0, e.Bounds.Right - r.X - 4);
                        }
                    }
                    catch { }
                }
                // 分组行通常是粗体（DupForm 的「187.9 MB x2」那种），按 item 自己的字体走
                Font f = (e.Item.Font != null && e.Item.Font.Bold) ? UIBold : UISmall;
                TextRenderer.DrawText(e.Graphics, e.SubItem == null ? "" : e.SubItem.Text, f, r, fg,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            };
        }

        /// <summary>给去掉原生边框的控件套一圈 1px 主题线（ListBox 用）。返回的 Panel 自己设 Bounds。</summary>
        public static Panel Frame(Control inner)
        {
            Panel p = new Panel();
            p.BackColor = Line;
            p.Padding = new Padding(1);
            inner.Dock = DockStyle.Fill;
            p.Controls.Add(inner);
            return p;
        }

        /// <summary>原生控件（输入框、列表、进度条）的深色皮肤：滚动条、表头、下拉箭头。</summary>
        public static void DeepNative(Control root)
        {
            if (root == null || root.IsDisposed) return;
            if (root is ComboBox) AttachComboArrow((ComboBox)root);
            if (root.IsHandleCreated && root is ComboBox)
            {
                Native.DarkCombo(root.Handle, true);
                Native.RepaintFrame(root.Handle);
            }
            else if (root.IsHandleCreated && root is ListView)
            {
                // 列表底色默认是系统白：只挂深色主题句柄是不够的，客户区照样一片白。
                ListView lvv = (ListView)root;
                if (lvv.BackColor == SystemColors.Window) lvv.BackColor = Surface;
                if (lvv.ForeColor == SystemColors.WindowText) lvv.ForeColor = Ink;
                Native.DarkList(root.Handle, true);      // 不用 Explorer：它会给列画竖线
            }
            else if (root.IsHandleCreated
                && (root is TextBox || root is RichTextBox
                    || root is TreeView || root is ProgressBar || root is NumericUpDown))
            {
                Native.DarkControl(root.Handle, true);
                if (root is TextBox)
                {
                    if (!NoEdgeSet.Contains(root)) SetEdge(root, InputEdgeIdle);   // 换主题后边线跟着换色
                    Native.DarkScroll(root.Handle, true);   // 多行正文框的竖滚动条
                }
                if (root is RichTextBox)
                {
                    // 详情正文那个框：底白 + 亮滚动条，在深色页面上像贴了张纸
                    if (root.BackColor == SystemColors.Window) root.BackColor = Surface;
                    if (root.ForeColor == SystemColors.WindowText) root.ForeColor = Ink;
                    Native.DarkScroll(root.Handle, true);
                }
            }
            else if (root.IsHandleCreated && root is ListBox)
            {
                // ListBox 自己不带主题：不给底色就永远是系统白，深色窗口里像贴了张纸。
                if (root.BackColor.A == 255) root.BackColor = Surface;
                if (root.ForeColor.A == 255) root.ForeColor = Ink;
                Native.DarkControl(root.Handle, true);
                Native.DarkScroll(root.Handle, true);         // 竖滚动条
            }
            // 滚动面板的滚动条是系统画的，要单独打招呼；列表的表头同理
            if (root.IsHandleCreated && root is ScrollableControl && !(root is TextBox))
            {
                Native.DarkControl(root.Handle, true);
                // 面板的滚动条属于「非客户区」，由 DWM 画，光换主题不管用，还得打上深色暗标记
                Native.DarkTitleBar(root.Handle, true);
            }
            if (root.IsHandleCreated && root is ListView)
            {
                Native.DarkHeader(root.Handle, true);
                // 2026-12-02 审计：只有表头换了皮，竖滚动条还是系统白 —— 1120 宽下候选列表一溢出，
                // 右边就挂一条亮白长条，还压住「开/关」药丸。
                Native.DarkScroll(root.Handle, true);
            }
            for (int i = 0; i < root.Controls.Count; i++) DeepNative(root.Controls[i]);
        }

        // 字体：一个族 + 固定角色刻度，不换身份
        public static readonly Font UI = new Font("Microsoft YaHei UI", 10.125F, FontStyle.Regular, GraphicsUnit.Point);
        public static readonly Font UIBold = new Font("Microsoft YaHei UI", 10.125F, FontStyle.Bold, GraphicsUnit.Point);
        public static readonly Font UISmall = new Font("Microsoft YaHei UI", 8.625F, FontStyle.Regular, GraphicsUnit.Point);
        public static readonly Font Mono = new Font("Consolas", 9.75F, FontStyle.Regular, GraphicsUnit.Point);

        // 栅格：16 外边距 / 12 栏间距 / 8 行内步长。
        // 全窗只认这几个数，不再各处现算 18/22/26 这类一次性间距。
        public const int M = 16;
        public const int G = 12;
        public const int S = 8;
        public const int H = 32;   // 普通控件高（桌面端最小可点目标，也是列表行高）
        public const int HP = 32;  // 主操作高
        public const int R = 6;    // 控件圆角
        public const int RowH = 30;      // 列表行高：与控件高同一档
        public const int ExtraW = 340;   // 方案树右半「可叠加的扩展」栏定宽
        public const int SideMin = 900;  // 右半够这个宽才并排，否则退回上下堆叠

        // 参照 iOS 26（Liquid Glass）的「分组列表」：卡片圆角 + 组标题在卡片外 + 内缩分隔线。
        // 触控端的 44pt 点击目标在桌面上按 26–32px 收敛；留白仍按 8 的倍数走。
        // 2026-12-02 UI 审计：卡片圆角原先只有设置页走这个 0，下载页写 8、画廊写 10、
        // 总览写 7/8/9 —— 五处各画各的。现在统一到一档 8，所有「内容卡」只认它。
        public const int CardR = 8;     // 卡片圆角
        public const int CardPad = 16;   // 卡片内边距
        public static Color CardEdge { get { return pal.CardEdge; } }

        /// <summary>卡片顶部的 1px 高光：深色下让卡片"有厚度"，浅色下几乎看不见（白卡不需要高光）。</summary>
        public static Color SurfaceHi
        {
            get { return Color.FromArgb(16, 255, 255, 255); }
        }

        /// <summary>卡片投影：浅色下才用（深色的层级靠亮度差，投影会被背景吃掉，反而显脏）。</summary>
        public static Color CardShadow
        {
            get { return Color.FromArgb(0, 0, 0, 0); }
        }

        /// <summary>顶栏底色：比画布略深/略亮一档，让"标题栏"和内容区分开，不再靠一条线硬切。</summary>
        public static Color TopBar
        {
            get { return Color.FromArgb(21, 24, 28); }
        }

        /// <summary>底栏（开始安装那一排）底色，和顶栏成对。</summary>
        public static Color BottomBar
        {
            get { return Color.FromArgb(19, 22, 26); }
        }
        public static Color SegTrack { get { return pal.SegTrack; } }   // 分段控件底
        public static Color SegEdge { get { return pal.SegEdge; } }
        public static Color TrackOff { get { return pal.TrackOff; } }   // 开关·关
        public static Color TrackEdge { get { return pal.TrackEdge; } } // 开关边线：轨道和卡片太接近时靠它交代边界
        public static Color ThumbOn { get { return pal.ThumbOn; } }     // 开关圆点
        public static readonly Font H1 = new Font("Microsoft YaHei UI", 12.75F, FontStyle.Bold, GraphicsUnit.Point);
        public static readonly Font H2 = new Font("Microsoft YaHei UI", 11.25F, FontStyle.Bold, GraphicsUnit.Point);   // 加载/空态标题
        public static readonly Font RowTitle = new Font("Microsoft YaHei UI", 10.125F, FontStyle.Regular, GraphicsUnit.Point);

        /// <summary>
        /// 卡片进场淡入的时长（毫秒）。动效配方的标准：进场 0.4~0.6 秒、ease-out，同组元素同曲线。
        /// 2026-12-04 统一到这里：以前两个卡片墙各写 220ms，比配方快一倍，看着发紧。
        /// </summary>
        public const int CardEnterMs = 460;

        /// <summary>只在颜色变化上做很短的过渡；系统开启高对比度或用户选择减少动效时直接切到终态。</summary>
        public static bool MotionEnabled
        {
            get
            {
                try { return !Core.Cfg.ReduceMotion && SystemInformation.UIEffectsEnabled && !SystemInformation.HighContrast; }
                catch { return false; }
            }
        }

        public static GraphicsPath Round(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            if (radius <= 0) { p.AddRectangle(r); return p; }
            int d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>两色按 t(0..1) 线性混合，用于动画中间帧。</summary>
        public static Color Mix(Color a, Color b, float t)
        {
            if (t <= 0f) return a;
            if (t >= 1f) return b;
            return Color.FromArgb(
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        /// <summary>「已启用」的两种底：开态的药丸、开关全用这一对，不再各处写死深绿
        /// （原来候选行写 46,92,66 / 72,150,104，切到蓝黑、暖黑时留在石墨的色阶上）。</summary>
        public static Color OkFill { get { return Mix(SurfaceAlt, Ok, 0.26f); } }
        public static Color OkEdge { get { return Mix(SurfaceAlt, Ok, 0.60f); } }

        /// <summary>
        /// 输入框获得焦点时的边线。比结构线亮一档就够了 —— 深色下用纯白 / Ink2 画边框，
        /// 那条 1px 线会亮得像刻痕，四周一圈看着很脏。
        /// </summary>
        public static Color InputEdge
        {
            get { return Lift(pal.Line, 60); }
        }

        /// <summary>输入框常态边线：深色下是结构线，浅色下要比结构线深一点，不然白底上等于没有边。</summary>
        public static Color InputEdgeIdle
        {
            get { return Color.FromArgb(51, 56, 64); }
        }

        /// <summary>
        /// 输入框的边线交给父容器补。文本框自带的 BorderStyle.FixedSingle 是 WS_BORDER，
        /// 由系统按浅色画 —— 深色下就是一条白线，换主题句柄、在窗口 DC 上盖都留不住。
        /// 所以边框干脆不要：父容器 Paint 时沿控件外沿描一圈 1px 的主题线
        /// （父先画、子后画，线在控件外侧，不会被盖住）。
        /// </summary>
        sealed class EdgeHook : NativeWindow
        {
            public Color Edge = Line;
            public Control Owner;
            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (m.Msg == 0x000F)        // WM_PAINT：控件自己画完，再补一道边
                {
                    // 2026-12-02：有的输入框自带自绘外框（搜索框就是），这里再补一道方边就成双线了
                    if (Owner != null && NoEdgeSet.Contains(Owner)) return;
                    try { Native.ComboFrame(Handle, Edge); } catch { }
                }
            }
        }

        // 明确声明「外框我自己画」的控件：不再给它补方边
        static readonly HashSet<Control> NoEdgeSet = new HashSet<Control>();

        /// <summary>外框由调用方自己绘制的输入框，登记后不再由主题补方边（否则一道圆角 + 一道方角重叠）。</summary>
        public static void NoEdge(Control c)
        {
            if (c != null) NoEdgeSet.Add(c);
        }

        static readonly ConditionalWeakTable<Control, EdgeHook> edgeHooks =
            new ConditionalWeakTable<Control, EdgeHook>();

        static void AttachEdge(Control c)
        {
            try
            {
                if (c == null || !c.IsHandleCreated) return;
                EdgeHook h;
                if (edgeHooks.TryGetValue(c, out h)) return;
                h = new EdgeHook();
                h.Edge = InputEdgeIdle;
                h.Owner = c;
                h.AssignHandle(c.Handle);
                edgeHooks.Add(c, h);
                c.Invalidate();
            }
            catch { }
        }

        static void SetEdge(Control c, Color color)
        {
            try
            {
                if (c == null) return;
                EdgeHook h;
                if (!edgeHooks.TryGetValue(c, out h)) { AttachEdge(c); if (!edgeHooks.TryGetValue(c, out h)) return; }
                h.Edge = color;
                c.Invalidate();
            }
            catch { }
        }

        /// <summary>输入类控件统一外观：底色比卡片亮一档（USB 版那套），一条细线、内边距靠系统。</summary>
        public static void Dress(Control c)
        {
            c.Font = UI;
            if (c is TextBox)
            {
                TextBox t = (TextBox)c;
                t.BorderStyle = BorderStyle.None;      // 原生边框是白线，改不掉；见 EdgeHook
                t.BackColor = SurfaceAlt;              // 2026-12-04：原来跟卡片同色（Surface），凹进去看着像不能打字
                t.ForeColor = Ink;
                t.HandleCreated += delegate { AttachEdge(t); };
                t.GotFocus += delegate { SetEdge(t, InputEdge); };
                t.LostFocus += delegate { SetEdge(t, InputEdgeIdle); };
            }
            else if (c is ComboBox)
            {
                ComboBox cb = (ComboBox)c;
                cb.FlatStyle = FlatStyle.Flat;
                cb.BackColor = SurfaceAlt;
                cb.ForeColor = Ink;
                // 原生下拉箭头永远按浅色画（WinForms 自己画的，不受深色影响），
                // 所以打开自绘列表，再用一个小控件盖住那块白方块，画成当前主题的箭头。
                cb.DrawMode = DrawMode.OwnerDrawFixed;
                cb.ItemHeight = 20;
                cb.DrawItem += ComboItemPaint;
                // 等窗口句柄真的建好、并且已经从 Controls.Add 里出来之后再盖，
                // 否则在 Add 过程里往同一个集合里塞控件会把 z 序搞乱（箭头会被压到下面）
                cb.HandleCreated += delegate
                {
                    try { cb.BeginInvoke((MethodInvoker)delegate { AttachComboArrow(cb); }); }
                    catch { }
                };
            }
            else if (c is CheckBox || c is RadioButton)
            {
                c.BackColor = Color.Transparent;
                c.ForeColor = Ink;
            }
            else if (c is Label)
            {
                c.BackColor = Color.Transparent;
                c.ForeColor = Ink2;
            }
        }

        private static readonly ConditionalWeakTable<ComboBox, ComboPainter> comboPainters =
            new ConditionalWeakTable<ComboBox, ComboPainter>();

        private static void ComboItemPaint(object sender, DrawItemEventArgs e)
        {
            ComboBox cb = (ComboBox)sender;
            Graphics g = e.Graphics;
            bool hot = (e.State & DrawItemState.Selected) != 0;
            using (SolidBrush b = new SolidBrush(hot ? Theme.BtnHover : Theme.Surface))
                g.FillRectangle(b, e.Bounds);
            if (e.Index < 0 || e.Index >= cb.Items.Count) return;
            string text = cb.GetItemText(cb.Items[e.Index]);
            TextRenderer.DrawText(g, text, cb.Font, e.Bounds, Theme.Ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding
                | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        /// <summary>
        /// 下拉框右侧那枚按钮是 WinForms 自己画的浅色小块，不受窗口主题影响，
        /// 子控件也盖不住它。所以挂一个 NativeWindow 在它的消息处理之后补画一遍：
        /// 同一块区域按当前主题重画底色和箭头，等于把它覆盖掉，又不用改动控件类型。
        /// </summary>
        private sealed class ComboPainter : NativeWindow
        {
            private static readonly int W = SystemInformation.VerticalScrollBarWidth;
            private readonly ComboBox cb;

            public ComboPainter(ComboBox c)
            {
                cb = c;
                if (c.IsHandleCreated) AssignHandle(c.Handle);
                c.HandleCreated += delegate { AssignHandle(c.Handle); };
            }

            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (m.Msg == 0x000F)                                  // WM_PAINT
                {
                    // WM_PAINT 的 DC 被更新区裁掉，画不到四条边；边框得单独用窗口 DC 补
                    PaintButton(IntPtr.Zero);
                    Native.ComboFrame(cb.Handle, cb.Focused ? Theme.InputEdge : Theme.Line);
                }
                else if (m.Msg == 0x0085)                             // WM_NCPAINT
                {
                    Native.ComboFrame(cb.Handle, cb.Focused ? Theme.InputEdge : Theme.Line);
                    PaintButton(IntPtr.Zero);
                }
                else if (m.Msg == 0x0318 || m.Msg == 0x0317)           // 截图/打印时走的通道
                    PaintButton(m.WParam);
            }

            private void PaintButton(IntPtr hdc)
            {
                if (cb == null || cb.IsDisposed || !cb.IsHandleCreated) return;
                if (cb.DropDownStyle == ComboBoxStyle.Simple) return;
                try
                {
                    int h = cb.ClientSize.Height, w = cb.ClientSize.Width;
                    if (h <= 0 || w <= W + 4) return;
                    Rectangle r = new Rectangle(w - W, 0, W, h);
                    using (Graphics g = hdc == IntPtr.Zero ? Graphics.FromHwnd(cb.Handle) : Graphics.FromHdc(hdc))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        using (SolidBrush b = new SolidBrush(cb.Enabled ? Theme.Surface : Theme.SurfaceAlt))
                            g.FillRectangle(b, r);
                        using (Pen sep = new Pen(Theme.Line))
                            g.DrawLine(sep, r.Left, 3, r.Left, h - 4);

                        int cx = r.Left + W / 2, cy = h / 2;
                        using (Pen p = new Pen(cb.Enabled ? Theme.Ink2 : Theme.Ink3, 1.4f))
                        {
                            p.StartCap = LineCap.Round;
                            p.EndCap = LineCap.Round;
                            g.DrawLines(p, new Point[] {
                                new Point(cx - 4, cy - 1), new Point(cx, cy + 3), new Point(cx + 4, cy - 1) });
                        }

                        // 最外那一圈是 ComboBox 自己在客户区里按浅色画的，深色下是一条白框，
                        // 换主题/换 SetWindowTheme 都不管用，只能最后盖一圈主题线色。
                        g.SmoothingMode = SmoothingMode.None;
                        using (Pen edge = new Pen(cb.Focused ? Theme.Ink2 : Theme.Line))
                            g.DrawRectangle(edge, 0, 0, w - 1, h - 1);
                    }
                }
                catch { }
            }
        }

        /// <summary>给下拉框补一枚主题色的箭头按钮（同一控件只挂一次）。</summary>
        private static void AttachComboArrow(ComboBox cb)
        {
            if (cb == null || cb.IsDisposed || !cb.IsHandleCreated) return;
            ComboPainter p;
            if (comboPainters.TryGetValue(cb, out p)) return;
            comboPainters.Add(cb, new ComboPainter(cb));
            cb.Invalidate();

        }
    }

    /// <summary>
    /// 平面按钮。三种角色：Primary（实心近黑，每屏只给一个）/ Danger（红字描边，破坏性操作，如一键还原）/ 其余（白底细线）。
    /// 状态齐全：normal / hover / down / disabled / focus。
    /// </summary>
    internal class FlatButton : Button
    {
        private bool primary, danger, alert;
        public bool Primary
        {
            get { return primary; }
            set
            {
                if (primary == value) return;
                primary = value;
                SetFace(TargetFace());
                Invalidate();
            }
        }
        public bool Danger
        {
            get { return danger; }
            set
            {
                if (danger == value) return;
                danger = value;
                SetFace(TargetFace());
                Invalidate();
            }
        }
        /// <summary>
        /// 红色实心「有事找你」态：Plain 图标按钮也能整颗变红（Danger 只改字色和描边，Plain 下等于没变）。
        /// 现在只有「有新版」的设置按钮用它。
        /// </summary>
        public bool Alert
        {
            get { return alert; }
            set
            {
                if (alert == value) return;
                alert = value;
                SetFace(TargetFace());
                Invalidate();
            }
        }

        private bool hover, down;
        private bool plain;
        /// <summary>无边框文字按钮：iOS 里的 plain 样式，靠 hover 底色提示可点，不用描边。</summary>
        public bool Plain
        {
            get { return plain; }
            set { if (plain == value) return; plain = value; Invalidate(); }
        }

        private string icon = "";
        /// <summary>按钮左侧的剪影图标键名（Glyph 那套）。空 = 纯文字，沿用原来的居中排版。</summary>
        public string Icon
        {
            get { return icon; }
            set { string v = value ?? ""; if (icon == v) return; icon = v; Invalidate(); }
        }

        private bool soft;
        /// <summary>浅灰胶囊按钮：iOS 的 gray tinted 次要操作。不用描边也能看出这是按钮。</summary>
        public bool Soft
        {
            get { return soft; }
            set { if (soft == value) return; soft = value; Invalidate(); }
        }

        private bool selected;
        /// <summary>互斥筛选/页签的「当前项」：12% 近白底 + 近白字 + 2px 底线。
        /// 以前下载页的五颗筛选胶囊点了完全没反馈，用户不知道自己在哪个筛选里（2026-12-02）。</summary>
        public bool Selected
        {
            get { return selected; }
            set { if (selected == value) return; selected = value; Invalidate(); }
        }
        private readonly Timer anim;
        private Color shownFace;
        private Color animFrom, animTo;
        private float animT = 1f;
        private bool faceReady;
        private int faceVer = -1;    // shownFace 是在哪一版调色板上算出来的

        public FlatButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Font = Theme.UI;
            Cursor = Cursors.Hand;
            BackColor = Theme.Surface;
            UseVisualStyleBackColor = false;

            // 83–120ms 的轻量颜色反馈，不位移、不缩放；按钮按下仍然立即变色。
            anim = new Timer();
            anim.Interval = 15;
            anim.Tick += delegate
            {
                animT = Math.Min(1f, animT + 0.16f);
                float eased = 1f - (1f - animT) * (1f - animT);
                shownFace = Mix(animFrom, animTo, eased);
                if (animT >= 1f) anim.Stop();
                Invalidate();
            };
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; AnimateFace(); Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; AnimateFace(); Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; SetFace(TargetFace()); Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; AnimateFace(); Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e)
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            SetFace(TargetFace());
            Invalidate();
            base.OnEnabledChanged(e);
        }

        /// <summary>画按钮内容：没有图标就居中文字；有图标就「图标 + 6px 间距 + 文字」整体居中。</summary>
        private void PaintLabel(Graphics g, Rectangle r, Color ink)
        {
            // 按下时整体下沉 1px：只偏移绘制，不改 Bounds —— 2026-12-02 审计里按钮只有变色，没有「按下去」的手感
            if (down) r = new Rectangle(r.X, r.Y + 1, r.Width, r.Height);
            if (string.IsNullOrEmpty(icon))
            {
                TextRenderer.DrawText(g, Text, Font, r, ink,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                    | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                return;
            }
            int iw = Dpi.S(15);
            int gap = Dpi.S(6);
            Size ts = string.IsNullOrEmpty(Text) ? Size.Empty : TextRenderer.MeasureText(Text, Font);
            int total = string.IsNullOrEmpty(Text) ? iw : iw + gap + ts.Width;
            int x = r.Left + Math.Max(Dpi.S(2), (r.Width - total) / 2);
            Glyph.Draw(g, icon, new Rectangle(x, r.Top + (r.Height - iw) / 2, iw, iw), ink);
            int tx = x + iw + gap;
            Rectangle tr = new Rectangle(tx, r.Top, Math.Max(Dpi.S(8), r.Right - tx - Dpi.S(2)), r.Height);
            TextRenderer.DrawText(g, Text, Font, tr, ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }

        private Color TargetFace()
        {
            if (Alert)
                return !Enabled ? Theme.SurfaceAlt
                     : (down ? Theme.PrimaryDown : (hover ? Theme.PrimaryHover : Theme.Primary));
            if (Primary)
                return !Enabled ? Theme.LineSoft
                     : (down ? Theme.PrimaryDown : (hover ? Theme.PrimaryHover : Theme.Primary));
            if (Danger)
                return !Enabled ? Theme.SurfaceAlt
                     : (down ? Theme.DangerDown : (hover ? Theme.DangerHover : Theme.Surface));
            return !Enabled ? Theme.SurfaceAlt
                 : (down ? Theme.BtnDown : (hover ? Theme.BtnHover : Theme.Surface));
        }

        private void AnimateFace()
        {
            Color target = TargetFace();
            if (!faceReady || !Theme.MotionEnabled || !IsHandleCreated)
            {
                SetFace(target);
                return;
            }
            if (shownFace.ToArgb() == target.ToArgb()) return;
            anim.Stop();
            animFrom = shownFace;
            animTo = target;
            animT = 0f;
            anim.Start();
        }

        private void SetFace(Color c)
        {
            anim.Stop();
            animT = 1f;
            shownFace = c;
            faceReady = true;
        }

        private static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb(
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && anim != null) anim.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);

            Color ink, edge;
            // 切了主题就重算底色：shownFace 缓存的是上一版调色板的颜色，
            // 不重算的话深色界面上会留一排白底按钮（字还是浅色，几乎看不见）。
            if (!faceReady || faceVer != Theme.Version) SetFace(TargetFace());
            faceVer = Theme.Version;
            Color face = shownFace;
            if (Alert)
            {
                ink = Enabled ? Theme.PrimaryInk : Theme.Ink3;
                edge = face;
            }
            else if (Primary)
            {
                ink = Enabled ? Theme.PrimaryInk : Theme.Ink3;
                edge = face;
            }
            else if (Danger)
            {
                ink = Enabled ? Theme.Accent : Theme.Ink3;
                edge = Enabled ? Theme.Accent : Theme.Line;
            }
            else
            {
                ink = Enabled ? Theme.Ink : Theme.Ink3;
                edge = Theme.Line;
            }

            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);

            if (plain || soft)
            {
                Color pbg = Parent != null ? Parent.BackColor : Theme.Bg;
                g.Clear(pbg);
                Color fill = Color.Empty;
                if (soft)
                {
                    // 禁用就完全不上色：深色主题下 SurfaceAlt 和 Chip 太接近，看不出「按不动」
                    fill = !Enabled ? Color.Empty
                         : Selected ? Mix(pbg, Theme.Mark, 0.12f)
                         : (down ? Theme.ChipDown : (hover ? Theme.ChipHover : Theme.Chip));
                }
                else if (Enabled && (hover || down))
                {
                    fill = down ? Theme.BtnDown : Theme.BtnHover;
                }
                if (Alert) fill = face;          // 红底常亮，不靠 hover 才看得出
                if (fill != Color.Empty)
                {
                    using (GraphicsPath hp = Theme.Round(r, Theme.R))
                    {
                        using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, hp);
                    }
                }
                Color pink = !Enabled ? Theme.Ink3 : (Alert ? Theme.PrimaryInk : Theme.Ink);
                PaintLabel(g, r, pink);
                if (Selected)
                {
                    // 2px 底线：不只是靠底色深浅，远看也能一眼认出当前项
                    g.SmoothingMode = SmoothingMode.None;
                    using (SolidBrush ub = new SolidBrush(Theme.Mark))
                        g.FillRectangle(ub, Dpi.S(10), Height - Dpi.S(3), Math.Max(Dpi.S(8), Width - Dpi.S(20)), Dpi.S(2));
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                }
                if (Focused && ShowFocusCues)
                    ControlPaint.DrawFocusRectangle(g, new Rectangle(3, 3, Width - 7, Height - 7), pink, pbg);
                return;
            }

            using (GraphicsPath p = Theme.Round(r, Theme.R))
            {
                using (SolidBrush b = new SolidBrush(face)) g.FillPath(b, p);
                using (Pen pen = new Pen(edge)) g.DrawPath(pen, p);
            }

            PaintLabel(g, r, ink);

            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, new Rectangle(3, 3, Width - 7, Height - 7), ink, face);
        }
    }

    /// <summary>
    /// 区块：白卡片 + 标题 + 标题下一条细线。替代 GroupBox 的四边框，
    /// 同屏不再有三层描边套娃。子控件坐标相对本面板，规则同 GroupBox。
    /// </summary>
    internal class Section : Panel
    {
        private string caption = "";
        public string Caption
        {
            get { return caption; }
            set { caption = value == null ? "" : value; Invalidate(); }
        }

        /// <summary>标题右端预留的宽度：给「套用将改 N 处」这种右侧小字让位，别和标题叠在一起。</summary>
        public int RightPad
        {
            get { return rightPad; }
            set { rightPad = value < 0 ? 0 : value; Invalidate(); }
        }
        private int rightPad;

        public Section()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            // 卡片里嵌着候选表、上下文条这些子控件：没有 WS_CLIPCHILDREN 时，卡片自己重绘会把
            // 子控件上半截抹掉（2026-11-24 上下文条按钮只剩半截就是这个原因）。
            BackColor = Theme.Surface;
            Font = Theme.UI;
        }

        /// <summary>带上 WS_CLIPCHILDREN：卡片重绘时不要把嵌在里面的子控件抹掉。</summary>
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style |= 0x02000000;   // WS_CLIPCHILDREN
                return cp;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Surface);
            using (Pen pen = new Pen(Theme.LineSoft))
                g.DrawLine(pen, 0, 22, Width, 22);
            using (SolidBrush mark = new SolidBrush(Theme.Mark))
                g.FillRectangle(mark, 0, 6, 3, 10);
            TextRenderer.DrawText(g, caption, Theme.UIBold, new Rectangle(10, 0, Math.Max(0, Width - 10 - rightPad), 22), Theme.Ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>
    /// 圆角卡片：设置页的分组容器。分组标题画在卡片外上方，卡片内用内缩分隔线分行，
    /// 取的是 iOS「inset grouped list」的形状，不再用四边框 GroupBox，也不再拿红条装饰标题。
    /// </summary>
    internal class Card : Panel
    {
        private readonly List<int> seps = new List<int>();

        public Card()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Surface;
            Font = Theme.UI;
        }

        /// <summary>在卡片坐标 y 处加一条内缩分隔线。</summary>
        public void Separate(int y) { seps.Add(y); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);

            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);

            // 投影先画：只在浅色主题可见。深色下卡片靠"比画布亮一档"分层，
            // 再压一层黑只会让边缘发脏。
            if (Theme.CardShadow.A > 0)
            {
                using (GraphicsPath sp = Theme.Round(new Rectangle(0, 2, Width - 1, Height - 1), Dpi.S(Theme.CardR)))
                using (Pen sh = new Pen(Theme.CardShadow, 2f))
                    g.DrawPath(sh, sp);
            }

            using (GraphicsPath p = Theme.Round(r, Dpi.S(Theme.CardR)))
            {
                using (SolidBrush b = new SolidBrush(Theme.Surface)) g.FillPath(b, p);
                using (Pen pen = new Pen(Theme.CardEdge)) g.DrawPath(pen, p);
            }

            // 顶部高光：段在圆角以内，像光从上方擦过卡片边缘
            if (Theme.SurfaceHi.A > 0)
            {
                using (Pen hi = new Pen(Theme.SurfaceHi))
                    g.DrawLine(hi, Theme.CardPad, 1, Width - Theme.CardPad, 1);
            }

            foreach (int y in seps)
            {
                using (Pen pen = new Pen(Theme.Line))
                    g.DrawLine(pen, Theme.CardPad, y, Width - Theme.CardPad, y);
            }
        }
    }

    /// <summary>
    /// 分段控件（UISegmentedControl）：互斥选项收进一条胶囊，点哪段选哪段。
    /// 比分开放两个单选按钮省地方，语义也更接近「切换」而不是「填空」。
    /// </summary>
    internal class Segmented : Control
    {
        private string[] items = new string[0];
        private int index;
        private float pos;
        private readonly Timer anim;

        public event EventHandler SelectedIndexChanged;

        public Segmented()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Font = Theme.UI;
            Cursor = Cursors.Hand;
            TabStop = true;
            Height = 30;
            anim = new Timer();
            anim.Interval = 15;
            anim.Tick += delegate
            {
                pos += (index - pos) * 0.4f;
                if (Math.Abs(index - pos) < 0.02f) { pos = index; anim.Stop(); }
                Invalidate();
            };
        }

        public string[] Items
        {
            get { return items; }
            set { items = value == null ? new string[0] : value; Invalidate(); }
        }

        /// <summary>只设值不触发事件，供初始化用。</summary>
        public int SelectedIndex
        {
            get { return index; }
            set
            {
                int v = Math.Max(0, Math.Min(value, Math.Max(0, items.Length - 1)));
                if (v == index && pos == v) return;
                index = v;
                pos = v;
                anim.Stop();
                Invalidate();
            }
        }

        /// <summary>自测用：走和鼠标点击完全一样的路径（会触发 SelectedIndexChanged）。</summary>
        internal void PickIndex(int i)
        {
            Pick(i);
        }

        /// <summary>自测用：滑块还在动就别截图（不然截到的是「点了新页、滑块还停在上页」的半路帧）。</summary>
        internal bool Animating { get { return anim.Enabled; } }

        private int CellWidth()
        {
            return Math.Max(1, (Width - 4) / Math.Max(1, items.Length));
        }

        private void Pick(int i)
        {
            if (i < 0 || i >= items.Length || i == index) return;
            index = i;
            if (Theme.MotionEnabled && IsHandleCreated) anim.Start();
            else { pos = index; anim.Stop(); }
            Invalidate();
            if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            Pick(Math.Min(items.Length - 1, Math.Max(0, (e.X - 2) / CellWidth())));
        }

        protected override bool IsInputKey(Keys k)
        {
            return k == Keys.Left || k == Keys.Right || base.IsInputKey(k);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left) Pick(index - 1);
            else if (e.KeyCode == Keys.Right) Pick(index + 1);
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Surface);

            int rr = Height / 2;
            Rectangle track = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath p = Theme.Round(track, rr))
            {
                using (SolidBrush b = new SolidBrush(Theme.SegTrack)) g.FillPath(b, p);
                using (Pen pen = new Pen(Theme.SegEdge)) g.DrawPath(pen, p);
            }
            if (items.Length == 0) return;

            int segW = CellWidth();
            int x = 2 + (int)Math.Round(pos * segW);
            Rectangle thumb = new Rectangle(x, 2, segW, Height - 5);
            using (GraphicsPath p = Theme.Round(thumb, Math.Max(2, rr - 2)))
            {
                using (GraphicsPath sp = Theme.Round(new Rectangle(thumb.X, thumb.Y + 1, thumb.Width, thumb.Height), Math.Max(2, rr - 2)))
                {
                    using (SolidBrush shade = new SolidBrush(Color.FromArgb(90, 0, 0, 0))) g.FillPath(shade, sp);
                }
                using (SolidBrush b2 = new SolidBrush(Theme.SegThumb)) g.FillPath(b2, p);
                using (Pen pen = new Pen(Theme.SegEdge)) g.DrawPath(pen, p);
            }
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            for (int i = 0; i < items.Length; i++)
            {
                Rectangle cell = new Rectangle(2 + i * segW, 0, segW, Height);
                Font f = i == index ? Theme.UIBold : Theme.UI;
                Color ink = !Enabled ? Theme.Ink3 : (i == index ? Theme.Ink : Theme.Ink2);
                // 文字按整格居中画（留出内边距），不再依赖 TextRenderer 的 NoPadding + VerticalCenter：
                // 2026-11-27 收到过「标签被裁掉半截」的截图，那种写法一旦行高超出格高就会把字切掉。
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    sf.FormatFlags = StringFormatFlags.NoWrap;
                    sf.Trimming = StringTrimming.EllipsisCharacter;
                    using (SolidBrush b = new SolidBrush(ink))
                        g.DrawString(items[i], f, b, new RectangleF(cell.X, cell.Y, cell.Width, cell.Height), sf);
                }
            }
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, new Rectangle(3, 3, Width - 8, Height - 8), Theme.Ink, Theme.SegTrack);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && anim != null) anim.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// 开关（UISwitch 的桌面收敛版）：44×26 胶囊，开=近黑（深色下近白），关=灰，圆点带 150ms 滑动。
    /// 比 CheckBox 更能表达「这是立即生效的状态」而不是「这是待提交的勾选」。
    /// </summary>
    internal class Toggle : Control
    {
        private bool on;
        private float pos;
        private readonly Timer anim;
        private string caption = "";

        public event EventHandler CheckedChanged;

        /// <summary>开关左侧的说明文字（空着就只画开关）。原来另有一套 SwitchBox 自己画标题，
        /// 两套开关的尺寸、颜色、动画都不一样，2026-12-02 并进这里。</summary>
        public string Caption
        {
            get { return caption; }
            set { caption = value == null ? "" : value; AccessibleName = caption; Invalidate(); }
        }

        public Toggle()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Size = new Size(44, 26);
            Cursor = Cursors.Hand;
            TabStop = true;
            anim = new Timer();
            anim.Interval = 15;
            anim.Tick += delegate
            {
                float target = on ? 1f : 0f;
                pos += (target - pos) * 0.4f;
                if (Math.Abs(target - pos) < 0.02f) { pos = target; anim.Stop(); }
                Invalidate();
            };
        }

        public bool Checked
        {
            get { return on; }
            set
            {
                if (on == value) return;
                on = value;
                if (Theme.MotionEnabled && IsHandleCreated) anim.Start();
                else { pos = on ? 1f : 0f; anim.Stop(); }
                Invalidate();
            }
        }

        private void Flip()
        {
            on = !on;
            if (Theme.MotionEnabled && IsHandleCreated) anim.Start();
            else { pos = on ? 1f : 0f; anim.Stop(); }
            Invalidate();
            if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
        }

        protected override void OnClick(EventArgs e) { Flip(); base.OnClick(e); }

        protected override bool IsInputKey(Keys k) { return k == Keys.Space || base.IsInputKey(k); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space) { Flip(); e.Handled = true; return; }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Surface);

            // 2026-12-02 统一：开态一律用「26% 绿底 + 绿滑块」，和候选行药丸、树的状态点同一套；
            // 不再用近白底（那套只有设置页一处，看着像另一个产品的开关）。
            int tw = Math.Min(Width, Dpi.S(44));
            int ox = Width - tw;
            if (caption.Length > 0)
            {
                Rectangle cr = new Rectangle(0, 0, Math.Max(0, ox - Dpi.S(8)), Height);
                TextRenderer.DrawText(g, caption, Theme.UISmall, cr, Enabled ? Theme.Ink2 : Theme.Ink3,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            Color track = Enabled ? Theme.Mix(Theme.TrackOff, Theme.OkFill, pos) : Theme.TrackOff;
            Rectangle r = new Rectangle(ox, 0, tw - 1, Height - 1);
            using (GraphicsPath p = Theme.Round(r, Height / 2))
            {
                using (SolidBrush b = new SolidBrush(track)) g.FillPath(b, p);
                // 1px 边线跟着一起过渡：开的时候换成绿色边，关的时候交代边界
                using (Pen edge = new Pen(Theme.Mix(Theme.TrackEdge, Theme.OkEdge, pos)))
                    g.DrawPath(edge, p);
            }

            int d = Height - 6;
            int x = ox + 2 + (int)Math.Round(pos * (tw - d - 4));
            using (SolidBrush sh = new SolidBrush(Color.FromArgb(90, 0, 0, 0)))
                g.FillEllipse(sh, x, 4, d, d);
            // 关态滑块用中灰：原来是「深灰轨道 + 更深的滑块」，像个小坑；深色下要能看清是个能推的钮
            Color knob = Enabled ? Theme.Mix(Theme.ThumbOn, Theme.Ok, pos) : Theme.TrackEdge;
            using (SolidBrush b = new SolidBrush(knob))
                g.FillEllipse(b, x, 3, d, d);

            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, new Rectangle(0, 0, Width, Height), Theme.Ink, Theme.Surface);        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && anim != null) anim.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// 系统层的几个开关：标题栏深浅、Win11 圆角、原生控件的深色皮肤。
    /// 全部「失败也不报错」——Win10 老版本没有这些属性时返回非 0，当作没这回事。
    /// </summary>
    internal static class Native
    {
        private delegate int SetPreferredAppModeDelegate(int mode);   // uxtheme 序号 135

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hWnd, string sub, string list);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
        private static extern IntPtr LoadLibrary(string name);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
        private static extern IntPtr GetProcAddress(IntPtr module, string proc);

        private static IntPtr ux;
        private static bool uxTried;

        /// <summary>声明「本进程按深色画原生控件」。建窗口前调一次，之后切主题再调即可。</summary>
        public static void SetAppMode(bool dark)
        {
            try
            {
                if (!uxTried) { uxTried = true; ux = LoadLibrary("uxtheme.dll"); }
                if (ux == IntPtr.Zero) return;

                IntPtr p = GetProcAddress(ux, "#135");
                if (p != IntPtr.Zero)
                {
                    SetPreferredAppModeDelegate d = (SetPreferredAppModeDelegate)
                        Marshal.GetDelegateForFunctionPointer(p, typeof(SetPreferredAppModeDelegate));
                    d(dark ? 2 : 3);    // 2 = 强制深色，3 = 强制浅色
                }
                IntPtr f = GetProcAddress(ux, "#104");    // FlushMenuThemes
                if (f != IntPtr.Zero)
                {
                    Action flush = (Action)Marshal.GetDelegateForFunctionPointer(f, typeof(Action));
                    flush();
                }
            }
            catch { }
        }

        public static void DarkTitleBar(IntPtr hwnd, bool dark)
        {
            try
            {
                int v = dark ? 1 : 0;
                if (DwmSetWindowAttribute(hwnd, 20, ref v, 4) != 0)
                    DwmSetWindowAttribute(hwnd, 19, ref v, 4);   // 1809–1903 用老编号
            }
            catch { }
        }

        /// <summary>把「按在窗口上拖」交给系统做：贴边吸附、双击最大化、多屏都给得准。</summary>
        public static void DragMove(IntPtr hwnd)
        {
            try
            {
                ReleaseCapture();
                SendMessage(hwnd, 0x00A1 /*WM_NCLBUTTONDOWN*/, (IntPtr)2 /*HTCAPTION*/, IntPtr.Zero);
            }
            catch { }
        }

        /// <summary>无边框窗口默认没有投影，补一层 DWM 的玻璃边距把阴影要回来。</summary>
        public static void AddShadow(IntPtr hwnd)
        {
            try
            {
                MARGINS mg = new MARGINS();
                mg.cxLeftWidth = 1; mg.cxRightWidth = 1; mg.cyTopHeight = 1; mg.cyBottomHeight = 1;
                DwmExtendFrameIntoClientArea(hwnd, ref mg);
            }
            catch { }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MARGINS { public int cxLeftWidth, cxRightWidth, cyTopHeight, cyBottomHeight; }

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS m);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        public static void RoundCorners(IntPtr hwnd)
        {
            try
            {
                int v = 2;    // DWMWCP_ROUND
                DwmSetWindowAttribute(hwnd, 33, ref v, 4);
            }
            catch { }
        }

        private const int LVM_GETHEADER = 0x101F;
        private const int WM_THEMECHANGED = 0x031A;

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindowDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT r);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int L, T, R, B; }

        /// <summary>
        /// 重描下拉框最外面那一圈。ComboBox 的边框在非客户区，是系统按浅色画的，
        /// 换 SetWindowTheme 也不变色，深色界面上会留一个白框；只能自己在窗口 DC 上盖掉。
        /// </summary>
        public static void ComboFrame(IntPtr hwnd, Color color)
        {
            IntPtr dc = IntPtr.Zero;
            try
            {
                dc = GetWindowDC(hwnd);
                if (dc == IntPtr.Zero) return;
                RECT r;
                if (!GetWindowRect(hwnd, out r)) return;
                int w = r.R - r.L, h = r.B - r.T;
                if (w <= 2 || h <= 2) return;
                using (Graphics g = Graphics.FromHdc(dc))
                {
                    g.SmoothingMode = SmoothingMode.None;
                    using (Pen p = new Pen(color))
                        g.DrawRectangle(p, 0, 0, w - 1, h - 1);
                }
            }
            catch { }
            finally { if (dc != IntPtr.Zero) ReleaseDC(hwnd, dc); }
        }

        /// <summary>让下拉框重画一次非客户区（换主题后边框要跟着换色）。</summary>
        public static void RepaintFrame(IntPtr hwnd)
        {
            try
            {
                if (hwnd != IntPtr.Zero)
                    SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0020);
            }
            catch { }
        }

        [DllImport("user32.dll")]
        private static extern bool ShowScrollBar(IntPtr hWnd, int bar, bool show);

        // 端到端拖动自检用：从 OS 层注入真实鼠标输入，验证真手拖动同一条路径
        [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, IntPtr extra);

        public delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT pt);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT pt);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] public static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder sb, int max);
        public const uint MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004;
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        public static string GetWindowText(IntPtr hWnd)
        {
            var sb = new System.Text.StringBuilder(256);
            GetWindowText(hWnd, sb, sb.Capacity);
            return sb.ToString();
        }
        /// <summary>后台进程抢不到前台时，借前台线程的输入权限把自己顶上去。</summary>
        public static void ForceForeground(IntPtr hWnd)
        {
            try
            {
                IntPtr fg = GetForegroundWindow();
                uint pid;
                uint fgT = GetWindowThreadProcessId(fg, out pid);
                uint me = GetCurrentThreadId();
                AttachThreadInput(me, fgT, true);
                SetForegroundWindow(hWnd);
                AttachThreadInput(me, fgT, false);
            }
            catch { }
        }

        /// <summary>
        /// 列表的横向滚动条是系统画的，深色下仍是一条亮带；列宽本来就按窗口算好，
        /// 不会真需要横向滚动，索性收掉。SB_HORZ = 0。
        /// </summary>
        public static void HideHScroll(IntPtr hwnd)
        {
            try { if (hwnd != IntPtr.Zero) ShowScrollBar(hwnd, 0, false); }
            catch { }
        }

        private delegate int AllowDarkModeForWindowDelegate(IntPtr hwnd, int allow);   // uxtheme 序号 133

        /// <summary>
        /// 告诉系统「这个窗口也可以按深色画」。只调 SetWindowTheme 时，
        /// 滚动条这类由主题引擎直接绘制的部件不会变色，必须先放行。
        /// </summary>
        private static void AllowDark(IntPtr hwnd, bool dark)
        {
            try
            {
                if (ux == IntPtr.Zero) return;
                IntPtr p = GetProcAddress(ux, "#133");
                if (p == IntPtr.Zero) return;
                AllowDarkModeForWindowDelegate d = (AllowDarkModeForWindowDelegate)
                    Marshal.GetDelegateForFunctionPointer(p, typeof(AllowDarkModeForWindowDelegate));
                d(hwnd, dark ? 1 : 0);
            }
            catch { }
        }

        /// <summary>单个控件的深色皮肤：滚动条、表头、输入框边框、下拉箭头。</summary>
        public static void DarkControl(IntPtr hwnd, bool dark)
        {
            try
            {
                if (ux == IntPtr.Zero) { uxTried = true; ux = LoadLibrary("uxtheme.dll"); }
                AllowDark(hwnd, dark);
                // 先把现有主题句柄关掉再重挂。只改名字的话，切回浅色时旧句柄（在 ForceDark 下开的）
                // 会被继续用，列表/日志框就一直是深底 —— 用户看到的就是「切成浅色还是一片黑」。
                SetWindowTheme(hwnd, "", "");
                SetWindowTheme(hwnd, dark ? "DarkMode_Explorer" : "Explorer", null);
                SendMessage(hwnd, WM_THEMECHANGED, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }
        }

        /// <summary>
        /// 列表专用：深色下 Explorer 那套主题会给每一列画竖分隔线（(64,66,70)，贯穿整个列表高度，
        /// 删不掉、也没开关），换 ItemsView 那套就干净了 —— 表头本来用的就是它。
        /// </summary>
        public static void DarkList(IntPtr hwnd, bool dark)
        {
            try
            {
                if (ux == IntPtr.Zero) { uxTried = true; ux = LoadLibrary("uxtheme.dll"); }
                // 不给列表挂 Explorer 主题：深色下它会沿每列画一条 (64,66,70) 的竖线（贯穿整个列表高度，
                // 网格线样式、ItemsView 主题都去不掉）。不挂主题就没有那几条线，底色/字色本来就是我们自己设的。
                AllowDark(hwnd, dark);
                SetWindowTheme(hwnd, "", "");
                SendMessage(hwnd, WM_THEMECHANGED, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }
        }

        /// <summary>
        /// 给控件自己的滚动条换皮。滚动条属于非客户区，SetWindowTheme + 暗标记一起上才生效；
        /// 只改 BackColor 的话，深色列表右边会挂一条亮白的长条（实测在分类窗口里非常刺眼）。
        /// </summary>
        public static void DarkScroll(IntPtr hwnd, bool dark)
        {
            try
            {
                if (ux == IntPtr.Zero) { uxTried = true; ux = LoadLibrary("uxtheme.dll"); }
                AllowDark(hwnd, dark);
                SetWindowTheme(hwnd, dark ? "DarkMode_Explorer" : "Explorer", null);
                SendMessage(hwnd, WM_THEMECHANGED, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }
        }

        /// <summary>下拉框的框线属于「Combo Box Dropdown」这套主题，Explorer 那套管不到它。</summary>
        public static void DarkCombo(IntPtr hwnd, bool dark)
        {
            try
            {
                if (ux == IntPtr.Zero) { uxTried = true; ux = LoadLibrary("uxtheme.dll"); }
                AllowDark(hwnd, dark);
                SetWindowTheme(hwnd, "", "");
                SetWindowTheme(hwnd, dark ? "DarkMode_CFD" : "CFD", null);
                SendMessage(hwnd, WM_THEMECHANGED, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }
        }

        /// <summary>
        /// 列表的表头是 ListView 的子窗口，单独给它一套主题色；不给它，
        /// 深色界面里就会有一条通白的列标题栏。
        /// </summary>
        public static void DarkHeader(IntPtr listViewHandle, bool dark)
        {
            try
            {
                IntPtr head = SendMessage(listViewHandle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
                if (head != IntPtr.Zero)
                {
                    AllowDark(head, dark);
                    SetWindowTheme(head, "", "");
                    SetWindowTheme(head, dark ? "DarkMode_ItemsView" : "ItemsView", null);
                    SendMessage(head, WM_THEMECHANGED, IntPtr.Zero, IntPtr.Zero);
                }
            }
            catch { }
        }
    }

    /// <summary>
    /// 标题栏上的三个系统键（最小化 / 最大化·还原 / 关闭）。
    /// 系统自带的在深色界面里永远是一块浅色、还比我们的顶栏高，所以整窗改成无边框、自己画。
    /// 尺寸和命中区都 ≥ 32×32，鼠标划过有底色，关闭键悬停是系统那个红。
    /// </summary>
    internal class CaptionButton : Control
    {
        public enum Kind { Min, Max, Restore, Close, Back }

        private Kind kind = Kind.Min;
        public Kind Button
        {
            get { return kind; }
            set { if (kind == value) return; kind = value; Invalidate(); }
        }

        private bool hover, down;

        public CaptionButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            TabStop = false;
            BackColor = Theme.Surface;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            bool close = kind == Kind.Close;
            // 平时完全透明：跟着顶栏的底色走，不然三颗按钮会像贴了三块浅色补丁
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            if (hover)
            {
                Color bg = close ? Color.FromArgb(196, 43, 28) : Theme.BtnHover;
                if (down) bg = close ? Color.FromArgb(160, 32, 20) : Theme.BtnDown;
                using (SolidBrush b = new SolidBrush(bg)) g.FillRectangle(b, ClientRectangle);
            }

            Color ink = (close && hover) ? Color.White : Theme.Ink2;
            using (Pen p = new Pen(ink, Math.Max(1f, Dpi.S(1))))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int s = Dpi.S(10);                       // 图形本体 10×10，居中
                int cx = (Width - s) / 2, cy = (Height - s) / 2;
                switch (kind)
                {
                    case Kind.Min:
                        g.DrawLine(p, cx, cy + s - Dpi.S(1), cx + s, cy + s - Dpi.S(1));
                        break;
                    case Kind.Max:
                        g.DrawRectangle(p, cx, cy, s - 1, s - 1);
                        break;
                    case Kind.Restore:
                        g.DrawRectangle(p, cx, cy + Dpi.S(2), s - Dpi.S(3), s - Dpi.S(3));
                        g.DrawLine(p, cx + Dpi.S(2), cy + Dpi.S(2), cx + Dpi.S(2), cy);
                        g.DrawLine(p, cx + Dpi.S(2), cy, cx + s - 1, cy);
                        g.DrawLine(p, cx + s - 1, cy, cx + s - 1, cy + s - Dpi.S(2));
                        break;
                    case Kind.Close:
                        g.DrawLine(p, cx, cy, cx + s - 1, cy + s - 1);
                        g.DrawLine(p, cx + s - 1, cy, cx, cy + s - 1);
                        break;
                    case Kind.Back:
                        // 返回键：「←」占同样的 10×10 方框，视觉重量和 × / □ 一致
                        {
                            int mid = cy + s / 2;
                            g.DrawLine(p, cx + s - 1, mid, cx + Dpi.S(1), mid);
                            g.DrawLine(p, cx + Dpi.S(1), mid, cx + Dpi.S(5), mid - Dpi.S(4));
                            g.DrawLine(p, cx + Dpi.S(1), mid, cx + Dpi.S(5), mid + Dpi.S(4));
                        }
                        break;
                }
            }
        }
    }
}
