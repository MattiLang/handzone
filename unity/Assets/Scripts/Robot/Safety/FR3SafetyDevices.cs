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

/// <summary>
/// Puts the FR3's virtual emergency stop and enabling device in the lab (on the lab prefab's root): the cable
/// connectors X3 (emergency stop) and X4 (enabling device) on the robot base, both devices in a holder on the
/// table on the robot's right side, their cables, and the pendant's <see cref="PendantSafety"/>.
/// TRAINING PROPS, never safety functions. Positions are in the robot base frame (fr3_link0: x forward, y left,
/// z up, m), so everything follows the robot; the robot's right is -y. The FR3 lab prefab is used for every robot
/// of the lab (per-student simulator, rehearsal and real), so the props are there for all of them.
/// </summary>
public class FR3SafetyDevices : MonoBehaviour
{
    [Header("Connectors on the base (robot frame, m)")]
    [Tooltip("X3, the emergency stop's connector: right side of the base (-y), low.")]
    public Vector3 x3Connector = new(-0.03f, -0.10f, 0.05f);

    [Tooltip("X4, the enabling device's connector, a few cm from X3.")]
    public Vector3 x4Connector = new(-0.08f, -0.10f, 0.05f);

    [Header("Holder on the table (robot frame, m)")]
    public Vector3 eStopHome = new(0.10f, -0.30f, 0f);
    public Vector3 enablingHome = new(-0.04f, -0.30f, 0f);

    [Tooltip("Shifts connectors and holder together, e.g. if the right side turns out to be on the other axis " +
             "(robot frame, m).")]
    public Vector3 offset = Vector3.zero;

    [Header("Devices")]
    public float cableLength = 3f;
    public float warnDistance = 2.8f;
    public EnablingDevice.Source enablingInput = EnablingDevice.Source.Trigger;

    [Tooltip("Handle length of the enabling device [m] (placeholder until the real one is measured).")]
    public float enablingHandleLength = 0.25f;

    public EnablingDevice EnablingDevice { get; private set; }
    public EmergencyStopDevice EmergencyStop { get; private set; }

    private void Start()
    {
        var twin = GetComponentInChildren<RobotTwin>(true);
        var robotBase = twin != null && twin.baseLink != null ? twin.baseLink : FindDeep(transform, "fr3_link0");
        var tablet = GetComponentInChildren<PendantTablet>(true);
        if (robotBase == null || tablet == null)
        {
            Debug.LogError("FR3SafetyDevices: needs the robot twin's base link and the pendant in the lab; no props.", this);
            enabled = false;
            return;
        }

        var safety = tablet.GetComponent<PendantSafety>();
        if (safety == null) safety = tablet.gameObject.AddComponent<PendantSafety>();

        var table = GetComponentInChildren<LabTable>(true);
        var surfaces = new LabSurfaces(robotBase, table);
        var tableZ = table != null ? table.topZ : -0.01f;

        var x3 = Anchor(robotBase, "X3 (emergency stop)", x3Connector + offset);
        var x4 = Anchor(robotBase, "X4 (enabling device)", x4Connector + offset);

        var stopHome = eStopHome + offset;
        var enableHome = enablingHome + offset;
        Holder(robotBase, "E-stop holder", stopHome, tableZ, new Vector2(0.10f, 0.10f));
        Holder(robotBase, "Enabling device holder", enableHome, tableZ, new Vector2(0.10f, enablingHandleLength + 0.05f));

        EmergencyStop = Create<EmergencyStopDevice>("Emergency stop (virtual)", robotBase, stopHome, tableZ, 0.0375f,
            Quaternion.identity, x3, surfaces, d => d.Connect(safety));

        // The enabling device lies on its side: handle (local y) along robot x (Unity z), width (local x) up,
        // paddle (local z) facing away from the robot (robot -y, Unity +x).
        EnablingDevice = Create<EnablingDevice>("Enabling device (virtual)", robotBase, enableHome, tableZ, 0.0225f,
            Quaternion.LookRotation(Vector3.right, Vector3.forward), x4, surfaces, d =>
            {
                d.switchInput = enablingInput;
                d.handleLength = enablingHandleLength;
                d.Connect(safety);
            });
    }

    private T Create<T>(string name, Transform robotBase, Vector3 home, float tableZ, float height,
        Quaternion localRotation, Transform anchor, LabSurfaces surfaces, System.Action<T> configure)
        where T : TetheredDevice
    {
        // Built inactive, so the interactables register their colliders only once the shape exists.
        var go = new GameObject(name);
        go.SetActive(false);
        go.transform.SetParent(transform, false);
        go.transform.position = robotBase.TransformPoint(RobotFrame.ToUnity(home.x, home.y, tableZ + height));
        go.transform.rotation = robotBase.rotation * localRotation;
        var device = go.AddComponent<T>();
        device.cableLength = cableLength;
        device.warnDistance = warnDistance;
        configure(device);
        device.Init(anchor, surfaces);
        go.SetActive(true);
        return device;
    }

    private static Transform Anchor(Transform robotBase, string name, Vector3 robotPosition)
    {
        var anchor = new GameObject(name).transform;
        anchor.SetParent(robotBase, false);
        anchor.localPosition = RobotFrame.ToUnity(robotPosition.x, robotPosition.y, robotPosition.z);
        DeviceParts.Part(PrimitiveType.Cylinder, anchor, "Connector", Vector3.zero, new Vector3(0.025f, 0.008f, 0.025f),
            new Color(0.15f, 0.15f, 0.16f), Quaternion.Euler(0, 0, 90));
        return anchor;
    }

    private static void Holder(Transform robotBase, string name, Vector3 home, float tableZ, Vector2 size)
    {
        // A flat tray on the table (visual only), the long side along robot x.
        DeviceParts.Part(PrimitiveType.Cube, robotBase, name,
            RobotFrame.ToUnity(home.x, home.y, tableZ + 0.002f), new Vector3(size.x, 0.004f, size.y),
            new Color(0.12f, 0.12f, 0.13f));
    }

    private static Transform FindDeep(Transform root, string name)
    {
        if (root.name == name) return root;
        foreach (Transform child in root)
        {
            var found = FindDeep(child, name);
            if (found != null) return found;
        }

        return null;
    }
}
