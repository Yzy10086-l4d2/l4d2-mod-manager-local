using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Installer
{
    /// <summary>
    /// 工坊正文清洗：Steam 的 file_description 是 BBCode（[b] [h1] [url] [img] [list] [*]），
    /// 偶尔混着一点 HTML。直接往控件里塞会看到一堆方括号标签，所以先洗成可读纯文本。
    ///
    /// 刻意不做富文本渲染：正文常有几百行、还带表格，自绘富文本的收益远小于它的坑。
    /// 保留的只有「段落 / 列表项 / 小标题」三种结构，够读就行。
    /// </summary>
    internal static class WsText
    {
        public static string Clean(string bb)
        {
            if (string.IsNullOrEmpty(bb)) return "";
            string s = bb.Replace("\r\n", "\n").Replace("\r", "\n");

            // 图片：详情面板已经单独显示预览图了，正文里只留个占位，别让一屏全是空行
            s = Regex.Replace(s, @"\[img\][^\[\]]*\[/img\]", "［图］", RegexOptions.IgnoreCase);

            // 链接：留文字，去地址
            s = Regex.Replace(s, @"\[url=[^\]]*\](.*?)\[/url\]", "$1", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            s = Regex.Replace(s, @"\[url\](.*?)\[/url\]", "$1", RegexOptions.IgnoreCase | RegexOptions.Singleline);

            // 小标题：[h1]xxx[/h1] → ■ xxx
            s = Regex.Replace(s, @"\[h([1-6])\](.*?)\[/h\1\]", "\n■ $2\n",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);

            // 列表：[*] → ·，[list] 本身换成换行
            s = Regex.Replace(s, @"\[\*\]", "· ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\[/?list[^\]]*\]", "\n", RegexOptions.IgnoreCase);

            // 成对样式标签：去标签留内容
            s = Regex.Replace(s, @"\[/?(b|i|u|s|strike|quote|code|noparse|center|spoiler|pre|sub|sup|table|tr|td|th|hr)\]",
                "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\[/?(b|i|u|s|strike|quote|code|center|spoiler|size|color|font)(=[^\]]*)?\]",
                "", RegexOptions.IgnoreCase);

            // 剩下认不出来的方括号标签一并清掉（宁可少显示，也别把标签当正文）
            s = Regex.Replace(s, @"\[/?[a-zA-Z][a-zA-Z0-9_]{0,15}(\s*=[^\]]*)?\]", "");

            // HTML 残留
            s = Regex.Replace(s, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"</p\s*>", "\n", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"<[^>]{1,300}>", "");
            s = s.Replace("&nbsp;", " ").Replace("&amp;", "&")
                 .Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"");

            // 收尾：行尾空白、连续空行压成一个空行
            s = Regex.Replace(s, @"[ \t]+\n", "\n");
            s = Regex.Replace(s, @"\n{3,}", "\n\n");
            return s.Trim();
        }
        /// <summary>
        /// 正文里提到的图片地址（[img]…[/img] 和 &lt;img src=…&gt;），按出现顺序去重，最多 12 条。
        /// 详情页底部那条缩略带就吃这个 —— 正文本身仍旧只留「［图］」占位，不自绘富文本。
        /// </summary>
        public static List<string> Images(string bb)
        {
            List<string> got = new List<string>();
            if (string.IsNullOrEmpty(bb)) return got;
            MatchCollection m1 = Regex.Matches(bb, @"\[img\]([^\[\]]+)\[/img\]", RegexOptions.IgnoreCase);
            for (int i = 0; i < m1.Count; i++) AddPic(got, m1[i].Groups[1].Value);
            MatchCollection m2 = Regex.Matches(bb, @"<img[^>]{0,200}?src\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
            for (int i = 0; i < m2.Count; i++) AddPic(got, m2[i].Groups[1].Value);
            return got;
        }

        static void AddPic(List<string> got, string url)
        {
            if (string.IsNullOrEmpty(url) || got.Count >= 12) return;
            string u = url.Trim();
            if (u.Length < 8) return;
            if (u.StartsWith("//", StringComparison.Ordinal)) u = "https:" + u;
            if (!u.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
            for (int i = 0; i < got.Count; i++)
                if (string.Equals(got[i], u, StringComparison.OrdinalIgnoreCase)) return;
            got.Add(u);
        }

        /// <summary>正文是不是本来就是中文（中文比英文多就不用翻）。</summary>
        public static bool MostlyChinese(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            int cjk = 0, latin = 0;
            foreach (char c in s)
            {
                if (c >= 0x4E00 && c <= 0x9FFF) cjk++;
                else if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')) latin++;
            }
            return cjk > 0 && cjk * 2 > latin;
        }

        /// <summary>
        /// 给界面显示的换行处理：WinForms 的 TextBox 只认 CRLF。
        /// 只塞 LF 的话整段会挤成一行，列表符号和段落全丢 —— 详情面版看着像一段乱码。
        /// </summary>
        public static string ToDisplay(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\r\n", "\n").Replace("\n", "\r\n");
        }

        /// <summary>缓存文件名用的 ID：工坊 ID 本身就是纯数字，这里只做一次保险。</summary>
        public static string SafeId(string id)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char c in (id ?? ""))
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            if (sb.Length == 0) return "x";
            return sb.Length <= 24 ? sb.ToString() : sb.ToString(0, 24);
        }

        /// <summary>把 Unix 秒变成「3 天前 / 2 个月前」这种，比一串时间戳好读。</summary>
        public static string Ago(long unix)
        {
            if (unix <= 0) return "";
            double days = (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(unix)).TotalDays;
            if (days < 0) return "刚刚";
            if (days < 1) return "今天";
            if (days < 2) return "昨天";
            if (days < 30) return (int)days + " 天前";
            if (days < 365) return (int)(days / 30) + " 个月前";
            double y = days / 365.0;
            return (y < 2 ? "1 年前" : (int)y + " 年前");
        }

        /// <summary>订阅数：3000 → 3.0k，省得一列数字挤成一团。</summary>
        public static string Compact(long n)
        {
            if (n <= 0) return "";
            if (n < 1000) return n.ToString();
            if (n < 1000000) return (n / 1000.0).ToString("0.#") + "k";
            return (n / 1000000.0).ToString("0.#") + "M";
        }
    }

    /// <summary>
    /// 在线翻译（微软 Edge 的免 key 端点）+ 磁盘缓存。
    ///
    /// **只按需翻**：调用方必须等用户点了「翻译为中文」才进来 —— 这两条免费接口都按天限量，
    /// 随手挑一行就把额度烧掉的话，真要看长介绍时反而没得看了。打开条目只允许读缓存。
    ///
    /// 为什么走这个：Google 那个免费端点在部分网络下直接被墙，而 Steam 用户多半在国内；
    /// 这个端点取 token 不要 key，翻出来的中文也够读。风险是它非官方，所以：
    ///   · 任何失败都静默退回原文，界面只标一句「翻译服务不可用」，绝不让详情开不出来；
    ///   · 译文落盘按「物品 ID + 上次更新时间」缓存，作者改过介绍会自动失效重翻；
    ///   · 断网时缓存仍然能看，第二次点同一行不会再发请求。
    /// </summary>
    internal static class WsTranslate
    {
        const string AuthUrl = "https://edge.microsoft.com/translate/auth";
        const string Ua = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) L4D2Setup/2.52";
        const int MaxChunk = 2600;          // 一段一次请求，长介绍拆开翻，避免一个请求几万字符超时

        /// <summary>
        /// 译文目标语言，跟着界面语言设置走：中文界面 → 简体中文，英文界面 → 英文。
        /// 缓存文件名也带这个前缀，切换语言不会串用上一门语言的旧译文。
        /// </summary>
        public static string TargetLang { get { return Lang.IsEn ? "en" : "zh-Hans"; } }

        /// <summary>目标语言叫什么，拼按钮文案用。</summary>
        public static string TargetName { get { return Lang.IsEn ? "英文" : "中文"; } }

        /// <summary>「翻译为中文 / Translate」整句，按钮直接拿去当文案（按钮只有 96px 宽，英文要短）。</summary>
        public static string TranslateLabel
        {
            get { return Lang.IsEn ? "Translate" : "翻译为" + TargetName; }
        }

        static string Prefix() { return TargetLang.StartsWith("zh") ? "zh" : "en"; }

        /// <summary>
        /// 这段正文还值不值得翻。已经是目标语言就返回 false ——
        /// 界面的翻译按钮据此灰掉，别让人点一个点了也不会有任何变化的按钮。
        /// </summary>
        public static bool NeedsTranslate(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            bool isZh = WsText.MostlyChinese(text);
            return TargetLang.StartsWith("zh") ? !isZh : isZh;
        }

        static string token = "";
        static DateTime tokenAt = DateTime.MinValue;
        static bool msDown;                 // 微软那条链路确定挂了就别每次再试，省得详情页卡 15 秒
        const int MyMemoryChunk = 300;      // MyMemory 单次上限按 URL 编码后算（空格变 %20）：400 太容易超，压到 300
        const int MyMemoryMaxParts = 8;     // 免费额度按天算，一篇最多翻这么多段，剩下的提示看原文

        /// <summary>上一次翻译实际用的通道（日志/自检用）。</summary>
        public static string LastProvider = "";

        public static string CacheDir { get { return Path.Combine(Core.LogDir, "workshop-zh"); } }

        static string CachePath(string id)
        {
            return Path.Combine(CacheDir, Prefix() + "-" + WsText.SafeId(id) + ".txt");
        }

        // 自检用：离线验缓存行为，不碰网络
        internal static void WriteCacheForTest(string id, long updated, string zh) { WriteCache(id, updated, zh); }
        internal static string CachePathForTest(string id) { return CachePath(id); }

        /// <summary>读缓存；作者改过介绍（time_updated 变了）就当没缓存。</summary>
        public static string ReadCache(string id, long updated)
        {
            try
            {
                string p = CachePath(id);
                if (!File.Exists(p)) return null;
                string s = File.ReadAllText(p, Encoding.UTF8);
                int nl = s.IndexOf('\n');
                if (nl <= 0) return null;
                if (!s.StartsWith("v1|" + updated, StringComparison.Ordinal)) return null;
                string body = s.Substring(nl + 1).Trim();
                // 早期版本把 MyMemory 的报错文案当译文缓存下来了（「QUERY LENGTH LIMIT…」），
                // 读到这种就当作没缓存，重新翻一次。
                if (body.IndexOf("QUERY LENGTH LIMIT", StringComparison.OrdinalIgnoreCase) >= 0) return null;
                if (body.IndexOf("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase) >= 0) return null;
                return body.Length > 0 ? body : null;
            }
            catch { return null; }
        }

        static void WriteCache(string id, long updated, string zh)
        {
            if (zh != null && (zh.IndexOf("QUERY LENGTH LIMIT", StringComparison.OrdinalIgnoreCase) >= 0
                            || zh.IndexOf("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase) >= 0)) return;
            try
            {
                Directory.CreateDirectory(CacheDir);
                File.WriteAllText(CachePath(id), "v1|" + updated + "\n" + zh, new UTF8Encoding(false));
            }
            catch { }
        }

        /// <summary>
        /// 翻成中文。返回空串 = 没翻成（err 里给原因），调用方该显示原文。
        /// 已经是中文的正文直接原样返回。
        /// </summary>
        public static string Translate(string id, long updated, string text, out string err)
        {
            err = null;
            if (string.IsNullOrEmpty(text)) return "";
            string hit = ReadCache(id, updated);
            if (hit != null) return hit;
            if (!NeedsTranslate(text)) return text;      // 已经是目标语言，别再白花一次额度

            try
            {
                // 一、微软 Edge 那条（质量最好，一次能吃 2600 字）。
                //    它的鉴权端点是私有的，随时可能下线 —— 实测 edge.microsoft.com/translate/auth 已经 404，
                //    所以这里必须有第二条路，不能像原来那样一次失败就整篇退原文。
                string ms = TranslateVia(text, MaxChunk, true);
                // 微软那条中途断了也只留下前面几段（返回的不是空串）：那种情况别当成功，
                // 否则用户看到「翻译了 58 个字」后面全是原文，比不翻还困惑。
                if (ms.Length > 0 && ms.Length * 3 >= text.Length)
                {
                    LastProvider = "微软";
                    WriteCache(id, updated, ms);
                    return ms;
                }

                // 二、退到 MyMemory（免 key、实测可用）。单次只能 500 字符，所以切碎翻、翻一部分。
                string mm = TranslateVia(text, MyMemoryChunk, false);
                // 两边都是残篇时取长的那个：短的那份基本只翻了开头一段。
                if (mm.Length > ms.Length)
                {
                    LastProvider = "MyMemory";
                    WriteCache(id, updated, mm);
                    return mm;
                }
                if (ms.Length > 0)
                {
                    LastProvider = "微软(部分)";
                    WriteCache(id, updated, ms);
                    return ms;
                }

                LastProvider = "";
                err = "翻译服务暂时不可用，下面显示原文";
                return "";
            }
            catch (Exception ex) { err = ex.Message; return ""; }
        }

        /// <summary>
        /// 用某一条通道把整篇翻出来。中途断了就保留已经翻好的那部分（比整篇退回原文有用）。
        /// </summary>
        static string TranslateVia(string text, int chunk, bool ms)
        {
            List<string> parts = Chunk(text, chunk);
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < parts.Count; i++)
            {
                if (!ms && i >= MyMemoryMaxParts)
                {
                    sb.Append("\n\n（后面还有 " + (parts.Count - i) + " 段没翻，点「看原文」看全文）");
                    break;
                }
                string one = ms ? Call(parts[i]) : CallMyMemory(parts[i]);
                if (one == null) return sb.Length > 0 ? sb.ToString().Trim() : "";
                if (sb.Length > 0) sb.Append("\n\n");
                sb.Append(one.Trim());
            }
            return sb.ToString().Trim();
        }

        /// <summary>MyMemory 的免费接口：免 key，按天限量，适合当兜底。</summary>
        static string CallMyMemory(string text)
        {
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                string url = "https://api.mymemory.translated.net/get?q=" + Uri.EscapeDataString(text)
                           + "&langpair=en%7C" + (TargetLang.StartsWith("zh") ? "zh-CN" : "en");
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.UserAgent = Ua;
                req.Timeout = 20000;
                req.ReadWriteTimeout = 20000;
                // 排查用：MyMemory 的上限按编码后长度算，打出来才好对分块大小
                Core.Log("INFO", "MM q=" + text.Length + " enc=" + Uri.EscapeDataString(text).Length);
                string json;
                using (HttpWebResponse r = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                    json = sr.ReadToEnd();

                long status = Workshop.JNum(json, "responseStatus");
                string outText = Workshop.JStr(json, "translatedText");
                if (status != 200 || outText.Length == 0) return null;
                // 额度用尽时它把提示当成译文返回，别当正文显示
                if (outText.IndexOf("MYMEMORY WARNING", StringComparison.OrdinalIgnoreCase) >= 0) return null;
                if (outText.IndexOf("QUERY LENGTH LIMIT", StringComparison.OrdinalIgnoreCase) >= 0) return null;
                return outText;
            }
            catch (Exception ex)
            {
                Core.Log("WARN", "工坊翻译(MyMemory)失败: " + ex.Message);
                return null;
            }
        }

        /// <summary>按段落切块：尽量在空行处断开，单段超长才硬切。</summary>
        static List<string> Chunk(string text, int max)
        {
            List<string> outp = new List<string>();
            string[] paras = text.Replace("\r\n", "\n").Split(new string[] { "\n\n" }, StringSplitOptions.None);
            StringBuilder cur = new StringBuilder();
            foreach (string raw in paras)
            {
                string p = raw.Trim();
                if (p.Length == 0) continue;
                if (p.Length > max)
                {
                    if (cur.Length > 0) { outp.Add(cur.ToString()); cur.Length = 0; }
                    for (int i = 0; i < p.Length; i += max)
                        outp.Add(p.Substring(i, Math.Min(max, p.Length - i)));
                    continue;
                }
                if (cur.Length > 0 && cur.Length + p.Length + 2 > max)
                {
                    outp.Add(cur.ToString());
                    cur.Length = 0;
                }
                if (cur.Length > 0) cur.Append("\n\n");
                cur.Append(p);
            }
            if (cur.Length > 0) outp.Add(cur.ToString());
            return outp;
        }

        static string Token()
        {
            if (token.Length > 0 && (DateTime.UtcNow - tokenAt).TotalMinutes < 8) return token;
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(AuthUrl);
            req.Method = "GET";
            req.UserAgent = Ua;
            req.Timeout = 15000;
            req.ReadWriteTimeout = 15000;
            using (HttpWebResponse r = (HttpWebResponse)req.GetResponse())
            using (StreamReader sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                token = sr.ReadToEnd().Trim().Trim('"');
            tokenAt = DateTime.UtcNow;
            return token;
        }


        static string Call(string text)
        {
            if (msDown) return null;        // 已经确定这条路不通，别再花 15 秒超时（兜底在 TranslateVia 里）
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    string tk = Token();
                    if (tk.Length < 20) { msDown = true; return null; }

                    ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(
                        "https://api-edge.cognitive.microsofttranslator.com/translate"
                        + "?api-version=3.0&from=en&to=" + TargetLang);
                    req.Method = "POST";
                    req.ContentType = "application/json; charset=UTF-8";
                    req.UserAgent = Ua;
                    req.Headers.Add("Authorization", "Bearer " + tk);
                    req.Timeout = 25000;
                    req.ReadWriteTimeout = 25000;
                    byte[] body = Encoding.UTF8.GetBytes("[{\"Text\":\"" + JEsc(text) + "\"}]");
                    req.ContentLength = body.Length;
                    using (Stream s = req.GetRequestStream()) s.Write(body, 0, body.Length);

                    string json;
                    using (HttpWebResponse r = (HttpWebResponse)req.GetResponse())
                    using (StreamReader sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                        json = sr.ReadToEnd();

                    List<string> objs = Workshop.SplitObjects(json, "translations");
                    if (objs.Count == 0) return null;
                    string outText = Workshop.JStr(objs[0], "text");
                    return outText.Length > 0 ? outText : null;
                }
                catch (WebException we)
                {
                    HttpWebResponse hr = we.Response as HttpWebResponse;
                    // token 过期（401）重取一次就够，别循环
                    if (hr != null && (int)hr.StatusCode == 401 && attempt == 0) { token = ""; continue; }
                    // 404 / 403 / 405 基本就是鉴权端点下线了（实测已经 404），后面直接走兜底
                    if (hr == null || (int)hr.StatusCode == 404 || (int)hr.StatusCode == 403 || (int)hr.StatusCode == 405)
                        msDown = true;
                    Core.Log("WARN", "工坊翻译失败: " + we.Message);
                    return null;
                }
                catch (Exception ex)
                {
                    Core.Log("WARN", "工坊翻译失败: " + ex.Message);
                    return null;
                }
            }
            return null;
        }

        static string JEsc(string s)
        {
            StringBuilder sb = new StringBuilder(s.Length + 16);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// 会动的图（动图 WebP）的帧袋：帧由这里持有，界面只借用，别 Dispose 单帧。
    /// 2026-12-04：系统自带的 WPF 解码器能解动图 WebP（实测 giphy 的样本给 20 帧），
    /// 所以不引第三方库也能播 —— GIF 仍交给 PictureBox 自己动，WebP 用这个袋子逐帧换。
    /// </summary>
    internal sealed class WsAnim
    {
        public List<Image> Frames = new List<Image>();
        public int[] Delays = new int[0];          // 每帧停留毫秒，缺省 100
        public string Kind = "";                   // "gif" / "webp" / ""
        public bool IsAnim { get { return Frames.Count > 1; } }

        public int Delay(int i)
        {
            if (Delays == null || Delays.Length == 0) return 100;
            int v = Delays[i % Delays.Length];
            return v <= 0 ? 100 : v;
        }

        public void Dispose()
        {
            for (int i = 0; i < Frames.Count; i++) { try { Frames[i].Dispose(); } catch { } }
            Frames.Clear();
        }
    }

    /// <summary>工坊预览图：下载一次、落盘缓存，之后秒开。失败返回 null，界面画占位色块。</summary>
    internal static class WsThumb
    {
        const string Ua = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) L4D2Setup/2.52";
        static readonly List<Stream> keepStreams = new List<Stream>();   // 动图的流要活到进程结束，关了动画就停

        public static string CacheDir { get { return Path.Combine(Core.LogDir, "workshop-img"); } }

        static string CachePath(string id)
        {
            return Path.Combine(CacheDir, "img-" + WsText.SafeId(id) + ".bin");
        }

        /// <summary>取缓存里的原图字节（没缓存返回 null）。下载完存封面时优先用它，别再重新下一遍。</summary>
        internal static byte[] RawOf(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            try
            {
                string p = CachePath(id);
                if (!File.Exists(p)) return null;
                byte[] b = File.ReadAllBytes(p);
                return b != null && b.Length >= 64 ? b : null;
            }
            catch { return null; }
        }

        /// <summary>把原图字节补进缓存（SavePreview 拿到图后调用，浏览过的图不再重复下载）。</summary>
        internal static void PutRaw(string id, byte[] data)
        {
            if (string.IsNullOrEmpty(id) || data == null || data.Length < 64) return;
            try
            {
                Directory.CreateDirectory(CacheDir);
                File.WriteAllBytes(CachePath(id), data);
            }
            catch { }
        }

        /// <summary>取一格的原始字节：先看 shot-*.bin 缓存，没有再联网（长宽只用来拼缩略参数）。</summary>
        internal static byte[] Bytes(string url, string key, int maxW, int maxH)
        {
            if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(key) || maxW <= 0 || maxH <= 0) return null;
            string p = Path.Combine(CacheDir, "shot-" + WsText.SafeId(key) + ".bin");
            try
            {
                byte[] data = null;
                if (File.Exists(p))
                {
                    try { data = File.ReadAllBytes(p); }
                    catch { data = null; }
                }
                if (data == null || data.Length < 64)
                {
                    data = WsNet.GetImage(Workshop.ThumbUrl(url, maxW, maxH), Ua);
                    if (data == null || data.Length < 64) return null;
                    try
                    {
                        Directory.CreateDirectory(CacheDir);
                        File.WriteAllBytes(p, data);
                    }
                    catch { }
                }
                return data;
            }
            catch { return null; }
        }

        /// <summary>
        /// 动图：能给出多帧就返回整袋（动图 WebP），给不出就退回单帧（LoadShot 那一路）。
        /// 只给单帧时 Frames 里也有一张，调用方不用判空两次。
        /// </summary>
        internal static bool IsGif(byte[] d)
        {
            return d != null && d.Length > 6 && d[0] == 0x47 && d[1] == 0x49 && d[2] == 0x46;
        }

        /// <summary>
        /// GIF 逐帧解成「已经缩好」的单帧位图（2026-12-08）。
        /// 以前把 GIF 交给 PictureBox「自己动」，实际它只会停在第一帧 —— 这就是用户看到的「动图根本不播」。
        /// 这里用 SelectActiveFrame 一帧帧取出来，和动图 WebP 走同一套换帧口袋，界面层不用分格式。
        /// </summary>
        internal static List<Image> DecodeGifFrames(byte[] data, int maxW, int maxH, out int[] delays)
        {
            delays = new int[0];
            List<Image> got = new List<Image>();
            if (!IsGif(data) || maxW <= 0 || maxH <= 0) return got;
            try
            {
                using (MemoryStream ms = new MemoryStream(data))
                using (Image g = Image.FromStream(ms))
                {
                    int n = g.GetFrameCount(System.Drawing.Imaging.FrameDimension.Time);
                    if (n <= 1) return got;
                    List<int> ds = new List<int>();
                    try
                    {
                        System.Drawing.Imaging.PropertyItem pi = g.GetPropertyItem(0x5100);
                        int step = n > 0 ? pi.Len / n : 0;
                        if (step >= 4)
                            for (int k = 0; k < n; k++)
                            {
                                int v = BitConverter.ToInt32(pi.Value, k * step);
                                ds.Add(v <= 0 ? 100 : v * 10);          // GIF 的延时单位是 1/100 秒
                            }
                    }
                    catch { }
                    double kk = Math.Min((double)maxW / g.Width, (double)maxH / g.Height);
                    if (kk > 1) kk = 1;
                    int w = Math.Max(1, (int)(g.Width * kk));
                    int h = Math.Max(1, (int)(g.Height * kk));
                    for (int i = 0; i < n; i++)
                    {
                        try
                        {
                            g.SelectActiveFrame(System.Drawing.Imaging.FrameDimension.Time, i);
                            got.Add(Flatten(g, w, h));
                        }
                        catch { }
                    }
                    delays = ds.ToArray();
                }
            }
            catch { got.Clear(); }
            return got;
        }

        /// <summary>一份图片字节 → 帧袋（GIF 逐帧解、动图 WebP 走 WPF；都不成就返回空袋）。</summary>
        static WsAnim FromData(byte[] data, int maxW, int maxH)
        {
            WsAnim a = new WsAnim();
            if (data == null || data.Length < 64) return a;
            if (IsGif(data))
            {
                int[] gd;
                List<Image> gf = DecodeGifFrames(data, maxW, maxH, out gd);
                if (gf.Count > 1)
                {
                    a.Frames = gf; a.Delays = gd; a.Kind = "gif";
                    return a;
                }
                foreach (Image x in gf) { try { x.Dispose(); } catch { } }
            }
            if (IsWebp(data))
            {
                int[] delays = WebpDelays(data);
                List<Image> frames = DecodeWpfFrames(data, maxW, maxH);
                if (frames != null && frames.Count > 0)
                {
                    a.Frames = frames; a.Delays = delays; a.Kind = "webp";
                    return a;
                }
            }
            return a;
        }

        internal static WsAnim LoadAnim(string url, string key, int maxW, int maxH)
        {
            WsAnim a = new WsAnim();
            byte[] data = Bytes(url, key, maxW, maxH);
            a = FromData(data, maxW, maxH);
            if (a.Frames.Count > 0) return a;
            bool anim = false;
            Image one = LoadShot(url, key, maxW, maxH, false, out anim);
            if (one != null)
            {
                a.Frames.Add(one);
                a.Kind = IsGif(data) ? "gif" : (IsWebp(data) ? "webp" : "");
            }
            return a;
        }

        /// <summary>
        /// 主图（工坊预览封面）的帧袋：优先用已经落盘的原始字节，别为了播放再下一遍。
        /// 以前主图走的是静态 Load()，主图本身是动图时只能看到第一帧。
        /// </summary>
        internal static WsAnim LoadAnimMain(string url, string id, int maxW, int maxH)
        {
            WsAnim a = new WsAnim();
            byte[] data = RawOf(id);
            if (data == null)
            {
                try
                {
                    data = WsNet.GetImage(Workshop.ThumbUrl(url, maxW, maxH), Ua);
                    if (data != null) PutRaw(id, data);
                }
                catch { }
            }
            a = FromData(data, maxW, maxH);
            if (a.Frames.Count > 0) return a;
            Image one = Load(url, id, maxW, maxH);
            if (one != null)
            {
                a.Frames.Add(one);
                a.Kind = IsGif(data) ? "gif" : (IsWebp(data) ? "webp" : "");
            }
            return a;
        }

        static bool IsWebp(byte[] d)
        {
            if (d == null || d.Length < 16) return false;
            return d[0] == 0x52 && d[1] == 0x49 && d[2] == 0x46 && d[3] == 0x46
                && d[8] == 0x57 && d[9] == 0x45 && d[10] == 0x42 && d[11] == 0x50;
        }

        /// <summary>动图 WebP 每帧停留（ANMF 里第 12~14 字节是毫秒，24 位小端）。没有就返回空。</summary>
        internal static int[] WebpDelays(byte[] d)
        {
            List<int> got = new List<int>();
            try
            {
                int i = 12;
                while (i + 8 <= d.Length)
                {
                    bool anmf = d[i] == 0x41 && d[i + 1] == 0x4E && d[i + 2] == 0x4D && d[i + 3] == 0x46;
                    int size = d[i + 4] | (d[i + 5] << 8) | (d[i + 6] << 16) | (d[i + 7] << 24);
                    if (size < 0) break;
                    if (anmf && size >= 16 && i + 24 <= d.Length)
                    {
                        int dur = d[i + 20] | (d[i + 21] << 8) | (d[i + 22] << 16);
                        got.Add(dur <= 0 ? 100 : dur);
                    }
                    i += 8 + size + (size & 1);
                }
            }
            catch { }
            return got.ToArray();
        }

        /// <summary>把动图 WebP 的每一帧解出来，等比缩到 maxW×maxH 以内。</summary>
        internal static List<Image> DecodeWpfFrames(byte[] data, int maxW, int maxH)
        {
            List<Image> got = new List<Image>();
            if (data == null || data.Length < 64) return got;
            try
            {
                using (MemoryStream ms = new MemoryStream(data))
                {
                    System.Windows.Media.Imaging.BitmapDecoder dec =
                        System.Windows.Media.Imaging.BitmapDecoder.Create(ms,
                            System.Windows.Media.Imaging.BitmapCreateOptions.None,
                            System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                    int n = dec.Frames.Count;
                    for (int i = 0; i < n; i++)
                    {
                        System.Windows.Media.Imaging.BitmapSource fr = dec.Frames[i];
                        Bitmap bmp = WpfToBitmap(fr);
                        if (bmp == null) continue;
                        double k = Math.Min((double)maxW / bmp.Width, (double)maxH / bmp.Height);
                        if (k > 1) k = 1;
                        int w = Math.Max(1, (int)(bmp.Width * k));
                        int h = Math.Max(1, (int)(bmp.Height * k));
                        if (w != bmp.Width || h != bmp.Height) { Bitmap s2 = Flatten(bmp, w, h); bmp.Dispose(); bmp = s2; }
                        got.Add(bmp);
                    }
                }
            }
            catch { }
            return got;
        }

        static Bitmap WpfToBitmap(System.Windows.Media.Imaging.BitmapSource src)
        {
            if (src == null || src.PixelWidth <= 0) return null;
            try
            {
                System.Windows.Media.Imaging.FormatConvertedBitmap conv =
                    new System.Windows.Media.Imaging.FormatConvertedBitmap(src,
                        System.Windows.Media.PixelFormats.Bgra32, null, 0);
                int w = conv.PixelWidth, h = conv.PixelHeight;
                Bitmap bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                System.Drawing.Imaging.BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h),
                    System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                try { conv.CopyPixels(new System.Windows.Int32Rect(0, 0, w, h), bd.Scan0, bd.Stride * h, bd.Stride); }
                finally { bmp.UnlockBits(bd); }
                return bmp;
            }
            catch { return null; }
        }

        /// <summary>
        /// 图集里的一格（2026-12-03）：按地址取图、按 key 单独缓存，跟封面缓存分开存，别互相覆盖。
        /// GIF 单独处理 —— PictureBox 只有拿到文件路径才会逐帧播，内存里那份 Image 是死的第一帧，
        /// 所以动图落到临时目录再用 Image.FromFile 打开。
        /// </summary>
        internal static Image LoadShot(string url, string key, int maxW, int maxH, bool allowAnim, out bool isAnim)
        {
            isAnim = false;
            if (string.IsNullOrEmpty(url) || maxW <= 0 || maxH <= 0) return null;
            byte[] data = Bytes(url, key, maxW, maxH);
            if (data == null) return null;

            bool gif = data.Length > 6 && data[0] == 0x47 && data[1] == 0x49 && data[2] == 0x46;
            if (gif && allowAnim)
            {
                // 动图只能在内存里播：流必须一直开着，关掉动画就死；
                // 也不能落成文件让别处覆盖 —— 之前用 Image.FromFile，第二次写同名文件时
                // 旧图还在播，PictureBox 一画就抛 GDI+ 一般性错误（2026-12-03 真机复现）。
                // 只认真正多帧的：单帧 GIF 走下面的静态路，省一个动画定时器。
                try
                {
                    MemoryStream ms = new MemoryStream(data);
                    Image g = Image.FromStream(ms);
                    int frames = 0;
                    try { frames = g.GetFrameCount(System.Drawing.Imaging.FrameDimension.Time); }
                    catch { frames = 0; }
                    if (frames > 1)
                    {
                        lock (keepStreams) keepStreams.Add(ms);
                        isAnim = true;
                        return g;
                    }
                    g.Dispose();
                    ms.Dispose();
                    isAnim = false;
                }
                catch { isAnim = false; }
            }
            else if (gif)
            {
                isAnim = true;               // 缩略条用：角标要认得出这是动图，但只画第一帧
            }
            try
            {
                using (MemoryStream ms = new MemoryStream(data))
                using (Image raw = Image.FromStream(ms))
                    return Flatten(raw, raw.Width, raw.Height);
            }
            catch
            {
                // GDI+ 不认 WebP（工坊有的图就是 webp）：交给系统自带解码器取第一帧，取不到再画占位
                Bitmap wp = DecodeWpf(data);
                if (wp == null) return null;
                try { return Flatten(wp, wp.Width, wp.Height); }
                finally { wp.Dispose(); }
            }
        }

        /// <summary>
        /// 预览图缓存上限（2026-12-01 补）：之前只往里写、从不清理，实测 585 张堆了 365 MB。
        /// 总字节超过 maxBytes 就按「最久没被写过」删到 keepBytes 以下。只在启动时调一次，不新增配置项。
        /// </summary>
        internal static void PruneCache(long maxBytes, long keepBytes)
        {
            try
            {
                if (!Directory.Exists(CacheDir)) return;
                // 主图 img-* 和详情截图 shot-* 一起算：原来只数 img-*，
                // 实测 shot-* 攒到 50 个 / 15.9 MB 也从没被删过（同一个 ID 的新图才会覆盖旧图）。
                string[] imgs = Directory.GetFiles(CacheDir, "img-*.bin");
                string[] shots = Directory.GetFiles(CacheDir, "shot-*.bin");
                string[] files = new string[imgs.Length + shots.Length];
                imgs.CopyTo(files, 0);
                shots.CopyTo(files, imgs.Length);
                if (files.Length == 0) return;
                long total = 0;
                for (int i = 0; i < files.Length; i++) { try { total += new FileInfo(files[i]).Length; } catch { } }
                if (total <= maxBytes) return;
                Array.Sort(files, delegate(string a, string b)
                {
                    DateTime ta, tb;
                    try { ta = File.GetLastWriteTimeUtc(a); } catch { ta = DateTime.MinValue; }
                    try { tb = File.GetLastWriteTimeUtc(b); } catch { tb = DateTime.MinValue; }
                    return ta.CompareTo(tb);
                });
                long freed = 0;
                int n = 0;
                for (int i = 0; i < files.Length && total > keepBytes; i++)
                {
                    long len = 0;
                    try { len = new FileInfo(files[i]).Length; } catch { }
                    try
                    {
                        File.Delete(files[i]);
                        total -= len; freed += len; n++;
                    }
                    catch { }
                }
                Core.Log("INFO", "图片缓存超上限，清掉 " + n + " 张 / " + Core.Human(freed));
            }
            catch { }
        }

        /// <summary>
        /// 把任意 Image 压成一张真正的单帧位图（2026-12-03）。
        /// 起因：工坊主图经常是动图 GIF，new Bitmap(动图, w, h) 出来的位图仍带多帧信息，
        /// 塞进 PictureBox 后动画器会去取帧，取不到就抛 GDI+ 一般性错误（真机复现过两次）。
        /// 用 Graphics 重新画一遍，出来的是干净的 32bpp 单帧图，动画器不会再碰它。
        /// </summary>
        /// <summary>
        /// WebP（以及 GDI+ 不认的其它格式）兜底：用系统自带的 WPF 解码器取第一帧，再转回 GDI+ 位图。
        /// .NET Framework 4 自带 PresentationCore/WindowsBase，不需要额外 dll；系统没装对应解码器
        /// 就返回 null，调用方照旧画占位色块 —— 不许因此崩。
        /// </summary>
        internal static Bitmap DecodeWpf(byte[] data)
        {
            if (data == null || data.Length < 64) return null;
            try
            {
                using (MemoryStream ms = new MemoryStream(data))
                {
                    System.Windows.Media.Imaging.BitmapFrame frame =
                        System.Windows.Media.Imaging.BitmapFrame.Create(ms,
                            System.Windows.Media.Imaging.BitmapCreateOptions.None,
                            System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                    if (frame == null || frame.PixelWidth <= 0 || frame.PixelHeight <= 0) return null;
                    System.Windows.Media.Imaging.FormatConvertedBitmap conv =
                        new System.Windows.Media.Imaging.FormatConvertedBitmap(
                            frame, System.Windows.Media.PixelFormats.Bgra32, null, 0);
                    int w = conv.PixelWidth, h = conv.PixelHeight;
                    Bitmap bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    System.Drawing.Imaging.BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h),
                        System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    try { conv.CopyPixels(new System.Windows.Int32Rect(0, 0, w, h), bd.Scan0, bd.Stride * h, bd.Stride); }
                    finally { bmp.UnlockBits(bd); }
                    return bmp;
                }
            }
            catch { return null; }
        }

        internal static Bitmap Flatten(Image src, int w, int h)
        {
            Bitmap flat = new Bitmap(Math.Max(1, w), Math.Max(1, h), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            if (src == null) return flat;
            using (Graphics g = Graphics.FromImage(flat))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, 0, 0, flat.Width, flat.Height);
            }
            return flat;
        }

        /// <summary>缓存里这张是不是动图（GIF 且真的多帧）。只读本地文件，不联网。</summary>
        internal static bool IsAnimCached(string id)
        {
            byte[] b = RawOf(id);
            if (b == null || b.Length < 6) return false;
            if (!(b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46)) return false;
            try
            {
                using (MemoryStream ms = new MemoryStream(b))
                using (Image im = Image.FromStream(ms))
                    return im.GetFrameCount(System.Drawing.Imaging.FrameDimension.Time) > 1;
            }
            catch { return false; }
        }

        public static Image Load(string url, string id, int maxW, int maxH)
        {
            return Load(url, id, maxW, maxH, false, false);
        }

        /// <summary>
        /// 只看本地缓存、绝不联网（没有缓存就返回 null）。给推荐墙「缓存优先」那段用：
        /// 已经缓存的图毫秒级上墙，不用排在慢图后面干等（2026-12-02 用户反馈）。
        /// </summary>
        internal static Image FromCache(string id, int maxW, int maxH, bool cover)
        {
            return Load("", id, maxW, maxH, cover, true);
        }

        /// <summary>填满裁切版本：详情页横幅用（等比缩放会在两侧留大片空白）。</summary>
        public static Image LoadCover(string url, string id, int w, int h)
        {
            return Load(url, id, w, h, true, false);
        }

        static Image Load(string url, string id, int maxW, int maxH, bool cover, bool cacheOnly)
        {
            if (string.IsNullOrEmpty(id) || maxW <= 0 || maxH <= 0) return null;
            if (!cacheOnly && string.IsNullOrEmpty(url)) return null;
            try
            {
                string p = CachePath(id);
                byte[] data = null;
                if (File.Exists(p))
                {
                    try { data = File.ReadAllBytes(p); }
                    catch { data = null; }
                }
                if (data == null || data.Length < 64)
                {
                    if (cacheOnly) return null;          // 只看缓存：这里就停，不联网
                    // 走联网层 + Steam 服务端缩放参数（避免每张缩略图都去拉几 MB 的 4K 原图）
                    // 缩略图超时收成 8 秒：一线慢图最多挡 8 秒，别把整墙拖到 15 秒。
                    // 2026-12-02：画廊的卡是 480 宽那档，以前判定只认 ≤320，480 也按 15 秒算，
                    // 慢图一占车道就是 15 秒，后面全排队 —— 这里把缩略图档放到 640 宽。
                    // 详情页大图仍给 15 秒（体积大，慢网下 8 秒容易误杀）。DNS 一次 4~6 秒，8 秒刚够。
                    int timeoutMs = (maxW <= 640 && maxH <= 640) ? 8000 : 15000;
                    data = WsNet.GetBytes(Workshop.ThumbUrl(url, maxW, maxH), Ua, timeoutMs);
                    if (data == null || data.Length < 64) return null;
                    try
                    {
                        Directory.CreateDirectory(CacheDir);
                        File.WriteAllBytes(p, data);
                    }
                    catch { }
                }

                // Image.FromStream 要求流活着，所以就地复制成独立 Bitmap 再交给界面
                using (MemoryStream ms2 = new MemoryStream(data))
                using (Image raw = Image.FromStream(ms2))
                {
                    if (cover)
                    {
                        // 填满裁切（详情页横幅用）：按长边放大到刚好盖住目标框，再居中裁一块，
                        // 不会像等比缩放那样在两侧留出大片空白
                        double kc = Math.Max((double)maxW / raw.Width, (double)maxH / raw.Height);
                        int cw = Math.Max(1, (int)Math.Ceiling(raw.Width * kc));
                        int chh = Math.Max(1, (int)Math.Ceiling(raw.Height * kc));
                        using (Bitmap mid = new Bitmap(cw, chh))
                        {
                            using (Graphics g = Graphics.FromImage(mid))
                            {
                                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                                g.DrawImage(raw, 0, 0, cw, chh);
                            }
                            Rectangle src = new Rectangle(Math.Max(0, (cw - maxW) / 2), Math.Max(0, (chh - maxH) / 2), maxW, maxH);
                            Bitmap cut = new Bitmap(maxW, maxH);
                            using (Graphics g2 = Graphics.FromImage(cut))
                            using (Bitmap clipped = mid.Clone(src, mid.PixelFormat))
                                g2.DrawImageUnscaled(clipped, 0, 0);
                            return cut;
                        }
                    }
                    double k = Math.Min((double)maxW / raw.Width, (double)maxH / raw.Height);
                    if (k > 1) k = 1;
                    int w = Math.Max(1, (int)(raw.Width * k));
                    int h = Math.Max(1, (int)(raw.Height * k));
                    return Flatten(raw, w, h);       // 动图 GIF 也必须压成单帧，否则 PictureBox 会崩
                }
            }
            catch (Exception ex)
            {
                // 缓存里躺着的不是图片（HTML 错误页 / 截断文件）：删掉，下次重新下，别一直拿坏文件解码
                try { string p = CachePath(id); if (File.Exists(p)) File.Delete(p); } catch { }
                Core.Log("WARN", "工坊预览图失败(" + id + "): " + ex.Message);
                return null;
            }
        }
    }
}
