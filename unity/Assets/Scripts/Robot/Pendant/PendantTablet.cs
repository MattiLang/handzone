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
using Schema.Socket.Unity;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.UI;

#endregion

/// <summary>
/// The FR3 pendant: a grabbable world-space tablet (built in code at start) for students, similar to Franka Desk.
/// A status bar with the session kind, robot mode, who has control and a Stop button; tabs for joint and Cartesian
/// jogging (hold to move, or step mode), saved poses (preview with the ghost, then go) and a simple step program.
/// Recovery from errors on the physical robot, brakes and safety settings stay in Desk.
/// </summary>
[RequireComponent(typeof(PendantJogger))]
public class PendantTablet : MonoBehaviour
{
    private enum Tab
    {
        Joints,
        Cartesian,
        Poses,
        Program
    }

    [Tooltip("The robot twin, for the ghost preview of saved poses. Found in the lab when empty.")]
    public RobotTwin twin;

    [Tooltip("Size of the screen [px].")]
    public Vector2 screenSize = new(840, 620);

    [Tooltip("Size of one screen pixel [m].")]
    public float metresPerPixel = 0.0005f;

    public Color ghostColour = new(1f, 0.85f, 0.2f, 0.35f);

    private const int MaxJoints = 7;
    private const int ListRows = 6;
    private const float MessageSeconds = 10f;
    private const double SameJointsTolerance = 0.01; // rad
    private static readonly string[] CartesianAxes = { "X", "Y", "Z", "Rx", "Ry", "Rz" };

    private SessionClient _session;
    private PendantJogger _jogger;
    private PendantSequenceRunner _runner;
    private PendantProgramStore _store;
    private GhostArm _ghost;
    private readonly Dictionary<string, string> _playerNames = new();

    // status bar
    private Image _kindBadge;
    private TMP_Text _kindLabel, _modeLabel, _controlLabel, _messageLabel;
    private Button _takeControlButton, _recoverButton;

    // tabs
    private Tab _tab = Tab.Joints;
    private readonly Dictionary<Tab, Button> _tabButtons = new();
    private readonly Dictionary<Tab, GameObject> _pages = new();

    // jog pages
    private readonly List<Button> _jogButtons = new();
    private readonly List<GameObject> _jointRows = new();
    private readonly List<TMP_Text> _jointValues = new();
    private readonly List<RectTransform> _jointMarkers = new();
    private readonly List<Image> _jointMarkerImages = new();
    private readonly List<TMP_Text> _cartesianValues = new();

    // footer
    private Button _stepModeButton, _linearStepButton, _angleStepButton, _frameButton;
    private TMP_Text _speedValue;

    // poses page
    private readonly List<Button> _poseRows = new();
    private TMP_Text _posePageLabel;
    private TMP_InputField _renameInput;
    private Button _poseMotionButton, _previewButton, _goButton, _deleteButton;
    private int _posePage;
    private string _selectedPose;
    private bool _poseLinear;
    private string _previewPose;
    private bool _previewLinear;
    private List<double> _previewStartQ;
    private bool _busy;

    // program page
    private readonly List<Button> _stepRows = new();
    private TMP_Text _stepPageLabel, _runnerLabel;
    private int _stepPage;
    private int _selectedStep = -1;

    private void Start()
    {
        _session = SessionClient.Instance;
        _jogger = GetComponent<PendantJogger>();
        if (_session == null)
        {
            Debug.LogWarning("PendantTablet: needs a SessionClient; disabled.");
            enabled = false;
            return;
        }

        if (twin == null && transform.parent != null) twin = transform.parent.GetComponentInChildren<RobotTwin>();
        _runner = gameObject.AddComponent<PendantSequenceRunner>();
        _session.OnUnityPlayerData += HandlePlayers;
        _session.OnRobotDescription += HandleDescription;

        BuildTablet();
        ShowTab(Tab.Joints);
        if (_session.RobotDescription != null) HandleDescription(_session.RobotDescription);
    }

    private void OnDestroy()
    {
        if (_session != null)
        {
            _session.OnUnityPlayerData -= HandlePlayers;
            _session.OnRobotDescription -= HandleDescription;
        }

        _ghost?.Destroy();
    }

    private void HandlePlayers(UnityPlayersOut players)
    {
        if (players?.Players == null) return;
        foreach (var p in players.Players)
            if (!string.IsNullOrEmpty(p.Id))
                _playerNames[p.Id] = p.Name;
    }

    private void HandleDescription(RobotDescriptionOut description)
    {
        // Poses and programs belong to one robot model; the user is "local" until the client knows who logs in.
        var model = string.IsNullOrEmpty(description.Model) ? "robot" : description.Model;
        if (_store == null || _store.Program.robotModel != model)
        {
            _store = new PendantProgramStore("local", model);
            _store.OnChanged += RefreshLists;
            _store.Load();
            _runner.Init(_session, _store, () => _jogger.speed);
        }

        if (_ghost == null && twin != null)
        {
            _ghost = GhostArm.Build(twin, null, "Pendant Ghost", GhostParts.TransparentMaterial(ghostColour));
            _ghost.Visible = false;
        }

        _ghost?.MapJoints(description.JointNames);
        for (var i = 0; i < MaxJoints; i++) _jointRows[i].SetActive(i < description.Dof);

        RefreshLists();
    }

    // ================================================================ building

    private void BuildTablet()
    {
        // The screen: a world-space canvas facing the user (its front is the side seen when looking along +z).
        var screen = new GameObject("Screen", typeof(RectTransform));
        screen.layer = gameObject.layer;
        var rect = (RectTransform)screen.transform;
        rect.SetParent(transform, false);
        rect.sizeDelta = screenSize;
        rect.localScale = Vector3.one * metresPerPixel;
        var canvas = screen.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.worldCamera = Camera.main;
        screen.AddComponent<CanvasScaler>().dynamicPixelsPerUnit = 2;
        screen.AddComponent<TrackedDeviceGraphicRaycaster>(); // XR rays
        screen.AddComponent<GraphicRaycaster>(); // mouse, e.g. with the XR Device Simulator

        PendantUi.Stretch(PendantUi.Image(rect, "Background", PendantUi.Background).rectTransform);
        var main = PendantUi.Stretch(PendantUi.Column(rect, "Main", 8, 12));

        BuildStatusBar(main);
        BuildTabs(main);

        var body = PendantUi.Rect(main, "Body");
        body.gameObject.AddComponent<LayoutElement>().flexibleHeight = 1;
        _pages[Tab.Joints] = BuildJointPage(body);
        _pages[Tab.Cartesian] = BuildCartesianPage(body);
        _pages[Tab.Poses] = BuildPosesPage(body);
        _pages[Tab.Program] = BuildProgramPage(body);

        BuildFooter(main);
        BuildHandle();
    }

    /// <summary>A bar under the screen to grab the tablet by; the screen itself has no collider, so rays reach the UI.</summary>
    private void BuildHandle()
    {
        var width = screenSize.x * metresPerPixel;
        var height = screenSize.y * metresPerPixel;

        var back = GameObject.CreatePrimitive(PrimitiveType.Cube);
        back.name = "Back";
        DestroyImmediate(back.GetComponent<Collider>());
        back.transform.SetParent(transform, false);
        back.transform.localPosition = new Vector3(0, 0, 0.006f);
        back.transform.localScale = new Vector3(width + 0.02f, height + 0.02f, 0.01f);
        back.GetComponent<Renderer>().material.color = new Color(0.08f, 0.08f, 0.09f);

        var handle = GameObject.CreatePrimitive(PrimitiveType.Cube);
        handle.name = "Grab Handle";
        handle.transform.SetParent(transform, false);
        handle.transform.localPosition = new Vector3(0, -height / 2 - 0.03f, 0.006f);
        handle.transform.localScale = new Vector3(width * 0.6f, 0.035f, 0.025f);
        handle.GetComponent<Renderer>().material.color = new Color(0.25f, 0.27f, 0.3f);

        var body = gameObject.AddComponent<Rigidbody>();
        body.isKinematic = true;
        body.useGravity = false;
        var grab = gameObject.AddComponent<XRGrabInteractable>();
        grab.colliders.Clear();
        grab.colliders.Add(handle.GetComponent<Collider>());
        grab.movementType = XRBaseInteractable.MovementType.Instantaneous;
        grab.throwOnDetach = false;
        // Picking up the pendant asks for control, as with the UR pendant; letting go ends any hold.
        grab.selectEntered.AddListener(_ =>
        {
            if (_session.PendantOwner != _session.ClientId) _session.TakeControlPermission();
        });
        grab.selectExited.AddListener(_ => _jogger.ReleaseAll());
    }

    private void BuildStatusBar(Transform parent)
    {
        var bar = PendantUi.Row(parent, "Status", 56, 8);
        _kindBadge = PendantUi.Image(bar, "Session kind", PendantUi.ButtonColour);
        PendantUi.Size(_kindBadge, 150);
        _kindLabel = PendantUi.Label(_kindBadge.transform, "NO ROBOT", 22, -1, TextAlignmentOptions.Center);
        PendantUi.Stretch(_kindLabel.rectTransform);
        _kindLabel.fontStyle = FontStyles.Bold;

        _modeLabel = PendantUi.Label(bar, "Waiting for the robot.", 20);
        _controlLabel = PendantUi.Label(bar, "", 18, 170, TextAlignmentOptions.MidlineRight, PendantUi.Muted);
        _takeControlButton = PendantUi.Button(bar, "Take control", 130, () => _session.TakeControlPermission(), null, 18);
        var stop = PendantUi.Button(bar, "STOP", 130, StopAll, PendantUi.Danger, 28);
        stop.GetComponentInChildren<TMP_Text>().fontStyle = FontStyles.Bold;

        var messages = PendantUi.Row(parent, "Messages", 36, 8);
        _messageLabel = PendantUi.Label(messages, "", 18, -1, TextAlignmentOptions.MidlineLeft, PendantUi.Warning);
        _recoverButton = PendantUi.Button(messages, "Recover", 120, Recover, PendantUi.Warning, 18);
    }

    private void BuildTabs(Transform parent)
    {
        var row = PendantUi.Row(parent, "Tabs", 44, 6);
        foreach (Tab tab in Enum.GetValues(typeof(Tab)))
            _tabButtons[tab] = PendantUi.Button(row, tab.ToString(), -1, () => ShowTab(tab));
    }

    private GameObject Page(Transform body, string name)
    {
        var page = PendantUi.Stretch(PendantUi.Column(body, name, 6));
        return page.gameObject;
    }

    private GameObject BuildJointPage(Transform body)
    {
        var page = Page(body, "Joints");
        for (var i = 0; i < MaxJoints; i++)
        {
            var row = PendantUi.Row(page.transform, $"J{i + 1}", 44, 8);
            PendantUi.Label(row, $"J{i + 1}", 22, 50);
            HoldButton(row, "-", RobotJogModeEnum.Joint, i, -1);
            _jointValues.Add(PendantUi.Label(row, "-", 20, 100, TextAlignmentOptions.MidlineRight));

            var bar = PendantUi.Image(row, "Range", PendantUi.Panel);
            PendantUi.Size(bar, -1, -1, 1);
            var marker = PendantUi.Image(bar.transform, "Position", PendantUi.Selected);
            var markerRect = marker.rectTransform;
            markerRect.anchorMin = new Vector2(0.5f, 0.1f);
            markerRect.anchorMax = new Vector2(0.5f, 0.9f);
            markerRect.sizeDelta = new Vector2(8, 0);
            _jointMarkers.Add(markerRect);
            _jointMarkerImages.Add(marker);

            HoldButton(row, "+", RobotJogModeEnum.Joint, i, 1);
            _jointRows.Add(row.gameObject);
        }

        return page;
    }

    private GameObject BuildCartesianPage(Transform body)
    {
        var page = Page(body, "Cartesian");
        PendantUi.Label(page.transform, "TCP (fr3_hand_tcp) in the base frame (fr3_link0). " +
                                        "Base or Tool below sets the directions the buttons move in.", 17, -1,
            TextAlignmentOptions.MidlineLeft, PendantUi.Muted);
        for (var i = 0; i < 6; i++)
        {
            var row = PendantUi.Row(page.transform, CartesianAxes[i], 50, 8);
            PendantUi.Label(row, CartesianAxes[i], 22, 50);
            HoldButton(row, "-", RobotJogModeEnum.Cartesian, i, -1);
            _cartesianValues.Add(PendantUi.Label(row, "-", 20, 150, TextAlignmentOptions.Center));
            HoldButton(row, "+", RobotJogModeEnum.Cartesian, i, 1);
            PendantUi.Label(row, i < 3 ? "mm" : "° (roll, pitch, yaw)", 17, -1, TextAlignmentOptions.MidlineLeft,
                PendantUi.Muted);
        }

        return page;
    }

    private void HoldButton(Transform row, string text, RobotJogModeEnum mode, int axis, int direction)
    {
        var button = PendantUi.Button(row, text, 80, null, null, 30);
        var hold = button.gameObject.AddComponent<PendantHoldButton>();
        hold.jogger = _jogger;
        hold.mode = mode;
        hold.axis = axis;
        hold.direction = direction;
        _jogButtons.Add(button);
    }

    private GameObject BuildPosesPage(Transform body)
    {
        var page = Page(body, "Poses");
        var top = PendantUi.Row(page.transform, "Top", 44, 6);
        PendantUi.Button(top, "Save current pose", 210, SaveCurrentPose, PendantUi.Good);
        PendantUi.Label(top, "", 18);
        PendantUi.Button(top, "<", 50, () => { _posePage--; RefreshLists(); });
        _posePageLabel = PendantUi.Label(top, "", 18, 90, TextAlignmentOptions.Center);
        PendantUi.Button(top, ">", 50, () => { _posePage++; RefreshLists(); });

        for (var i = 0; i < ListRows; i++)
        {
            var index = i;
            var row = PendantUi.Row(page.transform, $"Pose row {i}", 38, 0);
            var button = PendantUi.Button(row, "", -1, () => SelectPose(index), null, 18);
            button.GetComponentInChildren<TMP_Text>().alignment = TextAlignmentOptions.MidlineLeft;
            _poseRows.Add(button);
        }

        var rename = PendantUi.Row(page.transform, "Rename", 42, 6);
        _renameInput = PendantUi.Input(rename, -1, "");
        PendantUi.Button(rename, "Rename", 120, RenamePose);
        _deleteButton = PendantUi.Button(rename, "Delete", 110, DeletePose, PendantUi.Danger);

        var go = PendantUi.Row(page.transform, "Go", 46, 6);
        _poseMotionButton = PendantUi.Button(go, "By joints", 170, () => { _poseLinear = !_poseLinear; HideGhost(); });
        _previewButton = PendantUi.Button(go, "Preview", 140, PreviewPose);
        _goButton = PendantUi.Button(go, "Go", 140, GoToPose, PendantUi.Good);
        PendantUi.Button(go, "Add to program", -1, () => AddPoseStep(_poseLinear));
        return page;
    }

    private GameObject BuildProgramPage(Transform body)
    {
        var page = Page(body, "Program");
        var top = PendantUi.Row(page.transform, "Top", 40, 6);
        PendantUi.Button(top, "+ Joints", 104, () => AddPoseStep(false), null, 17);
        PendantUi.Button(top, "+ Line", 90, () => AddPoseStep(true), null, 17);
        PendantUi.Button(top, "+ Open", 90, () => AddStep(new PendantStep { kind = PendantStepKind.GripperOpen }), null, 17);
        PendantUi.Button(top, "+ Close", 90, () => AddStep(new PendantStep { kind = PendantStepKind.GripperClose }), null, 17);
        PendantUi.Button(top, "+ Grasp", 96, () => AddStep(new PendantStep { kind = PendantStepKind.GripperGrasp }), null, 17);
        PendantUi.Button(top, "+ Wait", 86, () => AddStep(new PendantStep { kind = PendantStepKind.Wait, seconds = 1 }), null, 17);
        PendantUi.Button(top, "<", 44, () => { _stepPage--; RefreshLists(); });
        _stepPageLabel = PendantUi.Label(top, "", 16, 60, TextAlignmentOptions.Center);
        PendantUi.Button(top, ">", 44, () => { _stepPage++; RefreshLists(); });

        for (var i = 0; i < ListRows; i++)
        {
            var index = i;
            var row = PendantUi.Row(page.transform, $"Step row {i}", 34, 0);
            var button = PendantUi.Button(row, "", -1, () => SelectStep(index), null, 18);
            button.GetComponentInChildren<TMP_Text>().alignment = TextAlignmentOptions.MidlineLeft;
            _stepRows.Add(button);
        }

        var edit = PendantUi.Row(page.transform, "Edit", 40, 6);
        PendantUi.Button(edit, "Up", 70, () => MoveStep(-1));
        PendantUi.Button(edit, "Down", 80, () => MoveStep(1));
        PendantUi.Button(edit, "Wait -", 100, () => ChangeWait(-0.5));
        PendantUi.Button(edit, "Wait +", 100, () => ChangeWait(0.5));
        PendantUi.Button(edit, "Remove step", 150, RemoveStep, PendantUi.Danger);

        var run = PendantUi.Row(page.transform, "Run", 46, 6);
        PendantUi.Button(run, "Run", 110, RunProgram, PendantUi.Good);
        PendantUi.Button(run, "One step", 130, StepProgram);
        PendantUi.Button(run, "To start", 120, () => _runner.Rewind());
        _runnerLabel = PendantUi.Label(run, "", 17, -1, TextAlignmentOptions.MidlineLeft, PendantUi.Muted);
        return page;
    }

    private void BuildFooter(Transform parent)
    {
        var row = PendantUi.Row(parent, "Footer", 48, 8);
        PendantUi.Label(row, "Speed", 18, 60);
        PendantUi.Slider(row, 190, 0.05f, 1f, _jogger.speed, v => _jogger.speed = v);
        _speedValue = PendantUi.Label(row, "", 18, 56);
        _stepModeButton = PendantUi.Button(row, "", 140, () => { _jogger.ReleaseAll(); _jogger.stepMode = !_jogger.stepMode; }, null, 18);
        _linearStepButton = PendantUi.Button(row, "", 90, () => _jogger.linearStep = (_jogger.linearStep + 1) % PendantJogger.LinearSteps.Length, null, 18);
        _angleStepButton = PendantUi.Button(row, "", 70, () => _jogger.angleStep = (_jogger.angleStep + 1) % PendantJogger.AngleSteps.Length, null, 18);
        _frameButton = PendantUi.Button(row, "", 120, () =>
        {
            _jogger.ReleaseAll();
            _jogger.frame = _jogger.frame == PendantJogger.Frame.Base ? PendantJogger.Frame.Tool : PendantJogger.Frame.Base;
        }, null, 18);
    }

    // ================================================================ updating

    private void ShowTab(Tab tab)
    {
        _jogger.ReleaseAll();
        _tab = tab;
        foreach (var pair in _pages) pair.Value.SetActive(pair.Key == tab);
        foreach (var pair in _tabButtons) PendantUi.SetButton(pair.Value, null, pair.Key == tab ? PendantUi.Selected : PendantUi.ButtonColour);
        if (tab != Tab.Poses) HideGhost();
        RefreshLists();
    }

    private void Update()
    {
        var description = _session.RobotDescription;
        var state = _session.RobotState;
        UpdateStatus(description, state);
        UpdateFooter();

        var blocker = _jogger.Blocker();
        foreach (var b in _jogButtons) b.interactable = blocker == null;

        if (state?.Q != null && description != null)
        {
            if (_tab == Tab.Joints) UpdateJoints(description, state);
            if (_tab == Tab.Cartesian) UpdateCartesian(state);
        }

        if (_tab == Tab.Poses) UpdatePoseButtons(state);
        if (_tab == Tab.Program && _runnerLabel != null) _runnerLabel.text = _runner.Message;
    }

    private void UpdateStatus(RobotDescriptionOut description, RobotStateOut state)
    {
        if (description == null)
        {
            _kindLabel.text = "NO ROBOT";
            _kindBadge.color = PendantUi.ButtonColour;
        }
        else if (GhostParts.IsRehearsal(description))
        {
            _kindLabel.text = "REHEARSAL";
            _kindBadge.color = PendantUi.Warning;
        }
        else if (description.SessionKind == RobotSessionKindEnum.Physical)
        {
            _kindLabel.text = "REAL ROBOT";
            _kindBadge.color = PendantUi.Danger;
        }
        else
        {
            _kindLabel.text = "SIMULATOR";
            _kindBadge.color = PendantUi.Good;
        }

        // Moving or not comes from the mode, never from dq (the simulator reports dq noise while still).
        // After release the arm brakes for up to about 0.5 s while the mode is still "jogging".
        _modeLabel.text = state == null ? "Waiting for the robot."
            : state.Mode == "jogging" && !_jogger.Holding ? "Mode: jogging (stopping...)"
            : $"Mode: {state.Mode}";

        var owner = _session.PendantOwner;
        var mine = !string.IsNullOrEmpty(owner) && owner == _session.ClientId;
        _controlLabel.text = string.IsNullOrEmpty(owner) ? "Nobody has control"
            : mine ? "You have control"
            : $"{(_playerNames.TryGetValue(owner, out var name) ? name : "Someone else")} has control";
        _takeControlButton.gameObject.SetActive(!mine);

        // An error: students ask the instructor; Recover only where anyone may use it (the simulator).
        var error = state?.Mode == "error";
        var physical = GhostParts.IsPhysical(description);
        _recoverButton.gameObject.SetActive(error && !physical);
        if (error)
        {
            _messageLabel.text = (string.IsNullOrEmpty(state.Error) ? "Robot error." : $"Robot error: {state.Error}.") +
                                 (physical ? " Ask the instructor." : "");
            _messageLabel.color = PendantUi.Danger;
        }
        else
        {
            var recent = Time.unscaledTime - _jogger.MessageTime < MessageSeconds;
            _messageLabel.text = recent ? _jogger.Message : GhostParts.ExecuteBlocker(_session) ?? "";
            _messageLabel.color = PendantUi.Warning;
        }
    }

    private void UpdateFooter()
    {
        _speedValue.text = $"{_jogger.speed:P0}";
        PendantUi.SetButton(_stepModeButton, _jogger.stepMode ? "Mode: step" : "Mode: hold",
            _jogger.stepMode ? PendantUi.Selected : PendantUi.ButtonColour);
        PendantUi.SetButton(_linearStepButton, _jogger.LinearStepMetres >= 0.01 ? "1 cm" : $"{_jogger.LinearStepMetres * 1000:0} mm");
        PendantUi.SetButton(_angleStepButton, $"{_jogger.AngleStepDegrees:0}°");
        _linearStepButton.gameObject.SetActive(_jogger.stepMode && _tab == Tab.Cartesian);
        _angleStepButton.gameObject.SetActive(_jogger.stepMode && _tab is Tab.Cartesian or Tab.Joints);
        PendantUi.SetButton(_frameButton, $"Frame: {_jogger.frame}");
        _frameButton.gameObject.SetActive(_tab == Tab.Cartesian);
    }

    private void UpdateJoints(RobotDescriptionOut description, RobotStateOut state)
    {
        for (var i = 0; i < MaxJoints && i < state.Q.Count; i++)
        {
            var q = state.Q[i];
            _jointValues[i].text = $"{PendantMath.Deg(q):F1}°";
            if (description.QMin == null || description.QMax == null || i >= description.QMin.Count) continue;
            double min = description.QMin[i], max = description.QMax[i];
            var t = (float)Math.Clamp((q - min) / (max - min), 0, 1);
            _jointMarkers[i].anchorMin = new Vector2(t, 0.1f);
            _jointMarkers[i].anchorMax = new Vector2(t, 0.9f);
            var nearLimit = Math.Min(q - min, max - q) < PendantMath.Rad(5);
            _jointMarkerImages[i].color = nearLimit ? PendantUi.Danger : PendantUi.Selected;
        }
    }

    private void UpdateCartesian(RobotStateOut state)
    {
        if (state.TcpPosition == null || state.TcpPosition.Count < 3) return;
        for (var i = 0; i < 3; i++) _cartesianValues[i].text = $"{state.TcpPosition[i] * 1000:F1}";
        if (state.TcpOrientation == null || state.TcpOrientation.Count < 4) return;
        var rpy = RollPitchYaw(state.TcpOrientation);
        for (var i = 0; i < 3; i++) _cartesianValues[3 + i].text = $"{PendantMath.Deg(rpy[i]):F1}";
    }

    /// <summary>Fixed-axis roll, pitch, yaw (R = Rz Ry Rx) of a quaternion [x, y, z, w], for display.</summary>
    private static double[] RollPitchYaw(IReadOnlyList<double> q)
    {
        double x = q[0], y = q[1], z = q[2], w = q[3];
        var roll = Math.Atan2(2 * (w * x + y * z), 1 - 2 * (x * x + y * y));
        var pitch = Math.Asin(Math.Clamp(2 * (w * y - z * x), -1, 1));
        var yaw = Math.Atan2(2 * (w * z + x * y), 1 - 2 * (y * y + z * z));
        return new[] { roll, pitch, yaw };
    }

    // ================================================================ poses

    private void RefreshLists()
    {
        if (_poseRows.Count == 0) return;
        var poses = _store?.Program.poses ?? new List<PendantPose>();
        var pages = Math.Max(1, (poses.Count + ListRows - 1) / ListRows);
        _posePage = Math.Clamp(_posePage, 0, pages - 1);
        _posePageLabel.text = $"{_posePage + 1} / {pages}";
        for (var i = 0; i < ListRows; i++)
        {
            var index = _posePage * ListRows + i;
            var row = _poseRows[i];
            row.gameObject.SetActive(index < poses.Count || (i == 0 && poses.Count == 0));
            if (index < poses.Count)
            {
                var pose = poses[index];
                row.interactable = true;
                var where = pose.tcpPosition == null ? ""
                    : $"   ({pose.tcpPosition[0] * 1000:F0}, {pose.tcpPosition[1] * 1000:F0}, {pose.tcpPosition[2] * 1000:F0}) mm";
                PendantUi.SetButton(row, pose.name + where, pose.name == _selectedPose ? PendantUi.Selected : PendantUi.ButtonColour);
            }
            else
            {
                row.interactable = false;
                PendantUi.SetButton(row, _store == null ? "Waiting for the robot." : "No saved poses yet.", PendantUi.Panel);
            }
        }

        if (_store?.Find(_selectedPose) == null) _selectedPose = null;
        _renameInput.SetTextWithoutNotify(_selectedPose ?? "");

        var steps = _store?.Program.steps ?? new List<PendantStep>();
        var stepPages = Math.Max(1, (steps.Count + ListRows - 1) / ListRows);
        _stepPage = Math.Clamp(_stepPage, 0, stepPages - 1);
        _stepPageLabel.text = $"{_stepPage + 1} / {stepPages}";
        if (_selectedStep >= steps.Count) _selectedStep = steps.Count - 1;
        for (var i = 0; i < ListRows; i++)
        {
            var index = _stepPage * ListRows + i;
            var row = _stepRows[i];
            row.gameObject.SetActive(index < steps.Count || (i == 0 && steps.Count == 0));
            if (index < steps.Count)
            {
                row.interactable = true;
                var running = _runner.State != PendantSequenceRunner.RunState.Idle && index == _runner.Current;
                var next = _runner.State == PendantSequenceRunner.RunState.Idle && index == _runner.Current;
                var marker = running ? "> " : next ? "- " : "   ";
                PendantUi.SetButton(row, $"{marker}{index + 1}. {steps[index].Describe()}",
                    index == _selectedStep ? PendantUi.Selected : running ? PendantUi.Good : PendantUi.ButtonColour);
            }
            else
            {
                row.interactable = false;
                PendantUi.SetButton(row, "No steps yet: save poses, then add steps above.", PendantUi.Panel);
            }
        }
    }

    private void SelectPose(int row)
    {
        var index = _posePage * ListRows + row;
        var poses = _store?.Program.poses;
        if (poses == null || index >= poses.Count) return;
        _selectedPose = poses[index].name;
        HideGhost();
        RefreshLists();
    }

    private void SaveCurrentPose()
    {
        var state = _session.RobotState;
        if (_store == null || state?.Q == null)
        {
            _jogger.Say("No robot state yet.");
            return;
        }

        var pose = _store.AddPose(state.Q, state.TcpPosition, state.TcpOrientation);
        _selectedPose = pose.name;
        _posePage = (_store.Program.poses.Count - 1) / ListRows;
        _jogger.Say($"Saved {pose.name}.");
        RefreshLists();
    }

    private void RenamePose()
    {
        var pose = _store?.Find(_selectedPose);
        if (pose == null) return;
        if (!_store.Rename(pose, _renameInput.text))
        {
            _jogger.Say("That name is empty or already used.");
            return;
        }

        _selectedPose = pose.name;
        RefreshLists();
    }

    private void DeletePose()
    {
        var pose = _store?.Find(_selectedPose);
        if (pose == null) return;
        if (!_jogger.Confirmed(_deleteButton, $"Press Delete again to delete {pose.name} (and its program steps).")) return;
        _store.Delete(pose);
        _selectedPose = null;
        HideGhost();
        _jogger.Say($"Deleted {pose.name}.");
    }

    private void UpdatePoseButtons(RobotStateOut state)
    {
        var selected = _store?.Find(_selectedPose) != null;
        PendantUi.SetButton(_poseMotionButton, _poseLinear ? "Straight line" : "By joints");
        _previewButton.interactable = selected && !_busy;
        _goButton.interactable = selected && !_busy && PreviewCurrent(state);
        _deleteButton.interactable = selected;
    }

    /// <summary>The ghost shows the selected pose, planned from where the robot still is.</summary>
    private bool PreviewCurrent(RobotStateOut state) =>
        _previewPose != null && _previewPose == _selectedPose && _previewLinear == _poseLinear && state?.Q != null &&
        GhostParts.MaxAbsDifference(state.Q, _previewStartQ) < SameJointsTolerance;

    private async void PreviewPose()
    {
        var pose = _store?.Find(_selectedPose);
        var state = _session.RobotState;
        if (pose == null || state?.Q == null) return;
        var target = PendantSequenceRunner.TargetFor(pose, _poseLinear, out var why);
        if (target == null)
        {
            _jogger.Say(why);
            return;
        }

        _busy = true;
        var startQ = new List<double>(state.Q);
        var linear = _poseLinear;
        var ack = await _session.PreviewRobot(target);
        _busy = false;
        if (this == null) return;
        if (!ack.Ok || ack.Result == null)
        {
            HideGhost();
            _jogger.Say(ack.Error ?? "No preview from the robot.");
            return;
        }

        var result = ack.Result;
        if (result.Status is RobotResultStatusEnum.Rejected or RobotResultStatusEnum.Aborted || result.QGoal == null)
        {
            HideGhost();
            _jogger.Say(PendantJogger.Describe(result));
            return;
        }

        if (_ghost != null)
        {
            _ghost.SetJoints(result.QGoal);
            _ghost.SetFingers(state.GripperWidth);
            _ghost.Visible = true;
        }

        _previewPose = pose.name;
        _previewLinear = linear;
        _previewStartQ = startQ;
        _jogger.Say($"The ghost shows {pose.name}. Press Go to move there.");
    }

    private async void GoToPose()
    {
        var pose = _store?.Find(_selectedPose);
        if (pose == null || !PreviewCurrent(_session.RobotState)) return;
        var blocker = _jogger.Blocker();
        if (blocker != null)
        {
            _jogger.Say(blocker);
            return;
        }

        if (GhostParts.IsPhysical(_session.RobotDescription) &&
            !_jogger.Confirmed(_goButton, $"Press Go again within 5 s to move the PHYSICAL robot to {pose.name}."))
            return;

        var target = PendantSequenceRunner.TargetFor(pose, _poseLinear, out _);
        _busy = true;
        var ack = await _session.MoveRobot(target, _jogger.speed);
        _busy = false;
        if (this == null) return;
        HideGhost();
        if (!ack.Ok) _jogger.Say(ack.Error);
        else if (ack.Result?.Status == RobotResultStatusEnum.Rejected) _jogger.Say(PendantJogger.Describe(ack.Result));
        else _jogger.Say($"Moving to {pose.name}.");
    }

    private void HideGhost()
    {
        _previewPose = null;
        if (_ghost != null) _ghost.Visible = false;
    }

    // ================================================================ program

    private void AddPoseStep(bool linear)
    {
        if (_store?.Find(_selectedPose) == null)
        {
            _jogger.Say("Select a saved pose in the Poses tab first.");
            return;
        }

        AddStep(new PendantStep { kind = linear ? PendantStepKind.MoveLinear : PendantStepKind.MoveJoints, pose = _selectedPose });
    }

    private void AddStep(PendantStep step)
    {
        if (_store == null || _runner.State != PendantSequenceRunner.RunState.Idle) return;
        var steps = _store.Program.steps;
        var at = _selectedStep >= 0 && _selectedStep < steps.Count ? _selectedStep + 1 : steps.Count;
        steps.Insert(at, step);
        _selectedStep = at;
        _stepPage = at / ListRows;
        _store.Save();
        _jogger.Say($"Added step {at + 1}: {step.Describe()}.");
    }

    private void SelectStep(int row)
    {
        var index = _stepPage * ListRows + row;
        if (_store == null || index >= _store.Program.steps.Count) return;
        _selectedStep = _selectedStep == index ? -1 : index;
        RefreshLists();
    }

    private void MoveStep(int by)
    {
        if (_store == null || _runner.State != PendantSequenceRunner.RunState.Idle) return;
        var steps = _store.Program.steps;
        var to = _selectedStep + by;
        if (_selectedStep < 0 || to < 0 || to >= steps.Count) return;
        (steps[_selectedStep], steps[to]) = (steps[to], steps[_selectedStep]);
        _selectedStep = to;
        _stepPage = to / ListRows;
        _store.Save();
    }

    private void ChangeWait(double by)
    {
        if (_store == null || _selectedStep < 0 || _selectedStep >= _store.Program.steps.Count) return;
        var step = _store.Program.steps[_selectedStep];
        if (step.kind != PendantStepKind.Wait) return;
        step.seconds = Math.Clamp(step.seconds + by, 0.5, 60);
        _store.Save();
    }

    private void RemoveStep()
    {
        if (_store == null || _runner.State != PendantSequenceRunner.RunState.Idle) return;
        if (_selectedStep < 0 || _selectedStep >= _store.Program.steps.Count) return;
        _store.Program.steps.RemoveAt(_selectedStep);
        _selectedStep = Math.Min(_selectedStep, _store.Program.steps.Count - 1);
        _store.Save();
    }

    private void RunProgram() => StartProgram(true);

    private void StepProgram() => StartProgram(false);

    private void StartProgram(bool all)
    {
        if (_store == null || _runner.State != PendantSequenceRunner.RunState.Idle) return;
        var blocker = _jogger.Blocker();
        if (blocker != null)
        {
            _jogger.Say(blocker);
            return;
        }

        if (GhostParts.IsPhysical(_session.RobotDescription) &&
            !_jogger.Confirmed(all ? "run" : "step", "Press again within 5 s to run on the PHYSICAL robot."))
            return;

        _runner.OnChanged -= RefreshLists;
        _runner.OnChanged += RefreshLists;
        if (all) _runner.Run();
        else _runner.StepOnce();
    }

    private void Recover()
    {
        RecoverAsync();
    }

    private async void RecoverAsync()
    {
        var ack = await _session.RecoverRobot();
        if (this == null) return;
        _jogger.Say(!ack.Ok ? ack.Error : ack.Result == null ? "Recovering." : PendantJogger.Describe(ack.Result));
    }

    private void StopAll()
    {
        _jogger.ReleaseAll();
        HideGhost();
        _runner.Stop("Stopped with the Stop button.");
        _jogger.Say("Stop sent.");
    }
}
