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
using System.Linq;
using Schema.Socket.Robot;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

#endregion

/// <summary>
/// Ghost target with preview and Execute. The student moves a target handle (the TCP goal); the
/// robot plans it with robot:preview (nothing moves) and a transparent ghost arm shows the planned
/// final configuration, or turns red with the reason it is refused. Execute sends robot:move and the
/// live twin follows. Poses go to the robot in its base frame, converted by <see cref="RobotFrame"/>.
/// The server only lets the participant in control preview or move (anyone while nobody holds the pendant).
/// </summary>
public class RobotGhostTarget : MonoBehaviour
{
    public enum MotionKind
    {
        /// <summary>Joint motion to an IK configuration (executed as the previewed joints).</summary>
        Pose,
        /// <summary>Straight TCP line from the current pose.</summary>
        Linear
    }

    public enum Status
    {
        WaitingForRobot,
        NotOffered,
        Planning,
        Ready,
        Refused,
        Moving
    }

    [Header("Robot")]
    [Tooltip("The live twin; its base link and TCP define the frames.")]
    public RobotTwin twin;

    [Tooltip("Model for the ghost arm (e.g. Robots/FR3/FR3.prefab). Empty: a copy of the twin.")]
    public GameObject ghostModel;

    [Header("Target")]
    [Tooltip("The TCP goal the student moves. Empty: a grabbable handle is made at the robot's TCP.")]
    public Transform handle;

    public MotionKind motion = MotionKind.Pose;

    [Tooltip("Fraction of the session's maximum dynamics.")]
    [Range(0.05f, 1f)] public float speed = 0.5f;

    [Tooltip("Minimum time between previews (each runs IK and path checks in the driver).")]
    public float previewInterval = 0.2f;

    [Header("Look")]
    public Material ghostMaterial;
    public Material refusedMaterial;
    public Color ghostColour = new(0.3f, 0.75f, 1f, 0.35f);
    public Color refusedColour = new(1f, 0.15f, 0.1f, 0.45f);
    [Tooltip("Draw the planned TCP path.")]
    public bool drawPath = true;

    [Tooltip("On-screen panel with the status and Execute / Stop buttons, for testing without a VR UI.")]
    public bool showDebugPanel = true;

    public Status CurrentStatus { get; private set; } = Status.WaitingForRobot;
    public string Message { get; private set; } = "Waiting for the robot.";
    public event Action<Status, string> OnStatusChanged;

    /// <summary>Execute is possible: the shown preview is current and was accepted.</summary>
    public bool CanExecute => CurrentStatus == Status.Ready && _preview != null && !HandleMovedSince(_previewHandle);

    private const double SameJointsTolerance = 1e-3; // rad
    private const float HandleMoveTolerance = 0.0005f; // m
    private const float HandleTurnTolerance = 0.2f; // deg
    private const float ConfirmWindow = 5f; // s

    private SessionClient _session;
    private GameObject _ghostRoot;
    private List<UrdfJoint> _ghostArm = new();
    private readonly List<UrdfJoint> _ghostFingers = new();
    private readonly Dictionary<string, UrdfJoint> _ghostJointsByName = new();
    private Transform _ghostTcp;
    private Renderer[] _ghostRenderers = Array.Empty<Renderer>();
    private LineRenderer _path;
    private bool _handlePlaced;

    private bool _inFlight;
    private float _lastSendTime = -100;
    private bool _forcePreview;

    // The last accepted preview, and what it was planned for
    private RobotResultOut _preview;
    private RobotTargetIn _previewTarget;
    private Pose _previewHandle;
    private List<double> _previewStartQ;

    private string _activeMoveId;
    private bool _sendingMove;
    private float _confirmUntil;

    private void Start()
    {
        _session = SessionClient.Instance;
        if (twin == null) twin = FindFirstObjectByType<RobotTwin>();
        if (_session == null || twin == null || twin.baseLink == null || twin.tcp == null)
        {
            Debug.LogWarning("RobotGhostTarget: needs a SessionClient and a RobotTwin with base link and TCP; disabled.");
            enabled = false;
            return;
        }

        BuildGhost();
        if (handle == null) handle = CreateHandle();
        handle.gameObject.SetActive(false);
        _handleRenderers = handle.GetComponentsInChildren<Renderer>(true);
        _handleMaterials = _handleRenderers.Select(r => r.sharedMaterials).ToArray();

        _session.OnRobotDescription += HandleDescription;
        _session.OnRobotResult += HandleResult;
        if (_session.RobotDescription != null) HandleDescription(_session.RobotDescription);
    }

    private void OnDestroy()
    {
        if (_session == null) return;
        _session.OnRobotDescription -= HandleDescription;
        _session.OnRobotResult -= HandleResult;
    }

    private void Update()
    {
        var description = _session.RobotDescription;
        var state = _session.RobotState;
        if (description == null || state?.Q == null)
        {
            SetGhostVisible(false);
            SetStatus(Status.WaitingForRobot, "Waiting for the robot.");
            return;
        }

        if (!IsOffered(description))
        {
            SetGhostVisible(false);
            SetStatus(Status.NotOffered, $"This robot does not offer {motion.ToString().ToLower()} targets with preview.");
            return;
        }

        if (!_handlePlaced) ResetTarget();
        SetFingers(state.GripperWidth);

        // While a move runs the preview would be planned from a moving start; wait for the result.
        if (_activeMoveId != null || _sendingMove) return;

        // Plan again when the target moved, or when the arm moved since the last plan (it starts from the current q).
        var targetMoved = HandleMovedSince(_previewHandle);
        var robotMoved = _previewStartQ != null && MaxAbsDifference(state.Q, _previewStartQ) > SameJointsTolerance;
        var wanted = _forcePreview || targetMoved || robotMoved;
        if (!wanted || IsMoving(state)) return;

        if (CurrentStatus != Status.Planning) SetStatus(Status.Planning, "Planning...");
        if (!_inFlight && Time.time - _lastSendTime >= previewInterval) SendPreview(state);
    }

    // ---------------------------------------------------------------- preview

    private async void SendPreview(RobotStateOut state)
    {
        _inFlight = true;
        _forcePreview = false;
        _lastSendTime = Time.time;
        var handlePose = HandlePose();
        var startQ = new List<double>(state.Q);
        var target = BuildTarget(handlePose);

        var ack = await _session.PreviewRobot(target);
        _inFlight = false;
        if (this == null) return;

        if (!ack.Ok)
        {
            // Refused by the server itself, e.g. another participant has control
            Refuse(ack.Error, handlePose, startQ);
            return;
        }

        var result = ack.Result;
        if (result.Status == RobotResultStatusEnum.Succeeded && result.QGoal != null)
        {
            _preview = result;
            _previewTarget = target;
            _previewHandle = handlePose;
            _previewStartQ = startQ;
            SetHandleRefused(false);
            ShowPlan(startQ, result);
            // If the handle moved meanwhile, Update sends the next preview and keeps Execute disabled.
            if (!HandleMovedSince(handlePose)) SetStatus(Status.Ready, ReadyMessage(startQ, result.QGoal));
        }
        else
        {
            // The exact request, to reproduce a refusal on the driver side
            Debug.Log($"RobotGhostTarget preview refused ({result.Code}): {target.Kind} " +
                      $"position=[{Join(target.Position, "F4")}] orientation=[{Join(target.Orientation, "F4")}] " +
                      $"from q=[{Join(startQ, "F4")}]");
            Refuse(Describe(result), handlePose, startQ);
        }
    }

    /// <summary>Above this a single joint swings far (e.g. a wrist flip); the path may sweep wide.</summary>
    private const double LargeSwing = 1.5;

    /// <summary>"Ready", with a warning when one joint has to turn far to reach the goal.</summary>
    private static string ReadyMessage(List<double> startQ, List<double> qGoal)
    {
        var joint = -1;
        var swing = 0.0;
        for (var i = 0; i < Math.Min(startQ.Count, qGoal.Count); i++)
        {
            var d = Math.Abs(qGoal[i] - startQ[i]);
            if (d > swing) { swing = d; joint = i; }
        }

        return swing > LargeSwing
            ? $"Ready, but joint {joint + 1} turns {swing * Mathf.Rad2Deg:F0}°: check the path before executing. " +
              "Turning the target less avoids it."
            : "Ready to execute.";
    }

    private static string Join(IEnumerable<double> values, string format) =>
        values == null ? "" : string.Join(", ", values.Select(v => v.ToString(format, System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>A refused target has no configuration to show: hide the ghost arm and turn the handle red.</summary>
    private void Refuse(string message, Pose handlePose, List<double> startQ)
    {
        _preview = null;
        _previewHandle = handlePose;
        _previewStartQ = startQ;
        SetGhostVisible(false);
        SetHandleRefused(true);
        SetStatus(Status.Refused, message);
    }

    private Renderer[] _handleRenderers = Array.Empty<Renderer>();
    private Material[][] _handleMaterials = Array.Empty<Material[]>();

    private void SetHandleRefused(bool refused)
    {
        for (var i = 0; i < _handleRenderers.Length; i++)
        {
            if (_handleRenderers[i] == null) continue;
            _handleRenderers[i].sharedMaterials = refused
                ? Enumerable.Repeat(refusedMaterial, _handleMaterials[i].Length).ToArray()
                : _handleMaterials[i];
        }
    }

    private RobotTargetIn BuildTarget(Pose handlePose)
    {
        var baseLink = twin.baseLink;
        var localPosition = baseLink.InverseTransformPoint(handlePose.position);
        var localRotation = Quaternion.Inverse(baseLink.rotation) * handlePose.rotation;
        return new RobotTargetIn
        {
            Kind = motion == MotionKind.Linear ? RobotTargetKindEnum.Linear : RobotTargetKindEnum.Pose,
            Position = new List<double>(RobotFrame.PositionToRobot(localPosition)),
            Orientation = new List<double>(RobotFrame.RotationToRobot(localRotation))
        };
    }

    // ---------------------------------------------------------------- execute and stop

    /// <summary>Moves the robot to the shown preview. On a physical robot it needs a second press to confirm.</summary>
    [ContextMenu("Execute")]
    public async void Execute()
    {
        if (!CanExecute)
        {
            Debug.Log($"RobotGhostTarget: nothing to execute ({CurrentStatus}: {Message})");
            return;
        }

        var state = _session.RobotState;
        if (_session.RobotDescription.SessionKind == RobotSessionKindEnum.Physical && Time.time > _confirmUntil)
        {
            _confirmUntil = Time.time + ConfirmWindow;
            SetStatus(Status.Ready, $"PHYSICAL robot: press Execute again within {ConfirmWindow:F0} s to move it.");
            return;
        }

        _confirmUntil = 0;

        RobotTargetIn target;
        if (motion == MotionKind.Pose)
        {
            // A pose is solved again at move time; sending the previewed joints guarantees the shown configuration.
            target = new RobotTargetIn { Kind = RobotTargetKindEnum.Joints, Q = new List<double>(_preview.QGoal) };
        }
        else
        {
            // A line starts at the current pose: only valid while the arm is where the preview started.
            if (MaxAbsDifference(state.Q, _previewStartQ) > SameJointsTolerance)
            {
                _forcePreview = true;
                SetStatus(Status.Planning, "The robot moved since the preview; planning again.");
                return;
            }

            target = _previewTarget;
        }

        var expectedGoal = _preview.QGoal;
        Debug.Log($"RobotGhostTarget execute: {target.Kind} from q=[{Join(state.Q, "F4")}] " +
                  $"to qGoal=[{Join(expectedGoal, "F4")}] speed {speed:F2}");
        _sendingMove = true;
        SetStatus(Status.Moving, "Sending the move...");
        var ack = await _session.MoveRobot(target, speed);
        _sendingMove = false;
        if (this == null) return;

        // A refused move turns the ghost red; moving the target or Reset plans again.
        if (!ack.Ok)
        {
            Refuse(ack.Error, _previewHandle, _previewStartQ);
            return;
        }

        var result = ack.Result;
        if (result.Status == RobotResultStatusEnum.Rejected)
        {
            Refuse(Describe(result), _previewHandle, _previewStartQ);
            return;
        }

        if (result.QGoal != null && MaxAbsDifference(result.QGoal, expectedGoal) > SameJointsTolerance)
            Debug.LogWarning("RobotGhostTarget: the robot's goal differs from the previewed configuration " +
                             $"(max {MaxAbsDifference(result.QGoal, expectedGoal):F4} rad).");

        _activeMoveId = result.Id;
        if (result.Status == RobotResultStatusEnum.Accepted)
            SetStatus(Status.Moving, "Moving...");
        else
            HandleResult(result); // the acknowledgement already carried the final result
    }

    /// <summary>Controlled stop (robot:stop), allowed for everyone. Not an emergency stop.</summary>
    [ContextMenu("Stop")]
    public void Stop() => _session?.StopRobot();

    /// <summary>Puts the target back on the robot's current TCP.</summary>
    [ContextMenu("Reset target")]
    public void ResetTarget()
    {
        if (handle == null || twin == null) return;
        handle.SetPositionAndRotation(twin.tcp.position, twin.tcp.rotation);
        handle.gameObject.SetActive(true);
        _handlePlaced = true;
        _forcePreview = true;
    }

    private void HandleResult(RobotResultOut result)
    {
        if (result.Command != RobotCommandEnum.Move || result.Id != _activeMoveId) return;

        _activeMoveId = null;
        _forcePreview = true; // the start changed: plan the target again from here
        var q = _session.RobotState?.Q;
        Debug.Log($"RobotGhostTarget move {result.Status} ({result.Code}) at q=[{(q != null ? Join(q, "F4") : "?")}]");
        switch (result.Status)
        {
            case RobotResultStatusEnum.Succeeded:
                SetStatus(Status.Planning, "Arrived.");
                break;
            case RobotResultStatusEnum.Aborted:
                SetStatus(Status.Planning, $"Stopped: {Describe(result)}");
                break;
            case RobotResultStatusEnum.Preempted:
                SetStatus(Status.Planning, "Replaced by a newer move.");
                break;
            default:
                SetStatus(Status.Refused, Describe(result));
                break;
        }
    }

    // ---------------------------------------------------------------- ghost arm

    private void BuildGhost()
    {
        // Instantiate under an inactive holder so no component on the copy wakes up before it is stripped.
        _ghostRoot = new GameObject("RobotGhost");
        _ghostRoot.SetActive(false);
        _ghostRoot.transform.SetParent(twin.transform.parent, false);
        _ghostRoot.transform.SetLocalPositionAndRotation(twin.transform.localPosition, twin.transform.localRotation);
        _ghostRoot.transform.localScale = twin.transform.localScale;

        var model = Instantiate(ghostModel != null ? ghostModel : twin.gameObject, _ghostRoot.transform, false);
        model.name = "Model";
        model.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
        model.transform.localScale = Vector3.one;

        // A copy of the twin also copies the table and this component; keep only the arm.
        foreach (var c in model.GetComponentsInChildren<RobotGhostTarget>(true))
            if (c.gameObject == model) DestroyImmediate(c);
            else DestroyImmediate(c.gameObject);
        foreach (var c in model.GetComponentsInChildren<LabTable>(true))
            if (c.gameObject == model) DestroyImmediate(c);
            else DestroyImmediate(c.gameObject);
        foreach (var c in model.GetComponentsInChildren<RobotTwin>(true)) DestroyImmediate(c);
        foreach (var c in model.GetComponentsInChildren<Collider>(true)) DestroyImmediate(c);

        foreach (var joint in model.GetComponentsInChildren<UrdfJoint>(true))
        {
            joint.Apply();
            if (!string.IsNullOrEmpty(joint.jointName)) _ghostJointsByName[joint.jointName] = joint;
            if (joint.type == UrdfJointType.Prismatic && joint.jointName.Contains("finger")) _ghostFingers.Add(joint);
        }

        _ghostArm = model.GetComponentsInChildren<UrdfJoint>(true)
            .Where(j => j.IsMovable && !_ghostFingers.Contains(j)).ToList();
        _ghostTcp = model.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == twin.tcp.name);
        _ghostRenderers = model.GetComponentsInChildren<Renderer>(true);
        foreach (var r in _ghostRenderers) r.shadowCastingMode = ShadowCastingMode.Off;

        if (ghostMaterial == null) ghostMaterial = TransparentMaterial(ghostColour);
        if (refusedMaterial == null) refusedMaterial = TransparentMaterial(refusedColour);
        ApplyGhostMaterial(false);

        var pathObject = new GameObject("PlannedPath");
        pathObject.transform.SetParent(_ghostRoot.transform, false);
        _path = pathObject.AddComponent<LineRenderer>();
        _path.useWorldSpace = true;
        _path.widthMultiplier = 0.004f;
        _path.sharedMaterial = TransparentMaterial(new Color(ghostColour.r, ghostColour.g, ghostColour.b, 0.9f));
        _path.shadowCastingMode = ShadowCastingMode.Off;
        _path.positionCount = 0;

        _ghostRoot.SetActive(false);
    }

    private void HandleDescription(RobotDescriptionOut description)
    {
        _preview = null;
        _previewStartQ = null;
        _forcePreview = true;
        Debug.Log($"RobotGhostTarget: operating range qMin=[{Join(description.QMin, "F3")}] qMax=[{Join(description.QMax, "F3")}]");
        if (description.JointNames == null) return;
        var mapped = new List<UrdfJoint>();
        foreach (var name in description.JointNames)
        {
            if (!_ghostJointsByName.TryGetValue(name, out var joint)) return; // keep the model's joint order
            mapped.Add(joint);
        }

        _ghostArm = mapped;
    }

    private void ShowPlan(List<double> startQ, RobotResultOut result)
    {
        SetGhostVisible(true);
        ApplyGhostMaterial(false);

        if (drawPath && _ghostTcp != null && result.Waypoints is { Count: > 0 })
        {
            // Joint-space interpolation between consecutive configurations is how the arm moves.
            var points = new List<Vector3>();
            var previous = startQ;
            var steps = Mathf.Clamp(400 / result.Waypoints.Count, 1, 16);
            foreach (var waypoint in result.Waypoints)
            {
                for (var s = 1; s <= steps; s++)
                {
                    SetGhostJoints(previous, waypoint, (double)s / steps);
                    points.Add(_ghostTcp.position);
                }

                previous = waypoint;
            }

            _path.positionCount = points.Count;
            _path.SetPositions(points.ToArray());
        }
        else if (_path != null)
        {
            _path.positionCount = 0;
        }

        SetGhostJoints(result.QGoal, result.QGoal, 1);

        // The planned arm must put its TCP on the target that was sent (checks the model, the
        // joint mapping and RobotFrame end to end, like the twin's TCP check).
        if (_ghostTcp != null)
            Debug.Log($"RobotGhostTarget preview ok: ghost TCP vs target {Vector3.Distance(_ghostTcp.position, _previewHandle.position) * 1000:F2} mm, " +
                      $"{Quaternion.Angle(_ghostTcp.rotation, _previewHandle.rotation):F2} deg");
    }

    private void SetGhostJoints(List<double> from, List<double> to, double t)
    {
        var n = Mathf.Min(_ghostArm.Count, Mathf.Min(from.Count, to.Count));
        for (var i = 0; i < n; i++) _ghostArm[i].SetPosition(from[i] + (to[i] - from[i]) * t);
    }

    private void SetFingers(double? gripperWidth)
    {
        if (!gripperWidth.HasValue) return;
        foreach (var finger in _ghostFingers) finger.SetPosition(gripperWidth.Value / 2);
    }

    private void SetGhostVisible(bool visible)
    {
        if (_ghostRoot != null && _ghostRoot.activeSelf != visible) _ghostRoot.SetActive(visible);
    }

    private void ApplyGhostMaterial(bool refused)
    {
        var material = refused ? refusedMaterial : ghostMaterial;
        foreach (var r in _ghostRenderers)
        {
            var materials = new Material[r.sharedMaterials.Length];
            for (var i = 0; i < materials.Length; i++) materials[i] = material;
            r.sharedMaterials = materials;
        }
    }

    // ---------------------------------------------------------------- target handle

    private Transform CreateHandle()
    {
        var root = new GameObject("GhostTargetHandle");
        root.transform.SetParent(twin.transform.parent, false);

        var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        DestroyImmediate(sphere.GetComponent<Collider>());
        sphere.transform.SetParent(root.transform, false);
        sphere.transform.localScale = Vector3.one * 0.03f;
        sphere.GetComponent<Renderer>().sharedMaterial = TransparentMaterial(new Color(1f, 0.85f, 0.2f, 0.8f));

        // TCP axes: robot x red, y green, z (approach) blue, in Unity coordinates via RobotFrame
        Axis(root.transform, RobotFrame.ToUnity(1, 0, 0), new Color(0.9f, 0.2f, 0.2f));
        Axis(root.transform, RobotFrame.ToUnity(0, 1, 0), new Color(0.2f, 0.8f, 0.2f));
        Axis(root.transform, RobotFrame.ToUnity(0, 0, 1), new Color(0.2f, 0.4f, 1f));

        var grabCollider = root.AddComponent<SphereCollider>();
        grabCollider.radius = 0.05f;
        var body = root.AddComponent<Rigidbody>();
        body.isKinematic = true;
        body.useGravity = false;
        var grab = root.AddComponent<XRGrabInteractable>();
        grab.movementType = XRBaseInteractable.MovementType.Kinematic;
        grab.throwOnDetach = false;
        grab.useDynamicAttach = true;
        return root.transform;
    }

    private static void Axis(Transform parent, Vector3 direction, Color colour)
    {
        const float length = 0.08f;
        var axis = GameObject.CreatePrimitive(PrimitiveType.Cube);
        DestroyImmediate(axis.GetComponent<Collider>());
        axis.transform.SetParent(parent, false);
        axis.transform.localPosition = direction * (length / 2);
        axis.transform.localRotation = Quaternion.FromToRotation(Vector3.forward, direction);
        axis.transform.localScale = new Vector3(0.004f, 0.004f, length);
        axis.GetComponent<Renderer>().sharedMaterial = TransparentMaterial(colour);
    }

    // ---------------------------------------------------------------- helpers

    private bool IsOffered(RobotDescriptionOut description)
    {
        var capabilities = description.Capabilities ?? new List<string>();
        if (!capabilities.Contains("preview")) return false;
        return motion == MotionKind.Linear
            ? capabilities.Contains("move.linear")
            : capabilities.Contains("move.pose") && capabilities.Contains("move.joints");
    }

    private static bool IsMoving(RobotStateOut state) => state.Mode == "moving";

    private Pose HandlePose() => new(handle.position, handle.rotation);

    private bool HandleMovedSince(Pose pose) =>
        handle != null && (Vector3.Distance(handle.position, pose.position) > HandleMoveTolerance ||
                           Quaternion.Angle(handle.rotation, pose.rotation) > HandleTurnTolerance);

    private static double MaxAbsDifference(IReadOnlyList<double> a, IReadOnlyList<double> b)
    {
        if (a == null || b == null || a.Count != b.Count) return double.PositiveInfinity;
        double max = 0;
        for (var i = 0; i < a.Count; i++) max = Math.Max(max, Math.Abs(a[i] - b[i]));
        return max;
    }

    private static string Describe(RobotResultOut result)
    {
        var detail = !string.IsNullOrEmpty(result.Message) ? result.Message
            : string.IsNullOrEmpty(result.Code) ? result.Status.ToString() : result.Code;

        // What the student can do about it first; the robot's own explanation below
        return result.Code == "unreachable"
            ? $"Out of reach with this gripper orientation: move the target closer to the robot or lower.\n{detail}"
            : detail;
    }

    private void SetStatus(Status status, string message)
    {
        if (status == CurrentStatus && message == Message) return;
        CurrentStatus = status;
        Message = message;
        if (status == Status.Refused) Debug.Log($"RobotGhostTarget refused: {message}");
        OnStatusChanged?.Invoke(status, message);
    }

    private static Material TransparentMaterial(Color colour)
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

    // ---------------------------------------------------------------- test panel

    private void OnGUI()
    {
        if (!showDebugPanel) return;

        GUILayout.BeginArea(new Rect(10, 10, 380, 240), GUI.skin.box);
        var kind = _session?.RobotDescription?.SessionKind.ToString() ?? "-";
        GUILayout.Label($"Ghost target ({motion}, {kind})");
        GUILayout.Label($"{CurrentStatus}: {Message}");

        GUILayout.BeginHorizontal();
        GUI.enabled = CanExecute;
        if (GUILayout.Button("Execute", GUILayout.Height(30))) Execute();
        GUI.enabled = true;
        if (GUILayout.Button("Stop", GUILayout.Height(30))) Stop();
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Reset target")) ResetTarget();
        var linear = GUILayout.Toggle(motion == MotionKind.Linear, "Linear");
        if (linear != (motion == MotionKind.Linear))
        {
            motion = linear ? MotionKind.Linear : MotionKind.Pose;
            _preview = null;
            _forcePreview = true;
        }

        GUILayout.EndHorizontal();
        GUILayout.Label("Move the target: select GhostTargetHandle in the Scene view, or grab it in VR.");
        GUILayout.EndArea();
    }
}
