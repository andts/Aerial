using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;

namespace Aerial
{
    /// <summary>
    /// Where a group of overlay lines sits. Stored as a number inside the Overlay registry value,
    /// so only ever append - never reorder or remove.
    /// </summary>
    public enum OverlayPosition
    {
        TopLeft = 0,
        TopCenter = 1,
        TopRight = 2,
        MiddleLeft = 3,
        Center = 4,
        MiddleRight = 5,
        BottomLeft = 6,
        BottomCenter = 7,
        BottomRight = 8,
        /// <summary>Not an anchor: a slot that moves to a free anchor with each new video.</summary>
        Random = 9,
    }

    /// <summary>What one overlay line shows. Stored as a number - only ever append.</summary>
    public enum OverlayLineType
    {
        None = 0,
        Text = 1,
        Clock = 2,
        VideoName = 3,
        /// <summary>The video's points-of-interest captions, or its name when it has none.</summary>
        Location = 4,
        Image = 5,
    }

    /// <summary>
    /// One line of an overlay. Public fields because JavaScriptSerializer maps them by name;
    /// renaming one silently drops that setting for existing users.
    /// </summary>
    public class OverlayLine
    {
        public OverlayLineType Type;
        public string Text = "";
        /// <summary>A .NET date/time format string. Empty means the Windows long time ("T").</summary>
        public string Format = "";
        public string ImagePath = "";
        /// <summary>Image height, in pixels on a 1080-pixel-tall screen.</summary>
        public double ImageHeight = OverlaySettings.DefaultImageHeight;
        /// <summary>Empty/zero means use the overlay's default font, size or colour.</summary>
        public string FontFamily = "";
        public double FontSize;
        public string Color = "";
        /// <summary>Only used when <see cref="FontFamily"/> is set; otherwise the default's apply.</summary>
        public bool Bold;
        public bool Italic;
        /// <summary>0 shows the line on every screen; n shows it only on screen n (1-based).</summary>
        public int Screen;

        [ScriptIgnore]
        public bool HasCustomFont
        {
            get { return !string.IsNullOrWhiteSpace(FontFamily) || FontSize > 0 || !string.IsNullOrWhiteSpace(Color); }
        }

        public bool ShowsOn(int screenNumber)
        {
            return Screen <= 0 || Screen == screenNumber;
        }

        public OverlayLine Clone()
        {
            return (OverlayLine)MemberwiseClone();
        }
    }

    /// <summary>
    /// Everything the overlay needs, persisted as one JSON string (see RegSettings.Overlay).
    /// Sizes are in pixels on a 1080-pixel-tall screen and scale with the actual surface height.
    /// </summary>
    public class OverlaySettings
    {
        public const int LinesPerPosition = 4;
        public const double DefaultImageHeight = 100;
        public const double MinFontSize = 4;
        public const double MaxFontSize = 400;

        public bool Enabled = true;
        public string FontFamily = "Segoe UI Semibold";
        public double FontSize = 28;
        public string Color = "#FFFFFF";
        public bool Bold;
        public bool Italic;
        /// <summary>How often the random slot moves on its own. 0: only when a new video starts.</summary>
        public int RandomIntervalSeconds;
        /// <summary>Keyed by <see cref="OverlayPosition"/> name.</summary>
        public Dictionary<string, OverlayLine[]> Positions = new Dictionary<string, OverlayLine[]>();

        public static IEnumerable<OverlayPosition> AllPositions
        {
            get { return Enum.GetValues(typeof(OverlayPosition)).Cast<OverlayPosition>(); }
        }

        public OverlayLine[] Lines(OverlayPosition position)
        {
            OverlayLine[] lines;
            if (Positions == null) Positions = new Dictionary<string, OverlayLine[]>();
            if (!Positions.TryGetValue(position.ToString(), out lines) || lines == null
                || lines.Length != LinesPerPosition)
            {
                lines = Resize(lines);
                Positions[position.ToString()] = lines;
            }
            return lines;
        }

        /// <summary>
        /// Mac Aerial's defaults (PrefsInfo.swift in JohnCoates/Aerial): a clock with seconds in
        /// the bottom-left, and the location captions in a random corner.
        /// </summary>
        public static OverlaySettings Defaults()
        {
            var settings = new OverlaySettings();
            settings.Lines(OverlayPosition.BottomLeft)[0] = new OverlayLine
            {
                Type = OverlayLineType.Clock,
                FontSize = 50,
            };
            settings.Lines(OverlayPosition.Random)[0] = new OverlayLine
            {
                Type = OverlayLineType.Location,
            };
            settings.Normalize();
            return settings;
        }

        /// <summary>
        /// Reads the stored JSON. Never throws: a missing value means the defaults, and an
        /// unreadable one is logged and also means the defaults, so a bad value cannot stop the
        /// screensaver from starting.
        /// </summary>
        public static OverlaySettings Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return Defaults();
            try
            {
                var settings = new JavaScriptSerializer().Deserialize<OverlaySettings>(json);
                if (settings == null) return Defaults();
                settings.Normalize();
                return settings;
            }
            catch (Exception ex)
            {
                Log.Write("overlay settings unreadable, using defaults: " + ex.Message);
                return Defaults();
            }
        }

        public string ToJson()
        {
            Normalize();
            return new JavaScriptSerializer().Serialize(this);
        }

        public OverlaySettings Clone()
        {
            return Parse(ToJson());
        }

        /// <summary>Fills gaps and clamps values so the renderer never has to check.</summary>
        public void Normalize()
        {
            if (string.IsNullOrWhiteSpace(FontFamily)) FontFamily = "Segoe UI Semibold";
            if (string.IsNullOrWhiteSpace(Color)) Color = "#FFFFFF";
            FontSize = Clamp(FontSize, MinFontSize, MaxFontSize, 28);
            if (RandomIntervalSeconds < 0) RandomIntervalSeconds = 0;

            var normalized = new Dictionary<string, OverlayLine[]>();
            foreach (var position in AllPositions)
            {
                OverlayLine[] lines = null;
                if (Positions != null) Positions.TryGetValue(position.ToString(), out lines);
                lines = Resize(lines);
                foreach (var line in lines)
                {
                    if (!Enum.IsDefined(typeof(OverlayLineType), line.Type)) line.Type = OverlayLineType.None;
                    if (line.Text == null) line.Text = "";
                    if (line.Format == null) line.Format = "";
                    if (line.ImagePath == null) line.ImagePath = "";
                    if (line.FontFamily == null) line.FontFamily = "";
                    if (line.Color == null) line.Color = "";
                    if (line.FontSize != 0) line.FontSize = Clamp(line.FontSize, MinFontSize, MaxFontSize, 0);
                    line.ImageHeight = Clamp(line.ImageHeight, 8, 1080, DefaultImageHeight);
                    if (line.Screen < 0) line.Screen = 0;
                }
                normalized[position.ToString()] = lines;
            }
            Positions = normalized;
        }

        private static OverlayLine[] Resize(OverlayLine[] lines)
        {
            var result = new OverlayLine[LinesPerPosition];
            for (var i = 0; i < LinesPerPosition; i++)
                result[i] = lines != null && i < lines.Length && lines[i] != null ? lines[i] : new OverlayLine();
            return result;
        }

        private static double Clamp(double value, double min, double max, double fallback)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0) return fallback;
            return Math.Max(min, Math.Min(max, value));
        }
    }

    /// <summary>The text each line type shows. No WPF types, so it is unit-tested.</summary>
    public static class OverlayText
    {
        public static string VideoName(Asset asset)
        {
            if (asset == null) return "";
            if (!string.IsNullOrWhiteSpace(asset.name)) return asset.name;
            return asset.accessibilityLabel ?? "";
        }

        /// <summary>
        /// The caption for this point in the video: the one with the latest start time not after
        /// <paramref name="position"/>. Keys are seconds as strings, as in the catalog JSON.
        /// </summary>
        public static string CaptionAt(IDictionary<string, string> pointsOfInterest, TimeSpan position)
        {
            if (pointsOfInterest == null || pointsOfInterest.Count == 0) return null;

            string best = null, earliest = null;
            double bestStart = double.MinValue, earliestStart = double.MaxValue;
            var seconds = position.TotalSeconds;

            foreach (var entry in pointsOfInterest)
            {
                double start;
                if (!double.TryParse(entry.Key, NumberStyles.Float, CultureInfo.InvariantCulture, out start))
                    continue;
                if (start < earliestStart) { earliestStart = start; earliest = entry.Value; }
                if (start <= seconds && start > bestStart) { bestStart = start; best = entry.Value; }
            }
            // Before the first caption's start (a catalog that doesn't begin at 0), show the first.
            return best ?? earliest;
        }

        public static string Location(Asset asset, TimeSpan position)
        {
            if (asset == null) return "";
            var caption = CaptionAt(asset.pointsOfInterest, position);
            return string.IsNullOrWhiteSpace(caption) ? VideoName(asset) : caption;
        }

        /// <summary>Formats a clock. A bad format string falls back to the long time, never throws.</summary>
        public static string FormatClock(DateTime now, string format)
        {
            if (string.IsNullOrWhiteSpace(format)) return now.ToString("T");
            try
            {
                return now.ToString(format);
            }
            catch (FormatException)
            {
                return now.ToString("T");
            }
        }
    }

    public static class OverlayLayout
    {
        /// <summary>The anchors the random slot may use. Never the centre: it would cover the video.</summary>
        public static readonly OverlayPosition[] RandomCandidates =
        {
            OverlayPosition.TopLeft, OverlayPosition.TopCenter, OverlayPosition.TopRight,
            OverlayPosition.MiddleLeft, OverlayPosition.MiddleRight,
            OverlayPosition.BottomLeft, OverlayPosition.BottomCenter, OverlayPosition.BottomRight,
        };

        /// <summary>
        /// Picks where the random slot goes next: an anchor with nothing else on it, different
        /// from where it is now when possible.
        /// </summary>
        public static OverlayPosition PickRandomSlot(ICollection<OverlayPosition> occupied,
                                                     OverlayPosition? current, Random random)
        {
            var free = RandomCandidates.Where(p => !occupied.Contains(p)).ToList();
            var moved = free.Where(p => p != current).ToList();
            if (moved.Count > 0) return moved[random.Next(moved.Count)];
            if (free.Count > 0) return free[0];
            return current ?? OverlayPosition.BottomRight;
        }
    }
}
