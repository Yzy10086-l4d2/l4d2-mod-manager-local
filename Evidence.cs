using System;
using System.Collections.Generic;
using System.Text;

namespace Installer
{
    // 阶段 1：识别证据与置信度（只读推导，不改变既有判定）
    public enum ConfTier { High = 3, Medium = 2, Low = 1, Unknown = 0 }

    public enum IdStatus { Identified, Review, Unknown, Mixed }

    public sealed class Evidence
    {
        public string Asset = "";     // 命中的资源路径/名字
        public string RuleId = "";    // 规则标识（对应 Trace）
        public string Hit = "";       // 命中内容
        public string Match = "";     // 匹配方式：exact/segment/prefix/contains/first-hit
        public string Subject = "";   // 该条证据指向的对象
        public ConfTier Tier = ConfTier.Unknown;
        public string Level = "";     // 类别：模型 / 材质 / 文件名 / 标题 / 音效 / HUD图标 / 地图 / 平台 / 整套
    }

    /// <summary>
    /// 证据与主体数组的文本编解码。缓存列和 ModItem.EvidCsv 共用同一种文本：
    /// 记录用 \u001e 分隔、字段用 \u001f 分隔（这两个字符不会出现在路径或标题里），
    /// 落进识别缓存时再 Base64，避免把制表符和换行带进去。
    /// </summary>
    public static class EvidenceCodec
    {
        const char RecSep = '\u001e';
        const char FldSep = '\u001f';

        public static string ToText(List<Evidence> items)
        {
            if (items == null || items.Count == 0) return "";
            StringBuilder sb = new StringBuilder();
            foreach (Evidence e in items)
            {
                if (sb.Length > 0) sb.Append(RecSep);
                sb.Append(e.Level).Append(FldSep)
                  .Append(e.Subject).Append(FldSep)
                  .Append(e.Hit).Append(FldSep)
                  .Append(e.Asset).Append(FldSep)
                  .Append(e.Match).Append(FldSep)
                  .Append((int)e.Tier).Append(FldSep)
                  .Append(e.RuleId);
            }
            return sb.ToString();
        }

        public static List<Evidence> Parse(string text)
        {
            List<Evidence> list = new List<Evidence>();
            if (string.IsNullOrEmpty(text)) return list;
            foreach (string rec in text.Split(RecSep))
            {
                if (rec.Length == 0) continue;
                string[] f = rec.Split(FldSep);
                Evidence e = new Evidence();
                e.Level = f.Length > 0 ? f[0] : "";
                e.Subject = f.Length > 1 ? f[1] : "";
                e.Hit = f.Length > 2 ? f[2] : "";
                e.Asset = f.Length > 3 ? f[3] : "";
                e.Match = f.Length > 4 ? f[4] : "";
                int tier;
                if (f.Length > 5 && int.TryParse(f[5], out tier)) e.Tier = (ConfTier)tier;
                e.RuleId = f.Length > 6 ? f[6] : "";
                list.Add(e);
            }
            return list;
        }

        public static string SubjectsToText(List<ModIdentify.SubjectRef> items)
        {
            if (items == null || items.Count == 0) return "";
            StringBuilder sb = new StringBuilder();
            foreach (ModIdentify.SubjectRef s in items)
            {
                if (sb.Length > 0) sb.Append(RecSep);
                sb.Append(s.Object).Append(FldSep)
                  .Append((int)s.Tier).Append(FldSep)
                  .Append((int)s.Status).Append(FldSep)
                  .Append(s.Source);
            }
            return sb.ToString();
        }

        public static List<ModIdentify.SubjectRef> SubjectsFromText(string text)
        {
            List<ModIdentify.SubjectRef> list = new List<ModIdentify.SubjectRef>();
            if (string.IsNullOrEmpty(text)) return list;
            foreach (string rec in text.Split(RecSep))
            {
                if (rec.Length == 0) continue;
                string[] f = rec.Split(FldSep);
                ModIdentify.SubjectRef s = new ModIdentify.SubjectRef();
                s.Object = f.Length > 0 ? f[0] : "";
                int tier, status;
                if (f.Length > 1 && int.TryParse(f[1], out tier)) s.Tier = (ConfTier)tier;
                if (f.Length > 2 && int.TryParse(f[2], out status)) s.Status = (IdStatus)status;
                s.Source = f.Length > 3 ? f[3] : "";
                list.Add(s);
            }
            return list;
        }

        public static string ToBase64(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            try { return Convert.ToBase64String(Encoding.UTF8.GetBytes(text)); }
            catch { return ""; }
        }

        public static string FromBase64(string packed)
        {
            if (string.IsNullOrEmpty(packed)) return "";
            try { return Encoding.UTF8.GetString(Convert.FromBase64String(packed)); }
            catch { return ""; }
        }
    }

    public static class EvidenceUtil
    {
        // 依据强度 → 置信等级（阶段 1 的固定映射，不引入打分）
        public static ConfTier TierOfLevel(string level)
        {
            if (string.IsNullOrEmpty(level)) return ConfTier.Unknown;
            if (level == "模型" || level == "地图") return ConfTier.High;
            if (level == "HUD图标" || level == "音效" || level == "前置底座" || level == "前置" || level == "平台" || level == "整套") return ConfTier.Medium;
            if (level == "材质" || level == "文件名" || level == "标题") return ConfTier.Low;
            return ConfTier.Unknown;
        }

        public static IdStatus StatusOf(string subject, ConfTier tier, bool multi)
        {
            if (multi) return IdStatus.Mixed;
            if (string.IsNullOrEmpty(subject)) return ConfTier.Unknown == tier ? IdStatus.Unknown : IdStatus.Review;
            if (tier == ConfTier.Low) return IdStatus.Review;
            return IdStatus.Identified;
        }
    }
}
