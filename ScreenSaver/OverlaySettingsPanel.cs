using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace Aerial
{
    /// <summary>
    /// The Overlays tab of the settings dialog. Built in code rather than with the designer, like
    /// the WPF side: it is a grid of rows driven by one model, which the designer handles badly.
    ///
    /// Edits a private copy of <see cref="OverlaySettings"/>; the dialog reads it back through
    /// <see cref="Settings"/> when the user presses OK.
    /// </summary>
    internal sealed class OverlaySettingsPanel : UserControl
    {
        private static readonly string[] TypeNames =
        {
            "(nothing)", "Text", "Clock", "Video name", "Location captions", "Image",
        };

        private static readonly string[] PositionGlyphs =
        {
            "↖", "↑", "↗", "←", "●", "→", "↙", "↓", "↘",
        };

        private static readonly string[] PositionNames =
        {
            "top left", "top centre", "top right", "middle left", "centre", "middle right",
            "bottom left", "bottom centre", "bottom right", "the random position",
        };

        private readonly OverlaySettings settings;
        private readonly List<ScreenChoice> screens = new List<ScreenChoice>();
        private readonly RadioButton[] positionButtons = new RadioButton[10];
        private readonly Row[] rows = new Row[OverlaySettings.LinesPerPosition];
        private readonly ToolTip tips = new ToolTip();

        private CheckBox chkEnabled;
        private Label lblDefaultFont;
        private NumericUpDown numRandomInterval;
        private GroupBox grpLines;
        private Label lblHelp;
        private OverlayPosition selected = OverlayPosition.BottomLeft;
        private bool loading;
        // Derived from the inherited font and rebuilt when it changes (see OnFontChanged).
        // A Font set outright is left alone by WinForms' DPI scaling; anything that should
        // simply match the dialog uses Font = null, i.e. inherits.
        private Font boldFont;
        private Font glyphFont;
        private Font glyphBoldFont;

        internal OverlaySettingsPanel(OverlaySettings current)
        {
            settings = (current ?? OverlaySettings.Defaults()).Clone();

            // Coordinates below are at 96 DPI with the dialog's 8.25pt font, like the designer
            // file's. The dialog scales this panel itself once it is added (see SettingsForm).
            AutoScaleMode = AutoScaleMode.Inherit;

            RebuildFonts();
            BuildScreenChoices();
            BuildLayout();

            chkEnabled.Checked = settings.Enabled;
            numRandomInterval.Value = Math.Min(numRandomInterval.Maximum, settings.RandomIntervalSeconds);
            ShowDefaultFont();
            positionButtons[(int)selected].Checked = true;
            ShowPosition(selected);
            UpdateEnabled();
        }

        internal OverlaySettings Settings
        {
            get
            {
                settings.Enabled = chkEnabled.Checked;
                settings.RandomIntervalSeconds = (int)numRandomInterval.Value;
                settings.Normalize();
                return settings;
            }
        }

        // --- layout --------------------------------------------------------------------------

        private sealed class Row
        {
            public int Index;
            public ComboBox Type;
            public TextBox Value;
            public Button Browse;
            public Button Font;
            public ContextMenuStrip FontMenu;
            public ToolStripItem ResetFont;
            public NumericUpDown ImageHeight;
            public ComboBox Screen;
        }

        private sealed class ScreenChoice
        {
            public int Number;
            public string Label;
            public override string ToString() { return Label; }
        }

        private void BuildScreenChoices()
        {
            screens.Add(new ScreenChoice { Number = 0, Label = "All screens" });
            var all = Screen.AllScreens;
            for (var i = 0; i < all.Length; i++)
            {
                screens.Add(new ScreenChoice
                {
                    Number = i + 1,
                    Label = "Screen " + (i + 1) + (all[i].Primary ? " (main)" : ""),
                });
            }
        }

        private void BuildLayout()
        {
            chkEnabled = new CheckBox
            {
                Text = "Show text and clock over the video",
                Location = new Point(10, 8),
                AutoSize = true,
            };
            chkEnabled.CheckedChanged += (s, e) => UpdateEnabled();
            Controls.Add(chkEnabled);

            // Default font
            var grpStyle = new GroupBox { Text = "Default font", Location = new Point(8, 32), Size = new Size(546, 56) };
            lblDefaultFont = new Label { Location = new Point(10, 24), Size = new Size(420, 18), AutoEllipsis = true };
            var btnDefaultFont = new Button { Text = "Change...", Location = new Point(446, 19), Size = new Size(90, 24) };
            btnDefaultFont.Click += (s, e) => ChooseDefaultFont();
            grpStyle.Controls.Add(lblDefaultFont);
            grpStyle.Controls.Add(btnDefaultFont);
            Controls.Add(grpStyle);

            // Position picker: radio buttons drawn as push buttons, so exactly one is selected.
            var grpPosition = new GroupBox { Text = "Position", Location = new Point(8, 96), Size = new Size(160, 162) };
            for (var i = 0; i < 9; i++)
            {
                var button = new RadioButton
                {
                    Appearance = Appearance.Button,
                    Text = PositionGlyphs[i],
                    TextAlign = ContentAlignment.MiddleCenter,
                    Location = new Point(10 + (i % 3) * 48, 20 + (i / 3) * 34),
                    Size = new Size(44, 30),
                    Tag = (OverlayPosition)i,
                };
                tips.SetToolTip(button, Capitalise(PositionNames[i]));
                grpPosition.Controls.Add(button);
                positionButtons[i] = button;
            }
            var random = new RadioButton
            {
                Appearance = Appearance.Button,
                Text = "Random",
                TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(10, 124),
                Size = new Size(140, 28),
                Tag = OverlayPosition.Random,
            };
            tips.SetToolTip(random, "Moves to a free spot with each new video");
            grpPosition.Controls.Add(random);
            positionButtons[9] = random;
            foreach (var button in positionButtons)
            {
                var b = button;
                b.CheckedChanged += (s, e) => { if (b.Checked) ShowPosition((OverlayPosition)b.Tag); };
            }
            Controls.Add(grpPosition);

            // Random slot and general help
            var grpRandom = new GroupBox { Text = "Random position", Location = new Point(176, 96), Size = new Size(378, 162) };
            grpRandom.Controls.Add(new Label
            {
                Text = "Lines placed at \"Random\" move to a free spot on the screen with each new video, "
                       + "like the location text in the Mac version of Aerial.",
                Location = new Point(10, 20),
                Size = new Size(358, 30),
            });
            grpRandom.Controls.Add(new Label { Text = "Also move every", Location = new Point(10, 58), AutoSize = true });
            numRandomInterval = new NumericUpDown
            {
                Location = new Point(106, 55),
                Size = new Size(60, 20),
                Minimum = 0,
                Maximum = 3600,
            };
            grpRandom.Controls.Add(numRandomInterval);
            grpRandom.Controls.Add(new Label
            {
                Text = "seconds (0: only with a new video)",
                Location = new Point(172, 58),
                AutoSize = true,
            });
            grpRandom.Controls.Add(new Label
            {
                Text = "Sizes are how big text looks on a 1080p screen, and scale with the resolution. "
                       + "Changes apply the next time the screen saver starts.",
                Location = new Point(10, 92),
                Size = new Size(358, 44),
                ForeColor = SystemColors.GrayText,
            });
            Controls.Add(grpRandom);

            // The four lines of the selected position
            grpLines = new GroupBox { Location = new Point(8, 264), Size = new Size(546, 166) };
            for (var i = 0; i < rows.Length; i++) rows[i] = BuildRow(i);
            lblHelp = new Label
            {
                Location = new Point(10, 134),
                Size = new Size(526, 28),
                ForeColor = SystemColors.GrayText,
            };
            grpLines.Controls.Add(lblHelp);
            Controls.Add(grpLines);
        }

        private Row BuildRow(int index)
        {
            var y = 22 + index * 28;
            var row = new Row { Index = index };

            grpLines.Controls.Add(new Label
            {
                Text = (index + 1).ToString(CultureInfo.InvariantCulture),
                Location = new Point(10, y + 3),
                Size = new Size(14, 16),
            });

            row.Type = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(28, y),
                Size = new Size(110, 21),
            };
            row.Type.Items.AddRange(TypeNames);
            row.Type.SelectedIndexChanged += (s, e) => OnTypeChanged(row);

            row.Value = new TextBox { Location = new Point(144, y), Size = new Size(190, 20) };
            row.Value.TextChanged += (s, e) => OnValueChanged(row);

            row.Browse = new Button { Text = "...", Location = new Point(338, y - 1), Size = new Size(26, 23) };
            tips.SetToolTip(row.Browse, "Choose an image");
            row.Browse.Click += (s, e) => BrowseImage(row);

            row.Font = new Button { Text = "Font...", Location = new Point(370, y - 1), Size = new Size(70, 23) };
            row.FontMenu = new ContextMenuStrip();
            row.FontMenu.Items.Add("Choose font...", null, (s, e) => ChooseLineFont(row));
            row.ResetFont = row.FontMenu.Items.Add("Use the default font", null, (s, e) => ResetLineFont(row));
            row.Font.Click += (s, e) =>
            {
                row.ResetFont.Enabled = Line(row).HasCustomFont;
                row.FontMenu.Show(row.Font, new Point(0, row.Font.Height));
            };

            row.ImageHeight = new NumericUpDown
            {
                Location = new Point(370, y),
                Size = new Size(70, 20),
                Minimum = 8,
                Maximum = 1080,
                Increment = 10,
                Visible = false,
            };
            tips.SetToolTip(row.ImageHeight, "Image height, as on a 1080p screen");
            row.ImageHeight.ValueChanged += (s, e) =>
            {
                if (!loading) Line(row).ImageHeight = (double)row.ImageHeight.Value;
            };

            row.Screen = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(446, y),
                Size = new Size(90, 21),
            };
            row.Screen.SelectedIndexChanged += (s, e) =>
            {
                if (loading) return;
                var choice = row.Screen.SelectedItem as ScreenChoice;
                if (choice != null) Line(row).Screen = choice.Number;
            };

            grpLines.Controls.Add(row.Type);
            grpLines.Controls.Add(row.Value);
            grpLines.Controls.Add(row.Browse);
            grpLines.Controls.Add(row.Font);
            grpLines.Controls.Add(row.ImageHeight);
            grpLines.Controls.Add(row.Screen);
            return row;
        }

        // --- showing the model ---------------------------------------------------------------

        private OverlayLine Line(Row row)
        {
            return settings.Lines(selected)[row.Index];
        }

        private void ShowPosition(OverlayPosition position)
        {
            selected = position;
            grpLines.Text = "Lines at " + PositionNames[(int)position];
            loading = true;
            try
            {
                foreach (var row in rows) ShowRow(row);
            }
            finally
            {
                loading = false;
            }
            UpdateHelp();
            MarkUsedPositions();
        }

        private void ShowRow(Row row)
        {
            var line = Line(row);
            row.Type.SelectedIndex = (int)line.Type;

            row.Screen.Items.Clear();
            foreach (var choice in screens) row.Screen.Items.Add(choice);
            if (line.Screen > screens.Count - 1)
            {
                // Configured on a monitor that isn't connected now. Keep it rather than
                // silently widening the line to every screen.
                row.Screen.Items.Add(new ScreenChoice
                {
                    Number = line.Screen,
                    Label = "Screen " + line.Screen + " (not connected)",
                });
            }
            for (var i = 0; i < row.Screen.Items.Count; i++)
                if (((ScreenChoice)row.Screen.Items[i]).Number == line.Screen) row.Screen.SelectedIndex = i;

            row.ImageHeight.Value = (decimal)Math.Max(8, Math.Min(1080, line.ImageHeight));
            ShowRowValue(row);
        }

        /// <summary>Everything in a row that depends on the line type.</summary>
        private void ShowRowValue(Row row)
        {
            var line = Line(row);
            var wasLoading = loading;
            loading = true;
            try
            {
                switch (line.Type)
                {
                    case OverlayLineType.Text: row.Value.Text = line.Text; break;
                    case OverlayLineType.Clock: row.Value.Text = line.Format; break;
                    case OverlayLineType.Image: row.Value.Text = line.ImagePath; break;
                    case OverlayLineType.VideoName:
                    case OverlayLineType.Location: row.Value.Text = "(from the video)"; break;
                    default: row.Value.Text = ""; break;
                }
            }
            finally
            {
                loading = wasLoading;
            }

            var editable = line.Type == OverlayLineType.Text || line.Type == OverlayLineType.Clock
                           || line.Type == OverlayLineType.Image;
            var isImage = line.Type == OverlayLineType.Image;
            var isNone = line.Type == OverlayLineType.None;

            row.Value.Enabled = editable;
            row.Browse.Visible = isImage;
            row.Font.Visible = !isImage;
            row.Font.Enabled = !isNone;
            row.ImageHeight.Visible = isImage;
            row.Screen.Enabled = !isNone;

            row.Font.Font = line.HasCustomFont ? boldFont : null;
            tips.SetToolTip(row.Font, line.HasCustomFont ? "Own font: " + DescribeFont(line) : "Uses the default font");
        }

        private void OnTypeChanged(Row row)
        {
            if (loading) return;
            Line(row).Type = (OverlayLineType)row.Type.SelectedIndex;
            ShowRowValue(row);
            UpdateHelp();
            MarkUsedPositions();
        }

        private void OnValueChanged(Row row)
        {
            if (loading) return;
            var line = Line(row);
            switch (line.Type)
            {
                case OverlayLineType.Text: line.Text = row.Value.Text; break;
                case OverlayLineType.Clock: line.Format = row.Value.Text; UpdateHelp(); break;
                case OverlayLineType.Image: line.ImagePath = row.Value.Text; break;
            }
        }

        private void UpdateHelp()
        {
            foreach (var row in rows)
            {
                var line = Line(row);
                if (line.Type != OverlayLineType.Clock) continue;
                lblHelp.Text = "Clock format: .NET date/time format such as HH:mm, h:mm tt or dddd d MMMM; "
                               + "empty for the Windows time with seconds. Line " + (row.Index + 1) + " shows: "
                               + OverlayText.FormatClock(DateTime.Now, line.Format);
                return;
            }
            lblHelp.Text = "Location captions describe what is on screen as the video plays, "
                           + "and show the video's name when it has none.";
        }

        /// <summary>Bolds the position buttons that have something on them.</summary>
        private void MarkUsedPositions()
        {
            foreach (var button in positionButtons)
            {
                var used = false;
                foreach (var line in settings.Lines((OverlayPosition)button.Tag))
                    if (line.Type != OverlayLineType.None) used = true;
                if ((OverlayPosition)button.Tag == OverlayPosition.Random) button.Font = used ? boldFont : null;
                else button.Font = used ? glyphBoldFont : glyphFont;
            }
        }

        private void UpdateEnabled()
        {
            foreach (Control control in Controls)
                if (control != chkEnabled) control.Enabled = chkEnabled.Checked;
        }

        // --- fonts and images ----------------------------------------------------------------

        private void ShowDefaultFont()
        {
            lblDefaultFont.Text = settings.FontFamily + ", " + settings.FontSize.ToString("0.#", CultureInfo.CurrentCulture)
                                  + (settings.Bold ? ", bold" : "") + (settings.Italic ? ", italic" : "")
                                  + ", " + settings.Color;
            lblDefaultFont.ForeColor = SystemColors.ControlText;
        }

        private void ChooseDefaultFont()
        {
            string family, color;
            double size;
            bool bold, italic;
            if (!PickFont(settings.FontFamily, settings.FontSize, settings.Color, settings.Bold, settings.Italic,
                          out family, out size, out color, out bold, out italic))
                return;

            settings.FontFamily = family;
            settings.FontSize = size;
            settings.Color = color;
            settings.Bold = bold;
            settings.Italic = italic;
            ShowDefaultFont();
        }

        private void ResetLineFont(Row row)
        {
            var line = Line(row);
            line.FontFamily = "";
            line.FontSize = 0;
            line.Color = "";
            line.Bold = false;
            line.Italic = false;
            ShowRowValue(row);
        }

        private void ChooseLineFont(Row row)
        {
            var line = Line(row);
            var ownFamily = !string.IsNullOrWhiteSpace(line.FontFamily);

            string family, color;
            double size;
            bool bold, italic;
            if (!PickFont(ownFamily ? line.FontFamily : settings.FontFamily,
                          line.FontSize > 0 ? line.FontSize : settings.FontSize,
                          string.IsNullOrWhiteSpace(line.Color) ? settings.Color : line.Color,
                          ownFamily ? line.Bold : settings.Bold,
                          ownFamily ? line.Italic : settings.Italic,
                          out family, out size, out color, out bold, out italic))
                return;

            line.FontFamily = family;
            line.FontSize = size;
            line.Color = color;
            line.Bold = bold;
            line.Italic = italic;
            ShowRowValue(row);
        }

        /// <summary>
        /// The standard font dialog, with its colour list. The dialog's point size is used as-is
        /// for our "pixels on a 1080p screen" unit - close enough for picking a size by eye.
        /// </summary>
        private bool PickFont(string family, double size, string color, bool bold, bool italic,
                              out string newFamily, out double newSize, out string newColor,
                              out bool newBold, out bool newItalic)
        {
            newFamily = family; newSize = size; newColor = color; newBold = bold; newItalic = italic;

            var style = (bold ? FontStyle.Bold : FontStyle.Regular) | (italic ? FontStyle.Italic : FontStyle.Regular);
            using (var dialog = new FontDialog
            {
                ShowColor = true,
                ShowEffects = true,
                FontMustExist = true,
                MinSize = (int)OverlaySettings.MinFontSize,
                MaxSize = (int)OverlaySettings.MaxFontSize,
                Font = new Font(family, (float)size, style),
                Color = ParseColor(color),
            })
            {
                try
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return false;
                }
                catch (ArgumentException)
                {
                    // Raised for fonts GDI+ can't handle (non-TrueType); ask for another.
                    MessageBox.Show(this, "That font can't be used. Please choose a TrueType or OpenType font.", "Aerial");
                    return false;
                }

                newFamily = dialog.Font.FontFamily.Name;
                newSize = Math.Round(dialog.Font.SizeInPoints, 1);
                newColor = "#" + dialog.Color.R.ToString("X2") + dialog.Color.G.ToString("X2") + dialog.Color.B.ToString("X2");
                newBold = dialog.Font.Bold;
                newItalic = dialog.Font.Italic;
                return true;
            }
        }

        private static Color ParseColor(string color)
        {
            try { return ColorTranslator.FromHtml(color); }
            catch (Exception) { return Color.White; }
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            RebuildFonts();
        }

        private void RebuildFonts()
        {
            var oldFonts = new[] { boldFont, glyphFont, glyphBoldFont };

            boldFont = new Font(Font, FontStyle.Bold);
            // An explicit symbol font: through font fallback some arrows come out as tiny glyphs
            // and others as colour emoji.
            glyphFont = new Font("Segoe UI Symbol", Font.SizeInPoints * 1.3f, FontStyle.Regular);
            glyphBoldFont = new Font("Segoe UI Symbol", Font.SizeInPoints * 1.3f, FontStyle.Bold);

            if (rows[0] != null)
            {
                MarkUsedPositions();
                foreach (var row in rows) row.Font.Font = Line(row).HasCustomFont ? boldFont : null;
            }

            foreach (var font in oldFonts)
                if (font != null) font.Dispose();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                tips.Dispose();
                foreach (var font in new[] { boldFont, glyphFont, glyphBoldFont })
                    if (font != null) font.Dispose();
                foreach (var row in rows)
                    if (row != null) row.FontMenu.Dispose();
            }
            base.Dispose(disposing);
        }

        private string DescribeFont(OverlayLine line)
        {
            var family = string.IsNullOrWhiteSpace(line.FontFamily) ? settings.FontFamily : line.FontFamily;
            var size = line.FontSize > 0 ? line.FontSize : settings.FontSize;
            var color = string.IsNullOrWhiteSpace(line.Color) ? settings.Color : line.Color;
            return family + ", " + size.ToString("0.#", CultureInfo.CurrentCulture) + ", " + color;
        }

        private void BrowseImage(Row row)
        {
            using (var dialog = new OpenFileDialog
            {
                Title = "Choose an image",
                Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|All files|*.*",
                FileName = Line(row).ImagePath,
            })
            {
                if (dialog.ShowDialog(this) == DialogResult.OK) row.Value.Text = dialog.FileName;
            }
        }

        private static string Capitalise(string text)
        {
            return string.IsNullOrEmpty(text) ? text : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text.Substring(1);
        }
    }
}
