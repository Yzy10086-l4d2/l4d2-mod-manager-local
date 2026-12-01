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
    /// 「前置底座」窗口：左边按类型列清单（装没装、有没有新版），右边讲这条是干什么的，底下自己点下载。
    /// 照启动项窗口的手感做（2026-12-02 用户要求：不进分类树，像启动项那样单独展示，用户自己决定下不下）。
    /// </summary>
    public class BaseCatalogForm : Form
    {
        private ListView lv;
        private Panel right;
        private Label lblTitle, lblKind, lblNote, lblId, lblState, lblFoot;
        private FlatButton btnGet, btnGetAll, btnCheck, btnOpen;
        private System.Windows.Forms.Timer tick;
        private MainForm owner;
        private int hover = -1;
        private static int S(int v) { return Dpi.S(v); }

        public BaseCatalogForm(MainForm ownerUi)
        {
            owner = ownerUi;
            Text = "前置底座";
            Theme.UseDpi(this);
            ClientSize = Dpi.Sz(920, 620);
            MinimumSize = Dpi.Sz(820, 560);
            Font = Theme.UI;
            BackColor = Theme.Bg;
            StartPosition = FormStartPosition.CenterParent;
            Theme.BorderlessChrome(this);
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            Theme.DressForm(this);

            Label hint = new Label();
            hint.SetBounds(S(16), S(12), ClientSize.Width - S(70), S(20));
            hint.Font = Theme.UISmall;
            hint.ForeColor = Theme.Ink2;
            hint.Text = "这些是给别的 MOD 垫底的前置，自己不会替换游戏里的任何东西。装哪个自己勾，不装也行。";
            Controls.Add(hint);

            lv = new ListView();
            lv.SetBounds(S(16), S(38), S(430), S(470));
            lv.View = View.Details;
            lv.FullRowSelect = true;
            lv.MultiSelect = false;
            lv.HideSelection = false;
            lv.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            lv.Font = Theme.UISmall;
            lv.BackColor = Theme.Surface;
            lv.ForeColor = Theme.Ink;
            Theme.Dress(lv);
            lv.Columns.Add("名称", S(300));
            lv.Columns.Add("状态", S(104));
            foreach (string k in Bases.Kinds)
            {
                ListViewGroup g = new ListViewGroup(k);
                lv.Groups.Add(g);
            }
            Controls.Add(lv);

            right = new Panel();
            right.SetBounds(S(458), S(38), S(446), S(470));
            right.BackColor = Theme.Surface;
            right.BorderStyle = BorderStyle.FixedSingle;
            Controls.Add(right);

            lblTitle = new Label();
            lblTitle.SetBounds(S(14), S(12), S(418), S(44));
            lblTitle.Font = Theme.UIBold;
            lblTitle.ForeColor = Theme.Ink;
            right.Controls.Add(lblTitle);

            lblKind = new Label();
            lblKind.SetBounds(S(14), S(58), S(418), S(20));
            lblKind.Font = Theme.UISmall;
            lblKind.ForeColor = Theme.Ink2;
            right.Controls.Add(lblKind);

            lblNote = new Label();
            lblNote.SetBounds(S(14), S(84), S(418), S(150));
            lblNote.Font = Theme.UI;
            lblNote.ForeColor = Theme.Ink2;
            right.Controls.Add(lblNote);

            lblId = new Label();
            lblId.SetBounds(S(14), S(240), S(418), S(20));
            lblId.Font = Theme.UISmall;
            lblId.ForeColor = Theme.Ink3;
            right.Controls.Add(lblId);

            lblState = new Label();
            lblState.SetBounds(S(14), S(266), S(418), S(22));
            lblState.Font = Theme.UIBold;
            lblState.ForeColor = Theme.Ink;
            right.Controls.Add(lblState);

            lblFoot = new Label();
            lblFoot.SetBounds(S(16), S(514), S(500), S(20));
            lblFoot.Font = Theme.UISmall;
            lblFoot.ForeColor = Theme.Ink3;
            Controls.Add(lblFoot);

            btnGet = new FlatButton();
            btnGet.SetBounds(S(16), S(540), S(120), S(Theme.H));
            btnGet.Text = "下载这一条";
            btnGet.Click += delegate { DownloadSelected(); };
            Controls.Add(btnGet);

            btnGetAll = new FlatButton();
            btnGetAll.SetBounds(S(146), S(540), S(150), S(Theme.H));
            btnGetAll.Text = "下载全部没装的";
            btnGetAll.Click += delegate { DownloadAll(); };
            Controls.Add(btnGetAll);

            btnCheck = new FlatButton();
            btnCheck.SetBounds(S(306), S(540), S(120), S(Theme.H));
            btnCheck.Text = "检查更新";
            btnCheck.Click += delegate { CheckUpdates(); };
            Controls.Add(btnCheck);

            btnOpen = new FlatButton();
            btnOpen.SetBounds(S(436), S(540), S(120), S(Theme.H));
            btnOpen.Text = "在工坊查看";
            btnOpen.Click += delegate { OpenSelected(); };
            Controls.Add(btnOpen);

            lv.SelectedIndexChanged += delegate
            {
                hover = lv.SelectedIndices.Count > 0 ? lv.SelectedIndices[0] : -1;
                ShowDetail();
            };
            lv.MouseMove += delegate(object s2, MouseEventArgs e2)
            {
                ListViewItem hit = lv.GetItemAt(e2.X, e2.Y);
                if (hit == null || hit.Index == hover) return;
                hover = hit.Index;
                if (!hit.Selected) hit.Selected = true;
            };

            BuildRows();

            // 下载是后台线程：状态得自己跟着刷新，不然「已安装」要等重开窗口
            tick = new System.Windows.Forms.Timer();
            tick.Interval = 800;
            tick.Tick += delegate { RefreshStates(); };
            tick.Start();

            FormClosed += delegate { if (tick != null) { tick.Stop(); tick.Dispose(); } };

            if (lv.Items.Count > 0) lv.Items[0].Selected = true;
            CheckUpdates();
        }

        private void BuildRows()
        {
            lv.BeginUpdate();
            lv.Items.Clear();
            foreach (BaseItem b in Bases.Known)
            {
                ListViewItem it = new ListViewItem(b.Title);
                it.Tag = b;
                it.SubItems.Add(Bases.StatusOf(b));
                ListViewGroup grp = null;
                foreach (ListViewGroup g in lv.Groups)
                    if (g.Header == b.Kind) { grp = g; break; }
                if (grp != null) it.Group = grp;
                lv.Items.Add(it);
            }
            lv.EndUpdate();
            lblFoot.Text = "共 " + Bases.Known.Length + " 条；已装 " + CountInstalled() + " 条。清单随版本更新，不是工坊全集。";
        }

        private int CountInstalled()
        {
            int n = 0;
            foreach (BaseItem b in Bases.Known) if (Bases.Installed(b)) n++;
            return n;
        }

        private void RefreshStates()
        {
            if (lv == null || lv.Items.Count == 0) return;
            foreach (ListViewItem it in lv.Items)
            {
                BaseItem b = it.Tag as BaseItem;
                if (b == null) continue;
                string now = Bases.StatusOf(b);
                if (it.SubItems.Count > 1 && it.SubItems[1].Text != now) it.SubItems[1].Text = now;
            }
            if (lblFoot != null)
                lblFoot.Text = "共 " + Bases.Known.Length + " 条；已装 " + CountInstalled() + " 条。清单随版本更新，不是工坊全集。";
            ShowDetail();
        }

        private BaseItem Selected()
        {
            if (lv.SelectedItems.Count == 0) return null;
            return lv.SelectedItems[0].Tag as BaseItem;
        }

        private void ShowDetail()
        {
            BaseItem b = Selected();
            if (b == null)
            {
                lblTitle.Text = "";
                lblKind.Text = "";
                lblNote.Text = "";
                lblId.Text = "";
                lblState.Text = "";
                return;
            }
            lblTitle.Text = b.Title;
            lblKind.Text = b.Kind + (b.Mb > 0 ? " · " + b.Mb.ToString("0.0") + " MB" : "");
            lblNote.Text = b.Note;
            lblId.Text = "工坊号 " + b.Id;
            string st = Bases.StatusOf(b);
            lblState.Text = st == "已安装" ? "✓ 本机已安装"
                : st == "有更新" ? "本机已安装，工坊有新版"
                : "本机没有";
            btnGet.Enabled = st != "已安装";
        }

        private void DownloadSelected()
        {
            BaseItem b = Selected();
            if (b == null) { lblFoot.Text = "先在左边选一条。"; return; }
            if (Bases.StatusOf(b) == "已安装") { lblFoot.Text = "这条已经装了。"; return; }
            string msg = Download(b);
            if (msg.Length > 0) lblFoot.Text = msg;
        }

        private void DownloadAll()
        {
            int n = 0;
            foreach (BaseItem b in Bases.Known)
            {
                if (Bases.StatusOf(b) == "已安装") continue;
                if (Download(b).Length == 0) n++;
            }
            lblFoot.Text = "已开始 " + n + " 条下载，进度去「我的下载」里看。";
        }

        /// <summary>起一条下载。成功返回空串，失败返回给用户看的话。</summary>
        private string Download(BaseItem b)
        {
            if (WorkshopDownloads.Running(b.Id)) return "这条正在下载中。";
            string dir;
            try { dir = Workshop.DestDir(); }
            catch (Exception ex) { return ex.Message; }
            string url = "";
            string err = "";
            try
            {
                string u = Bases.UrlOf(b, out err);
                if (u.Length == 0) return err.Length > 0 ? err : "这条没有直链。";
                url = u;
            }
            catch (Exception ex) { return ex.Message; }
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
            lblFoot.Text = "正在问工坊有没有新版…";
            Thread t = new Thread(delegate()
            {
                string err = Bases.CheckUpdates();
                try
                {
                    BeginInvoke((MethodInvoker)delegate()
                    {
                        btnCheck.Enabled = true;
                        RefreshStates();
                        lblFoot.Text = err.Length > 0 ? ("检查更新没成：" + err) : "检查完了。状态列已按工坊最新时间刷新。";
                    });
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void OpenSelected()
        {
            BaseItem b = Selected();
            if (b == null) return;
            try { System.Diagnostics.Process.Start("https://steamcommunity.com/sharedfiles/filedetails/?id=" + b.Id); }
            catch { }
        }

        protected override void WndProc(ref Message m)
        {
            if (Theme.ResizeHit(this, ref m)) return;
            base.WndProc(ref m);
        }
    }
}
