using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace Installer
{
    /// <summary>
    /// 卡片网格：一张图 + 一个名字，按窗口宽度自动决定列数。
    ///
    /// 为什么自绘而不是 ListView：ListView 做不出等高卡片、图片裁切、悬停描边这些，
    /// 硬塞大图标模式又会把标题挤成一行省略号。这里一屏最多几十张卡，自绘更省事也更像样。
    ///
    /// 缩略图一律异步：先画面的壳，图到了再补，绝不让滚动卡在网络上。
    /// 只给「当前视口里」的卡片排队，翻到哪儿下到哪儿 —— 一页 30 个全下会白烧流量。
    /// </summary>
    internal sealed class WsCardGrid : Control
    {
        /// <summary>当前墙按哪一档排（趋势 / 最高评价 / 最新发布 / 最近更新）：卡片底部那行数字跟着换，
        /// 否则「最高评价」下写订阅数、订阅数忽高忽低，看着像排序乱了（2026-12-08 用户选 A）。</summary>
        internal string SortMode = "trend";
        const int ThumbW = 480;        // 统一按这个尺寸下载，缩放交给 DrawImage，窗口拉伸不用重下
        const int ThumbH = 270;

        private List<WsItem> items = new List<WsItem>();
        private readonly Dictionary<string, Image> imgs = new Dictionary<string, Image>(StringComparer.Ordinal);
        private readonly HashSet<string> pending = new HashSet<string>(StringComparer.Ordinal);
        private readonly Queue<WsItem> queue = new Queue<WsItem>();
        /// <summary>视口内的加急队列：先出这一队，再出预扫那队（2026-12-02）。</summary>
        private readonly Queue<WsItem> hot = new Queue<WsItem>();
        /// <summary>已经查过本地缓存的 id：命中就进了 imgs，没命中再排联网，别每帧重查。</summary>
        private readonly HashSet<string> cacheTried = new HashSet<string>(StringComparer.Ordinal);
        private readonly object gate = new object();   // imgs / pending / queue 共用：跨线程读写必须同一把锁
        private int hover = -1;
        // 画面内的动图自动播（2026-12-08 用户定）：只解“当前视口里”的卡片帧，滚出画面立刻释放；
        // 不给整墙一次性解帧，也不靠鼠标悬停触发。一帧只重画对应的那一格。
        private readonly Dictionary<string, WsAnim> vAnim = new Dictionary<string, WsAnim>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> vFrame = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> vLeft = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly HashSet<string> vVisible = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> vLoading = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> vNoAnim = new HashSet<string>(StringComparer.Ordinal);   // 静态图：查过一次就别再查
        private readonly Queue<string> vQueue = new Queue<string>();
        private readonly object vGate = new object();
        private int vWorkerOn;
        private int vToken;
        private readonly System.Windows.Forms.Timer aTick = new System.Windows.Forms.Timer();
        // 2026-12-08（用户选 B）：卡片墙上没星级的条目，后台一条一条补抓，限速跑，别和滚动抢网络
        private readonly List<WsItem> ratingQueue = new List<WsItem>();
        private readonly System.Windows.Forms.Timer ratingTick = new System.Windows.Forms.Timer();
        private bool ratingBusy;
        private int ratingFails;
        private int ratingToken;
        // 卡片位图缓存：每张卡渲染一次成位图，滚动/重绘时只贴图。
        // 没有它，每次滚一格要把可见的十几张卡全部现场重画（圆角路径 + 图片裁切 + 两段
        // WordBreak 文字排版），这就是滚动发卡/卡顿的主因。
        private readonly Dictionary<string, Bitmap> cardCache = new Dictionary<string, Bitmap>(StringComparer.Ordinal);
        private int cacheW = -1;                // 缓存生成时的卡宽：宽度变了全部作废
        private readonly Dictionary<string, string> cardSig = new Dictionary<string, string>(StringComparer.Ordinal);   // 位图对应的文字签名：签名变了就重渲染那一张
        // 12-05：末行铺满时那几张大卡的位图单独存一份 —— 尺寸和普通卡不同，混在一个字典里会互相清缓存（每帧全墙重渲染）
        private readonly Dictionary<string, Bitmap> lastCache = new Dictionary<string, Bitmap>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> lastSig = new Dictionary<string, string>(StringComparer.Ordinal);
        private int lastCardW = -1, lastCardH = -1;
        private int cols = 1, cardW = 240, cardH = 200, gap = 12, imgH = 135;
        private int lastW = -1;

        /// <summary>点中一张卡。</summary>
        public event Action<WsItem> Activated;

        /// <summary>快滑到底了 —— 调用方据此自动加载下一页（只报一次，翻页后重新计）。</summary>
        public event Action NearEnd;

        /// <summary>点了底部的「加载更多」。</summary>
        public event Action FooterClicked;

        /// <summary>卡片墙最下面那一行提示；空串 = 不占位。</summary>
        public string FooterText = "";
        /// <summary>这一行提示能不能点（加载更多 = 能，正在加载 / 已到底 = 不能）。</summary>
        public bool FooterClickable;

        /// <summary>到底了：最后一行不满就把这一行整体居中，别让右侧空着半行（12-05 用户定 A）。</summary>
        public bool CenterLastRow;

        /// <summary>样例模式：不联网，用代码画的色块占位，截图自检才能看出卡片排得对不对。</summary>
        public bool SampleMode;

        // ---- 勾选模式（前置底座窗口用，2026-12-02）：点卡片 = 勾上/取消，不触发 Activated ----
        public bool CheckMode;
        public readonly HashSet<string> CheckedIds = new HashSet<string>(StringComparer.Ordinal);
        /// <summary>卡上标「有新版」的 id（只有检查更新真查出更新的才进来）。</summary>
        public readonly HashSet<string> UpdatedIds = new HashSet<string>(StringComparer.Ordinal);
        public event Action<WsItem> CheckChanged;
        /// <summary>全部一次上墙：不等封面一张张到位（前置底座那种以文字为主的墙用）。</summary>
        public bool ShowAll;
        /// <summary>数据还没回来：没封面地址的卡先写「加载中…」，别一打开就满墙「无预览图」。</summary>
        public bool LoadingHint;

        /// <summary>骨架屏：>0 时在真实卡片后面铺这么多张占位卡（搜索中 / 翻页中）。</summary>
        public int SkeletonCount;
        private bool skeletonFit;       // true = 按视口铺满模式：窗口尺寸变了要重算，否则会空出一截

        /// <summary>
        /// 一面空墙时的说明（没搜到 / 搜索失败）。以前空态什么都不画，
        /// 用户只看到一片背景色，分不清是「没结果」还是「还在加载」。
        /// </summary>
        public string EmptyText = "";
        public string EmptyHint = "";

        /// <summary>本地库里已经下载过的工坊 ID —— 卡片标「已下载」用，打开窗口时预扫 idmap 填进来。</summary>
        public readonly HashSet<string> DownloadedIds = new HashSet<string>(StringComparer.Ordinal);
        /// <summary>已安装的卡片默认显示成打勾（前置底座窗用；画廊不打开它，勾框只表示用户勾选）。</summary>
        internal bool CheckInstalled;
        /// <summary>「已下载」角标的文案：前置底座窗改成「已安装」，别的窗照旧。</summary>
        internal string OwnedLabel = "已下载";

        /// <summary>真实卡片 + 骨架卡的总数（排版和视口判断都用它）。</summary>
        private int TotalCount { get { return items.Count + SkeletonCount; } }

        /// <summary>
        /// 预扫：把还没滑到的卡片缩略图先排进下载队列（排在队尾，不抢视口内的）。
        /// 用户滑到时图已在缓存里，卡片秒出图。
        /// </summary>
        public void PrimeThumbs(List<WsItem> list)
        {
            if (SampleMode || list == null) return;
            bool added = false;
            foreach (WsItem it in list)
            {
                if (it == null || it.Preview.Length == 0) continue;
                lock (gate)
                {
                    if (imgs.ContainsKey(it.Id) || pending.Contains(it.Id)) continue;
                    queue.Enqueue(it);
                    pending.Add(it.Id);
                }
                added = true;
            }
            if (added) EnsureWorker();
        }

        /// <summary>当前墙上所有的条目（调用方别再自己存一份，容易和追加对不上）。</summary>
        public IList<WsItem> Items { get { return items; } }

        private int nearRow = -1;         // 上一次报过「快到底」时的总行数：行数没变就不重复报

        public WsCardGrid()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Bg;
            ratingTick.Interval = 2600;                     // 没星的卡一条一条补，2.6 秒一条
            ratingTick.Tick += delegate { RatingStep(); };
            enterTimer.Interval = 16;                       // 60fps，动画更顺
            aTick.Interval = 40;
            aTick.Tick += delegate { StepViewAnims(); };
            enterTimer.Tick += delegate
            {
                Invalidate();
                // 谁还在淡就继续刷；都淡完就停表（不再 3 秒一刀切，慢图后到会冻在半透明）
                DateTime now = DateTime.Now;
                bool busy = false;
                foreach (KeyValuePair<string, DateTime> kv in enterAt)
                    if ((now - kv.Value).TotalMilliseconds < Theme.CardEnterMs) { busy = true; break; }
                if (!busy) enterTimer.Stop();
            };
        }

        public void SetItems(List<WsItem> list)
        {
            items = list == null ? new List<WsItem>() : list;
            Workshop.FillStarsFromCache(items);      // 搜索 JSON 没带评分时用本机记下的那份补
            hover = -1;
            StopAllAnims();
            nearRow = -1;
            skeletonFit = false;
            SkeletonCount = 0;
            EmptyText = "";
            EmptyHint = "";
            Pulse.Forget(this);
            PruneCardCache();
            enterAt.Clear();
            lock (gate)
            {
                // 新列表里还在的 Id 把缩略图留下：再搜同一批不必重新读盘、也不会先变回「加载中…」（12-05）
                List<string> gone = new List<string>();
                foreach (string key in imgs.Keys)
                {
                    bool keepIt = false;
                    for (int i = 0; i < items.Count; i++)
                        if (items[i] != null && items[i].Id == key) { keepIt = true; break; }
                    if (!keepIt) gone.Add(key);
                }
                foreach (string key in gone)
                {
                    Image im;
                    if (imgs.TryGetValue(key, out im) && im != null) im.Dispose();
                    imgs.Remove(key);
                }
                pending.Clear();
                queue.Clear();
                hot.Clear();
                cacheTried.Clear();      // 换搜索结果：缓存标记一起清，新的一批重新查
            }
            Relayout();
            KickRatingFill();                // 换了一批结果：没星的条目排队后台补
        }

        /// <summary>
        /// 往后追加一页。**不清图缓存** —— 已经下过的缩略图要留着，否则往下滑一页就把上面的图全丢了，
        /// 滑回去又得重下。这是 SetItems（换搜索结果）和 AppendItems（翻页）最关键的区别。
        /// </summary>
        public void AppendItems(List<WsItem> more)
        {
            if (more == null || more.Count == 0) return;
            items.AddRange(more);
            Workshop.FillStarsFromCache(more);       // 同上：新翻一页也补
            hover = -1;
            skeletonFit = false;
            SkeletonCount = 0;
            Pulse.Forget(this);
            nearRow = -1;                       // 行数变了，允许再报一次「快到底」
            Relayout();
            ScrollHost h = Parent as ScrollHost;
            if (h != null) h.Relayout();
            Invalidate();
            KickRatingFill();                // 新翻一页同样补
        }

        /// <summary>
        /// 铺满当前视口的骨架（搜索开始时调用）。
        ///
        /// 以前调用方传的是写死的张数（12）：1080 宽是 5 列 3 行 = 15 格，
        /// 最后一行只排得下 2 张，右下角空出三格 —— 看着就像"骨架少画了几块"。
        /// 窗口拉宽成 6 列时缺口更大。按视口算，边角就不会再缺。
        /// </summary>
        public void ShowSkeletonFit()
        {
            skeletonFit = true;
            Relayout();
            SkeletonCount = 1;          // 渐进式：只给"下一张"留一个骨架位（2026-12-01 用户定）
            ApplySkeleton();
        }

        /// <summary>追加在已有卡片后面的骨架（翻页中）：整两行，滚下去正好接住，不留半行缺口。</summary>
        public void ShowSkeletonAppend()
        {
            skeletonFit = false;
            Relayout();
            SkeletonCount = 1;          // 翻页也只留一个占位，卡片到了就补
            ApplySkeleton();
        }

        /// <summary>写死张数的铺法（自检用）；传 0 等于撤掉。</summary>
        public void ShowSkeleton(int n)
        {
            skeletonFit = false;
            SkeletonCount = Math.Max(0, n);
            ApplySkeleton();
        }

        private void ApplySkeleton()
        {
            hover = -1;
            if (SkeletonCount > 0) Pulse.Watch(this); else Pulse.Forget(this);
            Relayout();
            ScrollHost h = Parent as ScrollHost;
            if (h != null) h.Relayout();
            Invalidate();
        }

        /// <summary>
        /// 视口能装几格：可见行数（露出一点的那行也算）× 列数，补到整行。
        /// 半行空着比少几格更显眼，所以宁可按整行铺。
        /// </summary>
        private int FitCount()
        {
            int availH = Parent != null ? Parent.ClientSize.Height : Height;
            int step = Math.Max(1, cardH + gap);
            int rows = Math.Max(1, (availH + step - 1) / step);
            int c = Math.Max(1, cols);
            int need = rows * c - items.Count;
            if (need <= 0) return 0;
            if (need % c != 0) need += c - need % c;
            return need;
        }

        /// <summary>
        /// 自检：铺满模式下骨架是否真的盖住了视口、且不留缺口。正常返回 null，有问题返回原因。
        /// 这就是拦住"右下角老空三格"的那个断言。
        /// </summary>
        internal string SkeletonCheck()
        {
            int availH = Parent != null ? Parent.ClientSize.Height : Height;
            int step = Math.Max(1, cardH + gap);
            int wantRows = Math.Max(1, (availH + step - 1) / step);
            int c = Math.Max(1, cols);
            if (SkeletonCount <= 0) return "骨架张数是 0";
            if (SkeletonCount % c != 0)
                return "最后一行缺口：" + SkeletonCount + " 张不是 " + c + " 列的整行";
            int gotRows = (items.Count + SkeletonCount + c - 1) / c;
            if (gotRows < wantRows)
                return "骨架只铺了 " + gotRows + " 行，视口要 " + wantRows + " 行（" + c + " 列）";
            return null;
        }

        internal int ColsForTest { get { return cols; } }
        internal int SkeletonRowsForTest { get { return (items.Count + SkeletonCount + Math.Max(1, cols) - 1) / Math.Max(1, cols); } }

        /// <summary>撤掉骨架（结果到了调用）。</summary>
        public void HideSkeleton()
        {
            if (SkeletonCount == 0) return;
            skeletonFit = false;
            SkeletonCount = 0;
            Pulse.Forget(this);
            Relayout();
            ScrollHost h = Parent as ScrollHost;
            if (h != null) h.Relayout();
            Invalidate();
        }

        /// <summary>按当前宽度重算列数、卡片尺寸和自己的总高度（ScrollHost 靠这个高度决定能不能滚）。</summary>
        public void Relayout()
        {
            int w = Math.Max(Dpi.S(200), Width);
            gap = Theme.G;
            // 12-05：不再由「最小卡宽」反推列数（190 时 1475 的窗口挤出 5 列、每张只有 220 宽）。
            // 桌面 3~4 列最优、5 列是上限，所以按宽度直接定：
            //   ≥1560 → 5 列（卡宽 300 上下）；≥1120 → 4 列（1475 默认窗口 = 4 列、卡宽 350、一屏 4x3=12 张）；
            //   ≥760 → 3 列（900 小窗口 = 3 列、卡宽 281）；再窄按 280 卡宽兜底，最少 1 列。
            if (w >= Dpi.S(1560)) cols = 5;
            else if (w >= Dpi.S(1120)) cols = 4;
            else if (w >= Dpi.S(760)) cols = 3;
            else cols = Math.Max(1, (w + gap) / (Dpi.S(280) + gap));
            cardW = (w - gap * (cols - 1)) / cols;
            imgH = cardW * 9 / 16;
            cardH = imgH + Dpi.S(8) + Dpi.S(40) + Dpi.S(18);
            if (cardW != cacheW) ClearCardCache();      // 卡宽变了，旧位图全作废
            // 加载中去拉窗口：列数变了骨架还停在旧张数，右下角就会空一格。这里跟着重算。
            if (skeletonFit && SkeletonCount > 0) SkeletonCount = FitCount();
            int rows = (TotalCount + cols - 1) / cols;
            int footH = FooterText.Length > 0 ? Dpi.S(64) : 0;
            // 末行铺满时那一行比常规卡高：总高度按「前几行常规 + 末行实际高」算，滚动条才够长
            int h = Math.Max(Dpi.S(60), rows * (cardH + gap) + gap + footH + Math.Max(0, LastRowH() - cardH));
            // 一面空墙：撑到宿主可视区那么高，居中那句说明才有地方落 ——
            // 否则控件只有 60px 高，文字画在 300px 处直接被裁掉（第一版就是这样，一片空白）。
            if (rows == 0 && EmptyText.Length > 0 && Parent != null && Parent.ClientSize.Height > h)
                h = Parent.ClientSize.Height;
            if (Height != h) Height = h;
            Invalidate();
        }

        private void ClearCardCache()
        {
            foreach (Bitmap b in cardCache.Values) if (b != null) b.Dispose();
            cardCache.Clear();
            cardSig.Clear();
            cacheW = -1;
            foreach (Bitmap lb in lastCache.Values) if (lb != null) lb.Dispose();
            lastCache.Clear();
            lastSig.Clear();
            lastCardW = -1; lastCardH = -1;
        }

        /// <summary>卡片位图对应的文字签名：影响画面内容的字段都算进来，签名一致才复用旧图。</summary>
        private string SigOf(WsItem it)
        {
            bool owned = DownloadedIds.Contains(it.Id);
            bool on = CheckMode && (CheckedIds.Contains(it.Id) || (CheckInstalled && owned));
            return (it.Title ?? "") + "\u0001" + it.Subs + "\u0001" + it.Size + "\u0001" + (it.IsCollection ? "1" : "0")
                 + "\u0001" + it.Stars
                 + "\u0001" + (owned ? "1" : "0") + "\u0001" + (UpdatedIds.Contains(it.Id) ? "1" : "0")
                 + "\u0001" + (CheckMode ? "1" : "0") + "\u0001" + (on ? "1" : "0")
                 + "\u0001" + (ThumbOf(it.Id) != null ? "1" : "0");
        }

        /// <summary>
        /// 后台限速补星（2026-12-08 用户选 B）：墙上没星级的条目隔一会儿抓一条。
        /// 抓法是「按标题搜一页」—— 一页 30 条会顺手把一批 ID 记进本机账本，所以一次请求常常补好几张卡。
        /// 主站不通时连续失败 3 次就收手，别一直打空、把滚动也拖慢。
        /// </summary>
        private void KickRatingFill()
        {
            ratingToken++;
            ratingFails = 0;
            ratingQueue.Clear();
            int lack = 0;
            for (int i = 0; i < items.Count; i++)
            {
                WsItem it = items[i];
                if (it == null || it.Stars > 0 || it.Id == null || it.Id.Length == 0) continue;
                if (it.Id.StartsWith("gb", StringComparison.Ordinal)) continue;    // GameBanana 没有 Steam 评分
                ratingQueue.Add(it);
                lack++;
            }
            ratingTick.Stop();
            if (ratingQueue.Count > 0) ratingTick.Start();
            if (lack > 0) Core.Log("INFO", "RATING 本页缺星 " + lack + " 条，开始后台补（每 2.6 秒一条）");
        }

        private void RatingStep()
        {
            if (ratingBusy) return;
            if (IsDisposed || !Visible) { ratingTick.Stop(); return; }      // 窗口没露脸就别抓
            while (ratingQueue.Count > 0 && (ratingQueue[0] == null || ratingQueue[0].Stars > 0)) ratingQueue.RemoveAt(0);
            if (ratingQueue.Count == 0) { ratingTick.Stop(); return; }
            WsItem it = ratingQueue[0];
            string id = it.Id;
            string title = it.Title;
            int token = ratingToken;
            ratingBusy = true;
            Thread th = new Thread(delegate()
            {
                int v0 = 0;
                int s0 = 0;
                try { s0 = Workshop.BackfillRating(id, title, out v0); } catch { s0 = 0; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate()
                    {
                        if (token != ratingToken) { ratingBusy = false; return; }
                        ratingBusy = false;
                        if (s0 <= 0)
                        {
                            ratingFails++;
                            if (ratingQueue.Count > 0) ratingQueue.RemoveAt(0);      // 这条抓不到就丢队，别反复试
                            if (ratingFails >= 3 || ratingQueue.Count == 0)
                            {
                                ratingTick.Stop();
                                Core.Log("INFO", "RATING 补星暂停（连续失败 " + ratingFails + " 次，剩 " + ratingQueue.Count + " 条）");
                            }
                            return;
                        }
                        ratingFails = 0;
                        Workshop.FillStarsFromCache(items);                          // 一次搜索补回的多条，全都套上
                        for (int i = ratingQueue.Count - 1; i >= 0; i--)
                            if (ratingQueue[i] == null || ratingQueue[i].Stars > 0) ratingQueue.RemoveAt(i);
                        RefreshCards();
                        Core.Log("INFO", "RATING 补到 " + id + " = " + s0 + " 星，队列剩 " + ratingQueue.Count + " 条");
                        if (ratingQueue.Count == 0) ratingTick.Stop();
                    });
                }
                catch { }
            });
            th.IsBackground = true;
            th.Priority = ThreadPriority.BelowNormal;
            th.Start();
        }
        /// <summary>换一批结果时只扔掉不在新列表里的位图：同一批再搜一次不必整墙重铺（12-05 第一刀）。</summary>
        private void PruneCardCache()
        {
            if (cardCache.Count == 0) return;
            List<string> drop = new List<string>();
            foreach (string key in cardCache.Keys)
            {
                bool keep = false;
                for (int i = 0; i < items.Count; i++)
                    if (items[i] != null && items[i].Id == key) { keep = true; break; }
                if (!keep) drop.Add(key);
            }
            foreach (string key in drop)
            {
                Bitmap b;
                if (cardCache.TryGetValue(key, out b) && b != null) b.Dispose();
                cardCache.Remove(key);
                cardSig.Remove(key);
            }
        }

        /// <summary>
        /// 标记集合（已下载 / 有新版 / 勾选）变了要整墙重画：卡片是位图缓存，只 Invalidate 会继续贴旧图，
        /// 表现就是「状态明明变了、卡片上还是老样子」。
        /// </summary>
        public void RefreshCards()
        {
            ClearCardCache();
            Invalidate();
        }

        /// <summary>单卡缓存失效 + 只重画那一格（缩略图到达 / 标记已下载用，别全墙重绘）。</summary>
        private void InvalidateCardById(string id)
        {
            cardCache.Remove(id);
            cardSig.Remove(id);
            for (int i = 0; i < items.Count; i++)
                if (items[i].Id == id) { Invalidate(CardRect(i)); return; }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (Width == lastW) return;          // 只认宽度变化：设 Height 也会进这里，别打架
            lastW = Width;
            Relayout();
            ScrollHost h = Parent as ScrollHost;
            if (h != null) h.Relayout();
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys k = keyData & Keys.KeyCode;
            if (k == Keys.Up || k == Keys.Down || k == Keys.PageUp || k == Keys.PageDown
                || k == Keys.Home || k == Keys.End) return true;
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            ScrollHost p = Parent as ScrollHost;
            if (p != null && p.CanScroll)
            {
                if (e.KeyCode == Keys.Down) { p.ScrollTo(p.Offset + Dpi.S(64)); e.Handled = true; return; }
                if (e.KeyCode == Keys.Up) { p.ScrollTo(p.Offset - Dpi.S(64)); e.Handled = true; return; }
                if (e.KeyCode == Keys.PageDown || e.KeyCode == Keys.PageUp
                    || e.KeyCode == Keys.Home || e.KeyCode == Keys.End)
                { p.ScrollByKey(e.KeyCode); e.Handled = true; return; }
            }
            base.OnKeyDown(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            ScrollHost p = Parent as ScrollHost;
            if (p != null && p.CanScroll) { p.ScrollTo(p.Offset - e.Delta); return; }
            base.OnMouseWheel(e);
        }

        /// <summary>
        /// 末行不满时那几张卡的宽高：铺满整行，但最宽按两倍卡宽打住（只剩 1 张时不至于糊满整屏）。
        /// 2026-12-05 用户选 A：末行剩 2 张就各占半行（卡片放大），不再「中间飘两张、左右各空一格」。
        /// </summary>
        private void LastSize(int n, out int w2, out int h2)
        {
            if (n < 1) n = 1;
            int avail = Math.Max(1, Width - gap * (n + 1));
            w2 = avail / n;
            int cap = cardW * 2;
            if (w2 > cap) w2 = cap;
            if (w2 < cardW) w2 = cardW;
            h2 = w2 * 9 / 16 + Dpi.S(8) + Dpi.S(40) + Dpi.S(18);      // 跟图同比例长高，封面才不会被压成一条
            if (h2 < cardH) h2 = cardH;
        }

        /// <summary>末行大卡的高度（不在「末行铺满」状态时就是普通卡高）。</summary>
        private int LastRowH()
        {
            if (!CenterLastRow || TotalCount <= 0) return cardH;
            int rows = (TotalCount + cols - 1) / cols;
            int n = TotalCount - (rows - 1) * cols;
            if (n <= 0 || n >= cols) return cardH;
            int w2, h2;
            LastSize(n, out w2, out h2);
            return h2;
        }

        private Rectangle CardRect(int i)
        {
            int r = i / cols, c = i % cols;
            if (LastRowH() != cardH)
            {
                int rows = (TotalCount + cols - 1) / cols;
                if (r == rows - 1)
                {
                    int n = TotalCount - r * cols;
                    int w2, h2;
                    LastSize(n, out w2, out h2);
                    int x0 = (Width - (n * w2 + (n - 1) * gap)) / 2;   // 多数情况正好铺满，只剩 1 张时才留白
                    return new Rectangle(x0 + c * (w2 + gap), gap + r * (cardH + gap), w2, h2);
                }
            }
            return new Rectangle(c * (cardW + gap), gap + r * (cardH + gap), cardW, cardH);
        }
        /// <summary>底部那一行「加载更多 / 正在加载 / 已到底」的位置：最后一行卡片下面。</summary>
        private Rectangle FooterRect()
        {
            int rows = (TotalCount + cols - 1) / cols;
            int y = gap + rows * (cardH + gap) + Math.Max(0, LastRowH() - cardH);
            // 一面空墙时没有卡片撑着，提示条会浮在顶上；贴到底部才像"这页没内容，可以重试"
            if (rows == 0 && Height > Dpi.S(200)) y = Height - Dpi.S(56);
            return new Rectangle(gap, y, Math.Max(0, Width - gap * 2), Dpi.S(48));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) StopAllAnims();
            base.Dispose(disposing);
        }

        /// <summary>清掉所有正在播的卡片帧（换列表 / 关窗用）。</summary>
        private void StopAllAnims()
        {
            vToken++;
            if (aTick.Enabled) aTick.Stop();
            foreach (WsAnim a in vAnim.Values) if (a != null) a.Dispose();
            vAnim.Clear(); vFrame.Clear(); vLeft.Clear();
            vVisible.Clear(); vLoading.Clear(); vNoAnim.Clear();
            lock (vGate) vQueue.Clear();
        }

        /// <summary>
        /// 每帧画完对一次账：只让“当前视口里”的动图排队解帧；滚出画面的立刻释放。
        /// 静态图查一次记进 vNoAnim，之后不再碰磁盘。
        /// </summary>
        private void SyncViewportAnims(int top, int viewH)
        {
            if (SampleMode || items.Count == 0) { if (vAnim.Count > 0) StopAllAnims(); return; }
            List<string> want = new List<string>();
            for (int i = 0; i < items.Count; i++)
            {
                Rectangle r = CardRect(i);
                if (r.Bottom < top - Dpi.S(40) || r.Top > top + viewH + Dpi.S(40)) continue;
                WsItem it = items[i];
                if (it == null || string.IsNullOrEmpty(it.Preview)) continue;
                want.Add(it.Id);
            }
            vVisible.Clear();
            for (int i = 0; i < want.Count; i++) vVisible.Add(want[i]);

            // 滚出去的帧袋马上收，别攒内存
            List<string> drop = null;
            foreach (KeyValuePair<string, WsAnim> kv in vAnim)
                if (!vVisible.Contains(kv.Key)) { if (drop == null) drop = new List<string>(); drop.Add(kv.Key); }
            if (drop != null)
            {
                for (int i = 0; i < drop.Count; i++)
                {
                    WsAnim a;
                    if (vAnim.TryGetValue(drop[i], out a) && a != null) a.Dispose();
                    vAnim.Remove(drop[i]); vFrame.Remove(drop[i]); vLeft.Remove(drop[i]);
                }
            }

            bool add = false;
            for (int i = 0; i < want.Count; i++)
            {
                string id = want[i];
                if (vAnim.ContainsKey(id) || vLoading.Contains(id) || vNoAnim.Contains(id)) continue;
                if (ThumbOf(id) == null) continue;                    // 封面还没到位，等它到了下一帧再查
                if (!WsThumb.IsAnimCached(id)) { vNoAnim.Add(id); continue; }
                vLoading.Add(id);
                lock (vGate) vQueue.Enqueue(id);
                add = true;
            }
            if (add && vWorkerOn == 0)
            {
                vWorkerOn = 1;
                Thread th = new Thread(AnimWorker);
                th.IsBackground = true;
                th.Priority = ThreadPriority.BelowNormal;
                th.Start();
            }
            if (vAnim.Count > 0 && !aTick.Enabled) aTick.Start();
        }

        /// <summary>单线程排队解帧：同时解十二张 GIF 会把 CPU 顶满，按顺序来。</summary>
        private void AnimWorker()
        {
            while (true)
            {
                string id = null;
                lock (vGate)
                {
                    if (vQueue.Count == 0) { vWorkerOn = 0; return; }
                    id = vQueue.Dequeue();
                }
                int token = vToken;
                WsAnim a = null;
                try { a = WsThumb.LoadAnimMain("", id, Dpi.S(300), Dpi.S(180)); }
                catch { }
                try
                {
                    BeginInvoke((MethodInvoker)delegate()
                    {
                        vLoading.Remove(id);
                        if (token != vToken || !vVisible.Contains(id)) { if (a != null) a.Dispose(); return; }
                        if (a == null || !a.IsAnim) { if (a != null) a.Dispose(); vNoAnim.Add(id); return; }
                        if (vAnim.ContainsKey(id)) { a.Dispose(); return; }
                        vAnim[id] = a;
                        vFrame[id] = 0;
                        vLeft[id] = a.Delay(0);
                        if (!aTick.Enabled) aTick.Start();
                    });
                }
                catch { if (a != null) a.Dispose(); }
            }
        }

        /// <summary>心跳：只重画真正换了帧的那几格。</summary>
        private void StepViewAnims()
        {
            if (vAnim.Count == 0) { if (aTick.Enabled) aTick.Stop(); return; }
            foreach (KeyValuePair<string, WsAnim> kv in vAnim)
            {
                WsAnim a = kv.Value;
                if (a == null || a.Frames.Count < 2) continue;
                int left = 0;
                vLeft.TryGetValue(kv.Key, out left);
                left -= aTick.Interval;
                if (left > 0) { vLeft[kv.Key] = left; continue; }
                int idx = 0;
                vFrame.TryGetValue(kv.Key, out idx);
                idx = (idx + 1) % a.Frames.Count;
                vFrame[kv.Key] = idx;
                vLeft[kv.Key] = a.Delay(idx);
                for (int i = 0; i < items.Count; i++)
                    if (items[i] != null && items[i].Id == kv.Key) { Invalidate(CardRect(i)); break; }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool overFooter = FooterText.Length > 0 && FooterClickable && FooterRect().Contains(e.Location);
            int hit = overFooter ? -2 : HitTest(e.Location);
            if (hit != hover)
            {
                hover = hit;
                Cursor = (hit >= 0 || overFooter) ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover != -1) { hover = -1; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            // 勾选模式多一条右键（开详情，2026-12-02）；其它模式仍然只认左键
            if (e.Button != MouseButtons.Left && !(CheckMode && e.Button == MouseButtons.Right)) return;
            Focus();                                   // 点了就把焦点拿过来，滚轮/键盘才有落点
            if (FooterText.Length > 0 && FooterClickable && FooterRect().Contains(e.Location))
            {
                if (FooterClicked != null) FooterClicked();
                return;
            }
            int hit = HitTest(e.Location);
            if (CheckMode)
            {
                if (hit >= 0)
                {
                    string id = items[hit].Id;
                    // 右键 = 打开这一条的详情页（2026-12-02 用户定：双击会和「点卡片=勾选」打架，
                    // 第一下必然把勾翻了，所以改成右键，左键只管勾选）。
                    if (e.Button == MouseButtons.Right)
                    {
                        if (Activated != null) Activated(items[hit]);
                        return;
                    }
                    if (e.Button != MouseButtons.Left) return;
                    if (CheckedIds.Contains(id)) CheckedIds.Remove(id); else CheckedIds.Add(id);
                    Invalidate();
                    if (CheckChanged != null) CheckChanged(items[hit]);
                }
                return;
            }
            if (hit >= 0 && Activated != null) Activated(items[hit]);
        }

        /// <summary>这点上是哪张卡（不在卡上返回 null）。给外部做悬停提示用。</summary>
        public WsItem At(Point p)
        {
            int i = HitTest(p);
            return i >= 0 ? items[i] : null;
        }

        private int HitTest(Point p)
        {
            for (int i = 0; i < items.Count; i++)          // 骨架卡点不了
                if (CardRect(i).Contains(p)) return i;
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);

            // 只画视口内的：可视区外面那些画了也看不见，白耗 GDI。
            // 视口起点是【自己】的 Top —— ScrollHost 把它设成 -offset；画在宿主身上是错的：
            // 宿主固定不动（Top=56），用它算出来的视口永远停在墙的顶部，
            // 往下滚之后新区域根本不在「待画名单」里，滑出来的就是一段空白。
            int top = -Top;
            int viewH = Parent != null ? Parent.ClientSize.Height : Height;

            FillVisibleFromCache(top, viewH);    // 缓存里的先上图（毫秒级），联网的随后补

            int total = TotalCount;
            // 2026-12-05 用户：搜索中一整屏只冒出一张骨架、其余全空 —— 骨架屏该是整面墙一起铺、一起扫。
            // 原来的 drewSk 门闩（12-01「整墙只留一个下一张骨架位」）在这里是反效果，去掉。
            for (int i = 0; i < total; i++)
            {
                Rectangle r = CardRect(i);
                if (r.Bottom < top - Dpi.S(40) || r.Top > top + viewH + Dpi.S(40)) continue;
                // 2026-12-02 用户反馈：以前这里只画到「第一张还没图的位置」为止（front 门闩），
                // 结果后面已经下好的卡全被压着不显示 —— 一张慢图堵住整墙。
                // 现在每张卡各自就绪各自出现，没图的那张画「加载中…」占位，不挡别人。
                if (i >= items.Count)
                {
                    DrawSkeletonCard(g, r, i);
                    continue;
                }
                {
                    WsItem it0 = items[i];
                    bool ready0 = ShowAll || it0 == null || string.IsNullOrEmpty(it0.Preview) || ThumbOf(it0.Id) != null;
                    if (!ready0)
                    {
                        DrawSkeletonCard(g, r, i);
                        continue;
                    }
                    {
                        // 单张到位就淡：不排队、不缩放；整张卡从下方 8px 浮上来（12-05 用户选 B）
                        int al = 255;
                        int dy = 0;
                        if (Theme.MotionEnabled)
                        {
                            string ekey = it0 == null ? ("i" + i) : it0.Id;
                            DateTime at0;
                            if (!enterAt.TryGetValue(ekey, out at0))
                            {
                                at0 = DateTime.Now;
                                enterAt[ekey] = at0;
                                if (!enterTimer.Enabled) enterTimer.Start();
                            }
                            FadeOf(at0, out al, out dy);
                        }
                        System.Drawing.Drawing2D.GraphicsState st = null;
                        if (dy != 0) { st = g.Save(); g.TranslateTransform(0, dy); }
                        DrawCard(g, i, r, al);
                        if (st != null) { try { g.Restore(st); } catch { } }
                    }
                }
            }

            if (items.Count == 0 && SkeletonCount == 0 && EmptyText.Length > 0) DrawEmpty(g, top, viewH);

            DrawFooter(g, top, viewH);
            DrawMoreHint(g, top, viewH);
            QueueVisible(top, viewH);
            SyncViewportAnims(top, viewH);
            CheckNearEnd(top, viewH);
        }

        /// <summary>
        /// 第一屏底部的「下滑看更多」：渐隐 + 一行小字 + 向下箭头（12-05 用户提）。
        /// 只画第一屏（滚过就撤），目的是告诉用户墙下面还压着一屏半 —— 光靠右边那条细滑块没人看得见。
        /// 必须画在卡片墙上（宿主 ScrollHost 的整片区域被子控件盖住，画在宿主上等于没画）。
        /// </summary>
        private void DrawMoreHint(Graphics g, int top, int viewH)
        {
            if (top != 0) return;                       // 只在第一屏提示
            // 2026-12-05 边界修正：只按「卡片墙」判断有没有东西没露出来。
            // 原来用 Height-viewH，把 footer（翻页条）那 60px 算进去了，一屏正好放满卡片时会误提示。
            int rowsAll = (TotalCount + cols - 1) / cols;
            int cardsBottom = gap + rowsAll * (cardH + gap);
            if (cardsBottom - viewH <= Dpi.S(24)) return;   // 一屏放得下，不扰
            int hb = Dpi.S(104);                        // 渐隐带要高一点，卡片在底部淡出，字才不会压着标题
            Rectangle band = new Rectangle(0, viewH - hb, Math.Max(1, Width), hb);
            using (System.Drawing.Drawing2D.LinearGradientBrush lg = new System.Drawing.Drawing2D.LinearGradientBrush(
                band, Color.FromArgb(0, Theme.Bg.R, Theme.Bg.G, Theme.Bg.B), Theme.Bg,
                System.Drawing.Drawing2D.LinearGradientMode.Vertical))
            {
                System.Drawing.Drawing2D.ColorBlend cb = new System.Drawing.Drawing2D.ColorBlend(3);
                cb.Colors = new Color[] {
                    Color.FromArgb(0, Theme.Bg.R, Theme.Bg.G, Theme.Bg.B),
                    Color.FromArgb(225, Theme.Bg.R, Theme.Bg.G, Theme.Bg.B),
                    Theme.Bg };
                cb.Positions = new float[] { 0f, 0.62f, 1f };
                lg.InterpolationColors = cb;
                g.FillRectangle(lg, band);
            }
            // 一句话装在胶囊里，压在淡出区最下面，不跟卡片标题抢地方
            string tip = Lang.S("下滑看更多");
            SizeF ss = g.MeasureString(tip, Theme.UISmall);
            int pw = (int)ss.Width + Dpi.S(34), ph = Dpi.S(26);
            int px = (Width - pw) / 2, py = viewH - ph - Dpi.S(22);
            Rectangle pill = new Rectangle(px, py, pw, ph);
            using (GraphicsPath p = Theme.Round(pill, ph / 2))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(232, Theme.SurfaceAlt)))
                g.FillPath(b, p);
            using (SolidBrush tb = new SolidBrush(Theme.Ink2))
                g.DrawString(tip, Theme.UISmall, tb, px + Dpi.S(10), py + (ph - ss.Height) / 2f);
            int ax = px + pw - Dpi.S(12), ay = py + ph / 2;
            using (SolidBrush ab = new SolidBrush(Theme.Ink2))
                g.FillPolygon(ab, new Point[] {
                    new Point(ax - Dpi.S(4), ay - Dpi.S(3)),
                    new Point(ax + Dpi.S(4), ay - Dpi.S(3)),
                    new Point(ax, ay + Dpi.S(3)) });
        }

        private void DrawEmpty(Graphics g, int top, int viewH)
        {
            int cy = top + Math.Max(Dpi.S(80), viewH / 2);
            Rectangle r = new Rectangle(Dpi.S(24), cy - Dpi.S(30), Math.Max(1, Width - Dpi.S(48)), Dpi.S(28));
            TextRenderer.DrawText(g, EmptyText, Theme.RowTitle, r, Theme.Ink2,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            if (EmptyHint.Length > 0)
                TextRenderer.DrawText(g, EmptyHint, Theme.UISmall,
                    new Rectangle(r.X, r.Bottom + Dpi.S(6), r.Width, Dpi.S(20)), Theme.Ink3,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.NoPrefix);
        }

        /// <summary>底部那一行：加载更多 / 正在加载 / 已到底。滚到看不见就不画。</summary>
        private void DrawFooter(Graphics g, int top, int viewH)
        {
            if (FooterText.Length == 0) return;
            Rectangle r = FooterRect();
            if (r.Bottom < top || r.Top > top + viewH) return;

            bool hot = hover == -2;
            using (GraphicsPath p = Theme.Round(r, Theme.CardR))
            {
                using (SolidBrush b = new SolidBrush(hot ? Theme.SurfaceAlt : Theme.Surface)) g.FillPath(b, p);
                using (Pen pen = new Pen(hot ? Theme.Accent : Theme.CardEdge))
                {
                    if (!FooterClickable) pen.DashStyle = DashStyle.Dash;
                    g.DrawPath(pen, p);
                }
            }
            TextRenderer.DrawText(g, FooterText, FooterClickable ? Theme.UIBold : Theme.UISmall, r,
                FooterClickable ? Theme.Ink : Theme.Ink2,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        /// <summary>
        /// 快滑到底就通知调用方去取下一页。用 BeginInvoke 抛出去：这里还在 OnPaint 里，
        /// 直接同步回调会在绘制过程中改 items / 改高度，容易画出半张墙或递归重绘。
        /// </summary>
        private void CheckNearEnd(int top, int viewH)
        {
            if (NearEnd == null || items.Count == 0 || !IsHandleCreated) return;
            int rows = (TotalCount + cols - 1) / cols;
            if (rows <= 0) return;
            int seenRows = (top + viewH) / Math.Max(1, cardH + gap);
            if (seenRows < rows - 2) return;          // 还没滑到倒数第二行
            if (nearRow == rows) return;              // 这一屏已经报过了
            nearRow = rows;
            try { BeginInvoke((MethodInvoker)delegate { if (NearEnd != null) NearEnd(); }); }
            catch { }
        }

        /// <summary>
        /// 骨架卡：灰底封面块 + 标题两条 + 元信息一条，再加一道扫光。没有内容、点不了，只负责告诉用户「在加载」。
        ///
        /// 条宽按卡片序号错开（不是随机）—— 十几张一模一样的灰条铺成一面墙，看着像一张图复制了很多遍，
        /// 反而不像"内容正在填进来"。序号固定，所以不会每帧抖动。
        /// </summary>
        private void DrawSkeletonCard(Graphics g, Rectangle r, int idx)
        {
            // 画法只留一份：Theme.PaintCardSkeleton（画廊与推荐区共用，长得必须一样）
            Theme.PaintCardSkeleton(g, r, idx, imgH, Pulse.Animating ? 1 : -1);
        }

        // 单张卡片到位就淡：只淡这一张、460ms ease-out、上浮 8px，不缩放、不排队（12-05 用户选 B）
        private readonly Dictionary<string, DateTime> enterAt = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly System.Windows.Forms.Timer enterTimer = new System.Windows.Forms.Timer();

        /// <summary>单张卡片的淡入：不透明度 0→255、上浮 8→0，460ms ease-out cubic。</summary>
        private static void FadeOf(DateTime at, out int alpha, out int dy)
        {
            double ft = (DateTime.Now - at).TotalMilliseconds / Theme.CardEnterMs;
            if (ft <= 0) { alpha = 0; dy = 8; return; }
            if (ft >= 1) { alpha = 255; dy = 0; return; }
            double ee = 1 - Math.Pow(1 - ft, 3);
            alpha = (int)(255 * ee);
            dy = (int)(8 * (1 - ee));
        }

        /// <summary>
        /// 动图盖在缓存位图上：缓存里那张是第一帧，这里只补图区 + 星星，
        /// 标题/订阅数仍用缓存（不用每 40ms 重排一遍文字）。
        /// </summary>
        private void PaintAnimFrame(Graphics g, Rectangle r, WsItem it)
        {
            WsAnim a = null;
            if (!vAnim.TryGetValue(it.Id, out a) || a == null || a.Frames.Count < 2) return;
            int idx = 0;
            vFrame.TryGetValue(it.Id, out idx);
            if (idx < 0 || idx >= a.Frames.Count) idx = 0;
            Image fr = a.Frames[idx];
            if (fr == null) return;
            int areaH = Math.Max(1, r.Height - (cardH - imgH));
            Rectangle ir = new Rectangle(r.X + 1, r.Y + 1, r.Width - 2, areaH);
            using (SolidBrush bg = new SolidBrush(Theme.SurfaceAlt)) g.FillRectangle(bg, ir);
            double k = Math.Min((double)ir.Width / fr.Width, (double)ir.Height / fr.Height);
            int iw = Math.Max(1, (int)(fr.Width * k)), ih = Math.Max(1, (int)(fr.Height * k));
            Rectangle dst = new Rectangle(ir.X + (ir.Width - iw) / 2, ir.Y + (ir.Height - ih) / 2, iw, ih);
            Region old = g.Clip;
            using (Region rgn = new Region(ir))
            using (GraphicsPath cp = Theme.Round(new Rectangle(r.X, r.Y, r.Width, r.Height), Theme.CardR))
            {
                rgn.Intersect(cp);
                g.SetClip(rgn, CombineMode.Replace);
                try { g.DrawImage(fr, dst); }
                catch { }
            }
            g.Clip = old;
            // 星星压在图上：缓存里那份被盖住了，这里补回来
            if (it.Stars > 0)
            {
                string st5 = Theme.Stars(it.Stars);
                Size sz5 = TextRenderer.MeasureText(st5, Theme.UIBold);
                Rectangle sr5 = new Rectangle(ir.X + Dpi.S(6), ir.Bottom - sz5.Height - Dpi.S(6), sz5.Width + Dpi.S(8), sz5.Height);
                using (GraphicsPath sp5 = Theme.Round(sr5, Dpi.S(4)))
                using (SolidBrush sb5 = new SolidBrush(Color.FromArgb(180, 10, 12, 16)))
                    g.FillPath(sb5, sp5);
                TextRenderer.DrawText(g, st5, Theme.UIBold, sr5, Theme.Gold,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        private void DrawCard(Graphics g, int i, Rectangle r) { DrawCard(g, i, r, 255); }

        private void DrawCard(Graphics g, int i, Rectangle r, int alpha)
        {
            WsItem it = items[i];
            bool hot = i == hover;

            // 卡片主体走位图缓存：渲染一次，之后每帧只贴图
            Bitmap b = GetCardBitmap(it, r.Width, r.Height);
            if (b != null)
            {
                if (alpha >= 255) g.DrawImage(b, r);
                else
                {
                    using (System.Drawing.Imaging.ImageAttributes ia = new System.Drawing.Imaging.ImageAttributes())
                    {
                        System.Drawing.Imaging.ColorMatrix cm = new System.Drawing.Imaging.ColorMatrix();
                        cm.Matrix33 = Math.Max(0.02f, alpha / 255f);
                        ia.SetColorMatrix(cm);
                        try
                        {
                            g.DrawImage(b, new Rectangle(r.X, r.Y, r.Width, r.Height),
                                0, 0, b.Width, b.Height, GraphicsUnit.Pixel, ia);
                        }
                        catch { }
                    }
                }
            }

            if (alpha >= 200 && vAnim.ContainsKey(it.Id)) PaintAnimFrame(g, r, it);
            // 边框现场画（悬停高亮是易变状态，不进缓存）
            using (GraphicsPath p = Theme.Round(r, Theme.CardR))
            using (Pen pen = new Pen(Color.FromArgb(Math.Min(255, alpha + 40), hot ? Theme.Accent : Theme.CardEdge)))
                g.DrawPath(pen, p);
        }

        /// <summary>取一张卡的缓存位图；没有就现场渲染并缓存。</summary>
        /// <summary>
        /// 取一张卡的缓存位图；w×h 与常规卡不同时（末行铺满的大卡）走另一份缓存，
        /// 否则两套尺寸会互相把对方的位图清掉，每帧全墙重渲染。
        /// </summary>
        private Bitmap GetCardBitmap(WsItem it, int w, int h)
        {
            if (w < 1) w = 1;
            if (h < 1) h = 1;
            bool big = (w != cardW || h != cardH);
            Dictionary<string, Bitmap> cache = big ? lastCache : cardCache;
            Dictionary<string, string> sigs = big ? lastSig : cardSig;
            if (big)
            {
                if (lastCardW != w || lastCardH != h)
                {
                    foreach (Bitmap lb in lastCache.Values) if (lb != null) lb.Dispose();
                    lastCache.Clear(); lastSig.Clear();
                    lastCardW = w; lastCardH = h;
                }
            }
            else
            {
                if (cardW != cacheW) ClearCardCache();
                cacheW = cardW;                  // 记住这批位图按多宽渲染（漏了这句 = 每帧全墙重渲染，12-05 查出）
            }
            string sig = SigOf(it);              // 卡上的字会变（订阅数/已下载/勾选），签名一致才认旧图
            Bitmap b;
            string oldSig;
            if (cache.TryGetValue(it.Id, out b) && b != null
                && sigs.TryGetValue(it.Id, out oldSig) && oldSig == sig) return b;
            if (b != null) { try { b.Dispose(); } catch { } cache.Remove(it.Id); }

            b = new Bitmap(w, h);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                PaintCard(g, it, w, h);
            }
            cache[it.Id] = b;
            sigs[it.Id] = sig;
            if (cache.Count > 400) ClearCardCache();    // 防涨：翻太多页时整体重来
            return b;
        }
        /// <summary>把一张卡画到 (0,0) 起点的 w×h 画布上（供缓存与预览共用）。边框不在这里画。</summary>
        private void PaintCard(Graphics g, WsItem it, int w, int h)
        {
            using (GraphicsPath p = Theme.Round(new Rectangle(0, 0, w, h), Theme.CardR))
            using (SolidBrush b = new SolidBrush(Theme.Surface))
                g.FillPath(b, p);

            // 图区吃掉「卡高 - 文字区」的全部高度：末行大卡更高，图区跟着长，文字区高度不变
            int areaH = Math.Max(1, h - (cardH - imgH));
            Rectangle ir = new Rectangle(1, 1, w - 2, areaH);
            using (SolidBrush b = new SolidBrush(Theme.SurfaceAlt)) g.FillRectangle(b, ir);   // 信箱底色
            Image img = ThumbOf(it.Id);
            if (img != null)
            {
                // 完整显示：等比缩到能整个放进卡里（用户明确要看到完整封面，不裁切）
                double k = Math.Min((double)ir.Width / img.Width, (double)ir.Height / img.Height);
                int iw = Math.Max(1, (int)(img.Width * k)), ih = Math.Max(1, (int)(img.Height * k));
                Rectangle dst = new Rectangle(ir.X + (ir.Width - iw) / 2, ir.Y + (ir.Height - ih) / 2, iw, ih);
                Region old = g.Clip;
                g.SetClip(ir);
                g.DrawImage(img, dst);
                g.Clip = old;
            }
            else
            {
                using (SolidBrush b = new SolidBrush(Theme.SurfaceAlt)) g.FillRectangle(b, ir);
                TextRenderer.DrawText(g, (it.Preview.Length == 0 && !LoadingHint) ? "无预览图" : "加载中…",
                    Theme.UISmall, ir, Theme.Ink3,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }

            // Steam 星级（2026-12-08）：图区左下角压一层半透明底，浅色封面上也认得清
            if (it.Stars > 0)
            {
                string st5 = Theme.Stars(it.Stars);
                Size sz5 = TextRenderer.MeasureText(st5, Theme.UIBold);
                Rectangle sr5 = new Rectangle(ir.X + Dpi.S(6), ir.Bottom - sz5.Height - Dpi.S(6), sz5.Width + Dpi.S(8), sz5.Height);
                using (GraphicsPath sp5 = Theme.Round(sr5, Dpi.S(4)))
                using (SolidBrush sb5 = new SolidBrush(Color.FromArgb(180, 10, 12, 16)))
                    g.FillPath(sb5, sp5);
                TextRenderer.DrawText(g, st5, Theme.UIBold, sr5, Theme.Gold,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }

            int ty = ir.Bottom + Dpi.S(6);
            Rectangle tr = new Rectangle(Dpi.S(10), ty, w - Dpi.S(20), Dpi.S(36));
            TextRenderer.DrawText(g, it.Title.Length == 0 ? "(无标题)" : it.Title, Theme.RowTitle, tr, Theme.Ink,
                TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            string meta = "";
            string sm = (SortMode ?? "").Trim();
            if (string.Equals(sm, "toprated", StringComparison.OrdinalIgnoreCase) && it.Stars > 0)
            {
                // 最高评价：亮出评分依据（几颗星 + 多少人评过）。接口路拿不到星级时退订阅数。
                meta = Theme.Stars(it.Stars);
                if (it.Votes > 0) meta += " · " + WsText.Compact(it.Votes) + " 人评分";
            }
            else if (string.Equals(sm, "mostrecent", StringComparison.OrdinalIgnoreCase) && it.Created > 0)
            {
                meta = "发布 " + WsText.Ago(it.Created);
            }
            else if (string.Equals(sm, "lastupdated", StringComparison.OrdinalIgnoreCase) && it.Updated > 0)
            {
                meta = "更新 " + WsText.Ago(it.Updated);
            }
            else if (it.Subs > 0) meta = "订阅 " + WsText.Compact(it.Subs);
            if (it.Size > 0) meta += (meta.Length > 0 ? "  ·  " : "") + Core.Human(it.Size);
            if (meta.Length == 0) meta = it.IsCollection ? "合集" : "ID " + it.Id;
            bool owned = DownloadedIds.Contains(it.Id);
            // 2026-12-02 用户要求：前置底座窗口里「已经装好的要显示成已勾选」。
            // CheckInstalled 只有前置底座窗打开，画廊那边仍是「已下载」角标 + 用户自己勾的框。
            if (owned) meta += (meta.Length > 0 ? "  ·  " : "") + OwnedLabel;
            if (UpdatedIds.Contains(it.Id)) meta += (meta.Length > 0 ? "  ·  " : "") + "有新版";
            TextRenderer.DrawText(g, meta, Theme.UISmall,
                new Rectangle(Dpi.S(10), tr.Bottom, w - Dpi.S(20), Dpi.S(16)),
                owned ? Theme.Ok : Theme.Ink3,
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

            // 勾选框：右上角一颗圆角小方块，点了就填色 + 打勾
            if (CheckMode)
            {
                Rectangle cb = new Rectangle(w - Dpi.S(34), Dpi.S(10), Dpi.S(24), Dpi.S(24));
                bool on = CheckedIds.Contains(it.Id) || (CheckInstalled && DownloadedIds.Contains(it.Id));
                using (GraphicsPath cp = Theme.Round(cb, Dpi.S(5)))
                {
                    using (SolidBrush fb = new SolidBrush(on ? Theme.Ok : Color.FromArgb(215, Theme.Surface)))
                        g.FillPath(fb, cp);
                    using (Pen pen = new Pen(on ? Theme.Ok : Theme.Ink3, 1))
                        g.DrawPath(pen, cp);
                }
                if (on)
                    TextRenderer.DrawText(g, "✓", Theme.UIBold, cb, Color.White,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        /// <summary>取已缓存的缩略图；没有返回 null。锁住读，避免撞上后台线程正在写。</summary>
        private Image ThumbOf(string id)
        {
            lock (gate)
            {
                Image img;
                return imgs.TryGetValue(id, out img) ? img : null;
            }
        }

        /// <summary>把视口内的卡片排进下载队列。命中缓存的那批不走线程，直接上图（见 FillVisibleFromCache）。</summary>
        private void QueueVisible(int top, int viewH)
        {
            if (SampleMode) return;
            bool added = false;
            for (int i = 0; i < items.Count; i++)
            {
                Rectangle r = CardRect(i);
                if (r.Bottom < top - Dpi.S(80) || r.Top > top + viewH + Dpi.S(80)) continue;
                WsItem it = items[i];
                if (it.Preview.Length == 0) continue;
                lock (gate)
                {
                    if (imgs.ContainsKey(it.Id) || pending.Contains(it.Id)) continue;
                    hot.Enqueue(it);          // 视口内的插队（队头优先），别排在一整页预扫图的后面
                    pending.Add(it.Id);
                }
                added = true;
            }
            if (added) EnsureWorker();
        }

        /// <summary>
        /// 缓存优先（2026-12-02 用户反馈「后面的图都下好了却排队不显示」）：
        /// 视口内的卡片先本地读盘，毫秒级上墙，不必排在慢网图的后面干等。
        /// 每张只查一次（cacheTried），别每帧都去读盘。
        /// </summary>
        private void FillVisibleFromCache(int top, int viewH)
        {
            if (SampleMode) return;
            for (int i = 0; i < items.Count; i++)
            {
                Rectangle r = CardRect(i);
                if (r.Bottom < top - Dpi.S(80) || r.Top > top + viewH + Dpi.S(80)) continue;
                WsItem it = items[i];
                if (it.Preview.Length == 0) continue;
                lock (gate)
                {
                    if (imgs.ContainsKey(it.Id) || pending.Contains(it.Id) || cacheTried.Contains(it.Id)) continue;
                    cacheTried.Add(it.Id);
                }
                Image im = null;
                try { im = WsThumb.FromCache(it.Id, ThumbW, ThumbH, false); } catch { }
                if (im == null) continue;
                lock (gate) { imgs[it.Id] = im; }
            }
        }

        // 取图并行度：4 路。2 路时一页 50 张要十几秒才补齐，看着像"只加载了 20 个"；
        // 4 路仍按顺序一批批出现，但整页 3~4 秒能齐（2026-12-01）
        private const int WorkerCount = 4;
        private int workers;                    // 存活的取图线程数

        private void EnsureWorker()
        {
            lock (gate)
            {
                if (hot.Count == 0 && queue.Count == 0) return;
                while (workers < WorkerCount)
                {
                    workers++;
                    Thread th = new Thread(WorkerLoop);
                    th.IsBackground = true;
                    th.Priority = ThreadPriority.BelowNormal;
                    th.Start();
                }
            }
        }

        private void WorkerLoop()
        {
            while (true)
            {
                WsItem it = null;
                lock (gate)
                {
                    if (hot.Count > 0) it = hot.Dequeue();            // 视口内的先来
                    else if (queue.Count > 0) it = queue.Dequeue();
                    else { workers--; return; }
                }
                Image img = null;
                try { img = WsThumb.Load(it.Preview, it.Id, ThumbW, ThumbH); }
                catch { }
                lock (gate)
                {
                    pending.Remove(it.Id);
                    if (img != null) imgs[it.Id] = img;
                    else imgs[it.Id] = null;      // 记成「下过了但没有」，别无限重试
                }
                try { BeginInvoke(new MethodInvoker(delegate { InvalidateCardById(it.Id); })); }
                catch { workers--; return; }
            }
        }

        /// <summary>样例模式：造几张带序号的色块当缩略图，截图上能看出比例与裁切对不对。</summary>
        public void SeedSampleImages()
        {
            SampleMode = true;
            Color[] cs = new Color[] { Color.FromArgb(64, 96, 140), Color.FromArgb(120, 78, 70),
                                       Color.FromArgb(70, 110, 92), Color.FromArgb(96, 74, 130) };
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Preview.Length == 0) continue;   // 本来就没预览图的，让它走空态，别拿色块盖住
                Bitmap b = new Bitmap(ThumbW, ThumbH);
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.Clear(cs[i % cs.Length]);
                    using (SolidBrush ib = new SolidBrush(Color.FromArgb(220, 255, 255, 255)))
                        g.DrawString("预览图 " + (i + 1), new Font("Microsoft YaHei UI", 22F, FontStyle.Bold),
                            ib, new PointF(24, ThumbH / 2 - 24));
                }
                lock (gate) { imgs[items[i].Id] = b; }
            }
            Invalidate();
        }
    }
}
