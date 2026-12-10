using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace Installer
{
    /// <summary>
    /// 画廊：用图找 MOD 的页面。一屏铺卡片（预览图 + 名字 + 订阅数），点一张换到详情页看全篇介绍。
    ///
    /// 和「下载管理」那个窗口是两种活法：
    ///   · 这里解决「我不知道要装什么，先看看有什么」——靠图扫，靠名字认；
    ///   · 列表那边解决「我知道要哪几个，一次勾完下完」——靠勾选和批量。
    /// 只保留一个入口：主窗口顶栏的「工坊」进的就是这个页面。
    /// </summary>
    internal sealed class GalleryForm : Form, IMessageFilter
    {
        const int WM_MOUSEWHEEL = 0x020A;

        private readonly MainForm owner;
        private bool quiet;                       // 自检窗口：屏幕外、不激活
        private readonly ScrollHost host = new ScrollHost();
        private readonly WsCardGrid grid = new WsCardGrid();
        private readonly Panel detail = new Panel();

        private readonly PictureBox picHero = new PictureBox();
        private readonly Label lblTitle = new Label();
        private readonly Label lblMeta = new Label();
        private readonly Label lblTags = new Label();
        private readonly Label lblState = new Label();
        private readonly TextBox txtDesc = new TextBox();
        private readonly Panel descBox = new Panel();          // 正文的容器：给 TextBox 补内边距 + 一圈细边
        private readonly Panel descPics = new Panel();         // 正文里 [img] 图片的缩略带（贴在正文框底部）
        private readonly List<string> descPicUrls = new List<string>();
        private readonly HashSet<string> descPicDead = new HashSet<string>();   // 取不到的图：本进程里不再重试

        /// <summary>一格正在播的动图（动图 WebP 用这套自己换帧；GIF 还是交给 PictureBox 自己动）。</summary>
        private sealed class PicAnim
        {
            public PictureBox Pb;
            public WsAnim A;
            public int Idx;
            public int Left;      // 这一帧还要停多少毫秒
        }
        private readonly List<PicAnim> anims = new List<PicAnim>();

        // 正文图文内联（2026-12-04）：原文里的 [img] 就地排进文本流，而不是统一堆到底部一条缩略带。
        private readonly Panel descFlow = new Panel();
        private readonly List<Control> flowBlocks = new List<Control>();
        private string descRaw = "";        // 未清洗的原文：只有它还记得图在段落里的位置
        private int flowW = 0;              // 可视宽度（不含滚动条），宽度变了要重排
        private readonly Panel barFlow = new Panel();   // 图文混排正文的滚动条盖板：盖掉系统那条白条
        private int flowContentH = 0;                   // 图文混排正文的总高（像素模型的滚动范围）
        // 2026-12-08 用户要求：正文和评论并进同一个滚动框（只留一条条），滚到底就能读评论。
        // readScroll 是视口，内容（descBox + 评论组）从 0 往下排，滚动条由外面自绘的 barRead 管。
        private readonly Panel readScroll = new Panel();
        private readonly Panel barRead = new Panel();
        private int readContentH;                       // 阅读区内容总高（像素模型的滚动范围）
        private int wheelTextTakes;                   // 正文/评论框把滚轮转给阅读区的次数（自检用）
        private int descFullH;                          // 正文全文高度（不再裁，靠外层滚）
        private string descMeasureSrc;                  // 上一次量正文用的文本 + 宽度 + 结果（避免每帧全量测量）
        private int descMeasureW, descMeasureH;
        private readonly Panel barDep = new Panel();     // 合集子项整宽列表的滚动条盖板（系统白条在深色上像贴纸）
        private int depContentH;                        // 子项列表内容总高
        private readonly Label lblStars = new Label();   // 金色五星（原来混在灰色信息行里，用户说看不见）
        private readonly Label lblVotes = new Label();   // 「677 人评分」
        private readonly Panel tipAuthor = new Panel();  // 「作者制作不易，建议点关注收藏」提示条
        private readonly Label lblTipAuthor = new Label();
        private readonly System.Windows.Forms.Timer animTick = new System.Windows.Forms.Timer();
        private readonly Label lblHeroHint = new Label();      // 大图没加载出来时的说明（空白块看不出是没图还是坏了）
        private readonly FlatButton btnOpen = new FlatButton();
        private readonly FlatButton btnGet = new FlatButton();
        private readonly FlatButton btnDeps = new FlatButton();      // 配套 MOD（正文里写了工坊链接的）
        private List<WsItem> depItems = new List<WsItem>();          // 配套 MOD / 合集子项
        private bool depIsCollection;                                // 这一栏是"合集子项"而不是"配套"
        private readonly FlowLayoutPanel depList = new FlowLayoutPanel();  // 每条可点：进它自己的详情页
        private readonly FlowLayoutPanel shotBar = new FlowLayoutPanel();   // 大图下面的缩略条（2026-12-03 图集）
        private readonly FlatButton btnShotPrev = new FlatButton();
        private readonly FlatButton btnShotNext = new FlatButton();
        private readonly Label lblShotIdx = new Label();        // 「3 / 24」
        private readonly Label lblShotTag = new Label();        // 角标：动图 / 视频
        private readonly Label lblDepHead = new Label();        // 「配套 MOD（6）」
        private readonly Panel cmtBox = new Panel();            // 评论容器（和正文一个外观：面板 + 只读多行框）
        private readonly RichTextBox txtCmt = new RichTextBox();      // 评论要分「谁说的」和「说了什么」，纯文本框做不到
        private readonly Label lblCmtHead = new Label();        // 「玩家评论（320），已显示 10 条」
        private readonly FlatButton btnCmtMore = new FlatButton();   // 看更多评论
        private List<Workshop.WsComment> cmts = new List<Workshop.WsComment>();
        private int cmtPage;
        private int cmtTotal;
        private volatile bool cmtBusy;
        private readonly Label lblCollHead = new Label();        // 「所属合集（1）」
        private readonly FlowLayoutPanel collList = new FlowLayoutPanel();
        private List<Workshop.WsColl> colls = new List<Workshop.WsColl>();
        private List<Workshop.WsShot> shots = new List<Workshop.WsShot>();   // 第 0 格永远是这个 MOD 自己的主图
        private int shotAt;
        private int shotFirst;                                  // 缩略条开窗的起点
        private bool heroAnim;
        private int thumbFilledFrom = -1;                       // 缩略图已填到哪一段，避免重复下载
        private int thumbFilledCount = 0;                                  // 大图上现在是动图：它不能 Dispose（动画器还挂着）

        private readonly Dictionary<string, DepRow> depRowOf = new Dictionary<string, DepRow>(StringComparer.Ordinal);   // 配套 id → 那一行（刷状态用）

        /// <summary>配套清单的一行：缩略图 + 名称 + 状态 + 动作按钮（照 Steam 的 Required items 排版）。</summary>
        private sealed class DepRow : Panel
        {
            public readonly PictureBox Pic = new PictureBox();
            public readonly Label Ttl = new Label();
            public readonly Label Meta = new Label();
            public readonly FlatButton Act = new FlatButton();
            public WsItem Item;
            public bool ThumbAsked;      // 封面已发起过下载（滚到眼前才抓，71 条不至于一次把网络打爆）
            public DepRow()
            {
                BackColor = Color.Transparent;
                Height = S(62);
                Pic.SizeMode = PictureBoxSizeMode.Zoom;
                Pic.BackColor = Theme.SurfaceAlt;
                Ttl.ForeColor = Theme.Ink;
                Ttl.Font = Theme.UISmall;
                Ttl.Cursor = Cursors.Hand;
                Ttl.AutoEllipsis = true;
                Meta.ForeColor = Theme.Ink3;
                Meta.Font = Theme.UISmall;
                Act.Soft = true;
                Act.Font = Theme.UISmall;
                Controls.AddRange(new Control[] { Pic, Ttl, Meta, Act });
            }
        }
        private DateTime depRefreshAt;
        private readonly FlatButton btnLang = new FlatButton();   // 原文 / 译文 切换

        private readonly ComboBox cboCat = new ComboBox();
        private bool syncCat;                        // 程序自己改分类选择时，别触发一次搜索
        private readonly TextBox txtQuery = new TextBox();
        // 搜索框占位提示走系统 cue banner，见 SetQueryCue()
        private readonly ComboBox cboSort = new ComboBox();
        private readonly ComboBox cboDays = new ComboBox();   // 时间范围（对齐 Steam 的日期筛选）
        private readonly FlatButton btnSearch = new FlatButton();
        private readonly Segmented segMode = new Segmented();   // 「创意工坊 | 我的下载」两段（原来是同一颗按钮来回切）
        private readonly FlatButton btnFav = new FlatButton();     // 喜爱 / 已喜爱
        private readonly DownloadsPage downsPage;       // 并进来的「我的下载」页（2026-11-30）
        private bool fromDowns;                         // 详情页是从「我的下载」点进来的：返回要回那一页
        internal bool DetailOnly;                       // 只当详情页用（前置底座右键开的）：返回 = 关窗口
        private bool fromRec;                          // 从主界面推荐区点进来的详情：返回 = 关窗口回主界面（2026-12-08 用户要求，不再回卡片墙）
        private bool skipDetailRestore;                 // 切页时别顺手把上一次的详情拉回来（下面 OpenDetailFromDowns 用）
        // 详情页一层层点下去的历史（配套 → 它的配套、合集 → 合集里的 MOD、正文链接）。
        // 返回键 / Esc / 鼠标侧键都按这个栈原路退回，栈空了才回卡片墙或下载页。2026-12-03 用户要求。
        private readonly List<WsItem> detailStack = new List<WsItem>();
        // 右上角只有两种形态（2026-12-04 用户要求）：这一层的根（卡片墙 / 我的下载）是「×」关窗回主界面；
        // 进了详情页换成「←」，只回上一级（上一条详情 / 卡片墙 / 我的下载），不跳级、不顺手关窗。
        private CaptionButton capClose;
        private CaptionButton capBack;

        private bool downsMode;                        // true = 整个窗口切到「我的下载」
        private bool startDowns;                       // 开窗就停下载页（顶栏「我的下载」图标进来）
        private readonly FlatButton btnTop = new FlatButton();       // 回到顶部
        private readonly ProgressBar barLoad = new ProgressBar();    // 详情页加载动效（跑马灯）
        private int detailLoading;                                   // 详情页在途的加载任务数
        private bool ready;                                          // 构造完成：之后的分类切换才自动搜索
        private readonly Label lblStatus = new Label();
        private readonly Label lblCat = new Label();

        const int PageSize = 30;        // 工坊 browse 一页固定 30 个，用它判断到底
        // 骨架卡张数由卡片墙自己按视口算（ShowSkeletonFit / ShowSkeletonAppend）——
        // 以前这里写死 12 和 5：1080 宽 5 列时最后一行只排得下 2 张，右下角固定空三格。
        private int pagesLoaded;        // 本次搜索已经加载了几页
        private bool atEnd;             // 真到底：接口某一页一条新的都没有
        private bool autoDone;          // 自动滚动加载已停（某页不足 30 条）：后面交给用户点「加载更多」
        private readonly HashSet<string> seenIds = new HashSet<string>(StringComparer.Ordinal);
        private List<WsItem> prefetched;    // 预扫好的下一页（含缩略图预热），滑到底直接上墙
        private readonly List<WsItem> back = new List<WsItem>();   // 攒着等凑满整行的余数（见 FlushBack）
        const int RowsPerPage = 8;      // 一批 = 8 行：4 列正好 32 张（12-05 用户定）；5 列 40、3 列 24 跟着列数走
        private int prefetchedPage;
        private volatile bool prefetching;
        private int searchGen;              // 搜索条件代数：换条件后，在途的预取作废
        private WsItem detailItem;
        private int page = 1;
        private int retryPage;              // 上次搜索失败的页码，>0 表示底部提示是「重试」而不是「加载更多」
        private bool retryAppend;           // 重试的是追加页（已有卡片要留着）还是首屏
        private volatile bool busy;
        private bool pendingSort;      // 搜索途中改了排序：等这一页回来再按新排序重搜
        private int lastRunningCount;  // 上一次看到的「正在下载」条数：用来发现「刚下完」
        private DateTime busySince;          // 看门狗：超过 120 秒就自己解锁，别让按钮永远灰着
        private int detailToken;
        private bool showZh;
        private bool langTouched;             // 用户自己点过原文/译文：之后别自动替他改回来
        private bool translating;             // 正在翻：按钮置灰，防重复点烧额度
        private bool sampleMode;
        private string detailClean = "";      // 清洗后的原文：切原文/译文时不用重新计算
        private string detailZh;              // 译文（null = 还没翻好）
        private bool descFail;                // 详情接口没取到：正文要说清是网络问题，别留成空白
        private System.Windows.Forms.Timer detailWait;   // 详情介绍超时看门狗：30 秒没回来就按「没取到」显示
        private Bitmap sampleHero;            // 样例模式的大图（截图里能看出等比缩放对不对）

        /// <summary>下拉项：跟列表窗口那个私有的 CatChoice 分开，免得撞上命名空间里同名的那个。</summary>
        private sealed class GalChoice
        {
            public string Label = "";
            public string Query = "";
            public string Tag = "";          // 工坊标签过滤（地图=Campaigns / 特感=Special Infected …）
            public string[] Aliases = new string[0];   // 备选查询词（中文叫法 + 英文同义），只展示用，不参与翻页判断
            public string Sort = "";
            public override string ToString() { return Label; }
        }

        private const int M = 16;
        private static int S(int v) { return Dpi.S(v); }

        public GalleryForm(MainForm o)
        {
            owner = o;
            Text = Lang.S("创意工坊 · 画廊");
            Theme.UseDpi(this);
            // 2026-12-05 用户：窗口开大点，一屏能看更多卡。默认按屏幕工作区铺开（留 60 边），
            // 小屏退回 1180x814 的下限，最大 1480x980 —— 再宽卡片就稀了。
            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            int gw = Math.Min(S(1480), Math.Max(S(1180), wa.Width - S(60)));
            int gh = Math.Min(S(980), Math.Max(S(814), wa.Height - S(60)));
            ClientSize = new Size(gw, gh);
            MinimumSize = Dpi.Sz(900, 654);
            Font = Theme.UI;
            BackColor = Theme.Bg;
            StartPosition = FormStartPosition.CenterScreen;
            MinimizeBox = false;
            ShowInTaskbar = true;
            // 自检（--galdetail 等）不能抢用户的窗口：挪到屏幕外、不进任务栏、Show 时不激活（2026-12-03 用户要求）
            if (Core.SelfTesting)
            {
                quiet = true;
                StartPosition = FormStartPosition.Manual;
                Location = new Point(-4000, -4000);
                ShowInTaskbar = false;
            }
            capClose = Theme.BorderlessChrome(this, true, true);   // 标题 + × / □，四边可拉伸
            capClose.AccessibleName = Lang.S("关闭窗口");
            // 2026-12-04 用户要求：右上角只有「× 关闭」和「← 返回上一级」两种形态。
            // 同一个位置叠两颗、只亮一颗：卡片墙 / 我的下载亮 ×（两页共用，关窗回主界面），
            // 进详情页亮 ←（只退一级，见 SyncCaption）。详情页底部原来那颗「← 返回」删掉。
            capBack = new CaptionButton();
            capBack.Button = CaptionButton.Kind.Back;
            capBack.SetBounds(ClientSize.Width - S(44), 0, S(44), S(30));
            capBack.AccessibleName = Lang.S("返回上一级");
            capBack.Visible = false;
            capBack.Click += delegate { ShowGallery(); };
            Controls.Add(capBack);
            Resize += delegate { if (capBack != null) capBack.Left = ClientSize.Width - S(44); };
            Icon = Theme.WindowIcon("shop");            // 任务栏单独一个图标，跟下载管理区分开

            // ---- 顶部：找 ----
            lblCat.Text = Lang.S("分类");
            lblCat.Font = Theme.UISmall;
            lblCat.ForeColor = Theme.Ink2;
            lblCat.AutoSize = false;
            Controls.Add(lblCat);

            cboCat.DropDownStyle = ComboBoxStyle.DropDownList;
            Theme.Dress(cboCat);
            // 切分类 = 换了一批要看的 MOD，自动刷新（带骨架屏），不用再手动点搜索。
            // 以前会把分类的搜索词填进搜索框，用户随后再输入自己的词就变成「分类词 + 自己的词」，
            // 看起来像"只能搜分类里的东西"（2026-11-21 用户反馈）。现在切分类只清空搜索框。
            cboCat.SelectedIndexChanged += delegate
            {
                if (syncCat) return;
                txtQuery.Text = "";
                if (ready && !busy) DoSearch(1);
            };
            Controls.Add(cboCat);
            FillCats();

            Theme.Dress(txtQuery);
            txtQuery.AccessibleName = "工坊搜索词";
            txtQuery.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Enter) return;
                SearchFromBox();
                e.Handled = true;
                e.SuppressKeyPress = true;
            };
            Controls.Add(txtQuery);
            // 占位提示：这里不用覆盖 Label（实测被输入框压住、整条看不见），改用系统自带的
            // cue banner（EM_SETCUEBANNER）：空着时由输入框自己画灰字，打字自然消失。
            txtQuery.HandleCreated += delegate { SetQueryCue(); };

            btnSearch.Text = Lang.S("搜索");
            btnSearch.Click += delegate { SearchFromBox(); };
            Controls.Add(btnSearch);

            cboSort.DropDownStyle = ComboBoxStyle.DropDownList;
            Theme.Dress(cboSort);
            // 2026-12-08 网友反馈「输入关键词找不到对应的 MOD」：以前搜索一律按趋势排，
            // 冷门但对得上的 MOD 挤不进第一页。工坊只有 textsearch 这一档是按关键词命中的，加进来并默认选中；
            // 没打字时它自动退回趋势（见 EffectiveSort），行为跟老版本一样。
            cboSort.Items.Add(new GalChoice { Label = "最相关", Sort = "textsearch" });
            // 2026-12-08 用户定：工坊网页压根没有「按订阅数」这一档，选了就是趋势 —— 把情况写在下拉里，别装成能用。
            cboSort.Items.Add(new GalChoice { Label = "最热门", Sort = "trend" });
            cboSort.Items.Add(new GalChoice { Label = "最高评价", Sort = "toprated" });
            // 工坊网页只认 mostrecent；以前发的是 newestfirst，服务器不认、悄悄当成趋势 —— 顺手纠对
            cboSort.Items.Add(new GalChoice { Label = "最新发布", Sort = "mostrecent" });
            cboSort.Items.Add(new GalChoice { Label = "最近更新", Sort = "lastupdated" });
            cboSort.SelectedIndex = 0;
            // 切排序 = 换了一批要看的 MOD，立即按新排序重搜。
            // 以前这里没挂事件：下拉值变了、卡片墙一动不动，用户得再点一次「搜索」或翻页才生效（2026-11-22 用户反馈）。
            cboSort.SelectedIndexChanged += delegate
            {
                if (!ready) return;                        // 构造里 SelectedIndex=0 触发的那次不算
                if (busy) { pendingSort = true; return; }  // 正在搜：等这一页回来再按新排序重搜
                DoSearch(1);
            };
            Controls.Add(cboSort);
            // 时间范围（对齐 Steam 工坊的日期筛选，取值实测：7 / 30 / 90 / 180 / 365 天；0 = 全部时间）
            cboDays.DropDownStyle = ComboBoxStyle.DropDownList;
            Theme.Dress(cboDays);
            cboDays.Items.Add("全部时间");
            cboDays.Items.Add("一周内");
            cboDays.Items.Add("一月内");
            cboDays.Items.Add("三个月内");
            cboDays.Items.Add("半年内");
            cboDays.Items.Add("一年内");
            cboDays.SelectedIndex = 0;
            cboDays.SelectedIndexChanged += delegate
            {
                if (!ready) return;
                if (busy) { pendingSort = true; return; }   // 和切排序一样：在途这页作废，回来按新范围重搜
                DoSearch(1);
            };
            Controls.Add(cboDays);

            // 启动后自动查一次更新（2026-12-01 用户要求）：界面不再留「检查更新」按钮

            // 顶部两个页签：创意工坊 / 我的下载（下载管理不再单开窗口）
            // 一个按钮来回切：画廊时写「我的下载」，进了下载页写「← 创意工坊」
            // 2026-12-02：原来只有一颗「我的下载」按钮来回切，用户看不出自己在哪一页。
            // 现在两段并列，当前页常驻高亮；「有几个在下」的计数挂在第二段上。
            segMode.Items = new string[] { Lang.S("创意工坊"), Lang.S("我的下载") };
            segMode.SelectedIndexChanged += delegate { ShowDowns(segMode.SelectedIndex == 1); };
            Controls.Add(segMode);

            downsPage = new DownloadsPage(o, this);
            downsPage.Visible = false;
            Controls.Add(downsPage);

            // ---- 主体：卡片墙 ----
            host.BackColor = Theme.Bg;
            host.Attach(grid);
            Controls.Add(host);
            grid.Activated += delegate(WsItem it) { ShowDetail(it); };
            // 12-05 三次修订：滑到倒数第二行就自己接下一批 —— 用户要的是「一直往下滑一直有新内容」，
            // 不是再点一下。底部那条「加载更多」保留，但加载期间不再被抹掉（见了 UpdateFooter）。
            grid.NearEnd += delegate
            {
                if (sampleMode) return;               // 样例没有下一页，别去真搜
                if (busy || atEnd || autoDone || retryPage > 0) { UpdateFooter(); return; }   // 自动阶段结束就停手，等用户点底条
                LoadMore();
            };
            grid.FooterClicked += delegate
            {
                if (retryPage > 0)
                {
                    int p = retryPage;
                    bool app = retryAppend;
                    retryPage = 0;
                    LoadPage(p, app);      // 失败了点一下就是重试那一页，不往后跳
                    return;
                }
                LoadMore();
            };

            // ---- 详情页 ----
            detail.BackColor = Theme.Bg;
            detail.Visible = false;
            Controls.Add(detail);

            picHero.SizeMode = PictureBoxSizeMode.Zoom;     // 完整显示整张图（比例不符时两侧留底色，不裁切）
            picHero.BackColor = Theme.SurfaceAlt;
            picHero.BorderStyle = BorderStyle.None;         // 系统 FixedSingle 是浅色蓝白线，深色下像贴纸边
            picHero.Paint += delegate(object s, PaintEventArgs e2)
            {
                using (Pen p = new Pen(Theme.CardEdge))
                    e2.Graphics.DrawRectangle(p, 0, 0, picHero.Width - 1, picHero.Height - 1);
                if (picHero.Image == null) HeroGhost(e2.Graphics);   // 没图时画首字母，别留一整块空底
            };
            detail.Controls.Add(picHero);

            // 说明文字挂成 picHero 的子控件（同下）：底色透明，叠在图片上也不挡字

            // 说明文字挂成 picHero 的子控件：父控件总把自己的子控件画在自己的图上面，
            // 不依赖 z-order，也不用 BringToFront（列表窗口那次用兄弟控件 + BringToFront 没生效）
            lblHeroHint.Text = Lang.S("（点卡片看介绍）");
            lblHeroHint.TextAlign = ContentAlignment.MiddleCenter;
            lblHeroHint.Font = Theme.UISmall;
            lblHeroHint.ForeColor = Theme.Ink2;
            lblHeroHint.BackColor = Color.Transparent;
            lblHeroHint.AutoSize = false;
            picHero.Controls.Add(lblHeroHint);

            lblTitle.Font = Theme.UIBold;
            lblTitle.ForeColor = Theme.Ink;
            lblTitle.AutoSize = false;
            detail.Controls.Add(lblTitle);

            lblMeta.Font = Theme.UISmall;
            lblMeta.ForeColor = Theme.Ink2;
            lblMeta.AutoSize = false;
            lblMeta.AutoEllipsis = true;
            detail.Controls.Add(lblMeta);

            lblTags.Font = Theme.UISmall;
            lblTags.ForeColor = Theme.Info;
            lblTags.AutoSize = false;
            lblTags.AutoEllipsis = true;
            detail.Controls.Add(lblTags);

            lblState.Font = Theme.UISmall;
            lblState.ForeColor = Theme.Ink3;
            lblState.AutoSize = false;
            lblState.AutoEllipsis = true;
            lblState.Cursor = Cursors.Hand;
            lblState.Click += delegate { ShowDowns(true); };
            detail.Controls.Add(lblState);

            // 星级（2026-12-08 用户要求「星星数量和评分人数不够显眼」）：从灰色信息行里拆出来，
            // 单独一行金色五星 + 评分人数；没评分时这两颗不出，下面的信息行自己上移。
            lblStars.AutoSize = false;
            lblStars.Font = Theme.UIBold;
            lblStars.ForeColor = Theme.Gold;
            lblStars.TextAlign = ContentAlignment.MiddleLeft;
            lblStars.Visible = false;
            detail.Controls.Add(lblStars);
            lblVotes.AutoSize = false;
            lblVotes.Font = Theme.UI;
            lblVotes.ForeColor = Theme.Ink;
            lblVotes.TextAlign = ContentAlignment.MiddleLeft;
            lblVotes.Visible = false;
            detail.Controls.Add(lblVotes);

            // 作者提示（2026-12-08 用户要求）：详情页底部一行小胶囊，点它直接去 Steam 页面关注/收藏作者。
            tipAuthor.BackColor = Theme.Chip;
            tipAuthor.Visible = false;
            tipAuthor.Cursor = Cursors.Hand;
            tipAuthor.Paint += delegate(object s2, PaintEventArgs e2)
            {
                using (Pen p = new Pen(Theme.ChipHover))
                    e2.Graphics.DrawRectangle(p, 0, 0, tipAuthor.Width - 1, tipAuthor.Height - 1);
            };
            lblTipAuthor.AutoSize = false;
            lblTipAuthor.TextAlign = ContentAlignment.MiddleLeft;
            lblTipAuthor.Font = Theme.UISmall;
            lblTipAuthor.ForeColor = Theme.Info;
            lblTipAuthor.BackColor = Color.Transparent;
            lblTipAuthor.Cursor = Cursors.Hand;
            lblTipAuthor.Text = Lang.S("♥ 作者做 MOD 不易，建议去 Steam 给作者点个关注收藏 ›");
            tipAuthor.Controls.Add(lblTipAuthor);
            tipAuthor.Click += delegate { OpenInBrowser(); };
            lblTipAuthor.Click += delegate { OpenInBrowser(); };
            detail.Controls.Add(tipAuthor);

            // 加载动效：抓全文 / 翻译 / 大图期间跑跑马灯，全完成自动消失
            barLoad.Style = ProgressBarStyle.Marquee;
            barLoad.MarqueeAnimationSpeed = 30;
            barLoad.Height = 7;
            barLoad.Visible = false;
            detail.Controls.Add(barLoad);

            txtDesc.Multiline = true;
            txtDesc.ReadOnly = true;
            txtDesc.ScrollBars = ScrollBars.None;          // 正文全展开靠外面滚，框里不再画系统白条
            txtDesc.WordWrap = true;
            txtDesc.BorderStyle = BorderStyle.None;      // 边和留白交给外面的 descBox
            Theme.Dress(txtDesc);
            // 不再 Dock=Fill：正文框底部要留一条给「正文图片」，位置在 ApplyLayout 里按像素摆
            txtDesc.Dock = DockStyle.None;

            // TextBox 本身没有 Padding，塞进一个带内边距的面板才不至于文字贴边
            descBox.BackColor = Theme.Surface;
            descBox.Padding = new Padding(S(12), S(10), S(4), S(10));
            descBox.Paint += delegate(object s2, PaintEventArgs e2)
            {
                using (Pen p = new Pen(Theme.CardEdge))
                    e2.Graphics.DrawRectangle(p, 0, 0, descBox.Width - 1, descBox.Height - 1);
            };
            descBox.Controls.Add(txtDesc);
            // 滚动条：系统的那条在深色底上是白的，把文本框加宽让它的条落到容器外被裁掉，
            // 右侧自己放一块 17px 的盖板，画 4px 细条并且能拖（见 BarDown / BarMove）。
            barDesc.BackColor = Theme.Surface;
            barDesc.Paint += delegate(object s2, PaintEventArgs e2) { PaintBarFor(e2.Graphics, barDesc, txtDesc); };
            barDesc.MouseDown += delegate(object s2, MouseEventArgs e2) { BarDown(barDesc, txtDesc, e2); };
            barDesc.MouseMove += delegate(object s2, MouseEventArgs e2) { BarMove(barDesc, txtDesc, e2); };
            barDesc.MouseUp += delegate(object s2, MouseEventArgs e2) { BarUp(barDesc, txtDesc, e2); };
            barDesc.MouseWheel += delegate(object s2, MouseEventArgs e2) { BarWheel(barDesc, txtDesc, e2); };
            descBox.Controls.Add(barDesc);
            barDesc.BringToFront();          // Add 会排到 z-order 末尾（最底层），不提到最上层就被文本框盖住
            // 动图心跳：40ms 一次，谁到点谁换帧。列表空时就是空转，代价可以忽略。
            animTick.Interval = 40;
            animTick.Tick += delegate { StepAnims(); };
            animTick.Start();
            descFlow.BackColor = Theme.Surface;
            descFlow.AutoScroll = false;                  // 内容高度由外层决定，避免两层滚动抢滚轮
            // 2026-12-08 用户报「右侧白条不跟着滚」：滚动是面板自己发的 Scroll，必须当场重画那条自绘的条
            descFlow.Scroll += delegate { if (barFlow.Visible) barFlow.Invalidate(); };
            descFlow.Visible = false;
            descBox.Controls.Add(descFlow);
            // 同正文那套：面板加宽一个条宽，系统条被裁到容器外；右侧盖板自己画 4px 细条
            barFlow.BackColor = Theme.Surface;
            barFlow.Paint += delegate(object s2, PaintEventArgs e2) { PaintBarFor(e2.Graphics, barFlow, descFlow); };
            barFlow.MouseDown += delegate(object s2, MouseEventArgs e2) { BarDown(barFlow, descFlow, e2); };
            barFlow.MouseMove += delegate(object s2, MouseEventArgs e2) { BarMove(barFlow, descFlow, e2); };
            barFlow.MouseUp += delegate(object s2, MouseEventArgs e2) { BarUp(barFlow, descFlow, e2); };
            barFlow.MouseWheel += delegate(object s2, MouseEventArgs e2) { BarWheel(barFlow, descFlow, e2); };
            barFlow.Visible = false;
            descBox.Controls.Add(barFlow);
            barFlow.BringToFront();
            descPics.BackColor = Theme.Surface;
            descPics.Visible = false;
            descBox.Controls.Add(descPics);

            // 2026-12-08（用户要求）：正文和评论合并成同一个滚动框 —— 上面一块放阅读内容（正文 + 评论组），
            // 滚动条只有这一条（自绘），滚到底就能读评论；小窗也不会再把评论整块收掉。
            readScroll.BackColor = Theme.Bg;
            readScroll.AutoScroll = true;
            readScroll.TabStop = false;
            readScroll.Visible = false;
            detail.Controls.Add(readScroll);
            barRead.BackColor = Theme.Bg;
            barRead.Visible = false;
            barRead.Paint += delegate(object s2, PaintEventArgs e2) { PaintBarFor(e2.Graphics, barRead, readScroll); };
            barRead.MouseDown += delegate(object s2, MouseEventArgs e2) { BarDown(barRead, readScroll, e2); };
            barRead.MouseMove += delegate(object s2, MouseEventArgs e2) { BarMove(barRead, readScroll, e2); };
            barRead.MouseUp += delegate(object s2, MouseEventArgs e2) { BarUp(barRead, readScroll, e2); };
            barRead.MouseWheel += delegate(object s2, MouseEventArgs e2) { BarWheel(barRead, readScroll, e2); };
            detail.Controls.Add(barRead);
            barRead.BringToFront();
            readScroll.Controls.Add(descBox);
            // 2026-12-08（用户报「点一下正文或评论，滚轮就不动了」）：正文框是 TextBox、评论框是 RichTextBox，
            // ScrollBars 都设成 None 来藏白条 —— 代价是它们自己把滚轮吞掉，不再往父容器冒泡，
            // 而阅读区（readScroll）的滚动就靠这条冒泡链。所以光标压在这两个框上时，替它们滚阅读区。
            MouseEventHandler wheelToRead = delegate(object s2, MouseEventArgs e2)
            {
                HandledMouseEventArgs ha = e2 as HandledMouseEventArgs;
                if (ha != null) ha.Handled = true;      // 保持「父容器不要跟着再滚一次」
                if (readScroll == null || !readScroll.Visible) return;
                wheelTextTakes++;
                BarStep(readScroll, e2.Delta < 0, Math.Abs(e2.Delta) >= 120 ? 3 : 1);
                barRead.Invalidate();
            };
            txtDesc.MouseWheel += wheelToRead;
            // 大图、缩略条、按钮行这些地方不在阅读区里，滚轮往上冒泡到详情面板时也转给阅读区
            detail.MouseWheel += delegate(object s2, MouseEventArgs e2)
            {
                HandledMouseEventArgs ha2 = e2 as HandledMouseEventArgs;
                if (ha2 != null) ha2.Handled = true;
                if (readScroll == null || !readScroll.Visible) return;
                BarStep(readScroll, e2.Delta < 0, Math.Abs(e2.Delta) >= 120 ? 3 : 1);
                barRead.Invalidate();
            };
            txtCmt.MouseWheel += wheelToRead;

            // 玩家评论（2026-12-03 用户要的）：正文下面全宽一块，样式和正文一致（同一个面板 + 只读多行框）。
            // 不自动翻页：一页 10 条、一页 HTML 15 万字符，只在用户点「看更多评论」时才继续抓。
            txtCmt.Multiline = true;
            txtCmt.ReadOnly = true;
            txtCmt.ScrollBars = RichTextBoxScrollBars.None;     // 评论全展开，滚动交给外面的 readScroll
            txtCmt.WordWrap = true;
            txtCmt.BorderStyle = BorderStyle.None;      // 边和留白交给外面的 cmtBox
            Theme.Dress(txtCmt);
            txtCmt.BackColor = Theme.Surface;        // 评论区跟正文同一个底色
            txtCmt.ForeColor = Theme.Ink2;
            txtCmt.DetectUrls = false;               // 评论里的链接不自动变蓝，免得和作者名抢颜色
            txtCmt.Dock = DockStyle.None;      // 位置在 ApplyLayout 里按像素摆（右侧要给自绘滚动条留 17px）
            cmtBox.BackColor = Theme.Surface;
            cmtBox.Padding = new Padding(S(12), S(10), S(4), S(10));
            cmtBox.Paint += delegate(object s2, PaintEventArgs e2)
            {
                using (Pen p = new Pen(Theme.CardEdge))
                    e2.Graphics.DrawRectangle(p, 0, 0, cmtBox.Width - 1, cmtBox.Height - 1);
            };
            cmtBox.Controls.Add(txtCmt);
            barCmt.BackColor = Theme.Surface;
            barCmt.Paint += delegate(object s2, PaintEventArgs e2) { PaintBarFor(e2.Graphics, barCmt, txtCmt); };
            barCmt.MouseDown += delegate(object s2, MouseEventArgs e2) { BarDown(barCmt, txtCmt, e2); };
            barCmt.MouseMove += delegate(object s2, MouseEventArgs e2) { BarMove(barCmt, txtCmt, e2); };
            barCmt.MouseUp += delegate(object s2, MouseEventArgs e2) { BarUp(barCmt, txtCmt, e2); };
            barCmt.MouseWheel += delegate(object s2, MouseEventArgs e2) { BarWheel(barCmt, txtCmt, e2); };
            cmtBox.Controls.Add(barCmt);
            barCmt.BringToFront();
            cmtBox.Visible = false;
            readScroll.Controls.Add(cmtBox);

            lblCmtHead.AutoSize = false;
            lblCmtHead.ForeColor = Theme.Ink2;
            lblCmtHead.Font = Theme.UISmall;
            lblCmtHead.Visible = false;
            readScroll.Controls.Add(lblCmtHead);

            btnCmtMore.Text = Lang.S("看更多评论");
            btnCmtMore.Soft = true;
            btnCmtMore.Font = Theme.UISmall;
            btnCmtMore.Visible = false;
            btnCmtMore.Click += delegate { LoadMoreComments(); };
            readScroll.Controls.Add(btnCmtMore);

            // 所属合集（2026-12-03）：Steam 没有「反查属于哪些合集」的接口，但工坊页面自己写着，
            // 一般 1~2 条，点一条进那个合集的详情页（和配套那栏一样的路子）
            lblCollHead.AutoSize = false;
            lblCollHead.ForeColor = Theme.Ink2;
            lblCollHead.Font = Theme.UISmall;
            lblCollHead.Visible = false;
            detail.Controls.Add(lblCollHead);

            collList.FlowDirection = FlowDirection.TopDown;
            collList.WrapContents = false;
            collList.AutoScroll = false;
            collList.Visible = false;
            collList.BackColor = Color.Transparent;
            detail.Controls.Add(collList);

            btnDeps.Text = Lang.S("配套 MOD");
            btnDeps.Visible = false;
            btnDeps.Click += delegate { DownloadDeps(false); };
            detail.Controls.Add(btnDeps);

            btnGet.Text = Lang.S("下载这个 MOD");
            btnGet.Primary = true;
            btnGet.Click += delegate { DownloadOne(); };
            detail.Controls.Add(btnGet);

            depList.FlowDirection = FlowDirection.TopDown;
            depList.WrapContents = false;
            depList.AutoScroll = true;      // 配套超过可用高度就在栏内滚（12-03：不再砍到 4 条）
            depList.Visible = false;
            depList.BackColor = Color.Transparent;
            detail.Controls.Add(depList);
            depList.Scroll += delegate { if (barDep.Visible) barDep.Invalidate(); FillVisibleDepThumbs(); };
            // 配套/合集列表也有系统白条：同一套开窗 + 自绘细条（barDep 盖在右侧）
            barDep.BackColor = Theme.Bg;
            barDep.Visible = false;
            barDep.Paint += delegate(object s2, PaintEventArgs e2) { PaintBarFor(e2.Graphics, barDep, depList); };
            barDep.MouseDown += delegate(object s2, MouseEventArgs e2) { BarDown(barDep, depList, e2); };
            barDep.MouseMove += delegate(object s2, MouseEventArgs e2) { BarMove(barDep, depList, e2); };
            barDep.MouseUp += delegate(object s2, MouseEventArgs e2) { BarUp(barDep, depList, e2); };
            barDep.MouseWheel += delegate(object s2, MouseEventArgs e2) { BarWheel(barDep, depList, e2); };
            detail.Controls.Add(barDep);
            barDep.BringToFront();            // 图集（2026-12-03）：大图下面一条缩略图，点左右箭头或点缩略图换图。
            // 主图 + 截图 + 视频（YouTube）都走这一条；只有一张图时整条不占位。
            shotBar.FlowDirection = FlowDirection.LeftToRight;
            shotBar.WrapContents = false;
            shotBar.AutoScroll = false;   // 原生滚动条是白的，深色界面上像贴纸，改成开窗（见 ApplyLayout）
            shotBar.Visible = false;
            shotBar.BackColor = Color.Transparent;
            detail.Controls.Add(shotBar);

            btnShotPrev.Text = "‹";
            btnShotPrev.Soft = true;
            btnShotPrev.Visible = false;
            btnShotPrev.Click += delegate { SetShot(shotAt - 1); };
            detail.Controls.Add(btnShotPrev);

            btnShotNext.Text = "›";
            btnShotNext.Soft = true;
            btnShotNext.Visible = false;
            btnShotNext.Click += delegate { SetShot(shotAt + 1); };
            detail.Controls.Add(btnShotNext);

            lblShotIdx.ForeColor = Theme.Ink3;
            lblShotIdx.Font = Theme.UISmall;
            lblShotIdx.BackColor = Color.Transparent;
            lblShotIdx.TextAlign = ContentAlignment.MiddleCenter;
            lblShotIdx.Visible = false;
            detail.Controls.Add(lblShotIdx);

            lblShotTag.ForeColor = Theme.Ink;
            lblShotTag.Font = Theme.UISmall;
            lblShotTag.BackColor = Theme.Chip;
            lblShotTag.TextAlign = ContentAlignment.MiddleCenter;
            lblShotTag.Visible = false;
            detail.Controls.Add(lblShotTag);
            lblShotTag.BringToFront();

            lblDepHead.ForeColor = Theme.Ink3;
            lblDepHead.Font = Theme.UISmall;
            lblDepHead.BackColor = Color.Transparent;
            lblDepHead.Visible = false;
            detail.Controls.Add(lblDepHead);

            // 点大图 = 在浏览器里看原图/视频（动图和视频只能这么看，单 exe 不带解码器）
            picHero.Cursor = Cursors.Hand;
            picHero.Click += delegate { OpenShotInBrowser(); };
            lblHeroHint.Cursor = Cursors.Hand;
            lblHeroHint.Click += delegate { OpenShotInBrowser(); };

            btnOpen.Text = Lang.S("在浏览器打开");
            btnOpen.Plain = true;      // 三档视觉重量：下载实心 / 这一颗和「配套」描边 / 喜爱与译文只做幽灵
            btnOpen.Click += delegate { OpenInBrowser(); };
            detail.Controls.Add(btnOpen);

            btnFav.Text = Lang.S("喜爱");
            btnFav.Plain = true;
            btnFav.Click += delegate
            {
                if (detailItem == null) return;
                bool on = Favorites.Toggle(detailItem.Id, detailItem.Title);
                btnFav.Text = on ? Lang.S("已喜爱") : Lang.S("喜爱");
                grid.Invalidate();
            };
            detail.Controls.Add(btnFav);

            btnLang.Text = Lang.S(WsTranslate.TranslateLabel);
            btnLang.Plain = true;           // 同上：译文/原文是辅助动作，不抢「下载」的重量
            btnLang.Click += delegate { OnLangClick(); };
            detail.Controls.Add(btnLang);

            // ---- 底部 ----
            lblStatus.Font = Theme.UISmall;
            lblStatus.ForeColor = Theme.Ink2;
            lblStatus.AutoSize = false;
            lblStatus.AutoEllipsis = true;
            lblStatus.Text = Lang.S("挑一个分类，或直接搜关键词；点卡片看完整介绍。");
            Controls.Add(lblStatus);

            btnTop.Text = Lang.S("回到顶部");
            btnTop.Click += delegate { GoTop(); };
            Controls.Add(btnTop);

            // 滚轮要能落在卡片墙上：WM_MOUSEWHEEL 只发给有焦点的控件，
            // 搜索完焦点通常在输入框里，光靠子控件的 OnMouseWheel 一辈子收不到。
            Load += delegate { Application.AddMessageFilter(this); };
            FormClosed += delegate { Application.RemoveMessageFilter(this); };
            Load += delegate { Theme.ApplyChrome(this); Theme.DeepNative(this); };
            Shown += delegate { Theme.ApplyChrome(this); Theme.DeepNative(this); UpdateDownsCaption(); };
            WorkshopDownloads.Changed += OnDownloadsChanged;
            FormClosed += delegate { WorkshopDownloads.Changed -= OnDownloadsChanged; };
            Resize += delegate { ApplyLayout(); };

            ApplyLayout();
            if (cboCat.Items.Count > 0) cboCat.SelectedIndex = 0;

            // 预扫本地下载记录：卡片直接标「已下载」，不用等用户点开才发现重复
            foreach (string id in Workshop.LoadDownloadedIds())
                grid.DownloadedIds.Add(id);

            // 打开画廊就预载第一页，别让用户面对一面空墙自己找按钮
            Shown += delegate
            {
                if (startDowns) { startDowns = false; ShowDowns(true); return; }   // 顶栏「我的下载」进来：直接停下载页，不白跑一次搜索
                if (!sampleMode && grid.Items.Count == 0 && !busy) DoSearch(1);
            };
            ready = true;       // 构造里 SelectedIndex=0 也会触发分类事件，置位放在最后防误触发
        }

        /// <summary>开窗后直接停在「我的下载」页（主界面顶栏那颗图标走这条）。</summary>
        internal void StartOnDownloads() { startDowns = true; }

        /// <summary>已经开着窗时再点顶栏图标：只切页签，不重开窗。</summary>
        internal void ShowDownloads() { ShowDowns(true); }

        /// <summary>搜索框灰字提示（系统 cue banner）。</summary>
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
        const int EM_SETCUEBANNER = 0x1501;

        // ---- 详情页正文 / 评论的竖直滚动条（2026-12-08）----
        // 系统的滚动条在深色底上是一条白轨，换窗口主题、打 DWM 深色标记都不管用（和树那边一个结论），
        // 所以自己画：文本框加宽一个条宽，让它自己的条被容器裁掉；右侧盖板画细条，拖动时发 WM_VSCROLL。
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessage")]
        private static extern IntPtr SendMsgInt(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        const int WmVScroll = 0x0115;
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "PostMessage")]
        private static extern bool PostMsgInt(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        const int SbLineUp = 0, SbLineDown = 1, SbPageUp = 2, SbPageDown = 3, SbThumbPos = 4;
        const int EmGetLineCount = 0x00BA;
        const int EmGetFirstVisibleLine = 0x00CE;

        private readonly Panel barDesc = new Panel();
        private readonly Panel barCmt = new Panel();
        private Control barHost;
        private Control barBox;
        private int barGrabY, barStartFirst;

        private static int TbLineH(Control tb)
        {
            try
            {
                Size s = TextRenderer.MeasureText("Ag", tb.Font, Size.Empty, TextFormatFlags.NoPadding);
                return Math.Max(Dpi.S(10), s.Height);
            }
            catch { return Dpi.S(16); }
        }

        /// <summary>滚动条几何：track 顶/高、thumb 顶/高、可见行 / 总行 / 还能往上滚多少行。</summary>
        private void BarGeom(Control host, Control tb, out int trackTop, out int trackH, out int thumbTop, out int thumbH,
                             out int vis, out int total, out int cur, out int maxFirst)
        {
            trackTop = Dpi.S(3);
            trackH = Math.Max(Dpi.S(20), host.Height - trackTop * 2);
            thumbTop = trackTop; thumbH = trackH; vis = 1; total = 1; cur = 0; maxFirst = 0;
            if (tb == null || !tb.IsHandleCreated || tb.Height <= 0) return;
            if (tb is TextBoxBase)
            {
                total = (int)SendMsgInt(tb.Handle, EmGetLineCount, IntPtr.Zero, IntPtr.Zero);
                cur = (int)SendMsgInt(tb.Handle, EmGetFirstVisibleLine, IntPtr.Zero, IntPtr.Zero);
                int lineH = TbLineH(tb);
                vis = Math.Max(1, tb.ClientSize.Height / lineH);
                maxFirst = Math.Max(0, total - vis);
            }
            else
            {
                // 图文混排（面板）不是一行一行的，单位换成像素：内容总高 / 可视高 / 当前偏移
                // 面板类（图文混排 / 阅读区 / 子项列表）不是一行一行的，单位换成像素：内容总高 / 可视高 / 当前偏移
                Panel pan = tb as Panel;
                if (pan == null) return;
                total = Math.Max(1, PanelContentH(pan));
                vis = Math.Max(1, tb.ClientSize.Height);
                cur = Math.Abs(pan.AutoScrollPosition.Y);
                maxFirst = Math.Max(0, total - vis);
            }
            if (maxFirst <= 0) return;
            thumbH = (int)Math.Min(trackH, Math.Max(Dpi.S(28), (long)trackH * vis / Math.Max(1, total)));
            thumbTop = trackTop + (int)((long)(trackH - thumbH) * Math.Min(cur, maxFirst) / Math.Max(1, maxFirst));
        }

        /// <summary>面板类内容的总高：图文混排用块高，阅读区与子项列表用预计算的值，别的一律按高度算。</summary>
        private int PanelContentH(Panel pan)
        {
            if (pan == null) return 0;
            if (pan == descFlow) return flowContentH;
            if (pan == readScroll) return readContentH;
            if (pan == depList) return depContentH;
            return Math.Max(0, pan.Height);
        }

        private void PaintBarFor(Graphics g, Control host, Control tb)
        {
            int top, th, y, th2, vis, total, cur, maxF;
            BarGeom(host, tb, out top, out th, out y, out th2, out vis, out total, out cur, out maxF);
            if (maxF <= 0) return;
            int x = host.Width - Dpi.S(6);
            using (SolidBrush b = new SolidBrush(Theme.Line))
                g.FillRectangle(b, x, top, Dpi.S(4), th);
            using (SolidBrush b = new SolidBrush(Theme.Ink3))
                g.FillRectangle(b, x, y, Dpi.S(4), th2);
        }

        /// <summary>滚到第几个单位：文本框是行号，图文混排是像素。</summary>
        private void BarSeek(Control tb, int v)
        {
            if (tb == null || !tb.IsHandleCreated) return;
            if (tb is TextBoxBase)
            {
                SendMsgInt(tb.Handle, WmVScroll, (IntPtr)((v << 16) | SbThumbPos), IntPtr.Zero);
                return;
            }
            Panel pan = tb as Panel;
            if (pan == null) return;
            int maxY = Math.Max(0, PanelContentH(pan) - tb.ClientSize.Height);
            if (v < 0) v = 0;
            if (v > maxY) v = maxY;
            pan.AutoScrollPosition = new Point(0, v);
        }

        /// <summary>翻一屏：文本框发 PAGEUP/PAGEDOWN，图文混排按可视高的八成推。</summary>
        private void BarPage(Control tb, bool down)
        {
            if (tb == null || !tb.IsHandleCreated) return;
            if (tb is TextBoxBase)
            {
                SendMsgInt(tb.Handle, WmVScroll, (IntPtr)(down ? SbPageDown : SbPageUp), IntPtr.Zero);
                return;
            }
            Panel pan = tb as Panel;
            if (pan == null) return;
            int cur = Math.Abs(pan.AutoScrollPosition.Y);
            BarSeek(tb, cur + (down ? 1 : -1) * Math.Max(Dpi.S(20), tb.ClientSize.Height * 8 / 10));
        }

        /// <summary>滚一格（滚轮）：文本框一行，图文混排 60 像素。</summary>
        private void BarStep(Control tb, bool down, int times)
        {
            if (tb == null || !tb.IsHandleCreated) return;
            Panel pan = tb as Panel;
            for (int i = 0; i < times; i++)
            {
                if (tb is TextBoxBase)
                {
                    SendMsgInt(tb.Handle, WmVScroll, (IntPtr)(down ? SbLineDown : SbLineUp), IntPtr.Zero);
                    continue;
                }
                if (pan == null) return;
                int cur = Math.Abs(pan.AutoScrollPosition.Y);
                BarSeek(tb, cur + (down ? 1 : -1) * Dpi.S(60));
            }
        }

        private void BarDown(Control host, Control tb, MouseEventArgs e)        {
            if (e.Button != MouseButtons.Left) return;
            int top, th, y, th2, vis, total, cur, maxF;
            BarGeom(host, tb, out top, out th, out y, out th2, out vis, out total, out cur, out maxF);
            if (maxF <= 0) return;
            if (e.Y >= y && e.Y <= y + th2)
            {
                barHost = host;
                barBox = tb;
                barGrabY = e.Y;
                barStartFirst = cur;
                host.Capture = true;
            }
            else
            {
                // 点轨道 = 翻一屏
                BarPage(tb, e.Y >= y);
                host.Invalidate();
            }
        }

        private void BarMove(Control host, Control tb, MouseEventArgs e)
        {
            if (barHost != host || barBox != tb) return;
            int top, th, y, th2, vis, total, cur, maxF;
            BarGeom(host, tb, out top, out th, out y, out th2, out vis, out total, out cur, out maxF);
            int travel = Math.Max(1, th - th2);
            int target = barStartFirst + (int)((long)(e.Y - barGrabY) * maxF / travel);
            if (target < 0) target = 0;
            if (target > maxF) target = maxF;
            BarSeek(tb, target);
            host.Invalidate();
        }

        private void BarUp(Control host, Control tb, MouseEventArgs e)
        {
            if (barHost != host) return;
            barHost = null;
            barBox = null;
            if (host.Capture) host.Capture = false;
            host.Invalidate();
        }

        private void BarWheel(Control host, Control tb, MouseEventArgs e)
        {
            int times = Math.Abs(e.Delta) >= 120 ? 3 : 1;
            BarStep(tb, e.Delta < 0, times);
            host.Invalidate();
        }

        /// <summary>自检用：把正文往下滚几行，验证自绘条和文本框真的联上了（两张小窗图的滑块位置应不同）。</summary>
        internal void ScrollDescForTest(int lines)
        {
            // 2026-12-08：正文不再是「框内滚」，改成整块阅读区滚（正文 + 评论共用一条条）
            if (readScroll == null || !readScroll.Visible) return;
            int px = Math.Abs(lines) * S(30);
            BarSeek(readScroll, Math.Abs(readScroll.AutoScrollPosition.Y) + (lines > 0 ? px : -px));
            barRead.Invalidate();
        }

        /// <summary>自检用：造一段带 [img] 的长原文，把图文混排逼出来（图故意给个假地址，取不到会自动退出，只剩文字块）。
        /// 目的有两个：一是看块间距和换行，二是那条系统白滚动条有没有被自绘条盖掉。</summary>
        internal void FlowForTest()
        {
            if (detailItem == null) return;
            string body = "第一段：这段是原文正文，用来确认图文混排的块与块之间、文字块自己的行距是不是正常。";
            for (int i = 2; i <= 9; i++)
                body += "\n\n第" + i.ToString() + "段：再补一段够长的说明文字，把内容撑到超出正文框的高度，右侧滚动条才有机会出场；"
                    + "顺便验证长句在这一栏宽度下的折行位置对不对、右边会不会被条压住。";
            descRaw = body + "\n\n[img]https://x.invalid/nothere.png[/img]\n\n尾部一段：图片块的位置就在这里，取不到会自己退出，退出后上下两段应当重新贴紧。";
            descPicUrls.Clear();
            descPicUrls.Add("https://x.invalid/nothere.png");
            showZh = false;
            RenderDesc();
        }

        /// <summary>自检用：图文混排往下推几十像素，验证自绘条和面板真的联上了。</summary>
        internal void ScrollFlowForTest(int px)
        {
            if (!descFlow.Visible) return;
            BarSeek(descFlow, Math.Abs(descFlow.AutoScrollPosition.Y) + px);
            barFlow.Invalidate();
        }
        /// <summary>自检窗口不激活：Show() 时不要把用户正在用的窗口切走。</summary>
        protected override bool ShowWithoutActivation
        {
            get { return quiet; }
        }

        private void SetQueryCue()
        {
            try
            {
                SendMessage(txtQuery.Handle, EM_SETCUEBANNER, (IntPtr)1, Lang.S("搜名称，或粘贴 Steam 网页链接（支持网页链接解析）"));
            }
            catch { }
        }

        private void ApplyLayout()
        {
            int W = ClientSize.Width, H = ClientSize.Height;
            int m = S(M);

            // 顶部一行：左边找，右边去别处（整体让出 34px 自绘标题条）
            // 2026-12-02 用户提「搜索框大小比例不对」：这一行原来 28 / 30 / 32 三种高度混着，
            // 输入框 28 高、按钮 30 高、下拉 28 高，看着参差。现在统一成契约里的 32 高，
            // 分类下拉收成 150（原来 160，比搜索框矮一截还更宽），搜索按钮 68。
            const int RH = 32;
            int y = S(14) + S(34);
            lblCat.SetBounds(m, y + S(6), S(36), S(20));            // 文字基线和 32 高的框对齐
            cboCat.SetBounds(m + S(40), y, S(150), S(RH));

            int bx = W - m;
            segMode.SetBounds(bx - S(184), y, S(184), S(RH)); bx -= S(184) + S(8);
            // 2026-12-08：标签改成「最多订阅（按趋势）」后比原来长一倍，写死 104 会把字切掉。
            // 按最长的那条量宽度（FitW 返回设计值，26 = 下拉箭头 + 两侧留白），宽度跟着字走，以后改文案不用再对数字。
            int sortW = S(104);
            foreach (object o in cboSort.Items)
            {
                GalChoice gc = o as GalChoice;
                if (gc == null) continue;
                int w = S(Theme.FitW(gc.Label, Theme.UI, 0, 26));
                if (w > sortW) sortW = w;
            }
            cboSort.SetBounds(bx - sortW, y, sortW, S(RH)); bx -= sortW + S(8);
            int daysW = S(104);
            foreach (object o in cboDays.Items)
            {
                int w = S(Theme.FitW(o.ToString(), Theme.UI, 0, 26));
                if (w > daysW) daysW = w;
            }
            cboDays.SetBounds(bx - daysW, y, daysW, S(RH)); bx -= daysW + S(8);
            btnSearch.SetBounds(bx - S(68), y, S(68), S(RH)); bx -= S(68) + S(8);
            int qx = m + S(40) + S(150) + S(8);
            txtQuery.SetBounds(qx, y, Math.Max(S(120), bx - S(8) - qx), S(RH));
            
            int top = S(56) + S(34);
            int bottom = S(64);
            int bodyH = Math.Max(S(160), H - top - bottom);
            host.SetBounds(m, top, W - 2 * m, bodyH);
            detail.SetBounds(m, top, W - 2 * m, bodyH);

            // 页签切换：整个窗口要么是画廊，要么是「我的下载」页
            bool dm = downsMode;
            lblCat.Visible = !dm; cboCat.Visible = !dm; txtQuery.Visible = !dm; btnSearch.Visible = !dm;
            cboSort.Visible = !dm;
            cboDays.Visible = !dm;
            // 翻页条和「已加载 N 个」是卡片墙自己的东西：详情页是一屏独立页面，不挂这一行（12-04）
            bool wallBar = !dm && !(detail != null && detail.Visible);
            btnTop.Visible = wallBar; lblStatus.Visible = wallBar;
            // 下载页不再给「← 创意工坊」单留一行（那一行中间全是空白）：返回走右上角那颗键，
            // 整块内容往上顶 42px，列表直接多出近两行的高度。
            segMode.Visible = true;              // 两段始终在场：在下载页里也要能看见「自己在哪」
            host.Visible = !dm;
            if (dm) detail.Visible = false;
            downsPage.Visible = dm;
            int pageTop = dm ? S(14) + S(34) : S(56) + S(34);
            downsPage.SetBounds(m, pageTop, W - 2 * m, Math.Max(S(200), H - pageTop - S(12)));

            // 底部状态 + 回到顶部（12-05 用户定：翻页整块撤掉，只做往下滑自动加载）
            int by = H - bottom + S(6);
            btnTop.SetBounds(W - m - S(84), by, S(84), S(30));
            lblStatus.SetBounds(m, by + S(6), Math.Max(S(130), W - m - S(84) - S(8) - m), S(18));

            // 详情页内部：图集（大图在上、缩略条在下）+ 右栏（信息与配套）—— 2026-12-03 用户定的 A + B。
            int dw = detail.ClientSize.Width, dh = detail.ClientSize.Height;
            int heroBoxH = Math.Min(S(260), Math.Max(S(200), dh * 35 / 100));
            int heroW = Math.Min(dw * 46 / 100, heroBoxH * 16 / 9);
            heroW = Math.Max(S(200), Math.Min(heroW, dw - S(260)));
            picHero.SetBounds(0, 0, heroW, heroBoxH);
            // 小字只占底下一条：整块盖住的话，首字母大字没地方站（12-08 跟右栏详情统一）
            lblHeroHint.SetBounds(Dpi.S(8), Math.Max(0, picHero.ClientSize.Height - Dpi.S(26)), Math.Max(Dpi.S(16), picHero.ClientSize.Width - Dpi.S(16)), Dpi.S(22));

            // 缩略条：放不下就「开窗」—— 只摆当前能站下的几张，靠左右箭头走。
            // 不用 AutoScroll：WinForms 的原生滚动条是白的，在深色界面上像一块贴纸（12-03 真机看到）。
            bool hasShots = shots.Count > 1;
            btnShotPrev.Visible = hasShots; btnShotNext.Visible = hasShots; lblShotIdx.Visible = hasShots;
            shotBar.Visible = hasShots;
            int navY = heroBoxH + S(6);
            btnShotPrev.SetBounds(0, navY, S(24), S(22));
            btnShotNext.SetBounds(Math.Max(0, heroW - S(24)), navY, S(24), S(22));
            lblShotIdx.SetBounds(S(30), navY + S(3), Math.Max(S(60), heroW - S(60)), S(18));
            int stripY = hasShots ? navY + S(24) : heroBoxH;
            int stripH = hasShots ? S(44) : 0;
            shotBar.SetBounds(0, stripY, heroW, stripH);
            int cap = hasShots ? Math.Max(1, heroW / S(74)) : 0;      // 一格 68 宽 + 6 间隙
            if (hasShots)
            {
                // 2026-12-08 用户：切到第 7 张以后时，选中格要落在缩略条中间，前后才点得到；
                // 头几张/尾几张放不下就贴边（自然就处理了「前三张和最后三张」）
                ScrollShotWindow(cap);
            }
            lblShotTag.SetBounds(Math.Max(0, heroW - S(58)), Math.Max(0, heroBoxH - S(26)), S(52), S(20));   // 贴在大图右下
            lblShotTag.Visible = hasShots && lblShotTag.Text.Length > 0;
            // 右栏：标题 → 星级（单独一行金色）→ 信息 → 标签 → 状态。原来星星混在灰色信息行里，用户说看不见。
            int tx = heroW + S(18);
            int tw = Math.Max(S(200), dw - tx);
            int ty = S(2);
            lblTitle.SetBounds(tx, ty, tw, S(46));
            int iy = ty + S(50);
            if (lblStars.Visible)
            {
                lblStars.SetBounds(tx, iy, S(118), S(24));
                lblVotes.SetBounds(tx + S(120), iy + S(3), Math.Max(S(80), tw - S(120)), S(20));
                iy += S(28);
            }
            lblMeta.SetBounds(tx, iy, tw, S(18)); iy += S(20);
            lblTags.SetBounds(tx, iy, tw, S(18)); iy += S(20);
            lblState.SetBounds(tx, iy, tw, S(18)); iy += S(22);
            barLoad.SetBounds(tx, iy, tw, S(7));

            // 2026-12-08 重排：普通 MOD 走「右栏配套 + 下面一整块阅读区（正文+评论一条条）」；
            // 合集走「简介在上 + 整宽子项列表」，不再把 71 个子项塞进右栏一条缝。
            int leftBottom = stripY + stripH;
            int depTop = iy + S(10);
            int depN = depItems.Count;
            int collN = colls.Count;
            bool coll = detailItem != null && detailItem.IsCollection;
            int sbW = SystemInformation.VerticalScrollBarWidth;
            int btnY = dh - S(34);
            lblDepHead.Visible = depN > 0;
            lblDepHead.Text = coll ? Lang.F("合集里的 {0} 个 MOD", depN) : Lang.F("配套 MOD（{0}）", depN);

            if (coll)
            {
                depList.Visible = depN > 0;
                collList.Visible = false; lblCollHead.Visible = false;
                barCmt.Visible = false;
                int contentTop = Math.Max(leftBottom, iy) + S(10);
                int contentBot = btnY - S(8);
                int totalH = Math.Max(S(240), contentBot - contentTop);
                int descH = Math.Min(Math.Max(S(64), totalH * 3 / 10), Math.Max(S(64), totalH - S(150)));
                readScroll.SetBounds(0, contentTop, dw, descH);
                barRead.SetBounds(dw - sbW, contentTop, sbW, descH);
                int cw0 = Math.Max(S(240), dw - sbW - S(2));
                readContentH = LayoutReading(cw0, false);
                readScroll.AutoScrollMinSize = new Size(0, Math.Max(0, readContentH));
                barRead.Visible = readContentH > descH + S(2);
                readScroll.Visible = true;
                int listTop = contentTop + descH + S(22);
                int listH = Math.Max(S(120), contentBot - listTop);
                lblDepHead.SetBounds(S(2), listTop - S(18), dw, S(16));
                depList.SetBounds(0, listTop, dw, listH);
                barDep.SetBounds(dw - sbW, listTop, sbW, listH);
                barDep.Visible = depN > 0;
                int rowWc = Math.Max(S(240), dw - sbW - S(6));
                for (int i = 0; i < depList.Controls.Count; i++)
                {
                    DepRow one = depList.Controls[i] as DepRow;
                    if (one != null) LayoutDepRow(one, rowWc);
                }
                depContentH = depN * S(68);
            }
            else
            {
                depList.Visible = depN > 0;
                lblDepHead.SetBounds(tx, depTop, tw, S(18));
                int collH = collN * S(28);
                bool collMulti = collN > 1;
                int depWant = depN > 0 ? depN * S(60) + S(4) : 0;
                int depCap = Math.Max(Math.Max(S(66), leftBottom - depTop - S(22)), Math.Min(S(160), dh * 45 / 100));
                if (dh < S(560)) depCap = Math.Min(depCap, S(56));
                int collBlock = collN == 0 ? 0 : (collMulti ? S(30) + collH : S(34));
                int fitCap = leftBottom - depTop - S(22) - (depN > 0 ? collBlock : 0);
                if (depN > 0 && fitCap >= S(120) && fitCap < depCap) depCap = fitCap;
                int depH = depN > 0 ? Math.Min(depWant, depCap) : 0;
                depList.SetBounds(tx, depTop + S(22), tw, Math.Max(0, depH));
                barDep.SetBounds(tx + tw - sbW, depTop + S(22), sbW, Math.Max(0, depH));
                barDep.Visible = depN > 0 && depH > 0;
                int rowW2 = Math.Max(S(240), depList.ClientSize.Width - S(6));
                for (int i = 0; i < depList.Controls.Count; i++)
                {
                    DepRow one = depList.Controls[i] as DepRow;
                    if (one != null) LayoutDepRow(one, rowW2);
                }
                depContentH = depN * (depIsCollection ? S(68) : S(60));

                int collTop = depTop + (depN > 0 ? S(22) + depH + S(8) : S(4));
                lblCollHead.Visible = collMulti;
                collList.Visible = collN > 0;
                if (collN > 0)
                {
                    if (collMulti)
                    {
                        lblCollHead.SetBounds(tx, collTop, tw, S(18));
                        collList.SetBounds(tx, collTop + S(20), tw, collH);
                    }
                    else
                    {
                        collList.SetBounds(tx, collTop, tw, S(28));
                    }
                    for (int k = 0; k < collList.Controls.Count; k++)
                    {
                        Label cl = collList.Controls[k] as Label;
                        int clw = Math.Max(S(160), tw - S(24));
                        if (cl != null) clw = Math.Min(clw, Math.Max(S(120), S(Theme.FitW(cl.Text, Theme.UISmall, 0, 30))));
                        collList.Controls[k].SetBounds(0, k * S(28), clw, S(26));
                    }
                }
                int rightBottom = collN == 0 ? depTop + (depN > 0 ? S(22) + depH : 0)
                    : (collMulti ? collTop + S(20) + collH : collTop + S(30));

                int readTop = Math.Max(leftBottom, rightBottom) + S(12);
                int readH = Math.Max(S(90), btnY - S(8) - readTop);
                readScroll.SetBounds(0, readTop, dw, readH);
                barRead.SetBounds(dw - sbW, readTop, sbW, readH);
                int cw = Math.Max(S(240), dw - sbW - S(2));
                readContentH = LayoutReading(cw, true);
                readScroll.AutoScrollMinSize = new Size(0, Math.Max(0, readContentH));
                barRead.Visible = readContentH > readH + S(2);
                readScroll.Visible = true;
            }
            // 返回收进右上角那颗键之后，底排从 0 起排（2026-12-04）
            btnGet.Visible = !coll;
            btnGet.SetBounds(0, btnY, S(116), S(32));
            btnDeps.SetBounds(coll ? 0 : S(124), btnY, S(132), S(32));
            btnOpen.SetBounds(btnDeps.Visible ? btnDeps.Right + S(8) : (coll ? S(140) : S(132)), btnY, S(120), S(32));
            btnFav.SetBounds(btnOpen.Right + S(8), btnY, S(96), S(32));
            btnLang.SetBounds(dw - S(96), btnY, S(96), S(32));

            // 作者提示（2026-12-08）：底排右侧空白里一颗小胶囊，点它去 Steam 给作者点关注/收藏。
            int tipW = Math.Min(S(400), Math.Max(S(150), S(Theme.FitW(lblTipAuthor.Text, Theme.UISmall, 0, 26))));
            int tipX = dw - S(96) - S(12) - tipW;
            if (tipX < btnFav.Right + S(10)) tipX = btnFav.Right + S(10);
            int tipW2 = Math.Max(S(90), Math.Min(tipW, dw - tipX - S(2)));
            tipAuthor.SetBounds(Math.Max(0, tipX), btnY + S(4), tipW2, S(24));
            lblTipAuthor.SetBounds(S(10), 0, Math.Max(S(60), tipW2 - S(16)), S(24));
            tipAuthor.Visible = true;

            // 自绘条必须压在系统白条上面（AutoScroll 的竖条是窗口自身的，只能靠同层盖）
            barRead.BringToFront();
            barDep.BringToFront();
            SyncCaption();          // 右上角键的形态：详情页 = ←，其余 = ×
        }

        // ---------------------------------------------------------- 找

        /// <summary>分类下拉：直接借用方案树的位置名当搜索词，跟列表窗口同一套。</summary>
        private void FillCats()
        {
            cboCat.Items.Clear();
            cboCat.Items.Add(new GalChoice { Label = "全部物品", Query = "" });

            List<Slot> slots = null;
            try { if (owner != null && owner.Tree != null) slots = owner.Tree.Slots; } catch { }
            if (slots == null || slots.Count == 0) return;

            HashSet<string> cats = new HashSet<string>(StringComparer.Ordinal);
            foreach (Slot s in slots)
            {
                if (s == null || string.IsNullOrEmpty(s.Cat)) continue;
                if (cats.Add(s.Cat))
                    cboCat.Items.Add(new GalChoice { Label = "【" + s.Cat + "】", Query = Workshop.CatWord(s.Cat), Tag = Workshop.TagFor(s.Cat, null) });
            }
            // 小分类（枪械 → 步枪、僵尸 → 特感）：比大类准，又比单个位置宽
            HashSet<string> subs = new HashSet<string>(StringComparer.Ordinal);
            foreach (Slot s in slots)
            {
                if (s == null || string.IsNullOrEmpty(s.Sub)) continue;
                if (!subs.Add(s.Cat + "\u0001" + s.Sub)) continue;
                cboCat.Items.Add(new GalChoice
                {
                    Label = (s.Cat.Length > 0 ? s.Cat + " · " : "") + s.Sub,
                    Query = Workshop.SubWord(s.Sub),
                    Tag = Workshop.TagFor(s.Cat, s.Sub)
                });
            }
            foreach (Slot s in slots)
            {
                if (s == null || string.IsNullOrEmpty(s.Name)) continue;
                {
                    string prim0 = Workshop.SearchWord(s.Name, s.Key);
                    string[] qs0 = Workshop.SlotQueryList(s.Name, prim0, Workshop.SlotAliases(s.Name));
                    cboCat.Items.Add(new GalChoice
                    {
                        Label = (s.Cat.Length > 0 ? s.Cat + " · " : "") + s.Name,
                        Query = qs0.Length > 0 ? qs0[0] : prim0,          // 中文优先
                        Aliases = qs0.Length > 1 ? Workshop.Take(qs0, 1, 2) : new string[0],
                        Tag = Workshop.TagFor(s.Cat, s.Sub)
                    });
                }
            }
        }

        /// <summary>
        /// 换搜索条件 → 从第 1 页重新来（清空墙、清空去重表）。
        /// </summary>
        /// <summary>
        /// 外部（方案树的推荐区）点了某一张：直接进它的详情页，而不是停在一墙搜索结果上。
        /// 顺手把搜索词填好、后台铺一页，这样点「← 返回」回到的是这一类的结果墙，不是空墙。
        /// </summary>
        /// <summary>文件被删掉了：卡片上的「已下载」标记也跟着撤掉。</summary>
        internal void ForgetDownloaded(string id)
        {
            try
            {
                if (string.IsNullOrEmpty(id)) return;
                grid.DownloadedIds.Remove(id);
                grid.Invalidate();
            }
            catch { }
        }

        internal void ShowItemFrom(string query, WsItem it)
        {
            if (it == null) return;
            fromRec = true;                  // 从外面（推荐区）点进来：这一层没有卡片墙，返回就是关窗口
            detailStack.Clear();             // 从外面点进来是新的一层，别带着上一次的历史
            if (!string.IsNullOrEmpty(query)) txtQuery.Text = query;
            // 外部来源（GameBanana 等）的条目：直接进详情，不再去敲 Steam 搜索
            if (it.Id.StartsWith("gb", StringComparison.Ordinal) || it.Id.StartsWith("s", StringComparison.Ordinal))
            {
                ShowDetail(it);
                return;
            }
            if (ready && !busy) DoSearch(1);
            ShowDetail(it);
        }

        /// <summary>外部（方案树的推荐区）指定搜索词：填进框子并按新条件搜一次。</summary>
        internal void SetQuery(string q)
        {
            if (string.IsNullOrEmpty(q)) return;
            fromRec = false;                 // 只按搜索词开：返回停在结果墙上，这是正常一层
            txtQuery.Text = q;
            if (ready && !busy) DoSearch(1);
        }

        /// <summary>
        /// 搜索框里打字点搜索 = 全站搜，不受分类下拉限制：先把分类悄悄切回「全部物品」，再按框里的词搜。
        /// 2026-12-02 新增：框里粘的是 Steam 网页链接（或直接是物品 ID / steam:// 协议）时，
        /// 不搜索，直接开那一条在我们自己程序里的详情页。
        /// </summary>
        private void SearchFromBox()
        {
            string q = txtQuery.Text.Trim();
            string oneId = Workshop.IdFromLink(q);
            if (oneId.Length > 0) { OpenById(oneId); return; }
            if (q.Length > 0 && cboCat.SelectedIndex > 0)
            {
                syncCat = true;
                try { cboCat.SelectedIndex = 0; } finally { syncCat = false; }
            }
            DoSearch(1);
        }

        /// <summary>按工坊 ID 直接开详情（链接解析 / 单条打开都用它）。查不到就退回普通搜索。</summary>
        private void OpenById(string id)
        {
            // 加载态要看得见：铺一屏骨架卡 + 按钮变「解析中…」+ 底部一句话。
            // 只写底部一行字用户会以为没点上（2026-12-02 反馈）。
            WsItem it = null;
            string oldBtn = btnSearch.Text;
            try
            {
                grid.SetItems(new List<WsItem>());
                grid.ShowSkeletonFit();
                lblStatus.Text = Lang.S("正在解析 Steam 链接，请稍候…");
                btnSearch.Text = Lang.S("解析中…");
                btnSearch.Enabled = false;
                Application.DoEvents();       // 立刻把骨架和灰按钮画出来，别等网络回来才刷
                List<WsItem> got = Workshop.Fetch(new List<string>(new string[] { id }));
                if (got != null && got.Count > 0) it = got[0];
            }
            catch { }
            finally
            {
                btnSearch.Text = oldBtn;
                btnSearch.Enabled = true;
            }
            if (it == null || it.Title.Length == 0)
            {
                // 解析失败：当普通搜索词用，别让人以为按了没反应
                lblStatus.Text = Lang.S("链接里的物品没查到（可能已下架），按关键词搜一次");
                DoSearch(1);
                return;
            }
            lblStatus.Text = "";
            ShowDetail(it);
        }

        private void DoSearch(int p)
        {
            if (busy) return;
            searchGen++;                       // 换条件：在途的预取全部作废
            retryPage = 0;
            prefetched = null;
            back.Clear();                      // 换搜索：攒的余数一起丢
            seenIds.Clear();
            atEnd = false;
            autoDone = false;
            pagesLoaded = 0;
            grid.SetItems(new List<WsItem>()); // 旧结果连图一起清（换搜索了）
            grid.ShowSkeletonFit();             // 立刻铺满一屏骨架，别让人对着空墙猜
            grid.FooterText = "";
            grid.FooterClickable = false;
            lblStatus.Text = Lang.S("正在搜工坊…");
            LoadPage(p, false);
        }

        /// <summary>往后翻一页（追加，不清空）。预扫好的数据直接上墙，不用再等网络。</summary>
        private void LoadMore()
        {
            if (busy || atEnd) return;
            if (prefetched != null && prefetchedPage == page + 1)
            {
                List<WsItem> pv = prefetched;
                prefetched = null;
                page++;
                pagesLoaded++;
                List<WsItem> batch = new List<WsItem>();
                foreach (WsItem one in pv) if (one != null && seenIds.Add(one.Id)) batch.Add(one);
                if (batch.Count == 0) atEnd = true;
                else if (batch.Count < PageSize) autoDone = true;
                foreach (WsItem one in batch) back.Add(one);
                FlushBack();                   // 按整行发：不够一整行的留到下一批，底部不再缺格
                UpdateFooter();
                KickPrefetch();                // 接着预扫下一页
                return;
            }
            LoadPage(page + 1, true);
        }

        /// <summary>当前列数（跟着窗口宽度走）。</summary>
        private int ColsNow { get { int c = grid.ColsForTest; return c < 1 ? 1 : c; } }
        /// <summary>一批最多发几张 = 8 行（4 列 32 张 / 5 列 40 / 3 列 24）。</summary>
        private int WantNow { get { return ColsNow * RowsPerPage; } }

        /// <summary>
        /// 把攒下的条目按**整行**发给卡片墙，返回这次真发出去几张。
        ///
        /// 为什么不一页直接上墙：Steam 一页 30（网页）/50（API）、别名合并还会再多几条，
        /// 除不尽列数（4 列 30 张 = 7 行半），末尾就永远空 1~3 格 —— 就是「每页底部缺几个卡」。
        /// 现在只发整行，余数留到下一批；到底了才允许半行（那一行本来就是收尾）。
        /// </summary>
        private int FlushBack()
        {
            if (back.Count == 0) return 0;
            int cols = ColsNow;
            int take = Math.Min(back.Count, WantNow);
            if (!atEnd && !autoDone) take = (take / cols) * cols;
            if (take <= 0) return 0;
            List<WsItem> batch = back.GetRange(0, take);
            back.RemoveRange(0, take);
            if (grid.Items.Count == 0) grid.SetItems(batch);
            else grid.AppendItems(batch);
            return take;
        }

        /// <summary>
        /// 下拉 + 输入框 → 这次真发给工坊的排序。
        /// 「最相关」只在用户自己打了关键词时成立：按分类点进来（比如「近战」→ melee）文本没有可比性，
        /// 硬按文本排会把一屏热门换成几个文件名碰巧带 melee 的包，所以退回趋势。
        /// </summary>
        /// <summary>时间范围下拉 → 天数（0 = 全部时间）。</summary>
        private int EffectiveDays()
        {
            switch (cboDays.SelectedIndex)
            {
                case 1: return 7;
                case 2: return 30;
                case 3: return 90;
                case 4: return 180;
                case 5: return 365;
                default: return 0;
            }
        }

        private string EffectiveSort()
        {
            GalChoice s = cboSort.SelectedItem as GalChoice;
            string sort = s == null ? "textsearch" : s.Sort;
            if (string.Equals(sort, "textsearch", StringComparison.OrdinalIgnoreCase)
                && txtQuery.Text.Trim().Length == 0) sort = "trend";
            return sort;
        }

        /// <summary>
        /// 取一页。append=false 是换搜索（替换整面墙），append=true 是翻页（往后接）。
        ///
        /// 到底的判断靠「这一页返回的 id 不足 30 个」——原来用 items.Count >= 20 当「还有下一页」，
        /// 第一页正好 20~29 个时会亮着按钮点了却翻出空页，不足 20 个又会误判到底。
        /// </summary>
        private void LoadPage(int p, bool append)
        {
            if (busy)
            {
                if ((DateTime.Now - busySince).TotalSeconds < 120)
                {
                    Core.Log("INFO", "搜索被上一个操作占着（" + (int)(DateTime.Now - busySince).TotalSeconds + " 秒），等它结束");
                    return;
                }
                busy = false;
                btnSearch.Enabled = true;
                btnGet.Enabled = true;
                lblStatus.Text = Lang.S("上一个操作卡住了，已自动恢复，可以继续搜");
                Core.Log("WARN", "看门狗：busy 超过 120 秒，已强制解锁");
            }
            GalChoice c = cboCat.SelectedItem as GalChoice;
            string q = txtQuery.Text.Trim();
            string tag = "";
            if (q.Length == 0 && c != null) { q = c.Query; tag = c.Tag; }   // 自己打字的搜索不带分类标签
            string[] alts = (q.Length > 0 && c != null && txtQuery.Text.Trim().Length == 0) ? (c.Aliases ?? new string[0]) : new string[0];
            // 12-10：自己打字的搜索也会有英文等价词，统一在 Workshop.SearchWithAliases 里补（这里不用重复算）
            string sort = EffectiveSort();
            int days = EffectiveDays();
            grid.SortMode = sort;   // 卡片底部那行数字跟着排序换（最高评价写星级+评分人数，最新发布写几天前）

            busy = true;
            busySince = DateTime.Now;
            btnSearch.Enabled = false;
            if (!append) lblStatus.Text = Lang.S("正在搜工坊…");
            if (append)
            {
                grid.ShowSkeletonAppend();            // 骨架跟在已有卡片后面，等待看得见（底条状态交给 UpdateFooter）
            }

            Thread t = new Thread(delegate()
            {
                List<WsItem> got = null;
                int idCount = 0;
                string err = null;
                bool gbUsed = false;
                try
                {
                    int pc;
                    got = Workshop.SearchWithAliases(q, alts, sort, p, tag, 2, 0, days, out pc);   // 主词 + 最多 2 个备选，按 ID 合并
                    idCount = pc;                                  // 翻页「到底」只看主查询那页的条数
                }
                catch (Exception ex) { err = ex.Message; }
                if (got == null && err != null)
                {
                    // 工坊整条不通：换 GameBanana，别让搜索窗口只剩一句「搜索失败」
                    try
                    {
                        string srcName;
                        List<WsItem> alt = Sources.Take(q, p, 30, out srcName);
                        if (alt != null && alt.Count > 0) { got = alt; idCount = alt.Count; err = null; gbUsed = true; }
                    }
                    catch { }
                }

                Ui(delegate()
                {
                    busy = false;
                    btnSearch.Enabled = true;
                    // 搜索途中改了排序：这一页作废，立刻按新排序重搜第一页。
                    // 不这么做的话，用户改了排序只能再点一次搜索，体验上就是「下拉没反应」。
                    if (pendingSort) { pendingSort = false; DoSearch(1); return; }
                    if (err != null)
                    {
                        // 失败必须撤骨架：留着一墙占位卡继续扫光，用户会以为还在搜，其实连接早断了。
                        // 底部换成可点的「重试」，点一下重搜这一页，不往后跳。
                        grid.HideSkeleton();
                        retryPage = p;
                        retryAppend = append;
                        grid.EmptyText = "搜索失败";
                        grid.EmptyHint = (err ?? "").Replace("\r", " ").Replace("\n", " ");
                        grid.FooterText = "点这里重试";
                        grid.FooterClickable = true;
                        lblStatus.Text = "搜索失败：" + err;
                        RelayoutWall();
                        return;
                    }

                    page = p;
                    if (gbUsed) lblStatus.Text = Lang.S("工坊连不上，下面是 GameBanana 的搜索结果");
                    // 去重：排序变化时同一物品可能在相邻两页都出现，重复卡片比少几张更让人困惑
                    // 预扫只在本批内部去重：以前这里往 seenIds 里塞，正式取这一页时全被判成「已上墙」，
                    // 于是「去重后=0」→ 提前判到底 —— ak47 明明有 7933 个，只看到 60 个就停，就是它。
                    List<WsItem> fresh = new List<WsItem>();
                    HashSet<string> localSeen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (WsItem one in got)
                        if (one != null && localSeen.Add(one.Id)) fresh.Add(one);

                    atEnd = fresh.Count == 0;                       // 真到底：这一页一条新的都没有
                    autoDone = idCount < PageSize || atEnd;         // 这页不满 30：自动滚动到此为止，后面交给用户点
                    // 12-05：到底与否留个数字痕迹，下次「翻不了页」直接看日志，不用猜
                    Core.Log("INFO", "SEARCH[" + sort + (days > 0 ? "|" + days + "天" : "") + "] 第 " + p + " 页 接口给=" + idCount + " 去重后=" + fresh.Count + " 页上限=" + PageSize + " 到底=" + (atEnd ? "是" : "否") + " 自动停=" + (autoDone ? "是" : "否"));
                    pagesLoaded = append ? pagesLoaded + 1 : 1;

                    retryPage = 0;
                    foreach (WsItem one in fresh) back.Add(one);
                    // 12-05：一页 30 条、一批 32 张，差 2 张必然凑不满 —— 先把下一页补进缓冲再上墙。
                    // 以前是先发 28 张、补页后又发 32 张，一次搜索就上 60 张，跟「一次 32」不符。
                    if (!atEnd && !autoDone && fresh.Count > 0 && back.Count < WantNow) { LoadPage(p + 1, append); return; }
                    int sent = FlushBack();                 // 按整行发，余数留到下一批
                    if (!append && grid.Items.Count == 0) grid.SetItems(new List<WsItem>());   // 没东西可发：撤骨架走空态
                    // 用户可能已经从推荐区直接进了某个详情页：搜索晚回来时别把详情页顶回墙
                    if (!append && (detail == null || !detail.Visible)) { ShowGallery(); host.ScrollTo(0); }

                    UpdateFooter();
                    // 用户点了「加载更多」但这一页一条新的都没有：明确回一句，别让人以为点了没反应
                    if (append && fresh.Count == 0) lblStatus.Text = "已加载 " + grid.Items.Count + " 个 · 没有更多了";
                    KickPrefetch();
                    if (grid.Items.Count == 0)
                    {
                        lblStatus.Text = Lang.S("没搜到。换个词试试，或把「分类」切到「全部物品」。");
                        grid.EmptyText = "没搜到";
                        grid.EmptyHint = "换个词试试，或把「分类」切到「全部物品」";
                        grid.Invalidate();
                    }
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        /// <summary>
        /// 底部提示与状态集中在这里算。
        /// 12-05 用户定：翻页按钮整块撤掉，只留「往下滑自动加载」——加载中给一句进度，
        /// 到底就干净收住（不写「到底了」，墙末那一行本来就是收尾的大卡）。
        /// </summary>
        private void UpdateFooter()
        {
            int n = grid.Items.Count;
            grid.CenterLastRow = (atEnd || autoDone) && !busy;   // 自动加载停了、或真到底：末行不满就居中（A 方案）
            if (busy)
            {
                // 加载中不把底条抹成「正在加载…」—— 那样滑到底只看到一句进度，像入口没了。
                // 底条继续写「加载更多」（已有卡片时可点，但点了也会被 busy 挡住），进度放状态栏。
                grid.FooterText = n == 0 ? "正在加载…" : "加载更多";
                grid.FooterClickable = n > 0;
            }
            else if (n == 0 || atEnd)
            {
                // 空墙 / 已到底：底部不写字（到底那行本来就是收尾的大卡，写「到底了」是多余的一行）
                grid.FooterText = "";
                grid.FooterClickable = false;
            }
            else
            {
                // 12-05：底部常驻一条可点的「加载更多」；平时滑到倒数第二行自己会接，这条留着当兜底。
                // 到底和空墙都不显示。
                grid.FooterText = "加载更多";
                grid.FooterClickable = true;
            }
            lblStatus.Text = busy && n > 0 ? "已加载 " + n + " 个 · 正在加载下一批…" : (n == 0 ? lblStatus.Text
                : "已加载 " + n + " 个" + (atEnd ? "" : (autoDone ? " · 点底部加载更多" : " · 下滑继续加载")));

            // 底部提示条改高改矮都会影响墙的总高度，必须跟着重算 ——
            // 少了这一步，提示文字就算写好了也会被控件边界裁掉（第一版就是这么不显示的）。
            RelayoutWall();
        }

        /// <summary>
        /// 预扫下一页：数据 + 元数据 + 缩略图全部提前备好。
        /// 只预取一页、失败静默、换搜索条件即作废 —— 克制，不把 Steam 刷狠了。
        /// 滑到底触发加载时，预扫好的直接上墙，0 网络等待。
        /// </summary>
        private void KickPrefetch()
        {
            if (atEnd || autoDone || busy || prefetching) return;
            if (prefetched != null && prefetchedPage == page + 1) return;   // 已经备好
            int gen = searchGen;
            GalChoice c = cboCat.SelectedItem as GalChoice;
            string q = txtQuery.Text.Trim();
            if (q.Length == 0 && c != null) q = c.Query;
            string[] altsP = (q.Length > 0 && c != null && txtQuery.Text.Trim().Length == 0) ? (c.Aliases ?? new string[0]) : new string[0];
            string sort = EffectiveSort();
            int days = EffectiveDays();
            grid.SortMode = sort;   // 卡片底部那行数字跟着排序换（最高评价写星级+评分人数，最新发布写几天前）
            int p = page + 1;
            prefetching = true;

            Thread t = new Thread(delegate()
            {
                List<WsItem> got = null;
                string err = null;
                try
                {
                    // 预扫也走统一入口：有 key 走 API、没有就落来源，别再单独去啃被墙的网页
                    int pcp;
                    got = Workshop.SearchWithAliases(q, altsP, sort, p, null, 2, 0, days, out pcp);
                }
                catch (Exception ex) { err = ex.Message; }

                Ui(delegate()
                {
                    prefetching = false;
                    if (gen != searchGen) return;                  // 条件变了，这批扔掉
                    if (err != null) { Core.Log("WARN", "画廊预扫第 " + p + " 页失败（静默）: " + err); return; }
                    // 预扫只在本批内部去重：以前这里往 seenIds 里塞，正式取这一页时全被判成「已上墙」，
                    // 于是「去重后=0」→ 提前判到底 —— ak47 明明有 7933 个，只看到 60 个就停，就是它。
                    List<WsItem> fresh = new List<WsItem>();
                    HashSet<string> localSeen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (WsItem one in got)
                        if (one != null && localSeen.Add(one.Id)) fresh.Add(one);
                    if (fresh.Count == 0) return;
                    prefetched = fresh;
                    prefetchedPage = p;
                    // 只备数据，不再预热缩略图：翻页时再按顺序一张张取，别一次打几十个图片请求
                    Core.Log("INFO", "画廊：预扫第 " + p + " 页完成（" + fresh.Count + " 个，仅数据）");
                });
            });
            t.IsBackground = true;
            t.Priority = ThreadPriority.BelowNormal;
            t.Start();
        }

        private void RelayoutWall()
        {
            grid.Relayout();
            host.Relayout();
        }

        private void GoTop()
        {
            host.ScrollTo(0);
            grid.Focus();
        }

        // ---------------------------------------------------------- 两个页面之间切换

        /// <summary>
        /// 回退语义（2026-11-21 用户反馈「回退即关闭」是 bug）：
        /// 详情页里按 Esc / Alt+← / 鼠标侧键「后退」= 回卡片墙，不能直接把整个窗口关了；
        /// 卡片墙上按 Esc 才是关窗（那才是 CancelButton 的本意）。
        /// </summary>
        protected override bool ProcessDialogKey(Keys keyData)
        {
            if (detail != null && detail.Visible)
            {
                if (keyData == Keys.Escape || keyData == (Keys.Alt | Keys.Left))
                {
                    ShowGallery();
                    return true;                     // 吃掉，别交给 CancelButton 去关窗
                }
            }
            return base.ProcessDialogKey(keyData);
        }

        protected override void WndProc(ref Message m)
        {
            if (Theme.ResizeHit(this, ref m)) return;   // 无边框后四条边自己认
            const int WM_XBUTTONUP = 0x020C;
            if (m.Msg == WM_XBUTTONUP && detail != null && detail.Visible)
            {
                int btn = (int)(((long)m.WParam >> 16) & 0xFFFF);
                if (btn == 1) { ShowGallery(); return; }   // XBUTTON1 = 鼠标侧键「后退」
            }
            base.WndProc(ref m);
        }

        /// <summary>
        /// 从「我的下载」的卡片点进来：只做联网查看（不读本地文件、不改 addonlist），
        /// 详情页补全照常走，返回键回到下载页。
        /// </summary>
        internal void OpenDetailFromDowns(string id, string title)
        {
            if (string.IsNullOrEmpty(id)) return;
            WsItem it = new WsItem();
            it.Id = id;
            it.Title = title == null ? "" : title;
            // 本地记录里有的先填上（标题 / 直链 / 大小）：不填的话详情页头部只剩「物品 <id>」，
            // 和从工坊点开看的不是同一张脸（2026-12-04 用户反馈）
            try
            {
                List<WsDownload> all = WorkshopDownloads.All();
                for (int i = 0; i < all.Count; i++)
                {
                    if (all[i].Id != id) continue;
                    if (it.Title.Length == 0) it.Title = all[i].Title;
                    if (all[i].Url.Length > 0) it.Url = all[i].Url;
                    if (all[i].Size > 0) it.Size = all[i].Size;
                    break;
                }
            }
            catch { }
            fromDowns = true;
            detailStack.Clear();
            skipDetailRestore = true;        // ShowDowns(false) 里那行「把上一次的详情拉回来」会抢先联网，得跳过
            ShowDowns(false);
            skipDetailRestore = false;
            fromDowns = true;
            ShowDetail(it);
        }

        /// <summary>
        /// 详情页里再点一条（配套、合集、正文链接）：先把当前这条压进栈，返回时能回到它。
        /// 直接调 ShowDetail 就是「换一页」，返回会一步跳回卡片墙 —— 那就是用户说的不合理。
        /// </summary>
        private void OpenDetailFrom(WsItem it)
        {
            if (it == null) return;
            if (detail != null && detail.Visible && detailItem != null && detailItem.Id != it.Id)
                detailStack.Add(detailItem);
            ShowDetail(it);
        }

        private void ShowGallery()
        {
            // 栈里还有上面那一层：原路退回那一条，别一步甩回卡片墙
            if (detailStack.Count > 0)
            {
                WsItem prev = detailStack[detailStack.Count - 1];
                detailStack.RemoveAt(detailStack.Count - 1);
                ShowDetail(prev);
                return;
            }
            // 只显示一条详情的窗口（前置底座右键开的）：没有卡片墙可回，返回就是关掉它，
            // 让焦点回到底下那层（前置底座 / 主界面）。2026-12-02 用户报「返回跑回工坊画廊」。
            if (DetailOnly) { Close(); return; }
            // 从推荐区点进来：上面没有卡片墙可回，返回就关掉本窗口，回到推荐区（用户 2026-12-08 报「多跳一层画廊」）
            if (fromRec) { fromRec = false; Close(); return; }
            // 从「我的下载」点卡片进来的详情页：返回应该回下载页，不是回卡片墙
            if (fromDowns)
            {
                fromDowns = false;
                detailStack.Clear();
                detail.Visible = false;
                detailItem = null;
                detailToken++;
                ShowDowns(true);
                return;
            }
            detailStack.Clear();
            detail.Visible = false;
            host.Visible = true;
            detailItem = null;
            detailToken++;
            ApplyLayout();          // 回墙上：翻页条重新露出来（详情页里这一行不挂）
            grid.Relayout();
            host.Relayout();
            grid.Focus();                 // 回到墙上就把焦点交给它，滚轮/键盘立刻可用
        }

        /// <summary>
        /// 右上角那颗键的形态（2026-12-04 用户要求：全程序只有「关闭」和「返回上一级」两种）：
        /// 详情页有上一级 → ←；卡片墙 / 我的下载是这一层的根 → ×。
        /// 两颗叠在同一个位置、只亮一颗，所以「右上角那个按钮」永远只有一个动作，不会跳级。
        /// </summary>
        private void SyncCaption()
        {
            if (capClose == null || capBack == null) return;
            bool atDetail = detail != null && detail.Visible;
            capBack.Visible = atDetail;
            capClose.Visible = !atDetail;
            if (atDetail) capBack.BringToFront();
            else capClose.BringToFront();
        }

        /// <summary>详情页头部三行（标题 / 元信息 / 标签）。从「我的下载」进来时本地字段是空的，
        /// 联网补齐后要再刷一次，否则和从工坊点开的不是同一张脸（2026-12-04 用户反馈）。</summary>
        private void FillHead(WsItem it)
        {
            if (it == null) return;
            Workshop.FillStarsFromCache(it);          // 接口/网页都没给评分时，用本机记下的那份
            lblTitle.Text = it.Title.Length > 0 ? it.Title : "(无标题)";
            // 2026-12-08 用户：星级和评分人数不够显眼 —— 从灰色信息行里拆出来，单独一行金色五星 + 人数。
            lblStars.Visible = it.Stars > 0;
            lblStars.Text = it.Stars > 0 ? Theme.Stars(it.Stars) : "";
            lblVotes.Visible = it.Stars > 0 && it.Votes > 0;
            lblVotes.Text = it.Votes > 0 ? WsText.Compact(it.Votes) + " 人评分" : "";
            string meta = "";
            if (it.Subs > 0) meta += (meta.Length > 0 ? "  ·  " : "") + "订阅 " + WsText.Compact(it.Subs);
            if (it.Updated > 0) meta += (meta.Length > 0 ? "  ·  " : "") + "更新 " + WsText.Ago(it.Updated);
            if (it.Size > 0) meta += (meta.Length > 0 ? "  ·  " : "") + Core.Human(it.Size);
            if (it.IsCollection) meta += (meta.Length > 0 ? "  ·  " : "") + "这是合集";
            string srcLabel = Workshop.SourceLabel(it);
            lblMeta.Text = (srcLabel.Length > 0 ? srcLabel + "　·　" : "") + (meta.Length == 0 ? "物品 " + it.Id : meta);
            lblTags.Text = it.Tags;
        }

        /// <summary>详情页状态行（会装到 / 保存到 / 配套于谁）。理由同上：联网补全后要再刷一次。</summary>
        private void FillState(WsItem it)
        {
            if (it == null) return;
            string where = it.Where.Length > 0 ? "会装到：" + it.Where + "  ·  " : "";
            string saveTo;
            try { saveTo = "保存到 " + ShortPath(Workshop.DestDir()) + "（点这里改）"; }
            catch (Exception ex) { saveTo = ex.Message; }
            lblState.Text = where + saveTo + WorkshopDownloads.ParentText(it.Id);
        }

        private void ShowDetail(WsItem it)
        {
            // 配置来源（kind=html）的条目：没有可读的详情，直接用浏览器打开
            if (it != null && it.Id.StartsWith("s", StringComparison.Ordinal) && !it.Id.StartsWith("sgb:", StringComparison.Ordinal)
                && !string.IsNullOrEmpty(it.Url))
            {
                try { System.Diagnostics.Process.Start(it.Url); }
                catch (Exception ex) { lblState.Text = Lang.S("打不开浏览器：") + ex.Message; }
                return;
            }
            // GameBanana 的条目：也走我们自己的详情页，正文/作者后台补（它没有 Steam 那套接口）
            if (it != null && it.Id.StartsWith("gb", StringComparison.Ordinal) && !it.DetailsLoaded)
            {
                string rawId = it.Id.Substring(2);
                Thread th = new Thread(delegate()
                {
                    WsItem full = null;
                    try { full = Workshop.GbDetail(rawId); } catch { }
                    if (full == null) return;
                    if (full.Title.Length == 0) full.Title = it.Title;
                    if (full.Preview.Length == 0) full.Preview = it.Preview;
                    // 期间用户可能已经点开别的条目：别把这条迟到的结果切回来（2026-12-08）
                    Ui(delegate() { if (detailItem != it) return; ShowDetail(full); });
                });
                th.IsBackground = true;
                th.Start();
            }
            // 合集判定兜底：浏览页来的条目带 IsCollection，接口直查的没有 —— 按文件名/直链再判一次
            if (it != null) it.IsCollection = it.IsCollection || Workshop.LooksLikeCollection(it);
            if (it == null) return;
            detailItem = it;
            int token = ++detailToken;
            // 2026-12-08 用户报「点开第二个还是第一个的详情页」；日志对上的是
            // WmShowWindow → PictureBox.Animate → ImageAnimator.CanAnimate 抛「参数无效」：
            // 露出详情页那一刻，大图和缩略条还挂着上一条的图（动图帧袋还在往 picHero 贴帧，
            // 帧被 Dispose 之后就成了失效 Image）。异常把下面整段刷新打断，界面就停在上一条，
            // 所以先摘动画、清图，最后才让 detail 露出来。
            DetachDetailImages(detail);
            heroAnim = false;
            ResetShots();
            host.Visible = false;
            detail.Visible = true;
            detail.BringToFront();
            SyncCaption();                  // 右上角从「×」换成「← 返回上一级」

            FillHead(it);
            FillState(it);
            btnFav.Text = Favorites.Has(it.Id) ? Lang.S("已喜爱") : Lang.S("喜爱");
            // 主按钮跟着状态走：已下载→重新下载、有更新→更新到新版、缺件→重新下载（2026-11-30）
            try
            {
                WsState.Info bst = WsState.Of(it.Id);
                if (bst.State == WsState.Downloading) { btnGet.Text = Lang.F("下载中 {0}%", bst.Pct); btnGet.Enabled = false; }
                else if (bst.State == WsState.HasUpdate) { btnGet.Text = Lang.S("更新到新版"); btnGet.Enabled = it.Url.Length > 0; }
                else if (bst.State == WsState.Broken || bst.State == WsState.Missing) { btnGet.Text = Lang.S("重新下载"); btnGet.Enabled = it.Url.Length > 0; }
                else if (bst.State == WsState.Complete) { btnGet.Text = Lang.S("检查完整性"); btnGet.Enabled = it.Url.Length > 0 || bst.File.Length > 0; }
                else { btnGet.Text = Lang.S("下载这个 MOD"); btnGet.Enabled = it.Url.Length > 0 && !it.IsCollection; }
            }
            catch { }
            // 材质包单独下没有意义：提示它得配本体（2026-11-30 用户实测：只下了 Materials 那一件）
            try
            {
                string tags = (it.Tags ?? "").ToLowerInvariant();
                if (tags.Contains("texture") && !tags.Contains("model"))
                    lblState.Text += Lang.S("　·　这是配套材质，需配合本体 MOD 一起装");
            }
            catch { }
            // GameBanana 的文件是 zip/7z 打包：按钮照常给，点下去走「下载 → 解包 → 导入 addons」
            btnGet.Enabled = !it.IsCollection && it.Url.Length > 0;

            lblHeroHint.Visible = true;
            lblHeroHint.Text = it.Preview.Length == 0 ? "（这个物品没有预览图）" : "（正在加载预览图…）";
            picHero.Invalidate();   // 首字母大字跟着新标题重画

            // 正文与译文：这里只读缓存，绝不自动翻译 —— 免费翻译接口按天限量，
            // 翻一张卡片就烧一次额度，真要看长介绍时反而没得看了。要译文得用户点按钮。
            translating = false;
            langTouched = false;
            descFail = false;
            detailClean = WsText.Clean(it.Desc);
            descRaw = it.Desc;
            SetDescPics(it.Desc);
            depItems.Clear(); depList.Controls.Clear(); depList.Visible = false; btnDeps.Visible = false;
            lblDepHead.Text = "";
            // 评论与合集：换条目必须清掉上一条的，否则会看到别人的评论（12-03）
            cmts.Clear(); cmtPage = 0; cmtTotal = 0; cmtBusy = false;
            txtCmt.Text = ""; lblCmtHead.Text = ""; cmtBox.Visible = false;
            btnCmtMore.Visible = false; btnCmtMore.Text = Lang.S("看更多评论"); btnCmtMore.Enabled = true;
            colls.Clear(); collList.Controls.Clear(); collList.Visible = false; lblCollHead.Visible = false;
            readScroll.AutoScrollPosition = new Point(0, 0);   // 换条目：阅读区回到顶部
            ApplyLayout();
            detailZh = WsTranslate.ReadCache(it.Id, it.Updated);
            showZh = detailZh != null && detailZh.Length > 0;
            RenderDesc();
            UpdateLangButton();

            // 加载动效：只在真等网络（补全文 / 大图）时转；翻译是用户自己点的，不进这个计数
            if (detailWait != null) { detailWait.Stop(); detailWait.Dispose(); detailWait = null; }
            detailLoading = 0;
            if (!sampleMode)
            {
                if (!it.DetailsLoaded && !it.IsCollection) DetailBusy(true);   // 补全文
                if (it.Preview.Length > 0) DetailBusy(true);                   // 大图
                // 接口走阶梯重试时可能一两分钟不回来，正文一直停在「正在读取介绍…」看着像卡死（12-02 用户反馈）。
                // 30 秒还没结果就先按「没取到」显示，用户仍能点「在浏览器打开」。
                if (!it.DetailsLoaded && !it.IsCollection)
                {
                    System.Windows.Forms.Timer wd = new System.Windows.Forms.Timer();
                    wd.Interval = 30000;
                    wd.Tick += delegate(object so, EventArgs se)
                    {
                        wd.Stop();
                        wd.Dispose();
                        if (IsDisposed || token != detailToken) return;
                        if (detailItem != it || it.DetailsLoaded || descFail) return;
                        descFail = true;
                        detailLoading = 0;
                        barLoad.Visible = false;
                        RenderDesc();
                        Core.Log("WARN", "详情介绍 30 秒没回来，先按「没取到」显示：" + it.Id);
                    };
                    wd.Start();
                    detailWait = wd;
                }
            }

            if (sampleMode)
            {
                // 样例模式不联网：用造出来的大图代替，好让截图能看出填满裁切的效果
                if (sampleHero != null && it.Preview.Length > 0)
                {
                    picHero.Image = CoverFill(sampleHero, picHero.Width, picHero.Height);
                    lblHeroHint.Visible = false;
                }
                return;
            }
            int pw = picHero.Width, ph = picHero.Height;
            Thread t = new Thread(delegate()
            {
                // 没有预览图地址时先用本地缓存顶一张（12-02 用户反馈：从下载页点进来的详情是空的）
                if (it.Preview.Length == 0)
                {
                    Image cached = WsThumb.FromCache(it.Id, pw * 2, ph * 2, true);
                    if (cached != null)
                    {
                        Image shot = cached;
                        Ui(delegate()
                        {
                            if (token != detailToken) { shot.Dispose(); return; }
                            if (picHero.Image != null) picHero.Image.Dispose();
                            picHero.Image = shot;
                            lblHeroHint.Visible = false;
                        });
                    }
                }
                // 浏览页只有短介绍 —— 点开时按需补全详情接口（全文/直链），一次调用
                // 配套 MOD：抓工坊页面的 Required items 区块（和正文无关）
                List<WsItem> reqs = null;
                if (!it.IsCollection) { try { reqs = Workshop.RequiredItems(it.Id); } catch { } }
                // 合集：把子项列出来（点哪条看哪条），按钮变成"下载合集"
                List<WsItem> kids = null;
                if (it.IsCollection)
                {
                    try
                    {
                        string ctitle;
                        List<string> cids = Workshop.CollectionChildren(it.Id, out ctitle);
                        if (cids != null && cids.Count > 0) kids = Workshop.Fetch(cids);
                    }
                    catch { }
                }
                // 评论与所属合集：和配套共用同一份页面（FetchItemPage 有页缓存，这三件事只花一次请求）
                List<Workshop.WsComment> cm1 = null;
                int cmTotal1 = 0;
                if (!it.IsCollection) { try { cm1 = Workshop.Comments(it.Id, 1, out cmTotal1); } catch { } }
                List<Workshop.WsColl> cols1 = null;
                try { cols1 = Workshop.Collections(it.Id); } catch { }
                if (cm1 != null || (cols1 != null && cols1.Count > 0))
                {
                    List<Workshop.WsComment> capCm = cm1;
                    List<Workshop.WsColl> capCol = cols1;
                    int capTot = cmTotal1;
                    Ui(delegate()
                    {
                        if (token != detailToken) return;     // 换条目了，别把上一条的评论贴过来
                        if (capCol != null) { colls = capCol; ApplyColls(); }
                        if (capCm != null)
                        {
                            cmts = capCm;
                            cmtPage = 1;
                            cmtTotal = capTot > 0 ? capTot : capCm.Count;
                            if (cmtTotal < cmts.Count) cmtTotal = cmts.Count;
                            RenderComments();
                        }
                    });
                }
                // 星级：详情页 JSON 也带一份。抓得到就补，抓不到（没网/页面挂）就保持浏览页那份
                bool gotStars = false;
                if (!it.IsCollection) { try { gotStars = Workshop.FillRatingFromPage(it); } catch { } }
                if (gotStars)
                {
                    Ui(delegate()
                    {
                        if (token != detailToken || detailItem != it) return;
                        FillHead(it);
                    });
                }
                if (!it.DetailsLoaded && !it.IsCollection)
                {
                    bool missed = false;
                    try
                    {
                        List<WsItem> full = it.Id.StartsWith("gb", StringComparison.Ordinal)
                            ? new List<WsItem>()                              // GameBanana 没有 Steam 详情可补
                            : Workshop.Fetch(new List<string>(new string[] { it.Id }));
                        if (full.Count > 0)
                        {
                            WsItem f2 = full[0];
                            if (f2.Desc.Length > 0) it.Desc = f2.Desc;
                            if (f2.Url.Length > 0) it.Url = f2.Url;
                            if (f2.Updated > 0) it.Updated = f2.Updated;
                            // 从「我的下载」点进来时本地只有 id/标题：这几项不抄，头部永远停在「物品 <id>」
                            if (f2.Subs > 0) it.Subs = f2.Subs;
                            if (f2.Size > 0) it.Size = f2.Size;
                            if (f2.Tags.Length > 0) it.Tags = f2.Tags;
                            if (f2.Preview.Length > 0) it.Preview = f2.Preview;
                            if (f2.Where.Length > 0) it.Where = f2.Where;
                            if (it.Title.Length == 0 && f2.Title.Length > 0) it.Title = f2.Title;
                            it.DetailsLoaded = true;
                        }
                        else missed = true;                        // 接口回了空：同样算没取到
                    }
                    catch { missed = true; }                       // 网络/接口失败：要说出来，别停在「正在读取介绍…」
                    Ui(delegate()
                    {
                        if (token != detailToken) return;         // 换条目了：计数已被新条目重置，别碰
                        DetailBusy(false);
                        descFail = missed;
                        FillHead(it);                     // 头部（订阅/更新/大小/标签）联网回来补一次
                        FillState(it);                    // 「会装到 …」同样来自接口，补全后一起刷
                        detailClean = WsText.Clean(it.Desc);      // 短介绍换成全文
                descRaw = it.Desc;                      // 图文内联要按原文的图位置切段
                        SetDescPics(it.Desc);
                        // 全文里带着新的 time_updated：缓存要按它重判一次，别拿旧译文糊上去。
                        // 但如果用户已经自己点过「看原文」，就别替他改回来。
                        detailZh = WsTranslate.ReadCache(it.Id, it.Updated);
                        if (!langTouched) showZh = detailZh != null && detailZh.Length > 0;
                        RenderDesc();
                        UpdateLangButton();
                        if (it.Url.Length > 0 && !it.IsCollection) btnGet.Enabled = true;
                    });
                }
                // 配套 / 合集列表：不管详情是不是已经加载过都要刷（以前塞在"补全文"分支里，二次打开永远不显示）
                Ui(delegate()
                {
                    if (token != detailToken) return;
                    depIsCollection = it.IsCollection;
                    depItems.Clear();
                    List<WsItem> src = it.IsCollection ? kids : reqs;
                    if (src != null)
                        foreach (WsItem one in src)
                            if (one != null && !string.IsNullOrEmpty(one.Id)) depItems.Add(one);
                    // 先定「这一栏显不显示」再重排：ApplyLayout 按 btnDeps.Visible 决定
                    // 「在浏览器打开」放哪。顺序反了它就停在旧位置，被配套按钮压住（用户 2026-11-23 反馈）。
                    btnDeps.Visible = depItems.Count > 0;
                    btnDeps.Text = it.IsCollection
                        ? Lang.F("下载合集（{0}）", depItems.Count)
                        : Lang.F("配套 MOD（{0}）", depItems.Count);
                    RebuildDepList();          // 里面会 ApplyLayout()
                });

                // 图集：主图之外还有截图和视频（2026-12-03）
                List<Workshop.WsShot> shotList = null;
                if (!it.IsCollection) { try { shotList = Workshop.Shots(it.Id); } catch { } }
                if (shotList != null && shotList.Count > 0)
                {
                    Ui(delegate()
                    {
                        if (token != detailToken) return;
                        shots.Clear();
                        if (it.Preview.Length > 0)
                        {
                            Workshop.WsShot mainShot = new Workshop.WsShot();
                            mainShot.Url = it.Preview;
                            shots.Add(mainShot);
                        }
                        foreach (Workshop.WsShot one in shotList) if (one != null) shots.Add(one);
                        BuildShotBar();
                    });
                }
                // 2026-12-08 用户报「有些动图在详情页不动」：这段兜底以前走普通 Load，GIF/动图 WebP 只会停在第一帧。
                // 改成和缩略条同一套帧袋，回来直接挂上播。
                WsAnim waMain = it.Preview.Length > 0 ? WsThumb.LoadAnimMain(it.Preview, it.Id, pw * 2, ph * 2) : null;
                Image img = (waMain != null && waMain.Frames.Count > 0) ? waMain.Frames[0] : null;
                Ui(delegate()
                {
                    if (token != detailToken)
                    {
                        if (it.Preview.Length > 0) DetailBusy(false);
                        if (waMain != null) waMain.Dispose();
                        return;
                    }
                    if (it.Preview.Length > 0) DetailBusy(false);    // 大图这格完成
                    if (img != null)
                    {
                        if (picHero.Image != null) { Image o3 = picHero.Image; picHero.Image = null; try { o3.Dispose(); } catch { } }
                        picHero.Image = img;
                        bool isAnim = waMain != null && waMain.IsAnim;
                        heroAnim = isAnim;
                        if (isAnim)
                        {
                            PlayAnim(picHero, waMain);
                            lblHeroHint.Visible = true;
                            lblHeroHint.Text = Lang.S("（这是动图，正在播；点图用浏览器看原图）");
                        }
                        else lblHeroHint.Visible = false;
                    }
                    else if (it.Preview.Length > 0) lblHeroHint.Text = Lang.S("（预览图加载失败，先在浏览器里看）");
                });
            });
            t.IsBackground = true;
            t.Priority = ThreadPriority.BelowNormal;
            t.Start();
        }

        /// <summary>详情页加载动效：在途任务计数，归零时跑马灯消失。切条目时计数清零重算。</summary>
        private void DetailBusy(bool on)
        {
            detailLoading = Math.Max(0, detailLoading + (on ? 1 : -1));
            barLoad.Visible = detailLoading > 0 && !sampleMode;
        }

        /// <summary>路径太长时只留末尾两段，够认出是哪个目录，又不至于把整行挤满。</summary>
        private static string ShortPath(string p)
        {
            try
            {
                string t = (p ?? "").TrimEnd('\\');
                string[] parts = t.Split('\\');
                if (parts.Length <= 2) return t;
                return "…\\" + parts[parts.Length - 2] + "\\" + parts[parts.Length - 1];
            }
            catch { return p; }
        }

        /// <summary>按当前「原文 / 译文」选择把正文填进框里。两处都要走 ToDisplay：TextBox 只认 CRLF。</summary>
        private void RenderDesc()
        {
            if (detailItem == null) { txtDesc.Text = ""; descFlow.Visible = false; txtDesc.Visible = true; return; }
            if (showZh && detailZh != null && detailZh.Length > 0)
                txtDesc.Text = WsText.ToDisplay(detailZh);
            else if (detailClean.Length > 0)
                txtDesc.Text = WsText.ToDisplay(detailClean);
            else if (descFail)
                // 接口没回：明说没取到，别让整页看着像空的（12-02 用户反馈）
                txtDesc.Text = WsText.ToDisplay("介绍没取到（网络不稳或接口超时）。点「在浏览器打开」能直接看，或回下载页稍后再点这条。");
            else if (!sampleMode && !detailItem.DetailsLoaded)
                // 全文还在路上：别写「没有写介绍」，那是在说这个 MOD 没内容，其实是还没读到
                txtDesc.Text = WsText.ToDisplay("正在读取介绍…");
            else
                txtDesc.Text = WsText.ToDisplay("（这个物品没有写介绍）");
            try { txtDesc.SelectionStart = 0; txtDesc.SelectionLength = 0; } catch { }

            // 有正文图、又在看原文：图文按原文顺序内联（译文里没有图的位置，退回纯文本）
            bool inline = !showZh && descPicUrls.Count > 0 && descRaw.Length > 0;
            if (inline)
            {
                descFlow.Visible = true;
                txtDesc.Visible = false;
                BuildDescFlow();
            }
            else
            {
                descFlow.Visible = false;
                txtDesc.Visible = true;
            }
        }

        /// <summary>
        /// 正文图文内联：按原文里 [img] / &lt;img src&gt; 出现的位置切段，文字一块、图一块，竖着堆。
        /// 图还没回来先占 90 高的空位，回来按真实比例撑开再重排（顺序永远跟原文一致）。
        /// </summary>
        /// <summary>大图没出来时的占位：底色块 + 居中首字母大字 + 底下一行小字说明，跟主界面右栏详情同一套。</summary>
        private void HeroGhost(Graphics g)
        {
            int w = picHero.ClientSize.Width, h = picHero.ClientSize.Height;
            if (w < Dpi.S(40) || h < Dpi.S(40)) return;
            string title = lblTitle.Text;
            string ch = "";
            for (int i = 0; i < title.Length; i++)
            {
                if (System.Char.IsLetterOrDigit(title[i])) { ch = title.Substring(i, 1); break; }   // 括号、问号之类不拿来当首字母
            }
            if (ch.Length == 0) return;
            float fh = Math.Max(20f, h / 4f);
            using (Font f = new Font(Theme.UIBold.FontFamily, fh, FontStyle.Bold, GraphicsUnit.Pixel))
            using (SolidBrush b = new SolidBrush(Theme.Ink3))
            {
                using (StringFormat sf = StringFormat.GenericTypographic.Clone() as StringFormat)
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString(ch, f, b, new RectangleF(0, 0, w, h - Dpi.S(28)), sf);
                }
            }
        }

        private void BuildDescFlow()
        {
            if (detailItem == null) return;
            descFlow.SuspendLayout();
            for (int i = flowBlocks.Count - 1; i >= 0; i--)
            {
                Control c0 = flowBlocks[i];
                PictureBox pb0 = c0 as PictureBox;
                if (pb0 != null) StopAnim(pb0);
                descFlow.Controls.Remove(c0);
                c0.Dispose();
            }
            flowBlocks.Clear();

            int w = Math.Max(S(160), flowW - SystemInformation.VerticalScrollBarWidth - S(4));
            string raw = descRaw;
            string id = detailItem.Id;
            Regex re = new Regex(@"\[img\]([^\]]*)\[/img\]|<img[^>]*?src\s*=\s*[""']([^""']+)[""'][^>]*>",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            int last = 0, imgNo = 0;
            foreach (Match m in re.Matches(raw))
            {
                AddFlowText(raw.Substring(last, m.Index - last), w);
                last = m.Index + m.Length;
                string u = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                u = (u ?? "").Trim();
                if (u.Length == 0) continue;
                if (u.StartsWith("//")) u = "https:" + u;
                AddFlowPic(u, id + "-dpi" + imgNo, w);
                imgNo++;
            }
            AddFlowText(raw.Substring(last), w);
            descFlow.ResumeLayout();
            ReflowFlow();
        }

        private void AddFlowText(string seg, int w)
        {
            if (seg == null) return;
            string txt = WsText.Clean(seg);
            if (txt == null) return;
            txt = txt.Replace("\r\n", "\n").Trim('\n', '\r', ' ');
            if (txt.Trim().Length == 0) return;
            Label lb = new Label();
            lb.AutoSize = false;
            lb.UseMnemonic = false;
            lb.BackColor = Theme.Surface;
            lb.ForeColor = Theme.Ink2;
            lb.Font = Theme.UI;
            lb.Text = txt;
            lb.Tag = "t";
            Size need = TextRenderer.MeasureText(txt, lb.Font, new Size(w, 10000),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
            lb.Height = Math.Max(S(18), need.Height + S(6));
            flowBlocks.Add(lb);
            descFlow.Controls.Add(lb);
        }

        private void AddFlowPic(string url, string key, int w)
        {
            PictureBox pb = new PictureBox();
            pb.SizeMode = PictureBoxSizeMode.Zoom;
            pb.BackColor = Theme.SurfaceAlt;
            pb.Cursor = Cursors.Hand;
            pb.Tag = "i";
            pb.Width = Math.Min(w, S(420));
            pb.Height = S(90);
            string open = url;
            pb.Click += delegate { try { System.Diagnostics.Process.Start(open); } catch { } };
            flowBlocks.Add(pb);
            descFlow.Controls.Add(pb);
            Thread th = new Thread(delegate()
            {
                WsAnim wa = null;
                try { wa = WsThumb.LoadAnim(url, key, S(420) * 2, S(420) * 2); }
                catch { wa = null; }
                if (wa == null || wa.Frames.Count == 0)
                {
                    if (wa != null) wa.Dispose();
                    Core.Log("WARN", "正文内联图没取到：" + url);
                    Ui(delegate()
                    {
                        if (pb.IsDisposed) return;
                        flowBlocks.Remove(pb);
                        descFlow.Controls.Remove(pb);
                        pb.Dispose();
                        ReflowFlow();
                    });
                    return;
                }
                Image first = wa.Frames[0];
                int fw = first.Width, fh = first.Height;
                Ui(delegate()
                {
                    if (pb.IsDisposed) { wa.Dispose(); return; }
                    pb.Image = first;
                    int nw = Math.Min(Math.Max(S(160), flowW - SystemInformation.VerticalScrollBarWidth - S(4)), S(420));
                    int nh = (int)Math.Round((double)nw * fh / Math.Max(1, fw));
                    if (nh > S(360)) { nh = S(360); nw = (int)Math.Round((double)nh * fw / Math.Max(1, fh)); }
                    pb.Width = nw;
                    pb.Height = nh;
                    if (wa.IsAnim) PlayAnim(pb, wa);
                    ReflowFlow();
                    ApplyLayout();        // 图回来把内容撑高了，整块阅读区要重算高度
                });
            });
            th.IsBackground = true;
            th.Priority = ThreadPriority.BelowNormal;
            th.Start();
        }

        /// <summary>把内联块从上到下摆好（只摆位置，不重建）。</summary>
        private void ReflowFlow()
        {
            int y = 0, gap = S(8);
            for (int i = 0; i < flowBlocks.Count; i++)
            {
                Control c = flowBlocks[i];
                if (c.IsDisposed) continue;
                int h = c.Height;
                int w = c is Label ? Math.Max(S(160), flowW - SystemInformation.VerticalScrollBarWidth - S(4)) : c.Width;
                c.SetBounds(0, y, w, h);
                if (c is Label) c.Height = h;      // 文本块高度按建块时的宽度算好的
                y += h + gap;
            }
            flowContentH = y;
            descFlow.AutoScrollMinSize = new Size(0, Math.Max(0, y));
        }

        /// <summary>心跳：给每一格扣时间，到点换下一帧（帧归 WsAnim 所有，界面只借用，不 Dispose）。</summary>
        /// <summary>探针：大图现在播到第几帧（没挂动画返回 -1）。</summary>
        private int HeroAnimIdx()
        {
            for (int i = 0; i < anims.Count; i++)
                if (anims[i].Pb == picHero) return anims[i].Idx;
            return -1;
        }

        private void StepAnims()
        {
            // 自绘滚动条要跟着文本框走：40ms 看一眼，只有详情页露着才算
            if (detail != null && detail.Visible)
            {
                barDesc.Invalidate();
                if (barRead.Visible) barRead.Invalidate();
                if (barDep.Visible) barDep.Invalidate();
            }
            if (anims.Count == 0) return;
            for (int i = anims.Count - 1; i >= 0; i--)
            {
                PicAnim pa = anims[i];
                if (pa.Pb == null || pa.Pb.IsDisposed)
                {
                    if (pa.A != null) pa.A.Dispose();
                    anims.RemoveAt(i);
                    continue;
                }
                pa.Left -= animTick.Interval;
                if (pa.Left > 0) continue;
                pa.Idx = (pa.Idx + 1) % pa.A.Frames.Count;
                pa.Left = pa.A.Delay(pa.Idx);
                try { pa.Pb.Image = pa.A.Frames[pa.Idx]; } catch { }
            }
        }

        /// <summary>让一个格子播动图：先摘掉它原来挂的，再挂新的。</summary>
        /// <summary>
        /// 详情页露出之前，把整棵控件树上挂着的旧图全部摘掉（大图、缩略条、正文内联图、配套/合集封面）。
        /// 2026-12-08 报错根因：detail.Visible=true 的那一刻，只要还有 PictureBox 挂着上一条的图、
        /// 而那张图已经被 Dispose，WinForms 在 WmShowWindow 里做动图检查就会抛「参数无效」，
        /// 异常把 ShowDetail 后面整段（重排/正文/评论）打断 —— 于是报错、内容停在上一条、滚轮也滚不动。
        /// </summary>
        private void DetachDetailImages(Control root)
        {
            if (root == null) return;
            for (int i = root.Controls.Count - 1; i >= 0; i--)
            {
                Control c = root.Controls[i];
                if (c == null) continue;
                PictureBox pb = c as PictureBox;
                if (pb != null)
                {
                    StopAnim(pb);
                    Image old = pb.Image;
                    if (old != null) { pb.Image = null; try { old.Dispose(); } catch { } }
                }
                if (c.Controls.Count > 0) DetachDetailImages(c);
            }
        }

        private void PlayAnim(PictureBox pb, WsAnim a)
        {
            if (pb == null || a == null || !a.IsAnim) return;
            StopAnim(pb);
            PicAnim pa = new PicAnim();
            pa.Pb = pb;
            pa.A = a;
            pa.Idx = 0;
            pa.Left = a.Delay(0);
            anims.Add(pa);
        }

        /// <summary>摘掉一个格子上的动画，帧袋一起收。</summary>
        private void StopAnim(PictureBox pb)
        {
            for (int i = anims.Count - 1; i >= 0; i--)
            {
                if (anims[i].Pb == pb || anims[i].Pb == null || anims[i].Pb.IsDisposed)
                {
                    if (anims[i].A != null) anims[i].A.Dispose();
                    anims.RemoveAt(i);
                }
            }
        }

        /// <summary>缩略带高度对应的缩略图高度（58 高带 → 54 图，48 高带 → 44 图）。</summary>
        private int picW0H(int picH) { return picH >= S(58) ? S(54) : S(44); }

        /// <summary>正文里 [img] 的地址换一批：不超过 8 格，多了也不挤（够看就行）。</summary>
        private void SetDescPics(string bb)
        {
            descPicUrls.Clear();
            try
            {
                List<string> got = WsText.Images(bb);
                for (int i = 0; i < got.Count && i < 8; i++)
                    if (!descPicDead.Contains(got[i])) descPicUrls.Add(got[i]);
            }
            catch { }
            RebuildDescPics();
        }

        /// <summary>重建缩略带：先清空旧图（旧 Image 必须 Dispose，不然连点十几个 MOD 就漏图），再逐格异步取图。</summary>
        private void RebuildDescPics()
        {
            descPics.SuspendLayout();
            for (int i = descPics.Controls.Count - 1; i >= 0; i--)
            {
                Control c = descPics.Controls[i];
                PictureBox pb0 = c as PictureBox;
                descPics.Controls.RemoveAt(i);
                if (pb0 != null) StopAnim(pb0);      // 动图的帧归 WsAnim，先摘再释放，别把还在播的帧释放掉
                if (pb0 != null && pb0.Image != null) { Image im0 = pb0.Image; pb0.Image = null; im0.Dispose(); }
                c.Dispose();
            }
            descPics.ResumeLayout();
            for (int i = 0; i < descPicUrls.Count; i++) AddDescPic(i);
            ApplyLayout();
        }

        private void AddDescPic(int i)
        {
            if (i < 0 || i >= descPicUrls.Count) return;
            string url = descPicUrls[i];
            string key = (detailItem == null ? "d" : detailItem.Id) + "-dp" + i;
            PictureBox pb = new PictureBox();
            pb.SizeMode = PictureBoxSizeMode.Zoom;
            pb.BackColor = Theme.RowOn;
            pb.Paint += delegate(object ps, PaintEventArgs pe2)
            {
                using (Pen p2 = new Pen(Theme.CardEdge))
                    pe2.Graphics.DrawRectangle(p2, 0, 0, pb.Width - 1, pb.Height - 1);
                // 图还没下回来 / 下不回来（比如图床被墙）：画个「图」字，点一下仍能用浏览器看
                if (pb.Image == null)
                    TextRenderer.DrawText(pe2.Graphics, Lang.S("图"), Theme.UISmall,
                        new Rectangle(0, 0, pb.Width, pb.Height), Theme.Ink3,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            };
            pb.Cursor = Cursors.Hand;
            pb.SetBounds(i * (S(96) + S(6)), 0, S(96), S(54));
            string open = url;
            pb.Click += delegate { try { System.Diagnostics.Process.Start(open); } catch { } };
            descPics.Controls.Add(pb);
            Thread th = new Thread(delegate()
            {
                Image img = null;
                WsAnim wa = null;
                try
                {
                    wa = WsThumb.LoadAnim(url, key, S(96) * 2, S(54) * 2);
                    img = wa.Frames.Count > 0 ? wa.Frames[0] : null;
                }
                catch { img = null; wa = null; }
                if (img == null)
                {
                    Core.Log("WARN", "正文图片没取到（换台能上的网/挂代理再看）：" + url);
                    try
                    {
                        Ui(delegate()
                        {
                            if (pb.IsDisposed) return;
                            if (!descPicDead.Contains(url)) descPicDead.Add(url);
                            descPicUrls.Remove(url);
                            RebuildDescPics();          // 图都取不到就别占着正文的地方
                        });
                    }
                    catch { }
                    return;
                }
                if (img == null) return;
                try
                {
                    Ui(delegate()
                    {
                        if (pb.IsDisposed) { if (wa != null) wa.Dispose(); else img.Dispose(); return; }
                        pb.Image = img;
                        if (wa != null && wa.IsAnim) PlayAnim(pb, wa);   // 动图 WebP：自己换帧
                    });
                }
                catch { }
            });
            th.IsBackground = true;
            th.Start();
        }

        /// <summary>
        /// 一个按钮管三件事：切原文/译文、触发翻译、告诉用户这个不用翻。
        /// 没有译文时不再直接灰掉 —— 那正是要翻译的时候。
        /// </summary>
        private void UpdateLangButton()
        {
            if (translating) { btnLang.Text = Lang.S("翻译中…"); btnLang.Enabled = false; return; }
            bool has = detailZh != null && detailZh.Length > 0;
            if (has) { btnLang.Text = Lang.S(showZh ? "看原文" : "看译文"); btnLang.Enabled = true; return; }
            bool worth = WsTranslate.NeedsTranslate(detailClean);
            btnLang.Text = Lang.S(worth ? WsTranslate.TranslateLabel : "无需翻译");
            btnLang.Enabled = worth;
        }

        /// <summary>
        /// 点按钮才翻译。已有译文就纯切换，一个请求都不发；正文本来就是目标语言则什么都不做。
        /// </summary>
        private void OnLangClick()
        {
            WsItem it = detailItem;
            if (it == null || translating) return;

            if (detailZh != null && detailZh.Length > 0)
            {
                langTouched = true;
                showZh = !showZh;
                RenderDesc();
                UpdateLangButton();
                return;
            }
            if (!WsTranslate.NeedsTranslate(detailClean)) { UpdateLangButton(); return; }
            if (!it.DetailsLoaded && !it.IsCollection)
            {
                lblState.Text = Lang.S("等介绍读完再翻，稍等一下…");
                return;
            }
            StartTranslate(it);
        }

        /// <summary>真正去翻：后台线程跑，结果落缓存（Translate 内部写），失败保留原文。</summary>
        private void StartTranslate(WsItem it)
        {
            int token = detailToken;
            string id = it.Id;
            long updated = it.Updated;
            string clean = detailClean;

            translating = true;
            UpdateLangButton();
            barLoad.Style = ProgressBarStyle.Marquee;
            barLoad.Visible = true;
            lblState.Text = Lang.S(clean.Length > 2600 ? "正在翻译…长介绍要翻一会儿，可先看原文" : "正在翻译…");

            Thread t = new Thread(delegate()
            {
                string err = null;
                string zh = null;
                try { zh = WsTranslate.Translate(id, updated, clean, out err); }
                catch (Exception ex) { err = ex.Message; }

                Ui(delegate()
                {
                    if (token != detailToken) return;          // 期间换了条目：结果丢掉
                    translating = false;
                    if (WorkshopDownloads.RunningCount == 0) barLoad.Visible = false;   // 有下载在跑就让人家接着走，别抢进度条
                    bool ok = zh != null && zh.Length > 0 && zh != clean;
                    if (ok)
                    {
                        detailZh = zh;
                        showZh = true;
                        RenderDesc();
                        lblState.Text = WsTranslate.LastProvider.Length > 0
                            ? Lang.F("翻译完成（{0}）", WsTranslate.LastProvider)
                            : Lang.S("翻译完成");
                    }
                    else
                    {
                        showZh = false;
                        RenderDesc();
                        lblState.Text = err != null ? err : Lang.S("翻译没成功，下面仍是原文");
                    }
                    UpdateLangButton();
                });
            });
            t.IsBackground = true;
            t.Priority = ThreadPriority.BelowNormal;
            t.Start();
        }

        // ---------------------------------------------------------- 图集

        /// <summary>换条目时清空图集（不重排，调用方会调 ApplyLayout）。</summary>
        private void ResetShots()
        {
            // 缩略条的小图也可能在播动图：控件要脱离父容器了，先把帧袋收掉，
            // 否则心跳会给一个已经看不见的 PictureBox 继续贴帧（2026-12-08）
            for (int i = 0; i < shotBar.Controls.Count; i++)
            {
                PictureBox sp = shotBar.Controls[i] as PictureBox;
                if (sp != null) StopAnim(sp);
            }
            shots.Clear();
            shotAt = 0;
            shotBar.Controls.Clear();
            lblShotIdx.Text = "";
            lblShotTag.Text = "";
            lblShotTag.Visible = false;
        }

        /// <summary>
        /// 按 shots 建缩略条并显示第一格。第 0 格是本 MOD 主图，后面是截图和视频。
        /// 缩略图后台逐张填，不挡大图。
        /// </summary>
        private void BuildShotBar()
        {
            shotBar.Controls.Clear();
            shotAt = 0;
            shotFirst = 0;
            thumbFilledFrom = -1; thumbFilledCount = 0;
            for (int i = 0; i < shots.Count; i++)
            {
                PictureBox pb = new PictureBox();
                pb.SizeMode = PictureBoxSizeMode.Zoom;
                pb.Width = S(68);
                pb.Height = S(38);
                pb.Margin = new Padding(0, 0, S(6), 0);
                pb.BackColor = Theme.SurfaceAlt;
                pb.Cursor = Cursors.Hand;
                int idx = i;
                pb.Tag = i;
                pb.Click += delegate { SetShot(idx); };
                // 2026-12-08：第 7 张以后的格子要能点 —— 选中格描一圈主色；
                // 图还没下来时画个序号，免得一片空灰看不出这是第几张
                pb.Paint += delegate(object so, PaintEventArgs pe)
                {
                    PictureBox box = so as PictureBox;
                    if (box == null || box.Tag == null) return;
                    int at = (int)box.Tag;
                    if (box.Image == null)
                        TextRenderer.DrawText(pe.Graphics, (at + 1).ToString(), Theme.UISmall,
                            new Rectangle(0, 0, box.Width, box.Height), Theme.Ink3,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    if (at == shotAt)
                        using (Pen pn = new Pen(Theme.Accent, 2))
                            pe.Graphics.DrawRectangle(pn, 1, 1, box.Width - 3, box.Height - 3);
                };
                shotBar.Controls.Add(pb);
            }
            UpdateShotNav();
            ApplyLayout();
            if (picHero.Image == null) SetShot(0);
            EnsureThumbFill(shotFirst, Math.Max(1, shotBar.Width / S(74)));
        }

        /// <summary>给开窗里的这几格补图（后台下载 + 缓存；同一段不重复下）。</summary>
        private void EnsureThumbFill(int from, int count)
        {
            WsItem it = detailItem;
            if (it == null || shots.Count == 0 || count <= 0) return;
            if (thumbFilledFrom == from && thumbFilledCount >= count) return;
            thumbFilledFrom = from;
            thumbFilledCount = count;
            int token = detailToken;
            int end = Math.Min(shots.Count, from + count);
            List<Workshop.WsShot> snap = new List<Workshop.WsShot>(shots);
            Thread t = new Thread(delegate()
            {
                for (int i = from; i < end; i++)
                {
                    if (IsDisposed || token != detailToken) return;
                    Workshop.WsShot s = snap[i];
                    if (s == null) continue;
                    string url = s.IsMovie ? ("https://img.youtube.com/vi/" + s.MovieId + "/default.jpg") : s.Url;
                    bool anim;
                    Image img = WsThumb.LoadShot(url, it.Id + "-t" + i, S(68), S(38), false, out anim);
                    if (img == null) continue;
                    Image got = img;
                    int at = i;
                    Ui(delegate()
                    {
                        if (token != detailToken || at >= shotBar.Controls.Count) { got.Dispose(); return; }
                        PictureBox pb = shotBar.Controls[at] as PictureBox;
                        if (pb == null) { got.Dispose(); return; }
                        if (pb.Image != null) pb.Image.Dispose();
                        pb.Image = got;
                    });
                }
            });
            t.IsBackground = true;
            t.Priority = ThreadPriority.BelowNormal;
            t.Start();
        }

        /// <summary>
        /// 缩略条开窗：选中格尽量居中，头尾放不下就贴边（cap 传 0 表示按当前宽度自己算）。
        /// 每格 68 宽 + 6 间隙（S(74)），窗口格数 = 条宽 / 74。
        /// </summary>
        private void ScrollShotWindow(int cap)
        {
            if (shotBar == null || shots.Count == 0 || !shotBar.Visible) return;
            if (cap <= 0) cap = Math.Max(1, shotBar.Width / S(74));
            int maxFirst = Math.Max(0, shots.Count - cap);
            int want = shotAt - (cap - 1) / 2;        // 居中：选中格左边留 (cap-1)/2 格
            if (want < 0) want = 0;                   // 前三张：贴左，不硬居中
            if (want > maxFirst) want = maxFirst;     // 末三张：贴右，不留空位
            shotFirst = want;
            for (int k = 0; k < shotBar.Controls.Count; k++)
                shotBar.Controls[k].Visible = (k >= shotFirst && k < shotFirst + cap);
            EnsureThumbFill(shotFirst, cap);
        }

        /// <summary>自检：切到第 i 张，回报开了哪一段窗（验「6 张以后点得到」）。</summary>
        internal string ShotWindowForTest(int i)
        {
            SetShot(i);
            int cap = Math.Max(1, shotBar.Width / S(74));
            return "共=" + shots.Count + " 选=" + shotAt + " 窗起=" + shotFirst + " 窗格=" + cap;
        }

        /// <summary>切到第 i 格（越界绕回去）。第 0 格是主图，其它格按需下载。</summary>
        private void SetShot(int i)
        {
            if (shots.Count == 0) return;
            if (i < 0) i = shots.Count - 1;
            if (i >= shots.Count) i = 0;
            shotAt = i;
            UpdateShotNav();
            ScrollShotWindow(0);          // 切格的同时把窗口挪到「选中格居中」，否则滚过第 6 张就点不到后面的
            LoadShotImage(i);
        }

        private void UpdateShotNav()
        {
            lblShotIdx.Text = shots.Count > 0 ? (shotAt + 1) + " / " + shots.Count : "";
            Workshop.WsShot s = (shotAt >= 0 && shotAt < shots.Count) ? shots[shotAt] : null;
            if (s != null && s.IsMovie) { lblShotTag.Text = Lang.S("视频"); lblShotTag.Visible = true; }
            else if (s != null && s.IsAnim) { lblShotTag.Text = Lang.S("动图"); lblShotTag.Visible = true; }
            else { lblShotTag.Text = ""; lblShotTag.Visible = false; }
            for (int k = 0; k < shotBar.Controls.Count; k++)
            {
                PictureBox pb = shotBar.Controls[k] as PictureBox;
                if (pb != null) { pb.BackColor = (k == shotAt) ? Theme.CardEdge : Theme.SurfaceAlt; pb.Invalidate(); }
            }
        }

        /// <summary>把第 i 格铺到大图上。后台取图，回来先认 token，别把旧条目的图贴错。</summary>
        private void LoadShotImage(int i)
        {
            WsItem it = detailItem;
            if (it == null || shots.Count == 0 || i < 0 || i >= shots.Count) return;
            int token = detailToken;
            int pw = picHero.Width, ph = picHero.Height;
            Workshop.WsShot s = shots[i];
            bool isMain = (i == 0) && !s.IsMovie && s.Url == it.Preview;
            if (isMain && it.Preview.Length == 0)
            {
                lblHeroHint.Visible = true;
                lblHeroHint.Text = Lang.S("（这个物品没有预览图）");
                if (picHero.Image != null) { Image o0 = picHero.Image; picHero.Image = null; o0.Dispose(); }
                return;
            }
            lblHeroHint.Visible = true;
            if (s.IsMovie) lblHeroHint.Text = Lang.S("（视频在 YouTube 上，点图用浏览器看）");
            else if (isMain) lblHeroHint.Text = Lang.S("（正在加载预览图…）");
            else lblHeroHint.Text = Lang.F("（正在加载第 {0} 张…）", i + 1);

            string url = s.IsMovie ? ("https://img.youtube.com/vi/" + s.MovieId + "/maxresdefault.jpg") : s.Url;
            string key = s.IsMovie ? (it.Id + "-m" + s.MovieId) : (isMain ? "" : (it.Id + "-s" + i));
            int at = i;
            Thread t = new Thread(delegate()
            {
                Image img;
                bool anim = false;
                WsAnim wa = null;
                if (isMain)
                {
                    // 主图也走帧袋：工坊主图本身是 GIF/动图时，以前只画第一帧（2026-12-08 用户报「根本不播」）
                    wa = WsThumb.LoadAnimMain(it.Preview, it.Id, pw * 2, ph * 2);
                    img = wa.Frames.Count > 0 ? wa.Frames[0] : null;
                    anim = wa.IsAnim;
                }
                else
                {
                    wa = WsThumb.LoadAnim(url, key, pw * 2, ph * 2);
                    img = wa.Frames.Count > 0 ? wa.Frames[0] : null;
                    anim = wa.IsAnim;
                }
                if (img == null)
                {
                    Ui(delegate()
                    {
                        if (token != detailToken || at != shotAt) return;
                        lblHeroHint.Visible = true;
                        lblHeroHint.Text = Lang.S("（这张没加载出来，点图用浏览器看原图）");
                    });
                    return;
                }
                Image got = img;
                bool a2 = anim || (isMain && WsThumb.IsAnimCached(it.Id));   // 主图本身是 GIF 也要标「动图」
                Ui(delegate()
                {
                    if (token != detailToken || at != shotAt) { if (wa != null) wa.Dispose(); else got.Dispose(); return; }
                    // 正在播的动图（帧袋归 PlayAnim 管）不要在这里 Dispose，换下一张时由 StopAnim 统一收
                    if (picHero.Image != null && !heroAnim) picHero.Image.Dispose();
                    picHero.Image = got;
                    heroAnim = a2;
                    if (wa != null && wa.IsAnim) PlayAnim(picHero, wa);   // 动图 WebP：大图上直接播
                    // 主图是动图时只挂角标、不盖说明文字（那段字会糊在图上）；其它格才提示
                    lblHeroHint.Visible = a2 && !isMain;
                    if (a2) lblHeroHint.Text = Lang.S("（这是动图，正在播；点图用浏览器看原图）");
                    Workshop.WsShot cur = (shotAt >= 0 && shotAt < shots.Count) ? shots[shotAt] : null;
                    if (cur != null && a2) { cur.IsAnim = true; UpdateShotNav(); }
                });
            });
            t.IsBackground = true;
            t.Priority = ThreadPriority.BelowNormal;
            t.Start();
        }

        /// <summary>点大图：在浏览器里看原图 / 看视频（单 exe 不带动图和视频解码器）。</summary>
        private void OpenShotInBrowser()
        {
            try
            {
                if (shots.Count == 0 || shotAt < 0 || shotAt >= shots.Count) { OpenInBrowser(); return; }
                Workshop.WsShot s = shots[shotAt];
                if (shotAt == 0 && !s.IsMovie) { OpenInBrowser(); return; }
                System.Diagnostics.Process.Start(s.WebUrl);
            }
            catch { }
        }

        /// <summary>配套行内部排版：行宽变了就重排，不重建控件（窗口拉伸时要跟着走）。</summary>
        private void LayoutDepRow(DepRow row, int rowW)
        {
            if (row == null) return;
            bool big = depIsCollection;             // 合集子项：整宽列表，行更高、封面更大（原来 71 条挤在一条缝里）
            row.Width = rowW;
            row.Height = big ? S(64) : S(56);
            row.Margin = new Padding(0, 0, 0, S(4));
            int picW = big ? S(96) : S(84);
            row.Pic.SetBounds(S(2), S(4), picW, row.Height - S(8));
            int actW = rowW < S(300) ? S(66) : S(88);            // 窄栏里「已下载」三个字也得站得住
            int ttlX = picW + S(12);
            row.Ttl.SetBounds(ttlX, S(6), Math.Max(S(80), rowW - ttlX - actW - S(14)), S(18));
            row.Meta.SetBounds(ttlX, S(26), Math.Max(S(80), rowW - ttlX - actW - S(14)), S(18));
            row.Act.SetBounds(Math.Max(ttlX + S(8), rowW - actW - S(6)), S(13), actW, S(26));
        }

        /// <summary>阅读区排版（2026-12-08）：正文按「全文高度」铺开（不再裁），评论接在下面。
        /// 这一整块只走外面一条滚动条（readScroll + barRead），返回内容总高。</summary>
        private int LayoutReading(int cw, bool withComments)
        {
            int padL = S(12), padT = S(10), padB = S(10), padR = S(4);
            int inner = Math.Max(S(120), cw - padL - padR);
            int bodyH;
            if (descFlow.Visible)
            {
                if (flowW != inner) { flowW = inner; BuildDescFlow(); }
                bodyH = Math.Max(S(60), flowContentH + padT + padB);
                descFlow.SetBounds(padL, padT, inner, Math.Max(S(20), flowContentH));
                txtDesc.Visible = false;
                barFlow.Visible = false;
                barDesc.Visible = false;
                descPics.Visible = false;
            }
            else
            {
                txtDesc.Visible = true;
                int txtH = DescFullHeight(inner);
                int picH = 0;
                if (descPicUrls.Count > 0 && txtH >= S(120)) picH = txtH >= S(150) ? S(58) : S(48);
                bodyH = txtH + padT + padB + (picH > 0 ? picH + S(6) : 0);
                txtDesc.SetBounds(padL, padT, cw - padL, txtH);
                barDesc.Visible = false;
                barFlow.Visible = false;
                descPics.Visible = picH > 0;
                if (picH > 0)
                {
                    descPics.SetBounds(padL, bodyH - padB - picH, inner, picH);
                    int pw0 = picH >= S(58) ? S(96) : S(78), ph0 = picW0H(picH), gap0 = S(6);
                    for (int k = 0; k < descPics.Controls.Count; k++)
                        descPics.Controls[k].SetBounds(k * (pw0 + gap0), 0, pw0, ph0);
                }
            }
            descBox.SetBounds(0, 0, cw, bodyH);
            int y = bodyH + S(10);
            bool hasCmt = withComments && cmts.Count > 0;
            lblCmtHead.Visible = hasCmt;
            cmtBox.Visible = hasCmt;
            btnCmtMore.Visible = hasCmt && cmts.Count < cmtTotal;
            barCmt.Visible = false;
            if (hasCmt)
            {
                lblCmtHead.SetBounds(S(2), y, Math.Max(S(120), cw - S(112)), S(18));
                btnCmtMore.SetBounds(Math.Max(0, cw - S(104)), y - S(2), S(104), S(22));
                int cmtH = CmtNeededHeight(cw - padL);
                cmtBox.SetBounds(0, y + S(24), cw, cmtH);
                txtCmt.SetBounds(S(12), S(10), cw - S(12), Math.Max(S(40), cmtH - S(20)));
                return y + S(24) + cmtH + S(10);
            }
            return bodyH + S(6);
        }

        /// <summary>正文全文高度：按当前宽度折行量出来（超长文按前 9000 字估），同一文本+宽度只量一次。</summary>
        private int DescFullHeight(int width)
        {
            int w = Math.Max(S(160), width);
            string src = txtDesc.Text;
            if (src == null) src = "";
            if (descMeasureW == w && string.Equals(descMeasureSrc, src, StringComparison.Ordinal)) return descMeasureH;
            int h;
            try
            {
                if (src.Length <= 9000)
                    h = TextRenderer.MeasureText(src, txtDesc.Font, new Size(w, 100000), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height;
                else
                {
                    string head = src.Substring(0, 9000);
                    int hh = TextRenderer.MeasureText(head, txtDesc.Font, new Size(w, 100000), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height;
                    h = (int)((long)hh * src.Length / 9000);
                }
            }
            catch { h = S(20) * 10; }
            descFullH = Math.Max(S(40), h + S(2));
            descMeasureW = w; descMeasureSrc = src; descMeasureH = descFullH;
            return descFullH;
        }

        /// <summary>只给「眼前这几行」抓封面：合集有 71 条，一次性全抓会把网络和界面一起拖住。</summary>
        private void FillVisibleDepThumbs()
        {
            if (depList == null || depList.Controls.Count == 0) return;
            Rectangle vis = depList.ClientRectangle;
            int started = 0;
            for (int i = 0; i < depList.Controls.Count && started < 8; i++)
            {
                DepRow r = depList.Controls[i] as DepRow;
                if (r == null || r.ThumbAsked || r.IsDisposed) continue;
                if (r.Top >= vis.Bottom || r.Bottom <= vis.Top) continue;
                r.ThumbAsked = true;
                LoadDepThumb(r);
                started++;
            }
        }

        /// <summary>配套/合集行的封面：缓存里没有就后台抓一张；行已经不存在了就不回填。</summary>
        private void LoadDepThumb(DepRow row)
        {
            if (row == null || row.Item == null || row.Item.Preview.Length == 0) { if (row != null) row.ThumbAsked = true; return; }
            DepRow cap = row;
            string url = row.Item.Preview;
            string id = row.Item.Id;
            Thread th = new Thread(delegate()
            {
                Image img = null;
                try { img = WsThumb.Load(url, id, S(96) * 2, S(64) * 2); } catch { }
                if (img == null) return;
                Ui(delegate()
                {
                    if (cap.IsDisposed || cap.Pic.IsDisposed) { img.Dispose(); return; }
                    cap.Pic.Image = img;
                });
            });
            th.IsBackground = true;
            th.Priority = ThreadPriority.BelowNormal;
            th.Start();
        }

        // ---------------------------------------------------------- 下载单个

        /// <summary>框高按整行对齐：不然底部永远露半行字，看着像被裁了。</summary>
        private static int SnapLines(Control tb, int h, int padding)
        {
            try
            {
                int lh = Math.Max(S(12), TextRenderer.MeasureText("国A", tb.Font).Height);
                int text = h - padding;
                if (text > lh) text -= text % lh;
                return text + padding;
            }
            catch { return h; }
        }
        /// <summary>评论这块得占多高：按真实文字折行量出来，别拍一个固定比例。</summary>
        private int CmtNeededHeight(int width)
        {
            if (cmts.Count == 0 || txtCmt.Text.Length == 0) return 0;
            int w = Math.Max(S(160), width);
            int h;
            try { h = TextRenderer.MeasureText(txtCmt.Text, txtCmt.Font, new Size(w, 100000), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height; }
            catch { h = cmts.Count * S(64); }
            return h + S(20);      // 面板上下内边距
        }
        /// <summary>评论渲染：每条分三段颜色 —— 作者名白粗、时间小灰、正文缩进两格灰白，条与条之间空一行。
        /// 原来全塞一个字号一种颜色，读者分不清哪句是名字、哪句是他说的（2026-12-08 用户反馈）。</summary>
        private void RenderComments()
        {
            txtCmt.Clear();
            for (int i = 0; i < cmts.Count; i++)
            {
                Workshop.WsComment c = cmts[i];
                string who = c.Author.Length > 0 ? c.Author : Lang.S("（匿名）");
                txtCmt.SelectionStart = txtCmt.TextLength;
                txtCmt.SelectionLength = 0;
                txtCmt.SelectionFont = Theme.UIBold;
                txtCmt.SelectionColor = Theme.Ink;
                txtCmt.AppendText(who);
                if (c.Time > 0)
                {
                    txtCmt.SelectionStart = txtCmt.TextLength;
                    txtCmt.SelectionLength = 0;
                    txtCmt.SelectionFont = Theme.UISmall;
                    txtCmt.SelectionColor = Theme.Ink3;
                    txtCmt.AppendText("　·　" + CmtTime(c.Time));
                }
                txtCmt.SelectionStart = txtCmt.TextLength;
                txtCmt.SelectionLength = 0;
                txtCmt.SelectionFont = Theme.UI;
                txtCmt.SelectionColor = Theme.Ink2;
                string body = c.Text.Length > 0 ? c.Text.Replace("\r\n", "\n").Replace("\n", "\n　　") : Lang.S("（这条没有文字）");
                txtCmt.AppendText("\n　　" + body + "\n\n");
            }
            try { txtCmt.SelectionStart = 0; txtCmt.SelectionLength = 0; } catch { }
            if (cmtTotal > cmts.Count && cmts.Count > 0)
                lblCmtHead.Text = Lang.F("玩家评论（{0}），已显示 {1} 条", cmtTotal, cmts.Count);
            else
                lblCmtHead.Text = Lang.F("玩家评论（{0}）", cmts.Count);
            ApplyLayout();
        }

        /// <summary>自检用：塞三条假评论（含一条匿名、一条多行），看「作者 / 时间 / 正文」三层分不分得开。不联网。</summary>
        internal void FakeCommentsForTest()
        {
            cmts.Clear();
            Workshop.WsComment a = new Workshop.WsComment();
            a.Author = "NoobPlayer";
            a.Time = 1712345678;
            a.Text = "这条 vpk 放到 addons 就能用，记得在附加工具栏里勾上。";
            Workshop.WsComment b = new Workshop.WsComment();
            b.Author = "AK_addict";
            b.Time = 1712349999;
            b.Text = "弹道手感跟原版很接近，但换弹音效有点闷。\n第二行测试折行和两格缩进对不对齐。";
            Workshop.WsComment c = new Workshop.WsComment();
            c.Author = "";
            c.Time = 1712355555;
            c.Text = "（匿名评论：没有名字时显示成什么样）";
            cmts.Add(a);
            cmts.Add(b);
            cmts.Add(c);
            cmtTotal = cmts.Count;
            RenderComments();
        }

        /// <summary>自检收尾：把假评论撤掉，免得后面的截图（空态等）被它影响。</summary>
        internal void ClearCommentsForTest()
        {
            cmts.Clear();
            cmtTotal = 0;
            RenderComments();
        }

        /// <summary>Steam 给的 data-timestamp 是 unix 秒，按本机时区显示。</summary>
        private static string CmtTime(long t)
        {
            try
            {
                DateTime u = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(t).ToLocalTime();
                return u.ToString("yyyy-MM-dd HH:mm");
            }
            catch { return ""; }
        }

        /// <summary>看更多：下一页走 &ctp=N，后台抓，回来按 token 判断是不是还是同一件东西。</summary>
        private void LoadMoreComments()
        {
            if (cmtBusy || detailItem == null) return;
            WsItem it = detailItem;
            int token = detailToken;
            int next = cmtPage + 1;
            cmtBusy = true;
            btnCmtMore.Text = Lang.S("加载中…");
            btnCmtMore.Enabled = false;
            Thread th = new Thread(delegate()
            {
                List<Workshop.WsComment> more = null;
                int total = 0;
                try { more = Workshop.Comments(it.Id, next, out total); } catch { }
                Ui(delegate()
                {
                    cmtBusy = false;
                    btnCmtMore.Text = Lang.S("看更多评论");
                    btnCmtMore.Enabled = true;
                    if (token != detailToken) return;
                    if (more != null && more.Count > 0)
                    {
                        cmtPage = next;
                        cmts.AddRange(more);
                        if (total > 0) cmtTotal = total;
                        RenderComments();
                    }
                    else
                    {
                        // 没有更多了（或这一页没抓到）：把按钮收起来，别让人一直点
                        cmtTotal = cmts.Count;
                        RenderComments();
                    }
                });
            });
            th.IsBackground = true;
            th.Start();
        }

        /// <summary>右栏的所属合集：一行一个，点了进那个合集（和配套行一样，不弹浏览器）。</summary>
        private void ApplyColls()
        {
            collList.Controls.Clear();
            for (int i = 0; i < colls.Count; i++)
            {
                Workshop.WsColl c = colls[i];
                string t = c.Title.Length > 0 ? c.Title : c.Id;
                if (t.Length > 40) t = t.Substring(0, 39) + "…";
                Label one = new Label();
                // 2026-12-08 用户「合集提示不够显眼」：从一行灰字改成带底色的小胶囊（26 高、内缩、前置 ▣ + 右箭头）
                one.Text = "▣ " + (colls.Count == 1 ? Lang.S("属于合集：") : "") + t + "  ›";
                one.AutoSize = false;
                one.TextAlign = ContentAlignment.MiddleLeft;
                one.BackColor = Theme.Chip;
                one.ForeColor = Theme.Ink;
                one.Font = Theme.UISmall;
                one.Padding = new Padding(S(2), 0, S(6), 0);
                one.Cursor = Cursors.Hand;
                one.MouseEnter += delegate(object s3, EventArgs e3) { one.BackColor = Theme.ChipHover; };
                one.MouseLeave += delegate(object s3, EventArgs e3) { one.BackColor = Theme.Chip; };
                Workshop.WsColl cap = c;
                one.Click += delegate
                {
                    WsItem ci = new WsItem();
                    ci.Id = cap.Id;
                    ci.Title = cap.Title;
                    ci.IsCollection = true;
                    OpenDetailFrom(ci);
                };
                collList.Controls.Add(one);
            }
            lblCollHead.Text = colls.Count > 1 ? Lang.F("所属合集（{0}）", colls.Count) : "";
            lblCollHead.Visible = colls.Count > 1;
            collList.Visible = colls.Count > 0;
            ApplyLayout();
        }

        private void RebuildDepList()
        {
            depList.Controls.Clear();
            depList.AutoScrollPosition = new Point(0, 0);
            depRowOf.Clear();
            int max = depItems.Count;          // 12-03：全部列出，不设 4 条上限（超出由 depList 滚动）
            int rowW = Math.Max(S(240), depList.ClientSize.Width - S(22));
            for (int i = 0; i < max; i++)
            {
                WsItem rq = depItems[i];
                DepRow row = new DepRow();
                row.Item = rq;
                row.Ttl.Text = rq.Title.Length > 0 ? rq.Title : rq.Id;
                row.Meta.Text = DepRowText(rq);
                LayoutDepRow(row, rowW);
                row.Act.Text = Workshop.IsInstalledLocally(rq.Id, rq.Title) ? Lang.S("已下载") : Lang.S("下载");
                row.Act.Enabled = !Workshop.IsInstalledLocally(rq.Id, rq.Title);
                Image thumb = null;
                try
                {
                    byte[] raw = WsThumb.RawOf(rq.Id);
                    if (raw != null && raw.Length > 64)
                    {
                        using (MemoryStream ms = new MemoryStream(raw)) using (Image im = Image.FromStream(ms)) thumb = WsThumb.Flatten(im, im.Width, im.Height);   // 动图也必须单帧
                    }
                }
                catch { }
                if (thumb != null) row.Pic.Image = thumb;
                else LoadDepThumb(row);          // 没缓存就先挂个空封面，滚到眼前再抓（见 FillVisibleDepThumbs）
                row.Ttl.Click += delegate { if (row.Item != null) OpenDetailFrom(row.Item); };
                row.Pic.Click += delegate { if (row.Item != null) OpenDetailFrom(row.Item); };
                row.Act.Click += delegate
                {
                    if (row.Item == null) return;
                    OpenDetailFrom(row.Item);      // 先切到它自己的详情，再从那里下（状态/进度都跟得上）
                    try { DownloadOne(); } catch { }
                };
                depRowOf[rq.Id] = row;
                depList.Controls.Add(row);
            }

            lblDepHead.Text = depItems.Count == 0 ? "" : (depIsCollection
                ? Lang.F("合集里的 {0} 个 MOD", depItems.Count)
                : Lang.F("配套 MOD（{0}）", depItems.Count));
            depList.Visible = depItems.Count > 0;
            ApplyLayout();                    // 数据回来后才置 Visible，这里必须重排一次，否则高度还是 0（看不见）
            Ui(delegate { FillVisibleDepThumbs(); });
        }

        /// <summary>
        /// 配套清单的一行：标题 + 当前下载状态（下载中 42% / 已暂停 / 已下载 / 失败）。
        /// 以前只有打开时标一次「已装」，批量下载时完全看不出进度（用户 2026-11-23 反馈）。
        /// </summary>
        private string DepRowText(WsItem rq)
        {
            string title = string.IsNullOrEmpty(rq.Title) ? rq.Id : rq.Title;
            string status = DepStatus(rq.Id);
            if (status.Length == 0 && Workshop.IsInstalledLocally(rq.Id, rq.Title)) status = Lang.S("已装");
            int keep = status.Length > 0 ? 38 : 44;
            if (title.Length > keep) title = title.Substring(0, keep - 1) + "…";
            return "• " + title + (status.Length > 0 ? "　·　" + status : "");
        }

        /// <summary>这条配套现在什么状态（取最近一条下载记录）。</summary>
        private static string DepStatus(string id)
        {
            foreach (WsDownload d in WorkshopDownloads.All())
            {
                if (!string.Equals(d.Id, id, StringComparison.Ordinal)) continue;
                if (d.Running)
                {
                    if (d.Size > 0) return "下载中 " + (int)Math.Min(100, d.Got * 100 / d.Size) + "%";
                    return "下载中…";
                }
                if (d.Paused) return "已暂停";
                if (d.Status == "ok") return d.ExistsOnDisk ? "已下载" : "文件已删除";
                if (d.Status == "fail") return "失败";
                if (d.Status == "cancel") return "已取消";
                return "";
            }
            return "";
        }

        /// <summary>只改文字、不重建控件：下载过程中每几百毫秒刷一次，重建会闪。</summary>
        private void RefreshDepRows()
        {
            if (depRowOf.Count == 0) return;
            foreach (WsItem rq in depItems)
            {
                if (rq == null) continue;
                DepRow b;
                if (!depRowOf.TryGetValue(rq.Id, out b) || b == null) continue;
                try
                {
                    b.Meta.Text = DepRowText(rq);
                    bool inst = Workshop.IsInstalledLocally(rq.Id, rq.Title);
                    b.Act.Text = inst ? Lang.S("已下载") : (Lang.S("下载"));
                    b.Act.Enabled = !inst;
                }
                catch { }
            }
        }

        /// <summary>
        /// 下载"配套 MOD"：工坊页面 Required items 里声明的那些。alreadyConfirmed=true 时不再问。
        /// 然后逐个走普通下载流程，完事刷新主界面。
        /// </summary>
        private void DownloadDeps(bool alreadyConfirmed)
        {
            List<string> ids = new List<string>();
            string names = "";
            foreach (WsItem rq in depItems)
            {
                if (rq == null || string.IsNullOrEmpty(rq.Id)) continue;
                if (Workshop.IsInstalledLocally(rq.Id, rq.Title)) continue;   // 本机已有：不再重下
                if (WorkshopDownloads.Running(rq.Id)) continue;               // 正在下：别开第二个线程写同一份
                ids.Add(rq.Id);
                if (ids.Count <= 8) names += "\r\n  · " + (string.IsNullOrEmpty(rq.Title) ? rq.Id : rq.Title);
            }
            if (ids.Count == 0) return;
            if (!alreadyConfirmed && MessageBox.Show(this,
                depIsCollection
                    ? Lang.F("这个合集包含 {0} 个子项，要全部下载吗？{1}", ids.Count, names)
                    : Lang.F("Steam 工坊页面声明这个 MOD 需要以下配套物品（{0} 个），要一起下载吗？{1}", ids.Count, names),
                depIsCollection ? Lang.S("下载合集") : Lang.S("配套 MOD"),
                MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
            string dir;
            try { dir = Workshop.DestDir(); }
            catch (Exception ex) { lblState.Text = ex.Message; return; }
            btnDeps.Enabled = false;
            lblState.Text = Lang.S("正在下载配套 MOD…");
            // 先把「这些是它的配套」记下来：只给界面标「配套于 XX」（下载管理 / 详情页），
            // 识别模块不看这个文件，仍然只按 vpk 内容判定（单一事实源）。
            string parentId = detailItem == null ? "" : detailItem.Id;
            string parentTitle = detailItem == null ? "" : detailItem.Title;
            if (parentId.Length > 0)
                foreach (WsItem rq in depItems)
                    if (rq != null && !string.IsNullOrEmpty(rq.Id))
                        WorkshopDownloads.RememberDep(rq.Id, parentId, parentTitle, depIsCollection);
            // 排队先行登记：配套是一个一个下的，没轮到的也要在「我的下载」里看得见（12-03 用户反馈：
            // 以前只在下到它的那一刻才登记，主件 + 3 个配套时，第 3、4 个在列表里根本没有痕迹）。
            foreach (string qid in ids)
            {
                WsItem qi = null;
                foreach (WsItem rq in depItems) if (rq != null && rq.Id == qid) { qi = rq; break; }
                if (qi == null) continue;
                WorkshopDownloads.Enqueue(qi.Id, qi.Title, qi.Url, dir);
            }
            RefreshDepRows();
            Thread t = new Thread(delegate()
            {
                int ok = 0, fail = 0;
                List<string> gotNames = new List<string>();
                List<string> noUrlNames = new List<string>();      // Steam 不给下载地址的（受限物品）
                try
                {
                    List<WsItem> items = Workshop.Fetch(ids);
                    // 一个一个下（用户 2026-11-23 要求）。每条都登记进「下载管理」，
                    // 并把自己那一行的状态刷成「下载中 42%」——以前批量下完全不进记录，所以哪儿都看不到。
                    foreach (WsItem one in items)
                    {
                        if (one == null || one.IsCollection || one.Url.Length == 0)
                        {
                            fail++;
                            // 接口返回 result=9（文件对第三方不可见）时就是这样：没直链，只能去客户端订阅
                            if (one != null && noUrlNames.Count < 5)
                                noUrlNames.Add(one.Title.Length > 0 ? one.Title : one.Id);
                            continue;
                        }
                        string id = one.Id;
                        string dest = Path.Combine(dir, Workshop.SafeFileName(one.Title, one.Id));
                        WorkshopDownloads.Begin(id, one.Title, one.Url, dir);
                        Ui(delegate() { RefreshDepRows(); });
                        try
                        {
                            string saved2, note2;
                            Workshop.Download(one, dest, delegate(long got, long total)
                            {
                                WorkshopDownloads.Progress(id, got, total);
                                if ((DateTime.Now - depRefreshAt).TotalMilliseconds < 400) return;   // 别每来一块就刷一次界面
                                depRefreshAt = DateTime.Now;
                                Ui(delegate() { RefreshDepRows(); });
                            }, out saved2, out note2, WorkshopDownloads.Ctl(id));
                            if (!string.IsNullOrEmpty(saved2)) dest = saved2;
                            Workshop.SavePreview(one, dest);
                            // 改名是产品设计：但改完必须把 dest 换成新名字，否则下面记的路径/大小全是旧文件的
                            string rn2 = Workshop.RenameToAddonTitle(dest);
                            if (rn2 != null) dest = Path.Combine(Path.GetDirectoryName(dest) ?? dir, rn2);
                            long size = 0;
                            try { size = new FileInfo(dest).Length; } catch { }
                            Workshop.RememberDownload(id, Path.GetFileName(dest), one.Updated, size);   // 批量下的也要进下载史，否则状态跟踪不知道它下过
                            WorkshopDownloads.Finish(id, true, dest, size, "");
                            if (File.Exists(dest)) gotNames.Add(Path.GetFileName(dest));
                            ok++;
                        }
                        catch (WsNet.DlAbort ab)
                        {
                            // 批量里的一条被暂停 / 取消：只停这一条，后面的照常接着下
                            if (ab.Canceled) { try { Workshop.CleanPartial(dest); } catch { } WorkshopDownloads.Cancel(id); }
                            else WorkshopDownloads.Pause(id);
                        }
                        catch (Exception ex)
                        {
                            WorkshopDownloads.Finish(id, false, dest, 0, ex.Message);
                            fail++;
                        }
                        Ui(delegate() { RefreshDepRows(); });
                    }
                }
                catch { }
                // 中途退出 / 取消：没轮到的排队行要收掉，别留一排「排队中」不动
                foreach (string qid in ids)
                {
                    WsDownload qd = WorkshopDownloads.Find(qid);
                    if (qd != null && qd.Queued) WorkshopDownloads.Remove(qd);
                }
                int okF = ok, failF = fail;
                string[] gotArr = gotNames.ToArray();
                string[] noUrlArr = noUrlNames.ToArray();
                Ui(delegate()
                {
                    btnDeps.Enabled = true;
                    lblState.Text = Lang.F("配套 MOD 下载完成：成功 {0} / 失败 {1}", okF, failF)
                        + (noUrlArr.Length > 0
                            ? Lang.S("　·　拿不到下载地址（Steam 对第三方隐藏了这几个），请到 Steam 客户端订阅：")
                              + string.Join("、", noUrlArr)
                            : "");
                    RefreshDepRows();
                    // 12-07：重扫挂主窗口 —— 以前挂在画廊的 Ui 上，下完就关窗的话树不会刷
                    if (owner != null) owner.SafeBeginInvoke(delegate() { owner.RefreshAfterImport(gotArr); });
                });
            });
            t.IsBackground = true;
            t.Priority = ThreadPriority.BelowNormal;
            t.Start();
        }

        private void DownloadOne()
        {
            WsItem it = detailItem;
            if (it == null) return;
            // 只有「这一条自己已经在下载」才拦。以前用窗口级 busy 一刀切：
            // 后台在下别的东西、或者列表正在搜，点击都被静默吞掉，表现就是「点了没反应，要多点几次」（用户 2026-11-22 反馈）
            foreach (WsDownload d in WorkshopDownloads.All())
                if (d.Running && string.Equals(d.Id, it.Id, StringComparison.Ordinal))
                {
                    lblState.Text = Lang.S("这个 MOD 正在下载中…");
                    return;
                }
            if (it.Id.StartsWith("gb", StringComparison.Ordinal)) { DownloadGb(it); return; }

            // 已经完整在库里：按钮叫「检查完整性」，点了只校验文件、不重下
            // （2026-12-02 用户反馈：某个 MOD 反复点重下，addons 里滚出 (2)(3) 三份百兆副本）
            try
            {
                WsState.Info st0 = WsState.Of(it.Id);
                if (st0.State == WsState.Complete)
                {
                    string why0 = "";
                    bool ok0 = WsState.IsIntact(st0.File, out why0);
                    if (ok0)
                    {
                        lblState.Text = Lang.S("已校验：文件结构完整") + (st0.Size > 0 ? "（" + Core.Human(st0.Size) + "）" : "")
                            + Lang.S("，不用重新下载。");
                        return;
                    }
                    // 2026-12-04 用户定：坏文件先删干净再重下；删不掉就别下，不然会多出一份
                    string delWhy0 = "";
                    bool gone0 = false;
                    try { gone0 = WsNet.DeleteBroken(st0.File, out delWhy0); } catch { gone0 = false; }
                    if (!gone0)
                    {
                        lblState.Text = Lang.S("校验没通过：") + why0 + Lang.S("。这份坏文件删不掉（") + delWhy0
                            + Lang.S("），先把游戏关掉再点一次。");
                        return;
                    }
                    lblState.Text = Lang.S("校验没通过：") + why0 + Lang.S("，坏文件已删除，正在重新下载…");
                }
            }
            catch { }

            // 本机已经订阅并下好：直接复制进 addons，一个字节都不下载
            try
            {
                string subAddons = Workshop.DestDir();
                int subAdded = 0;
                string subMsg = Workshop.InstallFromSubscription(it, subAddons, out subAdded);
                if (subMsg != null)
                {
                    lblState.Text = subMsg;
                    if (subAdded > 0 && owner != null) owner.RescanMods();
                    return;
                }
            }
            catch { }
            if (it.IsCollection) { lblState.Text = Lang.S("这是合集，不能直接装；点「展开合集」再挑里面的物品。"); return; }
            if (it.Url.Length == 0)
            {
                // 没有直链：交给 SteamCMD 兜底（走 Steam 自己的下载网络，不碰 api/cdn）
                lblState.Text = Lang.S("没有直链，正在用 SteamCMD 下载…");
                string subDest = "";
                try { subDest = Workshop.DestDir(); } catch { }
                System.Threading.Thread t0 = new System.Threading.Thread(delegate()
                {
                    int added = 0;
                    string msg = subDest.Length > 0
                        ? Workshop.DownloadViaSteamCmd(it, subDest, out added)
                        : "找不到 addons 目录（先设置游戏根目录）";
                    BeginInvoke((MethodInvoker)delegate()
                    {
                        lblState.Text = msg;
                        if (added > 0 && owner != null) owner.SafeBeginInvoke(delegate() { owner.RescanMods(); });
                    });
                });
                t0.IsBackground = true;
                t0.Start();
                return;
            }
            string dir;
            try { dir = Workshop.DestDir(); }
            catch (Exception ex) { lblState.Text = ex.Message; return; }

            // Steam 工坊式询问：有配套就选「只下这个」还是「连配套一起下」（用户 2026-11-21 要求）
            // 只有「本机还没有」的配套才值得问；已经装了的直接跳过（用户 2026-11-22 要求）
            List<WsItem> missingDeps = new List<WsItem>();
            foreach (WsItem d in depItems)
                if (d != null && !Workshop.IsInstalledLocally(d.Id, d.Title)) missingDeps.Add(d);
            bool withDeps = false;
            if (missingDeps.Count > 0)
            {
                string names = "";
                for (int i = 0; i < Math.Min(6, missingDeps.Count); i++)
                    names += "\r\n  · " + (string.IsNullOrEmpty(missingDeps[i].Title) ? missingDeps[i].Id : missingDeps[i].Title);
                if (missingDeps.Count > 6) names += "\r\n  · …";
                int owned = depItems.Count - missingDeps.Count;
                DialogResult dr = MessageBox.Show(this,
                    Lang.F("这个 MOD 需要以下配套物品（{0} 个还没装）：{1}{2}\r\n\r\n「是」= 连配套一起下载\r\n「否」= 只下载这个 MOD\r\n「取消」= 先不下",
                           missingDeps.Count, names,
                           owned > 0 ? Lang.F("\r\n\r\n另外 {0} 个配套本机已经有了，不会重复下。", owned) : ""),
                    Lang.S("有配套 MOD"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (dr == DialogResult.Cancel) return;
                withDeps = dr == DialogResult.Yes;
            }
            else if (depItems.Count > 0)
            {
                lblState.Text = Lang.S("配套 MOD 本机都已装，直接下这个。");
            }

            btnGet.Enabled = false;
            lblState.Text = Lang.S("正在下载…");
            // 下载是有明确进度的，别用不确定的跑马灯：切成实进度条，百分比同时写在左边
            barLoad.Style = ProgressBarStyle.Continuous;
            barLoad.Minimum = 0;
            barLoad.Maximum = 100;
            barLoad.Value = 0;
            barLoad.Visible = true;
            WorkshopDownloads.Begin(it.Id, it.Title, it.Url, dir);   // 列表里立刻出现「下载中」

            Thread t = new Thread(delegate()
            {
                string dest = Path.Combine(dir, Workshop.SafeFileName(it.Title, it.Id));
                string saved = "", note = "";
                try
                {
                    Workshop.Download(it, dest, delegate(long got, long total)
                    {
                        // 12-07：写记录必须在后台线程直接做。以前这句被包在 Ui(...) 里 ——
                        // 用户点完下载就关掉详情页，Ui() 见窗口已销毁便直接 return，
                        // 记录里的 Got 从此不再更新：「我的下载」里进度条一动不动，可字节还在进来。
                        // （收尾那句 Finish 早在 12-04 就挪出来了；漏的是中途这条。）
                        WorkshopDownloads.Progress(it.Id, got, total);       // 记录永远按 id 记，谁下的记谁
                        Ui(delegate()
                        {
                            // 进度条和状态文字只属于「当前正在看的这一条」：
                            // 后台还挂着别的下载时，它们的回调不许动这条的进度条（用户 2026-11-22 反馈：点了 b，进度显示的是 a 的）
                            if (detailItem == null || !string.Equals(detailItem.Id, it.Id, StringComparison.Ordinal)) return;
                            if (total > 0)
                            {
                                int pct = (int)Math.Min(100, got * 100 / total);
                                lblState.Text = "正在下载 " + pct + "%  ·  " + Core.Human(got) + " / " + Core.Human(total);
                                try { barLoad.Value = pct; } catch { }
                            }
                            else
                            {
                                lblState.Text = "正在下载  ·  " + Core.Human(got) + "（总大小未知）";
                            }
                        });
                    }, out saved, out note, WorkshopDownloads.Ctl(it.Id));
                    // 容器不是 vpk 时 Download 会改扩展名，以实际落盘路径为准
                    if (!string.IsNullOrEmpty(saved)) dest = saved;
                    string rn = Workshop.RenameToAddonTitle(dest);
                    if (rn != null) dest = Path.Combine(dir, rn);
                    Workshop.SavePreview(it, dest);                    // 库里的封面靠它（包里没有 addonimage 也能看）
                    string name = Path.GetFileName(dest);
                    long savedSize = 0;
                    try { savedSize = new FileInfo(dest).Length; } catch { }
                    Workshop.RememberDownload(it.Id, name, it.Updated, savedSize);   // 记 id→文件名/更新时间/大小：检查更新要用
                    // 收尾要在这儿直接写，不能塞进下面的 Ui(...)：用户一下完就关窗 / 切走时 Ui 整段丢掉
                    // （IsDisposed 直接 return），结果文件早落盘了，记录却永远停在「下载中」——
                    // 界面上进度 0、暂停/取消点了没反应、重新下载还被拦，只能重启（2026-12-04 用户遇到）。
                    WorkshopDownloads.Finish(it.Id, true, dest, savedSize, "");
                    // 自动刷新跟 Finish 一个道理，不能挂在下面的 Ui(...) 里：用户点完下载就关窗（436 MB 要下 80 秒，
                    // 很常见），Ui 整段丢弃，重扫 / 归类 / 自动启用全没了 —— 方案树里看不到刚下的东西，
                    // 只能自己手动点「刷新游戏现状」（2026-12-07 用户实测）。改挂主窗口的跨线程入口，关窗也照做。
                    try
                    {
                        if (owner != null)
                            owner.SafeBeginInvoke(delegate() { try { owner.RefreshAfterImport(name); } catch { } });
                    }
                    catch { }
                    Ui(delegate()
                    {
                        bool mine = detailItem != null && string.Equals(detailItem.Id, it.Id, StringComparison.Ordinal);
                        if (mine) EndDownBar();
                        btnGet.Enabled = true;
                        grid.DownloadedIds.Add(it.Id);
                        grid.Invalidate();
                        if (mine)
                            lblState.Text = "已下载到库里：" + name + (note.Length > 0 ? "（" + note + "）" : "（已自动刷新方案树）");
                        // 用户在提示里选了「连配套一起下」：主件落库后接着下配套
                        if (withDeps) DownloadDeps(true);
                    });
                    Core.Log("OK", "画廊：下载 " + it.Id + " → " + dest);
                }
                catch (WsNet.DlAbort ab)
                {
                    // 用户在「下载管理」点了暂停 / 取消：临时文件已经在引擎里留着（取消的另清），
                    // 这条记录这里只改状态，别当成下载失败。
                    bool canceled = ab.Canceled;
                    if (canceled)
                    {
                        try { Workshop.CleanPartial(dest); } catch { }
                        WorkshopDownloads.Cancel(it.Id);
                    }
                    else WorkshopDownloads.Pause(it.Id);
                    Ui(delegate()
                    {
                        btnGet.Enabled = true;
                        if (detailItem != null && string.Equals(detailItem.Id, it.Id, StringComparison.Ordinal))
                        {
                            EndDownBar();
                            lblState.Text = canceled
                                ? Lang.S("已取消下载（没下完的临时文件已删除）")
                                : Lang.S("已暂停（到「下载管理」点继续，会接着下）");
                        }
                    });
                    Core.Log(canceled ? "WARN" : "INFO", (canceled ? "画廊：用户取消下载 " : "画廊：用户暂停下载 ") + it.Id);
                }
                catch (Exception ex)
                {
                    WorkshopDownloads.Finish(it.Id, false, "", 0, ex.Message);   // 同上：失败也要落记录，别卡在「下载中」
                    Ui(delegate()
                    {
                        bool mine = detailItem != null && string.Equals(detailItem.Id, it.Id, StringComparison.Ordinal);
                        if (mine) EndDownBar();
                        btnGet.Enabled = true;
                        if (mine) lblState.Text = "下载失败：" + ex.Message;
                    });
                    Core.Log("FAIL", "画廊下载失败 " + it.Id + ": " + ex.Message);
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        /// <summary>下载收尾：进度条退回「不确定进度」形态，交给 DetailBusy 决定显不显示。</summary>
        private void EndDownBar()
        {
            barLoad.Style = ProgressBarStyle.Marquee;
            barLoad.MarqueeAnimationSpeed = 30;
            barLoad.Visible = detailLoading > 0 && !sampleMode;
        }

        /// <summary>GameBanana：下载 → 解包 → 导入 addons → 重扫。整个过程在后台线程，界面只报进度。</summary>
        private void DownloadGb(WsItem it)
        {
            busySince = DateTime.Now;
            btnGet.Enabled = false;
            lblState.Text = Lang.S("正在从 GameBanana 下载并安装…");
            barLoad.Style = ProgressBarStyle.Marquee;
            barLoad.MarqueeAnimationSpeed = 30;
            barLoad.Visible = true;
            Thread t = new Thread(delegate()
            {
                int added = 0;
                string msg;
                try
                {
                    WorkshopDownloads.Begin(it.Id, it.Title, it.Url ?? "", "");   // 进「下载管理」，切走也看得见
                    WorkshopDownloads.Ctl(it.Id);                                  // 占住开关：下载页靠「有没有开关」判断线程还在不在，
                                                                                   // GameBanana 这条路不传开关，不占会被当成幽灵记录收掉
                    msg = Workshop.GbInstall(it, out added, delegate(string stage)
                    {
                        BeginInvoke((MethodInvoker)delegate() { lblState.Text = stage; });
                    }, delegate(long gotBytes, long totalBytes)
                    {
                        WorkshopDownloads.Progress(it.Id, gotBytes, totalBytes);
                    });
                    WorkshopDownloads.Finish(it.Id, added > 0, "", 0, added > 0 ? "" : msg);
                }
                catch (Exception ex)
                {
                    msg = "安装失败：" + ex.Message;
                    try { WorkshopDownloads.Finish(it.Id, false, "", 0, msg); } catch { }
                }
                Ui(delegate()
                {
                    btnGet.Enabled = true;
                    barLoad.Visible = false;
                    lblState.Text = msg;
                    if (added > 0 && owner != null) owner.SafeBeginInvoke(delegate() { owner.RescanMods(); });
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        private void OpenInBrowser()
        {
            if (detailItem == null) return;
            try
            {
                if (detailItem.Id.StartsWith("gb", StringComparison.Ordinal))
                    System.Diagnostics.Process.Start("https://gamebanana.com/mods/" + detailItem.Id.Substring(2));
                else
                    System.Diagnostics.Process.Start("https://steamcommunity.com/sharedfiles/filedetails/?id=" + detailItem.Id);
            }
            catch (Exception ex) { lblState.Text = "打不开浏览器：" + ex.Message; }
        }

        /// <summary>切页签：true = 整个窗口换成「我的下载」页，false = 回画廊。</summary>
        private void ShowDowns(bool on)
        {
            if (downsMode == on) return;
            downsMode = on;
            segMode.SelectedIndex = on ? 1 : 0;    // 只同步，不触发（ShowDowns 可能从返回键/状态行进来）
            ApplyLayout();                       // 先切可见性，再刷新：列表在隐藏状态下建行，WinForms 只画得出前两行
            if (on) { downsPage.RefreshPage(); downsPage.Refresh(); }
            else if (detailItem != null && !skipDetailRestore) ShowDetail(detailItem);
            else if (!sampleMode && grid.Items.Count == 0 && !busy && pagesLoaded == 0)
            {
                // 从顶栏「我的下载」单页进来的：开窗时压根没跑过搜索（Shown 里直接 return），
                // 这时切回「创意工坊」会是一面空墙（2026-12-02 实测：一个 MOD 都不显示）。
                // 这里补一次第一页，行为跟普通开窗一致。
                DoSearch(1);
            }
            UpdateDownsCaption();
        }

        /// <summary>自检探针：切到下载页并返回一句状态（--downsshot 用）。</summary>
        internal string ShowDownsForTest()
        {
            ShowDowns(true);
            Application.DoEvents();
            return "downsPage=" + downsPage.Bounds + " items=" + downsPage.ItemCountForTest();

        }

        /// <summary>主界面重扫/重建树之后叫一声：下载页的位置胶囊要按新库重算（2026-12-08）。</summary>
        internal void RefreshDownsNow()
        {
            try { if (downsPage != null && downsPage.Visible) downsPage.RefreshPage(); }
            catch { }
        }

        internal string DownsRowsForTest() { return downsPage.ItemsDumpForTest();
        }

        internal int DownsCountForTest() { return downsPage.ItemCountForTest(); }
        internal string DownsChipsForTest() { return downsPage.ChipsForTest(); }
        internal int DownsChipCountForTest() { return downsPage.ChipCountForTest(); }
        internal string DownsButtonsForTest() { return downsPage.ButtonsForTest(); }
        internal void DownsPanelShotForTest(string path) { downsPage.RightPanelShotForTest(path); }
        internal string DownsStatusOf(int row) { return downsPage.DownsStatusOf(row); }
        internal void DownsSetStatusForTest(int row, string st) { downsPage.DownsSetStatusForTest(row, st); }

        private void OnDownloadsChanged()
        {
            if (IsDisposed) return;
            try
            {
                if (!IsHandleCreated) return;
                BeginInvoke(new MethodInvoker(delegate()
                {
                    UpdateDownsCaption();
                    UpdateDetailProgress();
                    RefreshDepRows();          // 配套清单上的「下载中 / 已下载 / 失败」跟着变
                    // 从「有在下」变成 0 = 这一批下完了：把卡片上的「已下载」角标按磁盘重新对一遍。
                    // 以前只在本窗口自己下完时加角标、打开窗口时读一次；从方案树推荐区或下载管理下完回来，
                    // 卡片还写着「可下载」（2026-11-22 审计）。
                    int run = WorkshopDownloads.RunningCount;
                    if (run == 0 && lastRunningCount > 0)
                    {
                        try
                        {
                            grid.DownloadedIds.Clear();
                            foreach (string id in Workshop.LoadDownloadedIds()) grid.DownloadedIds.Add(id);
                            grid.Invalidate();
                        }
                        catch { }
                    }
                    lastRunningCount = run;
                }));
            }
            catch { }
        }

        /// <summary>
        /// 详情页上的下载进度：从别处切回来时，这一条如果正在后台下，要能看到百分比，
        /// 而不是一片“可以下载”的假象。
        /// </summary>
        private void UpdateDetailProgress()
        {
            try
            {
                if (detailItem == null || !detail.Visible) return;
                WsDownload rec = null;
                foreach (WsDownload d in WorkshopDownloads.All())
                    if (string.Equals(d.Id, detailItem.Id, StringComparison.Ordinal)) { rec = d; break; }
                if (rec == null) return;
                if (rec.Running)
                {
                    int pct = rec.Size > 0 ? (int)Math.Min(100, rec.Got * 100 / rec.Size) : 0;
                    lblState.Text = Lang.S("后台下载中 ") + pct + "%  ·  " + rec.SizeText;
                    // 进度条也要亮出来：以前这里只改一行文字，用户切到详情页以为「根本没在下」（2026-11-22 反馈）
                    if (rec.Size > 0)
                    {
                        barLoad.Style = ProgressBarStyle.Continuous;
                        barLoad.Minimum = 0;
                        barLoad.Maximum = 100;
                        try { barLoad.Value = pct; } catch { }
                    }
                    else
                    {
                        barLoad.Style = ProgressBarStyle.Marquee;
                        barLoad.MarqueeAnimationSpeed = 30;
                    }
                    barLoad.Visible = true;
                    btnGet.Enabled = false;
                }
                else if (rec.Status == "ok") { EndDownBar(); lblState.Text = Lang.S("已下载完成"); btnGet.Enabled = true; }
                else if (rec.Status == "fail") { EndDownBar(); lblState.Text = Lang.S("下载失败：") + rec.Error; btnGet.Enabled = true; }
            }
            catch { }
        }

        /// <summary>按钮上直接报「有几个在下」：不打开窗口也知道后台还在干活。</summary>
        private void UpdateDownsCaption()
        {
            int run = WorkshopDownloads.RunningCount;
            segMode.Items = new string[]
            {
                Lang.S("创意工坊"),
                run > 0 ? Lang.F("我的下载 ({0})", run) : Lang.S("我的下载")
            };
            if (downsMode && downsPage != null && downsPage.Visible) downsPage.RefreshPage();
        }

        /// <summary>
        /// 详情页吃掉一次滚轮：pd 是已经按 detail 换算好的光标坐标，dd 是滚轮增量（负=向下滚一格）。
        /// 规则：光标压在哪一块就滚哪一块的条 —— 子项列表优先，其余位置一律滚阅读区。
        /// 2026-12-08 用户报「点了一下详情或评论区，滚轮就不动了」：以前只认阅读区矩形，
        /// 鼠标落在大图、缩略条、按钮行或右栏空白上就完全没反应（那是详情页一大半地方）。
        /// </summary>
        private bool WheelTakeDetail(Point pd, int dd)
        {
            if (dd == 0) return false;
            if (depList != null && depList.Visible
                && (depList.Bounds.Contains(pd) || (barDep != null && barDep.Bounds.Contains(pd))))
            {
                BarStep(depList, dd < 0, 3);
                barDep.Invalidate();
                return true;
            }
            if (readScroll != null && readScroll.Visible)
            {
                BarStep(readScroll, dd < 0, 3);
                barRead.Invalidate();
                return true;
            }
            return false;
        }
        /// <summary>
        /// 光标停在卡片墙上时，把滚轮直接转给滚动容器 —— 不管焦点在哪个控件上。
        /// 光标在墙外（输入框、详情页正文）就放行，让它们自己滚。
        /// </summary>
        bool IMessageFilter.PreFilterMessage(ref Message m)
        {
            if (m.Msg != WM_MOUSEWHEEL) return false;
            // 前台是别的窗口（下载管理等）时绝不接管：否则滚轮被画廊吃掉，
            // 前台窗口滚不动、身后的卡片墙反而在滚（用户 2026-11-21 反馈的老问题）
            Form act = Form.ActiveForm;
            if (act != null && act != this) return false;
            // 光标压在别的窗口上（下载管理等）也不接管：否则滚的是身后这张卡片墙
            try
            {
                Point scr = Cursor.Position;
                foreach (Form f2 in Application.OpenForms)
                {
                    if (f2 == null || f2 == this || f2.IsDisposed || !f2.Visible) continue;
                    if (f2.Bounds.Contains(scr)) return false;
                }
            }
            catch { }
            // 分类/排序下拉展开时滚轮归下拉列表自己：以前会被墙吃掉，列表翻不动、页面反而跟着跑
            if (cboCat != null && cboCat.DroppedDown) return false;
            if (cboSort != null && cboSort.DroppedDown) return false;
            // 详情页（2026-12-08）：阅读区和子项列表各走自己的自绘条。文本框会把滚轮吞掉，所以这里统一接管。
            if (detail != null && detail.Visible && !detail.IsDisposed)
            {
                try
                {
                    int dd2 = (short)(((long)m.WParam >> 16) & 0xFFFF);
                    if (WheelTakeDetail(detail.PointToClient(Cursor.Position), dd2)) return true;
                }
                catch { }
            }            if (host == null || !host.Visible || host.IsDisposed) return false;
            try
            {
                Point pt = host.PointToClient(Cursor.Position);
                if (!host.ClientRectangle.Contains(pt)) return false;
                int delta = (short)(((long)m.WParam >> 16) & 0xFFFF);
                if (delta == 0) return false;
                host.ScrollTo(host.Offset - delta);
                return true;                       // 吃掉了，别再传下去
            }
            catch { return false; }
        }

        /// <summary>
        /// 自检：复现「点了正文/评论以后滚轮不滚」。
        /// 做法和真人一样：光标压到那个文本框上、让它拿焦点，再 PostMessage 投一个 WM_MOUSEWHEEL
        /// （Post 才经过 Application 的消息循环，PreFilterMessage 才拦得到；SendMessage 走不到滤网）。
        /// 三个数字：滚前 / 消息滚后 / 直接调自绘条滚后 —— 分开「消息没接管」和「接管了但位置被拉回」。
        /// </summary>
        /// <summary>
        /// 自检：把滚轮直接投给「正文框」自己的窗口过程（SendMessage，故意绕过消息滤网），
        /// 用来分辨「消息根本没到」和「文本框自己吞掉了」这两种「点一下就不滚」。
        /// </summary>
        internal string WheelOnTextProbe()
        {
            if (readScroll == null || !readScroll.Visible) return "阅读区不可见";
            if (txtDesc == null || !txtDesc.Visible) return "正文框不可见（图文混排模式）";
            int before = Math.Abs(readScroll.AutoScrollPosition.Y);
            int takes0 = wheelTextTakes;
            // 内容短于视口时本来就没得滚，测不出链路；这里临时把滚动范围放大假一段长内容，
            // 测完立刻还原（不碰正文、不碰截图）
            int keepCH = readContentH;
            int keepMin = readScroll.AutoScrollMinSize.Height;
            bool mock = keepMin <= readScroll.Height + S(2);
            if (mock)
            {
                readContentH = readScroll.Height + S(800);
                readScroll.AutoScrollMinSize = new Size(0, readContentH);
                Application.DoEvents();
            }
            Point scr = txtDesc.PointToScreen(new Point(S(6), S(6)));
            int d = -120;
            IntPtr wp = (IntPtr)(((long)d & 0xFFFF) << 16);
            long lpv = (((long)scr.Y & 0xFFFF) << 16) + ((long)scr.X & 0xFFFF);
            IntPtr lp = (IntPtr)lpv;
            SendMsgInt(txtDesc.Handle, WM_MOUSEWHEEL, wp, lp);
            Application.DoEvents();
            int after = Math.Abs(readScroll.AutoScrollPosition.Y);
            int takes1 = wheelTextTakes;
            if (mock)
            {
                readContentH = keepCH;
                readScroll.AutoScrollMinSize = new Size(0, keepMin);
                Application.DoEvents();
            }
            return "正文框上滚轮 前=" + before + " 后=" + after + " 转给阅读区=" + (takes1 - takes0)
                + " 次 原内容高=" + keepCH + " 视口高=" + readScroll.Height + (mock ? "（内容短，已临时放大量程）" : "");
        }
        internal string WheelProbeForTest()
        {
            if (readScroll == null || !readScroll.Visible) return "阅读区不可见";
            // 直接喂坐标，等价于「鼠标压在哪儿用户往哪儿滚」
            Point pRead = new Point(Math.Min(readScroll.Left + readScroll.Width / 2, detail.ClientSize.Width - 2), readScroll.Top + Math.Min(readScroll.Height / 2, S(60)));
            Point pHero = new Point(picHero.Left + picHero.Width / 2, picHero.Top + picHero.Height / 2);
            int before = Math.Abs(readScroll.AutoScrollPosition.Y);
            bool atRead = WheelTakeDetail(pRead, -120);
            Application.DoEvents();
            int mid = Math.Abs(readScroll.AutoScrollPosition.Y);
            bool atHero = WheelTakeDetail(pHero, -120);
            Application.DoEvents();
            int after = Math.Abs(readScroll.AutoScrollPosition.Y);
            ActiveControl = null;
            Application.DoEvents();
            BarSeek(readScroll, 0);
            Application.DoEvents();
            return "阅读区内接管=" + atRead + "(" + before + "→" + mid + ") 大图上接管=" + atHero + "(" + mid + "→" + after + ")";
        }
        private void Ui(Action a)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(a); } catch { }
        }

        // ---------------------------------------------------------- 截图自检

        /// <summary>样例数据：离线跑截图，看卡片排列、标题换行、详情页版式。</summary>
        internal void FillSample()
        {
            sampleMode = true;
            string[] names = new string[]
            {
                "The After - Tank / Bloater (The Last Of Us)",
                "Chargers get staggered by blunt melee [vscript]",
                "黑色 AK-103 科幻涂装 · 带自定义音效",
                "Outland Necrotics",
                "Zoey 替换为 Ellie（含第一人称手部）",
                "HUD 图标重绘 · 极简版",
                "（拿不到直链的那种条目）"
            };
            List<WsItem> items = new List<WsItem>();
            // 一页 30 个量级的样例：墙要比可视区高出一截，截图才验得了滚动和底部提示
            for (int i = 0; i < 24; i++)
            {
                string name = names[i % names.Length] + (i >= names.Length ? " #" + (i / names.Length + 1) : "");
                WsItem w = new WsItem();
                w.Id = (3832308500 + i).ToString();
                w.Title = name;
                w.Size = 3000000L * (i % names.Length + 1);
                w.Subs = 12400 - (i % names.Length) * 1500;
                w.Updated = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds - 86400 * (3 + (i % names.Length) * 9);
                w.Tags = i % 2 == 0 ? "模型 · 角色" : "vscript · 玩法";
                w.Url = "https://example.invalid/" + i + ".vpk";
                w.Preview = "sample://" + i;      // 有这个标记才会铺样例色块，空的就是真·空态
                // 12-08：样本描述故意写长 —— 1180x780 下正文要能滚，自绘滚动条才有机会出场
                w.Desc = "[h1]" + name + "[/h1]\n[b]English description sample.[/b] "
                       + "This is what the author wrote on the workshop page, several lines long, "
                       + "so the detail page has something to wrap and scroll.\n\n"
                       + "[list][*]First feature line\n[*]Second feature line\n[*]Third feature line[/list]\n\n"
                       + "Credits and notes go here.\n\n"
                       + "Section 2: installation notes, version history and compatibility remarks.\n"
                       + "[list][*]Drop the .vpk into addons\n[*]Enable it in the addon list\n[*]Restart the game[/list]\n\n"
                       + "Section 3: known issues, performance notes, and extra paragraphs so the "
                       + "description is long enough to need a scrollbar at 1180x780.\n\n"
                       + "Section 4: thanks to the original authors and contributors. "
                       + "This sample text is deliberately long; real workshop pages are often longer.";
                items.Add(w);
            }
            // 最后一条模拟「没有预览图 / 没有介绍 / 没有直链」的脏数据，专门用来验空态
            WsItem last = items[items.Count - 1];
            last.Url = "";
            last.Desc = "";
            last.Preview = "";
            last.Note = "没有直链";

            sampleHero = SampleBanner(960, 540, "预览图大图 16:9");
            grid.SetItems(items);
            grid.SeedSampleImages();
            ShowGallery();
            // 截图要能看到新的底部提示：样例当成「自动翻页已经用满、该点了」的状态
            pagesLoaded = 1;
            atEnd = false;
            UpdateFooter();
        }

        /// <summary>把一张图按「填满 + 居中裁切」画成 w×h（详情页横幅用，避免两侧大片空白）。</summary>
        private static Image CoverFill(Image src, int w, int h)
        {
            if (src == null || w <= 0 || h <= 0) return null;
            Bitmap b = new Bitmap(w, h);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                double k = Math.Max((double)w / src.Width, (double)h / src.Height);
                int sw = (int)Math.Ceiling(src.Width * k), sh = (int)Math.Ceiling(src.Height * k);
                g.DrawImage(src, new Rectangle((w - sw) / 2, (h - sh) / 2, sw, sh));
            }
            return b;
        }

        /// <summary>造一张带文字的横向色块，代替真实预览图（样例模式不联网）。</summary>
        private static Bitmap SampleBanner(int w, int h, string caption)
        {
            Bitmap b = new Bitmap(w, h);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (LinearGradientBrush lb = new LinearGradientBrush(
                    new Rectangle(0, 0, w, h), Color.FromArgb(46, 62, 86), Color.FromArgb(96, 74, 130), 25f))
                    g.FillRectangle(lb, 0, 0, w, h);
                using (SolidBrush tb = new SolidBrush(Color.FromArgb(235, 255, 255, 255)))
                    g.DrawString(caption, new Font("Microsoft YaHei UI", 34F, FontStyle.Bold), tb, new PointF(40, h / 2 - 34));
            }
            return b;
        }

        /// <summary>自检用：铺骨架占位卡（验证「搜索中」的状态看得见）。</summary>
        /// <summary>
        /// 自检：三种窗口宽度下骨架都得铺满视口、不能只剩半行。
        /// 骨架张数原来写死 12，1080 宽（5 列）时最后一行只排得下 2 张 —— 右边空三格，
        /// 用户看到的就是"骨架少了几个模块"。这条断言专门拦这个。
        /// </summary>
        internal int SkeletonSelfTest()
        {
            ShowGallery();
            int bad = 0;
            int[] widths = new int[] { 900, 1080, 1400 };
            foreach (int w in widths)
            {
                ClientSize = Dpi.Sz(w, 780);
                Application.DoEvents();
                grid.SetItems(new List<WsItem>());
                grid.ShowSkeletonFit();
                Application.DoEvents();
                string why = grid.SkeletonCheck();
                Console.WriteLine("GAL 骨架 " + w + " 宽：" + (why == null ? "OK" : "FAIL " + why)
                    + "（" + grid.ColsForTest + " 列 / " + grid.SkeletonRowsForTest + " 行）");
                if (why != null) bad++;
            }
            ClientSize = Dpi.Sz(1180, 780);
            Application.DoEvents();
            return bad;
        }

        internal void SkeletonForTest()
        {
            ShowGallery();                          // 详情页那几张截完还停在详情态，先切回墙
            grid.SetItems(new List<WsItem>());
            grid.ShowSkeletonFit();                 // 截图要走真实路径：按视口铺，缺口才会露出来
            grid.FooterText = "";                   // 真实流程里 DoSearch 会清掉底部提示，截图也照做
            grid.FooterClickable = false;
            lblStatus.Text = Lang.S("正在搜工坊…（骨架态截图）");
        }

        /// <summary>自检用：只留空墙 + 一句说明（验证「没搜到 / 搜索失败」的空态不是一片空白）。</summary>
        internal void EmptyForTest(string title, string hint)
        {
            ShowGallery();
            grid.SetItems(new List<WsItem>());
            grid.ShowSkeleton(0);
            grid.EmptyText = title;
            grid.EmptyHint = hint;
            grid.FooterText = "点这里重试";
            grid.FooterClickable = true;
            lblStatus.Text = Lang.S("搜索失败：The operation has timed out（空态截图）");
            RelayoutWall();
        }

        /// <summary>自检用：直接把墙滚到指定位置（验证滚动是否真的移动内容），并把关键几何打进日志。</summary>
        /// <summary>
        /// 验收用（--galprobe=分类|排序）：按分类 + 排序真搜一次，回传前 6 条 id 与标题。
        /// 目的：证明「界面上改排序」真的换了一批，而不是只在数据层换（数据层已用 --wsprobe 验过）。
        /// </summary>
        internal string GalProbeRun(string catKey, string sortName, int days)
        {
            if (catKey.Length > 0)
            {
                for (int i = 0; i < cboCat.Items.Count; i++)
                {
                    GalChoice gc2 = cboCat.Items[i] as GalChoice;
                    if (gc2 == null) continue;
                    if (gc2.Label.IndexOf(catKey, StringComparison.Ordinal) >= 0) { cboCat.SelectedIndex = i; break; }
                }
            }
            for (int i = 0; i < cboSort.Items.Count; i++)
            {
                GalChoice gs = cboSort.Items[i] as GalChoice;
                if (gs != null && string.Equals(gs.Sort, sortName, StringComparison.OrdinalIgnoreCase)) { cboSort.SelectedIndex = i; break; }
            }
            if (days > 0)
            {
                int idx = 0;
                if (days == 7) idx = 1;
                else if (days == 30) idx = 2;
                else if (days == 90) idx = 3;
                else if (days == 180) idx = 4;
                else if (days == 365) idx = 5;
                cboDays.SelectedIndex = idx;
            }
            DateTime t0 = DateTime.Now;
            while (busy && (DateTime.Now - t0).TotalSeconds < 15) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
            DoSearch(1);
            t0 = DateTime.Now;
            while (busy && (DateTime.Now - t0).TotalSeconds < 15) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
            string catLabel = "全部物品";
            GalChoice cc = cboCat.SelectedItem as GalChoice;
            if (cc != null) catLabel = cc.Label;
            // 顺手拍一张：验收「卡片底部数字跟着排序换」要看真图，不看推断
            Application.DoEvents();
            try { grid.HideSkeleton(); } catch { }
            try { grid.Invalidate(); } catch { }
            Application.DoEvents();
            // 缩略图是一张一张下来的，单张容易拍到骨架；连拍 3 张（间隔 2.2 秒）挑真正出图的验收。
            for (int gp = 0; gp < 3; gp++)
            {
                System.Threading.Thread.Sleep(2200);
                Application.DoEvents();
                try { grid.Invalidate(); this.Update(); } catch { }
                Application.DoEvents();
                try
                {
                    System.Drawing.Bitmap bmp = new System.Drawing.Bitmap(Width, Height);
                    DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, Width, Height));
                    string pth = System.IO.Path.Combine(Core.LogDir, "galprobe-" + EffectiveSort() + (gp == 0 ? "" : "-" + gp) + ".png");
                    bmp.Save(pth, System.Drawing.Imaging.ImageFormat.Png);
                    bmp.Dispose();
                }
                catch { }
            }
            string s = "GALPROBE [" + catLabel + "|" + EffectiveSort() + "|" + EffectiveDays() + "天] 卡片=" + grid.Items.Count;
            int n = grid.Items.Count < 6 ? grid.Items.Count : 6;
            for (int i = 0; i < n; i++) s += "\r\n    " + grid.Items[i].Id + "  订" + grid.Items[i].Subs + "  ★" + grid.Items[i].Stars + " 票" + grid.Items[i].Votes + "  " + grid.Items[i].Title;
            return s;
        }

        internal void ScrollForTest(int y)
        {
            host.ScrollTo(y);
            int maxOff = grid.Height - host.ClientSize.Height;
            Core.Log("INFO", "GALSCROLL items=" + grid.Items.Count
                + " gridH=" + grid.Height + " hostH=" + host.ClientSize.Height
                + " 请求=" + y + " 实际offset=" + host.Offset + " maxOff=" + maxOff
                + " 可滚=" + host.CanScroll + " footer=" + grid.FooterText);
        }

        /// <summary>自检用：直接打开第 index 个的详情页。超出范围就取最后一个（方便专门去看脏数据那条）。</summary>
        /// <summary>自检用：拿一个真实物件（接口查来的）直接打开它的详情页。</summary>
        /// <summary>自检探针：配套/合集清单到底有没有布局出来。</summary>
        /// <summary>自检用：下载页「移除记录时会清掉哪些残留（只算清单，不删）」。</summary>
        internal string ResidueProbeForTest(string id)
        {
            if (downsPage == null) return "下载页没建";
            return downsPage.ResidueProbeForTest(id);
        }
        internal string DetailProbe()
        {
            try
            {
                return "shots=" + shots.Count + " at=" + shotAt + " tag=" + lblShotTag.Text + " deps=" + depItems.Count + " listVisible=" + depList.Visible + " listH=" + depList.Height
                    + " rows=" + depList.Controls.Count + " btnDeps=" + btnDeps.Visible + ":" + btnDeps.Text
                    + " readTop=" + readScroll.Top + " readH=" + readScroll.Height + " contentH=" + readContentH + " barRead=" + barRead.Bounds + ":" + barRead.Visible + " rsv=" + readScroll.VerticalScroll.Visible + " rsb=" + readScroll.Bounds + " dw=" + detail.ClientSize.Width + " tip=" + tipAuthor.Bounds + ":" + tipAuthor.Visible
                    + " cmt=" + cmts.Count + "/" + cmtTotal + " cmtVis=" + cmtBox.Visible + " cmtH=" + cmtBox.Height + " more=" + btnCmtMore.Visible
                    + " coll=" + colls.Count + " dpics=" + descPicUrls.Count + " descH=" + descBox.Height + " picH=" + (descPics.Visible ? descPics.Height : 0)
                    + " anims=" + anims.Count + " anim0=" + (anims.Count > 0 ? anims[0].Idx.ToString() : "-") + " heroAnim=" + heroAnim + " heroIdx=" + HeroAnimIdx() + " heroSize=" + picHero.Width + "x" + picHero.Height + " flow=" + (descFlow.Visible ? flowBlocks.Count.ToString() : "0");
            }
            catch (Exception ex) { return "ERR " + ex.Message; }
        }

        /// <summary>自检：把第一条配套当作用户点在标题上（详情 → 详情，应该压栈）。</summary>
        internal bool NavDepForTest()
        {
            if (depItems == null || depItems.Count == 0) return false;
            OpenDetailFrom(depItems[0]);
            return true;
        }

        /// <summary>自检：按一次「返回」，回一句「栈深 + 现在停在哪」。——galdetail 里验原路退回。</summary>
        internal string BackForTest()
        {
            ShowGallery();
            string where = (detail != null && detail.Visible)
                ? (detailItem == null ? "详情?" : detailItem.Id)
                : ((downsPage != null && downsPage.Visible) ? "我的下载" : "卡片墙");
            return "栈=" + detailStack.Count + " 在=" + where + " 键=" + ((detail != null && detail.Visible) ? "←" : "×");
        }

        /// <summary>外部（前置底座卡片双击等）直接开某一条的详情，不经过搜索。</summary>
        internal void ShowItem(WsItem it)
        {
            if (it == null) return;
            ShowDetail(it);
        }

        /// <summary>自检用：评论现在有几条、以及点一次「看更多评论」（--galdetail 里验翻页）。</summary>
        internal int CommentCount { get { return cmts.Count; } }
        /// <summary>自检：当前详情页头顶那行大字（验「连开第二条会不会还是上一条」）。</summary>
        internal string DetailTitleForTest() { return lblTitle.Text; }
        internal void MoreCommentsForTest() { LoadMoreComments(); }
        internal void ShowDetailForTest(int index)
        {
            IList<WsItem> all = grid.Items;
            if (all.Count == 0) return;
            if (index < 0) index = 0;
            if (index >= all.Count) index = all.Count - 1;
            ShowDetail(all[index]);
        }
    }


/// <summary>
    /// 「检查更新」的结果窗口：像应用商店的更新列表 —— 每条一个 MOD，自己勾要更新哪些。
    /// 勾完点「开始更新」，只覆盖原文件，分类/档位不动。
    /// </summary>
    internal sealed class UpdateForm : Form
    {
        private readonly CheckedListBox lb = new CheckedListBox();
        private readonly Label hint = new Label();
        private readonly Toggle tglAll = new Toggle();     // 「全选」：原来「全选 / 全不选」两颗（2026-12-02 合并）
        private readonly FlatButton go = new FlatButton(), no = new FlatButton();
        private readonly List<Workshop.UpdateInfo> all;
        private static int S(int v) { return Dpi.S(v); }
        public readonly List<Workshop.UpdateInfo> Selected = new List<Workshop.UpdateInfo>();

        public UpdateForm(List<Workshop.UpdateInfo> items)
        {
            all = items;
            Text = Lang.S("检查更新");
            Theme.UseDpi(this);
            ClientSize = Dpi.Sz(760, 480);
            MinimumSize = Dpi.Sz(620, 400);
            Font = Theme.UI;
            BackColor = Theme.Bg;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            Theme.DressForm(this);
            Theme.BorderlessChrome(this, true);

            hint.Text = Lang.S("勾选要更新的 MOD，然后点「开始更新」。更新会覆盖原文件，分类和档位不变。");
            hint.Font = Theme.UISmall;
            hint.ForeColor = Theme.Ink3;
            hint.AutoEllipsis = true;
            Controls.Add(hint);

            lb.SetBounds(S(16), S(48), ClientSize.Width - S(32), ClientSize.Height - S(112));
            lb.CheckOnClick = true;
            lb.BorderStyle = BorderStyle.None;      // 系统 FixedSingle 在深色下是一圈发白的线
            lb.BackColor = Theme.Surface;
            lb.ForeColor = Theme.Ink;
            lb.Font = Theme.UI;
            foreach (Workshop.UpdateInfo u in items)
            {
                string name = (u.Item == null || u.Item.Title.Length == 0) ? (u.Item == null ? "" : u.Item.Id) : u.Item.Title;
                lb.Items.Add(name + "   ·   " + u.Why, true);
            }
            Controls.Add(lb);

            tglAll.Caption = Lang.S("全选");
            tglAll.SetBounds(S(16), ClientSize.Height - S(52), S(150), Theme.H);
            tglAll.Checked = true;
            tglAll.CheckedChanged += delegate
            {
                for (int i = 0; i < lb.Items.Count; i++) lb.SetItemChecked(i, tglAll.Checked);
            };
            Controls.Add(tglAll);

            go.Text = Lang.S("开始更新");
            go.Primary = true;
            go.SetBounds(ClientSize.Width - S(224), ClientSize.Height - S(52), S(112), Theme.H);
            go.Click += delegate { Accept(); };
            Controls.Add(go);

            no.Text = Lang.S("取消");
            no.SetBounds(ClientSize.Width - S(104), ClientSize.Height - S(52), S(92), Theme.H);
            no.DialogResult = DialogResult.Cancel;
            Controls.Add(no);
            CancelButton = no;
            AcceptButton = go;
            Resize += delegate { ApplyLayout(); };
            ApplyLayout();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ApplyLayout();
        }

        protected override void WndProc(ref Message m)
        {
            if (Theme.ResizeHit(this, ref m)) return;
            base.WndProc(ref m);
        }

        private void ApplyLayout()
        {
            if (lb == null || go == null) return;
            int W = ClientSize.Width, H = ClientSize.Height;
            int m = S(16), by = H - S(52);
            hint.SetBounds(m, S(42), Math.Max(S(120), W - 2 * m - S(44)), S(20));
            lb.SetBounds(m, S(68), Math.Max(S(200), W - 2 * m), Math.Max(S(120), H - S(132)));
            tglAll.SetBounds(m, by, S(150), Theme.H);
            no.SetBounds(W - m - S(92), by, S(92), Theme.H);
            go.SetBounds(W - m - S(112) - S(12) - S(112), by, S(112), Theme.H);
        }

        private void Accept()
        {
            Selected.Clear();
            for (int i = 0; i < all.Count && i < lb.Items.Count; i++)
                if (lb.GetItemChecked(i)) Selected.Add(all[i]);
            if (Selected.Count == 0)
            {
                MessageBox.Show(this, Lang.S("一个都没勾。"), Lang.S("检查更新"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
