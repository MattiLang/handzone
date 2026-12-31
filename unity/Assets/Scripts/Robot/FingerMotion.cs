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

#endregion

/// <summary>
/// How far the model's gripper is open. The driver does not report the width while a gripper command runs, so without
/// help the fingers jump at the end of it, and do not move at all when the next command follows at once. During a
/// command the fingers therefore move to its target at the gripper's default speed; soon after it, and at any other
/// time, the reported width counts. For display only. Without Unity, so it can be tested on its own.
/// </summary>
public sealed class FingerMotion
{
    private const double Speed = 0.1; // of the width: the driver's default of 0.05 m/s for each finger [m/s]
    private const double Settle = 0.5; // after a command until its end is surely reported (5 times a second) [s]
    private const double Longest = 5; // in case the end of a command is missed [s]

    /// <summary>The width to show [m]; null while the robot has not reported one.</summary>
    public double? Shown { get; private set; }

    private double? _reported;
    private double _target;
    private double _until = double.NegativeInfinity; // the command counts until then

    public void Report(double width) => _reported = width;

    /// <summary>The robot started to move the fingers to this width.</summary>
    public void Start(double target, double now)
    {
        _target = target;
        _until = now + Longest;
    }

    /// <summary>The command ended or was stopped: the fingers stay where they are until the robot reports them.</summary>
    public void End(double now)
    {
        if (now >= _until || Shown == null) return;
        _target = Shown.Value;
        _until = now + Settle;
    }

    /// <summary>Moves on by one frame. True when the shown width changed.</summary>
    public bool Step(double now, double seconds)
    {
        if (_reported == null) return false;
        var before = Shown;
        if (Shown == null || now >= _until) Shown = _reported;
        else Shown = Shown.Value + Math.Clamp(_target - Shown.Value, -Speed * seconds, Speed * seconds);
        return Shown != before;
    }
}
