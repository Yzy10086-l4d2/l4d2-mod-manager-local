using System;
using System.Collections.Generic;
using System.IO;

namespace Installer
{
    /// <summary>
    /// 工坊物品在本机的实时状态：**一处判定，所有界面只读它**。
    ///
    /// 四个维度（照 Steam 的 appworkshop_*.acf 抄的，见设计稿「Steam创意工坊界面调研」）：
    ///   1) 下载记录  —— WorkshopDownloads（正在下的、失败的）
    ///   2) 磁盘文件  —— 文件在不在、结构完不完整（Vpk.VerifyComplete，结果按 路径+大小+时间 缓存）
    ///   3) 下载历史  —— workshop-idmap（下过什么、双时间戳、有没有删过）
    ///   4) 最新版本  —— 接口的 time_updated 回填进 idmap 的 latest 列
    ///
    /// 状态词只在这里定义；界面不许自己拼。2026-11-30 用户定：列表只标异常（B 方案）。
    /// </summary>
    internal static class WsState
    {
        internal const string None = "none";              // 没下过
        internal const string Downloading = "downloading";// 正在下
        internal const string Partial = "partial";        // 中断，有断点可续
        internal const string Failed = "failed";          // 失败
        internal const string Complete = "complete";      // 已下载且完整
        internal const string Broken = "broken";          // 文件在，但结构不完整
        internal const string HasUpdate = "update";       // 已下载、接口上已有新版（旧名 UpToDate 意思正好相反，2026-12-01 改名）
        internal const string Missing = "missing";        // 下过，但文件不在了
        internal const string Queued = "queued";           // 配套排队中，还没轮到它下

        internal sealed class Info
        {
            public string Id = "";
            public string State = None;
            public string Text = "";        // 界面直接显示，空串 = 不显示角标
            public bool Anomaly;            // true 才在列表里标（缺件/有更新/失败/已删除）
            public string File = "";
            public long Size;
            public long Updated, Latest;    // 下载时的版本时间 / 网上最新版本时间
            public string Why = "";         // 坏包原因 / 失败原因
            public int Pct;                 // 0-100，非下载中为 0
            public bool Running, Paused;    // 下载线程的状态（来自下载记录）
        }

        // ---------- 完整性缓存：同一份文件不重复读 vpk 目录表 ----------
        private static readonly object gate = new object();
        private static readonly Dictionary<string, bool> okCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> whyCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // ---------- 改名兜底用的「字节数 → 文件」表：整目录 stat 一次，5 秒内复用 ----------
        // 列表里几十条缺件记录同时问一遍也不会把 addons 目录 stat 几十遍。
        private static string sizeDir = "";
        private static Dictionary<long, List<string>> sizeMap;
        private static DateTime sizeAt = DateTime.MinValue;

        private static string Key(string path)
        {
            try
            {
                FileInfo fi = new FileInfo(path);
                return path + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
            }
            catch { return path + "|0|0"; }
        }

        /// <summary>结构校验（带缓存）。文件不在返回 false，原因写"文件不在"。</summary>
        internal static bool IsIntact(string path, out string why)
        {
            why = "";
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) { why = "文件不在"; return false; }
            string k = Key(path);
            lock (gate)
            {
                bool cachedOk;
                if (okCache.TryGetValue(k, out cachedOk)) { whyCache.TryGetValue(k, out why); return cachedOk; }
            }
            bool ok = false;
            string w = "";
            try { ok = Vpk.VerifyComplete(path, out w); } catch (Exception ex) { ok = false; w = "校验异常：" + ex.Message; }
            lock (gate)
            {
                if (okCache.Count > 400) { okCache.Clear(); whyCache.Clear(); }
                okCache[k] = ok;
                whyCache[k] = w ?? "";
            }
            why = w;
            return ok;
        }

        // 下载索引缓存：一次扫库要问几十上百次，不能每次都读文件
        private static List<Workshop.DownloadRec> idxCache;
        private static DateTime idxAt;
        internal static List<Workshop.DownloadRec> Index()
        {
            try
            {
                if (idxCache != null && (DateTime.Now - idxAt).TotalSeconds < 3) return idxCache;
                idxCache = Workshop.LoadIndex();
                idxAt = DateTime.Now;
            }
            catch { idxCache = new List<Workshop.DownloadRec>(); }
            return idxCache;
        }

        /// <summary>判定一个工坊 ID 的当前状态。</summary>
        internal static Info Of(string id)
        {
            Info info = new Info();
            info.Id = id ?? "";
            if (info.Id.Length == 0) return info;

            Workshop.DownloadRec rec = null;
            try
            {
                foreach (Workshop.DownloadRec r in Index())
                    if (r != null && string.Equals(r.Id, info.Id, StringComparison.Ordinal)) { rec = r; break; }
            }
            catch { }

            WsDownload live = null;
            try { live = WorkshopDownloads.Find(info.Id); } catch { }

            // 1) 正在下 / 中断 / 失败：下载记录优先
            if (live != null)
            {
                info.Running = live.Running;
                info.Paused = live.Paused;
                info.Size = live.Size;
                if (live.Queued)
                {
                    info.State = Queued;
                    info.Text = "排队中";
                    return info;
                }
                if (live.Size > 0 && live.Got > 0) info.Pct = (int)Math.Min(100, live.Got * 100 / live.Size);
                if (live.Running)
                {
                    info.State = Downloading;
                    info.Text = info.Pct > 0 ? "下载中 " + info.Pct + "%" : "下载中…";
                    info.Anomaly = false;
                    return info;
                }
                if (live.Paused)
                {
                    info.State = Partial;
                    info.Text = "已中断 " + info.Pct + "%（可续）";
                    info.Anomaly = true;
                    return info;
                }
                // 一条老失败记录不该盖住一份完好的文件：磁盘上有安装记录时就交给下面按文件判定，
                // 只有压根没有安装记录才显示失败（12-02 用户反馈：异常永远不消）
                if (live.Status == "fail" && rec == null)
                {
                    info.State = Failed;
                    info.Text = "失败：" + Short(live.Error);
                    info.Why = live.Error;
                    info.Anomaly = true;
                    info.File = live.Path;
                    return info;
                }
            }

            if (rec == null)
            {
                info.State = None;
                return info;
            }

            info.File = BestFile(rec, live);
            info.Size = rec.Size;
            info.Updated = rec.Updated;
            info.Latest = rec.Latest;
            bool exists = false;
            try { exists = info.File.Length > 0 && File.Exists(info.File); } catch { }

            if (!exists)
            {
                info.State = Missing;
                info.Text = rec.DeletedAt > 0 ? "已删除（可重下）" : "文件不在了（可重下）";
                info.Anomaly = true;
                return info;
            }

            string why;
            if (!IsIntact(info.File, out why))
            {
                info.State = Broken;
                info.Text = "⚠ 缺件";
                info.Why = why;
                info.Anomaly = true;
                return info;
            }

            if (info.Latest > 0 && info.Updated > 0 && info.Latest > info.Updated)
            {
                info.State = HasUpdate;
                info.Text = "有更新";
                info.Anomaly = true;
                return info;
            }

            info.State = Complete;
            info.Text = "";          // B 方案：正常的不标
            info.Anomaly = false;
            return info;
        }

        /// <summary>状态对应的那一句话（详情页/提示用；列表直接用 Text，空的就不显示）。</summary>
        internal static string Detail(Info s)
        {
            if (s == null) return "";
            switch (s.State)
            {
                case Downloading: return "正在下载 " + s.Pct + "%";
                case Partial: return "下载中断 " + s.Pct + "%（接着下不会从头来）";
                case Failed:
                    {
                        string w = Short(s.Why);
                        return w.Length > 0 ? "上次下载失败：" + w : "上次下载失败";
                    }
                case Broken: return "这个包结构不完整（" + s.Why + "），进游戏会缺模型/贴图";
                case HasUpdate: return "本机是旧版，网上有新版（重下即更新）";
                case Missing: return s.Text;
                case Complete: return "已下载，结构完整";
                default: return "还没下过";
            }
        }

        /// <summary>
        /// 找这条记录对应的文件：① 下载记录里的绝对路径 ② 记录目录 + 文件名
        /// ③ 按工坊 ID 在已扫到的库里找（下载后会按 addoninfo 改名，旧文件名就对不上了）。
        /// </summary>
        private static readonly HashSet<string> healedNames = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// 找这条记录对应的文件：① 下载记录里的绝对路径 ② 记录目录 + 文件名
        /// ③ 按工坊 ID 在已扫到的库里找 ④ 按字节数认（用户手动改名后，名字和 ID 全对不上）
        /// ⑤ 按旧主名在目录里模糊找。③④⑤ 命中且名字不同，就把真实文件名写回下载史（RememberRename），下次直接命中。
        /// </summary>
        private static string BestFile(Workshop.DownloadRec rec, WsDownload live)
        {
            try
            {
                if (live != null && !string.IsNullOrEmpty(live.Path) && File.Exists(live.Path)) return live.Path;
                string dir = "";
                try { dir = Workshop.DestDir(); } catch { }
                if (dir.Length > 0 && !string.IsNullOrEmpty(rec.File))
                {
                    string p = Path.Combine(dir, rec.File);
                    if (File.Exists(p)) return p;
                }
                List<ModItem> mods = Core.ModList;
                if (mods != null)
                    foreach (ModItem m in mods)
                    {
                        if (m == null || !string.Equals(m.WorkshopId, rec.Id, StringComparison.Ordinal)) continue;
                        if (!string.IsNullOrEmpty(m.FullPath) && File.Exists(m.FullPath)) return Heal(rec, m.FullPath);
                    }
                // ④ 按字节数认：用户手动把 vpk 改成中文名（很常见）时，名字、工坊 ID 全对不上，
                //    但字节数就是这个包的指纹。整个目录里同大小只有一份才认，两份以上不猜 ——
                //    2026-12-07：改名后一直被当成「缺件」，点重下又真去下一份 436 MB，根子就是只认名字。
                string bySize = BySize(dir, rec.Size);
                if (bySize.Length > 0) return Heal(rec, bySize);
                if (dir.Length > 0 && !string.IsNullOrEmpty(rec.File))
                {
                    string stem = Path.GetFileNameWithoutExtension(rec.File);
                    if (stem.Length >= 4)
                    {
                        try
                        {
                            foreach (string cand in Directory.GetFiles(dir, "*.vpk"))
                                if (Path.GetFileName(cand).IndexOf(stem, StringComparison.OrdinalIgnoreCase) >= 0) return Heal(rec, cand);
                        }
                        catch { }
                    }
                    return Path.Combine(dir, rec.File);
                }
            }
            catch { }
            return rec.File ?? "";
        }

        /// <summary>
        /// 目录里唯一一份「字节数 = size」的 vpk，返回绝对路径；没有或不止一份返回空串。
        /// 一个字节不差才算，同大小两份以上宁可不认 —— 认错比不认更麻烦（会删错文件、重下错包）。
        /// </summary>
        private static string BySize(string dir, long size)
        {
            if (dir.Length == 0 || size <= 0) return "";
            try
            {
                List<string> list;
                lock (gate)
                {
                    if (sizeMap == null || !string.Equals(dir, sizeDir, StringComparison.OrdinalIgnoreCase) || (DateTime.UtcNow - sizeAt).TotalSeconds > 5)
                    {
                        Dictionary<long, List<string>> m = new Dictionary<long, List<string>>();
                        foreach (string cand in Directory.GetFiles(dir, "*.vpk"))
                        {
                            long len = -1;
                            try { len = new FileInfo(cand).Length; } catch { continue; }
                            if (len <= 0) continue;
                            List<string> got;
                            if (!m.TryGetValue(len, out got)) { got = new List<string>(); m[len] = got; }
                            got.Add(cand);
                        }
                        sizeMap = m;
                        sizeDir = dir;
                        sizeAt = DateTime.UtcNow;
                    }
                    if (!sizeMap.TryGetValue(size, out list)) return "";
                }
                return list != null && list.Count == 1 ? list[0] : "";
            }
            catch { return ""; }
        }

        /// <summary>改名后的记录校准：名字不一样才写，同一进程内每条最多写一次。</summary>
        private static string Heal(Workshop.DownloadRec rec, string path)
        {
            try
            {
                string name = Path.GetFileName(path);
                if (!string.Equals(name, rec.File, StringComparison.OrdinalIgnoreCase) && healedNames.Add(rec.Id + "|" + name))
                    Workshop.RememberRename(rec.Id, name);
            }
            catch { }
            return path;
        }

        private static string Short(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ").Trim();
            return s.Length <= 24 ? s : s.Substring(0, 24) + "…";
        }
    }
}
