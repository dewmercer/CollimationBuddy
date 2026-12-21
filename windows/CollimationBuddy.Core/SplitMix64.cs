// windows/CollimationBuddy.Core/SplitMix64.cs
// Purpose:
//   Small deterministic pseudo-random generator so synthetic images are reproducible, bit for bit
//   the same as the Swift SplitMix64 (port of the SplitMix64 struct in StarRenderer.swift).
// Copyright (c) 2026 David Mercer
// SPDX-License-Identifier: MIT

namespace CollimationBuddy.Core;

/// <summary>
/// SplitMix64: a small deterministic PRNG. A class here (a mutable struct in Swift): use <see cref="Clone"/> where Swift
/// would copy the value. Not thread-safe.
/// </summary>
public sealed class SplitMix64
{
    /// <summary>Added to the state on every step (the 64-bit golden ratio).</summary>
    private const ulong Increment = 0x9E37_79B9_7F4A_7C15UL;

    /// <summary>First mixing multiplier.</summary>
    private const ulong Mix1 = 0xBF58_476D_1CE4_E5B9UL;

    /// <summary>Second mixing multiplier.</summary>
    private const ulong Mix2 = 0x94D0_49BB_1331_11EBUL;

    /// <summary>Mask of the low 53 bits (a double's significand plus the hidden bit).</summary>
    private const ulong SignificandMask = (1UL << 53) - 1;

    /// <summary>Swift's <c>Double.ulpOfOne / 2</c>: 2^-53, the spacing of the uniform doubles.</summary>
    private const double HalfUlpOfOne = 1.0 / (1UL << 53);

    /// <summary>The generator state; any 64-bit value.</summary>
    private ulong state;

    /// <summary>Creates a generator.</summary>
    /// <param name="seed">Initial state; any value (0 included).</param>
    public SplitMix64(ulong seed) => state = seed;

    /// <summary>Next 64 random bits (Swift <c>next()</c>; wrapping arithmetic like Swift's <c>&amp;+</c> and <c>&amp;*</c>).</summary>
    /// <returns>A pseudo-random value; any 64-bit value.</returns>
    public ulong Next()
    {
        unchecked
        {
            state += Increment;
            ulong z = state;
            z = (z ^ (z >> 30)) * Mix1;
            z = (z ^ (z >> 27)) * Mix2;
            return z ^ (z >> 31);
        }
    }

    /// <summary>
    /// A uniform double in [0, 1), exactly as Swift's <c>Double.random(in: 0..&lt;1, using:)</c> draws it from this
    /// generator: one <see cref="Next"/>, its low 53 bits, times 2^-53. C#-only name (Swift has no such member).
    /// </summary>
    /// <returns>A value in [0, 1), a multiple of 2^-53.</returns>
    public double NextDouble()
    {
        ulong rand = Next() & SignificandMask;
        // Swift: Double(rand) * (ulpOfOne / 2), then delta (1) * unit + lowerBound (0); both exact.
        return (double)rand * HalfUlpOfOne;
    }

    /// <summary>Standard normal sample (Box-Muller), the same operations in the same order as Swift.</summary>
    /// <returns>A normally distributed value with mean 0 and standard deviation 1; always finite.</returns>
    public double NextGaussian()
    {
        double u1 = SwiftMath.Max(NextDouble(), double.Epsilon);
        double u2 = NextDouble();
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }

    /// <summary>A copy with the same state: both continue with the same sequence, independently.</summary>
    /// <returns>A new generator.</returns>
    public SplitMix64 Clone() => new(state);
}
