using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Installer
{
    /// <summary>
    /// 设置窗口：只放「本机偏好」和路径入口，不重复安装时逐次选择的组件。
    /// 版式参照 iOS 的分组列表：卡片圆角、组标题在卡片外、行内「标题 + 说明」、控件靠右。
    /// U 盘模式可指定主库所在盘；本地模式只扫描游戏目录，忽略所有外部库。
    /// </summary>
    internal sealed class SettingsForm : Form
    {
        private readonly MainForm owner;
        private Panel content, footer;
        private Segmented segTab;             // 顶栏大选项卡
        private Panel[] pages;                // 每页一个滚动容器，一页一屏
        private int curPage;
        private Segmented segSkin, segLang, segName;
        private Toggle tglMotion;
        private ComboBox cboGame;
        private Label lblKeyState;
        private Label lblUpd;                 // 程序更新：当前版本 / 检查结果
        private FlatButton btnUpdCheck, btnUpdNow;
        private Toggle chkUpd;
        private UpdateInfo foundUpdate;       // 已经查到的新版本（null = 没有）
        private Toggle chkSteam, chkGb;
        private Toggle chkAutoSync;
        private TextBox txtApiKey;
        private FlatButton btnGameBrowse, btnGameFind, btnSave;
        private FlatButton btnImport;
        private Label lblGameState, lblCfg, lblLog, lblLogUse;
        private bool syncing = true;

        /// <summary>自测用：模拟在设置窗口里点「外观」分段（走真实的点击 + SelectedIndexChanged 路径）。</summary>
        internal void PreviewAppearance(ThemeMode m)
        {
            syncing = false;
            segSkin.PickIndex((int)m);
        }

        internal bool WantReduceMotion { get { return tglMotion != null && tglMotion.Checked; } }
        /// <summary>true = 用包内 addoninfo 的标题当显示名；false = 用 vpk 文件名。</summary>
        internal bool WantNameByTitle { get { return segName != null && segName.SelectedIndex == 1; } }

        /// <summary>输入框里的游戏根目录（已去空格和尾部反斜杠）。空串表示用户没填。</summary>
        internal string WantGameRoot
        {
            get
            {
                if (cboGame == null) return "";
                string s = cboGame.Text.Trim().Trim('"').TrimEnd('\\');
                return s;
            }
        }

        /// <summary>设计像素换算：100% 下原样返回，高 DPI 下按缩放比放大。</summary>
        private static int S(int v) { return Dpi.S(v); }

        public SettingsForm(MainForm owner)
        {
            long tOpen = Environment.TickCount;
            SuspendLayout();
            this.owner = owner;

            Text = Lang.S("设置 · L4D2 MOD 管理工具");
            Theme.UseDpi(this);
            // 内容比一屏还高（1080p 笔记本 + 任务栏就放不下 1052）：按屏幕高度收口并开滚动，
            // 以前固定 1012 高，底部的「程序更新」和保存按钮直接被屏幕切掉一半。
            const int wantH = 1052;
            int maxH = Dpi.Un(Screen.PrimaryScreen.WorkingArea.Height - Dpi.S(72));
            int h = Math.Min(wantH, Math.Max(520, maxH));
            ClientSize = Dpi.Sz(620, h);
            Font = Theme.UI;
            BackColor = Theme.Bg;
            ForeColor = Theme.Ink;
            // 自绘窗框（跟主窗口一套做法）：系统那条老式对话框标题栏去掉，右上角自己给一个关闭键。
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            DoubleBuffered = true;

            content = new Panel();
            content.SetBounds(0, S(48), ClientSize.Width, Math.Max(S(120), ClientSize.Height - S(128)));
            content.BackColor = Theme.Bg;
            content.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            Controls.Add(content);

            // 顶栏大选项卡：六张卡片竖着堆一屏多，滚起来还互相挤（说明被截、按钮挤出卡片都是这么来的）。
            // 改成四页，一页一屏、各管一摊，翻页代替滚动。
            segTab = new Segmented();
            segTab.Items = new string[] { Lang.S("常规"), Lang.S("目录与来源"), Lang.S("诊断与更新"), Lang.S("关于") };
            segTab.SetBounds(S(20), S(2), Math.Max(S(240), content.Width - S(40)), S(34));
            segTab.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            segTab.SelectedIndexChanged += delegate { ShowPage(segTab.SelectedIndex); };
            content.Controls.Add(segTab);

            pages = new Panel[4];
            for (int i = 0; i < pages.Length; i++)
            {
                Panel pg = new Panel();
                pg.SetBounds(0, S(44), content.Width, Math.Max(S(80), content.Height - S(44)));
                pg.AutoScroll = true;
                pg.BackColor = Theme.Bg;
                pg.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
                pg.Visible = (i == 0);
                content.Controls.Add(pg);
                pages[i] = pg;
            }
            curPage = 0;

            Label title = new Label();
            title.Text = Lang.S("设置");
            title.SetBounds(S(20), S(16), S(300), S(32));
            title.Font = Theme.H1;
            title.ForeColor = Theme.Ink;
            title.BackColor = Color.Transparent;
            Controls.Add(title);

            // 无边框后要自己补三件事：关闭键、拖动、投影
            CaptionButton capClose = new CaptionButton();
            capClose.Button = CaptionButton.Kind.Close;
            capClose.SetBounds(ClientSize.Width - S(44), 0, S(44), S(30));
            capClose.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(capClose);
            capClose.BringToFront();
            Resize += delegate
            {
                capClose.Left = ClientSize.Width - capClose.Width;
                title.Width = Math.Max(120, ClientSize.Width - title.Left - capClose.Width);
            };
            title.MouseDown += delegate(object s2, MouseEventArgs e2)
            {
                if (e2.Button == MouseButtons.Left) Native.DragMove(Handle);
            };
            MouseDown += delegate(object s2, MouseEventArgs e2)
            {
                if (e2.Button == MouseButtons.Left && e2.Y < Dpi.S(44)) Native.DragMove(Handle);
            };
            Shown += delegate { Native.AddShadow(Handle); };

            ShowPage(0);
            BuildGeneral();
            ShowPage(1);
            BuildGameDir();
            BuildWorkshop();
            ShowPage(2);
            BuildDiagnostics();
            BuildUpdate();
            ShowPage(3);
            BuildAbout();
            ShowPage(0);
            BuildFooter();

            // 选项卡把内容拆成四页后，最高的那一页也才 380 上下：窗口跟着最高的那页收口，
            // 不再留一屏半的空白等人去滚。
            int needBottom = 0;
            for (int pi = 0; pi < pages.Length; pi++)
            {
                foreach (Control pc in pages[pi].Controls)
                {
                    if (pc.Bottom > needBottom) needBottom = pc.Bottom;
                }
            }
            if (needBottom > 0)
            {
                int fitH = Math.Max(Dpi.S(480), Math.Min(ClientSize.Height, Dpi.S(48) + Dpi.S(44) + needBottom + Dpi.S(12) + Dpi.S(80)));
                if (fitH != ClientSize.Height) ClientSize = new Size(ClientSize.Width, fitH);
            }

            syncing = false;
            UpdateGameState();

            ResumeLayout(false);
            PerformLayout();
            Core.Log("INFO", "设置窗口构建完成 " + (Environment.TickCount - tOpen) + " ms");
            Load += delegate { Theme.ApplyChrome(this); };
            Shown += delegate
            {
                long tShow = Environment.TickCount;
                Theme.ApplyChrome(this);
                Theme.DeepNative(this);
                Core.Log("INFO", "设置窗口显示(深绘)完成 " + (Environment.TickCount - tShow) + " ms；距点击 " + (Environment.TickCount - tOpen) + " ms");
            };
        }

        /// <summary>自检用：翻到第 i 页（走和鼠标点一样的事件路径），好逐页截图。
        /// 滑块是缓动动画（15ms 一帧、0.4 系数），以前翻完立刻截，截到的是「内容已是新页、
        /// 滑块还停在上页」的半路帧 —— 四张图里滑块位置全对不上。这里等它停稳再返回。</summary>
        internal void ShowTabForTest(int i)
        {
            if (segTab == null) return;
            segTab.PickIndex(i);
            Application.DoEvents();
            PerformLayout();
            Application.DoEvents();
            for (int g = 0; g < 60 && segTab.Animating; g++)
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(10);
            }
        }

        /// <summary>自检用：作者卡现在到底是什么样（昵称 + 头像有没有真的载入）。</summary>
        internal string AuthorState()
        {
            string n = (lblAuthorName == null ? "(无控件)" : lblAuthorName.Text);
            string a = (picAuthor != null && picAuthor.Image != null) ? "头像已载入" : "头像未载入";
            return n + " · " + a;
        }

        internal string LayoutProblem()
        {
            if (content == null || footer == null || AcceptButton == null || CancelButton == null) return "设置页容器未初始化";
            Control accept = AcceptButton as Control, cancel = CancelButton as Control;
            if (accept == null || cancel == null) return "保存/取消控件无效";
            if (pages == null || pages.Length < 2 || segTab == null) return "设置页没有顶栏选项卡";
            if (content.Bottom > footer.Top) return "设置正文被固定页脚遮住";
            if (footer.Bottom > ClientSize.Height) return "设置页脚跑出窗口（客户区 " + ClientSize + "，页脚 " + footer.Bounds + "）";
            if (accept.Parent != footer || cancel.Parent != footer) return "保存/取消没有固定在页脚";
            if (accept.Bottom > footer.ClientSize.Height || cancel.Bottom > footer.ClientSize.Height)
                return "保存/取消超出页脚";
            for (int pi = 0; pi < pages.Length; pi++)
            {
                Panel pg = pages[pi];
                if (!pg.AutoScroll) return "选项卡第 " + (pi + 1) + " 页不能滚动";
                if (pg.Bottom > footer.Top) return "选项卡第 " + (pi + 1) + " 页伸到页脚下面";
                foreach (Control c in pg.Controls)
                {
                    Card card = c as Card;
                    if (card == null) continue;
                    // 一页一屏是这次改选项卡的目的：卡片底边越过页底就说明又得靠滚动，直接报出来。
                    // 矮屏（最小 520 高）本来就允许页内滚动，那时候不算错。
                    if (pg.Height >= 400 && card.Bottom > pg.Height - 4)
                        return "选项卡第 " + (pi + 1) + " 页内容超过一屏：卡底 " + card.Bottom + " / 页高 " + pg.Height;
                    foreach (Control k in card.Controls)
                    {
                        if (k.Left < 0 || k.Right > card.Width - 8)
                            return "设置卡片内控件越右边界：" + k.GetType().Name + " right=" + k.Right + " / 卡宽 " + card.Width;
                        if (k.Bottom > card.Height - 4)
                            return "设置卡片内控件越下边界：" + k.GetType().Name + " bottom=" + k.Bottom + " / 卡高 " + card.Height;
                    }
                }
            }
            return null;
        }

        // ---------------------------------------------------------- 版式零件

        /// <summary>分组卡片（1204：卡片上方那行灰字标题已经删掉 —— 每页一两个，字的下半截被 16px 的标签框切掉一点；卡片位置与间距都不动）。</summary>
        private Card AddGroup(int top, int height)
        {
            Panel host = pages[curPage];
            Card card = new Card();
            card.SetBounds(Dpi.S(20), Dpi.S(top + 18), ClientSize.Width - Dpi.S(40), Dpi.S(height));
            host.Controls.Add(card);
            return card;
        }

        /// <summary>翻页：只切可见性，各页的控件都还活着（开关状态、输入框里的字不丢）。</summary>
        /// <summary>自检用：语言自检要逐页截图，别让测试代码去摸私有页签。</summary>
        internal void ShowPageForTest(int i) { ShowPage(i); }

        private void ShowPage(int i)
        {
            if (pages == null || pages.Length == 0) return;
            i = Math.Max(0, Math.Min(i, pages.Length - 1));
            curPage = i;
            for (int k = 0; k < pages.Length; k++) pages[k].Visible = (k == i);
            if (segTab != null && segTab.SelectedIndex != i) segTab.SelectedIndex = i;
        }

        private Label RowTitle(Control parent, string text, int x, int y, int w)
        {
            Label l = new Label();
            l.Text = text;
            l.SetBounds(Dpi.S(x), Dpi.S(y), Dpi.S(w), Dpi.S(18));
            l.Font = Theme.RowTitle;
            l.ForeColor = Theme.Ink;
            Theme.Dress(l);
            l.ForeColor = Theme.Ink;
            parent.Controls.Add(l);
            return l;
        }

        private Label RowNote(Control parent, string text, int x, int y, int w, int h = 16)
        {
            Label l = new Label();
            l.Text = text;
            l.SetBounds(Dpi.S(x), Dpi.S(y), Dpi.S(w), Dpi.S(h));
            l.Font = Theme.UISmall;
            l.ForeColor = Theme.Ink3;
            l.BackColor = Color.Transparent;
            l.AutoEllipsis = true;
            parent.Controls.Add(l);
            return l;
        }

        private FlatButton SoftButton(Control parent, string text, int x, int y, int w, int h)
        {
            FlatButton b = new FlatButton();
            b.Text = Lang.S(text);        // 小按钮都从这里出，文案统一过一遍语言层
            b.Soft = true;
            b.SetBounds(Dpi.S(x), Dpi.S(y), Dpi.S(w), Dpi.S(h));
            parent.Controls.Add(b);
            return b;
        }

        // ---------------------------------------------------------- 分组

        private void BuildGeneral()
        {
            Card s = AddGroup(0, 232);

            RowTitle(s, Lang.S("减少动态效果"), 16, 8, 220);
            RowNote(s, Lang.S("关掉按钮与状态切换的过渡，低配机器更轻快"), 16, 28, 320);

            tglMotion = new Toggle();
            tglMotion.SetBounds(S(520), S(16), S(44), S(28));
            tglMotion.Checked = Core.Cfg.ReduceMotion;
            s.Controls.Add(tglMotion);

            s.Separate(64);

            // 外观＝三套深色底盘（石墨 / 蓝黑 / 暖黑）。点了立刻换、立刻落盘：
            // 不跟「保存设置」走 —— 点完看到颜色变了、关掉又变回去，会当成 bug。
            RowTitle(s, Lang.S("外观"), 16, 72, 220);
            // 宽度必须压在控件左边界（332）之内：Label 是「透明」背景，实际会把卡片底色重画一遍，
            // 只要框够宽压到右边的分段控件，就会把那一段连同字一起盖掉（2026-11-27 用户实测到「石墨」被挡）。
            RowNote(s, Lang.S("三套深色底盘，选了立即生效；浅色已移除"), 16, 92, 300);

            segSkin = new Segmented();
            segSkin.Items = new string[] { Lang.S("石墨"), Lang.S("蓝黑"), Lang.S("暖黑") };
            segSkin.SetBounds(S(332), S(76), S(232), S(32));
            segSkin.SelectedIndex = (int)Theme.Mode;
            segSkin.SelectedIndexChanged += delegate
            {
                if (syncing) return;
                Theme.SetMode((ThemeMode)segSkin.SelectedIndex);
                Theme.ApplyToOpenForms();
                try
                {
                    Core.Cfg.Appearance = Theme.ModeKey;
                    Core.SaveConfig();
                    Core.Log("INFO", "设置：外观→" + Theme.ModeLabel);
                }
                catch { }
            };
            s.Controls.Add(segSkin);
            segSkin.BringToFront();   // 同一行里还有标题/说明两个 Label，控件必须压在它们上面

            s.Separate(116);

            // 语言：和外观一样「点了就生效」，但它必须重建界面（控件文案是构造时定下的），
            // 所以这里只落配置 + 打标记，由主窗口关掉自己、Program 那边重建一次。
            RowTitle(s, Lang.S("语言 / Language"), 16, 124, 240);
            RowNote(s, Lang.S("切换后界面立即重建，其它设置不会丢"), 16, 144, 300);

            segLang = new Segmented();
            segLang.Items = new string[] { "中文", "English" };
            segLang.SetBounds(S(332), S(128), S(232), S(32));
            segLang.SelectedIndex = Lang.IsEn ? 1 : 0;
            segLang.SelectedIndexChanged += delegate
            {
                if (syncing) return;
                string want = segLang.SelectedIndex == 1 ? Lang.EN : Lang.ZH;
                if (string.Equals(Core.Cfg.Lang, want, StringComparison.OrdinalIgnoreCase)) return;
                Lang.Set(want);
                Core.Log("INFO", "设置：界面语言→" + (Lang.IsEn ? "English" : "中文"));
                if (owner != null) owner.RequestLangRestart();
            };
            s.Controls.Add(segLang);

            s.Separate(168);

            // MOD 名称：只影响显示和搜索，一个文件都不动。两种来源库里都现成：
            //   文件名 = vpk 原名；标题 = 包内 addoninfo 的 AddonTitle（工坊名那种）。
            RowTitle(s, Lang.S("MOD 名称"), 16, 176, 220);
            RowNote(s, Lang.S("文件名 = vpk 原名；标题 = 包内 addoninfo 的名字"), 16, 196, 300);

            segName = new Segmented();
            segName.Items = new string[] { Lang.S("文件名"), Lang.S("标题") };
            segName.SetBounds(S(332), S(184), S(232), S(32));
            segName.SelectedIndex = Core.Cfg.NameByTitle ? 1 : 0;
            segName.SelectedIndexChanged += delegate
            {
                bool want = segName.SelectedIndex == 1;
                if (want == Core.Cfg.NameByTitle) return;
                Core.Cfg.NameByTitle = want;
                Core.SaveConfig();
                Core.Log("INFO", "设置：MOD 名称→" + (want ? "包内标题" : "文件名"));
                if (owner != null) { owner.RebuildViews(); owner.RefreshMods(); }
            };
            s.Controls.Add(segName);
        }

        /// <summary>只读提示：留空时把「自动会用到哪个目录」写出来，填了就报里面有没有组件包。</summary>


        /// <summary>
        /// 游戏目录：两种模式共用。U 盘模式决定装到哪，本地模式还额外决定扫哪里，
        /// 所以单独成组，不再只藏在主界面顶部那一行。
        /// </summary>
        private void BuildGameDir()
        {
            Card s = AddGroup(0, 186);

            RowTitle(s, Lang.S("游戏根目录"), 16, 8, 200);

            cboGame = new ComboBox();
            cboGame.SetBounds(S(16), S(32), S(348), S(28));
            cboGame.DropDownStyle = ComboBoxStyle.DropDown;
            Theme.Dress(cboGame);
            cboGame.Text = Core.Cfg.GameRoot;
            cboGame.TextChanged += delegate { if (!syncing) UpdateGameState(); };
            s.Controls.Add(cboGame);

            btnGameBrowse = SoftButton(s, "浏览…", 376, 32, 76, 28);
            btnGameBrowse.Click += delegate { BrowseGameRoot(); };

            btnGameFind = SoftButton(s, "自动找", 456, 32, 86, 28);
            btnGameFind.Click += delegate { FindGameRoot(); };

            s.Separate(64);

            lblGameState = new Label();
            lblGameState.SetBounds(S(16), S(72), S(548), S(16));
            lblGameState.Font = Theme.UISmall;
            lblGameState.AutoEllipsis = true;
            s.Controls.Add(lblGameState);

            RowNote(s, Lang.S("选里面有 left4dead2.exe 的那一层；本地模式只扫这里的 left4dead2\\addons。"), 16, 88, 548);

            // 启动回填：扫完库后按 addons + addonlist.txt 把勾选对回来。
            // 原来挂在「程序更新」卡片里，那颗开关跟更新一点关系没有，看着就像放错了地方 —— 挪到它描述的对象旁边。
            chkAutoSync = new Toggle();
            chkAutoSync.Caption = Lang.S("启动时按 addonlist 自动回填勾选");
            int syncW = Dpi.S(44 + 8) + TextRenderer.MeasureText(chkAutoSync.Caption, Theme.UISmall).Width;
            chkAutoSync.SetBounds(S(16), S(112), syncW, S(24));
            chkAutoSync.Checked = Core.Cfg.AutoSync;
            chkAutoSync.CheckedChanged += delegate { Core.Cfg.AutoSync = chkAutoSync.Checked; Core.SaveConfig(); };
            s.Controls.Add(chkAutoSync);

            // 从「诊断」页挪过来：导入是往里放东西，不是诊断。
            btnImport = SoftButton(s, Lang.S("导入压缩包…"), 16, 148, 128, 28);
            btnImport.Click += delegate { ImportFromDialog(); };
        }

        /// <summary>
        /// 工坊用哪条路：填了 key 走 api.steampowered.com（不经过被墙的网页），留空保持原来的网页路由。
        /// 这一栏是唯一一个「用户要自己弄」的设置，所以旁边必须写清怎么拿 key。
        /// </summary>
        private void BuildWorkshop()
        {
            Card s = AddGroup(196, 176);

            // 左：Steam 工坊 + key
            RowTitle(s, Lang.S("Steam 创意工坊"), 16, 8, 250);
            // 2026-12-02：原生 CheckBox 在深色下是系统蓝勾 + 浅色方框，和全站开关两套语言。
            // 上面已经有「Steam 创意工坊」这个标题，勾选框那句「启用」是重复的，直接换成开关。
            chkSteam = new Toggle();
            chkSteam.SetBounds(S(16), S(30), S(44), S(24));
            chkSteam.Checked = Core.Cfg.SteamEnabled;
            s.Controls.Add(chkSteam);

            RowNote(s, Lang.S("全站搜索必须填 key；不填只能按 ID / 合集导入"), 16, 56, 268, 40);

            txtApiKey = new TextBox();
            txtApiKey.SetBounds(S(16), S(104), S(168), S(26));
            txtApiKey.BorderStyle = BorderStyle.FixedSingle;
            txtApiKey.Font = Theme.UI;
            txtApiKey.Text = Core.Cfg.WsApiKey ?? "";
            Theme.Dress(txtApiKey);
            // 无边框输入框和卡片同色，空着的时候整行看着像不存在（错位感有一半来自这里）：垫一档底色
            txtApiKey.BackColor = Theme.SurfaceAlt;
            s.Controls.Add(txtApiKey);

            FlatButton help = SoftButton(s, Lang.S("怎么拿 key"), 192, 104, 76, 26);
            help.Click += delegate { ShowApiKeyHelp(); };

            lblKeyState = new Label();
            lblKeyState.SetBounds(S(16), S(138), S(268), S(18));
            lblKeyState.Font = Theme.UISmall;
            lblKeyState.ForeColor = Theme.Ink3;
            lblKeyState.AutoEllipsis = true;
            s.Controls.Add(lblKeyState);
            UpdateKeyState();

            // 右：GameBanana
            RowTitle(s, Lang.S("GameBanana"), 292, 8, 250);
            chkGb = new Toggle();
            chkGb.SetBounds(S(292), S(30), S(44), S(24));
            chkGb.Checked = Sources.IsEnabled("gb");
            s.Controls.Add(chkGb);

            RowNote(s, Lang.S("第三方站点，非 Steam 生态；L4D2 约 1800 个 MOD。默认关闭，Steam 不通时可当兜底"), 292, 56, 268, 40);

        }

        /// <summary>
        /// 「怎么拿 key」：开向导，一步一步走完再把 key 交回输入框。
        /// 真正落盘仍归「保存设置」—— 向导不另开一处写配置的地方。
        /// </summary>
        private void ShowApiKeyHelp()
        {
            using (KeyGuideForm w = new KeyGuideForm(txtApiKey == null ? "" : txtApiKey.Text.Trim()))
            {
                if (w.ShowDialog(this) != DialogResult.OK) return;
                if (txtApiKey != null)
                {
                    txtApiKey.Text = w.Key;
                    txtApiKey.SelectionStart = txtApiKey.Text.Length;
                    txtApiKey.SelectionLength = 0;
                }
                UpdateKeyState();
            }
        }

        /// <summary>key 那一行状态：填没填、API 现在通不通。</summary>
        private void UpdateKeyState()
        {
            if (lblKeyState == null) return;
            try
            {
                bool hasKey = (Core.Cfg.WsApiKey ?? "").Trim().Length > 0;
                string api = WsNet.ApiOffline ? "API 最近失败过" : "API 可用";
                lblKeyState.Text = (hasKey ? "key：已填（可全站搜）" : "key：未填（只能按 ID/合集导入）") + "　·　" + api;
            }
            catch { lblKeyState.Text = ""; }
        }

        internal bool WantSteamEnabled { get { return chkSteam != null && chkSteam.Checked; } }
        internal bool WantGbEnabled { get { return chkGb != null && chkGb.Checked; } }
        internal string WantApiKey { get { return txtApiKey == null ? "" : txtApiKey.Text.Trim(); } }

        private void BuildDiagnostics()
        {
            Card s = AddGroup(0, 162);

            lblCfg = new Label();
            lblCfg.SetBounds(S(16), S(8), S(548), S(16));
            lblCfg.Font = Theme.UISmall;
            lblCfg.ForeColor = Theme.Ink2;
            lblCfg.AutoEllipsis = true;
            lblCfg.Text = Lang.F("配置：{0}", Core.CfgPath);
            s.Controls.Add(lblCfg);

            lblLog = new Label();
            lblLog.SetBounds(S(16), S(28), S(548), S(16));
            lblLog.Font = Theme.UISmall;
            lblLog.ForeColor = Theme.Ink2;
            lblLog.AutoEllipsis = true;
            lblLog.Text = Lang.F("记录与缓存：{0}", Core.LogDir);
            s.Controls.Add(lblLog);

            // 这一行是「让它可见」：程序写的东西平时藏在 %APPDATA% 里，谁也不翻。
            // 把文件数和占用摆出来，再写清几天前的会自动清掉。
            lblLogUse = new Label();
            lblLogUse.SetBounds(S(16), S(48), S(548), S(16));
            lblLogUse.Font = Theme.UISmall;
            lblLogUse.ForeColor = Theme.Ink3;
            lblLogUse.AutoEllipsis = true;
            s.Controls.Add(lblLogUse);

            // 组件包目录（L4N / Skeeto / MQCam / dxvk）属于便携版：本地版不往游戏里复制任何东西，
            // 这一栏在本地版里没有意义，整块去掉。
            s.Separate(48);

            // 12-07 精简：原来 8 个按钮挤三行。配置和记录现在是同一个目录 → 合一个入口；
            // 导入压缩包属于「目录与来源」页；「恢复默认位置」在记录目录禁止指盘根之后已无意义。
            FlatButton openCfg = SoftButton(s, Lang.S("打开配置目录"), 16, 78, 124, 28);
            openCfg.Click += delegate { OpenConfigFolder(); };

            FlatButton env = SoftButton(s, Lang.S("系统自检"), 148, 78, 88, 28);
            env.Click += delegate { if (owner != null) owner.ShowEnv(); };

            FlatButton lines = SoftButton(s, Lang.S("测试工坊连接"), 16, 114, 124, 28);
            lines.Click += delegate { TestLines(); };

            FlatButton covers = SoftButton(s, Lang.S("重新抓封面"), 148, 114, 96, 28);
            covers.Click += delegate { BackfillCovers(); };

            FlatButton pick = SoftButton(s, Lang.S("改缓存位置…"), 252, 114, 112, 28);
            pick.Click += delegate { ChangeDataDir(); };

            RefreshDataLine();
        }

        /// <summary>记录目录那一行：路径 + 现在占多少。程序自己写的东西也要能一眼看见有多少。</summary>
        private void RefreshDataLine()
        {
            if (lblLog == null) return;
            lblLog.Text = Lang.F("记录与缓存：{0}", Core.LogDir);
            if (lblLogUse == null) return;

            // 以前这里在 UI 线程上用 Directory.GetFiles(..., AllDirectories) 把整棵目录树数一遍。
            // 记录目录一旦被指到盘根（这台机器就是 S:\，一块 3.4 TB、147 万个文件的游戏盘），
            // 每点一次「设置」都得先数完这 147 万个文件，窗口才肯出来 —— 所以必然卡，卡多久取决于硬盘。
            // 现在：只数本程序自己写在这一层的东西，而且丢到后台线程数；窗口先出来，数字随后填。
            string dir = Core.LogDir;
            lblLogUse.Text = Lang.S("正在数…");
            System.Threading.Thread t = new System.Threading.Thread(delegate()
            {
                long bytes = 0;
                int n = 0;
                bool capped = false;
                try
                {
                    foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly))
                    {
                        string low = Path.GetFileName(f).ToLowerInvariant();
                        bool mine = low.StartsWith("log-") || low.StartsWith("guide-")
                                    || low.StartsWith("selftest") || low.EndsWith(".part")
                                    || string.Equals(low, "guide-seen.txt", StringComparison.Ordinal);
                        if (!mine) continue;
                        try { bytes += new FileInfo(f).Length; n++; } catch { }
                        if (n >= 50000) { capped = true; break; }
                    }
                    string thumbs = Path.Combine(dir, "thumbs");
                    if (!capped && Directory.Exists(thumbs))
                    {
                        foreach (string f in Directory.EnumerateFiles(thumbs, "*", SearchOption.TopDirectoryOnly))
                        {
                            try { bytes += new FileInfo(f).Length; n++; } catch { }
                            if (n >= 50000) { capped = true; break; }
                        }
                    }
                }
                catch { }
                string txt = capped
                    ? Lang.F("5 万个以上 / {0} 以上　·　7 天前的日志和自检截图会自动清掉", Core.Human(bytes))
                    : Lang.F("{0} 个文件 / {1}　·　7 天前的日志和自检截图会自动清掉", n, Core.Human(bytes));
                try
                {
                    if (IsDisposed || !IsHandleCreated) return;
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (lblLogUse != null && !lblLogUse.IsDisposed) lblLogUse.Text = txt;
                    });
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void ChangeDataDir()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = Lang.S("选一个放日志与缓存的地方（U 盘或固定盘都行，别选会被系统清空的临时目录）");
                if (d.ShowDialog(this) != DialogResult.OK) return;
                ApplyDataDir(d.SelectedPath);
            }
        }

        /// <summary>
        /// 换记录目录：先复制，再把「旧的删不删」交给用户点头 —— 程序不自己删用户看得见的东西。
        /// </summary>
        private void ApplyDataDir(string path)
        {
            string old = Core.LogDir;
            string msg;
            string copied;
            bool ok;
            Cursor = Cursors.WaitCursor;
            try { ok = Core.SetDataDir(path, out msg, out copied); }
            finally { Cursor = Cursors.Default; }
            RefreshDataLine();
            if (!ok)
            {
                MessageBox.Show(this, msg, Lang.S("换记录目录"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (string.Equals(old.TrimEnd('\\'), Core.LogDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, msg, Lang.S("换记录目录"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string q = Lang.F("记录与缓存现在在：\r\n{0}\r\n\r\n搬过去 {1}。旧位置这份还留着：\r\n{2}\r\n\r\n现在把旧位置里「程序自己的文件」清掉？\r\n（只清日志、截图、缩略图缓存；那个目录里别的文件一个都不动）", Core.LogDir, copied, old);
            if (MessageBox.Show(this, q, Lang.S("换记录目录"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            try
            {
                int gone = Core.DeleteOwnData(old);
                Core.Log("INFO", "旧记录目录里的程序文件已清掉 " + gone + " 项（别人的文件没动）: " + old);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, Lang.F("旧目录没删干净（可能还有文件在用）：{0}", ex.Message), Lang.S("换记录目录"));
            }
            RefreshDataLine();
        }
        /// <summary>补封面：库里带工坊 ID 的 vpk，能安全写进去的把封面写进包，写不进的退回旁边放图。</summary>
        private void BackfillCovers()
        {
            lblCfg.Text = Lang.S("正在补封面…");
            System.Threading.Thread t = new System.Threading.Thread(delegate()
            {
                int failed = 0;
                int ok = 0;
                try { ok = Workshop.BackfillCovers(delegate(string s) { }, out failed); } catch { }
                BeginInvoke((MethodInvoker)delegate()
                {
                    lblCfg.Text = Lang.F("配置：{0}", Core.CfgPath);
                    MessageBox.Show(this, Lang.F("补封面完成：写进 vpk {0} 个，跳过 {1} 个。\r\n\r\n跳过的是多卷/带 preload 的包（重写有风险），仍用旁边的同名图片。", ok, failed),
                        Lang.S("补封面"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        /// <summary>
        /// 工坊线路实测：三类真实地址 ×（直连 + 每个前置域名）逐格测一遍，给出一张表。
        /// 以前只测「三根线通不通」——可最拖时间的是「通、但选中了最慢的域名」，单条探测根本看不出来。
        /// </summary>
        private void TestLines()
        {
            lblCfg.Text = Lang.S("正在测线路…");
            lblCfg.ForeColor = Theme.Ink2;
            System.Threading.Thread t = new System.Threading.Thread(delegate()
            {
                string body;
                try { body = Workshop.MatrixText(); }
                catch (Exception ex) { body = Lang.F("探测失败：{0}", ex.Message); }
                BeginInvoke((MethodInvoker)delegate()
                {
                    lblCfg.Text = Lang.F("配置：{0}", Core.CfgPath);
                    ShowTextWindow(Lang.S("工坊线路实测"), body);
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        /// <summary>等宽字体显示一段可复制的长文本。矩阵按列对齐，比例字体看着会散，所以固定 Consolas。</summary>
        private void ShowTextWindow(string title, string body)
        {
            using (Form win = new Form())
            {
                win.Text = title;
                win.StartPosition = FormStartPosition.CenterParent;
                win.MinimumSize = new Size(560, 360);
                win.Size = new Size(840, 620);
                win.ShowInTaskbar = false;

                Button copy = new Button();
                copy.Text = Lang.S("复制");
                copy.Dock = DockStyle.Bottom;
                copy.Height = Dpi.S(34);
                copy.Click += delegate
                {
                    try { Clipboard.SetText(body); } catch { }
                };
                win.Controls.Add(copy);

                TextBox view = new TextBox();
                view.Multiline = true;
                view.ReadOnly = true;
                view.WordWrap = false;
                view.ScrollBars = ScrollBars.Both;
                view.Font = Theme.Mono;
                view.Dock = DockStyle.Fill;
                view.Text = body.Replace("\r\n", "\n").Replace("\n", "\r\n");
                win.Controls.Add(view);
                win.ShowDialog(this);
            }
        }

        /// <summary>把 vpk / 压缩包里的 vpk 搬进 addons，然后重扫一遍让树认出来。</summary>
        private void ImportFromDialog()
        {
            if (owner == null) return;
            string addons;
            try { addons = Core.GameAddonsDir(); }
            catch (Exception ex) { MessageBox.Show(this, "先指定游戏目录。\r\n\r\n" + ex.Message, Text); return; }
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = Lang.S("选要导入的包或 vpk");
                d.Filter = "压缩包或 vpk|*.vpk;*.zip;*.rar;*.7z|所有文件|*.*";
                d.Multiselect = true;
                if (d.ShowDialog(this) != DialogResult.OK) return;
                int added, skipped;
                List<string> errs;
                string msg = Catalog.ImportTo(d.FileNames, addons, out added, out skipped, out errs);
                Core.Log(added > 0 ? "OK" : "WARN", "导入压缩包: " + msg.Replace("\r\n", " / "));
                MessageBox.Show(this, msg, Lang.S("导入结果"));
                if (added > 0) owner.RescanMods();
            }
        }

        // 安装选项整块已删除：严格校验 / 跳过·覆盖重装 / 换整套 都是复制或切换时代的开关，
        // 本地版只把勾选写成 addonlist 的 1/0，这三项都没意义。

        // ---------------------------------------------------------- 作者与仓库

        private PictureBox picAuthor;
        private Label lblAuthorName, lblAuthorNote, lblAuthorLink, lblRepoLink;

        private const string AuthorMid = "301514985";
        private const string AuthorPage = "https://space.bilibili.com/301514985";
        private const string AuthorCardApi = "https://api.bilibili.com/x/web-interface/card?mid=301514985";
        private const string AuthorUa = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) L4D2Setup/2.53";
        private const string RepoPage = "https://github.com/Yzy10086-l4d2/l4d2-mod-manager-local";
        private const string QqGroup = "273943977";
        private Label lblQq;                    // 「Q 群」那一行：点一下把群号复制走

        /// <summary>
        /// 「作者与仓库」：B 站头像 + 昵称（后台抓，接口不通就用缓存或兜底名）+ GitHub 地址。
        /// 三处都能点，点了交给系统浏览器 —— 窗口里不嵌浏览器（WebView2 已否决，IE 内核打不开 B 站）。
        /// </summary>
        private void BuildAbout()
        {
            Card s = AddGroup(0, 208);

            RowTitle(s, Lang.S("作者"), 16, 8, 200);

            picAuthor = new PictureBox();
            picAuthor.SetBounds(S(16), S(32), S(48), S(48));
            picAuthor.SizeMode = PictureBoxSizeMode.Zoom;
            picAuthor.BackColor = Theme.SurfaceAlt;
            picAuthor.Cursor = Cursors.Hand;
            picAuthor.Click += delegate { OpenUrl(AuthorPage); };
            s.Controls.Add(picAuthor);

            lblAuthorName = new Label();
            lblAuthorName.Text = "金毛脆脆鲨Dio";        // 兜底名：头像接口不通时也不留一块空
            lblAuthorName.SetBounds(S(76), S(34), S(300), S(20));
            lblAuthorName.Font = Theme.UIBold;
            lblAuthorName.ForeColor = Theme.Ink;
            lblAuthorName.BackColor = Color.Transparent;
            lblAuthorName.Cursor = Cursors.Hand;
            lblAuthorName.Click += delegate { OpenUrl(AuthorPage); };
            s.Controls.Add(lblAuthorName);

            lblAuthorNote = new Label();
            lblAuthorNote.Text = Lang.S("点头像或昵称打开 B 站主页");
            lblAuthorNote.SetBounds(S(76), S(55), S(320), S(16));
            lblAuthorNote.Font = Theme.UISmall;
            lblAuthorNote.ForeColor = Theme.Ink3;
            lblAuthorNote.BackColor = Color.Transparent;
            s.Controls.Add(lblAuthorNote);

            lblAuthorLink = new Label();
            lblAuthorLink.Text = "space.bilibili.com/301514985";
            lblAuthorLink.SetBounds(S(76), S(73), S(360), S(16));
            lblAuthorLink.Font = Theme.UISmall;
            lblAuthorLink.ForeColor = Theme.Accent;
            lblAuthorLink.BackColor = Color.Transparent;
            lblAuthorLink.Cursor = Cursors.Hand;
            lblAuthorLink.Click += delegate { OpenUrl(AuthorPage); };
            s.Controls.Add(lblAuthorLink);

            s.Separate(102);

            RowTitle(s, Lang.S("GitHub 仓库"), 16, 110, 240);

            lblRepoLink = new Label();
            lblRepoLink.Text = "github.com/Yzy10086-l4d2/l4d2-mod-manager-local";
            lblRepoLink.SetBounds(S(16), S(132), S(520), S(16));
            lblRepoLink.Font = Theme.UISmall;
            lblRepoLink.ForeColor = Theme.Accent;
            lblRepoLink.BackColor = Color.Transparent;
            lblRepoLink.Cursor = Cursors.Hand;
            lblRepoLink.Click += delegate { OpenUrl(RepoPage); };
            s.Controls.Add(lblRepoLink);

            // 12-04：GitHub 底下那行「版本 … 源码、更新日志、问题反馈都在这个仓库」删掉（用户不要这行小字），
            // 位置换成联系方式：Q 群号点一下复制。
            s.Separate(152);
            RowTitle(s, Lang.S("Q 群"), 16, 160, 120);

            lblQq = new Label();
            lblQq.Text = QqGroup;
            lblQq.SetBounds(S(16), S(182), S(520), S(18));
            lblQq.Font = Theme.UISmall;
            lblQq.ForeColor = Theme.Accent;
            lblQq.BackColor = Color.Transparent;
            lblQq.Cursor = Cursors.Hand;
            lblQq.Click += delegate { CopyQq(); };
            s.Controls.Add(lblQq);

            LoadAuthorCard();

            // 新手引导入口（2026-12-04）：引导是独立窗口，这里只负责叫它一声，
            // 讲什么、怎么翻页都在 Guide.cs 里，改引导不用动设置窗口。
            Card gd = AddGroup(238, 76);   // 作者卡 18..226，留 12 间距，别压上去
            RowTitle(gd, Lang.S("怎么玩 MOD"), 16, 8, 300);
            RowNote(gd, Lang.S("4 件事：为什么用本工具 / 搬订阅 / 填 key / 两张测试图"), 16, 28, 430);
            FlatButton bgd = SoftButton(gd, "再看一遍", 460, 16, 104, 30);
            bgd.Click += delegate { using (GuideForm g1 = new GuideForm(owner)) g1.ShowDialog(this); };
        }

        /// <summary>点「Q 群」那行：把群号复制到剪贴板，文案改一下再改回来（没有提示框，不打断）。</summary>
        private void CopyQq()
        {
            try
            {
                Clipboard.SetText(QqGroup);
                if (lblQq == null) return;
                lblQq.Text = QqGroup + Lang.S("（已复制，去 QQ 粘贴搜索）");
                System.Windows.Forms.Timer back = new System.Windows.Forms.Timer();
                back.Interval = 1800;
                back.Tick += delegate
                {
                    back.Stop();
                    back.Dispose();
                    if (lblQq != null && !lblQq.IsDisposed) lblQq.Text = QqGroup;
                };
                back.Start();
            }
            catch (Exception ex) { Core.Log("WARN", "复制 Q 群号失败: " + ex.Message); }
        }

        /// <summary>先吃本地缓存（秒出），再后台刷一遍接口；一路失败就停在兜底名和底色块上。</summary>
        private void LoadAuthorCard()
        {
            string facePath = Path.Combine(Core.LogDir, "作者头像_" + AuthorMid + ".img");
            string namePath = Path.Combine(Core.LogDir, "作者昵称_" + AuthorMid + ".txt");
            try
            {
                if (File.Exists(namePath))
                {
                    string n = File.ReadAllText(namePath, Encoding.UTF8).Trim();
                    if (n.Length > 0 && lblAuthorName != null) lblAuthorName.Text = n;
                }
                if (File.Exists(facePath))
                {
                    byte[] cached = File.ReadAllBytes(facePath);
                    if (cached != null && cached.Length > 64) SetAuthorFace(cached);
                }
            }
            catch { }

            Thread t = new Thread(delegate()
            {
                byte[] raw = null;
                try { raw = WsNet.GetBytes(AuthorCardApi, AuthorUa, 9000); } catch { }
                if (raw == null || raw.Length < 32) return;
                string json = "";
                try { json = Encoding.UTF8.GetString(raw); } catch { return; }
                string name = Pick(json, "\"name\":\"([^\"]+)\",\"approve\"");
                string face = Pick(json, "\"face\":\"(https:[^\"]+)\"");
                byte[] img = null;
                if (face.Length > 0) { try { img = WsNet.GetBytes(face, AuthorUa, 9000); } catch { } }
                if (name.Length > 0) { try { File.WriteAllText(namePath, name, Encoding.UTF8); } catch { } }
                if (img != null && img.Length > 64) { try { File.WriteAllBytes(facePath, img); } catch { } }
                try
                {
                    BeginInvoke((MethodInvoker)delegate()
                    {
                        if (name.Length > 0 && lblAuthorName != null) lblAuthorName.Text = name;
                        if (img != null && img.Length > 64) SetAuthorFace(img);
                    });
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        /// <summary>头像画成 48×48 圆角方块：直角的方照片跟圆角卡片摆一起会显脏。</summary>
        private void SetAuthorFace(byte[] bytes)
        {
            if (picAuthor == null || bytes == null) return;
            try
            {
                Image img;
                using (MemoryStream ms = new MemoryStream(bytes))
                using (Image src = Image.FromStream(ms))
                    img = WsThumb.Flatten(src, src.Width, src.Height);   // 单帧副本：流关掉、图后续重绘都不受影响
                picAuthor.Image = img;
                picAuthor.Region = new Region(Theme.Round(new Rectangle(0, 0, picAuthor.Width, picAuthor.Height), Dpi.S(10)));
            }
            catch { }
        }

        /// <summary>从接口原样文本里抠一个字段，找不到给空串，不抛。</summary>
        private static string Pick(string s, string pattern)
        {
            try
            {
                System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(s ?? "", pattern);
                return m.Success ? m.Groups[1].Value : "";
            }
            catch { return ""; }
        }

        private static void OpenUrl(string url)
        {
            try { Process.Start(url); } catch { }
        }

        /// <summary>
        /// 12-08：自绘窗框 + 分页容器下，Anchor 的自动重排实测靠不住 ——
        /// 把窗口从构造时的高度拉到 620×520，页脚和正文仍留在旧位置（layoutself 一直红）。
        /// 改成尺寸一变就自己摆一遍，公式与构造时完全一致，不改变默认外观。
        /// </summary>
        private void RelayoutChrome()
        {
            if (footer != null)
            {
                int fh = Math.Min(Dpi.S(80), Math.Max(0, ClientSize.Height));
                footer.SetBounds(0, ClientSize.Height - fh, ClientSize.Width, fh);
            }
            if (content != null)
                content.SetBounds(0, S(48), ClientSize.Width, Math.Max(S(120), ClientSize.Height - S(128)));
        }

        protected override void OnClientSizeChanged(EventArgs e)
        {
            base.OnClientSizeChanged(e);
            RelayoutChrome();
        }

        private void BuildFooter()
        {
            footer = new Panel();
            footer.SetBounds(0, ClientSize.Height - S(80), ClientSize.Width, S(80));
            footer.BackColor = Theme.Bg;
            footer.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            Controls.Add(footer);

            Panel rule = new Panel();
            rule.SetBounds(S(20), 0, ClientSize.Width - S(40), 1);
            rule.BackColor = Theme.Line;
            rule.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            footer.Controls.Add(rule);

            Label note = new Label();
            note.Text = Lang.S("保存后立即生效，不改已经装进游戏的文件。");
            note.SetBounds(S(20), S(14), Math.Max(S(120), ClientSize.Width - S(260)), S(20));
            note.Font = Theme.UISmall;
            note.ForeColor = Theme.Ink3;
            note.BackColor = Color.Transparent;
            note.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            footer.Controls.Add(note);

            FlatButton cancel = new FlatButton();
            cancel.Text = Lang.S("取消");
            cancel.Plain = true;
            cancel.SetBounds(ClientSize.Width - S(212), S(34), S(88), S(32));
            cancel.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            cancel.DialogResult = DialogResult.Cancel;
            footer.Controls.Add(cancel);

            btnSave = new FlatButton();
            btnSave.Text = Lang.S("保存设置");
            btnSave.SetBounds(ClientSize.Width - S(116), S(34), S(96), S(32));
            btnSave.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnSave.Primary = true;
            btnSave.DialogResult = DialogResult.OK;
            // 校验放进点击里：以前是「先关窗、再在 ShowSettings 里发现路径不对」，
            // 用户填的东西跟着窗口一起没了，只能重新打开重填一遍。
            btnSave.Click += delegate
            {
                string err = ValidateBeforeSave();
                if (err == null) return;
                MessageBox.Show(this, err, "设置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                DialogResult = DialogResult.None;      // 关键：不让窗口关掉
            };
            footer.Controls.Add(btnSave);

            AcceptButton = btnSave;
            CancelButton = cancel;
        }

        /// <summary>保存前就地校验：返回 null = 可以存；否则是要弹给用户的提示。</summary>
        private string ValidateBeforeSave()
        {
            // 留空 = 不改：没填就保存不该把原来能用的游戏目录清掉
            string game = WantGameRoot;
            if (game.Length > 0 && !Core.TestGame(game))
                return "这个目录里没有 left4dead2.exe，设置没有保存：\r\n" + game;
            return null;
        }

        // ---------------------------------------------------------- 游戏目录

        private void UpdateGameState()
        {
            if (lblGameState == null) return;
            string root = WantGameRoot;
            if (root.Length == 0)
            {
                bool hasOld = Core.TestGame(Core.Cfg.GameRoot ?? "");
                lblGameState.ForeColor = hasOld ? Theme.Ink3 : Theme.Accent;
                lblGameState.Text = hasOld
                    ? "未填写：保存时保持当前目录不变"
                    : "未设置：安装前必须先指定游戏根目录";
            }
            else if (Core.TestGame(root))
            {
                lblGameState.ForeColor = Theme.Ok;
                lblGameState.Text = Lang.S("已识别：left4dead2.exe 在里面，可以扫描和安装");
            }
            else
            {
                lblGameState.ForeColor = Theme.Accent;
                lblGameState.Text = Lang.S("没认出：这一层找不到 left4dead2.exe");
            }
        }

        private void BrowseGameRoot()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = "选游戏根目录（里面有 left4dead2.exe 的那个文件夹）";
                string cur = WantGameRoot;
                if (cur.Length > 0 && Directory.Exists(cur)) d.SelectedPath = cur;
                if (d.ShowDialog(this) != DialogResult.OK) return;
                cboGame.Text = d.SelectedPath.TrimEnd('\\');
                cboGame.SelectionStart = cboGame.Text.Length;
                cboGame.SelectionLength = 0;
            }
        }

        private void FindGameRoot()
        {
            List<string> found = Core.FindGames();
            if (found == null || found.Count == 0)
            {
                lblGameState.ForeColor = Theme.Accent;
                lblGameState.Text = Lang.S("没自动找到游戏，请用「浏览…」手动选");
                return;
            }
            cboGame.Text = found[0];
            if (found.Count > 1)
            {
                lblGameState.ForeColor = Theme.Warn;
                lblGameState.Text = "找到 " + found.Count + " 个，已填第一个；不对就点「浏览…」改";
            }
        }





        /// <summary>选盘时只认常见的库目录，不整盘递归；找不到就让用户明确选文件夹。</summary>





        private void OpenConfigFolder()
        {
            try
            {
                if (File.Exists(Core.CfgPath))
                    Process.Start("explorer.exe", "/select,\"" + Core.CfgPath + "\"");
                else
                    OpenFolder(Core.CfgDir);
            }
            catch (Exception ex)
            {
                MessageBox.Show("打不开配置文件夹：" + ex.Message, "设置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static void OpenFolder(string dir)
        {
            try
            {
                if (!string.IsNullOrEmpty(dir)) Process.Start("explorer.exe", dir);
            }
            catch { }
        }

        internal string LayoutDump()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("设置窗口客户区: " + ClientSize.Width + " x " + ClientSize.Height);
            sb.AppendLine("本地版：只看游戏目录 addons，没有主库");
            sb.AppendLine("游戏目录: " + (WantGameRoot.Length == 0 ? "(未填)" : WantGameRoot));
            sb.AppendLine("游戏目录有效: " + Core.TestGame(WantGameRoot));
            sb.AppendLine("减少动效: " + (WantReduceMotion ? "开" : "关"));
            sb.AppendLine("MOD 名称: " + (WantNameByTitle ? "包内标题" : "文件名"));
            sb.AppendLine("外观: " + Theme.ModeLabel);
            sb.AppendLine("附加库目录: " + (Core.Cfg.ModDirs == null ? 0 : Core.Cfg.ModDirs.Count) + " 个");
            sb.AppendLine("配置路径: " + Core.CfgPath);
            sb.AppendLine("日志路径: " + Core.LogDir);
            sb.AppendLine("程序版本: " + AppUpdate.Current);
            return sb.ToString();
        }

        // ---------------------------------------------------------- 程序更新

        /// <summary>
        /// 「程序更新」一栏：查 GitHub 的 latest，查到就在这一栏里直接升级。
        /// 只换 exe，不碰配置和 MOD 库 —— 所以更新对用户就是「换一个文件」。
        /// </summary>
        private void BuildUpdate()
        {
            Card s = AddGroup(172, 104);

            lblUpd = new Label();
            lblUpd.SetBounds(S(16), S(8), S(548), S(16));
            lblUpd.Font = Theme.UISmall;
            lblUpd.ForeColor = Theme.Ink2;
            lblUpd.AutoEllipsis = true;
            lblUpd.Text = Lang.F("当前版本 {0} · 还没检查", AppUpdate.Current);
            s.Controls.Add(lblUpd);

            btnUpdCheck = SoftButton(s, Lang.S("检查更新"), 16, 30, 96, 28);
            btnUpdCheck.Click += delegate { CheckUpdateClicked(); };

            btnUpdNow = SoftButton(s, Lang.S("立即更新"), 120, 30, 96, 28);
            btnUpdNow.Visible = false;
            btnUpdNow.Click += delegate { ApplyUpdateClicked(); };

            chkUpd = new Toggle();
            chkUpd.Caption = Lang.S("启动时检查更新（只查，不自动装）");
            int updW = Dpi.S(44 + 8) + TextRenderer.MeasureText(chkUpd.Caption, Theme.UISmall).Width;
            chkUpd.SetBounds(S(16), S(66), updW, S(24));
            chkUpd.Checked = Core.Cfg.UpdateCheck;
            chkUpd.CheckedChanged += delegate { Core.Cfg.UpdateCheck = chkUpd.Checked; Core.SaveConfig(); };
            s.Controls.Add(chkUpd);


            foundUpdate = owner == null ? null : owner.PendingUpdate;
            if (foundUpdate != null) ShowFound(foundUpdate);
        }

        private void ShowFound(UpdateInfo u)
        {
            if (lblUpd == null) return;
            lblUpd.Text = Lang.F("发现新版本 {0}（当前 {1}）", u.Version, AppUpdate.Current);
            lblUpd.ForeColor = Theme.Ok;
            if (btnUpdNow != null) btnUpdNow.Visible = true;
        }

        private void CheckUpdateClicked()
        {
            if (btnUpdCheck == null) return;
            btnUpdCheck.Enabled = false;
            btnUpdNow.Visible = false;
            lblUpd.ForeColor = Theme.Ink2;
            lblUpd.Text = Lang.S("正在检查更新…");
            System.Threading.Thread t = new System.Threading.Thread(delegate()
            {
                UpdateInfo u = AppUpdate.Check(8000);
                BeginInvoke((MethodInvoker)delegate()
                {
                    btnUpdCheck.Enabled = true;
                    if (u == null)
                    {
                        lblUpd.Text = Lang.S("查不到新版本（没网 / 还没发过 Release），稍后再试");
                        return;
                    }
                    if (!AppUpdate.Newer(AppUpdate.Current, u.Version))
                    {
                        lblUpd.Text = Lang.F("已是最新版本 {0}", AppUpdate.Current);
                        lblUpd.ForeColor = Theme.Ok;
                        return;
                    }
                    foundUpdate = u;
                    ShowFound(u);
                    if (owner != null) owner.SetPendingUpdate(u);      // 顶栏按钮跟着变成「有新版本」
                    Core.Log("INFO", "发现新版本 " + u.Version + "（当前 " + AppUpdate.Current + "）");
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        private void ApplyUpdateClicked()
        {
            UpdateInfo u = foundUpdate;
            if (u == null || btnUpdNow == null) return;
            if (MessageBox.Show(this,
                Lang.F("下载并安装 v{0}？\r\n\r\n装好会自动重启，配置和 MOD 库都不受影响。", u.Version),
                Lang.S("程序更新"), MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;

            btnUpdNow.Enabled = false;
            btnUpdCheck.Enabled = false;
            lblUpd.ForeColor = Theme.Ink2;
            lblUpd.Text = Lang.S("正在下载…");
            System.Threading.Thread t = new System.Threading.Thread(delegate()
            {
                string err = AppUpdate.Apply(u, delegate(int p)
                {
                    BeginInvoke((MethodInvoker)delegate()
                    {
                        if (lblUpd != null) lblUpd.Text = Lang.F("正在下载… {0}%", p);
                    });
                });
                BeginInvoke((MethodInvoker)delegate()
                {
                    if (lblUpd == null) return;
                    if (err != null)
                    {
                        lblUpd.Text = Lang.S("更新失败：") + err;
                        lblUpd.ForeColor = Theme.Warn;
                        btnUpdNow.Enabled = true;
                        btnUpdCheck.Enabled = true;
                        Core.Log("FAIL", "更新失败: " + err);
                        MessageBox.Show(this, err, Lang.S("更新失败"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    lblUpd.Text = Lang.F("已装好 {0}，正在重启…", u.Version);
                    Core.Log("OK", "已更新到 " + u.Version + "，重启");
                    if (!AppUpdate.RestartSelf())
                    {
                        lblUpd.Text = Lang.S("已装好，请手动重启程序");
                        return;
                    }
                    Application.Exit();
                });
            });
            t.IsBackground = true;
            t.Start();
        }
    }

    public partial class MainForm
    {
        /// <summary>自测：把设置窗口放到屏幕外渲染一张，检查布局和当前值。不会保存任何设置。</summary>
        internal void UiTestSettings()
        {
            using (SettingsForm f = new SettingsForm(this))
            {
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new Point(-4000, -4000);
                f.Show();
                Application.DoEvents();
                f.PerformLayout();
                Application.DoEvents();

                // 设置窗口整窗比屏幕还高（1052），Shot() 走 PrintWindow 时屏幕外的底部会抓成空白；
                // 这里用 DrawToBitmap：它按逻辑内容画，能看到"到底排到哪、有没有互相压"。
                Size full = f.Size;
                using (Bitmap bmp = new Bitmap(full.Width, full.Height))
                {
                    f.DrawToBitmap(bmp, new Rectangle(0, 0, full.Width, full.Height));
                    bmp.Save(Path.Combine(Core.LogDir, "uitest_settings.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
                File.WriteAllText(Path.Combine(Core.LogDir, "uitest_settings.txt"), f.LayoutDump(), new UTF8Encoding(true));

                // 四页选项卡各拍一张：哪一页排版坏了都逃不掉。
                for (int ti = 0; ti < 4; ti++)
                {
                    f.ShowTabForTest(ti);
                    using (Bitmap bt = new Bitmap(full.Width, full.Height))
                    {
                        f.DrawToBitmap(bt, new Rectangle(0, 0, full.Width, full.Height));
                        bt.Save(Path.Combine(Core.LogDir, "uitest_settings_tab" + ti + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
                f.ShowTabForTest(0);
                Core.Log("INFO", "SETTINGS 作者卡：" + f.AuthorState());
                Core.Log("INFO", "SETTINGS 设置窗口自测完成");
            }
        }

        /// <summary>
        /// 自测：开着设置窗口连续切外观（浅→深→跟随→深→浅），每一步都渲染一张图。
        /// 切换过程中任何异常都记进日志，返回失败条数。
        /// </summary>
        internal int UiTestTheme()
        {
            int bad = 0;
            // 三套底盘轮流切，每一步都要真的换过去
            ThemeMode[] seq = new ThemeMode[]
            {
                ThemeMode.Graphite, ThemeMode.Blue, ThemeMode.Warm
            };
            using (SettingsForm f = new SettingsForm(this))
            {
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new Point(-4000, -4000);
                f.Show();
                Application.DoEvents();
                for (int i = 0; i < seq.Length; i++)
                {
                    try
                    {
                        Theme.SetMode(seq[i]);
                        Theme.ApplyToOpenForms();
                        Application.DoEvents();
                        PerformLayout();
                        f.PerformLayout();
                        Application.DoEvents();

                        string tag = "theme" + i + "_" + Theme.ModeLabel;
                        Size fs = f.Size;
                        using (Bitmap b = new Bitmap(fs.Width, fs.Height))
                        {
                            f.DrawToBitmap(b, new Rectangle(0, 0, fs.Width, fs.Height));
                            b.Save(Path.Combine(Core.LogDir, tag + "_settings.png"), System.Drawing.Imaging.ImageFormat.Png);
                        }
                        Size ms = Size;
                        using (Bitmap b = new Bitmap(ms.Width, ms.Height))
                        {
                            DrawToBitmap(b, new Rectangle(0, 0, ms.Width, ms.Height));
                            b.Save(Path.Combine(Core.LogDir, tag + "_main.png"), System.Drawing.Imaging.ImageFormat.Png);
                        }
                        if (Theme.Mode != seq[i]) { bad++; Core.Log("FAIL", "THEME " + i + " 请求 " + seq[i] + " 后底盘没换过去"); }
                        Core.Log("INFO", "THEME " + i + " → " + Theme.ModeLabel);
                    }
                    catch (Exception ex)
                    {
                        bad++;
                        Core.Log("FAIL", "THEME 切换失败 " + seq[i] + ": " + ex);
                    }
                }
            }
            Theme.SetMode(Theme.Parse(Core.Cfg.Appearance));
            Theme.ApplyToOpenForms();
            Core.Log("OK", "THEME 自测结束：失败 " + bad + " 条");
            return bad;
        }

        private void ShowSettings()
        {
            bool oldMotion = Core.Cfg.ReduceMotion;
            string oldGame = Core.Cfg.GameRoot ?? "";

            using (SettingsForm f = new SettingsForm(this))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;

                bool newMotion = f.WantReduceMotion;
                string newGame = f.WantGameRoot;

                // 留空 = 不改：避免没填就点保存，把原来能用的游戏目录清掉
                if (newGame.Length > 0 && !Core.TestGame(newGame))
                {
                    MessageBox.Show("这个目录里没有 left4dead2.exe，设置没有保存：\r\n" + newGame, "设置",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                bool gameChanged = newGame.Length > 0
                    && !string.Equals(newGame.TrimEnd('\\'), oldGame.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

                if (gameChanged)
                {
                    Core.Cfg.GameRoot = newGame;
                    Core.SaveConfig();
                    SetGameRootText(newGame);
                    Core.Log("OK", "设置：游戏目录→" + newGame);
                }

                // 安装选项整块已经删掉，这里不再有要写的开关

                if (newMotion != oldMotion)
                {
                    Core.Cfg.ReduceMotion = newMotion;
                    Core.SaveConfig();
                    Core.Log("INFO", newMotion ? "设置：已关闭轻量动效" : "设置：已开启轻量动效");
                }

                // MOD 名称：显示名是渲染时现取的，所以改完只重建视图，不重扫库
                if (f.WantNameByTitle != Core.Cfg.NameByTitle)
                {
                    Core.Cfg.NameByTitle = f.WantNameByTitle;
                    Core.SaveConfig();
                    Core.Log("INFO", "设置：MOD 名称→" + (Core.Cfg.NameByTitle ? "包内标题" : "文件名"));
                    RebuildViews();
                    RefreshMods();          // 主列表的显示名在这一层，树重建不会带着它变
                }

                // 外观在对话框里已经实时套上去了，这里只负责落配置
                if (!string.Equals(Core.Cfg.Appearance, Theme.ModeKey, StringComparison.OrdinalIgnoreCase))
                {
                    Core.Cfg.Appearance = Theme.ModeKey;
                    Core.SaveConfig();
                    Core.Log("INFO", "设置：外观→" + Theme.ModeLabel);
                }

                // 来源开关：Steam（配置项）+ key + GameBanana（写回来源.ini 的 enabled）
                if (f.WantSteamEnabled != Core.Cfg.SteamEnabled)
                {
                    Core.Cfg.SteamEnabled = f.WantSteamEnabled;
                    Core.SaveConfig();
                    Core.Log("INFO", "设置：Steam 来源" + (Core.Cfg.SteamEnabled ? "开" : "关"));
                }
                string newKey = f.WantApiKey;
                if (!string.Equals(newKey, Core.Cfg.WsApiKey ?? "", StringComparison.Ordinal))
                {
                    Core.Cfg.WsApiKey = newKey;
                    Core.SaveConfig();
                    WsNet.Retry();
                    Core.Log("INFO", "设置：Steam API key " + (newKey.Length > 0 ? "已填（" + newKey.Length + " 位）" : "已清空"));
                }
                bool gbWant = f.WantGbEnabled;
                if (gbWant != Sources.IsEnabled("gb"))
                {
                    Sources.SetEnabled("gb", gbWant);
                    Core.Log("INFO", "设置：GameBanana 来源" + (gbWant ? "开" : "关"));
                }



                if (gameChanged) ReloadLibrary("正在按新的游戏目录重扫…");
            }
        }

        /// <summary>设置窗口改了游戏目录后，同步界面使用的目录，别让装机还按旧路径。</summary>
        private void SetGameRootText(string root)
        {
            gameRoot = root ?? "";
            ProbeWritable(gameRoot);
            QueuePrecheck();
            UpdateBrandLine();          // 顶栏那行「当前游戏目录」跟着换
        }

        /// <summary>
        /// 顶栏第二行：游戏名 + 已装数量 + 版本号。
        /// 数量走 ReadGameNow —— 和左栏「游戏现状」、方案树同一个来源（游戏 addons 里认到的 MOD）。
        /// 游戏目录不占这一行（太长，一进来就挤掉标题），改放悬停提示里；点这一行仍然进设置。
        /// </summary>
        internal void UpdateBrandLine()
        {
            if (lblBrandSub == null || lblBrandSub.IsDisposed) return;
            string root = (Core.Cfg == null || Core.Cfg.GameRoot == null) ? "" : Core.Cfg.GameRoot.Trim();
            string text = Lang.S("Left 4 Dead 2");
            int installed = ReadGameNow().Installed;
            // 一个也没读到（还没扫完 / 目录没配）就只留游戏名，别挂个「0 个已装」吓人
            if (installed > 0) text += " · " + installed + " 个已装";
            if (root.Length == 0) text += Lang.S("　·　还没选游戏目录");
            // 版本号：系统标题栏撤掉后，界面上得有地方能看到现在跑的是哪一版
            Version v0 = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            text += Lang.S("　·　v") + v0.Major + "." + v0.Minor + (v0.Build > 0 ? "." + v0.Build : "");
            lblBrandSub.Text = text;
            if (tips != null)
                tips.SetToolTip(lblBrandSub,
                    (root.Length == 0 ? Lang.S("还没选游戏目录。") : root + "\r\n") + Lang.S("点一下进设置改。"));
        }

        /// <summary>主库或模式变更后重扫。extra 为空时状态文案由调用场景决定。</summary>
        private void ReloadLibrary(string extra)
        {
            SetBusy(true);
            SetStatus(extra ?? "正在按新的 MOD 主库重扫…");
            lblStatus.ForeColor = Theme.Ink2;
            bar.Style = ProgressBarStyle.Marquee;

            Thread th = new Thread(delegate()
            {
                string err = null;
                try { Core.ScanMods(); }
                catch (Exception ex) { err = ex.Message; Core.Log("FAIL", "切换主库后重扫失败: " + ex.Message); }
                SafeBeginInvoke(delegate()
                {
                    SetBusy(false);
                    bar.Style = ProgressBarStyle.Blocks;
                    RefreshMods();
                    RefreshConflicts(true);
                    if (treeView != null) treeView.Rebuild();
                    SetStatus(err == null ? "就绪" : "主库已切换，但重扫失败；请看日志");
                    if (err == null) lblStatus.ForeColor = Theme.Ink2;
                });
            });
            th.IsBackground = true;
            th.Start();
        }
    }

    /// <summary>
    /// 「怎么拿 Steam API key」向导：把这件唯一要用户自己动手的事拆成 5 步，
    /// 一路「下一步」走完，和新手机开机引导同一个节奏 —— 一屏只讲一件事，随时看到还剩几步。
    ///
    /// 为什么值得单独一个窗口：原来是一整段 MessageBox 文字，用户得边读边切浏览器、
    /// 再自己找回输入框；这里把「为什么需要」「去哪拿」「填什么」「粘进来验一下」
    /// 收进同一条路径，最后一步把 key 原样交回设置窗口，落盘仍由「保存设置」负责。
    /// </summary>
    internal sealed class KeyGuideForm : Form
    {
        private const int Steps = 5;
        private const int Pad = 28;      // 左/右内边距，与设置窗口同一档
        private const int W = 520;
        private const int Ht = 520;

        private int step;
        private Label lblTitle, lblStep, lblHint, lblResult;
        private Panel[] bar = new Panel[Steps];
        private FlatButton btnBack, btnNext, btnOpen, btnTest;
        private TextBox txtKey;
        private bool testing;

        /// <summary>向导里填的 key（已去首尾空格）。调用方负责把它塞回设置窗口。</summary>
        internal string Key { get { return txtKey == null ? "" : txtKey.Text.Trim(); } }

        /// <summary>设计像素换算：100% 下原样返回，高 DPI 下按缩放比放大。</summary>
        private static int S(int v) { return Dpi.S(v); }

        public KeyGuideForm(string current)
        {
            Theme.UseDpi(this);
            Text = Lang.S("怎么拿 Steam API key");
            ClientSize = Dpi.Sz(W, Ht);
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
            lblTitle.SetBounds(S(Pad), S(24), S(W - Pad * 2 - 44), S(32));   // 右边让出关闭键的位置
            lblTitle.Font = Theme.H1;
            Theme.Dress(lblTitle);
            lblTitle.ForeColor = Theme.Ink;
            Controls.Add(lblTitle);

            lblStep = new Label();
            lblStep.SetBounds(S(Pad), S(60), S(300), S(16));
            lblStep.Font = Theme.UISmall;
            Theme.Dress(lblStep);
            lblStep.ForeColor = Theme.Ink3;
            Controls.Add(lblStep);

            // 进度：5 小段。走过的填 Accent，没走的填 Line —— 一眼知道还差几步。
            int segW = S((W - Pad * 2 - (Steps - 1) * 6) / Steps);
            for (int i = 0; i < Steps; i++)
            {
                bar[i] = new Panel();
                bar[i].SetBounds(S(Pad) + i * (segW + S(6)), S(82), segW, S(4));
                bar[i].BackColor = Theme.Line;
                Controls.Add(bar[i]);
            }

            lblHint = new Label();
            lblHint.SetBounds(S(Pad), S(104), S(W - Pad * 2), S(200));
            lblHint.Font = Theme.UI;
            Theme.Dress(lblHint);
            lblHint.ForeColor = Theme.Ink2;
            Controls.Add(lblHint);

            // 第 2 步：打开申请页
            btnOpen = new FlatButton();
            btnOpen.Text = Lang.S("打开申请页");
            btnOpen.Soft = true;
            btnOpen.SetBounds(S(Pad), S(312), S(132), Theme.H);
            btnOpen.Click += delegate { OpenPage(); };
            Controls.Add(btnOpen);

            // 第 4 步：粘 key + 实测
            txtKey = new TextBox();
            txtKey.SetBounds(S(Pad), S(312), S(300), S(26));
            txtKey.BorderStyle = BorderStyle.FixedSingle;
            txtKey.Font = Theme.UI;
            txtKey.Text = current == null ? "" : current;
            Theme.Dress(txtKey);
            Controls.Add(txtKey);

            btnTest = new FlatButton();
            btnTest.Text = Lang.S("测试一下");
            btnTest.Soft = true;
            btnTest.SetBounds(S(Pad + 312), S(312), S(100), S(26));
            btnTest.Click += delegate { RunTest(); };
            Controls.Add(btnTest);

            lblResult = new Label();
            lblResult.SetBounds(S(Pad), S(348), S(W - Pad * 2), S(44));
            lblResult.Font = Theme.UISmall;
            Theme.Dress(lblResult);
            lblResult.ForeColor = Theme.Ink3;
            Controls.Add(lblResult);

            btnBack = new FlatButton();
            btnBack.Text = Lang.S("上一步");
            btnBack.SetBounds(S(Pad), S(464), S(84), Theme.H);
            btnBack.Click += delegate { if (step > 0) ShowStep(step - 1); };
            Controls.Add(btnBack);

            btnNext = new FlatButton();
            btnNext.Text = Lang.S("下一步");
            btnNext.Primary = true;
            btnNext.SetBounds(S(W - Pad - 112), S(464), S(112), Theme.H);
            btnNext.Click += delegate { Next(); };
            Controls.Add(btnNext);

            AcceptButton = btnNext;
            KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
            };
            Load += delegate { Theme.ApplyChrome(this); };
            Shown += delegate { Theme.ApplyChrome(this); Theme.DeepNative(this); };


            ShowStep(0);
        }

        /// <summary>画某一屏：标题 / 正文 / 该屏专属控件 / 进度条 / 按钮文案，一处改完。</summary>
        private void ShowStep(int i)
        {
            step = i;
            bool isOpen = i == 1, isPaste = i == 3;
            btnOpen.Visible = isOpen;
            txtKey.Visible = isPaste;
            btnTest.Visible = isPaste;
            lblResult.Visible = isPaste && lblResult.Text.Length > 0;
            btnBack.Visible = i > 0;
            btnNext.Text = Lang.S(i == Steps - 1 ? "完成" : (i == 0 ? "开始" : "下一步"));
            lblStep.Text = Lang.F("第 {0} 步 · 共 {1} 步", i + 1, Steps);
            for (int k = 0; k < Steps; k++) bar[k].BackColor = k <= i ? Theme.Accent : Theme.Line;

            switch (i)
            {
                case 0:
                    lblTitle.Text = Lang.S("为什么需要这个 key");
                    lblHint.Text =
                        Lang.S("全站搜索走的是 Steam 官方接口，它要求每个用户自己申请一个 key。") + "\r\n\r\n" +
                        Lang.S("不填也能用：按 MOD ID 搜索、粘贴合集链接导入，照样能装。") + "\r\n\r\n" +
                        Lang.S("key 只写进你这台机器的配置文件，不会上传到任何地方。");
                    break;
                case 1:
                    lblTitle.Text = Lang.S("第一步 · 打开申请页");
                    lblHint.Text =
                        Lang.S("在浏览器里打开下面这个页面，用你的 Steam 账号登录：") + "\r\n\r\n" +
                        "https://steamcommunity.com/dev/apikey\r\n\r\n" +
                        Lang.S("打不开的话：用 Steam 客户端自带的浏览器，或者手机开流量打开，再把 key 抄过来。");
                    break;
                case 2:
                    lblTitle.Text = Lang.S("第二步 · 页面上怎么填");
                    lblHint.Text =
                        Lang.S("· 域名那一栏随便写，例如 l4d2local —— 它只是个标记，不影响使用") + "\r\n\r\n" +
                        Lang.S("· 勾上同意条款，点「注册」") + "\r\n\r\n" +
                        Lang.S("· 页面会显示一串 32 位的字母加数字，这就是 key") + "\r\n\r\n" +
                        Lang.S("看到之后先点一次「复制」，下一步粘进来。");
                    break;
                case 3:
                    lblTitle.Text = Lang.S("第三步 · 粘进来");
                    lblHint.Text =
                        Lang.S("把复制到的 key 粘到下面，点「测试一下」确认能用。") + "\r\n\r\n" +
                        Lang.S("测试只查两件事：这台机器连不连得上 Steam 接口、这个 key 认不认。");
                    break;
                default:
                    lblTitle.Text = Lang.S("完成了");
                    lblHint.Text =
                        Lang.S("点「完成」，key 会填进设置窗口的输入框。") + "\r\n\r\n" +
                        Lang.S("记得再点一次「保存设置」—— 只有那一步才真正写进配置文件。");
                    break;
            }
        }

        private void Next()
        {
            if (step == 3)
            {
                if (Key.Length == 0)
                {
                    ShowResult(Lang.S("还没粘 key。拿不到也没关系：直接关掉这个窗口，以后在设置里补。"), false);
                    return;
                }
                if (Key.Length < 20)
                {
                    ShowResult(Lang.S("这串太短了，key 是 32 位 —— 多半没复制全，回去再复制一次。"), false);
                    return;
                }
            }
            if (step >= Steps - 1) { DialogResult = DialogResult.OK; Close(); return; }
            ShowStep(step + 1);
        }

        private void OpenPage()
        {
            try { Process.Start("https://steamcommunity.com/dev/apikey"); }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, Lang.S("打不开浏览器"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>实测放后台线程：接口慢的时候窗口不能卡成假死，按钮置灰就够说明它在跑。</summary>
        private void RunTest()
        {
            if (testing) return;
            string key = Key;
            if (key.Length < 20)
            {
                ShowResult(Lang.S("先粘上完整的 key（32 位）再测。"), false);
                return;
            }

            testing = true;
            btnTest.Enabled = false;
            ShowResult(Lang.S("正在测试…"), true);

            Thread th = new Thread(delegate()
            {
                string why = "";
                try { why = Workshop.TestApiKey(key); }
                catch (Exception ex) { why = ex.Message; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate()
                    {
                        testing = false;
                        btnTest.Enabled = true;
                        if (why.Length == 0) ShowResult(Lang.S("能用：这个 key 通过了 Steam 接口的验证。"), true);
                        else ShowResult(why, false);
                    });
                }
                catch { }
            });
            th.IsBackground = true;
            th.Start();
        }

        private void ShowResult(string text, bool ok)
        {
            if (lblResult == null) return;
            lblResult.Text = text;
            lblResult.ForeColor = ok ? Theme.Ok : Theme.Warn;
            if (step == 3) lblResult.Visible = true;
        }
    }
}
