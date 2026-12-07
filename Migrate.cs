using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Installer
{
    /// <summary>
    /// 「把 Steam 订阅搬进 addons」（2026-12-04）。
    ///
    /// 为什么要这一个动作：订阅的 vpk 躺在 left4dead2\addons\workshop\&lt;id&gt;.vpk，
    /// 游戏每次启动都要等 Steam 逐条核对订阅，进图前那几十秒就是它。搬到 left4dead2\addons\
    /// 之后游戏直接读，不用等；同时把工坊 ID 记进 idmap，封面、详情、查更新全都还在。
    ///
    /// 用户 2026-12-04 明确要「剪切」：复制 → 核对大小 → 删掉订阅里的原件。
    /// 顺序不能反 —— 副本没落盘、大小没对上之前，原件一个字节都不动。
    ///
    /// 为什么单独一个文件：它只碰 addons 和 idmap，和主界面/画廊没有任何耦合；
    /// 独立成文件既方便单独自检，也不会和别人正在改的窗口代码撞车。
    /// </summary>
    internal static class Migrate
    {
        /// <summary>一个待搬的 vpk（一个订阅可能带好几个，一个算一条）。</summary>
        internal sealed class Item
        {
            public string Id = "";
            public string Src = "";
            public string SrcName = "";
            public string Title = "";
            public long Size;
            public string Want = "";        // 预算出来的目标文件名（含 .vpk）
            public string Skip = "";        // 非空 = 这次不搬，原因是这个
            public long UpdatedForMap;      // 原件时间（删之前记下，写 idmap 用）
        }

        /// <summary>搬完的账：搬了几个、跳过几个、失败几个、共多少字节。</summary>
        internal sealed class Result
        {
            public int Moved;
            public int Skipped;
            public int Failed;
            public long Bytes;
            public List<string> Lines = new List<string>();
        }

        // ---------------------------------------------------------- 路径

        /// <summary>游戏 addons 目录；没配游戏目录返回空串。</summary>
        internal static string AddonsDir()
        {
            string root = "";
            try { root = Core.Cfg == null ? "" : (Core.Cfg.GameRoot ?? "").Trim(); }
            catch { root = ""; }
            if (root.Length == 0) return "";
            return Path.Combine(Path.Combine(root, "left4dead2"), "addons");
        }

        static bool AllDigits(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c < '0' || c > '9') return false;
            }
            return true;
        }

        /// <summary>秒级 Unix 时间。.NET 4.0 没有 ToUnixTimeSeconds，自己算。</summary>
        static long UnixOf(DateTime utc)
        {
            return (long)(utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        // ---------------------------------------------------------- 扫描

        /// <summary>
        /// 扫一遍订阅目录，给出「能搬什么、跳过什么」。
        /// 只读，不写任何文件；界面拿它来报数字、给确认框用。
        /// </summary>
        internal static List<Item> Scan()
        {
            List<Item> list = new List<Item>();
            string addons = AddonsDir();
            if (addons.Length == 0) return list;

            // 摊平成 (工坊ID, vpk 路径)：L4D2 的订阅是 addons\workshop\<id>.vpk 扁平文件，
            // 也兼容 <id>\ 子目录的写法（万一哪天客户端换布局）。
            List<KeyValuePair<string, string>> pairs = new List<KeyValuePair<string, string>>();
            HashSet<string> seenPath = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in Catalog.WorkshopRoots())
            {
                try
                {
                    foreach (string dir in Directory.GetDirectories(root))
                    {
                        string id = Path.GetFileName(dir);
                        if (!AllDigits(id)) continue;                 // 只认数字 ID
                        foreach (string v in Directory.GetFiles(dir, "*.vpk", SearchOption.TopDirectoryOnly))
                            if (seenPath.Add(v)) pairs.Add(new KeyValuePair<string, string>(id, v));
                    }
                    foreach (string v in Directory.GetFiles(root, "*.vpk", SearchOption.TopDirectoryOnly))
                    {
                        string id = Path.GetFileNameWithoutExtension(v);
                        if (!AllDigits(id)) continue;                 // 只认 <工坊ID>.vpk
                        if (seenPath.Add(v)) pairs.Add(new KeyValuePair<string, string>(id, v));
                    }
                }
                catch { }
            }
            if (pairs.Count == 0) return list;

            // addons 里现在有什么（同名就跳过，不覆盖用户已有的东西）
            HashSet<string> have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (Directory.Exists(addons))
                    foreach (string f in Directory.GetFiles(addons, "*.vpk", SearchOption.TopDirectoryOnly))
                        have.Add(Path.GetFileName(f));
            }
            catch { }

            // 我们搬过/下过的记录：id 已在 idmap 且文件还在 addons，就当搬过
            Dictionary<string, Workshop.DownloadRec> known =
                new Dictionary<string, Workshop.DownloadRec>(StringComparer.Ordinal);
            try
            {
                foreach (Workshop.DownloadRec r in Workshop.LoadIndex())
                    if (r != null && r.Id.Length > 0 && r.DeletedAt <= 0) known[r.Id] = r;
            }
            catch { }

            // 这一批内部也不许撞名（同一订阅里两个包标题一样时）
            Dictionary<string, bool> planned = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

            foreach (KeyValuePair<string, string> p in pairs)
            {
                string id = p.Key;
                string v = p.Value;
                Item it = new Item();
                    it.Id = id;
                    it.Src = v;
                    it.SrcName = Path.GetFileName(v);
                    try { it.Size = new FileInfo(v).Length; }
                    catch { it.Size = 0; }

                    string title = "";
                    try
                    {
                        Vpk.AddonMeta m = Vpk.ReadAddonInfo(v);
                        if (m != null && m.Title != null) title = m.Title.Trim();
                    }
                    catch { }
                    it.Title = title;
                    // SafeFileName 已经带 .vpk 后缀，别再拼一次
                    it.Want = Workshop.SafeFileName(title, id);

                    if (have.Contains(it.Want)) it.Skip = "addons 里已经有同名文件";
                    else if (planned.ContainsKey(it.Want)) it.Skip = "这批里有两个包同名";
                    else
                    {
                        Workshop.DownloadRec rec;
                        if (known.TryGetValue(id, out rec) && rec.File.Length > 0 && have.Contains(rec.File))
                            it.Skip = "已经搬过";
                    }
                    if (it.Skip.Length == 0) planned[it.Want] = true;
                    list.Add(it);
            }
            return list;
        }

        /// <summary>这一批里能真搬的条数 / 跳过的条数 / 总字节。</summary>
        internal static void Tally(List<Item> plan, out int movable, out int skipped, out long bytes)
        {
            movable = 0;
            skipped = 0;
            bytes = 0;
            if (plan == null) return;
            foreach (Item it in plan)
            {
                if (it == null) continue;
                if (it.Skip.Length > 0) { skipped++; continue; }
                movable++;
                bytes += it.Size;
            }
        }

        // ---------------------------------------------------------- 搬

        /// <summary>
        /// 真搬。step(已完成, 总数, 当前文件名) 用来刷进度，可为 null。
        /// 每条都是「复制 → 核对大小 → 删原件」；任何一步失败都保留原件、记一行失败原因。
        /// 全部走完统一写 idmap 和 addonlist（一次写，不让游戏读到半截）。
        /// </summary>
        internal static Result Run(List<Item> plan, Action<int, int, string> step)
        {
            Result res = new Result();
            string addons = AddonsDir();
            if (addons.Length == 0) throw new InvalidOperationException("还没设置游戏目录，找不到 addons");
            Directory.CreateDirectory(addons);

            List<Item> moved = new List<Item>();
            List<string> names = new List<string>();
            int total = plan == null ? 0 : plan.Count;
            int done = 0;

            foreach (Item it in plan)
            {
                done++;
                if (it.Skip.Length > 0)
                {
                    res.Skipped++;
                    res.Lines.Add("跳过 · " + it.SrcName + "（" + it.Skip + "）");
                    if (step != null) step(done, total, it.SrcName);
                    continue;
                }

                try
                {
                    string dest = Path.Combine(addons, it.SrcName);
                    if (File.Exists(dest))
                    {
                        res.Skipped++;
                        res.Lines.Add("跳过 · " + it.SrcName + "（addons 里已有同名）");
                        if (step != null) step(done, total, it.SrcName);
                        continue;
                    }

                    File.Copy(it.Src, dest, false);
                    long got = 0;
                    try { got = new FileInfo(dest).Length; }
                    catch { got = -1; }
                    if (got != it.Size)
                    {
                        // 半截副本绝不留下：删掉刚复制的那份，原件照旧
                        try { File.Delete(dest); } catch { }
                        res.Failed++;
                        res.Lines.Add("失败 · " + it.SrcName + "（复制后大小不一致："
                            + got + " ≠ " + it.Size + "，原件没动）");
                        if (step != null) step(done, total, it.SrcName);
                        continue;
                    }

                    // 原件时间在删之前算：idmap 的 updated 靠它，删完就没得看了
                    long updated = 0;
                    try { updated = UnixOf(File.GetLastWriteTimeUtc(it.Src)); }
                    catch { }
                    it.UpdatedForMap = updated;

                    // 按包内标题改名（内部会处理同名 (2)）；读不出标题就保留订阅原名
                    string final = Workshop.RenameToAddonTitle(dest);
                    if (string.IsNullOrEmpty(final)) final = it.SrcName;

                    // 剪切：副本已经落盘、大小对过，才删订阅里的原件
                    try { File.Delete(it.Src); }
                    catch (Exception ex1)
                    {
                        res.Lines.Add("提示 · " + it.SrcName + " 已搬好，但订阅里的原件删不掉："
                            + ex1.Message + "（去 Steam 取消订阅也会清掉）");
                    }

                    it.Want = final;
                    it.Size = got;
                    moved.Add(it);
                    names.Add(final);
                    res.Moved++;
                    res.Bytes += got;
                    res.Lines.Add("搬好 · " + it.SrcName + " → " + final);
                }
                catch (Exception ex)
                {
                    res.Failed++;
                    res.Lines.Add("失败 · " + it.SrcName + "：" + ex.Message);
                }
                if (step != null) step(done, total, it.SrcName);
            }

            // 记下载史：搬过来的包在程序眼里就是「我们自己下的」，状态/封面/查更新全按工坊 ID 走
            foreach (Item it in moved)
            {
                try { Workshop.RememberDownload(it.Id, it.Want, it.UpdatedForMap, it.Size); }
                catch { }
            }

            // 一次写进 addonlist：搬过来的默认打开（用户点这一步就是为了用）
            if (names.Count > 0)
            {
                try
                {
                    Dictionary<string, bool> on = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                    foreach (string n in names) on[n] = true;
                    if (!AddonList.Write(Core.Cfg.GameRoot, on))
                        res.Lines.Add("提示 · addonlist.txt 没写进去（游戏开着或被占用），进游戏前重开一次程序再点");
                }
                catch (Exception ex2)
                {
                    res.Lines.Add("提示 · addonlist.txt 写入失败：" + ex2.Message);
                }
            }
            return res;
        }

        // ---------------------------------------------------------- 自检（--migrateself）

        static int Fail(int bad, string what)
        {
            Console.WriteLine("[FAIL] migrate: " + what);
            try { Core.Log("FAIL", "migrate: " + what); } catch { }
            return bad + 1;
        }

        /// <summary>
        /// 在 C:\temp 造一个假 Steam 目录跑全套：搬得走、改名对、原件删掉、
        /// 重名与已搬过的跳过、idmap 记上、重跑幂等。不碰真游戏目录、不改配置。
        /// </summary>
        internal static int SelfTest()
        {
            int bad = 0;
            string oldLog = Core.LogDir;
            string oldRoot = "";
            try { oldRoot = Core.Cfg.GameRoot; }
            catch { }
            string root = Path.Combine(@"C:\temp", "migrateself-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                string game = Path.Combine(root, "Left 4 Dead 2");
                string addons = Path.Combine(game, "left4dead2", "addons");
                string ws = Path.Combine(addons, "workshop");       // L4D2 的唯一位置：addons\workshop
                Directory.CreateDirectory(addons);
                Directory.CreateDirectory(ws);
                File.WriteAllText(Path.Combine(game, "left4dead2", "addonlist.txt"),
                    "\"AddonList\"\r\n{\r\n}\r\n", new UTF8Encoding(false));

                // 222：一个订阅两个包 —— 放进 <id>\ 子目录模拟（扁平形态一个 ID 只有一个文件）
                Directory.CreateDirectory(Path.Combine(ws, "222"));

                // 111：普通单包（扁平 <id>.vpk，L4D2 的真实形态）
                File.WriteAllBytes(Path.Combine(ws, "111.vpk"),
                    Work.BuildTinyVpk("\"AddonInfo\"\r\n{\r\n\tAddonTitle \"测试MOD甲\"\r\n}\r\n", true));
                // 222：一个订阅两个包
                File.WriteAllBytes(Path.Combine(ws, "222", "222.vpk"),
                    Work.BuildTinyVpk("\"AddonInfo\"\r\n{\r\n\tAddonTitle \"测试MOD乙\"\r\n}\r\n", false));
                File.WriteAllBytes(Path.Combine(ws, "222", "222b.vpk"),
                    Work.BuildTinyVpk("\"AddonInfo\"\r\n{\r\n\tAddonTitle \"测试MOD乙副包\"\r\n}\r\n", true));
                // 333：addons 里已经有同名 → 必须跳过
                File.WriteAllBytes(Path.Combine(ws, "333.vpk"),
                    Work.BuildTinyVpk("\"AddonInfo\"\r\n{\r\n\tAddonTitle \"测试MOD丙\"\r\n}\r\n", true));
                File.WriteAllBytes(Path.Combine(addons, "测试MOD丙.vpk"), new byte[64]);
                // 444：idmap 记过、addons 里文件还在 → 判「已经搬过」
                File.WriteAllBytes(Path.Combine(ws, "444.vpk"),
                    Work.BuildTinyVpk("\"AddonInfo\"\r\n{\r\n\tAddonTitle \"老MOD\"\r\n}\r\n", true));
                // 555：addons\workshop\<id>.vpk 扁平订阅（L4D2 常态）
                File.WriteAllBytes(Path.Combine(ws, "555.vpk"),
                    Work.BuildTinyVpk("\"AddonInfo\"\r\n{\r\n\tAddonTitle \"测试MOD戊\"\r\n}\r\n", true));
                Core.Cfg.GameRoot = game;
                Core.LogDir = Path.Combine(root, "记录");
                Directory.CreateDirectory(Core.LogDir);
                Workshop.RememberDownload("444", "老MOD.vpk", 1700000000, 64);
                File.WriteAllBytes(Path.Combine(addons, "老MOD.vpk"), new byte[64]);

                List<Item> plan = Scan();
                if (plan.Count != 6) bad = Fail(bad, "扫描条数应为 6（111/222两个/333/444/555），实际 " + plan.Count);

                Item a = null, c = null, d = null;
                foreach (Item x in plan)
                {
                    if (x.Id == "111") a = x;
                    if (x.Id == "333") c = x;
                    if (x.Id == "444") d = x;
                }
                if (a == null || a.Skip.Length != 0) bad = Fail(bad, "111 应可搬");
                else if (a.Want != "测试MOD甲.vpk") bad = Fail(bad, "111 目标名应为 测试MOD甲.vpk，实际 " + a.Want);
                if (c == null || c.Skip.Length == 0) bad = Fail(bad, "333 应因同名被跳过");
                if (d == null || d.Skip.Length == 0) bad = Fail(bad, "444 应因已搬过被跳过");

                int movable, skipped;
                long bytes;
                Tally(plan, out movable, out skipped, out bytes);
                if (movable != 4 || skipped != 2) bad = Fail(bad, "可搬应为 4、跳过 2，实际 " + movable + "/" + skipped);

                Result r = Run(plan, null);
                if (r.Moved != 4) bad = Fail(bad, "应搬好 4 个，实际 " + r.Moved);
                if (r.Failed != 0) bad = Fail(bad, "不应有失败，实际 " + r.Failed);
                if (r.Skipped != 2) bad = Fail(bad, "应跳过 2 个，实际 " + r.Skipped);
                if (r.Bytes <= 0) bad = Fail(bad, "搬运字节数应为正");

                if (!File.Exists(Path.Combine(addons, "测试MOD甲.vpk"))) bad = Fail(bad, "addons 里没有 测试MOD甲.vpk");
                if (!File.Exists(Path.Combine(addons, "测试MOD乙.vpk"))) bad = Fail(bad, "addons 里没有 测试MOD乙.vpk");
                if (!File.Exists(Path.Combine(addons, "测试MOD乙副包.vpk"))) bad = Fail(bad, "addons 里没有 测试MOD乙副包.vpk");
                if (File.Exists(Path.Combine(ws, "111.vpk"))) bad = Fail(bad, "111 的原件应已被删（剪切）");
                if (!File.Exists(Path.Combine(addons, "测试MOD戊.vpk"))) bad = Fail(bad, "addons\\workshop 扁平订阅 555 没搬出来");
                if (File.Exists(Path.Combine(ws, "555.vpk"))) bad = Fail(bad, "555 的原件应已被删（剪切）");
                if (!File.Exists(Path.Combine(ws, "333.vpk"))) bad = Fail(bad, "333 被跳过，原件不该动");
                if (!File.Exists(Path.Combine(ws, "444.vpk"))) bad = Fail(bad, "444 被跳过，原件不该动");

                Workshop.DownloadRec rec = Workshop.FindRec("111");
                if (rec == null || rec.File != "测试MOD甲.vpk") bad = Fail(bad, "idmap 里没记上 111 → 测试MOD甲.vpk");

                // addonlist 是 ANSI(GBK) 写的，别拿 UTF-8 去读中文名 —— 用程序自己的读取接口判
                bool on1 = false;
                try
                {
                    Dictionary<string, bool> al = AddonList.ReadAll(game);
                    bool v1 = false;
                    if (al.TryGetValue("测试MOD甲.vpk", out v1)) on1 = v1;
                }
                catch { }
                if (!on1) bad = Fail(bad, "addonlist 里没把 测试MOD甲.vpk 写成开");

                // 幂等：再扫一次，刚搬过的都必须判跳过
                int again = 0;
                foreach (Item x in Scan()) if (x.Id == "111" || x.Id == "222") { if (x.Skip.Length == 0) again++; }
                if (again != 0) bad = Fail(bad, "重跑扫描还有 " + again + " 个漏判成可搬（不幂等）");

                if (bad == 0) Console.WriteLine("[OK] migrate: 搬运/改名/剪切/跳过/idmap/addonlist/幂等 全过");
            }
            catch (Exception ex)
            {
                bad = Fail(bad, "自检崩了：" + ex.GetType().Name + " " + ex.Message);
            }
            finally
            {
                try { Core.LogDir = oldLog; } catch { }
                try { if (Core.Cfg != null) Core.Cfg.GameRoot = oldRoot; } catch { }
                try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
            }
            return bad;
        }
    }
}
