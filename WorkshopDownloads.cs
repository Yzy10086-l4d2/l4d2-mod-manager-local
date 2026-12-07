using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Installer
{
    /// <summary>
    /// 工坊下载的一条记录。运行中的那条 Status = downloading，Got/Total 会实时更新，
    /// 所以下载列表窗口不用自己记账，订阅 WorkshopDownloads.Changed 刷新就行。
    /// </summary>
    internal sealed class WsDownload
    {
        public string Id = "";
        public string Title = "";
        public string Url = "";          // 直链，重下时直接用，不必再查一次接口
        public string Path = "";         // 落盘后的完整路径（改过名就是改后的）
        public string Dir = "";          // 下载时的保存位置，换过位置后还知道它原来落在哪
        public long Size;                // 成功记录 = 文件字节数；运行中 = 总字节（未知时 0）
        public long Got;                 // 运行中：已下载字节
        public string Status = "ok";     // downloading / ok / fail / cancel
        public string Error = "";
        public DateTime Time = DateTime.Now;
        public DateTime LastTick = DateTime.Now;   // 最近一次有进度的时间（卡死检测用）

        public bool Running { get { return Status == "downloading"; } }
        public bool Paused { get { return Status == "paused"; } }
        public bool Queued { get { return Status == "queued"; } }

        public bool ExistsOnDisk
        {
            get
            {
                try { return Path.Length > 0 && File.Exists(Path); }
                catch { return false; }
            }
        }

        public string SizeText
        {
            get
            {
                if (Running)
                    return Total() > 0 ? Core.Human(Got) + " / " + Core.Human(Total()) : Core.Human(Got);
                return Size > 0 ? Core.Human(Size) : "—";
            }
        }

        private long Total() { return Size; }

    }

    /// <summary>
    /// 工坊下载记录：成功 / 失败 / 取消 / 进行中，都记在这一处。
    /// 数据落在 _装机记录\workshop-downloads.tsv（纯文本，出问题能直接看）。
    ///
    /// 为什么不复用 workshop-idmap.txt：那个只有 id→文件名，是给卡片标「已下载」用的；
    /// 列表要显示时间、大小、状态、完整路径，还要支持重下，字段不够。
    /// </summary>
    internal static class WorkshopDownloads
    {
        private const int MaxRecords = 300;

        private static readonly object gate = new object();
        private static readonly List<WsDownload> items = new List<WsDownload>();   // 最新的在前
        private static bool loaded;

        /// <summary>记录有变化（新增 / 进度 / 结束 / 删除）。列表窗口订阅它刷新。</summary>
        public static event Action Changed;

        // 进度回调一秒几十上百次，每次都 Fire 等于让界面把整页重排几十遍，消息队列会被灌满 ——
        // 用户 12-04 反馈「进度条在刷的时候做别的操作必然卡死」。界面 150ms 刷一次肉眼看不出差别，
        // 多出来的直接合并掉；学到总大小的那一次照旧立刻通知，别把「刚知道大小」也吞了。
        private static DateTime lastProgFire = DateTime.MinValue;
        static DateTime lastBeat = DateTime.MinValue;      // 进度心跳日志：5 秒一条，用来分清「网络没动」和「界面没刷」

        /// <summary>
        /// 每条下载的暂停 / 取消开关：下载线程在每个读循环里查它。
        /// 这里只负责把开关递到线程手上，状态什么时候变由线程自己停下来后调 Pause / Cancel —— 那样记下的进度才是真的。
        /// </summary>
        private static readonly Dictionary<string, WsNet.DlCtl> ctls = new Dictionary<string, WsNet.DlCtl>(StringComparer.Ordinal);

        /// <summary>按 ID 找当前那条记录（状态判定要用它判断是不是正在下）；没有返回 null。</summary>
        public static WsDownload Find(string id)
        {
            Ensure();
            string k = id ?? "";
            lock (gate)
            {
                foreach (WsDownload d in items) if (d != null && d.Id == k) return d;
            }
            return null;
        }

        /// <summary>
        /// 这一条现在是不是还在下（含暂停）。配套被几把枪共用时，第二处点下载不能开第二个线程写同一个文件。
        /// 2026-12-02 用户提问「共用配套会不会重复下载」补的闸。
        /// </summary>
        public static bool Running(string id)
        {
            WsDownload d = Find(id);
            return d != null && (d.Running || d.Paused);
        }

        /// <summary>
        /// 这条记录背后还有没有活的下载线程。线程一开工就拿走开关（Ctl），
        /// 暂停 / 取消 / 卡死 / 正常下完都会把开关收走（DropCtl）。
        /// 所以「状态写着下载中、开关却没了」= 线程早就不在了，界面必须自己收尾，
        /// 否则会永远停在「下载中…」，暂停 / 取消点了也没反应（2026-12-04 用户遇到）。
        /// </summary>
        public static bool Alive(string id)
        {
            lock (gate) { return ctls.ContainsKey(id ?? ""); }
        }

        public static WsNet.DlCtl Ctl(string id)
        {
            Ensure();
            string k = id ?? "";
            lock (gate)
            {
                WsNet.DlCtl c;
                if (ctls.TryGetValue(k, out c)) return c;
                c = new WsNet.DlCtl(k);
                ctls[k] = c;
                return c;
            }
        }

        public static void RequestPause(string id) { WsNet.DlCtl c = FindCtl(id); if (c != null) c.Pause = true; }
        public static void RequestCancel(string id) { WsNet.DlCtl c = FindCtl(id); if (c != null) c.Cancel = true; }
        private static WsNet.DlCtl FindCtl(string id)
        {
            lock (gate) { WsNet.DlCtl c; return ctls.TryGetValue(id ?? "", out c) ? c : null; }
        }

        private static void DropCtl(string id) { lock (gate) { ctls.Remove(id ?? ""); } }

        // ---------------- 工坊「配套 / 合集」关系（只给界面看，不参与识别） ----------------

        /// <summary>
        /// 子 id → { 父 id, 父标题, 类型 D=配套 / C=合集子项 }。
        /// 工坊页面的 Required items 是「声明关系」，识别模块不看它 —— 这里单独存一份，
        /// 只在下载管理和详情页标「配套于 XX」，绝不拿去改识别结果（避免两个事实源打架）。
        /// </summary>
        private static readonly Dictionary<string, string[]> depParent = new Dictionary<string, string[]>(StringComparer.Ordinal);
        private static bool depsLoaded;

        public static string DepStorePath { get { return Path.Combine(Core.LogDir, "workshop-deps.tsv"); } }

        public static void RememberDep(string childId, string parentId, string parentTitle, bool collection)
        {
            if (string.IsNullOrEmpty(childId) || string.IsNullOrEmpty(parentId)) return;
            EnsureDeps();
            string kind = collection ? "C" : "D";
            string title = Clean(parentTitle);
            lock (gate)
            {
                string[] old;
                if (depParent.TryGetValue(childId, out old) && old != null && old.Length >= 3
                    && old[0] == parentId && old[1] == title && old[2] == kind) return;   // 已经有这条，不再追加
                depParent[childId] = new string[] { parentId, title, kind };
                try
                {
                    Directory.CreateDirectory(Core.LogDir);
                    File.AppendAllText(DepStorePath, Clean(childId) + "\t" + Clean(parentId) + "\t" + title + "\t" + kind + "\n", new UTF8Encoding(false));
                }
                catch { }
            }
        }

        /// <summary>这件东西是谁的配套 / 子项；没关系返回空串。给列表和详情页拼后缀用。</summary>
        /// <summary>配套关系：返回 { 主 mod id, 主 mod 标题, C/D }，没有返回 null。</summary>
        public static string[] ParentOf(string childId)
        {
            EnsureDeps();
            string[] v;
            lock (gate) { if (!depParent.TryGetValue(childId ?? "", out v)) return null; }
            return v != null && v.Length >= 3 && !string.IsNullOrEmpty(v[0]) ? v : null;
        }

        /// <summary>某个主 mod 名下的配套 / 合集子项（从下载记录反查）。没有就返回空表。</summary>
        public static List<WsDownload> KidsOf(string parentId)
        {
            List<WsDownload> list = new List<WsDownload>();
            if (string.IsNullOrEmpty(parentId)) return list;
            List<WsDownload> all = All();
            for (int i = 0; i < all.Count; i++)
            {
                string[] p = ParentOf(all[i].Id);
                if (p != null && p[0] == parentId) list.Add(all[i]);
            }
            return list;
        }

        public static string ParentText(string childId)
        {
            if (string.IsNullOrEmpty(childId)) return "";
            EnsureDeps();
            string[] v;
            lock (gate) { if (!depParent.TryGetValue(childId, out v)) return ""; }
            if (v == null || v.Length < 3) return "";
            string name = v[1].Length > 0 ? v[1] : v[0];
            return v[2] == "C" ? "　·　合集「" + name + "」的子项" : "　·　配套于「" + name + "」";
        }

        private static void EnsureDeps()
        {
            if (depsLoaded) return;
            depsLoaded = true;
            try
            {
                if (!File.Exists(DepStorePath)) return;
                foreach (string line in File.ReadAllLines(DepStorePath, Encoding.UTF8))
                {
                    if (line.Length == 0) continue;
                    string[] f = line.Split('\t');
                    if (f.Length < 3) continue;
                    depParent[f[0]] = new string[] { f[1], f.Length > 2 ? f[2] : "", f.Length > 3 ? f[3] : "D" };
                }
            }
            catch { }
        }

        public static string StorePath { get { return Path.Combine(Core.LogDir, "workshop-downloads.tsv"); } }

        private static void Ensure()
        {
            if (loaded) return;
            loaded = true;
            try { Read(); } catch { }
        }

        /// <summary>全部记录（最新的在前）。运行中的排最前，方便一眼看到在下的那个。</summary>
        public static List<WsDownload> All()
        {
            Ensure();
            lock (gate)
            {
                List<WsDownload> running = new List<WsDownload>();
                List<WsDownload> done = new List<WsDownload>();
                foreach (WsDownload d in items)
                    (d.Running ? running : done).Add(d);
                running.AddRange(done);
                return running;
            }
        }

        public static int Count { get { Ensure(); lock (gate) { return items.Count; } } }

        public static int RunningCount
        {
            get
            {
                Ensure();
                lock (gate)
                {
                    int n = 0;
                    foreach (WsDownload d in items) if (d.Running) n++;
                    return n;
                }
            }
        }

        /// <summary>开始下载：先插一条运行中的记录，列表里立刻能看到它在动。</summary>
        public static void Begin(string id, string title, string url, string dir)
        {
            Ensure();
            WsDownload d = new WsDownload();
            d.Id = id ?? "";
            d.Title = title ?? "";
            d.Url = url ?? "";
            d.Dir = dir ?? "";
            d.Status = "downloading";
            d.Time = DateTime.Now;
            lock (gate)
            {
                // 同一个 ID 重新下载：复用原来那条记录，列表里不该多出一条
                // （以前只顶掉「运行中/暂停中」的，旧的「已下载」记录留了下来，重下一次失败就多一条异常）
                WsDownload reuse = null;
                for (int i = items.Count - 1; i >= 0; i--)
                {
                    WsDownload x = items[i];
                    if (x.Id != d.Id) continue;
                    items.RemoveAt(i);
                    if (x.Running) continue;               // 旧的那条还在跑：直接拿掉，别两条一起动
                    if (reuse == null) reuse = x;
                }
                if (reuse != null)
                {
                    reuse.Title = d.Title;
                    reuse.Url = d.Url;
                    reuse.Dir = d.Dir;
                    reuse.Status = "downloading";
                    reuse.Time = d.Time;
                    reuse.Got = 0;
                    reuse.Error = "";
                    reuse.Path = "";
                    d = reuse;
                }
                items.Insert(0, d);
            }
            // 立刻落盘：下载途中关程序 / 断电，这条任务才不会整条消失（12-03 用户反馈：
            // 以前运行中的记录被 Save 跳过、Begin 也不存，关掉程序后列表里连痕迹都没有）。
            Save();
            Fire();
        }

        /// <summary>先占一行「排队中」：配套是一个一个下的，轮到它之前也要在「我的下载」里看得见。</summary>
        public static void Enqueue(string id, string title, string url, string dir)
        {
            Ensure();
            if (string.IsNullOrEmpty(id)) return;
            WsDownload d = new WsDownload();
            d.Id = id; d.Title = title ?? ""; d.Url = url ?? ""; d.Dir = dir ?? "";
            d.Status = "queued";
            d.Time = DateTime.Now;
            lock (gate)
            {
                // 同 ID 只留一条：已经在下 / 已排队的不要被盖掉
                WsDownload reuse = null;
                for (int i = items.Count - 1; i >= 0; i--)
                {
                    WsDownload x = items[i];
                    if (x.Id != d.Id) continue;
                    if (x.Running || x.Queued || x.Paused) return;
                    items.RemoveAt(i);
                    if (reuse == null) reuse = x;
                }
                if (reuse != null)
                {
                    reuse.Title = d.Title;
                    reuse.Url = d.Url;
                    reuse.Dir = d.Dir;
                    reuse.Status = "queued";
                    reuse.Time = d.Time;
                    reuse.Got = 0;
                    reuse.Error = "";
                    reuse.Path = "";
                    d = reuse;
                }
                items.Insert(0, d);
            }
            Save();
            Fire();
        }

        public static void Progress(string id, long got, long total)
        {
            Ensure();
            bool hit = false;
            bool learnedSize = false;
            lock (gate)
            {
                foreach (WsDownload d in items)
                {
                    if (!d.Running || d.Id != id) continue;
                    d.Got = got;
                    if (total > 0 && d.Size == 0) learnedSize = true;
                    if (total > 0) d.Size = total;
                    d.LastTick = DateTime.Now;
                    hit = true;
                    break;
                }
            }
            if (hit)
            {
                if (learnedSize) Save();
                DateTime now = DateTime.Now;
                // 12-07：5 秒一条心跳。以后再有人说「进度卡住」，看日志就能分清是字节真的没进来（网络/限速），
                // 还是字节在涨、只是界面没刷（那是 UI 的事）。这条只写日志，不参与任何判断。
                if ((now - lastBeat).TotalSeconds >= 5)
                {
                    lastBeat = now;
                    try { Core.Log("INFO", "DLPROG " + id + " " + Core.Human(got) + (total > 0 ? " / " + Core.Human(total) : "（总大小未知）")); } catch { }
                }
                if (learnedSize || (now - lastProgFire).TotalMilliseconds >= 150)
                {
                    lastProgFire = now;
                    Fire();
                }
            }
        }

        public static void Finish(string id, bool ok, string path, long size, string error)
        {
            Ensure();
            lock (gate)
            {
                foreach (WsDownload d in items)
                {
                    if (!d.Running || d.Id != id) continue;
                    d.Status = ok ? "ok" : "fail";
                    d.Path = path ?? "";
                    if (size > 0) d.Size = size;
                    d.Error = ok ? "" : Clean(error);
                    d.Time = DateTime.Now;
                    break;
                }
                Trim();
            }
            DropCtl(id);          // 线程到此结束，开关作废：Alive() 才能如实回答「还有没有它在跑」
            Save();
            Fire();
        }

        public static void Cancel(string id)
        {
            Ensure();
            lock (gate)
            {
                foreach (WsDownload d in items)
                {
                    if (d.Id != id || d.Status == "cancel") continue;
                    if (!d.Running && d.Status != "paused") continue;
                    d.Status = "cancel";
                    d.Time = DateTime.Now;
                    break;
                }
            }
            DropCtl(id);
            Save();
            Fire();
        }

        /// <summary>下载线程收到暂停后调这个：状态改「已暂停」，进度和分片都留着，等「继续」接着下。</summary>
        public static void Pause(string id)
        {
            Ensure();
            lock (gate)
            {
                foreach (WsDownload d in items)
                {
                    if (!d.Running || d.Id != id) continue;
                    d.Status = "paused";
                    d.Time = DateTime.Now;
                    break;
                }
            }
            DropCtl(id);
            Save();
            Fire();
        }

        /// <summary>卡死检测：记录一直显示「下载中」，但 120 秒没有进度（线程卡在网络上）。
        /// 把它收成「已中断」并叫停线程，免得暂停 / 取消按钮看着没反应（2026-11-30 用户反馈）。</summary>
        public static void Stall(string id, int seconds)
        {
            Ensure();
            RequestCancel(id);
            lock (gate)
            {
                foreach (WsDownload d in items)
                {
                    if (!d.Running || d.Id != id) continue;
                    d.Status = "fail";
                    d.Error = "下载卡住了（" + seconds + " 秒没有进度），点「重新下载」接着下";
                    d.Time = DateTime.Now;
                    break;
                }
            }
            DropCtl(id);
            Save();
            Fire();
        }

        public static void Remove(WsDownload d)
        {
            if (d == null) return;
            Ensure();
            lock (gate) { items.Remove(d); }
            Save();
            Fire();
        }

        private static void Trim()
        {
            if (items.Count <= MaxRecords) return;
            // 从尾部丢最旧的；运行中的绝不丢
            for (int i = items.Count - 1; i >= 0 && items.Count > MaxRecords; i--)
                if (!items[i].Running) items.RemoveAt(i);
        }

        private static void Fire()
        {
            Action h = Changed;
            if (h == null) return;
            try { h(); } catch { }
        }

        private static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\t", " ").Replace("\r", " ").Replace("\n", " ").Trim();
        }

        private static void Read()
        {
            string p = StorePath;
            if (!File.Exists(p)) return;
            string[] lines = File.ReadAllLines(p, Encoding.UTF8);
            lock (gate)
            {
                items.Clear();
                // 同一个 Id 的旧记录不该一条条堆着（12-02 用户反馈：失败的「异常」永远消不掉）。
                // tsv 是追加历史，装载时按 Id 只留时间最新的一条，其余当历史；位置按首次出现定。
                Dictionary<string, WsDownload> byId = new Dictionary<string, WsDownload>(StringComparer.Ordinal);
                List<string> order = new List<string>();
                foreach (string line in lines)
                {
                    if (line.Length == 0) continue;
                    string[] f = line.Split('\t');
                    if (f.Length < 6) continue;
                    WsDownload d = new WsDownload();
                    DateTime t;
                    if (DateTime.TryParse(f[0], out t)) d.Time = t;
                    d.Id = f[1];
                    d.Title = f[2];
                    d.Path = f[3];
                    long sz;
                    if (long.TryParse(f[4], out sz)) d.Size = sz;
                    d.Status = f[5];
                    d.Url = f.Length > 6 ? f[6] : "";
                    d.Error = f.Length > 7 ? f[7] : "";
                    // 上次没写完就退出了：不该继续显示「下载中」，改成失败并说明能接着续下
                    if (d.Status == "downloading") { d.Status = "fail"; d.Error = "上次没下完（程序退出或断网），点「重新下载」接着下"; }
                    if (d.Status == "queued") { d.Status = "fail"; d.Error = "上次还没轮到就退出了，点「重新下载」从头下"; }
                    d.Dir = d.Path.Length > 0 ? SafeDir(d.Path) : "";
                    WsDownload old;
                    if (byId.TryGetValue(d.Id, out old))
                    {
                        if (old.Time >= d.Time) continue;      // 已有更新的，这条是历史
                        byId[d.Id] = d;                        // 这条更新：换内容，位置不动
                    }
                    else
                    {
                        byId[d.Id] = d;
                        order.Add(d.Id);
                    }
                }
                foreach (string k in order) items.Add(byId[k]);
            }
        }

        private static string SafeDir(string file)
        {
            try { return Path.GetDirectoryName(file) ?? ""; } catch { return ""; }
        }

        private static void Save()
        {
            try
            {
                Directory.CreateDirectory(Core.LogDir);
                StringBuilder sb = new StringBuilder();
                lock (gate)
                {
                    foreach (WsDownload d in items)
                    {
                        // 运行中的也写：Status 落成 downloading，下次启动 Read() 会把它翻成
                        // 「上次没下完（程序退出或断网）」并给出「重新下载」入口，而不是凭空消失。
                        sb.AppendLine(string.Join("\t", new string[] {
                            d.Time.ToString("yyyy-MM-dd HH:mm:ss"),
                            Clean(d.Id), Clean(d.Title), Clean(d.Path),
                            d.Size.ToString(), Clean(d.Status), Clean(d.Url), Clean(d.Error)
                        }));
                    }
                }
                Core.WriteAllTextAtomic(StorePath, sb.ToString(), new UTF8Encoding(false));   // 断电也不会写坏成半截
            }
            catch (Exception ex) { Core.Log("WARN", "写下载记录失败: " + ex.Message); }
        }
    }
}
