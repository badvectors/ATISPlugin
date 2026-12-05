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

        // Laid out over the VSCS cell grown by 1 px all round, as vatSys draws its 2 px bevel centred on the cell's
        // edge: 1 px inside the cell, 1 px outside it.
        public const int Overhang = 1;

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            bool down = _Depressed || MouseIsDown;
            var background = Colours.GetColour(Colours.Identities.VSCSBackground);
            var cell = new Rectangle(Overhang, Overhang, Width - 2 * Overhang, Height - 2 * Overhang);

            // The panel's own background shows at the outer corners, which vatSys's bevel lines don't reach.
            using (var brush = new SolidBrush(background)) g.FillRectangle(brush, ClientRectangle);

            var fill = down ? Colours.GetColour(Colours.Identities.VSCSButtonDepressed) : background;
            using (var brush = new SolidBrush(fill)) g.FillRectangle(brush, cell);

            var colour = Colours.GetColour(_Disabled ? Colours.Identities.NonInteractiveText : Colours.Identities.InteractiveText);
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

            // As vatSys lays it out: 1 px in from each side; with subtext, the text at the foot of the top 55% and the
            // subtext at the head of the rest.
            var text = new Rectangle(cell.X + 1, cell.Y, cell.Width - 2, cell.Height);

            if (string.IsNullOrEmpty(_SubText))
            {
                TextRenderer.DrawText(g, Text, MainFont, text, colour, flags | TextFormatFlags.VerticalCenter);
            }
            else
            {
                var top = new Rectangle(text.X, text.Y, text.Width, (int)(0.55f * cell.Height));
                var bottom = new Rectangle(text.X, top.Bottom, text.Width, cell.Bottom - top.Bottom);
                TextRenderer.DrawText(g, Text, MainFont, top, colour, flags | TextFormatFlags.Bottom);
                TextRenderer.DrawText(g, _SubText, SubFont, bottom, colour, flags | TextFormatFlags.Top);
            }

            // vatSys's bevel colours (Colours.GetLightColourDX and GetDarkColourDX), drawn in its order: top and left,
            // then bottom and right over the corners.
            var light = ControlPaint.LightLight(background);
            var dark = ControlPaint.DarkDark(background);
            using (var first = new SolidBrush(down ? dark : light))
            using (var second = new SolidBrush(down ? light : dark))
            {
                int l = cell.Left, t = cell.Top, r = cell.Right, b = cell.Bottom;
                g.FillRectangle(first, l, t - 1, r - l, 2);
                g.FillRectangle(first, l - 1, t, 2, b - t);
                g.FillRectangle(second, l, b - 1, r - l, 2);
                g.FillRectangle(second, r - 1, t, 2, b - t);
            }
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
            }

            base.Dispose(disposing);
        }
    }
}
