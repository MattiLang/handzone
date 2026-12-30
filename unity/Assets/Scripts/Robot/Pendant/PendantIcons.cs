/*
 *The MIT License (MIT)
 * Copyright (c) 2025 NewMedia Centre - Delft University of Technology
 *
 * Permission is hereby granted, free of charge, to any person obtaining a copy of this software
 * and associated documentation files (the "Software"), to deal in the Software without restriction,
 * including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense,
 * and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so,
 * subject to the following conditions:
 *
 * The above copyright notice and this permission notice shall be included in all copies or substantial
 * portions of the Software.
 *
 * THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED
 * TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL
 * THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,
 * TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
 */

#region

using System.Collections.Generic;
using UnityEngine;

#endregion

/// <summary>
/// The pendant's own app icons, drawn in code from a few lines each (white on transparent, to be tinted). They are
/// HANDZONe's drawings, not Franka's.
/// </summary>
public static class PendantIcons
{
    private const int Pixels = 96;
    private const float LineWidth = 0.075f;
    private static readonly Dictionary<PendantStepKind, Texture2D> Cache = new();

    // Lines as x1, y1, x2, y2 and dots as x, y, radius, all in 0..1 with y up.
    private static (float[] lines, float[] dots) Shape(PendantStepKind kind) => kind switch
    {
        PendantStepKind.MoveJoints => (new[]
        {
            0.14f, 0.24f, 0.26f, 0.52f, 0.26f, 0.52f, 0.42f, 0.64f, 0.42f, 0.64f, 0.56f, 0.46f,
            0.56f, 0.46f, 0.70f, 0.42f, 0.70f, 0.42f, 0.86f, 0.76f
        }, new[] { 0.14f, 0.24f, 0.10f, 0.86f, 0.76f, 0.10f }),
        PendantStepKind.MoveLinear => (new[] { 0.14f, 0.24f, 0.86f, 0.76f }, new[] { 0.14f, 0.24f, 0.10f, 0.86f, 0.76f, 0.10f }),
        PendantStepKind.GripperOpen => (new[]
        {
            0.50f, 0.94f, 0.50f, 0.74f, 0.12f, 0.74f, 0.88f, 0.74f, 0.12f, 0.74f, 0.12f, 0.34f, 0.88f, 0.74f, 0.88f, 0.34f,
            0.42f, 0.22f, 0.20f, 0.22f, 0.20f, 0.22f, 0.29f, 0.31f, 0.20f, 0.22f, 0.29f, 0.13f,
            0.58f, 0.22f, 0.80f, 0.22f, 0.80f, 0.22f, 0.71f, 0.31f, 0.80f, 0.22f, 0.71f, 0.13f
        }, new float[0]),
        PendantStepKind.GripperClose => (new[]
        {
            0.50f, 0.94f, 0.50f, 0.74f, 0.20f, 0.74f, 0.80f, 0.74f, 0.42f, 0.74f, 0.42f, 0.36f, 0.58f, 0.74f, 0.58f, 0.36f,
            0.10f, 0.22f, 0.40f, 0.22f, 0.40f, 0.22f, 0.31f, 0.31f, 0.40f, 0.22f, 0.31f, 0.13f,
            0.90f, 0.22f, 0.60f, 0.22f, 0.60f, 0.22f, 0.69f, 0.31f, 0.60f, 0.22f, 0.69f, 0.13f
        }, new float[0]),
        PendantStepKind.GripperGrasp => (new[]
        {
            0.50f, 0.94f, 0.50f, 0.74f, 0.20f, 0.74f, 0.80f, 0.74f, 0.20f, 0.74f, 0.20f, 0.26f, 0.80f, 0.74f, 0.80f, 0.26f,
            0.34f, 0.18f, 0.66f, 0.18f, 0.34f, 0.50f, 0.66f, 0.50f, 0.34f, 0.18f, 0.34f, 0.50f, 0.66f, 0.18f, 0.66f, 0.50f
        }, new[] { 0.50f, 0.34f, 0.10f }),
        _ => (new[]
        {
            0.22f, 0.90f, 0.78f, 0.90f, 0.22f, 0.10f, 0.78f, 0.10f, 0.28f, 0.90f, 0.72f, 0.10f, 0.72f, 0.90f, 0.28f, 0.10f
        }, new[] { 0.50f, 0.20f, 0.10f })
    };

    public static Texture2D For(PendantStepKind kind)
    {
        if (Cache.TryGetValue(kind, out var texture) && texture != null) return texture;
        var (lines, dots) = Shape(kind);
        texture = new Texture2D(Pixels, Pixels, TextureFormat.RGBA32, true)
        {
            name = $"Pendant icon {kind}", wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave
        };
        var pixels = new Color32[Pixels * Pixels];
        for (var y = 0; y < Pixels; y++)
        for (var x = 0; x < Pixels; x++)
        {
            var p = new Vector2((x + 0.5f) / Pixels, (y + 0.5f) / Pixels);
            var distance = float.MaxValue; // to the nearest edge; negative inside
            for (var i = 0; i + 3 < lines.Length; i += 4)
                distance = Mathf.Min(distance,
                    ToSegment(p, new Vector2(lines[i], lines[i + 1]), new Vector2(lines[i + 2], lines[i + 3])) - LineWidth / 2);
            for (var i = 0; i + 2 < dots.Length; i += 3)
                distance = Mathf.Min(distance, Vector2.Distance(p, new Vector2(dots[i], dots[i + 1])) - dots[i + 2]);
            var alpha = Mathf.Clamp01(0.5f - distance * Pixels);
            pixels[y * Pixels + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255));
        }

        texture.SetPixels32(pixels);
        texture.Apply(true, true);
        Cache[kind] = texture;
        return texture;
    }

    private static float ToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        var t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
        return Vector2.Distance(p, a + ab * t);
    }
}
