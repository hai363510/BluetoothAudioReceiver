using System;
using System.Drawing;
using System.Windows.Forms;

namespace BluetoothAudioReceiver
{
    internal static class CompactView
    {
        internal static readonly Color TileColor = Color.FromArgb(158, 203, 235);
        internal static TableLayoutPanel Layout()
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, BackColor = Color.White, Padding = new Padding(16, 16, 16, 8) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return layout;
        }
        internal static void Row(TableLayoutPanel layout, Control control, int height)
        {
            int row = layout.RowCount++;
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            if (control == null) return;
            control.Anchor = AnchorStyles.None;
            control.Margin = Padding.Empty;
            layout.Controls.Add(control, 0, row);
        }
        internal static Label Status(string text)
        {
            return new Label { Text = text, TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Fill,
                AutoEllipsis = true, BackColor = Color.White, ForeColor = Color.FromArgb(30, 30, 30) };
        }
        internal static Button Button(string text, Action action)
        {
            var button = new Button { Text = text, Size = new Size(170, 40), FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(211, 211, 211), ForeColor = Color.Black, UseVisualStyleBackColor = false };
            button.FlatAppearance.BorderSize = 0;
            button.Click += delegate { action(); };
            return button;
        }
        internal static FlowLayoutPanel Links()
        {
            return new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Color.White };
        }
        internal static LinkLabel Link(string text, Action action)
        {
            var link = new LinkLabel { Text = text, AutoSize = true, Margin = new Padding(6, 4, 6, 0),
                LinkColor = Color.DimGray, ActiveLinkColor = Color.Black, LinkBehavior = LinkBehavior.HoverUnderline };
            link.LinkClicked += delegate { action(); };
            return link;
        }
    }
}
