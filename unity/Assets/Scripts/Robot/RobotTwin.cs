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
using System.Linq;
using Schema.Socket.Robot;
using UnityEngine;

#endregion

/// <summary>
/// Live twin: makes a URDF-built robot follow robot:state from the session.
/// Joints are matched by the names in robot:description (falling back to the order of the
/// movable joints below the base). It also compares the model's TCP with the TCP pose the
/// robot reports, which checks the model, the joint mapping and RobotFrame in one go.
/// </summary>
public class RobotTwin : MonoBehaviour
{
    [Tooltip("The robot's base link: the frame robot:* poses are expressed in.")]
    public Transform baseLink;

    [Tooltip("The link whose pose robot:state reports as the TCP (e.g. fr3_hand_tcp).")]
    public Transform tcp;

    [Tooltip("Prismatic finger joints; each is set to half of robot:state gripperWidth.")]
    public List<UrdfJoint> fingerJoints = new();

    [Tooltip("Log the model-vs-robot TCP difference about every 2 s.")]
    public bool logTcpCheck = true;

    private readonly Dictionary<string, UrdfJoint> _jointsByName = new();
    private List<UrdfJoint> _armJoints = new();
    private SessionClient _session;
    private int _stateCount;

    private void Awake()
    {
        foreach (var joint in GetComponentsInChildren<UrdfJoint>(true))
        {
            joint.Apply();
            if (!string.IsNullOrEmpty(joint.jointName)) _jointsByName[joint.jointName] = joint;
        }

        _armJoints = GetComponentsInChildren<UrdfJoint>(true)
            .Where(j => j.IsMovable && !fingerJoints.Contains(j))
            .ToList();
    }

    private void Start()
    {
        _session = SessionClient.Instance;
        if (_session == null)
        {
            Debug.LogWarning("RobotTwin: no SessionClient in the scene; the twin stays in its zero pose.");
            return;
        }

        _session.OnRobotDescription += HandleDescription;
        _session.OnRobotState += HandleState;
        if (_session.RobotDescription != null) HandleDescription(_session.RobotDescription);
    }

    private void OnDestroy()
    {
        if (_session == null) return;
        _session.OnRobotDescription -= HandleDescription;
        _session.OnRobotState -= HandleState;
    }

    private void HandleDescription(RobotDescriptionOut description)
    {
        if (description.JointNames == null) return;

        var mapped = new List<UrdfJoint>();
        foreach (var name in description.JointNames)
        {
            if (_jointsByName.TryGetValue(name, out var joint))
            {
                mapped.Add(joint);
            }
            else
            {
                Debug.LogWarning($"RobotTwin: robot joint '{name}' is not in the model; using the model's joint order.");
                return;
            }
        }

        _armJoints = mapped;
        Debug.Log($"RobotTwin: following {description.Model} ({mapped.Count} joints matched by name).");
    }

    private void HandleState(RobotStateOut state)
    {
        if (state.Q != null)
        {
            var n = Mathf.Min(state.Q.Count, _armJoints.Count);
            for (var i = 0; i < n; i++) _armJoints[i].SetPosition(state.Q[i]);
        }

        if (state.GripperWidth.HasValue)
            foreach (var finger in fingerJoints)
                finger.SetPosition(state.GripperWidth.Value / 2);

        if (logTcpCheck && ++_stateCount % 50 == 1) LogTcpCheck(state);
    }

    private void LogTcpCheck(RobotStateOut state)
    {
        if (baseLink == null || tcp == null || state.TcpPosition == null || state.TcpPosition.Count < 3) return;

        var modelPosition = RobotFrame.PositionToRobot(baseLink.InverseTransformPoint(tcp.position));
        var dx = modelPosition[0] - state.TcpPosition[0];
        var dy = modelPosition[1] - state.TcpPosition[1];
        var dz = modelPosition[2] - state.TcpPosition[2];
        var positionErrorMm = System.Math.Sqrt(dx * dx + dy * dy + dz * dz) * 1000;

        var angleErrorDeg = double.NaN;
        if (state.TcpOrientation is { Count: 4 })
        {
            var reported = RobotFrame.RotationToUnity(state.TcpOrientation);
            var model = Quaternion.Inverse(baseLink.rotation) * tcp.rotation;
            angleErrorDeg = Quaternion.Angle(reported, model);
        }

        Debug.Log($"RobotTwin TCP check: position error {positionErrorMm:F2} mm, orientation error {angleErrorDeg:F2} deg " +
                  $"(robot tcp [{state.TcpPosition[0]:F4}, {state.TcpPosition[1]:F4}, {state.TcpPosition[2]:F4}])");
    }
}
