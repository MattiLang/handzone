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
/// A one-line status bar (session kind, mode, control, latest message, Stop) and three tabs:
/// Jog (joint or Cartesian, hold or step), Poses (save, go with a ghost preview, add to the sequence) and
/// Sequence (pose, gripper and wait steps; run, step, stop).
/// Every element sits in a layout group sized to fit the canvas. Recovery on the physical robot, brakes and safety
/// settings stay in Desk.
/// </summary>
[RequireComponent(typeof(PendantJogger))]
public class PendantTablet : MonoBehaviour
{
    private enum Tab
    {
        Jog,
        Poses,
        Sequence
    }

    [Tooltip("The robot twin, for the ghost preview of saved poses. Found in the lab when empty.")]
    public RobotTwin twin;

    [Tooltip("Size of the screen [px]. The pages are laid out for 840 × 700.")]
    public Vector2 screenSize = new(840, 700);

    [Tooltip("Size of one screen pixel [m].")]
    public float metresPerPixel = 0.0005f;

    public Color ghostColour = new(1f, 0.85f, 0.2f, 0.35f);

    private const int MaxJoints = 7;
    private const int ListRows = 7;
    private const float MessageSeconds = 10f;
    private const float ConfirmSeconds = 5f; // a preview can be confirmed this long
    private const float ConfirmDeadTime = 0.3f; // a Confirm this soon after the preview press is a double tap
    private const double SameJointsTolerance = 0.01; // rad
    private static readonly string[] CartesianAxes = { "X", "Y", "Z", "Rx", "Ry", "Rz" };
    private static readonly Color FrameDefault = new(0.08f, 0.08f, 0.09f, 1f);

    private SessionClient _session;
    private PendantJogger _jogger;
    private PendantSequenceRunner _runner;
    private PendantProgramStore _store;
    private GhostArm _ghost;
    private readonly Dictionary<string, string> _playerNames = new();
    private Material _backMaterial;
    private bool _built;

    // frame and status bar
    private Image _border;
    private Image _kindBadge;
    private TMP_Text _kindLabel, _modeLabel, _controlLabel, _messageLabel, _deviceLabel;
    private PendantSafety _safety;
    private Button _takeControlButton, _recoverButton, _unlockButton;
    private string _stopResult; // the answer to the last STOP, shown while the latch is set

    // tabs
    private Tab _tab = Tab.Jog;
    private readonly Dictionary<Tab, Button> _tabButtons = new();
    private readonly Dictionary<Tab, GameObject> _pages = new();

    // segmented choices, recoloured every frame: (button, is it the current choice)
    private readonly List<(Button button, Func<bool> selected)> _segments = new();

    // jog page
    private bool _cartesian;
    private readonly List<Button> _jogButtons = new();
    private GameObject _jointArea, _cartesianArea, _frameRow, _linearStepRow, _angleStepRow;
    private readonly List<GameObject> _jointRows = new();
    private readonly List<TMP_Text> _jointValues = new();
    private readonly List<RectTransform> _jointMarkers = new();
    private readonly List<Image> _jointMarkerImages = new();
    private readonly List<TMP_Text> _translationValues = new();
    private TMP_Text _speedValue;

    // poses page
    private readonly List<(GameObject row, TMP_Text name, Button go, Button addStep, Button more)> _poseRows = new();
    private TMP_Text _posePageLabel;
    private GameObject _editRow;
    private TMP_InputField _renameInput;
    private Button _deleteButton;
    private int _posePage;
    private string _editPose;
    private bool _goLinear;
    private string _previewPose; // the pose the ghost shows
    private bool _previewLinear;
    private List<double> _previewStartQ;
    private float _previewPressTime;
    private string _planningPose; // a preview on its way
    private bool _moving;
    private string _goId; // the last Go's move id, for logging its final result

    /// <summary>Logs the final result of the last Go.</summary>
    private void LogGoResult(RobotResultOut result)
    {
        if (_goId == null || result.Id != _goId || result.Status == RobotResultStatusEnum.Accepted) return;
        _goId = null;
        PendantLog.Log($"Go result {PendantLog.Result(result)}; {PendantLog.Pose(_session)}");
    }

    // sequence page
    private readonly List<Button> _stepRows = new();
    private TMP_Text _stepPageLabel, _runnerLabel;
    private Button _addPoseButton, _motionButton, _waitLessButton, _waitMoreButton;
    private int _stepPage;
    private int _selectedStep = -1;
    private bool _pickingPose;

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
        _runner.OnChanged += RefreshLists;
        _session.OnUnityPlayerData += HandlePlayers;
        _session.OnRobotDescription += HandleDescription;
        _session.OnRobotResult += LogGoResult;

        BuildTablet();
        _built = true;
        ResetChoices();
        ShowTab(Tab.Jog);
        if (_session.RobotDescription != null) HandleDescription(_session.RobotDescription);
    }

    /// <summary>Students start from the predictable choices every time the tablet is shown: hold, base frame.</summary>
    private void OnEnable()
    {
        if (_built) ResetChoices();
    }

    private void ResetChoices()
    {
        _jogger.ReleaseAll("pendant choices reset (tablet shown)");
        _jogger.stepMode = false;
        _jogger.frame = PendantJogger.Frame.Base;
    }

    private void OnDestroy()
    {
        if (_session != null)
        {
            _session.OnUnityPlayerData -= HandlePlayers;
            _session.OnRobotDescription -= HandleDescription;
            _session.OnRobotResult -= LogGoResult;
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
        // Poses and sequences belong to one robot model; the user is "local" until the client knows who logs in.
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

        // A border in the session's colour on REHEARSAL and REAL, so the real robot is never taken for the simulator.
        _border = PendantUi.Image(rect, "Border", FrameDefault);
        PendantUi.Stretch(_border.rectTransform);
        var background = PendantUi.Image(rect, "Background", PendantUi.Background);
        PendantUi.Stretch(background.rectTransform, 8);
        var main = PendantUi.Stretch(PendantUi.Column(background.transform, "Main", 8, 12));

        BuildStatusBar(main);
        BuildTabs(main);

        var body = PendantUi.Rect(main, "Body");
        PendantUi.Size(body, -1, -1, 1, 1);
        _pages[Tab.Jog] = BuildJogPage(body);
        _pages[Tab.Poses] = BuildPosesPage(body);
        _pages[Tab.Sequence] = BuildSequencePage(body);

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
        _backMaterial = back.GetComponent<Renderer>().material;
        _backMaterial.color = FrameDefault;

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
        grab.selectExited.AddListener(_ => _jogger.ReleaseAll("tablet let go"));
    }

    private void BuildStatusBar(Transform parent)
    {
        var bar = PendantUi.Row(parent, "Status", 56, 8);
        _kindBadge = PendantUi.Image(bar, "Session kind", PendantUi.ButtonColour);
        PendantUi.Size(_kindBadge, 120);
        _kindLabel = PendantUi.Label(_kindBadge.transform, "-", 20, -1, TextAlignmentOptions.Center);
        PendantUi.Stretch(_kindLabel.rectTransform);
        _kindLabel.fontStyle = FontStyles.Bold;

        _modeLabel = PendantUi.Label(bar, "", 18, 170);
        _controlLabel = PendantUi.Label(bar, "", 18, 120, TextAlignmentOptions.MidlineLeft, PendantUi.Muted);
        _messageLabel = PendantUi.Label(bar, "", 17, -1, TextAlignmentOptions.MidlineLeft, PendantUi.Warning);
        _messageLabel.textWrappingMode = TextWrappingModes.NoWrap;
        _messageLabel.overflowMode = TextOverflowModes.Truncate; // the default font has no ellipsis glyph
        _takeControlButton = PendantUi.Button(bar, "Take control", 190, () => _session.TakeControlPermission(), null, 16);
        _recoverButton = PendantUi.Button(bar, "Recover", 110, Recover, PendantUi.Warning, 18);
        _unlockButton = PendantUi.Button(bar, "Unlock", 110, Unlock, PendantUi.Warning, 20);
        _unlockButton.gameObject.SetActive(false);

        // STOP is never disabled: the server accepts robot:stop from everyone, also without control or in an error.
        var stop = PendantUi.Button(bar, "STOP", 120, () => StopAll(), PendantUi.Danger, 28);
        stop.GetComponentInChildren<TMP_Text>().fontStyle = FontStyles.Bold;
    }

    private void BuildTabs(Transform parent)
    {
        var row = PendantUi.Row(parent, "Tabs", 44, 6);
        foreach (Tab tab in Enum.GetValues(typeof(Tab)))
            _tabButtons[tab] = PendantUi.Button(row, tab.ToString(), -1, () => ShowTab(tab));
        // The emergency stop and enabling device (training props), when the lab has them.
        _deviceLabel = PendantUi.Label(row, "", 18, 250, TextAlignmentOptions.MidlineRight, PendantUi.Muted);
        _deviceLabel.textWrappingMode = TextWrappingModes.NoWrap;
        _deviceLabel.gameObject.SetActive(false);

        // Pendant view: puts the user in front of the tablet (see PendantView); lit while on.
        var view = GetComponent<PendantView>();
        if (view == null) view = gameObject.AddComponent<PendantView>();
        var viewButton = PendantUi.Button(row, "View", 110, view.Toggle, null, 18);
        _segments.Add((viewButton, () => view.Active));
    }

    private static GameObject Page(Transform body, string name)
    {
        var page = PendantUi.Stretch(PendantUi.Column(body, name, 6));
        return page.gameObject;
    }

    /// <summary>A pair (or more) of buttons of which one is the current choice.</summary>
    private void Segment(Transform row, float width, params (string label, Func<bool> selected, Action choose)[] options)
    {
        foreach (var (label, selected, choose) in options)
        {
            var button = PendantUi.Button(row, label, width, choose, null, 18);
            _segments.Add((button, selected));
        }
    }

    // ---------------------------------------------------------------- jog page

    private GameObject BuildJogPage(Transform body)
    {
        var page = Page(body, "Jog");
        var content = PendantUi.Row(page.transform, "Content", -1, 12);
        PendantUi.Size(content, -1, -1, 1, 1);

        // left: the options
        var options = PendantUi.Column(content, "Options", 8);
        PendantUi.Size(options, 190);
        var modeRow = PendantUi.Row(options, "Mode", 48, 4);
        Segment(modeRow, 93,
            ("Joint", () => !_cartesian, () => SetCartesian(false)),
            ("Cartesian", () => _cartesian, () => SetCartesian(true)));
        _frameRow = PendantUi.Row(options, "Frame", 48, 4).gameObject;
        Segment(_frameRow.transform, 93,
            ("Base", () => _jogger.frame == PendantJogger.Frame.Base, () => SetFrame(PendantJogger.Frame.Base)),
            ("Tool", () => _jogger.frame == PendantJogger.Frame.Tool, () => SetFrame(PendantJogger.Frame.Tool)));
        var holdRow = PendantUi.Row(options, "Hold or step", 48, 4);
        Segment(holdRow, 93,
            ("Hold", () => !_jogger.stepMode, () => SetStepMode(false)),
            ("Step", () => _jogger.stepMode, () => SetStepMode(true)));
        _linearStepRow = PendantUi.Row(options, "Step length", 44, 4).gameObject;
        Segment(_linearStepRow.transform, 61,
            ("1 mm", () => _jogger.linearStep == 0, () => _jogger.linearStep = 0),
            ("5 mm", () => _jogger.linearStep == 1, () => _jogger.linearStep = 1),
            ("1 cm", () => _jogger.linearStep == 2, () => _jogger.linearStep = 2));
        _angleStepRow = PendantUi.Row(options, "Step angle", 44, 4).gameObject;
        Segment(_angleStepRow.transform, 93,
            ("1°", () => _jogger.angleStep == 0, () => _jogger.angleStep = 0),
            ("5°", () => _jogger.angleStep == 1, () => _jogger.angleStep = 1));

        // right: the jog buttons
        var right = PendantUi.Rect(content, "Buttons");
        PendantUi.Size(right, -1, -1, 1, 1);
        _jointArea = BuildJointArea(right);
        _cartesianArea = BuildCartesianArea(right);

        // bottom: speed
        var speed = PendantUi.Row(page.transform, "Speed", 44, 10);
        PendantUi.Label(speed, "Speed", 18, 70);
        var slider = PendantUi.Slider(speed, -1, 0.05f, 1f, _jogger.speed, v => _jogger.speed = v);
        PendantUi.Size(slider, -1, -1, 1);
        _speedValue = PendantUi.Label(speed, "", 18, 64, TextAlignmentOptions.MidlineRight);
        return page;
    }

    private GameObject BuildJointArea(Transform parent)
    {
        var area = PendantUi.Stretch(PendantUi.Column(parent, "Joints", 6));
        for (var i = 0; i < MaxJoints; i++)
        {
            var row = PendantUi.Row(area, $"J{i + 1}", 64, 8);
            PendantUi.Label(row, $"J{i + 1}", 22, 50);
            HoldButton(row, "-", RobotJogModeEnum.Joint, i, -1, 90);

            // the value, with a thin range bar under it
            var middle = PendantUi.Column(row, "Value", 2);
            PendantUi.Size(middle, -1, -1, 1);
            var value = PendantUi.Label(middle, "-", 20, -1, TextAlignmentOptions.Center);
            PendantUi.Size(value, -1, 38, 1);
            _jointValues.Add(value);
            var bar = PendantUi.Image(middle, "Range", PendantUi.Panel);
            PendantUi.Size(bar, -1, 10, 1);
            var marker = PendantUi.Image(bar.transform, "Position", PendantUi.Selected);
            marker.rectTransform.anchorMin = new Vector2(0.5f, 0);
            marker.rectTransform.anchorMax = new Vector2(0.5f, 1);
            marker.rectTransform.sizeDelta = new Vector2(8, 0);
            _jointMarkers.Add(marker.rectTransform);
            _jointMarkerImages.Add(marker);

            HoldButton(row, "+", RobotJogModeEnum.Joint, i, 1, 90);
            _jointRows.Add(row.gameObject);
        }

        return area.gameObject;
    }

    private GameObject BuildCartesianArea(Transform parent)
    {
        var area = PendantUi.Stretch(PendantUi.Row(parent, "Cartesian", -1, 12));
        area.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.UpperLeft;
        area.GetComponent<HorizontalLayoutGroup>().childForceExpandHeight = false;
        for (var block = 0; block < 2; block++)
        {
            var column = PendantUi.Column(area, block == 0 ? "Move" : "Turn", 8);
            PendantUi.Size(column, -1, -1, 1);
            PendantUi.Label(column, block == 0 ? "Move (TCP position, mm)" : "Turn (about the TCP)", 17, -1,
                TextAlignmentOptions.MidlineLeft, PendantUi.Muted);
            for (var i = block * 3; i < block * 3 + 3; i++)
            {
                var row = PendantUi.Row(column, CartesianAxes[i], 80, 6);
                PendantUi.Label(row, CartesianAxes[i], 20, 36);
                HoldButton(row, "-", RobotJogModeEnum.Cartesian, i, -1, 75);
                // Rotations show no value: roll at the ready pose is exactly 180° and would flip sign.
                var value = PendantUi.Label(row, "", 18, 80, TextAlignmentOptions.Center);
                if (i < 3) _translationValues.Add(value);
                HoldButton(row, "+", RobotJogModeEnum.Cartesian, i, 1, 75);
            }
        }

        return area.gameObject;
    }

    private void HoldButton(Transform row, string text, RobotJogModeEnum mode, int axis, int direction, float width)
    {
        var button = PendantUi.Button(row, text, width, null, null, 32);
        var hold = button.gameObject.AddComponent<PendantHoldButton>();
        hold.jogger = _jogger;
        hold.mode = mode;
        hold.axis = axis;
        hold.direction = direction;
        _jogButtons.Add(button);
    }

    private void SetCartesian(bool cartesian)
    {
        _jogger.ReleaseAll("joint/cartesian switched");
        _cartesian = cartesian;
    }

    private void SetFrame(PendantJogger.Frame frame)
    {
        _jogger.ReleaseAll("frame switched");
        _jogger.frame = frame;
    }

    private void SetStepMode(bool step)
    {
        _jogger.ReleaseAll("step mode switched");
        _jogger.stepMode = step;
    }

    // ---------------------------------------------------------------- poses page

    private GameObject BuildPosesPage(Transform body)
    {
        var page = Page(body, "Poses");
        var top = PendantUi.Row(page.transform, "Top", 46, 6);
        PendantUi.Button(top, "Save current pose", 220, SaveCurrentPose, PendantUi.Good);
        PendantUi.Label(top, "Go:", 18, 40, TextAlignmentOptions.MidlineRight);
        Segment(top, 90,
            ("joints", () => !_goLinear, () => SetGoLinear(false)),
            ("line", () => _goLinear, () => SetGoLinear(true)));
        PendantUi.Label(top, "", 16);
        PendantUi.Button(top, "<", 50, () => { _posePage--; RefreshLists(); });
        _posePageLabel = PendantUi.Label(top, "", 17, 70, TextAlignmentOptions.Center);
        PendantUi.Button(top, ">", 50, () => { _posePage++; RefreshLists(); });

        for (var i = 0; i < ListRows; i++)
        {
            var index = i;
            var row = PendantUi.Row(page.transform, $"Pose row {i}", 52, 6);
            var nameBox = PendantUi.Image(row, "Name", PendantUi.Panel);
            PendantUi.Size(nameBox, -1, -1, 1);
            var name = PendantUi.Label(nameBox.transform, "", 18);
            PendantUi.Stretch(name.rectTransform, 8);
            name.textWrappingMode = TextWrappingModes.NoWrap;
            var go = PendantUi.Button(row, "Go", 120, () => GoPressed(index), null, 18);
            var add = PendantUi.Button(row, "+ Seq", 100, () => AddPoseStepFromRow(index), null, 18);
            var more = PendantUi.Button(row, "...", 60, () => EditPose(index), null, 18);
            _poseRows.Add((row.gameObject, name, go, add, more));
        }

        var edit = PendantUi.Row(page.transform, "Edit", 46, 6);
        _renameInput = PendantUi.Input(edit, -1, "");
        PendantUi.Button(edit, "Rename", 110, RenamePose);
        _deleteButton = PendantUi.Button(edit, "Delete", 100, DeletePose, PendantUi.Danger);
        PendantUi.Button(edit, "Close", 90, () => { _editPose = null; RefreshLists(); });
        _editRow = edit.gameObject;
        _editRow.SetActive(false);
        return page;
    }

    private void SetGoLinear(bool linear)
    {
        _goLinear = linear;
        HideGhost();
    }

    // ---------------------------------------------------------------- sequence page

    private GameObject BuildSequencePage(Transform body)
    {
        var page = Page(body, "Sequence");
        for (var i = 0; i < ListRows; i++)
        {
            var index = i;
            var row = PendantUi.Row(page.transform, $"Step row {i}", 46, 0);
            var button = PendantUi.Button(row, "", -1, () => StepRowPressed(index), null, 18);
            button.GetComponentInChildren<TMP_Text>().alignment = TextAlignmentOptions.MidlineLeft;
            _stepRows.Add(button);
        }

        var add = PendantUi.Row(page.transform, "Add", 46, 6);
        _addPoseButton = PendantUi.Button(add, "+ Pose", 110, TogglePosePicker, PendantUi.Good, 18);
        PendantUi.Button(add, "+ Open", 100, () => AddStep(new PendantStep { kind = PendantStepKind.GripperOpen }), null, 18);
        PendantUi.Button(add, "+ Close", 100, () => AddStep(new PendantStep { kind = PendantStepKind.GripperClose }), null, 18);
        PendantUi.Button(add, "+ Grasp", 100, () => AddStep(new PendantStep { kind = PendantStepKind.GripperGrasp }), null, 18);
        PendantUi.Button(add, "+ Wait", 90, () => AddStep(new PendantStep { kind = PendantStepKind.Wait, seconds = 1 }), null, 18);
        PendantUi.Label(add, "", 16);
        PendantUi.Button(add, "<", 50, () => { _stepPage--; RefreshLists(); });
        _stepPageLabel = PendantUi.Label(add, "", 17, 70, TextAlignmentOptions.Center);
        PendantUi.Button(add, ">", 50, () => { _stepPage++; RefreshLists(); });

        var edit = PendantUi.Row(page.transform, "Edit", 46, 6);
        PendantUi.Button(edit, "Up", 80, () => MoveStep(-1));
        PendantUi.Button(edit, "Down", 90, () => MoveStep(1));
        PendantUi.Button(edit, "Remove", 110, RemoveStep, PendantUi.Danger);
        _motionButton = PendantUi.Button(edit, "", 160, ToggleStepMotion);
        _waitLessButton = PendantUi.Button(edit, "Wait -", 100, () => ChangeWait(-0.5));
        _waitMoreButton = PendantUi.Button(edit, "Wait +", 100, () => ChangeWait(0.5));

        var run = PendantUi.Row(page.transform, "Run", 46, 6);
        PendantUi.Button(run, "Run", 120, () => StartSequence(true), PendantUi.Good);
        PendantUi.Button(run, "Step", 120, () => StartSequence(false));
        PendantUi.Button(run, "Stop", 120, () => _runner.Stop("Sequence stopped (Stop button on the Sequence tab)."), PendantUi.Danger);
        _runnerLabel = PendantUi.Label(run, "", 17, -1, TextAlignmentOptions.MidlineLeft, PendantUi.Muted);
        return page;
    }

    // ================================================================ updating

    private void ShowTab(Tab tab)
    {
        _jogger.ReleaseAll("tab changed");
        _tab = tab;
        foreach (var pair in _pages) pair.Value.SetActive(pair.Key == tab);
        HideGhost();
        _pickingPose = false;
        RefreshLists();
    }

    private void Update()
    {
        var description = _session.RobotDescription;
        var state = _session.RobotState;
        UpdateStatus(description, state);

        foreach (var pair in _tabButtons)
            PendantUi.SetButton(pair.Value, null, pair.Key == _tab ? PendantUi.Selected : PendantUi.ButtonColour);
        foreach (var (button, selected) in _segments)
            PendantUi.SetButton(button, null, selected() ? PendantUi.Selected : PendantUi.ButtonColour);

        if (_tab == Tab.Jog) UpdateJog(description, state);
        if (_tab == Tab.Poses) UpdatePoses(state);
        if (_tab == Tab.Sequence) UpdateSequence();
    }

    private void UpdateStatus(RobotDescriptionOut description, RobotStateOut state)
    {
        var frame = FrameDefault;
        if (description == null)
        {
            _kindLabel.text = "-";
            _kindBadge.color = PendantUi.ButtonColour;
        }
        else if (GhostParts.IsRehearsal(description))
        {
            _kindLabel.text = "REHEARSAL";
            _kindBadge.color = frame = PendantUi.Warning;
        }
        else if (description.SessionKind == RobotSessionKindEnum.Physical)
        {
            _kindLabel.text = "REAL";
            _kindBadge.color = frame = PendantUi.Danger;
        }
        else
        {
            _kindLabel.text = "SIM";
            _kindBadge.color = PendantUi.Good;
        }

        _border.color = frame;
        if (_backMaterial != null) _backMaterial.color = frame;

        // Moving or not comes from the mode, never from dq (the simulator reports dq noise while still).
        // After release the arm brakes for up to about 0.5 s while the mode is still "jogging".
        _modeLabel.text = state == null ? "No robot"
            : state.Mode == "jogging" && !_jogger.Holding ? "stopping..."
            : state.Mode;

        var owner = _session.PendantOwner;
        var mine = !string.IsNullOrEmpty(owner) && owner == _session.ClientId;
        var ownerName = string.IsNullOrEmpty(owner) ? null
            : _playerNames.TryGetValue(owner, out var name) && !string.IsNullOrEmpty(name) ? name : "someone";
        _controlLabel.text = string.IsNullOrEmpty(owner) ? "Control: open" : mine ? "Control: you" : $"Control: {ownerName}";
        var otherHasControl = !string.IsNullOrEmpty(owner) && !mine;
        _takeControlButton.gameObject.SetActive(otherHasControl);
        if (otherHasControl) PendantUi.SetButton(_takeControlButton, $"Take from {ownerName}");

        // An error: students ask the instructor; Recover only where anyone may use it (the simulator).
        var error = state?.Mode == "error";
        var physical = GhostParts.IsPhysical(description);
        _recoverButton.gameObject.SetActive(error && !physical);
        _unlockButton.gameObject.SetActive(_jogger.StopLatched);
        _safety ??= GetComponent<PendantSafety>();
        var deviceHeld = _safety != null && (_safety.EStopPressed || _safety.StoppedByOperator);
        _unlockButton.interactable = !deviceHeld;
        _deviceLabel.gameObject.SetActive(_safety != null);
        if (_safety != null)
        {
            _deviceLabel.text = _safety.StatusText(out var deviceColour);
            _deviceLabel.color = deviceColour;
        }

        if (_jogger.StopLatched && deviceHeld)
        {
            _messageLabel.text = _safety.EStopPressed
                ? "EMERGENCY STOP pressed: twist the mushroom to release it, then Unlock."
                : "Stopped by operator: release the stop device, then Unlock.";
            _messageLabel.color = PendantUi.Danger;
        }
        else if (_jogger.StopLatched)
        {
            // Stays until Unlock: the student must decide to move the robot again.
            _messageLabel.text = $"{_stopResult ?? "STOPPED."} Press Unlock to move again.";
            _messageLabel.color = PendantUi.Danger;
        }
        else if (error)
        {
            _messageLabel.text = (string.IsNullOrEmpty(state.Error) ? "Robot error" : $"Error: {state.Error}") +
                                 (physical ? " - ask the instructor." : "");
            _messageLabel.color = PendantUi.Danger;
        }
        else
        {
            var recent = Time.unscaledTime - _jogger.MessageTime < MessageSeconds;
            _messageLabel.text = recent ? _jogger.Message : _jogger.Blocker() ?? "";
            _messageLabel.color = PendantUi.Warning;
        }
    }

    private void UpdateJog(RobotDescriptionOut description, RobotStateOut state)
    {
        _jointArea.SetActive(!_cartesian);
        _cartesianArea.SetActive(_cartesian);
        _frameRow.SetActive(_cartesian);
        _linearStepRow.SetActive(_jogger.stepMode && _cartesian);
        _angleStepRow.SetActive(_jogger.stepMode);
        _speedValue.text = $"{_jogger.speed:P0}";

        var blocker = _jogger.Blocker();
        foreach (var b in _jogButtons) b.interactable = blocker == null;
        if (state?.Q == null || description == null) return;

        if (!_cartesian)
        {
            for (var i = 0; i < MaxJoints && i < state.Q.Count; i++)
            {
                var q = state.Q[i];
                _jointValues[i].text = $"{PendantMath.Deg(q):F1}°";
                if (description.QMin == null || description.QMax == null || i >= description.QMin.Count) continue;
                double min = description.QMin[i], max = description.QMax[i];
                var t = (float)Math.Clamp((q - min) / (max - min), 0, 1);
                _jointMarkers[i].anchorMin = new Vector2(t, 0);
                _jointMarkers[i].anchorMax = new Vector2(t, 1);
                var nearLimit = Math.Min(q - min, max - q) < PendantMath.Rad(5);
                _jointMarkerImages[i].color = nearLimit ? PendantUi.Danger : PendantUi.Selected;
            }
        }
        else if (state.TcpPosition != null && state.TcpPosition.Count >= 3)
        {
            for (var i = 0; i < 3; i++) _translationValues[i].text = $"{state.TcpPosition[i] * 1000:F1}";
        }
    }

    // ================================================================ poses

    private void RefreshLists()
    {
        if (!_built) return;
        RefreshPoseRows();
        RefreshStepRows();
    }

    private void RefreshPoseRows()
    {
        var poses = _store?.Program.poses ?? new List<PendantPose>();
        var pages = Math.Max(1, (poses.Count + ListRows - 1) / ListRows);
        _posePage = Math.Clamp(_posePage, 0, pages - 1);
        _posePageLabel.text = $"{_posePage + 1} / {pages}";
        for (var i = 0; i < ListRows; i++)
        {
            var index = _posePage * ListRows + i;
            var (row, name, go, add, more) = _poseRows[i];
            var exists = index < poses.Count;
            row.SetActive(exists || (i == 0 && poses.Count == 0));
            go.gameObject.SetActive(exists);
            add.gameObject.SetActive(exists);
            more.gameObject.SetActive(exists);
            if (!exists)
            {
                name.text = _store == null ? "Waiting for the robot." : "No saved poses yet: jog the robot, then Save current pose.";
                continue;
            }

            var pose = poses[index];
            var where = pose.tcpPosition == null ? ""
                : $"  ({pose.tcpPosition[0] * 1000:F0}, {pose.tcpPosition[1] * 1000:F0}, {pose.tcpPosition[2] * 1000:F0}) mm";
            name.text = pose.name + where;
        }

        if (_store?.Find(_editPose) == null) _editPose = null;
        _editRow.SetActive(_editPose != null);
        if (_editPose != null) _renameInput.SetTextWithoutNotify(_editPose);
    }

    private PendantPose PoseAtRow(int row)
    {
        var index = _posePage * ListRows + row;
        var poses = _store?.Program.poses;
        return poses != null && index < poses.Count ? poses[index] : null;
    }

    private void UpdatePoses(RobotStateOut state)
    {
        // The preview expires after 5 s or when the robot moves; the ghost goes with it.
        if (_previewPose != null && !PreviewValid(state)) HideGhost();
        for (var i = 0; i < ListRows; i++)
        {
            var pose = PoseAtRow(i);
            var go = _poseRows[i].go;
            if (pose == null) continue;
            if (pose.name == _planningPose)
            {
                PendantUi.SetButton(go, "Planning", PendantUi.ButtonColour);
                go.interactable = false;
            }
            else if (pose.name == _previewPose)
            {
                PendantUi.SetButton(go, "Confirm", PendantUi.Good);
                go.interactable = !_moving && Time.unscaledTime - _previewPressTime >= ConfirmDeadTime;
            }
            else
            {
                PendantUi.SetButton(go, "Go", PendantUi.ButtonColour);
                go.interactable = !_moving && _planningPose == null;
            }
        }
    }

    /// <summary>The ghost shows a pose planned from where the robot still is, within the confirm time.</summary>
    private bool PreviewValid(RobotStateOut state) =>
        _previewPose != null && _previewLinear == _goLinear && state?.Q != null &&
        Time.unscaledTime - _previewPressTime < ConfirmSeconds &&
        GhostParts.MaxAbsDifference(state.Q, _previewStartQ) < SameJointsTolerance;

    private void SaveCurrentPose()
    {
        var state = _session.RobotState;
        if (_store == null || state?.Q == null)
        {
            _jogger.Say("No robot state yet.");
            return;
        }

        var pose = _store.AddPose(state.Q, state.TcpPosition, state.TcpOrientation);
        _posePage = (_store.Program.poses.Count - 1) / ListRows;
        _jogger.Say($"Saved {pose.name}.");
        RefreshLists();
    }

    /// <summary>Go: the first press shows the ghost; the button then reads Confirm and the second press moves.</summary>
    private void GoPressed(int row)
    {
        var pose = PoseAtRow(row);
        if (pose == null) return;
        if (pose.name == _previewPose && PreviewValid(_session.RobotState))
        {
            if (Time.unscaledTime - _previewPressTime < ConfirmDeadTime) return; // a double tap
            ConfirmGo(pose);
        }
        else
        {
            PreviewPose(pose);
        }
    }

    private async void PreviewPose(PendantPose pose)
    {
        var state = _session.RobotState;
        if (state?.Q == null) return;
        // A preview moves nothing, so it needs no enabling device; Confirm does.
        var blocker = _jogger.Blocker(motion: false);
        if (blocker != null)
        {
            _jogger.Say(blocker);
            return;
        }

        var linear = _goLinear;
        var target = PendantSequenceRunner.TargetFor(pose, linear, out var why);
        if (target == null)
        {
            _jogger.Say(why);
            return;
        }

        HideGhost();
        _planningPose = pose.name;
        _previewPressTime = Time.unscaledTime;
        var startQ = new List<double>(state.Q);
        var ack = await _session.PreviewRobot(target);
        if (this == null) return;
        var stillWanted = _planningPose == pose.name && linear == _goLinear && _tab == Tab.Poses;
        _planningPose = null;
        if (!stillWanted) return;
        if (!ack.Ok || ack.Result == null)
        {
            _jogger.Say(ack.Error ?? "No preview from the robot.");
            return;
        }

        var result = ack.Result;
        if (result.Status is RobotResultStatusEnum.Rejected or RobotResultStatusEnum.Aborted || result.QGoal == null)
        {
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
        _jogger.Say($"The ghost shows {pose.name}. Press Confirm within 5 s to move there.");
    }

    /// <summary>Preview then Confirm is the two-press rule for Go, also on REHEARSAL and REAL.</summary>
    private async void ConfirmGo(PendantPose pose)
    {
        var blocker = _jogger.Blocker();
        if (blocker != null)
        {
            _jogger.Say(blocker);
            return;
        }

        var target = PendantSequenceRunner.TargetFor(pose, _previewLinear, out _);
        HideGhost();
        _moving = true;
        PendantLog.Log($"Go sent: {pose.name} ({(_previewLinear ? "linear" : "joints")}), speed {_jogger.speed:0.00}; " +
                       PendantLog.Pose(_session));
        var ack = await _session.MoveRobot(target, _jogger.speed);
        _moving = false;
        if (this == null) return;
        PendantLog.Log(ack.Ok ? $"Go answer {PendantLog.Result(ack.Result)}" : $"Go not accepted: {ack.Error}");
        if (ack.Ok && ack.Result != null && ack.Result.Status == RobotResultStatusEnum.Accepted) _goId = ack.Result.Id;
        if (!ack.Ok) _jogger.Say(ack.Error);
        else if (ack.Result?.Status == RobotResultStatusEnum.Rejected) _jogger.Say(PendantJogger.Describe(ack.Result));
        else _jogger.Say($"Moving to {pose.name}.");
    }

    private void HideGhost()
    {
        _previewPose = null;
        _planningPose = null;
        if (_ghost != null) _ghost.Visible = false;
    }

    private void EditPose(int row)
    {
        var pose = PoseAtRow(row);
        if (pose == null) return;
        _editPose = _editPose == pose.name ? null : pose.name;
        RefreshLists();
    }

    private void RenamePose()
    {
        var pose = _store?.Find(_editPose);
        if (pose == null) return;
        if (!_store.Rename(pose, _renameInput.text))
        {
            _jogger.Say("That name is empty or already used.");
            return;
        }

        if (_previewPose == _editPose) HideGhost();
        _editPose = pose.name;
        RefreshLists();
    }

    private void DeletePose()
    {
        var pose = _store?.Find(_editPose);
        if (pose == null) return;
        if (!_jogger.Confirmed(_deleteButton, $"Press Delete again to delete {pose.name} (and its sequence steps).")) return;
        if (_previewPose == pose.name) HideGhost();
        _editPose = null;
        _store.Delete(pose);
        _jogger.Say($"Deleted {pose.name}.");
    }

    private void AddPoseStepFromRow(int row)
    {
        var pose = PoseAtRow(row);
        if (pose == null) return;
        AddStep(new PendantStep { kind = _goLinear ? PendantStepKind.MoveLinear : PendantStepKind.MoveJoints, pose = pose.name },
            atEnd: true);
    }

    // ================================================================ sequence

    private void RefreshStepRows()
    {
        if (_pickingPose)
        {
            // The step list shows the saved poses to pick from.
            var poses = _store?.Program.poses ?? new List<PendantPose>();
            var pages = Math.Max(1, (poses.Count + ListRows - 1) / ListRows);
            _stepPage = Math.Clamp(_stepPage, 0, pages - 1);
            _stepPageLabel.text = $"{_stepPage + 1} / {pages}";
            for (var i = 0; i < ListRows; i++)
            {
                var index = _stepPage * ListRows + i;
                var row = _stepRows[i];
                row.gameObject.SetActive(index < poses.Count || i == 0);
                row.interactable = index < poses.Count;
                PendantUi.SetButton(row, index < poses.Count ? $"   Pick: {poses[index].name}" : "No saved poses yet (Poses tab).",
                    index < poses.Count ? PendantUi.ButtonColour : PendantUi.Panel);
            }

            return;
        }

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
                var next = _runner.State == PendantSequenceRunner.RunState.Idle && index == _runner.Current && steps.Count > 1;
                var marker = running ? "> " : next ? "- " : "   ";
                PendantUi.SetButton(row, $"{marker}{index + 1}. {steps[index].Describe()}",
                    index == _selectedStep ? PendantUi.Selected : running ? PendantUi.Good : PendantUi.ButtonColour);
            }
            else
            {
                row.interactable = false;
                PendantUi.SetButton(row, "No steps yet: + Pose, or + Seq on the Poses tab.", PendantUi.Panel);
            }
        }
    }

    private void UpdateSequence()
    {
        _runnerLabel.text = _runner.Message;
        PendantUi.SetButton(_addPoseButton, _pickingPose ? "Cancel" : "+ Pose", _pickingPose ? PendantUi.ButtonColour : PendantUi.Good);

        var step = _store != null && _selectedStep >= 0 && _selectedStep < _store.Program.steps.Count && !_pickingPose
            ? _store.Program.steps[_selectedStep]
            : null;
        var isMove = step?.kind is PendantStepKind.MoveJoints or PendantStepKind.MoveLinear;
        _motionButton.gameObject.SetActive(isMove);
        if (isMove) PendantUi.SetButton(_motionButton, step.kind == PendantStepKind.MoveLinear ? "Motion: line" : "Motion: joints");
        _waitLessButton.gameObject.SetActive(step?.kind == PendantStepKind.Wait);
        _waitMoreButton.gameObject.SetActive(step?.kind == PendantStepKind.Wait);
    }

    private void TogglePosePicker()
    {
        if (_runner.State != PendantSequenceRunner.RunState.Idle) return;
        _pickingPose = !_pickingPose;
        _stepPage = 0;
        RefreshLists();
    }

    private void StepRowPressed(int row)
    {
        var index = _stepPage * ListRows + row;
        if (_pickingPose)
        {
            var poses = _store?.Program.poses;
            if (poses == null || index >= poses.Count) return;
            _pickingPose = false;
            AddStep(new PendantStep { kind = PendantStepKind.MoveJoints, pose = poses[index].name });
            return;
        }

        if (_store == null || index >= _store.Program.steps.Count) return;
        _selectedStep = _selectedStep == index ? -1 : index;
        RefreshLists();
    }

    /// <summary>Adds a step after the selected one, or at the end.</summary>
    private void AddStep(PendantStep step, bool atEnd = false)
    {
        if (_store == null) return;
        if (_runner.State != PendantSequenceRunner.RunState.Idle)
        {
            _jogger.Say("Stop the sequence first.");
            return;
        }

        var steps = _store.Program.steps;
        var at = !atEnd && _selectedStep >= 0 && _selectedStep < steps.Count ? _selectedStep + 1 : steps.Count;
        steps.Insert(at, step);
        _selectedStep = at;
        _stepPage = at / ListRows;
        _store.Save();
        _jogger.Say($"Sequence step {at + 1}: {step.Describe()}.");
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

    private void ToggleStepMotion()
    {
        if (_store == null || _runner.State != PendantSequenceRunner.RunState.Idle) return;
        if (_selectedStep < 0 || _selectedStep >= _store.Program.steps.Count) return;
        var step = _store.Program.steps[_selectedStep];
        step.kind = step.kind == PendantStepKind.MoveJoints ? PendantStepKind.MoveLinear : PendantStepKind.MoveJoints;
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

    private void StartSequence(bool all)
    {
        if (_store == null || _runner.State != PendantSequenceRunner.RunState.Idle) return;
        _pickingPose = false;
        var blocker = _jogger.Blocker();
        if (blocker != null)
        {
            _jogger.Say(blocker);
            return;
        }

        if (GhostParts.IsPhysical(_session.RobotDescription) &&
            !_jogger.Confirmed(all ? "run" : "step", "Press again within 5 s to run on the PHYSICAL robot."))
            return;

        if (all) _runner.Run();
        else _runner.StepOnce();
    }

    private async void Recover()
    {
        var ack = await _session.RecoverRobot();
        if (this == null) return;
        _jogger.Say(!ack.Ok ? ack.Error : ack.Result == null ? "Recovering." : PendantJogger.Describe(ack.Result));
    }

    /// <summary>
    /// STOP: a controlled stop of arm and gripper (robot:stop; the driver brakes to rest and ends every command).
    /// It is not the robot's emergency stop device. The answer says whether the driver confirmed it.
    /// </summary>
    public async void StopAll(string why = "Stopped with the STOP button.")
    {
        // Latch, and end the hold and the sequence, BEFORE robot:stop goes out, so no jog refresh follows the stop
        // and nothing moves again until the student presses Unlock.
        _jogger.StopLatched = true;
        _stopResult = "STOPPING...";
        _jogger.ReleaseAll($"stop latched: {why}");
        HideGhost();
        _runner.Stop(why, sendStop: false);
        _jogger.Say("Stopping...");
        var ack = await _session.StopRobotConfirmed($"pendant StopAll: {why}");
        if (this == null) return;
        var message = ack.Ok ? "Robot stopped." : $"STOP failed: {ack.Error}";
        PendantLog.Log($"STOP answered: {message}; {PendantLog.Pose(_session)}");
        _stopResult = ack.Ok ? "STOPPED." : $"STOP NOT CONFIRMED: {ack.Error}.";
        _jogger.Say(message);
    }

    /// <summary>
    /// The enabling device left its middle position (released, squeezed hard, dropped or pulled away by its cable):
    /// stop what this pendant has moving, without the STOP latch (no Unlock needed, like the real device).
    /// A velocity jog only loses its hold, so the driver's 200 ms deadman brings the arm to rest, as when the jog
    /// button is released. A step, Go, sequence or other move ("moving") gets robot:stop.
    /// Nothing moving: nothing is sent; new commands are refused by <see cref="PendantJogger.Blocker"/>.
    /// </summary>
    public async void StopMotion(string why)
    {
        if (_session == null || _jogger == null || _runner == null) return;
        var sequence = _runner.State != PendantSequenceRunner.RunState.Idle;
        var commanded = sequence || _moving || _jogger.StepActive || _session.RobotState?.Mode == "moving";
        if (!commanded && !_jogger.Holding) return;

        _jogger.ReleaseAll($"enabling device: {why}");
        HideGhost();
        if (sequence) _runner.Stop(why, sendStop: false);
        if (!commanded)
        {
            _jogger.Say(why);
            return;
        }

        _jogger.Say($"{why} Stopping...");
        var ack = await _session.StopRobotConfirmed($"enabling device left position 1 during a commanded move: {why}");
        if (this == null) return;
        PendantLog.Log($"STOP answered: {(ack.Ok ? "robot stopped" : ack.Error)}; {PendantLog.Pose(_session)}");
        _jogger.Say(ack.Ok ? $"{why} Robot stopped." : $"{why} STOP failed: {ack.Error}");
    }

    public void Say(string message) => _jogger.Say(message);

    /// <summary>Releases the STOP latch: the student chooses to move the robot again.</summary>
    private void Unlock()
    {
        _safety ??= GetComponent<PendantSafety>();
        if (_safety != null && (_safety.EStopPressed || _safety.StoppedByOperator))
        {
            _jogger.Say(_safety.EStopPressed
                ? "Release the emergency stop first: grab the mushroom and twist it."
                : "Release the stop device first.");
            return;
        }

        _jogger.StopLatched = false;
        _stopResult = null;
        _jogger.Say("Unlocked: the robot can be moved again.");
    }
}
