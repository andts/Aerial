using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Aerial
{
    /// <summary>
    /// The text/clock/image overlay drawn over the video. Built in code for the same reason as
    /// <see cref="VideoSurface"/>. What each line says comes from <see cref="OverlayText"/>, which
    /// has no WPF types and is unit-tested; this class only lays things out and refreshes them.
    ///
    /// Sizes in the settings are pixels on a 1080-pixel-tall screen, scaled here by the actual
    /// height, so the overlay covers the same share of the picture at any resolution or DPI.
    /// </summary>
    internal sealed class OverlayLayer : Grid
    {
        private const double ReferenceHeight = 1080;
        private const double EdgeMargin = 40;          // reference pixels
        private static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(250);
        private static readonly TimeSpan CaptionFade = TimeSpan.FromMilliseconds(800);

        private readonly OverlaySettings settings;
        private readonly Func<TimeSpan> playbackPosition;
        private readonly Dictionary<OverlayPosition, StackPanel> panels = new Dictionary<OverlayPosition, StackPanel>();
        private readonly List<LiveLine> lines = new List<LiveLine>();
        private readonly HashSet<OverlayPosition> occupied = new HashSet<OverlayPosition>();
        private readonly DispatcherTimer timer;
        // Shared for the same reason as AerialContext.shuffle: windows created in the same tick
        // would otherwise all move their random slot to the same place.
        private static readonly Random random = new Random();

        private Asset asset;
        /// <summary>The last non-null asset, so a blank gap between clips isn't a "new video".</summary>
        private Asset lastShown;
        private OverlayPosition? randomSlot;
        private DateTime randomMovedUtc;

        /// <param name="screenNumber">1-based screen this surface is on, for per-screen lines.</param>
        /// <param name="playbackPosition">Position of the clip currently on screen.</param>
        internal OverlayLayer(OverlaySettings settings, int screenNumber, Func<TimeSpan> playbackPosition)
        {
            this.settings = settings;
            this.playbackPosition = playbackPosition;

            IsHitTestVisible = false;   // mouse movement must reach the window, which exits on it
            ClipToBounds = true;

            foreach (var position in OverlaySettings.AllPositions)
            {
                var panel = new StackPanel { Orientation = Orientation.Vertical };

                foreach (var line in settings.Lines(position))
                {
                    if (line.Type == OverlayLineType.None || !line.ShowsOn(screenNumber)) continue;
                    var live = CreateLine(line, position);
                    if (live == null) continue;
                    lines.Add(live);
                    panel.Children.Add(live.Element);
                    if (position != OverlayPosition.Random) occupied.Add(position);
                }

                if (panel.Children.Count == 0) continue;
                if (position != OverlayPosition.Random) Align(panel, position);
                panels[position] = panel;
                Children.Add(panel);
            }

            MoveRandomSlot();

            timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = RefreshInterval };
            timer.Tick += (s, e) => Refresh();

            SizeChanged += (s, e) => ApplySizes();
            Loaded += (s, e) => { ApplySizes(); Refresh(); if (lines.Count > 0) timer.Start(); };
            Unloaded += (s, e) => timer.Stop();
        }

        internal bool IsEmpty { get { return lines.Count == 0; } }

        /// <summary>The clip now on screen, or null while nothing is playing.</summary>
        internal void SetAsset(Asset displayed)
        {
            if (displayed == asset) return;
            var isNewVideo = displayed != null && lastShown != null && displayed != lastShown;
            asset = displayed;
            if (displayed != null) lastShown = displayed;
            // Mac Aerial moves the random corner with each video. The first video keeps the slot
            // it was given at start-up.
            if (isNewVideo) MoveRandomSlot();
            Refresh();
        }

        internal void Stop()
        {
            timer.Stop();
        }

        // --- layout --------------------------------------------------------------------------

        private static void Align(FrameworkElement element, OverlayPosition position)
        {
            var index = (int)position;
            var column = index % 3;
            var row = index / 3;

            element.HorizontalAlignment = column == 0 ? HorizontalAlignment.Left
                                        : column == 1 ? HorizontalAlignment.Center
                                        : HorizontalAlignment.Right;
            element.VerticalAlignment = row == 0 ? VerticalAlignment.Top
                                      : row == 1 ? VerticalAlignment.Center
                                      : VerticalAlignment.Bottom;

            var panel = element as StackPanel;
            if (panel == null) return;
            foreach (UIElement child in panel.Children)
            {
                var shadowed = child as ShadowedText;
                if (shadowed != null) shadowed.SetAlignment(TextAlignmentFor(position));
                var fe = child as FrameworkElement;
                if (fe != null) fe.HorizontalAlignment = element.HorizontalAlignment;
            }
        }

        private static TextAlignment TextAlignmentFor(OverlayPosition position)
        {
            if (position == OverlayPosition.Random) return TextAlignment.Left;
            var column = (int)position % 3;
            return column == 0 ? TextAlignment.Left : column == 1 ? TextAlignment.Center : TextAlignment.Right;
        }

        private void MoveRandomSlot()
        {
            StackPanel panel;
            if (!panels.TryGetValue(OverlayPosition.Random, out panel)) return;

            randomSlot = OverlayLayout.PickRandomSlot(occupied, randomSlot, random);
            randomMovedUtc = DateTime.UtcNow;
            Align(panel, randomSlot.Value);
        }

        private void ApplySizes()
        {
            var height = ActualHeight;
            if (height <= 0) return;
            var scale = height / ReferenceHeight;

            foreach (var panel in panels.Values)
            {
                panel.Margin = new Thickness(EdgeMargin * scale);
                panel.MaxWidth = Math.Max(0, ActualWidth / 2);
            }

            foreach (var line in lines)
            {
                if (line.Text != null) line.Text.SetFontSize(line.Size * scale);
                else line.Element.Height = line.Size * scale;
            }
        }

        // --- lines ---------------------------------------------------------------------------

        private sealed class LiveLine
        {
            public OverlayLine Definition;
            public FrameworkElement Element;
            public ShadowedText Text;      // null for images
            public double Size;             // font size or image height, in reference pixels
        }

        private LiveLine CreateLine(OverlayLine line, OverlayPosition position)
        {
            if (line.Type == OverlayLineType.Image) return CreateImage(line);

            var ownFont = !string.IsNullOrWhiteSpace(line.FontFamily);
            var text = new ShadowedText(
                FontFamilyFrom(ownFont ? line.FontFamily : settings.FontFamily),
                BrushFrom(string.IsNullOrWhiteSpace(line.Color) ? settings.Color : line.Color),
                (ownFont ? line.Bold : settings.Bold) ? FontWeights.Bold : FontWeights.Normal,
                (ownFont ? line.Italic : settings.Italic) ? FontStyles.Italic : FontStyles.Normal);
            text.SetAlignment(TextAlignmentFor(position));
            if (line.Type == OverlayLineType.Text) text.SetText(line.Text);

            return new LiveLine
            {
                Definition = line,
                Element = text,
                Text = text,
                Size = line.FontSize > 0 ? line.FontSize : settings.FontSize,
            };
        }

        private static LiveLine CreateImage(OverlayLine line)
        {
            if (string.IsNullOrWhiteSpace(line.ImagePath)) return null;
            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = new Uri(line.ImagePath, UriKind.Absolute);
                // Read it now and let go of the file, rather than holding it open all session.
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.EndInit();
                bitmap.Freeze();

                var image = new Image
                {
                    Source = bitmap,
                    Stretch = Stretch.Uniform,
                    Margin = new Thickness(0, 4, 0, 4),
                };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                return new LiveLine { Definition = line, Element = image, Size = line.ImageHeight };
            }
            catch (Exception ex)
            {
                Log.Write("overlay image " + line.ImagePath + " could not be loaded: " + ex.Message);
                return null;
            }
        }

        private void Refresh()
        {
            var now = DateTime.Now;
            TimeSpan? position = null;

            foreach (var line in lines)
            {
                if (line.Text == null) continue;
                switch (line.Definition.Type)
                {
                    case OverlayLineType.Clock:
                        line.Text.SetText(OverlayText.FormatClock(now, line.Definition.Format));
                        break;
                    case OverlayLineType.VideoName:
                        SetFading(line.Text, OverlayText.VideoName(asset));
                        break;
                    case OverlayLineType.Location:
                        if (position == null) position = SafePosition();
                        SetFading(line.Text, OverlayText.Location(asset, position.Value));
                        break;
                }
            }

            if (settings.RandomIntervalSeconds > 0
                && DateTime.UtcNow - randomMovedUtc > TimeSpan.FromSeconds(settings.RandomIntervalSeconds))
            {
                MoveRandomSlot();
            }
        }

        private TimeSpan SafePosition()
        {
            try { return asset == null ? TimeSpan.Zero : playbackPosition(); }
            catch (Exception) { return TimeSpan.Zero; }
        }

        /// <summary>Changes the text and fades it in, so a new caption doesn't just pop.</summary>
        private static void SetFading(ShadowedText text, string value)
        {
            if (!text.SetText(value) || string.IsNullOrEmpty(value)) return;
            var fade = new DoubleAnimation(0, 1, new Duration(CaptionFade))
            {
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            };
            text.BeginAnimation(OpacityProperty, fade);
        }

        private static FontFamily FontFamilyFrom(string name)
        {
            try { return new FontFamily(name); }
            catch (Exception) { return new FontFamily("Segoe UI"); }
        }

        internal static Brush BrushFrom(string color)
        {
            try
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
                brush.Freeze();
                return brush;
            }
            catch (Exception)
            {
                return Brushes.White;
            }
        }

        /// <summary>
        /// Text with a soft shadow, drawn as an offset copy rather than a DropShadowEffect: bitmap
        /// effects are rendered on the CPU under the software-rendering setting, every frame.
        /// </summary>
        private sealed class ShadowedText : Grid
        {
            private static readonly Brush ShadowBrush = Frozen(new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)));

            private readonly TextBlock shadow;
            private readonly TextBlock text;

            internal ShadowedText(FontFamily family, Brush foreground, FontWeight weight, FontStyle style)
            {
                shadow = Create(family, ShadowBrush, weight, style);
                text = Create(family, foreground, weight, style);
                Children.Add(shadow);
                Children.Add(text);
            }

            private static TextBlock Create(FontFamily family, Brush foreground, FontWeight weight, FontStyle style)
            {
                var block = new TextBlock
                {
                    FontFamily = family,
                    FontWeight = weight,
                    FontStyle = style,
                    Foreground = foreground,
                    TextWrapping = TextWrapping.Wrap,
                };
                TextOptions.SetTextFormattingMode(block, TextFormattingMode.Ideal);
                return block;
            }

            /// <returns>True when the text actually changed.</returns>
            internal bool SetText(string value)
            {
                value = value ?? "";
                if (text.Text == value) return false;
                text.Text = value;
                shadow.Text = value;
                return true;
            }

            internal void SetFontSize(double size)
            {
                size = Math.Max(1, size);
                text.FontSize = size;
                shadow.FontSize = size;
                var offset = Math.Max(1, size / 24);
                shadow.Margin = new Thickness(offset, offset, -offset, -offset);
            }

            internal void SetAlignment(TextAlignment alignment)
            {
                text.TextAlignment = alignment;
                shadow.TextAlignment = alignment;
            }

            private static Brush Frozen(Brush brush)
            {
                brush.Freeze();
                return brush;
            }
        }
    }
}
