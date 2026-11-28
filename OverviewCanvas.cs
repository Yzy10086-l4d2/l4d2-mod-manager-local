using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace Installer
{
    /// <summary>
    /// 套装总览：一块深色看板，左边选大类，右边列这个类里每个位置装的是什么。
    ///
    /// 这里**不能改**：没有候选列、没有勾选框、没有「装这个」按钮。
    /// 要换 MOD 就点一行，跳回方案树 —— 改只在一个地方改，两边不会各说各话。
    /// </summary>
    internal sealed class OverviewCanvas : Control
    {
        private readonly MainForm mf;
        private readonly OvLayout layout = new OvLayout();
        private OvModel model;
        private int selCat;
        private float scrollList, scrollDetail;

        private OvSlot hover;
        private int hoverCat = -1;

        // 拖大类：按下记起点，过了 5px 才算拖，松手时按落点重排（跟方案树共用 CatPrefs 的顺序）
        private int dragCat = -1;
        private bool dragging;
        private Point dragStart, dragPos;
        private int dropAt = -1;
        private bool dropAfter;

        // 键盘走到哪一层：-1 = 左栏大类，>=0 = 右栏第几行（空格开/关，回车弹候选，← 退回大类）
        private int rowFocus = -1;

        // 每个位置上一次装的是哪个：关掉以后再打开，直接装回它，不再弹菜单
        private readonly Dictionary<string, ModGroup> lastPick = new Dictionary<string, ModGroup>(StringComparer.OrdinalIgnoreCase);
        private readonly ToolTip tip;

        // 换底盘时这块看板要跟着变，所以用属性取值，不用 static readonly
        // （静态字段只在类第一次用到时求值一次，切底盘不会重新算）。
        private static Color BoardTop { get { return Theme.Bg; } }
        private static Color BoardBot { get { return Color.FromArgb(12, 14, 17); } }
        private static Color Ink1 { get { return Theme.Ink; } }
        private static Color Ink2 { get { return Theme.Ink2; } }
        private static Color Ink3 { get { return Theme.Ink3; } }
        private static Color Accent { get { return Theme.Accent; } }
        private static Color Good { get { return Theme.Ok; } }
        private static Color Amber { get { return Theme.Warn; } }

        /// <summary>半透明的前景色：深底上铺一层白。</summary>
        private static Color Wash(int a)
        {
            return Color.FromArgb(a, 255, 255, 255);
        }

        /// <summary>选中/悬停的底色：一抹暖白，比纯白柔和。</summary>
        private static Color Tint(int a)
        {
            return Color.FromArgb(a, 255, 240, 215);
        }

        private readonly Font fTitle = new Font("Microsoft YaHei", 15.5f, FontStyle.Bold);
        private readonly Font fBig = new Font("Microsoft YaHei", 14f, FontStyle.Bold);
        private readonly Font fSub = new Font("Microsoft YaHei", 9.3f);
        private readonly Font fCat = new Font("Microsoft YaHei", 12f);
        private readonly Font fNum = new Font("Microsoft YaHei", 9.8f);
        private readonly Font fRow = new Font("Microsoft YaHei", 11.2f);
        private readonly Font fMod = new Font("Microsoft YaHei", 10.4f);
        private readonly Font fSmall = new Font("Microsoft YaHei", 8.8f);

        internal OverviewCanvas(MainForm form)
        {
            mf = form;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint
                     | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = BoardBot;
            TabStop = true;
            AccessibleName = "套装总览";
            AccessibleRole = AccessibleRole.List;

            tip = new ToolTip();
            tip.InitialDelay = 450;
            tip.ReshowDelay = 150;
            tip.AutoPopDelay = 30000;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                tip.Dispose();
                fTitle.Dispose(); fBig.Dispose(); fSub.Dispose(); fCat.Dispose();
                fNum.Dispose(); fRow.Dispose(); fMod.Dispose(); fSmall.Dispose();
            }
            base.Dispose(disposing);
        }

        // ================= 数据 =================

        /// <summary>从方案树重建。选中的大类按名字留住，滚动位置不动。</summary>
        internal void Rebuild()
        {
            string keep = (model != null && selCat >= 0 && selCat < model.Cats.Count)
                        ? model.Cats[selCat].Title : null;

            List<Slot> slots = mf.Tree == null ? null : mf.Tree.Slots;
            int add, del;
            mf.SchemeDiff(out add, out del);
            model = OvModel.Build(slots, mf.CountChecked,
                                  delegate(ModItem p) { return mf.IsChecked(p.Key); },
                                  mf.SchemeName, add, del);

            selCat = 0;
            if (keep != null)
                for (int i = 0; i < model.Cats.Count; i++)
                    if (model.Cats[i].Title == keep) { selCat = i; break; }

            if (scrollList < 0f) scrollList = 0f;
            if (scrollDetail < 0f) scrollDetail = 0f;
            hover = null;
            hoverCat = -1;
            Relayout();
        }

        /// <summary>勾选变了但树没重建：只刷新数字，滚动和选中都不动。</summary>
        internal void RefreshPicks()
        {
            Rebuild();
        }

        private void Relayout()
        {
            if (model == null) return;
            layout.Arrange(model, selCat, ClientSize, scrollList, scrollDetail);
            scrollList = Math.Max(0f, Math.Min(layout.MaxScrollList, scrollList));
            scrollDetail = Math.Max(0f, Math.Min(layout.MaxScrollDetail, scrollDetail));
            layout.Arrange(model, selCat, ClientSize, scrollList, scrollDetail);
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Relayout();
        }

        /// <summary>截图 / 自检用：选中某个大类。</summary>
        internal void SelectCatForShot(string title)
        {
            if (model == null) return;
            for (int i = 0; i < model.Cats.Count; i++)
                if (model.Cats[i].Title == title) { selCat = i; scrollDetail = 0f; break; }
            Relayout();
        }

        // ================= 绘制 =================

        protected override void OnPaint(PaintEventArgs e)
        {
            // 自绘画布抛异常会被 WinForms 盖一张红叉，问题就藏住了 —— 记进日志
            try { PaintAll(e); }
            catch (Exception ex) { Core.Log("FAIL", "OVPAINT " + ex.ToString()); }
        }

        private void PaintAll(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            Board(g);

            if (model == null || model.Cats.Count == 0)
            {
                Center(g, "正在读库…");
                return;
            }

            Header(g);
            Captions(g);

            GraphicsState save = g.Save();
            float contentTop = layout.ListY + layout.CapH;
            g.SetClip(new RectangleF(0f, contentTop, ClientSize.Width,
                                     Math.Max(1f, layout.ListBottom - contentTop)));
            LeftList(g);
            Detail(g);
            DragOverlay(g);
            g.Restore(save);

            ScrollBars(g);
            Hint(g);
        }

        private void Center(Graphics g, string s)
        {
            using (StringFormat sf = new StringFormat())
            using (SolidBrush b = new SolidBrush(Ink3))
            {
                sf.Alignment = StringAlignment.Center;
                g.DrawString(s, fCat, b, new RectangleF(0, ClientSize.Height * 0.45f, ClientSize.Width, 30), sf);
            }
        }

        private void Board(Graphics g)
        {
            using (LinearGradientBrush b = new LinearGradientBrush(
                       new Rectangle(0, 0, Math.Max(2, ClientSize.Width), Math.Max(2, ClientSize.Height)),
                       BoardTop, BoardBot, LinearGradientMode.Vertical))
                g.FillRectangle(b, ClientRectangle);

            // 中间那团光晕：把看板中心提亮一层，和上下两档底色一起做出层次
            using (GraphicsPath p = new GraphicsPath())
            {
                float cx = ClientSize.Width * 0.5f, cy = ClientSize.Height * 0.32f;
                float rx = ClientSize.Width * 0.52f, ry = ClientSize.Height * 0.62f;
                p.AddEllipse(cx - rx, cy - ry, rx * 2, ry * 2);
                using (PathGradientBrush pb = new PathGradientBrush(p))
                {
                    pb.CenterColor = Wash(24);
                    pb.SurroundColors = new Color[] { Color.FromArgb(0, 0, 0, 0) };
                    g.FillPath(pb, p);
                }
            }
        }

        private void Header(Graphics g)
        {
            float x = layout.SidePad;
            string title = model.Profile.Length == 0 ? "当前勾选" : "「" + model.Profile + "」";

            using (SolidBrush b = new SolidBrush(Ink1))
                g.DrawString(title, fTitle, b, new RectangleF(x, 22f, ClientSize.Width - x * 2f - 240f, 30f));

            // 一句汇总：几个位置有 MOD、几个 vpk、多大
            float pct = model.SlotsTotal == 0 ? 0f : (float)model.SlotsOn / model.SlotsTotal;
            string sub = "这套：" + model.SlotsOn + " / " + model.SlotsTotal + " 个位置有 MOD"
                       + "　·　" + model.Parts + " 个 vpk"
                       + "　·　" + Core.Human(model.Size);
            using (SolidBrush b = new SolidBrush(Ink2))
                g.DrawString(sub, fSub, b, new RectangleF(x, 58f, ClientSize.Width - x * 2f - 240f, 20f));

            if (model.Profile.Length > 0 && (model.DiffAdd > 0 || model.DiffDel > 0))
            {
                string d = "和方案对不上：多 " + model.DiffAdd + " / 少 " + model.DiffDel;
                using (SolidBrush b = new SolidBrush(Amber))
                    g.DrawString(d, fSub, b, new RectangleF(x, 58f + 20f, ClientSize.Width - x * 2f, 18f));
            }

            // 右侧：覆盖率
            float bw = 200f, bx = ClientSize.Width - layout.SidePad - bw;
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Far;
                using (SolidBrush b = new SolidBrush(pct > 0f ? Ink1 : Ink3))
                    g.DrawString((int)Math.Round(pct * 100f) + "%", fBig, b,
                                 new RectangleF(bx, 26f, bw, 24f), sf);
            }
            float by = 58f;
            using (GraphicsPath p = Round(new RectangleF(bx, by, bw, 5f), 2.5f))
            using (SolidBrush b = new SolidBrush(Wash(26)))
                g.FillPath(b, p);
            float fill = Math.Max(0f, Math.Min(1f, pct)) * bw;
            if (fill > 3f)
                using (GraphicsPath p = Round(new RectangleF(bx, by, fill, 5f), 2.5f))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(190, Good)))
                    g.FillPath(b, p);
        }

        private void Captions(Graphics g)
        {
            using (SolidBrush cap = new SolidBrush(Ink3))
            {
                g.DrawString("大类 · " + model.Cats.Count, fSmall, cap, layout.ListX + 2f, layout.ListY + 3f);
                OvCat cat = layout.CatAt(model, selCat);
                if (cat != null)
                {
                    string t = cat.Title + " · " + cat.Slots.Count + " 个位置 · 装了 " + cat.On;
                    g.DrawString(t, fSmall, cap, layout.DetailX + 2f, layout.DetailY + 3f);
                }
            }
        }

        private void LeftList(Graphics g)
        {
            float contentTop = layout.ListY + layout.CapH;
            for (int i = 0; i < model.Cats.Count; i++)
            {
                OvCat c = model.Cats[i];
                if (dragging && i == dragCat) continue;      // 被拖着的那张卡由 DragOverlay 画
                if (c.Y + c.H < contentTop - 2f || c.Y > layout.ListBottom + 2f) continue;

                RectangleF r = new RectangleF(layout.ListX, c.Y, layout.ListW, c.H);
                bool sel = i == selCat;
                bool hot = i == hoverCat;

                bool kbFocus = sel && Focused && rowFocus < 0;
                using (GraphicsPath p = Round(r, 8f))
                {
                    int a = sel ? 26 : (hot ? 12 : 6);
                    using (SolidBrush b = new SolidBrush(Tint(a)))
                        g.FillPath(b, p);
                    Color bc = sel ? Color.FromArgb(kbFocus ? 255 : 200, Accent)
                                   : Color.FromArgb(hot ? 40 : 18, 255, 235, 205);
                    float bw = sel ? (kbFocus ? 2.2f : 1.4f) : 1f;
                    using (Pen pen = new Pen(bc, bw))
                        g.DrawPath(pen, p);
                }
                if (sel)
                    using (GraphicsPath p = Round(new RectangleF(r.X + 1.5f, r.Y + 8f, 2.6f, r.Height - 16f), 1.2f))
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(220, Accent)))
                        g.FillPath(b, p);

                // 类名
                using (SolidBrush b = new SolidBrush(sel ? Ink1 : (c.On > 0 ? Ink2 : Ink3)))
                    g.DrawString(c.Title, fCat, b, new RectangleF(r.X + 14f, r.Y + 9f, r.Width - 88f, 20f));

                // 8/19
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Far;
                    using (SolidBrush b = new SolidBrush(c.On > 0 ? Good : Ink3))
                        g.DrawString(c.On + "/" + c.Total, fNum, b,
                                     new RectangleF(r.X, r.Y + 11f, r.Width - 14f, 18f), sf);
                }

                // 覆盖率细条
                float trackW = r.Width - 28f, ty = r.Y + r.Height - 11f;
                using (GraphicsPath p = Round(new RectangleF(r.X + 14f, ty, trackW, 3f), 1.5f))
                using (SolidBrush b = new SolidBrush(Wash(20)))
                    g.FillPath(b, p);
                float k = c.Total == 0 ? 0f : (float)c.On / c.Total;
                float fw = trackW * k;
                if (fw > 2f)
                    using (GraphicsPath p = Round(new RectangleF(r.X + 14f, ty, fw, 3f), 1.5f))
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(170, Good)))
                        g.FillPath(b, p);
            }
        }

        private void Detail(Graphics g)
        {
            OvCat cat = layout.CatAt(model, selCat);
            if (cat == null) return;
            float contentTop = layout.DetailY + layout.CapH;

            // 小分类标题
            foreach (OvHead hd in model.Heads)
            {
                if (hd.Y + 18f < contentTop - 2f || hd.Y > layout.DetailBottom) continue;
                using (SolidBrush b = new SolidBrush(Ink3))
                {
                    SizeF sz = g.MeasureString(hd.Text, fSmall);
                    g.DrawString(hd.Text, fSmall, b, layout.DetailX + 2f, hd.Y + 3f);
                    float lx = layout.DetailX + 2f + sz.Width + 10f;
                    using (Pen pen = new Pen(Wash(16), 1f))
                        g.DrawLine(pen, lx, hd.Y + 11f, layout.DetailX + layout.DetailW, hd.Y + 11f);
                }
            }

            OvSlot foc = (rowFocus >= 0 && rowFocus < cat.Slots.Count) ? cat.Slots[rowFocus] : null;
            foreach (OvSlot s in cat.Slots)
            {
                if (s.Y + s.H < contentTop - 2f || s.Y > layout.DetailBottom) continue;
                Row(g, s, s == hover, s == foc);
            }
        }

        /// <summary>拖大类时：落点画一条线，手上那张卡跟着鼠标走。</summary>
        private void DragOverlay(Graphics g)
        {
            if (!dragging || dragCat < 0 || dragCat >= model.Cats.Count) return;

            if (dropAt >= 0 && dropAt < model.Cats.Count)
            {
                OvCat t = model.Cats[dropAt];
                float y = dropAfter ? t.Y + t.H + 3f : t.Y - 3f;
                using (Pen p = new Pen(Color.FromArgb(220, Accent), 2f))
                    g.DrawLine(p, layout.ListX, y, layout.ListX + layout.ListW, y);
            }

            OvCat src = model.Cats[dragCat];
            RectangleF r = new RectangleF(layout.ListX, dragPos.Y - src.H * 0.5f, layout.ListW, src.H);
            using (GraphicsPath p = Round(r, 8f))
            {
                using (SolidBrush b = new SolidBrush(Theme.SurfaceAlt))
                    g.FillPath(b, p);
                using (Pen pen = new Pen(Color.FromArgb(230, Accent), 1.6f))
                    g.DrawPath(pen, p);
            }
            using (SolidBrush b = new SolidBrush(Ink1))
                g.DrawString(src.Title, fCat, b, new RectangleF(r.X + 14f, r.Y + 9f, r.Width - 88f, 20f));
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Far;
                using (SolidBrush b = new SolidBrush(src.On > 0 ? Good : Ink3))
                    g.DrawString(src.On + "/" + src.Total, fNum, b,
                                 new RectangleF(r.X, r.Y + 11f, r.Width - 14f, 18f), sf);
            }
        }

        private void Row(Graphics g, OvSlot s, bool hot, bool foc)
        {
            RectangleF r = new RectangleF(layout.DetailX, s.Y, layout.DetailW, s.H);

            if (foc)
                using (GraphicsPath p = Round(new RectangleF(r.X - 1f, r.Y - 1f, r.Width + 2f, r.Height + 2f), 8f))
                using (Pen pen = new Pen(Color.FromArgb(210, Ink1), 1.2f))
                    g.DrawPath(pen, p);

            if (hot)
                using (GraphicsPath p = Round(r, 7f))
                using (SolidBrush b = new SolidBrush(Wash(14)))
                    g.FillPath(b, p);

            // 已装用左边那个绿点标，不再画竖条 —— 彩色竖边框在列表行上是廉价信号
            // 状态点
            float dx = r.X + 16f, dy = r.Y + r.Height * 0.5f;
            if (s.HasMod)
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb(230, Good)))
                    g.FillEllipse(b, dx - 3.5f, dy - 3.5f, 7f, 7f);
            }
            else if (s.Empty)
            {
                using (Pen pen = new Pen(Color.FromArgb(90, Ink3), 1.2f))
                    g.DrawEllipse(pen, dx - 3.5f, dy - 3.5f, 7f, 7f);
            }
            else
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb(70, Ink3)))
                    g.FillEllipse(b, dx - 2.2f, dy - 2.2f, 4.4f, 4.4f);
            }

            float nameW = layout.DetailW >= 460f ? 168f : 128f;
            float sizeW = 84f;
            float swW = 46f;

            // 位置名
            using (SolidBrush b = new SolidBrush(s.HasMod ? Ink1 : (s.Empty ? Ink3 : Ink2)))
                g.DrawString(s.Name, fRow, b,
                    new RectangleF(r.X + 30f, r.Y + 8f, nameW, 20f), Ellipsis());

            // 右边到左：开关 / 大小 / MOD 名
            float sizeX = r.X + r.Width - swW - sizeW;
            float modX = r.X + 30f + nameW + 12f;
            float modW = Math.Max(60f, sizeX - modX - 10f);

            string sizeText = "";
            if (s.Size > 0) sizeText = Core.Human(s.Size);
            else if (s.Partial) sizeText = s.Parts + "/" + s.AllParts + " vpk";
            if (sizeText.Length > 0)
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Far;
                    using (SolidBrush b = new SolidBrush(Ink3))
                        g.DrawString(sizeText, fSmall, b, new RectangleF(sizeX, r.Y + 11f, sizeW, 16f), sf);
                }

            // MOD 名
            string mt = s.ModText;
            if (s.Partial && s.On.Count > 0) mt += "（" + s.Parts + "/" + s.AllParts + "）";
            // 已装的 MOD 名比位置名低一档：靠暖白和字重一起分层，不用再换色
            Color mc = s.HasMod ? Color.FromArgb(238, 224, 200) : Ink3;
            using (SolidBrush b = new SolidBrush(mc))
                g.DrawString(mt, fMod, b, new RectangleF(modX, r.Y + 8f, modW, 20f), Ellipsis());

            Switch(g, s, r, swW);
        }

        /// <summary>行尾那个开关：开 = 这套里装它。轨道 34×18，整块 46×行高都算点击区。</summary>
        private static void Switch(Graphics g, OvSlot s, RectangleF r, float swW)
        {
            if (s.Empty) return;                 // 库里没东西可装：不给一个按了没用的开关
            RectangleF track = new RectangleF(r.Right - swW + 6f, r.Y + (r.Height - 18f) * 0.5f, 34f, 18f);
            bool on = s.HasMod;
            using (GraphicsPath p = Round(track, 9f))
            {
                using (SolidBrush b = new SolidBrush(on ? Color.FromArgb(185, Good) : Wash(20)))
                    g.FillPath(b, p);
                using (Pen pen = new Pen(on ? Color.FromArgb(220, Good) : Wash(48), 1f))
                    g.DrawPath(pen, p);
            }
            float kx = on ? track.Right - 15f : track.X + 2f;
            using (SolidBrush b = new SolidBrush(on ? Theme.Bg : Theme.Ink2))
                g.FillEllipse(b, kx, track.Y + 2f, 14f, 14f);
        }

        private static StringFormat Ellipsis()
        {
            StringFormat sf = new StringFormat();
            sf.Trimming = StringTrimming.EllipsisCharacter;
            sf.FormatFlags = StringFormatFlags.NoWrap;
            return sf;
        }

        private void ScrollBars(Graphics g)
        {
            DetailBar(g);
            ListBar(g);
        }

        private void DetailBar(Graphics g)
        {
            float max = layout.MaxScrollDetail;
            if (max <= 1f) return;
            float viewH = layout.DetailViewH;
            float h = Math.Max(24f, viewH * viewH / (viewH + max));
            float t = scrollDetail / max;
            float y = layout.DetailY + layout.CapH + (viewH - h) * t;
            float x = layout.DetailX + layout.DetailW + 10f;
            using (GraphicsPath p = Round(new RectangleF(x, layout.DetailY + layout.CapH, 3.5f, viewH), 1.75f))
            using (SolidBrush b = new SolidBrush(Wash(14)))
                g.FillPath(b, p);
            using (GraphicsPath p = Round(new RectangleF(x, y, 3.5f, h), 1.75f))
            using (SolidBrush b = new SolidBrush(Wash(70)))
                g.FillPath(b, p);
        }

        private void ListBar(Graphics g)
        {
            float max = layout.MaxScrollList;
            if (max <= 1f) return;
            float viewH = layout.ListViewH;
            float h = Math.Max(24f, viewH * viewH / (viewH + max));
            float t = scrollList / max;
            float y = layout.ListY + layout.CapH + (viewH - h) * t;
            float x = layout.ListX + layout.ListW + 6f;
            using (GraphicsPath p = Round(new RectangleF(x, y, 3.5f, h), 1.75f))
            using (SolidBrush b = new SolidBrush(Wash(60)))
                g.FillPath(b, p);
        }

        private void Hint(Graphics g)
        {
            string s = "开关＝装 / 不装（装回上一次那个）　·　点名字＝换一个　·　拖或右键大类＝换顺序　·　←→ 进出明细，空格开关";
            using (SolidBrush b = new SolidBrush(Wash(96)))
                g.DrawString(s, fSmall, b,
                    new RectangleF(layout.SidePad, ClientSize.Height - 26f,
                                   ClientSize.Width - layout.SidePad * 2f, 18f));
        }

        private static GraphicsPath Round(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            if (r.Width < 2f || r.Height < 2f) { p.AddRectangle(new RectangleF(r.X, r.Y, Math.Max(2f, r.Width), Math.Max(2f, r.Height))); return p; }
            float d = Math.Min(rad * 2f, Math.Min(r.Width, r.Height));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // ================= 命中 =================

        private int HitCat(Point p)
        {
            if (model == null || p.X < layout.ListX || p.X > layout.ListX + layout.ListW
                || p.Y < layout.ListY + layout.CapH || p.Y > layout.ListBottom) return -1;
            for (int i = 0; i < model.Cats.Count; i++)
            {
                OvCat c = model.Cats[i];
                if (p.Y >= c.Y && p.Y <= c.Y + c.H) return i;
            }
            return -1;
        }

        private OvSlot HitSlot(Point p)
        {
            if (model == null || p.X < layout.DetailX || p.X > layout.DetailX + layout.DetailW
                || p.Y < layout.DetailY + layout.CapH || p.Y > layout.DetailBottom) return null;
            OvCat cat = layout.CatAt(model, selCat);
            if (cat == null) return null;
            foreach (OvSlot s in cat.Slots)
                if (p.Y >= s.Y && p.Y <= s.Y + s.H) return s;
            return null;
        }

        // ================= 交互 =================

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            // 拖着大类走：过了 5px 才算拖（不然点一下也会被当成拖）
            if (dragCat >= 0 && (e.Button & MouseButtons.Left) != 0)
            {
                if (!dragging && Math.Abs(e.Y - dragStart.Y) > 5) dragging = true;
                if (dragging)
                {
                    dragPos = e.Location;
                    dropAt = HitCat(e.Location);
                    dropAfter = dropAt >= 0 && model.Cats[dropAt].Y + model.Cats[dropAt].H * 0.5f < e.Y;
                    tip.SetToolTip(this, "");
                    Cursor = Cursors.SizeNS;
                    Invalidate();
                    return;
                }
            }

            OvSlot h = HitSlot(e.Location);
            int hc = HitCat(e.Location);
            if (h != hover || hc != hoverCat)
            {
                hover = h;
                hoverCat = hc;
                tip.SetToolTip(this, h == null ? "" : TipFor(h));
                Cursor = (h != null || hc >= 0) ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragCat < 0) return;

            int from = dragCat;
            bool was = dragging;
            dragCat = -1;
            dragging = false;
            Cursor = Cursors.Default;

            if (was && dropAt >= 0 && dropAt != from && model != null && from < model.Cats.Count && dropAt < model.Cats.Count)
            {
                // 大类顺序跟方案树是同一份（CatPrefs）：这里拖完，方案树那边立刻也是这个顺序
                CatPrefs.MoveCatTo(model.Cats[from].Title, model.Cats[dropAt].Title, dropAfter);
                Rebuild();
            }
            else Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            int ci = HitCat(e.Location);

            // 右键大类：拖动之外的一条路 —— 键盘 / 触控板用户也能换顺序
            if (e.Button == MouseButtons.Right)
            {
                if (ci >= 0) { selCat = ci; rowFocus = -1; Relayout(); ShowCatMenu(ci, e.Location); }
                return;
            }

            if (ci >= 0)
            {
                if (ci != selCat) { selCat = ci; scrollDetail = 0f; hover = null; Relayout(); }
                rowFocus = -1;
                dragCat = ci;
                dragging = false;
                dragStart = e.Location;
                dragPos = e.Location;
                dropAt = -1;
                return;
            }
            OvSlot s = HitSlot(e.Location);
            if (s == null) return;

            OvCat cat = layout.CatAt(model, selCat);
            rowFocus = cat == null ? -1 : cat.Slots.IndexOf(s);

            if (OnSwitch(s, e.Location)) Toggle(s, e.Location);
            else ShowPicker(s, e.Location);
        }

        /// <summary>右键大类：上移 / 下移。拖动那条路的键盘替代。</summary>
        private void ShowCatMenu(int ci, Point at)
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.ShowImageMargin = false;
            menu.Font = Font;

            ToolStripMenuItem up = new ToolStripMenuItem("上移这一类");
            up.Enabled = ci > 0;
            up.Click += delegate
            {
                if (ci > 0) { CatPrefs.MoveCatTo(model.Cats[ci].Title, model.Cats[ci - 1].Title, false); Rebuild(); }
            };
            ToolStripMenuItem down = new ToolStripMenuItem("下移这一类");
            down.Enabled = ci < model.Cats.Count - 1;
            down.Click += delegate
            {
                if (ci < model.Cats.Count - 1) { CatPrefs.MoveCatTo(model.Cats[ci].Title, model.Cats[ci + 1].Title, true); Rebuild(); }
            };

            menu.Items.Add(up);
            menu.Items.Add(down);
            DisposeLater(menu);
            menu.Show(this, at);
        }

        /// <summary>
        /// 菜单关掉之后再回收。直接在 Closed 里 Dispose 会踩到 ToolStripManager：
        /// 它还要拿这个下拉去收尾，控制已经释放就抛 ObjectDisposedException（2026-11-09 实际崩过一次）。
        /// </summary>
        private void DisposeLater(ContextMenuStrip menu)
        {
            menu.Closed += delegate
            {
                try { BeginInvoke((MethodInvoker)delegate { menu.Dispose(); }); }
                catch { }
            };
        }

        /// <summary>点的是不是行尾那个开关（整块 46×行高都算）。库里没候选的位置没有开关。</summary>
        private bool OnSwitch(OvSlot s, Point p)
        {
            if (s.Empty) return false;
            return p.X >= layout.DetailX + layout.DetailW - 46f
                && p.Y >= s.Y && p.Y <= s.Y + s.H;
        }

        /// <summary>
        /// 开关：开着就关掉（这套里不装）；关着时直接装回上一次那个。
        /// 只有「这个位置从来没装过、又有好几个候选」才弹菜单 —— 那时候确实得挑一个。
        /// </summary>
        private void Toggle(OvSlot s, Point at)
        {
            // 展开后的 Pile 行：开关只翻这一项，别把整堆都关掉
            if (s.IsPileItem && s.Item != null)
            {
                mf.ApplyGroupPick(s.Item, mf.CountChecked(s.Item) == 0);
                return;
            }
            if (!s.HasMod)
            {
                ModGroup back;
                if (lastPick.TryGetValue(s.Slot.Key, out back) && s.Slot.Items.Contains(back)) { Pick(s, back); return; }
                if (s.Slot.Items.Count == 1) { Pick(s, s.Slot.Items[0]); return; }
                ShowPicker(s, at);
                return;
            }

            if (s.On.Count > 0) lastPick[s.Slot.Key] = s.On[0];
            foreach (ModGroup g in s.On) mf.ApplyGroupPick(g, false);
            foreach (ModGroup g in s.Extra) mf.ApplyGroupPick(g, false);
            mf.SyncPicks();
        }

        /// <summary>就地换 MOD：在那一行下面弹候选，选完直接生效，不换界面。</summary>
        private void ShowPicker(OvSlot s, Point at)
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.ShowImageMargin = false;
            menu.Font = Font;

            if (s.Slot.Items.Count == 0)
            {
                ToolStripMenuItem none = new ToolStripMenuItem("库里还没有这个位置的 MOD");
                none.Enabled = false;
                menu.Items.Add(none);
            }
            else
            {
                foreach (ModGroup g in s.Slot.Items)
                {
                    bool on = mf.CountChecked(g) > 0;
                    ModGroup pick = g;
                    ToolStripMenuItem mi = new ToolStripMenuItem((on ? "● " : "　 ") + g.Name);
                    mi.Click += delegate { Pick(s, pick); };
                    menu.Items.Add(mi);
                }
                menu.Items.Add(new ToolStripSeparator());
                ToolStripMenuItem raw = new ToolStripMenuItem("留原版（这个位置不装）");
                raw.Click += delegate { Pick(s, null); };
                menu.Items.Add(raw);
            }

            menu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem jump = new ToolStripMenuItem("在方案树里打开这个位置");
            jump.Click += delegate { mf.ShowSlotInTree(s.Slot); };
            menu.Items.Add(jump);

            int y = (int)(s.Y + s.H);
            if (y > ClientSize.Height - 40) y = (int)Math.Max(0, s.Y - 8);
            DisposeLater(menu);
            menu.Show(this, new Point((int)layout.DetailX + 24, y));
        }

        /// <summary>选一个候选（null = 留原版）。成堆的位置（地图 / 分支）是开一个不关别的。</summary>
        private void Pick(OvSlot s, ModGroup g)
        {
            if (g != null) lastPick[s.Slot.Key] = g;
            if (s.Slot.Pile)
            {
                if (g == null) { foreach (ModGroup o in s.Slot.Items) mf.ApplyGroupPick(o, false); }
                else mf.ApplyGroupPick(g, mf.CountChecked(g) == 0);
            }
            else if (mf.Tree != null) mf.Tree.ChooseInSlot(s.Slot, g);
            mf.SyncPicks();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover != null || hoverCat >= 0)
            {
                hover = null;
                hoverCat = -1;
                tip.SetToolTip(this, "");
                Invalidate();
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int delta = e.Delta;
            if (e.X < layout.ListX + layout.ListW + 10f)
            {
                scrollList -= delta;
                float mx = layout.MaxScrollList;
                if (scrollList < 0f) scrollList = 0f;
                if (scrollList > mx) scrollList = mx;
            }
            else
            {
                scrollDetail -= delta;
                float mx = layout.MaxScrollDetail;
                if (scrollDetail < 0f) scrollDetail = 0f;
                if (scrollDetail > mx) scrollDetail = mx;
            }
            Relayout();
        }

        protected override bool IsInputKey(Keys key)
        {
            if (key == Keys.Up || key == Keys.Down || key == Keys.PageUp || key == Keys.PageDown
                || key == Keys.Home || key == Keys.End || key == Keys.Enter) return true;
            return base.IsInputKey(key);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (model == null || model.Cats.Count == 0) return;
            OvCat cat = layout.CatAt(model, selCat);
            int rows = cat == null ? 0 : cat.Slots.Count;

            // 第二层：已经在右栏的行里走
            if (rowFocus >= 0)
            {
                if (e.KeyCode == Keys.Up) { rowFocus = Math.Max(0, rowFocus - 1); RevealRow(); }
                else if (e.KeyCode == Keys.Down) { rowFocus = Math.Min(rows - 1, rowFocus + 1); RevealRow(); }
                else if (e.KeyCode == Keys.Space)
                {
                    if (rowFocus < rows) Toggle(cat.Slots[rowFocus], RowPoint(rowFocus));
                }
                else if (e.KeyCode == Keys.Enter)
                {
                    if (rowFocus < rows) ShowPicker(cat.Slots[rowFocus], RowPoint(rowFocus));
                }
                else if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Escape) { rowFocus = -1; Invalidate(); }
                return;
            }

            // 第一层：左栏大类
            bool moved = false;
            if (e.KeyCode == Keys.Up) { selCat = Math.Max(0, selCat - 1); scrollDetail = 0f; moved = true; }
            else if (e.KeyCode == Keys.Down) { selCat = Math.Min(model.Cats.Count - 1, selCat + 1); scrollDetail = 0f; moved = true; }
            else if (e.KeyCode == Keys.Right) { if (rows > 0) { rowFocus = 0; RevealRow(); } }
            else if (e.KeyCode == Keys.Escape) { mf.HideOverview(); return; }   // Esc 回方案树
            else if (e.KeyCode == Keys.PageUp || e.KeyCode == Keys.PageDown)
            {
                scrollDetail += (e.KeyCode == Keys.PageUp ? -1 : 1) * layout.DetailViewH * 0.8f;
                float mx = layout.MaxScrollDetail;
                if (scrollDetail < 0f) scrollDetail = 0f;
                if (scrollDetail > mx) scrollDetail = mx;
                moved = true;
            }
            else if (e.KeyCode == Keys.Home) { scrollDetail = 0f; moved = true; }
            else if (e.KeyCode == Keys.End) { scrollDetail = layout.MaxScrollDetail; moved = true; }
            else if (e.KeyCode == Keys.Enter) { if (rows > 0) { rowFocus = 0; RevealRow(); } return; }
            if (moved) Relayout();
        }

        /// <summary>键盘走到某一行时，把它滚进视野。</summary>
        private void RevealRow()
        {
            OvCat c = layout.CatAt(model, selCat);
            if (c == null || rowFocus < 0 || rowFocus >= c.Slots.Count) { Invalidate(); return; }
            OvSlot s = c.Slots[rowFocus];
            float top = layout.DetailY + layout.CapH;
            if (s.Y < top) scrollDetail -= (top - s.Y);
            else if (s.Y + s.H > layout.DetailBottom) scrollDetail += (s.Y + s.H - layout.DetailBottom);
            if (scrollDetail < 0f) scrollDetail = 0f;
            float mx = layout.MaxScrollDetail;
            if (scrollDetail > mx) scrollDetail = mx;
            Relayout();
        }

        /// <summary>菜单弹在那一行下面用。</summary>
        private Point RowPoint(int n)
        {
            OvCat c = layout.CatAt(model, selCat);
            if (c == null || n < 0 || n >= c.Slots.Count) return new Point((int)layout.DetailX + 24, 60);
            OvSlot s = c.Slots[n];
            int y = (int)(s.Y + s.H);
            if (y > ClientSize.Height - 40) y = (int)Math.Max(0, s.Y - 8);
            return new Point((int)layout.DetailX + 24, y);
        }

        private string TipFor(OvSlot s)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.Append(s.Cat).Append(" · ").Append(s.Sub).Append(" · ").Append(s.Name).Append("\r\n");

            if (s.IsPileItem)
            {
                if (s.Item != null)
                {
                    sb.Append(s.Item.Name).Append("（").Append(s.Item.Parts.Count).Append(" 个 vpk）\r\n");
                    foreach (ModItem p in s.Item.Parts) sb.Append("　· [").Append(p.Role).Append("] ").Append(p.Name).Append("\r\n");
                }
                sb.Append(s.HasMod ? "已装，点开关关掉这一项" : "未装，点开关装上这一项");
                sb.Append("\r\n点名字：换一个同类项");
                return sb.ToString();
            }

            if (!s.HasMod)
            {
                sb.Append(s.Empty ? "库里还没有这个位置的 MOD。" : "这个位置用的是原版（没装 MOD）。");
                sb.Append("\r\n点名字：就地挑一个（不用换界面）");
                return sb.ToString();
            }

            foreach (ModGroup g in s.On)
            {
                sb.Append(g.Name).Append("（").Append(g.Parts.Count).Append(" 个 vpk）\r\n");
                foreach (ModItem p in g.Parts) sb.Append("　· [").Append(p.Role).Append("] ").Append(p.Name).Append("\r\n");
            }
            foreach (ModGroup g in s.Extra)
                sb.Append("叠加扩展：").Append(g.Name).Append("（").Append(g.Parts.Count).Append(" 个 vpk）\r\n");

            Color ink, bg;
            sb.Append("游戏里：").Append(MainForm.StatusOf(s.On.Count > 0 ? s.On[0] : s.Extra[0], out ink, out bg));
            sb.Append("　合计 ").Append(Core.Human(s.Size));
            sb.Append("\r\n点开关：这套装不装　点名字：就地换一个");
            return sb.ToString();
        }

        // ================= 自检 =================

        internal int CatCount { get { return model == null ? 0 : model.Cats.Count; } }

        internal int SlotCount
        {
            // 总览里的 Pile 会展开成多行候选；这里返回的是「位置数」，
            // 要和方案树的 SlotCount 对得上，不能数展开后的行。
            get { return model == null ? 0 : model.SlotsTotal; }
        }

        internal int SlotsOn { get { return model == null ? 0 : model.SlotsOn; } }

        internal string[] CatTitles
        {
            get
            {
                if (model == null) return new string[0];
                string[] a = new string[model.Cats.Count];
                for (int i = 0; i < a.Length; i++) a[i] = model.Cats[i].Title;
                return a;
            }
        }

        /// <summary>自检：这个大类排得对不对。没问题返回 null。</summary>
        internal string LayoutProblem(string catTitle)
        {
            SelectCatForShot(catTitle);
            OvCat c = layout.CatAt(model, selCat);
            if (c == null) return "找不到大类「" + catTitle + "」";

            float viewH = layout.DetailViewH;
            float maxScroll = layout.MaxScrollDetail;

            // 内容高度必须等于最后一行的底边（都相对内容起点算）。
            // 算小了就意味着「其实还有内容、但滚动量已经到底了」，最后一行永远滚不出来 ——
            // 之前就是内容比 (可视高 - 小标题) 高一点时，滚动量算成 0，最后一行被切掉。
            float lastBottom = 0f;
            foreach (OvSlot s0 in c.Slots)
                if (s0.Y + s0.H > lastBottom) lastBottom = s0.Y + s0.H;
            float contentBottom = layout.DetailY + layout.CapH + layout.DetailContentH;
            if (c.Slots.Count > 0 && Math.Abs(lastBottom - contentBottom) > 1.5f)
                return catTitle + " 内容高度算错（最后一行底 " + lastBottom.ToString("0")
                     + " / 记录的内容底 " + contentBottom.ToString("0") + "），会滚不到底";

            // 滚到底：最后一行必须完整露出来。这条就是拦「滚动量算成 0、最后一行永远切着」的
            // —— 2026-11-12 CI 在 1180×780 上就是 人物/幸存者 被切掉，肉眼极难发现。
            if (c.Slots.Count > 0)
            {
                OvSlot tail = c.Slots[c.Slots.Count - 1];
                layout.Arrange(model, selCat, ClientSize, scrollList, maxScroll);
                bool shown = tail.Y + tail.H <= layout.DetailBottom + 1f;
                layout.Arrange(model, selCat, ClientSize, scrollList, scrollDetail);   // 还原现场
                if (!shown)
                    return catTitle + " / " + tail.Name + " 滚到底还有 " + ((tail.Y + tail.H) - layout.DetailBottom).ToString("0")
                         + "px 露不出来（滚动量算成 " + maxScroll.ToString("0") + "）";
            }

            foreach (OvHead hd in model.Heads)
                if (hd.Y < layout.DetailY + layout.CapH - 1f) return catTitle + " 小分类标题压住明细标题";
            foreach (OvSlot s in c.Slots)
            {
                if (s.Y < layout.DetailY + layout.CapH - 1f) return catTitle + " / " + s.Name + " 压住明细标题";
                if (s.H < 20f) return catTitle + " / " + s.Name + " 行高压到 " + s.H.ToString("0.0") + "，字放不下";
                if (layout.DetailX + layout.DetailW > ClientSize.Width + 1f)
                    return catTitle + " / 明细列横向出界";
                // 放得下却还滚（或者内容比视口矮却算出了滚动量）说明算错了
                if (maxScroll <= 0.5f && s.Y + s.H > layout.DetailBottom + 1f)
                    return catTitle + " / " + s.Name + " 被底边切掉（内容 "
                         + layout.DetailContentH.ToString("0") + " / 视口 " + viewH.ToString("0") + "）";
            }
            return null;
        }

        internal string CaptionHitProblem()
        {
            if (model == null) return null;
            float savedList = scrollList, savedDetail = scrollDetail;
            try
            {
                scrollList = layout.MaxScrollList;
                scrollDetail = layout.MaxScrollDetail;
                Relayout();
                int listY = (int)(layout.ListY + layout.CapH * 0.5f);
                int detailY = (int)(layout.DetailY + layout.CapH * 0.5f);
                bool listHit = HitCat(new Point((int)(layout.ListX + layout.ListW * 0.5f), listY)) >= 0;
                bool detailHit = HitSlot(new Point((int)(layout.DetailX + layout.DetailW * 0.5f), detailY)) != null;
                return listHit || detailHit ? "滚动后标题区仍命中内容" : null;
            }
            finally
            {
                scrollList = savedList;
                scrollDetail = savedDetail;
                Relayout();
            }
        }

        /// <summary>自检：按坐标点一行，返回它会跳到哪个位置（不真的切界面）。</summary>
        internal Slot SlotAtPoint(float x, float y)
        {
            OvSlot s = HitSlot(new Point((int)x, (int)y));
            return s == null ? null : s.Slot;
        }

        /// <summary>自检用：把当前大类的第 n 行拿出来的坐标。</summary>
        internal RectangleF RowRect(int n)
        {
            OvCat c = layout.CatAt(model, selCat);
            if (c == null || n < 0 || n >= c.Slots.Count) return RectangleF.Empty;
            OvSlot s = c.Slots[n];
            return new RectangleF(layout.DetailX, s.Y, layout.DetailW, s.H);
        }

        /// <summary>自检用：当前大类第 n 行是哪个位置。</summary>
        internal Slot RowSlot(int n)
        {
            OvCat c = layout.CatAt(model, selCat);
            if (c == null || n < 0 || n >= c.Slots.Count) return null;
            return c.Slots[n].Slot;
        }

        /// <summary>自检用：整套摊成文本。</summary>
        internal string Dump()
        {
            return model == null ? "" : model.Dump();
        }

        /// <summary>自检用：键盘走到哪一层（-1 = 大类，>=0 = 明细第几行）。</summary>
        internal int RowFocus { get { return rowFocus; } }

        /// <summary>自检用：喂一个按键，走和真键盘同一条路。</summary>
        internal void TestKey(Keys k)
        {
            OnKeyDown(new KeyEventArgs(k));
        }

        /// <summary>
        /// 自检用：关掉再打开同一个 MOD，勾选数要能回到原样（只挑单 vpk 的，恢复才精确）。
        /// 返回 "关掉后 X，再打开后 Y"；没有可测的位置返回 null。
        /// </summary>
        internal string TestToggleRoundTrip()
        {
            OvCat c = layout.CatAt(model, selCat);
            if (c == null) return null;
            foreach (OvSlot s in c.Slots)
            {
                if (!s.HasMod || s.Slot.Pile || s.On.Count == 0) continue;
                ModGroup g = s.On[0];
                if (g.Parts.Count != 1) continue;
                string key = s.Slot.Key;

                Toggle(s, Point.Empty);                       // 关掉
                int off = mf.CountChecked(g);

                OvSlot again = null;                          // 重建后按位置键找回同一行
                OvCat c2 = layout.CatAt(model, selCat);
                if (c2 != null) foreach (OvSlot x in c2.Slots) if (x.Slot.Key == key) { again = x; break; }
                if (again != null) Toggle(again, Point.Empty);  // 再打开（走"装回上一次那个"这条路）

                int on = mf.CountChecked(g);
                return "关掉后 " + off + "，再打开后 " + on;
            }
            return null;
        }
    }
}
