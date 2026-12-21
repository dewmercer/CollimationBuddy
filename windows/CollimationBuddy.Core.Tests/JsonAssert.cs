// windows/CollimationBuddy.Core.Tests/JsonAssert.cs
// Purpose:
//   Structural comparison of two JSON values for the parity tests (numbers within the parity tolerance).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

using System.Text.Json;

namespace CollimationBuddy.Core.Tests;

/// <summary>JSON comparison helpers for tests.</summary>
internal static class JsonAssert
{
    /// <summary>Absolute part of the double tolerance.</summary>
    private const double AbsTolerance = 1e-6;

    /// <summary>Relative part of the double tolerance.</summary>
    private const double RelTolerance = 1e-9;

    /// <summary>
    /// Asserts two JSON values are structurally equal: same properties (any order) and array lengths, strings and booleans exact,
    /// numbers within the parity tolerance.
    /// </summary>
    /// <param name="expected">The Swift JSON.</param>
    /// <param name="actual">The C# JSON.</param>
    /// <param name="path">Where we are, for the failure message.</param>
    public static void Same(JsonElement expected, JsonElement actual, string path)
    {
        bool bothBool = expected.ValueKind is JsonValueKind.True or JsonValueKind.False && actual.ValueKind is JsonValueKind.True or JsonValueKind.False;
        Assert.True(expected.ValueKind == actual.ValueKind || bothBool, $"{path}: kind {expected.ValueKind} vs {actual.ValueKind}");
        switch (expected.ValueKind)
        {
            case JsonValueKind.Object:
                var names = expected.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
                Assert.Equal(names, actual.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToList());
                foreach (var n in names) Same(expected.GetProperty(n), actual.GetProperty(n), path + "." + n);
                break;
            case JsonValueKind.Array:
                Assert.Equal(expected.GetArrayLength(), actual.GetArrayLength());
                for (int i = 0; i < expected.GetArrayLength(); i++) Same(expected[i], actual[i], $"{path}[{i}]");
                break;
            case JsonValueKind.String:
                Assert.Equal(expected.GetString(), actual.GetString());
                break;
            case JsonValueKind.Number:
                double e = expected.GetDouble(), a = actual.GetDouble();
                Assert.True(Math.Abs(a - e) <= AbsTolerance + RelTolerance * Math.Abs(e), $"{path}: expected {e:R}, got {a:R}");
                break;
            case JsonValueKind.True:
            case JsonValueKind.False:
                Assert.Equal(expected.GetBoolean(), actual.GetBoolean());
                break;
        }
    }
}
