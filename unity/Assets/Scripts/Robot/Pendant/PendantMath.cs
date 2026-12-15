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
using Schema.Socket.Robot;

#endregion

/// <summary>
/// Frame and step arithmetic for the FR3 pendant, in the robot's own base frame (fr3_link0): positions in m,
/// quaternions [x, y, z, w]. Nothing here uses Unity's axes; RobotFrame converts for display only.
/// </summary>
public static class PendantMath
{
    /// <summary>Rotates a vector by a unit quaternion [x, y, z, w]: v' = q v q*.</summary>
    public static double[] Rotate(IReadOnlyList<double> q, double x, double y, double z)
    {
        double qx = q[0], qy = q[1], qz = q[2], qw = q[3];
        // t = 2 (q_vec × v); v' = v + w t + q_vec × t
        var tx = 2 * (qy * z - qz * y);
        var ty = 2 * (qz * x - qx * z);
        var tz = 2 * (qx * y - qy * x);
        return new[]
        {
            x + qw * tx + (qy * tz - qz * ty),
            y + qw * ty + (qz * tx - qx * tz),
            z + qw * tz + (qx * ty - qy * tx)
        };
    }

    /// <summary>Hamilton product a ⊗ b of quaternions [x, y, z, w].</summary>
    public static double[] Multiply(IReadOnlyList<double> a, IReadOnlyList<double> b)
    {
        double ax = a[0], ay = a[1], az = a[2], aw = a[3];
        double bx = b[0], by = b[1], bz = b[2], bw = b[3];
        return Normalize(new[]
        {
            aw * bx + ax * bw + ay * bz - az * by,
            aw * by - ax * bz + ay * bw + az * bx,
            aw * bz + ax * by - ay * bx + az * bw,
            aw * bw - ax * bx - ay * by - az * bz
        });
    }

    /// <summary>The quaternion [x, y, z, w] for a rotation of angle (rad) about a unit axis.</summary>
    public static double[] AxisAngle(double ax, double ay, double az, double angle)
    {
        var s = Math.Sin(angle / 2);
        return new[] { ax * s, ay * s, az * s, Math.Cos(angle / 2) };
    }

    public static double[] Normalize(double[] q)
    {
        var n = Math.Sqrt(q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3]);
        if (n < 1e-12) return new double[] { 0, 0, 0, 1 };
        for (var i = 0; i < 4; i++) q[i] /= n;
        return q;
    }

    /// <summary>
    /// A twist [vx, vy, vz, wx, wy, wz] given in the tool frame (fr3_hand_tcp) expressed in the base frame, which
    /// robot:jog expects: both the linear and the angular part are rotated by the TCP orientation.
    /// </summary>
    public static List<double> ToolTwistToBase(IReadOnlyList<double> twist, IReadOnlyList<double> tcpOrientation)
    {
        var v = Rotate(tcpOrientation, twist[0], twist[1], twist[2]);
        var w = Rotate(tcpOrientation, twist[3], twist[4], twist[5]);
        return new List<double> { v[0], v[1], v[2], w[0], w[1], w[2] };
    }

    /// <summary>
    /// A straight-line step target from the current TCP pose: translate by (dx, dy, dz) m, or rotate by angle about a
    /// unit axis, both given in the base frame or, when toolFrame is set, in the tool frame.
    /// The rotation is about the TCP point in both cases.
    /// </summary>
    public static RobotTargetIn LinearStep(IReadOnlyList<double> tcpPosition, IReadOnlyList<double> tcpOrientation,
        bool toolFrame, double dx, double dy, double dz, double ax, double ay, double az, double angle)
    {
        var d = toolFrame ? Rotate(tcpOrientation, dx, dy, dz) : new[] { dx, dy, dz };
        var orientation = new List<double>(tcpOrientation);
        if (angle != 0)
        {
            var delta = AxisAngle(ax, ay, az, angle);
            // base frame: R' = ΔR · R; tool frame: R' = R · ΔR
            orientation = new List<double>(toolFrame ? Multiply(tcpOrientation, delta) : Multiply(delta, tcpOrientation));
        }

        return new RobotTargetIn
        {
            Kind = RobotTargetKindEnum.Linear,
            Position = new List<double> { tcpPosition[0] + d[0], tcpPosition[1] + d[1], tcpPosition[2] + d[2] },
            Orientation = orientation
        };
    }

    /// <summary>A joint step target, or null with a reason when the step would leave the joint's range.</summary>
    public static RobotTargetIn JointStep(IReadOnlyList<double> q, int joint, double delta,
        RobotDescriptionOut description, out string refusal)
    {
        refusal = null;
        var goal = new List<double>(q);
        goal[joint] += delta;
        var min = description?.QMin;
        var max = description?.QMax;
        if (min != null && max != null && joint < min.Count && joint < max.Count &&
            (goal[joint] < min[joint] || goal[joint] > max[joint]))
        {
            refusal = $"Joint {joint + 1} would leave its range ({Deg(min[joint]):F0}° to {Deg(max[joint]):F0}°).";
            return null;
        }

        return new RobotTargetIn { Kind = RobotTargetKindEnum.Joints, Q = goal };
    }

    public static double Deg(double rad) => rad * 180.0 / Math.PI;
    public static double Rad(double deg) => deg * Math.PI / 180.0;
}
