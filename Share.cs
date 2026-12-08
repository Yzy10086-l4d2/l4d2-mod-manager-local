using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Installer
{
    /// <summary>分享码里的一条：工坊 ID（能一键下）或本地 vpk 名字（工坊上找不到，只能看到）。</summary>
    internal sealed class ShareRef
    {
        public string Id = "";      // 工坊 ID；空 = 本地包
        public string Name = "";    // 本地包的名字（不带 .vpk）
        public bool Local { get { return Id.Length == 0; } }
    }

    /// <summary>
    /// 方案分享码：一套方案的工坊 ID 列表压成一段文字，不依赖任何服务器。
    /// 结构：版本(1) + 工坊条数(2) + 按 ID 升序的变长差分 + 本地条数(2) + 每条名字(长度2+UTF8) + CRC32(4)，
    /// 再走 base64url。前缀 L4D2-1- 标版本；解码时空白/换行一律忽略，粘歪了也能认。
    /// 2026-12-08 用户定：只带 MOD 列表，不带位置；本地包名字也编进来，并在预览页明确提示"工坊上找不到"。
    /// </summary>
    internal static class ShareCode
    {
        public const string Prefix = "L4D2-1-";
        private const int MaxItems = 4000;      // 防炸：正常方案远达不到

        public static string Encode(List<ShareRef> refs)
        {
            List<long> ids = new List<long>();
            List<string> names = new List<string>();
            if (refs != null)
            {
                foreach (ShareRef r in refs)
                {
                    if (r == null) continue;
                    if (r.Id != null && r.Id.Trim().Length > 0)
                    {
                        long n = 0;
                        if (long.TryParse(r.Id.Trim(), out n) && n > 0 && !ids.Contains(n)) ids.Add(n);
                    }
                    else if (r.Name != null && r.Name.Trim().Length > 0)
                    {
                        names.Add(r.Name.Trim());
                    }
                }
            }
            ids.Sort();
            MemoryStream ms = new MemoryStream();
            ms.WriteByte(1);
            PutU16(ms, ids.Count);
            long prev = 0;
            for (int i = 0; i < ids.Count; i++)
            {
                long cur = ids[i];
                PutVar(ms, cur - prev);
                prev = cur;
            }
            PutU16(ms, names.Count);
            for (int i = 0; i < names.Count; i++)
            {
                byte[] nb = Encoding.UTF8.GetBytes(names[i]);
                if (nb.Length > 4000) { Array.Resize(ref nb, 4000); }      // 超长名字截断，别让一条名字撑爆整码
                PutU16(ms, nb.Length);
                ms.Write(nb, 0, nb.Length);
            }
            byte[] all = ms.ToArray();
            ms.Close();
            uint crc = Crc32(all, all.Length);
            byte[] payload = new byte[all.Length + 4];
            Buffer.BlockCopy(all, 0, payload, 0, all.Length);
            payload[all.Length] = (byte)(crc & 0xFF);
            payload[all.Length + 1] = (byte)((crc >> 8) & 0xFF);
            payload[all.Length + 2] = (byte)((crc >> 16) & 0xFF);
            payload[all.Length + 3] = (byte)((crc >> 24) & 0xFF);
            return Prefix + B64Url(payload);
        }

        /// <summary>解码。成功返回 true；失败时 err 是给用户看的一句话。</summary>
        public static bool Decode(string text, out List<ShareRef> refs, out string err)
        {
            refs = new List<ShareRef>();
            err = "";
            string s = Normalize(text);
            if (s.Length == 0) { err = "分享码是空的。"; return false; }
            if (s.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) s = s.Substring(Prefix.Length);
            byte[] b;
            try { b = UnB64Url(s); }
            catch { err = "这段不是分享码：格式不对（粘贴时可能少了一截）。"; return false; }
            if (b.Length < 8) { err = "分享码太短，不像完整的一段。"; return false; }
            int len = b.Length - 4;
            uint crc = Crc32(b, len);
            uint tail = (uint)b[len] | ((uint)b[len + 1] << 8) | ((uint)b[len + 2] << 16) | ((uint)b[len + 3] << 24);
            if (crc != tail) { err = "分享码校验不过：中间有字符被改过或丢了一段。"; return false; }
            if (b[0] != 1) { err = "这段分享码来自更新的版本，这个工具还看不懂。"; return false; }
            int pos = 1;
            int wn = (b[pos] | (b[pos + 1] << 8)); pos += 2;
            if (wn < 0 || wn > MaxItems) { err = "分享码里的条数不对（" + wn + "）。"; return false; }
            long prev = 0;
            for (int i = 0; i < wn; i++)
            {
                long d = 0;
                if (!GetVar(b, ref pos, out d)) { err = "分享码读到一半断了。"; return false; }
                prev = prev + d;
                if (prev <= 0) { err = "分享码里的工坊 ID 不对。"; return false; }
                ShareRef r = new ShareRef();
                r.Id = prev.ToString();
                refs.Add(r);
            }
            if (pos + 2 > len) { err = "分享码读到一半断了。"; return false; }
            int ln = (b[pos] | (b[pos + 1] << 8)); pos += 2;
            if (ln < 0 || ln > MaxItems) { err = "分享码里的本地条数不对（" + ln + "）。"; return false; }
            for (int i = 0; i < ln; i++)
            {
                if (pos + 2 > len) { err = "分享码读到一半断了。"; return false; }
                int nl = (b[pos] | (b[pos + 1] << 8)); pos += 2;
                if (nl < 0 || pos + nl > len) { err = "分享码里的名字长度不对。"; return false; }
                ShareRef r = new ShareRef();
                r.Name = Encoding.UTF8.GetString(b, pos, nl);
                pos += nl;
                refs.Add(r);
            }
            if (refs.Count == 0) { err = "这段分享码里一个 MOD 都没有。"; return false; }
            return true;
        }

        /// <summary>只把空白和换行去掉：粘贴时被折行、加了空格，都还能认。</summary>
        private static string Normalize(string t)
        {
            if (t == null) return "";
            StringBuilder sb = new StringBuilder(t.Length);
            foreach (char c in t)
            {
                if (char.IsWhiteSpace(c)) continue;
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static string B64Url(byte[] b)
        {
            return Convert.ToBase64String(b).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        }

        private static byte[] UnB64Url(string s)
        {
            string t = s.Replace('-', '+').Replace('_', '/');
            int pad = t.Length % 4;
            if (pad == 1) throw new FormatException("bad length");
            if (pad == 2) t += "==";
            else if (pad == 3) t += "=";
            return Convert.FromBase64String(t);
        }

        private static void PutU16(MemoryStream ms, int v)
        {
            ms.WriteByte((byte)(v & 0xFF));
            ms.WriteByte((byte)((v >> 8) & 0xFF));
        }

        private static void PutVar(MemoryStream ms, long v)
        {
            ulong u = (ulong)v;
            while (u >= 128)
            {
                ms.WriteByte((byte)(128 | (byte)(u & 127)));
                u = u >> 7;
            }
            ms.WriteByte((byte)u);
        }

        private static bool GetVar(byte[] b, ref int pos, out long v)
        {
            v = 0;
            int shift = 0;
            while (true)
            {
                if (pos >= b.Length - 4 || shift > 63) return false;
                byte x = b[pos]; pos++;
                v = v | ((long)(x & 127) << shift);
                if ((x & 128) == 0) return true;
                shift += 7;
            }
        }

        /// <summary>CRC32（和 zip 同一套多项式）：只为拦"粘错一个字符"。</summary>
        private static uint Crc32(byte[] b, int len)
        {
            uint crc = 0xFFFFFFFF;
            for (int i = 0; i < len; i++)
            {
                crc = crc ^ (uint)b[i];
                for (int k = 0; k < 8; k++)
                {
                    uint one = (crc & 1) == 0 ? 0u : 0xEDB88320u;
                    crc = (crc >> 1) ^ one;
                }
            }
            return ~crc;
        }

        /// <summary>
        /// 自检（并进 --workshopself）：编 120 个工坊 + 5 个中文名的码，解得回来；
        /// 粘错一个字符要报错；折行粘贴要能认。返回 null = 通过。
        /// </summary>
        public static string Verify()
        {
            List<ShareRef> src = new List<ShareRef>();
            long seed = 1700000000;
            for (int i = 0; i < 120; i++)
            {
                seed = seed + 1234567 + i * 3571;
                ShareRef r = new ShareRef();
                r.Id = seed.ToString();
                src.Add(r);
            }
            for (int i = 0; i < 5; i++)
            {
                ShareRef r = new ShareRef();
                r.Name = "本地包 中文名 第" + i + "个 替换 佐伊 音效";
                src.Add(r);
            }
            string code = Encode(src);
            Core.Log("INFO", "SHARE 分享码自检：120 工坊 + 5 本地名 → " + code.Length + " 字符");
            List<ShareRef> back;
            string err;
            if (!Decode(code, out back, out err)) return "自己编的码解不开：" + err;
            int wi = 0, li = 0;
            foreach (ShareRef r in back) if (r.Local) li++; else wi++;
            if (wi != 120 || li != 5) return "解出来的条数不对（工坊 " + wi + " / 本地 " + li + "）";

            // 粘错一个字符：必须被 CRC 拦住
            char[] bad = code.ToCharArray();
            int at = code.Length - 6;
            bad[at] = bad[at] == 'A' ? 'B' : 'A';
            string badCode = new string(bad);
            List<ShareRef> back2;
            string err2;
            if (Decode(badCode, out back2, out err2)) return "改了一个字符居然还能解开（校验没起作用）";

            // 折行粘贴（每 60 字加一个空行）也要能认
            StringBuilder folded = new StringBuilder();
            for (int i = 0; i < code.Length; i++)
            {
                folded.Append(code[i]);
                if ((i + 1) % 60 == 0) folded.Append("\r\n");
            }
            List<ShareRef> back3;
            string err3;
            if (!Decode(folded.ToString(), out back3, out err3)) return "折行粘贴解不开：" + err3;
            return null;
        }
    }

    /// <summary>
    /// 方案分享窗（主界面顶栏那颗图标打开）。
    /// 两页：① 我的方案 → 生成码（可复制、可存 txt）；② 输入别人的码 → 卡片墙预览、勾选、串行批量下载。
    /// 卡片墙、勾选、详情页全复用现成的（WsCardGrid + GalleryForm），这里只负责取数与排队。
    /// </summary>
    internal sealed class ShareForm : Form
    {
        private MainForm ui;
        private int page;
        private Label lblMake, lblLocalHead, lblStat, lblMiss;
        private TextBox txtCode, txtLocal, txtIn;
        private ComboBox cmbSrc;            // 分享哪一套：全部已存方案 + 当前勾选
        private FlatButton btnTabMake, btnTabTake, btnCopy, btnSave, btnParse, btnPickTxt, btnAll, btnDown;
        private Panel pnlMake, pnlTake;
        private ScrollHost host;
        private WsCardGrid grid;

        private List<WsItem> wsItems = new List<WsItem>();
        private List<string> localNames = new List<string>();
        private List<ShareRef> lastRefs = null;
        private string srcTitle = "";

        // 批量下载：一条一条下（2026-12-08 用户定 A）
        private readonly List<WsItem> q = new List<WsItem>();
        private string curId = "";
        private WsItem curItem;
        private int curTry;
        private DateTime nextAt = DateTime.MinValue;
        private string downDir = "";
        private int doneN, failN;
        private System.Windows.Forms.Timer pump;

        private static int S(int v) { return Dpi.S(v); }

        internal bool Offscreen;     // 自检截图用：直接摆到屏幕外，不抢前台

        public ShareForm(MainForm owner)
        {
            ui = owner;
            Text = "方案分享";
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

            BuildUi();
            LayoutAll();
            BuildCode();

            pump = new System.Windows.Forms.Timer();
            pump.Interval = 700;
            pump.Tick += delegate { PumpTick(); };
            FormClosed += delegate { if (pump != null) { pump.Stop(); pump.Dispose(); } };
        }

        // ---------- 骨架 ----------
        private void BuildUi()
        {
            btnTabMake = new FlatButton();
            btnTabMake.Text = "我的方案";
            btnTabMake.Click += delegate { SwitchPage(0); };
            Controls.Add(btnTabMake);

            btnTabTake = new FlatButton();
            btnTabTake.Text = "输入分享码";
            btnTabTake.Click += delegate { SwitchPage(1); };
            Controls.Add(btnTabTake);

            // 页①
            pnlMake = new Panel();
            pnlMake.BackColor = Theme.Bg;
            Controls.Add(pnlMake);

            lblMake = new Label();
            lblMake.Font = Theme.UISmall;
            lblMake.ForeColor = Theme.Ink2;
            lblMake.AutoEllipsis = true;
            pnlMake.Controls.Add(lblMake);

            cmbSrc = new ComboBox();
            cmbSrc.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbSrc.FlatStyle = FlatStyle.Flat;
            cmbSrc.BackColor = Theme.SurfaceAlt;
            cmbSrc.ForeColor = Theme.Ink;
            cmbSrc.Font = Theme.UISmall;
            cmbSrc.Items.Add("当前勾选（没选定方案时用这个）");
            List<string> profs = ProfileStore.ListProfiles();
            foreach (string pn in profs) cmbSrc.Items.Add(pn);
            string curName = "";
            try { curName = ui.CurrentProfileName(); } catch { }
            int curIdx = 0;
            for (int pi = 0; pi < profs.Count; pi++)
                if (string.Equals(profs[pi], curName, StringComparison.OrdinalIgnoreCase)) { curIdx = pi + 1; break; }
            cmbSrc.SelectedIndex = curIdx;
            cmbSrc.SelectedIndexChanged += delegate { BuildCode(); };
            pnlMake.Controls.Add(cmbSrc);

            txtCode = new TextBox();
            txtCode.Multiline = true;
            txtCode.ReadOnly = true;
            txtCode.WordWrap = true;
            txtCode.ScrollBars = ScrollBars.Vertical;
            txtCode.BorderStyle = BorderStyle.FixedSingle;
            txtCode.BackColor = Theme.SurfaceAlt;
            txtCode.ForeColor = Theme.Ink;
            txtCode.Font = Theme.Mono;
            pnlMake.Controls.Add(txtCode);

            btnCopy = new FlatButton();
            btnCopy.Text = "复制";
            btnCopy.Primary = true;
            btnCopy.Click += delegate { CopyCode(); };
            pnlMake.Controls.Add(btnCopy);

            btnSave = new FlatButton();
            btnSave.Text = "存成 txt 文件";
            btnSave.Click += delegate { SaveCodeFile(); };
            pnlMake.Controls.Add(btnSave);

            lblLocalHead = new Label();
            lblLocalHead.Font = Theme.UISmall;
            lblLocalHead.ForeColor = Theme.Ink3;
            lblLocalHead.AutoEllipsis = true;
            pnlMake.Controls.Add(lblLocalHead);

            txtLocal = new TextBox();
            txtLocal.Multiline = true;
            txtLocal.ReadOnly = true;
            txtLocal.ScrollBars = ScrollBars.Vertical;
            txtLocal.BorderStyle = BorderStyle.FixedSingle;
            txtLocal.BackColor = Theme.Surface;
            txtLocal.ForeColor = Theme.Ink2;
            txtLocal.Font = Theme.UISmall;
            pnlMake.Controls.Add(txtLocal);

            // 页②
            pnlTake = new Panel();
            pnlTake.BackColor = Theme.Bg;
            pnlTake.Visible = false;
            Controls.Add(pnlTake);

            txtIn = new TextBox();
            txtIn.Multiline = true;
            txtIn.ScrollBars = ScrollBars.Vertical;
            txtIn.BorderStyle = BorderStyle.FixedSingle;
            txtIn.BackColor = Theme.SurfaceAlt;
            txtIn.ForeColor = Theme.Ink;
            txtIn.Font = Theme.Mono;
            HookFileDrop(txtIn);
            pnlTake.Controls.Add(txtIn);

            btnParse = new FlatButton();
            btnParse.Text = "解析";
            btnParse.Primary = true;
            btnParse.Click += delegate { ParseCode(txtIn.Text); };
            pnlTake.Controls.Add(btnParse);

            btnPickTxt = new FlatButton();
            btnPickTxt.Text = "从 txt 文件读";
            btnPickTxt.Click += delegate { LoadFromFile(); };
            pnlTake.Controls.Add(btnPickTxt);

            host = new ScrollHost();
            host.BackColor = Theme.Bg;
            pnlTake.Controls.Add(host);

            grid = new WsCardGrid();
            grid.BackColor = Theme.Bg;
            grid.CheckMode = true;
            grid.ShowAll = true;                 // 码里的条数一次全上墙，不等封面逐张到位
            grid.LoadingHint = true;
            grid.CheckChanged += delegate(WsItem it) { UpdateStat(); };
            grid.Activated += delegate(WsItem it) { OpenDetail(it); };
            grid.EmptyText = "还没有解析分享码";
            grid.EmptyHint = "把对方给的码粘到上面，点「解析」；码里的 MOD 会按卡片墙排出来。";
            host.Attach(grid);

            lblMiss = new Label();
            lblMiss.Font = Theme.UISmall;
            lblMiss.ForeColor = Theme.Warn;
            lblMiss.AutoEllipsis = true;
            pnlTake.Controls.Add(lblMiss);

            lblStat = new Label();
            lblStat.Font = Theme.UISmall;
            lblStat.ForeColor = Theme.Ink3;
            lblStat.AutoEllipsis = true;
            pnlTake.Controls.Add(lblStat);

            btnAll = new FlatButton();
            btnAll.Text = "全选";
            btnAll.Click += delegate { ToggleAll(); };
            pnlTake.Controls.Add(btnAll);

            btnDown = new FlatButton();
            btnDown.Text = "一键下载";
            btnDown.Primary = true;
            btnDown.Click += delegate { DownloadChecked(); };
            pnlTake.Controls.Add(btnDown);
        }

        private void LayoutAll()
        {
            int W = ClientSize.Width, H = ClientSize.Height;
            int pad = S(16);
            btnTabMake.SetBounds(pad, S(14), S(120), Theme.H);
            btnTabTake.SetBounds(pad + S(128), S(14), S(140), Theme.H);
            int bodyTop = S(14) + Theme.H + S(12);
            int bodyH = H - bodyTop - S(14);
            pnlMake.SetBounds(pad, bodyTop, W - pad * 2, bodyH);
            pnlTake.SetBounds(pad, bodyTop, W - pad * 2, bodyH);

            int iw = pnlMake.Width, ih = pnlMake.Height;
            lblMake.SetBounds(0, 0, iw, S(20));
            cmbSrc.SetBounds(0, S(24), iw, S(26));
            txtCode.SetBounds(0, S(56), iw, S(132));
            btnCopy.SetBounds(0, S(196), S(110), Theme.H);
            btnSave.SetBounds(S(118), S(196), S(150), Theme.H);
            int localTop = S(196) + Theme.H + S(12);
            lblLocalHead.SetBounds(0, localTop, iw, S(20));
            txtLocal.SetBounds(0, localTop + S(22), iw, Math.Max(S(60), ih - localTop - S(22)));

            int tw = pnlTake.Width, th = pnlTake.Height;
            txtIn.SetBounds(0, 0, tw - S(160), S(74));
            btnParse.SetBounds(tw - S(152), 0, S(152), Theme.H);
            btnPickTxt.SetBounds(tw - S(152), Theme.H + S(8), S(152), Theme.H);
            int bottomH = Theme.H + S(34);
            host.SetBounds(0, S(84), tw, Math.Max(S(120), th - S(84) - bottomH));
            int by = th - Theme.H - S(6);
            lblMiss.SetBounds(0, by - S(44), tw, S(18));
            lblStat.SetBounds(0, by - S(22), tw - S(260), S(18));
            btnAll.SetBounds(tw - S(252), by, S(110), Theme.H);
            btnDown.SetBounds(tw - S(134), by, S(134), Theme.H);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (pnlMake != null) LayoutAll();
        }

        private void SwitchPage(int p)
        {
            page = p == 0 ? 0 : 1;
            pnlMake.Visible = page == 0;
            pnlTake.Visible = page == 1;
            btnTabMake.Primary = page == 0;
            btnTabTake.Primary = page == 1;
            btnTabMake.Plain = page != 0;
            btnTabTake.Plain = page != 1;
            btnTabMake.Invalidate();
            btnTabTake.Invalidate();
            if (page == 1 && lblMiss != null && txtIn.Text.Length == 0 && grid.Items.Count == 0)
            {
                lblMiss.Text = "把分享码粘到上面的框里点「解析」，或者直接把 .txt 文件拖进这个框。";
                lblMiss.ForeColor = Theme.Ink3;
            }
            LayoutAll();
        }

        // ---------- 页①：生成 ----------
        private void BuildCode()
        {
            List<ShareRef> refs = new List<ShareRef>();
            List<string> keys = null;
            string title = "";
            int pickIdx = cmbSrc == null ? 0 : cmbSrc.SelectedIndex;
            string pickProfile = pickIdx > 0 ? Convert.ToString(cmbSrc.SelectedItem) : "";
            try { ui.ShareSource(pickProfile, out title, out keys); }
            catch (Exception ex) { Core.Log("WARN", "SHARE 取方案失败: " + ex.Message); }
            srcTitle = title;
            localNames.Clear();
            int wi = 0;
            if (keys != null)
            {
                foreach (string key in keys)
                {
                    if (key == null || key.Length == 0) continue;
                    string id = "";
                    string nm = "";
                    string probe = key;
                    ModItem mi = null;
                    try { mi = ui.ItemOfKey(key); } catch { }
                    if (mi != null)
                    {
                        nm = Path.GetFileNameWithoutExtension(mi.Name);
                        if (!string.IsNullOrEmpty(mi.WorkshopId)) id = mi.WorkshopId;
                    }
                    // #ws#<工坊 id> 的 Key 本来就直接带着 id —— 以前只认 GroupOfFile，工坊条目全被当成「本地包」
                    if (id.Length == 0 && key.StartsWith("#ws#", StringComparison.OrdinalIgnoreCase)) id = key.Substring(4);
                    if (probe.StartsWith("#game#", StringComparison.OrdinalIgnoreCase)) probe = probe.Substring(6);
                    else if (probe.StartsWith("#arc#", StringComparison.OrdinalIgnoreCase))
                    {
                        int cut = probe.LastIndexOf('#');
                        if (cut >= 0 && cut + 1 < probe.Length) probe = probe.Substring(cut + 1);
                    }
                    if (id.Length == 0)
                    {
                        try
                        {
                            ModGroup g = ui.GroupOfFile(probe);
                            if (g != null)
                            {
                                foreach (ModItem p in g.Parts)
                                {
                                    if (p == null || string.IsNullOrEmpty(p.WorkshopId)) continue;
                                    id = p.WorkshopId;
                                    break;
                                }
                            }
                        }
                        catch { }
                    }
                    if (nm.Length == 0) nm = Path.GetFileNameWithoutExtension(probe);
                    ShareRef r = new ShareRef();
                    if (id.Length > 0) { r.Id = id; wi++; }
                    else { r.Name = nm.Length > 0 ? nm : key; localNames.Add(r.Name); }
                    refs.Add(r);
                }
            }            string code = refs.Count > 0 ? ShareCode.Encode(refs) : "";
            txtCode.Text = code;
            lblMake.Text = refs.Count == 0
                ? "当前没有可分享的东西：先在主界面勾一套 MOD，或在顶部选一套方案。"
                : (Lang.S("来源：") + (title.Length > 0 ? title : "当前勾选") + "   ·   "
                   + refs.Count + " 个（工坊 " + wi + " 个可一键下载" + (localNames.Count > 0 ? "，本地 " + localNames.Count + " 个工坊上找不到" : "") + "）"
                   + "   ·   分享码 " + code.Length + " 字符");
            lblLocalHead.Text = localNames.Count == 0
                ? "这套方案里的 MOD 全在工坊上，对方凭码就能下齐。"
                : "下面这 " + localNames.Count + " 个是本地包，工坊上找不到（对方的码里只显示名字，下不了）：";
            StringBuilder sb = new StringBuilder();
            foreach (string nm in localNames) sb.Append("· ").Append(nm).Append("\r\n");
            txtLocal.Text = sb.ToString();
            txtCode.Visible = code.Length > 0;
            btnCopy.Enabled = code.Length > 0;
            btnSave.Enabled = code.Length > 0;
        }

        private void CopyCode()
        {
            try
            {
                Clipboard.SetText(txtCode.Text);
                lblLocalHead.Text = "已复制到剪贴板（" + txtCode.Text.Length + " 字符），发给朋友即可。";
            }
            catch (Exception ex) { lblLocalHead.Text = "复制失败：" + ex.Message; }
        }

        private void SaveCodeFile()
        {
            try
            {
                string name = "方案分享_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt";
                SaveFileDialog sd = new SaveFileDialog();
                sd.Title = "分享码存到哪里";
                sd.Filter = "分享码文件 (*.txt)|*.txt|所有文件 (*.*)|*.*";
                sd.FileName = name;
                sd.AddExtension = true;
                sd.DefaultExt = "txt";
                try { sd.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory); } catch { }
                if (sd.ShowDialog(this) != DialogResult.OK) return;
                string f = sd.FileName;
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# L4D2 MOD 管理工具 · 方案分享码");
                sb.AppendLine("# 来源：" + (srcTitle.Length > 0 ? srcTitle : "当前勾选"));
                sb.AppendLine("# 用法：在对方的工具里点「方案分享 → 输入分享码」，把下面一行整段粘进去");
                if (localNames.Count > 0) sb.AppendLine("# 注意：这套方案里有 " + localNames.Count + " 个本地包，工坊上找不到");
                sb.Append(txtCode.Text);
                sb.AppendLine();
                File.WriteAllText(f, sb.ToString(), new UTF8Encoding(false));
                lblLocalHead.Text = "已存到：" + f;
            }
            catch (Exception ex) { lblLocalHead.Text = "存文件失败：" + ex.Message; }
        }

        // ---------- 页②：解析与预览 ----------
        private void ParseCode(string text)
        {
            List<ShareRef> refs;
            string err;
            if (!ShareCode.Decode(text, out refs, out err))
            {
                lblMiss.Text = err;
                lblMiss.ForeColor = Theme.Accent;
                return;
            }
            lastRefs = refs;
            lblMiss.ForeColor = Theme.Warn;
            Apply(refs);
        }

        /// <summary>把一个控件变成“能收 .txt 文件”的投递区（输入框和结果区都挂了）。</summary>
        private void HookFileDrop(Control c)
        {
            if (c == null) return;
            c.AllowDrop = true;
            c.DragEnter += delegate(object s, DragEventArgs e)
            {
                if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
                else e.Effect = DragDropEffects.None;
            };
            c.DragDrop += delegate(object s, DragEventArgs e)
            {
                try
                {
                    string[] fs = (string[])e.Data.GetData(DataFormats.FileDrop);
                    if (fs != null && fs.Length > 0) LoadCodeFile(fs[0]);
                }
                catch (Exception ex) { lblMiss.Text = "读文件失败：" + ex.Message; lblMiss.ForeColor = Theme.Accent; }
            };
        }

        private void LoadFromFile()
        {
            OpenFileDialog d = new OpenFileDialog();
            d.Filter = "分享码文件 (*.txt)|*.txt|所有文件 (*.*)|*.*";
            d.Title = "选一个分享码文件";
            if (d.ShowDialog(this) != DialogResult.OK) return;
            LoadCodeFile(d.FileName);
        }

        /// <summary>读一个分享码文件（对话框选的和拖进框里的走同一条路）。</summary>
        private void LoadCodeFile(string file)
        {
            try
            {
                string body = File.ReadAllText(file, Encoding.UTF8);
                StringBuilder sb = new StringBuilder();
                foreach (string line in body.Split('\n'))
                {
                    string s = line.Trim();
                    if (s.Length == 0 || s.StartsWith("#")) continue;
                    sb.Append(s);
                }
                SwitchPage(1);
                txtIn.Text = sb.ToString();
                ParseCode(sb.ToString());
            }
            catch (Exception ex) { lblMiss.Text = "读文件失败：" + ex.Message; lblMiss.ForeColor = Theme.Accent; }
        }

        private void Apply(List<ShareRef> refs)
        {
            wsItems.Clear();
            localNames.Clear();
            foreach (ShareRef r in refs)
            {
                if (r.Local) { localNames.Add(r.Name); continue; }
                WsItem it = new WsItem();
                it.Id = r.Id;
                wsItems.Add(it);
            }
            grid.CheckedIds.Clear();
            grid.DownloadedIds.Clear();
            // 解析期间先铺骨架（和工坊搜索一样带扫光），别让人对着空白猜“到底点了没有”
            grid.SetItems(new List<WsItem>());
            grid.ShowSkeleton(wsItems.Count);
            host.Relayout();
            lblMiss.Text = wsItems.Count == 0
                ? "这段码里全是本地包，工坊上下不了，只能让对方自己找。"
                : (localNames.Count == 0 ? "" : "工坊上找不到（" + localNames.Count + " 个）：" + JoinNames());
            lblStat.Text = wsItems.Count == 0 ? "" : "正在解析：向工坊核对这 " + wsItems.Count + " 个 MOD…";
            if (wsItems.Count == 0) UpdateStat();
            if (wsItems.Count > 0) FetchDetails();
        }

        private string JoinNames()
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < localNames.Count; i++)
            {
                if (i >= 6) { sb.Append(" 等 ").Append(localNames.Count).Append(" 个"); break; }
                if (i > 0) sb.Append("、");
                sb.Append(localNames[i]);
            }
            return sb.ToString();
        }

        private void FetchDetails()
        {
            List<string> ids = new List<string>();
            foreach (WsItem it in wsItems) ids.Add(it.Id);
            Thread t = new Thread(delegate()
            {
                List<WsItem> got = new List<WsItem>();
                try
                {
                    for (int i = 0; i < ids.Count; i += 100)
                    {
                        List<string> chunk = new List<string>();
                        for (int k = i; k < Math.Min(ids.Count, i + 100); k++) chunk.Add(ids[k]);
                        List<WsItem> one = Workshop.Fetch(chunk);
                        if (one != null) got.AddRange(one);
                        if (i + 100 < ids.Count) Thread.Sleep(300);      // 大批量别一口气喷接口
                    }
                }
                catch (Exception ex) { Core.Log("WARN", "SHARE 取详情失败: " + ex.Message); }
                try
                {
                    BeginInvoke((MethodInvoker)delegate()
                    {
                        string miss = "";
                        foreach (WsItem g in got)
                        {
                            if (g == null) continue;
                            foreach (WsItem it in wsItems)
                            {
                                if (it.Id != g.Id) continue;
                                if (g.Title.Length > 0) it.Title = g.Title;
                                it.Preview = g.Preview;
                                it.Size = g.Size > 0 ? g.Size : it.Size;
                                it.Subs = g.Subs; it.Views = g.Views; it.Desc = g.Desc;
                                it.DetailsLoaded = true;
                                break;
                            }
                        }
                        if (got.Count == 0)
                        {
                            miss = "工坊没返回数据（可能是断网/被限流），一个都没拿到，稍后重试。";
                            grid.SetItems(new List<WsItem>());
                            grid.ShowSkeleton(0);
                        }
                        else grid.SetItems(wsItems);
                        grid.LoadingHint = false;
                        grid.RefreshCards();
                        grid.PrimeThumbs(wsItems);
                        // 已装的不勾（用户要的是"补齐没装的"）
                        foreach (WsItem it in wsItems)
                        {
                            bool has = false;
                            try { has = Workshop.IsInstalledLocally(it.Id, it.Title); }
                            catch { }
                            if (has) grid.DownloadedIds.Add(it.Id);
                            else grid.CheckedIds.Add(it.Id);
                        }
                        grid.Invalidate();
                        if (miss.Length > 0) lblStat.Text = miss;
                        UpdateStat();
                    });
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void OpenDetail(WsItem it)
        {
            if (it == null || it.Id.Length == 0) return;
            try
            {
                GalleryForm f = new GalleryForm(ui);
                f.DetailOnly = true;
                f.Show(ui);
                f.ShowItem(it);
            }
            catch (Exception ex) { lblStat.Text = "详情页没打开：" + ex.Message; }
        }

        // ---------- 勾选与统计 ----------
        private void UpdateStat()
        {
            int canN = 0, gotN = 0;
            foreach (WsItem it in wsItems)
            {
                if (grid.DownloadedIds.Contains(it.Id)) { gotN++; continue; }
                if (grid.CheckedIds.Contains(it.Id) && !WorkshopDownloads.Running(it.Id)) canN++;
            }
            lblStat.Text = wsItems.Count == 0 ? "" :
                ("共 " + wsItems.Count + " 个；本机已有 " + gotN + " 个；勾了要下 " + canN + " 个"
                 + (localNames.Count > 0 ? "；另有 " + localNames.Count + " 个本地包下不了" : ""));
            btnDown.Text = canN > 0 ? ("一键下载（" + canN + "）") : "一键下载";
            btnDown.Enabled = canN > 0;
            bool all = canN > 0 && MissAllChecked();
            btnAll.Text = all ? "取消全选" : "全选";
            btnAll.Enabled = wsItems.Count > gotN;
        }

        private bool MissAllChecked()
        {
            bool any = false;
            foreach (WsItem it in wsItems)
            {
                if (grid.DownloadedIds.Contains(it.Id)) continue;
                any = true;
                if (!grid.CheckedIds.Contains(it.Id)) return false;
            }
            return any;
        }

        private void ToggleAll()
        {
            if (MissAllChecked()) grid.CheckedIds.Clear();
            else
            {
                foreach (WsItem it in wsItems)
                    if (!grid.DownloadedIds.Contains(it.Id)) grid.CheckedIds.Add(it.Id);
            }
            grid.Invalidate();
            UpdateStat();
        }

        // ---------- 批量下载（串行一条一条） ----------
        private void DownloadChecked()
        {
            List<WsItem> pick = new List<WsItem>();
            foreach (WsItem it in wsItems)
            {
                if (!grid.CheckedIds.Contains(it.Id)) continue;
                if (grid.DownloadedIds.Contains(it.Id)) continue;
                if (WorkshopDownloads.Running(it.Id)) continue;
                pick.Add(it);
            }
            if (pick.Count == 0) { lblStat.Text = "勾的这些都已经装了。"; return; }
            long total = 0;
            foreach (WsItem it in pick) if (it.Size > 0) total += it.Size;
            string dir = "";
            long free = 0;
            try
            {
                dir = Workshop.DestDir();
                string root = Path.GetPathRoot(dir);
                if (root != null && root.Length > 0) free = new DriveInfo(root).AvailableFreeSpace;
            }
            catch (Exception ex) { lblStat.Text = "找不到下载目录：" + ex.Message; return; }
            if (total > 0 && free > 0 && total > free)
            {
                MessageBox.Show(this,
                    "这批一共约 " + Core.Human(total) + "，目标盘只剩 " + Core.Human(free) + "。\r\n建议先少勾几个，下完再下一批。",
                    "空间不够", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (pick.Count > 50)
            {
                string ask = "这批 " + pick.Count + " 个" + (total > 0 ? " · 约 " + Core.Human(total) : "")
                    + "。\r\n会一条一条串行下载（下完一个接下一个），失败自动重试 2 次。\r\n开始吗？";
                if (MessageBox.Show(this, ask, "确认批量下载", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            }
            q.Clear();
            foreach (WsItem it in pick) q.Add(it);
            downDir = dir;
            curId = "";
            curItem = null;
            curTry = 0;
            doneN = 0;
            failN = 0;
            nextAt = DateTime.MinValue;
            if (pump != null && !pump.Enabled) pump.Start();
            lblStat.Text = "开始：共 " + pick.Count + " 个，一条一条下（进度去「我的下载」看）。";
        }

        private void PumpTick()
        {
            if (DateTime.Now < nextAt) return;
            if (curId.Length > 0)
            {
                WsDownload d = WorkshopDownloads.Find(curId);
                if (d != null && d.Running)
                {
                    lblStat.Text = "这批 " + (doneN + failN + q.Count + 1) + " 个：已完 " + doneN + " · 失败 " + failN
                        + " · 正在下「" + (curItem != null ? curItem.Title : curId) + "」";
                    return;
                }
                bool ok = d != null && d.Status == "ok" && d.ExistsOnDisk;
                string err = d == null ? "下载记录丢了" : (d.Error.Length > 0 ? d.Error : "没下完");
                string cid = curId;
                WsItem ci = curItem;
                curId = "";
                curItem = null;
                if (ok) doneN++;
                else RetryOrFail(ci, cid, err);
            }
            if (q.Count == 0)
            {
                if (pump != null) pump.Stop();
                lblStat.Text = "这批下完了：成功 " + doneN + " 个" + (failN > 0 ? "，失败 " + failN + " 个（失败的那几条还在「我的下载」里，可以单独重下）" : "") + "。";
                grid.Invalidate();
                UpdateStat();
                return;
            }
            WsItem nx = q[0];
            q.RemoveAt(0);
            StartOne(nx);
        }

        private void RetryOrFail(WsItem it, string id, string err)
        {
            if (it == null) { failN++; return; }
            curTry++;
            if (curTry <= 2)
            {
                int waitS = curTry == 1 ? 5 : 20;
                nextAt = DateTime.Now.AddSeconds(waitS);
                q.Insert(0, it);
                lblStat.Text = "「" + it.Title + "」失败（" + err + "），" + waitS + " 秒后重试（第 " + curTry + "/2 次）";
                return;
            }
            failN++;
            Core.Log("WARN", "SHARE 下载失败 ID=" + id + " title=" + it.Title + " err=" + err);
        }

        private void StartOne(WsItem it)
        {
            curItem = it;
            curId = it.Id;
            curTry = 0;
            string id = it.Id, title = it.Title, dir = downDir;
            lblStat.Text = "正在取直链：「" + (title.Length > 0 ? title : id) + "」";
            Thread t = new Thread(delegate()
            {
                string url = "";
                string err = "";
                try
                {
                    List<WsItem> got = Workshop.Fetch(new string[] { id });
                    if (got == null || got.Count == 0) err = "工坊没返回这一条";
                    else
                    {
                        url = got[0].Url;
                        if (url.Length == 0) err = "这条没有直链（文件夹式物品，只能走 Steam 订阅）";
                    }
                }
                catch (Exception ex) { err = ex.Message; }
                try
                {
                    BeginInvoke((MethodInvoker)delegate()
                    {
                        if (url.Length == 0)
                        {
                            curId = "";
                            curItem = null;
                            RetryOrFail(it, id, err.Length > 0 ? err : "取直链失败");
                            return;
                        }
                        // 已经存在同名记录的话会被复用，不会多出一条
                        WorkshopDownloads.Begin(id, title.Length > 0 ? title : id, url, dir);
                    });
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        // ---------- 自检用的真机截图 ----------
        internal void ShotBoth()
        {
            if (Offscreen) { StartPosition = FormStartPosition.Manual; Location = new Point(-4000, -4000); }
            Show();
            Application.DoEvents();
            ShotPage(this, "share-make.png");
            SwitchPage(1);
            Application.DoEvents();
            if (txtCode.Text.Length > 0)
            {
                txtIn.Text = txtCode.Text;
                ParseCode(txtCode.Text);
                ShotPage(this, "share-parsing.png");   // 解析刚点下：骨架扫光要拍得到
                DateTime until = DateTime.Now.AddSeconds(8);      // 给工坊一点时间回标题/封面
                while (DateTime.Now < until) { Application.DoEvents(); Thread.Sleep(50); }
                for (int wi = 0; wi < 16; wi++) { Application.DoEvents(); Thread.Sleep(50); }   // 卡片淡入走完再拍
                Refresh(); Application.DoEvents(); Thread.Sleep(520); Application.DoEvents();
            }
            ShotPage(this, "share-take.png");
            Close();
        }

        private static void ShotPage(ShareForm f, string name)
        {
            using (Bitmap bmp = new Bitmap(f.Width, f.Height))
            {
                f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                bmp.Save(Path.Combine(Core.LogDir, name), System.Drawing.Imaging.ImageFormat.Png);
            }
        }
    }
}
