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
/// connectors X3 (emergency stop) and X4 (enabling device) on the robot base, a side table beside the robot table
/// (by default on the robot's left, under the pendant) with both devices on it (also where they return to), their
/// cables routed under the tables, and the pendant's <see cref="PendantSafety"/>.
/// TRAINING PROPS, never safety functions. Positions are in the robot base frame (fr3_link0: x forward, y left,
/// z up, m), so everything follows the robot; the robot's right is -y. The FR3 lab prefab is used for every robot
/// of the lab (per-student simulator, rehearsal and real), so the props are there for all of them.
/// </summary>
public class FR3SafetyDevices : MonoBehaviour
{
    [Header("Sockets on the base (robot frame, m), from the base mesh and the manual's Figure 7.16")]
    [Tooltip("X3 (emergency stop): the M12 socket's face on the base's LEFT side (+y), next to X1.")]
    public Vector3 x3Connector = new(-0.0257f, 0.0766f, 0.0360f);

    [Tooltip("Direction the X3 plug sticks out of the base.")]
    public Vector3 x3Out = new(0, 1, 0);

    [Tooltip("X4 (enabling device): the lower M12 socket's face on the base's RIGHT side (-y), next to X5. " +
             "The other round socket on that side is at z 0.064.")]
    public Vector3 x4Connector = new(-0.0255f, -0.0766f, 0.0336f);

    [Tooltip("Direction the X4 plug sticks out of the base.")]
    public Vector3 x4Out = new(0, -1, 0);

    [Tooltip("Shifts both sockets (robot frame, m).")]
    public Vector3 connectorOffset = Vector3.zero;

    [Header("Side table with the pendant and the devices (robot frame, m)")]
    [Tooltip("Centre of the side table (robot x, y). Default: beside the robot table on the robot's left (+y), " +
             "under the pendant, with the devices on its far side, about 1.2 m from the base (the FR3 reaches " +
             "about 0.85 m).")]
    public Vector2 sideTableCentre = new(0.70f, 0.80f);

    [Tooltip("Side table size: along robot x, along robot y.")]
    public Vector2 sideTableSize = new(0.6f, 0.8f);

    [Tooltip("Top above the floor; 0 or less: the same height as the lab table.")]
    public float sideTableHeight;

    [Tooltip("Moves the side table and the devices on it (robot frame, m), e.g. to match the lab.")]
    public Vector3 sideTableOffset = Vector3.zero;

    [Tooltip("E-stop on the side table: offset from its centre (robot x, y).")]
    public Vector2 eStopOnTable = new(-0.15f, 0.27f);

    [Tooltip("Enabling device on the side table: offset from its centre (robot x, y). It lies flat, its handle " +
             "pointing towards the front of the robot (+x), where students stand.")]
    public Vector2 enablingOnTable = new(0.10f, 0.28f);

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

        var x3 = Plug(robotBase, "X3 plug (emergency stop)", x3Connector + connectorOffset, x3Out);
        var x4 = Plug(robotBase, "X4 plug (enabling device)", x4Connector + connectorOffset, x4Out);

        // The side table: its top is where the devices start, return to and (also) land when dropped.
        var height = sideTableHeight > 0 ? sideTableHeight : table != null ? table.heightAboveFloor : 0.755f;
        var topZ = surfaces.FloorZ + height + sideTableOffset.z;
        var centre = sideTableCentre + new Vector2(sideTableOffset.x, sideTableOffset.y);
        SideTable(robotBase, centre, sideTableSize, topZ, surfaces.FloorZ);
        surfaces.AddTop(centre.x - sideTableSize.x / 2, centre.x + sideTableSize.x / 2,
            centre.y - sideTableSize.y / 2, centre.y + sideTableSize.y / 2, topZ);

        // The e-stop stands upright, mushroom up.
        var stopHome = centre + eStopOnTable;
        EmergencyStop = Create<EmergencyStopDevice>("Emergency stop (virtual)", robotBase, stopHome, topZ, 0.0375f,
            Quaternion.identity, x3, surfaces, d => d.Connect(safety));

        // The enabling device lies flat, paddle (local z) up, handle (local y) along robot x with its grip end and
        // cable (local -y) towards the front of the robot (Unity +z), where students stand.
        var enableHome = centre + enablingOnTable;
        EnablingDevice = Create<EnablingDevice>("Enabling device (virtual)", robotBase, enableHome, topZ, 0.025f,
            Quaternion.LookRotation(Vector3.up, Vector3.back), x4, surfaces, d =>
            {
                d.switchInput = enablingInput;
                d.handleLength = enablingHandleLength;
                d.Connect(safety);
            });
    }

    private T Create<T>(string name, Transform robotBase, Vector2 home, float tableZ, float height,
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

    /// <summary>
    /// An M12 cable plug in a socket on the base: a knurled nut against the socket face and the plug body, along
    /// <paramref name="robotOut"/>. Returns the plug's back end, where the cable leaves (its forward is outward).
    /// </summary>
    private static Transform Plug(Transform robotBase, string name, Vector3 socketFace, Vector3 robotOut)
    {
        var plug = new GameObject(name).transform;
        plug.SetParent(robotBase, false);
        plug.localPosition = RobotFrame.ToUnity(socketFace.x, socketFace.y, socketFace.z);
        var outward = RobotFrame.ToUnity(robotOut.x, robotOut.y, robotOut.z).normalized;
        if (outward == Vector3.zero) outward = Vector3.right;
        plug.localRotation = Quaternion.LookRotation(outward, Mathf.Abs(outward.y) > 0.9f ? Vector3.forward : Vector3.up);

        // A cylinder's axis is its local y, 2 units long: turn it onto the plug's z and scale y by half the length.
        var along = Quaternion.Euler(90, 0, 0);
        const float nutLength = 0.012f, bodyLength = 0.030f;
        DeviceParts.Part(PrimitiveType.Cylinder, plug, "Nut", new Vector3(0, 0, nutLength / 2),
            new Vector3(0.017f, nutLength / 2, 0.017f), new Color(0.62f, 0.63f, 0.65f), along);
        DeviceParts.Part(PrimitiveType.Cylinder, plug, "Body", new Vector3(0, 0, nutLength + bodyLength / 2),
            new Vector3(0.014f, bodyLength / 2, 0.014f), new Color(0.08f, 0.08f, 0.09f), along);

        var end = new GameObject("Cable end").transform;
        end.SetParent(plug, false);
        end.localPosition = new Vector3(0, 0, nutLength + bodyLength);
        return end;
    }

    /// <summary>
    /// A plain side table (visual only, no colliders: dropped devices land on it through <see cref="LabSurfaces"/>).
    /// Centre and size in robot x, y; heights in robot z.
    /// </summary>
    private static void SideTable(Transform robotBase, Vector2 centre, Vector2 size, float topZ, float floorZ)
    {
        var root = new GameObject("Side table (safety devices)").transform;
        root.SetParent(robotBase, false);
        const float thickness = 0.025f, leg = 0.035f;
        var top = new Color(0.30f, 0.30f, 0.32f);
        var frame = new Color(0.65f, 0.65f, 0.68f);
        // Robot x, y, z extents are Unity z, x, y.
        DeviceParts.Part(PrimitiveType.Cube, root, "Top", RobotFrame.ToUnity(centre.x, centre.y, topZ - thickness / 2),
            new Vector3(size.y, thickness, size.x), top);
        var legLength = topZ - thickness - floorZ;
        if (legLength <= 0) return;
        foreach (var sx in new[] { -1, 1 })
        foreach (var sy in new[] { -1, 1 })
            DeviceParts.Part(PrimitiveType.Cube, root, "Leg",
                RobotFrame.ToUnity(centre.x + sx * (size.x - leg) / 2, centre.y + sy * (size.y - leg) / 2,
                    floorZ + legLength / 2),
                new Vector3(leg, legLength, leg), frame);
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
