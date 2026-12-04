using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Installer
{
    /// <summary>
    /// 一条「前置底座」：给别的 MOD 垫底用的东西，自己不替换游戏里的任何位置。
    /// Id 是创意工坊号；Key 是拿本地 vpk 文件名认人的关键词（中文标题和文件名经常对不上）。
    /// </summary>
    internal sealed class BaseItem
    {
        public string Id = "";
        public string Key = "";
        public string Title = "";
        public string Kind = "";
        public string Note = "";
        public double Mb;
    }

    /// <summary>
    /// 已知的前置底座清单（2026-12-02 建）。
    ///
    /// 为什么从分类树里拿出来：这些东西不是「二选一的位置」，是给别的 MOD 垫底的一层——
    /// 表情底座（KSEP/KIEP）、动作底座（xdReanimsBase）、粒子清单（Particles Manifest）、
    /// 音效库（L4N）、脚本库（LinGe/CAS）、客户端框架（Skeeto/Evolved）。放进树里会跟
    /// 「AK-47 换哪把」混成同一类，用户看不出区别（2026-12-02 用户定）。
    ///
    /// 清单是硬编码的：它会过时，但比「猜文件名」准。工坊号、体积、谁依赖它，都按 2026-12-02 查到的写。
    /// </summary>
    internal static class Bases
    {
        public const string K_FACE = "表情";
        public const string K_ANIM = "动作";
        public const string K_FX = "粒子";
        public const string K_SND = "音效";
        public const string K_SCRIPT = "脚本";
        public const string K_FRAME = "框架";

        public static readonly string[] Kinds = new string[] { K_FACE, K_ANIM, K_FX, K_SND, K_SCRIPT, K_FRAME };

        private static BaseItem M(string id, string key, string title, string kind, double mb, string note)
        {
            BaseItem b = new BaseItem();
            b.Id = id; b.Key = key; b.Title = title; b.Kind = kind; b.Mb = mb; b.Note = note;
            return b;
        }

        public static readonly BaseItem[] Known = new BaseItem[]
        {
            // 表情底座：人物 MOD 带表情才触发得上
            M("3062523298", "KSEP", "KSEP 静态表情平台 1.4", K_FACE, 3.33,
              "生还者的静态表情底座。带表情的人物 MOD 要靠它才动得起来；不带表情的人物装了也没用。"),
            M("3154581937", "KIEP", "KIEP 特感表情平台 1.72", K_FACE, 8.96,
              "特感（Boomer/Hunter/Smoker/Spitter/Witch/Tank）的静态表情底座，和 KSEP 是一对。"),
            M("2929306732", "", "Nero Jockey 表情基础", K_FACE, 0.23,
              "只给 Jockey 一个人用的表情基础，替换 Jockey 表情的 MOD 要它。"),

            // 动作底座：重动画、小体型、第一人称
            M("2121557118", "xdReanim", "xdReanimsBase 动作底座", K_ANIM, 25.35,
              "第三人称重动画的底座，每个角色 48 个动画槽，多个重动画 MOD 可以叠；缺了新序列就播原版。"),
            M("3016940505", "SmallProportion", "SmallProportionBase 小体型动作", K_ANIM, 354.0,
              "给小体型生还者用的动画骨架底座。改萝莉体型的人物 MOD 多半要它。"),
            M("2994952000", "First Person Animations", "First Person Animations Recoded", K_ANIM, 0.1,
              "第一人称动作重编码底座，改持枪/换弹视角的 MOD 常拿它当基础。"),

            // 粒子：清单 + 兼容层 + 国内整合版
            M("1380516683", "particles_manifest", "The Particles Manifest 粒子清单", K_FX, 2.35,
              "粒子注册表（本身不含粒子）。所有「Particles Manifest 系」的特效 MOD 都要先装它。"),
            M("373048945", "Legacy Particles", "Legacy Particles Support 枪口特效兼容", K_FX, 0.96,
              "把老式枪口火焰接到新粒子清单上的兼容层，装了就少一片黑块枪口。"),
            M("3470004819", "", "星雪特效平台整合版", K_FX, 0.33,
              "国内作者做的粒子前置整合版（Particles Manifest FX Base），B 站一堆武器特效 MOD 点名要它。"),
            M("2835240144", "Gravemind", "Gravemind: Particles Support", K_FX, 4.85,
              "Gravemind 那套特效的粒子兼容层，同系列特效 MOD 需要。"),
            M("1344025444", "Infinite Warfare", "Infinite Warfare Effects Support", K_FX, 16.65,
              "使命召唤无限战争风格特效的粒子兼容层。"),
            M("2778742681", "+Ultra Particle", "+Ultra Particle: Texture files", K_FX, 52.83,
              "+Ultra 粒子系列的贴图包，材质不装特效会缺图。"),
            M("2778745349", "+Ultra Particle", "+Ultra Particle: Weapon effects", K_FX, 0.97,
              "+Ultra 粒子系列的武器特效包。"),
            M("3035669635", "+Ultra Particle", "+Ultra Particle: Custom Melee Trail", K_FX, 0.04,
              "+Ultra 粒子系列的近战拖尾包。"),

            // 音效库
            M("3558049615", "L4N", "NekoShaders & L4N（含音频库）", K_SND, 22.17,
              "L4N 平台：着色器 + 音频库。带自定义检视/换弹音效的武器 MOD 常要它的音频库。"),

            // 脚本库
            M("2587952986", "LinGe", "LinGe VScripts 脚本基础库", K_SCRIPT, 0.0,
              "VScript 基础库（事件回调/命令/配置持久化）。HUD 统计、标记提示这类脚本 MOD 的必需依赖。"),
            M("3790507339", "CAS", "Custom Accessory System 配件系统 Core", K_SCRIPT, 0.25,
              "模块化武器配件系统的核心，配件类 MOD 要它提供槽位与配置。"),
            M("3576501343", "Aim Down Sight", "Aim Down Sight Addon [VScript]", K_SCRIPT, 0.48,
              "机瞄脚本。本机库里那个 0 字节的空包就是它下坏了。"),

            // 客户端框架
            M("3787239937", "Skeeto", "Skeeto 客户端增强框架", K_FRAME, 1.86,
              "客户端模块化框架，粒子平台/预设素材靠它挂载；启动项要配 -skeeto_particle_platform 1。"),
            M("3785109042", "Evolved", "L4D2 Evolved", K_FRAME, 20.92,
              "深度增强框架（第一人称身体/骨骼/机瞄等），一套顶好几个前置。"),
            M("546656726", "", "8 Player Lobby 八人大厅", K_FRAME, 0.0,
              "八人大厅前置。八人包和多人战役要靠它开房。"),
        };

        // 检查更新拉回来的「工坊最新更新时间」，按 id 存
        private static readonly Dictionary<string, long> remote = new Dictionary<string, long>(StringComparer.Ordinal);

        /// <summary>本机装没装：先走下载记录/同名文件，再用文件名关键词兜底（中文标题和文件名经常对不上）。</summary>
        public static bool Installed(BaseItem b)
        {
            try { if (Workshop.IsInstalledLocally(b.Id, b.Title)) return true; }
            catch { }
            if (b.Key.Length == 0) return false;
            try
            {
                foreach (ModGroup g in Catalog.Groups)
                {
                    ModItem m = g.Main;
                    if (m == null) continue;
                    string f = Path.GetFileNameWithoutExtension(m.RelPath == null ? (m.Name == null ? "" : m.Name) : m.RelPath);
                    if (f.IndexOf(b.Key, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>本机已装条数（面板底部那行字用）。</summary>
        public static int InstalledCount()
        {
            int n = 0;
            foreach (BaseItem b in Known) if (Installed(b)) n++;
            return n;
        }

        /// <summary>本机下载记录里的更新时间（没有记录返回 0）。</summary>
        public static long LocalUpdated(string id)
        {
            try
            {
                foreach (var r in Workshop.LoadIndex())
                    if (r != null && string.Equals(r.Id, id, StringComparison.Ordinal)) return r.Updated;
            }
            catch { }
            return 0;
        }

        /// <summary>已安装 / 有更新 / 未安装。只有「装了、且查到了更新的时间、且比本地新」才说「有更新」。</summary>
        public static string StatusOf(BaseItem b)
        {
            if (!Installed(b)) return "未安装";
            long local = LocalUpdated(b.Id);
            long now;
            if (local > 0 && remote.TryGetValue(b.Id, out now) && now > local + 60) return "有更新";
            return "已安装";
        }

        /// <summary>
        /// 后台查一遍工坊的更新时间，回填缓存。返回错误串（成功给空）。
        /// 一次最多 100 个，这里 20 条一次就够。
        /// </summary>
        public static string CheckUpdates()
        {
            List<string> ids = new List<string>();
            foreach (BaseItem b in Known) ids.Add(b.Id);
            try
            {
                List<WsItem> got = Workshop.Fetch(ids);
                if (got == null || got.Count == 0) return "工坊没返回数据";
                foreach (WsItem it in got)
                    if (it != null && it.Id.Length > 0 && it.Updated > 0) remote[it.Id] = it.Updated;
                return "";
            }
            catch (Exception ex) { return ex.Message; }
        }

        /// <summary>把工坊给的更新时间记进缓存（预览/详情那次请求顺手带回的也算，省一次查询）。</summary>
        public static void RememberRemote(string id, long updated)
        {
            if (id == null || id.Length == 0 || updated <= 0) return;
            remote[id] = updated;
        }

        /// <summary>取一条的直链（下载前现查，接口给的链接有时效）。</summary>
        public static string UrlOf(BaseItem b, out string err)
        {
            err = "";
            try
            {
                List<WsItem> got = Workshop.Fetch(new string[] { b.Id });
                if (got == null || got.Count == 0) { err = "工坊没返回这一条"; return ""; }
                WsItem it = got[0];
                if (it.Updated > 0) remote[it.Id] = it.Updated;
                if (it.Url.Length == 0) { err = "这条没有直链（文件夹式物品，只能走 Steam 订阅）"; return ""; }
                return it.Url;
            }
            catch (Exception ex) { err = ex.Message; return ""; }
        }
    }

    /// <summary>
    /// 「前置底座」窗口：照推荐墙的样子，一条一张卡。点卡片 = 勾上（再点取消），
    /// 底部按勾选一起下。已装 / 有新版直接画在卡上（2026-12-02 用户要求：
    /// 「做成推荐页那个样子，每个都是一个选项卡，点击勾选」）。
    /// </summary>
    public class BaseCatalogForm : Form
    {
        private ScrollHost host = new ScrollHost();
        private WsCardGrid grid = new WsCardGrid();
        private FlatButton btnGet, btnToggle, btnCheck;   // 全选/取消全选合成一颗（2026-12-04 用户要求）
        private Label hint, foot;
        private System.Windows.Forms.Timer tick;
        private MainForm ui;          // 双击开详情要用它当详情页的父窗口

        private List<WsItem> items = new List<WsItem>();
        private Dictionary<string, BaseItem> byId = new Dictionary<string, BaseItem>(StringComparer.Ordinal);

        private static int S(int v) { return Dpi.S(v); }

        public BaseCatalogForm(MainForm ownerUi)
        {
            ui = ownerUi;
            Text = "前置底座";
            Theme.UseDpi(this);
            ClientSize = Dpi.Sz(980, 700);
            MinimumSize = Dpi.Sz(760, 560);
            Font = Theme.UI;
            BackColor = Theme.Bg;
            StartPosition = FormStartPosition.CenterParent;
            Theme.BorderlessChrome(this);
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            Theme.DressForm(this);

            hint = new Label();
            hint.SetBounds(S(16), S(12), ClientSize.Width - S(70), S(20));
            hint.Font = Theme.UISmall;
            hint.ForeColor = Theme.Ink2;
            hint.Text = "这些是给别的 MOD 垫底的前置，自己不替换游戏里的任何东西。左键点卡片勾上，底下一起下；右键卡片看工坊详情（勾选不动）。";
            Controls.Add(hint);

            host.BackColor = Theme.Bg;
            host.SetBounds(S(10), S(38), ClientSize.Width - S(20), ClientSize.Height - S(38) - S(104));
            Controls.Add(host);

            grid.CheckMode = true;
            grid.BackColor = Theme.Bg;
            grid.CheckChanged += delegate(WsItem it) { UpdateFoot(); };
            // 右键卡片 = 开这一条的工坊详情（2026-12-02 用户定：双击跟勾选打架，改成右键）
            grid.Activated += delegate(WsItem it) { OpenDetail(it); };
            grid.MouseMove += delegate(object s, MouseEventArgs e)
            {
                WsItem hi = grid.At(e.Location);
                if (hi == null) { FootStat(); return; }
                BaseItem b;
                string tip = Lang.S("右键打开详情页");
                if (byId.TryGetValue(hi.Id, out b) && b.Note.Length > 0) foot.Text = b.Note + "   ·   " + tip;
                else foot.Text = tip;
            };
            grid.MouseLeave += delegate { FootStat(); };
            host.Attach(grid);

            foot = new Label();
            foot.SetBounds(S(16), ClientSize.Height - S(26), ClientSize.Width - S(32), S(18));
            foot.Font = Theme.UISmall;
            foot.ForeColor = Theme.Ink3;
            Controls.Add(foot);

            btnGet = new FlatButton();
            btnGet.SetBounds(S(16), ClientSize.Height - S(64), S(150), S(Theme.H));
            btnGet.Primary = true;      // 2026-12-02：四颗同重量的按钮里，只有这颗是主操作，得看得出来
            btnGet.Text = "下载勾选的";
            btnGet.Click += delegate { DownloadChecked(); };
            Controls.Add(btnGet);

            // 原来两颗（全选没装的 / 清空勾选）合成一颗切换：没全勾就「全选」，已经全勾就「取消全选」。
            btnToggle = new FlatButton();
            btnToggle.SetBounds(S(176), ClientSize.Height - S(64), S(150), S(Theme.H));
            btnToggle.Click += delegate { ToggleAll(); };
            Controls.Add(btnToggle);

            btnCheck = new FlatButton();
            btnCheck.SetBounds(S(336), ClientSize.Height - S(64), S(120), S(Theme.H));
            btnCheck.Text = "检查更新";
            btnCheck.Click += delegate { CheckUpdates(); };
            Controls.Add(btnCheck);

            LoadItems();
            SyncStatus();
            grid.ShowAll = true;         // 21 条一次全上墙，封面到了再逐张补
            grid.CheckInstalled = true;  // 已装好的直接显示成勾选态（2026-12-02 用户要求）
            grid.OwnedLabel = Lang.S("已安装");
            grid.LoadingHint = true;     // 工坊数据没回来前，没封面的先写「加载中…」
            grid.SetItems(items);
            host.Relayout();
            UpdateFoot();

            tick = new System.Windows.Forms.Timer();
            tick.Interval = 900;
            tick.Tick += delegate { SyncStatus(); };
            tick.Start();
            FormClosed += delegate { if (tick != null) { tick.Stop(); tick.Dispose(); } };

            LoadThumbs();
            CheckUpdates();
        }

        private void LoadItems()
        {
            foreach (BaseItem b in Bases.Known)
            {
                WsItem it = new WsItem();
                it.Id = b.Id;
                it.Title = b.Title;
                it.Size = (long)(b.Mb * 1024 * 1024);
                it.Tags = b.Kind;
                items.Add(it);
                byId[b.Id] = b;
            }
        }

        /// <summary>把「装没装 / 有没有新版」同步到卡片墙的标记集合。</summary>
        private void SyncStatus()
        {
            grid.DownloadedIds.Clear();
            grid.UpdatedIds.Clear();
            foreach (BaseItem b in Bases.Known)
            {
                string st = Bases.StatusOf(b);
                if (st != "未安装") grid.DownloadedIds.Add(b.Id);
                if (st == "有更新") grid.UpdatedIds.Add(b.Id);
            }
            grid.RefreshCards();     // 卡片是位图缓存，标记变了必须重铺一遍
        }

        /// <summary>底下一行常驻统计；检查更新的结果接在后面，不把条数挤掉。</summary>
        private string StatLine(int checkedN, int canN)
        {
            return "共 " + Bases.Known.Length + " 条；已装 " + Bases.InstalledCount() + " 条；勾了 " + checkedN
                 + " 条（其中可下载 " + canN + " 条）";
        }

        private void FootStat()
        {
            int canN = 0;
            foreach (string id in grid.CheckedIds)
            {
                BaseItem b;
                if (byId.TryGetValue(id, out b) && Bases.StatusOf(b) != "已安装") canN++;
            }
            foot.Text = StatLine(grid.CheckedIds.Count, canN);
        }

        private void UpdateFoot()
        {
            int checkedN = grid.CheckedIds.Count;
            int canN = 0;
            foreach (string id in grid.CheckedIds)
            {
                BaseItem b;
                if (byId.TryGetValue(id, out b) && Bases.StatusOf(b) != "已安装") canN++;
            }
            foot.Text = StatLine(checkedN, canN);
            btnGet.Text = canN > 0 ? ("下载勾选的（" + canN + "）") : "下载勾选的";
            btnGet.Enabled = canN > 0;
            if (btnToggle != null)
            {
                int missingN = 0;
                foreach (BaseItem b in Bases.Known)
                    if (Bases.StatusOf(b) != "已安装") missingN++;
                bool all = missingN > 0 && AllMissingChecked();
                btnToggle.Text = all ? "取消全选" : "全选";   // 2026-12-04 用户定稿：不写「全选没装的」，就两个字的「全选」
                btnToggle.Enabled = missingN > 0;
            }
        }

        /// <summary>那颗切换按钮的动作：没全勾就全勾上，已经全勾就清空。</summary>
        private void ToggleAll()
        {
            if (AllMissingChecked()) grid.CheckedIds.Clear();
            else CheckAllMissing();
            grid.Invalidate();
            UpdateFoot();
        }

        /// <summary>没装的这些是不是已经全勾上了（决定那颗切换按钮显示「全选」还是「取消全选」）。</summary>
        private bool AllMissingChecked()
        {
            bool any = false;
            foreach (BaseItem b in Bases.Known)
            {
                if (Bases.StatusOf(b) == "已安装") continue;
                any = true;
                if (!grid.CheckedIds.Contains(b.Id)) return false;
            }
            return any;
        }

        /// <summary>双击卡片：开这一条的工坊详情页（详情没取全就后台补一次再开）。</summary>
        private void OpenDetail(WsItem it)
        {
            if (it == null) return;
            if (it.DetailsLoaded) { OpenDetailWindow(it); return; }
            WsItem seed = it;
            Thread t = new Thread(delegate()
            {
                WsItem full = null;
                try
                {
                    List<WsItem> got = Workshop.Fetch(new string[] { seed.Id });
                    if (got != null && got.Count > 0) full = got[0];
                }
                catch { }
                if (full == null || full.Title.Length == 0) full = seed;
                try { BeginInvoke((MethodInvoker)delegate() { OpenDetailWindow(full); }); } catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void OpenDetailWindow(WsItem it)
        {
            try
            {
                GalleryForm f = new GalleryForm(ui);
                f.DetailOnly = true;         // 从这张卡开的：详情页的「← 返回」= 关掉它，回前置底座
                f.Show(ui);                  // 归前置底座所有：关掉后焦点自动回来
                f.ShowItem(it);
            }
            catch (Exception ex) { foot.Text = Lang.S("详情页没打开：") + ex.Message; }
        }

        /// <summary>后台把工坊的封面 / 订阅数补到卡片上（封面走卡片墙自己的取图队列）。</summary>
        private void LoadThumbs()
        {
            Thread t = new Thread(delegate()
            {
                List<string> ids = new List<string>();
                foreach (WsItem it in items) ids.Add(it.Id);
                int retitled = 0, resized = 0;
                try
                {
                    List<WsItem> got = Workshop.Fetch(ids);
                    if (got == null) return;
                    foreach (WsItem g in got)
                    {
                        if (g == null) continue;
                        foreach (WsItem it in items)
                        {
                            if (!string.Equals(it.Id, g.Id, StringComparison.Ordinal)) continue;
                            it.Preview = g.Preview;
                            it.Subs = g.Subs;
                            // 2026-12-02 用户问「卡片是不是实时最新版」：标题和体积以前是写死的
                            // （2026-12-02 查的那一份，作者改标题/换包就过时）。接口回了就用接口的，
                            // 只有接口那条查不到（物品下架 / 没网络）时才留着清单里那份当兜底。
                            if (g.Title.Length > 0 && g.Title != it.Title) { it.Title = g.Title; retitled++; }
                            if (g.Size > 0 && g.Size != it.Size) { it.Size = g.Size; resized++; }
                            if (g.Updated > 0) Bases.RememberRemote(g.Id, g.Updated);
                            break;
                        }
                    }
                }
                catch { }
                // 一目了然的证据：这次工坊数据把几条卡的标题 / 体积换掉了（0 = 用的还是清单兜底那份）
                Core.Log("INFO", "BASES 工坊数据回来：标题按工坊改 " + retitled + " 条，体积改 " + resized + " 条");
                try
                {
                    BeginInvoke((MethodInvoker)delegate()
                    {
                        // 数据回来了（成功或失败）：有地址的写「加载中…」，确实没图的写「无预览图」
                        grid.LoadingHint = false;
                        grid.RefreshCards();     // 标题/体积换成了工坊的，卡片位图得重铺
                        grid.PrimeThumbs(items);
                        SyncStatus();
                    });
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void CheckAllMissing()
        {
            foreach (BaseItem b in Bases.Known)
                if (Bases.StatusOf(b) != "已安装") grid.CheckedIds.Add(b.Id);
            grid.Invalidate();
            UpdateFoot();
        }

        private void DownloadChecked()
        {
            int n = 0;
            string last = "";
            foreach (BaseItem b in Bases.Known)
            {
                if (!grid.CheckedIds.Contains(b.Id)) continue;
                if (Bases.StatusOf(b) == "已安装") continue;
                string msg = Download(b);
                if (msg.Length == 0) n++;
                else last = msg;
            }
            foot.Text = n > 0
                ? ("已开始 " + n + " 条下载，进度去「我的下载」里看。")
                : (last.Length > 0 ? last : "勾的这些都已经装了。");
            grid.CheckedIds.Clear();
            grid.Invalidate();
            UpdateFoot();
        }

        /// <summary>起一条下载。成功返回空串，失败返回给用户看的话。</summary>
        private string Download(BaseItem b)
        {
            if (WorkshopDownloads.Running(b.Id)) return "「" + b.Title + "」正在下载中。";
            string dir;
            try { dir = Workshop.DestDir(); }
            catch (Exception ex) { return ex.Message; }
            string url;
            string err = "";
            string u = Bases.UrlOf(b, out err);
            if (u.Length == 0) return err.Length > 0 ? err : "这条没有直链。";
            url = u;
            try
            {
                WorkshopDownloads.Begin(b.Id, b.Title, url, dir);
                return "";
            }
            catch (Exception ex) { return ex.Message; }
        }

        private void CheckUpdates()
        {
            btnCheck.Enabled = false;
            foot.Text = "正在问工坊有没有新版…";
            Thread t = new Thread(delegate()
            {
                string err = Bases.CheckUpdates();
                try
                {
                    BeginInvoke((MethodInvoker)delegate()
                    {
                        btnCheck.Enabled = true;
                        SyncStatus();
                        grid.Invalidate();
                        FootStat();
                        // 2026-12-02 用户问「检查更新真的查了已安装的前置吗」：
                        // 查的是这 21 条的工坊 time_updated，但只有「本工具下过、有下载记录」的那几条
                        // 才有本地时间可比。不是本工具下的（自己拷进来的）比不了版本，只能说「已安装」。
                        // 这里把三类数直接写出来，别让人猜它到底干了什么。
                        int inst = 0, newer = 0, unknown = 0;
                        foreach (BaseItem b in Bases.Known)
                        {
                            if (Bases.StatusOf(b) == "未安装") continue;
                            inst++;
                            if (Bases.StatusOf(b) == "有更新") newer++;
                            else if (Bases.LocalUpdated(b.Id) == 0) unknown++;
                        }
                        if (err.Length > 0)
                            foot.Text += "  ·  检查更新没成：" + err;
                        else
                            foot.Text += "  ·  已问工坊 21 条；其中已装 " + inst + " 条："
                                + (newer > 0 ? newer + " 条有新版" : "都已是新版")
                                + (unknown > 0 ? "；" + unknown + " 条不是本工具下的，比不了版本" : "");
                    });
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        /// <summary>自检用：按 id 勾上（已勾的取消），截图看勾选框画得对不对。</summary>
        internal void TestTick(string[] ids)
        {
            foreach (string id in ids)
                if (grid.CheckedIds.Contains(id)) grid.CheckedIds.Remove(id); else grid.CheckedIds.Add(id);
            grid.Invalidate();
            UpdateFoot();
        }

        internal int CheckedCountForTest { get { return grid.CheckedIds.Count; } }
        internal void TestToggle() { ToggleAll(); }               // 自检用：按一次那颗切换按钮
        internal string ToggleTextForTest { get { return btnToggle == null ? "" : btnToggle.Text; } }
        internal int ItemCountForTest { get { return grid.Items.Count; } }

        /// <summary>自检用：墙上有几条填了封面地址（0 说明工坊数据没回来或被清空）。</summary>
        internal int PreviewCountForTest
        {
            get
            {
                int n = 0;
                foreach (WsItem it in items) if (it.Preview.Length > 0) n++;
                return n;
            }
        }

        /// <summary>自检用：把第一张卡的中心点交给卡片墙做命中测试，返回命中的标题（没中就返回空）。</summary>
        internal string ProbeFirstCard()
        {
            WsItem it = grid.At(new Point(Dpi.S(110), Dpi.S(100)));
            return it == null ? "" : it.Title;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (host != null && hint != null)
            {
                host.SetBounds(S(10), S(38), ClientSize.Width - S(20), ClientSize.Height - S(38) - S(104));
                hint.Width = ClientSize.Width - S(70);
            }
            if (foot != null)
            {
                foot.Top = ClientSize.Height - S(26);
                foot.Width = ClientSize.Width - S(32);
            }
            if (btnGet != null)
            {
                int y = ClientSize.Height - S(72);
                btnGet.Top = y; btnToggle.Top = y; btnCheck.Top = y;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (Theme.ResizeHit(this, ref m)) return;
            base.WndProc(ref m);
        }
    }
}
