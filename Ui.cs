using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Installer
{
    public partial class MainForm : Form
    {
        private string gameRoot = "";

        /// <summary>自检（--mainshot / --treeshot 等）时不要在 Show() 里抢用户的前台窗口。</summary>
        protected override bool ShowWithoutActivation
        {
            get { return Core.SelfTesting; }
        }
        private FlatButton btnLaunch, btnBases, btnSettings, btnInstall, btnCancel, btnClearSearch, btnRefreshLib;
        private FlatButton btnView;               // 顶部：方案总览
        private FlatButton btnWorkshop;           // 顶部：我的下载（快捷入口，开画廊的下载页）
        private readonly List<string> profileNames = new List<string>();
        private string selectedProfile = "";      // 空 = 没选方案（看当前勾选）
        // 最近套用/保存过的方案名（空=没套方案）：自检结果写回它
        private string appliedProfile = "";
        private Section gMod;
        private TextBox txtSearch;
        private Panel pnlSearch;                 // 搜索框外框（圆角 6、聚焦换主色边），里面才是 TextBox
        private Panel viewHost;                  // 右栏：方案树就嵌在这里
        private Panel ctxBar;                    // 上下文条 38px：面包屑 + 计数在左，方案操作在右
        private Label lblCtx;                    // 上下文条那行字（原来画在卡片标题上）
        private Action placeCtxBar;               // 上下文条内部的排位器（条宽变了就重排）
        private Rectangle chipUnmatch;                       // 上下文条右侧「未识别 N 个」的位置
        private bool chipUnmatchOn;                          // 「未识别 N 个」有没有内容可点
        private string unmatchedText = "";                   // 「未识别 N 个」胶囊上的字
        private int chipHover = -1;                          // 鼠标正停在哪个胶囊上（0 另存 / 1 套用 / 2 未识别 / -1 都没有）
        private bool langRestart;                // 设置里切了语言：关掉自己，让 Program 重建
        private readonly bool uiWasEn = Lang.IsEn;    // 这个窗口是用哪种语言建的：回来一比就知道要不要重建
        internal bool LangRestartRequested { get { return langRestart; } }
        internal void RequestLangRestart() { langRestart = true; }

        private LoadingPane lblLoading;          // 读取/重扫期间的加载占位（启动报步骤 / 重扫报细条），平时藏着
        private CatTree treeView;                // 方案树：按「能替换的东西」看，一个位置只留一个 MOD
        private Label lblStatus, lblConflict;
        private Panel statusBar;                 // 底部 24px 状态条：左「● 就绪」，右统计
        private string statusRight = "";          // 状态条右段统计（MOD 库存：个数 · 体积 · 上次装机时间）
        private Label lblBrand, lblBrandSub;                 // 顶栏品牌区：两行文字（点第二行进设置）
        private Label lblBrandMark;              // 顶栏品牌区：32×32 圆角徽标
        private Font brandMarkFont;              // 徽标上的「MOD」字号（按 DPI 放大一次，别在 Paint 里反复 new）
        private string statusBase = "", wsSuffix = "";   // 状态行正文 + 「工坊：离线」这类的常驻后缀
        // 2026-11-21：整条底栏撤掉（窗口底下那条"下巴"）。内容区一直长到窗口下沿，
        // 状态文字 + 刷新按钮并进右栏页脚那一行，不再单独占一条横带。
        private const int BottomBarH = 0;
        private const int StatusRowH = 24;   // 右栏页脚只留一行状态（刷新已挪到顶栏），越矮内容越长
        // 方案标记：当前选中的那套方案包含哪些文件，用来在列表里一眼看出「这条属不属于方案」
        private readonly HashSet<string> schemeKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private string schemeName = "";
        private ToolTip tips;
        private ProgressBar bar;
        private Label lblPre;                    // 装机前的常驻校验条（替代「点了才弹」的三道框）
        private readonly System.Windows.Forms.Timer preTimer = new System.Windows.Forms.Timer();  // 校验防抖
        private bool preOk = true;               // 上一次校验的结论；初值 true = 首次校验前不拦人（和旧行为一致）
        private bool closeWhenIdle;              // 装机中途请求退出：停在文件边界后再关窗口
        private bool forceClose;                 // 已经确认过一次退出，收盘时不要再弹确认
        private readonly HashSet<string> checkedKeys = new HashSet<string>();
        // 整组一个部件都不勾 = 这套不装（用户 2026-11-21 定）。也要记住，否则重开又回到默认部件。
        private readonly HashSet<string> noParts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // 展开了哪些套装（按 ModGroup.Key）：展开后每个 vpk 单独一行，可以只勾其中一个
        private readonly HashSet<string> expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private List<string> conflictMsgs = new List<string>();
        private readonly System.Windows.Forms.Timer searchTimer = new System.Windows.Forms.Timer();
        private volatile bool bgDone;            // RunBusy 的完成标志
        private int lastRespW, lastRespH = -1;   // 上一次重排用的窗口宽度（拖动时去重，少重排一半以上）
        private object bgResult;
        private Exception bgError;

        // 缩放窗口时闪/错位：整窗走系统合成（WS_EX_COMPOSITED）+ 双缓冲，
        // 子控件不再各自重绘；配合 ApplyResponsive 里的 SuspendLayout，拖动时只排一次
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x02000000;   // WS_EX_COMPOSITED
                return cp;
            }
        }

        public MainForm(string gameRootHint)
        {
            // 版本只写在 AssemblyInfo 里，标题跟着走，省得两处对不上。
            // Build 位为 0 的不显示（2.59.0.0 → v2.59），有修订号时才带上（2.59.1 → v2.59.1）。
            Version ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            string verText = ver.Major + "." + ver.Minor + (ver.Build > 0 ? "." + ver.Build : "");
            Text = "L4D2 MOD 管理工具  v" + verText;
            titleBase = Text;
            // 一开始就开够大：右栏要放下方案树（左边位置 + 右边候选），窄了列会挤成一团
            // 尺寸全部按设计值 × DPI 比例算：WorkingArea 是物理像素，设计值是 96dpi 下的数
            Theme.UseDpi(this);
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int w0 = Math.Min(Dpi.S(1440), Math.Max(Dpi.S(1120), wa.Width - Dpi.S(100)));
            int h0 = Math.Min(Dpi.S(940), Math.Max(Dpi.S(740), wa.Height - Dpi.S(80)));
            ClientSize = new Size(Math.Min(w0, wa.Width - Dpi.S(20)), Math.Min(h0, wa.Height - Dpi.S(20)));
            // 无边框窗口：系统标题栏在深色界面里永远是一块浅色、还比顶栏高，
            // 所以整窗自己画。拖拽/贴边/缩放/最大化都由下面的 WndProc 接管。
            FormBorderStyle = FormBorderStyle.None;
            Font = Theme.UI;
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw, true);   // 顶栏/底栏那两条线要跟着尺寸重画
            KeyPreview = true;
            StartPosition = FormStartPosition.CenterScreen;
            BuildUi();
            BuildCaption();

            if (gameRootHint != null && Core.TestGame(gameRootHint)) gameRoot = gameRootHint.Trim();
            else if (Core.TestGame(Core.Cfg.GameRoot)) gameRoot = Core.Cfg.GameRoot.Trim();
            // 都没配好也不在这里找：找游戏要遍历所有盘（含只读虚拟卷），放到 BeginInit 的后台线程做

            // 重活放到窗口显示之后做，避免启动干等；标题栏深浅要等窗口句柄存在
            Load += delegate
            {
                Theme.ApplyChrome(this);
                Native.AddShadow(Handle);          // 无边框窗口默认没投影，补一层 DWM 边距把它要回来
                // 表头、滚动条这些由系统绘制的部件，句柄一建好就要打招呼，
                // 拖到 Shown 有些情况下已经画过一帧了
                Theme.DeepNative(this);
                BeginInit();
            };
            Shown += delegate
            {
                Theme.ApplyChrome(this);
                Theme.DeepNative(this);
            };
            FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (forceClose) return;   // 已经问过一次了（装机停下后自动关），别再拦
                // 外部关闭（任务管理器 / 关机 / 别处发 WM_CLOSE）：不弹确认框，直接退。
                // 以前这里会弹一个"正在 X，要停下来退出吗"，没人点就一直挂着，进程退不掉（用户实测过）。
                if (e.CloseReason != CloseReason.UserClosing)
                {
                    Work.CancelRequested = true;
                    forceClose = true;
                    return;
                }
                // 长操作（装机/还原/导入）在跑时关窗口：后台线程随进程一起没，
                // 文件留在半路上，manifest 也没写，下次启动判断不出该不该重装。
                string busy = OpGuard.Current;
                if (busy != null)
                {
                    e.Cancel = true;
                    if (closeWhenIdle) return;
                    if (MessageBox.Show(this,
                        "正在" + busy + "，还没结束。\r\n\r\n要停下来退出吗？会停在当前文件边界，并保存已完成进度。",
                        "还没结束", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                        return;                         // 默认是「不关」，接着操作
                    Work.CancelRequested = true;
                    closeWhenIdle = true;
                    Core.Log("WARN", "用户在「" + busy + "」中途关窗口，已请求停止");
                    SetStatus("正在停止" + busy + " · 停在当前文件后自动退出");
                }
            };
        }

        private bool initializing = true;
        // 后台扫库进行中：ModList / Catalog.Groups 正被那个线程重建，
        // 这个时候 UI 线程再去枚举（冲突检查、重扫）必撞「集合已修改」。
        private volatile bool scanning;
        // 扫描期间又来的「扫完再做」的活：连下两个 MOD 时，第二个的自动启用不能被吞掉
        private Action afterScanQueue;
        // 启动时查到的新版本（设置页直接读它，不用再查一次）
        private UpdateInfo pendingUpdate;
        private Label lblUpdate;            // 搜索框正下方那行红字（有新版本才显示）
        private Label lblNotice;                    // 状态行右段：常驻提示（新版 / 离线 / 未识别数），不被临时消息覆盖
        private Label lblSchemeDiff;                // 方案行右侧：这套方案和当前勾选差几处（5 秒后自隐）
        private System.Windows.Forms.Timer diffTimer;   // 差异摘要的 5 秒自动消失
        private Label lblSearchCap;                 // 顶栏搜索框左边那两个字
        private Label lblSearchHint;                // 搜索框占位提示（覆盖层）
        private bool searchUiVisible, searchCapVisible;
        private OverviewForm overviewWindow;        // 方案总览的独立窗口
        private FlatButton btnScheme;               // 方案按钮（替代系统下拉）
        private Panel pnlScheme;                    // 方案弹层：每套一行，带覆盖数 / 正在用 / 有改动
        private System.Windows.Forms.Timer schemeWatch;
        private System.Windows.Forms.Timer schemeHover;   // 弹层里 × 的显隐：轮询鼠标位置（MouseLeave 会抢在点击前把 × 藏掉）
        private readonly List<Panel> schemeDelRows = new List<Panel>();
        private readonly List<Label> schemeDelBtns = new List<Label>();   // 点空白处自动收起弹层（Panel 拿不到全局鼠标，轮询一次按下状态最省事）
        private string titleBase = "";             // 窗口标题原文（有新版时在后面挂一句）
        private string pendingRoot;                 // 扫库期间用户选的新目录，扫完接着切
        // 扫库心跳：扫库期间每 5 秒往日志报一声、状态栏刷新一次秒数。
        // 「一直在加载」的时候，用户至少看得到程序还活着、进行到第几秒；
        // 日志里最后一个阶段计时 + 心跳秒数也能直接指出卡在哪一步。
        // 注意：Timer 必须活在 UI 线程（后台线程上建的 Timer 没有 Pump，永远不会响）。
        private System.Windows.Forms.Timer scanWatch;
        private int scanWatchSec;
        // 扫库看门狗（2026-12-04）：下载完成后那次自动重扫，后台几十毫秒就扫完了，
        // 界面却一直停在「正在扫库… 160 s」——收尾只靠一次 BeginInvoke，那一下丢了就再没人复位。
        // 现在 UI 侧自己盯：线程报完成号就收尾；超过 ScanTimeoutMs 还没报就判定卡住、强制复位。
        private int scanSeq;                 // 每开扫 +1
        private volatile int scanDoneSeq;    // 后台线程扫完写进来的完成号
        private volatile int scanStartedSeq; // 后台线程真正开始扫时写的「已开始」号
        private int scanStartTick;
        private Action scanFinish;           // 扫完要在 UI 线程补做的刷新（null = 只复位）
        private System.Windows.Forms.Timer scanGuard;
        private bool scanSlow;               // 看门狗判定「很慢」：心跳文案改成实话说，别再假装正常
        internal int ScanTimeoutMs = 45000;  // 自检会临时改小；实测 45 个 vpk 扫完只要 163 ms，45 秒还不报完成就是真出事

        private void StartScanWatch()
        {
            SafeInvoke(delegate
            {
                if (scanWatch == null)
                {
                    scanWatch = new System.Windows.Forms.Timer();
                    scanWatch.Interval = 5000;
                    scanWatch.Tick += delegate
                    {
                        if (!scanning) { scanWatch.Stop(); if (lblStatus.Text.StartsWith("正在扫库")) SetStatus("就绪"); return; }
                        scanWatchSec += 5;
                        Core.Log("INFO", "扫库心跳: " + scanWatchSec + " s");
                        if (scanWatchSec == 30)
                            Core.Log("WARN", "扫库超过 30 s 还没结束，明显不对劲；对照上面的阶段计时找卡点");
                        lblStatus.Text = (scanSlow ? "扫库很慢，还在后台跑… " : "正在扫库… ") + scanWatchSec + " s";
                        // 兜底：连心跳都跑到 120 s 了，就别再装作「正在扫库」，直接告诉用户去重开程序。
                        if (scanWatchSec * 1000 >= 120000)
                        {
                            Core.Log("WARN", "扫库心跳到了 " + scanWatchSec + " s，判定卡死（阶段=" + (Core.Phase ?? "") + "）");
                            scanWatch.Stop();
                            SetBusy(false);
                            SetStatus("扫库卡住了，请重开程序（详情看日志）");
                        }
                    };
                }
                scanWatchSec = 0;
                scanSlow = false;
                scanWatch.Start();
            });
        }

        internal bool Ready { get { return !initializing; } }

        // ---- 扫库看门狗 ----
        /// <summary>开一次扫库的盯人计时（必须在 UI 线程调用）。finish = 真扫完后要补的刷新，可为 null。</summary>
        private void StartScanGuard(Action finish)
        {
            scanSeq++;
            scanDoneSeq = 0;
            scanStartedSeq = 0;
            scanStartTick = Environment.TickCount;
            scanFinish = finish;
            if (scanGuard == null)
            {
                scanGuard = new System.Windows.Forms.Timer();
                scanGuard.Interval = 250;
                scanGuard.Tick += delegate { TickScanGuard(); };
            }
            scanGuard.Start();
        }

        private void TickScanGuard()
        {
            if (scanGuard == null) return;
            if (scanDoneSeq == scanSeq)
            {
                scanGuard.Stop();
                EndScanUi();
                return;
            }
            int ms = Environment.TickCount - scanStartTick;
            if (ms < 0) ms = 0;
            // 12-04 的真实现场：ScanMods 早就返回了（阶段=空），只是「报完成」那一步丢了。
            // 扫库在跑的时候 Core.ScanInProgress=true，跑完自己会落回 false —— 看到它落回来就直接收尾，
            // 不用等 45 秒，也不用让用户重开程序。
            if (scanStartedSeq == scanSeq && ms >= 1000 && !Core.ScanInProgress)
            {
                // 扫库线程已经把 ScanMods 跑完（Core.ScanInProgress 落回 false）却没写完成号 —— 12-04 的真实现场。
                // 这种不用等 45 秒：1 秒后确认一次就收尾，用户看到的是「闪一下就刷新」。
                scanGuard.Stop();
                Core.Log("WARN", "扫库看门狗：后台已扫完（Core.ScanInProgress=false）却没收到完成号，按完成收尾");
                EndScanUi();
                return;
            }
            if (ms < ScanTimeoutMs) return;
            scanGuard.Stop();
            // 卡住时只收进度条，闸门（scanning）保持关闭：
            // 后台可能还在写 ModList / Groups，这时候放开闸门让界面去读，会从「卡」变成「集合已修改」的真崩溃。
            Core.Log("WARN", "扫库看门狗：" + ScanTimeoutMs + " ms 还没完成号（阶段=" + (Core.Phase ?? "") + "），先收起进度条；闸门保持关闭，避免后台还在写时界面去读");
            scanSlow = true;                              // 心跳接着跑，只是文案改成「很慢」，别再显示得像一切正常
            SetBusy(false);
            SetStatus("扫库很慢，还在后台跑；等不下去就重开程序");
        }

        /// <summary>扫库真跑完了：闸门 / 忙碌条 / 状态行一起复位，再补做刷新。卡死路径不走这里。</summary>
        private void EndScanUi()
        {
            Action f = scanFinish;
            scanFinish = null;
            scanning = false;
            if (scanWatch != null) scanWatch.Stop();
            SetBusy(false);
            SetStatus("就绪");
            if (f == null) return;
            try { f(); }
            catch (Exception ex) { Core.Log("FAIL", "扫库后收尾失败: " + ex.Message); }
        }

        private void BeginInit()
        {
            lblStatus.Text = Core.IsLocal ? "正在扫描游戏目录…" : "正在读取 U 盘…";
            ShowLoading(Core.IsLocal ? "正在扫描游戏目录…" : "正在读取 U 盘上的 MOD 库…",
                "第一次启动或刚更新完可能要等几秒，别急着关", true);
            bool needFind = !Core.TestGame(gameRoot);
            System.Threading.Thread th = new System.Threading.Thread(delegate()
            {
                try
                {
                    bool packOk;
                    System.Diagnostics.Stopwatch __sw = System.Diagnostics.Stopwatch.StartNew();
                    List<string> packs = Core.CheckPackages(out packOk);
                    Core.Log("INFO", "启动计时: 包检查 " + __sw.ElapsedMilliseconds + " ms");
                    __sw.Restart();
                    // 先找游戏再扫库：游戏 addons 里的已装 MOD 是扫描范围的一部分，
                    // 第一次在别的电脑上打开也得第一时间认出来，不能等下次启动
                    string found = null;
                    if (needFind)
                    {
                        List<string> g = Core.FindGames();
                        if (g.Count > 0) found = g[0];
                        Core.Log("INFO", "启动计时: 找游戏 " + __sw.ElapsedMilliseconds + " ms（找到 " + g.Count + " 个）");
                        __sw.Restart();
                    }
                    // 自动找到游戏时，先把唯一的权威目录写回配置，再扫描。
                    // 否则 ScanMods 还在读旧目录，界面却显示新路径，已装状态会张冠李戴。
                    if (found != null)
                    {
                        Core.Cfg.GameRoot = found;
                        Core.SaveConfig();
                    }
                    scanning = true;
                    StartScanWatch();
                    Core.ScanMods();
                    Core.Log("INFO", "启动计时: 扫库 " + __sw.ElapsedMilliseconds + " ms（" + Core.ModList.Count + " 个）");

                    SafeInvoke(delegate
                    {
                        System.Diagnostics.Stopwatch __sw2 = System.Diagnostics.Stopwatch.StartNew();
                        if (found != null) { gameRoot = found; Core.Log("INFO", "自动找到游戏: " + found); }
                        else if (!Core.TestGame(gameRoot)) Core.Log("WARN", "没自动找到游戏，去设置里指定游戏目录");
                        ApplyConfig();
                        FillProfiles(null);
                        // 换机器第一屏：配置里一条勾选都对不上（U 盘带来的配置在别的电脑上没有同样的库），
                        // 就按游戏 addons + addonlist.txt 回填 —— 不能让 63 个已装的 MOD 显示成一排没勾。
                        // 启动就该对齐一次：刚扫完库，把勾选按游戏里实际开着的来。
                        // 以前只在「一条勾选都没有」时才回填，改完没保存的情况会显示旧状态。
                        if (Core.Cfg.AutoSync) SeedChecksFromGame(true);
                        Core.Log("INFO", "启动计时: 填充列表 " + __sw2.ElapsedMilliseconds + " ms");
                        __sw2.Restart();
                        RefreshConflicts(false);          // 启动只做内存里的同名/同大小判断
                        Core.Log("INFO", "启动计时: 冲突检查 " + __sw2.ElapsedMilliseconds + " ms");
                        scanning = false;
                        initializing = false;
                        ShowPackStatus(packs, packOk);
                        HideLoading();                     // 数据到了，撤占位
                        // 扫库期间用户选过目录：现在安全了，接着切
                        if (pendingRoot != null) { string pr = pendingRoot; pendingRoot = null; SwitchGameRoot(pr, "补切（扫库完成）"); }
                        ShowTree();                        // 启动第一屏是方案树；桌面要点按钮才开
                        FlushAfterScan();                  // 启动扫库期间排队的活（连下两个 MOD 的第二个）
                        StartUpdateCheck();                // 后台查一次新版本，只改状态行，不打扰
                        ProbeWritable(gameRoot.Trim());  // 后台探一次可写性，校验条才有话说
                        QueuePrecheck();
                    });
                }
                catch (Exception ex)
                {
                    Core.Log("FAIL", "初始化失败: " + ex.Message);
                    SafeInvoke(delegate
                    {
                        // 不能一直转圈：给一个明确的终态，并指下一步怎么做
                        if (lblLoading != null)
                            lblLoading.ShowMessage("读取失败", "详见日志；可以点「自动找」或切一下工作模式重试");
                        SetStatus("读取失败：详见日志");
                    });
                }

                // 扫完再补「游戏里显示的名字」：老缓存里没有这一列，压缩包里的包还得解包才读得到。
                // 放后台慢慢来，一次只读一个包，有人装机时自动让开。自检不跑，免得把套件拖成几分钟。
                if (!Core.SelfTesting) StartTitleBackfill();
            });
            th.IsBackground = true;
            th.Start();
        }

        /// <summary>
        /// 后台补包内标题（addoninfo 里的 addonTitle）。补到的会写进识别缓存，
        /// 下次启动直接命中，不用再解一遍包。失败无所谓 —— 没有标题就退回显示文件名。
        /// </summary>
        private void StartTitleBackfill()
        {
            System.Threading.Thread th = new System.Threading.Thread(delegate()
            {
                try
                {
                    int n = ModIdentify.FillMissingTitles(Core.ModList, delegate(int i, int total)
                    {
                        if (i == 1 || i % 25 == 0) Core.Log("INFO", "补包内标题 " + i + "/" + total);
                    });
                    if (n > 0) Core.Log("OK", "包内标题补齐 " + n + " 条（游戏里显示的名字，已写进识别缓存）");
                }
                catch (Exception ex) { Core.Log("WARN", "补包内标题失败: " + ex.Message); }
            });
            th.IsBackground = true;
            th.Priority = System.Threading.ThreadPriority.BelowNormal;
            th.Start();
        }

        // 包不齐就直接顶到状态栏上，不用等装到一半才发现
        private void ShowPackStatus(List<string> packs, bool packOk)
        {
            if (packOk)
            {
                // 包补齐了（比如在设置里指对了组件包目录）：把我们自己取消的那几项还原回去。
                // 只还原「当初是程序取消的」，用户手动取消的不动。
                if (autoUnchecked.Count > 0)
                {
                    foreach (string name in autoUnchecked)
                    {
                        CheckBox c = ComponentBox(name);
                        if (c != null) c.Checked = true;
                    }
                    Core.Log("INFO", "组件包已补齐，恢复勾选：" + string.Join("、", new List<string>(autoUnchecked).ToArray()));
                    autoUnchecked.Clear();
                }
                packMiss = null;
                SetPackIdleStatus();
                return;
            }

            // 关键不是那句警告，是左栏那些勾：包根本没附带时，勾着它们 = 告诉新手「这些是必须装的」，
            // 他一点「开始装」就换来一片 FAIL，然后认定软件坏了。缺的组件自动取消勾选，
            // 但不置灰 —— 用户自己补齐包之后还能手动勾回来。
            foreach (string l in packs)
            {
                int cut = l.IndexOf("缺", StringComparison.Ordinal);
                if (cut < 0) continue;
                string name = l.Substring(0, cut).Trim();
                CheckBox c = ComponentBox(name);
                if (c != null && c.Checked) { c.Checked = false; autoUnchecked.Add(name); }
            }

            List<string> miss = new List<string>();
            foreach (string l in packs)
            {
                if (l.IndexOf("缺", StringComparison.Ordinal) >= 0) miss.Add(l.Substring(0, l.IndexOf("缺", StringComparison.Ordinal)).Trim());
            }
            packMiss = miss;
            SetPackIdleStatus();
            Core.Log("INFO", "增强包未附带：" + string.Join("、", miss.ToArray()) + "，已自动取消对应勾选");
        }

        /// <summary>缺了哪些增强包（状态栏文案要用）。</summary>
        private List<string> packMiss;
        /// <summary>被程序自动取消勾选的组件名（包补齐后要还原，用户手动取消的不算）。</summary>
        private readonly HashSet<string> autoUnchecked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>状态栏现在显示的是「库里还没有 MOD」那句引导。有内容之后要换掉，不能一直挂着。</summary>
        private bool emptyStatusShown;

        /// <summary>
        /// 状态栏那句「现在是什么状态」。优先级：空库（最该说的是 MOD 从哪来）＞ 缺增强包 ＞ 就绪。
        /// 空库优先，是因为新人第一次打开时这两件事同时成立，而「缺 5 个增强包」只会让他以为软件坏了。
        /// </summary>
        private static bool updateCheckedOnce;

        /// <summary>启动后后台查一次工坊更新（失败静默）；状态栏那句"有更新 N"靠它刷新。</summary>
        private void KickUpdateCheck()
        {
            if (updateCheckedOnce) return;
            updateCheckedOnce = true;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    System.Threading.Thread.Sleep(3000);          // 先把启动那条路跑完
                    List<Workshop.UpdateInfo> list = Workshop.CheckUpdates(null);
                    if (list == null || list.Count == 0) return;
                    Core.Log("INFO", "后台更新检查：" + list.Count + " 个 MOD 有新版");
                    try { BeginInvoke(new Action(delegate { try { SetPackIdleStatus(); } catch { } })); } catch { }
                }
                catch (Exception ex) { try { Core.Log("WARN", "后台更新检查失败（不影响使用）: " + ex.Message); } catch { } }
            });
        }

        private void SetPackIdleStatus()
        {
            KickUpdateCheck();
            if (Core.ModList.Count == 0)
            {
                lblStatus.ForeColor = Theme.Ink3;
                lblStatus.Text = Lang.S("库里还没有 MOD：点右上「工坊」搜索下载，或把 .vpk 所在文件夹设成 MOD 主库");
                emptyStatusShown = true;
                return;
            }
            emptyStatusShown = false;
            if (packMiss != null && packMiss.Count > 0)
            {
                lblStatus.ForeColor = Theme.Ink3;
                // 不用「U 盘包不齐」：单人下载 exe 的人根本没有 U 盘，这四个字对他只是无意义的告警
                lblStatus.Text = Lang.F("增强包未附带：{0}（只装 MOD 不受影响，缺的已自动取消勾选）", string.Join("、", packMiss.ToArray()));
                return;
            }
            // 空闲时顺带报一句状态跟踪的结论：几个缺件、几个有更新（2026-11-30）
            int bad = 0, upd = 0;
            try
            {
                foreach (ModItem m in Core.ModList)
                {
                    if (m == null || string.IsNullOrEmpty(m.WorkshopId)) continue;
                    WsState.Info st = WsState.Of(m.WorkshopId);
                    if (st.State == WsState.Broken) bad++;
                    else if (st.State == WsState.HasUpdate) upd++;
                }
            }
            catch { }
            if (bad > 0 || upd > 0)
            {
                lblStatus.Text = Lang.F("⚠ 缺件 {0} · 有更新 {1}", bad, upd);
                lblStatus.ForeColor = bad > 0 ? Theme.Accent : Theme.Warn;
                return;
            }
            lblStatus.Text = "";
            lblStatus.ForeColor = Theme.Ink2;
        }

        /// <summary>组件名 → 左栏对应的勾选框。</summary>
        private CheckBox ComponentBox(string name)
        {
            if (name == null) return null;
            return null;
        }

        /// <summary>
        /// 顶栏 / 底栏各一条分界线，再在顶栏下面压 3px 递减阴影。
        /// 以前上下两条和内容同色，整窗像一张大平板；有了这两条，标题栏和操作栏才"浮"出来。
        /// 不铺底色是有意的：按钮按 Parent.BackColor 清屏，铺了底会在按钮位置挖出色块。
        /// </summary>
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            int W = ClientSize.Width, H = ClientSize.Height;
            int top = Dpi.S(56);

            using (Pen pen = new Pen(Theme.Line)) g.DrawLine(pen, 0, top - 1, W, top - 1);
            for (int i = 0; i < 3; i++)
            {
                int a = 30 - i * 9;
                if (a <= 0) break;
                using (Pen p2 = new Pen(Color.FromArgb(a, 0, 0, 0))) g.DrawLine(p2, 0, top + i, W, top + i);
            }

            // 底栏已撤（BottomBarH 恒为 0），这条横线不画了：以前留着 if (BottomBarH > 0) 的分支，
            // 编译器一直报「无法访问的代码」。真要恢复底栏，连这段和 BottomBarH 一起改。
        }

        private void BuildUi()
        {
            BackColor = Theme.Bg;
            tips = new ToolTip();
            tips.AutoPopDelay = 15000;
            tips.InitialDelay = 400;
            tips.ReshowDelay = 100;

            int W = ClientSize.Width;
            int CH = ClientSize.Height;                        // 布局按实际客户区算，别再写死 700 时代的坐标
            int rightX = Theme.M;               // 左栏撤掉：右栏直接顶到左边距
            int rightW = W - 2 * Theme.M;

            // ---- 顶部：徽标 + 两行品牌 + 工具 + 主操作 ----
            // 2026-11-25：按设计稿把顶栏左边改成「32×32 圆角徽标 + 两行字」。
            // 第一行产品名（13.5px 粗体），第二行「Left 4 Dead 2 · N 个已装」（11.5px 辅助色）。
            // 游戏目录不再占这一行（改成第二行的悬停提示），但「点第二行进设置」的老入口保留；
            // 版本号也挪到第二行末尾 —— 系统标题栏早就撤了，界面上得有地方看版本。
            brandMarkFont = new Font("Microsoft YaHei UI", Dpi.Scaled ? 8F * Dpi.Factor : 8F,
                FontStyle.Bold, GraphicsUnit.Point);
            lblBrandMark = new Label();
            lblBrandMark.BackColor = Color.Transparent;
            lblBrandMark.SetBounds(Theme.M, 12, 32, 32);
            lblBrandMark.Paint += PaintBrandMark;
            Controls.Add(lblBrandMark);

            lblBrand = new Label();
            lblBrand.Text = Lang.S("L4D2 MOD 管理器");
            lblBrand.Font = Theme.UIBold;           // 13.5px 粗体
            lblBrand.ForeColor = Theme.Ink;
            lblBrand.BackColor = Color.Transparent;
            lblBrand.AutoEllipsis = true;      // 窄窗口下宁可省略，也不要硬裁一半
            lblBrand.SetBounds(Theme.M + 42, 8, 340, 20);
            Controls.Add(lblBrand);

            lblBrandSub = new Label();
            lblBrandSub.Font = Theme.UISmall;       // 11.5px
            lblBrandSub.ForeColor = Theme.Ink3;
            lblBrandSub.BackColor = Color.Transparent;
            lblBrandSub.AutoEllipsis = true;
            lblBrandSub.Cursor = Cursors.Hand;
            lblBrandSub.SetBounds(Theme.M + 42, 29, 380, 16);
            lblBrandSub.Click += delegate { ShowSettings(); };
            tips.SetToolTip(lblBrandSub, Lang.S("点这里进设置：改游戏目录（可以自动找，也可以浏览…）。"));
            Controls.Add(lblBrandSub);

            const int findW = 32;
            const int settingsW = 32;
            const int viewW = 32;       // 总览（图标 + 文字）（原「方案管理」，四个字在 1080 宽下太占地方）
            const int wsW = 32;         // 工坊导入
            const int installW = 124;   // 「工坊」：主操作上顶栏最右（构造期给初值，宽窗下由 ApplyResponsive 按文字量放宽）
            const int refreshW = 32;    // 「刷新」：常驻顶栏，和主操作同一排
            const int topGap = 8;
            // 顶栏分三组：启动项·工坊（对象操作）| 总览·设置·刷新（视图与状态）| 主操作
            const int groupGap = 12;
            int capX = CapStartX(W);
            int installX = capX - Dpi.S(16) - installW;
            int refreshX = installX - groupGap - refreshW;
            int settingsX = refreshX - groupGap - settingsW;
            int viewX = settingsX - groupGap - viewW;
            int wsX = viewX - groupGap - wsW;
            int findX = wsX - topGap - findW;
            btnLaunch = new FlatButton(); btnLaunch.Plain = true; btnLaunch.Icon = "ui-bolt"; btnLaunch.Text = ""; btnLaunch.SetBounds(findX, 12, findW, Theme.H);
            btnLaunch.AccessibleName = "启动项组合";
            // 前置底座：不进分类树，像启动项一样单独一个窗口（2026-12-02 用户定）
            btnBases = new FlatButton(); btnBases.Plain = true; btnBases.Icon = "ui-stack"; btnBases.Text = "";
            btnBases.SetBounds(findX - topGap - 32, 12, 32, Theme.H);
            btnBases.AccessibleName = "前置底座";
            btnBases.Click += delegate { using (BaseCatalogForm f = new BaseCatalogForm(this)) f.ShowDialog(this); };
            tips.SetToolTip(btnBases, "前置底座：给别的 MOD 垫底的东西（表情 / 动作 / 粒子 / 音效 / 脚本 / 框架）。\r\n这些东西不进分类树，装不装自己决定。");
            Controls.Add(btnBases);
            btnLaunch.Click += delegate { using (LaunchCatalogForm f = new LaunchCatalogForm()) f.ShowDialog(this); };
            tips.SetToolTip(btnLaunch, "自己组合启动项：勾要用的开关，一键复制组合，去 Steam 里粘。\r\n找游戏目录仍在「设置」里（自动找 / 浏览…）。");
            Controls.Add(btnLaunch);
            // 2026-12-02：这颗图标原来开「从创意工坊导入」，改成「我的下载」快捷入口 ——
            // 主按钮回到「安装这套方案」后，下载进度需要一个一眼能看到的地方。
            btnWorkshop = new FlatButton(); btnWorkshop.Plain = true; btnWorkshop.Icon = "ui-shop"; btnWorkshop.Text = "";
            btnWorkshop.SetBounds(wsX, 12, wsW, Theme.H);
            btnWorkshop.AccessibleName = "我的下载";
            btnWorkshop.Click += delegate { OpenWorkshop(true); };
            tips.SetToolTip(btnWorkshop, "我的下载：正在下、下完了、下失败的 MOD 都在这儿。\r\n"
                + "点一下直接开工坊窗口的「我的下载」页；要搜新 MOD 走同一窗口的「创意工坊」页签。");
            Controls.Add(btnWorkshop);

            btnSettings = new FlatButton(); btnSettings.Plain = true; btnSettings.Icon = "ui-tune"; btnSettings.Text = "";
            btnSettings.SetBounds(settingsX, 12, settingsW, Theme.H);
            btnSettings.AccessibleName = "打开设置";
            btnSettings.Click += delegate
            {
                ShowSettings();
                // 语言在设置里当场落配置，但界面要重建才会变。
                // 两条判据一起看：设置里主动打了标记，或设置回来后语言已经和建窗时不一样 ——
                // 后者兜住「改完点取消 / 标记没打上」的情况，用户不用自己重开。
                if (langRestart || Lang.IsEn != uiWasEn)
                {
                    // 以前这里是 Close()，指望 Program 的循环重建主窗口 —— 实测那条路没走通，
                    // 用户看到的是「关掉设置，整个程序也关了」。改成自己重启一个新进程：
                    // 配置已经落盘，新进程起来就是新语言，比原地重建稳。
                    langRestart = false;
                    try
                    {
                        Core.Cfg.Lang = Lang.IsEn ? Lang.EN : Lang.ZH;
                        Core.SaveConfig();
                        System.Diagnostics.Process.Start(Application.ExecutablePath);
                    }
                    catch (Exception ex) { Core.Log("WARN", "语言切换重启失败: " + ex.Message); }
                    Application.Exit();
                }
            };
            tips.SetToolTip(btnSettings, Lang.S("工作模式、动效、MOD 库目录，以及配置和日志位置。"));
            Controls.Add(btnSettings);

            // 总览 / 方案树：同一份数据的两种看法，按钮上写的是「点了会去哪种」
            btnView = new FlatButton(); btnView.Plain = true; btnView.Icon = "ui-grid"; btnView.Text = "";
            btnView.SetBounds(viewX, 12, viewW, Theme.H);
            btnView.Click += delegate
            {
                // 方案总览改成独立窗口：以前是盖在主界面上的整块看板，用户嫌「糊在原窗口上」。
                if (overviewWindow != null && !overviewWindow.IsDisposed)
                {
                    overviewWindow.RefreshPicks();   // 已经开着：先按当前树重读一遍，再把它调到前台
                    overviewWindow.Activate();
                    return;
                }
                overviewWindow = new OverviewForm(this);
                overviewWindow.FormClosed += delegate { overviewWindow = null; };
                overviewWindow.Show(this);
            };
            tips.SetToolTip(btnView, Lang.S("方案总览：这套里每个位置装的是哪个 MOD，一眼看完。\r\n左边点大类，右边列这个类的位置和已装的 MOD；没装的灰着，库里没有的空心点。\r\n点开关直接开/关，点名字就地换 MOD，拖大类改顺序；点一行回方案树改那个位置。再点一下回到方案树。"));
            Controls.Add(btnView);

            // ---- 右栏：MOD 库 ----
            // 只有一屏：方案树。左边是「能替换的东西」的位置，右边是它的候选。
            // 不另开窗口，勾选、搜索、方案下拉始终在视线里，关窗口把进程留在后台这种事也不会再发生。
            // 卡片不能长到窗口最下沿：底部还有一行状态（就绪 / 游戏目录 · N 个 MOD），
            // 以前卡片底边压在状态行上，卡片最底下那条黄色冲突提示被状态行盖掉一半，
            // 看着就是「就绪上面挂了半截黄字」（用户 2026-11-24 反馈）。
            int modH = CH - 56 - BottomBarH - StatusRowH - 8;
            Section gm = new Section();
            gm.Caption = ""; gm.SetBounds(rightX, 56 + 38, rightW, modH - 38); Controls.Add(gm);
            // 契约 v1：顶栏 56 + 上下文条 38 两层。以前这里是「卡片标题」+「另存/套用/未识别」两排，
            // 内容被压到 y=70 才开始；并成一条 38 的之后内容正好落在 94（和预览稿同一高度）。
            ctxBar = new Panel();
            ctxBar.BackColor = Theme.Surface;
            ctxBar.SetBounds(rightX, 56, rightW, Dpi.S(38));
            ctxBar.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            ctxBar.Paint += delegate(object sp2, PaintEventArgs ep2)
            {
                using (Pen pen2 = new Pen(Theme.Line))
                    ep2.Graphics.DrawLine(pen2, 0, ctxBar.Height - 1, ctxBar.Width, ctxBar.Height - 1);
                // 2026-12-04 用户定：另存 / 套用两颗胶囊删掉（两个动作在方案弹层里都有入口），
                // 这条右边只剩「未识别 N 个」这个提示型条目。
                CtxChipLink(ep2.Graphics, chipUnmatch, !chipUnmatchOn, unmatchedText, chipHover == 0);
            };
            ctxBar.MouseUp += delegate(object sp3, MouseEventArgs me3)
            {
                if (me3.Button != MouseButtons.Left) return;
                if (chipUnmatchOn && chipUnmatch.Contains(me3.Location) && treeView != null) treeView.SelectUnmatched();
            };
            // 胶囊是画上去的，没有子控件可挂事件：鼠标在条上动，自己算落在哪个胶囊里
            ctxBar.MouseMove += delegate(object sp4, MouseEventArgs me4) { SetChipHover(ChipAt(me4.Location)); };
            ctxBar.MouseLeave += delegate { SetChipHover(-1); };
            Controls.Add(ctxBar);
            lblCtx = new Label();
            lblCtx.AutoEllipsis = true;
            lblCtx.Font = Theme.UIBold;
            lblCtx.Cursor = Cursors.Default;     // 别继承条上的手型：手型只给胶囊
            lblCtx.ForeColor = Theme.Ink;
            lblCtx.BackColor = Theme.Surface;
            lblCtx.TextAlign = ContentAlignment.MiddleLeft;
            ctxBar.Controls.Add(lblCtx);

            Label l8 = new Label(); l8.Text = Lang.S("方案"); l8.Visible = false; l8.SetBounds(12, 34, 34, 20); Theme.Dress(l8); gm.Controls.Add(l8);

            btnScheme = new FlatButton(); btnScheme.Soft = true;
            btnScheme.Text = Lang.S("当前选择") + " ▾";
            btnScheme.SetBounds(50, 30, 168, Theme.H);
            btnScheme.Click += delegate { ToggleSchemeMenu(); };
            tips.SetToolTip(btnScheme, "切换方案：弹层里每套都写着覆盖了几个位置、几个 MOD，\r\n带 ● 的是正在用的，带 * 的是和当前勾选不一致的。");
            Controls.Add(btnScheme);

            pnlScheme = new Panel();
            pnlScheme.SetBounds(50, 58, 300, 200);
            pnlScheme.BackColor = Theme.Surface;
            pnlScheme.BorderStyle = BorderStyle.None;      // 原生 FixedSingle 是浅色线，深色下像一道白框
            pnlScheme.Paint += delegate(object sp, PaintEventArgs ep)
            {
                using (Pen p = new Pen(Theme.CardEdge))
                    ep.Graphics.DrawRectangle(p, 0, 0, pnlScheme.Width - 1, pnlScheme.Height - 1);
            };
            pnlScheme.Visible = false;
            Controls.Add(pnlScheme);
            placeCtxBar = delegate
            {
                int bx = ctxBar.Width - Dpi.S(12);
                if (chipUnmatchOn)
                {
                    int wUn = Dpi.S(Theme.FitW(unmatchedText, Theme.UI, 92, 30));   // 30 = 左侧红点 20 + 右边距 10
                    chipUnmatch = new Rectangle(bx - wUn, Dpi.S(3), wUn, Theme.H);
                    bx -= wUn + Dpi.S(6);
                }
                else chipUnmatch = Rectangle.Empty;
                // 方案差异摘要（原来压在预览图上的那行小字）搬到这里：只在显示时才占宽度，
                // 平时整条还给标题，免得「枪械>步枪>AK-47」被挤成省略号。
                if (lblSchemeDiff != null)
                {
                    int wDiff = Dpi.S(320);
                    lblSchemeDiff.SetBounds(bx - wDiff, Dpi.S(9), wDiff, Dpi.S(20));
                    if (lblSchemeDiff.Visible) bx -= wDiff + Dpi.S(10);
                }
                lblCtx.SetBounds(Dpi.S(16), 0, Math.Max(Dpi.S(120), bx - Dpi.S(16)), Dpi.S(38));
                // 黄色提示条要让开这三个胶囊：以前它按「这行右半边是空的」摆，正好压在
                // 另存/套用/未识别 上（2026-11-27 用户截图实锤）。这里跟着胶囊的实际位置排。
                if (lblConflict != null)
                {
                    lblConflict.SetBounds(ctxBar.Left + bx - Dpi.S(10) - Dpi.S(316), ctxBar.Top + Dpi.S(10), Dpi.S(316), Dpi.S(18));
                    lblConflict.TextAlign = ContentAlignment.MiddleRight;
                }
                if (!chipUnmatchOn && chipHover == 0) chipHover = -1;   // 「未识别」藏起来了，别留着它的悬停态
                ctxBar.Invalidate();
            };
            ctxBar.Resize += delegate { if (placeCtxBar != null) placeCtxBar(); };
            placeCtxBar();

            // 方案差异摘要挪到卡片标题行右端：它说的是「这套方案套下去会变什么」，
            // 跟标题同排比挤在按钮右边更好读，也把整行让给搜索框。
            lblSchemeDiff = new Label();
            lblSchemeDiff.SetBounds(0, Dpi.S(9), Dpi.S(320), Dpi.S(20));   // 位置由 placeCtxBar 按右侧让位算
            lblSchemeDiff.Font = Theme.UISmall;
            lblSchemeDiff.ForeColor = Theme.Ink3;
            lblSchemeDiff.AutoEllipsis = true;
            lblSchemeDiff.TextAlign = ContentAlignment.MiddleRight;
            lblSchemeDiff.Text = "";
            // 空着的时候也要藏起来：它铺的是不透明底色，压在详情栏预览图顶上就是一条 20px 的暗带
            lblSchemeDiff.Visible = false;
            ctxBar.Controls.Add(lblSchemeDiff);
            lblSchemeDiff.BringToFront();

            // 2026-12-04 用户定：这行字只当「刚切完方案」的回执，5 秒自己消失；
            // 以前它压在预览图顶上、一直不消失，把图挡掉一条。
            diffTimer = new System.Windows.Forms.Timer();
            diffTimer.Interval = 5000;
            diffTimer.Tick += delegate
            {
                diffTimer.Stop();
                if (lblSchemeDiff != null) { lblSchemeDiff.Visible = false; if (placeCtxBar != null) placeCtxBar(); }
            };

            // 搜索并进方案行：以前「方案」「搜索」各占一行，加上顶栏和卡片标题，
            // 树上面堆了四层横条。合成一行后树整整多出 48px 高度。
            Label l9 = lblSearchCap = new Label(); l9.Visible = false; l9.SetBounds(472, 36, 34, 20); Theme.Dress(l9); Controls.Add(l9);
            // 2026-12-02 用户反馈「搜索框总是偏小、和文字尺寸不匹配」：
            // 根因是 TextBox 自己那圈边（Theme.Dress 的 EdgeHook）画在控件矩形上，
            // 单行 TextBox 的文字又贴顶，32 高的框里字只占上半截，看着又小又不居中对齐。
            // 改法：外框交给一个 32 高的自绘面板（圆角 6、聚焦换主色边），
            // 里面放一个 24 高、去掉边框的 TextBox，上下各留 4px，字就真正居中了。
            pnlSearch = new Panel();
            pnlSearch.BackColor = Theme.Surface;
            pnlSearch.Paint += delegate(object s, PaintEventArgs ep)
            {
                Graphics g2 = ep.Graphics;
                g2.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                bool hot = txtSearch != null && txtSearch.Focused;
                Rectangle rr = new Rectangle(0, 0, Math.Max(1, pnlSearch.Width - 1), Math.Max(1, pnlSearch.Height - 1));
                using (System.Drawing.Drawing2D.GraphicsPath gp = Theme.Round(rr, Dpi.S(6)))
                {
                    using (SolidBrush b2 = new SolidBrush(Theme.Surface)) g2.FillPath(b2, gp);
                    using (Pen p2 = new Pen(hot ? Theme.InputEdge : Theme.InputEdgeIdle)) g2.DrawPath(p2, gp);
                }
            };
            Controls.Add(pnlSearch);

            // 2026-12-04（用户定）：更新提示从状态行/标题栏搬到搜索框正下方，红字常驻；
            // 状态行那条会被装 MOD、扫库的临时消息盖掉，标题栏那条又太远，都看不见。
            lblUpdate = new Label();
            lblUpdate.Font = Theme.UISmall;
            lblUpdate.ForeColor = Theme.Accent;
            lblUpdate.BackColor = Color.Transparent;
            lblUpdate.TextAlign = ContentAlignment.MiddleCenter;
            lblUpdate.AutoEllipsis = true;
            lblUpdate.Cursor = Cursors.Hand;
            lblUpdate.Visible = false;
            lblUpdate.Click += delegate { ShowSettings(); };   // 点红字直接进设置里的「程序更新」
            tips.SetToolTip(lblUpdate, Lang.S("有新版本：点这里进设置，在「程序更新」里下载。"));
            Controls.Add(lblUpdate);

            int searchW = Math.Max(160, rightW - 12 - 56 - 8 - 510);
            txtSearch = new TextBox(); txtSearch.AccessibleName = "搜索 MOD";
            // 不走 Theme.Dress：那套会在控件自己身上再画一圈边，和外框叠成两条线
            txtSearch.BorderStyle = BorderStyle.None;
            txtSearch.BackColor = Theme.Surface;
            txtSearch.ForeColor = Theme.Ink;
            txtSearch.Font = Theme.UI;
            Theme.NoEdge(txtSearch);          // 外框由 pnlSearch 画，别让主题再补一道方角边
            txtSearch.SetBounds(Dpi.S(10), Dpi.S(4), searchW - Dpi.S(20), Dpi.S(24));
            // 契约 v1：搜索框给占位提示（预览稿是「搜 MOD / 位置 / 替换内容」+ Ctrl F）
            // 契约 v1：搜索框占位提示。用覆盖在输入框上的一层 Label 做（EM_SETCUEBANNER 在
            // 自绘深色输入框上不生效，实测点了不显示）。
            lblSearchHint = new Label();
            lblSearchHint.Text = Lang.S("搜 MOD / 位置 / 替换内容");
            lblSearchHint.Font = Theme.UI;
            lblSearchHint.ForeColor = Theme.Ink3;
            lblSearchHint.BackColor = Theme.Surface;
            lblSearchHint.AutoEllipsis = true;
            lblSearchHint.TextAlign = ContentAlignment.MiddleLeft;
            lblSearchHint.Cursor = Cursors.IBeam;
            lblSearchHint.SetBounds(Dpi.S(10), Dpi.S(4), searchW - Dpi.S(20), Dpi.S(24));
            lblSearchHint.Click += delegate { txtSearch.Focus(); };
            pnlSearch.Controls.Add(lblSearchHint);
            pnlSearch.Controls.Add(txtSearch);
            lblSearchHint.BringToFront();
            txtSearch.TextChanged += delegate { if (lblSearchHint != null) lblSearchHint.Visible = txtSearch.Visible && !txtSearch.Focused && txtSearch.Text.Length == 0; };
            txtSearch.Enter += delegate { if (lblSearchHint != null) lblSearchHint.Visible = false; if (pnlSearch != null) pnlSearch.Invalidate(); };
            txtSearch.Leave += delegate { if (lblSearchHint != null) lblSearchHint.Visible = txtSearch.Visible && !txtSearch.Focused && txtSearch.Text.Length == 0; if (pnlSearch != null) pnlSearch.Invalidate(); }; txtSearch.TextChanged += delegate { searchTimer.Stop(); searchTimer.Start(); };
            tips.SetToolTip(txtSearch, Lang.S("搜名字 / 替换了什么 / 位置名。Ctrl+F 快速聚焦，Esc 清空并返回方案树。\r\n停止输入 250 ms 自动筛；点搜索结果可跳回它在树里的位置。"));
            btnClearSearch = new FlatButton(); btnClearSearch.Text = Lang.S("清空"); btnClearSearch.Plain = true; btnClearSearch.SetBounds(rightW - 68, 34, 56, 24);
            btnClearSearch.AccessibleName = "清空搜索并返回方案树";
            btnClearSearch.Click += delegate { txtSearch.Clear(); RefreshMods(); txtSearch.Focus(); };
            tips.SetToolTip(btnClearSearch, Lang.S("清空搜索并返回方案树（Esc）"));
            Controls.Add(btnClearSearch);

            int cw = rightW - 24;
            int ch = (modH - 38) - 8 - 8;   // 卡片内只剩上下 8px 内边距（底部动作行早搬走了）

            // 方案树就放在这块矩形里
            viewHost = new Panel();
            viewHost.SetBounds(12, 0, cw, ch + 8);   // 顶到卡片上沿：Anchor 会按创建时的边距复原，这里留 8 也会被搬回去
            viewHost.BackColor = Theme.Surface;
            viewHost.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            viewHost.SizeChanged += delegate
            {
                if (treeView != null)
                    treeView.SetBounds(0, 0, viewHost.ClientSize.Width, viewHost.ClientSize.Height);
            };
            gm.Controls.Add(viewHost);

            // 读取占位：扫库没完成前树区是空的，给骨架屏而不是一句干等的提示 ——
            // 至少让人看出"在加载"，而不是程序卡死了。
            lblLoading = new LoadingPane();
            lblLoading.Dock = DockStyle.Fill;
            viewHost.Controls.Add(lblLoading);
            lblLoading.ShowLoad("正在读取 U 盘上的 MOD 库…",
                "第一次启动或刚更新完可能要等几秒，别急着关", true);

            // 重复嫌疑提示：2026-11-24 从卡片底部搬到顶栏（原来那条黄字被状态行压掉半截，
            // 而且把树区底边挤出一条空带）。现在挂在「当前游戏目录」那行的右端，
            // 宽度固定、超长省略，鼠标停着看完整句子，点一下开明细。
            lblConflict = new Label();
            lblConflict.SetBounds(Theme.M, 31, 282, 18);
            lblConflict.Text = "";
            lblConflict.Font = Theme.UISmall;
            lblConflict.BackColor = Color.Transparent;
            lblConflict.ForeColor = Theme.Warn;
            lblConflict.TextAlign = ContentAlignment.MiddleRight;
            lblConflict.AutoEllipsis = true;
            lblConflict.Cursor = Cursors.Hand;
            lblConflict.Visible = false;
            lblConflict.Click += delegate { ShowConflictDetail(); };
            Controls.Add(lblConflict);
            if (placeCtxBar != null) placeCtxBar();   // 按胶囊位置摆一次（创建时还不知道它们在哪儿）

            // ---- 底部动作区 ----
            const int bwInstall = 132;
            int rightEdge = W - Theme.M;
            int xInstall = rightEdge - bwInstall;

            // 2026-12-02 用户定：右上角主按钮就叫「工坊」，点它开创意工坊；
            // 原来「把游戏里的开关换成当前勾选这套」的动作挪到「当前选择 ▾」弹层第一行，
            // 否则整套方案没有落盘入口了。
            btnInstall = new FlatButton(); btnInstall.Text = Lang.S("工坊"); btnInstall.Primary = true;
            btnInstall.AccessibleName = "打开创意工坊（搜索 / 下载 / 订阅）";
            btnInstall.Font = new Font(Theme.UI, FontStyle.Bold);
            btnInstall.SetBounds(installX, 12, installW, Theme.H);   // 方案 B：主操作上顶栏
            btnInstall.Click += delegate { OpenWorkshop(); }; Controls.Add(btnInstall);

            // 快捷刷新 = 「刷新游戏现状」那个动作，常驻顶栏主操作那一排（2026-11-21 用户定：放右上看得到）。
            // 一套逻辑两个入口，不另写一份：重扫库 + 重读 addonlist + 勾选对齐游戏现状。
            btnRefreshLib = new FlatButton(); btnRefreshLib.Plain = true; btnRefreshLib.Icon = "ui-refresh";
            btnRefreshLib.Text = "";
            btnRefreshLib.SetBounds(refreshX, 12, refreshW, Theme.H);
            btnRefreshLib.AccessibleName = "刷新游戏现状";
            btnRefreshLib.Click += delegate { DoRefreshGame(); };
            tips.SetToolTip(btnRefreshLib, Lang.S("刷新游戏现状：重扫 MOD 库 + 重读 addons 与 addonlist.txt，\r\n勾选对齐成游戏里实际开着的那些。只读，不动游戏文件。"));
            Controls.Add(btnRefreshLib);

            bar = new ProgressBar(); bar.SetBounds(Theme.M, CH - BottomBarH + 12, 360, 12); bar.Visible = false; Controls.Add(bar);
            btnCancel = new FlatButton();
            btnCancel.Text = Lang.S("停止剩余");
            btnCancel.SetBounds(Theme.M + 368, CH - BottomBarH + 6, 92, 24);
            btnCancel.Visible = false;
            btnCancel.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            btnCancel.Click += delegate { RequestStopInstall(); };
            tips.SetToolTip(btnCancel, Lang.S("在当前步骤或文件结束后停止后续安装。已经写入的文件会保留，不会自动回滚。"));
            Controls.Add(btnCancel);

            // 装机前的常驻校验条：把「目录不对 / 游戏在跑 / 什么都没勾」这三件事提前写在界面上，
            // 别等点了「开始安装」再一个接一个弹框把人拦下来。装机和进度条抢同一块地方。
            lblPre = new Label();
            lblPre.SetBounds(Theme.M, CH - BottomBarH + 8, 420, 40);
            lblPre.Font = Theme.UISmall;
            lblPre.AutoSize = false;                 // 不设就按文字自动撑开，会盖到右边按钮上
            lblPre.AutoEllipsis = true;
            lblPre.TextAlign = ContentAlignment.MiddleLeft;
            lblPre.BackColor = Color.Transparent;
            lblPre.Visible = false;
            Controls.Add(lblPre);
            // 契约 v1：底部独立 24px 状态条。以前状态文字贴在卡片最后一行里，和候选列表抢高度。
            statusBar = new Panel();
            statusBar.BackColor = Theme.Bg;
            statusBar.SetBounds(0, CH - StatusRowH, W, StatusRowH);
            statusBar.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            statusBar.Paint += delegate(object sb2, PaintEventArgs sbp)
            {
                using (Pen lp = new Pen(Theme.Line)) sbp.Graphics.DrawLine(lp, 0, 0, statusBar.Width, 0);
                using (SolidBrush db = new SolidBrush(Theme.Ok))
                    sbp.Graphics.FillEllipse(db, Dpi.S(14), (statusBar.Height - Dpi.S(8)) / 2, Dpi.S(8), Dpi.S(8));
                string stTxt = (lblStatus == null || string.IsNullOrEmpty(lblStatus.Text)) ? Lang.S("就绪") : lblStatus.Text;
                Color stInk = (lblStatus == null || string.IsNullOrEmpty(lblStatus.Text)) ? Theme.Ink3 : lblStatus.ForeColor;
                if (lblStatus != null)
                    TextRenderer.DrawText(sbp.Graphics, stTxt, Theme.UI,
                        new Rectangle(Dpi.S(30), 0, Math.Max(60, statusBar.Width - Dpi.S(350)), statusBar.Height),
                        stInk, TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                        | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                if (!string.IsNullOrEmpty(statusRight))
                    TextRenderer.DrawText(sbp.Graphics, statusRight, Theme.UISmall,
                        new Rectangle(Math.Max(Dpi.S(40), statusBar.Width - Dpi.S(12) - Dpi.S(320)), 0, Dpi.S(320), statusBar.Height),
                        Theme.Ink3, TextFormatFlags.Right | TextFormatFlags.VerticalCenter
                        | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                if (lblNotice != null && !string.IsNullOrEmpty(lblNotice.Text))
                    TextRenderer.DrawText(sbp.Graphics, lblNotice.Text, Theme.UISmall,
                        new Rectangle(statusBar.Width - Dpi.S(12) - Dpi.S(240), 0, Dpi.S(240), statusBar.Height),
                        lblNotice.ForeColor, TextFormatFlags.Right | TextFormatFlags.VerticalCenter
                        | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
            Controls.Add(statusBar);
            lblStatus = new Label(); lblStatus.SetBounds(Dpi.S(30), Dpi.S(2), W - 2 * Theme.M - 258, Dpi.S(20)); lblStatus.Text = Lang.S("就绪");
            // 右段常驻：临时消息（扫库/安装进度）在左，这条在右，两者互不覆盖
            lblNotice = new Label();
            lblNotice.SetBounds(W - Theme.M - 240, Dpi.S(2), 240, Dpi.S(20));
            lblNotice.Font = Theme.UISmall;
            lblNotice.ForeColor = Theme.Ink2;
            lblNotice.TextAlign = ContentAlignment.MiddleRight;
            lblNotice.AutoEllipsis = true;
            lblNotice.Text = "";
            // 这两个标签现在贴在卡片上（卡片铺到窗口底边），底色必须跟卡片一致，
            // 用 Transparent 的话底透出来的是窗口背景，会显出一块更暗的补丁。
            lblNotice.BackColor = Color.Transparent;
            statusBar.Controls.Add(lblNotice);
            lblStatus.ForeColor = Theme.Ink2; lblStatus.BackColor = Color.Transparent; statusBar.Controls.Add(lblStatus);

            // 随窗口缩放：左右拉伸的跟着走，底部按钮贴右下
            gMod = gm;
            // 最小尺寸也守着屏幕：网吧小屏上不能出现「窗口比桌面还宽」
            ApplyMinimumSize();
            btnLaunch.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnBases.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            gm.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            lblConflict.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnInstall.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            bar.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            lblPre.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            btnCancel.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            lblStatus.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;

            searchTimer.Interval = 250;
            searchTimer.Tick += delegate(object s2, EventArgs e2) { searchTimer.Stop(); RefreshMods(); };
            // 校验条防抖：勾选会连着变，进程枚举和路径判断不用每敲一下就做一遍
            preTimer.Interval = 220;
            preTimer.Tick += delegate { preTimer.Stop(); RefreshPrecheck(); };
            Resize += delegate { ApplyResponsive(); };
            ApplyResponsive();
            UpdateBrandLine();
        }

        private void ApplyMinimumSize()
        {
            Rectangle screen = Screen.PrimaryScreen.WorkingArea;
            int designW = Math.Min(1120, Math.Max(1, Dpi.Un(screen.Width) - 20));
            int designH = Math.Min(740, Math.Max(1, Dpi.Un(screen.Height) - 20));
            MinimumSize = Dpi.Sz(designW, designH);
        }

        /// <summary>请求重算校验条（防抖 220ms）。勾选、路径、模式变了都走这里。</summary>
        private void QueuePrecheck()
        {
            if (preTimer == null) return;
            preTimer.Stop();
            preTimer.Start();
        }

        // 目录可写性：真去写三个临时文件，代价不小（游戏目录可能在 SMB 上），
        // 所以只在「目录变了 / 装完」时后台探一次，校验条读缓存 —— 不在 UI 线程碰盘。
        private string writeProbeFor;
        private bool writeProbeOk = true;

        private void ProbeWritable(string root)
        {
            string key = root ?? "";
            if (key.Length == 0) return;
            System.Threading.Thread th = new System.Threading.Thread(delegate()
            {
                bool ok;
                try { ok = TestWritable(key); } catch { ok = false; }
                SafeInvoke(delegate
                {
                    writeProbeFor = key;
                    writeProbeOk = ok;
                    QueuePrecheck();
                });
            });
            th.IsBackground = true;
            th.Priority = System.Threading.ThreadPriority.BelowNormal;
            th.Start();
        }


        /// <summary>
        /// 常驻校验：能提前算出来的阻塞条件直接写在界面上，主按钮跟着亮灭。
        /// 只做便宜判定（File.Exists / 进程枚举 / 勾选数）；写盘检测要真写文件，
        /// 留给 CollectInstallJob 在装机前做一次，不然每次勾选都往游戏目录写一遍又删一遍。
        /// </summary>
        private void RefreshPrecheck()
        {
            if (lblPre == null || btnInstall == null) return;
            if (IsDisposed || Disposing) return;
            // 后台正在重建 ModList / Catalog.Groups：这时候枚举必撞「集合已修改」
            if (scanning || initializing) return;

            string root = gameRoot.Trim();
            List<string> bad = new List<string>();
            int picked = Selected().Count;

            if (!Core.TestGame(root)) bad.Add("游戏目录不对，没找到 left4dead2.exe");
            else if (GameRunning()) bad.Add("游戏正在运行，先完全退出（不是最小化）");
            else if (writeProbeFor == root && !writeProbeOk) bad.Add("游戏目录写不进去，试试以管理员身份运行");
            if (picked == 0) bad.Add("还没选任何 MOD 或组件");

            preOk = bad.Count == 0;
            bool busy = OpGuard.Current != null;
            // 2026-12-03 用户反馈：右上「工坊」不该是灰的。这颗按钮现在只是「打开工坊窗口」，
            // 跟装不装得进去（游戏在跑、没勾 MOD、目录写不进）毫无关系，永远可点；
            // 那些阻塞条件仍旧写在下面的校验条里，该提示的一句不少。
            btnInstall.Enabled = true;

            // 装机进行中进度条要这块地方，校验条自动让开（SetBusy 里也会收）
            lblPre.Visible = !busy;
            if (!lblPre.Visible) return;

            if (preOk)
            {
                lblPre.ForeColor = Theme.Ok;
                lblPre.Text = Lang.S("● 可以替换");
            }
            else
            {
                lblPre.ForeColor = Theme.Accent;
                string more = bad.Count > 1 ? "\r\n另有 " + (bad.Count - 1) + " 项：" + string.Join("；", bad.GetRange(1, bad.Count - 1).ToArray()) : "";
                lblPre.Text = Lang.F("● {0}{1}", bad[0], more);
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.F))
            {
                if (txtSearch != null)
                {
                    txtSearch.Focus();
                    txtSearch.SelectAll();
                }
                return true;
            }
            if (keyData == Keys.Escape && txtSearch != null && txtSearch.Text.Length > 0)
            {
                txtSearch.Clear();
                RefreshMods();
                txtSearch.Focus();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void ApplyConfig()
        {
            foreach (string m in Core.Cfg.Mods)
            {
                if (m.StartsWith("#off:", StringComparison.Ordinal)) noParts.Add(m.Substring(5));
                else checkedKeys.Add(m);
            }
            CheckRowsByKeys();
            UpdateSel();
            Log("已载入上次勾选（" + checkedKeys.Count + " 个 MOD）");
        }

        // ---------------------------------------------------------- 参数配置

        private void FillProfiles(string keep)
        {
            profileNames.Clear();
            List<string> ps = ProfileStore.ListProfiles();
            profileNames.AddRange(ps);
            string want = string.IsNullOrEmpty(keep) ? appliedProfile : keep;
            selectedProfile = "";
            if (!string.IsNullOrEmpty(want))
                foreach (string p in ps)
                    if (string.Equals(p, want, StringComparison.OrdinalIgnoreCase)) { selectedProfile = p; break; }
            // 方案只代表“选中了哪套”，不在选择瞬间灌进当前勾选。
            // 启动仍然保留上次工作选择，必须点「套用」才覆盖。
            LoadSchemeKeys();
            RefreshMods();
            UpdateSchemeDiff();
            SyncSchemeButton();
        }

        /// <summary>
        /// 自测：按真实窗口走一遍外观切换（可见、抓屏幕像素），并把原生控件的实际底色写进 paint.txt。
        /// 原来的主题自检走 DrawToBitmap —— 那是强制全量重绘，会掩盖「切完主题颜色被映射错」这类问题，
        /// 只有抓屏幕才看得见用户看到的那一屏。
        /// </summary>
        /// <summary>
        /// 自测用：把整套分类图标按 32px / 14px 两档排成一张样张，方便一眼核对形状。
        /// 14px 那一行就是树里实际用的尺寸 —— 只在 32px 下好看的图标，缩到 14 常常就糊了。
        /// </summary>
        internal int UiTestGlyphs()
        {
            string[] keys = new string[]
            {
                "gun", "rifle", "smg", "shotgun", "sniper", "pistol", "launcher",
                "melee", "bottle", "ammo", "medkit", "syringe", "pills", "person",
                "survivor1", "survivor2", "claw", "map", "spray", "branch", "unknown", "misc"
            };
            const int cols = 7, cellW = 108, cellH = 128;
            int rows = (keys.Length + cols - 1) / cols;
            int W = cols * cellW + 24, H = rows * cellH + 16;
            using (Bitmap b = new Bitmap(W, H))
            {
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.Clear(Theme.Surface);
                    for (int i = 0; i < keys.Length; i++)
                    {
                        int cx = 12 + (i % cols) * cellW;
                        int cy = 8 + (i / cols) * cellH;
                        Glyph.Draw(g, keys[i], new Rectangle(cx + (cellW - 32) / 2, cy + 6, 32, 32), Theme.Ink);
                        Glyph.Draw(g, keys[i], new Rectangle(cx + (cellW - 14) / 2, cy + 46, 14, 14), Theme.Ink);
                        using (SolidBrush tb = new SolidBrush(Theme.Ink3))
                        {
                            StringFormat f = new StringFormat();
                            f.Alignment = StringAlignment.Center;
                            g.DrawString(keys[i], Theme.UISmall, tb,
                                new RectangleF(cx, cy + 68, cellW, 20), f);
                            f.Dispose();
                        }
                    }
                }
                b.Save(Path.Combine(Core.LogDir, "glyphs.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            return 0;
        }

        internal int UiPaintTest()
        {
            int bad = 0;
            // 三套底盘轮流切，每一步都要真的换过去
            ThemeMode[] seq = new ThemeMode[] { ThemeMode.Graphite, ThemeMode.Blue, ThemeMode.Warm };
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            StartPosition = FormStartPosition.Manual;
            Location = new Point(20, 20);
            BringToFront();
            Activate();
            for (int w = 0; w < 6; w++) { Application.DoEvents(); Thread.Sleep(60); }
            for (int i = 0; i < seq.Length; i++)
            {
                try
                {
                    Theme.SetMode(seq[i]);
                    Theme.ApplyToOpenForms();
                    for (int w = 0; w < 8; w++) { Application.DoEvents(); Thread.Sleep(60); }
                    sb.AppendLine("== " + i + "  请求 " + seq[i] + "  " + Theme.ModeLabel);
                    if (Theme.Mode != seq[i]) { bad++; sb.AppendLine("FAIL " + i + ": 请求 " + seq[i] + " 后底盘没换过去"); }
                    DumpNativeColors(sb, this, "   ");
                    Shot("paint" + i);
                }
                catch (Exception ex) { bad++; sb.AppendLine("FAIL " + i + ": " + ex.Message); }
            }
            // 第二阶段：走用户的真实路径 —— 打开设置窗口，在里面点「深色」，然后直接关掉（不点保存）。
            // 外观是即时开关，点了就落盘、关掉窗口不该退回去（用户报过：换成深色，退出设置又变回浅色）。
            string cfgBefore = Core.Cfg.Appearance;
            try
            {
                using (SettingsForm sf = new SettingsForm(this))
                {
                    sf.StartPosition = FormStartPosition.Manual;
                    sf.Location = new Point(Location.X + 30, Location.Y + 30);
                    System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
                    t.Interval = 400;
                    int step = 0;
                    t.Tick += delegate
                    {
                        step++;
                        if (step == 1) sf.PreviewAppearance(ThemeMode.Blue);
                        else if (step == 2) { t.Stop(); sf.DialogResult = DialogResult.Cancel; }
                    };
                    t.Start();
                    sf.ShowDialog(this);
                    t.Dispose();
                }
                for (int w = 0; w < 12; w++) { Application.DoEvents(); Thread.Sleep(60); }
                sb.AppendLine("== modal 设置里点蓝黑后直接关掉  " + Theme.ModeLabel
                    + "  cfg=" + Core.Cfg.Appearance);
                DumpNativeColors(sb, this, "   ");
                Shot("paint_modal");
                if (Theme.Mode != ThemeMode.Blue) { bad++; sb.AppendLine("FAIL modal: 关掉设置后底盘退回去了"); }
                if (!string.Equals(Core.Cfg.Appearance, "blue", StringComparison.OrdinalIgnoreCase))
                { bad++; sb.AppendLine("FAIL modal: 底盘没写进配置，重启会还原"); }
            }
            catch (Exception ex) { bad++; sb.AppendLine("FAIL modal: " + ex.Message); }

            File.WriteAllText(Path.Combine(Core.LogDir, "paint.txt"), sb.ToString(), new System.Text.UTF8Encoding(false));
            // 自检会改真实配置，测完还回去，别把用户选的外观改掉
            Core.Cfg.Appearance = cfgBefore;
            Core.SaveConfig();
            Theme.SetMode(Theme.Parse(cfgBefore));
            Theme.ApplyToOpenForms();
            return bad;
        }

        private void DumpNativeColors(System.Text.StringBuilder sb, Control c, string pad)
        {
            if (c is TextBox || c is ListView || c is TreeView)
                sb.AppendLine(pad + c.GetType().Name + " [" + (c.AccessibleName ?? "") + "] back="
                    + c.BackColor.R + "," + c.BackColor.G + "," + c.BackColor.B
                    + " fore=" + c.ForeColor.R + "," + c.ForeColor.G + "," + c.ForeColor.B);
            for (int i = 0; i < c.Controls.Count; i++) DumpNativeColors(sb, c.Controls[i], pad);
        }

        /// <summary>抓窗口所在的真实屏幕像素（PrintWindow 偶尔抓到旧表面，判疑难时用它对照）。</summary>
        private void ShotCopy(Form f, string name)
        {
            using (Bitmap b = new Bitmap(f.Width, f.Height))
            {
                Point tl = f.PointToScreen(Point.Empty);
                using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(tl, Point.Empty, b.Size);
                b.Save(System.IO.Path.Combine(Core.LogDir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        private void Shot(string tag)
        {
            Rectangle r = Bounds;
            using (Bitmap b = new Bitmap(r.Width, r.Height))
            {
                using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(r.Left, r.Top, 0, 0, r.Size);
                b.Save(Path.Combine(Core.LogDir, tag + ".png"), System.Drawing.Imaging.ImageFormat.Png);
            }
        }


        /// <summary>自测用：打开「启动项」放大编辑并截图，同时核对默认值与清洗结果。</summary>
        internal void UiTestLaunch()
        {
            Core.Log("INFO", "LAUNCHTEST 推荐串 = " + LaunchArgs.Default
                + " | 开关数 = " + LaunchArgs.CountSwitches(LaunchArgs.Default)
                + " | 大全条目 = " + LaunchCatalog.Items.Length);
            using (LaunchCatalogForm lf = new LaunchCatalogForm())
            {
                lf.StartPosition = FormStartPosition.Manual;
                lf.Location = new System.Drawing.Point(0, 0);
                lf.Show();
                Application.DoEvents();
                System.Threading.Thread.Sleep(250);
                Application.DoEvents();
                Shot(lf, "launch");
                lf.Close();
            }
        }

        /// <summary>自测用：打开「前置底座」窗口并截图，同时把清单/已装数写日志。</summary>
        internal void UiTestBases()
        {
            Core.Log("INFO", "BASESTEST 清单 " + Bases.Known.Length + " 条，已装 " + Bases.InstalledCount() + " 条");
            using (BaseCatalogForm bf = new BaseCatalogForm(this))
            {
                bf.StartPosition = FormStartPosition.Manual;
                bf.Location = new System.Drawing.Point(0, 0);
                bf.TopMost = true;
                bf.Show();
                Application.DoEvents();
                System.Threading.Thread.Sleep(450);
                Application.DoEvents();
                ShotCopy(bf, "bases-open");
                System.Threading.Thread.Sleep(2000);
                Application.DoEvents();
                Shot(bf, "bases");
                Core.Log("INFO", "BASESTEST 墙上 " + bf.ItemCountForTest + " 张，首卡命中「" + bf.ProbeFirstCard() + "」");
                bf.TestTick(new string[] { "3062523298", "2121557118" });
                Core.Log("INFO", "BASESTEST 勾选后 " + bf.CheckedCountForTest + " 条");
                Application.DoEvents();
                System.Threading.Thread.Sleep(300);
                Application.DoEvents();
                ShotCopy(bf, "bases-checked");
                bf.TestToggle();
                Application.DoEvents();
                System.Threading.Thread.Sleep(300);
                Application.DoEvents();
                Core.Log("INFO", "BASESTEST 切换后按钮「" + bf.ToggleTextForTest + "」勾了 " + bf.CheckedCountForTest + " 条");
                ShotCopy(bf, "bases-all");
                bf.TestToggle();
                Application.DoEvents();
                System.Threading.Thread.Sleep(300);
                Application.DoEvents();
                Core.Log("INFO", "BASESTEST 再切一次按钮「" + bf.ToggleTextForTest + "」勾了 " + bf.CheckedCountForTest + " 条");
                ShotCopy(bf, "bases-none");
                bf.Close();
            }
        }

        /// <summary>自测用：打开「重复嫌疑」并核对内容，截图 + 把结论写日志。</summary>
        internal void UiTestDup()
        {
            List<DupGroup> gs = ConflictCheck.DupGroups(Core.ModList);
            int files = 0;
            foreach (DupGroup g in gs) files += g.Items.Count;
            Core.Log("INFO", "DUPTEST " + gs.Count + " 组 / " + files + " 个文件");
            if (gs.Count == 0) { Core.Log("WARN", "DUPTEST 没有体积重复，跳过"); return; }
            using (DupForm f = new DupForm(gs))
            {
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new System.Drawing.Point(0, 0);
                f.Show();
                Application.DoEvents();
                System.Threading.Thread.Sleep(200);
                Application.DoEvents();
                f.VerifyAll();                       // 真算一遍内容指纹，验证 rar 的 CRC 和独立 vpk 的 SHA 都走得通
                Application.DoEvents();
                Shot(f, "dup");
                foreach (DupGroup g in gs)
                    Core.Log("INFO", "DUPTEST " + Core.Human(g.Size) + " x" + g.Items.Count + " → " + g.Verdict
                        + (g.VerdictNote.Length > 0 ? "（" + g.VerdictNote + "）" : ""));
                f.Close();
            }
        }

        /// <summary>自测用：按名字找一个套装，打开「选择部件」并截图，验证对话框排版。</summary>
        internal void UiTestParts(string name)
        {
            foreach (ModGroup g in Catalog.Groups)
            {
                if (!g.IsSet) continue;
                if (g.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) < 0) continue;
                using (PartsForm pf = new PartsForm(g, checkedKeys))
                {
                    pf.StartPosition = FormStartPosition.Manual;
                    pf.Location = new System.Drawing.Point(0, 0);
                    pf.Show();
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(250);
                    Application.DoEvents();
                    Shot(pf, "parts");
                    Core.Log("INFO", "PARTSTEST " + g.Name + " 共 " + g.Parts.Count + " 件，默认勾 " + Catalog.DefaultParts(g).Count + " 件");
                    pf.Close();
                }
                return;
            }
            Core.Log("WARN", "PARTSTEST 没找到套装: " + name);
        }

        /// <summary>自测用：把搜索框设成某个词，用来验证筛选与空态。</summary>
        internal void UiTestFilter(string kw)
        {
            txtSearch.Text = kw;
            RefreshMods();
        }

        /// <summary>自测用：全选当前可见项并跑深度冲突检查，结果写日志。</summary>
        internal void UiTestDeep()
        {
            // 全库全选（默认部件），再跑深度冲突检查
            foreach (ModGroup g in Catalog.Groups)
                foreach (ModItem p in Catalog.DefaultParts(g)) checkedKeys.Add(p.Key);
            SyncPicks();
            List<ModItem> sel = Selected();
            Core.Log("INFO", "DEEP 选中 " + sel.Count + " 个，开始深度检查");
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            List<string> msgs = ConflictCheck.DeepAll(sel);
            foreach (string m in msgs) Core.Log("INFO", "DEEP " + m);
            Core.Log("INFO", "DEEP 用时 " + sw.ElapsedMilliseconds + " ms，共 " + msgs.Count + " 条");
        }

        internal string SearchText { get { return txtSearch == null ? "" : txtSearch.Text.Trim(); } }

        /// <summary>行首的展开标记：套装才给三角，单 vpk 的行前面留空。</summary>
        internal string GroupRowText(ModGroup g, int sel)
        {
            if (!g.IsSet) return g.Show;
            return (expanded.Contains(g.Key) ? "▼ " : "▶ ") + g.Show + "（" + (sel > 0 ? sel : 0) + "/" + g.Parts.Count + "）";
        }

        internal string GroupRowText(ModGroup g) { return GroupRowText(g, CountChecked(g)); }

        /// <summary>
        /// 勾选清单写进配置，立刻落盘。
        /// 不落盘的话重开程序会回到「默认部件」—— 用户 2026-11-21 实测：知更鸟那套有两个 vpk，
        /// 挑完其中一个、关掉再开，选择又变回默认那个。
        /// </summary>
        internal void SaveChecksNow()
        {
            // 自检会故意改勾选再还原，不能把测试状态写进用户配置。
            if (Core.SelfTesting) return;
            SaveChecks();
        }

        private void SaveChecks()
        {
            // 「整组一个都不勾」= 这套不装，也要记住（用户 2026-11-21 定），用 #off:组键 标出来。
            foreach (string k in new List<string>(noParts))
            {
                ModGroup gg;
                if (!Catalog.GroupByKey.TryGetValue(k, out gg)) { noParts.Remove(k); continue; }
                if (CountChecked(gg) > 0) noParts.Remove(k);
            }
            List<string> keep = new List<string>(checkedKeys);
            foreach (string k in noParts) keep.Add("#off:" + k);
            Core.Cfg.Mods = keep;
            Core.SaveConfig();
        }

        /// 方案树右边那张候选表用的菜单：只留对「一个位置挑一个 MOD」有用的事。
        /// 导入、清重复、展开这些是分类页的活，不往这儿塞。
        /// </summary>
        internal ContextMenuStrip BuildTreeMenu(ListView lv)
        {
            ContextMenuStrip cms = new ContextMenuStrip();
            cms.Font = Theme.UI;

            // 顶层只留当前这行真用得上的动作；低频和危险操作收进「更多操作」。
            ToolStripMenuItem pick = new ToolStripMenuItem("用这个替换", null, delegate { PickInTree(lv); });
            ToolStripMenuItem parts = new ToolStripMenuItem("选择部件…", null, delegate { PickPartsIn(lv); });
            ToolStripMenuItem toggle = new ToolStripMenuItem("开 / 关这个 MOD", null, delegate { ToggleSwitchIn(lv); });
            cms.Items.Add(pick);
            cms.Items.Add(parts);
            cms.Items.Add(toggle);

            ToolStripMenuItem branch = new ToolStripMenuItem("我的分支");
            branch.DropDownItems.Add("放进我的分支…", null, delegate { PutIntoBranchIn(lv); });
            branch.DropDownItems.Add("新建分支…", null, delegate
            {
                if (treeView != null) treeView.NewBranch();
            });
            ToolStripMenuItem subNew = new ToolStripMenuItem("在当前分支下新建子分支…", null, delegate { NewSubBranchIn(); });
            branch.DropDownItems.Add(subNew);
            ToolStripMenuItem take = new ToolStripMenuItem("从当前分支移出", null, delegate { TakeOutOfBranchIn(lv); });
            branch.DropDownItems.Add(take);
            cms.Items.Add(branch);

            ToolStripMenuItem shop = new ToolStripMenuItem("打开工坊详情页", null, delegate { OpenWorkshopForRow(lv); });
            cms.Items.Add(shop);

            ToolStripMenuItem setCat = new ToolStripMenuItem("设置 MOD 分类…", null, delegate { SetModCatIn(lv); });
            ToolStripMenuItem reveal = new ToolStripMenuItem("在资源管理器里定位", null, delegate { RevealIn(lv); });
            cms.Items.Add(setCat);
            cms.Items.Add(reveal);

            ToolStripMenuItem more = new ToolStripMenuItem("更多操作");
            more.DropDownItems.Add("只装这个 MOD", null, delegate { InstallThisOne(lv); });
            more.DropDownItems.Add("重命名 VPK 文件", null, delegate { RenameSelectedIn(lv); });
            more.DropDownItems.Add("删除这个 MOD", null, delegate { DeleteInTree(lv); });
            cms.Items.Add(more);

            // 多选专用：只有选中 2 行以上才出现。选了 5 行却只删掉 1 行，比不许多选更糟
            ToolStripSeparator multiSep = new ToolStripSeparator();
            ToolStripMenuItem multiDel = new ToolStripMenuItem("删除选中的 MOD…", null,
                delegate { DeleteSelectedInTree(lv); });
            cms.Items.Add(multiSep);
            cms.Items.Add(multiDel);

            // 空白处只保留建分支，不再弹出一排点了也没用的 MOD 操作。
            ToolStripMenuItem newOnly = new ToolStripMenuItem("新建分支…", null, delegate
            {
                if (treeView != null) treeView.NewBranch();
            });
            cms.Items.Add(newOnly);

            cms.Opening += delegate
            {
                ListViewItem li = RowTarget(lv);
                ModGroup g = li == null ? null : li.Tag as ModGroup;
                ModItem one = li == null ? null : li.Tag as ModItem;
                bool group = g != null, row = group || one != null;
                int picked = SelectedModFiles(lv).Count;
                // 按「行」判断多选，不能按文件数：一个套装行本身就含好几个 vpk，
                // 只选它一行时必须还是单条菜单（用这个替换 / 换部件都还在）
                int rows = 0;
                foreach (ListViewItem x in lv.SelectedItems)
                    if (x.Tag is ModGroup || x.Tag is ModItem) rows++;
                bool multi = rows > 1;                // 多选时只留批量那条，别让单条动作假装管了全部
                pick.Visible = group && !multi;
                parts.Visible = group && g.IsSet && !multi;
                toggle.Visible = group && !multi;
                branch.Visible = group && !multi;
                shop.Visible = row && !multi;
                subNew.Visible = group && !multi && treeView != null && treeView.CurrentBranch != null;
                take.Visible = group && !multi && treeView != null && treeView.InOpenBranch(g);
                setCat.Visible = group && !multi;
                reveal.Visible = row && !multi;
                more.Visible = row && !multi;
                newOnly.Visible = !row && !multi;
                multiDel.Text = "删除选中的 " + picked + " 个 MOD…";
                multiDel.Visible = multi;
                multiSep.Visible = multi;
            };
            return cms;
        }

        /// <summary>当前选中的行一共对应几个 vpk（套装行按它的部件数算）。多选菜单用它报数。</summary>
        private static List<ModItem> SelectedModFiles(ListView lv)
        {
            List<ModItem> all = new List<ModItem>();
            foreach (ListViewItem li in lv.SelectedItems)
            {
                ModGroup g = li.Tag as ModGroup;
                ModItem one = li.Tag as ModItem;
                if (g != null) all.AddRange(g.Parts);
                else if (one != null) all.Add(one);
            }
            return all;
        }

        /// <summary>
        /// 多选后批量删：文件真删，删完只重扫一次。判定和单条删除同一套
        /// （压缩包里的、U 盘模式下游戏目录里的一律不碰），只是把所有不能删的先拦下来一次性说清。
        /// </summary>
        internal void DeleteSelectedInTree(ListView lv)
        {
            List<ModItem> files = SelectedModFiles(lv);
            if (files.Count == 0) { MessageBox.Show("先选中要删的行。"); return; }

            List<string> blocked = new List<string>();
            List<ModItem> todo = new List<ModItem>();
            foreach (ModItem it in files)
            {
                if (it.IsArchive) blocked.Add("「" + it.Name + "」在压缩包里");
                else if (it.FromGame && !Core.IsLocal) blocked.Add("「" + it.Name + "」在游戏目录里（U 盘模式不动）");
                else if (!todo.Contains(it)) todo.Add(it);
            }
            if (blocked.Count > 0)
            {
                // 一条都不删：半途删一半会导致「你以为删完了」，不如让人先看清楚
                MessageBox.Show("这 " + blocked.Count + " 个删不了：\r\n\r\n  · "
                    + string.Join("\r\n  · ", blocked.ToArray())
                    + "\r\n\r\n压缩包里的请自己在资源管理器里处理；游戏目录里的把右上角切到「本地模式」再来。",
                    "有几个删不了", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            long size = 0;
            foreach (ModItem it in todo) size += it.Size;
            if (MessageBox.Show("删除选中的 " + todo.Count + " 个 vpk（" + Core.Human(size) + "）？\r\n\r\n"
                + "· 文件直接从磁盘删掉，删了就是没了\r\n"
                + "· 只删文件，不改游戏里的 addonlist",
                "确认批量删除", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.OK) return;

            int n = 0;
            List<string> failed = new List<string>();
            foreach (ModItem it in todo)
            {
                try
                {
                    string why = Work.DeleteMod(it);
                    if (why == null) { n++; checkedKeys.Remove(it.Key); }
                    else { failed.Add(it.Name + "：" + why); Core.Log("WARN", "删除 " + it.Name + " 失败: " + why); }
                }
                catch (Exception ex) { failed.Add(it.Name + "：" + ex.Message); Core.Log("WARN", "删除 " + it.Name + " 失败: " + ex.Message); }
            }
            Core.Log("OK", "批量删除 " + n + "/" + todo.Count + " 个 vpk");
            Core.ScanMods();
            RefreshMods();
            RefreshConflicts();
            if (treeView != null) { RebuildViews(); treeView.Sync(); }
            SetStatus(failed.Count == 0
                ? "已删除 " + n + " 个 vpk（" + Core.Human(size) + "）"
                : "删了 " + n + " 个，" + failed.Count + " 个没删掉");
            if (failed.Count > 0)
                MessageBox.Show(this, "已删除 " + n + " 个，以下 " + failed.Count + " 个未删除：\r\n\r\n  · "
                    + string.Join("\r\n  · ", failed.ToArray()), "删除未完成", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        /// <summary>
        /// 右键「打开工坊详情页」：按订阅号（或下载记录）找这行对应的工坊 ID，
        /// 拉到详情后直接开我们自己的工坊页 —— 不跳 Steam 浏览器。
        /// </summary>
        private void OpenWorkshopForRow(ListView lv)
        {
            ModGroup g = null;
            ModItem one = null;
            ListViewItem li = RowTarget(lv);
            if (li != null) { g = li.Tag as ModGroup; if (g == null) one = li.Tag as ModItem; }
            if (g == null && one == null) { MessageBox.Show("先右键点一行 MOD。"); return; }

            List<ModItem> parts = g != null ? g.Parts : new List<ModItem>(new ModItem[] { one });

            // 从外部来源（GameBanana）装的：vpk 旁边有 .url.txt，直接开它自己的页面
            foreach (ModItem p in parts)
            {
                if (p == null || string.IsNullOrEmpty(p.FullPath)) continue;
                string side = p.FullPath + ".url.txt";
                if (!File.Exists(side)) continue;
                try { System.Diagnostics.Process.Start(File.ReadAllText(side).Trim()); } catch { }
                return;
            }

            string id = "";
            foreach (ModItem p in parts)
                if (p != null && !string.IsNullOrEmpty(p.WorkshopId)) { id = p.WorkshopId.Trim(); break; }
            if (id.Length == 0)
            {
                HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (ModItem p in parts)
                    if (p != null && !string.IsNullOrEmpty(p.FullPath)) names.Add(Path.GetFileName(p.FullPath));
                try
                {
                    foreach (Workshop.DownloadRec rec in Workshop.LoadIndex())
                        if (names.Contains(rec.File)) { id = rec.Id; break; }
                }
                catch { }
            }
            if (id.Length == 0)
            {
                MessageBox.Show("这套 MOD 不是从工坊下载的（没有工坊 ID），打不开详情页。", "工坊详情",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string wid = id;
            System.Threading.Tasks.Task.Run(delegate
            {
                WsItem item = null;
                try
                {
                    List<WsItem> got = Workshop.Fetch(new List<string>(new string[] { wid }));
                    if (got != null && got.Count > 0) item = got[0];
                }
                catch { }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (item == null)
                        {
                            MessageBox.Show("工坊里查不到这个物品（可能已下架）。", "工坊详情",
                                MessageBoxButtons.OK, MessageBoxIcon.Information);
                            return;
                        }
                        OpenDetailWindow(item);
                    });
                }
                catch { }
            });
        }

        /// <summary>右键「在当前分支下新建子分支…」：正在看哪个分支，就建在它下面。</summary>
        internal void NewSubBranchIn()
        {
            if (treeView == null) return;
            Slot cur = treeView.CurrentBranch;
            if (cur == null) { MessageBox.Show("先在左边方案树里点开一个分支，这一项就会亮起来。"); return; }
            treeView.NewBranch(cur);
        }

        /// <summary>右键「放进我的分支」：把这个 MOD 归到用户自己拉的分组里（不动文件）。</summary>
        internal void PutIntoBranchIn(ListView lv)
        {
            ListViewItem li = RowTarget(lv);
            ModGroup g = li == null ? null : li.Tag as ModGroup;
            if (g == null) { MessageBox.Show("先右键点一行 MOD。"); return; }
            if (treeView == null) return;
            treeView.PutIntoBranch(g);
        }

        /// <summary>右键「从这个分支移出」：只把这一条从分组里摘掉，文件和勾选都不动。</summary>
        internal void TakeOutOfBranchIn(ListView lv)
        {
            ListViewItem li = RowTarget(lv);
            ModGroup g = li == null ? null : li.Tag as ModGroup;
            if (g == null) { MessageBox.Show("先右键点一行 MOD。"); return; }
            if (treeView == null) return;
            treeView.TakeOutOfBranch(g);
        }

        /// <summary>
        /// 右键菜单的「开 / 关这个 MOD」：和点列表最右边「开关 ⇄」列是同一个动作
        /// （点一下开 / 关，立刻写进 addonlist；文件一个都不动）。
        /// 开关列那一小格不好点中，右键这条是给鼠标手抖的人留的第二条路。
        /// </summary>
        internal void ToggleSwitchIn(ListView lv)
        {
            ListViewItem li = RowTarget(lv);
            if (li == null) { MessageBox.Show("先右键点一行 MOD。"); return; }
            ModGroup g = li.Tag as ModGroup;
            if (g == null) { MessageBox.Show("这一行不是 MOD（标题行或「留原版」没有开关）。"); return; }
            if (treeView == null) return;
            treeView.ToggleFromMenu(g);
        }

        /// <summary>
        /// 方案树候选表里删一个 MOD：文件直接删掉，删完重扫，树留在原来那个位置。
        /// 套装行删整套；展开出来的单件行只删那一个文件。
        /// </summary>
        internal void DeleteInTree(ListView lv)
        {
            ListViewItem li = RowTarget(lv);
            if (li == null) { MessageBox.Show("先右键点一行。"); return; }
            ModGroup g = li.Tag as ModGroup;
            ModItem one = li.Tag as ModItem;
            string name;
            List<ModItem> parts = new List<ModItem>();
            if (g != null) { name = g.Name; parts.AddRange(g.Parts); }
            else if (one != null) { name = one.Name; parts.Add(one); }
            else { MessageBox.Show("这一行没有对应的 vpk。"); return; }

            foreach (ModItem it in parts)
            {
                if (it.IsArchive) { MessageBox.Show("「" + it.Name + "」在压缩包里（" + it.Container + "），\r\n本工具不会去改压缩包。想删请自己在资源管理器里处理。", "不能删除"); return; }
                if (it.FromGame && !Core.IsLocal) { MessageBox.Show("「" + it.Name + "」在游戏目录 addons 里。\r\nU 盘模式不动游戏目录的文件；要删它，把右上角切到「本地模式」再来。", "不能删除"); return; }
            }
            string tail = parts.Count > 1 ? "（整套 " + parts.Count + " 个 vpk）" : "";
            bool fromGame = parts.Exists(delegate(ModItem m) { return m.FromGame; });
            if (MessageBox.Show("删除「" + name + "」" + tail + "？\r\n\r\n· 文件直接从磁盘删掉，删了就是没了"
                + (fromGame ? "\r\n· 这是游戏 addons 里的文件，删掉 = 从游戏里卸掉" : ""),
                "确认删除", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.OK) return;

            int n = 0;
            List<string> failed = new List<string>();
            foreach (ModItem it in parts)
            {
                try
                {
                    string why = Work.DeleteMod(it);
                    if (why == null)
                    {
                        n++;
                        checkedKeys.Remove(it.Key);
                        // 文件没了，工坊里的「已下载」标记也要撤（否则再搜到还显示已下载）
                        if (!string.IsNullOrEmpty(it.WorkshopId))
                        {
                            Workshop.ForgetDownloaded(it.WorkshopId);
                            if (galleryWindow != null && !galleryWindow.IsDisposed) galleryWindow.ForgetDownloaded(it.WorkshopId);
                        }
                    }
                    else { failed.Add(it.Name + "：" + why); Core.Log("WARN", "删除 " + it.Name + " 失败: " + why); }
                }
                catch (Exception ex) { failed.Add(it.Name + "：" + ex.Message); Core.Log("WARN", "删除 " + it.Name + " 失败: " + ex.Message); }
            }
            Core.Log("OK", "方案树里删掉 " + n + " 个 vpk：" + name);
            Core.ScanMods();
            RefreshMods();
            RefreshConflicts();
            if (treeView != null) { RebuildViews(); treeView.Sync(); }
            SetStatus(failed.Count == 0 ? "已删除 " + n + " 个 vpk" : "删了 " + n + " 个，" + failed.Count + " 个没删掉");
            if (failed.Count > 0)
                MessageBox.Show(this, "已删除 " + n + " 个，以下 " + failed.Count + " 个未删除：\r\n\r\n  · "
                    + string.Join("\r\n  · ", failed.ToArray()), "删除未完成", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        /// <summary>方案树里的「用这个替换」：交给树自己去换，位置和勾选都按树的规则走。</summary>
        private void PickInTree(ListView lv)        {
            ListViewItem li = RowTarget(lv);
            if (li == null) { MessageBox.Show("先右键点一行。"); return; }
            if (treeView == null) return;
            treeView.PickRow(li);
        }

        /// <summary>设置这个 MOD 算哪一类、替换什么。分类只有一份：方案树跟着变。</summary>
        internal void SetModCatIn(ListView lv)
        {
            ModGroup g = FirstSelectedGroup(lv);
            if (g == null) { MessageBox.Show("先选中一个 MOD。"); return; }
            SetModCatFor(g);
        }

        /// <summary>给指定的一个 MOD 打开「设置 MOD 分类」（下载页卡片右下角的分类胶囊也走这里，同一个窗口）。</summary>
        internal void SetModCatFor(ModGroup g)
        {
            if (g == null) { MessageBox.Show("先选中一个 MOD。"); return; }
            using (ModCatForm f = new ModCatForm(g))
            {
                if (f.ShowDialog(this) == DialogResult.OK)
                    Core.Log("OK", "分类已保存: " + g.Name + " → " + f.ResultCat
                        + (f.ResultSlot.Length > 0 ? " / " + f.ResultSlot : ""));
            }
            // 窗口里还可能新建/改名/排序过分类，取消也要同步一次
            Catalog.ApplyCats();          // 人工分类落到 ModGroup.Cat 上：树、搜索全跟着走
            if (treeView != null) { RebuildViews(); treeView.Sync(); }
            RefreshMods();
        }

        /// <summary>按 vpk 文件名找回库里那一组：下载记录只存路径，下载页靠它显示「归到哪个位置」。</summary>
        internal ModGroup GroupOfFile(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return null;
            string want = Path.GetFileName(fileName);
            if (want.Length == 0) return null;
            foreach (ModGroup g in Catalog.GroupByKey.Values)
            {
                if (g == null) continue;
                foreach (ModItem p in g.Parts)
                    if (p != null && !string.IsNullOrEmpty(p.Name)
                        && string.Equals(Path.GetFileName(p.Name), want, StringComparison.OrdinalIgnoreCase))
                        return g;
            }
            return null;
        }

        /// <summary>这一组在树里的位置（大类 › 小类 › 位置）；没进任何位置就返回空串。</summary>
        internal string SlotPathOf(ModGroup g)
        {
            if (g == null || treeView == null) return "";
            try
            {
                foreach (Slot s in treeView.Slots)
                {
                    if (s == null || s.Empty || s.Items == null) continue;
                    if (!s.Items.Contains(g)) continue;
                    return (s.Cat.Length > 0 ? s.Cat + " › " : "")
                        + (s.Sub.Length > 0 ? s.Sub + " › " : "") + s.Name;
                }
            }
            catch { }
            return "";
        }

        /// <summary>
        /// 拖拽归类（未归类页拖到树上松手）：与「设置 MOD 分类」走同一份 CatPrefs 持久化，
        /// 归完刷新树、搜索和未归类列表，让被拖的那一行立刻消失。
        /// </summary>
        internal void ApplyCatAssign(ModGroup g, string cat, string slot)
        {
            if (g == null) return;
            CatPrefs.Assign(g, (cat ?? "").Trim(), (slot ?? "").Trim());
            Core.Log("OK", "拖拽归类: " + g.Name + " → " + ((cat ?? "").Trim())
                + (((slot ?? "").Trim()).Length > 0 ? " / " + ((slot ?? "").Trim()) : ""));
            Catalog.ApplyCats();          // 人工分类落到 ModGroup.Cat 上：树、搜索全跟着走
            if (treeView != null) { RebuildViews(); treeView.Sync(); }
            RefreshMods();
        }

        /// <summary>右键点中的那一行。右键时已经把它选中了，所以取第一行选中项。</summary>
        private ListViewItem RowTarget(ListView lv)
        {
            return lv.SelectedItems.Count > 0 ? lv.SelectedItems[0] : null;
        }

        /// <summary>
        /// 这一行到底是哪几个 vpk。
        /// 展开出来的子件行 = 那一个文件；套装行 = 这套里当前勾着的件，一件都没勾就按默认部件（主体+必装+第一个选配）。
        /// </summary>
        private List<ModItem> RowItems(ListView lv)
        {
            List<ModItem> list = new List<ModItem>();
            ListViewItem li = RowTarget(lv);
            if (li == null) return list;
            ModItem single = li.Tag as ModItem;
            if (single != null) { list.Add(single); return list; }
            ModGroup g = li.Tag as ModGroup;
            if (g == null) return list;
            foreach (ModItem p in g.Parts) if (checkedKeys.Contains(p.Key)) list.Add(p);
            if (list.Count == 0) list.AddRange(Catalog.DefaultParts(g));
            return list;
        }

        /// <summary>只装右键点的那一行，别的什么都不动。</summary>
        internal void InstallThisOne(ListView lv)
        {
            ListViewItem li = RowTarget(lv);
            if (li == null) { MessageBox.Show("先在列表里右键点一行。"); return; }
            List<ModItem> sel = RowItems(lv);
            if (sel.Count == 0) { MessageBox.Show("这一行没有对应的 vpk。"); return; }
            string what = sel.Count == 1
                ? sel[0].Name
                : "「" + ((li.Tag as ModGroup) != null ? ((ModGroup)li.Tag).Name : li.Text) + "」的 " + sel.Count + " 个 vpk";
            InstallMods(sel, "只装这个 MOD", what);
        }

        /// <summary>搜索或方案变了：树和标题跟着重排。</summary>
        internal void RefreshMods()
        {
            // 方案树是常驻第一屏：万一扫库还没完就点进来了，树会是空的，扫完这里补一次；
            // 树有内容时只刷新状态点，不重建（搜索打字不至于反复重排）
            if (treeView != null)
            {
                if (treeView.SlotCount == 0) RebuildViews();
                else if (treeView.Visible) treeView.SyncIfSame();   // 正在看树：重扫后状态列、圆点要立刻对上（换了新对象就整棵重建）
                treeView.RefreshPane();                             // 搜索词变了，右边（结果 / 候选）跟着换
            }
            UpdateSel();
            UpdateModCaption();
            RefreshGameNow();
            // 方案总览窗口是树的快照：树里换了 MOD / 开关一变，这边也得重读，
            // 否则窗口开着就是一张旧图（用户实测过）。内嵌画布和独立窗口统一刷新。
            RefreshOverviews();
            // 空库那句引导只在真的空着时成立：下完/装完第一个 MOD 就换回常规状态
            if (emptyStatusShown && Core.ModList.Count > 0) SetPackIdleStatus();
        }

        // ------------------------------------------------ 游戏现状 / 自动回填
        // 「游戏里现在到底装着什么」只有一个来源：游戏 addons 目录里真有这个文件，
        // 并且 left4dead2\addonlist.txt 里这条是 "1"。文件在、开关是 0 = 装过但关着。
        // 以前启动只认配置里记的勾选，换台机器（配置是空的）就显示一片没勾，
        // 明明 63 个 vpk 躺在 addons 里 —— 这正是「拿 U 盘去别的机器」最难受的地方。

        private struct GameNow
        {
            public int Installed, On, Off;
            public HashSet<string> Keys;
            public Dictionary<string, int> Cats;
        }

        private GameNow ReadGameNow()
        {
            GameNow g = new GameNow();
            g.Keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            g.Cats = new Dictionary<string, int>(StringComparer.Ordinal);
            List<ModItem> list = Core.ModList;
            if (list == null) return g;
            for (int i = 0; i < list.Count; i++)
            {
                ModItem m = list[i];
                if (m == null || !(m.FromGame || m.Installed)) continue;
                g.Installed++;
                if (!m.AddonOn) { g.Off++; continue; }   // 装过但关着：不勾，卡片里只报个数
                g.On++;
                if (m.Key != null) g.Keys.Add(m.Key);
                string c = m.Cat == null ? "杂项" : m.Cat;
                int n;
                g.Cats.TryGetValue(c, out n);
                g.Cats[c] = n + 1;
            }
            return g;
        }

        /// <summary>顶栏第二行「N 个已装」和上下文条上的「未识别」胶囊都从这份现状来。</summary>
        private void RefreshGameNow()
        {
            UpdateBrandLine();
            if (Core.ScanInProgress) return;           // 扫库正在重建列表，这时的数字半真半假
            int unk = treeView == null ? 0 : treeView.Unmatched;
            bool wasOn = chipUnmatchOn;
            string wasText = unmatchedText;
            chipUnmatchOn = unk > 0;
            unmatchedText = Lang.F("未识别 {0} 个", unk);
            if (wasOn != chipUnmatchOn || !string.Equals(wasText, unmatchedText, StringComparison.Ordinal))
            {
                if (placeCtxBar != null) placeCtxBar();
            }
        }

        /// <summary>
        /// 启动 / 切游戏目录 / 切工作模式之后统一走这里：
        /// 只要一条勾选都对不上（换了机器、库不在、勾的全是别的机器上的 key），就按游戏现状回填一次。
        /// </summary>
        private void AutoSeedIfNeeded(string when)
        {
            if (!Core.Cfg.AutoSync) return;
            if (Selected().Count > 0) return;
            int n = SeedChecksFromGame(false);
            if (n > 0)
                Core.Log("OK", "自动回填（" + when + "）：游戏里正在用 " + n + " 个 MOD，已勾上（可在设置里关掉「启动时自动回填」）");
            else if (n == 0)
                Core.Log("INFO", "自动回填（" + when + "）：addons 里的 MOD 在 addonlist.txt 里全是关的，没有可勾的");
        }

        /// <summary>把游戏里正在用的那批写进勾选。返回填了几个；-1 = 游戏里一个都没读到，没动。</summary>
        private int SeedChecksFromGame(bool save)
        {
            GameNow g = ReadGameNow();
            if (g.Installed <= 0) return -1;
            checkedKeys.Clear();
            foreach (string k in g.Keys) checkedKeys.Add(k);
            SyncPicks();
            if (save)
            {
                Core.Cfg.Mods = new List<string>(checkedKeys);
                Core.SaveConfig();
            }
            RefreshGameNow();
            return g.Keys.Count;
        }

        /// <summary>
        /// 只重读 left4dead2\addonlist.txt（几 KB，比整库重扫快两个数量级），
        /// 把每条的 1/0 刷回内存里的已装条目。不写任何文件 —— 用户可能刚在游戏里调过开关。
        /// </summary>
        private int RereadAddonList()
        {
            string root = gameRoot.Trim();
            if (!Core.TestGame(root)) return -1;
            Dictionary<string, bool> st = AddonList.Read(root);
            // 顺手看一眼「上次写完到现在，文件是不是被外面动过」（Steam 更新订阅 / 游戏内改开关）。
            // 只报一次，报过就刷新快照，不会每次切回窗口都嘮叨。
            try
            {
                string ext = AddonList.CheckExternal(root);
                if (!string.IsNullOrEmpty(ext)) SetStatus(ext);
            }
            catch { }
            int n = 0;
            List<ModItem> list = Core.ModList;
            if (list == null) return 0;
            foreach (ModItem m in list)
            {
                if (m == null || !(m.FromGame || m.Installed)) continue;
                bool on;
                m.AddonOn = !st.TryGetValue(m.Name, out on) || on;   // 没登记 = 游戏默认启用
                n++;
            }
            return n;
        }

        private DateTime lastQuietSync = DateTime.MinValue;

        /// <summary>
        /// 回到窗口时顺手重读一次 addonlist.txt（只有几 KB，不动磁盘上任何东西）：
        /// 用户在游戏里调过开关、退了游戏切回来，卡片和树上的「开 / 关」当场就是对的，
        /// 不用记得去点「刷新」。勾选一律不动 —— 那是用户的选择，只能由「回填」明确改。
        /// </summary>
        private void QuietSyncAddonList()
        {
            if (initializing || scanning || Core.ScanInProgress) return;
            if (OpGuard.Current != null) return;                      // 装机/还原在跑，别去碰状态
            if ((DateTime.Now - lastQuietSync).TotalSeconds < 3) return;
            lastQuietSync = DateTime.Now;
            if (RereadAddonList() < 0) return;
            if (treeView != null) treeView.SyncIfSame();
            RefreshGameNow();
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            QuietSyncAddonList();
        }

        /// <summary>「刷新」：游戏外面被动过（工坊订阅、手拷 vpk、游戏里调过开关）时重读一遍。</summary>
        private void DoRefreshGame()
        {
            if (scanning || Core.ScanInProgress) { SetStatus("正在扫库，稍等一下"); return; }
            if (btnRefreshLib != null) btnRefreshLib.Enabled = false;
            Core.Log("INFO", "刷新游戏现状：重读 addons 和 addonlist.txt");
            // 重扫在后台跑，后续几件跟着它的回调走；没起得来（已有扫描在跑）就把按钮亮回去
            bool started = RescanMods(delegate
            {
                try
                {
                    RefreshConflicts(true);
                    RereadAddonList();
                    SeedChecksFromGame(true);        // 勾选直接对齐游戏现状（合并后的「刷新」就该这样）
                    RefreshGameNow();
                    Core.Log("OK", "刷新：重扫完成，勾选已按游戏现状对齐");
                }
                finally
                {
                    if (btnRefreshLib != null) btnRefreshLib.Enabled = true;
                }
            });
            if (!started)
            {
                if (btnRefreshLib != null) btnRefreshLib.Enabled = true;
            }
        }

        /// <summary>诊断截图：把「读取中」的骨架占位截一张（--loadshot），确认扫光位置/排版在真机上成立。</summary>
        /// <summary>
        /// 诊断截图：主界面（方案树 / 总览 / 收起左栏各一张）。
        /// 改视觉时全靠这几张对照，不然只能凭印象说"好像好看了"。
        /// </summary>
        /// <summary>
        /// 语言自检：英文模式下把建出来的界面走一遍，找出还写着中文的控件文字。
        /// 词表是按「源码里的中文原句」建的，漏翻不会报错、只会显示中文 ——
        /// 所以必须真的把控件建出来看，光看词表发现不了漏接的地方。
        /// </summary>
        internal int LangSelf()
        {
            for (int i = 0; i < 200 && !Ready; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
            for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(80); }

            List<string> found = new List<string>();
            CollectCjk(this, found, "主窗口");

            // 设置 / 下载列表 / 工坊：这三处是用户点得最多的二级界面
            try
            {
                using (SettingsForm sf = new SettingsForm(this))
                {
                    sf.Show();
                    for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }
                    CollectCjk(sf, found, "设置");
                    Shot(sf, "lang-settings");
                    sf.ShowPageForTest(3);
                    Application.DoEvents();
                    Shot(sf, "lang-settings-about");
                    sf.ShowPageForTest(0);
                    sf.Close();
                }
            }
            catch (Exception ex) { Core.Log("WARN", "LANGSELF 设置窗口: " + ex.Message); }

            try
            {
                using (GalleryForm g = new GalleryForm(this))
                {
                    g.Show();
                    for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }
                    g.ShowDownsForTest();
                    Application.DoEvents();
                    CollectCjk(g, found, "我的下载");
                    Shot(g, "lang-downloads");
                    g.Close();
                }
            }
            catch (Exception ex) { Core.Log("WARN", "LANGSELF 下载页: " + ex.Message); }

            try
            {
                using (GalleryForm gf = new GalleryForm(this))
                {
                    gf.Show();
                    for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }
                    CollectCjk(gf, found, "工坊");
                    Shot(gf, "lang-gallery");
                    gf.Close();
                }
            }
            catch (Exception ex) { Core.Log("WARN", "LANGSELF 工坊窗口: " + ex.Message); }

            Shot(this, "lang-main");

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("英文模式下仍然是中文的控件文字：" + found.Count + " 条");
            foreach (string one in found) sb.AppendLine("  " + one);
            try
            {
                File.WriteAllText(Path.Combine(Core.LogDir, "lang-missing.txt"), sb.ToString(), new System.Text.UTF8Encoding(false));
            }
            catch { }
            Console.WriteLine("LANGSELF 未翻译控件 = " + found.Count);
            Core.Log(found.Count == 0 ? "OK" : "WARN", "LANGSELF 未翻译控件 " + found.Count + " 条（见 lang-missing.txt）");
            return 0;
        }

        /// <summary>递归找还有中文的控件文字（输入框里的内容不算）。</summary>
        private static void CollectCjk(Control root, List<string> found, string where)
        {
            foreach (Control c in root.Controls)
            {
                if (c is TextBox || c is ComboBox || c is ListView || c is RichTextBox) { CollectCjk(c, found, where); continue; }
                string t = null;
                if (c is Label || c is Button || c is CheckBox || c is RadioButton || c is GroupBox || c is TabPage)
                    t = c.Text;
                // 含盘符路径的不算漏翻：目录名本身是中文，翻不了也不该翻
                if (!string.IsNullOrEmpty(t) && Lang.HasCjk(t) && t.IndexOf(":\\", StringComparison.Ordinal) < 0)
                    found.Add(where + " · " + c.GetType().Name + "：" + t);
                CollectCjk(c, found, where);
            }
        }

        internal void MainShot()
        {
            for (int i = 0; i < 200 && !Ready; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
            for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(80); }
            // 只剩深色一套：MAINLIGHT 截浅色那套已经不存在，文件名也不再带 -light 后缀
            Shot(this, "main");
            if (overviewWindow != null && !overviewWindow.IsDisposed) overviewWindow.Close();
            overviewWindow = new OverviewForm(this);
            overviewWindow.FormClosed += delegate { overviewWindow = null; };
            overviewWindow.Show(this);
            Application.DoEvents();
            Application.DoEvents();
            Shot(overviewWindow, "main-overview");
            overviewWindow.Close();
            // 方案弹层（2026-12-03）：加了「× 删方案」后在这里留真机图。
            // 无头环境没有鼠标，悬停态直接把每行的 × 亮出来再截一张。
            try
            {
                if (btnScheme != null)
                {
                    if (pnlScheme != null && pnlScheme.Visible) HideSchemeMenu();
                    ToggleSchemeMenu();
                    Application.DoEvents();
                    Application.DoEvents();
                    try
                    {
                        int nDel = 0; string pos = "";
                        foreach (Control rc in pnlScheme.Controls)
                            foreach (Control cc in rc.Controls)
                            {
                                Label lb0 = cc as Label;
                                if (lb0 != null && lb0.Text == "×") { nDel++; pos += " [" + lb0.Left + "," + lb0.Top + " w" + lb0.Width + " vis" + lb0.Visible + "]"; }
                            }
                        Core.Log("INFO", "SCHEME 菜单 " + pnlScheme.Width + "x" + pnlScheme.Height + " 行 " + pnlScheme.Controls.Count + " 个× " + nDel + pos);
                    }
                    catch (Exception exm) { Core.Log("FAIL", "SCHEME 探针 " + exm.Message); }
                    Shot(this, "main-scheme");
                    if (pnlScheme != null)
                    {
                        foreach (Control rowC in pnlScheme.Controls)
                            foreach (Control cc in rowC.Controls)
                            {
                                Label lb = cc as Label;
                                if (lb != null && lb.Text == "×") { lb.Visible = true; lb.ForeColor = Theme.Warn; }
                            }
                    }
                    // 换成真判断：只把第一行当成「鼠标停在这一行」来画，其它行照旧藏着
                    if (schemeDelRows.Count > 0)
                    {
                        if (schemeHover != null) schemeHover.Stop();     // 截图期间别让轮询按真实鼠标把它覆盖掉
                        Rectangle rrA = schemeDelRows[0].RectangleToScreen(schemeDelRows[0].ClientRectangle);
                        UpdateSchemeHoverAt(new Point(rrA.Left + 30, rrA.Top + rrA.Height / 2));
                    }
                    Application.DoEvents();
                    Shot(this, "main-scheme-hover");
                    // 悬停可点自检（2026-12-03 用户反馈「完全点不了」）：
                    // 直接喂屏幕坐标给判断函数，不依赖真实鼠标（无头会话里 Cursor.Position 可能动不了）
                    try
                    {
                        if (schemeDelRows.Count > 0 && schemeDelBtns.Count > 0)
                        {
                            Panel rw0 = schemeDelRows[0];
                            Label lx0 = schemeDelBtns[0];
                            Rectangle rr0 = rw0.RectangleToScreen(rw0.ClientRectangle);
                            Rectangle xr0 = lx0.RectangleToScreen(lx0.ClientRectangle);
                            Point keep = Cursor.Position;
                            Cursor.Position = new Point(rr0.Left + 30, rr0.Top + rr0.Height / 2);
                            bool moved = Cursor.Position == new Point(rr0.Left + 30, rr0.Top + rr0.Height / 2);
                            UpdateSchemeHoverAt(new Point(rr0.Left + 30, rr0.Top + rr0.Height / 2));
                            bool onRow = lx0.Visible;
                            UpdateSchemeHoverAt(new Point(xr0.Left + xr0.Width / 2, xr0.Top + xr0.Height / 2));
                            bool onX = lx0.Visible;
                            bool amber = lx0.ForeColor == Theme.Warn;
                            bool hitX = xr0.Contains(new Point(xr0.Left + xr0.Width / 2, xr0.Top + xr0.Height / 2));
                            UpdateSchemeHoverAt(new Point(rr0.Left - 40, rr0.Top - 40));
                            bool offRow = lx0.Visible;
                            Cursor.Position = keep;
                            Core.Log("INFO", "SCHEME 悬停自检：行上亮=" + onRow + " 挪到×仍亮=" + onX + " 琥珀=" + amber + " 行外藏=" + (!offRow) + " 真鼠标可动=" + moved);
                        }
                    }
                    catch (Exception exh) { Core.Log("FAIL", "SCHEME 悬停自检塌了：" + exh.Message); }

                    // 删除自检（无头也能跑）：造一个临时方案 → 走真删除路径 → 校验顶部回退、文件消失、列表重建
                    try
                    {
                        Profile tmpP = new Profile();
                        tmpP.Name = "删除自检";
                        ProfileStore.Save(tmpP);
                        bool had = ProfileStore.Load("删除自检") != null;
                        selectedProfile = "删除自检";
                        SyncSchemeButton();
                        DoDeleteProfile("删除自检");
                        Application.DoEvents(); Application.DoEvents();
                        bool gone = ProfileStore.Load("删除自检") == null;
                        bool btnBack = btnScheme.Text == Lang.S("当前选择") + " ▾";
                        Core.Log("INFO", "SCHEME 删除自检：建好=" + had + " 文件已删=" + gone + " 顶部=" + btnScheme.Text + " 残留选中=" + (selectedProfile.Length == 0 ? "无" : selectedProfile));
                        Shot(this, "main-scheme-deleted");
                    }
                    catch (Exception exd) { Core.Log("FAIL", "SCHEME 删除自检塌了：" + exd.Message); }
                    HideSchemeMenu();
                }
            }
            catch { }
            // 差异摘要搬家自检（2026-12-04）：切一套「和当前勾选一致」的方案 → 那行字应出现在上下文条
            // （不再压在预览图上），并且 5 秒后自己消失。断言：先 Visible=true，等 5.5 秒后 Visible=false。
            try
            {
                Profile tmpD = new Profile();
                tmpD.Name = "回执自检";
                foreach (string k in checkedKeys) tmpD.Mods.Add(k);
                ProfileStore.Save(tmpD);
                SwitchToProfile("回执自检");
                Application.DoEvents(); Application.DoEvents();
                bool on = lblSchemeDiff != null && lblSchemeDiff.Visible;
                string txt = lblSchemeDiff == null ? "" : lblSchemeDiff.Text;
                int topInBar = lblSchemeDiff == null ? -1 : lblSchemeDiff.Parent == ctxBar ? lblSchemeDiff.Top : -999;
                Shot(this, "main-diff-on");
                for (int i = 0; i < 70; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(100); }   // 7 秒，越过 5 秒窗口
                bool off = lblSchemeDiff == null || !lblSchemeDiff.Visible;
                Core.Log("INFO", "SCHEME 回执自检：切完显示=" + on + " 文案「" + txt + "」 条内y=" + topInBar
                    + " 5.5 秒后隐藏=" + off);
                Shot(this, "main-diff-off");
                selectedProfile = "";
                ProfileStore.Delete("回执自检");
                SyncSchemeButton();
                HideSchemeDiff();
                Application.DoEvents();
            }
            catch (Exception exr) { Core.Log("FAIL", "SCHEME 回执自检塌了：" + exr.Message); }

            Core.Log("INFO", "MAIN 截图完成");
        }

        /// <summary>
        /// 自检（--statesshot）：缺件 / 有更新 / 配套 三类状态的真机复核。
        /// 样本由 Program.PrepareStatesSample 造在 C:\temp\statesshot，界面扫的就是那个假游戏目录。
        /// 断言只看数量与文案有没有出来，不认具体 MOD 名字 —— 样本是从库里随手挑的，换台机器内容就不同。
        /// 返回不通过的条数（当退出码用）。
        /// </summary>
        internal int StateShot()
        {
            for (int i = 0; i < 200 && !Ready; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
            for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(80); }
            int bad = 0;
            int mods = 0, broken = 0, upd = 0, sets = 0, groups = 0, marked = 0;
            string firstBad = "", firstUpd = "";
            ModGroup badGroup = null, updGroup = null;
            try
            {
                foreach (ModGroup g in Catalog.Groups)
                {
                    groups++;
                    if (g.IsSet) sets++;
                    if (g.Flag == "bad" && badGroup == null) { badGroup = g; firstBad = g.Name; }
                    if (g.Flag == "upd" && updGroup == null) { updGroup = g; firstUpd = g.Name; }
                    if (Catalog.MarkOf(g).Length > 0) marked++;
                }
                foreach (ModItem m in Core.ModList)
                {
                    if (m == null || string.IsNullOrEmpty(m.WorkshopId)) continue;
                    mods++;
                    WsState.Info st = WsState.Of(m.WorkshopId);
                    if (st.State == WsState.Broken) broken++;
                    else if (st.State == WsState.HasUpdate) upd++;
                }
            }
            catch (Exception ex) { Core.Log("FAIL", "STATESSHOT 统计塌了: " + ex.Message); bad++; }

            // 状态行：坏包 > 0 时必须是 Accent 色，并且确实有字（文案随语言变，这里只认颜色与非空）
            bool statusHasText = lblStatus != null && lblStatus.Text.Length > 0;
            bool statusAccent = lblStatus != null && lblStatus.ForeColor == Theme.Accent;

            if (mods == 4) Core.Log("OK", "STATESSHOT 扫到 4 个订阅 vpk"); else { Core.Log("FAIL", "STATESSHOT 扫到 " + mods + " 个订阅 vpk（应为 4）"); bad++; }
            if (groups == 3) Core.Log("OK", "STATESSHOT 归成 3 个 MOD（配套并进主 MOD）"); else { Core.Log("FAIL", "STATESSHOT 归成 " + groups + " 个 MOD（应为 3）"); bad++; }
            if (sets == 1) Core.Log("OK", "STATESSHOT 组合装 1 个（部件挂主）"); else { Core.Log("FAIL", "STATESSHOT 组合装 " + sets + " 个（应为 1）"); bad++; }
            if (broken == 1) Core.Log("OK", "STATESSHOT 缺件 1 个：" + firstBad); else { Core.Log("FAIL", "STATESSHOT 缺件 " + broken + " 个（应为 1）"); bad++; }
            if (upd == 1) Core.Log("OK", "STATESSHOT 有更新 1 个：" + firstUpd); else { Core.Log("FAIL", "STATESSHOT 有更新 " + upd + " 个（应为 1）"); bad++; }
            if (marked >= 2) Core.Log("OK", "STATESSHOT 列表标记行 " + marked + " 行"); else { Core.Log("FAIL", "STATESSHOT 列表标记行 " + marked + " 行（应 ≥2）"); bad++; }
            if (statusHasText) Core.Log("OK", "STATESSHOT 状态行「" + lblStatus.Text + "」"); else { Core.Log("FAIL", "STATESSHOT 状态行是空的"); bad++; }
            if (statusAccent) Core.Log("OK", "STATESSHOT 状态行用时 Accent 色（告警态）"); else { Core.Log("FAIL", "STATESSHOT 状态行没用 Accent 色"); bad++; }

            // 两张真机图：先停在缺件那个位置，再挪到有更新那个位置
            ShowTree();
            Application.DoEvents();
            string badSlot = SlotKeyOf(badGroup);
            string updSlot = SlotKeyOf(updGroup);
            if (badSlot != null)
            {
                treeView.SelectSlot(badSlot, true);
                for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }
                Shot(this, "states-broken");
            }
            else Core.Log("WARN", "STATESSHOT 找不到缺件那一行在树上哪个位置");
            if (updSlot != null && updSlot != badSlot)
            {
                treeView.SelectSlot(updSlot, true);
                for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }
                Shot(this, "states-update");
            }
            else if (updSlot != null) Core.Log("INFO", "STATESSHOT 缺件与有更新在同一个位置，只留一张图");
            else Core.Log("WARN", "STATESSHOT 找不到有更新那一行在树上哪个位置");

            string rep = "mods=" + mods + " groups=" + groups + " sets=" + sets + " broken=" + broken + " upd=" + upd
                + " marked=" + marked + " status=" + (statusHasText ? lblStatus.Text : "(空)")
                + " bad=" + bad + " → " + (bad == 0 ? "PASS" : "FAIL");
            try { File.WriteAllText(Path.Combine(Core.LogDir, "statesshot.txt"), rep + "\r\n", new UTF8Encoding(false)); }
            catch { }
            Core.Log(bad == 0 ? "OK" : "FAIL", "STATESSHOT " + rep);
            return bad;
        }

        /// <summary>自检用：这个分组落在树上哪个槽位（找不到返回 null）。按主体部件的 Key 对，不按名字猜。</summary>
        private string SlotKeyOf(ModGroup g)
        {
            if (g == null || g.Main == null || treeView == null) return null;
            try
            {
                foreach (Slot s in treeView.Slots)
                {
                    if (s == null || s.Items == null) continue;
                    foreach (ModGroup sg in s.Items)
                        if (sg != null && sg.Main != null && string.Equals(sg.Main.Key, g.Main.Key, StringComparison.Ordinal)) return s.Key;
                }
            }
            catch { }
            return null;
        }

        internal void LoadingShot()
        {
            for (int i = 0; i < 200 && !Ready; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
            // Ready 是在初始化末尾那串 UI 更新之前置位的：先把手头排队的 ShowTree 跑完，
            // 否则它会把刚铺上的骨架一起收掉，截出来是一张"已经加载好"的图。
            for (int i = 0; i < 6; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(80); }
            ShowLoading("正在读取 U 盘上的 MOD 库…", "第一次启动或刚更新完可能要等几秒，别急着关", true);
            Application.DoEvents();
            // 等扫光走到中段再截，否则截到的是起点那一帧（看不出有没有动效）
            for (int i = 0; i < 8; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(120); }
            try
            {
                Shot(this, "loading");
                // 自绘控件的真容：直接调它的 Render 画进图里（DrawToBitmap 抓不到自绘控件）
                if (lblLoading != null)
                {
                    using (Bitmap p = new Bitmap(Math.Max(1, lblLoading.Width), Math.Max(1, lblLoading.Height)))
                    using (Graphics pg = Graphics.FromImage(p))
                    {
                        lblLoading.Render(pg);
                        p.Save(System.IO.Path.Combine(Core.LogDir, "loading_pane.png"), System.Drawing.Imaging.ImageFormat.Png);
                    }
                    // 细条形态（已有内容、只是在重扫）单独存一张
                    ShowLoading("正在按新游戏目录重扫…", @"c:\storygames\8007\steamapps\common\Left 4 Dead 2", false);
                    Application.DoEvents();
                    if (lblLoading != null)
                    {
                        using (Bitmap p2 = new Bitmap(Math.Max(1, lblLoading.Width), Math.Max(1, lblLoading.Height)))
                        using (Graphics pg2 = Graphics.FromImage(p2))
                        {
                            lblLoading.Render(pg2);
                            p2.Save(System.IO.Path.Combine(Core.LogDir, "loading_strip.png"), System.Drawing.Imaging.ImageFormat.Png);
                            // 3 倍放大一份：小字在 1x 下看不出是被裁了还是只是细
                            using (Bitmap big = new Bitmap(p2.Width * 3, p2.Height * 3))
                            using (Graphics bg = Graphics.FromImage(big))
                            {
                                bg.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                                bg.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                                bg.DrawImage(p2, 0, 0, big.Width, big.Height);
                                big.Save(System.IO.Path.Combine(Core.LogDir, "loading_strip_3x.png"), System.Drawing.Imaging.ImageFormat.Png);
                            }
                        }
                    }
                    ShowLoading("正在读取 U 盘上的 MOD 库…", "第一次启动或刚更新完可能要等几秒，别急着关", true);
                    Application.DoEvents();
                }
                Core.Log("INFO", "LOAD 截图已保存 loading.png（" + ClientSize.Width + "x" + ClientSize.Height + "）");
            }
            catch (Exception ex) { Core.Log("FAIL", "LOAD 截图失败: " + ex.Message); }
        }

        /// <summary>
        /// 工坊页面冒烟：构造 + 填样例 + 换尺寸 + 详情页，不联网。
        /// 加这条是因为 v2.53.1 真栽在这儿 —— 构造函数里一个字段忘了 new，编译器不报，
        /// --layoutself 又不构造工坊窗口，结果一点「工坊」就 NRE 崩掉。
        /// </summary>
        /// <summary>自检用：把窗口按逻辑内容抓成 PNG（DrawToBitmap，比 PrintWindow 稳，离屏窗口也能拍全）。</summary>
        private void DumpForm(Form f, string name)
        {
            try
            {
                using (Bitmap bmp = new Bitmap(f.Width, f.Height))
                {
                    f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                    bmp.Save(Path.Combine(Core.LogDir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            catch (Exception ex) { Core.Log("WARN", "DumpForm " + name + ": " + ex.Message); }
        }

        internal int WorkshopSmoke()   // 自检：同时把两个窗口图标存一份出来看效果
        {
            // 工坊页面同样得在自检里真的构造一次 —— 漏了这步，「字段忘了 new」这种 NRE
            // 会一路混到 release 才被截图发现。
            // 结果「字段忘了 new」这种 NRE 一路混到 release 才被截图发现。
            try
            {
                int bad = 0;
                using (GalleryForm g = new GalleryForm(this))
                {
                    g.FillSample();
                    g.StartPosition = FormStartPosition.Manual;
                    g.Location = new Point(-4000, -4000);
                    g.Show();
                    g.ClientSize = new Size(Dpi.S(900), Dpi.S(620));
                    g.ClientSize = new Size(Dpi.S(1400), Dpi.S(880));
                    g.ShowDetailForTest(0);
                    g.ClientSize = new Size(Dpi.S(1180), Dpi.S(780));
                    Application.DoEvents();
                    bad += AuditLayout(g, "工坊画廊");
                }
                using (GalleryForm g2 = new GalleryForm(this))
                {
                    g2.StartPosition = FormStartPosition.Manual;
                    g2.Location = new Point(-4000, -4000);
                    g2.Show();
                    g2.ShowDownsForTest();
                    Application.DoEvents();
                    bad += AuditLayout(g2, "我的下载页");
                    g2.Close();
                }
                using (KeyGuideForm kg = new KeyGuideForm(""))
                {
                    kg.StartPosition = FormStartPosition.Manual;
                    kg.Location = new Point(-4000, -4000);
                    kg.Show();
                    Application.DoEvents();
                    bad += AuditLayout(kg, "密钥向导");
                    DumpForm(kg, "keyguide");
                }
                using (LaunchCatalogForm lc = new LaunchCatalogForm())
                {
                    lc.StartPosition = FormStartPosition.Manual;
                    lc.Location = new Point(-4000, -4000);
                    lc.Show();
                    Application.DoEvents();
                    bad += AuditLayout(lc, "启动项组合");
                    lc.ClientSize = new Size(Dpi.S(760), Dpi.S(560));
                    Application.DoEvents();
                    bad += AuditLayout(lc, "启动项组合 窄");
                    lc.ClientSize = new Size(Dpi.S(1200), Dpi.S(800));
                    Application.DoEvents();
                    bad += AuditLayout(lc, "启动项组合 宽");
                    DumpForm(lc, "launch");
                }
                using (UpdateForm uf = new UpdateForm(new List<Workshop.UpdateInfo>()))
                {
                    uf.StartPosition = FormStartPosition.Manual;
                    uf.Location = new Point(-4000, -4000);
                    uf.Show();
                    Application.DoEvents();
                    bad += AuditLayout(uf, "更新选择");
                    uf.ClientSize = new Size(Dpi.S(620), Dpi.S(400));
                    Application.DoEvents();
                    bad += AuditLayout(uf, "更新选择 最小");
                    DumpForm(uf, "update");
                }
                try
                {
                    Theme.WindowIcon("shop").ToBitmap().Save(Path.Combine(Core.LogDir, "icon-shop.png"));
                    Theme.WindowIcon("down").ToBitmap().Save(Path.Combine(Core.LogDir, "icon-down.png"));
                    Theme.WindowIcon("grid").ToBitmap().Save(Path.Combine(Core.LogDir, "icon-grid.png"));
                }
                catch { }
                Core.Log("INFO", "GAL 画廊：构造 / 样例卡片 / 详情页 / 三种尺寸重排 都正常");
                return bad;
            }
            catch (Exception ex)
            {
                Core.Log("FAIL", "GAL 画廊塌了: " + ex.GetType().Name + " " + ex.Message);
                return 1;
            }
        }

        private GalleryForm galleryWindow;    // 画廊页面（顶栏「工坊」进的就是它）

        /// <summary>
        /// 画廊自检：建窗 + 样例数据 + 截图（卡片墙一张、详情页一张）。
        /// 样例模式不联网，缩略图用代码画的色块，能看出卡片比例与裁切对不对。
        /// </summary>
        /// <summary>自检：工坊骨架是否铺满视口（不缺口）。返回失败条数。</summary>
        internal int GallerySelf()
        {
            for (int i = 0; i < 200 && !Ready; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(20); }
            using (GalleryForm f = new GalleryForm(this))
            {
                f.Show();
                Application.DoEvents();
                int bad = f.SkeletonSelfTest();
                f.Close();
                return bad;
            }
        }

        /// <summary>自检截图：真实工坊物件（含配套/合集）的详情页，看清单有没有排出来。</summary>
        internal int GalleryDetailShot(string id)
        {
            try
            {
                // --galdetail=downs:ID = 模拟「我的下载」里点卡片进详情（2026-12-04 加，
                // 用来对比两个入口的头部信息是不是一致）。不带前缀仍是工坊路径。
                bool fromDowns = id.StartsWith("downs:", StringComparison.Ordinal);
                string realId = fromDowns ? id.Substring(6).Trim() : id;
                List<WsItem> one = null;
                if (!fromDowns)
                {
                    one = Workshop.Fetch(new List<string>(new string[] { realId }));
                    if (one == null || one.Count == 0) { Core.Log("FAIL", "GALSHOT 接口无返回 " + realId); return 1; }
                }
                using (GalleryForm f = new GalleryForm(this))
                {
                    f.Show();
                    Application.DoEvents();
                    if (fromDowns) f.OpenDetailFromDowns(realId, "");
                    else f.ShowItem(one[0]);
                    // 12-03：图集要多抓一次页面，3 秒不够，放到 9 秒（无头探针专用，不影响开窗速度）
                    for (int i = 0; i < 180; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                    // 正文图片是后台逐张下的，截图前多等一会儿，否则拍到一片空格子（看不出成没成）
                    for (int i = 0; i < 60; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                    Shot(f, fromDowns ? "downs-entry-detail" : "gallery-real-detail");
                    Core.Log("INFO", "GALSHOT 探针 " + f.DetailProbe());
                    // 评论翻页自检：真点一次「看更多评论」，看条数有没有涨（2026-12-03）
                    int cmtBefore = f.CommentCount;
                    f.MoreCommentsForTest();
                    for (int i = 0; i < 240 && f.CommentCount <= cmtBefore; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                    Core.Log("INFO", "GALSHOT 翻页自检：前=" + cmtBefore + " 后=" + f.CommentCount + " | " + f.DetailProbe());
                    Shot(f, "gallery-detail-more");
                    // 最小窗也看一眼：900x620 下正文/评论/配套有没有挤爆（2026-12-03）
                    f.ClientSize = Dpi.Sz(900, 620);
                    Application.DoEvents();
                    Core.Log("INFO", "GALSHOT 小窗探针 " + f.DetailProbe());
                    Shot(f, "gallery-real-detail-min");
                    f.ClientSize = Dpi.Sz(1180, 780);
                    Application.DoEvents();
                    // 返回逻辑自检（2026-12-03）：详情 → 点配套（压栈）→ 返回应回上一条 → 再返回才回卡片墙
                    if (f.NavDepForTest())
                    {
                        Application.DoEvents();
                        Core.Log("INFO", "GALSHOT 返回自检① 点开配套后 " + f.BackForTest() + "（期望 栈=0 在=" + id + "）");
                        Core.Log("INFO", "GALSHOT 返回自检② 再按返回 " + f.BackForTest() + "（期望 在=卡片墙）");
                    }
                    else Core.Log("INFO", "GALSHOT 返回自检：没有配套可点，按一次返回 " + f.BackForTest() + "（期望 在=卡片墙 键=×）");Core.Log("INFO", "GALSHOT 已截图（" + (fromDowns ? "downs-entry-detail" : "gallery-real-detail") + ".png，" + (one != null && one.Count > 0 ? one[0].Title : realId) + "）");
                    f.Close();
                }
                return 0;
            }
            catch (Exception ex) { Core.Log("FAIL", "GALSHOT 塌了: " + ex.Message); return 1; }
        }

        internal void GalleryShot()
        {
            using (GalleryForm f = new GalleryForm(this))
            {
                f.FillSample();
                f.Show();
                Application.DoEvents();
                Application.DoEvents();
                Shot(f, "gallery");
                // 滚动验证：同一窗口滚一段再截一张 —— 两张图内容不同才说明滚动真的在动
                f.ScrollForTest(Dpi.S(420));
                Application.DoEvents();
                Application.DoEvents();
                Shot(f, "gallery-scrolled");
                f.ScrollForTest(0);
                f.ShowDetailForTest(0);
                Application.DoEvents();
                Application.DoEvents();
                Shot(f, "gallery-detail");
                // 第三条：脏数据（没有预览图 / 没有介绍 / 没有直链）的空态，看占位文案会不会缺
                f.ShowDetailForTest(int.MaxValue);
                Application.DoEvents();
                Application.DoEvents();
                Shot(f, "gallery-nopreview");
                // 骨架屏：搜索中应该立刻有占位卡，而不是一面空墙
                f.SkeletonForTest();
                Application.DoEvents();
                Application.DoEvents();
                Shot(f, "gallery-skeleton");
                // 最小尺寸：顶栏新加了「下载列表」，900 宽下不该挤成两行或盖住搜索框
                f.ClientSize = Dpi.Sz(900, 620);
                Application.DoEvents();
                Application.DoEvents();
                Shot(f, "gallery-min");
                f.ClientSize = Dpi.Sz(1180, 780);
                Application.DoEvents();
                // 空态：没搜到 / 搜索失败时应该有说明，不是一片背景色
                f.EmptyForTest("搜索失败", "The operation has timed out");
                Application.DoEvents();
                Application.DoEvents();
                Shot(f, "gallery-empty");
                f.Close();
            }
        }

        /// <summary>
        /// 诊断截图：下载列表窗口。空态一张、有记录一张 —— 这个窗口是新加的，
        /// 按钮/列宽在 125% DPI 下挤不挤，只能看图确认。
        /// </summary>
        internal void DownsShot()
        {
            using (GalleryForm g = new GalleryForm(this))
            {
                g.Show();
                Application.DoEvents();
                Application.DoEvents();
                Core.Log("INFO", "DOWNSHOT 探针 " + g.ShowDownsForTest());
                // 等「列表真的建出来、而且已经自绘过一帧」再拍（最多 8 秒）：
                // 以前固定等 320ms，机器忙时拍到整页空白（同一条命令两次执行，一张有内容、一张全黑）。
                DateTime t0 = DateTime.Now;
                while ((g.DownsCountForTest() <= 0 || g.DownsChipCountForTest() <= 0)
                       && (DateTime.Now - t0).TotalMilliseconds < 8000)
                {
                    g.Refresh();
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(60);
                }
                for (int i = 0; i < 4; i++) { Application.DoEvents(); System.Threading.Thread.Sleep(60); }
                g.Refresh();
                Application.DoEvents();
                Core.Log("INFO", "DOWNSHOT 行 dump " + g.DownsRowsForTest());
                Core.Log("INFO", "DOWNSHOT 按钮 " + g.DownsButtonsForTest());
                // 右栏是嵌套面板，PrintWindow 会漏掉它的子控件（截出来一整块黑），所以另存一张只画右栏的图
                try { g.DownsPanelShotForTest(Path.Combine(Core.LogDir, "downloads-right.png")); } catch { }
                Shot(g, "downloads-real");
                // 抓完这一下才会真的走一遍自绘（PrintWindow 会触发 WM_PRINT），胶囊矩形到这时才填好
                Core.Log("INFO", "DOWNSHOT 分类胶囊 " + g.DownsChipsForTest());   // 画在哪就得能点哪
                g.Close();
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);
        private const uint PW_RENDERFULLCONTENT = 0x2;   // Win8.1+：抓 DWM 合成后的真实内容，被遮挡也照抓

        private void Shot(Form f, string name)
        {
            // 三种抓法按可靠性排序：
            // 1. PrintWindow+RENDERFULLCONTENT —— 取本窗口合成后的像素，被别的窗口盖住也照抓（用户在打游戏也行）
            //    机器忙时会抓到"只有外框、内容全空"的一张（返回成功但子面板没画上去），所以连抓 3 次、中间强推一次重绘
            // 2. CopyFromScreen —— 拷屏幕，最真实但会被上层窗口污染
            // 3. DrawToBitmap（WM_PRINT）—— 兜底；但对「滚动到可视区外的自绘内容」渲染不全，
            //    实测卡片墙滚到底第 5 排在截图里是空白，几何日志却是对的 —— 只能当最后手段
            // 自检窗口从不显形，自绘控件（分段控件、卡片墙、下载页）头一帧常常还没画过，抓出来是黑的：
            // 连抓好几张、拿最后一张（同名覆盖），实测第二张就正常了（2026-12-04）。
            bool got = false;
            for (int i = 0; i < 3; i++)
            {
                f.Refresh();
                f.Update();
                Application.DoEvents();
                if (ShotByPrintWindow(f, name)) got = true;
                System.Threading.Thread.Sleep(200);
            }
            if (got) return;
            try
            {
                using (Bitmap b = new Bitmap(f.Width, f.Height))
                {
                    Point tl = f.PointToScreen(Point.Empty);
                    using (Graphics g = Graphics.FromImage(b))
                        g.CopyFromScreen(tl, Point.Empty, b.Size);
                    b.Save(System.IO.Path.Combine(Core.LogDir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                }
                Core.Log("INFO", "GAL 截图(CopyFromScreen) " + name + ".png（" + f.Width + "x" + f.Height + "）");
                return;
            }
            catch (Exception ex) { Core.Log("WARN", "GAL 屏幕拷贝失败，退 DrawToBitmap: " + ex.Message); }
            try
            {
                using (Bitmap b = new Bitmap(f.Width, f.Height))
                {
                    f.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
                    b.Save(System.IO.Path.Combine(Core.LogDir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                }
                Core.Log("WARN", "GAL 截图(DrawToBitmap，可能缺滚动区) " + name + ".png");
            }
            catch (Exception ex2) { Core.Log("FAIL", "GAL 截图失败 " + name + ": " + ex2.Message); }
        }

        private bool ShotByPrintWindow(Form f, string name)
        {
            try
            {
                if (!f.IsHandleCreated) return false;
                using (Bitmap b = new Bitmap(f.Width, f.Height))
                using (Graphics g = Graphics.FromImage(b))
                {
                    IntPtr hdc = g.GetHdc();
                    bool ok = PrintWindow(f.Handle, hdc, PW_RENDERFULLCONTENT);
                    g.ReleaseHdc(hdc);
                    if (!ok) return false;
                    // 全背景 = 抓了个寂寞（有的系统上 RenderFullContent 不可用会返回黑/白块）；
                    // 中间整块纯色 = 子面板还没画上去，同样是空壳
                    if (IsBlank(b) || IsBlankCenter(b)) return false;
                    b.Save(System.IO.Path.Combine(Core.LogDir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                    Core.Log("INFO", "GAL 截图(PrintWindow) " + name + ".png（" + f.Width + "x" + f.Height + "）");
                    return true;
                }
            }
            catch (Exception ex) { Core.Log("WARN", "GAL PrintWindow 失败: " + ex.Message); return false; }
        }

        /// <summary>粗查是不是整片纯色（PrintWindow 不可用时的典型症状）。</summary>
        private static bool IsBlank(Bitmap b)
        {
            Color c0 = b.GetPixel(5, 5);
            for (int y = 10; y < b.Height; y += 24)
                for (int x = 10; x < b.Width; x += 24)
                {
                    Color c = b.GetPixel(x, y);
                    if (Math.Abs(c.R - c0.R) + Math.Abs(c.G - c0.G) + Math.Abs(c.B - c0.B) > 30) return false;
                }
            return true;
        }

        /// <summary>只看画面中间那一块的「有没有内容」：整块纯色就说明子面板还没画上去（PrintWindow 抓到的是空壳）。</summary>
        private static bool IsBlankCenter(Bitmap b)
        {
            int x0 = b.Width / 4, x1 = b.Width * 3 / 4;
            int y0 = b.Height / 4, y1 = b.Height * 3 / 4;
            Color c0 = b.GetPixel(x0 + 5, y0 + 5);
            for (int y = y0; y < y1; y += 12)
                for (int x = x0; x < x1; x += 12)
                {
                    Color c = b.GetPixel(x, y);
                    if (Math.Abs(c.R - c0.R) + Math.Abs(c.G - c0.G) + Math.Abs(c.B - c0.B) > 30) return false;
                }
            return true;
        }

        /// <summary>
        /// 顶栏「工坊」→ 画廊（用图找 MOD）。下载管理在画廊顶栏。
        /// 两种活法：不知道装什么时看图扫；知道要哪几个时进列表一次勾完。
        /// </summary>
        /// <summary>方案树推荐区点一张：打开工坊并把这个位置对应的搜索词填进去（同一个窗口，不另开）。</summary>
        /// <summary>
        /// 下载列表里删掉一个文件之后：抹掉「已下载」标记、刷新方案树和游戏现状。
        /// 以前只删文件，树和标记都不动，于是工坊里还显示「已下载」。
        /// </summary>
        internal void AfterDownloadDeleted(string workshopId)
        {
            try
            {
                Workshop.ForgetDownloaded(workshopId);
                if (galleryWindow != null && !galleryWindow.IsDisposed) galleryWindow.ForgetDownloaded(workshopId);
                RescanMods();
                Core.Log("INFO", "工坊：已删除后刷新（id=" + workshopId + "）");
            }
            catch (Exception ex) { Core.Log("WARN", "删除后刷新失败: " + ex.Message); }
        }

        internal void OpenWorkshopFor(string query) { OpenWorkshopFor(query, null); }

        /// <summary>
        /// 右键「打开工坊详情页」：单开一个只显示这一条的窗口（返回 = 关闭，回主界面）。
        /// 原来是把这一条塞进共用的工坊窗口 —— 用户可能正开着画廊在搜别的东西，塞进去等于顶掉他的现场，
        /// 而且从那里返回只会回卡片墙，回不到主界面（2026-12-03 用户要求返回上一个界面）。
        /// </summary>
        internal void OpenDetailWindow(WsItem it)
        {
            if (it == null) return;
            GalleryForm f = new GalleryForm(this);
            f.DetailOnly = true;
            f.Show(this);
            f.ShowItem(it);
        }

        /// <summary>item 不为空就直达它的详情页（推荐区点一张），否则只按搜索词打开。</summary>
        internal void OpenWorkshopFor(string query, WsItem item)
        {
            OpenWorkshop();
            try
            {
                if (galleryWindow == null || galleryWindow.IsDisposed) return;
                if (item != null) galleryWindow.ShowItemFrom(query, item);
                else galleryWindow.SetQuery(query);
            }
            catch { }
        }

        /// <summary>
        /// 工坊下载完成后自动刷新：重扫库 → 重建方案树 → 刷新列表/冲突/游戏现状。
        /// 传了刚下载的文件名就把它们**自动启用**（写 addonlist=1）；没传就只重扫，不动别的勾选。
        /// </summary>
        internal void RefreshAfterImport(params string[] downloaded)
        {
            Core.Log("INFO", "工坊下载完成：后台重扫库，扫完重建方案树");
            RescanMods(delegate
            {
                try
                {
                    RefreshConflicts(true);
                    if (treeView != null) { RebuildViews(); treeView.Sync(); }
                    RefreshMods();
                    if (downloaded != null && downloaded.Length > 0) EnableDownloaded(downloaded);
                    RefreshGameNow();
                    Core.Log("OK", "自动刷新完成");
                }
                catch (Exception ex) { Core.Log("WARN", "下载后自动刷新失败: " + ex.Message); }
            });
        }

        /// <summary>刚下载落库的 MOD 直接启用：勾上默认部件 + addonlist 写 1，进游戏马上生效。</summary>
        private void EnableDownloaded(string[] fileNames)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string n in fileNames)
            {
                if (string.IsNullOrEmpty(n)) continue;
                string b = Path.GetFileName(n);
                if (b.Length > 0) names.Add(b);
            }
            if (names.Count == 0) return;
            int hits = 0;
            foreach (ModGroup g in new List<ModGroup>(Catalog.GroupByKey.Values))
            {
                bool hit = false;
                foreach (ModItem p in g.Parts)
                {
                    if (p == null || string.IsNullOrEmpty(p.FullPath)) continue;
                    if (names.Contains(Path.GetFileName(p.FullPath))) { hit = true; break; }
                }
                if (!hit) continue;
                // 同位置是单选：先把这一位置其它的关掉，再勾这套（和方案树里点候选同一条路径）
                Slot slot = null;
                try
                {
                    if (treeView != null)
                        foreach (Slot s2 in treeView.Slots)
                            if (s2 != null && s2.Items.Contains(g)) { slot = s2; break; }
                }
                catch { }
                try
                {
                    // 刚下的 MOD 还没被塞进对应位置的 Items 里时，按位置名再找一次：
                    // 找得到就走真正的互斥（同位置其它写成 0），别直接开、把同位置另一套也开着（12-02 用户反馈）
                    if (slot == null && treeView != null)
                    {
                        string want = SlotIndex.SlotNameOf(g);
                        if (!string.IsNullOrEmpty(want))
                            foreach (Slot s2 in treeView.Slots)
                                if (s2 != null && s2.Name == want) { slot = s2; break; }
                    }
                    if (slot != null) treeView.ChooseInSlot(slot, g);
                    else
                    {
                        // 2026-12-02 用户反馈「同位置两套同时开着」：位置根本没建进树时（多半是刚扫库、
                        // 树还没跟上），旧版只把新的一套开起来，「同位置别的写成 0」这一步就丢了。
                        // 这里按位置名把同名候选逐个关掉，再开新的一套 —— 单选语义在这儿也必须成立。
                        int closed = CloseSameSlot(g);
                        ApplyGroupPick(g, true);
                        Core.Log("INFO", "下载后启用：" + g.Name + "（位置没在树里，按同名候选关掉 " + closed + " 套）");
                        hits++;
                        continue;
                    }
                    hits++;
                    Core.Log("INFO", "下载后启用：" + g.Name + "（位置 " + slot.Name + "，同位置其它已关）");
                }
                catch { }
            }
            if (hits > 0) { try { SaveChecks(); } catch { } Core.Log("OK", "新下载的 " + hits + " 套 MOD 已自动启用"); }
        }

        /// <summary>
        /// 位置不在树里时的兜底互斥：把「替换同一个位置」的其它套逐个关掉并把它们的开关写成 0。
        /// 地图 / 喷漆 / 前置底座这类本来就是一堆的东西不参与，免得一口气关掉别人想要的。
        /// </summary>
        private int CloseSameSlot(ModGroup g)
        {
            if (g == null) return 0;
            string cat = g.Cat ?? "";
            if (cat == "地图" || cat == "喷漆" || cat == Catalog.CAT_PLATFORM) return 0;
            string want = SlotIndex.SlotNameOf(g);
            if (want.Length == 0) return 0;
            Dictionary<string, bool> st = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            int closed = 0;
            foreach (ModGroup o in Catalog.Groups)
            {
                if (o == null || o == g) continue;
                if (SlotIndex.SlotNameOf(o) != want) continue;
                if (CountChecked(o) == 0) continue;      // 本来就没开着的，不用写 0
                UncheckGroup(o);
                closed++;
                foreach (ModItem p in o.Parts)
                    if (p.FromGame || p.Installed) st[p.Name] = false;
            }
            if (st.Count > 0) ApplySwitches(st);
            return closed;
        }

        internal void OpenWorkshop() { OpenWorkshop(false); }

        /// <summary>downloads=true：开窗后直接停在「我的下载」页（顶栏那颗图标进来走这条）。</summary>
        private void OpenWorkshop(bool downloads)
        {
            // 分类下拉要用方案树的位置表；树还没建的话这里先补上，否则下拉只有「全部物品」
            EnsureTree();
            treeView.Rebuild();

            if (galleryWindow != null && !galleryWindow.IsDisposed)
            {
                galleryWindow.Activate();
                if (downloads) galleryWindow.ShowDownloads();
                return;
            }
            galleryWindow = new GalleryForm(this);
            if (downloads) galleryWindow.StartOnDownloads();
            galleryWindow.FormClosed += delegate
            {
                galleryWindow = null;
                try { Activate(); BringToFront(); } catch { }   // 关掉工坊窗口后把焦点还给主界面
            };
            // 顺手预热一次工坊接口：第一次点位置时连接已经是热的，不用等冷启动
            System.Threading.Tasks.Task.Run(delegate
            {
                try { if (Workshop.HasApiKey) Workshop.SearchItems("", "trend", 1); } catch { }
            });
            galleryWindow.Show(this);      // 有 owner：关掉后焦点自动回主界面，也不会被主界面压到下面
            if (downloads) galleryWindow.ShowDownloads();
        }

        /// <summary>
        /// 手动重扫：库或游戏目录在别处被改过（别人手动丢过 vpk、装了一半），点一下重读。
        /// 扫描放后台线程（以前同步跑在 UI 线程上，工坊下载完那几秒整个窗口冻住），
        /// 扫完回 UI 线程刷新；then 在刷新之后执行。
        /// 同一时刻只允许一次：已经在扫就直接返回 false，不排队 —— 排队会让用户以为点了没反应。
        /// </summary>
        internal bool RescanMods(Action then = null)
        {
            if (scanning || Core.ScanInProgress)
            {
                if (then != null) afterScanQueue += then;   // 排到这次扫描结束后补跑，别把这次刷新吞掉
                SetStatus("正在扫库，稍等一下");
                Core.Log("INFO", "重扫跳过：已有扫描在跑，要补做的活已排队");
                return false;
            }

            SetBusy(true);
            SetStatus("正在重扫…");
            scanning = true;                    // 期间所有读库入口都靠这个闸门挡（见 QuietSyncAddonList / DoRefreshGame）
            StartScanWatch();
            // 不再用顶部那条走动进度带：它压在右栏顶上，用户会以为「状态栏跑到上面去了」。
            // 重扫的进度交给底部状态行 + 扫库心跳，界面保持原样。
            // 收尾不再只靠一次 BeginInvoke（12-04 就是那一下丢了，界面永远「正在扫库…160 s」）：
            // 后台线程只负责写完成号，刷新由看门狗在 UI 线程上执行，卡住也会自己复位。
            StartScanGuard(delegate
            {
                RefreshMods();
                Core.Log("OK", "已重扫：共 " + Core.ModList.Count + " 个 vpk");
                if (then != null) then();
                FlushAfterScan();
            });
            int mySeq = scanSeq;
            System.Threading.Thread th = new System.Threading.Thread(delegate()
            {
                scanStartedSeq = mySeq;
                try { Core.ScanMods(); }
                catch (Exception ex) { Core.Log("FAIL", "重扫失败: " + ex.Message); }
                scanDoneSeq = mySeq;
            });
            th.IsBackground = true;
            th.Start();
            return true;
        }

        /// <summary>状态行右段（常驻提示）。传空串 = 清掉。</summary>
        internal void SetNotice(string text)
        {
            SafeInvoke(delegate
            {
                if (lblNotice == null) return;
                lblNotice.Text = text ?? "";
                lblNotice.ForeColor = string.IsNullOrEmpty(text) ? Theme.Ink2 : Theme.Accent;
            });
        }

        /// <summary>设置页读它：启动时已经查到的那个新版本（null = 没有）。</summary>
        internal UpdateInfo PendingUpdate { get { return pendingUpdate; } }

        /// <summary>
        /// 启动后查一次新版本。只查不装：查到就写状态行，让用户自己去「设置 → 程序更新」。
        /// 4 秒超时、失败静默 —— 检查更新绝不该变成一个会打扰人的提示框。
        /// </summary>
        internal void StartUpdateCheck()
        {
            if (!Core.Cfg.UpdateCheck) return;
            // 2026-11-29 按用户要求改：每次开程序都查一次（原逻辑是「同一天只在首次启动查」）。
            // StartUpdateCheck 只在启动流程里调一次，所以不需要再按日期去重；
            // 查失败也不重试 —— 检查更新只该在后台待着，不能变成卡 4 秒的拦路虎。
            System.Threading.Thread t = new System.Threading.Thread(delegate()
            {
                UpdateInfo u = AppUpdate.Check(4000);
                if (u == null || !AppUpdate.Newer(AppUpdate.Current, u.Version)) return;
                SafeInvoke(delegate() { SetPendingUpdate(u); });
            });
            t.IsBackground = true;
            t.Start();
        }

        /// <summary>查到新版（启动检查或设置里手动检查都走这里）：只动搜索框下面那行红字和设置按钮。</summary>
        internal void SetPendingUpdate(UpdateInfo u)
        {
            pendingUpdate = u;
            RefreshUpdateBadge();
            if (u != null) Core.Log("INFO", "发现新版本 " + u.Version + "（当前 " + AppUpdate.Current + "）");
        }

        /// <summary>
        /// 有新版本时的两个落点：搜索框下面的红字（一眼看见）、设置按钮变红（提示该点哪里）。
        /// 2026-12-04 用户定：不再往按钮/标题/状态行里加字 —— 那三处的字他都看不见。
        /// </summary>
        internal void RefreshUpdateBadge()
        {
            bool has = pendingUpdate != null;
            if (btnSettings != null) btnSettings.Alert = has;
            if (lblUpdate != null)
            {
                lblUpdate.Text = has ? Lang.F("新版本 {0} 可升级", pendingUpdate.Version) : "";
                lblUpdate.Visible = has && searchUiVisible;
            }
        }

        /// <summary>把扫描期间排队的活一次跑完（只在 UI 线程上调）。</summary>
        private void FlushAfterScan()
        {
            Action q = afterScanQueue;
            afterScanQueue = null;
            if (q == null) return;
            try { q(); }
            catch (Exception ex) { Core.Log("FAIL", "扫库后的补做失败: " + ex.Message); }
        }

        // 大类各一种颜色。只用来区分，不做装饰：同色系深浅差别够看就行。
        /// <summary>这条在不在当前方案里（套装里任意一个 vpk 在就算在）。</summary>
        internal bool InScheme(ModGroup g)
        {
            if (schemeKeys.Count == 0) return false;
            foreach (ModItem p in g.Parts) if (schemeKeys.Contains(p.Key)) return true;
            return false;
        }

        // 方案列：一句话说清「这条跟当前方案是什么关系」
        // 把当前方案读进 schemeKeys（下拉换了 / 方案存过之后都要刷一次）
        private void LoadSchemeKeys()
        {
            schemeKeys.Clear();
            schemeName = "";
            if (string.IsNullOrEmpty(selectedProfile)) return;
            Profile p = ProfileStore.Load(selectedProfile);
            if (p == null) return;
            schemeName = p.Name;
            foreach (string k in p.Mods) schemeKeys.Add(k);
        }

        /// <summary>总览要的：当前下拉里那套方案的名字（空 = 没套方案，看的就是当前勾选）。</summary>
        internal string SchemeName { get { return schemeName; } }

        /// <summary>总览要的：当前勾选和方案差多少（多几个 / 少几个）。</summary>
        internal void SchemeDiff(out int add, out int del)
        {
            add = 0;
            del = 0;
            foreach (string k in checkedKeys) if (!schemeKeys.Contains(k)) add++;
            foreach (string k in schemeKeys) if (!checkedKeys.Contains(k)) del++;
        }

        // 分类列只放得下 130 px：人物的「二代 · 西装Nick」取最后一段，省「人物 · 二代」那截
        // 装没装已经单独有一列（状态），这里不再拼「· 已装」，免得一格里塞两件事
        // ---------- 状态：两维 ----------
        // 第一维「文件在不在 addons 里」（Installed / FromGame），第二维「addonlist 里是 1 还是 0」（AddonOn）。
        // 只看第一维会把「装了但被关掉」和「装好了正开着」说成一样，机房里这两种要区别对待。

        /// <summary>这条现在在游戏里是什么状态：一共几个、装了几个、开着几个、几个本来就是游戏里的。</summary>
        internal static void CountState(ModGroup g, out int total, out int inst, out int on, out int game)
        {
            total = g.Parts.Count; inst = 0; on = 0; game = 0;
            foreach (ModItem p in g.Parts)
            {
                if (p.FromGame) game++;
                if (p.FromGame || p.Installed) { inst++; if (p.AddonOn) on++; }
            }
        }

        /// <summary>一行要显示的状态文字、字色、整行底色。</summary>
        internal static string StatusOf(ModGroup g, out Color ink, out Color bg)
        {
            int total, inst, on, game;
            CountState(g, out total, out inst, out on, out game);
            ink = Theme.Ink3; bg = Theme.Surface;
            // 本地模式只有两个状态：addonlist 里开着还是关着。
            // 「已装 / 未装 / 仅游戏内」全都建立在「库 vs 游戏目录」这个对比上，本地模式没有这个对比。
            if (Core.IsLocal)
            {
                if (inst == 0) return "—";
                if (on == inst) { ink = Theme.Ok; bg = Theme.RowOn; return "开启"; }
                if (on == 0) { ink = Theme.Warn; bg = Theme.RowOff; return "关闭"; }
                ink = Theme.Warn; bg = Theme.RowOff;
                return "开启 " + on + "/" + inst;
            }
            if (inst == 0) return "未装";
            if (game == total)                       // 全都在游戏目录里、库里没有
            {
                ink = Theme.Ink2; bg = Theme.RowGame;
                return on > 0 ? "仅游戏内 · 开" : "仅游戏内 · 关";
            }
            if (inst < total)
            {
                ink = Theme.Info; bg = Theme.RowGame;
                return "部分已装 " + inst + "/" + total;
            }
            if (on == inst) { ink = Theme.Ok; bg = Theme.RowOn; return "已装 · 开"; }
            if (on == 0) { ink = Theme.Warn; bg = Theme.RowOff; return "已装 · 关"; }
            ink = Theme.Warn; bg = Theme.RowOff;
            return "已装 · 开 " + on + "/" + inst;
        }

        // 分组标题已经写明大类了，这一列只留细分，别每行重复一遍「地图 ·」
        internal static string SubOf(ModItem it)
        {
            if (it.Cat == it.Sub) return "—";
            string sub = it.Sub == null ? "" : it.Sub;
            int i = sub.LastIndexOf(" · ", StringComparison.Ordinal);
            if (i >= 0) sub = sub.Substring(i + 3);
            return sub.Length == 0 ? "—" : sub;
        }

        // 一行显示什么：套装在后面标「已选/共」，让人知道这行不止一个文件
        private static string PartsTip(ModGroup g)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("这套由 ").Append(g.Parts.Count).Append(" 个 vpk 组成（双击这一行展开，可以只勾其中一个）：");
            foreach (ModItem p in g.Parts) sb.Append("\r\n· [").Append(p.Role).Append("] ").Append(p.Name);
            return sb.ToString();
        }

        internal int CountChecked(ModGroup g)
        {
            int n = 0;
            foreach (ModItem p in g.Parts) if (checkedKeys.Contains(p.Key)) n++;
            return n;
        }

        /// <summary>整个套装下架：把它的每个 vpk 都从勾选里去掉。</summary>
        internal void UncheckGroup(ModGroup g)
        {
            if (g == null) return;
            foreach (ModItem p in g.Parts) checkedKeys.Remove(p.Key);
        }

        /// <summary>整个套装上架：按默认部件勾（主体 + 必装 + 第一个选配）。</summary>
        internal void CheckGroupDefault(ModGroup g)
        {
            if (g == null) return;
            foreach (ModItem p in Catalog.DefaultParts(g)) checkedKeys.Add(p.Key);
        }

        /// <summary>
        /// 勾选和 addonlist 必须一起动：只改文件不改勾选，树里还显示「选中的那套」，
        /// 再点它走的是「再点一次 = 清空」；只改勾选不改文件，重开工具就回退。
        /// 只写「已经进了游戏 addons 目录」的 vpk，只读库里没开关注释。
        /// </summary>
        internal bool ApplyGroupPick(ModGroup g, bool on)
        {
            if (g == null) return false;
            if (on) CheckGroupDefault(g); else UncheckGroup(g);
            Dictionary<string, bool> st = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (ModItem p in g.Parts) if (p.FromGame || p.Installed) st[p.Name] = on;
            if (st.Count == 0) { SyncPicks(); SaveChecksNow(); return true; }      // 库里只读的，没有开关可写
            bool ok = ApplySwitches(st);
            SyncPicks();
            SaveChecksNow();             // 关掉程序再开也要保留这次开关，不只靠 AutoSync
            return ok;
        }

        /// <summary>在方案树里点了一个候选：方案行、底部计数一起对齐。</summary>
        internal void AfterTreePick()
        {
            UpdateSel();
            UpdateModCaption();
        }

        // 展开出来的单件行要照这个判断自己该不该打勾
        internal bool IsChecked(string key) { return key != null && checkedKeys.Contains(key); }

        /// <summary>搜名字、搜「替换了什么」、搜大类/位置 —— 分类就是筛选词，不再另有一套标签。</summary>
        internal bool MatchGroup(ModGroup g, string kw)
        {
            return MatchGroupCore(g, kw);
        }

        /// <summary>
        /// 抽成静态是为了自测能直接喂假数据：搜索这条路出错，用户只会觉得「明明有却搜不到」。
        /// </summary>
        internal static bool MatchGroupCore(ModGroup g, string kw)
        {
            if (g == null) return false;
            if (string.IsNullOrEmpty(kw)) return true;
            if (g.Name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (g.Subject.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (g.Where.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            string slot = SlotIndex.SlotNameOf(g);
            if (slot.Length > 0 && slot.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            foreach (ModItem p in g.Parts)
            {
                if (p.Name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                // 包内原名和作者也进搜索：标题常常是武器真名或英文原名，
                // 搜「M4A1」得能找到那个叫「科技之光SD 替换M16」的包。
                if (!string.IsNullOrEmpty(p.AddonTitle) && p.AddonTitle.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                if (!string.IsNullOrEmpty(p.AddonAuthor) && p.AddonAuthor.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private List<ModItem> Selected()
        {
            // checkedKeys 是「零件级」的：一个套装可能只选了其中几个 vpk
            List<ModItem> sel = new List<ModItem>();
            foreach (string k in checkedKeys)
            {
                ModItem it;
                if (Core.ByRel.TryGetValue(k, out it)) sel.Add(it);
            }
            return sel;
        }

        private void UpdateSel()
        {
            // 本地版的 MOD 本来就在游戏里，这里只改开关：既没有「复制多少文件」，也没有「大概几秒装完」，
            // 那行「已选 … 约 … 秒（按 … MB/s）」对这套程序没有意义，连同它的计算一起删了。
            QueuePrecheck();          // 勾选变了，底栏那句「可以装 / 还不能装」跟着变
        }

        private void RefreshConflicts()
        {
            RefreshConflicts(false);
        }

        // 参数留着是为了不改十几处调用点；里面已经不再 stat 游戏目录了
        // （「游戏 addons 里已存在同名文件」那条 2026-12-02 删掉了，见 ConflictCheck.Run）
        private void RefreshConflicts(bool checkExisting)
        {
            string root = gameRoot.Trim();
            if (!Core.TestGame(root)) { lblConflict.Text = ""; conflictMsgs.Clear(); lblConflict.Visible = false; PlaceBrandRow(); return; }
            List<string> msgs;
            try { msgs = ConflictCheck.Run(Core.ModList); }
            catch (Exception ex)
            {
                // 扫库线程正好在改表：这次跳过，扫完的回调还会再来一遍
                Core.Log("WARN", "冲突检查赶上扫库在改表，跳过这一次: " + ex.Message);
                return;
            }
            conflictMsgs = msgs;
            if (msgs.Count == 0) { lblConflict.Text = ""; lblConflict.Visible = false; PlaceBrandRow(); return; }
            lblConflict.ForeColor = Theme.Warn;
            lblConflict.Visible = true;
            PlaceBrandRow();      // 提示出现 / 消失时，标题区要重新分宽度
            // 现在只剩「体积完全相同」一种提示：数量 + 最多白占多少 + 一个样本 + 下一步
            List<DupGroup> dups = ConflictCheck.DupGroups(Core.ModList);
            if (dups.Count == 0) { lblConflict.Text = ""; lblConflict.Visible = false; PlaceBrandRow(); return; }
            long waste = 0;
            foreach (DupGroup g in dups) waste += g.Size * (g.Items.Count - 1);
            string one = dups[0].Items[0].Name;
            if (one.Length > 26) one = one.Substring(0, 26) + "…";
            // 一行说完，点开看明细：以前这里带换行、高 34px，被下面的方案树压掉上半截，
            // 屏幕上只剩半行黄字挂在「就绪」上面（用户 2026-11-24 反馈）。
            lblConflict.Text = Lang.F("⚠ {0} 组重复 · 白占 {1} —— 点这里处理", dups.Count, Core.Human(waste));
            if (tips != null) tips.SetToolTip(lblConflict, Lang.F("{0} 组体积完全相同，最多白占 {1}。\r\n样本：{2}\r\n点一下看清单：可以先核对内容，再决定这次不装 / 直接删掉。", dups.Count, Core.Human(waste), one));
            foreach (string m in msgs) Core.Log("WARN", m);
        }

        // 点「N 组重复」：不再是只读文本框 —— 每一组都能核对、能这次不装、能删
        private void ShowConflictDetail()
        {
            List<DupGroup> groups = ConflictCheck.DupGroups(Core.ModList);
            if (groups.Count == 0) return;      // 只剩体积重复一种提示，没重复就没这个框

            using (DupForm f = new DupForm(groups))
            {
                bool deleted = false;
                f.OnDelete = delegate(ModItem m)
                {
                    string err = DeleteModFromLibrary(m);
                    if (err == null) deleted = true;
                    return err;
                };
                f.OnSkip = delegate(List<ModItem> items)
                {
                    foreach (ModItem it in items)
                    {
                        checkedKeys.Remove(it.Key);
                        Core.Log("INFO", "这次不装（重复嫌疑里排除）：" + it.Name);
                    }
                    CheckRowsByKeys();
                    UpdateSel();
                };
                f.OnLocate = delegate(ModItem it) { RevealModRow(it); };
                f.ShowDialog(this);

                // 列表是按 Catalog.Groups 渲染的，光从 Core.ModList 里摘掉还会留一行幽灵
                if (deleted) Core.ScanMods();
            }
            // 删过/排除过，列表和提示都要跟着变
            RefreshMods();
            RefreshConflicts();
        }

        /// <summary>把库里的一个 vpk 直接删掉。返回 null 表示成功。</summary>
        private string DeleteModFromLibrary(ModItem m)
        {
            if (m.IsArchive) return "在压缩包里，本工具不改压缩包";
            try
            {
                string err = Work.DeleteMod(m);
                if (err != null) return err;
                Core.ModList.Remove(m);
                Core.ByRel.Remove(m.Key);
                checkedKeys.Remove(m.Key);
                Core.Log("OK", "已删除：" + m.Name);
                return null;
            }
            catch (Exception ex)
            {
                Core.Log("WARN", "删除 " + m.Name + " 失败: " + ex.Message);
                return ex.Message;
            }
        }

        /// <summary>在方案树里选中这个 MOD 所在的格子（没有格子就落到「未归类」）。</summary>
        private void RevealModRow(ModItem it)
        {
            ModGroup g;
            if (!Catalog.GroupByKey.TryGetValue(it.GroupKey, out g)) { Core.Log("WARN", "定位不到这一行：" + it.Name); return; }
            ShowTree();
            if (treeView != null) treeView.RevealGroup(g);
        }

        /// <summary>
        /// 切换游戏目录只有这一条路：先更新唯一配置，再后台重扫，最后刷新列表。
        /// 以前浏览/自动找只改输入框，列表还按旧目录显示“已装/未装”，很容易看错。
        /// </summary>
        private void SwitchGameRoot(string path, string source)
        {
            string root = (path == null ? "" : path.Trim().Trim('"').TrimEnd('\\'));
            if (root.Length == 0) return;
            gameRoot = root;
            UpdateBrandLine();
            ProbeWritable(root);            // 换了目录，可写性要重新探一次（校验条读这个缓存）
            QueuePrecheck();
            if (!Core.TestGame(root))
            {
                Core.Log("WARN", source + "的目录里没有 left4dead2.exe：" + root);
                lblStatus.Text = Lang.S("目录不对：里面没有 left4dead2.exe");
                lblStatus.ForeColor = Theme.Accent;
                return;
            }
            // 启动 / 换模式的扫库还在后台跑：这时候枚举 ModList 必撞「集合已修改」，
            // 再起一个扫库线程更是两个线程同时重建一张表。先记下目录，扫完自动接着切。
            if (scanning)
            {
                pendingRoot = root;
                Core.Log("INFO", source + "：后台扫库还没结束，结束后自动切到 " + root);
                SetStatus("正在扫库，结束后自动切换目录…");
                return;
            }

            bool same = string.Equals(root, Core.Cfg.GameRoot, StringComparison.OrdinalIgnoreCase);
            Core.Cfg.GameRoot = root;
            Core.SaveConfig();
            if (same)
            {
                RefreshConflicts(true);
                return;
            }

            Core.Log("OK", source + "游戏目录：" + root);
            SetBusy(true);
            SetStatus("正在按新游戏目录重扫…");
            bar.Style = ProgressBarStyle.Marquee;
            scanning = true;
            StartScanWatch();
            ShowLoading("正在按新游戏目录重扫…", root, treeView == null || treeView.SlotCount == 0);
            Thread th = new Thread(delegate()
            {
                string err = null;
                try { Core.ScanMods(); }
                catch (Exception ex) { err = ex.Message; Core.Log("FAIL", "切换游戏目录后重扫失败: " + ex.Message); }
                SafeBeginInvoke(delegate()
                {
                    scanning = false;
                    HideLoading();
                    SetBusy(false);
                    bar.Style = ProgressBarStyle.Blocks;
                    RefreshMods();
                    RefreshConflicts(true);
                    AutoSeedIfNeeded("换游戏目录");   // 新目录＝另一套 addons，勾选自然要跟着换
                    if (treeView != null) RebuildViews();
                    SetStatus(err == null ? "就绪" : "目录已切换，但重扫失败；请看日志");
                    if (err == null) lblStatus.ForeColor = Theme.Ink2;
                    RunPendingRoot();
                });
            });
            th.IsBackground = true;
            th.Start();
        }

        /// <summary>扫库结束后接着处理用户期间选下的目录（没有就什么都不做）。</summary>
        private void RunPendingRoot()
        {
            if (pendingRoot == null) return;
            string p = pendingRoot;
            pendingRoot = null;
            SwitchGameRoot(p, "补切（扫库完成）");
        }

        private ModGroup FirstSelectedGroup(ListView lv)
        {
            if (lv.SelectedItems.Count == 0) return null;
            return lv.SelectedItems[0].Tag as ModGroup;
        }

        // 双击一行：套装 → 就地展开看每个 vpk；单件行 → 直接切勾选
        internal void PickPartsIn(ListView lv)
        {
            ModGroup g = FirstSelectedGroup(lv);
            if (g == null) { MessageBox.Show("先选中一行。"); return; }
            if (!g.IsSet) { MessageBox.Show("这个 MOD 只有一个 vpk，没有可选的部件。"); return; }
            PickParts(g);
        }

        private void PickParts(ModGroup g)
        {
            using (PartsForm f = new PartsForm(g, checkedKeys, noParts.Contains(g.Key)))
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                foreach (ModItem p in g.Parts) checkedKeys.Remove(p.Key);
                foreach (ModItem p in f.Result) checkedKeys.Add(p.Key);
                if (f.Result.Count == 0) noParts.Add(g.Key); else noParts.Remove(g.Key);
            }
            SaveChecks();
            RefreshMods();
            if (treeView != null && treeView.SlotCount > 0) treeView.Sync();   // 树上的状态点、右侧明细一起对齐
        }

        /// <summary>改名作用在右键点的那一行上，不再看勾选；一次只改一个 vpk。</summary>
        internal void RenameSelectedIn(ListView lv)
        {
            ListViewItem li = RowTarget(lv);
            if (li == null) { MessageBox.Show("先在列表里右键点一行。"); return; }

            ModItem it = li.Tag as ModItem;          // 展开出来的子件行：就是那一个文件
            if (it == null)
            {
                ModGroup g = li.Tag as ModGroup;
                if (g == null) return;
                if (g.IsSet && g.Parts.Count > 1)
                {
                    MessageBox.Show("「" + g.Name + "」这套由 " + g.Parts.Count + " 个 vpk 组成，一次只能改一个。\r\n"
                        + "先双击这一行展开，再对里面具体那一件右键改名。", "重命名 VPK 文件名");
                    return;
                }
                it = g.Main;                          // 只有一个 vpk 的套装，直接改它
            }
            if (it == null) { MessageBox.Show("这一行没有对应的 vpk。"); return; }
            if (it.IsArchive) { MessageBox.Show("压缩包里的 vpk 不能改名。\r\n要用改名后的版本，请先解压出来。", "不能重命名"); return; }
            if (it.FromGame) { MessageBox.Show("这个 MOD 在游戏目录 addons 里，改名会破坏游戏识别。\r\n想改请先把它挪进 MOD 库。", "不能重命名"); return; }

            string nn = PromptForm.Ask("新名字（不用写 .vpk）", "重命名 " + it.Name);
            if (string.IsNullOrEmpty(nn)) return;
            string err = Work.RenameMod(it, nn.Trim());
            if (err != null) { MessageBox.Show(err); return; }
            Core.Log("OK", "已改名: " + it.Name + " -> " + nn.Trim() + ".vpk");
            Core.ScanMods(); RefreshMods();
        }

        internal void CleanDupMods()
        {
            if (!EnterLongOp("清理重复")) return;
            try { CleanDupModsCore(); }
            finally { ExitLongOp(); }
        }

        private void CleanDupModsCore()
        {
            Cursor = Cursors.WaitCursor;
            Work.DupPlan plan;
            try { plan = Work.FindDuplicateMods(); }
            catch (Exception ex) { Cursor = Cursors.Default; MessageBox.Show("扫描失败：" + ex.Message); return; }
            Cursor = Cursors.Default;

            if (plan.NothingToDo)
            {
                MessageBox.Show("没有同名重复。", "清理重复");
                return;
            }

            StringBuilder sb = new StringBuilder();
            if (plan.Drop.Count > 0)
            {
                sb.AppendLine("下面 " + plan.Drop.Count + " 个文件与库里另一份【同名且内容完全一致】，准备删掉（删了没法恢复）：");
                sb.AppendLine();
                int n = Math.Min(15, plan.Drop.Count);
                for (int i = 0; i < n; i++)
                    sb.AppendLine("  · " + plan.Drop[i].RelPath + "    " + Core.Human(plan.Drop[i].Size));
                if (plan.Drop.Count > n) sb.AppendLine("  …… 还有 " + (plan.Drop.Count - n) + " 个（会一并删掉，详见日志）");
                sb.AppendLine();
            }
            if (plan.Differ.Count > 0)
            {
                sb.AppendLine("同名但内容不同，这次一个都不动，请自己判断留哪个：");
                int n = Math.Min(10, plan.Differ.Count);
                for (int i = 0; i < n; i++)
                    sb.AppendLine("  · " + plan.Differ[i].RelPath + "    " + Core.Human(plan.Differ[i].Size));
                if (plan.Differ.Count > n) sb.AppendLine("  …… 还有 " + (plan.Differ.Count - n) + " 个");
            }
            if (plan.ArchiveSkipped > 0)
                sb.AppendLine("\n（压缩包内的 " + plan.ArchiveSkipped + " 条同名条目已跳过：删一条会把整包带走）");

            if (plan.Drop.Count == 0)
            {
                MessageBox.Show(sb.ToString(), "清理重复", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show(sb.ToString(), "清理重复（确认删除）", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.OK) return;

            // 清单落到日志里，删完还能查到删了哪些
            foreach (ModItem m in plan.Drop) Core.Log("INFO", "清重删除: " + m.RelPath);
            List<string> failed = new List<string>();
            List<string> done = Work.DeleteDuplicates(plan, failed);
            Core.Log("OK", "清理重复: 删除 " + done.Count + " 个"
                + (plan.Differ.Count > 0 ? "，跳过同名不同内容 " + plan.Differ.Count + " 个" : ""));
            if (failed.Count > 0)
            {
                SetStatus("清理重复未完成：" + failed.Count + " 个没删掉");
                MessageBox.Show("已删除 " + done.Count + " 个，以下 " + failed.Count + " 个未删除：\r\n\r\n  · "
                    + string.Join("\r\n  · ", failed.ToArray()), "清理未完成", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else MessageBox.Show("已删除 " + done.Count + " 个重复文件"
                + (plan.Differ.Count > 0 ? "；另有 " + plan.Differ.Count + " 个同名但内容不同，没动。" : "。")
                + "\n详见日志。", "清理重复");
            Core.ScanMods(); RefreshMods(); RefreshConflicts();
        }

        internal void RevealIn(ListView lv)
        {
            ModGroup g = FirstSelectedGroup(lv);
            if (g == null) { MessageBox.Show("先选中一个 MOD。"); return; }
            ModItem m = g.Main;
            try
            {
                // 压缩包里的东西：直接定位到压缩包本身
                string target = m.IsArchive ? Path.Combine(Core.ModRoot, m.Container) : m.FullPath;
                System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + target + "\"");
            }
            catch { }
        }

        private void ShowModInfo(ModGroup g)
        {
            ModItem m = g.Main;
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.AppendLine("名字  : " + g.Name);
            sb.AppendLine("分类  : " + g.Where);
            sb.AppendLine("大小  : " + Core.Human(g.Size));
            if (g.IsSet) sb.AppendLine("组成  : " + g.Parts.Count + " 个 vpk（双击这一行可以挑部件）");
            sb.AppendLine("改了什么: " + (g.Subject.Length == 0 ? "（认不出来）" : g.Subject + "  [" + g.SubjectLevel + "]"));
            // 装进去之后游戏 addons 菜单显示的是包内 addonTitle，不是文件名。
            // 两个名字对不上时用户只能靠猜，所以这里直接把「游戏里叫什么」写出来。
            if (m != null)
            {
                string at = m.AddonTitle, aa = m.AddonAuthor;
                bool infoFound = !string.IsNullOrEmpty(at);
                // 压缩包里的 vpk，扫库时可能还没补到标题（正文在数据段，只有目录表读不出来）。
                // 点开详情就为这一个包读一次：rar/zip 从头读到那一小段，7z 只能看到预载部分。
                if (string.IsNullOrEmpty(at) && m.IsArchive && !string.IsNullOrEmpty(m.Container))
                {
                    Cursor = Cursors.WaitCursor;
                    try
                    {
                        Vpk.AddonMeta am = m.FullPath.EndsWith(".7z", StringComparison.OrdinalIgnoreCase)
                            ? Vpk.InfoFromTreeBuffer(ModIdentify.TreeOfArchive(m.FullPath, m.Inner))
                            : Vpk.ReadAddonInfoFromArchive(m.FullPath, m.Inner);
                        if (am != null) { at = am.Title; aa = am.Author; infoFound = am.Found; }
                    }
                    catch { }
                    Cursor = Cursors.Default;
                }
                if (!string.IsNullOrEmpty(at))
                    sb.AppendLine("游戏里显示: " + at
                        + (string.IsNullOrEmpty(aa) ? "" : "（作者 " + aa + "）"));
                else if (infoFound)
                    sb.AppendLine("游戏里显示: 读不出来（包里的 addoninfo.txt 在分卷里）");
                else
                    sb.AppendLine("游戏里显示: 文件名（包里没有 addoninfo.txt）");
            }
            sb.AppendLine();
            foreach (ModItem p in g.Parts)
            {
                sb.AppendLine("· [" + p.Role + "] " + p.Name + "  " + Core.Human(p.Size));
                if (p.IsArchive) sb.AppendLine("      在压缩包里：" + p.Container);
                else sb.AppendLine("      路径：" + p.RelPath);
                if (p.Subject.Length > 0) sb.AppendLine("      改了什么：" + p.Subject);
                // 多件套里各件的标题常常不一样（主体/材质/音效各写各的），对齐一下就能看出装的是哪几份
                if (!string.IsNullOrEmpty(p.AddonTitle) && m != null
                    && !string.Equals(p.AddonTitle, m.AddonTitle, StringComparison.Ordinal))
                    sb.AppendLine("      游戏里显示：" + p.AddonTitle);
            }
            if (!m.IsArchive)
            {
                Cursor = Cursors.WaitCursor;
                List<string> paths = Vpk.Paths(m.FullPath, 200000);
                Cursor = Cursors.Default;
                sb.AppendLine();
                sb.AppendLine("内部条目: " + paths.Count + " 个");
                int n = Math.Min(6, paths.Count);
                for (int i = 0; i < n; i++) sb.AppendLine("  " + paths[i]);
            }
            MessageBox.Show(sb.ToString(), "MOD 信息");
        }

        /// <summary>
        /// 真正的「只装这几个 vpk」：复制文件 + 写 addonlist，平台/启动项/参数一概不碰。
        /// what 用来在提示里说清楚这次装的是哪一份。
        /// </summary>
        private void InstallMods(List<ModItem> sel, string title, string what)
        {
            string root = gameRoot.Trim();
            if (root.Length == 0 || !Core.TestGame(root))
            {
                MessageBox.Show("先选对游戏目录（有 left4dead2.exe 的那个）。");
                return;
            }
            if (sel == null || sel.Count == 0)
            {
                MessageBox.Show("这次没有要装的 vpk。");
                return;
            }
            // 压缩包里的 vpk 也能装：CopyMods 会单独抽那一个出来，不解整包、不动 U 盘上的包
            Work.Overwrite = false;      // 本地版只改开关，不重写已装的文件
            int copied = 0, skipped = 0;
            List<string> added = null, failed = null;
            try
            {
                RunBusy<int>("正在装 " + what + "…", delegate
                {
                    Work.CopyMods(root, sel, null, out copied, out skipped, out added, out failed);
                    return 0;
                });
            }
            catch (Exception ex)
            {
                Core.Log("FAIL", title + " 出错: " + ex.Message);
                MessageBox.Show("装失败了：" + ex.Message + "\r\n详细信息看下面的日志。", title);
                return;
            }
            if (failed != null && failed.Count > 0)
            {
                Core.Log("FAIL", title + "：失败 " + failed.Count + " 个（" + string.Join("、", failed.ToArray()) + "）");
                MessageBox.Show("有 " + failed.Count + " 个没装进去，多半是游戏正开着（文件被占用）或盘满了。\r\n看下面日志的 FAIL 行。", "没装全", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Dictionary<string, bool> st = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (ModItem it in sel) st[it.Name] = true;
            if (!AddonList.Write(root, st) && AddonList.LastWroteWhileRunning)
            {
                Core.Log("INFO", title + "：文件已就位，开关也写了（写入时游戏正在运行）");
            }
            AddonList.ShowPluginNote();
            // 状态列是从 addons + addonlist 现读的，装完得重扫一次，否则列表还显示旧状态
            try { Core.ScanMods(); } catch (Exception exs) { Core.Log("WARN", "装完重扫失败: " + exs.Message); }
            RefreshMods();
            if (copied == 0)
            {
                // 全都已经在游戏目录里：这条路上一个文件都不用动，只改开关
                Core.Log("OK", title + "：全部已在游戏目录里，只把开关写成「开」，没有复制文件");
                MessageBox.Show("这些 MOD 本来就在游戏目录里，这次没有复制、移动任何文件。\r\n\r\n"
                    + "只把 addonlist 里它们的开关写成「开」（" + skipped + " 个），进游戏就生效。\r\n"
                    + "其它 MOD 的开关状态没动，平台、启动项、参数也没动。", title);
                return;
            }
            Core.Log("OK", title + "：写入 " + copied + " 个、跳过 " + skipped + " 个（已在游戏里的只切开关，平台/启动项/参数都没动）");
            MessageBox.Show("装好了：" + what + "，共 " + copied + " 个文件"
                + (skipped > 0 ? "（另有 " + skipped + " 个已在游戏里，只切了开关）" : "") + "。\r\n\r\n"
                + "已经写进 addonlist，进游戏就生效。\r\n"
                + "其它 MOD 的开关状态没动，平台、启动项、参数也没动。", title);
        }

        internal void BulkImport()
        {
            FolderBrowserDialog d = new FolderBrowserDialog();
            d.Description = "选一个放着 MOD 的文件夹（vpk / rar / zip / 7z 都认，会按类型自动建文件夹归类）";
            if (d.ShowDialog() != DialogResult.OK) return;
            string src = d.SelectedPath;
            if (src.TrimEnd('\\').StartsWith(Core.ModRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show("这个文件夹已经在 MOD 库里了，换个外面的文件夹。");
                return;
            }
            DialogResult how = MessageBox.Show(
                "导入后，源文件夹里的原文件怎么处理？\r\n\r\n[是] 移动（收进库，不占双份体积）\r\n[否] 复制（原文件留着）\r\n",
                "导入方式", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (how == DialogResult.Cancel) return;
            bool move = (how == DialogResult.Yes);
            if (!EnterLongOp("导入")) return;
            int imported = 0, skipped = 0;
            List<string> log = null;
            bool stopped = false;
            Work.CancelRequested = false;
            try
            {
                try
                {
                    log = RunBusy<List<string>>("正在导入（可随时停止）…", delegate
                    {
                        List<string> result = Work.ImportVpks(src, move, out imported, out skipped);
                        stopped = Work.CancelRequested;
                        return result;
                    });
                }
                catch (Exception ex)
                {
                    Core.Log("FAIL", "导入出错: " + ex.Message);
                    if (!closeWhenIdle) MessageBox.Show("导入失败：" + ex.Message, "导入");
                    return;
                }
                finally { Work.CancelRequested = false; }
                Core.Log(stopped ? "WARN" : "OK", (stopped ? "导入已停止：" : "导入完成：") + imported + " 个，已存在跳过 " + skipped + " 个，方式=" + (move ? "移动" : "复制"));
                SetStatus(stopped ? "导入已停止 · 已入库 " + imported + " 个" : "导入完成 · 入库 " + imported + " 个");
                RefreshMods();
                RefreshConflicts(true);
                string sample = "";
                if (log != null)
                    for (int i = 0; i < log.Count && i < 6; i++) sample += "\r\n  · " + log[i];
                if (!closeWhenIdle)
                    MessageBox.Show((stopped ? "导入已停止：已入库 " : "导入完成：入库 ") + imported + " 个，已存在跳过 " + skipped + " 个。" + sample
                        + "\r\n\r\n分类文件夹是按文件名猜的；猜不准就在列表里右键「重命名所选」或直接拖到对的文件夹。\r\n"
                        + "这些 MOD 现在只在库里，还没有装进游戏。要用的时候在方案树里勾上，或右键选「只装这个 MOD」。", "导入");
            }
            finally { ExitLongOp(); }
        }

        private void SaveProfile()
        {
            List<ModItem> sel = Selected();
            if (sel.Count == 0) { MessageBox.Show("先勾一些 MOD 再存方案。"); return; }
            string name = PromptForm.Ask("方案名字（比如：日常 / 打僵尸 / 拍视频）", "存为方案");
            if (string.IsNullOrEmpty(name)) return;
            name = name.Trim();
            Profile old = ProfileStore.Load(name);
            if (old != null)
            {
                string when = old.Saved == DateTime.MinValue ? "未知" : old.Saved.ToString("yyyy-MM-dd HH:mm");
                string q = "已经有「" + name + "」这个方案了（" + old.Mods.Count + " 个 MOD，存于 " + when + "）。\r\n\r\n直接覆盖它？";
                if (MessageBox.Show(q, "覆盖方案", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
            }
            Profile p = new Profile();
            p.Name = name;
            p.HasOpt = true;
            foreach (ModItem it in sel) p.Mods.Add(it.Key);
            ProfileStore.Save(p);                     // 同名就是覆盖，不留副本
            appliedProfile = p.Name;
            FillProfiles(p.Name);
            Core.Log("OK", "方案已存（覆盖式）：" + p.Name + "（" + p.Mods.Count + " 个 MOD）");
        }

        // 把方案灌进界面。withOptions=false 时只勾 MOD 和平台（下拉预览用），不动安装选项
        private void LoadProfileIntoUi(Profile p, bool withOptions, bool quiet)
        {
            if (p == null) { MessageBox.Show("找不到这个方案（文件可能被删了）。"); return; }
            if (p.Mods.Count == 0) { MessageBox.Show("这个方案是空的。"); return; }
            List<string> ok = new List<string>();
            List<string> miss = new List<string>();
            foreach (string r in p.Mods)
            {
                if (Core.ByRel.ContainsKey(r)) ok.Add(r);
                else miss.Add(r);
            }
            checkedKeys.Clear();
            foreach (string r in ok) checkedKeys.Add(r);
            CheckRowsByKeys();
            UpdateSel();
            if (withOptions) appliedProfile = p.Name;
            Core.Log("OK", "已套用方案：" + p.Name + "（" + ok.Count + " 个 MOD）");
            if (miss.Count > 0)
            {
                Core.Log("WARN", "方案「" + p.Name + "」有 " + miss.Count + " 个引用在库里找不到，已跳过");
                string ex = "";
                for (int i = 0; i < miss.Count && i < 5; i++) ex += "\r\n  · " + miss[i];
                if (miss.Count > 5) ex += "\r\n  · …（还有 " + (miss.Count - 5) + " 个）";
                string q = "方案「" + p.Name + "」里有 " + miss.Count + " 个文件在库里已经找不到了，这次会跳过它们（能用的 " + ok.Count + " 个照常勾上）：" + ex
                    + "\r\n\r\n要修：把文件放回 U 盘原来的位置，或者重新存一版方案。";
                if (!quiet) MessageBox.Show(q, "方案有失效引用", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }


        // ---------------------------------------------------------- 方案弹层

        /// <summary>这套方案覆盖了几个位置（只看库里真有的 MOD）。</summary>
        private int ProfileSlotsCovered(Profile p)
        {
            if (p == null || treeView == null) return 0;
            int n = 0;
            foreach (Slot s in treeView.Slots)
            {
                if (s == null) continue;
                foreach (ModGroup g in s.Items)
                {
                    bool hit = false;
                    foreach (ModItem it in g.Parts) if (p.Mods.Contains(it.Key)) { hit = true; break; }
                    if (hit) { n++; break; }
                }
            }
            return n;
        }

        private void ToggleSchemeMenu()
        {
            if (pnlScheme == null) return;
            if (pnlScheme.Visible) { pnlScheme.Visible = false; return; }
            BuildSchemeMenu();
            pnlScheme.Visible = true;
            pnlScheme.BringToFront();
            if (schemeWatch == null)
            {
                schemeWatch = new System.Windows.Forms.Timer();
                schemeWatch.Interval = 120;
                schemeWatch.Tick += delegate
                {
                    if (pnlScheme == null || !pnlScheme.Visible) { schemeWatch.Stop(); return; }
                    if ((Control.MouseButtons & MouseButtons.Left) == 0) return;
                    Point pt = Cursor.Position;
                    if (pnlScheme.RectangleToScreen(pnlScheme.ClientRectangle).Contains(pt)) return;
                    if (btnScheme != null && btnScheme.RectangleToScreen(btnScheme.ClientRectangle).Contains(pt)) return;
                    HideSchemeMenu();
                    schemeWatch.Stop();
                };
            }
            schemeWatch.Start();
            if (schemeHover == null)
            {
                schemeHover = new System.Windows.Forms.Timer();
                schemeHover.Interval = 120;
                schemeHover.Tick += delegate
                {
                    if (pnlScheme == null || !pnlScheme.Visible) { schemeHover.Stop(); return; }
                    UpdateSchemeHoverAt(Cursor.Position);
                };
            }
            schemeHover.Start();
        }

        private void HideSchemeMenu()
        {
            if (pnlScheme != null) pnlScheme.Visible = false;
            if (schemeWatch != null) schemeWatch.Stop();
            if (schemeHover != null) schemeHover.Stop();
        }

        /// <summary>
        /// 按屏幕坐标决定每个 × 亮不亮：指针还在这行里就亮，停在 × 本身转琥珀色。
        /// 单独抽出来是为了能脱离真实鼠标验证（无头会话里 Cursor.Position 不一定动得了）。
        /// </summary>
        private void UpdateSchemeHoverAt(Point screenPt)
        {
            int n = Math.Min(schemeDelRows.Count, schemeDelBtns.Count);
            for (int i = 0; i < n; i++)
            {
                Panel rw = schemeDelRows[i];
                Label lb = schemeDelBtns[i];
                if (rw == null || lb == null) continue;
                bool inRow = rw.RectangleToScreen(rw.ClientRectangle).Contains(screenPt);
                bool onX = lb.RectangleToScreen(lb.ClientRectangle).Contains(screenPt);
                if (lb.Visible != inRow) lb.Visible = inRow;
                Color want = onX ? Theme.Warn : Theme.Ink;     // 灰的太小看不见，行内就用亮的
                if (lb.ForeColor != want) lb.ForeColor = want;
            }
        }

        private void BuildSchemeMenu()
        {
            pnlScheme.SuspendLayout();
            pnlScheme.Controls.Clear();
            schemeDelRows.Clear(); schemeDelBtns.Clear();
            List<string> ps = ProfileStore.ListProfiles();
            int total = treeView == null ? 0 : treeView.Slots.Count;
            int y = 6;
            if (ps.Count == 0)
            {
                Label none = new Label();
                none.Text = Lang.S("还没有方案：先勾好，再点「另存」");
                none.SetBounds(10, y, pnlScheme.Width - 20, 20);
                none.Font = Theme.UISmall;
                none.ForeColor = Theme.Ink3;
                pnlScheme.Controls.Add(none);
                y += 24;
            }
            foreach (string name in ps)
            {
                Profile p = ProfileStore.Load(name);
                int mods = p == null ? 0 : p.Mods.Count;
                int slots = ProfileSlotsCovered(p);
                bool on = string.Equals(name, appliedProfile, StringComparison.Ordinal);
                bool sel = string.Equals(name, selectedProfile, StringComparison.Ordinal);
                bool same = p != null && !CurrentSelectionDiffersFrom(p);

                Panel row = new Panel();
                row.SetBounds(4, y, pnlScheme.Width - 10, 36);
                row.BackColor = (on || sel) ? Theme.RowOn : Theme.Surface;
                row.Cursor = Cursors.Hand;

                Label nm = new Label();
                nm.Text = (on ? "● " : "") + name + (sel ? "　✓ 当前" : "") + (same ? "" : " *");
                nm.SetBounds(8, 2, row.Width - 40, 18);   // 右侧 24px 留给 ×，别把 × 压住
                nm.Font = Theme.UIBold;
                nm.ForeColor = Theme.Ink;
                nm.BackColor = Color.Transparent;

                Label mt = new Label();
                mt.Text = Lang.F("{0}/{1} 个位置 · {2} 个 MOD", slots, total, mods);
                mt.SetBounds(8, 19, row.Width - 40, 15);
                mt.Font = Theme.UISmall;
                mt.ForeColor = Theme.Ink3;
                mt.BackColor = Color.Transparent;

                string captured = name;
                EventHandler pick = delegate
                {
                    HideSchemeMenu();
                    SwitchAndApplyToProfile(captured);   // 2026-12-04：点一套 = 换勾选 + 直接写进游戏
                };
                row.Click += pick; nm.Click += pick; mt.Click += pick;
                // 删除这套方案（2026-12-03 用户要的）：× 平时不显示，鼠标停在这一行才浮出来，
                // 停在 × 上变琥珀色；点了先问一句。只删本地记录，游戏里的 addonlist 一动不动。
                // 显隐不能挂在 MouseEnter/Leave 上 —— 鼠标从行内挪到 × 上时行的 MouseLeave 会先触发，
                // × 刚要碰就消失（用户 2026-12-03 反馈「完全点不了」），改成下面那个 120ms 轮询。
                Label del = new Label();
                del.Text = "×";
                del.SetBounds(row.Width - 28, 7, 24, 22);
                del.Font = Theme.UIBold;
                del.ForeColor = Theme.Ink2;
                del.BackColor = Color.Transparent;
                del.TextAlign = ContentAlignment.MiddleCenter;
                del.Cursor = Cursors.Hand;
                del.Visible = false;
                del.Click += delegate { DeleteProfile(captured); };
                row.Controls.Add(del);
                // WinForms 里后 Add 的控件盖在上面：del 是最先加的，会被 nm/mt 两个透明 Label
                // 整块重绘掉（点击也命中文字），表现就是「× 看不见、点不动」。必须提到最前。
                del.BringToFront();
                schemeDelRows.Add(row);
                schemeDelBtns.Add(del);
                // 一进这行就把 × 亮出来（不等 120ms 轮询），只是隐藏交给轮询，避免 MouseLeave 抢先
                EventHandler peek = delegate { UpdateSchemeHoverAt(Cursor.Position); };
                row.MouseEnter += peek;
                nm.MouseEnter += peek;
                mt.MouseEnter += peek;
                row.Controls.Add(nm);
                row.Controls.Add(mt);
                pnlScheme.Controls.Add(row);
                y += 38;
            }
            // 弹层底部：把当前勾选另存为新方案（和方案按钮同一套入口，不另开窗口）
            {
                Label add = new Label();
                add.Text = Lang.S("＋ 把当前勾选另存为…");
                add.SetBounds(12, y + 4, pnlScheme.Width - 20, 20);
                add.Font = Theme.UISmall;
                add.ForeColor = Theme.Ink2;
                add.Cursor = Cursors.Hand;
                add.Click += delegate { HideSchemeMenu(); SaveProfile(); };
                pnlScheme.Controls.Add(add);
                y += 28;
            }
            pnlScheme.Height = Math.Min(360, y + 6);
            pnlScheme.ResumeLayout();
        }

        /// <summary>按钮上的字跟着当前选中项走。</summary>
        private void SyncSchemeButton()
        {
            if (btnScheme == null) return;
            string t = string.IsNullOrEmpty(selectedProfile) ? Lang.S("当前选择") : selectedProfile;
            btnScheme.Text = t + " ▾";
        }

        private void SelectProfile(string name)
        {
            selectedProfile = name ?? "";
            LoadSchemeKeys();
            RefreshMods();
            UpdateSchemeDiff();
            SyncSchemeButton();
            if (selectedProfile.Length > 0)
                Log("正在对照方案「" + selectedProfile + "」，点「套用」才会替换当前勾选");
        }

        /// <summary>
        /// 点方案行 = 直接把勾选换成这套（不是只选中做对照）。
        /// 2026-12-02 用户反馈「两个方案来回点，切换不了」：原来点行只改「对照对象」，
        /// 还要再点一次「套用」才动勾选，而两套的差异数又一样，看着就像点了没反应。
        /// 这里只改内存勾选，磁盘要等点「安装这套方案」才写 —— 点错了再点另一套就回来。
        /// </summary>
        /// <summary>
        /// 删掉一套方案（2026-12-03）：只删本地这份记录，绝不动游戏目录 —— 红线里游戏目录只写 addonlist 的 1/0，
        /// 而删方案连那一步都不碰，当前装着的 MOD 保持原样。
        /// 删的正好是「正在对照」或「正在用」的那套时，只把顶部退回「当前选择 ▾」，不自动跳到相邻方案
        /// （换哪套是用户的决定，替他选反而会让他点「套用」时误装）。
        /// </summary>
        private void DeleteProfile(string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            DialogResult r = MessageBox.Show(this,
                Lang.F("删掉方案「{0}」？", name) + "\r\n" + Lang.S("只删这套记录，游戏里现在装着的 MOD 不会变。"),
                Lang.S("删掉这套方案？"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (r != DialogResult.Yes) return;
            DoDeleteProfile(name);
        }

        /// <summary>确认之后的删除动作（探针也走这条，保证测的就是真路径）。</summary>
        private void DoDeleteProfile(string name)
        {
            try { ProfileStore.Delete(name); }
            catch (Exception ex)
            {
                Core.Log("FAIL", "删方案失败：" + name + "：" + ex.Message);
                MessageBox.Show(this, Lang.S("删除失败：") + ex.Message);
                return;
            }
            bool wasSel = string.Equals(name, selectedProfile, StringComparison.Ordinal);
            bool wasOn = string.Equals(name, appliedProfile, StringComparison.Ordinal);
            if (wasSel) selectedProfile = "";
            if (wasOn) appliedProfile = "";
            SyncSchemeButton();
            UpdateSchemeDiff();
            Log("已删掉方案「" + name + "」" + (wasSel ? "（这套正在对照，顶部退回「当前选择」）" : ""));
            // 点的是弹层里的 ×，这一轮事件还在用它：等事件走完再重建列表，别当场把它 Clear 掉
            BeginInvoke(new MethodInvoker(delegate
            {
                if (pnlScheme != null && pnlScheme.Visible) BuildSchemeMenu();
            }));
        }

        private void SwitchToProfile(string name)
        {
            Profile p = ProfileStore.Load(name);
            if (p == null) { SelectProfile(name); return; }
            selectedProfile = name;
            LoadSchemeKeys();
            LoadProfileIntoUi(p, true, false);
            RefreshMods();
            UpdateSchemeDiff();
            SyncSchemeButton();
            Log("已切到方案「" + name + "」：勾选换成 " + p.Mods.Count + " 个 MOD");
        }

        /// <summary>
        /// 点一套方案 = 一步到位：换勾选 + 立刻写进游戏（只翻 addonlist 的 1/0，不动 vpk）。
        /// 2026-12-04 用户定：原来「点方案（只换勾选）」和「再点一次（才写盘）」看着像重复按钮，
        /// 合并成一次点击；点错了再点另一套就回来，磁盘上只改那几行的开关值。
        /// </summary>
        private void SwitchAndApplyToProfile(string name)
        {
            SwitchToProfile(name);
            if (string.IsNullOrEmpty(selectedProfile)) return;
            // 只写 addonlist 的 1/0：同步、毫秒级、不扫库、不弹进度条；游戏开着也不打断（状态行会说明「下次加载生效」）
            // 只写「游戏里已经有这条」或「本来就装进 addons 了」的：库里没装的别往 addonlist 里塞新行
            Dictionary<string, bool> was = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            try { was = AddonList.Read(gameRoot.Trim()); } catch { }
            Dictionary<string, bool> st = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (ModGroup g0 in Catalog.Groups)
                foreach (ModItem p0 in g0.Parts)
                {
                    if (!was.ContainsKey(p0.Name) && !p0.Installed && !p0.FromGame) continue;
                    st[p0.Name] = checkedKeys.Contains(p0.Key);
                }
            if (st.Count == 0) return;
            if (ApplySwitches(st)) Log("已切到方案「" + name + "」并写进游戏：" + st.Count + " 条开关");
        }


        /// <summary>
        /// 方案行右侧的差异摘要：当前勾选 vs 选中的方案，各差几个。
        /// 只做统计，不改任何东西 —— 用户点「套用」之前就能看到会发生什么。
        /// </summary>
        private void UpdateSchemeDiff()
        {
            if (lblSchemeDiff == null) return;
            if (string.IsNullOrEmpty(selectedProfile)) { HideSchemeDiff(); return; }
            string name = selectedProfile;
            Profile p = ProfileStore.Load(name);
            if (p == null) { HideSchemeDiff(); return; }
            HashSet<string> stored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string k in p.Mods) if (Core.ByRel.ContainsKey(k)) stored.Add(k);
            int add = 0, del = 0;
            foreach (string k in stored) if (!checkedKeys.Contains(k)) add++;
            foreach (string k in checkedKeys) if (!stored.Contains(k)) del++;
            if (add == 0 && del == 0) { ShowSchemeDiff(Lang.S("与当前勾选一致"), Theme.Ok); return; }
            ShowSchemeDiff(Lang.F("套用将改 {0} 处：新增 {1} · 移除 {2}", add + del, add, del), Theme.Warn);
        }

        /// <summary>亮出差异摘要：同一句话不重复计 5 秒，免得后台刷新把它续成常亮。</summary>
        private void ShowSchemeDiff(string txt, Color c)
        {
            if (lblSchemeDiff == null) return;
            bool wasHidden = !lblSchemeDiff.Visible;
            bool changed = !string.Equals(lblSchemeDiff.Text, txt);
            lblSchemeDiff.Text = txt;
            lblSchemeDiff.ForeColor = c;
            if (wasHidden) { lblSchemeDiff.Visible = true; if (placeCtxBar != null) placeCtxBar(); }
            if ((changed || wasHidden) && diffTimer != null) { diffTimer.Stop(); diffTimer.Start(); }
        }

        private void HideSchemeDiff()
        {
            if (lblSchemeDiff == null) return;
            if (diffTimer != null) diffTimer.Stop();
            lblSchemeDiff.Text = "";
            if (lblSchemeDiff.Visible)
            {
                lblSchemeDiff.Visible = false;
                if (placeCtxBar != null) placeCtxBar();
            }
        }

        private bool CurrentSelectionDiffersFrom(Profile p)
        {
            if (p == null) return true;
            HashSet<string> stored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string k in p.Mods) if (Core.ByRel.ContainsKey(k)) stored.Add(k);
            if (!stored.SetEquals(checkedKeys)) return true;
            return false;
        }


        // 方案套用后把行的勾选状态跟 checkedKeys 对齐（不逐个触发部件默认逻辑）
        private void CheckRowsByKeys()
        {
            SyncPicks();
        }

        public string LayoutDump()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.AppendLine("窗口客户区: " + ClientSize.Width + " x " + ClientSize.Height);
            sb.AppendLine("游戏目录  : " + (gameRoot.Length == 0 ? "（未设置）" : gameRoot));
            sb.AppendLine("MOD 库分组: " + gMod.Width + " x " + gMod.Height);
            sb.AppendLine("方案树    : 树可见=" + (treeView != null && treeView.Visible) + "，树尺寸="
                          + (treeView == null ? "-" : treeView.Width + "x" + treeView.Height)
                          + "，位置 " + (treeView == null ? "-" : treeView.SlotCount.ToString()));
            sb.AppendLine("进度条    : " + bar.Left + "," + bar.Top + " " + bar.Width + " x " + bar.Height);
            sb.AppendLine("按钮行    : 顶=" + btnInstall.Top + " 左=" + btnInstall.Left);
            sb.AppendLine("开始装按钮: " + btnInstall.Left + "," + btnInstall.Top + " " + btnInstall.Width + " x " + btnInstall.Height);
            return sb.ToString();
        }

        /// <summary>底部那排（状态条 / 进度条 / 停止 / 替换此方案）钉在客户区底边，按物理高度算，不信锚点。</summary>
        /// <summary>提示型条目（未识别计数）：不描边、不填底，左侧一个小红点，和右侧的动作分开。</summary>
        private void CtxChipLink(Graphics g, Rectangle r, bool hidden, string text, bool hover)
        {
            if (hidden || r.Width <= 0 || string.IsNullOrEmpty(text)) return;
            if (hover)
            {
                using (System.Drawing.Drawing2D.GraphicsPath gp = Theme.Round(r, Theme.R))
                using (SolidBrush b = new SolidBrush(Theme.BtnHover)) g.FillPath(b, gp);
            }
            int dot = Dpi.S(6);
            using (SolidBrush db = new SolidBrush(Theme.Accent))
                g.FillEllipse(db, r.Left + Dpi.S(8), r.Top + (r.Height - dot) / 2, dot, dot);
            TextRenderer.DrawText(g, text, Theme.UI,
                new Rectangle(r.Left + Dpi.S(20), r.Top, Math.Max(0, r.Width - Dpi.S(24)), r.Height),
                Theme.Ink2, TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        /// <summary>鼠标落在哪个胶囊里：0 未识别 / -1 都不在（另存/套用两颗已删）。</summary>
        private int ChipAt(Point p)
        {
            if (chipUnmatchOn && chipUnmatch.Contains(p)) return 0;
            return -1;
        }

        /// <summary>换悬停的胶囊：进 / 出才重绘一次，鼠标在同一条胶囊里晃不抖。</summary>
        private void SetChipHover(int idx)
        {
            if (chipHover == idx) return;
            chipHover = idx;
            if (ctxBar == null) return;
            ctxBar.Cursor = idx >= 0 ? Cursors.Hand : Cursors.Default;
            ctxBar.Invalidate();
        }

        private void PinBottomRow(int physH)
        {
            int top = physH - Dpi.S(BottomBarH);
            // 卡片高度统一由 ApplyResponsive 按 modH 定（要留 8px 底边）。
            // 这里以前也写一次 gMod.Height，结果「尺寸没变」的调用会把它撑到窗口最下沿，
            // 和 modH 打架，卡片高度忽高忽低。
            // 进度条 / 停止：装在跑的时候临时占用页脚那一行
            if (bar != null) bar.Top = top - Dpi.S(StatusRowH) + Dpi.S(7);
            if (btnCancel != null) btnCancel.Top = top - Dpi.S(StatusRowH) + Dpi.S(1);
            // 状态条：独立一条 24px，铺满窗口底边（契约 v1）
            if (statusBar != null)
            {
                statusBar.SetBounds(0, physH - Dpi.S(StatusRowH), ClientSize.Width, Dpi.S(StatusRowH));
                statusBar.Invalidate();
                if (lblStatus != null)
                    lblStatus.SetBounds(Dpi.S(30), Dpi.S(2),
                        Math.Max(Dpi.S(160), statusBar.Width - Dpi.S(30) - Dpi.S(260)), Dpi.S(20));
                if (lblNotice != null)
                    lblNotice.SetBounds(statusBar.Width - Dpi.S(12) - Dpi.S(240), Dpi.S(2), Dpi.S(240), Dpi.S(20));
            }
        }

        private int lastFindX = -1;
        private int lastSchemeLeft = -1;   // 顶栏「方案 ▾」左边界（设计值），标题区宽度到它为止      // 顶栏按钮组左边界（设计值），标题区排版要用

        /// <summary>
        /// 顶栏品牌区：徽标 + 两行字。右边一直顶到「方案 ▾」左边；
        /// 窗口变宽只拉宽两行文字，徽标钉在左边距上不动。
        /// </summary>
        private void PlaceBrandRow()
        {
            if (lblBrand == null || lblBrandSub == null) return;
            // 标题区只到「方案 ▾」左边为止 —— 方案和搜索上顶栏后，这里不再管它们
            // lastSchemeLeft / lastFindX 存的是**已经缩放过的物理像素**，这里不能再套 Dpi.S
            // —— 以前套了两层，125% 以上标题会被放大一倍，直接压到「方案 ▾」上。
            int right = lastSchemeLeft > 0 ? lastSchemeLeft - Dpi.S(14) : lastFindX - Dpi.S(16);
            int badge = Dpi.S(32);
            int textX = Dpi.S(Theme.M) + badge + Dpi.S(10);
            // 保底 120 会把标题顶到「方案 ▾」上（1120 实测压字）：宽度按实际可用算，
            // 不够就把第二行收掉 —— 标题省略一半，比两行都被切成片好读。
            int w = Math.Max(0, right - textX);
            if (lblBrandMark != null) lblBrandMark.SetBounds(Dpi.S(Theme.M), Dpi.S(12), badge, badge);
            lblBrand.SetBounds(textX, Dpi.S(8), w, Dpi.S(20));
            lblBrandSub.SetBounds(textX, Dpi.S(29), w, Dpi.S(16));
            lblBrand.Visible = w >= Dpi.S(64);
            lblBrandSub.Visible = w >= Dpi.S(120);
        }

        /// <summary>顶栏徽标：32×32 圆角红底 + 白字「MOD」。用 Label 自绘，不新增控件类。</summary>
        private void PaintBrandMark(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, lblBrandMark.Width, lblBrandMark.Height);
            using (System.Drawing.Drawing2D.GraphicsPath p = Theme.Round(r, Dpi.S(8)))
            {
                using (SolidBrush b = new SolidBrush(Theme.Primary)) g.FillPath(b, p);
            }
            TextRenderer.DrawText(g, "MOD", brandMarkFont, r, Theme.PrimaryInk,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }

        // ---------------------------------------------------------------- 自绘标题栏

        private CaptionButton capMin, capMax, capClose;
        private const int CapW = 44;          // 单颗按钮宽（≥32 命中区）
        private const int CapH = 30;

        /// <summary>顶栏右端那三颗窗口键。位置在 ApplyResponsive 里跟着窗口宽度算。</summary>
        private void BuildCaption()
        {
            capMin = new CaptionButton(); capMin.Button = CaptionButton.Kind.Min;
            capMax = new CaptionButton(); capMax.Button = CaptionButton.Kind.Max;
            capClose = new CaptionButton(); capClose.Button = CaptionButton.Kind.Close;

            capMin.Click += delegate { WindowState = FormWindowState.Minimized; };
            capMax.Click += delegate
            {
                WindowState = WindowState == FormWindowState.Maximized
                    ? FormWindowState.Normal : FormWindowState.Maximized;
                SyncCaptionState();
            };
            capClose.Click += delegate { Close(); };

            Controls.Add(capMin); Controls.Add(capMax); Controls.Add(capClose);
            capMin.BringToFront(); capMax.BringToFront(); capClose.BringToFront();

            // 顶栏空白处和标题文字都可以拖窗口：交给系统做，贴边吸附和双击最大化都是现成的
            lblBrand.Cursor = Cursors.Default;
            lblBrand.MouseDown += delegate(object s2, MouseEventArgs e2) { if (e2.Button == MouseButtons.Left) Native.DragMove(Handle); };
            lblBrand.DoubleClick += delegate { ToggleMax(); };
            MouseDown += delegate(object s2, MouseEventArgs e2)
            {
                if (e2.Button == MouseButtons.Left && e2.Y < Dpi.S(56)) Native.DragMove(Handle);
            };
            DoubleClick += delegate { ToggleMax(); };
            Resize += delegate { SyncCaptionState(); };
            ApplyResponsive();          // 位置按窗口宽度算：BuildUi 那次还不知道这三颗按钮存在
            SyncCaptionState();
        }

        private void ToggleMax()
        {
            WindowState = WindowState == FormWindowState.Maximized
                ? FormWindowState.Normal : FormWindowState.Maximized;
            SyncCaptionState();
        }

        /// <summary>窗口键组的左边界（设计值）：贴右 8px，三颗并排。</summary>
        private int CapStartX(int W) { return W - 8 - CapW * 3; }

        /// <summary>不管尺寸有没有变，都把三颗窗口键摆到顶栏右上角。</summary>
        private void PlaceCaption(int physW)
        {
            if (capMin == null) return;
            int W = Dpi.Un(physW);
            int x = Dpi.S(CapStartX(W));
            int y = Dpi.S((56 - CapH) / 2);
            int w = Dpi.S(CapW), h = Dpi.S(CapH);
            capMin.SetBounds(x, y, w, h);
            capMax.SetBounds(x + w, y, w, h);
            capClose.SetBounds(x + 2 * w, y, w, h);
            capMin.BringToFront(); capMax.BringToFront(); capClose.BringToFront();
        }

        private void SyncCaptionState()
        {
            if (capMax == null) return;
            capMax.Button = WindowState == FormWindowState.Maximized
                ? CaptionButton.Kind.Restore : CaptionButton.Kind.Max;
        }

        // WM_NCHITTEST：无边框后四条边要自己认，不然窗口拉不动
        private const int WM_NCHITTEST = 0x0084;
        private const int WM_GETMINMAXINFO = 0x0024;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct POINTAPI { public int X, Y; }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct MINMAXINFO
        {
            public POINTAPI ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct RECTAPI { public int Left, Top, Right, Bottom; }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize; public RECTAPI rcMonitor, rcWork; public int dwFlags;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCHITTEST && WindowState == FormWindowState.Normal)
            {
                // lParam 是屏幕坐标（低 16 位 x、高 16 位 y，带符号）
                int sx = unchecked((short)(long)m.LParam);
                int sy = unchecked((short)((long)m.LParam >> 16));
                Point p = PointToClient(new Point(sx, sy));
                int b = Dpi.S(6);
                bool l = p.X <= b, r = p.X >= ClientSize.Width - b;
                bool t = p.Y <= b, bo = p.Y >= ClientSize.Height - b;
                int hit = 0;
                if (t && l) hit = 13;             // HTTOPLEFT
                else if (t && r) hit = 14;         // HTTOPRIGHT
                else if (bo && l) hit = 16;        // HTBOTTOMLEFT
                else if (bo && r) hit = 17;        // HTBOTTOMRIGHT
                else if (l) hit = 10;              // HTLEFT
                else if (r) hit = 11;              // HTRIGHT
                else if (t) hit = 12;              // HTTOP
                else if (bo) hit = 15;             // HTBOTTOM
                if (hit != 0) { m.Result = (IntPtr)hit; return; }
            }
            else if (m.Msg == WM_GETMINMAXINFO)
            {
                // 无边框窗口最大化默认会盖住任务栏：按显示器工作区给尺寸
                try
                {
                    MINMAXINFO mmi = (MINMAXINFO)System.Runtime.InteropServices.Marshal.PtrToStructure(
                        m.LParam, typeof(MINMAXINFO));
                    IntPtr mon = MonitorFromWindow(Handle, 2 /*MONITOR_DEFAULTTONEAREST*/);
                    MONITORINFO mi = new MONITORINFO();
                    mi.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(MONITORINFO));
                    if (GetMonitorInfo(mon, ref mi))
                    {
                        mmi.ptMaxPosition.X = mi.rcWork.Left - mi.rcMonitor.Left;
                        mmi.ptMaxPosition.Y = mi.rcWork.Top - mi.rcMonitor.Top;
                        mmi.ptMaxSize.X = mi.rcWork.Right - mi.rcWork.Left;
                        mmi.ptMaxSize.Y = mi.rcWork.Bottom - mi.rcWork.Top;
                        System.Runtime.InteropServices.Marshal.StructureToPtr(mmi, m.LParam, true);
                    }
                }
                catch { }
            }
            base.WndProc(ref m);
        }

        private void ApplyResponsive()
        {
            int physW = ClientSize.Width, physH = ClientSize.Height;
            // 底部那排先无条件钉到客户区底边：以前这段在下面的 early-return 之后，
            // 尺寸判定「没变」就整段跳过，而锚点已经先把按钮挪到了旧位置 ——
            // 结果底下空出一大块、按钮还贴着窗口外面（2026-11-19 实测 1431×737 整排掉下去）。
            PinBottomRow(physH);
            PlaceCaption(physW);       // 三颗窗口键只跟宽度有关，不能放在尺寸早退之后
            Core.Log("INFO", "GEOM 客户区 " + physW + "x" + physH + " 缩放 " + Dpi.Factor
                + " | gMod " + (gMod == null ? "null" : ("top=" + gMod.Top + " h=" + gMod.Height + " bottom=" + (gMod.Top + gMod.Height)))
                + " | 状态行 top=" + (lblStatus == null ? -1 : lblStatus.Top)
                + " | 底栏高=" + Dpi.S(BottomBarH));
            if (physW == lastRespW && physH == lastRespH) return;
            lastRespW = physW;
            lastRespH = physH;
            // 全部按 96dpi 的设计坐标算，最后一次性乘缩放比例。
            // 直接拿物理像素算会把已经缩放过的控件又按原值压回去（越排越小）。
            int W = Dpi.Un(physW);
            SuspendLayout();
            int rightX = Theme.M;                              // 左栏已撤，右栏永远满宽
            int rightW = W - Theme.M - rightX;

            gMod.Left = Dpi.S(rightX);
            gMod.Width = Dpi.S(rightW);
            viewHost.Left = Dpi.S(12);
            viewHost.Width = Dpi.S(rightW - 24);
            if (ctxBar != null)
            {
                ctxBar.SetBounds(Dpi.S(rightX), Dpi.S(56), Dpi.S(rightW), Dpi.S(38));
                if (placeCtxBar != null) placeCtxBar();
            }

            // 纵向也得每次重算。BuildUi 那次是按「当时的客户区」写死的绝对值，之后全靠 Anchor
            // 记住「距底多远」来跟；可只要那次的基数就已经不对（高 DPI 下 BuildUi 把物理像素
            // 当设计值用、或者窗口在建子控件之前被 MinimumSize / AutoScale 抬过一次），这个
            // 「距离」就会是负数或偏大，于是右栏一直往下长，把底部那排按钮整块盖住 ——
            // 用户看到的就是「下面的按钮全没了」。所以这里按设计坐标把每条高度重新算死。
            int H = Dpi.Un(physH);
            {
                // 卡片一路铺到窗口底边（只留 8px 边距）：以前底下还要腾出 28px 给状态行，
                // 那一条空带就是用户说的「难看的下巴」。现在状态那行搬进卡片里当最后一行。
                int modH = H - 56 - StatusRowH - 8;
                gMod.Top = Dpi.S(56 + 38);
                gMod.Height = Dpi.S(modH - 38);
                viewHost.Top = 0;   // 不再内缩：预览图从卡片最上沿开始，别在横栏下面留一条空带
                // 卡片内部：标题 22 + 方案/搜索行 + 树 + 最后一行状态
                viewHost.Height = Dpi.S(Math.Max(80, (modH - 38) - 8));

                // 底部动作区同理：Anchor 只在「距底多远」这一维上跟，自检里连着改几档尺寸时
                // 会一路漂（窗口缩回 900 却还停在 200% 的位置），所以每次按设计值钉死。
                btnInstall.Top = Dpi.S(12);
                btnInstall.Left = Dpi.S(CapStartX(W) - 16) - Dpi.S(W >= 1240 ? Theme.FitW(Lang.S("工坊"), Theme.UIBold, 124, 40) : 124);   // 让开右上角三颗窗口键；窄窗仍用 124，先保搜索宽
                bar.Top = Dpi.S(H - 26);
                btnCancel.Top = Dpi.S(H - 34);
                // 状态行位置由 PinBottomRow 统一给（它按物理像素算，换算不会漂）
            }

            // 顶部：品牌区（标题 + 当前游戏目录）· 工具 · 主操作
            const int findW = 32;
            const int settingsW = 32;
            const int viewW = 32;
            const int wsW = 32;
            const int topGap = 8;
            const int groupGap = 12;      // 2026-12-02：10 不在 4 的栅格上，和 8 / 18 三种间距并存，统一到 12
            int installW = W >= 1240 ? Theme.FitW(Lang.S("工坊"), Theme.UIBold, 124, 40) : 124;
            const int refreshW = 32;
            int installX = CapStartX(W) - 16 - installW;
            int refreshX = installX - groupGap - refreshW;
            int settingsX = refreshX - groupGap - settingsW;
            int viewX = settingsX - groupGap - viewW;
            int wsX = viewX - groupGap - wsW;
            int findX = wsX - topGap - findW;
            int basesX = W < 920 ? findX : findX - topGap - 32;   // 「前置底座」在启动项左边；窄窗让它位，先保搜索

            // 顶栏按可用宽度分配：窄窗先保徽标、方案和搜索，品牌说明自动收起
            {
                bool compactTop = W < 920;
                int clearW2 = Dpi.S(compactTop ? 32 : (W < 1240 ? 40 : (W < 1360 ? 44 : 52)));
                int schemeW2 = Dpi.S(compactTop ? 96 : (W < 1240 ? 112 : (W < 1360 ? 128 : 150)));
                int schemeGap = Dpi.S(compactTop ? 8 : 14);
                int searchMin = Dpi.S(W < 1240 ? 150 : 170);
                int searchMax = Dpi.S(W < 1360 ? 260 : 360);
                int searchRight = Dpi.S(basesX) - Dpi.S(14);
                int brandMin = Dpi.S(W < 1240 ? 0 : (W < 1360 ? 110 : 190));
                int brandW = brandMin;
                int textX = Dpi.S(Theme.M) + Dpi.S(32) + Dpi.S(10);
                int schemeLeft = textX + brandW + schemeGap;
                int searchW2 = searchRight - clearW2 - Dpi.S(6) - (schemeLeft + schemeW2 + schemeGap);
                if (searchW2 < searchMin)
                {
                    brandW = Math.Max(0, brandW - (searchMin - searchW2));
                    schemeLeft = textX + brandW + schemeGap;
                    searchW2 = searchRight - clearW2 - Dpi.S(6) - (schemeLeft + schemeW2 + schemeGap);
                }
                int schemeRight = schemeLeft + schemeW2 + schemeGap;
                int searchRoom = searchRight - clearW2 - Dpi.S(6) - schemeRight;
                int searchUsableMin = Dpi.S(64);
                bool showSearch = searchRoom >= searchUsableMin;
                searchUiVisible = showSearch;
                searchW2 = showSearch ? Math.Max(searchUsableMin, Math.Min(searchMax, searchRoom)) : 0;
                int searchLeft = searchRight - clearW2 - Dpi.S(6) - searchW2;
                searchCapVisible = showSearch && searchLeft - Dpi.S(40) >= schemeRight + Dpi.S(8);
                lastSchemeLeft = schemeLeft;
                if (btnScheme != null) btnScheme.SetBounds(schemeLeft, Dpi.S(12), schemeW2, Theme.H);
                if (lblSearchCap != null)
                {
                    lblSearchCap.SetBounds(searchLeft - Dpi.S(40), Dpi.S(18), Dpi.S(34), Dpi.S(20));
                    lblSearchCap.Visible = searchCapVisible;
                }
                if (pnlSearch != null && txtSearch != null)
                {
                    // 2026-12-02 审计：顶栏 56 高、按钮 32 高，纵向应当统一落在 12..44。
                    // 外框 32 高（和旁边按钮同高同基线），里面的 TextBox 24 高、居中放，
                    // 字就不会挤在框的上半截。
                    pnlSearch.SetBounds(searchLeft, Dpi.S(12), searchW2, Theme.H);
                    pnlSearch.Visible = showSearch;
                    // 红字贴着搜索框底边（顶栏 56 高、搜索框占 12..44，只剩 44..56 这 12px）
                    if (lblUpdate != null)
                    {
                        // 顶栏 56 高不够放一行字，往下占用内容区顶上那条空白（56..60 处中间是空的），
                        // 不然 11.5px 的字会被裁掉下半截。
                        lblUpdate.SetBounds(searchLeft, Dpi.S(45), Math.Max(Dpi.S(80), searchW2), Dpi.S(15));
                        lblUpdate.Visible = showSearch && pendingUpdate != null;
                        lblUpdate.BringToFront();
                    }
                    int innerH = Dpi.S(24);
                    txtSearch.SetBounds(Dpi.S(10), Math.Max(0, (Theme.H - innerH) / 2), Math.Max(Dpi.S(12), searchW2 - Dpi.S(20)), innerH);
                    txtSearch.Visible = showSearch;
                }
                if (lblSearchHint != null && txtSearch != null)
                {
                    lblSearchHint.SetBounds(Dpi.S(10), Math.Max(0, (Theme.H - Dpi.S(24)) / 2), Math.Max(Dpi.S(12), searchW2 - Dpi.S(36)), Dpi.S(24));
                    lblSearchHint.Visible = showSearch && !txtSearch.Focused && txtSearch.Text.Length == 0;
                }
                if (btnClearSearch != null)
                {
                    btnClearSearch.SetBounds(searchRight - clearW2, Dpi.S(12), clearW2, Theme.H);
                    btnClearSearch.Visible = showSearch;
                }
                if (pnlScheme != null) pnlScheme.SetBounds(schemeLeft, Dpi.S(52), Math.Max(Dpi.S(260), schemeW2), Dpi.S(200));
            }
            lastFindX = findX;
            PlaceBrandRow();
            btnLaunch.Left = Dpi.S(findX);
            btnBases.Left = Dpi.S(basesX);
            btnBases.Visible = W >= 920;
            btnSettings.Left = Dpi.S(settingsX);
            if (btnRefreshLib != null) btnRefreshLib.Left = Dpi.S(refreshX);
            btnView.Left = Dpi.S(viewX);
            if (btnWorkshop != null) btnWorkshop.Left = Dpi.S(wsX);

            // 底部：右边一组（工具 + 次要 + 主操作）
            btnInstall.Left = Dpi.S(installX);
            btnInstall.Top = Dpi.S(12);
            btnInstall.Width = Dpi.S(installW);
            lblStatus.Width = Dpi.S(W - 2 * Theme.M - 258);   // 右边留 4px 给「N 个 MOD · X GB」，别让两段字压在一起
            if (lblNotice != null) { lblNotice.Left = Dpi.S(W - Theme.M - 240); lblNotice.Top = lblStatus.Top; }
            // 重复嫌疑提示 → 卡片第二行右端（方案/搜索上顶栏后，这行右半边正好空着）
            if (lblConflict != null) lblConflict.BringToFront();   // 位置由 placeCtxBar 按胶囊实际位置排
            // 进度条 / 停止按钮 / 校验条 都从左边距起步（三者互斥显示，共用同一块）
            {
                int preLeft = Theme.M;
                int barW = Math.Max(160,
                    (W - Theme.M - 112) - preLeft - 8 - 92 - 8);
                bar.Left = Dpi.S(preLeft);
                bar.Width = Dpi.S(barW);
                btnCancel.Left = Dpi.S(preLeft + barW + 8);
                if (lblPre != null)
                {
                    lblPre.Left = Dpi.S(preLeft);
                    lblPre.Width = Dpi.S(Math.Max(200, barW + 8 + 92));
                }
            }

            ResumeLayout(true);
        }

        /// <summary>
        /// 自检用：换一个缩放比例跑一遍排版，看控件有没有排到窗口外面、有没有互相盖住。
        /// 只验证 ApplyResponsive 自己的算术（那里面每个数都乘了缩放比例）；
        /// 真实窗体加载时还会有一轮 AutoScale 去放大 BuildUi 里写死的 Bounds，
        /// 那部分只能在 125% / 150% 的真机上看，这里模拟不出来。
        /// </summary>
        /// <summary>
        /// 通用排版体检：把一个窗口里所有可见控件的「兄弟重叠」和「出界」扫一遍，写进 layout-audit.txt。
        /// 2026-11-27 的教训：设置页那行说明文字宽 420，压到了右边的分段控件上；Label 的「透明」背景
        /// 实际会把卡片底色重画一遍，于是控件左半截连字一起被盖掉。这种问题肉眼要盯着才看得见，
        /// 所以做成自检，跟着 --layoutself 每次跑。
        /// </summary>
        internal int AuditLayout(System.Windows.Forms.Form f, string name)
        {
            int bad = 0;
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.AppendLine("== " + name + "  " + f.Width + "x" + f.Height);
            bad += AuditWalk(f, sb);
            try { System.IO.File.AppendAllText(System.IO.Path.Combine(Core.LogDir, "layout-audit.txt"), sb.ToString(), new System.Text.UTF8Encoding(false)); }
            catch { }
            return bad;
        }

        private static int AuditWalk(System.Windows.Forms.Control parent, System.Text.StringBuilder sb)
        {
            int bad = 0;
            Rectangle area = parent.ClientRectangle;
            List<System.Windows.Forms.Control> kids = new List<System.Windows.Forms.Control>();
            foreach (System.Windows.Forms.Control c in parent.Controls) if (c.Visible) kids.Add(c);

            // 开了滚动的容器：内容超出可视区是正常行为（滚动条就是干这个的），不算出界
            // ScrollHost 自己管滚动（不是 AutoScroll），树体故意比可视区高
            System.Windows.Forms.ScrollableControl sc = parent as System.Windows.Forms.ScrollableControl;
            bool scrollable = (sc != null && sc.AutoScroll) || parent is ScrollHost;
            foreach (System.Windows.Forms.Control c in kids)
            {
                Rectangle b = c.Bounds;
                if (!scrollable && (b.Left < -2 || b.Top < -2 || b.Right > area.Width + 2 || b.Bottom > area.Height + 2))
                {
                    bad++;
                    sb.AppendLine("  出界  " + Where(parent) + " → " + Describe(c));
                }
            }

            // 兄弟互相压：完全包含的不算（提示文字叠在输入框里是故意的），部分相交才算
            for (int i = 0; i < kids.Count; i++)
            {
                for (int j = i + 1; j < kids.Count; j++)
                {
                    Rectangle a = kids[i].Bounds, b = kids[j].Bounds;
                    if (!a.IntersectsWith(b)) continue;
                    Rectangle x = Rectangle.Intersect(a, b);
                    if (x.Width * x.Height < 6) continue;
                    if (a.Contains(b) || b.Contains(a)) continue;
                    // 输入框上的灰色占位提示（透明 Label 压在 TextBox 上）是故意叠的，不算问题：
                    // 要么它明说自己是透明 Label 压着输入框，要么它基本整块落在对方里面（≥60%）。
                    if (IsHintOverInput(kids[i], kids[j]) || IsHintOverInput(kids[j], kids[i])) continue;
                    if (x.Width * x.Height >= 0.6f * Math.Min(a.Width * a.Height, b.Width * b.Height)) continue;
                    bad++;
                    sb.AppendLine("  重叠  " + Where(parent) + " → " + Describe(kids[i])
                        + "  ×  " + Describe(kids[j]) + "   交集 " + x.Width + "x" + x.Height);
                }
            }

            foreach (System.Windows.Forms.Control c in kids) bad += AuditWalk(c, sb);
            return bad;
        }

        private static bool IsHintOverInput(System.Windows.Forms.Control hint, System.Windows.Forms.Control input)
        {
            if (!(hint is Label) || hint.BackColor != Color.Transparent) return false;
            return input is TextBox || input is ComboBox || input is RichTextBox;
        }

        private static string Describe(System.Windows.Forms.Control c)
        {
            string t = "";
            try { t = c.Text ?? ""; } catch { }
            t = t.Replace("\r", " ").Replace("\n", " ");
            if (t.Length > 14) t = t.Substring(0, 14) + "…";
            return c.GetType().Name + (t.Length > 0 ? "[" + t + "]" : "") + " @ " + c.Bounds;
        }

        private static string Where(System.Windows.Forms.Control p)
        {
            string s = p.GetType().Name;
            while (p.Parent != null) { p = p.Parent; s = p.GetType().Name + "." + s; }
            return s;
        }

        private static bool recWallChecked;      // 推荐墙的自检只跑一次（LayoutSelfTest 会按几种宽度各跑一遍）

        internal int LayoutSelfTest(float factor, int designW, int designH)
        {
            int bad = 0;
            float savedFactor = Dpi.Factor;
            Size savedSize = ClientSize;
            Size savedMinimum = MinimumSize;
            try
            {
                Dpi.Factor = factor;
                ApplyMinimumSize();
                Rectangle screen = Screen.PrimaryScreen.WorkingArea;
                int wantMinW = Dpi.S(Math.Min(1120, Math.Max(1, Dpi.Un(screen.Width) - 20)));
                int wantMinH = Dpi.S(Math.Min(740, Math.Max(1, Dpi.Un(screen.Height) - 20)));
                if (MinimumSize.Width != wantMinW || MinimumSize.Height != wantMinH)
                {
                    bad++;
                    Core.Log("FAIL", "LAYOUT 最小尺寸未随 DPI 换算：" + MinimumSize + "，应为 " + new Size(wantMinW, wantMinH));
                }
                int W = Dpi.S(designW);
                if (W < wantMinW || Dpi.S(designH) < wantMinH) MinimumSize = new Size(1, 1);
                ClientSize = new Size(W, Dpi.S(designH));
                lastRespW = lastRespH = -1;
                ApplyResponsive();

                string tag = "LAYOUT " + (int)Math.Round(factor * 100) + "%：";
                int m = Dpi.S(Theme.M);

                // 底部右侧三连从右往左排：位置必须严格递减，最左的不能压进左边距，最右的不能出窗
                // 方案 B（2026-11-19）：主操作上顶栏，底部只剩一行状态。
                // 下面这几条原来量的是底部那排，现在改成量顶栏：主操作必须在设置左边、且不出窗。
                // 「一键还原」按钮已移除：进度条 / 停止按钮直接从左边距起步，不再让位
                if (btnInstall.Left + btnInstall.Width > W - m + 1) { bad++; Core.Log("FAIL", tag + "「替换此方案」出窗"); }
                if (bar.Left < m - Dpi.S(2)) { bad++; Core.Log("FAIL", tag + "进度条跑出左边距"); }
                // 进度条 / 停止按钮 / 主按钮 三者同一行，从左到右必须严格排开，谁都不许压谁
                if (bar.Left + bar.Width > btnCancel.Left)
                { bad++; Core.Log("FAIL", tag + "进度条压住了「停止剩余」"); }
                if (btnCancel.Left + btnCancel.Width > W - m)
                { bad++; Core.Log("FAIL", tag + "「停止剩余」跑出右边距"); }

                // 顶部：设置 ← 工坊 ← 抽屉 ← 台面 ← 启动项 ← 浏览（从左到右依次右移）
                FlatButton[] top = new FlatButton[] { btnLaunch, btnWorkshop, btnView, btnSettings, btnRefreshLib, btnInstall };
                if (btnSettings.Left + Dpi.S(60) > W - m + 1) { bad++; Core.Log("FAIL", tag + "「设置」出窗"); }
                for (int i = 1; i < top.Length; i++)
                {
                    // 按前一个按钮的实际宽度比，不写死 56：顶栏按钮 2026-11-25 从「52~76 宽的文字按钮」
                    // 改成了 32px 纯图标，固定阈值会把正常间距误判成重叠。
                    int gapNeed = top[i - 1].Width + Dpi.S(2);
                    if (top[i].Left <= top[i - 1].Left + gapNeed) { bad++; Core.Log("FAIL", tag + "顶部按钮叠在一起：" + top[i].Text); }
                }
                // 品牌区（徽标 + 标题两行）不许压到「方案 ▾」上。
                // 2026-11-26 1120 宽实测：标题右边界越过方案按钮 60px，标题被切成「L4D2 MOD 管理」。
                if (lblBrand.Left + lblBrand.Width > btnScheme.Left)
                {
                    bad++;
                    Core.Log("FAIL", tag + "品牌标题压住「方案 ▾」：标题右 " + (lblBrand.Left + lblBrand.Width)
                        + "px / 方案左 " + btnScheme.Left + "px");
                }

                // 2026-12-02：搜索改成「外框面板 + 内嵌 TextBox」，量外框 pnlSearch 的几何；
                // 内层 TextBox 只是外框进去 10px，用它量会把正常的内缩误判成「太窄」。
                if (searchUiVisible && pnlSearch != null && pnlSearch.Left < btnScheme.Right)
                { bad++; Core.Log("FAIL", tag + "搜索框压住方案选择器"); }
                if (searchCapVisible && lblSearchCap.Left < btnScheme.Right)
                { bad++; Core.Log("FAIL", tag + "搜索标题压住方案选择器"); }
                if (searchUiVisible && pnlSearch != null && pnlSearch.Width < Dpi.S(64))
                { bad++; Core.Log("FAIL", tag + "搜索框窄于可用下限"); }
                if (designW >= 800 && designW < 920 && !searchUiVisible)
                { bad++; Core.Log("FAIL", tag + "窄窗搜索不应被隐藏"); }
                if (designW >= 800 && designW < 920 && pnlSearch != null && pnlSearch.Width < Dpi.S(80))
                { bad++; Core.Log("FAIL", tag + "窄窗搜索没有留下足够输入宽度"); }
                if (searchUiVisible && pnlSearch != null && pnlSearch.Right > btnClearSearch.Left + Dpi.S(2))
                { bad++; Core.Log("FAIL", tag + "搜索框压住清空按钮"); }

                // 两栏：右栏整体落在窗口里，且不压到左栏
                if (gMod.Left < m) { bad++; Core.Log("FAIL", tag + "右栏左边距算成负数"); }
                if (gMod.Left + gMod.Width > W) { bad++; Core.Log("FAIL", tag + "右栏超出窗口"); }
                // 右栏底边必须停在按钮行上面。这一条专门抓「窗口变矮 / 高 DPI 下右栏一路长到底，
                // 把开始安装那排整块盖住」——盖住之后按钮看得见文字、点不中，或者干脆整排消失。
                // 底栏撤掉后右栏可以长到窗口下沿；但不许越过窗口，也不许列表压进页脚那一行
                if (gMod.Top + gMod.Height > ClientSize.Height + 1)
                {
                    bad++;
                    Core.Log("FAIL", tag + "右栏底边 " + (gMod.Top + gMod.Height)
                        + "px 越过窗口下沿（客户区高 " + ClientSize.Height + "px）");
                }
                // 页脚（状态条）自 2026-11-25 起是窗体上的独立 Panel，lblStatus 成了它的子控件，
                // Top 是相对状态条的，不能直接拿来跟绝对坐标比。
                int footerTop = statusBar != null ? statusBar.Top : lblStatus.Top;
                if (gMod.Top + viewHost.Top + viewHost.Height > footerTop + Dpi.S(2))
                {
                    bad++;
                    Core.Log("FAIL", tag + "候选列表压进页脚：列表底 "
                        + (gMod.Top + viewHost.Top + viewHost.Height) + "px / 页脚顶 " + footerTop + "px");
                }
                if (viewHost.Width <= 0) { bad++; Core.Log("FAIL", tag + "台面宽度算成 0"); }

                // 候选列表的列宽：ListView 的 Columns[].Width 不受 AutoScaleMode.Dpi 管，
                // 得自己乘。96dpi 设计值：改了什么 100 / 大小 74 / 已装 84 / 开关 62。
                // 本地模式没有「已装」这一列（CatTree.Cols 里 instW 收成 0，宽度给了名字列），
                // 所以合计随模式变，不能写死 320 —— b8cbf63e 把「并给开关列」改成「并给名字列」
                // 之后合计从 320 掉到 236，这条断言就一直红着。
                // 另外按列分别换算再相加，别拿 Dpi.S(320) 去比：每列各自取整，和取整一次不是一回事。
                int[] cols = CatTree.ColsForTest(2000);
                int colSum = cols[0] + cols[1] + cols[2] + cols[3];
                // 设计值从实现本身量一次（临时把缩放压回 1），别再写死 320：
                // 定宽列改过几版，写死的数只能靠人记得同步 —— 2026-11-19 就是这么攒出 8 条假失败。
                float keepFactor = Dpi.Factor;
                Dpi.Factor = 1f;
                int[] baseCols = CatTree.ColsForTest(2000);
                Dpi.Factor = keepFactor;
                int baseSum = baseCols[0] + baseCols[1] + baseCols[2] + baseCols[3];
                // 每列各自换算再相加：CatTree.Cols 是一列一列 Dpi.S 的，
                // 拿 Dpi.S(合计) 去比，高 DPI 下会差一两像素、白报失败。
                int colWant = Dpi.S(baseCols[0]) + Dpi.S(baseCols[1]) + Dpi.S(baseCols[2]) + Dpi.S(baseCols[3]);
                if (colSum != colWant)
                {
                    bad++;
                    Core.Log("FAIL", tag + "列表定宽列合计 " + colSum + "px，应为 " + colWant
                        + "px（设计值 " + baseSum + " 没跟着缩放，高 DPI 下这几列会截字）");
                }
                else Core.Log("INFO", tag + "列表定宽列合计 " + colSum + "px（设计值 " + baseSum + "）");

                // 推荐墙：封面确认取不到时整张摘掉、后面的条目顶上来（2026-12-01 用户定的规则）。
                // 只碰数据结构（不联网、不建窗口），几十微秒，挂在这里一起跑。
                if (!recWallChecked)
                {
                    recWallChecked = true;
                    RecGrid rg = null;
                    try
                    {
                        rg = new RecGrid();
                        rg.Size = new Size(Dpi.S(700), Dpi.S(180));
                        List<WsItem> its = new List<WsItem>();
                        List<Image> noPics = new List<Image>();
                        for (int k = 1; k <= 14; k++)
                        {
                            WsItem w = new WsItem();
                            w.Id = "w" + k; w.Title = "卡" + k; w.Preview = "http://x/" + k;
                            its.Add(w); noPics.Add(null);
                        }
                        rg.SetItems(its, noPics);
                        int capBefore = rg.Capacity;
                        string want = "";
                        for (int k = 1; k <= 14; k++)
                        {
                            if (k == 3) continue;
                            if (want.Length > 0) want += ",";
                            want += "w" + k;
                        }
                        rg.DropById("w3");
                        string got = rg.WallIds;
                        if (got != want)
                        {
                            bad++;
                            Core.Log("FAIL", tag + "推荐墙摘掉第 3 张后顺序不对：" + got + "，应为 " + want);
                        }
                        if (rg.Capacity < 12 || rg.Capacity < capBefore)
                        {
                            bad++;
                            Core.Log("FAIL", tag + "推荐墙容量异常：" + rg.Capacity + "（摘图前 " + capBefore + "）");
                        }
                        if (got.Split(',').Length < rg.Capacity)
                        {
                            bad++;
                            Core.Log("FAIL", tag + "摘图后卡位填不满：" + got.Split(',').Length + " 条 / 容量 " + rg.Capacity);
                        }
                        Core.Log("OK", tag + "推荐墙：摘掉第 3 张后剩 " + got.Split(',').Length + " 条，容量 " + rg.Capacity + "，顶上顺序正确");
                    }
                    catch (Exception ex2) { bad++; Core.Log("FAIL", tag + "推荐墙自检异常: " + ex2.Message); }
                    finally { if (rg != null) { try { rg.Dispose(); } catch { } } }
                }
                if (bad == 0) Core.Log("OK", tag + "无重叠、无越界（窗口 " + W + "px，设计宽 " + designW + "）");
            }
            catch (Exception ex) { bad++; Core.Log("FAIL", "LAYOUT 异常: " + ex.Message); }
            finally
            {
                Dpi.Factor = savedFactor;
                MinimumSize = savedMinimum;
                ClientSize = savedSize;
                lastRespW = lastRespH = -1;
                ApplyResponsive();
            }
            return bad;
        }

        private bool TestWritable(string dir)
        {
            // 只探我们真正会写的那一个文件：left4dead2\addonlist.txt。
            // 打开就算过 —— 不写一个字节、不新建、不删除，目录里不留任何东西。
            // 以前是往游戏根 / bin / addons 各写一个 _write_test_*.tmp 再删：12-03 实测这台机器
            // 上「删除」被驱动层还原（File.Delete 假成功、文件仍在），跑一次就留 3 个空文件在游戏
            // 目录里，正好撞「只写三处」的红线。
            string f = Path.Combine(Path.Combine(dir, "left4dead2"), "addonlist.txt");
            if (!File.Exists(f)) return true;     // 还没装过 MOD；真写的时候会新建，报错也在那一步说
            try
            {
                using (FileStream fs = new FileStream(f, FileMode.Open, FileAccess.ReadWrite,
                    FileShare.ReadWrite | FileShare.Delete))
                {
                }
                return true;
            }
            catch (Exception ex)
            {
                Core.Log("WARN", "写不进 " + f + "：" + ex.Message);
                return false;
            }
        }
        private static bool GameRunning()
        {
            try
            {
                // GetProcessesByName 返回的每个 Process 都握着句柄，用完不 Dispose 会慢慢漏；
                // 预检每次勾选都会问一遍，量不小。
                System.Diagnostics.Process[] ps = System.Diagnostics.Process.GetProcessesByName("left4dead2");
                try { return ps.Length > 0; }
                finally { foreach (System.Diagnostics.Process p in ps) { try { p.Dispose(); } catch { } } }
            }
            catch { return false; }
        }

        internal void ShowEnv()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.AppendLine("系统      : " + Environment.OSVersion.VersionString + (Environment.Is64BitOperatingSystem ? "  64 位" : "  32 位"));
            sb.AppendLine(".NET      : " + Environment.Version);
            bool admin = false;
            try
            {
                admin = new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
                    .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch { }
            sb.AppendLine("管理员    : " + (admin ? "是" : "否（写系统目录、装运行库会受限）"));
            string root = gameRoot.Trim();
            sb.AppendLine("游戏可写  : " + (Core.TestGame(root) ? (TestWritable(root) ? "是" : "否（只读/占用/权限不足）") : "（还没选对目录）"));
            try
            {
                DriveInfo di = new DriveInfo(Path.GetPathRoot(root));
                sb.AppendLine("游戏盘剩余: " + (di.AvailableFreeSpace / 1073741824.0).ToString("N1") + " GB");
            }
            catch { }
            sb.AppendLine("U 盘根    : " + Core.UsbRoot);
            sb.AppendLine("日志目录  : " + Core.LogDir);
            sb.AppendLine("MOD 库    : " + Core.ModList.Count + " 个 vpk");
            MessageBox.Show(sb.ToString(), Lang.S("环境自检"));
            Core.Log("INFO", "环境自检：" + Environment.OSVersion.VersionString + " / .NET " + Environment.Version + " / 管理员=" + admin);
        }

        // 方案管理窗口复用主界面的分类清单（同一个 cboCat，显示与主界面完全一致）
        public void ApplyProfileByName(string name)
        {
            Profile p = ProfileStore.Load(name);
            if (p == null) { MessageBox.Show("找不到方案「" + name + "」。" ); return; }
            LoadProfileIntoUi(p, true, false);
        }


        /// <summary>把活排到界面线程，不等待（Invoke 是等，BeginInvoke 是排队）。</summary>
        private void SafePost(Action a)
        {
            try
            {
                if (IsDisposed || Disposing || !IsHandleCreated) return;
                if (InvokeRequired) BeginInvoke(a); else a();
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        // 统一的“安全”调用：窗口已经关掉 / 句柄没了就直接放弃，别再抛 ObjectDisposedException
        private void SafeInvoke(Action a)
        {
            try
            {
                if (IsDisposed || Disposing || !IsHandleCreated) return;
                if (InvokeRequired) Invoke(a); else a();
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private void SafeBeginInvoke(Action a)
        {
            try
            {
                if (IsDisposed || Disposing || !IsHandleCreated) return;
                if (InvokeRequired) BeginInvoke(a); else a();
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        // 后台跑一段活、同时保持界面能重绘；结果通过字段回传
        private T RunBusy<T>(string status, Func<T> work)
        {
            bgDone = false; bgResult = null; bgError = null;
            SetStatus(status);
            bar.Style = ProgressBarStyle.Marquee;
            Cursor = Cursors.WaitCursor;
            System.Threading.Thread th = new System.Threading.Thread(delegate()
            {
                try { bgResult = work(); }
                catch (Exception ex) { bgError = ex; }
                finally { bgDone = true; }
            });
            th.IsBackground = true;
            th.Start();
            // 兜底超时：后台活卡住时这里以前会永远 DoEvents，界面看着活着、其实什么都点不动（像崩了）。
            int woken = Environment.TickCount;
            bool bgTimeout = false;
            while (!bgDone)
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(40);
                if (Environment.TickCount - woken > 180000) { bgTimeout = true; break; }
            }
            Cursor = Cursors.Default;
            bar.Style = ProgressBarStyle.Blocks;
            if (bgTimeout && !bgDone)
            {
                Core.Log("WARN", "后台任务超过 180 秒没结束（" + status + "），放弃等待、恢复界面");
                throw new InvalidOperationException("后台任务超时：超过 180 秒还没结束");
            }
            if (bgError != null)
            {
                Core.Log("FAIL", "后台任务出错: " + bgError.Message);
                // 以前这里只记日志，调用方继续把“空结果”当成成功。
                // 现在把异常交还给调用方，由界面明确显示失败，而不是继续走完成流程。
                throw new InvalidOperationException(bgError.Message, bgError);
            }
            return bgResult == null ? default(T) : (T)bgResult;
        }

        private void Log(string s) { Core.Log("INFO", s); }
        private void Log(string level, string s) { Core.Log(level, s); }

        // ---- 长操作重入守卫 ----
        // 装机、还原、清重、导入这些流程里都会 Application.DoEvents()（为了刷新进度和响应「停止」），
        // 泵消息就意味着用户能在流程中途再点一次菜单、快捷键或桌面卡片。两步同时往同一批文件上写，
        // 轻则日志对不上，重则把刚写的文件按旧的基线判成冲突。
        // 真正的互斥在 Core.OpGuard：桌面服务和方案树也走同一把锁。
        private string longOpName;

        private bool EnterLongOp(string what)
        {
            if (!OpGuard.Enter(what))
            {
                string busy = OpGuard.Current;
                Core.Log("WARN", "「" + what + "」被忽略：正在" + (busy ?? "别的操作") + "，等它结束再操作");
                SetStatus("正在" + (busy ?? "别的操作") + "，请等它结束");
                return false;
            }
            longOpName = what;
            return true;
        }

        private void ExitLongOp()
        {
            if (longOpName == null) return;
            OpGuard.Exit(longOpName);
            longOpName = null;
            QueuePrecheck();          // 长操作结束后按钮该亮回亮、该灭回灭
            if (closeWhenIdle)
            {
                closeWhenIdle = false;
                forceClose = true;
                BeginInvoke((MethodInvoker)delegate { if (!IsDisposed) Close(); });
            }
        }

        private void SetBusy(bool busy)
        {
            // 这个方法会被后台线程调用，必须回到 UI 线程再改控件
            SafeInvoke(delegate
            {
                // 空闲时不要无条件点亮：前置条件没满足就保持灰的（刷新校验条会按最新状态重算）
                // 工坊入口不跟忙闲联动（装机进行中也允许去翻工坊），否则用户会以为程序卡死
                btnInstall.Enabled = true;
                btnLaunch.Enabled = !busy;
                // 空闲时不摆一条空进度条：深色主题下它是一道白条，看着像没画完
                if (bar != null) bar.Visible = busy;
                // 进度条和校验条共用这块地方：一个亮另一个就得让开
                if (lblPre != null) lblPre.Visible = !busy;
            });
        }

        private void RequestStopInstall()
        {
            if (Work.CancelRequested) return;
            Work.CancelRequested = true;
            btnCancel.Enabled = false;
            btnCancel.Text = Lang.S("正在停止…");
            SetStatus("正在停止 · 当前步骤结束后不再继续");
            Core.Log("WARN", "用户请求停止后续安装；已写入的文件会保留，不会自动回滚");
        }

        /// <summary>
        /// 「开关」列点一下后落地：把这些 1/0 写进 left4dead2\addonlist.txt。
        /// 只改这几行的 1/0，vpk 文件一个都不碰；写之前也不留副本。
        /// 不动内存里的库扫描结果，只把 AddonOn 对齐，所以点完立刻生效、不用重扫。
        /// </summary>
        /// <summary>
        /// 八人包 ↔ 一代 / 二代：开关级互斥（本地版没有「安装」，只有 addonlist 的 1/0）。
        /// 打开八人包 → 人物里其他全关（只碰一代 / 二代，枪械 / 特感 / 场景一律不动）。
        /// 反向不是「开一个人就关八人包」，而要一代 4 个 + 二代 4 个位置都被单独 MOD 占满才关；
        /// 没占满时八人包留着，可以「八人包打底 + 单个人覆盖」。只改开关值，不碰文件。
        /// </summary>
        private Dictionary<string, bool> EnforceEightPack(Dictionary<string, bool> st)
        {
            if (treeView == null) return st;
            Dictionary<string, string> nameToSub = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> nameToPos = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, ModGroup> nameToGroup = new Dictionary<string, ModGroup>(StringComparer.OrdinalIgnoreCase);
            List<string> soloPos = new List<string>();
            Dictionary<string, bool> on = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (Slot s in treeView.Slots)
            {
                if (s.Pile) continue;
                bool solo = s.Sub == "一代" || s.Sub == "二代";
                if (solo) soloPos.Add(s.Key);      // 八个单独人物的位置，全占满才关八人包
                foreach (ModGroup g in s.Items)
                    foreach (ModItem p in g.Parts)
                    {
                        if (string.IsNullOrEmpty(p.Name)) continue;
                        nameToSub[p.Name] = s.Sub;
                        nameToGroup[p.Name] = g;
                        if (solo) nameToPos[p.Name] = s.Key;
                        if (p.AddonOn) on[p.Name] = true;
                    }
            }
            st = ApplyEightPackRule(st, nameToSub, nameToPos, soloPos,
                delegate(string n) { bool v; return on.TryGetValue(n, out v) && v; });
            // 互斥顺手压成关的那些，勾选要跟着下架：只写 addonlist 的话，
            // 树里还显示「这套是选中的」，再点它走的是「再点一次 = 清空」，
            // 表现出来就是「怎么点都没反应」（2026-11-19 用户实测报的）。
            foreach (KeyValuePair<string, bool> kv in st)
            {
                if (kv.Value) continue;
                ModGroup g;
                if (nameToGroup.TryGetValue(kv.Key, out g)) UncheckGroup(g);
            }
            return st;
        }

        /// <summary>
        /// 八人包 ↔ 一代 / 二代：纯规则，不碰界面（自检直接喂假数据）。
        /// nameToSub：文件名 → 小分类（一代 / 二代 / 八人包 …）。
        /// nameToPos：文件名 → 位置 Key，只收一代 / 二代。
        /// soloPos：一代 4 + 二代 4 这 8 个位置的 Key —— 全被单独 MOD 占满才关八人包。
        /// </summary>
        internal static Dictionary<string, bool> ApplyEightPackRule(Dictionary<string, bool> st,
            Dictionary<string, string> nameToSub, Dictionary<string, string> nameToPos,
            IList<string> soloPos, Func<string, bool> isOn)
        {
            if (st == null || nameToSub == null) return st;

            // 一、这批里正在打开八人包 → 人物里其他全关。
            //     只认「这次点开了」：点关闭八人包不会反过来去开别人。
            bool eightTurningOn = false;
            foreach (KeyValuePair<string, bool> kv in st)
            {
                if (!kv.Value) continue;
                string sub;
                if (nameToSub.TryGetValue(kv.Key, out sub) && sub == "八人包") { eightTurningOn = true; break; }
            }
            if (eightTurningOn)
            {
                int flipped = 0;
                foreach (KeyValuePair<string, string> kv in nameToSub)
                {
                    if (kv.Value != "一代" && kv.Value != "二代") continue;
                    bool cur;
                    if (st.TryGetValue(kv.Key, out cur))
                    {
                        if (!cur) continue;      // 已经是关的，不用再翻
                        st[kv.Key] = false; flipped++; continue;
                    }
                    // 这次没点名、但现在是开着的：也要压成关（互斥的另一半常不在这批里）
                    if (isOn != null && isOn(kv.Key)) { st[kv.Key] = false; flipped++; }
                }
                if (flipped > 0) Core.Log("INFO", "八人包开着 → 关掉人物里其他 " + flipped + " 个开关（互斥）");
                return st;
            }

            // 二、反向：一代 4 + 二代 4 全被单独人物占满，才关八人包。
            //     只开一两个人时八人包留着 —— 那是「打底 + 单人覆盖」，不是冲突。
            if (nameToPos == null || soloPos == null || soloPos.Count == 0) return st;
            Dictionary<string, bool> covered = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> kv in nameToPos)
            {
                bool v, cur = false;
                if (st.TryGetValue(kv.Key, out v)) cur = v;
                else if (isOn != null && isOn(kv.Key)) cur = true;
                if (cur) covered[kv.Value] = true;
            }
            foreach (string pos in soloPos) if (!covered.ContainsKey(pos)) return st;      // 还有位置空着

            int off = 0;
            foreach (KeyValuePair<string, string> kv in nameToSub)
            {
                if (kv.Value != "八人包") continue;
                bool cur;
                if (st.TryGetValue(kv.Key, out cur))
                {
                    if (!cur) continue;
                    st[kv.Key] = false; off++; continue;
                }
                if (isOn != null && isOn(kv.Key)) { st[kv.Key] = false; off++; }
            }
            if (off > 0) Core.Log("INFO", "一代+二代 8 个位置全占满 → 关掉八人包 " + off + " 个开关（互斥）");
            return st;
        }

        internal bool ApplySwitches(Dictionary<string, bool> st)
        {
            if (st == null || st.Count == 0) return false;
            string root = gameRoot.Trim();
            if (!Core.TestGame(root)) { MessageBox.Show("这个目录里没有 left4dead2.exe，先选对游戏根目录。", "路径不对"); return false; }
            if (!TestWritable(root))
            {
                MessageBox.Show("这个游戏目录写不进去（可能只读、被占用或权限不足）。\r\n可以试试以管理员身份运行。", "目录不可写");
                return false;
            }
            // 游戏开着不拦：大厅里改开关本来就是正常操作。
            // 只是游戏自己也会读写这个文件，所以写完要回读确认、并把话说明白。
            bool gameOn = AddonList.GameIsRunning();
            int on = 0;
            foreach (KeyValuePair<string, bool> kv in st) if (kv.Value) on++;

            // 先数一下 addonlist 里原来有多少条、这次命中的有几条 —— 好让日志和状态栏说清楚
            // 「只动了这几条，别的没碰」。Write 本身也只改传进去的名字，不会重排、不会顺手改别的。
            int total = 0, hit = 0;
            try
            {
                Dictionary<string, bool> before = AddonList.Read(root);
                total = before.Count;
                foreach (string k in st.Keys) if (before.ContainsKey(k)) hit++;
            }
            catch { }
            int untouched = Math.Max(0, total - hit);

            try
            {
                st = EnforceEightPack(st);
                Core.Log("INFO", "写开关：" + st.Count + " 条 → " + AddonList.FileOf(root));
                if (!AddonList.Write(root, st))
                {
                    Core.Log("WARN", "开关没写进去（写入失败）");
                    MessageBox.Show("写不进 addonlist.txt（可能被占用或权限不足）。可以试试以管理员身份运行。", "没写进去",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                // 写完立刻回读一次：文件到底有没有落成我们想要的值，别只信「写成功」。
                // 以前出过「工具说改好了、重进又是旧状态」，没有回读就只能靠猜。
                int bad = 0;
                try
                {
                    Dictionary<string, bool> after = AddonList.Read(root);
                    foreach (KeyValuePair<string, bool> kv in st)
                    {
                        bool v;
                        if (!after.TryGetValue(kv.Key, out v) || v != kv.Value) bad++;
                    }
                }
                catch (Exception exr) { Core.Log("WARN", "回读 addonlist 失败: " + exr.Message); }
                Core.Log(bad == 0 ? "OK" : "WARN",
                    "应用开关 " + st.Count + " 处（开 " + on + "、关 " + (st.Count - on) + "）"
                    + "；改值 " + hit + "、新增 " + (st.Count - hit) + "；原有 " + total + " 条"
                    + "；回读不符 " + bad + " 条" + (gameOn ? "；写入时游戏正在运行" : "")
                    + "；文件=" + AddonList.FileOf(root));
                if (bad > 0 && gameOn)
                {
                    // 写得进去，但游戏可能用自己的内存状态盖回来 —— 把这种可能直接说出来
                    MessageBox.Show("写进去了，但回读有 " + bad + " 条对不上。\r\n\r\n"
                        + "写入时游戏正在运行，它可能用自己的开关状态把文件盖了回去。\r\n"
                        + "大厅里改通常没问题；如果对不上，退出游戏后再改一次。",
                        "回读不一致", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                AddonList.ShowPluginNote();

                // 只改了开关，文件没动：直接对齐内存里的值，省一次全库重扫
                foreach (ModGroup g in Catalog.Groups)
                    foreach (ModItem p in g.Parts)
                    {
                        bool v;
                        if (st.TryGetValue(p.Name, out v)) p.AddonOn = v;
                    }
                RefreshMods();
                RefreshConflicts(true);
                SetStatus((gameOn
                        ? "已应用 " + st.Count + " 处（游戏开着：下次加载生效；若随后在游戏内菜单动过开关，以游戏为准）"
                        : "已应用 " + st.Count + " 处开关改动")
                    + " · 其它 " + untouched + " 条没动");
                return true;
            }
            catch (Exception ex)
            {
                Core.Log("FAIL", "应用开关改动失败: " + ex.Message);
                MessageBox.Show("写不进 addonlist.txt：" + ex.Message + "\r\n\r\n可以试试以管理员身份运行。", "出错了",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        /// <summary>
        /// 同一位置互斥（整机装机用）：这次装进去的 MOD 所在的「位置」里，
        /// 以前已经进游戏、这次没勾的，只把开关写成 0 —— 文件一律不动，想换回来把开关翻回去就行。
        /// 只算「本体」（Items）：叠加的扩展（开火音效 / 只改第一人称 / HUD 图标）不是替换关系，
        /// 玩家常常想留着，这里不碰；「一堆」（地图 / 喷漆 / 我的分支）本来就能同时开，也不算。
        /// </summary>
        private List<ModItem> SameSlotLeftovers(List<ModItem> sel)
        {
            List<ModItem> off = new List<ModItem>();
            if (treeView == null || sel == null || sel.Count == 0) return off;

            HashSet<string> selKey = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> selName = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ModItem it in sel)
            {
                if (it == null) continue;
                selKey.Add(it.Key);
                if (!string.IsNullOrEmpty(it.Name)) selName.Add(it.Name);
            }

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Slot s in treeView.Slots)
            {
                if (s.Pile) continue;
                bool touched = false;
                foreach (ModGroup g in s.Items)
                {
                    foreach (ModItem part in g.Parts)
                        if (selKey.Contains(part.Key)) { touched = true; break; }
                    if (touched) break;
                }
                if (!touched) continue;

                foreach (ModGroup g in s.Items)
                    foreach (ModItem part in g.Parts)
                    {
                        // 同一个套装里「这次没勾的部件」也要关：勾选只挑了部分部件时，
                        // 剩下的那些以前没人管，游戏里继续开着（用户实测踩到）。
                        if (selKey.Contains(part.Key) || selName.Contains(part.Name)) continue;
                        if (!part.Installed && !part.FromGame) continue;   // 还没进游戏的，谈不上关
                        if (seen.Add(part.Name)) off.Add(part);
                    }
            }
            return off;
        }

        /// <summary>
        /// 一次装机的全部输入：在 UI 线程收齐（所有弹框确认都在那之前问完），后台线程只读它。
        /// 原来 400 行方法里，勾选状态、弹框答案、进度计数全是闭包局部变量，
        /// 谁在哪个线程改的都看不出来；现在换成这个对象，读写边界一眼可见。
        /// </summary>
        private sealed class InstallJob
        {
            public string Root;
            public List<ModItem> Sel = new List<ModItem>();
            /// <summary>同一位置里以前装过、这次没勾的（只翻开关写成 0，文件不动）。</summary>
            public List<ModItem> Off = new List<ModItem>();
                public string Tweak = "";
                /// <summary>没做成的步骤名（给用户看的一句话）。</summary>
            public List<string> Failed = new List<string>();
            /// <summary>这次新写进 addons 的文件名，最后写还原清单用。</summary>
            public List<string> Added = new List<string>();
            /// <summary>这次实际装成功的平台组件（L4N / Dxvk / Skeeto / Asset / Mqcam），还原时只删这些。</summary>
            public List<string> Platform = new List<string>();
            /// <summary>覆盖安装前快照下来的旧版本（"文件名|装机快照\事务\文件名"），取消/还原时按它回填。</summary>
            public List<string> Backups = new List<string>();
            /// <summary>这次写进 bin\neko\plugins 的独占插件文件（相对游戏根的路径），还原清单用。</summary>
            public List<string> Plugins = new List<string>();
            /// <summary>addonlist 的开关是否已经写入（取消时别把已写好的开关又改掉）。</summary>
            public bool SwitchesWritten;
            public int StepDone, StepTotal;
            public volatile bool Canceled;
        }

        private void BeginStep(InstallJob j, string what)
        {
            j.StepDone++;
            SetStatus("第 " + j.StepDone + "/" + j.StepTotal + " 步 · " + what);
        }

        /// <summary>收勾选、做装机前的所有确认。返回 null = 用户取消或校验没过（提示已经给过）。</summary>
        private InstallJob CollectInstallJob(string root)
        {
            // 「目录不对 / 游戏在跑 / 什么都没勾」这三件事在底栏校验条上常驻显示，按钮也跟着灰掉；
            // 能走到这里基本只剩竞态（比如刚把游戏启动起来）。竞态就刷新那条提示，不再弹长文案。
            if (!TestWritable(root))
            {
                writeProbeFor = root; writeProbeOk = false;
                QueuePrecheck();
                MessageBox.Show("游戏目录写不进去（可能只读、被占用或权限不足）。\r\n试试以管理员身份运行，或换一个可写的目录。", "目录不可写");
                return null;
            }
            if (GameRunning())
            {
                QueuePrecheck();
                SetStatus("游戏正在运行，装不进去 · 先完全退出游戏");
                return null;
            }

            InstallJob j = new InstallJob();
            j.Root = root;
            j.Sel = Selected();

            if (j.Sel.Count == 0)
            {
                QueuePrecheck();
                SetStatus("还没选任何 MOD 或组件 · 左上「装什么」勾一项，或树上选个位置");
                return null;
            }

            if (j.Sel.Count >= 2)
            {
                SetBusy(true);
                try
                {
                    List<string> deep = RunBusy<List<string>>("正在检查 " + j.Sel.Count + " 个 MOD 有没有文件重叠…", delegate { return ConflictCheck.DeepAll(j.Sel); });
                    if (deep != null && deep.Count > 0)
                    {
                        string msg = string.Join("\r\n", deep.ToArray()) + "\r\n\r\n仍然继续装吗？";
                        if (MessageBox.Show(msg, "这些 MOD 有文件重叠", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return null;
                        foreach (string l in deep) Core.Log("WARN", l);
                    }
                }
                catch (Exception ex)
                {
                    Core.Log("FAIL", "冲突检查失败: " + ex.Message);
                    MessageBox.Show("安装前的冲突检查失败，这次没有开始安装。\r\n\r\n"
                        + ex.Message + "\r\n\r\n详细信息见日志。", "冲突检查失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return null;
                }
                finally { SetBusy(false); }
            }

            // 带插件组件的包（CFX 那类）：先确认加载器在。
            // 不在的话插件根本不会被加载，进游戏是空手 —— 不崩、不报错，最难查，所以要在装之前说清楚。
            List<PluginPack> pluginPacks = new List<PluginPack>();
            foreach (ModItem it in j.Sel)
            {
                ModGroup g;
                if (it.GroupKey == null || !Catalog.GroupByKey.TryGetValue(it.GroupKey, out g)) continue;
                if (g != null && g.Plugin != null && !pluginPacks.Contains(g.Plugin)) pluginPacks.Add(g.Plugin);
            }
            if (pluginPacks.Count > 0)
            {
                bool hasLoader = false;
                try { hasLoader = File.Exists(Path.Combine(root, "bin\\left4neko.dll")); } catch { }
                if (!hasLoader)
                {
                    string tip = "这套里有 " + pluginPacks.Count + " 个 MOD 带插件组件，要写进 bin\\neko\\plugins。\r\n\r\n"
                        + "但游戏目录下没有 bin\\left4neko.dll（L4N 加载器）—— 插件不会被加载，\r\n"
                        + "进游戏只会看到空手，不崩也不报错。\r\n\r\n"
                        + "· 是：先停下，把 left4neko.dll 放进游戏的 bin\\ 目录，再来装\r\n"
                        + "· 否：照装（模型能用，插件等你自己补上 L4N 之后才生效）";
                    if (MessageBox.Show(tip, "这套 MOD 要 L4N", MessageBoxButtons.YesNo,
                            MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1) == DialogResult.Yes)
                    {
                        SetStatus("已暂停 · 先把 L4N 放进 bin 再装");
                        return null;
                    }
                    Core.Log("WARN", "用户选择在缺 L4N 的情况下继续装插件组件");
                }
            }

            // 装之前先看目标盘放不放得下
            long need = 0;
            foreach (ModItem it in j.Sel) need += it.Size;
            foreach (PluginPack pk in pluginPacks) need += pk.Size;
            try
            {
                DriveInfo di = new DriveInfo(Path.GetPathRoot(root));
                if (di.AvailableFreeSpace < need + 300L * 1024 * 1024)
                {
                    if (MessageBox.Show("目标盘只剩 " + Core.Human(di.AvailableFreeSpace) + "，这次要铺 " + Core.Human(need) + "。\r\n空间可能不够，仍然继续吗？", "空间可能不足", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return null;
                }
            }
            catch { }

            Work.Overwrite = false;       // 所有 Install* 都读这个开关；本地版永远不重写已装的文件
            Core.Cfg.GameRoot = root;
            Core.Cfg.Recent.RemoveAll(delegate(string s) { return string.Equals(s, root, StringComparison.OrdinalIgnoreCase); });
            Core.Cfg.Recent.Insert(0, root);
            while (Core.Cfg.Recent.Count > 6) Core.Cfg.Recent.RemoveAt(Core.Cfg.Recent.Count - 1);
            Core.Cfg.Mods = new List<string>();
            foreach (ModItem it in j.Sel) Core.Cfg.Mods.Add(it.Key);
            Core.SaveConfig();
            return j;
        }

        private void DoInstall()
        {
            // 本地版这个按钮 = 把游戏换成「当前选中的方案」。没选方案时不能继续：
            // 否则它实际替换的是零散勾选，和按钮名对不上（用户实测就是被这个坑到的）。
            string prof = schemeName;
            if (string.IsNullOrEmpty(prof))
            {
                // 没有方案时不再一味拦死：按当前勾选这套替换，先把话说明白。
                int n = checkedKeys.Count;
                if (n == 0)
                {
                    MessageBox.Show("还没选任何 MOD。\r\n\r\n· 整套换：在树上勾好各位置，或先「存为方案」再用「替换此方案」\r\n· 只换一处：右边点一下候选，立刻生效",
                        "没有可替换的", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                if (MessageBox.Show("还没有选方案。\r\n\r\n按当前勾选的 " + n + " 个 MOD 替换游戏里的开关吗？（同位置没勾的会被关掉）",
                        "按当前勾选替换", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            }
            else
            {
                // 勾选可能是零散的：先对齐成这个方案，按钮说的和做的才一致
                try { ApplyProfileByName(prof); } catch { }
            }

            bool gameOn = false;
            try { gameOn = System.Diagnostics.Process.GetProcessesByName("left4dead2").Length > 0; } catch { }
            if (gameOn && MessageBox.Show(
                    "游戏正在运行。\r\n\r\n开关会写进 addonlist.txt，但游戏是启动时读的：现在改，要重进游戏才生效；而且游戏退出时可能把这个文件覆盖回去。\r\n\r\n建议先退出游戏再替换。仍然继续吗？",
                    "游戏正在运行", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

            // 装机期间会 DoEvents 泵消息：菜单、快捷键、桌面卡片都可能再点进来一次。
            // 第二次进来什么都不做 —— 否则两条线程同时往 addons 里写。
            if (!EnterLongOp("替换方案")) return;
            bool handed = false;
            try
            {
                string root = gameRoot.Trim();
                if (!Core.TestGame(root)) { MessageBox.Show("这个目录里没有 left4dead2.exe，先选对游戏根目录。", "路径不对"); return; }
                InstallJob j = CollectInstallJob(root);
                if (j == null) return;
                // 同一位置的旧 MOD 要在 UI 线程上算：位置表是界面那份，后台线程不碰它
                j.Off = SameSlotLeftovers(j.Sel);
                StartInstall(j);           // 交给后台线程，由 RunInstall 的 finally 放守卫
                handed = true;
            }
            finally { if (!handed) ExitLongOp(); }
        }

        private void StartInstall(InstallJob j)
        {
            j.StepTotal = j.Sel.Count > 0 ? 1 : 0;
            j.StepDone = 0;
            Work.CancelRequested = false;
            btnCancel.Enabled = true;
            btnCancel.Text = Lang.S("停止剩余");
            btnCancel.Visible = true;
            SetBusy(true);
            bar.Style = ProgressBarStyle.Marquee;
            lblStatus.Text = Lang.S("正在准备…");
            Thread th = new Thread(delegate() { RunInstall(j); });
            th.IsBackground = true;
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
        }

        /// <summary>后台线程主体：按顺序把勾选的组件写进游戏目录。</summary>
        private void RunInstall(InstallJob j)
        {
            try
            {
                Core.Log("STEP", "开始写入");
                Core.Log("INFO", "模式：跳过已装（只写缺的和不一样的）");

                if (!j.Canceled && j.Sel.Count > 0)                    InstallModsStep(j);

                if (j.Canceled || Work.CancelRequested) { ReportInstallCanceled(j); return; }
                FinishInstall(j);
            }
            catch (Exception ex)
            {
                Core.Log("FAIL", "中断: " + ex.Message);
                SetStatus("失败 · 查看日志");
            }
            finally
            {
                Work.CancelRequested = false;
                SetBusy(false);
                SetBar(0);
                SafeBeginInvoke(delegate()
                {
                    btnCancel.Visible = false;
                    btnCancel.Enabled = true;
                    btnCancel.Text = Lang.S("停止剩余");
                    ExitLongOp();
                });
                // 不再无条件改回“就绪”：失败、部分完成、完成都应留在状态栏上，
                // 这是用户离开安装按钮后唯一能确认结果的常驻反馈。
            }
        }

        /// <summary>铺 MOD：复制（失败可重试）→ 写 addonlist 开关。</summary>
        private void InstallModsStep(InstallJob j)
        {
            if (j.Sel.Count > 0)
            {
                Core.Log("STEP", "铺 MOD（" + j.Sel.Count + " 个）");
                BeginStep(j, "正在铺 MOD…");
                int finalFailed = 0;
                List<ModItem> todo = new List<ModItem>(j.Sel);
                for (int attempt = 0; attempt <= 2; attempt++)
                {
                    int copied, skipped;
                    List<string> addedThis, failed, backedThis;
                    Work.CopyMods(j.Root, todo, delegate(long done, long total)
                    {
                        int pct = total > 0 ? (int)(done * 1000 / total) : 0;
                        SetBar(pct);
                    }, out copied, out skipped, out addedThis, out failed, out backedThis);
                    if (addedThis.Count > 0) j.Added.AddRange(addedThis);
                    if (backedThis.Count > 0) j.Backups.AddRange(backedThis);
                    finalFailed = failed.Count;
                    if (Work.CancelRequested) { j.Canceled = true; break; }
                    if (failed.Count == 0 || attempt == 2) break;
                    List<ModItem> retryList = new List<ModItem>();
                    foreach (ModItem it in todo) if (failed.Contains(it.Name)) retryList.Add(it);
                    if (retryList.Count == 0) break;
                    string q = "有 " + retryList.Count + " 个 MOD 复制失败，重试一次？（最多重试 2 次）";
                    bool yes = false;
                    Invoke(new Action(delegate { yes = MessageBox.Show(q, "复制失败", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes; }));
                    if (!yes) break;
                    Core.Log("WARN", "重试 " + retryList.Count + " 个失败的 MOD");
                    todo = retryList;
                }
                if (finalFailed > 0) j.Failed.Add("MOD 复制（" + finalFailed + " 个）");
            }

            // 插件组件（bin\neko\plugins）：vpk 铺完之后跟着装。
            // 顺序有讲究 —— 放在 vpk 后面，中途停下时最坏情况是「插件没装、模型装了」，
            // 而不是「插件装了、模型没装」；后者进游戏是两把枪叠在一起，更难收拾。
            if (!j.Canceled && j.Sel.Count > 0)
            {
                List<PluginPack> packs = new List<PluginPack>();
                foreach (ModItem it in j.Sel)
                {
                    ModGroup g;
                    if (it.GroupKey == null || !Catalog.GroupByKey.TryGetValue(it.GroupKey, out g)) continue;
                    if (g != null && g.Plugin != null) packs.Add(g.Plugin);
                }
                if (packs.Count > 0)
                {
                    Core.Log("STEP", "铺插件组件（" + packs.Count + " 套）");
                    SetStatus("正在装插件组件…");
                    Work.PluginResult pr = new Work.PluginResult();
                    Work.CopyPlugins(j.Root, packs, delegate(long done, long total)
                    {
                        if (total > 0) SetBar((int)(done * 1000 / total));
                    }, pr);
                    if (pr.Written.Count > 0) j.Plugins.AddRange(pr.Written);
                    // 快照和 addons 的混在一个列表里：还原时按「带不带目录分隔符」分派，不用两套记录
                    if (pr.Backups.Count > 0) j.Backups.AddRange(pr.Backups);
                    if (pr.Failed.Count > 0) j.Failed.Add("插件组件（" + pr.Failed.Count + " 个文件没写进去）");
                    if (pr.SharedWritten.Count > 0)
                        Core.Log("INFO", "共用框架写了 " + pr.SharedWritten.Count + " 个文件（还原时保留）");
                    if (Work.CancelRequested) { j.Canceled = true; return; }
                }
            }

            // 停止时不改 addonlist：已经复制完的文件先留在 addons 里，但不把它们突然启用。
            if (j.Canceled) return;
            // 同一位置互斥：j.Off（在 UI 线程算好的）里是这次没勾、但以前装进游戏的同位置旧 MOD，
            // 只把开关写成 0。「换整套」勾着时 SwitchAddons 已经把库里认识的都关了；
            // 这里补的是库外那些（只在游戏目录里、或创意工坊下的），它们不在 known 里，
            // 以前会被漏掉，结果同一把枪两套模型同时开着。
            // 套用方案 = 换整套（这个开关已经删掉，改成永远这么做）：只翻 addonlist 的开关，
            // 选中的打开、库里认识的其它全关掉，文件一个都不动。不然换方案会变成几套混着开。
            Core.Log("STEP", "换方案：把不在这套里的 MOD 关掉");
            SetStatus("正在切换 MOD 开关…");
            int onN, offN, keepN;
            Work.SwitchAddons(j.Root, j.Sel, null, out onN, out offN, out keepN);
            if (j.Off.Count > 0)
            {
                Dictionary<string, bool> offOnly = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                foreach (ModItem it in j.Off) offOnly[it.Name] = false;
                AddonList.Write(j.Root, offOnly);
                Core.Log("OK", "同位置的旧 MOD 关掉 " + j.Off.Count + " 个（库外的）");
            }
            j.SwitchesWritten = true;
            return;
        }

        private void ReportInstallCanceled(InstallJob j)
        {
            int copied = j == null ? 0 : j.Added.Count;
            int plug = j == null ? 0 : j.Plugins.Count;
            SetStatus(copied > 0 || plug > 0 ? "已停止 · 已复制文件待处理" : "已停止 · 后续步骤未继续");
            Core.Log("WARN", "安装已停止：没有继续后续步骤；已写入的 " + copied + " 个 MOD 文件、"
                + plug + " 个插件文件保留。");
            SafeBeginInvoke(delegate()
            {
                if (j != null && (j.Added.Count > 0 || j.Platform.Count > 0 || j.Backups.Count > 0 || j.Plugins.Count > 0))
                {
                    // 先把本次写的记进还原清单：不管用户选删还是留，都不至于变成“谁都找不到”的孤儿文件。
                    Work.WriteManifest(j.Root, j.Added, j.Platform, j.Backups, j.Plugins);
                }
                if (j != null && (j.Added.Count > 0 || j.Plugins.Count > 0))
                {
                    bool remove = MessageBox.Show(
                        "安装已停止。\r\n\r\n"
                        + "· 已经复制完的 " + j.Added.Count + " 个 MOD 文件还在游戏目录里\r\n"
                        + (j.Plugins.Count > 0
                            ? "· " + j.Plugins.Count + " 个插件文件已经写进 bin\\neko\\plugins\r\n" : "")
                        + "· 后续组件没有继续安装\r\n\r\n"
                        + "要现在删掉这些文件吗？\r\n"
                        + "选「是」会删掉本次复制的文件，并把被覆盖的旧版本放回去（共用框架会保留）；\r\n"
                        + "选「否」会保留文件、记入还原清单，并把 MOD 的开关先设为关闭。",
                        "安装已停止",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2) == DialogResult.Yes;
                    if (remove)
                    {
                        List<string> cleared = Work.RemoveAddedFiles(j.Root, j.Added);
                        // 插件走自己的删除（还要收掉空目录），共用框架不在记录里，自然不会动
                        int plugGone = plug > 0 ? Work.RemovePluginFiles(j.Root, j.Plugins) : 0;
                        // 覆盖安装的：把原来那一版放回 addons / plugins，才算真的回到装机前
                        List<string> addonBak = new List<string>();
                        List<string> plugBak = new List<string>();
                        SplitBackups(j.Backups, addonBak, plugBak);
                        List<string> rep = new List<string>();
                        int back = Work.RestoreBackups(j.Root, addonBak, rep);
                        int plugBack = Work.RestorePluginBackups(j.Root, plugBak);
                        Work.ForgetManifest(j.Root, cleared);
                        SetStatus("已停止 · 已删除本次复制 " + cleared.Count + " 个文件"
                            + (plugGone > 0 ? "、" + plugGone + " 个插件" : "")
                            + (back + plugBack > 0 ? "，已放回 " + (back + plugBack) + " 个旧版本" : ""));
                        Core.Log("OK", "取消安装：删除本次复制 " + cleared.Count + " 个、插件 " + plugGone
                            + " 个，回填旧版本 " + (back + plugBack) + " 个");
                    }
                    else
                    {
                        if (!j.SwitchesWritten && j.Added.Count > 0)
                        {
                            Dictionary<string, bool> off = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                            foreach (string n in j.Added) off[n] = false;
                            try { AddonList.Write(j.Root, off); }
                            catch (Exception ex) { Core.Log("WARN", "取消安装后关闭开关失败: " + ex.Message); }
                        }
                        SetStatus("已停止 · 文件已保留（清单见日志）");
                        Core.Log("WARN", "取消安装：本次复制的 " + j.Added.Count + " 个文件、"
                            + j.Plugins.Count + " 个插件已记入还原清单"
                            + (j.SwitchesWritten ? "（开关已写入，未改动）" : "，开关先设为关闭"));
                    }
                }
                else
                {
                    MessageBox.Show(
                        "安装已停止。\r\n\r\n"
                        + "· 还没有复制完的 MOD 文件\r\n"
                        + "· 后续组件没有继续安装\r\n"
                        + "\r\n需要继续时，可以再点一次「开始装」。",
                        "安装已停止", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                try { Core.ScanMods(); } catch { }
                RefreshMods();
                RefreshConflicts(true);
            });
        }

        /// <summary>快照清单按「带不带目录分隔符」分两拨：addons 的按文件名回填，bin 下的按相对路径回填。</summary>
        private static void SplitBackups(List<string> backups, List<string> addonBak, List<string> plugBak)
        {
            if (backups == null) return;
            foreach (string line in backups)
            {
                int bar = (line ?? "").IndexOf('|');
                string nm = bar > 0 ? line.Substring(0, bar).Trim() : (line ?? "").Trim();
                if (nm.IndexOfAny(new char[] { '\\', '/' }) >= 0) plugBak.Add(line); else addonBak.Add(line);
            }
        }

        /// <summary>核对、写还原清单、把结果告诉用户。</summary>
        private void FinishInstall(InstallJob j)
        {
            Core.Log("STEP", "逐项核对");
            Work.Verify(j.Root, j.Platform);
            Work.WriteManifest(j.Root, j.Added, j.Platform, j.Backups, j.Plugins);
            if (j.Failed.Count == 0)
            {
                SetStatus("完成");
                Core.Log("OK", "全部完成。进游戏即可，开关在「已装 MOD 开关」里调。");
            }
            else
            {
                SetStatus("部分完成 · " + j.Failed.Count + " 项需要处理");
                Core.Log("FAIL", "安装结束，但有 " + j.Failed.Count + " 项失败：" + string.Join("、", j.Failed.ToArray()));
            }
            SafeBeginInvoke(delegate
            {
                // 装完必须重扫：状态列（已装·开 / 已装·关）是现读 addons 和 addonlist 得出的，
                // 不重扫的话回到列表看到的还是装机前的旧状态
                try { Core.ScanMods(); }
                catch (Exception exs) { Core.Log("WARN", "装完重扫失败: " + exs.Message); }
                RefreshMods();
                RefreshConflicts(true);
                if (j.Failed.Count > 0)
                {
                    // 有失败就不引导启动：先让用户看到“哪些没成”，而不是一句笼统的“装好了”。
                    MessageBox.Show(
                        "安装结束，但不是全部成功。\r\n\r\n没完成的 " + j.Failed.Count + " 项：\r\n  · "
                        + string.Join("\r\n  · ", j.Failed.ToArray())
                        + "\r\n\r\n已经写入的文件会保留；请查看下面的日志，处理后可以再装一次。\r\n"
                        + "这次不会自动启动游戏。",
                        "部分完成 · 需要处理", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                OfferLaunchGame(j);
            });
        }

        /// <summary>装完之后问一句要不要立刻起游戏，起了就顺带盯 2 分钟崩溃记录。</summary>
        private void OfferLaunchGame(InstallJob j)
        {
            // 本地模式下选中的条目全在游戏目录里，CopyMods 直接跳过：一个字节都不复制，
            // 真正落地的只有 addonlist.txt 的开关。这句必须说准，否则「装好了」会让人
            // 以为文件被重新写了一遍 —— 勾过「覆盖重装」的人更会以为坏包已经修好。
            bool switchOnly = Core.IsLocal && j.Added.Count == 0 && j.Platform.Count == 0;
            string head = switchOnly
                ? "已替换为当前设定：这套里有 " + j.Sel.Count + " 个 MOD 会进游戏启用。\r\n\r\n"
                  + "这次没有复制、移动或删除任何文件 —— 本地模式下它们本来就在 addons 里，这里只改 addonlist。\r\n\r\n"
                : "装好了。现在启动一次游戏吗？\r\n\r\n";
            if (j.Off.Count > 0)
                head += "同一位置的旧 MOD 已经关掉 " + j.Off.Count + " 个（文件留在 addons 里，想换回去把开关翻回来就行）。\r\n\r\n";
            bool go = MessageBox.Show(
                head
                + "启动会顺带盯 2 分钟崩溃记录，全程不改任何文件；崩了会弹提示，说明这次至少有一个坏包。",
                switchOnly ? "完成 · 启动游戏（只写了开关）" : "完成 · 启动游戏",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
            if (!go) return;
            Core.Log("STEP", "启动游戏（同时盯崩溃记录，不再二次启动）");
            SetBusy(true);
            SetStatus("正在启动游戏…");
            Thread thTest = new Thread(delegate()
            {
                SelfTest.Result sr = null;
                bool released = false;
                Action<string> onStep = delegate(string s)
                {
                    SetStatus(s);
                    // 游戏一旦起来就放开按钮，别让它一直锁着
                    if (!released) { released = true; SetBusy(false); }
                };
                try
                {
                    sr = SelfTest.Run(j.Root, 120, j.Sel.Count, onStep, true,
                        delegate(SelfTest.Result cr)
                        {
                            Core.Log("FAIL", "玩着玩着崩了: " + cr.Message.Replace("\r\n", " "));
                            SafeBeginInvoke(delegate
                            {
                                MessageBox.Show(cr.Message, "游戏崩了", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            });
                        });
                }
                catch (Exception ex3) { Core.Log("FAIL", "启动出错: " + ex3.Message); }
                SetBusy(false);
                SetBar(0);
                SetStatus("就绪");
                if (sr == null) return;

                // 自检前置条件不满足（Steam 没开 / 没 reports 目录 / 起不来）：
                // 别把「启动游戏」一起吞掉，退化成就直接开
                if (sr.Kind == "nosteam" || sr.Kind == "noreport" || sr.Kind == "launchfail")
                {
                    Core.Log("WARN", "这次盯不了崩溃记录（" + sr.Kind + "），改为直接启动游戏");
                    StartGameDirect(j.Root);
                    return;
                }
                if (sr.Kind == "busy")
                {
                    Core.Log("INFO", "游戏已经开着，不用再启动");
                    SetStatus("游戏已经开着");
                    return;
                }

                if (appliedProfile.Length > 0 && (sr.Kind == "crash" || sr.Kind == "clean"))
                    ProfileStore.SetSelfTest(appliedProfile, sr.Kind == "crash" ? "FAIL" : "PASS", sr.Seconds);
                Core.Log(sr.Kind == "crash" ? "FAIL" : "OK", "启动: " + sr.Message.Replace("\r\n", " "));

                // 自己关掉游戏就别再弹框打扰
                if (sr.Kind == "exited" || sr.Kind == "clean")
                {
                    if (sr.Kind == "clean") SetStatus("游戏已启动 · 后台盯着崩溃记录");
                    return;
                }
                SafeBeginInvoke(delegate
                {
                    MessageBox.Show(sr.Message, "启动结果 - " + sr.Kind,
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                });
            });
            thTest.IsBackground = true;
            thTest.Start();
        }
        /// <summary>直接开游戏：先走 Steam，起不来就直接跑 exe。盯不了崩溃记录时兜底用。</summary>
        private void StartGameDirect(string root)
        {
            try
            {
                System.Diagnostics.Process.Start("steam://rungameid/550");
                Core.Log("OK", "已通过 Steam 启动游戏（这次没盯崩溃记录）");
                SetStatus("游戏已启动（这次没盯崩溃记录）");
                return;
            }
            catch (Exception ex) { Core.Log("WARN", "steam:// 启动失败: " + ex.Message); }
            try
            {
                string exe = Path.Combine(root, "left4dead2.exe");
                if (!File.Exists(exe))
                {
                    SafeBeginInvoke(delegate
                    {
                        MessageBox.Show("找不到 left4dead2.exe，请在 Steam 里手动开游戏。", "启动失败",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    });
                    return;
                }
                System.Diagnostics.Process.Start(exe, "-novid");
                Core.Log("OK", "已直接启动 left4dead2.exe（这次没盯崩溃记录）");
                SetStatus("游戏已启动（这次没盯崩溃记录）");
            }
            catch (Exception ex2)
            {
                Core.Log("WARN", "直接启动失败: " + ex2.Message);
                SafeBeginInvoke(delegate
                {
                    MessageBox.Show("游戏没启动：\r\n" + ex2.Message + "\r\n\r\n请在 Steam 里手动开。", "启动失败",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                });
            }
        }

        private void SetStatus(string s)
        {
            SafeInvoke(delegate
            {
                statusBase = s;
                lblStatus.Text = s + wsSuffix;
                // 结果状态不只靠文字：失败/停止用强调色，部分完成用警告色，过程信息保持次级色。
                if (s.IndexOf("失败", StringComparison.Ordinal) >= 0
                    || s.IndexOf("停止", StringComparison.Ordinal) >= 0
                    || s.IndexOf("目录不对", StringComparison.Ordinal) >= 0)
                    lblStatus.ForeColor = Theme.Accent;
                else if (s.IndexOf("部分完成", StringComparison.Ordinal) >= 0
                    || s.IndexOf("需要处理", StringComparison.Ordinal) >= 0)
                    lblStatus.ForeColor = Theme.Warn;
                else
                    lblStatus.ForeColor = Theme.Ink2;
                if (statusBar != null) statusBar.Invalidate();
            });
        }

        /// <summary>状态行常驻一句「工坊：离线」—— 别等用户点到推荐区才发现工坊不能用。</summary>
        internal void NoteWorkshopOffline(bool off)
        {
            SafeInvoke(delegate
            {
                wsSuffix = off ? "　·　工坊：离线" : "";
                lblStatus.Text = statusBase + wsSuffix;
                lblStatus.ForeColor = off ? Theme.Accent : Theme.Ink2;
            });
        }

        private void SetBar(int permille)
        {
            SafeInvoke(delegate
            {
                if (bar.Style != ProgressBarStyle.Continuous) { bar.Style = ProgressBarStyle.Continuous; bar.Maximum = 1000; }
                int v = permille < 0 ? 0 : (permille > 1000 ? 1000 : permille);
                bar.Value = v;
            });
        }
    }

    // 方案管理窗口（ProfileManageForm）已删除：和「总览」功能重复，总览能直接看一套方案里有哪些 MOD。



    /// <summary>分类下拉的一项：两级（大类 + 细分），屏幕上看人话，筛选用字段。</summary>
    public sealed class CatChoice
    {
        public readonly string Cat;   // "" = 全部；地图/人物/枪械/药品/喷漆/杂项
        public readonly string Sub;   // null = 整个大类
        public readonly string Text;
        public CatChoice(string cat, string sub, string text) { Cat = cat; Sub = sub; Text = text; }
        public override string ToString() { return Text; }
    }

    public class PromptForm : Form
    {
        private TextBox box;
        private PromptForm(string title, string hint) : this(title, hint, "") { }

        private PromptForm(string title, string hint, string def)
        {
            Initialize(title, hint, def);
        }

        private void Initialize(string title, string hint, string def)
        {
            Theme.UseDpi(this);
            Text = title; ClientSize = Dpi.Sz(420, 132); Font = Theme.UI; BackColor = Theme.Bg;
            StartPosition = FormStartPosition.CenterParent; MaximizeBox = false; MinimizeBox = false;
            Theme.DressForm(this);
            Label l = new Label(); l.Text = hint; l.SetBounds(12, 12, 396, 20); Theme.Dress(l); Controls.Add(l);
            box = new TextBox(); box.SetBounds(12, 38, 396, 24); Theme.Dress(box); box.Text = def ?? ""; Controls.Add(box);
            FlatButton ok = new FlatButton(); ok.Text = Lang.S("确定"); ok.Primary = true; ok.SetBounds(240, 76, 80, Theme.H); ok.DialogResult = DialogResult.OK; Controls.Add(ok);
            FlatButton no = new FlatButton(); no.Text = Lang.S("取消"); no.SetBounds(328, 76, 80, Theme.H); no.DialogResult = DialogResult.Cancel; Controls.Add(no);
            AcceptButton = ok; CancelButton = no;
        }
        public static string Ask(string hint, string title)
        {
            return Ask(hint, title, "");
        }

        public static string Ask(string hint, string title, string def)
        {
            PromptForm f = new PromptForm(title, hint, def);
            if (f.ShowDialog() != DialogResult.OK) return null;
            return f.box.Text.Trim();
        }
    }
}
