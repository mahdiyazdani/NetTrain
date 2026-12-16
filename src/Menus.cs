// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace NetTrain
{
    // Menus drawn to match the flyout: flat surface, grotesk text, red dot for checked items,
    // dotted separators.
    static class Menus
    {
        static Theme theme;
        static Renderer renderer;

        public static void Init(Theme t)
        {
            theme = t;
            renderer = new Renderer(t);
            ToolStripManager.Renderer = renderer;
        }

        public static ContextMenuStrip New()
        {
            if (theme == null) Init(Theme.Detect());
            var m = new ContextMenuStrip { Renderer = renderer, Font = Fonts.Make(Fonts.Grotesk, 9.5f), Padding = new Padding(2, 4, 2, 4) };
            return m;
        }

        public static void Style(ToolStripDropDown d)
        {
            if (theme == null) Init(Theme.Detect());
            d.Renderer = renderer;
            d.Font = Fonts.Make(Fonts.Grotesk, 9.5f);
        }

        class Colors : ProfessionalColorTable
        {
            readonly Theme t;
            readonly Color selected;
            public Colors(Theme t)
            {
                this.t = t;
                selected = t.Dark ? Color.FromArgb(38, 38, 38) : Color.FromArgb(234, 234, 234);
                UseSystemColors = false;
            }
            public override Color MenuBorder { get { return t.Border; } }
            public override Color ToolStripDropDownBackground { get { return t.Surface; } }
            public override Color ImageMarginGradientBegin { get { return t.Surface; } }
            public override Color ImageMarginGradientMiddle { get { return t.Surface; } }
            public override Color ImageMarginGradientEnd { get { return t.Surface; } }
            public override Color MenuItemSelected { get { return selected; } }
            public override Color MenuItemBorder { get { return selected; } }
            public override Color MenuItemSelectedGradientBegin { get { return selected; } }
            public override Color MenuItemSelectedGradientEnd { get { return selected; } }
            public override Color CheckBackground { get { return t.Surface; } }
            public override Color CheckSelectedBackground { get { return selected; } }
            public override Color CheckPressedBackground { get { return selected; } }
            public override Color SeparatorDark { get { return t.Border; } }
            public override Color SeparatorLight { get { return t.Border; } }
        }

        class Renderer : ToolStripProfessionalRenderer
        {
            readonly Theme t;

            public Renderer(Theme t) : base(new Colors(t))
            {
                this.t = t;
                RoundedEdges = false;
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                var r = e.TextRectangle;
                r.Width += 20; // GDI+ measures a little wider than the menu's own GDI measurement
                Txt.DrawText(e.Graphics, e.Text, e.TextFont, r, e.Item.Enabled ? t.Text : t.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                e.ArrowColor = t.Muted;
                base.OnRenderArrow(e);
            }

            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                var r = e.ImageRectangle;
                float d = r.Height * 0.38f;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(t.Accent))
                    e.Graphics.FillEllipse(b, r.X + (r.Width - d) / 2f, r.Y + (r.Height - d) / 2f, d, d);
            }

            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int y = e.Item.Height / 2;
                using (var b = new SolidBrush(t.Faint))
                    for (int x = 10; x < e.Item.Width - 10; x += 5) g.FillEllipse(b, x, y - 1, 2, 2);
            }
        }
    }
}
