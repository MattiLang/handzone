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
using System.Globalization;
using System.Linq;
using Schema.Socket.Robot;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using Object = UnityEngine.Object;

#endregion

/// <summary>
/// A see-through copy of the robot arm that shows a joint configuration without moving anything.
/// Built from the twin (or a given model) with every behaviour and collider removed.
/// </summary>
public sealed class GhostArm
{
    public GameObject Root { get; private set; }

    /// <summary>The copy's TCP frame (same name as the twin's TCP).</summary>
    public Transform Tcp { get; private set; }

    private List<UrdfJoint> _arm = new();
    private readonly List<UrdfJoint> _fingers = new();
    private readonly Dictionary<string, UrdfJoint> _jointsByName = new();
    private Renderer[] _renderers = Array.Empty<Renderer>();
    private Material _material;

    /// <summary>A hidden ghost next to the twin, with the twin's pose relative to its parent.</summary>
    public static GhostArm Build(RobotTwin twin, GameObject model, string name, Material material)
    {
        var ghost = new GhostArm();

        // Instantiate under an inactive holder so no component on the copy wakes up before it is stripped.
        var root = new GameObject(name);
        root.SetActive(false);
        root.transform.SetParent(twin.transform.parent, false);
        root.transform.SetLocalPositionAndRotation(twin.transform.localPosition, twin.transform.localRotation);
        root.transform.localScale = twin.transform.localScale;
        ghost.Root = root;

        var copy = Object.Instantiate(model != null ? model : twin.gameObject, root.transform, false);
        copy.name = "Model";
        copy.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
        copy.transform.localScale = Vector3.one;

        // A copy of the twin also copies the table and the ghost tools on it; keep only the arm.
        RemoveWithObject<LabTable>(copy);
        RemoveWithObject<RobotGhostTarget>(copy);
        RemoveWithObject<RobotPosePath>(copy);
        foreach (var c in copy.GetComponentsInChildren<MonoBehaviour>(true))
            if (c is not UrdfJoint) Object.DestroyImmediate(c);
        foreach (var c in copy.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(c);

        foreach (var joint in copy.GetComponentsInChildren<UrdfJoint>(true))
        {
            joint.Apply();
            if (!string.IsNullOrEmpty(joint.jointName)) ghost._jointsByName[joint.jointName] = joint;
            if (joint.type == UrdfJointType.Prismatic && joint.jointName.Contains("finger")) ghost._fingers.Add(joint);
        }

        ghost._arm = copy.GetComponentsInChildren<UrdfJoint>(true)
            .Where(j => j.IsMovable && !ghost._fingers.Contains(j)).ToList();
        ghost.Tcp = copy.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == twin.tcp.name);
        ghost._renderers = copy.GetComponentsInChildren<Renderer>(true);
        foreach (var r in ghost._renderers) r.shadowCastingMode = ShadowCastingMode.Off;
        ghost.SetMaterial(material);
        return ghost;
    }

    // A component on the copy's root is removed alone; elsewhere with its object (e.g. a table and its parts).
    private static void RemoveWithObject<T>(GameObject copy) where T : Component
    {
        foreach (var c in copy.GetComponentsInChildren<T>(true))
            if (c.gameObject == copy) Object.DestroyImmediate(c);
            else Object.DestroyImmediate(c.gameObject);
    }

    /// <summary>Uses the robot's joint order (robot:description jointNames) when every name is in the model.</summary>
    public void MapJoints(IList<string> jointNames)
    {
        if (jointNames == null) return;
        var mapped = new List<UrdfJoint>();
        foreach (var name in jointNames)
        {
            if (!_jointsByName.TryGetValue(name, out var joint)) return; // keep the model's joint order
            mapped.Add(joint);
        }

        _arm = mapped;
    }

    public void SetJoints(IReadOnlyList<double> q) => SetJoints(q, q, 1);

    /// <summary>Joint-space interpolation from one configuration to another (t from 0 to 1).</summary>
    public void SetJoints(IReadOnlyList<double> from, IReadOnlyList<double> to, double t)
    {
        var n = Mathf.Min(_arm.Count, Mathf.Min(from.Count, to.Count));
        for (var i = 0; i < n; i++) _arm[i].SetPosition(from[i] + (to[i] - from[i]) * t);
    }

    public void SetFingers(double? gripperWidth)
    {
        if (!gripperWidth.HasValue) return;
        foreach (var finger in _fingers) finger.SetPosition(gripperWidth.Value / 2);
    }

    public bool Visible
    {
        get => Root != null && Root.activeSelf;
        set
        {
            if (Root != null && Root.activeSelf != value) Root.SetActive(value);
        }
    }

    public void SetMaterial(Material material)
    {
        if (material == _material) return;
        _material = material;
        foreach (var r in _renderers)
        {
            if (r == null) continue;
            var materials = new Material[r.sharedMaterials.Length];
            for (var i = 0; i < materials.Length; i++) materials[i] = material;
            r.sharedMaterials = materials;
        }
    }

    /// <summary>
    /// TCP positions along a planned motion, interpolating in joint space between consecutive
    /// configurations as the arm moves. Leaves the arm at the last configuration.
    /// </summary>
    public List<Vector3> TcpPath(IReadOnlyList<double> startQ, IReadOnlyList<List<double>> waypoints)
    {
        var points = new List<Vector3>();
        if (Tcp == null || waypoints == null || waypoints.Count == 0) return points;
        IReadOnlyList<double> previous = startQ;
        var steps = Mathf.Clamp(400 / waypoints.Count, 1, 16);
        foreach (var waypoint in waypoints)
        {
            for (var s = 1; s <= steps; s++)
            {
                SetJoints(previous, waypoint, (double)s / steps);
                points.Add(Tcp.position);
            }

            previous = waypoint;
        }

        return points;
    }

    public void Destroy()
    {
        if (Root != null) Object.Destroy(Root);
        Root = null;
    }
}

/// <summary>Shared pieces for the ghost target and the pose path: handles, materials, lines, formatting.</summary>
public static class GhostParts
{
    /// <summary>A physical robot, or a rehearsal (simulated under the physical settings), which is treated the same.</summary>
    public static bool IsPhysical(RobotDescriptionOut description) =>
        description != null && (description.SessionKind == RobotSessionKindEnum.Physical || IsRehearsal(description));

    public static bool IsRehearsal(RobotDescriptionOut description) => description?.Rehearsal == true;

    /// <summary>Session kind for logs: Simulated, Physical or Rehearsal.</summary>
    public static string SessionLabel(RobotDescriptionOut description) =>
        description == null ? "-" : IsRehearsal(description) ? "Rehearsal" : description.SessionKind.ToString();

    /// <summary>No robot:state for this long counts as a lost connection (state arrives at about 25 Hz).</summary>
    public const float StaleStateSeconds = 0.3f;

    /// <summary>
    /// The screen-space debug panels (with their Stop buttons) are hidden as soon as the enabling device is held and
    /// pressed, and while a pendant jog is held or the robot jogs: a mouse click in the Game view, invisible in the
    /// headset, must not stop a jog. Also while the pendant tablet is in a hand or in Pendant view, so the student
    /// sees the tablet and the robot, not the panels.
    /// </summary>
    public static bool HideDebugPanels(SessionClient session) =>
        EnablingDevice.PressedCount > 0 || PendantJogger.HoldingCount > 0 || PendantView.HidingCount > 0 ||
        session?.RobotState?.Mode == "jogging";

    /// <summary>
    /// Why the robot or the connection blocks Execute right now; null when it may run. These are
    /// interface checks, not safety functions: the hand-held stop device in the lab is the primary safety.
    /// </summary>
    public static string ExecuteBlocker(SessionClient session)
    {
        var state = session?.RobotState;
        if (state == null) return "Waiting for the robot.";
        if (Time.unscaledTime - session.RobotStateTime > StaleStateSeconds)
            return $"Connection lost: no robot state for {Time.unscaledTime - session.RobotStateTime:F1} s.";
        if (state.Mode == "error")
            return "Robot error, needs recovery by a teacher" + (string.IsNullOrEmpty(state.Error) ? "." : $": {state.Error}");
        return null;
    }

    /// <summary>Fraction of the robot's own limits a move runs at: speed × the session's maxDynamicsFactor.</summary>
    public static double EffectiveSpeed(RobotDescriptionOut description, float speed) =>
        speed * (description?.MaxDynamicsFactor ?? 0);

    private static GUIStyle _warningStyle;

    /// <summary>Panel lines shown on every robot panel: PHYSICAL banner, robot mode and error, what blocks Execute.</summary>
    public static void SafetyLines(SessionClient session, float speed)
    {
        _warningStyle ??= new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, normal = { textColor = new Color(1f, 0.35f, 0.3f) } };
        var state = session?.RobotState;
        var description = session?.RobotDescription;
        if (IsPhysical(description))
        {
            GUILayout.Label($"PHYSICAL ROBOT: {EffectiveSpeed(description, speed):P0} of the FR3's limits " +
                            $"(speed {speed:P0} × robot maximum {description.MaxDynamicsFactor:P0}).", _warningStyle);
            if (IsRehearsal(description))
                GUILayout.Label("REHEARSAL: simulated under the physical settings, no robot moves.", _warningStyle);
            GUILayout.Label("Keep the hand-held stop device in someone's hand. Stop here is a controlled stop, not an emergency stop.");
        }

        if (state == null) return;
        GUILayout.Label($"Robot: {state.Mode}" + (string.IsNullOrEmpty(state.Error) ? "" : $", {state.Error}"));
        var blocker = ExecuteBlocker(session);
        if (blocker != null) GUILayout.Label(blocker, _warningStyle);
    }

    /// <summary>
    /// A grabbable TCP handle: a sphere with the TCP axes (robot x red, y green, z blue, in Unity
    /// coordinates via <see cref="RobotFrame"/>). Moved in VR by grabbing, or in the Scene view.
    /// </summary>
    public static Transform CreateHandle(Transform parent, string name, float size, Color colour)
    {
        var root = new GameObject(name);
        root.transform.SetParent(parent, false);

        var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Object.DestroyImmediate(sphere.GetComponent<Collider>());
        sphere.name = "Sphere";
        sphere.transform.SetParent(root.transform, false);
        sphere.transform.localScale = Vector3.one * size;
        sphere.GetComponent<Renderer>().sharedMaterial = TransparentMaterial(colour);

        var axisLength = size * 8 / 3;
        Axis(root.transform, RobotFrame.ToUnity(1, 0, 0), new Color(0.9f, 0.2f, 0.2f), axisLength);
        Axis(root.transform, RobotFrame.ToUnity(0, 1, 0), new Color(0.2f, 0.8f, 0.2f), axisLength);
        Axis(root.transform, RobotFrame.ToUnity(0, 0, 1), new Color(0.2f, 0.4f, 1f), axisLength);

        var grabCollider = root.AddComponent<SphereCollider>();
        grabCollider.radius = size * 5 / 3;
        var body = root.AddComponent<Rigidbody>();
        body.isKinematic = true;
        body.useGravity = false;
        var grab = root.AddComponent<XRGrabInteractable>();
        grab.movementType = XRBaseInteractable.MovementType.Kinematic;
        grab.throwOnDetach = false;
        grab.useDynamicAttach = true;
        return root.transform;
    }

    private static void Axis(Transform parent, Vector3 direction, Color colour, float length)
    {
        var axis = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Object.DestroyImmediate(axis.GetComponent<Collider>());
        axis.transform.SetParent(parent, false);
        axis.transform.localPosition = direction * (length / 2);
        axis.transform.localRotation = Quaternion.FromToRotation(Vector3.forward, direction);
        axis.transform.localScale = new Vector3(length / 20, length / 20, length);
        axis.GetComponent<Renderer>().sharedMaterial = TransparentMaterial(colour);
    }

    public static LineRenderer CreateLine(Transform parent, string name, Color colour, float width)
    {
        var lineObject = new GameObject(name);
        lineObject.transform.SetParent(parent, false);
        var line = lineObject.AddComponent<LineRenderer>();
        line.useWorldSpace = true;
        line.widthMultiplier = width;
        line.sharedMaterial = TransparentMaterial(colour);
        line.shadowCastingMode = ShadowCastingMode.Off;
        line.positionCount = 0;
        return line;
    }

    public static Material TransparentMaterial(Color colour)
    {
        var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        var material = new Material(shader) { hideFlags = HideFlags.DontSave };
        material.SetFloat("_Surface", 1); // transparent
        material.SetFloat("_Blend", 0); // alpha
        material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
        material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
        material.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
        material.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
        material.SetFloat("_ZWrite", 0);
        material.SetOverrideTag("RenderType", "Transparent");
        material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        material.renderQueue = (int)RenderQueue.Transparent;
        material.color = colour;
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", colour);
        return material;
    }

    /// <summary>A pose relative to the robot base link, as position [x,y,z] and quaternion [x,y,z,w] in the robot frame.</summary>
    public static (List<double> position, List<double> orientation) ToRobot(Transform baseLink, Pose pose)
    {
        var localPosition = baseLink.InverseTransformPoint(pose.position);
        var localRotation = Quaternion.Inverse(baseLink.rotation) * pose.rotation;
        return (new List<double>(RobotFrame.PositionToRobot(localPosition)),
            new List<double>(RobotFrame.RotationToRobot(localRotation)));
    }

    public static double MaxAbsDifference(IReadOnlyList<double> a, IReadOnlyList<double> b)
    {
        if (a == null || b == null || a.Count != b.Count) return double.PositiveInfinity;
        double max = 0;
        for (var i = 0; i < a.Count; i++) max = Math.Max(max, Math.Abs(a[i] - b[i]));
        return max;
    }

    /// <summary>The joint that turns furthest from one configuration to the next (index, rad).</summary>
    public static (int joint, double swing) LargestSwing(IReadOnlyList<double> from, IReadOnlyList<double> to)
    {
        var joint = -1;
        var swing = 0.0;
        for (var i = 0; i < Math.Min(from.Count, to.Count); i++)
        {
            var d = Math.Abs(to[i] - from[i]);
            if (d > swing) (joint, swing) = (i, d);
        }

        return (joint, swing);
    }

    public static string Join(IEnumerable<double> values, string format) =>
        values == null ? "" : string.Join(", ", values.Select(v => v.ToString(format, CultureInfo.InvariantCulture)));
}
