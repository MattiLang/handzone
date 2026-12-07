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
/// The single place where poses cross between the robot:* protocol and Unity.
///
/// The protocol uses the robot base frame: right-handed, x forward, y left, z up,
/// metres, quaternions [x, y, z, w]. Unity is left-handed, x right, y up, z forward.
/// These functions express a protocol pose in the base's local Unity frame
/// (x right = -y, y up = z, z forward = x); the base GameObject's transform then
/// places the robot in the scene. Convert here and nowhere else: no axis swaps elsewhere.
/// </summary>
public static class RobotFrame
{
    /// <summary>Robot base frame position [x, y, z] (m) to the base's local Unity position.</summary>
    public static Vector3 ToUnity(double x, double y, double z) =>
        new((float)-y, (float)z, (float)x);

    /// <summary>Robot base frame position (list [x, y, z], m) to the base's local Unity position.</summary>
    public static Vector3 PositionToUnity(IReadOnlyList<double> p) => ToUnity(p[0], p[1], p[2]);

    /// <summary>
    /// Robot base frame quaternion [x, y, z, w] to the base's local Unity rotation.
    /// The axis change is a reflection, so the rotation axis maps as above and the angle changes sign.
    /// </summary>
    public static Quaternion RotationToUnity(IReadOnlyList<double> q) =>
        new((float)q[1], (float)-q[2], (float)-q[0], (float)q[3]);

    /// <summary>
    /// URDF roll-pitch-yaw (rad; fixed axes x, then y, then z, i.e. R = Rz(yaw) Ry(pitch) Rx(roll))
    /// in the robot frame to a Unity rotation.
    /// </summary>
    public static Quaternion RpyToUnity(double roll, double pitch, double yaw)
    {
        double cr = System.Math.Cos(roll / 2), sr = System.Math.Sin(roll / 2);
        double cp = System.Math.Cos(pitch / 2), sp = System.Math.Sin(pitch / 2);
        double cy = System.Math.Cos(yaw / 2), sy = System.Math.Sin(yaw / 2);
        var q = new[]
        {
            sr * cp * cy - cr * sp * sy, // x
            cr * sp * cy + sr * cp * sy, // y
            cr * cp * sy - sr * sp * cy, // z
            cr * cp * cy + sr * sp * sy // w
        };
        return RotationToUnity(q);
    }

    /// <summary>Base-local Unity position to the robot base frame [x, y, z] (m).</summary>
    public static double[] PositionToRobot(Vector3 p) => new double[] { p.z, -p.x, p.y };

    /// <summary>Base-local Unity rotation to the robot base frame quaternion [x, y, z, w].</summary>
    public static double[] RotationToRobot(Quaternion q) => new double[] { -q.z, q.x, -q.y, q.w };
}
