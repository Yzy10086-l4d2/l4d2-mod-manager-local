using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace Installer
{
    // 压缩包里的一个 vpk 条目
    public class ArcEntry
    {
        public string Inner;
        public long Size;
        public string Crc;      // rar 的 CRC32；zip 及旧缓存里为空（判重时用得到）
    }

    // 列表里的一行：一个 mod，可能由多个 vpk 组成
    public class ModGroup
    {
        /// <summary>状态标记：空 / bad（缺件）/ upd（有更新）。扫库时算一次，绘制只读（2026-12-01）。</summary>
        public string Flag = "";
        public string Key;
        public string Name;
        public string Cat = "杂项";     // 大类：地图/人物/枪械/药品/杂项/喷漆（人工改过的会覆盖它）
        public string AutoCat = "";     // 识别出来的原始大类：人工改了分类还能改回来
        public string Sub = "其他";     // 细分：AWP / 一代 · 佐伊Zoey / 启示录系列
        public List<ModItem> Parts = new List<ModItem>();
        public long Size;
        public string Subject = "";      // 改了什么（取主体部件的识别结果）
        public string SubjectLevel = "";
        public string Evidence = "";     // 归组依据：包内资源 / 名称兜底 / 单文件

        /// <summary>
        /// 这个套装带的插件组件（要落到 bin\neko\plugins 的那套 DLL）。
        /// 绝大多数包是 null；只有「vpk 旁边还带 bin\neko\plugins」的包才有。
        /// </summary>
        public PluginPack Plugin;

        public bool IsSet { get { return Parts.Count > 1; } }

        public ModItem Main
        {
            get
            {
                foreach (ModItem it in Parts) if (it.Role == "主体") return it;
                return Parts.Count > 0 ? Parts[0] : null;
            }
        }

        public string Where { get { return Cat + " · " + Sub; } }

        /// <summary>
        /// 界面上显示的名字：选「VPK 文件名」= 磁盘上那个 vpk 的原名；选「包内标题」= addoninfo 的 AddonTitle。
        /// 注意 Name 在归组时已经被标题覆盖过（外观优先），所以「文件名」必须从 RelPath 取，
        /// 不能再退回 Name —— 那样两种模式会显示同一个名字，开关看起来像坏的。
        /// 只管显示和搜索 —— Key 是登记键，绝不能换显示值，否则开关和方案全对不上。
        /// </summary>
        public string Show
        {
            get
            {
                ModItem m = Main;
                // 工坊订阅在磁盘上没有「用户起的文件名」可言：有游戏内标题就用标题，没有就按订阅号显示，
                // 不拿 2157152704.vpk 冒充名字。
                if (m != null && m.FromWorkshop)
                {
                    string wt = (m.AddonTitle ?? "").Trim();
                    return wt.Length > 0 ? wt : Lang.S("工坊订阅") + " " + m.WorkshopId;
                }
                string file = m == null ? "" : System.IO.Path.GetFileNameWithoutExtension(m.RelPath ?? m.Name ?? "");
                if (file.Length == 0) file = Name ?? "";
                if (Core.Cfg == null || !Core.Cfg.NameByTitle) return file;
                string t = m == null ? "" : (m.AddonTitle ?? "").Trim();
                return t.Length > 0 ? t : file;
            }
        }
    }

    /// <summary>
    /// 把 U 盘上的东西整理成「一个 mod 一行」：
    /// 独立 vpk、压缩包里的 vpk，统一分类，再把同一个 mod 的多个 vpk 聚成一套。
    /// </summary>
    public static class Catalog
    {
        public const string CAT_MAP = "地图";
        public const string CAT_CHAR = "人物";
        public const string CAT_INFECTED = "僵尸";
        public const string CAT_GUN = "枪械";
        public const string CAT_MED = "药品";
        public const string CAT_MISC = "杂项";
        public const string CAT_SPRAY = "喷漆";
        public const string CAT_PLATFORM = "前置底座";   // 2026-12-02 用户定名：平台 → 前置底座

        // 大类的顺序只有一份：CatPrefs 里那份（方案树按它排）。
        // 内建六类永远在里面，用户新建的分类跟在后面，可以上下移。
        public static string[] Cats { get { return CatPrefs.CatsArray(); } }

        public static List<ModGroup> Groups = new List<ModGroup>();
        public static Dictionary<string, ModGroup> GroupByKey = new Dictionary<string, ModGroup>(StringComparer.OrdinalIgnoreCase);

        // ---------------------------------------------------------------- 压缩包

        static string _rarExe;
        public static string RarExe()
        {
            if (_rarExe != null) return _rarExe;
            List<string> cand = new List<string>();
            cand.Add(@"C://Program Files//WinRAR//Rar.exe");
            cand.Add(@"C://Program Files (x86)//WinRAR//Rar.exe");
            // 注册表里的 exe64 是 WinRAR.exe（图形版），拿它跑命令行会弹窗挂死 —— 只借它所在的目录
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WinRAR"))
                {
                    if (k != null)
                        foreach (string v in new string[] { "exe64", "exe32" })
                        {
                            object o = k.GetValue(v);
                            if (o == null) continue;
                            string d = Path.GetDirectoryName(o.ToString());
                            if (!string.IsNullOrEmpty(d)) cand.Add(Path.Combine(d, "Rar.exe"));
                        }
                }
            }
            catch { }
            try { if (Core.UsbRoot != null) cand.Add(Path.Combine(Core.UsbRoot, @"_装机工具\Rar.exe")); } catch { }

            foreach (string c in cand)
            {
                try
                {
                    if (string.IsNullOrEmpty(c)) continue;
                    if (!string.Equals(Path.GetFileName(c), "Rar.exe", StringComparison.OrdinalIgnoreCase)) continue;
                    if (File.Exists(c)) { _rarExe = c; return c; }
                }
                catch { }
            }
            _rarExe = "";
            return "";
        }

        static string _tarExe;
        /// <summary>
        /// Windows 自带的 bsdtar（Win10 1803 起）。Rar.exe 不认 7z，只有它能读出 7z 的目录表，
        /// 用来列包里的 vpk。解压仍走 WinRAR（见 WinRarExe），因为 bsdtar 对 LZMA 支持不全。
        /// </summary>
        public static string TarExe()
        {
            if (_tarExe != null) return _tarExe;
            List<string> cand = new List<string>();
            try
            {
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (!string.IsNullOrEmpty(win)) cand.Add(Path.Combine(win, "System32\\tar.exe"));
            }
            catch { }
            cand.Add(@"C:\Windows\System32\tar.exe");
            foreach (string c in cand)
            {
                try { if (File.Exists(c)) { _tarExe = c; return c; } } catch { }
            }
            _tarExe = "";
            return "";
        }

        static string _winRarExe;
        /// <summary>图形版 WinRAR.exe：7z 只有它解得动（Rar.exe 只处理 rar）。</summary>
        public static string WinRarExe()
        {
            if (_winRarExe != null) return _winRarExe;
            string rar = RarExe();
            if (rar.Length > 0)
            {
                try
                {
                    string w = Path.Combine(Path.GetDirectoryName(rar), "WinRAR.exe");
                    if (File.Exists(w)) { _winRarExe = w; return w; }
                }
                catch { }
            }
            _winRarExe = "";
            return "";
        }

        public static bool IsArchive(string path)
        {
            string e = Path.GetExtension(path).ToLowerInvariant();
            return e == ".rar" || e == ".zip" || e == ".7z";
        }

        /// <summary>
        /// 从压缩包里只取出一个条目写到 dst：不整包解压，也不动盘上的包。
        /// 安装、识别、判重都走这一份实现 —— 以前 Work 里有一份，7z 补识别时不能各写各的。
        /// zip 走 .NET；rar 走 Rar.exe；7z 只有图形版 WinRAR.exe 认（Rar.exe 只处理 rar）。
        /// </summary>
        public static bool ExtractEntryTo(string arc, string inner, string dst, out string why)
        {
            why = null;
            if (string.IsNullOrEmpty(arc) || !File.Exists(arc)) { why = "压缩包不存在"; return false; }
            if (string.IsNullOrEmpty(inner)) { why = "包内路径为空"; return false; }
            if (inner.IndexOf('*') >= 0 || inner.IndexOf('?') >= 0) { why = "文件名带通配符，暂不支持"; return false; }

            if (Path.GetExtension(arc).ToLowerInvariant() == ".zip")
            {
                try
                {
                    using (System.IO.Compression.ZipArchive za = System.IO.Compression.ZipFile.OpenRead(arc))
                    {
                        System.IO.Compression.ZipArchiveEntry e = za.GetEntry(inner.Replace('\\', '/'));
                        if (e == null) { why = "包里找不到 " + inner; return false; }
                        // 先写到同目录的 .part，完整解出来才换名：解到一半失败不会在 addons 里留半截 vpk
                        string part = Core.TempPathFor(dst);
                        try
                        {
                            using (Stream src = e.Open())
                            using (FileStream fs = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
                                src.CopyTo(fs, 1 << 20);
                            Core.Swap(part, dst);
                        }
                        catch
                        {
                            try { if (File.Exists(part)) File.Delete(part); } catch { }
                            throw;
                        }
                    }
                    return true;
                }
                catch (Exception ex) { why = ex.Message; return false; }
            }

            // 7z 只有图形版 WinRAR.exe 认（Rar.exe 只处理 rar），其余都走 Rar.exe
            bool is7z = string.Equals(Path.GetExtension(arc), ".7z", StringComparison.OrdinalIgnoreCase);
            string rar = is7z ? WinRarExe() : RarExe();
            if (rar.Length == 0)
            {
                why = is7z ? "找不到 WinRAR（WinRAR.exe），7z 解不开" : "找不到 WinRAR（Rar.exe）";
                return false;
            }
            // 暂存目录建在目标同一个卷上：最后一步是纯改名，不是跨盘复制，失败不会留半截文件
            string dstDir = Path.GetDirectoryName(dst);
            if (!string.IsNullOrEmpty(dstDir) && !Directory.Exists(dstDir)) Directory.CreateDirectory(dstDir);
            string stage = Path.Combine(string.IsNullOrEmpty(dstDir) ? Path.GetTempPath() : dstDir,
                                        "~l4d2-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                Directory.CreateDirectory(stage);
                ProcessStartInfo psi = new ProcessStartInfo(rar, "e -y -idq \"" + arc + "\" \"" + inner + "\" \"" + stage + "\\\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                using (Process p = Process.Start(psi))
                {
                    if (!p.WaitForExit(300000)) { try { p.Kill(); } catch { } why = "解压超时"; return false; }
                    if (p.ExitCode != 0) { why = "WinRAR 返回 " + p.ExitCode; return false; }
                }
                string got = Path.Combine(stage, Path.GetFileName(inner));
                if (!File.Exists(got)) { why = "没解出文件"; return false; }
                Core.Swap(got, dst);
                return true;
            }
            catch (Exception ex) { why = ex.Message; return false; }
            finally { try { Directory.Delete(stage, true); } catch { } }
        }

        /// <summary>
        /// 把用户给的 vpk 或压缩包（zip / rar / 7z）里的 vpk 复制进 addons。
        /// 只负责「搬进游戏」，不归位、不判断类别 —— 归位交给下一轮扫描。
        /// 同名文件已存在就跳过（不覆盖，免得把已经装好的替换掉）。
        /// </summary>
        public static string ImportTo(string[] files, string addonsDir, out int added, out int skipped, out List<string> errors)
        {
            added = 0; skipped = 0; errors = new List<string>();
            if (files == null || files.Length == 0) return "没选文件";
            try { Directory.CreateDirectory(addonsDir); }
            catch (Exception ex) { errors.Add("addons 目录建不出来: " + ex.Message); return "失败"; }

            foreach (string f in files)
            {
                if (string.IsNullOrEmpty(f) || !File.Exists(f)) { errors.Add("找不到: " + f); continue; }
                string ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext == ".vpk")
                {
                    string one = Path.Combine(addonsDir, Path.GetFileName(f));
                    if (File.Exists(one)) { skipped++; continue; }
                    try { File.Copy(f, one, false); added++; }
                    catch (Exception ex) { errors.Add(Path.GetFileName(f) + ": " + ex.Message); }
                    continue;
                }
                if (ext != ".zip" && ext != ".rar" && ext != ".7z") { skipped++; errors.Add(Path.GetFileName(f) + "：不是 vpk / zip / rar / 7z"); continue; }

                string err;
                List<ArcEntry> list = ListArchive(f, out err);
                if (!string.IsNullOrEmpty(err)) { errors.Add(Path.GetFileName(f) + ": " + err); continue; }
                if (list.Count == 0) { errors.Add(Path.GetFileName(f) + "：包里没有 vpk"); continue; }
                foreach (ArcEntry e in list)
                {
                    string dst = Path.Combine(addonsDir, Path.GetFileName(e.Inner));
                    if (File.Exists(dst)) { skipped++; continue; }
                    string why;
                    if (ExtractEntryTo(f, e.Inner, dst, out why)) added++;
                    else errors.Add(Path.GetFileName(f) + " → " + Path.GetFileName(e.Inner) + ": " + why);
                }
            }

            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append("导入 " + added + " 个");
            if (skipped > 0) sb.Append("，跳过 " + skipped + " 个（已存在）");
            if (errors.Count > 0) sb.Append("，失败 " + errors.Count + " 个");
            sb.Append("。");
            if (errors.Count > 0) sb.Append("\r\n\r\n" + string.Join("\r\n", errors.ToArray(), 0, Math.Min(errors.Count, 6)));
            return sb.ToString();
        }

        /// <summary>列出压缩包里的 vpk（带原始大小）。zip 走 .NET，rar 走 WinRAR 命令行。</summary>
        public static List<ArcEntry> ListArchive(string arcPath, out string err)
        {
            err = null;
            List<ArcEntry> list = new List<ArcEntry>();
            string ext = Path.GetExtension(arcPath).ToLowerInvariant();
            if (ext == ".zip")
            {
                try
                {
                    using (System.IO.Compression.ZipArchive za = System.IO.Compression.ZipFile.OpenRead(arcPath))
                        foreach (System.IO.Compression.ZipArchiveEntry e in za.Entries)
                            if (e.FullName.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase))
                                list.Add(new ArcEntry { Inner = e.FullName.Replace('/', '\\'), Size = e.Length });
                }
                catch (Exception ex) { err = ex.Message; }
                return list;
            }
            if (ext == ".7z") return ListArchive7z(arcPath, out err);

            string rar = RarExe();
            if (rar.Length == 0) { err = "找不到 WinRAR（Rar.exe）"; return list; }
            string text;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(rar, "vt -idc \"" + arcPath + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                try { psi.StandardOutputEncoding = Encoding.GetEncoding(936); } catch { }   // WinRAR 输出是 GBK
                using (Process p = Process.Start(psi))
                {
                    // stderr 必须一起读掉：WinRAR 对某些包会刷一堆警告，缓冲满了两个进程一起卡死
                    string devNull = null;
                    System.Threading.Thread th = new System.Threading.Thread(delegate()
                    {
                        try { devNull = p.StandardError.ReadToEnd(); } catch { }
                    });
                    th.IsBackground = true;
                    th.Start();
                    text = p.StandardOutput.ReadToEnd();
                    if (!p.WaitForExit(30000)) { try { p.Kill(); } catch { } }
                    th.Join(2000);
                }
            }
            catch (Exception ex) { err = ex.Message; return list; }

            // vt 的字段名跟 WinRAR 语言走：中文版「名称/大小」，英文版 Name/Size
            string curName = null;
            ArcEntry last = null;      // CRC32 在 大小 之后才出现，先记着刚加的那条
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.TrimEnd('\r').Trim();
                string name = Field(line, "名称:", "Name:");
                // 每条记录一开头就把 last 断掉：不然紧跟在 vpk 后面的 jpg 会把它的 CRC 写进 vpk 那条
                if (name != null) { curName = name; last = null; continue; }
                string crc = Field(line, "CRC32:", "CRC32:");
                if (crc != null) { if (last != null) last.Crc = crc; continue; }
                string size = Field(line, "大小:", "Size:");
                if (size != null && curName != null)
                {
                    if (curName.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase))
                    {
                        long n = 0;
                        long.TryParse(size, out n);
                        last = new ArcEntry { Inner = curName.Replace('/', '\\'), Size = n };
                        list.Add(last);
                    }
                    curName = null;
                }
            }
            if (list.Count == 0 && err == null) err = "包里没有 vpk";
            return list;
        }

        /// <summary>跑一个外部命令收 stdout（WinRAR 输出是 936 代码页）。stderr 必须读掉，否则缓冲满了双方卡死。</summary>
        internal static string RunTool(string exe, string args, out string err)
        {
            err = null;
            string text = null;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                try { psi.StandardOutputEncoding = Encoding.GetEncoding(936); } catch { }
                using (Process p = Process.Start(psi))
                {
                    string junk = null;
                    System.Threading.Thread th = new System.Threading.Thread(delegate()
                    {
                        try { junk = p.StandardError.ReadToEnd(); } catch { }
                    });
                    th.IsBackground = true;
                    th.Start();
                    text = p.StandardOutput.ReadToEnd();
                    if (!p.WaitForExit(60000)) { try { p.Kill(); } catch { } }
                    th.Join(2000);
                }
            }
            catch (Exception ex) { err = ex.Message; return null; }
            return text;
        }

        /// <summary>
        /// 列出压缩包里的**全部文件**（不限 vpk）。插件包要认 bin\neko\plugins 那棵树，
        /// 只列 vpk 的 ListArchive 不够用。zip 读目录表；rar 走 Rar.exe vt；7z 不支持。
        /// </summary>
        public static List<ArcEntry> ListArchiveFiles(string arcPath, out string err)
        {
            err = null;
            List<ArcEntry> list = new List<ArcEntry>();
            string ext = Path.GetExtension(arcPath).ToLowerInvariant();
            if (ext == ".zip")
            {
                try
                {
                    using (System.IO.Compression.ZipArchive za = System.IO.Compression.ZipFile.OpenRead(arcPath))
                        foreach (System.IO.Compression.ZipArchiveEntry e in za.Entries)
                        {
                            if (e.FullName.EndsWith("/")) continue;
                            list.Add(new ArcEntry { Inner = e.FullName.Replace('/', '\\'), Size = e.Length });
                        }
                }
                catch (Exception ex) { err = ex.Message; }
                return list;
            }
            if (ext == ".7z")
            {
                // 7z 只有图形版 WinRAR 解得动，逐个条目取会弹窗、几十个文件要开几十次，先不做
                err = "7z 里的插件包暂不支持";
                return list;
            }
            if (ext != ".rar") { err = "不认识的压缩包格式"; return list; }

            string rar = RarExe();
            if (rar.Length == 0) { err = "找不到 WinRAR（Rar.exe）"; return list; }
            string text = RunTool(rar, "vt -idc \"" + arcPath + "\"", out err);
            if (text == null) return list;
            string curName = null;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.TrimEnd('\r').Trim();
                string name = Field(line, "名称:", "Name:");
                if (name != null) { curName = name; continue; }
                string size = Field(line, "大小:", "Size:");
                if (size != null && curName != null)
                {
                    long n = 0;
                    long.TryParse(size, out n);
                    list.Add(new ArcEntry { Inner = curName.Replace('/', '\\'), Size = n });
                    curName = null;
                }
            }
            return list;
        }

        // ---------- 压缩包里有没有按游戏根摆的插件树（bin\neko\plugins） ----------
        // rar 要调 Rar.exe 列目录，一百多个包每次启动列一遍太慢；按「大小|修改时间」记一版结论，
        // 只有新包 / 改过的包才真去读一次。
        static Dictionary<string, string> _plugCache;
        static bool _plugCacheDirty;
        static string PlugCachePath { get { return Path.Combine(Core.LogDir, "archive-plugins-v1.tsv"); } }

        static void LoadPlugCache()
        {
            if (_plugCache != null) return;
            _plugCache = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                if (File.Exists(PlugCachePath))
                    foreach (string raw in File.ReadAllLines(PlugCachePath))
                    {
                        string[] p = raw.Split('\t');
                        if (p.Length >= 2 && p[0].Length > 0) _plugCache[p[0]] = p[1];
                    }
            }
            catch { }
        }

        static void SavePlugCache()
        {
            if (_plugCache == null || !_plugCacheDirty) return;
            try
            {
                StringBuilder sb = new StringBuilder();
                foreach (KeyValuePair<string, string> kv in _plugCache) sb.AppendLine(kv.Key + "\t" + kv.Value);
                Core.WriteAllTextAtomic(PlugCachePath, sb.ToString(), new UTF8Encoding(false));
                _plugCacheDirty = false;
            }
            catch { }
        }

        /// <summary>这个压缩包里有没有 bin\neko\plugins。结论落盘缓存，命中时不开包。</summary>
        public static bool ArchiveHasPlugins(string arcPath)
        {
            string sig = ArcSig(arcPath);
            LoadPlugCache();
            string v;
            if (_plugCache.TryGetValue(sig, out v)) return v == "1";
            bool has = false;
            try
            {
                string err;
                foreach (ArcEntry e in ListArchiveFiles(arcPath, out err))
                {
                    string p = e.Inner.Replace('/', '\\');
                    if (p.IndexOf(PluginKit.Anchor, StringComparison.OrdinalIgnoreCase) >= 0) { has = true; break; }
                }
            }
            catch { }
            _plugCache[sig] = has ? "1" : "0";
            _plugCacheDirty = true;
            SavePlugCache();
            return has;
        }

        /// <summary>
        /// 7z 的目录表：Rar.exe 不认这个格式，用系统自带的 tar.exe 读。
        /// 输出照系统代码页走（中文机是 GBK），必须按 936 解，否则中文名全变问号。
        /// </summary>
        static List<ArcEntry> ListArchive7z(string arcPath, out string err)
        {
            err = null;
            List<ArcEntry> list = new List<ArcEntry>();
            string tar = TarExe();
            if (tar.Length == 0) { err = "找不到 tar.exe（需要 Win10 1803 以上），7z 读不了"; return list; }
            string text;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(tar, "-tvf \"" + arcPath + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                try { psi.StandardOutputEncoding = Encoding.GetEncoding(936); } catch { }
                using (Process p = Process.Start(psi))
                {
                    // stderr 一起读掉，不然缓冲区满了两个进程互相等
                    string devNull = null;
                    System.Threading.Thread th = new System.Threading.Thread(delegate()
                    {
                        try { devNull = p.StandardError.ReadToEnd(); } catch { }
                    });
                    th.IsBackground = true;
                    th.Start();
                    text = p.StandardOutput.ReadToEnd();
                    if (!p.WaitForExit(60000)) { try { p.Kill(); } catch { } }
                    th.Join(2000);
                }
            }
            catch (Exception ex) { err = ex.Message; return list; }

            // 每行形如：-rw-rw-rw- 0 0 0 165109710 9月 17 20:47 名字.vpk
            // 前 5 段固定（权限/链接/属主/属组/大小），之后是日期（中文英文都是 3 段），再往后是文件名
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.TrimEnd('\r').Trim();
                if (line.Length == 0) continue;
                string[] p = line.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length < 8) continue;
                long size = 0;
                if (!long.TryParse(p[4], out size)) continue;
                string name = p.Length > 8 ? string.Join(" ", p, 8, p.Length - 8) : p[p.Length - 1];
                // 日期不吃 3 段时（ISO 那种）会多啃掉文件名的头一个字，退回最后一段再试
                if (!name.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase))
                {
                    string alt = p[p.Length - 1];
                    if (alt.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase)) name = alt;
                    else continue;
                }
                list.Add(new ArcEntry { Inner = name.Replace('/', '\\'), Size = size });
            }
            if (list.Count == 0 && err == null) err = "包里没有 vpk";
            return list;
        }

        private static string Field(string line, string cn, string en)
        {
            if (line.StartsWith(cn, StringComparison.Ordinal)) return line.Substring(cn.Length).Trim();
            if (line.StartsWith(en, StringComparison.OrdinalIgnoreCase)) return line.Substring(en.Length).Trim();
            return null;
        }

        /// <summary>压缩包清单缓存：容器大小+时间没变就不重复调 Rar.exe。</summary>
        static Dictionary<string, List<ArcEntry>> _arcCache;
        static bool _arcCacheDirty = false;       // 有新清单才落盘
        static string CachePath { get { return Path.Combine(Core.LogDir, "archive-cache-v1.tsv"); } }

        static void LoadArcCache()
        {
            if (_arcCache != null) return;
            _arcCache = new Dictionary<string, List<ArcEntry>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(CachePath)) return;
                foreach (string raw in File.ReadAllLines(CachePath, Encoding.UTF8))
                {
                    string line = raw.TrimEnd('\r');
                    if (line.Length == 0) continue;
                    string[] p = line.Split('\t');
                    if (p.Length < 4) continue;
                    string sig = p[1] + "|" + p[2];
                    List<ArcEntry> l;
                    if (!_arcCache.TryGetValue(sig, out l)) { l = new List<ArcEntry>(); _arcCache[sig] = l; }
                    long n = 0; long.TryParse(p[3], out n);
                    l.Add(new ArcEntry { Inner = p[0], Size = n });
                }
            }
            catch { }
        }

        static void SaveArcCache()
        {
            if (!_arcCacheDirty) return;           // 没变化不重写
            _arcCacheDirty = false;
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                StringBuilder sb = new StringBuilder();
                foreach (KeyValuePair<string, List<ArcEntry>> kv in _arcCache)
                {
                    string[] sig = kv.Key.Split('|');
                    foreach (ArcEntry e in kv.Value)
                        sb.Append(e.Inner).Append('\t').Append(sig[0]).Append('\t').Append(sig.Length > 1 ? sig[1] : "0").Append('\t').Append(e.Size).Append("\r\n");
                }
                // 先写临时文件再整体换名：写到一半被强退/断电不会留一个截断的缓存，
                // 也不会出现「旧的删了新的还没到」的空窗（原来中间还有一步 Delete）
                Core.WriteAllTextAtomic(CachePath, sb.ToString(), new UTF8Encoding(false));
            }
            catch { }
            Core.Log("INFO", "压缩包缓存落盘: " + sw.ElapsedMilliseconds + " ms，" + _arcCache.Count + " 包");
        }

        static List<ArcEntry> ListArchiveCached(string arcPath, out bool hit)
        {
            hit = false;
            LoadArcCache();
            string sig;
            try
            {
                FileInfo fi = new FileInfo(arcPath);
                sig = fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
            }
            catch { sig = "0|0"; }
            List<ArcEntry> l;
            if (_arcCache.TryGetValue(sig, out l)) { hit = true; return l; }
            string err;
            l = ListArchive(arcPath, out err);
            if (err != null) Core.Log("WARN", "读压缩包失败 " + Path.GetFileName(arcPath) + ": " + err);
            if (l.Count > 0 || err == null) { _arcCache[sig] = l; _arcCacheDirty = true; }
            return l;
        }

        // ---------------------------------------------------------------- 扫描

        // ---------- 压缩包内容分类缓存（rar 只能靠 Rar.exe 流式读前缀，很慢，必须缓存） ----------
        static Dictionary<string, string> _arcContent;                 // key = rel|inner|size|ticks -> "cat|sub"
        static readonly Dictionary<string, string> _arcSigCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // 7z 补上内容识别（v2.45）时同样不升版本：v1 里 7z 存的是「读不出」的空结论，
        // 在 LoadArcContent 里按 key 丢掉即可；rar 的结论仍然有效，不能跟着一起作废。
        // v2：分类规则改了（一把枪的 HUD 图标不再算整套界面），旧结论要整体作废重算。
        static string ArcContentPath { get { return Path.Combine(Core.LogDir, "archive-content-v2.tsv"); } }

        static string ArcSig(string fullPath)
        {
            string v;
            if (_arcSigCache.TryGetValue(fullPath, out v)) return v;
            try
            {
                FileInfo fi = new FileInfo(fullPath);
                v = fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
            }
            catch { v = "0|0"; }
            _arcSigCache[fullPath] = v;
            return v;
        }

        static string ArcKey(string fullPath, string inner)
        {
            return RelOf(fullPath) + "|" + inner + "|" + ArcSig(fullPath);
        }

        static void LoadArcContent()
        {
            if (_arcContent != null) return;
            _arcContent = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(ArcContentPath)) return;
                foreach (string raw in File.ReadAllLines(ArcContentPath, Encoding.UTF8))
                {
                    string[] p = raw.TrimEnd((char)13).Split((char)9);
                    if (p.Length < 4) continue;
                    // 同上：7z 以前一律记成「读不出」（值是 "|"），现在能读了，这些作废；读到过结论的留着
                    if (p[0].EndsWith(".7z", StringComparison.OrdinalIgnoreCase) && p[3] == "|") continue;
                    _arcContent[p[0] + "|" + p[1] + "|" + p[2]] = p[3];
                }
            }
            catch { }
        }

        public static void SaveArcContent()
        {
            try
            {
                if (_arcContent == null) return;
                StringBuilder sb = new StringBuilder();
                foreach (KeyValuePair<string, string> kv in _arcContent)
                {
                    string[] k = kv.Key.Split('|');
                    if (k.Length < 4) continue;
                    int n = k.Length;
                    string ticks = k[n - 1];
                    string size = k[n - 2];
                    string rel = k[0];
                    string inner = string.Join("|", k, 1, n - 3);
                    sb.Append(rel).Append((char)9).Append(inner).Append((char)9).Append(size).Append('|').Append(ticks).Append((char)9).Append(kv.Value).Append(Environment.NewLine);
                }
                Core.WriteAllTextAtomic(ArcContentPath, sb.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }

        static bool TryArcContent(string fullPath, string inner, out string cat, out string sub)
        {
            cat = ""; sub = "";
            LoadArcContent();
            string v;
            if (!_arcContent.TryGetValue(ArcKey(fullPath, inner), out v)) return false;
            int bar = v.IndexOf('|');
            if (bar <= 0) return false;
            cat = v.Substring(0, bar);
            sub = v.Substring(bar + 1);
            return cat.Length > 0;
        }

        /// <summary>把所有还没缓存的 rar / 7z 逐个探一遍（只读前几百 KB 的目录表）。返回新识别成功的数量。</summary>
        public static int ProbeArchives(Action<string> progress)
        {
            LoadArcContent();
            int done = 0;
            try
            {
                foreach (string dir in Directory.GetDirectories(Core.ModRoot))
                {
                    foreach (string arc in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                    {
                        // rar / 7z 都要探；zip 在扫描时已经读过目录表，这里不重复解
                        if (!IsArchive(arc) || arc.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                        string rel = RelOf(arc);
                        string sig = ArcSig(arc);
                        bool hit;
                        List<ArcEntry> list = ListArchiveCached(arc, out hit);
                        foreach (ArcEntry e in list)
                        {
                            string key = rel + "|" + e.Inner + "|" + sig;
                            if (_arcContent.ContainsKey(key)) continue;
                            if (progress != null) progress("识别 " + Path.GetFileName(arc) + " → " + Path.GetFileName(e.Inner));
                            string c, s;
                            if (ModIdentify.ClassifyByContentArchive(arc, e.Inner, out c, out s))
                                _arcContent[key] = c + "|" + s;
                            else
                                _arcContent[key] = "|";
                            done++;
                        }
                    }
                }
            }
            catch { }
            SaveArcContent();
            return done;
        }

        public static void ScanMods()
        {
            Core.ModList.Clear();
            Core.ByRel.Clear();
            Core.DirCount.Clear();
            Groups.Clear();
            GroupByKey.Clear();
            try
            {
                Stopwatch sw = Stopwatch.StartNew();
                List<string> vpkFiles = new List<string>();
                List<string> arcs = new List<string>();

                // 1) 主库：老结构 <库根>\游戏内容\求生之路2各项MOD\addons*（U 盘布局）
                if (Core.IsLocal)
                {
                    // 本地模式只认游戏根目录：主库、附加目录都不参与，避免把 U 盘上的东西混进来
                    Core.Log("INFO", "本地模式：只扫游戏目录 addons，不扫主库和附加目录");
                }
                else
                {
                    if (Directory.Exists(Core.ModRoot))
                    {
                        // 库根下的目录全都翻，不再只认 addons 前缀：
                        // 按自己的习惯命名（skeeto素材、新地图…）也能被认到。
                        // 唯一的例外是程序自己那一摊（扩展平台：安装包 / 日志 / 源码），
                        // 里面的 vpk 是平台 payload，不是库里的 MOD。
                        // 主库根目录直接平铺的文件也要认：用户选盘后经常直接指到一个装 vpk 的文件夹
                        foreach (string f in Directory.GetFiles(Core.ModRoot, "*.vpk", SearchOption.TopDirectoryOnly))
                            vpkFiles.Add(f);
                        foreach (string f in Directory.GetFiles(Core.ModRoot, "*", SearchOption.TopDirectoryOnly))
                            if (IsArchive(f)) arcs.Add(f);

                        int scanned = 0;
                        foreach (string dir in Directory.GetDirectories(Core.ModRoot))
                        {
                            if (IsSelfDir(dir)) continue;
                            CollectDir(dir, vpkFiles, arcs);
                            scanned++;
                        }
                        Core.Log("INFO", "扫库: 主库 " + Core.ModRoot + " 根目录文件 + " + scanned + " 个子目录（程序目录已跳过）");
                    }
                    else Core.Log("WARN", "MOD 主库不存在: " + Core.ModRoot + "（本地模式请在设置里指对游戏目录）");

                }

                // 2) 自设的库文件夹：只在便携版扫。本地版的设计是「只看游戏 addons」，
                //    不读 U 盘库（要归类库里的包，用独立的归类采集工具）。
                if (!Core.IsLocal)
                    foreach (string d in Core.Cfg.ModDirs) CollectDir(d, vpkFiles, arcs);

                // 附加库目录允许和主库重叠（只挡了完全相同的路径），同一个文件会被收两遍、
                // 列表里多出一条同名项。这里按完整路径去重，收两遍也只算一次。
                vpkFiles = DedupPaths(vpkFiles, "vpk");
                arcs = DedupPaths(arcs, "压缩包");

                foreach (string f in vpkFiles) AddVpk(f);

                int arcHit = 0, arcMiss = 0;
                foreach (string a in arcs)
                {
                    bool hit;
                    List<ArcEntry> list = ListArchiveCached(a, out hit);
                    if (hit) arcHit++; else arcMiss++;
                    string rel = RelOf(a);
                    foreach (ArcEntry e in list)
                    {
                        ModItem it = new ModItem();
                        it.Name = Path.GetFileName(e.Inner);
                        it.Container = rel;
                        it.Inner = e.Inner;
                        it.RelPath = rel + "\\" + e.Inner;
                        it.FullPath = a;
                        it.Size = e.Size;
                        it.Category = Path.GetFileName(Path.GetDirectoryName(a));   // 兼容旧字段
                        it.Key = "#arc#" + rel + "#" + e.Inner;
                        Classify(it);
                        // 压缩包里的 vpk 也要认一遍：以前只认散装的，人物/喷漆全被漏掉
                        ModIdentify.Result ir = ModIdentify.AnalyzeArchiveCached(it.RelPath, a, e.Inner);
                        it.Subject = ir.Subject;
                        it.SubjectLevel = ir.Level;
                        it.SubjectKey = ir.Key;
                        it.Kinds = ir.Kinds;
                        it.Only1P = ir.Only1P;
                        it.AnimOnly = ir.AnimOnly;
                        it.Entries = ir.Entries;
                        it.AssetPaths = ir.Assets;
                        it.AddonTitle = ir.Title;
                        it.AddonAuthor = ir.Author;
                        RefineBySubject(it);
                        Add(it);
                    }
                }

                // 3) 游戏目录里已装的 vpk：也认出来进列表（FromGame 标记，安装时不再复制）
                int gameN = ScanGameAddons(sw);

                // 4) Steam 创意工坊订阅：只读进树。开关写 addonlist，工坊目录一个字节都不碰。
                int wsN = ScanWorkshop(sw);

                Core.Log("OK", "扫库: 独立 vpk " + vpkFiles.Count + " 个, 压缩包 " + arcs.Count + " 个（缓存命中 " + arcHit + "/" + (arcHit + arcMiss) + "），游戏目录 " + gameN + " 个" + (wsN > 0 ? "，工坊订阅 " + wsN + " 个" : "") + "，共 " + Core.ModList.Count + " 个 vpk，" + sw.ElapsedMilliseconds + " ms");
            }
            catch (Exception ex) { Core.Log("FAIL", "扫 MOD 出错: " + ex.Message); }
            ModIdentify.SaveCache();
            SaveArcCache();
        }

        /// <summary>按完整路径去重（不区分大小写）。附加库和主库重叠时，同一个文件只会留一条。</summary>
        static List<string> DedupPaths(List<string> list, string what)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> one = new List<string>(list.Count);
            foreach (string p in list)
            {
                string k;
                try { k = Path.GetFullPath(p); } catch { k = p; }
                if (seen.Add(k)) one.Add(p);
            }
            if (one.Count != list.Count)
                Core.Log("INFO", "扫库：" + what + " 去掉 " + (list.Count - one.Count) + " 个重复路径（附加库和主库重叠了）");
            return one;
        }

        /// <summary>是不是程序自己的目录（扩展平台：安装包、日志、源码都在这儿）。</summary>
        static bool IsSelfDir(string dir)
        {
            try
            {
                string a = Path.GetFullPath(dir).TrimEnd('\\');
                // 程序自己那一摊（配置/日志/源码），以及组件包目录：这两处的 vpk 是平台自带的，
                // 不是用户的 MOD。组件包放在库里时（游戏内容\...\扩展平台）以前会被当成 MOD 列出来。
                foreach (string self in new string[] { Core.PkgDir, Core.PkgRoot })
                {
                    if (string.IsNullOrEmpty(self)) continue;
                    string b = Path.GetFullPath(self).TrimEnd('\\');
                    if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
                    if (a.StartsWith(b + "\\", StringComparison.OrdinalIgnoreCase)) return true;
                }
                return false;
            }
            catch { return false; }
        }

        /// <summary>把一个目录树里的 vpk / 压缩包都收进候选（主库和自设库目录共用）。</summary>
        static void CollectDir(string root, List<string> vpkFiles, List<string> arcs)
        {
            try
            {
                if (root == null || root.Trim().Length == 0 || !Directory.Exists(root))
                {
                    if (root != null && root.Trim().Length > 0) Core.Log("WARN", "库目录不存在，跳过: " + root);
                    return;
                }
                foreach (string f in Directory.GetFiles(root, "*.vpk", SearchOption.AllDirectories)) vpkFiles.Add(f);
                foreach (string f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                    if (IsArchive(f)) arcs.Add(f);
            }
            catch (Exception ex) { Core.Log("WARN", "扫不了目录 " + root + ": " + ex.Message); }
        }

        /// <summary>
        /// 游戏目录里已装的 vpk：addonlist.txt 里登记的 + 手动丢进 addons 根目录的。
        /// 官方文件（pak01_dir.vpk / dlc1_*.vpk 这些）按名字排除，绝不能当成 MOD 列出来。
        /// 标 FromGame：装的时候不用复制（文件本来就在），删除的时候也不许动。
        /// </summary>
        static int ScanGameAddons(Stopwatch sw)
        {
            string addons = Core.GameAddonsDir();
            if (addons == null) return 0;

            // addonlist 登记的（游戏认识、能开关的）
            // 顺手把每条的开关状态留下来：文件在 addons 里只说明「装过」，开没开还得看 addonlist 的 1/0
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, bool> addonState = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            try
            {
                addonState = AddonList.Read(Core.Cfg.GameRoot);
                foreach (KeyValuePair<string, bool> kv in addonState)
                    if (kv.Key.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(addons, kv.Key)))
                        names.Add(kv.Key);
            }
            catch { }

            // 手动丢进去、还没登记的：addons 根目录下的 vpk，排除官方文件名
            try
            {
                foreach (string f in Directory.GetFiles(addons, "*.vpk", SearchOption.TopDirectoryOnly))
                {
                    string n = Path.GetFileName(f);
                    if (IsOfficialAddonName(n)) continue;
                    names.Add(n);
                }
            }
            catch { }

            // U 盘模式：库里已经有同名同大小的一份 → 游戏目录这份就是「已装」，合并进库条目、不再重复列
            // 压缩包里的条目（zip/rar/7z）也算：它们的 Name 是包内文件名、Size 是包内原始大小，
            // 判定口径和散装 vpk 完全一样。以前把它们排除在外，导致从包里装的 MOD 在游戏里是一条
            // 「仅游戏内」、在库里还是一条「未装」，同一个 MOD 分裂成两条互相矛盾记录。
            Dictionary<string, List<ModItem>> libByName = null;
            if (!Core.IsLocal)
            {
                libByName = new Dictionary<string, List<ModItem>>(StringComparer.OrdinalIgnoreCase);
                foreach (ModItem m in Core.ModList)
                {
                    if (m.FromGame) continue;   // 只跳过游戏目录自己那份，别把自己跟自己配对
                    List<ModItem> l;
                    if (!libByName.TryGetValue(m.Name, out l)) { l = new List<ModItem>(); libByName[m.Name] = l; }
                    l.Add(m);
                }
            }
            int merged = 0;

            // idmap 里有「工坊 ID → 落盘文件名」：扫游戏目录时反查一下，给条目标上 WorkshopId。
            // 配套归主（MergeCompanions）和「本机是否已有」都靠它，以前这个字段在游戏目录条目上一直是空的。
            Dictionary<string, string> wsByFile = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (Workshop.DownloadRec rec in Workshop.LoadIndex())
                    if (rec != null && !string.IsNullOrEmpty(rec.File) && rec.DeletedAt == 0) wsByFile[rec.File] = rec.Id;
            }
            catch { }

            int n2 = 0;
            foreach (string key in names)
            {
                string f = Path.Combine(addons, key);
                if (!File.Exists(f)) continue;
                ModItem it = new ModItem();
                it.Name = key;
                it.FullPath = f;
                it.RelPath = "@游戏\\addons\\" + key;
                it.Key = "#game#" + key;
                it.Category = "已装";
                it.FromGame = true;
                string wsId;
                if (wsByFile.TryGetValue(key, out wsId)) it.WorkshopId = wsId;
                bool on;
                it.AddonOn = !addonState.TryGetValue(key, out on) || on;   // 没登记 = 游戏默认启用
                try { it.Size = new FileInfo(f).Length; } catch { it.Size = 0; }
                if (libByName != null && it.Size > 0)
                {
                    List<ModItem> l;
                    if (libByName.TryGetValue(key, out l))
                    {
                        bool dup = false;
                        foreach (ModItem m in l)
                            if (m.Size == it.Size) { m.Installed = true; m.AddonOn = it.AddonOn; if (!string.IsNullOrEmpty(it.WorkshopId)) m.WorkshopId = it.WorkshopId; dup = true; }
                        if (dup) { merged++; continue; }   // 同一份，省掉识别、也不再重复显示
                    }
                }
                // 本地版：游戏 addons 里已有同一份（同名同大小），库里的那条就不再单独列，
                // 否则列表里会成对出现「一样的包，一个能开关、一个显示 —」，看着像没去重。
                if (Core.IsLocal)
                    Core.ModList.RemoveAll(delegate(ModItem m)
                    {
                        return !m.FromGame && m.Size == it.Size
                            && string.Equals(m.Name, it.Name, StringComparison.OrdinalIgnoreCase);
                    });

                Classify(it);
                ModIdentify.Result ir = ModIdentify.AnalyzeCached(it.RelPath, f);
                it.Subject = ir.Subject;
                it.SubjectLevel = ir.Level;
                it.SubjectKey = ir.Key;
                // 一个包里换了好几个生还者（≥3）时，位置跟小分类走，别跟包里第一个模型走：
                // 否则「全生还者」整包被算成佐伊，八人包那格永远是空的（2026-11-19）。
                if (it.Sub == "幸存者") { it.Subject = "幸存者"; it.SubjectKey = "幸存者"; }
                it.Kinds = ir.Kinds;
                it.Only1P = ir.Only1P;
                it.AnimOnly = ir.AnimOnly;
                it.Entries = ir.Entries;
                it.SubjectTrace = ir.Trace;
            it.Confidence = ir.Confidence.ToString();
            it.IdStatus = ir.Status.ToString();
            it.MultiSubject = ir.MultiSubject;
            it.SubjectsCsv = SubjectsCsv(ir);
            it.EvidCsv = EvidenceCodec.ToText(ir.Evidence);
                it.AssetPaths = ir.Assets;
                it.AddonTitle = ir.Title;
                it.AddonAuthor = ir.Author;
                RefineBySubject(it);
                Add(it);
                n2++;
            }
            if (merged > 0) Core.Log("INFO", "游戏目录: " + merged + " 个和库里的同名同大小，已合并到库条目（不再重复列）");
            if (n2 > 0) Core.Log("INFO", "游戏目录: addons 里认出 " + n2 + " 个已装 MOD（库外·已装，装机时不再复制）");
            return n2;
        }

        /// <summary>
        /// Steam 创意工坊订阅：只读进树。订阅/退订由 Steam 决定，这里只把「装了什么」读出来，
        /// 开关写 addonlist 的 workshop\<id>.vpk 那一条 —— 不搬、不复制、不删工坊目录里的任何文件。
        /// </summary>
        static int ScanWorkshop(Stopwatch sw)
        {
            if (WorkshopRoots().Count == 0) return 0;
            Dictionary<string, bool> st = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            try { st = AddonList.ReadAll(Core.Cfg.GameRoot); } catch { }
            int n = 0;
            try
            {
                // L4D2 的订阅就在 addons\workshop 下，扁平 <id>.vpk，个别情况会有 <id>\ 子目录。
                // 先按工坊 ID 归并，避免同一份东西算两次。
                Dictionary<string, List<string>> byId = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (string root in WorkshopRoots())
                {
                    try
                    {
                        foreach (string item in Directory.GetDirectories(root))
                        {
                            string id = Path.GetFileName(item);
                            if (!IsAllDigits(id)) continue;
                            string[] vpks = Directory.GetFiles(item, "*.vpk", SearchOption.TopDirectoryOnly);
                            if (vpks.Length == 0) continue;
                            List<string> got;
                            if (!byId.TryGetValue(id, out got)) { got = new List<string>(); byId[id] = got; }
                            foreach (string v in vpks) if (!got.Contains(v)) got.Add(v);
                        }
                        foreach (string f in Directory.GetFiles(root, "*.vpk", SearchOption.TopDirectoryOnly))
                        {
                            string id = Path.GetFileNameWithoutExtension(f);
                            if (!IsAllDigits(id)) continue;
                            List<string> got;
                            if (!byId.TryGetValue(id, out got)) { got = new List<string>(); byId[id] = got; }
                            if (!got.Contains(f)) got.Add(f);
                        }
                    }
                    catch { }
                }

                foreach (KeyValuePair<string, List<string>> kv in byId)
                {
                    string id = kv.Key;
                    List<string> vpks = kv.Value;
                    if (vpks.Count == 0) continue;
                    // 一个订阅偶尔带好几个 vpk：开关按订阅走（一条 addonlist），所以拿最大的那个当代表，
                    // 大小按整份订阅算 —— 拆成多条会出现「看着有两个、开关其实只有一个」。
                    string main = vpks[0];
                    long total = 0, best = -1;                    foreach (string v in vpks)
                    {
                        long len = 0;
                        try { len = new FileInfo(v).Length; } catch { }
                        total += len;
                        if (len > best) { best = len; main = v; }
                    }
                    ModItem it = new ModItem();
                    it.Name = "workshop\\" + id + ".vpk";   // 登记键，和游戏自己写进 addonlist 的写法一致
                    it.FullPath = main;
                    it.RelPath = "@工坊\\" + id + "\\" + Path.GetFileName(main);
                    it.Key = "#ws#" + id;
                    it.Category = "已装";
                    it.FromGame = true;                      // 已装：开关、方案、勾选全按「已装」走
                    it.FromWorkshop = true;
                    it.WorkshopId = id;
                    it.Size = total;
                    bool on;
                    it.AddonOn = !st.TryGetValue(it.Name, out on) || on;   // 没登记 = 订阅默认启用
                    Classify(it);
                    ModIdentify.Result ir = ModIdentify.AnalyzeCached(it.RelPath, main);
                    it.Subject = ir.Subject;
                    it.SubjectLevel = ir.Level;
                    it.SubjectKey = ir.Key;
                    // 一个包里换了好几个生还者时，位置跟小分类走（同 ScanGameAddons 的口径）
                    if (it.Sub == "幸存者") { it.Subject = "幸存者"; it.SubjectKey = "幸存者"; }
                    it.Kinds = ir.Kinds;
                    it.Only1P = ir.Only1P;
                    it.AnimOnly = ir.AnimOnly;
                    it.Entries = ir.Entries;
                    it.SubjectTrace = ir.Trace;
            it.Confidence = ir.Confidence.ToString();
            it.IdStatus = ir.Status.ToString();
            it.MultiSubject = ir.MultiSubject;
            it.SubjectsCsv = SubjectsCsv(ir);
            it.EvidCsv = EvidenceCodec.ToText(ir.Evidence);
                    it.AssetPaths = ir.Assets;
                    it.AddonTitle = ir.Title;
                    it.AddonAuthor = ir.Author;
                    RefineBySubject(it);
                    Add(it);
                    n++;
                }
            }
            catch (Exception ex) { Core.Log("WARN", "扫工坊订阅出错: " + ex.Message); }
            if (n > 0) Core.Log("INFO", "工坊: 读出 " + n + " 个订阅（只读，不动工坊目录里的文件）");
            return n;
        }

        static bool IsAllDigits(string s)
        {
            if (s.Length == 0) return false;
            foreach (char c in s) if (c < '0' || c > '9') return false;
            return true;
        }

        /// <summary>
        /// 这个工坊物品在本机是否已经订阅并下好：有就返回它的目录，没有返回 null。
        /// 只看目录形态（&lt;根&gt;\&lt;id&gt;\*.vpk）；扁平形态用 SubscribedVpks。
        /// </summary>
        internal static string SubscribedDir(string workshopId)
        {
            if (string.IsNullOrEmpty(workshopId)) return null;
            try
            {
                foreach (string root in WorkshopRoots())
                {
                    string d = Path.Combine(root, workshopId.Trim());
                    if (Directory.Exists(d)) return d;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 本机已订阅的这份工坊包在哪几个 vpk 里（可能 0~n 个）。
        /// L4D2 的订阅实际是 left4dead2\addons\workshop\&lt;id&gt;.vpk 这种扁平文件，
        /// 也兼容 &lt;id&gt;\ 子目录的写法（万一哪天客户端换布局）。
        /// </summary>
        internal static List<string> SubscribedVpks(string workshopId)
        {
            List<string> list = new List<string>();
            if (string.IsNullOrEmpty(workshopId)) return list;
            string id = workshopId.Trim();
            foreach (string root in WorkshopRoots())
            {
                try
                {
                    string d = Path.Combine(root, id);
                    if (Directory.Exists(d))
                        list.AddRange(Directory.GetFiles(d, "*.vpk", SearchOption.TopDirectoryOnly));
                    string f = Path.Combine(root, id + ".vpk");
                    if (File.Exists(f)) list.Add(f);
                }
                catch { }
            }
            return list;
        }

        /// <summary>
        /// 工坊订阅在本机的根目录：只有一处 —— left4dead2\addons\workshop。
        /// L4D2 把订阅的 vpk 直接落在这里，文件名就是 &lt;工坊ID&gt;.vpk（扁平，没有数字子目录）。
        /// 12-07 用户要求删掉「往 steamapps\workshop\content\550 找」的旧逻辑：那是 Steam 的通用缓存，
        /// L4D2 的订阅根本不在那，程序以前一直在找错地方，搬家永远数出 0 个。
        /// </summary>
        internal static List<string> WorkshopRoots()
        {
            List<string> roots = new List<string>();
            string game = Core.Cfg == null ? null : Core.Cfg.GameRoot;
            if (string.IsNullOrEmpty(game)) return roots;
            try
            {
                string addons = Path.Combine(Path.Combine(game.TrimEnd('\\'), "left4dead2"), "addons");
                string inGame = Path.Combine(addons, "workshop");
                if (Directory.Exists(inGame)) roots.Add(Path.GetFullPath(inGame));
            }
            catch { }
            return roots;
        }

        /// <summary>官方自带文件：pak01_dir.vpk / pak000_000.vpk / dlc1_xxx.vpk 这类，永远不当 MOD。</summary>
        static bool IsOfficialAddonName(string name)
        {
            string n = name.ToLowerInvariant();
            if (n.StartsWith("pak", StringComparison.Ordinal)) return true;      // pak01_dir.vpk / pak000_000.vpk
            if (n.StartsWith("dlc", StringComparison.Ordinal)) return true;      // dlc1_xxx.vpk
            if (n.StartsWith("update_", StringComparison.Ordinal)) return true;
            return false;
        }

        static string RelOf(string full)
        {
            try
            {
                if (full.StartsWith(Core.ModRoot, StringComparison.OrdinalIgnoreCase))
                    return full.Substring(Core.ModRoot.Length).TrimStart('\\');
            }
            catch { }
            return full;    // 库外的（自设目录/游戏目录）：用完整路径当相对路径
        }

        static void AddVpk(string f)
        {
            ModItem it = new ModItem();
            it.Name = Path.GetFileName(f);
            it.FullPath = f;
            it.RelPath = RelOf(f);
            it.Key = it.RelPath;
            it.Category = Core.RelDir(it.RelPath).Split('\\')[0];
            if (it.Category.Length == 0) it.Category = "未分类";
            try { it.Size = new FileInfo(f).Length; } catch { it.Size = 0; }
            Classify(it);
            ModIdentify.Result ir = ModIdentify.AnalyzeCached(it.RelPath, f);
            it.Subject = ir.Subject;
            it.SubjectLevel = ir.Level;
            it.SubjectKey = ir.Key;
            // 一个包里换了好几个生还者（≥3）时，位置跟小分类走，别跟包里第一个模型走
            if (it.Sub == "幸存者") { it.Subject = "幸存者"; it.SubjectKey = "幸存者"; }
            it.Kinds = ir.Kinds;
            it.Only1P = ir.Only1P;
            it.AnimOnly = ir.AnimOnly;
            it.Entries = ir.Entries;
            it.AssetPaths = ir.Assets;
            it.AddonTitle = ir.Title;
            it.AddonAuthor = ir.Author;
            it.Confidence = ir.Confidence.ToString();
            it.IdStatus = ir.Status.ToString();
            it.MultiSubject = ir.MultiSubject;
            it.SubjectsCsv = SubjectsCsv(ir);
            it.EvidCsv = EvidenceCodec.ToText(ir.Evidence);
            RefineBySubject(it);
            ApplyEffectsVeto(it, f);   // C1.6 类型否决：默认关；关闭时不进入任何扫描
            it.AssetKind = AssetType.KindName(f);   // 第 3 刀：只写字段，分类不读
            Add(it);
        }

        // 只否决"纯特效包"的主体结论，之后走原有 fallback（RefineBySubject 的整包特效分支）
        static string SubjectsCsv(ModIdentify.Result ir)
        {
            if (ir == null || ir.Subjects == null || ir.Subjects.Count == 0) return "";
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            foreach (ModIdentify.SubjectRef s in ir.Subjects)
            {
                if (sb.Length > 0) sb.Append(';');
                sb.Append(s.Object).Append('|').Append(s.Tier).Append('|').Append(s.Status);
            }
            return sb.ToString();
        }

        internal static void ApplyEffectsVeto(ModItem it, string fullPath)
        {
            if (it == null || !EffectsVeto.Enabled) return;
            string reason;
            if (!EffectsVeto.ShouldVeto(fullPath, out reason)) return;
            it.Cat = CAT_MISC; it.Sub = "特效"; it.Category = it.Cat;
            it.Subject = ""; it.SubjectKey = ""; it.SubjectLevel = "特效";
            it.Kinds = "粒子/特效";
            it.SubjectTrace = "EffectsOnly否决: " + reason;
            RefineBySubject(it);       // 复用原有兜底：整包特效 → 特效套装
        }

        /// <summary>
        /// 识别完才知道改的是哪把枪 —— 扫描时 Classify 先跑、识别后跑，所以这里补一刀：
        /// 「改视角 / 火光 / 杂项」目录里如果指名道姓改的是一把具体武器（UZI 开火音效、
        /// AK 第一人称视角），就挂到那把枪下面，在方案树里当可叠加的扩展。
        /// 认不出具体型号的（手电、通用火光、血液）仍旧留在杂项。
        /// </summary>
        static void RefineBySubject(ModItem it)
        {
            // 脚本类：只有 .nut/scripts，没有可替换对象；给一个位置名让它能上树（脚本 · 脚本）
            if (it.Cat == "脚本" && string.IsNullOrEmpty((it.Subject ?? "").Trim()))
            {
                it.Subject = "脚本"; it.SubjectKey = "脚本"; it.SubjectLevel = "脚本";
                return;
            }
            // 表情 / 动作平台（KSEP 这类）：模型全是 anim_/gestures_、认不出任何本体。
            // 它不是「换谁」，是给别人的 mod 当底座 —— 单独一个大类，永远当叠加；
            // 换方案时不跟着关（Work.SwitchAddons 里有一条对应的跳过）。
            if (it.AnimOnly)
            {
                it.Cat = CAT_PLATFORM; it.Sub = CAT_PLATFORM; it.Category = it.Cat;
                it.Subject = CAT_PLATFORM; it.SubjectLevel = CAT_PLATFORM;
                return;
            }
            // 位置认出来了，但小分类还是文件夹 / 兜底给的：以小分类跟位置对齐。
            // 否则会出现「识别结果 MAC-10、小分类 UZI」这种自相矛盾的记录，
            // 树上到底听谁的完全看运气（2026-11-19 实测 shu_weapon_ram7_starlit_mac10）。
            //
            // 对齐只许在同一大类里换小分类，不许跨大类：识别结果是包内**零件**的证据，
            // 整包是什么已经由包级证据定下来了。否则一张图里自带的自制枪、一个 UI 包里
            // 自带的枪械图标，都能把整包搬到大类下面（2026-11-20 广州增城806 判成 UZI / 近战）。
            // 只留一个例外：原大类是「杂项」这个兜底桶 —— 它本来就没结论，
            // 「改视角 / 火光 / 杂项目录里的 AK」还要靠识别结果挂到那把枪下面。
            // 但「包级证据」一旦成立（地图 = 包里有 bsp），整包身份就定了，位置级证据不许再改大类：
            // 一张图里自带的自制枪、一个 UI 包里自带的枪械图标，都能把整包搬到大类下面
            // （2026-11-20 广州增城806 被判成 UZI / 近战）。反过来，包级证据没成立时这条对齐
            // 仍然要能救场 —— 「武士刀」在内容规则里被型号表匹配成枪，就是靠这里拉回近战的。
            bool pkgLevel = (it.Kinds ?? "").IndexOf("地图", StringComparison.Ordinal) >= 0;
            Positions.Row pr = Positions.Find(it.Subject);
            if (pr != null && it.Sub != pr.Sub)
            {
                string want = SlotIndex.CatOfSub(pr.Sub);
                if (!pkgLevel || want == it.Cat)
                {
                    it.Sub = pr.Sub;
                    it.Cat = want;
                    it.Category = it.Cat;
                }
            }
            // 2026-12-02 用户反馈：弹道包认出来了（杂项 · 弹道），却还是挂在「未识别」里。
            // 原因：这类包没有模型、没有可指名的本体，Subject 是空的，建树时按「名字认不出」整包丢掉。
            // 小分类本身就是一个标准位置名（弹道 / 地面细节 这类），就直接拿它当位置。
            if (it.Cat == CAT_MISC && string.IsNullOrEmpty((it.Subject ?? "").Trim()))
            {
                Positions.Row plc = Positions.Find(it.Sub);
                if (plc != null && plc.Sub == it.Sub)
                {
                    it.Subject = plc.Name;
                    it.SubjectLevel = "整类";
                }
            }
            // 整套替换的三栏（界面 / 特效 / 音效）：包里没有可指名的本体，用栏名兜一个对象名。
            // 这一步必须放在识别之后 —— 识别会把 Subject 整个覆盖掉（这类包读不出模型名），
            // 在 Classify 里补的会被冲成空串，SlotIndex 再按「名字都认不出」整包丢掉，
            // 结果是分类对了、树上什么都没有。
            if (it.Cat == CAT_MISC && IsWholeSet(it.Sub) && string.IsNullOrEmpty((it.Subject ?? "").Trim()))
            {
                it.Subject = it.Sub + "套装";       // 位置叫「UI 界面套装」，一眼看出是一整套不是一个零件
                it.SubjectLevel = "整套";
                return;
            }
            if (it.Cat != CAT_MISC) return;
            string gun = SpecificWeapon(it);
            if (gun.Length == 0) return;
            it.Cat = CAT_GUN;
            it.Sub = SlotIndex.GunKindOf(gun, it.SubjectKey ?? "");
            it.Category = it.Cat;
        }

        /// <summary>
        /// 包指纹：优先用包内资源路径集合（改名、换目录都不变），
        /// 读不出内容时退回「文件名 + 大小 + 条目数」，至少同一台机器上是稳定的。
        /// </summary>
        static string FpOf(ModItem it)
        {
            string raw = (it.AssetPaths ?? "").Trim();
            // 不动文件名：作者改名、工坊下载时自动改名都不影响指纹。
            // 读不出资源路径的大包（地图这种几千条目的）用「条目数 + 字节数」代替，同样改名不丢。
            string basis = raw.Length > 0
                ? "a:" + raw
                : "e:" + it.Entries + "|" + it.Size;
            using (System.Security.Cryptography.SHA1 sha = System.Security.Cryptography.SHA1.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(basis));
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < 8; i++) sb.Append(h[i].ToString("x2"));
                return sb.ToString();
            }
        }

        static void Add(ModItem it)
        {
            it.Fp = FpOf(it);
            // 人工归类的记忆：这个包上次被你拖到哪一类，这次直接照办，不再让自动规则判回去。
            // 记的是包指纹而不是路径，所以改名、换目录、库里和游戏里各一份都认（2026-11-20 加）。
            CatPrefs.ApplyTo(it);
            Core.ModList.Add(it);
            Core.ByRel[it.Key] = it;
            string rd = Core.RelDir(it.RelPath);
            if (rd.Length > 0)
            {
                Core.BumpDir(rd);
                int bs = rd.IndexOf('\\');
                if (bs > 0) Core.BumpDir(rd.Substring(0, bs));
            }
        }

        // ---------------------------------------------------------------- 分类

        /// <summary>一个 mod 归到哪：先看它放在哪（确定性强），再看 vpk 里改了什么（兜底）。</summary>
        public static void Classify(ModItem it)
        {
            string[] segs0 = DirSegs(it);

            // 0) 放在「三方地图」目录下的一律算地图：路径比包里的东西可靠
            //    （有个「叛乱」地图包里带了人物模型，之前被判成人物，进不了「地图」那一堆）
            int iMap0 = IndexOfContain(segs0, "三方地图");
            if (iMap0 >= 0)
            {
                string[] cs0 = ContainerSegs(it);
                int cm0 = IndexOfContain(cs0, "三方地图");
                it.Cat = CAT_MAP;
                it.Sub = (cm0 >= 0 && cm0 + 1 < cs0.Length) ? cs0[cm0 + 1] : "单张地图";
                it.Category = it.Cat;
                return;
            }

            // 1) 内容优先：有把握才用（散装 vpk 直接读；zip 里的读目录表前缀）
            string ccat = "", csub = "";
            bool hitContent = false;
            try
            {
                if (string.IsNullOrEmpty(it.Inner))
                {
                    if (it.FullPath != null && it.FullPath.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase))
                        hitContent = ModIdentify.ClassifyByContent(it.FullPath, out ccat, out csub);
                }
                else if (it.FullPath != null && it.FullPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    hitContent = ModIdentify.ClassifyByContentZip(it.FullPath, it.Inner, out ccat, out csub);
                }
                else if (it.FullPath != null && IsArchive(it.FullPath)
                         && !it.FullPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    // rar / 7z 共用一份内容分类缓存（由 ProbeArchives 填好）。
                    // 扫描阶段只读缓存，绝不在这里解包 —— 一个 7z 里十几条 vpk，边扫边解会卡死启动。
                    hitContent = TryArcContent(it.FullPath, it.Inner, out ccat, out csub);
                }
            }
            catch { hitContent = false; }
            if (hitContent)
            {
                it.Cat = ccat;
                it.Sub = csub;
                // 一个包里换了好几个生还者（≥3）时，识别层给的是「幸存者」：
                // 位置名和键也要跟着走这一格，不能再回落到包里第一个匹配到的模型
                // （Eku 水手服「全生还者」就被算成了佐伊，2026-11-19 用户指出）。
                if (csub == "幸存者")
                {
                    it.Subject = "幸存者";
                    it.SubjectKey = "幸存者";
                }
                it.Category = it.Cat;
                // 整套替换三栏的对象名在 RefineBySubject 里补 —— 必须等识别跑完，
                // 识别会把 Subject 覆盖一遍，这里补了也会被冲空。
                return;
            }

            string[] segs = DirSegs(it);

            // 地图只看「包放在哪个系列目录下」，不看包里面套的目录名，
            // 否则每个地图包都会变成自己的一个系列（Dry County、五号城市…），下拉里能列出一百项。
            int iMap = IndexOfContain(segs, "三方地图");
            if (iMap >= 0)
            {
                string[] cs = ContainerSegs(it);
                int cm = IndexOfContain(cs, "三方地图");
                it.Cat = CAT_MAP;
                it.Sub = (cm >= 0 && cm + 1 < cs.Length) ? cs[cm + 1] : "单张地图";
                it.Category = it.Cat;
                return;
            }

            int iChar = IndexOfContain(segs, "人物");
            if (iChar >= 0)
            {
                it.Cat = CAT_CHAR;
                string gen = "";
                int g = -1;
                for (int i = 0; i < segs.Length; i++)
                {
                    if (segs[i].IndexOf("一代", StringComparison.Ordinal) >= 0) { gen = "一代"; g = i; break; }
                    if (segs[i].IndexOf("二代", StringComparison.Ordinal) >= 0) { gen = "二代"; g = i; break; }
                }
                if (gen.Length == 0) it.Sub = "其他";
                else if (g + 1 < segs.Length) it.Sub = gen + " · " + segs[g + 1];
                else it.Sub = gen;
                it.Category = it.Cat;
                return;
            }

            if (IndexOfContain(segs, "喷漆") >= 0)
            {
                it.Cat = CAT_SPRAY; it.Sub = "喷漆"; it.Category = it.Cat;
                return;
            }

            int iMed = IndexOfContain(segs, "医疗物品");
            if (iMed >= 0)
            {
                it.Cat = CAT_MED;
                string s = (iMed + 1 < segs.Length) ? segs[iMed + 1] : "";
                if (s == "包") it.Sub = "医疗包";
                else if (s == "药") it.Sub = "止痛药";
                else if (s == "针") it.Sub = "肾上腺素";
                else it.Sub = "其他";
                it.Category = it.Cat;
                return;
            }

            int iInf = IndexOfContain(segs, "特感");
            if (iInf >= 0)
            {
                it.Cat = CAT_INFECTED;
                it.Sub = (iInf + 1 < segs.Length) ? segs[iInf + 1] : "特感";
                it.Category = it.Cat;
                return;
            }

            int iStore = IndexOfContain(segs, "物品储藏库");
            if (iStore >= 0)
            {
                string s = (iStore + 1 < segs.Length) ? segs[iStore + 1] : "";
                if (s.Length == 0) { GuessBySubject(it); return; }
                if (s == "改视角") { it.Cat = CAT_MISC; it.Sub = "改视角"; }
                else if (s.IndexOf("火光", StringComparison.Ordinal) >= 0) { it.Cat = CAT_MISC; it.Sub = "火光"; }
                else if (s.IndexOf("杂项", StringComparison.Ordinal) >= 0) { it.Cat = CAT_MISC; it.Sub = "特效杂项"; }
                else if (s.IndexOf("特感", StringComparison.Ordinal) >= 0) { it.Cat = CAT_INFECTED; it.Sub = "特感"; }
                else { it.Cat = CAT_GUN; it.Sub = s; }
                it.Category = it.Cat;
                return;
            }

            GuessBySubject(it);
        }

        /// <summary>
        /// 「一整套替换」的三栏：界面 / 特效 / 音效。
        /// 这三样在实际 MOD 里几乎都是整套出的（一套 HUD 带血条计分板准星，一套特效带血液火光弹道），
        /// 所以整个包只算一个位置，不进按件拆分的逻辑。
        /// 注意：只替换某一把枪的 HUD 图标不算在内 —— 那是那把枪的一部分，识别阶段就归到枪下面了。
        /// </summary>
        private static bool IsWholeSet(string sub)
        {
            return sub == "UI 界面" || sub == "特效" || sub == "音效";
        }

        /// <summary>
        /// 识别结果是不是「指名道姓的一把枪」。泛称（手枪 / 步枪 / 冲锋枪）和「4 件」这种都不算 ——
        /// 那种挂到具体武器下面反而错位，留在杂项更老实。
        /// </summary>
        private static string SpecificWeapon(ModItem it)
        {
            string s = (it.Subject ?? "").Trim();
            if (s.Length == 0 || s.IndexOf('/') >= 0) return "";
            if (SlotIndex.Vague(s)) return "";
            string kind = SlotIndex.GunKindOf(s, it.SubjectKey ?? "");
            if (kind.Length == 0 || kind == "其他枪械") return "";
            return s;
        }

        // 路径里没有可用信息时，退回看识别结果
        private static void GuessBySubject(ModItem it)
        {
            string s = (it.Subject ?? "") + " " + (it.SubjectKey ?? "");
            it.Cat = CAT_MISC; it.Sub = "其他";
            if (ContainsAny(s, "医疗包", "medkit", "止痛药", "pill", "肾上腺素", "adrenaline", "defib"))
            { it.Cat = CAT_MED; it.Sub = "医疗包"; }
            else if (ContainsAny(s, "Tank", "Hunter", "Smoker", "Boomer", "Spitter", "Jockey", "Charger", "Witch", "特感"))
            { it.Cat = CAT_INFECTED; it.Sub = "特感"; }
            else if (ContainsAny(s, "武士刀", "katana", "斧", "锤", "砍刀", "吉他", "球棒", "machete", "近战"))
            { it.Cat = CAT_GUN; it.Sub = "近战"; }
            else if (ContainsAny(s, "步枪", "冲锋枪", "霰弹枪", "狙击", "手枪", "机枪", "rifle", "smg", "shotgun", "sniper", "pistol", "枪"))
            { it.Cat = CAT_GUN; it.Sub = "其他枪"; }
            it.Category = it.Cat;
        }

        private static bool ContainsAny(string s, params string[] keys)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (string k in keys) if (s.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private static int IndexOfContain(string[] segs, string key)
        {
            for (int i = 0; i < segs.Length; i++) if (segs[i].IndexOf(key, StringComparison.Ordinal) >= 0) return i;
            return -1;
        }

        /// <summary>只看容器（U 盘上那个文件）所在目录，不含压缩包内部的目录。</summary>
        static string[] ContainerSegs(ModItem it)
        {
            List<string> segs = new List<string>();
            string p = it.IsArchive ? it.Container : it.RelPath;
            string[] a = p.Split('\\');
            for (int i = 0; i < a.Length - 1; i++) if (a[i].Length > 0) segs.Add(a[i]);
            return segs.ToArray();
        }

        /// <summary>这个 mod 落在哪些目录里（独立 vpk 看自己，压缩包看 容器目录 + 包内目录）。</summary>
        static string[] DirSegs(ModItem it)
        {
            List<string> segs = new List<string>();
            string p = it.IsArchive ? it.Container : it.RelPath;
            string[] a = p.Split('\\');
            for (int i = 0; i < a.Length - 1; i++) if (a[i].Length > 0) segs.Add(a[i]);
            if (it.IsArchive)
            {
                string[] b = it.Inner.Split('\\');
                for (int i = 0; i < b.Length - 1; i++) if (b[i].Length > 0) segs.Add(b[i]);
            }
            return segs.ToArray();
        }

        // ---------------------------------------------------------------- 套装

        /// <summary>
        /// 给每个 MOD 打一个状态标记（缺件 / 有更新），列表和树直接读，不在绘制里现算。
        /// 一条里只要有缺件就算缺件；没工坊 ID 的部件不参与。
        /// </summary>
        static void ComputeGroupFlags()
        {
            try
            {
                foreach (ModGroup g in Groups)
                {
                    string flag = "";
                    foreach (ModItem p in g.Parts)
                    {
                        if (p == null || string.IsNullOrEmpty(p.WorkshopId)) continue;
                        WsState.Info st = WsState.Of(p.WorkshopId);
                        if (st.State == WsState.Broken) { flag = "bad"; break; }
                        if (st.State == WsState.HasUpdate) flag = "upd";
                    }
                    g.Flag = flag;
                }
            }
            catch (Exception ex) { Core.Log("WARN", "算状态标记失败（不影响归类）: " + ex.Message); }
        }

        /// <summary>列表/树上跟在名字后面的状态标记；没有就是空串。</summary>
        public static string MarkOf(ModGroup g)
        {
            if (g == null) return "";
            if (string.Compare(g.Flag, "bad", StringComparison.Ordinal) == 0) return Lang.S("　⚠ 缺件");
            if (string.Compare(g.Flag, "upd", StringComparison.Ordinal) == 0) return Lang.S("　↑ 有更新");
            return "";
        }

        /// <summary>
        /// 配套（工坊 Required items / 合集子项）归到主 MOD 名下（2026-11-30）。
        /// 下载记录里记着"谁配套于谁"：归组完成后把这些子项从各自的组里挪进主 MOD 的 Parts，
        /// 免得材质/音效这种单独看毫无意义的包掉进「未归类」。
        /// 只动有明确父记录的；没有记录的包一律不碰（宁可不合，也不猜错）。
        /// </summary>
        static void MergeCompanions()
        {
            try
            {
                if (Groups.Count == 0) return;
                Dictionary<string, ModGroup> byWs = new Dictionary<string, ModGroup>(StringComparer.Ordinal);
                foreach (ModGroup g in Groups)
                    foreach (ModItem p in g.Parts)
                        if (p != null && !string.IsNullOrEmpty(p.WorkshopId) && !byWs.ContainsKey(p.WorkshopId)) byWs[p.WorkshopId] = g;

                int moved = 0;
                List<ModGroup> dead = new List<ModGroup>();
                foreach (ModGroup g in Groups)
                {
                    List<ModItem> take = new List<ModItem>();
                    foreach (ModItem p in g.Parts)
                    {
                        if (p == null || string.IsNullOrEmpty(p.WorkshopId)) continue;
                        string[] par = WorkshopDownloads.ParentOf(p.WorkshopId);
                        if (par == null || string.IsNullOrEmpty(par[0])) continue;
                        ModGroup pg;
                        if (!byWs.TryGetValue(par[0], out pg) || pg == null || pg == g) continue;
                        take.Add(p);
                    }
                    foreach (ModItem p in take)
                    {
                        string[] par = WorkshopDownloads.ParentOf(p.WorkshopId);
                        ModGroup pg;
                        if (par == null || !byWs.TryGetValue(par[0], out pg) || pg == null || pg == g) continue;
                        g.Parts.Remove(p);
                        g.Size -= p.Size;
                        try { p.Cat = pg.Cat; p.Role = "部件"; } catch { }
                        pg.Parts.Add(p);
                        pg.Size += p.Size;
                        byWs[p.WorkshopId] = pg;
                        moved++;
                    }
                    if (g.Parts.Count == 0) dead.Add(g);
                }
                foreach (ModGroup g in dead)
                {
                    Groups.Remove(g);
                    try { GroupByKey.Remove(g.Key); } catch { }
                }
                if (moved > 0) Core.Log("INFO", "配套归主: " + moved + " 个部件挂到主 MOD 下");
            }
            catch (Exception ex) { Core.Log("WARN", "配套归主失败（不影响其它归类）: " + ex.Message); }
        }

        /// <summary>把 vpk 聚成「一个 mod 一行」。</summary>
        public static System.Diagnostics.Stopwatch BuildGroups()
        {
            System.Diagnostics.Stopwatch swg = System.Diagnostics.Stopwatch.StartNew();
            contentFacts.Clear();
            Groups.Clear();
            GroupByKey.Clear();
            _usedTitles.Clear();
            Dictionary<string, List<ModItem>> buckets = new Dictionary<string, List<ModItem>>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (ModItem it in Core.ModList)
            {
                string key, name;
                BucketOf(it, out key, out name);
                if (!buckets.ContainsKey(key)) { buckets[key] = new List<ModItem>(); names[key] = name; }
                buckets[key].Add(it);
            }
            long tBuckets = swg.ElapsedMilliseconds;
            Core.Log("INFO", "归组开始: " + Core.ModList.Count + " 个 vpk，" + buckets.Count + " 桶");
            foreach (KeyValuePair<string, List<ModItem>> kv in buckets)
            {
                System.Diagnostics.Stopwatch bsw = System.Diagnostics.Stopwatch.StartNew();
                foreach (List<ModItem> c in Cluster(kv.Value, names[kv.Key]))
                    foreach (List<ModItem> part in SplitByGun(c))
                        MakeGroup(part);
                // 单桶超过 300ms 要点名：两两比对是 O(n²)，一个坏桶能拖住整次启动
                if (bsw.ElapsedMilliseconds > 300)
                    Core.Log("INFO", "归组慢桶: 「" + kv.Key + "」" + kv.Value.Count + " 项，" + bsw.ElapsedMilliseconds + " ms");
            }

            MergeCompanions();                     // 配套归到主 MOD 名下（2026-11-30）
            long tCluster = swg.ElapsedMilliseconds;
            BindPlugins();                         // 谁带 bin\neko\plugins，给谁挂上插件清单
            ApplyCatsCore();                       // 人工归过类的，先按人工的算
            SortGroups();
            ComputeGroupFlags();
            Core.Log("INFO", "归组分相: 分桶 " + tBuckets + " ms, 聚组 " + (tCluster - tBuckets) + " ms, 收尾 " + (swg.ElapsedMilliseconds - tCluster) + " ms");
            return swg;
        }

        /// <summary>
        /// 人工分类落到数据上：改过分类的 MOD 直接换 Cat。
        /// 方案树、搜索都读 Cat，所以一处改完全局跟着走 —— 不再另有一套「标签」。
        /// </summary>
        public static void ApplyCats()
        {
            if (ApplyCatsCore()) SortGroups();
        }

        private static bool ApplyCatsCore()
        {
            bool any = false;
            foreach (ModGroup g in Groups)
            {
                ModItem m = g.Main;
                if (m == null) continue;
                string auto = g.AutoCat.Length > 0 ? g.AutoCat : g.Cat;   // 基准永远是识别结果，不是上次改过的值
                string c = CatPrefs.CatOf(m, auto);
                if (c.Length == 0 || c == g.Cat) { CatPrefs.EnsureCat(g.Cat); continue; }
                CatPrefs.EnsureCat(c);
                g.Cat = c;
                foreach (ModItem p in g.Parts) p.Cat = c;
                any = true;
            }
            return any;
        }

        /// <summary>
        /// 大类改名：原来归在这一类的 MOD 一起搬过去。
        /// 不搬的话，自动分类的那批（没人指定过的）Cat 还是旧名，旧名又已从分类表里删掉 —— 它们会掉出树。
        /// </summary>
        public static void AdoptCatRename(string oldCat, string newCat)
        {
            if (string.IsNullOrEmpty(oldCat) || string.IsNullOrEmpty(newCat) || oldCat == newCat) return;
            bool any = false;
            foreach (ModGroup g in Groups)
            {
                if (g.Cat != oldCat) continue;
                foreach (ModItem p in g.Parts) CatPrefs.SetCat(p.Key, newCat);
                any = true;
            }
            CatPrefs.Save();
            if (any) ApplyCats();
        }

        /// <summary>
        /// 当前「开着」的插件包（本地版）。判据只认磁盘：addonlist 里写着 1（或压根没登记，游戏默认开）
        /// 且那个 vpk 还在 addons 里。不看 Groups —— 刚装完 / 刚删完那一瞬间，内存里的扫描结果是旧的。
        /// </summary>
        public static List<PluginPack> EnabledPluginPacks(string gameRoot)
        {
            List<PluginPack> packs = new List<PluginPack>();
            if (string.IsNullOrEmpty(gameRoot)) return packs;
            string root = Path.Combine(Core.LogDir, "插件包");
            if (!Directory.Exists(root)) return packs;
            string addons = Path.Combine(Path.Combine(gameRoot, "left4dead2"), "addons");
            Dictionary<string, bool> states = AddonList.Read(gameRoot);
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (string d in Directory.GetDirectories(root))
                {
                    string vpk = Path.GetFileName(d) + ".vpk";
                    bool on;
                    if (states.TryGetValue(vpk, out on) && !on) continue;   // 明确关掉的
                    if (!File.Exists(Path.Combine(addons, vpk))) continue;  // vpk 都不在 addons 里，谈不上开
                    PluginPack p = PluginKit.LoadCollected(Core.LogDir, vpk);
                    if (p != null && seen.Add(p.Key)) packs.Add(p);
                }
            }
            catch (Exception ex) { Core.Log("WARN", "读插件包记录失败: " + ex.Message); }
            return packs;
        }

        /// <summary>
        /// 给套装挂插件组件：同一个包里的每个 vpk 往上找 bin\neko\plugins，找到就挂上。
        ///
        /// 只挂到「第一个命中的部件所在的套装」，装的时候还会按 PluginPack.Key 去重 ——
        /// 同一个包里的模型 vpk 和音效 vpk 有可能被内容聚类拆成两个套装，
        /// 两边都指到同一份插件时，不能让那 4 个 DLL 被装两遍。
        /// </summary>
        static void BindPlugins()
        {
            PluginKit.ClearCache();
            int n = 0;
            List<string> names = new List<string>();
            foreach (ModGroup g in Groups)
            {
                foreach (ModItem it in g.Parts)
                {
                    // 游戏 addons 里那份只剩一个 vpk 文件，旁边不会再有 bin：
                    // 插件是「导入时收进记录区」的那一份，按 vpk 名去找。
                    // 其余来源（库里的散装 vpk / 压缩包）保持原来的找法。
                    PluginPack p;
                    if (it.FromGame)
                    {
                        p = PluginKit.LoadCollected(Core.LogDir, it.Name);
                        if (p == null) continue;
                    }
                    else
                    {
                        // 压缩包里的 vpk 没有真实目录：改读包里有没有按游戏根摆的 bin\neko\plugins
                        p = it.IsArchive
                            ? (ArchiveHasPlugins(it.FullPath) ? PluginKit.LoadFromArchive(it.FullPath) : null)
                            : PluginKit.Find(it.FullPath);
                        if (p == null) continue;
                    }
                    g.Plugin = p;
                    n++;
                    names.Add(g.Name);
                    break;
                }
            }
            if (n > 0) Core.Log("INFO", "带插件组件的套装: " + n + " 个（" + string.Join(" / ", names.ToArray()) + "）");
        }

        public static void SortGroups()
        {
            Groups.Sort(delegate(ModGroup a, ModGroup b)
            {
                int x = Array.IndexOf(Cats, a.Cat), y = Array.IndexOf(Cats, b.Cat);
                if (x < 0) x = 99; if (y < 0) y = 99;
                if (x != y) return x.CompareTo(y);
                int r = string.Compare(a.Sub, b.Sub, StringComparison.CurrentCulture);
                if (r != 0) return r;
                return string.Compare(a.Name, b.Name, StringComparison.CurrentCulture);
            });
        }

        /// <summary>
        /// 一个组里混进了两把不同的枪就拆开：实测 RAM7(MAC-10) 和 USS9(UZI) 被名字相似规则
        /// 顺着中间的音频件串成了一套，结果 MAC-10 那栏里找不到它。空型号的附件跟着名字最像的那组走。
        /// </summary>
        static List<List<ModItem>> SplitByGun(List<ModItem> c)
        {
            List<List<ModItem>> one = new List<List<ModItem>>();
            if (c == null || c.Count < 2) { if (c != null) one.Add(c); return one; }
            HashSet<string> guns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ModItem it in c)
            {
                string g = (it.SubjectKey ?? "").Trim();
                if (g.Length > 0) guns.Add(g);
            }
            if (guns.Count <= 1) { one.Add(c); return one; }

            Dictionary<string, List<ModItem>> byGun = new Dictionary<string, List<ModItem>>(StringComparer.OrdinalIgnoreCase);
            List<ModItem> loose = new List<ModItem>();
            foreach (ModItem it in c)
            {
                string g = (it.SubjectKey ?? "").Trim();
                if (g.Length == 0) { loose.Add(it); continue; }
                if (!byGun.ContainsKey(g)) byGun[g] = new List<ModItem>();
                byGun[g].Add(it);
            }
            foreach (ModItem it in loose)
            {
                string nm = Norm(Path.GetFileNameWithoutExtension(it.Name));
                string best = null; int bestScore = -1;
                foreach (KeyValuePair<string, List<ModItem>> kv in byGun)
                {
                    string pn = Norm(Path.GetFileNameWithoutExtension(kv.Value[0].Name));
                    int sc = 0, m = Math.Min(nm.Length, pn.Length);
                    for (int i = 0; i < m; i++) { if (nm[i] != pn[i]) break; sc++; }
                    if (sc > bestScore) { bestScore = sc; best = kv.Key; }
                }
                if (best == null) { one.Add(c); return one; }
                byGun[best].Add(it);
            }
            Core.Log("INFO", "SPLIT 按型号拆组：原 " + c.Count + " 件 → " + byGun.Count + " 组（" + string.Join("、", new List<string>(guns).ToArray()) + "）");
            foreach (KeyValuePair<string, List<ModItem>> kv in byGun) one.Add(kv.Value);
            return one;
        }

        static void BucketOf(ModItem it, out string key, out string name)
        {
            if (!it.IsArchive)
            {
                string dir = Core.RelDir(it.RelPath);
                key = dir;
                name = LastSeg(dir);
                return;
            }
            int i = it.Inner.LastIndexOf('\\');
            string innerDir = i > 0 ? it.Inner.Substring(0, i) : "";
            key = it.Container + "\0" + innerDir;
            name = innerDir.Length > 0 ? LastSeg(innerDir) : Path.GetFileNameWithoutExtension(it.Container);
        }

        static string LastSeg(string p)
        {
            int i = p.LastIndexOf('\\');
            return i >= 0 ? p.Substring(i + 1) : p;
        }

        /// <summary>
        /// 同一个目录/压缩包内目录里怎么切：先看包内资源关系，名字只做兜底。
        /// 官方模型路径本身不算同套证据（所有同枪皮肤都会写它）；共享私有资源或材质命名空间才算。
        /// </summary>
        static List<List<ModItem>> Cluster(List<ModItem> items, string bucketName)
        {
            List<List<ModItem>> res = new List<List<ModItem>>();
            if (items.Count == 0) return res;
            if (items.Count == 1) { res.Add(items); return res; }

            int n = items.Count;
            int[] p = new int[n];
            bool[] contentLinked = new bool[n];
            for (int i = 0; i < n; i++) p[i] = i;

            // 第一遍：只有整组资源路径完全相同的包，才直接按内容判为互斥部件。
            // 共享一部分附件/官方模型不算：不同皮肤常会携带同一套附件资源。
            for (int i = 0; i < n; i++)
                for (int j = i + 1; j < n; j++)
                    if (ContentRelation(items[i], items[j]) == 3)
                    {
                        Union(p, i, j);
                        contentLinked[i] = contentLinked[j] = true;
                    }

            // 具体文件夹名是组织证据：例如一个 MOD 自己占一个文件夹，里面放主体和可选模块。
            // 大类目录（15发连狙、MAC-10、药）不会满足「文件夹名像某个部件名」。
            string bn = Norm(bucketName);
            if (bn.Length >= 6)
            {
                bool namedFolder = false;
                foreach (ModItem it in items)
                    if (Similar(bn, Norm(Path.GetFileNameWithoutExtension(it.Name)))) { namedFolder = true; break; }
                if (namedFolder && FolderCompatible(items))
                {
                    for (int i = 1; i < n; i++) Union(p, 0, i);
                }
            }

            // 第二遍：名称规则仅作兼容兜底。名字已经强匹配时，个别部件识别成相邻型号不阻止归组。
            for (int i = 0; i < n; i++)
                for (int j = i + 1; j < n; j++)
                {
                    // 先看是不是两把不同的枪：识别出来的型号不同（silenced_smg vs smg），
                    // 名字再像也不能并 —— 实测把 RAM7(MAC-10) 和 USS9(UZI) 并成了一套，
                    // 结果 MAC-10 那栏里根本找不到这个 MOD。
                    string ga = (items[i].SubjectKey ?? "").Trim();
                    string gb = (items[j].SubjectKey ?? "").Trim();
                    if (ga.Length > 0 && gb.Length > 0 && !string.Equals(ga, gb, StringComparison.OrdinalIgnoreCase))
                        continue;
                    string a = Norm(Path.GetFileNameWithoutExtension(items[i].Name));
                    string b = Norm(Path.GetFileNameWithoutExtension(items[j].Name));
                    if (Similar(a, b))
                    {
                        Union(p, i, j);
                    }
                }
            Dictionary<int, List<ModItem>> map = new Dictionary<int, List<ModItem>>();
            for (int i = 0; i < n; i++)
            {
                int r = Find(p, i);
                if (!map.ContainsKey(r)) map[r] = new List<ModItem>();
                map[r].Add(items[i]);
            }
            foreach (KeyValuePair<int, List<ModItem>> kv in map) res.Add(kv.Value);
            return res;
        }

        /// <summary>
        /// 归组要反复比较资源路径。大地图包可能带几千条路径，不能在两两比较里反复 Split；
        /// 每个 vpk 只解析一次，后面所有关系判断复用这份事实。
        /// </summary>
        sealed class ContentFacts
        {
            public readonly HashSet<string> Full = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> Private = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly HashSet<string> Scopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public bool HasModel;
        }

        static readonly Dictionary<ModItem, ContentFacts> contentFacts = new Dictionary<ModItem, ContentFacts>();

        static ContentFacts FactsOf(ModItem it)
        {
            if (it == null) return new ContentFacts();
            ContentFacts f;
            if (contentFacts.TryGetValue(it, out f)) return f;
            f = new ContentFacts();
            string raw = it.AssetPaths ?? "";
            foreach (string p in raw.Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                f.Full.Add(p);
                if (p.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)) f.HasModel = true;
                if (!ModIdentify.IsStockAsset(p)) f.Private.Add(p);
            }
            foreach (string p in f.Private)
            {
                if (!p.StartsWith("materials/", StringComparison.Ordinal)) continue;
                string[] seg = p.Substring(10).Split('/');
                if (seg.Length < 2) continue;
                int take = 1;
                if (seg[0] == "models") take = 2;
                if (seg.Length >= 3 && (seg[1] == "weapons" || seg[1] == "survivors" || seg[1] == "infected")) take = 3;
                take = Math.Min(take, seg.Length - 1);
                f.Scopes.Add(string.Join("/", seg, 0, take));
            }
            contentFacts[it] = f;
            return f;
        }

        static HashSet<string> AssetSet(ModItem it, bool privateOnly)
        {
            return privateOnly ? FactsOf(it).Private : FactsOf(it).Full;
        }

        static bool HasModel(ModItem it)
        {
            return FactsOf(it).HasModel;
        }

        static bool SameTarget(ModItem a, ModItem b)
        {
            if (a.Cat == CAT_MAP || b.Cat == CAT_MAP) return false;
            if (a.Cat != b.Cat && a.Cat != CAT_MISC && b.Cat != CAT_MISC) return false;
            string sa = (a.Subject ?? "").Trim(), sb = (b.Subject ?? "").Trim();
            if (sa.Length > 0 && sb.Length > 0 && sa != sb) return false;
            string ua = (a.Sub ?? "").Trim(), ub = (b.Sub ?? "").Trim();
            if (ua.Length > 0 && ub.Length > 0 && ua != "其他" && ub != "其他" && ua != ub
                && a.Cat != CAT_MISC && b.Cat != CAT_MISC) return false;
            return true;
        }

        /// <summary>具体文件夹整组归并前的目标检查；识别不出来的可选模块不拿目录别名卡掉。</summary>
        static bool FolderCompatible(List<ModItem> items)
        {
            for (int i = 0; i < items.Count; i++)
                for (int j = i + 1; j < items.Count; j++)
                {
                    ModItem a = items[i], b = items[j];
                    if (a.Cat == CAT_MAP || b.Cat == CAT_MAP) return false;
                    if (a.Cat != b.Cat && a.Cat != CAT_MISC && b.Cat != CAT_MISC) return false;
                    string sa = (a.Subject ?? "").Trim(), sb = (b.Subject ?? "").Trim();
                    if (sa.Length == 0 || sb.Length == 0) continue;   // 一边没认出内容时，Sub 多半只是文件夹名
                    if (sa != sb) return false;
                    string ua = (a.Sub ?? "").Trim(), ub = (b.Sub ?? "").Trim();
                    if (ua.Length > 0 && ub.Length > 0 && ua != "其他" && ub != "其他" && ua != ub) return false;
                }
            return true;
        }

        static HashSet<string> MaterialScopes(ModItem it)
        {
            return FactsOf(it).Scopes;
        }

        static bool SameSet(HashSet<string> a, HashSet<string> b)
        {
            if (a.Count == 0 || a.Count != b.Count) return false;
            foreach (string p in a) if (!b.Contains(p)) return false;
            return true;
        }

        static bool Overlaps(HashSet<string> a, HashSet<string> b)
        {
            foreach (string p in a) if (b.Contains(p)) return true;
            return false;
        }

        /// <summary>0=无内部证据；2=同一私有材质命名空间；3=整组资源路径完全相同。</summary>
        static int ContentRelation(ModItem a, ModItem b)
        {
            if (!SameTarget(a, b)) return 0;
            HashSet<string> pa = AssetSet(a, true), pb = AssetSet(b, true);
            if (pa.Count == 0 || pb.Count == 0) return 0;
            HashSet<string> aa = AssetSet(a, false), ab = AssetSet(b, false);
            if (SameSet(aa, ab)) return 3;
            return Overlaps(MaterialScopes(a), MaterialScopes(b)) ? 2 : 0;
        }

        static int Find(int[] p, int x) { while (p[x] != x) { p[x] = p[p[x]]; x = p[x]; } return x; }
        static void Union(int[] p, int a, int b) { a = Find(p, a); b = Find(p, b); if (a != b) p[b] = a; }

        /// <summary>两个名字是不是同一个 mod 的不同部件（编号、"partN"、"(2)"、颜色后缀都算）。</summary>
        static bool Similar(string a, string b)
        {
            if (a.Length == 0 || b.Length == 0) return false;
            if (a == b) return true;
            string s = a.Length <= b.Length ? a : b;
            string l = a.Length <= b.Length ? b : a;
            if (s.Length >= 6 && l.StartsWith(s, StringComparison.Ordinal)) return true;
            if (s.Length >= 8 && l.IndexOf(s, StringComparison.Ordinal) >= 0) return true;
            int lcp = 0;
            while (lcp < s.Length && s[lcp] == l[lcp]) lcp++;
            return lcp >= 8 && lcp * 10 >= s.Length * 6;
        }

        /// <summary>名字归一化：去掉各种编号，只留下「这是个什么东西」。</summary>
        public static string Norm(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Trim();
            s = System.Text.RegularExpressions.Regex.Replace(s, @"^[\s\(\[]*\d+[\s\)\]]*[\.\-_]?\s*", "");      // 1 xxx / 01. xxx
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\s*[\(\（]\s*\d+\s*[\)\）]\s*$", "");           // xxx (2)
            s = System.Text.RegularExpressions.Regex.Replace(s, @"[\s_\-]*part\s*\d+$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            s = System.Text.RegularExpressions.Regex.Replace(s, @"(?<=[\u4e00-\u9fa5])\d+$", "");                // 冷锋1
            s = System.Text.RegularExpressions.Regex.Replace(s, @"[\s_\-]+\d+$", "");                            // xxx -1
            s = System.Text.RegularExpressions.Regex.Replace(s, @"[\s\.\-_\u3000]+", "");
            return s.ToLowerInvariant();
        }

        /// <summary>本次归组里已经用掉的标题（大类+小分类+标题），防止两行同名。</summary>
        static readonly HashSet<string> _usedTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static void MakeGroup(List<ModItem> parts)
        {
            ModGroup g = new ModGroup();
            g.Parts = parts;
            g.Key = parts[0].Key;
            g.Cat = parts[0].Cat;
            g.AutoCat = g.Cat;
            g.Sub = parts[0].Sub;

            foreach (ModItem it in parts)
            {
                it.GroupKey = g.Key;
                it.Role = RoleOf(it.Name);
                g.Size += it.Size;
            }
            ApplyContentRoles(parts);
            // 主体排最前，其次必装、选配、可选
            parts.Sort(delegate(ModItem a, ModItem b)
            {
                int x = RoleRank(a.Role), y = RoleRank(b.Role);
                if (x != y) return x.CompareTo(y);
                return string.Compare(a.Name, b.Name, StringComparison.CurrentCulture);
            });

            // 分类和显示主体必须来自真正的主体，不能取决于文件枚举顺序；组 Key 保持原规则，兼容已存方案。
            ModItem groupMain = g.Main;
            if (groupMain != null)
            {
                g.Cat = groupMain.Cat;
                g.AutoCat = g.Cat;
                g.Sub = groupMain.Sub;
            }
            // 一张（套）地图是包级身份：一套里只要有一卷带 maps/*.bsp，整套就按地图算。
            // 多分卷战役常见「Part1 地图 + Part2 素材」，主件是谁不该改变它是不是地图。
            foreach (ModItem it in parts)
                if (it.Cat == CAT_MAP) { g.Cat = CAT_MAP; g.AutoCat = g.Cat; g.Sub = it.Sub; break; }
            g.Evidence = GroupEvidence(parts);

            string baseName;
            if (parts.Count == 1) baseName = CleanName(parts[0].Name);
            else baseName = SetName(parts);
            g.Name = baseName.Length > 0 ? baseName : Path.GetFileNameWithoutExtension(parts[0].Name);
            // 包内 addoninfo.txt 里通常写着作者给的中文名（「RAM7 星月夜」这种），
            // 比文件名 shu_weapon_xxx 好认，优先用它；读不到才退回文件名。
            {
                ModItem gm0 = g.Main;
                string title = gm0 == null ? "" : (gm0.AddonTitle ?? "").Trim();
                if (title.Length >= 2 && title.Length <= 60)
                {
                    // 同一大类里已经有同名标题就不用它：作者常把同一套的两个包写成同一个标题，
                    // 直接显示会出现两行一模一样的名字（用户看到「这两个应该是一个 mod」）。
                    string tag2 = g.Cat + "\u0001" + g.Sub + "\u0001" + title;
                    if (_usedTitles.Add(tag2)) g.Name = title;
                }
            }

            ModItem main = g.Main;
            if (main != null) { g.Subject = main.Subject; g.SubjectLevel = main.SubjectLevel; }

            // 战役素材卷（只有 missions/*.txt、没有 bsp）：名字后面标一句，别和真地图混在一起看不出区别。
            if (g.Cat == CAT_MAP && (g.Sub ?? "") == "配套素材" && g.Name.IndexOf("战役素材卷") < 0)
                g.Name = g.Name + "（战役素材卷）";

            Groups.Add(g);
            GroupByKey[g.Key] = g;
        }

        /// <summary>文件名随便起也能认角色：唯一带模型的是主体；内容完全相同的非模型包是互斥选配。</summary>
        static void ApplyContentRoles(List<ModItem> parts)
        {
            if (parts.Count < 2) return;
            bool namedMain = false;
            List<ModItem> models = new List<ModItem>();
            foreach (ModItem it in parts)
            {
                if (it.Role == "主体") namedMain = true;
                if (HasModel(it)) models.Add(it);
            }
            if (!namedMain && models.Count == 1) models[0].Role = "主体";
            else if (!namedMain && models.Count > 1)
            {
                // 一套里好几个模型包（eku 水手服：八人包 + 比尔躯体 + 飞行员三种姿势）：
                // 以前谁都当不上「唯一带模型」的主体，分类就跟着文件名排序落到材质包上，
                // 整套掉进「杂项 · 其他」。最大的那个模型包才是这套的主体。
                ModItem big = models[0];
                foreach (ModItem m in models) if (m.Size > big.Size) big = m;
                big.Role = "主体";
            }

            for (int i = 0; i < parts.Count; i++)
            {
                if (HasModel(parts[i]) || parts[i].Role != "必装") continue;
                HashSet<string> a = AssetSet(parts[i], false);
                for (int j = 0; j < parts.Count; j++)
                {
                    if (i == j || HasModel(parts[j])) continue;
                    if (SameSet(a, AssetSet(parts[j], false)) && ContentRelation(parts[i], parts[j]) == 3)
                    { parts[i].Role = "选配"; break; }
                }
            }
        }

        static string GroupEvidence(List<ModItem> parts)
        {
            if (parts.Count <= 1) return "单文件";
            bool exact = false, scoped = false;
            for (int i = 0; i < parts.Count; i++)
                for (int j = i + 1; j < parts.Count; j++)
                {
                    int r = ContentRelation(parts[i], parts[j]);
                    if (r == 3) exact = true;
                    else if (r == 2 && Similar(Norm(Path.GetFileNameWithoutExtension(parts[i].Name)),
                                               Norm(Path.GetFileNameWithoutExtension(parts[j].Name)))) scoped = true;
                }
            if (exact) return "包内资源关系";
            if (scoped) return "名称+资源命名空间";
            return "名称/目录兜底";
        }

        static int RoleRank(string role)
        {
            if (role == "主体") return 0;
            if (role == "必装") return 1;
            if (role == "选配") return 2;
            return 3;
        }

        /// <summary>
        /// 组合装的显示名。文件夹名经常是「含可替换部件」这类说明文字，
        /// 部件名里共用的那一段才是 mod 的真名（主体部件名）——用它。
        /// 部件名没有公共段（认不出是一套）才退回文件夹名。
        /// </summary>
        static string SetName(List<ModItem> parts)
        {
            string main = CleanName(parts[0].Name);
            if (CommonStem(parts).Length >= 4)
            {
                // 尾巴上的角色词（「模型主体」「主体」）是文件用途说明，不是名字
                foreach (string w in new string[] { "模型主体", "主文件", "模型", "主体" })
                    if (main.EndsWith(w, StringComparison.Ordinal) && main.Length > w.Length)
                    { main = main.Substring(0, main.Length - w.Length).Trim(); break; }
                if (main.Length > 0) return main;
            }
            string bn = Norm(LastSeg(Core.RelDir(parts[0].RelPath)));
            return (bn.Length > 0 && Similar(bn, Norm(Path.GetFileNameWithoutExtension(parts[0].Name))))
                ? CleanName(LastSeg(Core.RelDir(parts[0].RelPath)))
                : main;
        }

        /// <summary>一套部件的文件名共用前缀（归一化后），长说明这真是一套。</summary>
        static string CommonStem(List<ModItem> parts)
        {
            string stem = null;
            foreach (ModItem it in parts)
            {
                string n = Norm(Path.GetFileNameWithoutExtension(it.Name));
                if (n.Length == 0) return "";
                if (stem == null) { stem = n; continue; }
                int i = 0;
                while (i < stem.Length && i < n.Length && stem[i] == n[i]) i++;
                if (i < stem.Length) stem = stem.Substring(0, i);
                if (stem.Length == 0) return "";
            }
            return stem ?? "";
        }

        /// <summary>部件角色：主体 / 必装 / 选配（颜色这种互斥的）/ 可选。</summary>
        public static string RoleOf(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            if (ContainsAny(n, "主体", "主文件", "主件", "main", "core")) return "主体";
            if (ContainsAny(n, "颜色", "配色", "变体", "α", "花纹", "color")) return "选配";
            if (ContainsAny(n, "可选", "选装", "影藏", "隐藏", "配件", "附加", "模块", "扩展", "extra", "optional")) return "可选";
            return "必装";
        }

        /// <summary>显示用的干净名字：去扩展名、去开头编号、去结尾 (2)。</summary>
        public static string CleanName(string fileName)
        {
            string s = Path.GetFileNameWithoutExtension(fileName);
            // 开头的编号要「编号 + 分隔符」才洗掉。
            // 原来的写法遇到「(15连) 卡提加兰德」会把「(15」啃掉，剩个「连) 」；
            // 「30连 星野」这种编号本身带意思（30 发连狙），也不该动。
            s = System.Text.RegularExpressions.Regex.Replace(s, @"^[\s\(\[]*\d+[\s\)\]]*(?:[\.\-_]|\s)+", "");
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\s*[\(\（]\s*\d+\s*[\)\）]\s*$", "");
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\s*[-–—]+\s*$", "");   // 名字尾巴上的孤立短横
            return s.Trim();
        }

        /// <summary>勾这一行时默认装哪些部件：主体 + 必装，选配只取第一个，可选不装。</summary>
        public static List<ModItem> DefaultParts(ModGroup g)
        {
            List<ModItem> list = new List<ModItem>();
            bool picked = false;
            foreach (ModItem it in g.Parts)
            {
                if (it.Role == "可选") continue;
                if (it.Role == "选配")
                {
                    if (!picked) { list.Add(it); picked = true; }
                    continue;
                }
                list.Add(it);
            }
            if (list.Count == 0 && g.Parts.Count > 0) list.Add(g.Parts[0]);
            return list;
        }

        /// <summary>内容归组确定性自测：不读真实库、不写用户配置，文件名与内部证据分开验证。</summary>
        public static int SelfTestRecognition()
        {
            List<ModItem> oldItems = Core.ModList;
            List<ModGroup> oldGroups = Groups;
            Dictionary<string, ModGroup> oldByKey = GroupByKey;
            int bad = 0;
            // 位置表是唯一真源（树 / 翻译 / 识别归一都读它），它错了整棵树跟着错，所以先自检。
            foreach (string issue in Positions.Audit()) { bad++; Console.WriteLine("POS " + issue); }
            if (Positions.Canonical("15发连狙") != "15发木狙") { bad++; Console.WriteLine("POS 归一失败: 15发连狙"); }
            if (Positions.Canonical("药丸") != "止痛药") { bad++; Console.WriteLine("POS 归一失败: 药丸"); }
            if (Positions.Canonical("huntingrifle") != "15发木狙") { bad++; Console.WriteLine("POS 归一失败: huntingrifle"); }
            // 候选提示是一句话给新人看的：必须同时给出两个候选名
            string hint = Positions.Hint("测试_佐伊和止痛药.vpk", "", 3);
            if (hint.IndexOf("佐伊", StringComparison.Ordinal) < 0 || hint.IndexOf("止痛药", StringComparison.Ordinal) < 0)
            { bad++; Console.WriteLine("POS 提示缺候选: " + hint); }
            // 候选建议：文件名里带着玩家叫法时，要能猜出「未归类」该归到哪
            {
                bool hasZoe = false, hasPill = false;
                foreach (Positions.Row r in Positions.Suggest("测试_佐伊和止痛药.vpk", 3))
                {
                    if (r.Name == "佐伊") hasZoe = true;
                    if (r.Name == "止痛药") hasPill = true;
                }
                if (!hasZoe) { bad++; Console.WriteLine("POS 候选缺少 佐伊"); }
                if (!hasPill) { bad++; Console.WriteLine("POS 候选缺少 止痛药"); }
            }
            try
            {
                Core.ModList = new List<ModItem>();
                Groups = new List<ModGroup>();
                GroupByKey = new Dictionary<string, ModGroup>(StringComparer.OrdinalIgnoreCase);

                // 完全无意义的外部文件名：只有整组资源路径完全相同的两个包，直接判为互斥颜色。
                Core.ModList.Add(TestItem("test\\colors\\a.vpk", "医疗包", "材质", "materials/tpp_wing_medkit/color/halo.vtf"));
                Core.ModList.Add(TestItem("test\\colors\\b.vpk", "医疗包", "材质", "materials/tpp_wing_medkit/color/halo.vtf"));

                // 具体文件夹 + 唯一模型 + 识别不出来的模块：按目录组织归成一套，唯一模型成为主体。
                Core.ModList.Add(TestItem("test\\爱丽丝主题皮肤\\爱丽丝主题皮肤.vpk", "医疗包", "模型", "models/v_models/v_medkit.mdl"));
                Core.ModList.Add(TestItem("test\\爱丽丝主题皮肤\\x7.vpk", "医疗包", "材质", "materials/tpp_wing_medkit/screen.vtf"));

                // 同枪不同皮肤：共享官方模型但私有材质不同，必须各自独立。
                Core.ModList.Add(TestItem("test\\skins\\a.vpk", "AK-47", "模型,材质",
                    "models/v_models/v_rifle_ak47.mdl;materials/models/weapons/skin_a/body.vtf"));
                Core.ModList.Add(TestItem("test\\skins\\b.vpk", "AK-47", "模型,材质",
                    "models/v_models/v_rifle_ak47.mdl;materials/models/weapons/skin_b/body.vtf"));

                // 只有官方模型交集、名字又无关系：证据不足，宁可不合并。
                Core.ModList.Add(TestItem("test\\ambiguous\\a.vpk", "AK-47", "模型", "models/v_models/v_rifle_ak47.mdl"));
                Core.ModList.Add(TestItem("test\\ambiguous\\b.vpk", "AK-47", "模型", "models/v_models/v_rifle_ak47.mdl"));

                // 共享一套附件资源但主体材质不同：不是同一套，宁可拆开。
                Core.ModList.Add(TestItem("test\\shared\\a.vpk", "AK-47", "模型,材质",
                    "models/v_models/v_rifle_ak47.mdl;materials/models/boki/shared.vtf;materials/models/skin_a/body.vtf"));
                Core.ModList.Add(TestItem("test\\shared\\b.vpk", "AK-47", "模型,材质",
                    "models/v_models/v_rifle_ak47.mdl;materials/models/boki/shared.vtf;materials/models/skin_b/body.vtf"));

                // 没有私有资源可读时，原有长公共名称仍能兼容旧包。
                Core.ModList.Add(TestItem("test\\names\\【魔女之旅魔女の旅々】伊蕾娜 替换 弗朗西斯.vpk", "弗朗西斯", "模型", "models/survivors/survivor_biker.mdl"));
                Core.ModList.Add(TestItem("test\\names\\【魔女之旅魔女の旅々】伊蕾娜 可选影藏帽子.vpk", "弗朗西斯", "模型", "models/survivors/survivor_biker.mdl"));

                BuildGroups();
                ModGroup colors = null, folderSet = null;
                int skinGroups = 0, ambiguousGroups = 0, sharedGroups = 0, nameGroups = 0;
                foreach (ModGroup g in Groups)
                {
                    string path = g.Parts[0].RelPath;
                    if (path.StartsWith("test\\colors\\", StringComparison.OrdinalIgnoreCase)) colors = g;
                    else if (path.StartsWith("test\\爱丽丝主题皮肤\\", StringComparison.OrdinalIgnoreCase)) folderSet = g;
                    else if (path.StartsWith("test\\skins\\", StringComparison.OrdinalIgnoreCase)) skinGroups++;
                    else if (path.StartsWith("test\\ambiguous\\", StringComparison.OrdinalIgnoreCase)) ambiguousGroups++;
                    else if (path.StartsWith("test\\shared\\", StringComparison.OrdinalIgnoreCase)) sharedGroups++;
                    else if (path.StartsWith("test\\names\\", StringComparison.OrdinalIgnoreCase)) nameGroups++;
                }
                bad += RecogCheck(colors != null && colors.Parts.Count == 2 && colors.Evidence == "包内资源关系", "任意文件名：整组资源相同才认出颜色部件");
                bad += RecogCheck(colors != null && colors.Parts[0].Role == "选配" && colors.Parts[1].Role == "选配", "相同资源路径的颜色包自动成为互斥选配");
                bad += RecogCheck(folderSet != null && folderSet.Parts.Count == 2 && folderSet.Main != null
                    && folderSet.Main.Name == "爱丽丝主题皮肤.vpk" && folderSet.Cat == "药品" && folderSet.Sub == "医疗包", "具体文件夹中的唯一模型成为主体并继承分类");
                bad += RecogCheck(skinGroups == 2, "同枪不同皮肤不因官方模型相同而误合并");
                bad += RecogCheck(ambiguousGroups == 2, "证据不足时不猜、不合并");
                bad += RecogCheck(sharedGroups == 2, "共享附件资源的不同皮肤不误合并");
                bad += RecogCheck(nameGroups == 1, "无资源证据时保留旧名称兼容兜底");

                // 2026-11-20 定：不再把 MOD 判成「扩展」。以前按 Kinds 猜（音效 / HUD / 特效 / 脚本 /
                // 只改第一人称）算不算叠加件，猜错就是装进去了却不在该在的那一栏；现在一律当候选。
                // 要同时开走「允许多选」那个用户开关（平台恒多选）。
                // 「是不是扩展」这条判据整块删了（2026-11-20）：不再区分本体与扩展，所以没有可测的断言。

                // 内容分类：只喂路径表，不碰真 vpk。
                // 「一把枪的 HUD 图标」必须归到那把枪，不能算整套界面 —— 否则它会跑进
                // UI 界面那个单选槽，把用户整套 HUD 顶掉。
                // 地图包里夹着自己做的近战 / 枪械模型：整包仍然是地图，不能按模型名判成武器
                // （2026-11-20 用户指出：广州增城806 被判成 UZI / 近战）。
                {
                    ModIdentify.Result rm = ModIdentify.AnalyzePaths(new List<string>(
                        new string[] { "maps/zc1_m1.bsp", "models/weapons/v_smg_uzi.mdl" }));
                    bad += RecogCheck(rm.Level == "地图" && rm.Subject.Length == 0, "地图包里的自制武器模型不影响整包判地图");
                }
                // 三方图几乎都自带天空盒/地面细节贴图：带 bsp 就一定是地图，不能判成场景
                bad += RecogCheck(Classified(new string[] { "maps/zc1_m1.bsp", "materials/skybox/sky_zc_bk.vtf" }, "地图", "单张地图"),
                    "自带天空盒的地图包仍算地图");
                // 只有天空盒、没有 bsp 的才归场景
                bad += RecogCheck(Classified(new string[] { "materials/skybox/sky_night_bk.vtf" }, "场景", "天空盒"),
                    "单纯的天空盒包归场景");
                bad += RecogCheck(Classified(new string[] { "materials/vgui/hud/icon_rifle.vtf" }, "枪械", "步枪"),
                    "只改一把枪的 HUD 图标归那把枪的枪种");
                bad += RecogCheck(Classified(new string[] { "materials/vgui/hud/icon_smg.vtf" }, "枪械", "冲锋枪"),
                    "冲锋枪图标归冲锋枪");
                bad += RecogCheck(Classified(new string[] { "materials/vgui/hud/icon_tank.vtf" }, "僵尸", "特感"),
                    "特感图标归特感");
                {
                    ModIdentify.Result rt = ModIdentify.AnalyzePaths(new List<string>(
                        new string[] { "models/props_debris/concrete_chunk01a.mdl" }));
                    Positions.Row tr = Positions.Find(rt.Subject);
                    bad += RecogCheck(rt.Subject == "石头" && tr != null && tr.Sub == "特感"
                        && SlotIndex.CatOfSub(tr.Sub) == "僵尸",
                        "Tank 扔的石头认出位置（僵尸 / 特感 / 石头）");
                }
                bad += RecogCheck(Classified(new string[] { "materials/vgui/hud/health.vtf", "materials/vgui/hud/scoreboard.vtf" }, "杂项", "UI 界面"),
                    "整套 HUD 仍归界面");
                bad += RecogCheck(Classified(new string[] { "materials/vgui/hud/health.vtf", "materials/vgui/hud/icon_rifle.vtf" }, "杂项", "UI 界面"),
                    "整套 HUD 里夹一张枪图标，仍算整套界面");
                bad += RecogCheck(Classified(new string[] { "particles/blood.pcf" }, "杂项", "特效"),
                    "纯粒子归特效");
                // 弹道 / 弹痕（2026-12-02）：只换子弹本身那几样才算弹道，特效套装里顺带的曳光粒子不能拆包
                bad += RecogCheck(Classified(new string[] { "particles/tracer_rifle.pcf" }, "杂项", "弹道"),
                    "纯曳光粒子归弹道");
                bad += RecogCheck(Classified(new string[] { "materials/effects/spark.vmt", "materials/effects/spark.vtf" }, "杂项", "弹道"),
                    "只改 spark 材质（子弹火花）归弹道");
                bad += RecogCheck(Classified(new string[] { "particles/bullet_impact.pcf", "materials/effects/bullet_hit.vtf" }, "杂项", "弹道"),
                    "子弹命中粒子 + 命中贴图归弹道");
                bad += RecogCheck(Classified(new string[] { "particles/tracer_rifle.pcf", "particles/explosion.pcf" }, "杂项", "特效"),
                    "特效套装里顺带的曳光粒子仍归特效（不拆套装）");
                bad += RecogCheck(Classified(new string[] { "particles/blood_impact_01.pcf" }, "杂项", "特效"),
                    "血液 impact 不算弹道");
                bad += RecogCheck(Classified(new string[] { "sound/music/theme.wav" }, "杂项", "音效"),
                    "全局音效归音效");
                bad += RecogCheck(Classified(new string[] { "sound/weapons/ak47/gunfire.wav" }, "杂项", "音效"),
                    "认不出对象的武器音效仍按音效兜底（对象名由识别另给）");
                bad += RecogCheck(Classified(new string[] { "materials/vgui/logos/spray_01.vtf" }, "喷漆", "喷漆"),
                    "动态喷漆归喷漆，不占 UI 界面");
                bad += RecogCheck(Classified(new string[] { "models/infected/common_male_riot.mdl" }, "僵尸", "小僵尸"),
                    "非普通感染者（防暴）归小僵尸，不被普通感染者吃掉");
                bad += RecogCheck(Classified(new string[] { "models/infected/common_male_clown.mdl" }, "僵尸", "小僵尸"),
                    "非普通感染者（小丑）归小僵尸");
                bad += RecogCheck(Classified(new string[] { "models/survivors/survivor_biker.mdl" }, "人物", "弗朗西斯"),
                    "正常人物模型仍归人物（界面排除没殃及本体）");
                bad += RecogCheck(Classified(new string[] { "materials/vgui/hud/survivor_biker_portrait.vtf" }, "杂项", "UI 界面"),
                    "界面里引用角色名不算人物皮肤");
                {
                    ModIdentify.Result ra = ModIdentify.AnalyzePaths(new List<string>(
                        new string[] { "materials/models/v_models/weapons/autoshot/m4super.vtf" }));
                    bad += RecogCheck(ra.Subject == "一代连喷" && ra.Level == "材质",
                        "官方 autoshot 材质目录认出一代连喷（two_tone_silver_autoshotty）");
                    ModIdentify.Result rs = ModIdentify.AnalyzePaths(new List<string>(
                        new string[] { "materials/models/survivors/namvet/bill_color.vtf" }));
                    bad += RecogCheck(rs.Subject == "比尔" && rs.Level == "材质",
                        "按人分区的幸存者纯材质包认出具体角色");
                }

                {
                    string[] weaponMats = new string[]
                    {
                        "sniper_scout", "sniper_military", "sniper_awp", "smg_silenced", "smg_mp5", "smg",
                        "shotgun_spas", "shotgun_chrome", "rifle_sg552", "rifle_m60", "rifle_desert",
                        "rifle_ak47", "rifle", "pumpshotgun", "pistol_magnum", "pistol", "hunting_rifle", "autoshotgun"
                    };
                    List<string> matPaths = new List<string>();
                    List<string> expectedImpacts = new List<string>(new string[]
                    {
                        "鸟狙", "30发军用狙", "AWP", "MAC-10", "MP5", "UZI", "二代连喷", "铁喷", "sg552", "M60",
                        "SCAR-L", "AK-47", "M16", "木喷", "马格南", "手枪", "15发木狙", "一代连喷"
                    });
                    foreach (string n in weaponMats) matPaths.Add("materials/3ptesturik/" + n + ".vmt");
                    expectedImpacts.Sort(StringComparer.Ordinal);
                    string impact = "材质,影响:" + string.Join("/", expectedImpacts.ToArray());
                    ModIdentify.Result many = ModIdentify.AnalyzePaths(matPaths);
                    List<string> reversedMats = new List<string>(matPaths);
                    reversedMats.Reverse();
                    ModIdentify.Result manyReversed = ModIdentify.AnalyzePaths(reversedMats);
                    bad += RecogCheck(many.AmbiguousMaterial && many.Subject.Length == 0 && many.Key.Length == 0
                        && many.Level == "材质" && many.Kinds == impact, "18 种武器纯材质不猜主体，完整保留排序后的影响面");
                    bad += RecogCheck(manyReversed.Kinds == many.Kinds && manyReversed.AmbiguousMaterial,
                        "纯材质多命中不受目录顺序影响");
                    bad += RecogCheck(ModIdentify.AnalyzePaths(new List<string>(new string[] { "materials/3ptesturik/sniper_scout.vmt" })).Subject == "鸟狙",
                        "单一武器材质仍认出具体对象");
                    ModIdentify.Result multiInfected = ModIdentify.AnalyzePaths(new List<string>(new string[]
                        { "materials/models/infected/hunter/hunter_color.vtf", "materials/models/infected/smoker/smoker_color.vtf" }));
                    bad += RecogCheck(multiInfected.Subject == "通用" && !multiInfected.AmbiguousMaterial,
                        "多特感纯材质仍归通用，不被武器歧义规则清空");
                    bad += RecogCheck(ModIdentify.CacheRoundTrip(many), "纯材质歧义标记与影响面能穿过识别缓存");
                    ModIdentify.GuessFromText(many, "鸟狙", "文件名");
                    bad += RecogCheck(many.Subject.Length == 0 && many.Key.Length == 0, "纯材质歧义结果不被文件名兜底覆盖");

                    ModIdentify.Result wood = ModIdentify.AnalyzePaths(new List<string>(new string[]
                        { "models/w_models/weapons/w_shotgun.mdl", "models/v_models/v_pumpshotgun.mdl" }));
                    ModIdentify.Result chrome = ModIdentify.AnalyzePaths(new List<string>(new string[]
                        { "models/v_models/v_shotgun_chrome.mdl", "models/w_models/weapons/w_pumpshotgun_a.mdl" }));
                    bad += RecogCheck(wood.Subject == "木喷" && wood.Kinds == "模型", "木喷视角/世界模型配对不产生假附带");
                    bad += RecogCheck(chrome.Subject == "铁喷" && chrome.Kinds == "模型", "铁喷视角/世界模型配对不产生假附带");
                    bad += RecogCheck(ModIdentify.AnalyzePaths(new List<string>(new string[] { "models/w_models/weapons/w_shotgun.mdl" })).Subject == "铁喷"
                        && ModIdentify.AnalyzePaths(new List<string>(new string[] { "models/w_models/weapons/w_pumpshotgun_a.mdl" })).Subject == "木喷",
                        "只带世界模型时保持原有映射");
                    ModIdentify.Result pairedPlus = ModIdentify.AnalyzePaths(new List<string>(new string[]
                        { "models/v_models/v_pumpshotgun.mdl", "models/w_models/weapons/w_shotgun.mdl", "models/v_models/v_rifle_ak47.mdl" }));
                    bad += RecogCheck(pairedPlus.Subject == "木喷" && pairedPlus.Kinds == "模型,附带:AK-47",
                        "官方模型配对只消除同件假主体，保留真实附带武器");
                }

                // 同名伴随文件：vpk 旁边的配图要认得出来（删/改名时一起带走），别把别人的图误收进来
                string sideDir = Path.Combine(Path.GetTempPath(), "l4d2sides-" + Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(sideDir);
                    string vside = Path.Combine(sideDir, "a.vpk");
                    File.WriteAllBytes(vside, new byte[] { 0x34, 0x12 });
                    File.WriteAllBytes(Path.Combine(sideDir, "a.jpg"), new byte[] { 1 });
                    File.WriteAllBytes(Path.Combine(sideDir, "a.meta"), new byte[] { 2 });
                    File.WriteAllBytes(Path.Combine(sideDir, "b.jpg"), new byte[] { 3 });
                    bad += RecogCheck(Work.Sides(vside).Count == 2, "同名伴随文件认得出（a.jpg + a.meta，不误收 b.jpg）");
                }
                finally { try { Directory.Delete(sideDir, true); } catch { } }
            }
            catch (Exception ex) { bad++; Core.Log("FAIL", "RECOGSELF 异常: " + ex.Message); }
            finally
            {
                Core.ModList = oldItems;
                Groups = oldGroups;
                GroupByKey = oldByKey;
            }
            Core.Log(bad == 0 ? "OK" : "FAIL", "RECOGSELF 完成，失败 " + bad + " 项");
            return bad;
        }

        static ModItem TestItem(string rel, string subject, string kinds, string assets)
        {
            ModItem it = new ModItem();
            it.RelPath = rel;
            it.Key = rel;
            it.Name = Path.GetFileName(rel);
            it.Subject = subject;
            it.Sub = subject;
            it.Kinds = kinds;
            it.AssetPaths = assets;
            if (subject == "医疗包") it.Cat = CAT_MED;
            else if (subject == "弗朗西斯") it.Cat = CAT_CHAR;
            else it.Cat = CAT_GUN;
            return it;
        }

        static int RecogCheck(bool ok, string name)
        {
            Core.Log(ok ? "OK" : "FAIL", "RECOGSELF " + name);
            return ok ? 0 : 1;
        }


        /// <summary>自检用：给一份 vpk 目录表，看内容分类判成什么。</summary>
        static bool Classified(string[] paths, string cat, string sub)
        {
            string c0, s0;
            if (!ModIdentify.ClassifyPaths(new List<string>(paths), out c0, out s0)) return false;
            return c0 == cat && s0 == sub;
        }

        /// <summary>
        /// 识别快照：每个 vpk 一行「路径 大类 小分类 识别结果 命中键」。
        /// 写基线（--dumpid=文件）和差量核对（--idcheck=文件）共用这一份口径，
        /// 免得两边各拼一套字段、比出来的差异全是格式噪声。
        /// </summary>
        public static List<string[]> IdentifySnapshot()
        {
            List<string[]> rows = new List<string[]>();
            foreach (ModGroup g in Groups)
                foreach (ModItem it in g.Parts)
                    rows.Add(new string[] { it.RelPath ?? "", it.Cat ?? "", it.Sub ?? "", it.Subject ?? "", it.SubjectKey ?? "",
                        it.Subject.Length > 0 ? "" : Candidates(it) });
            rows.Sort(delegate(string[] x, string[] y) { return string.CompareOrdinal(x[0], y[0]); });
            return rows;
        }

        /// <summary>把识别快照写成基线文件（TSV，首行表头）。</summary>
        public static string DumpIdentifyTo(string path)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("路径\t大类\t小分类\t识别结果\t键\t候选");
            foreach (string[] r in IdentifySnapshot()) sb.AppendLine(string.Join("\t", r));
            Core.WriteAllTextAtomic(path, sb.ToString(), new UTF8Encoding(true));
            return path;
        }

        /// <summary>
        /// 拿当前识别结果跟基线比。只有「同一个包被判到别的位置」算失败；
        /// 新增 / 消失是用户增删 MOD 的正常现象，只报告不拦。
        /// </summary>
        public static int CheckIdentify(string baselinePath)
        {
            if (string.IsNullOrEmpty(baselinePath) || !File.Exists(baselinePath))
            {
                Console.WriteLine("idcheck: 找不到基线文件: " + baselinePath);
                return -1;
            }
            Dictionary<string, string> want = ReadSnapshot(baselinePath);
            Dictionary<string, string> cur = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string[] r in IdentifySnapshot()) cur[r[0]] = string.Join("|", r, 1, 4);
            int changed = 0, gone = 0, added = 0, shown = 0;
            foreach (KeyValuePair<string, string> kv in want)
            {
                string now;
                if (!cur.TryGetValue(kv.Key, out now)) { gone++; continue; }
                if (string.Equals(now, kv.Value, StringComparison.Ordinal)) continue;
                changed++;
                if (shown++ < 20) Console.WriteLine("改判 " + kv.Key + "\n   旧 " + kv.Value + "\n   新 " + now);
            }
            foreach (KeyValuePair<string, string> kv in cur) if (!want.ContainsKey(kv.Key)) added++;
            Console.WriteLine("idcheck: 基线 " + want.Count + " 条 / 当前 " + cur.Count + " 条；改判 " + changed + "、消失 " + gone + "、新增 " + added);
            Console.WriteLine(changed == 0 ? "idcheck PASS" : "idcheck FAIL（有 " + changed + " 条被判到别的位置）");
            return changed;
        }

        /// <summary>
        /// 给「认不出」的包提 2~3 个候选位置：拿文件名 + addoninfo 标题去对位置表的名字和别名。
        /// 只输出「路径|大类|小分类|识别结果|键|候选」，候选形如「佐伊,止痛药」。
        /// </summary>
        private static string Candidates(ModItem it)
        {
            List<Positions.Row> hit = Positions.Suggest((it.Name ?? "") + " " + (it.AddonTitle ?? ""), 3);
            List<string> names = new List<string>();
            foreach (Positions.Row r in hit) names.Add(r.Name);
            return string.Join(",", names.ToArray());
        }

        private static Dictionary<string, string> ReadSnapshot(string path)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string[] lines = File.ReadAllLines(path, Encoding.UTF8);
            for (int i = 1; i < lines.Length; i++)      // 首行表头
            {
                string[] c = lines[i].Split('\t');
                if (c.Length < 5) continue;
                map[c[0]] = c[1] + "|" + c[2] + "|" + c[3] + "|" + c[4];
            }
            return map;
        }

        /// <summary>读不出内容的 vpk 数量（目录表 0 条）：界面提示和日志用。</summary>
        internal static int BrokenCount = -1;

        /// <summary>
        /// 扫完库立刻点名：哪些 vpk 连目录表都读不出来（多半是下载不完整 / 格式不认识）。
        /// 压缩包里的 vpk 不算 —— 7z 读不出目录表是已知限制。
        /// 以前这类包和「认不出位置」混在一起，静默躺在库里，新人只会觉得「装了没反应」。
        /// </summary>
        public static void ReportBroken()
        {
            List<string> names = new List<string>();
            int n = 0;
            int ws = 0;
            foreach (ModItem it in Core.ModList)
            {
                if (it.IsArchive) continue;
                // Steam 创意工坊的 .vpk 是加密包装，任何工具都读不出目录表 —— 这是格式，不是坏包
                if ((it.RelPath ?? "").IndexOf("workshop", StringComparison.OrdinalIgnoreCase) >= 0) { ws++; continue; }
                if (it.Entries > 0) continue;
                if (it.Name == null || !it.Name.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase)) continue;
                n++;
                if (names.Count < 5) names.Add(it.Name);
            }
            BrokenCount = n;
            if (ws > 0) Core.Log("INFO", "有 " + ws + " 个创意工坊包读不出内容（Steam 加密格式，只按文件名认）");
            if (n == 0) return;
            Core.Log("WARN", "有 " + n + " 个 vpk 读不出内容（目录表 0 条，多半是下载不完整）："
                + string.Join("、", names.ToArray()) + (n > names.Count ? " 等" : ""));
        }

        /// <summary>自测用：把每个 MOD 的识别结果铺成一张表，人眼核错用。</summary>
        public static string DumpIdentify()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("大类\t小分类\t名字\t识别结果\t键\t部件\t路径\t归组依据\t证据链");
            foreach (ModGroup g in Groups)
            {
                ModItem m = g.Main;
                sb.Append(g.Cat).Append('\t')
                  .Append(g.Sub).Append('\t')
                  .Append(g.Name).Append('\t')
                  .Append(g.Subject).Append('\t')
                  .Append(m == null ? "" : (m.SubjectKey ?? "")).Append('\t')
                  .Append(g.Parts.Count).Append('\t')
                  .Append(m == null ? "" : m.RelPath).Append('\t')
                  .Append(g.Evidence).Append('\t')
                  .Append(g.Main == null ? "" : (g.Main.SubjectTrace ?? "")).AppendLine();
            }
            string f = Path.Combine(Core.LogDir, "识别清单.tsv");
            Core.WriteAllTextAtomic(f, sb.ToString(), new UTF8Encoding(true));

            // 明细：每个 vpk 单独一行，看套装里有没有部件被认错
            StringBuilder d = new StringBuilder();
            d.AppendLine("所在MOD\t部件角色\t部件名\t大类\t小分类\t识别结果\t键\t路径\t证据链");
            foreach (ModGroup g in Groups)
                foreach (ModItem it in g.Parts)
                    d.Append(g.Name).Append('\t')
                     .Append(it.Role).Append('\t')
                     .Append(it.Name).Append('\t')
                     .Append(it.Cat).Append('\t')
                     .Append(it.Sub).Append('\t')
                     .Append(it.Subject).Append('\t')
                     .Append(it.SubjectKey ?? "").Append('\t')
                     .Append(it.RelPath).Append('\t')
                     .Append(it.SubjectTrace).AppendLine();
            Core.WriteAllTextAtomic(Path.Combine(Core.LogDir, "识别明细.tsv"), d.ToString(), new UTF8Encoding(true));
            return f;
        }
    }
}
