using System;
using System.Collections.Generic;
using System.Drawing;

namespace Installer
{
    /// <summary>总览排版：每个窗口独立保存布局结果，避免绘制和命中读取到另一份坐标。</summary>
    internal sealed class OvLayout
    {
        public float SidePad { get { return Dpi.S(34); } }
        public float HeadH { get { return Dpi.S(112); } }
        public float FootH { get { return Dpi.S(38); } }
        public float CapH { get { return Dpi.S(26); } }
        public float LeftW { get { return Dpi.S(250); } }
        public float ColGap { get { return Dpi.S(28); } }

        public float CatH { get { return Dpi.S(42); } }
        public float CatGap { get { return Dpi.S(7); } }
        public float RowH { get { return Dpi.S(37); } }
        public float RowGap { get { return Dpi.S(3); } }
        public float SubH { get { return Dpi.S(25); } }

        public float ListX, ListY, ListW, ListBottom;
        public float DetailX, DetailY, DetailW, DetailBottom;
        public float ListContentH, DetailContentH;

        public void Arrange(OvModel m, int sel, Size view, float scrollList, float scrollDetail)
        {
            float w = Math.Max(Dpi.S(560), view.Width);
            float h = Math.Max(Dpi.S(200), view.Height);

            ListX = SidePad;
            ListW = Math.Min(LeftW, Math.Max(Dpi.S(180), w * 0.3f));
            ListY = HeadH;
            ListBottom = Math.Max(ListY + Dpi.S(80), h - FootH);

            DetailX = ListX + ListW + ColGap;
            DetailW = Math.Max(Dpi.S(240), w - DetailX - SidePad);
            DetailY = ListY;
            DetailBottom = ListBottom;

            float y = ListY + CapH - scrollList;
            foreach (OvCat c in m.Cats)
            {
                c.Y = y;
                c.H = CatH;
                y += CatH + CatGap;
            }
            ListContentH = m.Cats.Count == 0 ? 0f : (y + scrollList) - ListY - CatGap - CapH;

            m.Heads.Clear();
            OvCat cat = CatAt(m, sel);
            float yy = DetailY + CapH - scrollDetail;
            if (cat != null)
            {
                bool multiSub = HasMultipleSubs(cat);
                string prev = null;
                foreach (OvSlot s in cat.Slots)
                {
                    if (multiSub && s.Sub != prev)
                    {
                        OvHead hd = new OvHead();
                        hd.Text = s.Sub;
                        hd.Y = yy;
                        m.Heads.Add(hd);
                        yy += SubH;
                        prev = s.Sub;
                    }
                    s.Y = yy;
                    s.H = RowH;
                    yy += RowH + RowGap;
                }
            }
            DetailContentH = cat == null ? 0f : Math.Max(0f, (yy + scrollDetail) - DetailY - RowGap - CapH);
        }

        public OvCat CatAt(OvModel m, int sel)
        {
            if (m == null || m.Cats.Count == 0) return null;
            if (sel < 0) sel = 0;
            if (sel >= m.Cats.Count) sel = m.Cats.Count - 1;
            return m.Cats[sel];
        }

        private bool HasMultipleSubs(OvCat c)
        {
            string first = null;
            foreach (OvSlot s in c.Slots)
            {
                if (first == null) { first = s.Sub; continue; }
                if (s.Sub != first) return true;
            }
            return false;
        }

        public float DetailViewH
        {
            get { return Math.Max(Dpi.S(60), DetailBottom - DetailY - CapH); }
        }

        public float ListViewH
        {
            get { return Math.Max(Dpi.S(60), ListBottom - ListY - CapH); }
        }

        public float MaxScrollDetail
        {
            get { return Math.Max(0f, DetailContentH - DetailViewH); }
        }

        public float MaxScrollList
        {
            get { return Math.Max(0f, ListContentH - ListViewH); }
        }
    }
}
