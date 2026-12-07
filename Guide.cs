using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Installer
{
    /// <summary>
    /// 新手引导（2026-12-04）。
    ///
    /// 定位不是「教软件按钮在哪」，而是「教怎么玩 MOD」：值不值得用这个工具管、
    /// 订阅怎么搬成自己的、搜索怎么变快、装完怎么验。
    ///
    /// 为什么单独一个文件：引导只碰自己的标记文件、idmap（经 Migrate/Workshop）和
    /// addons（经 Migrate），不往主界面/画廊里插代码；别人同时改那些文件不会撞。
    /// 「看过没看过」也不进 Core 的配置类，单独一个 guide-seen.txt —— 少一个人人都在改的地方。
    /// </summary>
    internal static class Guide
    {
        /// <summary>引导内容版本。以后大改，把这里 +1，老用户会再看一遍新版。</summary>
        const int Version = 1;

        internal static string FlagPath { get { return Path.Combine(Core.LogDir, "guide-seen.txt"); } }

        /// <summary>看过没有（按版本号判）。</summary>
        internal static bool Seen()
        {
            try
            {
                if (!File.Exists(FlagPath)) return false;
                string t = File.ReadAllText(FlagPath, Encoding.UTF8).Trim();
                int v = 0;
                if (!int.TryParse(t, out v)) return false;
                return v >= Version;
            }
            catch { return false; }
        }

        internal static void MarkSeen()
        {
            try
            {
                Directory.CreateDirectory(Core.LogDir);
                File.WriteAllText(FlagPath, Version.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }

        /// <summary>首次启动自动弹：自检不弹、看过不弹。</summary>
        internal static void ShowIfFirstRun(MainForm owner)
        {
            if (Core.SelfTesting) return;
            if (owner == null || owner.IsDisposed) return;
            if (Seen()) return;
            Show(owner);
        }

        /// <summary>设置里「再看一遍」走这里：不看标记，直接开。</summary>
        internal static void Show(MainForm owner)
        {
            using (GuideForm f = new GuideForm(owner))
            {
                f.ShowDialog(owner);
            }
        }

        /// <summary>
        /// 主窗一显示就挂上：延迟 700ms 再弹，让主界面先画出来，别一开就是一块弹窗。
        /// Program.cs 只调这一行；自检、看过都不弹。
        /// </summary>
        internal static void AttachFirstRun(MainForm owner)
        {
            if (owner == null || Core.SelfTesting) return;
            if (Seen()) return;
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 700;
            t.Tick += delegate
            {
                t.Stop();
                t.Dispose();
                ShowIfFirstRun(owner);
            };
            owner.Shown += delegate { t.Start(); };
        }

        // ---------------------------------------------------------- 自检（--guideself）

        internal static int SelfTest()
        {
            int bad = 0;
            try
            {
                using (GuideForm f = new GuideForm(null))
                {
                    f.StartPosition = FormStartPosition.Manual;
                    f.Location = new Point(-4000, -4000);
                    f.ShowInTaskbar = false;
                    f.Show();
                    Application.DoEvents();
                    string keepKey = Core.Cfg.WsApiKey;
                    for (int i = 0; i < 4; i++)
                    {
                        // 第 3 屏按「这台已经填好 key」的样子拍：用户就是这状态，
                        // 这时引导不该再教一遍怎么拿 key（12-04 用户指出重复）。只改内存，不落盘。
                        if (i == 2) Core.Cfg.WsApiKey = "0123456789abcdef0123456789abcdef";
                        f.GotoStepForTest(i);
                        Application.DoEvents();
                        Application.DoEvents();
                        if (f.ShotOutside()) bad++;
                        if (i == 2 && f.KeyHelpClash())
                        {
                            bad++;
                            Console.WriteLine("[FAIL] guide: 第 3 屏的「怎么拿 key」该露的没露、该藏的没藏");
                        }
                        if (i == 3)
                        {
                            // 封面是后台线程拉的（先选优选 IP，约 2 秒），不等就只能拍到「封面加载中」
                            DateTime t0 = DateTime.Now;
                            while (!f.CoversReady() && (DateTime.Now - t0).TotalSeconds < 12.0)
                            {
                                Application.DoEvents();
                                Thread.Sleep(80);
                            }
                        }
                        if (i == 3 && f.TestCardsBad())
                        {
                            bad++;
                            Console.WriteLine("[FAIL] guide: 第 4 屏两张卡的可点区重叠或越界");
                        }
                        ShotPage(f, "guide-" + i + ".png");
                        if (i == 3)
                        {
                            // 再来一张悬停：静态图看不出卡片能不能点
                            f.HoverForTest(true);
                            Application.DoEvents();
                            ShotPage(f, "guide-3-hover.png");
                            f.HoverForTest(false);
                        }
                    }
                    // 再补一张「从没填过 key」的样子（新机器第一次开引导看到的就是这张）
                    Core.Cfg.WsApiKey = "";
                    f.GotoStepForTest(2);
                    Application.DoEvents();
                    ShotPage(f, "guide-2-nokey.png");
                    Core.Cfg.WsApiKey = keepKey;
                    f.Close();
                }
                if (bad == 0) Console.WriteLine("[OK] guide: 4 屏都能建、能翻、能截图");
            }
            catch (Exception ex)
            {
                bad++;
                Console.WriteLine("[FAIL] guide: " + ex.GetType().Name + " " + ex.Message);
                try { Core.Log("FAIL", "guide 自检崩了: " + ex.Message); } catch { }
            }
            return bad;
        }

        static void ShotPage(GuideForm f, string name)
        {
            using (Bitmap bmp = new Bitmap(f.Width, f.Height))
            {
                f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                bmp.Save(Path.Combine(Core.LogDir, name), System.Drawing.Imaging.ImageFormat.Png);
            }
        }
    }

    /// <summary>
    /// 引导窗：一屏一件事，左边示意图、右边人话，底部「跳过 / 上一步 / 下一步」。
    /// 四件事（第 1~4 件），每件都能跳过、以后在设置里补；不再有开篇的「要不要看」那一屏。
    /// </summary>
    internal sealed class GuideForm : Form
    {
        const int W = 760, H = 560, Pad = 28, Steps = 4;

        MainForm owner;
        int step;
        bool busy;

        Label lblTitle, lblStep, lblState;
        Panel[] bar = new Panel[Steps];      // 进度：4 段，对应第 1~4 件事
        Panel shot, txt;
        FlatButton btnBack, btnNext, btnSkip, btnAct;
        Label lblKeyState;

        // 搬家：运行时扫描的结果（面向新电脑，什么都可能没有）
        List<Migrate.Item> plan;
        int planMovable, planSkipped;
        long planBytes;
        bool planTried;
        bool movedOnce;   // 搬完一次后按钮变「再清点一次」，不灰掉（12-07 用户要求）

        // 两张测试图
        static readonly string[] TestIds = new string[] { "2748125283", "469986973" };
        string coverNameA = "", coverNameB = "";
        long coverSizeA, coverSizeB;
        Image coverA, coverB;
        bool hotA, hotB;                // 第 4 屏哪张卡正被指着（画红边）
        WsItem itemA, itemB;            // 点击卡片开详情页用：还没取到就是 null，点了不响应
        bool coversTried;

        protected override bool ShowWithoutActivation
        {
            get { return Core.SelfTesting; }
        }

        /// <summary>设计像素换算：100% 下原样返回，高 DPI 下按缩放比放大。</summary>
        static int S(int v) { return Dpi.S(v); }

        public GuideForm(MainForm owner)
        {
            this.owner = owner;
            Theme.UseDpi(this);
            Text = Lang.S("怎么玩 MOD");
            ClientSize = Dpi.Sz(W, H);
            Font = Theme.UI;
            BackColor = Theme.Bg;
            ForeColor = Theme.Ink;
            Theme.BorderlessChrome(this);
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            DoubleBuffered = true;
            KeyPreview = true;

            lblTitle = new Label();
            lblTitle.SetBounds(S(Pad), S(22), S(W - Pad * 2 - 44), S(30));
            lblTitle.Font = Theme.H1;
            Theme.Dress(lblTitle);
            lblTitle.ForeColor = Theme.Ink;
            Controls.Add(lblTitle);

            lblStep = new Label();
            lblStep.SetBounds(S(Pad), S(54), S(420), S(16));
            lblStep.Font = Theme.UISmall;
            Theme.Dress(lblStep);
            lblStep.ForeColor = Theme.Ink3;
            Controls.Add(lblStep);

            int segW = S((W - Pad * 2 - (Steps - 1) * 6) / Steps);
            for (int i = 0; i < Steps; i++)
            {
                bar[i] = new Panel();
                bar[i].SetBounds(S(Pad) + i * (segW + S(6)), S(76), segW, S(4));
                bar[i].BackColor = Theme.Line;
                Controls.Add(bar[i]);
            }

            shot = new Panel();
            shot.SetBounds(S(Pad), S(96), S(356), S(352));
            shot.BackColor = Theme.Surface;
            shot.Paint += delegate(object s, PaintEventArgs e) { DrawShot(e.Graphics); };
            shot.MouseMove += ShotMove;
            shot.MouseClick += ShotClick;
            Controls.Add(shot);

            txt = new Panel();
            txt.SetBounds(S(408), S(96), S(W - 408 - Pad), S(236));
            txt.BackColor = Theme.Bg;
            txt.Paint += delegate(object s, PaintEventArgs e) { DrawParas(e.Graphics); };
            Controls.Add(txt);

            lblState = new Label();
            lblState.SetBounds(S(408), S(378), S(W - 408 - Pad), S(70));
            lblState.Font = Theme.UISmall;
            Theme.Dress(lblState);
            lblState.ForeColor = Theme.Ink3;
            Controls.Add(lblState);

            btnAct = new FlatButton();
            btnAct.Primary = true;
            btnAct.SetBounds(S(408), S(340), S(150), S(32));
            btnAct.Visible = false;
            btnAct.Click += delegate { ActClicked(); };
            Controls.Add(btnAct);



            lblKeyState = new Label();
            lblKeyState.SetBounds(S(408), S(412), S(W - 408 - Pad), S(52));
            lblKeyState.Font = Theme.UISmall;
            Theme.Dress(lblKeyState);
            lblKeyState.AutoSize = false;
            lblKeyState.ForeColor = Theme.Ink3;
            lblKeyState.Visible = false;
            Controls.Add(lblKeyState);




            btnSkip = new FlatButton();
            btnSkip.Plain = true;
            btnSkip.SetBounds(S(Pad), S(498), S(260), S(32));
            btnSkip.Click += delegate { OnSkip(); };
            Controls.Add(btnSkip);

            btnBack = new FlatButton();
            btnBack.Text = Lang.S("上一步");
            btnBack.SetBounds(S(W - Pad - 84 - 10 - 112), S(498), S(84), S(32));
            btnBack.Click += delegate { if (step > 0) Goto(step - 1); };
            Controls.Add(btnBack);

            btnNext = new FlatButton();
            btnNext.Primary = true;
            btnNext.SetBounds(S(W - Pad - 112), S(498), S(112), S(32));
            btnNext.Click += delegate { Next(); };
            Controls.Add(btnNext);

            // 一进来就在后台取两张封面：翻到第 4 屏时图多半已就位，不用盯着「加载中」
            Shown += delegate { LoadCovers(); };

            AcceptButton = btnNext;
            KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape) SkipAll();
            };
            Load += delegate { Theme.ApplyChrome(this); };
            Shown += delegate { Theme.ApplyChrome(this); Theme.DeepNative(this); };

            Goto(0);
        }

        // ---------------------------------------------------------- 翻页

        /// <summary>自检用：第 3 屏只许有一颗按钮，不许再摆输入框（摆了就是两个填 key 的地方）。</summary>
        internal bool KeyHelpClash()
        {
            if (!btnAct.Visible || !btnAct.Enabled) return true;
            if (btnAct.Bounds.IntersectsWith(lblKeyState.Bounds)) return true;
            if (btnAct.Right > ClientSize.Width - 8) return true;
            return false;
        }

        /// <summary>自检用：把某张卡设成「被指着」，拍悬停态。</summary>
        internal void HoverForTest(bool on)
        {
            hotA = on;
            hotB = false;
            shot.Invalidate();
            shot.Update();
        }

        /// <summary>自检用：第 4 屏两张卡的可点区不重叠、都在示意图里。</summary>
        internal bool TestCardsBad()
        {
            Rectangle a = TestCard(0);
            Rectangle b = TestCard(1);
            if (a.IntersectsWith(b)) return true;
            if (!shot.ClientRectangle.Contains(a)) return true;
            if (!shot.ClientRectangle.Contains(b)) return true;
            return false;
        }

        /// <summary>自检用：直接跳某一屏，不碰真实流程。</summary>
        internal void GotoStepForTest(int i)
        {
            Goto(i);
        }

        /// <summary>自检用：两张测试图都拿到没（截图前等它，别拍到「封面加载中」）。</summary>
        internal bool CoversReady()
        {
            return coverA != null && coverB != null;
        }

        /// <summary>自检用：有控件跑出客户区就返回 true。</summary>
        internal bool ShotOutside()
        {
            Rectangle r = new Rectangle(0, 0, ClientSize.Width, ClientSize.Height);
            foreach (Control c in Controls)
            {
                if (c == null || !c.Visible) continue;
                if (!r.Contains(c.Bounds)) return true;
            }
            return false;
        }

        void Goto(int i)
        {
            // 2026-12-04 晚：删掉开篇「要不要花一分钟看看」那一屏 —— 它只是声明，白占一步。
            // 现在开窗就是第 1 件事，想走人点左下「跳过」。
            step = Math.Max(0, Math.Min(i, Steps - 1));
            bool last = step == Steps - 1;

            lblStep.Visible = true;
            for (int k = 0; k < Steps; k++)
            {
                bar[k].Visible = true;
                bar[k].BackColor = k <= step ? Theme.Accent : Theme.Line;
            }

            btnBack.Visible = step >= 1;
            btnNext.Text = Lang.S(last ? "开始使用" : "下一步");
            // 第 1 屏是「整段引导要不要看」，跳过＝全走；后面几步跳过只放掉当前这一件。
            if (step == 0) btnSkip.Text = Lang.S("跳过整个引导，以后在设置里补");
            else if (last) btnSkip.Text = Lang.S("跳过，直接开始");
            else btnSkip.Text = Lang.S("这步跳过");

            SetButtons(false);
            lblKeyState.Visible = false;
            btnAct.Visible = false;
            btnAct.Top = 340;
            shot.Cursor = Cursors.Default;
            hotA = false;
            hotB = false;
            lblState.Text = "";
            lblState.Visible = false;   // 只在第 2 屏出现：它是不透明 Label，留着会盖住第 3/4 屏的按钮

            switch (step)
            {
                case 0:
                    lblTitle.Text = Lang.S("MOD 放在 addons，游戏直接读，不用等");
                    lblStep.Text = Lang.F("第 {0} 件事 · 共 {1} 件", 1, Steps);
                    break;
                case 1:
                    lblTitle.Text = Lang.S("把 Steam 订阅搬进 addons，以后自己管");
                    lblStep.Text = Lang.F("第 {0} 件事 · 共 {1} 件", 2, Steps);
                    btnAct.Text = Lang.S("开始搬家");
                    btnAct.Visible = true;
                    movedOnce = false;
                    btnAct.Enabled = true;       // 清点期间也能点：点了会说「还在清点」（12-07 用户要求不灰按钮）
                    lblState.Visible = true;
                    break;
                case 2:
                    // 这屏不放输入框：拿 key 的向导里本来就能填、能测，
                    // 外面再摆一个输入框加保存，就成了两个填 key 的地方（12-04 用户指出重复）。
                    // 现在只留一颗按钮，点开向导走完，key 由这里接住并落盘。
                    lblTitle.Text = Lang.S("填一个 Steam API key，搜索快十倍");
                    lblStep.Text = Lang.F("第 {0} 件事 · 共 {1} 件", 3, Steps);
                    lblKeyState.Visible = true;
                    btnAct.Visible = true;
                    btnAct.Enabled = true;
                    btnAct.Top = 340;
                    if (Workshop.HasApiKey)
                    {
                        lblTitle.Text = Lang.S("API key 已经填好，这步不用做");
                        btnAct.Text = Lang.S("换一个 key");
                        lblKeyState.ForeColor = Theme.Ok;
                        lblKeyState.Text = Lang.S("这台电脑已经填好 key，搜索已经在走官方接口。");
                    }
                    else
                    {
                        btnAct.Text = Lang.S("怎么拿 key");
                        lblKeyState.ForeColor = Theme.Ink3;
                        lblKeyState.Text = Lang.S("点这个按钮：打开申请页、填、测，三步走完 key 就存好了，不用自己复制粘贴。");
                    }
                    break;
                default:
                    lblTitle.Text = Lang.S("先下两张测试图，验证 MOD 真的生效");
                    lblStep.Text = Lang.F("第 {0} 件事 · 共 {1} 件", 4, Steps);
                    lblState.ForeColor = Theme.Ink3;
                    lblState.Text = Lang.S("点卡片下面的「去工坊下载」，进去订阅、下载；回来在「我的下载」里就能看到文件。");
                    lblState.Visible = true;
                    LoadCovers();
                    break;
            }

            if (step == 1) ScanPlan();

            shot.Invalidate();
            txt.Invalidate();
        }

        void Next()
        {
            if (step >= Steps - 1) { Finish(); return; }
            Goto(step + 1);
        }

        void Finish()
        {
            Guide.MarkSeen();
            Close();
        }

        void SkipAll()
        {
            if (busy) return;
            Guide.MarkSeen();
            Close();
        }

        /// <summary>左下那颗「跳过」：第 1 屏放掉整段引导，后面几屏只放掉当前这一步。</summary>
        void OnSkip()
        {
            if (busy) return;
            if (step <= 0) { SkipAll(); return; }
            Next();
        }

        void SetButtons(bool running)
        {
            busy = running;
            btnNext.Enabled = !running;
            btnBack.Enabled = !running;
            btnSkip.Enabled = !running;
            btnAct.Enabled = !running;
        }

        // ---------------------------------------------------------- 右侧要点

        static string[] LinesOf(int step)
        {
            switch (step)
            {
                case 0:
                    return new string[]
                    {
                        Lang.S("MOD 都放在 left4dead2\\addons\\，游戏启动直接读，不用等 Steam 逐条核对订阅。"),
                        Lang.S("本工具内置优选 IP，下载走更快的线路，不用自己找节点。"),
                        Lang.S("开加速器时把「Steam 社区」加进去，或者用 Steam 加加工具箱 —— 加载工坊的封面和详情页，这是目前最有效的办法。")
                    };
                case 1:
                    return new string[]
                    {
                        Lang.S("把订阅从 Steam 的 workshop 目录剪到 addons，按 MOD 名改名，之后由本工具统一管。"),
                        Lang.S("会记下工坊 ID：封面、详情、查更新照样有。"),
                        Lang.S("搬完请去 Steam 取消所有订阅，否则 Steam 会再下一份，游戏里出现两个同样的 MOD。"),
                        Lang.S("已搬过的、addons 里已有同名的，自动跳过，不覆盖。")
                    };
                case 2:
                    return new string[]
                    {
                        Lang.S("工坊搜索走 Steam 官方接口：填了 key 一页 1 秒内；不填走网页，一页十几秒。"),
                        Lang.S("key 只写进这台电脑的配置文件，不会上传到任何地方。")
                    };
                default:
                    return new string[]
                    {
                        Lang.S("装好 MOD 进这两张图对照：枪店能换枪、测试区能刷怪，就说明生效了。"),
                        Lang.S("换 MOD 后不用跑完整关卡，进这两张图最快。"),
                        Lang.S("两张都是测试地图，不影响正常游戏。")
                    };
            }
        }

        void DrawParas(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            string[] items = LinesOf(step);
            if (step == 2 && Workshop.HasApiKey)
                items = new string[]
                {
                    Lang.S("已经填好了，这步直接下一步就行。"),
                    Lang.S("想换 key 或换账号：点「换一个 key」，原来那个会被顶掉。")
                };
            int x = 0, y = 0, w = txt.ClientSize.Width - 6;
            Font f = Theme.UI;
            // 目录都没找着就别急着讲后面三件事：先把这句摆在最上面，否则「搬家」那页只能是死路
            if (step == 0 && !Core.TestGame(Core.Cfg.GameRoot))
            {
                using (Brush wb = new SolidBrush(Theme.Warn))
                {
                    foreach (string ln in Wrap(g, Lang.S("这台电脑还没找到游戏目录 —— 先去右上角 设置 → 目录与来源 选一次，后面三件事才做得成。"), Theme.UIBold, w - 16))
                    {
                        g.DrawString(ln, Theme.UIBold, wb, x, y);
                        y += 24;
                    }
                }
                y += 12;
            }
            using (Brush dot = new SolidBrush(Theme.Accent))
            using (Brush tx = new SolidBrush(Theme.Ink2))
            {
                foreach (string it in items)
                {
                    if (y > txt.ClientSize.Height - 30) break;
                    List<string> ls = Wrap(g, it, f, w - 16);
                    g.FillEllipse(dot, x, y + 8, 5, 5);
                    int ty = y;
                    foreach (string ln in ls)
                    {
                        g.DrawString(ln, f, tx, x + 14, ty);
                        ty += 24;
                    }
                    y = ty + 8;
                    if (y > txt.ClientSize.Height - 10) break;
                }
            }
        }

        /// <summary>长名字按像素宽截断加省略号 —— DrawString 不换行，名字一长两卡就叠在一起。</summary>
        static string Fit(Graphics g, string s, Font f, int maxW)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (g.MeasureString(s, f).Width <= maxW) return s;
            for (int n = s.Length - 1; n > 2; n--)
            {
                string t = s.Substring(0, n) + "…";
                if (g.MeasureString(t, f).Width <= maxW) return t;
            }
            return "…";
        }

        static List<string> Wrap(Graphics g, string text, Font f, int maxW)
        {
            List<string> lines = new List<string>();
            if (text == null) text = "";
            if (text.Length == 0) { lines.Add(""); return lines; }
            string cur = "";
            foreach (char c in text)
            {
                string t2 = cur + c;
                if (g.MeasureString(t2, f).Width > maxW && cur.Length > 0)
                {
                    // 别把英文/数字从中间劈开：断成「S」换行「team」看着像错字。
                    // 回溯到最近一个非单词字符处再断；整行都是单词（超长路径）就照原样硬断。
                    int cut = cur.Length;
                    if (IsWordChar(c))
                    {
                        int k = cur.Length - 1;
                        while (k > 0 && IsWordChar(cur[k])) k--;
                        if (k > 0) cut = k + 1;
                    }
                    if (cut <= 0 || cut > cur.Length) cut = cur.Length;
                    lines.Add(cur.Substring(0, cut).TrimEnd());
                    cur = cur.Substring(cut) + c;
                }
                else cur = t2;
            }
            if (cur.Length > 0) lines.Add(cur);
            return lines;
        }

        /// <summary>英文/数字算「单词里」，断行时不许从这里劈开。</summary>
        static bool IsWordChar(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')
                || (c >= '0' && c <= '9') || c == '_' || c == '/';
        }

        // ---------------------------------------------------------- 左侧示意图

        static void RR(Graphics g, Rectangle r, int rad, Color fill, Color edge)
        {
            RR(g, r, rad, fill, edge, 1);
        }

        static void RR(Graphics g, Rectangle r, int rad, Color fill, Color edge, int penW)
        {
            using (GraphicsPath p = new GraphicsPath())
            {
                int d = rad * 2;
                p.AddArc(r.X, r.Y, d, d, 180, 90);
                p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                p.CloseFigure();
                if (fill.A > 0)
                    using (Brush b = new SolidBrush(fill)) g.FillPath(b, p);
                if (edge.A > 0)
                    using (Pen pen = new Pen(edge, penW)) g.DrawPath(pen, p);
            }
        }

        static void Txt(Graphics g, string s, Font f, Color c, int x, int y)
        {
            using (Brush b = new SolidBrush(c)) g.DrawString(s, f, b, x, y);
        }

        /// <summary>画一条粗线当箭头（示意图里用，省得画三角）。</summary>
        static void Arrow(Graphics g, int x1, int y1, int x2, int y2, Color c)
        {
            using (Pen p = new Pen(c, 2))
            {
                p.EndCap = LineCap.ArrowAnchor;
                g.DrawLine(p, x1, y1, x2, y2);
            }
        }

        void DrawShot(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            Rectangle all = shot.ClientRectangle;
            using (Brush bg = new SolidBrush(Theme.Surface)) g.FillRectangle(bg, all);
            using (Pen edge = new Pen(Theme.CardEdge, 1))
                g.DrawRectangle(edge, 0, 0, all.Width - 1, all.Height - 1);

            switch (step)
            {
                case 0:
                    DrawAddonsShot(g, all);
                    break;
                case 1:
                    DrawMoveShot(g, all);
                    break;
                case 2:
                    DrawKeyShot(g, all);
                    break;
                default:
                    DrawTestShot(g, all);
                    break;
            }
        }


        /// <summary>第 1 屏：Steam 订阅 → 本工具 → addons，下面一条「等检查 vs 直接读」。</summary>
        void DrawAddonsShot(Graphics g, Rectangle all)
        {
            int bw = S(88), bh = S(54), y = S(96);
            int x1 = S(24), x2 = (all.Width - bw) / 2, x3 = all.Width - S(24) - bw;
            string[] caps = new string[] { Lang.S("Steam 订阅"), Lang.S("本工具"), Lang.S("addons") };

            RR(g, new Rectangle(x1, y, bw, bh), S(7), Theme.SurfaceAlt, Theme.CardEdge);
            Txt(g, caps[0], Theme.UISmall, Theme.Ink2, x1 + S(8), y + S(20));

            RR(g, new Rectangle(x2, y, bw, bh), S(7), Color.FromArgb(56, 31, 25), Theme.Accent);
            Txt(g, caps[1], Theme.UISmall, Theme.Ink, x2 + S(14), y + S(20));

            RR(g, new Rectangle(x3, y, bw, bh), S(7), Theme.SurfaceAlt, Theme.CardEdge);
            Txt(g, caps[2], Theme.UISmall, Theme.Ink2, x3 + S(14), y + S(20));

            Arrow(g, x1 + bw + S(4), y + bh / 2, x2 - S(6), y + bh / 2, Theme.Ink3);
            Arrow(g, x2 + bw + S(4), y + bh / 2, x3 - S(6), y + bh / 2, Theme.Ink3);

            // 两条对比条：左边框是「等核对」，右边是「直接读」，谁慢谁快一眼看得出来。
            // 原来这里还有两行图注，跟对比条说的是同一件事，删掉了。
            Txt(g, Lang.S("等核对"), Theme.UISmall, Theme.Ink3, S(24), S(216));
            RR(g, new Rectangle(S(76), S(216), S(190), S(10)), S(5), Color.FromArgb(230, 60, 60, 70), Color.Empty);
            Txt(g, Lang.S("30 秒＋"), Theme.UISmall, Theme.Warn, S(276), S(212));

            Txt(g, Lang.S("直接读"), Theme.UISmall, Theme.Ink3, S(24), S(250));
            RR(g, new Rectangle(S(76), S(250), S(62), S(10)), S(5), Theme.Ok, Color.Empty);
            Txt(g, Lang.S("2 秒"), Theme.UISmall, Theme.Ok, S(146), S(246));
        }

        /// <summary>第 2 屏：两个文件夹 + 箭头 + 文件名变化，附「取消订阅」提醒。</summary>
        void DrawMoveShot(Graphics g, Rectangle all)
        {
            int fw = S(132), fh = S(112);
            int y = S(120);
            RR(g, new Rectangle(S(20), y, fw, fh), S(7), Theme.SurfaceAlt, Theme.CardEdge);
            Txt(g, "workshop", Theme.UISmall, Theme.Ink2, S(30), y + S(14));
            Txt(g, Lang.S("550\\数字ID"), Theme.UISmall, Theme.Ink3, S(30), y + S(40));
            Txt(g, Lang.S("数字ID.vpk"), Theme.UISmall, Theme.Ink3, S(30), y + S(66));

            RR(g, new Rectangle(all.Width - S(20) - fw, y, fw, fh), S(7), Color.FromArgb(30, 44, 36), Theme.OkEdge);
            Txt(g, "addons", Theme.UISmall, Theme.Ink2, all.Width - S(20) - fw + S(10), y + S(14));
            Txt(g, Lang.S("枪店测试图.vpk"), Theme.UISmall, Theme.Ok, all.Width - S(20) - fw + S(10), y + S(40));
            Txt(g, Lang.S("（按 MOD 名）"), Theme.UISmall, Theme.Ink3, all.Width - S(20) - fw + S(10), y + S(66));

            Arrow(g, S(20) + fw + S(6), y + fh / 2, all.Width - S(20) - fw - S(8), y + fh / 2, Theme.Accent);


        }

        /// <summary>
        /// 第 3 屏：一根钥匙 + 两条用时对比。
        /// 条的长短＝等多久（越长等得越久）：有 key 短条对「1 秒内」，没 key 长条对「十几秒」。
        /// 12-04 改：原来把快的画成长条，和右边的秒数正好反过来，看着像「有 key 反而更久」。
        /// </summary>
        void DrawKeyShot(Graphics g, Rectangle all)
        {
            int cx = all.Width / 2, cy = S(74);
            using (Pen p = new Pen(Theme.Accent, 3))
            {
                g.DrawEllipse(p, cx - S(26), cy - S(26), S(52), S(52));
                g.DrawLine(p, cx + S(18), cy + S(18), cx + S(52), cy + S(52));
                g.DrawLine(p, cx + S(40), cy + S(40), cx + S(52), cy + S(28));
            }
            Txt(g, "Steam API key", Theme.UIBold, Theme.Ink, cx - S(46), cy + S(66));

            Txt(g, Lang.S("有 key"), Theme.UISmall, Theme.Ink3, S(24), S(190));
            RR(g, new Rectangle(S(82), S(190), S(56), S(10)), S(5), Theme.Ok, Color.Empty);
            Txt(g, Lang.S("1 秒内"), Theme.UISmall, Theme.Ok, S(150), S(186));

            Txt(g, Lang.S("没 key"), Theme.UISmall, Theme.Ink3, S(24), S(220));
            RR(g, new Rectangle(S(82), S(220), S(182), S(10)), S(5), Theme.Warn, Color.Empty);
            Txt(g, Lang.S("十几秒"), Theme.UISmall, Theme.Warn, S(276), S(216));
        }

        /// <summary>第 4 屏：两张真实封面（联网取，取不到画占位）。</summary>
        void DrawTestShot(Graphics g, Rectangle all)
        {
            int cw = (all.Width - S(24) - S(24) - S(16)) / 2;
            int ch = S(150), y = S(62);
            Rectangle r1 = new Rectangle(S(24), y, cw, ch);
            Rectangle r2 = new Rectangle(S(24) + cw + S(16), y, cw, ch);

            DrawCover(g, r1, coverA, "A", hotA);
            DrawCover(g, r2, coverB, "B", hotB);

            Txt(g, Fit(g, string.IsNullOrEmpty(coverNameA) ? "Whitaker's Gun Range" : coverNameA, Theme.UISmall, cw - S(4)),
                Theme.UISmall, Theme.Ink, S(24), y + ch + S(10));
            Txt(g, coverSizeA > 0 ? Core.Human(coverSizeA) : Lang.S("枪店 · 测枪械 / 测刷怪"),
                Theme.UISmall, Theme.Ink3, S(24), y + ch + S(30));

            Txt(g, Fit(g, string.IsNullOrEmpty(coverNameB) ? "TUMTaRA" : coverNameB, Theme.UISmall, cw - S(4)),
                Theme.UISmall, Theme.Ink, S(24) + cw + S(16), y + ch + S(10));
            Txt(g, coverSizeB > 0 ? Core.Human(coverSizeB) : Lang.S("综合测试区 · 全武器 / 刷怪"),
                Theme.UISmall, Theme.Ink3, S(24) + cw + S(16), y + ch + S(30));

            // 只有一圈边框不够：卡下面挂一颗实心按钮，一眼看出「点了会去下载」。
            DrawTestBtn(g, new Rectangle(S(24), y + ch + S(52), cw, S(28)), hotA);
            DrawTestBtn(g, new Rectangle(S(24) + cw + S(16), y + ch + S(52), cw, S(28)), hotB);
        }

        void DrawTestBtn(Graphics g, Rectangle r, bool hot)
        {
            RR(g, r, S(6), hot ? Theme.AccentHover : Theme.Accent, Color.Empty);
            string s = Lang.S("去工坊下载");
            SizeF sz = g.MeasureString(s, Theme.UI);
            Txt(g, s, Theme.UI, Color.White,
                r.X + (int)((r.Width - sz.Width) / 2), r.Y + (int)((r.Height - sz.Height) / 2));
        }


        void DrawCover(Graphics g, Rectangle r, Image img, string tag, bool hot)
        {
            // 没封面时整块和底板同色，光靠淡边看不出是张能点的卡：常态就描一条看得见的灰边，
            // 鼠标移上去换成红色 2px —— 点不点得动，看边框就知道。
            Color fill = hot ? Color.FromArgb(50, 42, 48) : Color.FromArgb(38, 42, 49);
            Color edge = hot ? Theme.Accent : Color.FromArgb(64, 160, 168, 180);
            RR(g, r, S(8), fill, edge, hot ? 2 : 1);
            if (img != null)
            {
                try
                {
                    g.SetClip(r);
                    float k = Math.Max((float)r.Width / img.Width, (float)r.Height / img.Height);
                    int w = (int)(img.Width * k), h = (int)(img.Height * k);
                    g.DrawImage(img, r.X + (r.Width - w) / 2, r.Y + (r.Height - h) / 2, w, h);
                    g.ResetClip();
                }
                catch { }
                return;
            }
            Txt(g, tag, Theme.H1, Theme.Ink3, r.X + 12, r.Y + 10);
            Txt(g, Lang.S("封面加载中"), Theme.UISmall, Theme.Ink3, r.X + 12, r.Bottom - 26);
        }

        // ---------------------------------------------------------- 第 2 屏：搬家

        void ScanPlan()
        {
            if (planTried)
            {
                // 从第 3 屏退回来：Goto 已经把状态清空了，这里把上次清点的结果重放一遍，
                // 否则会出现「没有数字、却能直接点」的开始搬家按钮。
                if (plan != null) ShowPlanState("");
                else
                {
                    lblState.ForeColor = Theme.Ink3;
                    lblState.Text = Lang.S("正在清点这台电脑的订阅…");
                }
                return;
            }
            planTried = true;
            lblState.ForeColor = Theme.Ink3;
            lblState.Text = Lang.S("正在清点这台电脑的订阅…");

            Thread th = new Thread(delegate()
            {
                List<Migrate.Item> got = null;
                int mv = 0, sk = 0;
                long by = 0;
                string why = "";
                try
                {
                    got = Migrate.Scan();
                    Migrate.Tally(got, out mv, out sk, out by);
                }
                catch (Exception ex) { why = ex.Message; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate()
                    {
                        plan = got;
                        planMovable = mv;
                        planSkipped = sk;
                        planBytes = by;
                        ShowPlanState(why);
                        shot.Invalidate();
                    });
                }
                catch { }
            });
            th.IsBackground = true;
            th.Start();
        }

        void ShowPlanState(string why)
        {
            // 12-07 用户要求：别用「禁用」表达状态，按钮永远能点，点了给一句人话
            btnAct.Enabled = true;
            if (why.Length > 0)
            {
                lblState.ForeColor = Theme.Warn;
                lblState.Text = Lang.S("清点订阅失败：") + why;
                return;
            }
            if (!Core.TestGame(Core.Cfg.GameRoot))
            {
                lblState.ForeColor = Theme.Warn;
                lblState.Text = Lang.S("游戏目录还没设好，这步做不了。先去 设置 → 目录与来源 选一次，选好之后在设置里点「再看一遍」回来接着做。");
                return;
            }
            if (plan == null || plan.Count == 0)
            {
                lblState.ForeColor = Theme.Ink3;
                lblState.Text = Lang.S("这台电脑没有 Steam 订阅（或游戏不是 Steam 版），这一步不用做，直接下一步。");
                return;
            }
            if (planMovable == 0)
            {
                lblState.ForeColor = Theme.Ok;
                lblState.Text = Lang.S("订阅里的文件都已经在 addons 了，没有要搬的。");
                return;
            }
            btnAct.Enabled = true;
            lblState.ForeColor = Theme.Ink2;
            lblState.Text = Lang.F("清点好了：能搬 {0} 个 vpk，共 {1}；{2} 个跳过（重名或已搬过）。",
                planMovable, Core.Human(planBytes), planSkipped);
        }

        void ActClicked()
        {
            if (busy) return;
            if (step == 1)
            {
                if (movedOnce)
                {
                    // 12-07：搬完不把按钮灰掉，改成「再清点一次」，点一下重扫
                    movedOnce = false;
                    planTried = false;
                    plan = null;
                    planMovable = 0;
                    btnAct.Text = Lang.S("开始搬家");
                    ScanPlan();
                    return;
                }
                StartMove();
            }
            else if (step == 2) AskKey();
            // 第 4 屏没有按钮：两张卡本身就是入口，点了直接开详情页
        }

        void StartMove()
        {
            string addons = Migrate.AddonsDir();
            if (addons.Length == 0)
            {
                MessageBox.Show(this, Lang.S("游戏目录还没设好：先去 设置 → 目录与来源 选一次，再回来点。"),
                    Lang.S("还没有游戏目录"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (plan == null)
            {
                lblState.ForeColor = Theme.Ink3;
                lblState.Text = Lang.S("还在清点订阅，稍等一下再点。");
                return;
            }
            if (planMovable == 0)
            {
                // 12-07 用户要求：没有订阅也不灰按钮，点了就把「为什么没有」说清楚
                MessageBox.Show(this,
                    Lang.S("这台电脑没有可搬的 Steam 订阅。") + "\r\n\r\n"
                    + Lang.S("订阅的 vpk 一般在 left4dead2\\addons\\workshop（<工坊ID>.vpk），或在 steamapps\\workshop\\content\\550\\<工坊ID>\\ 里。两处都没有，就没有东西可搬，直接点「下一步」就行。"),
                    Lang.S("没有可搬的订阅"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string msg =
                Lang.F("即将把 {0} 个 vpk（共 {1}）搬进：", planMovable, Core.Human(planBytes)) + "\r\n\r\n"
                + addons + "\r\n\r\n"
                + Lang.S("· 副本落盘、核对大小之后，订阅里的原件会被删掉（剪切）") + "\r\n"
                + Lang.S("· 搬完请去 Steam 取消《求生之路 2》的所有订阅，否则 Steam 会再下一份") + "\r\n"
                + Lang.S("· addons 里已有同名、或之前搬过的，自动跳过") + "\r\n\r\n"
                + Lang.S("现在开始？");
            if (MessageBox.Show(this, msg, Lang.S("把订阅搬进 addons"), MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            SetButtons(true);
            lblState.ForeColor = Theme.Ink2;
            lblState.Text = Lang.S("正在搬…");

            Thread th = new Thread(delegate()
            {
                Migrate.Result res = null;
                string why = "";
                try
                {
                    res = Migrate.Run(plan, delegate(int done, int total, string name)
                    {
                        try
                        {
                            BeginInvoke((MethodInvoker)delegate()
                            {
                                lblState.Text = Lang.F("正在搬 {0}/{1}：{2}", done, total, name);
                            });
                        }
                        catch { }
                    });
                }
                catch (Exception ex) { why = ex.Message; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate()
                    {
                        SetButtons(false);
                        if (res == null)
                        {
                            lblState.ForeColor = Theme.Warn;
                            lblState.Text = Lang.S("搬家失败：") + why;
                            return;
                        }
                        lblState.ForeColor = res.Failed > 0 ? Theme.Warn : Theme.Ok;
                        lblState.Text = Lang.F("搬好 {0} 个 · 跳过 {1} 个 · 失败 {2} 个，共 {3}。",
                            res.Moved, res.Skipped, res.Failed, Core.Human(res.Bytes))
                            + "\r\n" + Lang.S("下一步：Steam → 库 → 订阅，全部取消，不然会下回来两份。");
                        btnAct.Enabled = true;
                        btnAct.Text = Lang.S("再清点一次");
                        movedOnce = true;
                        try { Core.Log("INFO", "引导搬家: " + string.Join(" / ", res.Lines.ToArray())); }
                        catch { }
                        // 搬完让主界面重扫一次，树里立刻能看到这批 MOD
                        // 12-07：重扫挂主窗口 —— 引导窗口关掉时，这里的 UI 回调整段作废，搬完的 MOD 就不进树了
                        if (owner != null) owner.SafeBeginInvoke(delegate() { owner.RescanMods(null); });
                    });
                }
                catch { }
            });
            th.IsBackground = true;
            th.Start();
        }

        // ---------------------------------------------------------- 第 3 屏：key

        /// <summary>点按钮 → 开设置里那个现成的拿 key 向导 → 回来的 key 直接测、直接存。</summary>
        void AskKey()
        {
            string key = "";
            try
            {
                using (KeyGuideForm w = new KeyGuideForm(""))
                {
                    if (w.ShowDialog(this) != DialogResult.OK) return;
                    key = w.Key == null ? "" : w.Key.Trim();
                }
            }
            catch (Exception ex)
            {
                lblKeyState.ForeColor = Theme.Warn;
                lblKeyState.Text = Lang.S("向导没打开：") + ex.Message;
                return;
            }
            if (key.Length == 0) return;
            if (key.Length < 20)
            {
                lblKeyState.ForeColor = Theme.Warn;
                lblKeyState.Text = Lang.S("这串太短了，key 是 32 位，多半没复制全。");
                return;
            }
            SaveKey(key);
        }

        void SaveKey(string key)
        {
            SetButtons(true);
            lblKeyState.ForeColor = Theme.Ink3;
            lblKeyState.Text = Lang.S("正在测这个 key…");

            Thread th = new Thread(delegate()
            {
                string why = "";
                try { why = Workshop.TestApiKey(key); }
                catch (Exception ex) { why = ex.Message; }

                // 12-07：key 先在后台线程落盘，再回报界面。
                // 以前这两句在 BeginInvoke 里：用户测完直接关掉引导窗口，配置就没写进去
                // （下次启动还是没 key），可界面一路显示「已保存」。
                if (why.Length == 0)
                {
                    try
                    {
                        Core.Cfg.WsApiKey = key;
                        Core.SaveConfig();
                    }
                    catch (Exception ex2) { Core.Log("WARN", "保存 API key 失败: " + ex2.Message); }
                }
                try
                {
                    BeginInvoke((MethodInvoker)delegate()
                    {
                        SetButtons(false);
                        if (why.Length == 0)
                        {
                            lblKeyState.ForeColor = Theme.Ok;
                            lblKeyState.Text = Lang.S("能用，已经存进这台电脑的配置。搜索现在走官方接口。");
                            btnAct.Text = Lang.S("换一个 key");
                        }
                        else
                        {
                            lblKeyState.ForeColor = Theme.Warn;
                            lblKeyState.Text = why;
                        }
                    });
                }
                catch { }
            });
            th.IsBackground = true;
            th.Start();
        }

        // ---------------------------------------------------------- 第 4 屏：测试图

        void LoadCovers()
        {
            if (coversTried) return;
            coversTried = true;
            Thread th = new Thread(delegate()
            {
                try
                {
                    List<string> ids = new List<string>();
                    foreach (string s in TestIds) ids.Add(s);
                    List<WsItem> items = Workshop.Fetch(ids);
                    foreach (WsItem it in items)
                    {
                        if (it == null) continue;
                        if (it.Id == TestIds[0])
                        {
                            coverNameA = it.Title;
                            coverSizeA = it.Size;
                            coverA = LoadOne(it);
                            itemA = it;
                        }
                        else if (it.Id == TestIds[1])
                        {
                            coverNameB = it.Title;
                            coverSizeB = it.Size;
                            coverB = LoadOne(it);
                            itemB = it;
                        }
                    }
                }
                catch { }
                try { BeginInvoke((MethodInvoker)delegate() { shot.Invalidate(); }); }
                catch { }
            });
            th.IsBackground = true;
            th.Start();
        }

        static Image LoadOne(WsItem it)
        {
            try
            {
                if (it.Preview == null || it.Preview.Length == 0) return null;
                bool anim = false;
                return WsThumb.LoadShot(it.Preview, it.Id, 320, 320, false, out anim);
            }
            catch { return null; }
        }

        /// <summary>
        /// 第 4 屏两张卡的可点范围。卡片上沿比绘制时高一点，名字和体积也算进去，
        /// 免得用户点在字上没反应。
        /// </summary>
        Rectangle TestCard(int which)
        {
            int cw = (shot.ClientSize.Width - S(24) - S(24) - S(16)) / 2;
            int x = which == 0 ? S(24) : S(24) + cw + S(16);
            return new Rectangle(x, S(58), cw, S(240));
        }

        void ShotMove(object s, MouseEventArgs e)
        {
            bool last = step == Steps - 1;
            bool a = last && TestCard(0).Contains(e.Location);
            bool b = last && TestCard(1).Contains(e.Location);
            shot.Cursor = (a || b) ? Cursors.Hand : Cursors.Default;
            if (a != hotA || b != hotB)
            {
                hotA = a;
                hotB = b;
                shot.Invalidate();
            }
        }

        void ShotClick(object s, MouseEventArgs e)
        {
            if (step != Steps - 1) return;
            WsItem pick = null;
            if (TestCard(0).Contains(e.Location)) pick = itemA;
            else if (TestCard(1).Contains(e.Location)) pick = itemB;
            if (pick == null || owner == null || owner.IsDisposed) return;
            try { owner.OpenDetailWindow(pick); }
            catch (Exception ex)
            {
                lblState.ForeColor = Theme.Warn;
                lblState.Text = Lang.S("详情页没打开：") + ex.Message;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { if (coverA != null) coverA.Dispose(); } catch { }
                try { if (coverB != null) coverB.Dispose(); } catch { }
                coverA = null;
                coverB = null;
            }
            base.Dispose(disposing);
        }
    }
}
