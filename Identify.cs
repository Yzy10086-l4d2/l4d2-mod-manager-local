using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Installer
{
    // ---------- 从 vpk 目录表反推「这个 MOD 改了什么」 ----------
    // 依据只有一处：包里真的带了哪个模型 / HUD 图标 / 音效目录。
    // 刻意不读 addoninfo.txt 的作者自述 —— 实测作者标题与真实内容经常不符。
    public static class ModIdentify
    {
        // 第 4 刀：结构化主体（主/辅各带证据与状态；字符串 Subject 仍是投影）
        public sealed class SubjectRef
        {
            public string Object = "";
            public ConfTier Tier = ConfTier.Unknown;
            public IdStatus Status = IdStatus.Unknown;
            public string Source = "";
        }

        public class Result
        {
            private string _subject = "";
            // 识别结论统一在这里归一：识别表里就算还残留旧写法（「15发连狙」「药丸」「huntingrifle」），
            // 出了识别层就已经是 Positions.cs 里的标准名，树上不会再冒出悬空的空位。
            public string Subject
            {
                get { return _subject; }
                set { _subject = Positions.Canonical(value); }
            }
            public string Level = "";         // 依据强度：模型 / HUD图标 / 音效 / 材质
            // 证据链：这一条结论是哪条规则、命中了什么（新产品/开源协作排查用，也进识别明细）
            public string Trace = "";
            public string Key = "";           // 被替换的模型名，如 "v_rifle"（用于同枪冲突检测）
            public string Kinds = "";         // 影响面：模型,音效,HUD图标,地图...
            public bool Only1P = false;       // 模型全是第一人称 v_，世界模型没动
            public bool AnimOnly = false;     // 模型全是 anim_/gestures_（表情/动作骨架），没有一个可见本体
            public int Entries = 0;
            public string Assets = "";        // 归组证据：包内模型/材质完整路径，分号分隔
            public bool Ok = false;
            // 包内 addoninfo.txt 的原文（游戏 addons 菜单显示的名字 / 作者）。
            // 单独一个来源，不参与上面任何一条判定 —— 标题和真实内容对不上的包见得够多了。
            public string Title = "";
            public string Author = "";
            // 阶段 1：证据与置信度（附加信息，不参与既有判定）
            public readonly System.Collections.Generic.List<Evidence> Evidence = new System.Collections.Generic.List<Evidence>();
            public ConfTier Confidence = ConfTier.Unknown;
            public IdStatus Status = IdStatus.Unknown;
            public bool MultiSubject;
            public bool AmbiguousMaterial;   // 纯材质命中多个对象，无法确定唯一主体
            public readonly System.Collections.Generic.List<SubjectRef> Subjects = new System.Collections.Generic.List<SubjectRef>();
        }

        /// <summary>
        /// 识别表里登记过的全部显示名（去重，按表的优先级顺序）。
        /// 树那边拿它核对「一个都没漏」：识别得出、树上却没有位置的东西，
        /// 真出现时就会掉进未归类 —— 这份清单就是不让那种事发生的对账单。
        /// </summary>
        internal static List<string> Subjects()
        {
            List<string> list = new List<string>();
            for (int i = 0; i < RuleTable.Dict.GetLength(0); i++)
            {
                string n = RuleTable.Dict[i, 1];
                if (!list.Contains(n)) list.Add(n);
            }
            return list;
        }

        /// <summary>命中哪条特征串。同一把枪的 v_/w_/light 变体靠它归到一起。</summary>
        private static string Feature(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            // 第 2 刀：按规则行的显式 Priority 升序遍历。Priority 由原表行顺序生成，
            // 排序后的遍历顺序与改造前逐行一致；增删规则不再依赖「插队」。
            foreach (int i in RuleTable.RuleOrder)
            {
                RuleTable.RuleRow row = RuleTable.Rules[i];
                if (RuleTable.Match(s, row)) return row.Feature;
            }
            return null;
        }

        /// <summary>判断「抢的是哪个位置」用的名字：用特征串而不是原始模型名，</summary>
        /// <summary>否则 survivor_biker 和 survivor_biker_light 会被当成两个位置。</summary>
        private static string KeyOf(string raw)
        {
            string f = Feature(raw);
            return f != null ? f : raw;
        }

        private static string Lookup(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            foreach (int i in RuleTable.RuleOrder)
            {
                RuleTable.RuleRow row = RuleTable.Rules[i];
                if (RuleTable.Match(s, row)) return row.Subject;
            }
            return null;
        }

        // 游戏里的 HUD 物件图标就这一个人位置：materials/vgui/hud/icon_<对象名>.vtf。
        // 名字掏出来交给 Lookup 就能知道画的是哪件东西（一把枪 / 一只特感 / 一个医疗包）。
        private static bool IsHudIconPath(string p, out string iconName)
        {
            iconName = "";
            const string pre = "materials/vgui/hud/icon_";
            if (!p.StartsWith(pre, StringComparison.Ordinal)) return false;
            if (!p.EndsWith(".vtf", StringComparison.Ordinal)) return false;
            iconName = p.Substring(pre.Length, p.Length - 4 - pre.Length);
            return iconName.Length > 0;
        }

        /// <summary>官方目标路径不是「同一套」的私有证据：所有 AK 皮肤都写同一个 v_rifle_ak47.mdl。</summary>
        internal static bool IsStockAsset(string p)
        {
            if (string.IsNullOrEmpty(p)) return true;
            p = p.Replace('\\', '/').ToLowerInvariant();
            if (p.EndsWith(".mdl", StringComparison.Ordinal))
            {
                string n = Path.GetFileNameWithoutExtension(p);
                return Lookup(n) != null;
            }
            if (!p.StartsWith("materials/", StringComparison.Ordinal)) return false;
            if (!MatUsable(p)) return true;
            // 官方模型材质目录里，只要路径确实带官方对象名，就不能当某一套 mod 的私有证据；
            // materials/tpp_wing_medkit 这类独立自定义根目录不受这个规则影响。
            return p.StartsWith("materials/models/", StringComparison.Ordinal) && Lookup(p) != null;
        }

        // 通用效果贴图不能用来判断对象
        private static bool MatUsable(string p)
        {
            return !(p.StartsWith("materials/particle/", StringComparison.Ordinal)
                  || p.StartsWith("materials/particles/", StringComparison.Ordinal)
                  || p.StartsWith("materials/decals/", StringComparison.Ordinal)
                  || p.StartsWith("materials/vgui/", StringComparison.Ordinal)
                  || p.StartsWith("materials/sprites/", StringComparison.Ordinal)
                  || p.StartsWith("materials/effects/", StringComparison.Ordinal)
                  || p.StartsWith("materials/detail/", StringComparison.Ordinal));
        }

        // 界面 / HUD 资源里的角色名不算「换了这个人」：血条、头像、计分板必然引用角色名，
        // 不排除的话一套纯界面包会被判成人物皮肤（2026-11-21 借 LytVpk 口径）。
        // 界面资源未必都在 vgui 下（materials/hud/ 这种），所以路径段叫 hud 的也一律不算。
        private static bool IsUiAssetPath(string p)
        {
            string s = p.Replace('\\', '/').ToLowerInvariant();
            if (s.EndsWith(".res", StringComparison.Ordinal)) return true;
            if (s.StartsWith("materials/vgui/", StringComparison.Ordinal)
                || s.StartsWith("materials/sprites/", StringComparison.Ordinal)
                || s.StartsWith("resource/", StringComparison.Ordinal)
                || s.StartsWith("scripts/", StringComparison.Ordinal)
                || s.StartsWith("particles/", StringComparison.Ordinal)
                || s.StartsWith("sound/ui/", StringComparison.Ordinal)) return true;
            foreach (string seg in s.Split('/'))
                if (seg == "hud") return true;
            return false;
        }

        /// <summary>
        /// 第 1 刀：把每个判定点的命中落成一条证据（只加可追溯信息，不参与判定、不改判定结果）。
        /// 调用点即判定顺序：地图 → 模型名 → 幸存者目录 → HUD图标 → 音效 → 幸存者材质目录 → 材质路径 → 文件名/标题兜底。
        /// </summary>
        private static void AddEvidence(Result r, string asset, string ruleId, string hit, string match, string subject, string level)
        {
            if (r == null) return;
            Evidence e = new Evidence();
            e.Asset = asset ?? "";
            e.RuleId = ruleId ?? "";
            e.Hit = hit ?? "";
            e.Match = match ?? "";
            e.Subject = subject ?? "";
            e.Tier = EvidenceUtil.TierOfLevel(level);
            e.Level = level;
            r.Evidence.Add(e);
        }

        /// <summary>扫一个 vpk 的目录表，攒出「改了什么」。散装 vpk 和压缩包里的 vpk 走同一套。</summary>
        private sealed class Scan
        {
            public readonly List<string> Mdls = new List<string>();
            public readonly List<string> Huds = new List<string>();
            public readonly List<string> Snds = new List<string>();
            public readonly List<string> Mats = new List<string>();
            public readonly List<string> Assets = new List<string>();
            private readonly HashSet<string> assetSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            private bool assetOverflow;
            public bool Map, Script, Particle, HasMat;
            public string MapPath;      // 命中的第一张 maps/*.bsp 路径（只作证据，不参与判定）
            public int Entries;

            public void Feed(string p)
            {
                Entries++;
                p = (p ?? "").Replace('\\', '/').ToLowerInvariant();
                // 只留归组需要的模型和材质路径；不读文件内容，也不把整张 VPK 目录塞进缓存。
                // 超过上限就放弃内容归组并走名称兜底，绝不能拿半份路径做「相同/包含」判断。
                if (!assetOverflow && (p.EndsWith(".mdl", StringComparison.Ordinal)
                    || (p.StartsWith("materials/", StringComparison.Ordinal)
                        && (p.EndsWith(".vmt", StringComparison.Ordinal) || p.EndsWith(".vtf", StringComparison.Ordinal)))))
                {
                    if (assetSet.Add(p)) Assets.Add(p);
                    if (Assets.Count > 4000) { assetOverflow = true; Assets.Clear(); assetSet.Clear(); }
                }
                if (p.EndsWith(".mdl", StringComparison.Ordinal))
                {
                    int s = p.LastIndexOf('/');
                    if (s >= 0) Mdls.Add(p.Substring(s + 1, p.Length - s - 5));
                }
                else if (p.StartsWith("materials/vgui/hud/icon_", StringComparison.Ordinal) && p.EndsWith(".vtf", StringComparison.Ordinal))
                {
                    Huds.Add(p.Substring("materials/vgui/hud/icon_".Length, p.Length - 4 - "materials/vgui/hud/icon_".Length));
                }
                else if (p.StartsWith("sound/weapons/", StringComparison.Ordinal))
                {
                    int a = "sound/weapons/".Length;
                    int b = p.IndexOf('/', a);
                    if (b > a) Snds.Add(p.Substring(a, b - a));
                }
                else if (p.StartsWith("materials/", StringComparison.Ordinal))
                {
                    HasMat = true;
                    // 通用效果贴图（血液、贴花、HUD、精灵图）对所有对象生效，不能拿来判断改了什么。
                    // 「彩色血液」的路径里有 smoker_tongue 就被判成 Smoker —— 那是血，不是 smoker。
                    if (MatUsable(p) && Mats.Count < 40) Mats.Add(p);
                }
                else if (p.StartsWith("maps/", StringComparison.Ordinal) && p.EndsWith(".bsp", StringComparison.Ordinal)) { Map = true; if (MapPath == null) MapPath = p; }
                else if (p.StartsWith("scripts/", StringComparison.Ordinal)) Script = true;
                else if (p.StartsWith("particles/", StringComparison.Ordinal)) Particle = true;
            }

            public Result Finish()
            {
                Result r = new Result();
                r.Entries = Entries;

                // 地图包优先（2026-11-20 用户指出：广州增城806 被判成 UZI / 近战）。
                // 包里有 maps/*.bsp，这个包就是一张（套）地图；包里夹的武器模型、HUD 图标、
                // 音效都是地图自带的资源，不是「这个包换的是枪」。以前这里按模型名先给 Level，
                // 地图一进门就被盖上「模型」的章，后面再也翻不回来。
                if (Map)
                {
                    r.Level = "地图"; r.Trace = "规则:含 maps/*.bsp";
                    AddEvidence(r, MapPath ?? "maps/*.bsp", r.Trace, "maps/*.bsp", "prefix", "地图", r.Level);
                }
                if (!assetOverflow)
                {
                    Assets.Sort(StringComparer.OrdinalIgnoreCase);
                    r.Assets = string.Join(";", Assets.ToArray());
                }

                // 1) 模型文件名 —— 最硬的证据，换的就是它。
                //    先看 v_（视角模型）：世界模型是多个变体共用的（比如铁喷和木喷都可能带 w_pumpshotgun_a），
                //    视角模型才指名是哪一个变体。2026-11-21 用户下的铁喷包带 w_pumpshotgun_a + v_shotgun_chrome，
                //    按文件顺序先撞上世界模型就被判成木喷了。
                List<string> modelOrder = new List<string>();
                foreach (string m in Mdls) if (m.IndexOf("v_", StringComparison.OrdinalIgnoreCase) >= 0) modelOrder.Add(m);
                foreach (string m in Mdls) if (m.IndexOf("v_", StringComparison.OrdinalIgnoreCase) < 0) modelOrder.Add(m);
                List<string> found = new List<string>();
                foreach (string m in modelOrder)
                {
                    string n = Lookup(m);
                    if (n != null)
                    {
                        if (!found.Contains(n)) found.Add(n);
                        if (r.Key.Length == 0) r.Key = KeyOf(m);
                        if (r.Level.Length == 0)
                        {
                            r.Level = "模型"; r.Trace = "规则:模型名 · 命中:" + KeyOf(m);
                            AddEvidence(r, m, r.Trace, KeyOf(m), "contains", n, r.Level);
                        }
                    }
                }

                // 幸存者模型还有「按人分区」的老布局：models/survivors/namvet/namvet_deathpose.mdl，
                // 文件名里没有 survivor_namvet 这一段，只按模型名查表就漏（比尔躯体被判成未归类）。
                // 只认 models/survivors/<人名>/ 这一级，其余路径不动。
                if (found.Count == 0 && !assetOverflow)
                {
                    List<string> hit = new List<string>();
                    string hitAsset = "", hitPre = "";
                    for (int i = 0; i < RuleTable.SurvivorDirs.GetLength(0); i++)
                    {
                        string pre = "models/survivors/" + RuleTable.SurvivorDirs[i, 0] + "/";
                        bool one = false;
                        foreach (string a in Assets)
                        {
                            if (!a.EndsWith(".mdl", StringComparison.Ordinal)) continue;
                            if (a.StartsWith(pre, StringComparison.Ordinal)) { one = true; if (hitAsset.Length == 0) { hitAsset = a; hitPre = pre; } break; }
                        }
                        if (one && !hit.Contains(RuleTable.SurvivorDirs[i, 1])) hit.Add(RuleTable.SurvivorDirs[i, 1]);
                    }
                    if (hit.Count == 1)
                    {
                        found.Add(hit[0]);
                        if (r.Level.Length == 0)
                        {
                            r.Level = "模型"; r.Trace = "规则:幸存者目录 · 命中:" + hit[0];
                            AddEvidence(r, hitAsset, r.Trace, hitPre, "prefix", hit[0], r.Level);
                        }
                    }
                    else if (hit.Count > 1)
                    {
                        found.Add("幸存者");      // 一包里好几个人：八人包
                        if (r.Level.Length == 0)
                        {
                            r.Level = "模型"; r.Trace = "规则:幸存者目录 · 命中 " + hit.Count + " 人";
                            AddEvidence(r, "models/survivors/*/", r.Trace, "models/survivors/*/", "prefix", "幸存者", r.Level);
                        }
                    }
                }

                // 模型全是 v_（第一人称手持）、一个 w_（世界模型）都没有 = 只改了你看枪的那只手，
                // 世界里的枪还是原版。这条事实单独记在 Only1P 上，不塞进 Kinds ——
                // 「改了什么」要照实说，模型就是模型；能不能叠是另一件事。
                // 必须「全是 v_」：人物、地图包里也常夹一两个 v_ 模型，漏一个 w_ 就不算。
                bool viewOnly = Mdls.Count > 0 && found.Count > 0;
                if (viewOnly)
                    foreach (string m in Mdls)
                        if (!m.StartsWith("v_", StringComparison.OrdinalIgnoreCase)) { viewOnly = false; break; }
                r.Only1P = viewOnly;

                // 模型全在 models/survivors/ 下、里面至少有 anim_ / gestures_（表情/动作骨架）、
                // 又没认出任何可替换的本体模型 —— 这是 KSEP 表情平台这类「陪套」：
                // 不换人，谁都能叠。照实记在 AnimOnly 上，树那边据此把它当扩展，不当本体。
                // （这类包常夹一个 ksep.mdl 之类的辅助模型，所以不能只看文件名前缀；看路径和「有没有本体」。）
                bool animOnly = false;
                if (found.Count == 0 && !assetOverflow && Assets.Count > 0)
                {
                    bool hasAnim = false, allSurvivor = true;
                    foreach (string a in Assets)
                    {
                        if (!a.EndsWith(".mdl", StringComparison.Ordinal)) continue;
                        if (!a.StartsWith("models/survivors/", StringComparison.Ordinal)) { allSurvivor = false; break; }
                        string fn = a.Substring(a.LastIndexOf('/') + 1);
                        if (fn.StartsWith("anim_", StringComparison.OrdinalIgnoreCase)
                            || fn.StartsWith("gestures_", StringComparison.OrdinalIgnoreCase)) hasAnim = true;
                    }
                    animOnly = allSurvivor && hasAnim;
                }
                r.AnimOnly = animOnly;

                List<string> kinds = new List<string>();
                if (Map) kinds.Add("地图");
                if (Mdls.Count > 0) kinds.Add("模型");
                if (Huds.Count > 0) kinds.Add("HUD");
                if (Snds.Count > 0) kinds.Add("音效");
                if (Particle) kinds.Add("特效");
                if (Script) kinds.Add("脚本");
                if (kinds.Count == 0 && HasMat) kinds.Add("材质");
                r.Kinds = string.Join(",", kinds.ToArray());
                r.Ok = Entries > 0;

                // 2) HUD 图标名 —— 必须指名道姓才换得掉
                if (found.Count == 0)
                {
                    foreach (string h in Huds)
                    {
                        string n = Lookup(h);
                        if (n != null)
                        {
                            if (!found.Contains(n)) found.Add(n);
                            if (r.Key.Length == 0) r.Key = KeyOf(h);
                            if (r.Level.Length == 0)
                            {
                                r.Level = "HUD图标"; r.Trace = "规则:HUD图标路径 · 命中:" + KeyOf(h);
                                AddEvidence(r, "materials/vgui/hud/icon_" + h + ".vtf", r.Trace, KeyOf(h), "contains", n, r.Level);
                            }
                        }
                    }
                }
                // 3) 音效目录
                if (found.Count == 0)
                {
                    foreach (string s2 in Snds)
                    {
                        string n = Lookup(s2);
                        if (n != null)
                        {
                            if (!found.Contains(n)) found.Add(n);
                            if (r.Key.Length == 0) r.Key = KeyOf(s2);
                            if (r.Level.Length == 0)
                            {
                                r.Level = "音效"; r.Trace = "规则:音效路径 · 命中:" + KeyOf(s2);
                                AddEvidence(r, "sound/weapons/" + s2 + "/", r.Trace, KeyOf(s2), "contains", n, r.Level);
                            }
                        }
                    }
                }
                // 4) 材质路径（弱信号，只在前三级都没中时才用）
                //    4.1) 先看幸存者「按人分区」的材质目录：materials/models/survivors/namvet/bill_color.vtf
                //         必须排在通用 Lookup 前面 —— 否则路径里的 "survivors" 会先撞上 RuleTable.Dict 里的泛称 "survivor" →「幸存者」，
                //         把明明只改比尔一个人的贴图包吞成八人包。
                if (found.Count == 0)
                {
                    List<string> hit = new List<string>();
                    string hitAsset = "", hitPre = "";
                    for (int i = 0; i < RuleTable.SurvivorDirs.GetLength(0); i++)
                    {
                        string pre = "materials/models/survivors/" + RuleTable.SurvivorDirs[i, 0] + "/";
                        bool one = false;
                        foreach (string mp in Mats)
                            if (mp.StartsWith(pre, StringComparison.Ordinal)) { one = true; if (hitAsset.Length == 0) { hitAsset = mp; hitPre = pre; } break; }
                        if (one && !hit.Contains(RuleTable.SurvivorDirs[i, 1])) hit.Add(RuleTable.SurvivorDirs[i, 1]);
                    }
                    if (hit.Count == 1)
                    {
                        found.Add(hit[0]);
                        if (r.Level.Length == 0)
                        {
                            r.Level = "材质"; r.Trace = "规则:幸存者材质目录 · 命中:" + hit[0];
                            AddEvidence(r, hitAsset, r.Trace, hitPre, "prefix", hit[0], r.Level);
                        }
                    }
                    else if (hit.Count > 1)
                    {
                        found.Add("幸存者");
                        if (r.Level.Length == 0)
                        {
                            r.Level = "材质"; r.Trace = "规则:幸存者材质目录 · 命中 " + hit.Count + " 人";
                            AddEvidence(r, "materials/models/survivors/*/", r.Trace, "materials/models/survivors/*/", "prefix", "幸存者", r.Level);
                        }
                    }
                }
                if (found.Count == 0)
                {
                    foreach (string mp in Mats)
                    {
                        string n = Lookup(mp);
                        if (n != null)
                        {
                            if (!found.Contains(n)) found.Add(n);
                            if (r.Level.Length == 0)
                            {
                                r.Level = "材质"; r.Trace = "规则:材质路径 · 命中:" + mp;
                                AddEvidence(r, mp, r.Trace, KeyOf(mp), "contains", n, r.Level);
                            }
                        }
                    }
                }

                for (int i = 0; i < RuleTable.OfficialModelPairs.GetLength(0); i++)
                {
                    bool hasView = false, hasWorld = false;
                    foreach (string m in Mdls)
                    {
                        if (string.Equals(m, RuleTable.OfficialModelPairs[i, 0], StringComparison.OrdinalIgnoreCase)) hasView = true;
                        if (string.Equals(m, RuleTable.OfficialModelPairs[i, 1], StringComparison.OrdinalIgnoreCase)) hasWorld = true;
                    }
                    if (!hasView || !hasWorld) continue;
                    string worldSubject = Lookup(RuleTable.OfficialModelPairs[i, 1]);
                    if (Lookup(RuleTable.OfficialModelPairs[i, 0]) == RuleTable.OfficialModelPairs[i, 2]
                        && worldSubject != RuleTable.OfficialModelPairs[i, 2])
                    {
                        bool otherEvidence = false;
                        foreach (string m in Mdls)
                        {
                            if (string.Equals(m, RuleTable.OfficialModelPairs[i, 1], StringComparison.OrdinalIgnoreCase)) continue;
                            if (Lookup(m) == worldSubject) { otherEvidence = true; break; }
                        }
                        if (!otherEvidence) found.Remove(worldSubject);
                    }
                }

                // 一个包里塞了好几样东西时：归「主件」，其余记成附带影响（用户 2026-11-16 定 A 方案）。
                // 主件 = 模型出现次数最多的；次数相同保留最先命中的（表里具体型号排在泛称前）。
                if (found.Count == 0 || Map) { r.Subject = ""; r.Key = ""; }
                else if (Mdls.Count == 0 && Huds.Count == 0 && Snds.Count == 0
                    && r.Level == "材质" && found.Count > 1
                    && found.TrueForAll(delegate(string n)
                    {
                        Positions.Row row = Positions.Find(n);
                        return row != null && (row.Sub == "步枪" || row.Sub == "冲锋枪" || row.Sub == "霰弹枪"
                            || row.Sub == "狙击枪" || row.Sub == "特殊武器" || row.Sub == "投掷物"
                            || row.Sub == "手枪" || row.Sub == "近战" || row.Sub == "弹药升级");
                    }))
                {
                    r.AmbiguousMaterial = true;
                    r.Subject = ""; r.Key = "";
                    List<string> impacted = new List<string>(found);
                    impacted.Sort(StringComparer.Ordinal);
                    r.Kinds += (r.Kinds.Length > 0 ? "," : "") + "影响:" + string.Join("/", impacted.ToArray());
                }
                else
                {
                    string main = found[0];
                    if (found.Count > 1)
                    {
                        int best = -1;
                        foreach (string cand in found)
                        {
                            int c = 0;
                            foreach (string m in Mdls) if (Lookup(m) == cand) c++;
                            if (c > best) { best = c; main = cand; }
                        }
                        List<string> extra = new List<string>();
                        foreach (string cand in found) if (cand != main) extra.Add(cand);
                        if (extra.Count > 0)
                            r.Kinds = (r.Kinds.Length > 0 ? r.Kinds + "," : "") + "附带:" + string.Join("/", extra.ToArray());
                    }
                    r.Subject = main;
                }
                // 覆盖 ≥2 种特感的包（高亮、彩色、红头巾这类通用效果）：对象就叫「通用」，
                // 否则槽位按第一个特感（Smoker）建，位置会显得很奇怪。
                // 地图除外：地图包里天然带一堆特感/角色素材，写「通用」会把地图的身份盖掉
                // （河南二七广场实测被写成「地图 · 通用」）。地图的对象一直是空的。
                try
                {
                    HashSet<string> tset = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string a in Assets)
                    {
                        if (a.IndexOf("models/infected/", StringComparison.OrdinalIgnoreCase) < 0
                            && a.IndexOf("materials/models/infected/", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        for (int i = 0; i < RuleTable.InfectKeys.GetLength(0); i++)
                            if (a.IndexOf(RuleTable.InfectKeys[i, 0], StringComparison.OrdinalIgnoreCase) >= 0)
                                tset.Add(RuleTable.InfectKeys[i, 1]);
                    }
                    if (tset.Count > 1 && !Map && !r.AmbiguousMaterial) { r.Subject = "通用"; r.Key = "c:通用"; r.MultiSubject = true; }
                }
                catch { }
                // 阶段 1：置信/状态照旧（判定结果不变）。证据已按判定顺序在各自判定点逐条记录，见 AddEvidence。
                r.Confidence = EvidenceUtil.TierOfLevel(r.Level);
                r.Status = EvidenceUtil.StatusOf(r.Subject, r.Confidence, r.MultiSubject);
                return r;
            }
        }

        // 第 4 刀：主体数组（在全部文本兜底之后调用，保证与最终 Subject 一致）
        internal static void Finalize(Result r)
        {
            if (r == null) return;
            r.Confidence = EvidenceUtil.TierOfLevel(r.Level);
            r.Status = EvidenceUtil.StatusOf(r.Subject, r.Confidence, r.MultiSubject);
            r.Subjects.Clear();
            if (!string.IsNullOrEmpty(r.Subject))
            {
                SubjectRef prim = new SubjectRef();
                prim.Object = r.Subject; prim.Tier = r.Confidence; prim.Status = r.Status; prim.Source = r.Level;
                r.Subjects.Add(prim);
            }
            if (!string.IsNullOrEmpty(r.Kinds))
            {
                int at = r.Kinds.IndexOf("附带:", StringComparison.Ordinal);
                if (at >= 0)
                {
                    string tail = r.Kinds.Substring(at + 3);
                    foreach (string part in tail.Split('/'))
                    {
                        string nm = part.Trim();
                        if (nm.Length == 0) continue;
                        SubjectRef sec = new SubjectRef();
                        sec.Object = nm; sec.Tier = ConfTier.Low; sec.Status = IdStatus.Review; sec.Source = "附带";
                        r.Subjects.Add(sec);
                    }
                }
            }
        }

        public static Result Analyze(string vpkFile)
        {
            if (string.IsNullOrEmpty(vpkFile) || !File.Exists(vpkFile)) return new Result();
            Scan sc = new Scan();
            Result r;
            try { Vpk.Walk(vpkFile, 200000, sc.Feed); r = sc.Finish(); }
            catch { return new Result(); }
            FillAddonInfo(r, vpkFile);
            UpgradeShotgunByText(r, vpkFile);
            Finalize(r);
            return r;
        }

        /// <summary>
        /// 材质路径只能判到「霰弹枪某一格」时，文件名/标题里明确写了型号的以它为准。
        /// 实测：`Scattershot 散布步枪（SPAS 霰弹枪）.vpk` 包里只有 storm_shotgun_shell.vmt，
        /// 材质会把裸 shotgun 判成铁喷；作者命名里的 SPAS 才是真型号（SPAS = 二代连喷，用户 2026-11-21 明确）。
        /// 只校正霰弹枪内部的这一格，别的枪种不碰。
        /// </summary>
        private static void UpgradeShotgunByText(Result r, string vpkFile)
        {
            // 只在"没有模型证据"时校正：模型名最硬，音效/材质/HUD/标题都可能只是泛称
            if (r == null || r.Level == "模型" || r.Subject.Length == 0) return;
            Positions.Row pr = Positions.Find(r.Subject);
            if (pr == null || pr.Sub != "霰弹枪") return;
            string text = ((System.IO.Path.GetFileNameWithoutExtension(vpkFile) ?? "") + " " + (r.Title ?? "")).ToLowerInvariant();
            string hit = null;
            if (text.IndexOf("spas", StringComparison.Ordinal) >= 0) hit = "二代连喷";
            else if (text.IndexOf("chrome", StringComparison.Ordinal) >= 0 || text.IndexOf("铁喷", StringComparison.Ordinal) >= 0) hit = "铁喷";
            else if (text.IndexOf("pumpshotgun", StringComparison.Ordinal) >= 0 || text.IndexOf("木喷", StringComparison.Ordinal) >= 0) hit = "木喷";
            else if (text.IndexOf("autoshotgun", StringComparison.Ordinal) >= 0 || text.IndexOf("一代连喷", StringComparison.Ordinal) >= 0) hit = "一代连喷";
            if (hit == null || hit == r.Subject) return;
            r.Subject = hit;
            r.Level = "文件名";
            r.Trace = "规则:文件名 · 命中:" + hit;
            string fileName = "";
            try { fileName = System.IO.Path.GetFileName(vpkFile) ?? ""; } catch { }
            AddEvidence(r, fileName, r.Trace, hit, "contains", hit, r.Level);
        }

        /// <summary>
        /// 包内 addoninfo 的标题/作者。只是「游戏里叫什么」的参考，不参与任何识别判定：
        /// 读不到（没有这个文件、在分卷里、包坏了）就留空，绝不能因此把包判成坏的。
        /// </summary>
        private static void FillAddonInfo(Result r, string vpkFile)
        {
            if (r == null) return;
            // 文件名先当线索：作者常把「（15连）」「30连」写进文件名，标题却是英文
            // （实测：`（15连） 美游athena.vpk` 标题是 Athena…(huntingrifle)，只认标题就漏了）
            try { GuessFromText(r, System.IO.Path.GetFileNameWithoutExtension(vpkFile), "文件名"); } catch { }
            try
            {
                Vpk.AddonMeta m = Vpk.ReadAddonInfo(vpkFile);
                if (m == null) return;
                r.Title = m.Title ?? "";
                r.Author = m.Author ?? "";
                GuessFromText(r, (m.Title ?? "") + " " + (m.Text ?? ""), "标题");
            }
            catch { }
        }

        /// <summary>
        /// 最后一道兜底：包里 addoninfo 的标题/描述/标签。
        /// 文件名经常是作者乱写的，但标题和描述里常写着「铁喷」「30连狙」这种玩家叫法。
        /// 只在模型和路径都没判出来时用，且不覆盖已有结论。
        /// </summary>
        internal static void GuessFromText(Result r, string text, string source)
        {
            if (r == null || string.IsNullOrEmpty(text) || r.Subject.Length > 0 || r.AmbiguousMaterial) return;
            string low = text.ToLowerInvariant();
            for (int i = 0; i < RuleTable.AliasKeys.GetLength(0); i++)
            {
                string k = RuleTable.AliasKeys[i, 0];
                bool hit = k.Length <= 3 && k[0] < 128
                    ? System.Text.RegularExpressions.Regex.IsMatch(low, "(^|[^a-z0-9])" + System.Text.RegularExpressions.Regex.Escape(k) + "([^a-z0-9]|$)")
                    : low.IndexOf(k, StringComparison.Ordinal) >= 0;
                if (!hit) continue;
                r.Subject = RuleTable.AliasKeys[i, 1];
                if (r.Level.Length == 0)
                {
                    r.Level = "标题";
                    r.Trace = "规则:" + source + " · 命中「" + k + "」";
                    // 文本兜底的证据：Asset 记被扫的那段文本（文件名 / addoninfo 标题+描述）
                    string textHit = text.Length > 120 ? text.Substring(0, 120) : text;
                    AddEvidence(r, textHit, r.Trace, k,
                        (k.Length <= 3 && k[0] < 128) ? "segment" : "contains", r.Subject, r.Level);
                }
                return;
            }
        }

        /// <summary>压缩包里的 vpk：目录表已经在手上，标题从里面再取一次，不额外解包。</summary>
        private static void FillAddonInfoFromTree(Result r, byte[] tree)        {
            if (r == null || tree == null) return;
            try
            {
                Vpk.AddonMeta m = Vpk.InfoFromTreeBuffer(tree);
                if (m == null) return;
                r.Title = m.Title ?? "";
                r.Author = m.Author ?? "";
                GuessFromText(r, (m.Title ?? "") + " " + (m.Text ?? ""), "标题");
            }
            catch { }
        }

        /// <summary>已经拿到的 vpk 目录表（压缩包里的包，只能这样读）。</summary>
        public static Result AnalyzeBuffer(byte[] tree)
        {
            if (tree == null) return new Result();
            Scan sc = new Scan();
            try { Vpk.WalkBuffer(tree, 200000, sc.Feed); } catch { return new Result(); }
            Result rb = sc.Finish();
            Finalize(rb);
            return rb;
        }

        /// <summary>只把 vpk 的目录表读出来：前 12 字节头 + tree 段，不解压正片。</summary>
        private static byte[] ReadTree(Stream s)
        {
            byte[] hdr = new byte[12];
            if (!ReadFull(s, hdr, 12)) return null;
            uint sig = BitConverter.ToUInt32(hdr, 0);
            uint ver = BitConverter.ToUInt32(hdr, 4);
            uint tree = BitConverter.ToUInt32(hdr, 8);
            if (sig != 0x55AA1234 || tree < 8 || tree > 16u * 1024 * 1024) return null;
            if (ver == 2 && !ReadFull(s, new byte[16], 16)) return null;
            byte[] buf = new byte[tree];
            if (!ReadFull(s, buf, (int)tree)) return null;
            return buf;
        }

        /// <summary>压缩包里的 vpk：把目录表读出来，剩下的跟散装 vpk 一样判。</summary>
        public static byte[] TreeOfArchive(string container, string inner)
        {
            try
            {
                if (container == null || inner == null) return null;
                if (container.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    using (System.IO.Compression.ZipArchive za = System.IO.Compression.ZipFile.OpenRead(container))
                    {
                        System.IO.Compression.ZipArchiveEntry hit = null;
                        string want = inner.Replace('\\', '/');
                        foreach (System.IO.Compression.ZipArchiveEntry e in za.Entries)
                            if (string.Equals(e.FullName.Replace('\\', '/'), want, StringComparison.OrdinalIgnoreCase)) { hit = e; break; }
                        if (hit == null) return null;
                        using (Stream s = hit.Open()) return ReadTree(s);
                    }
                }
                // 7z 拿不到包内文件的字节流：tar 往 stdout 写会报 Write error，图形版 WinRAR 也不写 stdout。
                // 改成解到临时目录、边写边读（见 TreeOf7z），目录表在文件开头，不用等整包解完。
                if (container.EndsWith(".7z", StringComparison.OrdinalIgnoreCase)) return TreeOf7z(container, inner);
                string rar = Catalog.RarExe();
                if (string.IsNullOrEmpty(rar)) return null;
                ProcessStartInfo psi = new ProcessStartInfo(rar, "p -inul -y \"" + container + "\" \"" + inner + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    // Rar.exe 偶发会卡住（杀软锁包/磁盘停顿）：读目录表放后台线程，15 秒读不完就放弃，
                    // 不然初始化线程会无限期干等，窗口一直是空白。
                    byte[] b = null;
                    System.Threading.Thread rd = new System.Threading.Thread(delegate()
                    { try { b = ReadTree(p.StandardOutput.BaseStream); } catch { } });
                    rd.IsBackground = true;
                    rd.Start();
                    if (!rd.Join(15000)) { Kill(p); return null; }
                    Kill(p);
                    return b;
                }
            }
            catch { return null; }
        }

        /// <summary>
        /// 7z 包内 vpk 的目录表：解到临时目录，文件长到够读目录表就把进程杀掉。
        /// bsdtar 解 7z 到磁盘是好的（中文名也行），但它往 stdout 写会报 Write error；
        /// 而 vpk 的目录表就在文件最前面，所以没必要等整包解完 —— 大包也只解开头那一段。
        /// </summary>
        private static byte[] TreeOf7z(string container, string inner)
        {
            string tmp = null;
            Process p = null;
            try
            {
                tmp = Path.Combine(Path.GetTempPath(), "l4d2tree-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(tmp);
                string dst = Path.Combine(tmp, inner.Replace('/', '\\').TrimStart('\\'));

                string exe, args;
                string tar = Catalog.TarExe();
                if (tar.Length > 0)
                {
                    exe = tar;
                    args = "-xf \"" + container + "\" -C \"" + tmp + "\" \"" + inner + "\"";
                }
                else
                {
                    // 没有 tar.exe（Win10 1803 以前）才退回 WinRAR：图形版能解 7z，但不写 stdout，同样只能落盘
                    string wr = Catalog.WinRarExe();
                    if (wr.Length == 0) return null;
                    exe = wr;
                    args = "x -y -idq \"" + container + "\" \"" + inner + "\" \"" + tmp + "\\\"";
                }

                ProcessStartInfo psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                p = Process.Start(psi);
                // 两个管道都得读掉：缓冲区满了子进程会停在写那一步，文件永远长不到目标长度
                Drain(p.StandardOutput);
                Drain(p.StandardError);

                byte[] hdr = WaitHead(dst, 12, 20000, p);
                if (hdr == null) return null;
                uint sig = BitConverter.ToUInt32(hdr, 0);
                uint ver = BitConverter.ToUInt32(hdr, 4);
                uint tree = BitConverter.ToUInt32(hdr, 8);
                if (sig != 0x55AA1234 || tree < 8 || tree > 16u * 1024 * 1024) return null;

                int skip = ver == 2 ? 16 : 0;
                byte[] all = WaitHead(dst, (int)(12 + skip + tree), 30000, p);
                if (all == null) return null;
                byte[] buf = new byte[tree];
                Buffer.BlockCopy(all, 12 + skip, buf, 0, (int)tree);
                return buf;
            }
            catch { return null; }
            finally
            {
                if (p != null)
                {
                    try { if (!p.HasExited) p.Kill(); } catch { }
                    try { p.Dispose(); } catch { }
                }
                if (tmp != null) { try { Directory.Delete(tmp, true); } catch { } }
            }
        }

        /// <summary>把子进程的输出读干丢掉，防止管道写满把子进程卡住。</summary>
        private static void Drain(StreamReader r)
        {
            System.Threading.Thread th = new System.Threading.Thread(delegate()
            {
                try { r.ReadToEnd(); } catch { }
            });
            th.IsBackground = true;
            th.Start();
        }

        /// <summary>
        /// 等文件长到 count 字节，再读它的前 count 字节（文件正在被解压进程写入，必须 FileShare.ReadWrite）。
        /// 进程已经退出且还不够长 = 不会再有字节来了，直接放弃，别干等到超时。
        /// </summary>
        private static byte[] WaitHead(string path, int count, int timeoutMs, Process p)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (true)
            {
                bool exited = false;
                try { exited = p == null || p.HasExited; } catch { exited = true; }
                try
                {
                    using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        if (fs.Length >= count)
                        {
                            byte[] b = new byte[count];
                            int got = 0;
                            while (got < count)
                            {
                                int r = fs.Read(b, got, count - got);
                                if (r <= 0) break;
                                got += r;
                            }
                            if (got == count) return b;
                        }
                    }
                }
                catch (FileNotFoundException) { }
                catch (IOException) { }
                if (exited) return null;
                if (sw.ElapsedMilliseconds > timeoutMs) return null;
                System.Threading.Thread.Sleep(40);
            }
        }

        /// <summary>压缩包里的 vpk 也走缓存：同一个包没变就不用再解一遍。</summary>
        public static Result AnalyzeArchiveCached(string relPath, string container, string inner)
        {
            LoadCache();
            string stamp = Stamp(container);
            string old;
            if (cache.TryGetValue(relPath, out old))
            {
                string[] c = old.Split('\t');
                if (c.Length >= 9 && c[1] == stamp)
                {
                    Result r2 = ReadResult(c);
                    if (r2 != null) return r2;
                }
                if (c.Length >= 2 && c[1] != stamp)
                    Core.Log("INFO", "识别缓存过期: " + relPath + "（旧章 " + c[1] + " → 新章 " + stamp + "）");
            }
            byte[] tree = TreeOfArchive(container, inner);
            Result r = AnalyzeBuffer(tree);
            // 标题顺手从已经拿到的目录表里取，不额外解一次包。
            // 正文在数据段的那种包这里取不到，等用户点详情时再读（见 Ui.ShowModInfo）。
            FillAddonInfoFromTree(r, tree);
            try
            {
                lock (CacheGate)
                {
                    cache[relPath] = CacheLine(relPath, stamp, r); cacheDirty = true; NewEntries++; if (NewPaths.Count < 5) NewPaths.Add(relPath);
                }
            }
            catch { }
            return r;
        }

        // ---------------- 缓存：按「相对路径 + 大小 + 修改时间」判断是否失效 ----------------
        private static Dictionary<string, string> cache = null;
        private static bool cacheDirty = false;   // 有新结论才落盘；没变化的启动不重写 8MB 缓存
        internal static int NewEntries = 0;       // 本次运行新识别的条数：每次启动都很大 = 有东西反复弄脏缓存
        internal static readonly List<string> NewPaths = new List<string>();   // 新识别的路径（前几条），用来抓「每次都重识别」的钉子户

        private static string _ruleFp;

        /// <summary>
        /// 识别规则指纹：把几张规则表（型号表 / 标题叫法 / 路径关键词 / 位置表）拼起来算哈希。
        /// 缓存文件名带上它 —— 改任何一条规则指纹就变，旧结论自动作废。
        /// 以前是手写版本号（v23），改了规则忘了 +1 就等于没改（2026-11-19 真栽过一次）。
        /// </summary>
        internal static string RuleFingerprint()
        {
            if (_ruleFp != null) return _ruleFp;
            StringBuilder sb = new StringBuilder();
            // 改了"识别逻辑"（不是规则表）就改这个串：否则表没变、指纹不变，旧缓存会继续用旧结论。
            // 2026-11-21a：模型证据 v_ 优先 + 裸 shotgun=铁喷 + 材质级霰弹枪按文件名校正（SPAS=二代连喷）
            // 2026-11-28a：缓存新增「证据 / 主体」两列，旧缓存行没有这两列，升一版整体重识别一次
            sb.Append("rules:2026-11-28a;");
            AppendTable(sb, RuleTable.Dict);
            AppendTable(sb, RuleTable.AliasKeys);
            AppendTable(sb, RuleTable.OfficialModelPairs);
            AppendTable(sb, RuleTable.InfectKeys);
            AppendTable(sb, RuleTable.SurvivorDirs);
            foreach (Positions.Row p in Positions.All)
            {
                sb.Append(p.Sub).Append('|').Append(p.Name).Append('|').Append(p.En).Append('|');
                if (p.Aliases != null) foreach (string a in p.Aliases) sb.Append(a).Append(',');
                sb.Append(';');
            }
            using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
                StringBuilder hex = new StringBuilder();
                for (int i = 0; i < 6; i++) hex.Append(h[i].ToString("x2"));
                _ruleFp = hex.ToString();
            }
            return _ruleFp;
        }

        private static void AppendTable(StringBuilder sb, string[,] t)
        {
            for (int i = 0; i < t.GetLength(0); i++)
                for (int j = 0; j < t.GetLength(1); j++) sb.Append(t[i, j]).Append('\u0001');
        }

        private static string CacheFile
        {
            // 文件名带「识别规则指纹」：改规则表或位置表，指纹就变，旧缓存自动作废，不用人记得改版本号。
            get { return Path.Combine(Core.LogDir, "identify-cache-" + RuleFingerprint() + ".tsv"); }
        }

        private static string PackAssets(string assets)
        {
            try { return Convert.ToBase64String(Encoding.UTF8.GetBytes(assets ?? "")); }
            catch { return ""; }
        }

        private static string UnpackAssets(string packed)
        {
            try { return packed.Length == 0 ? "" : Encoding.UTF8.GetString(Convert.FromBase64String(packed)); }
            catch { return ""; }
        }

        private static Result ReadResult(string[] c)
        {
            if (c.Length < 9) return null;
            Result r = new Result();
            r.Subject = c[2];
            r.Level = c[3];
            r.Key = c[4];
            r.Kinds = c[5];
            r.Only1P = c[6] == "1";
            int entries;
            int.TryParse(c[7], out entries);
            r.Entries = entries;
            r.Assets = UnpackAssets(c[8]);
            if (c.Length >= 10) r.AnimOnly = c[9] == "1";
            // 老缓存行只有 10 列：没有标题就当空，AnalyzeCached 那边会补读一次并回写
            if (c.Length >= 12) { r.Title = c[10]; r.Author = c[11]; }
            if (c.Length >= 13) r.Trace = c[12];
            if (c.Length >= 14) r.AmbiguousMaterial = c[13] == "1";
            if (c.Length >= 16)
            {
                r.Evidence.AddRange(EvidenceCodec.Parse(EvidenceCodec.FromBase64(c[14])));
                r.Subjects.AddRange(EvidenceCodec.SubjectsFromText(EvidenceCodec.FromBase64(c[15])));
            }
            r.Ok = entries > 0;
            return r;
        }

        private static string CacheLine(string relPath, string stamp, Result r)
        {
            return relPath + "\t" + stamp + "\t" + r.Subject + "\t" + r.Level + "\t" + r.Key + "\t" + r.Kinds
                 + "\t" + (r.Only1P ? "1" : "0") + "\t" + r.Entries + "\t" + PackAssets(r.Assets)
                 + "\t" + (r.AnimOnly ? "1" : "0")
                 + "\t" + (r.Title ?? "") + "\t" + (r.Author ?? "") + "\t" + (r.Trace ?? "")
                 + "\t" + (r.AmbiguousMaterial ? "1" : "0")
                 + "\t" + EvidenceCodec.ToBase64(EvidenceCodec.ToText(r.Evidence))
                 + "\t" + EvidenceCodec.ToBase64(EvidenceCodec.SubjectsToText(r.Subjects));
        }

        internal static bool CacheRoundTrip(Result r)
        {
            if (r == null) return false;
            Result copy = ReadResult(CacheLine("selftest.vpk", "stamp", r).Split('\t'));
            return copy != null && copy.Subject == r.Subject && copy.Key == r.Key && copy.Level == r.Level
                && copy.Kinds == r.Kinds && copy.AmbiguousMaterial == r.AmbiguousMaterial
                && copy.Evidence.Count == r.Evidence.Count
                && (r.Evidence.Count == 0
                    || (copy.Evidence[0].Subject == r.Evidence[0].Subject
                        && copy.Evidence[0].Tier == r.Evidence[0].Tier
                        && copy.Evidence[0].Level == r.Evidence[0].Level))
                && copy.Subjects.Count == r.Subjects.Count
                && (r.Subjects.Count == 0
                    || (copy.Subjects[0].Object == r.Subjects[0].Object
                        && copy.Subjects[0].Status == r.Subjects[0].Status));
        }

        internal static void ResetCacheForSelfTest()
        {
            cache = null;
            cacheDirty = false;
            NewEntries = 0;
            NewPaths.Clear();
        }

        private static void LoadCache()
        {
            if (cache != null) return;
            cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(CacheFile)) return;
                foreach (string line in File.ReadAllLines(CacheFile, Encoding.UTF8))
                {
                    string[] c = line.Split('\t');
                    if (c.Length < 9) continue;
                    // 「读不出」的空结论也照存照用（包括 7z）：否则像 mg42永别(1).7z 这种
                    // 每次启动都重解一遍，还把缓存弄脏逼着整表重写。
                    // 识别能力升级（比如哪天 7z 能读了）就把 CacheFile 的版本号 v17 +1，旧结论整体作废。
                    cache[c[0]] = line;
                }
            }
            catch { }
        }

        private static string Stamp(string file)
        {
            try
            {
                FileInfo fi = new FileInfo(file);
                return fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
            }
            catch { return "0|0"; }
        }

        // ============ 内容分类：只读目录表，判"大类型" ============
        // 原则：有把握才返回 true；没把握交回目录规则（不猜）
        // 这里只问「是不是枪」，细分名字统一由 RuleTable.Dict 那套给（Sub 不再各写一份）
        // 枪械 / 投掷物 / 近战 / 生还者的模型关键词统一归口到上面的 RuleTable.Dict + Positions.cs，
        // 不再在这里另维护 GunKeys / ThrowKeys / CharKeys 三张副本表（避免「裸 shotgun 一边判铁喷一边判木喷」）。

        private static bool ClassifyByPaths(List<string> ps, out string cat, out string sub)
        {
            cat = ""; sub = "";
            if (ps.Count == 0) return false;

            // 判定顺序 = 证据强弱顺序，先中的赢，规则只能往「更弱」的方向排：
            //   ① 整包独占的（地图）：一张图里带什么资源，它还是那张图
            //   ② 位置级的（人物 / 特感 / 药品 / 枪械 / 场景）：能对到位置表里的一行
            //   ③ 栏目级的（整套界面 / 特效 / 音效 / 材质 / 脚本）：只能说明改的是哪一类
            // 加新规则前先想清楚它属于哪一层，别插到比自己强的证据前面。
            // 判定顺序常量集中在 RuleTable.ClassifyStage / RuleTable.ClassifyOrder，改顺序前先对照。

            // ① 地图：有 maps/*.bsp。必须排在「场景」前面 —— 三方图几乎都自带天空盒、
            //   地面细节贴图，先判场景的话每张自制图都会被判成「天空盒」。
            //   （2026-11-20 复核：广州增城806 就是一张带自制武器模型的图，同类的包很多。）
            foreach (string p in ps)
                if (p.EndsWith(".bsp", StringComparison.OrdinalIgnoreCase) && (p.StartsWith("maps/") || p.IndexOf("/maps/") >= 0))
                { cat = "地图"; sub = "单张地图"; return true; }

            // ①.5 战役配套（地图素材卷）：包里有 missions/<战役>.txt、但没有 maps/*.bsp。
            // 实测 Poolcore v1.0 [5 Maps Campagin Part 2]：186 条全是贴图/声音 + 一个
            // missions/poolcore.txt —— 它是这套 5 图战役的素材卷，要配合同名的 Part 1 才有图。
            // 有 bsp 的包走上面 ①，这里只收「有任务定义、没有关卡」的那种。
            // 任务文件是硬证据（作者给战役起的名字在里面），比按文件名猜 "Maps/Campaign" 可靠。
            foreach (string p in ps)
                if (p.StartsWith("missions/", StringComparison.OrdinalIgnoreCase)
                    && p.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                { cat = "地图"; sub = "配套素材"; return true; }

            // ② 场景：没有 bsp、只有天空盒或地面细节贴图的，才是单纯换场景
            foreach (string p in ps)
            {
                if (p.IndexOf("materials/skybox/", StringComparison.OrdinalIgnoreCase) >= 0)
                { cat = "场景"; sub = "天空盒"; return true; }
                if (p.IndexOf("materials/detail/", StringComparison.OrdinalIgnoreCase) >= 0)
                { cat = "场景"; sub = "地面细节"; return true; }
            }

            // 2) 人物：幸存者模型
            //    按「这个包一共换了几个人」判，而不是遇到第一个就收：Eku 水手服「全生还者」
            //    那种包里有 8 个人的模型，只挑第一个会把整包算成「佐伊」（用户 2026-11-19 指出）。
            //    ≥3 人 → 八人包位置；1 人 → 那个人；2 人 → 其他（双人包不该占八人包）。
            {
                HashSet<string> who = new HashSet<string>(StringComparer.Ordinal);
                bool anySurv = false;
                foreach (string p in ps)
                {
                    if (IsUiAssetPath(p)) continue;
                    if (p.IndexOf("survivor_", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    anySurv = true;
                    string hitSurv = Lookup(p.ToLowerInvariant());
                    Positions.Row prSurv = Positions.Find(hitSurv);
                    if (prSurv != null && (prSurv.Sub == "一代" || prSurv.Sub == "二代"))
                        who.Add(prSurv.Name);
                }
                if (anySurv)
                {
                    cat = "人物";
                    if (who.Count == 1) foreach (string w in who) sub = w;
                    else if (who.Count >= 3) sub = "幸存者";
                    else sub = "其他";
                    return true;
                }
            }

            // 2.4) 非普通感染者（防暴 / 小丑 / 泥人 / 道路工 / CEDA / 堕落 / 吉米）：
            //      模型同样在 models/infected/ 下、也以 common_male_* 起名，不单独判就会
            //      掉进下面「特感」兜底、显示成一个泛特感位置（2026-11-21 用户要求单列）。
            //      归哪个位置只查识别表，别在分类里再抄一份关键词。
            foreach (string p in ps)
            {
                if (!p.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)) continue;
                if (p.IndexOf("models/infected/", StringComparison.OrdinalIgnoreCase) < 0) continue;
                int sl = p.LastIndexOf('/');
                Positions.Row pr = Positions.Find(Lookup(sl >= 0 ? p.Substring(sl + 1) : p));
                if (pr == null || pr.Sub != "小僵尸") continue;
                cat = "僵尸"; sub = "小僵尸"; return true;
            }

            // 2.5) 作用于多个特感（或只改材质、没有模型）的包 → 「特感 / 通用」。
            //      「特感高亮」「彩色高亮特感」「红头巾好爆头」这类是给所有特感用的效果，
            //      不是替换某一个特感本体，塞进 Smoker/Witch 会让那些位置显示得很怪。
            {
                HashSet<string> infTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool infAny = false;
                foreach (string p in ps)
                {
                    if (p.IndexOf("models/infected/", StringComparison.OrdinalIgnoreCase) < 0
                        && p.IndexOf("materials/models/infected/", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    infAny = true;
                    for (int i = 0; i < RuleTable.InfectKeys.GetLength(0); i++)
                        if (p.IndexOf(RuleTable.InfectKeys[i, 0], StringComparison.OrdinalIgnoreCase) >= 0)
                            infTypes.Add(RuleTable.InfectKeys[i, 1]);
                }
                if (infAny && infTypes.Count > 1)
                { cat = "僵尸"; sub = "通用"; return true; }
            }

            // 3) 特感：必须有 infected 的模型文件。「特感高亮」那种只改贴图的包不算 ——
            //    它的材质路径里也全是 infected，按路径判会把一堆特效包塞进特感大类。
            foreach (string p in ps)
            {
                if (!p.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)) continue;
                if (p.IndexOf("models/infected/", StringComparison.OrdinalIgnoreCase) < 0) continue;
                for (int i = 0; i < RuleTable.InfectKeys.GetLength(0); i++)
                    if (p.IndexOf(RuleTable.InfectKeys[i, 0], StringComparison.OrdinalIgnoreCase) >= 0)
                    { cat = "僵尸"; sub = RuleTable.InfectKeys[i, 1]; return true; }
                cat = "僵尸"; sub = "特感"; return true;
            }

            // 4) 药品：医疗包/止痛药/肾上腺素/电击器 的模型或图标（规则表在 RuleTable.Medicine，顺序即优先级）
            foreach (string p in ps)
            {
                for (int i = 0; i < RuleTable.Medicine.GetLength(0); i++)
                    if (p.IndexOf(RuleTable.Medicine[i, 0], StringComparison.OrdinalIgnoreCase) >= 0)
                    { cat = RuleTable.Medicine[i, 1]; sub = RuleTable.Medicine[i, 2]; return true; }
            }

            // 5) 枪械 / 近战 / 投掷物 / 弹药升级：模型名统一查 RuleTable.Dict，大类小类由 Positions + CatOfSub 决定（单一事实源）
            foreach (string p in ps)
            {
                if (!p.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)) continue;
                int s2 = p.LastIndexOf('/');
                string bn = (s2 >= 0 ? p.Substring(s2 + 1) : p).ToLowerInvariant();
                Positions.Row pr = Positions.Find(Lookup(bn));
                if (pr == null) continue;
                string c2 = SlotIndex.CatOfSub(pr.Sub);
                if (c2 == "枪械" || c2 == "近战" || c2 == "投掷物" || c2 == "弹药升级")
                { cat = c2; sub = pr.Sub; return true; }
            }
            // 7) 以下四段是「没认出具体对象」的兜底层，必须排在 1~6 之后：
            //    一把枪的 HUD 图标包、武器音效包同样带 vgui / sound 路径，先判具体对象才不会抓错。
            //    有 .mdl 就说明改的是实体，前面几段理应已经接走，这里不再参与。
            bool hasMdl = false;
            foreach (string p in ps)
                if (p.EndsWith(".mdl", StringComparison.Ordinal)) { hasMdl = true; break; }

            if (!hasMdl)
            {
                // 喷漆（静态 / 动态）都放 materials/vgui/logos/，它不是界面皮肤。
                // 放在游戏 addons 里时没有目录名可作依据，只能靠这条认出来 ——
                // 否则「动态喷漆」会被当成一套 UI 界面，占掉 HUD 的单选槽。
                bool anyLogo = false, otherVgui = false;
                foreach (string p in ps)
                {
                    if (p.EndsWith(".txt", StringComparison.Ordinal)) continue;
                    if (p.StartsWith("materials/vgui/logos/", StringComparison.Ordinal)) anyLogo = true;
                    else if (p.IndexOf("materials/vgui/", StringComparison.Ordinal) >= 0) { otherVgui = true; break; }
                }
                if (anyLogo && !otherVgui) { cat = "喷漆"; sub = "喷漆"; return true; }

                // 「某一把枪的 HUD 图标」（materials/vgui/hud/icon_ak47.vtf）是那把枪的一部分，
                // 不是一整套界面。判据：包里所有界面资源都是 hud/icon_xxx.vtf，且指向同一件东西。
                // 不单独接走的话，它会掉进「UI 界面」那个单选槽，把用户的整套 HUD 顶掉 ——
                // 装个 AK 图标，结果计分板变回原版，这是最典型的误伤。
                bool iconOnly = ps.Count > 0;
                string iconObj = "";
                foreach (string p in ps)
                {
                    if (p.EndsWith(".txt", StringComparison.Ordinal)) continue;
                    string iconName;
                    if (!IsHudIconPath(p, out iconName)) { iconOnly = false; break; }
                    string hitObj = Lookup(iconName);
                    if (hitObj == null) { iconOnly = false; break; }
                    if (iconObj.Length == 0) iconObj = hitObj;
                    else if (iconObj != hitObj) { iconOnly = false; break; }
                }
                if (iconOnly && iconObj.Length > 0)
                {
                    string oc, os;
                    if (SlotIndex.PosOf(iconObj, out oc, out os))
                    { cat = oc; sub = os; return true; }
                    // 认得出画的是谁、却不在标准位置表里（比如「石头」）：宁可交给未归类，
                    // 也不塞进「UI 界面」去顶掉整套 HUD。
                    return false;
                }

                // 界面的判据只认 materials/vgui/，不跟着 particles 走 ——
                // 一套 HUD 常自带粒子，先判界面才不会把整套 HUD 拆到「特效」里去。
                foreach (string p in ps)
                    if (p.IndexOf("materials/vgui/", StringComparison.Ordinal) >= 0)
                    { cat = "杂项"; sub = "UI 界面"; return true; }

                // 弹道（子弹色 / 曳光 / 弹痕）：只换子弹本身那几样 —— effects/spark 材质、
                // particles 里的 tracer / bullet 粒子、materials/decals 的弹孔。
                // 判据要求「整包只有这些」：一套特效里恰好带个 tracer 粒子不能被整包搬走，
                // 否则 +Ultra 那种套装会被拆成两半（2026-12-02 加）。
                bool tracerOnly = ps.Count > 0;
                bool tracerHit = false;
                foreach (string p in ps)
                {
                    if (p.EndsWith(".txt", StringComparison.Ordinal)) continue;
                    bool hit = p.IndexOf("materials/effects/spark", StringComparison.Ordinal) >= 0
                        || p.IndexOf("tracer", StringComparison.Ordinal) >= 0
                        || p.IndexOf("bullet", StringComparison.Ordinal) >= 0
                        || p.IndexOf("particles/impact", StringComparison.Ordinal) >= 0
                        || p.IndexOf("materials/effects/impact", StringComparison.Ordinal) >= 0
                        || p.IndexOf("弹道", StringComparison.Ordinal) >= 0
                        || p.IndexOf("弹痕", StringComparison.Ordinal) >= 0
                        || p.IndexOf("曳光", StringComparison.Ordinal) >= 0
                        || p.IndexOf("弹孔", StringComparison.Ordinal) >= 0;
                    // 血 / 肢解也有 impact，那不是弹道，别抢
                    if (p.IndexOf("blood", StringComparison.Ordinal) >= 0
                        || p.IndexOf("gore", StringComparison.Ordinal) >= 0) hit = false;
                    if (hit) tracerHit = true;
                    else { tracerOnly = false; break; }
                }
                if (tracerOnly && tracerHit) { cat = "杂项"; sub = "弹道"; return true; }

                foreach (string p in ps)
                    if (p.IndexOf("particles/", StringComparison.Ordinal) >= 0
                        || p.IndexOf("materials/effects/", StringComparison.Ordinal) >= 0)
                    { cat = "杂项"; sub = "特效"; return true; }

                foreach (string p in ps)
                    if (p.IndexOf("sound/", StringComparison.Ordinal) >= 0)
                    { cat = "杂项"; sub = "音效"; return true; }
            }

            // 脚本 / 平衡性调整：只改行为，没有可替换的「位置」，但至少别丢进未归类
            foreach (string p in ps)
                if (p.EndsWith(".nut", StringComparison.Ordinal)
                    || p.IndexOf("scripts/", StringComparison.Ordinal) >= 0)
                { cat = "脚本"; sub = "脚本"; return true; }

            return false;
        }

        /// <summary>自检用：直接拿一份路径表走「包内证据」判定（含地图优先），不碰真 vpk。</summary>
        internal static Result AnalyzePaths(List<string> ps)
        {
            Scan sc = new Scan();
            foreach (string p in ps) sc.Feed(p);
            Result r = sc.Finish();
            Finalize(r);
            return r;
        }

        /// <summary>自检用：直接拿一份路径表走分类，不碰真 vpk。</summary>
        internal static bool ClassifyPaths(List<string> ps, out string cat, out string sub)
        {
            return ClassifyByPaths(ps, out cat, out sub);
        }

        /// <summary>散装 vpk：读目录表判类型</summary>
        public static bool ClassifyByContent(string vpkPath, out string cat, out string sub)
        {
            cat = ""; sub = "";
            List<string> ps = new List<string>();
            try
            {
                Vpk.Walk(vpkPath, 30000, delegate(string p) { if (ps.Count < 30000) ps.Add(p.ToLowerInvariant()); });
            }
            catch { return false; }
            return ClassifyByPaths(ps, out cat, out sub);
        }

        /// <summary>
        /// 压缩包里 vpk 的大类判定：先取目录表，再看包内路径。zip / rar / 7z 通用 ——
        /// 7z 现在也能读了（TreeOf7z），不必再按格式分成几套实现。
        /// </summary>
        public static bool ClassifyByContentArchive(string arcPath, string innerPath, out string cat, out string sub)
        {
            cat = ""; sub = "";
            byte[] tree = TreeOfArchive(arcPath, innerPath);
            if (tree == null) return false;
            try
            {
                List<string> ps = new List<string>();
                Vpk.WalkBuffer(tree, 30000, delegate(string x) { if (ps.Count < 30000) ps.Add(x.ToLowerInvariant()); });
                return ClassifyByPaths(ps, out cat, out sub);
            }
            catch { return false; }
        }

        private static void Kill(Process p)
        {
            try { if (!p.HasExited) p.Kill(); } catch { }
        }

        /// <summary>zip 里的 vpk：只解压前几 MB 的目录表，不解整包</summary>
        public static bool ClassifyByContentZip(string zipPath, string innerPath, out string cat, out string sub)
        {
            cat = ""; sub = "";
            try
            {
                using (System.IO.Compression.ZipArchive za = System.IO.Compression.ZipFile.OpenRead(zipPath))
                {
                    System.IO.Compression.ZipArchiveEntry hit = null;
                    string want = innerPath.Replace('\\', '/');
                    foreach (System.IO.Compression.ZipArchiveEntry e in za.Entries)
                        if (string.Equals(e.FullName.Replace('\\', '/'), want, StringComparison.OrdinalIgnoreCase)) { hit = e; break; }
                    if (hit == null) return false;
                    using (Stream s = hit.Open())
                    {
                        byte[] hdr = new byte[12];
                        if (!ReadFull(s, hdr, 12)) return false;
                        uint sig = BitConverter.ToUInt32(hdr, 0);
                        uint ver = BitConverter.ToUInt32(hdr, 4);
                        uint tree = BitConverter.ToUInt32(hdr, 8);
                        if (sig != 0x55AA1234 || tree < 8 || tree > 16u * 1024 * 1024) return false;
                        if (ver == 2 && !ReadFull(s, new byte[16], 16)) return false;
                        byte[] buf = new byte[tree];
                        if (!ReadFull(s, buf, (int)tree)) return false;
                        List<string> ps = new List<string>();
                        Vpk.WalkBuffer(buf, 30000, delegate(string p) { if (ps.Count < 30000) ps.Add(p.ToLowerInvariant()); });
                        return ClassifyByPaths(ps, out cat, out sub);
                    }
                }
            }
            catch { return false; }
        }

        private static bool ReadFull(Stream s, byte[] buf, int n)
        {
            int got = 0;
            while (got < n)
            {
                int r = s.Read(buf, got, n - got);
                if (r <= 0) return false;
                got += r;
            }
            return true;
        }

        public static Result AnalyzeCached(string relPath, string fullPath)
        {
            LoadCache();
            string stamp = Stamp(fullPath);
            string old;
            if (cache.TryGetValue(relPath, out old))
            {
                string[] c = old.Split('\t');
                if (c.Length >= 9 && c[1] == stamp)
                {
                    Result r2 = ReadResult(c);
                    if (r2 != null)
                    {
                        // 老缓存行只有 10 列（标题这两个字段是后加的）：补读一次并立刻回写，
                        // 下次启动就直接命中，不会每次启动都把整库重读一遍。
                        // 包里确实没有 addoninfo 的也写成空串，所以同样不会反复补。
                        if (c.Length < 12)
                        {
                            FillAddonInfo(r2, fullPath);
                            try
                            {
                                lock (CacheGate) { cache[relPath] = CacheLine(relPath, stamp, r2); cacheDirty = true; }
                            }
                            catch { }
                        }
                        return r2;
                    }
                }
                if (c.Length >= 2 && c[1] != stamp)
                    Core.Log("INFO", "识别缓存过期: " + relPath + "（旧章 " + c[1] + " → 新章 " + stamp + "）");
            }
            Result r = Analyze(fullPath);
            try
            {
                lock (CacheGate)
                {
                    cache[relPath] = CacheLine(relPath, stamp, r); cacheDirty = true; NewEntries++; if (NewPaths.Count < 5) NewPaths.Add(relPath);
                }
            }
            catch { }
            return r;
        }

        // 读写 cache 都走这把锁：扫库线程在写条目的时候，落盘线程可能正在枚举整表
        internal static readonly object CacheGate = new object();
        static int savingFlag = 0;                 // 0=没人在写 1=后台落盘中

        /// <summary>
        /// 把识别结论落盘。排在后台线程写，不挡扫库：U 盘慢的时候这一步 2.5 秒起步，
        /// 赶上杀软扫描 / 两个扫库并发抢盘能到 15~42 秒 —— 以前就卡在扫库线程里，
        /// 界面跟着「正在扫库」转圈到天荒地老。写法是先写临时文件再替换，断电/强退都不会留半截文件。
        /// </summary>
        public static void SaveCache()
        {
            if (cache == null) return;
            if (!cacheDirty) return;
            if (System.Threading.Interlocked.CompareExchange(ref savingFlag, 1, 0) != 0) return;
            System.Threading.Thread th = new System.Threading.Thread(delegate()
            {
                try
                {
                    for (int i = 0; i < 2 && cacheDirty; i++)   // 落盘期间又攒了新结论就再写一笔（最多补一次）
                    {
                        SaveCacheNow();
                    }
                }
                finally { System.Threading.Interlocked.Exchange(ref savingFlag, 0); }
            });
            th.IsBackground = true;
            th.Start();
        }

        static void SaveCacheNow()
        {
            cacheDirty = false;
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            string[] lines;
            lock (CacheGate)
            {
                lines = new string[cache.Values.Count];
                cache.Values.CopyTo(lines, 0);
            }
            try
            {
                StringBuilder sb = new StringBuilder();
                foreach (string v in lines) sb.AppendLine(v);
                // 以前是「先写 .tmp，删掉旧缓存，再改名」：删完还没改名时被打断（拔 U 盘 / 关窗），
                // 旧缓存已经没了、新的还没落地，整个库下次要重识别一遍。改成一次换名，旧的要么在、要么被整份替换。
                Core.WriteAllTextAtomic(CacheFile, sb.ToString(), Encoding.UTF8);
                // 指纹变了以后旧缓存文件没用了：只留当前这份，别让记录目录攒一堆 recognize-cache
                try
                {
                    foreach (string f in Directory.GetFiles(Core.LogDir, "identify-cache-*.tsv"))
                        if (!string.Equals(Path.GetFileName(f), Path.GetFileName(CacheFile), StringComparison.OrdinalIgnoreCase))
                            try { File.Delete(f); } catch { }
                }
                catch { }
            }
            catch (Exception ex)
            {
                // 缓存写不进去不该影响这次使用，但也不能一声不响：U 盘写满 / 只读时天天重识别，日志里要看得见
                Core.Log("WARN", "识别缓存落盘失败（下次启动会重新识别）: " + ex.Message);
            }
            // U 盘慢的时候这一步能吃掉十几秒，「一直在加载」多半有它一份；
            // 计时落进日志，下次一眼看出是落盘慢还是识别慢。
            Core.Log("INFO", "识别缓存落盘(后台): " + sw.ElapsedMilliseconds + " ms，" + lines.Length + " 条，其中新识别 " + NewEntries + " 条"
                + (NewEntries > 0 && NewEntries <= 5 ? "：" + string.Join("；", NewPaths.ToArray()) : ""));
            NewEntries = 0;
            NewPaths.Clear();
        }

        /// <summary>
        /// 把库里还没读到包内标题的条目补一遍。
        /// 为什么要单独走一趟：标题字段是后加的，老缓存里根本没有这一列；压缩包里的包还得解包才读得到，
        /// 让识别重做一遍等于把整个库重算，代价太大。这里只补标题，识别结论一个字都不动。
        /// 跑在后台线程，每个包之间歇一下 —— 用户可能正一边装一边让它补。
        /// </summary>
        public static int FillMissingTitles(List<ModItem> items, Action<int, int> progress)
        {
            if (items == null) return 0;
            int total = 0;
            foreach (ModItem m in items) if (m != null && string.IsNullOrEmpty(m.AddonTitle)) total++;
            if (total == 0) return 0;

            LoadCache();
            int done = 0, idx = 0;
            foreach (ModItem m in items)
            {
                if (m == null || !string.IsNullOrEmpty(m.AddonTitle)) continue;
                idx++;
                if (progress != null) { try { progress(idx, total); } catch { } }
                // 有人在装机/还原/清重就先让开：这些操作也在读同一个 U 盘，抢起来两边都慢
                while (OpGuard.Current != null)
                {
                    try { System.Threading.Thread.Sleep(300); } catch { break; }
                }
                try
                {
                    Vpk.AddonMeta meta = m.IsArchive
                        ? Vpk.ReadAddonInfoFromArchive(m.FullPath, m.Inner)
                        : Vpk.ReadAddonInfo(m.FullPath);
                    if (meta == null) continue;
                    m.AddonTitle = meta.Title ?? "";
                    m.AddonAuthor = meta.Author ?? "";
                    if (m.AddonTitle.Length == 0) continue;   // 包里确实没有：不留标记，下次重扫再说
                    done++;

                    // 顺手补进识别缓存，下次启动直接命中，不用再解一遍包
                    string stamp = Stamp(m.FullPath);
                    string old;
                    if (cache.TryGetValue(m.RelPath, out old))
                    {
                        string[] c = old.Split('\t');
                        Result r = ReadResult(c);
                        if (r != null && c.Length >= 2 && c[1] == stamp)
                        {
                            r.Title = m.AddonTitle;
                            r.Author = m.AddonAuthor;
                            lock (CacheGate) { cache[m.RelPath] = CacheLine(m.RelPath, stamp, r); cacheDirty = true; }
                        }
                    }
                }
                catch { }
                try { System.Threading.Thread.Sleep(40); } catch { }
            }
            if (done > 0) SaveCache();
            return done;
        }
    }
}
