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

#endregion

/// <summary>
/// Adds up how far the student has moved the robot with the jog buttons, per joint and per axis of each frame. Only
/// movement that a button causes counts, so a task cannot be met by the arm moving for another reason.
/// Plain numbers in, plain numbers out: no Unity and no robot needed.
/// </summary>
public sealed class LessonTally
{
    public const int Joints = 7;
    public const int Axes = 3;

    private readonly double[] _joints = new double[Joints];
    private readonly double[,] _axes = new double[2, Axes]; // base, tool
    private readonly double[] _bySpeed = new double[101]; // movement of all joints per speed setting [%]
    private double[] _lastQ;
    private double[] _lastPosition;
    private int _lastKey = -1;

    public void Clear()
    {
        Array.Clear(_joints, 0, _joints.Length);
        Array.Clear(_axes, 0, _axes.Length);
        Array.Clear(_bySpeed, 0, _bySpeed.Length);
        Pause();
    }

    /// <summary>Nothing is commanded: the next movement starts a new measurement.</summary>
    public void Pause()
    {
        _lastQ = null;
        _lastPosition = null;
        _lastKey = -1;
    }

    /// <summary>How far joint <paramref name="joint"/> (from 0) has been jogged, both directions added [rad].</summary>
    public double Joint(int joint) => _joints[joint];

    /// <summary>How many joints have been jogged at least this far.</summary>
    public int JointsMoved(double atLeast)
    {
        var count = 0;
        foreach (var moved in _joints)
            if (moved >= atLeast)
                count++;
        return count;
    }

    /// <summary>How far all joints together have been jogged with the speed set from..to [rad].</summary>
    /// <param name="from">0 to 1, included.</param>
    /// <param name="to">0 to 1, included.</param>
    public double MovedAtSpeed(float from, float to)
    {
        var moved = 0.0;
        for (var percent = Percent(from); percent <= Percent(to); percent++) moved += _bySpeed[percent];
        return moved;
    }

    private static int Percent(float speed) => Math.Min(100, Math.Max(0, (int)Math.Round(speed * 100)));

    /// <summary>The joint that is furthest along but not there yet, or -1 when none has been jogged.</summary>
    public int NextJoint(double atLeast)
    {
        var next = -1;
        for (var i = 0; i < Joints; i++)
            if (_joints[i] > 0 && _joints[i] < atLeast && (next < 0 || _joints[i] > _joints[next]))
                next = i;
        return next;
    }

    /// <summary>How far the tool center point has been jogged along x, y or z (0..2) of a frame [m].</summary>
    public double Axis(bool toolFrame, int axis) => _axes[toolFrame ? 1 : 0, axis];

    public void JointJog(int joint, IReadOnlyList<double> q, float speed = 0)
    {
        if (joint < 0 || joint >= Joints || q == null || joint >= q.Count) return;
        if (_lastKey == joint && _lastQ != null)
        {
            var moved = Math.Abs(q[joint] - _lastQ[joint]);
            _joints[joint] += moved;
            _bySpeed[Percent(speed)] += moved;
        }

        _lastKey = joint;
        _lastQ = Copy(q);
        _lastPosition = null;
    }

    public void AxisJog(bool toolFrame, int axis, IReadOnlyList<double> position)
    {
        if (axis < 0 || axis >= Axes || position == null || position.Count < 3)
        {
            Pause(); // a turn (Rx, Ry, Rz) moves no distance that counts
            return;
        }

        var key = 100 + (toolFrame ? 10 : 0) + axis;
        if (_lastKey == key && _lastPosition != null)
        {
            double dx = position[0] - _lastPosition[0], dy = position[1] - _lastPosition[1], dz = position[2] - _lastPosition[2];
            _axes[toolFrame ? 1 : 0, axis] += Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        _lastKey = key;
        _lastPosition = Copy(position);
        _lastQ = null;
    }

    /// <summary>Angle between the direction the gripper points in (tool z) and straight down [rad].</summary>
    public static double Tilt(IReadOnlyList<double> orientation)
    {
        if (orientation == null || orientation.Count != 4) return 0;
        var toolZUp = 1 - 2 * (orientation[0] * orientation[0] + orientation[1] * orientation[1]);
        return Math.Acos(Math.Min(1, Math.Max(-1, -toolZUp)));
    }

    private static double[] Copy(IReadOnlyList<double> values)
    {
        var copy = new double[values.Count];
        for (var i = 0; i < copy.Length; i++) copy[i] = values[i];
        return copy;
    }
}
