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

using System;
using System.Collections.Generic;
using UnityEngine;

#endregion

/// <summary>
/// The shape of a loose cable from its plug to a device, lying on things rather than through them: over the edge of the
/// table it starts on, down to the floor, across it with some slack, and up to the device. Only the look: the cable's
/// reach is checked by <see cref="TetheredDevice"/>. Points are in the robot base frame (z up, m).
/// </summary>
public static class CableRoute
{
    /// <summary>The edge of a table top where the cable goes over it, and the direction out of the table.</summary>
    public readonly struct Edge
    {
        public readonly Vector3 Point, Out;

        public Edge(Vector3 point, Vector3 outward)
        {
            Point = point;
            Out = outward;
        }
    }

    private const float HangGap = 0.045f; // from the table's edge to the cable hanging beside it
    private const float Landing = 0.16f; // from the table's edge to where the cable lies flat on the floor
    private const float BendRadius = 0.11f; // of the turns on the floor
    private const float Slack = 0.08f; // how far it wanders from its line on the floor

    /// <param name="start">Where the cable comes to lie after the plug; it heads for <paramref name="startOut"/>.</param>
    /// <param name="end">Where it enters the device, which it leaves towards <paramref name="endOut"/>.</param>
    /// <param name="startEdge">The edge of the table under the start; null when there is none.</param>
    /// <param name="endEdge">The same for the end; null for a device held up or lying on the floor.</param>
    /// <param name="floor">Height of a cable lying on the floor.</param>
    /// <param name="surface">Height of a cable lying on whatever is below a point.</param>
    /// <param name="points">Receives the cable.</param>
    public static void Build(Vector3 start, Vector3 startOut, Vector3 end, Vector3 endOut, Edge? startEdge, Edge? endEdge,
        float floor, Func<Vector3, float> surface, List<Vector3> points)
    {
        points.Clear();
        points.Add(start);

        Vector3 from, fromOut;
        if (startEdge is { } first)
        {
            Lie(points, start, startOut, first.Point, -first.Out, surface);
            Hang(points, first, floor, false);
            from = Floor(first.Point + first.Out * Landing, floor);
            fromOut = first.Out;
        }
        else
        {
            from = Floor(start, floor);
            fromOut = startOut;
        }

        if (endEdge is { } last)
        {
            Wander(points, from, fromOut, Floor(last.Point + last.Out * Landing, floor), last.Out);
            Hang(points, last, floor, true);
            Lie(points, last.Point, -last.Out, end, endOut, surface);
            return;
        }

        // It leaves the floor before it is under the device and curves up to it.
        var below = Floor(end, floor);
        var back = from - below;
        var direction = back.sqrMagnitude > 1e-6f ? back.normalized : -fromOut;
        var lift = below + direction * Mathf.Min(0.35f, back.magnitude / 2);
        Wander(points, from, fromOut, lift, direction);
        var height = end.z - floor;
        Bezier(points, lift, below + direction * 0.05f, end + (endOut + Vector3.back) * (0.25f * height), end, 14, surface);
    }

    private static Vector3 Floor(Vector3 p, float floor) => new(p.x, p.y, floor);

    /// <summary>Over a table's edge, straight down beside it and bending out onto the floor; or that path back up.</summary>
    private static void Hang(List<Vector3> points, Edge edge, float floor, bool up)
    {
        var height = edge.Point.z - floor;
        var lip = Mathf.Min(0.06f, height * 0.2f);
        var bend = Mathf.Min(0.2f, height * 0.4f);
        var top = edge.Point + edge.Out * HangGap;
        var part = new List<Vector3> { edge.Point };
        Bezier(part, edge.Point, top, top, top + Vector3.back * lip, 8);
        var foot = Floor(top, floor);
        Bezier(part, foot + Vector3.forward * bend, foot + Vector3.forward * (bend * 0.3f), foot + edge.Out * 0.03f,
            Floor(edge.Point + edge.Out * Landing, floor), 10);
        if (up) part.Reverse();
        points.AddRange(part);
    }

    /// <summary>
    /// Across the floor from a, heading aOut, to b, which it reaches from its bOut side: a round bend at both ends, as
    /// far as a loose cable needs to turn, and a little snaking in between.
    /// </summary>
    private static void Wander(List<Vector3> points, Vector3 a, Vector3 aOut, Vector3 b, Vector3 bOut)
    {
        var arrival = new List<Vector3>();
        aOut = Turn(points, ref a, aOut, b);
        bOut = Turn(arrival, ref b, bOut, a);

        var line = b - a;
        var reach = line.magnitude * 0.35f;
        var side = Vector3.Cross(Vector3.forward, line).normalized * Mathf.Min(Slack, line.magnitude * 0.06f);
        const int samples = 40;
        for (var i = 1; i <= samples; i++)
        {
            var t = i / (float)samples;
            var envelope = Mathf.Sin(Mathf.PI * t); // none at the ends, so it runs on smoothly into the bends
            points.Add(Cubic(a, a + aOut * reach, b + bOut * reach, b, t) +
                       side * (envelope * envelope * Mathf.Sin(3 * Mathf.PI * t)));
        }

        arrival.Reverse();
        points.AddRange(arrival);
    }

    /// <summary>
    /// A bend on the floor from a point and heading until it heads for the target; the point moves to the bend's end.
    /// Returns the heading there.
    /// </summary>
    private static Vector3 Turn(List<Vector3> points, ref Vector3 point, Vector3 heading, Vector3 target)
    {
        points.Add(point);
        const float step = 12; // [deg]
        for (var i = 0; i < 25; i++)
        {
            var angle = Vector3.SignedAngle(heading, target - point, Vector3.forward);
            if (Mathf.Abs(angle) <= step) break;
            var turn = step * Mathf.Sign(angle) * Mathf.Deg2Rad;
            heading = heading * Mathf.Cos(turn) + Vector3.Cross(Vector3.forward, heading) * Mathf.Sin(turn);
            point += heading * (BendRadius * step * Mathf.Deg2Rad);
            points.Add(point);
        }

        return heading;
    }

    /// <summary>Across a table top, leaving a towards aOut and arriving at b from its bOut side.</summary>
    private static void Lie(List<Vector3> points, Vector3 a, Vector3 aOut, Vector3 b, Vector3 bOut,
        Func<Vector3, float> surface)
    {
        var reach = Mathf.Clamp((b - a).magnitude * 0.45f, 0.03f, 0.15f);
        Bezier(points, a, a + aOut * reach, b + bOut * reach, b, 16, surface);
    }

    private static void Bezier(List<Vector3> points, Vector3 a, Vector3 b, Vector3 c, Vector3 d, int samples,
        Func<Vector3, float> surface = null)
    {
        for (var i = 1; i <= samples; i++)
        {
            var p = Cubic(a, b, c, d, i / (float)samples);
            if (surface != null) p.z = Mathf.Max(p.z, surface(p));
            points.Add(p);
        }
    }

    private static Vector3 Cubic(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float t)
    {
        var u = 1 - t;
        return u * u * u * a + 3 * u * u * t * b + 3 * u * t * t * c + t * t * t * d;
    }
}
