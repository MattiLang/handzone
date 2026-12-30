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
using System.Text.RegularExpressions;
using Schema.Socket.Robot;
using UnityEngine;

#endregion

/// <summary>
/// A path through several TCP poses, executed as one motion (robot:move kind pose_path, capability
/// move.pose_path). The student adds waypoints at the ghost target, moves them by grabbing, and marks
/// any waypoint "straight line to here". Every change is planned with robot:preview: the TCP path is
/// drawn, a ghost arm shows the configuration at each waypoint, and a refused waypoint turns red with
/// the reason. The arm comes nearly to rest at each waypoint. Execute is offered only for the shown,
/// unchanged plan from where the arm is now.
/// On a physical robot (and in a rehearsal) only joint-only paths are allowed for now: each segment is an
/// ordinary pose move, but the driver does not monitor straight segments inside a pose_path, so a path
/// with a "straight line to here" waypoint is not previewed and that waypoint turns red.
/// </summary>
public class RobotPosePath : MonoBehaviour
{
    public enum Status
    {
        WaitingForRobot,
        NotOffered,
        Empty,
        Planning,
        Ready,
        Refused,
        Moving
    }

    [Header("Robot")]
    [Tooltip("The live twin; its base link and TCP define the frames.")]
    public RobotTwin twin;

    [Tooltip("Model for the ghost arms (e.g. Robots/FR3/FR3.prefab). Empty: a copy of the twin.")]
    public GameObject ghostModel;

    [Tooltip("New waypoints are placed at this ghost target's handle. Empty: found in the scene; without one, at the robot's TCP.")]
    public RobotGhostTarget ghostTarget;

    [Header("Motion")]
    [Tooltip("Fraction of the session's maximum dynamics.")]
    [Range(0.05f, 1f)] public float speed = 0.5f;

    [Tooltip("Minimum time between previews (each solves every waypoint in the driver).")]
    public float previewInterval = 0.2f;

    [Header("Look")]
    [Tooltip("Ghost arms shown at the first waypoints; further waypoints show only their handle.")]
    [Range(0, MaxWaypoints)] public int maxGhostArms = 10;
    public Color waypointColour = new(0.3f, 1f, 0.5f, 0.85f);
    public Color ghostColour = new(0.35f, 1f, 0.55f, 0.2f);
    public Color pathColour = new(0.35f, 1f, 0.55f, 0.9f);
    public Color refusedColour = new(1f, 0.15f, 0.1f, 0.6f);

    [Tooltip("On-screen panel with the waypoints and Execute / Stop buttons, for testing without a VR UI.")]
    public bool showDebugPanel;

    /// <summary>The driver's limit for one pose_path.</summary>
    public const int MaxWaypoints = 50;

    public Status CurrentStatus { get; private set; } = Status.WaitingForRobot;
    public string Message { get; private set; } = "Waiting for the robot.";
    public event Action<Status, string> OnStatusChanged;

    public int Count => _waypoints.Count;

    /// <summary>Execute is possible: the shown plan is current, accepted and starts where the arm is.</summary>
    public bool CanExecute => CurrentStatus == Status.Ready && _preview != null && !PathChangedSincePreview() &&
                              BlockedStraightWaypoint() < 0 &&
                              GhostParts.ExecuteBlocker(_session) == null &&
                              GhostParts.MaxAbsDifference(_session.RobotState.Q, _previewStartQ) <= SameJointsTolerance;

    private const double SameJointsTolerance = 1e-3; // rad
    private const float MoveTolerance = 0.0005f; // m
    private const float TurnTolerance = 0.2f; // deg
    private const float ConfirmWindow = 5f; // s
    private const double LargeSwing = 1.5; // rad, as the ghost target's warning

    private sealed class Waypoint
    {
        public Transform Handle;
        public bool Linear;
        public Renderer Sphere;
        public Material SphereMaterial;
        public TextMesh Label;
    }

    private readonly List<Waypoint> _waypoints = new();
    private readonly List<GhostArm> _arms = new();
    private GhostArm _fkArm; // hidden, only for forward kinematics of the drawn path
    private LineRenderer _line;
    private Transform _visuals;
    private Material _ghostMaterial;
    private Material _refusedMaterial;
    private Material _waypointMaterial;
    private Font _labelFont;

    private SessionClient _session;
    private bool _inFlight;
    private float _lastSendTime = -100;
    private bool _forcePreview;

    // The last preview (accepted or refused), and the path and start it was planned for
    private RobotResultOut _preview;
    private RobotTargetIn _previewTarget;
    private List<Pose> _previewPoses;
    private List<bool> _previewLinear;
    private List<double> _previewStartQ;

    private string _activeMoveId;
    private bool _sendingMove;
    private readonly List<RobotResultOut> _earlyResults = new(); // final results that came before the move's acknowledgement
    private float _confirmUntil;
    private Vector2 _scroll;

    private void Start()
    {
        _session = SessionClient.Instance;
        if (twin == null) twin = FindFirstObjectByType<RobotTwin>();
        if (ghostTarget == null) ghostTarget = FindFirstObjectByType<RobotGhostTarget>();
        if (_session == null || twin == null || twin.baseLink == null || twin.tcp == null)
        {
            Debug.LogWarning("RobotPosePath: needs a SessionClient and a RobotTwin with base link and TCP; disabled.");
            enabled = false;
            return;
        }

        _ghostMaterial = GhostParts.TransparentMaterial(ghostColour);
        _refusedMaterial = GhostParts.TransparentMaterial(refusedColour);
        _waypointMaterial = GhostParts.TransparentMaterial(waypointColour);
        _labelFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        _visuals = new GameObject("PosePathVisuals").transform;
        _visuals.SetParent(twin.transform.parent, false);
        _line = GhostParts.CreateLine(_visuals, "PlannedPosePath", pathColour, 0.005f);
        _fkArm = GhostArm.Build(twin, ghostModel, "PosePathFk", _ghostMaterial);

        _session.OnRobotDescription += HandleDescription;
        _session.OnRobotResult += HandleResult;
        if (_session.RobotDescription != null) HandleDescription(_session.RobotDescription);
    }

    private void OnEnable() => ShowWaypoints(true);

    /// <summary>Switched off: the plan and the waypoints are hidden; the waypoints come back when it is switched on.</summary>
    private void OnDisable()
    {
        // Leaving the lab takes everything with it.
        if (!gameObject.activeInHierarchy || !gameObject.scene.isLoaded) return;
        HidePlan();
        ShowWaypoints(false);
        _preview = null;
        _previewPoses = null;
        _confirmUntil = 0;
    }

    private void ShowWaypoints(bool visible)
    {
        foreach (var w in _waypoints)
            if (w.Handle != null) w.Handle.gameObject.SetActive(visible);
    }

    private void OnDestroy()
    {
        foreach (var arm in _arms) arm.Destroy();
        _fkArm?.Destroy();
        if (_visuals != null) Destroy(_visuals.gameObject);
        foreach (var w in _waypoints)
            if (w.Handle != null) Destroy(w.Handle.gameObject);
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
            HidePlan();
            SetStatus(Status.WaitingForRobot, "Waiting for the robot.");
            return;
        }

        if (!IsOffered(description))
        {
            HidePlan();
            SetStatus(Status.NotOffered, "This robot does not offer pose paths with preview.");
            return;
        }

        foreach (var arm in _arms) arm.SetFingers(state.GripperWidth);

        if (_waypoints.Count == 0)
        {
            HidePlan();
            _preview = null;
            _previewPoses = null;
            SetStatus(Status.Empty, "Add waypoints at the ghost target.");
            return;
        }

        // While a move runs the preview would be planned from a moving start; wait for the result.
        if (_activeMoveId != null || _sendingMove) return;

        // Physical or rehearsal: a straight segment (e.g. from a path built in the simulator) is not sent.
        var blocked = BlockedStraightWaypoint();
        if (blocked >= 0)
        {
            _preview = null;
            _previewPoses = null; // plan again once the waypoint is unticked
            HidePlan();
            MarkRefused(blocked);
            SetStatus(Status.Refused, $"Waypoint {blocked + 1}: straight segments in a path are off on the physical robot for now " +
                                      "(the driver does not monitor them yet). Untick 'straight line to here'.");
            return;
        }

        // Plan again when the path changed, or when the arm moved (the path starts from the current q).
        var robotMoved = _previewStartQ != null && GhostParts.MaxAbsDifference(state.Q, _previewStartQ) > SameJointsTolerance;
        var wanted = _forcePreview || PathChangedSincePreview() || robotMoved;
        if (!wanted || state.Mode == "moving") return;

        if (CurrentStatus != Status.Planning) SetStatus(Status.Planning, "Planning the path...");
        if (!_inFlight && Time.time - _lastSendTime >= previewInterval) SendPreview(state);
    }

    private void LateUpdate()
    {
        // Waypoint numbers face the viewer.
        var cam = Camera.main;
        if (cam == null) return;
        foreach (var w in _waypoints)
            if (w.Label != null)
                w.Label.transform.rotation = Quaternion.LookRotation(w.Label.transform.position - cam.transform.position);
    }

    // ---------------------------------------------------------------- editing the path

    /// <summary>Adds a waypoint at the ghost target (or the robot's TCP) at the end of the path.</summary>
    [ContextMenu("Add waypoint")]
    public void AddWaypoint()
    {
        if (!enabled || _visuals == null) return;
        if (_waypoints.Count >= MaxWaypoints)
        {
            SetStatus(CurrentStatus, $"A path has at most {MaxWaypoints} waypoints.");
            return;
        }

        var source = ghostTarget != null && ghostTarget.handle != null && ghostTarget.handle.gameObject.activeInHierarchy
            ? ghostTarget.handle
            : twin.tcp;

        var handle = GhostParts.CreateHandle(twin.transform.parent, "Waypoint", 0.02f, waypointColour);
        handle.SetPositionAndRotation(source.position, source.rotation);
        var sphere = handle.Find("Sphere").GetComponent<Renderer>();
        sphere.sharedMaterial = _waypointMaterial;

        var labelObject = new GameObject("Number");
        labelObject.transform.SetParent(handle, false);
        labelObject.transform.localPosition = Vector3.up * 0.035f;
        var label = labelObject.AddComponent<TextMesh>();
        label.font = _labelFont;
        label.GetComponent<MeshRenderer>().sharedMaterial = _labelFont.material;
        label.fontSize = 48;
        label.characterSize = 0.004f;
        label.anchor = TextAnchor.LowerCenter;
        label.color = Color.white;

        _waypoints.Add(new Waypoint { Handle = handle, Sphere = sphere, SphereMaterial = _waypointMaterial, Label = label });
        Renumber();
        _forcePreview = true;
    }

    public void DeleteWaypoint(int index)
    {
        if (index < 0 || index >= _waypoints.Count) return;
        Destroy(_waypoints[index].Handle.gameObject);
        _waypoints.RemoveAt(index);
        Renumber();
        _forcePreview = true;
    }

    [ContextMenu("Delete last waypoint")]
    public void DeleteLast() => DeleteWaypoint(_waypoints.Count - 1);

    [ContextMenu("Clear path")]
    public void Clear()
    {
        foreach (var w in _waypoints) Destroy(w.Handle.gameObject);
        _waypoints.Clear();
        _forcePreview = true;
    }

    /// <summary>Reach this waypoint along a straight TCP line from the previous one (the first: from the current TCP).</summary>
    public void SetLinear(int index, bool linear)
    {
        if (index < 0 || index >= _waypoints.Count || _waypoints[index].Linear == linear) return;
        _waypoints[index].Linear = linear;
        _forcePreview = true;
    }

    private void Renumber()
    {
        for (var i = 0; i < _waypoints.Count; i++)
        {
            _waypoints[i].Handle.name = $"Waypoint {i + 1}";
            _waypoints[i].Label.text = (i + 1).ToString();
        }
    }

    // ---------------------------------------------------------------- preview

    private async void SendPreview(RobotStateOut state)
    {
        _inFlight = true;
        _forcePreview = false;
        _lastSendTime = Time.time;
        var poses = CurrentPoses();
        var linear = _waypoints.Select(w => w.Linear).ToList();
        var startQ = new List<double>(state.Q);
        var target = BuildTarget(poses, linear);

        var ack = await _session.PreviewRobot(target);
        _inFlight = false;
        if (this == null || !isActiveAndEnabled) return;
        // The session became physical while planning a straight segment: Update shows why, keep no plan.
        if (BlockedStraightWaypoint() >= 0) return;

        _previewPoses = poses;
        _previewLinear = linear;
        _previewStartQ = startQ;

        if (!ack.Ok)
        {
            // Refused by the server itself, e.g. another participant has control
            Refuse(ack.Error, -1);
            return;
        }

        var result = ack.Result;
        if (result.Status == RobotResultStatusEnum.Succeeded && result.QGoal != null &&
            result.PoseQ != null && result.PoseQ.Count == poses.Count)
        {
            _preview = result;
            _previewTarget = target;
            ShowPlan(startQ, result);
            // If the path changed meanwhile, Update sends the next preview and keeps Execute disabled.
            if (!PathChangedSincePreview()) SetStatus(Status.Ready, ReadyMessage(startQ, result.PoseQ));
        }
        else
        {
            var index = RefusedWaypoint(result.Message);
            Debug.Log($"RobotPosePath preview refused ({result.Code}): {poses.Count} poses, waypoint {index + 1}, from q=[{GhostParts.Join(startQ, "F4")}]\n" +
                      $"  driver: {result.Message}\n" +
                      string.Join("\n", target.Poses.Select((p, i) =>
                          $"  {i + 1}: position=[{GhostParts.Join(p.Position, "F4")}] orientation=[{GhostParts.Join(p.Orientation, "F4")}] linear={p.Linear == true}")));
            Refuse(Describe(result), index);
        }
    }

    private RobotTargetIn BuildTarget(List<Pose> poses, List<bool> linear)
    {
        var path = new List<RobotPathPoseIn>();
        for (var i = 0; i < poses.Count; i++)
        {
            var (position, orientation) = GhostParts.ToRobot(twin.baseLink, poses[i]);
            // elbow is left out: each pose is solved nearest to the previous one (and is not allowed with linear).
            path.Add(new RobotPathPoseIn { Position = position, Orientation = orientation, Linear = linear[i] ? true : null });
        }

        return new RobotTargetIn { Kind = RobotTargetKindEnum.PosePath, Poses = path };
    }

    /// <summary>A refused path shows no configurations: hide the arms and the line, turn the named waypoint red.</summary>
    private void Refuse(string message, int index)
    {
        _preview = null;
        HidePlan();
        MarkRefused(index);
        SetStatus(Status.Refused, index >= 0 ? $"Waypoint {index + 1}: {message}" : message);
    }

    private void ShowPlan(List<double> startQ, RobotResultOut result)
    {
        MarkRefused(-1);

        // Joint-space interpolation between consecutive configurations is how the arm moves.
        var points = _fkArm.TcpPath(startQ, result.Waypoints);
        _line.positionCount = points.Count;
        _line.SetPositions(points.ToArray());

        // Each pose's configuration must put the TCP on its waypoint (checks the frames end to end).
        double worstMm = 0, worstDeg = 0;
        for (var i = 0; i < result.PoseQ.Count; i++)
        {
            _fkArm.SetJoints(result.PoseQ[i]);
            if (_fkArm.Tcp == null) break;
            worstMm = Math.Max(worstMm, Vector3.Distance(_fkArm.Tcp.position, _previewPoses[i].position) * 1000);
            worstDeg = Math.Max(worstDeg, Quaternion.Angle(_fkArm.Tcp.rotation, _previewPoses[i].rotation));
        }

        Debug.Log($"RobotPosePath preview ok: {result.PoseQ.Count} poses, {result.Waypoints?.Count ?? 0} waypoints, " +
                  $"worst TCP vs waypoint {worstMm:F2} mm, {worstDeg:F2} deg");

        var shown = Mathf.Min(maxGhostArms, result.PoseQ.Count);
        while (_arms.Count < shown) _arms.Add(GhostArm.Build(twin, ghostModel, $"PosePathGhost {_arms.Count + 1}", _ghostMaterial));
        for (var i = 0; i < _arms.Count; i++)
        {
            _arms[i].Visible = i < shown;
            if (i < shown) _arms[i].SetJoints(result.PoseQ[i]);
        }
    }

    private void HidePlan()
    {
        if (_line != null) _line.positionCount = 0;
        foreach (var arm in _arms) arm.Visible = false;
    }

    private void MarkRefused(int index)
    {
        for (var i = 0; i < _waypoints.Count; i++)
            _waypoints[i].Sphere.sharedMaterial = i == index ? _refusedMaterial : _waypoints[i].SphereMaterial;
    }

    /// <summary>"Ready", with a warning when a joint turns far between two waypoints (or from the start).</summary>
    private static string ReadyMessage(List<double> startQ, List<List<double>> poseQ)
    {
        int worstJoint = -1, worstWaypoint = -1;
        double worstSwing = 0;
        var previous = startQ;
        for (var i = 0; i < poseQ.Count; i++)
        {
            var (joint, swing) = GhostParts.LargestSwing(previous, poseQ[i]);
            if (swing > worstSwing) (worstJoint, worstWaypoint, worstSwing) = (joint, i, swing);
            previous = poseQ[i];
        }

        return worstSwing > LargeSwing
            ? $"Ready, but joint {worstJoint + 1} turns {worstSwing * Mathf.Rad2Deg:F0}° on the way to waypoint {worstWaypoint + 1}: " +
              "check the path before executing. Turning that waypoint less avoids it."
            : $"Ready to execute ({poseQ.Count} waypoints).";
    }

    // ---------------------------------------------------------------- execute and stop

    /// <summary>Moves the robot along the shown plan. On a physical robot it needs a second press to confirm.</summary>
    [ContextMenu("Execute")]
    public async void Execute()
    {
        if (!CanExecute)
        {
            Debug.Log($"RobotPosePath: nothing to execute ({CurrentStatus}: {Message})");
            return;
        }

        var state = _session.RobotState;
        if (GhostParts.IsPhysical(_session.RobotDescription) && Time.time > _confirmUntil)
        {
            _confirmUntil = Time.time + ConfirmWindow;
            SetStatus(Status.Ready, $"PHYSICAL robot: press Execute again within {ConfirmWindow:F0} s to move it.");
            return;
        }

        _confirmUntil = 0;

        // The same pose_path from the same start gives the same joints as the preview (checked by CanExecute).
        var expectedGoal = _preview.QGoal;
        var moveSpeed = speed;
        Debug.Log($"RobotPosePath execute: {_previewTarget.Poses.Count} poses from q=[{GhostParts.Join(state.Q, "F4")}] " +
                  $"to qGoal=[{GhostParts.Join(expectedGoal, "F4")}] speed {moveSpeed:F2} ({GhostParts.SessionLabel(_session.RobotDescription)})");
        _sendingMove = true;
        _earlyResults.Clear();
        SetStatus(Status.Moving, "Sending the move...");
        var ack = await _session.MoveRobot(_previewTarget, moveSpeed);
        _sendingMove = false;
        if (this == null) return;

        if (!ack.Ok)
        {
            Refuse(ack.Error, -1);
            return;
        }

        var result = ack.Result;
        if (result.Status == RobotResultStatusEnum.Rejected)
        {
            Refuse(Describe(result), RefusedWaypoint(result.Message));
            return;
        }

        if (result.QGoal != null && GhostParts.MaxAbsDifference(result.QGoal, expectedGoal) > SameJointsTolerance)
            Debug.LogWarning("RobotPosePath: the robot's goal differs from the previewed configuration " +
                             $"(max {GhostParts.MaxAbsDifference(result.QGoal, expectedGoal):F4} rad).");

        _activeMoveId = result.Id;
        // The final robot:result can arrive before the acknowledgement; then it is waiting here.
        var early = _earlyResults.Find(r => r.Id == result.Id);
        _earlyResults.Clear();
        if (early != null)
            HandleResult(early);
        else if (result.Status == RobotResultStatusEnum.Accepted)
            SetStatus(Status.Moving, "Moving along the path...");
        else
            HandleResult(result); // the acknowledgement already carried the final result
    }

    /// <summary>Controlled stop (robot:stop), allowed for everyone. Not an emergency stop.</summary>
    [ContextMenu("Stop")]
    public void Stop() => _session?.StopRobot("pose path Stop (debug panel or context menu)");

    private void HandleResult(RobotResultOut result)
    {
        if (result.Command != RobotCommandEnum.Move) return;
        if (_sendingMove && _activeMoveId == null)
        {
            _earlyResults.Add(result); // its move id is not known yet: Execute picks it up with the acknowledgement
            return;
        }

        if (result.Id != _activeMoveId) return;

        _activeMoveId = null;
        _forcePreview = true; // the start changed: plan the path again from here
        var q = _session.RobotState?.Q;
        Debug.Log($"RobotPosePath move {result.Status} ({result.Code}) at q=[{(q != null ? GhostParts.Join(q, "F4") : "?")}]");
        switch (result.Status)
        {
            case RobotResultStatusEnum.Succeeded:
                SetStatus(Status.Planning, "Arrived at the last waypoint.");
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

    // ---------------------------------------------------------------- helpers

    private void HandleDescription(RobotDescriptionOut description)
    {
        _preview = null;
        _previewStartQ = null;
        _forcePreview = true;
        _fkArm.MapJoints(description.JointNames);
        foreach (var arm in _arms) arm.MapJoints(description.JointNames);
    }

    /// <summary>
    /// Pose paths are offered on every session kind with the capabilities. On a physical robot or in a
    /// rehearsal only joint-only paths may be planned (see <see cref="BlockedStraightWaypoint"/>).
    /// </summary>
    private static bool IsOffered(RobotDescriptionOut description)
    {
        var capabilities = description.Capabilities ?? new List<string>();
        return capabilities.Contains("preview") && capabilities.Contains("move.pose_path");
    }

    /// <summary>
    /// The first "straight line to here" waypoint on a physical or rehearsal session, -1 when none: the
    /// driver's path-deviation monitor covers a single linear move but not straight segments inside a pose_path.
    /// </summary>
    private int BlockedStraightWaypoint()
    {
        if (!GhostParts.IsPhysical(_session?.RobotDescription)) return -1;
        return _waypoints.FindIndex(w => w.Linear);
    }

    private List<Pose> CurrentPoses() =>
        _waypoints.Select(w => new Pose(w.Handle.position, w.Handle.rotation)).ToList();

    private bool PathChangedSincePreview()
    {
        if (_previewPoses == null || _previewPoses.Count != _waypoints.Count) return true;
        for (var i = 0; i < _waypoints.Count; i++)
        {
            var handle = _waypoints[i].Handle;
            if (_previewLinear[i] != _waypoints[i].Linear ||
                Vector3.Distance(handle.position, _previewPoses[i].position) > MoveTolerance ||
                Quaternion.Angle(handle.rotation, _previewPoses[i].rotation) > TurnTolerance)
                return true;
        }

        return false;
    }

    private static readonly Regex PosePrefix = new(@"^Pose (\d+):\s*");

    /// <summary>The driver names a refused pose as "Pose N: ..." (1-based); -1 when it names none.</summary>
    private static int RefusedWaypoint(string message)
    {
        if (string.IsNullOrEmpty(message)) return -1;
        var match = PosePrefix.Match(message);
        return match.Success ? int.Parse(match.Groups[1].Value) - 1 : -1;
    }

    private static string Describe(RobotResultOut result)
    {
        var detail = !string.IsNullOrEmpty(result.Message) ? result.Message
            : string.IsNullOrEmpty(result.Code) ? result.Status.ToString() : result.Code;
        // Refuse names the waypoint already ("Waypoint N: "); the driver's "Pose N: " would repeat it.
        // The log keeps the driver's full message.
        if (RefusedWaypoint(detail) >= 0) detail = PosePrefix.Replace(detail, "", 1);
        return result.Code == "unreachable"
            ? $"Out of reach with this gripper orientation: move the waypoint closer to the robot or lower.\n{detail}"
            : detail;
    }

    private void SetStatus(Status status, string message)
    {
        if (status == CurrentStatus && message == Message) return;
        CurrentStatus = status;
        Message = message;
        if (status == Status.Refused) Debug.Log($"RobotPosePath refused: {message}");
        OnStatusChanged?.Invoke(status, message);
    }

    // ---------------------------------------------------------------- test panel

    private void OnGUI()
    {
        if (!showDebugPanel || GhostParts.HideDebugPanels(_session)) return;

        GUILayout.BeginArea(new Rect(10, 320, 380, 380), GUI.skin.box);
        GUILayout.Label($"Pose path ({_waypoints.Count} waypoints, speed {speed:P0} = {GhostParts.EffectiveSpeed(_session?.RobotDescription, speed):P0} of the robot's limits)");
        GhostParts.SafetyLines(_session, speed);
        GUILayout.Label($"{CurrentStatus}: {Message}");

        GUILayout.BeginHorizontal();
        GUI.enabled = _waypoints.Count < MaxWaypoints && CurrentStatus != Status.Moving && CurrentStatus != Status.NotOffered;
        if (GUILayout.Button("Add waypoint")) AddWaypoint();
        GUI.enabled = _waypoints.Count > 0 && CurrentStatus != Status.Moving;
        if (GUILayout.Button("Delete last")) DeleteLast();
        if (GUILayout.Button("Clear")) Clear();
        GUI.enabled = true;
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUI.enabled = CanExecute;
        if (GUILayout.Button("Execute path", GUILayout.Height(30))) Execute();
        GUI.enabled = true;
        if (GUILayout.Button("Stop", GUILayout.Height(30))) Stop();
        GUILayout.EndHorizontal();

        // Physical or rehearsal: straight segments can be unticked but not ticked.
        var straightAllowed = !GhostParts.IsPhysical(_session?.RobotDescription);
        _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.Height(130));
        for (var i = 0; i < _waypoints.Count; i++)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"{i + 1}", GUILayout.Width(24));
            GUI.enabled = straightAllowed || _waypoints[i].Linear;
            SetLinear(i, GUILayout.Toggle(_waypoints[i].Linear, "straight line to here"));
            GUI.enabled = true;
            if (GUILayout.Button("x", GUILayout.Width(24)))
            {
                DeleteWaypoint(i);
                GUILayout.EndHorizontal();
                break;
            }

            GUILayout.EndHorizontal();
        }

        GUILayout.EndScrollView();
        GUILayout.Label("Add puts a waypoint at the ghost target; move waypoints in the Scene view or grab them in VR.");
        GUILayout.EndArea();
    }
}
