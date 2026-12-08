using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace Installer
{
    /// <summary>
    /// 「我的下载」页（2026-11-30）：从独立窗口并进工坊窗口，整页切换。
    /// 左边列表整块自绘（原生 ListView 的行高/可视区跟自绘打架，3 条只画出 2 条），
    /// 右边大封面 + 进度 + 操作。状态只有一个来源：WsState。
    /// </summary>
    internal sealed class DownloadsPage : Panel
    {
        private sealed class RowCanvas : Panel
        {
            private readonly DownloadsPage page;
            public RowCanvas(DownloadsPage p)
            {
                page = p;
                DoubleBuffered = true;
                BackColor = Theme.Bg;
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            }
            protected override void OnPaint(PaintEventArgs e) { page.PaintRows(e.Graphics); }
            protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); page.ClickRows(e.Location); }
            protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); page.HoverRows(e.Location); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); page.LeaveRows(); }
            protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); page.WheelRows(e.Delta); }
        }

        private readonly MainForm owner;
        private readonly RowCanvas rows = null;
        private readonly List<WsDownload> data = new List<WsDownload>();
        private readonly List<int> levelOf = new List<int>();   // 每行的缩进级别 / 行高 / 顶部 y
        private readonly List<int> hOf = new List<int>();
        private readonly List<int> yOf = new List<int>();
        private readonly Dictionary<string, Image> covers = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        // 12-08：以前这个字典只增不删，而且存的是原尺寸副本 —— 一张 4K 封面就是 30 MB 常驻，
        // 翻几十个 MOD 内存就上去了，关掉下载页也不还。现在统一压到显示够用的尺寸再缓存，
        // 并且只留最近 CoverMax 张，超出按「最久没用」丢引用。
        private readonly List<string> coverOrder = new List<string>();   // LRU 顺序，末尾最新
        private const int CoverMax = 60;
        private const int CoverW = 480;
        private const int CoverH = 270;
        private int selIndex = -1;
        private readonly HoverGate gate;   // 悬停确认：停稳约 220ms 才换右栏详情（2026-12-08）
        private readonly List<WsState.Info> rowState = new List<WsState.Info>();  // 每行状态：BuildRows 算一次，绘制只读，滚动时不再碰磁盘
        private volatile bool dirty;                   // 有新的下载记录变动待刷新
        private System.Windows.Forms.Timer drip;       // 合并刷新的节流定时器
        private System.Windows.Forms.Timer barAnim;    // 进度条追帧：把 300ms 一跳的分段补成平滑推进
        private int barTarget;
        private int scroll;

        private readonly FlatButton btnFAll = new FlatButton();
        private readonly FlatButton btnFDown = new FlatButton();
        private readonly FlatButton btnFDone = new FlatButton();
        private readonly FlatButton btnFBad = new FlatButton();
        private readonly FlatButton btnFFav = new FlatButton();
        private string filter = "all";
        private readonly ComboBox cboSort = new ComboBox();
        private Image placeholder;                     // "无预览图"占位

        private readonly Panel right = new Panel();
        private readonly PictureBox hero = new PictureBox();
        private readonly Label lblTitle = new Label();
        private readonly Label lblMeta = new Label();
        private readonly Label lblState = new Label();
        private readonly Label lblPath = new Label();
        private readonly Label lblPrevHead = new Label();      // 右栏：「预览图」标题
        private readonly Label lblInfoHead = new Label();      // 右栏：「mod 详情」标题
        private readonly Label lblProgLeft = new Label();
        private readonly Label lblProgRight = new Label();
        private readonly ProgressBar bar = new ProgressBar();
        private readonly FlatButton btnAgain = new FlatButton();
        private readonly FlatButton btnPause = new FlatButton();
        private readonly FlatButton btnCancel = new FlatButton();
        private readonly FlatButton btnLocate = new FlatButton();
        private readonly FlatButton btnDelete = new FlatButton();
        private readonly FlatButton btnOpenDir = new FlatButton();
        private readonly FlatButton btnCheckAll = new FlatButton();   // 全部检查：所有记录过一遍完整性和更新
        private volatile bool checkAllBusy;
        private readonly FlatButton btnUpd = new FlatButton();   // 顶部更新条：查到有新版就横一条，点开挑要更新的（2026-12-05 定 A）
        private volatile bool updBusy;
        private string statusNote = "";                               // 检查结果：别让 300ms 的合并刷新把它冲掉
        private readonly System.Windows.Forms.Timer statusTimer = new System.Windows.Forms.Timer();   // 到点把结果行收回常态
        private readonly Dictionary<string, string> slotOfFile = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // 卡片右下角的「分类胶囊」：绘制时填矩形，点击/悬停都按它判（2026-12-04 用户要求）
        private readonly Dictionary<int, Rectangle> chipOf = new Dictionary<int, Rectangle>();
        private readonly Dictionary<int, Rectangle> cardOf = new Dictionary<int, Rectangle>();   // 只为自检：算出胶囊离卡片下沿还有多少
        private int chipHover = -1;
        private bool emptyAll = true;                  // 一条下载记录都没有：只留「打开下载文件夹」
        private int btnRowY, btnInnerW;                // 右栏按钮那一排的起点和可用宽度（显隐变了要重排）
        private readonly Label lblStatus = new Label();
        private readonly Label lblEmpty = new Label();

        private GalleryForm host;                       // 外层那个画廊窗口：点卡片要能跳到它的详情页
        private static int S(int v) { return Dpi.S(v); }

        public DownloadsPage(MainForm o, GalleryForm hostForm)
        {
            owner = o;
            host = hostForm;
            BackColor = Theme.Bg;
            Theme.DeepNative(this);

            // 下载进度事件很密（多段并发每秒几十次）。原先每个事件都 BeginInvoke 重建整页，
            // 消息队列会被堆死（2026-12-02 用户反馈：下载界面时不时崩溃）。改成置脏 + 每 300ms 合并刷一次。
            drip = new System.Windows.Forms.Timer();
            drip.Interval = 300;
            drip.Tick += delegate
            {
                if (IsDisposed) return;
                SweepGhosts();                       // 先收「线程早没了、状态还写着下载中」的幽灵记录
                if (dirty)
                {
                    dirty = false;
                    try { RefreshPage(); } catch { }
                    return;
                }
                // 没有结构化变动、但还在下：只把数字和条子往前推，不重建列表。
                // 2026-12-07：原来只靠「变动事件置脏」，事件链漏一次（后台线程卡顿、订阅掉了）
                // 界面就一直停在上一帧 —— 用户看到的就是「进度条卡住」。这里改成直接读内存里的实时值。
                try { if (WorkshopDownloads.RunningCount > 0) RefreshLiveOnly(); } catch { }
            };
            drip.Start();
            Disposed += delegate { drip.Stop(); drip.Dispose(); };
            // 2026-12-02：进度条之前每 300ms 直接跳一格，像秒表；这里按帧追上去（最多 8 格/帧，200ms 内追平）
            barAnim = new System.Windows.Forms.Timer();
            barAnim.Interval = 40;
            barAnim.Tick += delegate
            {
                try
                {
                    int delta = barTarget - bar.Value;
                    if (delta <= 0) { if (delta < 0) bar.Value = barTarget; barAnim.Stop(); return; }
                    bar.Value = Math.Min(100, bar.Value + Math.Max(1, delta / 5));
                    if (bar.Value >= barTarget) barAnim.Stop();
                }
                catch { barAnim.Stop(); }
            };
            Disposed += delegate { barAnim.Stop(); barAnim.Dispose(); };

            SetupChip(btnFAll, "全部", "all");
            SetupChip(btnFDown, "下载中", "down");
            SetupChip(btnFDone, "已下载", "done");
            SetupChip(btnFBad, "异常", "bad");
            SetupChip(btnFFav, "喜爱", "fav");
            Controls.AddRange(new Control[] { btnFAll, btnFDown, btnFDone, btnFBad, btnFFav });

            cboSort.DropDownStyle = ComboBoxStyle.DropDownList;
            Theme.Dress(cboSort);
            cboSort.Items.Add(Lang.S("最近更新"));
            cboSort.Items.Add(Lang.S("大小"));
            cboSort.Items.Add(Lang.S("名称"));
            cboSort.Items.Add(Lang.S("状态"));
            cboSort.SelectedIndex = 0;
            cboSort.SelectedIndexChanged += delegate { RefreshPage(); };
            Controls.Add(cboSort);

            btnOpenDir.Text = Lang.S("打开下载文件夹");
            btnOpenDir.Soft = true;
            btnOpenDir.Click += delegate { OpenFolder(Workshop.DestDir()); };
            Controls.Add(btnOpenDir);

            // 2026-12-04 用户要求：加一颗「全部检查」，对所有 MOD 过一遍完整性和更新
            btnCheckAll.Text = Lang.S("全部检查");
            btnCheckAll.Soft = true;
            btnCheckAll.Click += delegate { CheckAll(); };
            Controls.Add(btnCheckAll);
            // 2026-12-05（用户定 A）：检查更新查到的新版在这儿给真入口 —— 以前 UpdateForm 只有自检在 new，用户既看不到也下不了
            btnUpd.Soft = true;
            btnUpd.Visible = false;
            btnUpd.Click += delegate { ShowUpdatePick(); };
            Controls.Add(btnUpd);
            Workshop.UpdatesChecked += OnUpdatesChecked;      // 后台查完只置脏，drip 在 UI 线程把条子刷出来
            statusTimer.Interval = 6000;
            statusTimer.Tick += delegate
            {
                statusTimer.Stop();
                if (IsDisposed) return;
                statusNote = "";
                try { RefreshPage(); } catch { }
            };

            rows = new RowCanvas(this);
            Controls.Add(rows);
            gate = new HoverGate(rows, delegate(int i)
            {
                if (i < 0 || i >= data.Count) return;
                SelectRow(i);
            });
            Disposed += delegate { gate.Dispose(); };

            lblEmpty.Text = Lang.S("还没有下载记录。去「创意工坊」挑一个点下载。");
            lblEmpty.ForeColor = Theme.Ink3;
            lblEmpty.TextAlign = ContentAlignment.MiddleCenter;
            lblEmpty.Visible = false;
            Controls.Add(lblEmpty);

            right.BackColor = Theme.SurfaceAlt;
            hero.SizeMode = PictureBoxSizeMode.Zoom;
            hero.BackColor = Theme.Bg;
            right.Controls.Add(hero);
            lblTitle.Font = Theme.UIBold; lblTitle.ForeColor = Theme.Ink; lblTitle.AutoEllipsis = true;
            lblMeta.ForeColor = Theme.Ink3; lblMeta.Font = Theme.UISmall;
            lblState.Font = Theme.UIBold;
            lblPath.ForeColor = Theme.Ink3; lblPath.Font = Theme.UISmall; lblPath.AutoEllipsis = true;
            lblProgLeft.ForeColor = Theme.Ink2; lblProgLeft.Font = Theme.UISmall;
            lblProgRight.ForeColor = Theme.Ink3; lblProgRight.Font = Theme.UISmall;
            lblProgRight.TextAlign = ContentAlignment.MiddleRight;
            // 这一颗是页面唯一的主操作，按设计契约「主色只用在主操作」给红底，别和三颗次要按钮长一个样
            btnAgain.Primary = true;
            btnAgain.Text = Lang.S("重新下载");
            // 完整时不重下，只报校验结果；缺件/坏包才真去重新下载（文案由 UpdateButtons 跟着状态换）
            btnAgain.Click += delegate
            {
                // 0 = 完整（只报一句）；1 = 缺的/坏的已清干净，而且已经在重下；2 = 删不掉（不下，否则又留一份）
                // 2026-12-07：这里以前还会再 Redownload 一次，刚起就被「这条正在下载中，先别重复点」挡回去；
                // 只坏了配套那次，还会把完好的主体跟着重下一遍。
                VerifyIntact();
            };
            btnPause.Text = Lang.S("暂停"); btnPause.Soft = true; btnPause.Click += delegate { PauseOrResume(); };
            btnCancel.Text = Lang.S("取消下载"); btnCancel.Soft = true; btnCancel.Click += delegate { CancelTask(); };
            btnLocate.Text = Lang.S("打开文件位置"); btnLocate.Soft = true; btnLocate.Click += delegate { Locate(); };
            btnDelete.Text = Lang.S("从磁盘删除"); btnDelete.Soft = false; btnDelete.Danger = true; btnDelete.Click += delegate { DeleteFile(); };
            // 12-04：右栏这颗「改位置」删了 —— 卡片右下角的分类胶囊已经能改（同一条 ChangeCat），一件事只留一个入口
            lblPrevHead.Text = Lang.S("预览图");
            lblInfoHead.Text = Lang.S("mod 详情");
            foreach (Label head in new Label[] { lblPrevHead, lblInfoHead })
            {
                head.Font = Theme.UISmall;
                head.ForeColor = Theme.Ink3;
                head.AutoSize = false;
                right.Controls.Add(head);
            }
            right.Controls.AddRange(new Control[] { lblTitle, lblMeta, lblState, lblPath, bar, lblProgLeft, lblProgRight, btnAgain, btnPause, btnCancel, btnLocate, btnDelete });
            Controls.Add(right);

            lblStatus.ForeColor = Theme.Ink3;
            lblStatus.Font = Theme.UISmall;
            Controls.Add(lblStatus);

            WorkshopDownloads.Changed += OnChanged;
            Disposed += delegate { WorkshopDownloads.Changed -= OnChanged; Workshop.UpdatesChecked -= OnUpdatesChecked; };
            RefreshPage();
        }

        private void SetupChip(FlatButton b, string text, string key)
        {
            b.Text = Lang.S(text);
            b.Soft = true;
            b.Tag = key;
            b.Click += delegate { filter = key; scroll = 0; RefreshPage(); };
        }

        /// <summary>五颗筛选胶囊的「当前项」：点了没反馈是 2026-12-02 审计里最实的一个 bug。</summary>
        private void MarkChips()
        {
            btnFAll.Selected = filter == "all";
            btnFDown.Selected = filter == "down";
            btnFDone.Selected = filter == "done";
            btnFBad.Selected = filter == "bad";
            btnFFav.Selected = filter == "fav";
        }

        private void OnChanged()
        {
            // 后台线程（下载进度/完成）只置脏标记，由 drip 在 UI 线程合并刷新。
            dirty = true;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutPage();
        }

        private void LayoutPage()
        {
            if (rows == null) return;
            int W = ClientSize.Width, H = ClientSize.Height, m = S(14);
            int top = S(10);
            int x = m;
            foreach (FlatButton b in new FlatButton[] { btnFAll, btnFDown, btnFDone, btnFBad, btnFFav })
            {
                if (!b.Visible) continue;             // 计数为 0 的筛选不占位，后面的自己左移
                int w = S(84);
                b.SetBounds(x, top, w, S(28));
                x += w + S(6);
            }
            cboSort.Visible = !emptyAll;
            if (cboSort.Visible) cboSort.SetBounds(x + S(6), top, S(104), S(28));
            // 「打开下载文件夹」只在一条记录都没有时露头：有记录时右栏「打开文件位置」就是这条通路，
            // 同一件事不再给两个入口（2026-12-01 用户要求去掉多余按钮）
            btnOpenDir.Visible = emptyAll;
            btnOpenDir.SetBounds(W - m - S(126), top, S(126), S(28));
            // 「全部检查」只在有记录时露头：一条都没有时没什么可查的。
            // 不能贴最右：那一格是外层窗口的「创意工坊 / 我的下载」页签，会被压住（2026-12-04 实测）。
            btnCheckAll.Visible = !emptyAll;
            btnCheckAll.SetBounds(W - m - S(200) - S(8) - S(96), top, S(96), S(28));

            // 更新条：横在列表上方一整条，不去挤右边那颗「全部检查」（那一格 12-04 实测会被外层页签压住）
            List<Workshop.UpdateInfo> updList = Workshop.LastUpdates;
            int updN = (updList == null || emptyAll) ? 0 : updList.Count;
            btnUpd.Visible = updN > 0;
            int updBarH = 0;
            if (updN > 0)
            {
                updBarH = S(30);
                btnUpd.Text = Lang.F("有 {0} 个 MOD 可更新 · 点这里挑要更新的", updN);
                btnUpd.SetBounds(m, top + S(28) + S(10), W - 2 * m, updBarH);
            }
            int bodyTop = emptyAll ? top : top + S(28) + S(10) + (updN > 0 ? updBarH + S(10) : 0);
            int bodyH = Math.Max(S(120), H - bodyTop - S(40));
            int rightW = Math.Max(S(280), Math.Min(S(380), W * 30 / 100));
            int listW = Math.Max(S(320), W - 2 * m - S(12) - rightW);
            rows.SetBounds(m, bodyTop, listW, bodyH);
            lblEmpty.SetBounds(m, bodyTop, listW, bodyH);
            right.SetBounds(m + listW + S(12), bodyTop, rightW, bodyH);

            int rw = rightW - S(24), ry = S(12);
            // 2026-12-02：行高改回 4 的倍数（20 / 24），原来 18 / 22 / 26 / 38 混着走，右栏看着一块一块的。
            lblPrevHead.SetBounds(S(12), ry, rw, S(16)); ry += S(20);
            hero.SetBounds(S(12), ry, rw, Math.Max(S(100), rw * 56 / 100)); ry += hero.Height + S(12);
            lblInfoHead.SetBounds(S(12), ry, rw, S(16)); ry += S(20);
            lblTitle.SetBounds(S(12), ry, rw, S(22)); ry += S(26);
            lblMeta.SetBounds(S(12), ry, rw, S(18)); ry += S(22);
            lblState.SetBounds(S(12), ry, rw, S(20)); ry += S(24);
            lblPath.SetBounds(S(12), ry, rw, S(32)); ry += S(36);
            lblProgLeft.SetBounds(S(12), ry, rw / 2, S(18));
            lblProgRight.SetBounds(S(12) + rw / 2, ry, rw / 2, S(18)); ry += S(22);
            bar.SetBounds(S(12), ry, rw, S(8)); ry += S(8);
            btnRowY = ry; btnInnerW = rw;
            LayoutButtons();

            lblStatus.SetBounds(m, H - S(30), W - 2 * m, S(22));
            scroll = ClampScroll(scroll);
            rows.Invalidate();
        }

        /// <summary>还在下 / 中断 / 排队：文件没落地，归类结果还没算出来。</summary>
        private static bool Pending(WsDownload d)
        {
            return d != null && (d.Running || d.Paused || d.Queued);
        }

        /// <summary>自检用：读 / 改某条的状态（只改内存，不落盘），验证「下载中不挂归类胶囊」。</summary>
        internal string DownsStatusOf(int row)
        {
            return (row >= 0 && row < data.Count) ? data[row].Status : null;
        }

        internal void DownsSetStatusForTest(int row, string st)
        {
            if (row < 0 || row >= data.Count || st == null) return;
            data[row].Status = st;
            if (st == "downloading" && data[row].Got <= 0) data[row].Got = Math.Max(1, data[row].Size / 3);
            RefreshPage();
        }
        /// <summary>这条下载记录归在树的哪个位置（"大类 › 小类 › 位置"）；没归上返回空串。</summary>
        private string SlotTextOf(WsDownload d)
        {
            string src = FileOf(d);
            string fn = src.Length > 0 ? Path.GetFileName(src) : "";
            if (fn.Length == 0) return "";
            string v;
            if (slotOfFile.TryGetValue(fn, out v)) return v;
            v = "";
            try
            {
                ModGroup g = owner.GroupOfFile(fn);
                if (g != null) v = owner.SlotPathOf(g);
            }
            catch { }
            slotOfFile[fn] = v;
            return v;
        }

        // ---------- 分类胶囊（卡片右下角） ----------

        /// <summary>胶囊上的字：大类 · 位置（省掉中间的细类；同一格不重复说两遍）。没归类给提示语。</summary>
        private static string ChipLabel(string slotPath)
        {
            if (string.IsNullOrEmpty(slotPath)) return Lang.S("未归类") + " · " + Lang.S("点这里改");
            string[] seg = slotPath.Split(new char[] { '›' });
            string cat = seg.Length > 0 ? seg[0].Trim() : "";
            string tail = seg.Length > 1 ? seg[seg.Length - 1].Trim() : "";
            if (cat.Length == 0) return tail;
            if (tail.Length == 0 || string.Equals(tail, cat, StringComparison.Ordinal)) return cat;
            return cat + " · " + tail;
        }

        /// <summary>胶囊取色只看大类（第一个 › 之前那段）。</summary>
        private static string CatOfSlotPath(string slotPath)
        {
            if (string.IsNullOrEmpty(slotPath)) return "";
            int k = slotPath.IndexOf('›');
            return (k > 0 ? slotPath.Substring(0, k) : slotPath).Trim();
        }

        private Rectangle ChipBounds(Rectangle card, string label)
        {
            Size sz = TextRenderer.MeasureText(label, Theme.UISmall);
            int cw = Math.Min(S(200), sz.Width + S(18));
            int ch = S(20);
            // 用户定稿：胶囊顶边正好贴着卡片高度中点（底边 14px 那版还嫌低）
            int y = card.Top + card.Height / 2;
            if (y < card.Top + S(6)) y = card.Top + S(6);
            if (y > card.Bottom - S(6) - ch) y = card.Bottom - S(6) - ch;
            return new Rectangle(card.Right - S(8) - cw, y, cw, ch);
        }

        private void DrawChip(Graphics g, int row, string slotPath, Rectangle r)
        {
            string text = ChipLabel(slotPath);
            Color c = Theme.CatColor(CatOfSlotPath(slotPath));
            bool hov = row == chipHover;
            using (GraphicsPath p = Round(r, r.Height / 2))
            using (SolidBrush fb = new SolidBrush(Color.FromArgb(hov ? 54 : 32, c)))
            using (Pen pen = new Pen(Color.FromArgb(hov ? 190 : 110, c)))
            {
                g.FillPath(fb, p);
                g.DrawPath(pen, p);
            }
            TextRenderer.DrawText(g, text, Theme.UISmall, r, hov ? Theme.Ink : c,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        /// <summary>胶囊命中：返回对应「主行」下标，没中返回 -1。</summary>
        private int ChipAt(Point pt)
        {
            foreach (KeyValuePair<int, Rectangle> kv in chipOf)
                if (kv.Value.Contains(pt)) return kv.Key;
            return -1;
        }

        /// <summary>改这条下载的归属位置：直接复用主界面那个「设置 MOD 分类」，改完重扫建树。</summary>
        private void ChangeCat(int row)
        {
            if (row < 0 || row >= data.Count) return;
            WsDownload d = data[row];
            ModGroup g = null;
            try { string src = FileOf(d); if (src.Length > 0) g = owner.GroupOfFile(Path.GetFileName(src)); } catch { }
            if (g == null) { MessageBox.Show("这条还没进 MOD 库（文件可能不在了），先下载或重扫一次再改。"); return; }
            owner.SetModCatFor(g);
            slotOfFile.Clear();
            RefreshPage();
        }

        private void LeaveRows()
        {
            gate.Leave();                 // 离开列表就撤掉待定，详情保持在原来那一条
            bool need = chipHover >= 0;
            chipHover = -1;
            if (rows != null) rows.Cursor = Cursors.Default;
            if (need) rows.Invalidate();
        }

        private int ClampScroll(int v)
        {
            int max = Math.Max(0, totalHeight - rows.Height);
            if (v < 0) v = 0;
            if (v > max) v = max;
            return v;
        }

        private bool Pass(WsState.Info st, WsDownload d)
        {
            switch (filter)
            {
                case "down": return d != null && (d.Running || d.Paused || d.Queued);
                case "done": return st != null && st.State == WsState.Complete;
                case "bad": return st != null && (st.State == WsState.Broken || st.State == WsState.HasUpdate || st.State == WsState.Missing || st.State == WsState.Failed);
                case "fav": return Favorites.Has(d == null ? "" : d.Id);
                default: return true;
            }
        }

        /// <summary>
        /// 按"一主带配套"分组：主 mod 一行，配套的挂在它下面缩进小一号。
        /// 过滤时主 mod 不匹配但有配套匹配，也保留主行（淡色当上下文）。
        /// </summary>
        /// <summary>
        /// 按"一主带配套"分组：主 mod 一行，配套的挂在它下面缩进小一号。
        /// </summary>
        private void BuildRows()
        {
            slotOfFile.Clear();          // 树重扫过 / 位置改过，位置名要重算
            Dictionary<string, WsDownload> byId = new Dictionary<string, WsDownload>(StringComparer.Ordinal);
            foreach (WsDownload d in data) byId[d.Id] = d;
            List<WsDownload> order = new List<WsDownload>();
            List<int> lv = new List<int>();
            HashSet<string> used = new HashSet<string>(StringComparer.Ordinal);
            foreach (WsDownload d in data)
            {
                if (used.Contains(d.Id)) continue;
                string[] par = WorkshopDownloads.ParentOf(d.Id);
                if (par != null && byId.ContainsKey(par[0])) continue;
                bool mainPass = Pass(WsState.Of(d.Id), d);
                List<WsDownload> kids = new List<WsDownload>();
                foreach (WsDownload k in data)
                {
                    if (k.Id == d.Id) continue;
                    string[] kp = WorkshopDownloads.ParentOf(k.Id);
                    if (kp != null && kp[0] == d.Id) kids.Add(k);
                }
                bool anyKidPass = false;
                foreach (WsDownload k in kids) if (Pass(WsState.Of(k.Id), k)) { anyKidPass = true; break; }
                if (!mainPass && !anyKidPass) continue;
                order.Add(d); lv.Add(0); used.Add(d.Id);
                foreach (WsDownload k in kids)
                {
                    if (mainPass && !Pass(WsState.Of(k.Id), k)) continue;
                    order.Add(k); lv.Add(1); used.Add(k.Id);
                }
            }
            data.Clear(); data.AddRange(order);
            levelOf.Clear(); levelOf.AddRange(lv);
            rowState.Clear();
            foreach (WsDownload d2 in data) rowState.Add(WsState.Of(d2.Id));
            hOf.Clear(); yOf.Clear();
            int y = 0;
            for (int i = 0; i < data.Count; i++)
            {
                // 2026-12-05 用户定：窗口开大了，卡片跟着放大（主行 64→88、配套行 56→74）
                int h = levelOf[i] == 0 ? S(88) : S(74);
                hOf.Add(h); yOf.Add(y); y += h;
            }
            totalHeight = y;
            scroll = ClampScroll(scroll);
        }

        private int totalHeight;

        public void RefreshPage()
        {
            if (IsDisposed) return;
            string keepId = selIndex >= 0 && selIndex < data.Count ? data[selIndex].Id : "";
            List<WsDownload> all = WorkshopDownloads.All();
            int nDown = 0, nDone = 0, nBad = 0;
            foreach (WsDownload d0 in all)
            {
                WsState.Info st0 = WsState.Of(d0.Id);
                if (d0.Running || d0.Paused) nDown++;
                else if (st0.State == WsState.Complete) nDone++;
                else nBad++;
            }
            int favN = Favorites.Count();
            btnFAll.Text = Lang.S("全部") + " " + all.Count;
            btnFDown.Text = Lang.S("下载中") + " " + nDown;
            btnFDone.Text = Lang.S("已下载") + " " + nDone;
            btnFBad.Text = Lang.S("异常") + " " + nBad;
            btnFFav.Text = Lang.S("喜爱") + " " + favN;
            // 2026-12-01 用户反馈「无用按钮太多」：计数为 0 的筛选不显示（有内容了自己回来），
            // 点进去永远是空列表的入口不该摆在台面上。一条记录都没有时连「全部」也不摆。
            btnFAll.Visible = all.Count > 0;
            btnFDown.Visible = nDown > 0;
            // 「全部 15 / 已下载 15」两个同数胶囊并排，等于一颗点了没差别的按钮：数字一样就只留「全部」。
            btnFDone.Visible = nDone > 0 && nDone != all.Count;
            btnFBad.Visible = nBad > 0;
            btnFFav.Visible = favN > 0;
            // 正在用着的筛选变成 0 了（比如刚下完「下载中」清零）：退回「全部」，别把用户晾在空列表上
            if ((filter == "down" && nDown == 0) || (filter == "done" && (nDone == 0 || nDone == all.Count))
                || (filter == "bad" && nBad == 0) || (filter == "fav" && favN == 0)) filter = "all";
            MarkChips();

            data.Clear();
            foreach (WsDownload d in all)
            {
                WsState.Info st = WsState.Of(d.Id);
                if (Pass(st, d)) data.Add(d);
            }
            SortData();
            BuildRows();
            selIndex = -1;
            if (keepId.Length > 0)
                for (int i = 0; i < data.Count; i++) if (data[i].Id == keepId) { selIndex = i; break; }
            if (selIndex < 0 && data.Count > 0) selIndex = 0;
            gate.Reset();                  // 列表整批换了：待定和"已显示"标记一起清掉
            gate.Shown(selIndex);
            scroll = ClampScroll(scroll);

            bool empty = data.Count == 0;
            emptyAll = all.Count == 0;
            rows.Visible = !empty;
            lblEmpty.Visible = empty;
            if (empty) lblEmpty.BringToFront();

            // 检查结果刚出来时先别被这行的统计冲掉：保留几秒，之后回到常态统计
            if (statusNote.Length > 0)
                lblStatus.Text = statusNote;
            else
            {
                statusNote = "";
                lblStatus.Text = all.Count == 0 ? "" : "共 " + all.Count + " 条 · 已下载 " + nDone + " · 异常 " + nBad + (nDown > 0 ? " · 下载中 " + nDown : "");
            }
            UpdateButtons();
            UpdateDetail();
            LayoutPage();          // 筛选条 / 右栏按钮的显隐刚变过，位置要跟着重排
            rows.Invalidate();
            StartRatingBackfill();     // 本机没记过星级的老下载，后台按标题搜一次补评分（12-08 加）
        }

        // 评分补抓：没星级的条目一次最多补 12 条（够铺一屏），拿到一条刷一次列表。
        // 记在静态集合里，来回切页不会把同一批 ID 反复抓；网络不通整批跳过。
        static readonly HashSet<string> ratingTried = new HashSet<string>(StringComparer.Ordinal);
        static readonly object ratingTriedGate = new object();
        bool ratingWorker;

        private void StartRatingBackfill()
        {
            if (ratingWorker || WsNet.IsOffline) return;
            List<WsDownload> need = new List<WsDownload>();
            lock (ratingTriedGate)
            {
                for (int i = 0; i < data.Count && need.Count < 12; i++)
                {
                    string id = data[i].Id;
                    if (id.Length == 0) continue;
                    int v0;
                    if (Workshop.StarsOf(id, out v0) > 0) continue;
                    if (!ratingTried.Add(id)) continue;
                    need.Add(data[i]);
                }
            }
            if (need.Count == 0) return;
            ratingWorker = true;
            Thread t = new Thread(delegate()
            {
                try
                {
                    foreach (WsDownload d1 in need)
                    {
                        if (IsDisposed) break;
                        int v1;
                        try { Workshop.BackfillRating(d1.Id, d1.Title, out v1); } catch { }
                        try { BeginInvoke((MethodInvoker)delegate() { if (!IsDisposed) rows.Invalidate(); }); } catch { break; }
                    }
                }
                finally { ratingWorker = false; }
            });
            t.IsBackground = true;
            t.Start();
        }

        // ---------- 自绘列表 ----------
        private void PaintRows(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = rows.Width, h = rows.Height;
            using (SolidBrush bg = new SolidBrush(Theme.Bg)) g.FillRectangle(bg, 0, 0, w, h);
            chipOf.Clear();          // 每帧重算：滚动 / 改位置后矩形跟着变，点击判定才准
            cardOf.Clear();
            // 先铺「一个大卡」：主 mod 和它的附加 mod 在同一个卡里（2026-12-01 用户草图）
            for (int s0 = 0; s0 < data.Count; s0++)
            {
                if (levelOf[s0] != 0) continue;
                int e0 = s0;
                while (e0 + 1 < data.Count && levelOf[e0 + 1] == 1) e0++;
                // 2026-12-02 审计：卡片左边距原来是 2、右边 10，一张卡左右不对称；卡与卡之间只有 8。
                // 统一成左右各 8、卡间 10（上下各 5 由行高补足）。
                // 卡间留 10 = 上下各 5：卡顶往下让 5、卡高收 10。原来写成「上移 5、高度加 10」，
                // 结果每张卡比行高多出 10px，下一张卡正好压在前一张卡的下边上（2026-12-04 用户反馈「都挤在一起重叠」）。
                int top0 = yOf[s0] - scroll + S(5);
                int hh = (yOf[e0] + hOf[e0]) - yOf[s0] - S(10);
                if (top0 + hh > 0 && top0 < h)
                {
                    Rectangle cr = new Rectangle(S(8), top0, Math.Max(S(80), w - S(16)), hh);
                    using (GraphicsPath p = Round(cr, Theme.CardR))
                    using (SolidBrush fb = new SolidBrush(Theme.Surface))
                    using (Pen pen = new Pen(Theme.Line))
                    {
                        g.FillPath(fb, p);
                        g.DrawPath(pen, p);
                    }
                    // 分类胶囊只挂在「主 mod」那张卡上（配套行属于同一个卡、同一个位置，再挂一个只会打架）
                    // 胶囊挂「主行」那条的中间，不挂整张卡：卡里带配套子行时，整卡中线正好落在子行标题上，
                    // 会把「└ 配套 · …」压掉一截（2026-12-04 用户反馈「挤在一起重叠」）。
                    Rectangle mr = new Rectangle(cr.X, cr.Y, cr.Width, hOf[s0] - S(10));
                    // 还没下完就没有归类结果：这时候挂一颗「未归类」是假话，等下完再挂（12-05 用户反馈）
                    if (!Pending(data[s0])) chipOf[s0] = ChipBounds(mr, ChipLabel(SlotTextOf(data[s0])));
                    cardOf[s0] = cr;
                }
                s0 = e0;
            }
            for (int i = 0; i < data.Count; i++)
            {
                int y = yOf[i] - scroll;
                int rh = hOf[i];
                if (y + rh < 0 || y > h) continue;
                int indent = levelOf[i] == 0 ? 0 : S(34);
                WsDownload d = data[i];
                bool sel = i == selIndex;
                // 选中：左 2px 主色条 + 12% 底，和方案树/候选行同一种语言。
                // 以前是整块红框套在卡上，两套选中语言并存。
                if (sel)
                {
                    Rectangle sr = new Rectangle(S(8), y + S(5), Math.Max(S(40), w - S(16)), rh - S(10));
                    using (SolidBrush rb = new SolidBrush(Theme.TreeSel))
                        g.FillRectangle(rb, sr);
                    using (SolidBrush ab = new SolidBrush(Theme.Accent))
                        g.FillRectangle(ab, sr.Left, sr.Top, Dpi.S(2), sr.Height);
                }

                int tx = S(16);
                int th = rh - S(22), tw = th * 16 / 10;      // 上下各留 11，图跟着行高一起放大
                Image img = Cover(d);
                Rectangle tr = new Rectangle(tx + indent, y + (rh - th) / 2, tw, th);
                try { g.DrawImage(img != null ? img : Placeholder(), tr); } catch { }

                WsState.Info st = i < rowState.Count ? rowState[i] : WsState.Of(d.Id);
                // 12-05 边界排查：缺件 / 已删除 / 有更新这类角标，原来和右下角那颗分类胶囊画在同一水平线上，
                // 两个框直接叠着互相盖。现在角标贴到胶囊左侧，正文右边界把两者一起让开。
                string tagB = BadgeText(st, d);
                Color fgB = BadgeColor(st, d);
                int tagW = tagB.Length > 0 ? TextRenderer.MeasureText(tagB, Theme.UISmall).Width + S(12) : 0;
                int cx = tr.Right + S(10);
                int reserve = levelOf[i] == 0 ? S(120) : S(12);
                if (tagW > 0) reserve += tagW + S(10);
                int avail = w - cx - reserve;
                // 胶囊挪到正文同一水平线后，正文右边界让到胶囊左边，别让字压上去
                if (levelOf[i] == 0 && chipOf.ContainsKey(i))
                {
                    int lim = chipOf[i].Left - S(8) - cx;
                    if (lim < S(40)) lim = S(40);        // 窄窗口下胶囊挤过来时，宁可截字也不让字压在胶囊上
                    if (lim < avail) avail = lim;
                }
                string title = (levelOf[i] == 1 ? "└ 配套 · " : "") + (Favorites.Has(d.Id) ? "★ " : "") + (d.Title.Length > 0 ? d.Title : ("workshop_" + d.Id));
                TextRenderer.DrawText(g, title, levelOf[i] == 0 ? Theme.H2 : Theme.UI, new Rectangle(cx, y + S(13), avail, S(24)), Theme.Ink,
                    TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                // 同一条理由：没下完不定位置，也就不写「位置 未归类」；下完刷新时自然会补上
                string slotSeg = "";
                if (!Pending(d))
                {
                    string slotTxt = SlotTextOf(d);
                    slotSeg = " · " + Lang.S("位置") + " " + (slotTxt.Length > 0 ? slotTxt : Lang.S("未归类"));
                }
                int stv = 0;
                int sts = Workshop.StarsOf(d.Id, out stv);     // 详情接口不回评分：用浏览/详情页记下的那份
                string starSeg = sts > 0 ? Theme.Stars(sts) + (stv > 0 ? " " + WsText.Compact(stv) : "") + " · " : "";
                string meta = starSeg + SizeTextOf(st, d) + " · " + MetaText(st, d) + WorkshopDownloads.ParentText(d.Id) + slotSeg;
                TextRenderer.DrawText(g, meta, Theme.UISmall, new Rectangle(cx, y + S(42), avail, S(18)), Theme.Ink3,
                    TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                if (d.Running || d.Paused)
                {
                    int bw = Math.Max(S(60), avail - S(50));
                    Rectangle br = new Rectangle(cx, y + rh - S(17), bw, S(6));
                    using (SolidBrush pb = new SolidBrush(Theme.SurfaceAlt)) g.FillRectangle(pb, br);
                    string pctTxt;
                    if (d.Size > 0)
                    {
                        int pct = (int)Math.Min(100, d.Got * 100 / d.Size);
                        using (SolidBrush fb = new SolidBrush(d.Paused ? Theme.Warn : Theme.Info))
                            g.FillRectangle(fb, br.X, br.Y, Math.Max(S(2), br.Width * pct / 100), br.Height);
                        pctTxt = pct + "%";
                    }
                    else
                    {
                        // 总大小还没拿到：画一段固定比例的浅条 + 「…」，别装成 0%
                        using (SolidBrush fb = new SolidBrush(d.Paused ? Theme.Warn : Theme.Info))
                            g.FillRectangle(fb, br.X, br.Y, Math.Max(S(2), br.Width / 3), br.Height);
                        pctTxt = "…";
                    }
                    TextRenderer.DrawText(g, pctTxt, Theme.UISmall, new Rectangle(cx + bw + S(6), y + rh - S(21), S(38), S(14)), Theme.Ink3,
                        TextFormatFlags.Left | TextFormatFlags.NoPrefix);
                }
                else if (st.State == WsState.Broken)
                {
                    TextRenderer.DrawText(g, "进游戏会缺件：" + Short(st.Why), Theme.UISmall, new Rectangle(cx, y + rh - S(17), avail, S(16)), Theme.Accent,
                        TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                }

                // 右侧状态角标：有归类胶囊时贴在胶囊左边（12-05 边界排查，原来两个框叠在一起）
                if (tagB.Length > 0)
                {
                    int bx = w - S(12) - tagW;
                    if (levelOf[i] == 0 && chipOf.ContainsKey(i) && chipOf[i].Width > 0)
                        bx = chipOf[i].Left - S(8) - tagW;
                    if (bx < cx + S(24)) bx = Math.Max(S(8), w - S(12) - tagW);   // 窄到挤不下就仍靠右，宁可截字
                    Rectangle br2 = new Rectangle(bx, y + (rh - S(20)) / 2, tagW, S(20));
                    using (GraphicsPath p = Round(br2, S(10)))
                    using (SolidBrush fb = new SolidBrush(Color.FromArgb(38, fgB)))
                    using (Pen pen = new Pen(Color.FromArgb(90, fgB)))
                    { g.FillPath(fb, p); g.DrawPath(pen, p); }
                    TextRenderer.DrawText(g, tagB, Theme.UISmall, br2, fgB, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
            }
            // 分类胶囊：画在最后，压住卡底色，才像卡上的按钮
            for (int i = 0; i < data.Count; i++)
            {
                Rectangle cr2;
                if (!chipOf.TryGetValue(i, out cr2)) continue;
                if (cr2.Bottom < 0 || cr2.Top > h) continue;
                DrawChip(g, i, SlotTextOf(data[i]), cr2);
            }
            // 滚动条
            if (totalHeight > h)
            {
                int barH = Math.Max(S(30), h * h / Math.Max(1, totalHeight));
                int max = Math.Max(1, totalHeight - h);
                int barY = (int)((long)(h - barH) * scroll / max);
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(120, 255, 255, 255)))
                    g.FillRectangle(sb, w - S(5), barY, S(3), barH);
            }
        }

        private static GraphicsPath Round(Rectangle r, int rad)
        {
            GraphicsPath p = new GraphicsPath();
            int d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private string MetaText(WsState.Info st, WsDownload d)
        {
            if (d.Running) return "下载中 " + (d.Size > 0 ? (d.Got * 100 / d.Size) + "%" : "…");
            if (d.Paused) return "已中断 " + (d.Size > 0 ? (d.Got * 100 / d.Size) + "%" : "");
            if (d.Queued) return "排队中，等前面下完";
            if (st.State == WsState.Complete) return "结构完整";
            if (st.State == WsState.HasUpdate) return "作者更新过";
            if (st.State == WsState.Missing) return "文件不在了";
            if (st.State == WsState.Broken) return "数据段不全";
            if (st.State == WsState.Failed) return "上次失败";
            return "";
        }

        private string BadgeText(WsState.Info st, WsDownload d)
        {
            if (d.Running) return "下载中";
            if (d.Paused) return "已中断";
            if (d.Queued) return "排队中";
            if (st.State == WsState.Broken) return "⚠ 缺件";
            if (st.State == WsState.HasUpdate) return "有更新";
            if (st.State == WsState.Missing) return "已删除";
            if (st.State == WsState.Failed) return "失败";
            return "";        // B 方案：正常的不标
        }

        private Color BadgeColor(WsState.Info st, WsDownload d)
        {
            if (d.Running) return Theme.Info;
            if (d.Paused) return Theme.Warn;
            if (d.Queued) return Theme.Ink3;
            if (st.State == WsState.Broken) return Theme.Accent;
            if (st.State == WsState.HasUpdate) return Theme.Warn;
            if (st.State == WsState.Missing) return Theme.Ink3;
            if (st.State == WsState.Failed) return Theme.Accent;
            return Theme.Ink3;
        }

        private string Short(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= 24 ? s : s.Substring(0, 24) + "…";
        }

        /// <summary>
        /// 取封面：① 已经落盘的 vpk 旁边同名图 ② 浏览时缓存的缩略图（下载途中靠它）
        /// 都没有就画占位。就这两条，不再猜文件名。
        /// </summary>
        private Image CoverHit(string key)
        {
            Image hit;
            if (!covers.TryGetValue(key, out hit)) return null;
            int at = coverOrder.IndexOf(key);
            if (at >= 0 && at != coverOrder.Count - 1) { coverOrder.RemoveAt(at); coverOrder.Add(key); }
            return hit;
        }

        private Image CoverPut(string key, Image img)
        {
            covers[key] = img;
            coverOrder.Remove(key);
            coverOrder.Add(key);
            while (coverOrder.Count > CoverMax)
            {
                string old = coverOrder[0];
                coverOrder.RemoveAt(0);
                covers.Remove(old);      // 只丢引用、不 Dispose：这张图可能正被某个 PictureBox 画着
            }
            return img;
        }

        /// <summary>等比缩到缓存尺寸以内；本来就比它小就不动。</summary>
        private static Size CoverFit(int w, int h)
        {
            double k = Math.Min((double)CoverW / Math.Max(1, w), (double)CoverH / Math.Max(1, h));
            if (k >= 1.0) return new Size(Math.Max(1, w), Math.Max(1, h));
            return new Size(Math.Max(1, (int)Math.Round(w * k)), Math.Max(1, (int)Math.Round(h * k)));
        }

        private Image Cover(WsDownload d)
        {
            try
            {
                string src = FileOf(d);
                if (src.Length > 0)
                {
                    string stem = Path.Combine(Path.GetDirectoryName(src) ?? "", Path.GetFileNameWithoutExtension(src));
                    foreach (string ext in new string[] { ".jpg", ".jpeg", ".png", ".gif" })
                    {
                        string cand = stem + ext;
                        Image hit = CoverHit(cand);
                        if (hit != null) return hit;
                        if (!File.Exists(cand)) continue;
                        using (Image img = Image.FromFile(cand))
                        {
                            Size fit = CoverFit(img.Width, img.Height);
                            return CoverPut(cand, WsThumb.Flatten(img, fit.Width, fit.Height));   // 单帧：GIF 封面 Clone 之后仍带多帧，PictureBox 重绘时会崩
                        }
                    }
                }
                // 下载途中：还没有落盘文件，用浏览时缓存的那张缩略图
                byte[] raw = WsThumb.RawOf(d.Id);
                if (raw != null && raw.Length > 64)
                {
                    string key = "id:" + d.Id;
                    Image hit = CoverHit(key);
                    if (hit != null) return hit;
                    using (MemoryStream ms = new MemoryStream(raw))
                    using (Image img = Image.FromStream(ms))
                    {
                        Size fit = CoverFit(img.Width, img.Height);
                        return CoverPut(key, WsThumb.Flatten(img, fit.Width, fit.Height));
                    }
                }
            }
            catch { }
            return null;
        }

        private Image Placeholder()
        {
            if (placeholder != null) return placeholder;
            Bitmap bmp = new Bitmap(S(96), S(54));
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Theme.SurfaceAlt);
                TextRenderer.DrawText(g, Lang.S("无预览图"), Theme.UISmall,
                    new Rectangle(0, 0, bmp.Width, bmp.Height), Theme.Ink3,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
            placeholder = bmp;
            return bmp;
        }

        private void SortData()
        {
            if (data.Count < 2) return;
            int mode = cboSort.SelectedIndex < 0 ? 0 : cboSort.SelectedIndex;
            data.Sort(delegate(WsDownload a, WsDownload b)
            {
                if (mode == 1) return b.Size.CompareTo(a.Size);
                if (mode == 2) return string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase);
                if (mode == 3)
                {
                    int ra = a.Running ? 0 : (WsState.Of(a.Id).Anomaly ? 1 : 2);
                    int rb = b.Running ? 0 : (WsState.Of(b.Id).Anomaly ? 1 : 2);
                    if (ra != rb) return ra.CompareTo(rb);
                }
                return b.Time.CompareTo(a.Time);
            });
        }

        private void ClickRows(Point pt)
        {
            int chipRow = ChipAt(pt);
            if (chipRow >= 0) { ChangeCat(chipRow); return; }     // 点胶囊 = 改分类，不切详情
            int y = pt.Y;
            int hit = RowAt(y);
            if (hit < 0) return;
            SelectRow(hit);
            // 2026-12-02 用户要求：和主页一个逻辑——点当前卡片直接进详情页（不再点两次）。
            if (host != null)
                host.OpenDetailFromDowns(data[hit].Id, data[hit].Title);
        }

        /// <summary>真正把某一行设成当前行（点选、或悬停停稳确认后都走这里），右侧详情跟着换。</summary>
        private void SelectRow(int i)
        {
            if (i < 0 || i >= data.Count) return;
            selIndex = i;
            if (gate != null) gate.Shown(i);
            UpdateButtons();
            UpdateDetail();
            if (rows != null) rows.Invalidate();
        }

        // 鼠标停在某一行上：右侧详情跟着换。只在换行时动，避免每像素都重绘/解码封面。
        private void HoverRows(Point pt)
        {
            int chipRow = ChipAt(pt);
            if (rows != null) rows.Cursor = chipRow >= 0 ? Cursors.Hand : Cursors.Default;
            if (chipRow != chipHover)
            {
                chipHover = chipRow;
                rows.Invalidate();          // 悬停时胶囊提亮：看得出来这是能点的按钮
            }
            if (chipRow >= 0) return;       // 手指在胶囊上，别顺带把右侧详情换掉
            gate.Move(RowAt(pt.Y), pt);     // 换详情等停稳：斜着挪到右栏那排按钮，途中扫过的行不再把详情换掉（2026-12-08）
        }

        private int RowAt(int y)
        {
            int yy = y + scroll;
            for (int i = 0; i < data.Count; i++)
                if (yy >= yOf[i] && yy < yOf[i] + hOf[i]) return i;
            return -1;
        }

        private void WheelRows(int delta)
        {
            scroll = ClampScroll(scroll - delta / 2);
            rows.Invalidate();
        }

        // ---------- 右侧详情 ----------
        private WsDownload Sel() { return selIndex >= 0 && selIndex < data.Count ? data[selIndex] : null; }

        /// <summary>
        /// 幽灵记录：状态写着「下载中」，背后那个下载线程却早就没了（开关被收走）。
        /// 停在这种状态时进度永远是 0、暂停/取消点了没反应、重新下载又被拦，用户只能重启程序
        /// （2026-12-04 实测：文件 19:11:23 就落盘了，记录还停在 19:09 的 downloading）。
        /// 这里分两种收法：文件其实已经在了 → 补成「已完成」并写回真实路径；真的没下完 → 收成「已中断」。
        /// 只认「没线程 + 距最后一次进度 15 秒以上」两条同时成立，刚点下下载的那几百毫秒不会误伤。
        /// </summary>
        private void SweepGhosts()
        {
            for (int i = 0; i < data.Count; i++)
            {
                WsDownload d = data[i];
                if (d == null || !d.Running) continue;
                if (WorkshopDownloads.Alive(d.Id)) continue;
                int secs = (int)(DateTime.Now - d.LastTick).TotalSeconds;
                if (secs < 15) continue;
                WsState.Info st = WsState.Of(d.Id);
                if (st.State == WsState.Complete || st.State == WsState.HasUpdate)
                {
                    try { WorkshopDownloads.Finish(d.Id, true, st.File, st.Size, ""); } catch { }
                    continue;
                }
                try { WorkshopDownloads.Stall(d.Id, secs); } catch { }
            }
        }

        /// <summary>
        /// 这条记录实际落在哪个文件上：记录里的路径优先；记录没存路径时，按工坊 ID 让 WsState 认一份
        /// （下载后按 addoninfo 改过名的也认得出）。以前只认记录里的路径，于是「✓ 已下载 · 本地启用」
        /// 和「保存到：—」同时出现，打开位置/删除两颗按钮也一起消失（2026-12-04 用户遇到）。
        /// </summary>
        private static string FileOf(WsDownload d)
        {
            if (d == null) return "";
            try { if (!string.IsNullOrEmpty(d.Path) && File.Exists(d.Path)) return d.Path; } catch { }
            try
            {
                WsState.Info st = WsState.Of(d.Id);
                if (!string.IsNullOrEmpty(st.File) && File.Exists(st.File)) return st.File;
            }
            catch { }
            return "";
        }

        /// <summary>大小：记录里没存（老记录/合集父项）就借状态判定那份，仍没有才显示破折号。</summary>
        private static string SizeTextOf(WsState.Info st, WsDownload d)
        {
            if (d != null && d.Size > 0) return Core.Human(d.Size);
            if (st != null && st.Size > 0) return Core.Human(st.Size);
            return "—";
        }

        /// <summary>
        /// 右栏按钮：按当前这条记录的状态决定「出不出来」，不再一律摆出来灰着。
        /// 2026-12-01 用户反馈：常态 5 颗按钮里 2 颗永远点不动，看着像一堆工具其实多半没用。
        /// 可见即能用，所以 Enabled 直接跟着 Visible 走。
        /// </summary>
        private void UpdateButtons()
        {
            WsDownload sel = Sel();
            bool has = sel != null;
            bool down = has && (sel.Running || sel.Paused);
            string realFile = FileOf(sel);          // 记录里没存路径时按工坊 ID 认文件，别让按钮跟着消失
            bool onDisk = realFile.Length > 0;
            // 2026-12-02 用户要求：文件已经下好、结构也完整时，这颗按钮不该叫「重新下载」——
            // 点一次就是几十上百兆重下一遍，多出来的 disk 副本还会滚成「(2)(3)」。
            // 换成「检查完整性」：点下去先校验 vpk 结构，完整就只报一句，不重下；坏了才走重下。
            bool intact = false;
            if (has)
            {
                string why0;
                try { intact = WsState.IsIntact(realFile, out why0); } catch { intact = false; }   // 按真实文件判，别让「检查完整性」变成重下 350MB
            }
            btnAgain.Text = intact ? Lang.S("检查完整性") : Lang.S("重新下载");
            btnAgain.Visible = has && sel.Url.Length > 0 && !(sel.Running || sel.Paused);
            btnPause.Visible = down;
            btnPause.Text = sel != null && sel.Paused ? Lang.S("继续") : Lang.S("暂停");
            btnCancel.Visible = down;
            btnLocate.Visible = onDisk;
            // 2026-12-08 用户反馈「下载管理的异常项目不能删除」：失败/缺件记录在磁盘上根本没有文件，
            // 原来这颗按钮跟 FileOf 一起消失，异常条目就永远留在列表里。文件不在时改叫「移除这条记录」。
            btnDelete.Visible = has && !down;
            btnDelete.Text = Lang.S(onDisk ? "从磁盘删除" : "移除这条记录");
            foreach (FlatButton b in new FlatButton[] { btnAgain, btnPause, btnCancel, btnLocate, btnDelete })
                b.Enabled = b.Visible;
            LayoutButtons();
        }

        /// <summary>进度目标值：开了「减少动态效果」就直接到位，否则交给 barAnim 追。</summary>
        private void SetBarTarget(int pct)
        {
            barTarget = pct;
            if (!Theme.MotionEnabled)
            {
                try { bar.Value = pct; } catch { }
                barAnim.Stop();
                return;
            }
            if (!barAnim.Enabled) barAnim.Start();
        }

        /// <summary>
        /// 只刷「正在下载」那一小块：进度条 + 已下 / 总量。
        /// 总大小还没拿到时走不确定态（Marquee），不画成 0% —— 0% 一动不动看着就是卡死，
        /// 可其实字节一直在进来（12-07 用户反馈）。
        /// </summary>
        private void UpdateProgOf(WsDownload sel)
        {
            bool running = sel != null && (sel.Running || sel.Paused);
            bar.Visible = running;
            lblProgLeft.Visible = running;
            lblProgRight.Visible = running;
            if (!running) return;
            long got = sel.Got, size = sel.Size;
            if (size > 0)
            {
                if (bar.Style != ProgressBarStyle.Blocks) bar.Style = ProgressBarStyle.Blocks;
                int pct = (int)Math.Min(100, got * 100 / size);
                SetBarTarget(Math.Max(0, Math.Min(100, pct)));
                lblProgLeft.Text = Core.Human(got) + " / " + Core.Human(size);
                lblProgRight.Text = pct + "%" + (sel.Paused ? " · 已中断" : "");
            }
            else
            {
                if (bar.Style != ProgressBarStyle.Marquee)
                {
                    bar.Style = ProgressBarStyle.Marquee;
                    bar.MarqueeAnimationSpeed = 40;
                }
                lblProgLeft.Text = Core.Human(got);
                lblProgRight.Text = sel.Paused ? "已中断" : "总大小未知";
            }
        }

        /// <summary>列表结构没变时用这个：只把「正在下」的数字往前推，不重建整张列表。</summary>
        private void RefreshLiveOnly()
        {
            if (IsDisposed) return;
            UpdateProgOf(Sel());
            rows.Invalidate();
        }

        /// <summary>
        /// 摆按钮：主操作（检查完整性 / 重新下载）独占一行、占满整栏；
        /// 其余按文字宽度从左往右排，放不下再换行。12-04 删掉「改位置」后，把那一格还给主按钮。
        /// </summary>
        private void LayoutButtons()
        {
            if (btnInnerW <= 0) return;
            int x0 = S(12), rightEdge = S(12) + btnInnerW, h = S(30), gap = S(8);
            int y = btnRowY;
            if (btnAgain.Visible)
            {
                btnAgain.SetBounds(x0, y, btnInnerW, h);
                y += h + gap;
            }
            int x = x0;
            foreach (FlatButton b in new FlatButton[] { btnPause, btnCancel, btnLocate, btnDelete })
            {
                if (!b.Visible) continue;
                int w = S(Theme.FitW(b.Text ?? "", Theme.UI, 76, 26));
                if (x + w > rightEdge && x > x0) { x = x0; y += h + gap; }
                b.SetBounds(x, y, w, h);
                x += w + gap;
            }
        }

        private void UpdateDetail()
        {
            WsDownload sel = Sel();
            bool has = sel != null;
            foreach (Control c in new Control[] { hero, lblTitle, lblMeta, lblState, lblPath })
                c.Visible = has;
            UpdateButtons();                     // 按钮显隐只走 UpdateButtons 一处，别在这里各改各的
            if (!has) return;
            WsState.Info st = WsState.Of(sel.Id);
            hero.Image = null;
            Image cov = Cover(sel);
            hero.Image = cov != null ? cov : Placeholder();
            lblTitle.Text = sel.Title.Length > 0 ? sel.Title : ("workshop_" + sel.Id);
            lblMeta.Text = "工坊 " + sel.Id + " · " + (st.Updated > 0 ? "下载时版本 " + WsText.Ago(st.Updated) : "老记录没存版本") + WorkshopDownloads.ParentText(sel.Id);
            string badge = BadgeText(st, sel);
            lblState.Text = (badge.Length > 0 ? badge : "✓ 已下载") + " · " + Lang.S("本地启用");
            lblState.ForeColor = st.Anomaly || sel.Paused ? Theme.Warn : Theme.Ok;
            if (st.State == WsState.Broken || st.State == WsState.Failed) lblState.ForeColor = Theme.Accent;
            string realFile = FileOf(sel);
            lblPath.Text = "保存到：" + (realFile.Length > 0 ? Path.GetDirectoryName(realFile) : "—");
            UpdateProgOf(sel);
        }

        internal int ItemCountForTest() { return data.Count; }
        /// <summary>自检：胶囊要能点中自己（画在哪就得能点哪）、顶边贴卡片高度中点、底边不许压到卡片下沿。</summary>
        internal string ChipsForTest()
        {
            int hit = 0, gapMin = int.MaxValue, topOff = 0;
            foreach (KeyValuePair<int, Rectangle> kv in chipOf)
            {
                Point c = new Point(kv.Value.Left + kv.Value.Width / 2, kv.Value.Top + kv.Value.Height / 2);
                if (ChipAt(c) == kv.Key) hit++;
                Rectangle cr;
                if (cardOf.TryGetValue(kv.Key, out cr))
                {
                    int gap = cr.Bottom - kv.Value.Bottom;
                    if (gap < gapMin) gapMin = gap;
                    topOff = kv.Value.Top - (cr.Top + cr.Height / 2);
                }
            }
            if (gapMin == int.MaxValue) gapMin = -1;
            return "chips=" + chipOf.Count + " hit=" + hit + " 顶边距中点=" + topOff + "px 底边留空=" + gapMin + "px";
        }

        /// <summary>已经画出来的胶囊个数：>0 说明列表这一帧真的走过自绘（截图前用它判"画面好了没"）。</summary>
        internal int ChipCountForTest() { return chipOf.Count; }

        /// <summary>自检：右栏这排按钮摆在哪（画在哪就得能点哪，不许压边、不许叠）。</summary>
        internal string ButtonsForTest()
        {
            string s = "innerW=" + btnInnerW + " ";
            foreach (FlatButton b in new FlatButton[] { btnAgain, btnPause, btnCancel, btnLocate, btnDelete })
                if (b.Visible) s += "[" + (b.Text ?? "") + " " + b.Left + "," + b.Top + " " + b.Width + "x" + b.Height + "] ";
            return s;
        }

        /// <summary>自检：单独把右栏画成一张图。PrintWindow 抓嵌套面板会漏子控件，截出来是一整块黑。</summary>
        internal void RightPanelShotForTest(string path)
        {
            using (Bitmap b = new Bitmap(Math.Max(1, right.Width), Math.Max(1, right.Height)))
            {
                right.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
                b.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        internal string ItemsDumpForTest()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("rowsH=" + rows.Height + " total=" + totalHeight + " ");
            for (int i = 0; i < data.Count; i++)
                sb.Append("[" + data[i].Title.Substring(0, Math.Min(10, data[i].Title.Length)) + " lv=" + levelOf[i] + " y=" + (yOf[i] - scroll) + "] ");
            return sb.ToString();
        }

        /// <summary>
        /// 「检查完整性」：结构完整就只报一句、不重下；缺件或坏包返回 false，交给 Redownload 去修。
        /// 校验本身走 WsState.IsIntact（同一份文件按 路径+大小+时间 缓存，不会每次都重读 119MB 的目录表）。
        /// </summary>
        /// <summary>
        /// 「全部检查」：把「我的下载」里每一条都过一遍 —— 先联网问作者有没有更新，再逐个校验 vpk 结构。
        /// 只诊断、不自动下载：缺件的把名字列出来，要不要修由用户自己点（2026-12-04 用户要求）。
        /// 放后台线程跑：几十条记录要读目录表，UI 线程会卡。
        /// </summary>
        private void CheckAll()
        {
            if (checkAllBusy) return;
            List<WsDownload> all = WorkshopDownloads.All();
            if (all.Count == 0) return;
            checkAllBusy = true;
            btnCheckAll.Enabled = false;
            SetStatusNote(Lang.S("正在检查全部 MOD…"));
            Thread t = new Thread(delegate()
            {
                int total = all.Count, ok = 0, bad = 0, upd = 0;
                List<string> badNames = new List<string>();
                try
                {
                    // 1) 更新：接口一次问 100 条；CheckUpdates 会把「服务器最新版本」回填进索引
                    try { Workshop.CheckUpdates(null); } catch { }
                    // 2) 完整性：按真实文件逐条校验（WsState 有缓存，不会每条都重读整份目录表）
                    for (int i = 0; i < all.Count; i++)
                    {
                        WsDownload d = all[i];
                        if (d == null || d.Running) continue;
                        string f = FileOf(d);
                        string why = "";
                        bool intact = false;
                        try { intact = WsState.IsIntact(f, out why); } catch { intact = false; }
                        if (intact) ok++;
                        else
                        {
                            bad++;
                            if (badNames.Count < 8) badNames.Add(d.Title.Length > 0 ? d.Title : d.Id);
                        }
                    }
                    // 3) 有更新的：上一步已经把最新版本写回去了，这里按状态数
                    for (int i = 0; i < all.Count; i++)
                    {
                        try { if (WsState.Of(all[i].Id).State == WsState.HasUpdate) upd++; } catch { }
                    }
                }
                catch (Exception ex) { Core.Log("FAIL", "全部检查出错：" + ex.Message); }
                string[] badArr = badNames.ToArray();
                int okF = ok, badF = bad, updF = upd, totF = total;
                try
                {
                    if (IsDisposed || !IsHandleCreated) return;
                    BeginInvoke((MethodInvoker)delegate()
                    {
                        checkAllBusy = false;
                        btnCheckAll.Enabled = true;
                        RefreshPage();
                        string tail = "";
                        if (badF > 0)
                            tail = Lang.F(" · 缺件 {0}：", badF) + string.Join("、", badArr) + (badF > badArr.Length ? "…" : "");
                        SetStatusNote(Lang.F("全部检查完成：共 {0} 条 · 完整 {1} · 有更新 {2}", totF, okF, updF) + tail);
                    });
                }
                catch { }
            });
            t.IsBackground = true;
            t.Priority = ThreadPriority.BelowNormal;
            t.Start();
        }

        /// <summary>后台查完更新（可能在别的线程）：只置脏，交给 drip 在 UI 线程把更新条刷出来。</summary>
        private void OnUpdatesChecked()
        {
            dirty = true;
        }

        /// <summary>
        /// 点更新条：先挑要更新哪些（UpdateForm 的勾选窗口），再逐条覆盖下载。
        /// 这个窗口以前只有自检在 new，用户既看不到也下不了（2026-12-05 用户定 A，接回真入口）。
        /// </summary>
        private void ShowUpdatePick()
        {
            if (updBusy) return;
            List<Workshop.UpdateInfo> src = Workshop.LastUpdates;
            if (src == null || src.Count == 0) return;
            using (UpdateForm f = new UpdateForm(new List<Workshop.UpdateInfo>(src)))
            {
                if (f.ShowDialog(FindForm()) != DialogResult.OK) return;
                if (f.Selected.Count == 0) return;
                RunUpdates(f.Selected);
            }
        }

        /// <summary>
        /// 批量更新：一条条覆盖原文件（文件名不动，档位不变）。
        /// 走和画廊同一条下载线（Workshop.Download + WorkshopDownloads 记录），所以「下载中」里看得到进度、能暂停取消，
        /// 状态也只认 WsState —— 另起一套下载器就会和这套打架。
        /// </summary>
        private void RunUpdates(List<Workshop.UpdateInfo> todo)
        {
            if (todo == null || todo.Count == 0) return;
            if (updBusy) return;
            updBusy = true;
            btnUpd.Enabled = false;
            SetStatusNote(Lang.F("正在更新 {0} 个 MOD…", todo.Count));
            List<Workshop.UpdateInfo> list = new List<Workshop.UpdateInfo>(todo);
            Thread t = new Thread(delegate()
            {
                int ok = 0, bad = 0;
                string firstBad = "";
                string dir = "";
                try { dir = Workshop.DestDir(); } catch (Exception ex) { Core.Log("FAIL", "更新：库目录不可用 " + ex.Message); }
                foreach (Workshop.UpdateInfo u in list)
                {
                    WsItem it = u == null ? null : u.Item;
                    if (it == null || string.IsNullOrEmpty(it.Id) || dir.Length == 0) { bad++; continue; }
                    // 文件名沿用本机这一份：只换内容，别改用户在方案里认的那个档
                    string name = (u.Rec != null && !string.IsNullOrEmpty(u.Rec.File)) ? u.Rec.File : Workshop.SafeFileName(it.Title, it.Id);
                    string dest = Path.Combine(dir, name);
                    try
                    {
                        WorkshopDownloads.Begin(it.Id, it.Title, it.Url, dir);
                        string saved = "", note = "";
                        Workshop.Download(it, dest, delegate(long got, long total)
                        {
                            WorkshopDownloads.Progress(it.Id, got, total);
                        }, out saved, out note, WorkshopDownloads.Ctl(it.Id));
                        string real = string.IsNullOrEmpty(saved) ? dest : saved;
                        long size = 0;
                        try { size = new FileInfo(real).Length; } catch { }
                        Workshop.RememberDownload(it.Id, Path.GetFileName(real), it.Updated, size);
                        WorkshopDownloads.Finish(it.Id, true, real, size, note);
                        ok++;
                    }
                    catch (WsNet.DlAbort ab)
                    {
                        // 用户在「下载中」点了暂停/取消：不是失败，别算进 bad（取消的另算也没意义，这里只报成几个）
                        try { WorkshopDownloads.Finish(it.Id, false, dest, 0, Lang.S(ab.Canceled ? "已取消" : "已暂停")); } catch { }
                        if (!ab.Canceled) bad++;
                    }
                    catch (Exception ex)
                    {
                        bad++;
                        if (firstBad.Length == 0) firstBad = ex.Message;
                        try { WorkshopDownloads.Finish(it.Id, false, dest, 0, ex.Message); } catch { }
                        try { Workshop.CleanPartial(dest); } catch { }
                    }
                }
                int okF = ok, badF = bad;
                string badWhy = firstBad;
                try
                {
                    if (IsDisposed || !IsHandleCreated) return;
                    BeginInvoke((MethodInvoker)delegate()
                    {
                        updBusy = false;
                        btnUpd.Enabled = true;
                        // 全成了就把缓存清掉，条子收起来；有失败就留着，让用户再点一次重试
                        if (badF == 0) Workshop.LastUpdates = null;
                        string msg = Lang.F("更新完成：成 {0} 个", okF);
                        if (badF > 0) msg += Lang.F("，失败 {0} 个", badF) + (badWhy.Length > 0 ? "（" + badWhy + "）" : "");
                        SetStatusNote(msg);
                        RefreshPage();
                        // 文件换了，主界面库要重扫（大小/时间都变了），方案树跟着刷
                        try { if (owner != null) owner.RefreshAfterImport(); } catch { }
                    });
                }
                catch { }
            });
            t.IsBackground = true;
            t.Priority = ThreadPriority.BelowNormal;
            t.Start();
        }

        /// <summary>状态行写一句话并压住几秒（300ms 的合并刷新不会立刻把它冲掉）。</summary>
        private void SetStatusNote(string text)
        {
            statusNote = text == null ? "" : text;
            lblStatus.Text = statusNote;
            statusTimer.Stop();
            statusTimer.Start();          // 6 秒后自动收回常态统计
        }
        private int VerifyIntact()
        {
            WsDownload d = Sel();
            if (d == null) return 2;
            // 2026-12-04 用户报：只校验了主 MOD，配套坏了不提示 —— 把这条名下的配套 / 子项一起查
            List<WsDownload> targets = new List<WsDownload>();
            targets.Add(d);
            List<WsDownload> kids = new List<WsDownload>();
            try { kids = WorkshopDownloads.KidsOf(d.Id); } catch { }
            for (int i = 0; i < kids.Count; i++) targets.Add(kids[i]);

            List<WsDownload> badItems = new List<WsDownload>();
            List<string> badNames = new List<string>();
            long okBytes = 0;
            for (int i = 0; i < targets.Count; i++)
            {
                WsDownload one = targets[i];
                string file = FileOf(one);
                // 文件根本没落地（记录里没路径、磁盘上也找不到）：没有东西可删，直接排进重下队列。
                // 2026-12-07 用户报：缺件时点「重新下载」只弹一句「删不掉：没有文件路径」，根本不下载。
                if (string.IsNullOrEmpty(file))
                {
                    badItems.Add(one);
                    badNames.Add(one.Title.Length > 0 ? one.Title : one.Id);
                    continue;
                }
                string why = "";
                bool ok = false;
                try { ok = WsState.IsIntact(file, out why); } catch { ok = false; }
                if (ok)
                {
                    try { okBytes += new FileInfo(file).Length; } catch { }
                    continue;
                }
                // 2026-12-04 用户定：不完整的直接删干净再重下，别在原残包旁边再落一份新的
                string delWhy = "";
                bool gone = false;
                try { gone = WsNet.DeleteBroken(file, out delWhy); } catch { gone = false; }
                if (!gone)
                {
                    lblStatus.Text = Lang.S("校验没通过：") + (one.Title.Length > 0 ? one.Title : one.Id)
                        + Lang.S("（") + (why.Length > 0 ? why : "文件不在") + Lang.S("）删不掉：") + delWhy
                        + Lang.S("，先把游戏关掉再点一次。");
                    return 2;
                }
                badItems.Add(one);
                badNames.Add(one.Title.Length > 0 ? one.Title : one.Id);
            }
            if (badItems.Count == 0)
            {
                lblStatus.Text = Lang.S("已校验：结构完整") + (okBytes > 0 ? "（" + Core.Human(okBytes) + "）" : "")
                    + (kids.Count > 0 ? Lang.F("，含 {0} 个配套", kids.Count) : "")
                    + Lang.S("，不用重新下载。");
                return 0;
            }
            string badText = "";
            for (int i = 0; i < badNames.Count; i++) badText += (i > 0 ? "、" : "") + badNames[i];
            lblStatus.Text = Lang.S("校验没通过：") + badText + Lang.S("，已清理，正在重新下载…");
            for (int i = 0; i < badItems.Count; i++) Redownload(badItems[i], false);
            return 1;
        }
        private void Redownload(bool askOverwrite)
        {
            Redownload(Sel(), askOverwrite);
        }

        private void Redownload(WsDownload d, bool askOverwrite)
        {
            if (d == null) return;
            if (d.Url.Length == 0)
            {
                lblStatus.Text = Lang.S("这条没记下下载直链（老记录），回创意工坊重新点一次下载。");
                return;
            }
            // 已经在下的时候再点「重新下载」：原来会拿掉记录另起线程，两个线程写同一个文件。
            if (WorkshopDownloads.Running(d.Id))
            {
                lblStatus.Text = Lang.S("这条正在下载中，先别重复点。");
                return;
            }
            string dir;
            try { dir = Workshop.DestDir(); } catch (Exception ex) { lblStatus.Text = ex.Message; return; }
            string name = Workshop.SafeFileName(d.Title.Length > 0 ? d.Title : ("workshop_" + d.Id), d.Id);
            string dest = Path.Combine(dir, name);
            if (askOverwrite && File.Exists(dest))
            {
                string askOver = "磁盘上已经有同名文件：\r\n" + name + "\r\n\r\n重新下载会覆盖它（旧的那份会被替换掉）。继续吗？";
                if (MessageBox.Show(this, askOver, "重新下载", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            }
            try { Workshop.CleanPartial(dest); } catch { }
            WorkshopDownloads.Begin(d.Id, d.Title, d.Url, dir);
            WsNet.DlCtl ctl = WorkshopDownloads.Ctl(d.Id);
            WsItem it = new WsItem();
            it.Id = d.Id; it.Title = d.Title; it.Url = d.Url;
            Thread t = new Thread(delegate()
            {
                try
                {
                    string saved, note;
                    Workshop.Download(it, dest, delegate(long got, long total) { WorkshopDownloads.Progress(d.Id, got, total); }, out saved, out note, ctl);
                    if (!string.IsNullOrEmpty(saved)) dest = saved;
                    Workshop.SavePreview(it, dest);
                    string rn = Workshop.RenameToAddonTitle(dest);
                    if (rn != null) dest = Path.Combine(Path.GetDirectoryName(dest) ?? dir, rn);
                    long size = 0;
                    try { size = new FileInfo(dest).Length; } catch { }
                    Workshop.RememberDownload(d.Id, Path.GetFileName(dest), it.Updated, size);
                    WorkshopDownloads.Finish(d.Id, true, dest, size, "");
                    Core.Log("OK", "工坊：下载完成 " + d.Id + " → " + dest);
                    // 从下载页下完（重新下载 / 续传）也要走「重扫 + 重建方案树 + 自动启用」，
                    // 以前只有画廊那条路会刷，这里下完树还是旧的（12-02 用户反馈）
                    string justName = Path.GetFileName(dest);
                    // 12-07：重扫/重建树是主窗口的活，必须在 UI 线程做。以前直接在下载线程里调，
                    // RefreshAfterImport 头一句就是 SetBusy/SetStatus，跨线程直接抛 —— 抛出来又被下面的
                    // catch 当成「下载失败」，把下好的文件记成失败。
                    if (owner != null) owner.SafeBeginInvoke(delegate() { owner.RefreshAfterImport(justName); });
                }
                catch (WsNet.DlAbort ab)
                {
                    if (ab.Canceled) { try { Workshop.CleanPartial(dest); } catch { } WorkshopDownloads.Cancel(d.Id); }
                    else WorkshopDownloads.Pause(d.Id);
                }
                catch (Exception ex)
                {
                    WorkshopDownloads.Finish(d.Id, false, dest, 0, ex.Message);
                    Core.Log("FAIL", "工坊：下载失败 " + d.Id + "：" + ex.Message);
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void PauseOrResume()
        {
            WsDownload d = Sel();
            if (d == null) return;
            if (d.Paused) { Redownload(false); return; }
            if (!d.Running) return;
            WorkshopDownloads.RequestPause(d.Id);
            lblStatus.Text = Lang.S("正在暂停…");
        }

        private void CancelTask()
        {
            WsDownload d = Sel();
            if (d == null) return;
            string ask = "取消这次下载？\r\n\r\n本次没下完的部分会清掉，已经下好的 MOD 文件不受影响。\r\n想留着进度下次接着下，就选「否」，再点暂停。";
            if (MessageBox.Show(this, ask, "取消下载", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            WorkshopDownloads.RequestCancel(d.Id);
            WorkshopDownloads.Cancel(d.Id);
            lblStatus.Text = Lang.S("已取消");
        }

        /// <summary>
        /// 移除记录时能顺手清掉的残留文件（2026-12-08 用户定：不能只摘记录、把坏包留在游戏目录里）。
        /// 只认三种：记录里的原路径、它的 *.part 临时件、按工坊 ID 命名的 vpk。别的文件一律不碰。
        /// </summary>
        private static List<string> ResidueOf(WsDownload d)
        {
            List<string> res = new List<string>();
            if (d == null) return res;
            try
            {
                if (!string.IsNullOrEmpty(d.Path))
                {
                    if (File.Exists(d.Path)) res.Add(d.Path);
                    string dir = Path.GetDirectoryName(d.Path);
                    string name = Path.GetFileName(d.Path);
                    if (!string.IsNullOrEmpty(dir) && name.Length > 0)
                    {
                        try
                        {
                            foreach (string f in Directory.GetFiles(dir, name + "*.part"))
                                if (!res.Contains(f)) res.Add(f);
                        }
                        catch { }
                    }
                }
                string id = d.Id == null ? "" : d.Id;
                if (id.Length > 0)
                {
                    WsState.Info st = WsState.Of(id);
                    if (!string.IsNullOrEmpty(st.File) && File.Exists(st.File) && !res.Contains(st.File)) res.Add(st.File);
                    try
                    {
                        string dd = Workshop.DestDir();
                        if (!string.IsNullOrEmpty(dd))
                        {
                            string idv = Path.Combine(dd, id + ".vpk");
                            if (File.Exists(idv) && !res.Contains(idv)) res.Add(idv);
                            // 项目自己的 workshop 子目录（扫库日志里出现过 addons\workshop\<id>.vpk）也认一份
                            string idw = Path.Combine(Path.Combine(dd, "workshop"), id + ".vpk");
                            if (File.Exists(idw) && !res.Contains(idw)) res.Add(idw);
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return res;
        }

        /// <summary>自检用：只算「移除记录时能定位到哪些残留」，一个文件都不删。</summary>
        internal string ResidueProbeForTest(string id)
        {
            WsDownload d = new WsDownload();
            d.Id = id == null ? "" : id;
            List<string> res = ResidueOf(d);
            string s = "残留探针 id=" + d.Id + " 找到 " + res.Count + " 个：";
            foreach (string f in res)
            {
                long len = 0;
                try { len = new FileInfo(f).Length; } catch { }
                s += " " + Path.GetFileName(f) + "(" + Core.Human(len) + ")";
            }
            return s;
        }

        private void DeleteFile()
        {
            WsDownload d = Sel();
            if (d == null) return;
            string file = FileOf(d);
            if (file.Length == 0)
            {
                // 磁盘上找不到这条记录对应的文件（失败 / 缺件 / 早就删过的）：移除记录时，
                // 能定位到的残留（原路径、*.part 临时件、按工坊 ID 命名的 vpk）一起删掉，别把坏包留在游戏目录里白占位置。
                List<string> res = ResidueOf(d);
                string ask;
                if (res.Count == 0)
                {
                    ask = "磁盘上已经找不到这个文件了，把这条记录从列表里移掉？";
                }
                else
                {
                    ask = "移除这条记录时，磁盘上这些留下的文件会自动一起删掉（不用你再手动清）：\r\n\r\n";
                    int shown = 0;
                    foreach (string f in res)
                    {
                        if (shown >= 3) { ask += "  · …还有 " + (res.Count - 3) + " 个\r\n"; break; }
                        long len = 0;
                        try { len = new FileInfo(f).Length; } catch { }
                        ask += "  · " + Path.GetFileName(f) + "（" + Core.Human(len) + "）\r\n";
                        shown++;
                    }
                    ask += "\r\n继续移除？";
                }
                if (MessageBox.Show(this, ask, "移除记录", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
                int gone = 0;
                foreach (string f in res)
                {
                    try { File.Delete(f); gone++; } catch { }
                    try
                    {
                        foreach (string side in Work.Sides(f))
                        {
                            try { File.Delete(side); } catch { }
                        }
                    }
                    catch { }
                }
                try
                {
                    string addons = Path.Combine(Path.Combine(Core.Cfg.GameRoot, "left4dead2"), "addons");
                    foreach (string f in res)
                    {
                        string here = Path.GetDirectoryName(f);
                        if (here != null && string.Equals(Path.GetFullPath(here).TrimEnd('\\'),
                                Path.GetFullPath(addons).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                            AddonList.Remove(Core.Cfg.GameRoot, new string[] { Path.GetFileName(f) });
                    }
                }
                catch { }
                if (!string.IsNullOrEmpty(d.Id)) { try { Workshop.ForgetDownloaded(d.Id); } catch { } }
                try { WorkshopDownloads.Remove(d); } catch { }
                try { if (owner != null) owner.AfterDownloadDeleted(d.Id); } catch { }
                lblStatus.Text = res.Count > 0 ? ("已移除记录，并删掉残留 " + gone + " 个文件") : "已移除记录";
                return;
            }
            if (MessageBox.Show(this, "把这个文件删掉？", "从磁盘删除", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            try
            {
                File.Delete(file);
                // 和方案树 / 已装开关同一个口径：同名配图（工坊包是 vpk + 图分开放的）一起带走
                foreach (string side in Work.Sides(file))
                {
                    try { File.Delete(side); } catch { }
                }
                // 删的是游戏 addons 里那一份时，addonlist 里的登记也要摘掉，别留一条指向空气的开关
                try
                {
                    string addons = Path.Combine(Path.Combine(Core.Cfg.GameRoot, "left4dead2"), "addons");
                    string here = Path.GetDirectoryName(file);
                    if (here != null && string.Equals(Path.GetFullPath(here).TrimEnd('\\'),
                            Path.GetFullPath(addons).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                        AddonList.Remove(Core.Cfg.GameRoot, new string[] { Path.GetFileName(file) });
                }
                catch { }
                if (!string.IsNullOrEmpty(d.Id))
                {
                    try { Workshop.ForgetDownloaded(d.Id); } catch { }
                }
                WorkshopDownloads.Remove(d);
                if (owner != null) owner.AfterDownloadDeleted(d.Id);
                lblStatus.Text = "已删除：" + Path.GetFileName(file);
            }
            catch (Exception ex) { lblStatus.Text = "删不掉：" + ex.Message; }
        }

        private void Locate()
        {
            WsDownload d = Sel();
            string file = FileOf(d);
            if (file.Length == 0) return;
            try { Process.Start("explorer.exe", "/select,\"" + file + "\""); } catch { }
        }

        private void OpenFolder(string dir)
        {
            try { if (!string.IsNullOrEmpty(dir)) Process.Start("explorer.exe", "\"" + dir + "\""); } catch { }
        }
    }
}
