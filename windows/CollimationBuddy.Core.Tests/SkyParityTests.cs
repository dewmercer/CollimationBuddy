// windows/CollimationBuddy.Core.Tests/SkyParityTests.cs
// Purpose:
//   Compares SkyMath, BrightStars, StarFinder, PointingModel and StarGuideState with the results the
//   Swift code recorded in Parity/sky. Doubles must be within the parity tolerance, strings, booleans and
//   names exact. The largest difference per case is written to the test output.
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;
using CollimationBuddy.Core;
using Xunit.Abstractions;

namespace CollimationBuddy.Core.Tests;

/// <summary>Parity tests for the sky maths and the star guide against the Swift fixtures.</summary>
public class SkyParityTests
{
    /// <summary>Absolute part of the double tolerance.</summary>
    private const double AbsTolerance = 1e-6;

    /// <summary>Relative part of the double tolerance.</summary>
    private const double RelTolerance = 1e-9;

    /// <summary>Fixture folder, copied next to the test assembly by the csproj.</summary>
    private static readonly string SkyDir = Path.Combine(AppContext.BaseDirectory, "Parity", "sky");

    /// <summary>Where the per-case largest differences go.</summary>
    private readonly ITestOutputHelper output;

    /// <summary>Creates the test class for one test.</summary>
    /// <param name="output">The xUnit output.</param>
    public SkyParityTests(ITestOutputHelper output) => this.output = output;

    /// <summary>Collects failures and the largest double difference of one case.</summary>
    private sealed class Check
    {
        /// <summary>Failure messages.</summary>
        public List<string> Failures { get; } = new();

        /// <summary>Largest absolute difference seen.</summary>
        public double MaxDiff { get; private set; }

        /// <summary>Compares two doubles within the parity tolerance.</summary>
        /// <param name="field">Field name for the message.</param>
        /// <param name="expected">The Swift value.</param>
        /// <param name="actual">The C# value.</param>
        public void Near(string field, double expected, double actual)
        {
            double d = Math.Abs(expected - actual);
            if (double.IsNaN(d)) d = double.IsNaN(expected) && double.IsNaN(actual) ? 0 : double.PositiveInfinity;
            if (d > MaxDiff) MaxDiff = d;
            if (!(d <= AbsTolerance + RelTolerance * Math.Abs(expected)))
                Failures.Add($"{field} expected {expected:R} but was {actual:R} (diff {d:G3})");
        }

        /// <summary>Compares two values exactly.</summary>
        /// <typeparam name="T">The value type.</typeparam>
        /// <param name="field">Field name for the message.</param>
        /// <param name="expected">The Swift value.</param>
        /// <param name="actual">The C# value.</param>
        public void Same<T>(string field, T expected, T actual)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual)) Failures.Add($"{field} expected {expected} but was {actual}");
        }

        /// <summary>Compares a recorded position with a computed one.</summary>
        /// <param name="field">Field name for the message.</param>
        /// <param name="expected">The recorded JSON object (azimuth, altitude, compass).</param>
        /// <param name="actual">The computed position.</param>
        public void Point(string field, JsonElement expected, Horizontal actual)
        {
            Near(field + ".azimuth", expected.GetProperty("azimuth").GetDouble(), actual.Azimuth);
            Near(field + ".altitude", expected.GetProperty("altitude").GetDouble(), actual.Altitude);
            if (expected.TryGetProperty("compass", out var c)) Same(field + ".compass", c.GetString(), actual.CompassPoint);
        }

        /// <summary>Fails the test with every failure, and reports the largest difference.</summary>
        /// <param name="output">The test output.</param>
        /// <param name="id">The case id.</param>
        public void Done(ITestOutputHelper output, string id)
        {
            output.WriteLine($"{id}: max diff {MaxDiff:G3}");
            Assert.True(Failures.Count == 0, string.Join(Environment.NewLine, Failures.Take(40)));
        }
    }

    /// <summary>Reads the case ids from index.json.</summary>
    /// <returns>The ids in file order.</returns>
    /// <exception cref="InvalidDataException">When the index is empty or malformed.</exception>
    private static List<string> LoadIndex() =>
        JsonSerializer.Deserialize<List<string>>(File.ReadAllText(Path.Combine(SkyDir, "index.json")), SwiftJson.Options)
        ?? throw new InvalidDataException("sky/index.json is empty.");

    /// <summary>The case ids as xUnit theory data.</summary>
    public static IEnumerable<object[]> CaseIds => LoadIndex().Select(id => new object[] { id });

    /// <summary>The index must list at least ten cases, so an empty fixture set cannot pass silently.</summary>
    [Fact]
    public void IndexListsTheCases() => Assert.True(LoadIndex().Count >= 10, "sky/index.json lists fewer than 10 cases.");

    /// <summary>Compares one case file with the C# results.</summary>
    /// <param name="id">The case id.</param>
    /// <exception cref="InvalidDataException">When the case file is empty or of an unknown kind.</exception>
    [Theory]
    [MemberData(nameof(CaseIds))]
    public void MatchesSwift(string id)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(SkyDir, id + ".json")));
        var root = doc.RootElement;
        var c = new Check();
        switch (root.GetProperty("kind").GetString())
        {
            case "time": Time(root, c); break;
            case "positions": Positions(root, c); break;
            case "misc": Misc(root, c); break;
            case "catalog": Catalog(root, c); break;
            case "finder": Finder(root, c); break;
            case "pointing": Pointing(root, c); break;
            case "state": State(root, c); break;
            default: throw new InvalidDataException($"sky/{id}.json has an unknown kind.");
        }
        Done(c, id);
    }

    /// <summary>Reports the largest difference and fails when anything differed.</summary>
    /// <param name="c">The collected results.</param>
    /// <param name="id">The case id.</param>
    private void Done(Check c, string id) => c.Done(output, id);

    /// <summary>Converts recorded seconds since 2001-01-01 UTC to an instant.</summary>
    /// <param name="e">The JSON number.</param>
    /// <returns>The instant.</returns>
    private static DateTimeOffset Date(JsonElement e) => SwiftDateJsonConverter.ReferenceDate.AddSeconds(e.GetDouble());

    /// <summary>Julian date, sidereal time, Sun and precession.</summary>
    /// <param name="root">The case JSON.</param>
    /// <param name="c">Result collector.</param>
    private static void Time(JsonElement root, Check c)
    {
        var rows = root.GetProperty("rows");
        Assert.True(rows.GetArrayLength() > 0);
        int n = 0;
        foreach (var r in rows.EnumerateArray())
        {
            var d = Date(r.GetProperty("date"));
            string p = $"time[{n++}]";
            c.Near(p + ".julianDate", r.GetProperty("julianDate").GetDouble(), SkyMath.JulianDate(d));
            c.Near(p + ".gmst", r.GetProperty("gmst").GetDouble(), SkyMath.GreenwichSiderealTime(d));
            var sun = SkyMath.Sun(d);
            c.Near(p + ".sunRa", r.GetProperty("sunRa").GetDouble(), sun.Ra);
            c.Near(p + ".sunDec", r.GetProperty("sunDec").GetDouble(), sun.Dec);
            int k = 0;
            foreach (var q in r.GetProperty("precessed").EnumerateArray())
            {
                var a = SkyMath.PrecessFromJ2000(q.GetProperty("raIn").GetDouble(), q.GetProperty("decIn").GetDouble(), d);
                c.Near($"{p}.precessed[{k}].ra", q.GetProperty("ra").GetDouble(), a.Ra);
                c.Near($"{p}.precessed[{k++}].dec", q.GetProperty("dec").GetDouble(), a.Dec);
            }
        }
    }

    /// <summary>Positions for places and dates.</summary>
    /// <param name="root">The case JSON.</param>
    /// <param name="c">Result collector.</param>
    private static void Positions(JsonElement root, Check c)
    {
        var rows = root.GetProperty("rows");
        Assert.True(rows.GetArrayLength() > 0);
        int n = 0;
        foreach (var r in rows.EnumerateArray())
        {
            var here = new GeoLocation(r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble());
            var d = Date(r.GetProperty("date"));
            string p = $"positions[{n++}]";
            c.Same(p + ".text", r.GetProperty("text").GetString(), here.Text);
            c.Point(p + ".sun", r.GetProperty("sun"), SkyMath.SunPosition(d, here));
            foreach (var q in r.GetProperty("probes").EnumerateArray())
                c.Point(p + ".probe", q.GetProperty("horizontal"),
                    SkyMath.Horizontal(q.GetProperty("ra").GetDouble(), q.GetProperty("dec").GetDouble(), d, here));
            foreach (var s in r.GetProperty("stars").EnumerateArray())
                c.Point(p + "." + s.GetProperty("name").GetString(), s.GetProperty("apparent"),
                    StarFinder.PositionOf(s.GetProperty("name").GetString()!, d, here)!.Value);
        }
    }

    /// <summary>Normalisation, refraction, separation, compass points, location text and sunIsUp.</summary>
    /// <param name="root">The case JSON.</param>
    /// <param name="c">Result collector.</param>
    private static void Misc(JsonElement root, Check c)
    {
        // The numbers of an array in the case.
        double[] Doubles(string name) => root.GetProperty(name).EnumerateArray().Select(e => e.GetDouble()).ToArray();
        var angles = Doubles("angles");
        Assert.NotEmpty(angles);
        var norm = Doubles("normalized");
        var diff = Doubles("signedDifference");
        for (int i = 0; i < angles.Length; i++)
        {
            c.Near($"normalized({angles[i]})", norm[i], SkyMath.Normalized(angles[i]));
            c.Near($"signedDifference({angles[i]})", diff[i], SkyMath.SignedDifference(angles[i]));
        }
        var alts = Doubles("altitudes");
        var refr = Doubles("refraction");
        for (int i = 0; i < alts.Length; i++) c.Near($"refraction({alts[i]})", refr[i], SkyMath.Refraction(alts[i]));
        var pairs = root.GetProperty("separationInputs").EnumerateArray().Select(a => a.EnumerateArray().Select(e => e.GetDouble()).ToArray()).ToArray();
        var sep = Doubles("separation");
        for (int i = 0; i < pairs.Length; i++)
            c.Near($"separation[{i}]", sep[i], SkyMath.Separation(new Horizontal(pairs[i][0], pairs[i][1]), new Horizontal(pairs[i][2], pairs[i][3])));
        var az = Doubles("azimuths");
        var compass = root.GetProperty("compass").EnumerateArray().Select(e => e.GetString()).ToArray();
        for (int i = 0; i < az.Length; i++) c.Same($"compass({az[i]})", compass[i], new Horizontal(az[i], 0).CompassPoint);
        var places = root.GetProperty("locations").EnumerateArray().Select(a => a.EnumerateArray().Select(e => e.GetDouble()).ToArray()).ToArray();
        var texts = root.GetProperty("texts").EnumerateArray().Select(e => e.GetString()).ToArray();
        for (int i = 0; i < places.Length; i++) c.Same($"text[{i}]", texts[i], new GeoLocation(places[i][0], places[i][1]).Text);
        var sunAlts = Doubles("sunAltitudes");
        var up = root.GetProperty("sunIsUp").EnumerateArray().Select(e => e.GetBoolean()).ToArray();
        for (int i = 0; i < sunAlts.Length; i++)
            c.Same($"sunIsUp({sunAlts[i]})", up[i], new StarGuideState { SunAltitude = sunAlts[i] == -1000 ? null : sunAlts[i] }.SunIsUp);
    }

    /// <summary>The whole catalogue, row by row.</summary>
    /// <param name="root">The case JSON.</param>
    /// <param name="c">Result collector.</param>
    private static void Catalog(JsonElement root, Check c)
    {
        var stars = root.GetProperty("stars").EnumerateArray().ToList();
        c.Same("count", stars.Count, BrightStars.All.Count);
        Assert.True(stars.Count > 0);
        for (int i = 0; i < Math.Min(stars.Count, BrightStars.All.Count); i++)
        {
            var e = stars[i];
            var s = BrightStars.All[i];
            c.Same($"[{i}].name", e.GetProperty("name").GetString(), s.Name);
            c.Same($"[{i}].constellation", e.GetProperty("constellation").GetString(), s.Constellation);
            c.Same($"[{i}].note", e.TryGetProperty("note", out var n) ? n.GetString() : null, s.Note);
            // Computed with the same arithmetic, so equal to the last bit.
            c.Same($"[{i}].ra", e.GetProperty("ra").GetDouble(), s.Ra);
            c.Same($"[{i}].dec", e.GetProperty("dec").GetDouble(), s.Dec);
            c.Same($"[{i}].magnitude", e.GetProperty("magnitude").GetDouble(), s.Magnitude);
        }
    }

    /// <summary>The star finder's selections and star positions.</summary>
    /// <param name="root">The case JSON.</param>
    /// <param name="c">Result collector.</param>
    private static void Finder(JsonElement root, Check c)
    {
        Assert.True(root.GetProperty("cases").GetArrayLength() >= 3);
        foreach (var f in root.GetProperty("cases").EnumerateArray())
        {
            string id = f.GetProperty("id").GetString()!;
            var got = StarFinder.Suggestions(Date(f.GetProperty("date")),
                new GeoLocation(f.GetProperty("latitude").GetDouble(), f.GetProperty("longitude").GetDouble()),
                f.GetProperty("minAltitude").GetDouble(), f.GetProperty("maxAltitude").GetDouble(), f.GetProperty("limit").GetInt32());
            var want = f.GetProperty("suggestions").EnumerateArray().ToList();
            c.Same(id + ".count", want.Count, got.Count);
            c.Same(id + ".names", string.Join(",", want.Select(w => w.GetProperty("name").GetString())), string.Join(",", got.Select(g => g.Name)));
            for (int i = 0; i < Math.Min(want.Count, got.Count); i++)
            {
                c.Same($"{id}[{i}].constellation", want[i].GetProperty("constellation").GetString(), got[i].Constellation);
                c.Near($"{id}[{i}].magnitude", want[i].GetProperty("magnitude").GetDouble(), got[i].Magnitude);
                c.Same($"{id}[{i}].note", want[i].TryGetProperty("note", out var n) ? n.GetString() : null, got[i].Note);
                c.Point($"{id}[{i}].position", want[i].GetProperty("position"), got[i].Position);
            }
        }
        var date = Date(root.GetProperty("positionDate"));
        var here = new GeoLocation(root.GetProperty("positionLatitude").GetDouble(), root.GetProperty("positionLongitude").GetDouble());
        foreach (var p in root.GetProperty("positions").EnumerateArray())
        {
            string name = p.GetProperty("name").GetString()!;
            var got = StarFinder.PositionOf(name, date, here);
            if (!p.TryGetProperty("position", out var pos)) c.Same("position of " + name, "none", got is null ? "none" : "some");
            else if (got is null) c.Failures.Add("position of " + name + " is missing");
            else c.Point("position of " + name, pos, got.Value);
        }
    }

    /// <summary>A sequence of syncs and every model state after each.</summary>
    /// <param name="root">The case JSON.</param>
    /// <param name="c">Result collector.</param>
    private static void Pointing(JsonElement root, Check c)
    {
        var syncs = JsonSerializer.Deserialize<List<SyncPoint>>(root.GetProperty("syncs").GetRawText(), SwiftJson.Options)!;
        var states = root.GetProperty("states").EnumerateArray().ToList();
        var usable = root.GetProperty("usable").EnumerateArray().Select(e => e.GetBoolean()).ToList();
        var confirmed = root.GetProperty("confirmed").EnumerateArray().Select(e => e.GetBoolean()).ToList();
        c.Same("states", syncs.Count, states.Count);
        var m = new PointingModel();
        for (int i = 0; i < Math.Min(syncs.Count, states.Count); i++)
        {
            m.Add(syncs[i]);
            c.Same($"[{i}].usable", usable[i], m.IsUsable);
            c.Same($"[{i}].confirmed", confirmed[i], m.DirectionsConfirmed);
            using var mine = JsonDocument.Parse(JsonSerializer.Serialize(m, SwiftJson.Options));
            Json(c, $"state[{i}]", states[i], mine.RootElement);
            // Reading Swift's own output gives the same model.
            var read = JsonSerializer.Deserialize<PointingModel>(states[i].GetRawText(), SwiftJson.Options)!;
            c.Same($"[{i}].read", true, read.Equals(m));
        }
        foreach (var a in root.GetProperty("axes").EnumerateArray())
        {
            var p = m.AxisPositions(new Horizontal(a.GetProperty("azimuth").GetDouble(), a.GetProperty("altitude").GetDouble()));
            if (!a.TryGetProperty("azimuthTurns", out var az)) c.Same("axes none", true, p is null);
            else if (p is null) c.Failures.Add("axes missing");
            else
            {
                c.Near("axes.azimuth", az.GetDouble(), p.Value.Azimuth);
                c.Near("axes.altitude", a.GetProperty("altitudeTurns").GetDouble(), p.Value.Altitude);
            }
        }
        m.Clear();
        using var cleared = JsonDocument.Parse(JsonSerializer.Serialize(m, SwiftJson.Options));
        Json(c, "cleared", root.GetProperty("cleared"), cleared.RootElement);
    }

    /// <summary>Encoded StarGuideState values.</summary>
    /// <param name="root">The case JSON.</param>
    /// <param name="c">Result collector.</param>
    private static void State(JsonElement root, Check c)
    {
        foreach (var key in new[] { "defaults", "full" })
        {
            var e = root.GetProperty(key);
            var s = JsonSerializer.Deserialize<StarGuideState>(e.GetRawText(), SwiftJson.Options)!;
            using var mine = JsonDocument.Parse(JsonSerializer.Serialize(s, SwiftJson.Options));
            Json(c, key, e, mine.RootElement);
        }
        var defaults = JsonSerializer.Deserialize<StarGuideState>(root.GetProperty("defaults").GetRawText(), SwiftJson.Options)!;
        c.Same("defaults equal a new state", true, defaults.Equals(new StarGuideState()));
    }

    /// <summary>Structural JSON comparison with the parity tolerance; records into the collector.</summary>
    /// <param name="c">Result collector.</param>
    /// <param name="path">Where we are.</param>
    /// <param name="expected">The Swift JSON.</param>
    /// <param name="actual">The C# JSON.</param>
    private static void Json(Check c, string path, JsonElement expected, JsonElement actual)
    {
        if (expected.ValueKind != actual.ValueKind && !(expected.ValueKind is JsonValueKind.True or JsonValueKind.False && actual.ValueKind is JsonValueKind.True or JsonValueKind.False))
        {
            c.Failures.Add($"{path}: kind {expected.ValueKind} vs {actual.ValueKind}");
            return;
        }
        switch (expected.ValueKind)
        {
            case JsonValueKind.Object:
                var en = expected.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
                var an = actual.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
                c.Same(path + ".keys", string.Join(",", en), string.Join(",", an));
                foreach (var n in en.Where(n => an.Contains(n))) Json(c, path + "." + n, expected.GetProperty(n), actual.GetProperty(n));
                break;
            case JsonValueKind.Array:
                c.Same(path + ".length", expected.GetArrayLength(), actual.GetArrayLength());
                for (int i = 0; i < Math.Min(expected.GetArrayLength(), actual.GetArrayLength()); i++) Json(c, $"{path}[{i}]", expected[i], actual[i]);
                break;
            case JsonValueKind.Number: c.Near(path, expected.GetDouble(), actual.GetDouble()); break;
            case JsonValueKind.String: c.Same(path, expected.GetString(), actual.GetString()); break;
            case JsonValueKind.True: case JsonValueKind.False: c.Same(path, expected.GetBoolean(), actual.GetBoolean()); break;
        }
    }
}
