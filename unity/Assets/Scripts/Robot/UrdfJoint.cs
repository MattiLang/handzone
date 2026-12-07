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

using UnityEngine;

#endregion

public enum UrdfJointType
{
    Fixed,
    Revolute,
    Continuous,
    Prismatic
}

/// <summary>
/// One URDF joint, on the GameObject of its child link. Sets the link's local pose from the
/// joint value: pose = origin * motion(value). Origin and axis are stored already converted to
/// Unity by <see cref="RobotFrame"/>; the joint value is in the robot's units (rad or m).
/// Purely kinematic: no physics, so it can follow robot:state exactly.
/// </summary>
[DisallowMultipleComponent]
public class UrdfJoint : MonoBehaviour
{
    public string jointName;
    public UrdfJointType type;

    [Tooltip("Joint origin in the parent link frame (Unity, from the URDF <origin>).")]
    public Vector3 originPosition;
    public Quaternion originRotation = Quaternion.identity;

    [Tooltip("Joint axis in the joint frame (Unity, from the URDF <axis>).")]
    public Vector3 axis = Vector3.up;

    [Tooltip("Limits from the URDF (rad or m); informational, robot:state is applied as received.")]
    public float lower;
    public float upper;

    /// <summary>Current joint value (rad for revolute, m for prismatic).</summary>
    public double Position { get; private set; }

    public bool IsMovable => type != UrdfJointType.Fixed;

    public void SetPosition(double value)
    {
        Position = value;
        Apply();
    }

    public void Apply()
    {
        switch (type)
        {
            case UrdfJointType.Revolute:
            case UrdfJointType.Continuous:
                transform.localPosition = originPosition;
                // The robot->Unity axis change is a reflection: a positive rotation about an axis
                // becomes a negative rotation about the converted axis (see RobotFrame).
                transform.localRotation = originRotation *
                                          Quaternion.AngleAxis(-(float)(Position * Mathf.Rad2Deg), axis);
                break;
            case UrdfJointType.Prismatic:
                transform.localPosition = originPosition + originRotation * (axis * (float)Position);
                transform.localRotation = originRotation;
                break;
            default:
                transform.localPosition = originPosition;
                transform.localRotation = originRotation;
                break;
        }
    }
}
