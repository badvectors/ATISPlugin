using System;
using System.Drawing;
using System.Windows.Forms;
using vatsys;

namespace ATISPlugin
{
    // A button drawn like the VSCS's own: the profile's VSCS colours, a 2 px bevel (sunk while depressed), bold text
    // with smaller subtext under it, shrunk to fit. Left click raises Pressed.
    internal sealed class VSCSButton : Control
    {
        private readonly Font MainFont = new Font(MMI.eurofont_winsml, FontStyle.Bold);
        private readonly Font SubFont = new Font(MMI.eurofont_winverysml, FontStyle.Bold);
        private string _SubText = string.Empty;
        private bool _Depressed;
        private bool _Disabled;
        private bool MouseIsDown;

        public VSCSButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                     | ControlStyles.ResizeRedraw, true);
        }

        public event EventHandler Pressed;

        // Sets everything at once, repainting only if something changed.
        public void Set(string text, string subText, bool depressed, bool disabled)
        {
            subText = subText ?? string.Empty;

            if (Text == text && _SubText == subText && _Depressed == depressed && _Disabled == disabled) return;

            base.Text = text;
            _SubText = subText;
            _Depressed = depressed;
            _Disabled = disabled;

            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var r = ClientRectangle;
            bool down = _Depressed || MouseIsDown;

            var fill = Colours.GetColour(down ? Colours.Identities.VSCSButtonDepressed : Colours.Identities.VSCSBackground);
            using (var brush = new SolidBrush(fill)) g.FillRectangle(brush, r);

            var colour = Colours.GetColour(_Disabled ? Colours.Identities.NonInteractiveText : Colours.Identities.InteractiveText);
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

            if (string.IsNullOrEmpty(_SubText))
            {
                TextRenderer.DrawText(g, Text, Fit(g, Text, MainFont, r.Width - 4), r, colour, flags | TextFormatFlags.VerticalCenter);
            }
            else
            {
                // As the VSCS does: the text in the top 55%, the subtext under it.
                var top = new Rectangle(r.X, r.Y, r.Width, (int)(r.Height * 0.55));
                var bottom = new Rectangle(r.X, top.Bottom, r.Width, r.Height - top.Height);
                TextRenderer.DrawText(g, Text, Fit(g, Text, MainFont, r.Width - 4), top, colour, flags | TextFormatFlags.Bottom);
                TextRenderer.DrawText(g, _SubText, Fit(g, _SubText, SubFont, r.Width - 4), bottom, colour, flags | TextFormatFlags.Top);
            }

            var bevel = Colours.GetColour(Colours.Identities.VSCSBackground);
            using (var light = new Pen(down ? ControlPaint.DarkDark(bevel) : ControlPaint.LightLight(bevel), 2f))
            using (var dark = new Pen(down ? ControlPaint.LightLight(bevel) : ControlPaint.DarkDark(bevel), 2f))
            {
                float x0 = r.Left + 1, y0 = r.Top + 1, x1 = r.Right - 1, y1 = r.Bottom - 1;
                g.DrawLine(light, x1, y0, x0, y0);
                g.DrawLine(light, x0, y0, x0, y1);
                g.DrawLine(dark, x0, y1, x1, y1);
                g.DrawLine(dark, x1, y1, x1, y0);
            }
        }

        private Font Fitted;
        private string FittedKey;

        // Text too wide for the button is shrunk rather than cut off.
        private Font Fit(Graphics g, string text, Font font, int width)
        {
            if (string.IsNullOrEmpty(text)) return font;

            if (TextRenderer.MeasureText(g, text, font, Size.Empty, TextFormatFlags.NoPadding).Width <= width) return font;

            string key = text + "|" + width + "|" + font.Size;

            if (FittedKey == key && Fitted != null) return Fitted;

            Fitted?.Dispose();
            Fitted = null;

            for (float size = font.Size - 0.5f; size >= 5f; size -= 0.5f)
            {
                var candidate = new Font(font.FontFamily, size, font.Style, font.Unit);

                if (TextRenderer.MeasureText(g, text, candidate, Size.Empty, TextFormatFlags.NoPadding).Width <= width || size - 0.5f < 5f)
                {
                    Fitted = candidate;
                    break;
                }

                candidate.Dispose();
            }

            FittedKey = key;

            return Fitted ?? font;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);

            if (e.Button != MouseButtons.Left || _Disabled) return;

            MouseIsDown = true;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);

            if (e.Button != MouseButtons.Left) return;

            bool was = MouseIsDown;
            MouseIsDown = false;
            Invalidate();

            if (was && ClientRectangle.Contains(e.Location) && !_Disabled) Pressed?.Invoke(this, EventArgs.Empty);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                MainFont.Dispose();
                SubFont.Dispose();
                Fitted?.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
