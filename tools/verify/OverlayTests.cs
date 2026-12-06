using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Web.Script.Serialization;
using Aerial;

/// <summary>
/// Tests for the overlay's model and text logic (Overlay.cs). Unlike some of PlaybackTests, none
/// of these touch the registry, so they are safe to run on a real Windows machine too.
/// </summary>
static class OverlayTests
{
    static int failures;

    static void Check(string label, Action body)
    {
        Console.Write("- " + label + " ... ");
        try
        {
            body();
            Console.WriteLine("ok");
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL: " + ex.Message);
            failures++;
        }
    }

    static void Assert(bool cond, string msg)
    {
        if (!cond) throw new Exception(msg);
    }

    static void AssertEq(object expected, object actual, string msg)
    {
        if (!Equals(expected, actual))
            throw new Exception(msg + " (expected \"" + expected + "\", got \"" + actual + "\")");
    }

    static Dictionary<string, string> Captions()
    {
        return new Dictionary<string, string>
        {
            { "0", "Start" },
            { "45", "Middle" },
            { "115", "End" },
        };
    }

    /// <returns>The number of failures.</returns>
    public static int Run()
    {
        Console.WriteLine();
        Console.WriteLine("Overlay:");

        Check("caption is the latest one that has started", () =>
        {
            AssertEq("Start", OverlayText.CaptionAt(Captions(), TimeSpan.Zero), "at 0s");
            AssertEq("Start", OverlayText.CaptionAt(Captions(), TimeSpan.FromSeconds(44.9)), "at 44.9s");
            AssertEq("Middle", OverlayText.CaptionAt(Captions(), TimeSpan.FromSeconds(45)), "at 45s");
            AssertEq("End", OverlayText.CaptionAt(Captions(), TimeSpan.FromMinutes(10)), "past the end");
        });

        Check("before the first caption starts, the first caption shows", () =>
        {
            var late = new Dictionary<string, string> { { "30", "Later" }, { "10", "First" } };
            AssertEq("First", OverlayText.CaptionAt(late, TimeSpan.FromSeconds(2)), "at 2s");
        });

        Check("caption lookup survives missing and malformed data", () =>
        {
            AssertEq(null, OverlayText.CaptionAt(null, TimeSpan.Zero), "null");
            AssertEq(null, OverlayText.CaptionAt(new Dictionary<string, string>(), TimeSpan.Zero), "empty");
            var junk = new Dictionary<string, string> { { "abc", "Junk" }, { "5", "Real" } };
            AssertEq("Real", OverlayText.CaptionAt(junk, TimeSpan.FromSeconds(6)), "non-numeric key ignored");
        });

        Check("location falls back to the name, then the label", () =>
        {
            var asset = new Asset { name = "Name", accessibilityLabel = "Label" };
            AssertEq("Name", OverlayText.Location(asset, TimeSpan.Zero), "no captions");
            asset.name = null;
            AssertEq("Label", OverlayText.Location(asset, TimeSpan.Zero), "no name");
            asset.pointsOfInterest = Captions();
            AssertEq("Middle", OverlayText.Location(asset, TimeSpan.FromSeconds(50)), "with captions");
            AssertEq("", OverlayText.Location(null, TimeSpan.Zero), "no asset");
        });

        Check("clock format: empty is the long time, junk never throws", () =>
        {
            var when = new DateTime(2026, 9, 23, 14, 5, 9);
            AssertEq(when.ToString("T"), OverlayText.FormatClock(when, ""), "empty");
            AssertEq("14:05", OverlayText.FormatClock(when, "HH:mm"), "custom");
            // A lone "%" is an invalid custom format and throws FormatException in DateTime.ToString.
            AssertEq(when.ToString("T"), OverlayText.FormatClock(when, "%"), "invalid");
        });

        Check("defaults are Mac Aerial's: clock bottom-left, location at random", () =>
        {
            var d = OverlaySettings.Defaults();
            Assert(d.Enabled, "enabled by default");
            AssertEq(OverlayLineType.Clock, d.Lines(OverlayPosition.BottomLeft)[0].Type, "bottom-left");
            AssertEq(50.0, d.Lines(OverlayPosition.BottomLeft)[0].FontSize, "clock size");
            AssertEq(OverlayLineType.Location, d.Lines(OverlayPosition.Random)[0].Type, "random");
            var used = OverlaySettings.AllPositions
                .SelectMany(p => d.Lines(p))
                .Count(l => l.Type != OverlayLineType.None);
            AssertEq(2, used, "number of lines in use");
        });

        Check("missing or unreadable settings mean the defaults", () =>
        {
            foreach (var json in new[] { null, "", "   ", "{not json", "[1,2,3]", "null" })
            {
                var parsed = OverlaySettings.Parse(json);
                Assert(parsed.Enabled, "enabled for " + (json ?? "null"));
                AssertEq(OverlayLineType.Clock, parsed.Lines(OverlayPosition.BottomLeft)[0].Type,
                         "clock for " + (json ?? "null"));
            }
        });

        Check("settings round-trip through JSON", () =>
        {
            var s = OverlaySettings.Defaults();
            s.Enabled = false;
            s.FontFamily = "Consolas";
            s.Bold = true;
            s.RandomIntervalSeconds = 45;
            var line = s.Lines(OverlayPosition.TopRight)[2];
            line.Type = OverlayLineType.Text;
            line.Text = "Hello \"there\"";
            line.Screen = 2;
            line.FontFamily = "Arial";
            line.FontSize = 60;
            line.Color = "#FF0000";

            var back = OverlaySettings.Parse(s.ToJson());
            Assert(!back.Enabled, "Enabled");
            AssertEq("Consolas", back.FontFamily, "FontFamily");
            Assert(back.Bold, "Bold");
            AssertEq(45, back.RandomIntervalSeconds, "RandomIntervalSeconds");
            var l = back.Lines(OverlayPosition.TopRight)[2];
            AssertEq(OverlayLineType.Text, l.Type, "Type");
            AssertEq("Hello \"there\"", l.Text, "Text");
            AssertEq(2, l.Screen, "Screen");
            AssertEq("Arial", l.FontFamily, "line FontFamily");
            AssertEq(60.0, l.FontSize, "line FontSize");
            AssertEq("#FF0000", l.Color, "line Color");
        });

        Check("JSON holds only real settings", () =>
        {
            var json = OverlaySettings.Defaults().ToJson();
            Assert(!json.Contains("HasCustomFont"), "computed property was serialised: " + json);
        });

        Check("partial or out-of-range JSON is normalised", () =>
        {
            var s = OverlaySettings.Parse(
                "{\"FontSize\":-3,\"RandomIntervalSeconds\":-1,\"Positions\":{\"TopLeft\":["
                + "{\"Type\":99,\"FontSize\":9999,\"Screen\":-4},null]}}");
            AssertEq(28.0, s.FontSize, "bad default size");
            AssertEq(0, s.RandomIntervalSeconds, "negative interval");
            foreach (var p in OverlaySettings.AllPositions)
                AssertEq(OverlaySettings.LinesPerPosition, s.Lines(p).Length, "lines at " + p);
            var first = s.Lines(OverlayPosition.TopLeft)[0];
            AssertEq(OverlayLineType.None, first.Type, "unknown type");
            AssertEq(OverlaySettings.MaxFontSize, first.FontSize, "huge size clamped");
            AssertEq(0, first.Screen, "negative screen");
            AssertEq(OverlayLineType.None, s.Lines(OverlayPosition.TopLeft)[1].Type, "null line");
            // Given explicit positions, the stored layout wins over the defaults.
            AssertEq(OverlayLineType.None, s.Lines(OverlayPosition.BottomLeft)[0].Type, "no default clock");
        });

        Check("per-screen lines", () =>
        {
            Assert(new OverlayLine { Screen = 0 }.ShowsOn(3), "0 is every screen");
            Assert(new OverlayLine { Screen = 2 }.ShowsOn(2), "own screen");
            Assert(!new OverlayLine { Screen = 2 }.ShowsOn(1), "other screen");
        });

        Check("random slot avoids used anchors, the centre and where it just was", () =>
        {
            var random = new Random(1);
            var occupied = new HashSet<OverlayPosition> { OverlayPosition.BottomLeft, OverlayPosition.TopRight };
            for (var i = 0; i < 200; i++)
            {
                var pick = OverlayLayout.PickRandomSlot(occupied, OverlayPosition.TopLeft, random);
                Assert(!occupied.Contains(pick), "picked an occupied anchor: " + pick);
                Assert(pick != OverlayPosition.Center, "picked the centre");
                Assert(pick != OverlayPosition.TopLeft, "did not move");
            }
        });

        Check("random slot with nowhere else to go stays put", () =>
        {
            var occupied = new HashSet<OverlayPosition>(OverlayLayout.RandomCandidates);
            AssertEq(OverlayPosition.TopLeft,
                     OverlayLayout.PickRandomSlot(occupied, OverlayPosition.TopLeft, new Random(1)), "all taken");
            occupied.Remove(OverlayPosition.BottomRight);
            AssertEq(OverlayPosition.BottomRight,
                     OverlayLayout.PickRandomSlot(occupied, OverlayPosition.BottomRight, new Random(1)), "only its own");
        });

        Check("every bundled video carries location captions", () =>
        {
            string json;
            using (var stream = typeof(Asset).Assembly.GetManifestResourceStream("Aerial.Videos.json"))
            using (var reader = new StreamReader(stream))
                json = reader.ReadToEnd();
            var entries = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<IdAsset[]>(json);
            var assets = entries.SelectMany(e => e.assets).ToList();
            Assert(assets.Count > 100, "catalog has " + assets.Count + " videos");
            var missing = assets.Where(a => a.pointsOfInterest == null || a.pointsOfInterest.Count == 0).ToList();
            Assert(missing.Count == 0, missing.Count + " without captions, e.g. " + missing.Select(a => a.id).FirstOrDefault());
            AssertEq("Over the Horn of Africa traveling toward the Gulf of Adeno",
                     OverlayText.Location(assets.First(a => a.id == "2F72BC1E-3D76-456C-81EB-842EBA488C27"),
                                          TimeSpan.FromSeconds(10)), "first caption of the first video");
        });

        return failures;
    }
}
