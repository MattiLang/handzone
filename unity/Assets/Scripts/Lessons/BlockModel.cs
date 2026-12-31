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

/// <summary>Where the gripper is, in the robot's base frame [m].</summary>
public struct GripperPose
{
    public double[] Tcp;

    /// <summary>The tool frame's axes as unit vectors; the fingers open along Y, and Z points out of the gripper.</summary>
    public double[] X, Y, Z;

    /// <summary>How far the fingers are apart [m].</summary>
    public double Width;
}

/// <summary>
/// A block on the table that the simulator does not know: the fingers push it away, hold it after a good Grasp, and let
/// it fall when they open. It slides and turns, but never tips over, so that the same task always gives the same result.
/// All positions are in the robot's base frame [m]. Without Unity, so it can be tested on its own.
/// </summary>
public sealed class BlockModel
{
    public const double Size = 0.05, TableTop = -0.01;
    private const double Half = Size / 2;

    // The table's edges, as the driver knows them.
    private const double TableMinX = -0.12, TableMaxX = 0.78, TableY = 0.375;

    // The fingertips of the Franka Hand: thickness along X and Y, and how far they reach past the TCP.
    private const double FingerX = 0.0175, FingerY = 0.0152;
    public const double FingerPastTcp = 0.0095;
    private const double HandAboveTcp = 0.045; // the underside of the hand itself

    private const double MostTilt = 0.966, MostTurned = 0.26; // to grasp it: 15 degrees, as a cosine and in radians
    private const double MostOffCentre = 0.02; // along the finger's thickness, to grasp it
    private const double MinDepth = 0.005; // of the fingertips below the block's top, to grasp it
    private const double Loose = 0.003; // wider than the block than this, and it is let go
    private const double PushedAway = 0.02; // from its start, before it counts as pushed
    private const double Drop = 0.005, TakenAway = 0.01; // more than this is not put down well
    private const double Slip = 0.003; // too low by more than this is not either; the arm itself is within about 1 mm
    public const double Exact = 0.003, Middle = 0.01; // to stack it: the height it is let go at, and how far from the middle
    private const double UprightEnough = 0.966; // to let it go: 15 degrees, as a cosine
    private const double SubStep = 0.004, Skin = 0.0002, Gravity = 9.81, TurnSpeed = 3;

    private readonly double _startX, _startY, _startYaw;
    private readonly double _rest; // the centre's height on the table
    private readonly BlockModel _below; // another block, which this one can stand on; null when there is none
    private double _x, _y, _z, _falling; // the speed it falls with [m/s]
    private double[] _held; // from the TCP, along the tool's axes; null when it is not held
    private bool _closing, _opening, _touched;
    private bool _putBack = true; // the gripper may stand there when the block appears
    private double? _dropped; // how high it hung when it was let go
    private double _letGoX, _letGoY;
    private double _slipped, _fell; // the worst since it was put back: picking it up again does not undo it
    private bool _tilted; // the gripper let it go at an angle
    private GripperPose _last;
    private bool _known; // a first gripper pose came in

    /// <param name="table">The height of the table it stands on, when that is not the one in the robot's settings.</param>
    public BlockModel(double x, double y, double yaw = 0, BlockModel below = null, double table = TableTop)
    {
        _z = _rest = table + Half;
        (_startX, _startY) = (_x, _y) = (x, y);
        Yaw = _startYaw = yaw;
        _below = below;
    }

    public double[] Position => new[] { _x, _y, _z };

    /// <summary>Around the vertical, while it is not held [rad].</summary>
    public double Yaw { get; private set; }

    public bool Held => _held != null;

    /// <summary>The fingers pushed it away from where it started.</summary>
    public bool Pushed => _touched && !_putBack && !Held && Distance(_x - _startX, _y - _startY) > PushedAway;

    /// <summary>It was let go too high, and fell.</summary>
    public bool Fell => _fell > Drop;

    /// <summary>How far it fell when it was let go [m].</summary>
    public double TooHigh => _fell;

    /// <summary>It was let go while the gripper did not point down.</summary>
    public bool LetGoTilted => _tilted;

    /// <summary>It was put down, but the gripper took it along when it left.</summary>
    public bool TakenAlong => _dropped <= Drop && !Fell && !Held && Distance(_x - _letGoX, _y - _letGoY) > TakenAway;

    /// <summary>The gripper went on down while the block already stood on something, so it slipped between the fingers.</summary>
    public bool PressedDown => _slipped > Slip;

    /// <summary>How far the gripper went on down while the block already stood on something [m].</summary>
    public double TooLow => _slipped;

    /// <summary>It was held, put down gently, and stayed there.</summary>
    public bool PutDownWell => _dropped != null && !Fell && !Held && !TakenAlong && !PressedDown && !_tilted;

    /// <summary>How far from the middle of the other block it was let go, seen from above [m]; 0 while it was not.</summary>
    public double Beside => _below == null || _dropped == null ? 0 : Distance(_letGoX - _below._x, _letGoY - _below._y);

    /// <summary>It stands on the middle of the other block, and was put down there at the right height.</summary>
    public bool OnTop => _below != null && PutDownWell && _fell <= Exact && Beside <= Middle &&
                         Math.Abs(_z - _below._z - Size) < 0.002;

    public double FromStart => Distance(_x - _startX, _y - _startY);

    /// <summary>
    /// Puts it back where it started. While the gripper is there, it waits until the gripper is out of the way: else the
    /// fingers would be inside it, or take it along.
    /// </summary>
    public void PutBack()
    {
        _held = null;
        _closing = _opening = false;
        _dropped = null;
        _slipped = _fell = 0;
        _tilted = false;
        _putBack = true;
    }

    /// <summary>The fingers are on both sides of it, so a Grasp would hold it.</summary>
    public bool Between
    {
        get
        {
            if (Held) return true;
            if (!_known || -_last.Z[2] < MostTilt) return false;
            var tcp = _last.Tcp;
            if (tcp[2] - FingerPastTcp > _z + Half - MinDepth || tcp[2] + HandAboveTcp < _z + Half) return false;
            var turned = Turned();
            if (Math.Abs(turned) > MostTurned) return false;
            var (alongX, alongY) = Horizontal(_last);
            double dx = _x - tcp[0], dy = _y - tcp[1];
            var wide = Half * (Math.Cos(turned) + Math.Abs(Math.Sin(turned)));
            return Math.Abs(dx * alongX.x + dy * alongX.y) <= MostOffCentre &&
                   Math.Abs(dx * alongY.x + dy * alongY.y) + wide <= _last.Width / 2 + Skin;
        }
    }

    /// <summary>The fingers started to close on it, until its width.</summary>
    public void Close() => _closing = true;

    /// <summary>The fingers started to move further apart than its width.</summary>
    public void Open()
    {
        _closing = false;
        _opening = true;
    }

    /// <summary>The fingers stand still. Held or not, a Grasp is over.</summary>
    /// <param name="grasped">They press on it.</param>
    public void Ended(bool grasped)
    {
        _closing = false;
        if (!grasped || Held || !_known) return;
        _putBack = false;
        _opening = false;
        _falling = 0;
        _dropped = null;
        _held = new double[3];
        for (var i = 0; i < 3; i++)
        {
            var axis = i == 0 ? _last.X : i == 1 ? _last.Y : _last.Z;
            _held[i] = (_x - _last.Tcp[0]) * axis[0] + (_y - _last.Tcp[1]) * axis[1] + (_z - _last.Tcp[2]) * axis[2];
        }
    }

    /// <summary>Moves on by one frame, with the gripper where it is now.</summary>
    public void Step(GripperPose gripper, double seconds)
    {
        var from = _known ? _last : gripper;
        _last = gripper;
        _known = true;

        if (Held)
        {
            _x = Carried(0);
            _y = Carried(1);
            _z = Carried(2);
            Yaw = Math.Atan2(gripper.X[1], gripper.X[0]);
            StandWhileHeld();
            if (!_opening || gripper.Width <= Size + Loose) return;
            _held = null;
            _dropped = _z - Support();
            _fell = Math.Max(_fell, _dropped.Value);
            _tilted |= -_last.Z[2] < UprightEnough;
            (_letGoX, _letGoY) = (_x, _y);
        }

        if (gripper.Width > Size + Loose && !_closing) _opening = false;
        if (_closing)
        {
            var turned = Turned();
            Yaw -= Math.Sign(turned) * Math.Min(Math.Abs(turned), TurnSpeed * seconds);
        }

        // In small steps: a fast gripper must not jump over the block between two frames.
        double moveX = gripper.Tcp[0] - from.Tcp[0], moveY = gripper.Tcp[1] - from.Tcp[1], moveZ = gripper.Tcp[2] - from.Tcp[2];
        var longest = Math.Max(Math.Max(Distance(moveX, moveY), Math.Abs(moveZ)), Math.Abs(gripper.Width - from.Width));
        var steps = Math.Max(1, (int)Math.Ceiling(longest / SubStep));
        for (var i = 1; i <= steps; i++)
        {
            var t = (double)i / steps;
            double x = from.Tcp[0] + moveX * t, y = from.Tcp[1] + moveY * t;
            if (from.Tcp[2] + moveZ * t - FingerPastTcp > _z + Half - Skin) continue; // passes over it
            var width = from.Width + (gripper.Width - from.Width) * t;
            Push(x, y, width, 1);
            Push(x, y, width, -1);
        }

        Fall(seconds);
        if (Math.Abs(_y) > TableY || _x < TableMinX || _x > TableMaxX) _putBack = true; // pushed off the table
        if (_putBack && OutOfTheWay()) StartAgain();
    }

    private double Carried(int i) =>
        _last.Tcp[i] + _held[0] * _last.X[i] + _held[1] * _last.Y[i] + _held[2] * _last.Z[i];

    /// <summary>It cannot go into the table or into the block below: then it slips up between the fingers.</summary>
    private void StandWhileHeld()
    {
        var lowest = _below != null && OverBelow().depth > 0.002 ? _below._z + Size : _rest;
        var slip = lowest - _z;
        if (slip <= 0) return;
        _z = lowest;
        _slipped += slip;
        _held[0] += _last.X[2] * slip;
        _held[1] += _last.Y[2] * slip;
        _held[2] += _last.Z[2] * slip;
    }

    private void Fall(double seconds)
    {
        var support = Support();
        if (_z > support)
        {
            _falling += Gravity * seconds;
            _z = Math.Max(support, _z - _falling * seconds);
        }
        else
        {
            _z = support;
        }

        if (_z <= support) _falling = 0;
        if (_below == null || _z >= _below._z + Size - 0.002) return;
        var (depth, x, y) = OverBelow(); // it fell beside the other block, not into it
        _x += x * depth;
        _y += y * depth;
    }

    /// <summary>The height of its centre on whatever is under it: the other block when its centre is above that, or the table.</summary>
    private double Support() =>
        _below != null && Math.Abs(_x - _below._x) < Half && Math.Abs(_y - _below._y) < Half &&
        _z > _below._z + Size - 0.01
            ? _below._z + Size
            : _rest;

    private (double depth, double x, double y) OverBelow()
    {
        (double x, double y) along = (Math.Cos(_below.Yaw), Math.Sin(_below.Yaw));
        return Overlap(_x, _y, Yaw, _below._x, _below._y, (along, (-along.y, along.x)), Half, Half);
    }

    private void StartAgain()
    {
        (_x, _y, _z) = (_startX, _startY, _rest);
        Yaw = _startYaw;
        _falling = 0;
        _putBack = _touched = _closing = false;
    }

    /// <summary>The gripper is above the block's first place, or beside it: also the space between the fingers counts.</summary>
    private bool OutOfTheWay()
    {
        if (_last.Tcp[2] - FingerPastTcp > _rest + Half) return true;
        var (depth, _, _) = Overlap(_startX, _startY, _startYaw, _last.Tcp[0], _last.Tcp[1], Horizontal(_last), FingerX / 2,
            _last.Width / 2 + FingerY);
        return depth <= Skin;
    }

    /// <summary>One finger pushes the block out of its way, the shortest way.</summary>
    private void Push(double x, double y, double width, int side)
    {
        var axes = Horizontal(_last);
        var alongY = axes.y;
        var out_ = side * (width + FingerY) / 2;
        var (depth, nx, ny) = Overlap(_x, _y, Yaw, x + alongY.x * out_, y + alongY.y * out_, axes, FingerX / 2,
            FingerY / 2);
        if (depth <= Skin) return;
        _x += nx * depth;
        _y += ny * depth;
        _touched = true;
    }

    /// <summary>
    /// How deep a block and another part (of the gripper, or the other block) overlap, seen from above, and the shortest
    /// way out for the block.
    /// </summary>
    private static (double depth, double x, double y) Overlap(double x, double y, double yaw, double partX, double partY,
        ((double x, double y) x, (double x, double y) y) partAxes, double partHalfX, double partHalfY)
    {
        var (alongX, alongY) = partAxes;
        (double x, double y) blockX = (Math.Cos(yaw), Math.Sin(yaw)), blockY = (-blockX.y, blockX.x);
        var (best, bestX, bestY) = (double.PositiveInfinity, 0.0, 0.0);
        foreach (var axis in new[] { alongX, alongY, blockX, blockY })
        {
            var apart = (x - partX) * axis.x + (y - partY) * axis.y;
            var reach = Half * (Math.Abs(Dot(blockX, axis)) + Math.Abs(Dot(blockY, axis))) +
                        partHalfX * Math.Abs(Dot(alongX, axis)) + partHalfY * Math.Abs(Dot(alongY, axis));
            var depth = reach - Math.Abs(apart);
            if (depth <= 0) return (0, 0, 0);
            if (depth >= best) continue;
            var sign = apart < 0 ? -1 : 1;
            (best, bestX, bestY) = (depth, axis.x * sign, axis.y * sign);
        }

        return (best, bestX, bestY);
    }

    /// <summary>How far the block is turned from the fingers, to the nearest side [rad].</summary>
    private double Turned()
    {
        var angle = Yaw - Math.Atan2(_last.X[1], _last.X[0]);
        return angle - Math.Round(angle / (Math.PI / 2)) * (Math.PI / 2);
    }

    /// <summary>The tool's X and Y axes seen from above.</summary>
    private static ((double x, double y) x, (double x, double y) y) Horizontal(GripperPose gripper)
    {
        var length = Distance(gripper.Y[0], gripper.Y[1]);
        if (length < 0.1) return ((1, 0), (0, 1)); // the fingers are above each other: any direction will do
        double x = gripper.Y[0] / length, y = gripper.Y[1] / length;
        return ((y, -x), (x, y));
    }

    private static double Dot((double x, double y) a, (double x, double y) b) => a.x * b.x + a.y * b.y;
    private static double Distance(double x, double y) => Math.Sqrt(x * x + y * y);
}
