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
using System.Threading.Tasks;
using Schema.Socket.Robot;
using Schema.Socket.Unity;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.UI;

#endregion

/// <summary>
/// The FR3 training pendant: a grabbable world-space tablet (built in code at start), laid out like Franka Desk so
/// students recognise the real thing. It is HANDZONe's own and not Franka software.
/// Left: the timeline with the current task's blocks, a message bar, and the library (tasks and apps). A strip in the
/// robot's light colour. Right: the sidebar with a live view, the system state and the workflow chosen on the rail:
/// PROG (Teach, Test, Jog) or EXEC (Run).
/// Different from Desk on purpose: View and the session kind (with its coloured border) are always visible, STOP (with
/// Reset) is there on a physical robot (Desk only has a Stop button for a running task), Cartesian jogging sits on the Jog page (Desk has X, Y, Z buttons and the choice of frame in its Fine Adjust
/// Pose window), saved poses have a ghost preview, and the enabling device is needed in EXEC as well (when the lab
/// requires it). As in Desk: the Joints switch, also after an emergency stop, and KEEP PRESSED TO TEST. Recovery on the physical robot, brakes and safety settings stay in Desk.
/// </summary>
[RequireComponent(typeof(PendantJogger))]
public class PendantTablet : MonoBehaviour
{
    private enum Flow
    {
        Teach,
        Test,
        Jog,
        Run
    }

    [Tooltip("The robot twin, for the live view and the ghost preview of saved poses. Found in the lab when empty.")]
    public RobotTwin twin;

    [Tooltip("Size of the screen [px]. The pages are laid out for 1200 × 720.")]
    public Vector2 screenSize = new(1200, 720);

    [Tooltip("Size of one screen pixel [m].")]
    public float metresPerPixel = 0.00045f;

    public Color ghostColour = new(1f, 0.85f, 0.2f, 0.35f);

    [Tooltip("Where the sidebar's live view looks from, and at (robot base frame: x forward, y left, z up) [m].")]
    public Vector3 liveViewFrom = new(1.45f, -0.95f, 0.85f);
    public Vector3 liveViewAt = new(0.22f, 0f, 0.36f);

    private const int MaxJoints = 7;
    private const int PoseRows = 5;
    private const int TaskRows = 3;
    private const int TileColumns = 8, TileRows = 3;
    private const int Tiles = TileColumns * TileRows;
    private const float MessageSeconds = 10f;
    private const float ConfirmSeconds = 5f; // a preview can be confirmed this long
    private const float ConfirmDeadTime = 0.3f; // a Confirm this soon after the preview press is a double tap
    private const double SameJointsTolerance = 0.01; // rad
    private static readonly string[] CartesianAxes = { "X", "Y", "Z", "Rx", "Ry", "Rz" };
    private static readonly PendantStepKind[] Apps =
    {
        PendantStepKind.MoveJoints, PendantStepKind.MoveLinear, PendantStepKind.GripperOpen,
        PendantStepKind.GripperClose, PendantStepKind.GripperGrasp, PendantStepKind.Wait
    };

    private static readonly Color FrameDefault = new(0.08f, 0.08f, 0.09f, 1f);
    // the look: dark bar, rail and sidebar around a light timeline and library
    private static readonly Color Bar = new Color32(0x14, 0x23, 0x2A, 0xFF);
    private static readonly Color Side = new Color32(0x2C, 0x3E, 0x46, 0xFF);
    private static readonly Color SideRow = new Color32(0x3A, 0x4D, 0x56, 0xFF);
    private static readonly Color RailButton = new Color32(0x22, 0x35, 0x3D, 0xFF);
    private static readonly Color Paper = new Color32(0xFB, 0xFB, 0xFB, 0xFF);
    private static readonly Color Library = new Color32(0xEB, 0xEE, 0xEF, 0xFF);
    private static readonly Color LibraryRow = new Color32(0xD3, 0xDB, 0xDE, 0xFF);
    private static readonly Color Ink = new Color32(0x22, 0x33, 0x3A, 0xFF);
    private static readonly Color Blue = new Color32(0x1F, 0x6F, 0xD6, 0xFF);
    private static readonly Color Green = new Color32(0x16, 0x8A, 0x55, 0xFF);
    private static readonly Color Notice = new Color32(0xDC, 0xEE, 0xF8, 0xFF);
    private static readonly Color Picked = new Color32(0xB9, 0xD6, 0xF5, 0xFF);
    private static readonly Color FailedTile = new Color32(0xF4, 0xB4, 0xB0, 0xFF);
    private static readonly Color RunningTile = new Color32(0xA9, 0xE2, 0xC3, 0xFF);

    private SessionClient _session;
    private PendantJogger _jogger;
    private PendantSequenceRunner _runner;
    private PendantProgramStore _store;
    private GhostArm _ghost;
    private readonly Dictionary<string, string> _playerNames = new();
    private Material _backMaterial;
    private bool _built;

    // frame, top bar and message bar
    private Image _border;
    private Image _kindBadge, _noticeBar, _strip;
    private TMP_Text _kindLabel, _modeLabel, _controlLabel, _messageLabel, _deviceLabel;
    private PendantSafety _safety;
    private FR3BaseLights _lights;
    private Button _takeControlButton, _recoverButton, _resetButton, _stopButton;
    private string _stopResult; // the answer to the last STOP, shown while the latch is set

    // mode and workflow
    private Flow _flow = Flow.Teach;
    private Flow _lastProgFlow = Flow.Teach;
    private readonly Dictionary<Flow, GameObject> _pages = new();
    private readonly Dictionary<Flow, Button> _flowButtons = new();
    private TMP_Text _flowTitle, _pillLabel;
    private Image _pill;
    private Button _jointsButton;
    private TMP_Text _speedValue;

    // segmented choices, recoloured every frame
    private readonly List<(Button button, Func<bool> selected, Color on, Color off)> _segments = new();

    // live view
    private Camera _liveCamera;
    private RenderTexture _liveTexture;
    private RawImage _liveImage;

    // dialog over the timeline and library; the top bar with STOP stays free
    private GameObject _dialog;
    private TMP_Text _dialogText;
    private TMP_InputField _dialogInput;
    private readonly List<Button> _dialogButtons = new();
    private readonly List<Action> _dialogActions = new();

    // jog page
    private bool _cartesian;
    private readonly List<Button> _jogButtons = new();
    private GameObject _jointArea, _cartesianArea;
    private Button _linearStepButton, _angleStepButton;
    private readonly GameObject[] _jointRows = new GameObject[MaxJoints];
    private readonly TMP_Text[] _jointValues = new TMP_Text[MaxJoints];
    private readonly RectTransform[] _jointMarkers = new RectTransform[MaxJoints];
    private readonly Image[] _jointMarkerImages = new Image[MaxJoints];
    private readonly List<TMP_Text> _translationValues = new();

    // teach page
    private readonly List<(GameObject row, TMP_Text name, Button go, Button addStep, Button more)> _poseRows = new();
    private TMP_Text _posePageLabel;
    private int _posePage;
    private bool _goLinear;
    private string _previewPose; // the pose the ghost shows
    private bool _previewLinear;
    private List<double> _previewStartQ;
    private float _previewPressTime;
    private string _planningPose; // a preview on its way
    private bool _moving;
    private float _moveSent = float.NegativeInfinity; // when the last move was answered; robot:state follows a little later
    private const float MoveSettles = 0.5f; // [s]
    private string _goId; // the last Go's move id, for logging its final result

    /// <summary>Logs the final result of the last Go.</summary>
    private void LogGoResult(RobotResultOut result)
    {
        if (_goId == null || result.Id != _goId || result.Status == RobotResultStatusEnum.Accepted) return;
        _goId = null;
        PendantLog.Log($"Go result {PendantLog.Result(result)}; {PendantLog.Pose(_session)}");
    }

    // test and run pages
    private readonly List<TMP_Text> _runnerLabels = new();
    private Button _runButton;

    // timeline and library
    private readonly List<(Button tile, Image box, RawImage icon)> _tiles = new();
    private readonly List<Button> _taskRows = new();
    private TMP_Text _taskNameLabel, _tilePageLabel, _taskPageLabel, _emptyLabel, _stepPoseLabel, _waitLabel;
    private GameObject _editBar, _motionEdit, _waitEdit;
    private Button _motionButton;
    private int _tilePage, _taskPage;
    private int _selectedStep = -1;

    /// <summary>EXEC is chosen, not PROG.</summary>
    public bool InExecution => _flow == Flow.Run;

    public bool TaskRunning => _runner != null && Running;

    /// <summary>The student's tasks and poses, for a lesson to read; null until the robot is known.</summary>
    public PendantProgramStore Store => _store;

    /// <summary>Runs the task, for a lesson to follow.</summary>
    public PendantSequenceRunner Runner => _runner;

    /// <summary>The Test page (PROG) is open.</summary>
    public bool InTest => _flow == Flow.Test;

    /// <summary>KEEP PRESSED TO TEST is down.</summary>
    public bool TestButtonHeld { get; private set; }

    private bool Running => _runner.State != PendantSequenceRunner.RunState.Idle;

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
        _lights = GetComponentInParent<FR3BaseLights>();
        _runner = gameObject.AddComponent<PendantSequenceRunner>();
        _runner.OnChanged += RefreshLists;
        _session.OnUnityPlayerData += HandlePlayers;
        _session.OnRobotDescription += HandleDescription;
        _session.OnRobotResult += LogGoResult;

        BuildTablet();
        BuildLiveView();
        _built = true;
        ResetChoices();
        ShowFlow(Flow.Teach);
        if (_session.RobotDescription != null) HandleDescription(_session.RobotDescription);
    }

    /// <summary>Students start from the predictable choices every time the tablet is shown: hold, base frame.</summary>
    private void OnEnable()
    {
        if (_built) ResetChoices();
    }

    private void OnDisable()
    {
        if (_liveCamera != null) _liveCamera.enabled = false;
    }

    private void ResetChoices()
    {
        _jogger.ReleaseAll("pendant choices reset (tablet shown)");
        _jogger.stepMode = false;
        _jogger.frame = PendantJogger.Frame.Base;
        CloseDialog();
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
        if (_liveCamera != null) Destroy(_liveCamera.gameObject);
        if (_liveTexture != null)
        {
            _liveTexture.Release();
            Destroy(_liveTexture);
        }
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
        // Poses and tasks belong to one robot model; the user is "local" until the client knows who logs in.
        var model = string.IsNullOrEmpty(description.Model) ? "robot" : description.Model;
        if (_store == null || _store.Program.robotModel != model)
        {
            _store = new PendantProgramStore("local", model);
            _store.OnChanged += RefreshLists;
            _store.Load();
            _runner.Init(_session, _store, () => _jogger.speed);
        }

        // The joints switch is a training step for simulated robots; a physical robot's brakes are worked in Desk.
        if (GhostParts.IsPhysical(description)) _jogger.JointsLocked = false;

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
        screen.AddComponent<GraphicRaycaster>(); // mouse

        // A border in the session's colour on REHEARSAL and REAL, so the real robot is never taken for the simulator.
        _border = PendantUi.Image(rect, "Border", FrameDefault);
        PendantUi.Stretch(_border.rectTransform);
        var background = PendantUi.Image(rect, "Background", Paper);
        PendantUi.Stretch(background.rectTransform, 8);
        var main = PendantUi.Stretch(PendantUi.Column(background.transform, "Main", 0));

        BuildTopBar(main);
        var content = PendantUi.Row(main, "Content", -1, 0);
        PendantUi.Size(content, -1, -1, 1, 1);

        // The left part holds the timeline, messages and library, and the dialog over them.
        var left = PendantUi.Rect(content, "Left");
        PendantUi.Size(left, -1, -1, 1, 1);
        var column = PendantUi.Stretch(PendantUi.Column(left, "Task", 0));
        BuildTimeline(column);
        BuildNotice(column);
        BuildLibrary(column);
        BuildDialog(left);

        _strip = PendantUi.Image(content, "Robot light", Color.white);
        PendantUi.Size(_strip, 8, -1, 0, 1);
        BuildSidebar(content);
        BuildRail(content);
        BuildHandle();
    }

    /// <summary>A coloured column with padding: one area of the screen.</summary>
    private static RectTransform Area(Transform parent, string name, Color colour, float width, float height, float spacing,
        int padding)
    {
        var area = PendantUi.Column(parent, name, spacing, padding);
        area.gameObject.AddComponent<Image>().color = colour;
        PendantUi.Size(area, width, height, width < 0 ? 1 : 0, height < 0 ? 1 : 0);
        return area;
    }

    private static RectTransform Coloured(RectTransform row, Color colour, int padding)
    {
        row.gameObject.AddComponent<Image>().color = colour;
        row.GetComponent<HorizontalLayoutGroup>().padding = new RectOffset(padding, padding, 4, 4);
        return row;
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

    private void BuildTopBar(Transform parent)
    {
        var bar = Coloured(PendantUi.Row(parent, "Top bar", 50, 10), Bar, 10);
        PendantUi.Label(bar, "FR3 training pendant", 20, 230).fontStyle = FontStyles.Bold;
        _kindBadge = PendantUi.Image(bar, "Session kind", PendantUi.ButtonColour);
        PendantUi.Size(_kindBadge, 130);
        _kindLabel = PendantUi.Label(_kindBadge.transform, "-", 18, -1, TextAlignmentOptions.Center);
        PendantUi.Stretch(_kindLabel.rectTransform);
        _kindLabel.fontStyle = FontStyles.Bold;

        _controlLabel = PendantUi.Label(bar, "", 17, -1, TextAlignmentOptions.MidlineRight, PendantUi.Muted);
        _controlLabel.textWrappingMode = TextWrappingModes.NoWrap;
        _takeControlButton = PendantUi.Button(bar, "Take control", 210, () => _session.TakeControlPermission(), null, 16);

        // Pendant view: puts the user in front of the tablet (see PendantView); lit while on.
        var view = GetComponent<PendantView>();
        if (view == null) view = gameObject.AddComponent<PendantView>();
        var viewButton = PendantUi.Button(bar, "View", 100, view.Toggle, null, 18);
        _segments.Add((viewButton, () => view.Active, Blue, SideRow));

        // Hidden where the real Desk would not have it, see NeedsStopButton; never disabled: the server accepts
        // robot:stop from everyone, also without control or in an error.
        _stopButton = PendantUi.Button(bar, "STOP", 150, () => StopAll(), PendantUi.Danger, 26);
        _stopButton.GetComponentInChildren<TMP_Text>().fontStyle = FontStyles.Bold;
    }

    /// <summary>The message bar: what blocks the robot or what just happened, and the way out of a stop or error.</summary>
    private void BuildNotice(Transform parent)
    {
        var bar = Coloured(PendantUi.Row(parent, "Message", 38, 8), Notice, 10);
        _noticeBar = bar.GetComponent<Image>();
        _messageLabel = PendantUi.Label(bar, "", 17, -1, TextAlignmentOptions.MidlineLeft, Ink);
        _messageLabel.textWrappingMode = TextWrappingModes.NoWrap;
        _messageLabel.overflowMode = TextOverflowModes.Truncate; // the default font has no ellipsis glyph
        _recoverButton = PendantUi.Button(bar, "Recover", 120, Recover, PendantUi.Warning, 18);
        _resetButton = PendantUi.Button(bar, "Reset", 120, ResetStop, PendantUi.Warning, 18);
        _recoverButton.gameObject.SetActive(false);
        _resetButton.gameObject.SetActive(false);
    }

    // ---------------------------------------------------------------- timeline and library

    private void BuildTimeline(Transform parent)
    {
        var area = Area(parent, "Timeline", Paper, -1, -1, 6, 10);
        var bar = Coloured(PendantUi.Row(area, "Task bar", 38, 6), Bar, 10);
        _taskNameLabel = PendantUi.Label(bar, "", 18);
        _taskNameLabel.textWrappingMode = TextWrappingModes.NoWrap;
        PendantUi.Button(bar, "<", 40, () => { _tilePage--; RefreshLists(); }, SideRow, 18);
        _tilePageLabel = PendantUi.Label(bar, "", 16, 60, TextAlignmentOptions.Center);
        PendantUi.Button(bar, ">", 40, () => { _tilePage++; RefreshLists(); }, SideRow, 18);

        var grid = TileGrid(area, "Blocks", TileColumns);
        PendantUi.Size(grid, -1, -1, 1, 1);
        for (var i = 0; i < Tiles; i++)
        {
            var index = i;
            _tiles.Add(Tile(grid, "Block", Paper, () => TilePressed(index)));
        }

        _emptyLabel = PendantUi.Label(grid, "Click an app below to start your task.", 20, -1, TextAlignmentOptions.Center,
            new Color(0.45f, 0.50f, 0.53f));
        _emptyLabel.GetComponent<LayoutElement>().ignoreLayout = true;
        PendantUi.Stretch(_emptyLabel.rectTransform);

        // The selected block's settings.
        var edit = PendantUi.Row(area, "Block settings", 38, 6);
        _editBar = edit.gameObject;
        PendantUi.Button(edit, "Earlier", 72, () => MoveStep(-1), SideRow, 16);
        PendantUi.Button(edit, "Later", 60, () => MoveStep(1), SideRow, 16);
        PendantUi.Button(edit, "Start here", 92, StartHere, SideRow, 16);

        var motion = PendantUi.Row(edit, "Motion", -1, 6);
        _motionEdit = motion.gameObject;
        PendantUi.Button(motion, "<", 34, () => NextPose(-1), SideRow, 18);
        _stepPoseLabel = PendantUi.Label(motion, "", 16, -1, TextAlignmentOptions.Center, Ink);
        _stepPoseLabel.textWrappingMode = TextWrappingModes.NoWrap;
        PendantUi.Button(motion, ">", 34, () => NextPose(1), SideRow, 18);
        PendantUi.Button(motion, "Teach here", 104, TeachHere, Blue, 16);
        _motionButton = PendantUi.Button(motion, "", 84, ToggleStepMotion, SideRow, 16);

        var wait = PendantUi.Row(edit, "Wait", -1, 6);
        _waitEdit = wait.gameObject;
        PendantUi.Button(wait, "-", 44, () => ChangeWait(-0.5), SideRow, 20);
        _waitLabel = PendantUi.Label(wait, "", 17, 80, TextAlignmentOptions.Center, Ink);
        PendantUi.Button(wait, "+", 44, () => ChangeWait(0.5), SideRow, 20);
        PendantUi.Label(wait, "", 16);

        PendantUi.Button(edit, "Remove", 84, RemoveStep, PendantUi.Danger, 16);
    }

    private void BuildLibrary(Transform parent)
    {
        var library = Coloured(PendantUi.Row(parent, "Library", 214, 16), Library, 10);

        var tasks = PendantUi.Column(library, "Tasks", 6);
        PendantUi.Size(tasks, 220, -1, 0);
        var head = PendantUi.Row(tasks, "Head", 32, 4);
        PendantUi.Label(head, "TASKS", 16, -1, TextAlignmentOptions.MidlineLeft, Ink).fontStyle = FontStyles.Bold;
        PendantUi.Button(head, "<", 28, () => { _taskPage--; RefreshLists(); }, SideRow, 16);
        _taskPageLabel = PendantUi.Label(head, "", 14, 40, TextAlignmentOptions.Center, Ink);
        PendantUi.Button(head, ">", 28, () => { _taskPage++; RefreshLists(); }, SideRow, 16);
        PendantUi.Button(head, "+", 40, () => NewTask(false), Blue, 20);
        for (var i = 0; i < TaskRows; i++)
        {
            var index = i;
            var row = PendantUi.Row(tasks, $"Task row {i}", 34, 0);
            var button = PendantUi.Button(row, "", -1, () => OpenTask(index), LibraryRow, 16);
            var label = button.GetComponentInChildren<TMP_Text>();
            label.alignment = TextAlignmentOptions.MidlineLeft;
            label.color = Ink;
            PendantUi.Stretch(label.rectTransform, 8);
            _taskRows.Add(button);
        }

        var actions = PendantUi.Row(tasks, "Task actions", 32, 4);
        PendantUi.Button(actions, "Rename", 78, AskRenameTask, SideRow, 15);
        PendantUi.Button(actions, "Clone", 64, () => NewTask(true), SideRow, 15);
        PendantUi.Button(actions, "Delete", 70, AskDeleteTask, SideRow, 15);

        var apps = PendantUi.Column(library, "Apps", 6);
        PendantUi.Size(apps, -1, -1, 1);
        var title = PendantUi.Row(apps, "Head", 32, 4);
        PendantUi.Label(title, "APPS", 16, -1, TextAlignmentOptions.MidlineLeft, Ink).fontStyle = FontStyles.Bold;
        var grid = TileGrid(apps, "App tiles", Apps.Length);
        PendantUi.Size(grid, -1, 86, 1);
        foreach (var kind in Apps)
        {
            var app = kind;
            var (tile, box, icon) = Tile(grid, AppName(app), Library, () => AddApp(app));
            box.color = AppColour(app);
            icon.texture = PendantIcons.For(app);
        }
    }

    private static RectTransform TileGrid(Transform parent, string name, int columns)
    {
        var rect = PendantUi.Rect(parent, name);
        var grid = rect.gameObject.AddComponent<GridLayoutGroup>();
        grid.cellSize = new Vector2(84, 84);
        grid.spacing = new Vector2(6, 4);
        grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        grid.constraintCount = columns;
        return rect;
    }

    /// <summary>An app tile: a coloured square with an icon, and the name under it.</summary>
    private static (Button tile, Image box, RawImage icon) Tile(Transform parent, string text, Color colour, Action onClick)
    {
        var tile = PendantUi.Button(parent, text, -1, onClick, colour, 13);
        var label = tile.GetComponentInChildren<TMP_Text>();
        label.color = Ink;
        label.textWrappingMode = TextWrappingModes.Normal;
        label.alignment = TextAlignmentOptions.Top;
        label.rectTransform.anchorMin = Vector2.zero;
        label.rectTransform.anchorMax = new Vector2(1, 0);
        label.rectTransform.pivot = new Vector2(0.5f, 0);
        label.rectTransform.anchoredPosition = Vector2.zero;
        label.rectTransform.sizeDelta = new Vector2(-2, 34);

        var box = PendantUi.Image(tile.transform, "Icon box", Color.white);
        box.raycastTarget = false;
        box.rectTransform.anchorMin = box.rectTransform.anchorMax = new Vector2(0.5f, 1);
        box.rectTransform.pivot = new Vector2(0.5f, 1);
        box.rectTransform.anchoredPosition = new Vector2(0, -4);
        box.rectTransform.sizeDelta = new Vector2(44, 44);
        var iconRect = PendantUi.Stretch(PendantUi.Rect(box.transform, "Icon"), 5);
        var icon = iconRect.gameObject.AddComponent<RawImage>();
        icon.raycastTarget = false;
        icon.color = Bar;
        return (tile, box, icon);
    }

    private static string AppName(PendantStepKind kind) => kind switch
    {
        PendantStepKind.MoveJoints => "Joint motion",
        PendantStepKind.MoveLinear => "Cart motion",
        PendantStepKind.GripperOpen => "Gripper open",
        PendantStepKind.GripperClose => "Gripper close",
        PendantStepKind.GripperGrasp => "Grasp",
        _ => "Wait"
    };

    private static Color AppColour(PendantStepKind kind) => kind switch
    {
        PendantStepKind.MoveJoints or PendantStepKind.MoveLinear => new Color32(0x85, 0xB7, 0xEB, 0xFF),
        PendantStepKind.Wait => new Color32(0xFA, 0xC7, 0x75, 0xFF),
        _ => new Color32(0x5D, 0xCA, 0xA5, 0xFF)
    };

    // ---------------------------------------------------------------- dialog

    private void BuildDialog(Transform parent)
    {
        var shade = PendantUi.Image(parent, "Dialog", new Color(0.05f, 0.08f, 0.10f, 0.6f)); // also catches clicks
        PendantUi.Stretch(shade.rectTransform);
        _dialog = shade.gameObject;
        var box = PendantUi.Column(shade.transform, "Box", 12, 20);
        box.gameObject.AddComponent<Image>().color = Paper;
        box.anchorMin = box.anchorMax = new Vector2(0.5f, 0.5f);
        box.sizeDelta = new Vector2(560, 230);
        _dialogText = PendantUi.Label(box, "", 19, -1, TextAlignmentOptions.MidlineLeft, Ink);
        PendantUi.Size(_dialogText, -1, 84, 1);
        _dialogInput = PendantUi.Input(box, -1, "");
        PendantUi.Size(_dialogInput, -1, 38, 1);
        var row = PendantUi.Row(box, "Buttons", 44, 10);
        for (var i = 0; i < 3; i++)
        {
            var index = i;
            _dialogButtons.Add(PendantUi.Button(row, "", -1, () => DialogPressed(index), null, 18));
        }

        _dialog.SetActive(false);
    }

    /// <summary>Asks something; every button closes the dialog first. Cancel is added. Nothing here moves by itself.</summary>
    private void Ask(string text, string input, params (string label, Color colour, Action action)[] options)
    {
        _jogger.ReleaseAll("dialog opened");
        _dialogText.text = text;
        _dialogInput.gameObject.SetActive(input != null);
        if (input != null) _dialogInput.SetTextWithoutNotify(input);
        _dialogActions.Clear();
        for (var i = 0; i < _dialogButtons.Count; i++)
        {
            _dialogButtons[i].gameObject.SetActive(i <= options.Length);
            if (i < options.Length) PendantUi.SetButton(_dialogButtons[i], options[i].label, options[i].colour);
            else if (i == options.Length) PendantUi.SetButton(_dialogButtons[i], "Cancel", SideRow);
            _dialogActions.Add(i < options.Length ? options[i].action : null);
        }

        _dialog.SetActive(true);
    }

    private void DialogPressed(int index)
    {
        var action = index < _dialogActions.Count ? _dialogActions[index] : null;
        CloseDialog();
        action?.Invoke();
    }

    private void CloseDialog()
    {
        if (_dialog != null) _dialog.SetActive(false);
        _dialogActions.Clear();
    }

    // ---------------------------------------------------------------- sidebar and rail

    private void BuildSidebar(Transform parent)
    {
        var side = Area(parent, "Sidebar", Side, 300, -1, 6, 10);
        var live = PendantUi.Rect(side, "Live view");
        PendantUi.Size(live, -1, 118, 1);
        _liveImage = live.gameObject.AddComponent<RawImage>();
        _liveImage.raycastTarget = false;
        _liveImage.color = SideRow;

        _modeLabel = InfoRow(side, "System");
        _deviceLabel = InfoRow(side, "Enabling device");

        var title = PendantUi.Row(side, "Workflow", 30, 6);
        _flowTitle = PendantUi.Label(title, "", 19);
        _pill = PendantUi.Image(title, "Mode pill", Blue);
        PendantUi.Size(_pill, 116);
        _pillLabel = PendantUi.Label(_pill.transform, "", 15, -1, TextAlignmentOptions.Center);
        PendantUi.Stretch(_pillLabel.rectTransform);

        var joints = Coloured(PendantUi.Row(side, "Joints", 38, 6), SideRow, 8);
        PendantUi.Label(joints, "Joints", 16);
        _jointsButton = PendantUi.Button(joints, "", 130, JointsPressed, Blue, 16);

        var body = PendantUi.Rect(side, "Body");
        PendantUi.Size(body, -1, -1, 1, 1);
        _pages[Flow.Teach] = BuildTeachPage(body);
        _pages[Flow.Test] = BuildTestPage(body);
        _pages[Flow.Jog] = BuildJogPage(body);
        _pages[Flow.Run] = BuildRunPage(body);

        var speed = PendantUi.Row(side, "Speed", 32, 8);
        PendantUi.Label(speed, "Speed", 16, 52);
        var slider = PendantUi.Slider(speed, -1, 0.05f, 1f, _jogger.speed, v => _jogger.speed = v);
        PendantUi.Size(slider, -1, -1, 1);
        _speedValue = PendantUi.Label(speed, "", 16, 52, TextAlignmentOptions.MidlineRight);
    }

    private static TMP_Text InfoRow(Transform parent, string name)
    {
        var row = Coloured(PendantUi.Row(parent, name, 28, 6), SideRow, 8);
        PendantUi.Label(row, name, 15, 116, TextAlignmentOptions.MidlineLeft, PendantUi.Muted);
        var value = PendantUi.Label(row, "", 15, -1, TextAlignmentOptions.MidlineRight);
        value.textWrappingMode = TextWrappingModes.NoWrap;
        return value;
    }

    private void BuildRail(Transform parent)
    {
        var rail = Area(parent, "Rail", Bar, 80, -1, 6, 6);
        var label = PendantUi.Label(rail, "Mode", 15, -1, TextAlignmentOptions.Center);
        PendantUi.Size(label, -1, 26, 1);
        RailChoice(rail, "PROG", 48, () => _flow != Flow.Run, () => ShowFlow(_lastProgFlow), Blue);
        RailChoice(rail, "EXEC", 48, () => _flow == Flow.Run, () => ShowFlow(Flow.Run), Green);
        PendantUi.Size(PendantUi.Rect(rail, "Gap"), -1, 18, 1);
        foreach (Flow flow in Enum.GetValues(typeof(Flow)))
        {
            var target = flow;
            _flowButtons[flow] = RailChoice(rail, flow.ToString(), 46, () => _flow == target, () => ShowFlow(target),
                flow == Flow.Run ? Green : Blue);
        }
    }

    private Button RailChoice(Transform rail, string text, float height, Func<bool> selected, Action choose, Color on)
    {
        var button = PendantUi.Button(rail, text, -1, choose, RailButton, 16);
        PendantUi.Size(button, -1, height, 1);
        _segments.Add((button, selected, on, RailButton));
        return button;
    }

    private static GameObject Page(Transform body, string name) =>
        PendantUi.Stretch(PendantUi.Column(body, name, 4)).gameObject;

    /// <summary>A pair (or more) of buttons of which one is the current choice.</summary>
    private void Segment(Transform row, params (string label, Func<bool> selected, Action choose)[] options)
    {
        foreach (var (label, selected, choose) in options)
            _segments.Add((PendantUi.Button(row, label, -1, choose, null, 16), selected, Blue, SideRow));
    }

    /// <summary>The robot as the sidebar's live view shows it: a second camera on the twin, a few times a second.</summary>
    private void BuildLiveView()
    {
        if (twin == null || twin.baseLink == null) return;
        _liveTexture = new RenderTexture(560, 236, 16) { name = "Pendant live view", antiAliasing = 2 };
        var go = new GameObject("Pendant live view camera");
        go.transform.SetParent(twin.baseLink, false);
        var from = RobotFrame.ToUnity(liveViewFrom.x, liveViewFrom.y, liveViewFrom.z);
        var at = RobotFrame.ToUnity(liveViewAt.x, liveViewAt.y, liveViewAt.z);
        go.transform.localPosition = from;
        go.transform.localRotation = Quaternion.LookRotation(at - from, Vector3.up);
        _liveCamera = go.AddComponent<Camera>();
        _liveCamera.targetTexture = _liveTexture;
        _liveCamera.stereoTargetEye = StereoTargetEyeMask.None;
        _liveCamera.fieldOfView = 34;
        _liveCamera.nearClipPlane = 0.05f;
        _liveCamera.farClipPlane = 12;
        _liveCamera.depth = -10;
        _liveCamera.cullingMask = ~LayerMask.GetMask("UI");
        _liveCamera.enabled = false;
        _liveImage.texture = _liveTexture;
        _liveImage.color = Color.white;
    }

    // ---------------------------------------------------------------- jog page

    private GameObject BuildJogPage(Transform body)
    {
        var page = Page(body, "Jog");
        Segment(PendantUi.Row(page.transform, "Mode", 32, 4),
            ("Joints", () => !_cartesian, () => SetCartesian(false)),
            ("Cartesian", () => _cartesian, () => SetCartesian(true)));
        var options = PendantUi.Row(page.transform, "Hold or step", 32, 4);
        Segment(options,
            ("Hold", () => !_jogger.stepMode, () => SetStepMode(false)),
            ("Step", () => _jogger.stepMode, () => SetStepMode(true)));
        _linearStepButton = PendantUi.Button(options, "", 66,
            () => _jogger.linearStep = (_jogger.linearStep + 1) % PendantJogger.LinearSteps.Length, SideRow, 15);
        _angleStepButton = PendantUi.Button(options, "", 48,
            () => _jogger.angleStep = (_jogger.angleStep + 1) % PendantJogger.AngleSteps.Length, SideRow, 15);

        var rows = PendantUi.Rect(page.transform, "Buttons");
        PendantUi.Size(rows, -1, -1, 1, 1);
        _jointArea = BuildJointArea(rows);
        _cartesianArea = BuildCartesianArea(rows);
        return page;
    }

    private GameObject BuildJointArea(Transform parent)
    {
        var area = PendantUi.Stretch(PendantUi.Column(parent, "Joints", 4));
        for (var i = MaxJoints - 1; i >= 0; i--) // J7 at the top, like the arm
        {
            var row = PendantUi.Row(area, $"J{i + 1}", 32, 6);
            PendantUi.Label(row, $"J{i + 1}", 17, 28);
            HoldButton(row, "-", RobotJogModeEnum.Joint, i, -1, 46);

            // the value, with a thin range bar under it
            var middle = PendantUi.Column(row, "Value", 1);
            PendantUi.Size(middle, -1, -1, 1);
            var value = PendantUi.Label(middle, "-", 15, -1, TextAlignmentOptions.Center);
            PendantUi.Size(value, -1, 21, 1);
            _jointValues[i] = value;
            var bar = PendantUi.Image(middle, "Range", Bar);
            PendantUi.Size(bar, -1, 7, 1);
            var marker = PendantUi.Image(bar.transform, "Position", PendantUi.Text);
            marker.rectTransform.anchorMin = new Vector2(0.5f, 0);
            marker.rectTransform.anchorMax = new Vector2(0.5f, 1);
            marker.rectTransform.sizeDelta = new Vector2(8, 0);
            _jointMarkers[i] = marker.rectTransform;
            _jointMarkerImages[i] = marker;

            HoldButton(row, "+", RobotJogModeEnum.Joint, i, 1, 46);
            _jointRows[i] = row.gameObject;
        }

        return area.gameObject;
    }

    private GameObject BuildCartesianArea(Transform parent)
    {
        var area = PendantUi.Stretch(PendantUi.Column(parent, "Cartesian", 4));
        Segment(PendantUi.Row(area, "Frame", 32, 4),
            ("Base frame", () => _jogger.frame == PendantJogger.Frame.Base, () => SetFrame(PendantJogger.Frame.Base)),
            ("Tool frame", () => _jogger.frame == PendantJogger.Frame.Tool, () => SetFrame(PendantJogger.Frame.Tool)));
        for (var i = 0; i < 6; i++)
        {
            var row = PendantUi.Row(area, CartesianAxes[i], 32, 6);
            PendantUi.Label(row, CartesianAxes[i], 17, 28);
            HoldButton(row, "-", RobotJogModeEnum.Cartesian, i, -1, 46);
            // Rotations show no value: roll at the ready pose is exactly 180° and would flip sign.
            var value = PendantUi.Label(row, i < 3 ? "" : "turn", 15, -1, TextAlignmentOptions.Center,
                i < 3 ? PendantUi.Text : PendantUi.Muted);
            if (i < 3) _translationValues.Add(value);
            HoldButton(row, "+", RobotJogModeEnum.Cartesian, i, 1, 46);
        }

        return area.gameObject;
    }

    private void HoldButton(Transform row, string text, RobotJogModeEnum mode, int axis, int direction, float width)
    {
        var button = PendantUi.Button(row, text, width, null, Blue, 24);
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

    // ---------------------------------------------------------------- teach page

    private GameObject BuildTeachPage(Transform body)
    {
        var page = Page(body, "Teach");
        var save = PendantUi.Row(page.transform, "Save", 38, 4);
        PendantUi.Button(save, "Save current pose", -1, SaveCurrentPose, Blue, 17);
        var go = PendantUi.Row(page.transform, "Go by", 30, 4);
        PendantUi.Label(go, "Go by", 15, 48, TextAlignmentOptions.MidlineLeft, PendantUi.Muted);
        Segment(go,
            ("joints", () => !_goLinear, () => SetGoLinear(false)),
            ("line", () => _goLinear, () => SetGoLinear(true)));

        for (var i = 0; i < PoseRows; i++)
        {
            var index = i;
            var row = PendantUi.Row(page.transform, $"Pose row {i}", 36, 4);
            var nameBox = PendantUi.Image(row, "Name", SideRow);
            PendantUi.Size(nameBox, -1, -1, 1);
            var name = PendantUi.Label(nameBox.transform, "", 15);
            PendantUi.Stretch(name.rectTransform, 6);
            var goButton = PendantUi.Button(row, "Go", 76, () => GoPressed(index), null, 15);
            var add = PendantUi.Button(row, "+", 34, () => AddPoseStepFromRow(index), SideRow, 18);
            var more = PendantUi.Button(row, "...", 34, () => EditPose(index), SideRow, 16);
            _poseRows.Add((row.gameObject, name, goButton, add, more));
        }

        var pages = PendantUi.Row(page.transform, "Pages", 28, 4);
        PendantUi.Label(pages, "", 14);
        PendantUi.Button(pages, "<", 40, () => { _posePage--; RefreshLists(); }, SideRow, 16);
        _posePageLabel = PendantUi.Label(pages, "", 14, 60, TextAlignmentOptions.Center);
        PendantUi.Button(pages, ">", 40, () => { _posePage++; RefreshLists(); }, SideRow, 16);
        PendantUi.Label(pages, "", 14);
        return page;
    }

    private void SetGoLinear(bool linear)
    {
        _goLinear = linear;
        HideGhost();
    }

    // ---------------------------------------------------------------- test and run pages

    private GameObject BuildTestPage(Transform body)
    {
        var page = Page(body, "Test");
        var test = PendantUi.Button(PendantUi.Row(page.transform, "Test", 60, 0), "KEEP PRESSED TO TEST", -1, null, Blue, 18);
        var hold = test.gameObject.AddComponent<PendantHoldAction>();
        hold.pressed = () =>
        {
            TestButtonHeld = true;
            StartSequence(true);
        };
        hold.released = () =>
        {
            TestButtonHeld = false;
            if (Running) StopMotion("Test button released.");
        };
        PendantUi.Button(PendantUi.Row(page.transform, "One", 38, 0), "Run one block", -1, () => StartSequence(false), SideRow, 16);
        PendantUi.Button(PendantUi.Row(page.transform, "First", 38, 0), "Back to the first block", -1, () => _runner.Rewind(), SideRow, 16);
        RunnerLabel(page.transform);
        return page;
    }

    private GameObject BuildRunPage(Transform body)
    {
        var page = Page(body, "Run");
        _runButton = PendantUi.Button(PendantUi.Row(page.transform, "Run", 60, 0), "", -1, RunPressed, Green, 18);
        PendantUi.Button(PendantUi.Row(page.transform, "First", 38, 0), "Back to the first block", -1, () => _runner.Rewind(), SideRow, 16);
        RunnerLabel(page.transform);
        return page;
    }

    private void RunnerLabel(Transform page)
    {
        var label = PendantUi.Label(page, "", 16, -1, TextAlignmentOptions.TopLeft);
        PendantUi.Size(label, -1, 110, 1);
        _runnerLabels.Add(label);
    }

    // ================================================================ updating

    private void ShowFlow(Flow flow)
    {
        if (Running && flow != _flow)
        {
            _jogger.Say("Stop the task first.");
            return;
        }

        _jogger.ReleaseAll("workflow changed");
        _flow = flow;
        if (flow != Flow.Run) _lastProgFlow = flow;
        foreach (var pair in _pages) pair.Value.SetActive(pair.Key == flow);
        foreach (var pair in _flowButtons) pair.Value.gameObject.SetActive(pair.Key == Flow.Run == (flow == Flow.Run));
        _flowTitle.text = flow switch { Flow.Jog => "Jogging", Flow.Run => "Automatic run", _ => flow.ToString() };
        _pill.color = flow == Flow.Run ? Green : Blue;
        _pillLabel.text = flow == Flow.Run ? "Execution" : "Programming";
        HideGhost();
        CloseDialog();
        RefreshLists();
    }

    private void Update()
    {
        var description = _session.RobotDescription;
        var state = _session.RobotState;
        UpdateStatus(description, state);
        foreach (var (button, selected, on, off) in _segments)
            PendantUi.SetButton(button, null, selected() ? on : off);

        _speedValue.text = $"{_jogger.speed:P0}";
        if (_liveCamera != null) _liveCamera.enabled = Time.frameCount % 4 == 0;
        var light = _lights != null ? _lights.Colour : Color.white;
        _strip.color = new Color(light.r, light.g, light.b, 1f); // dimmed while flashing, never see-through

        if (_flow == Flow.Jog) UpdateJog(description, state);
        if (_flow == Flow.Teach) UpdatePoses(state);
        foreach (var label in _runnerLabels) label.text = _runner.Message;
        PendantUi.SetButton(_runButton, Running ? "STOP TASK" : "RUN YOUR TASK", Running ? PendantUi.Danger : Green);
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
            _kindLabel.text = "SIMULATED";
            _kindBadge.color = PendantUi.Good;
        }

        _border.color = frame;
        if (_backMaterial != null) _backMaterial.color = frame;

        // Moving or not comes from the mode, never from dq (the simulator reports dq noise while still).
        // After release the arm brakes for up to about 0.5 s while the mode is still "jogging".
        var stale = state != null && Time.unscaledTime - _session.RobotStateTime > GhostParts.StaleStateSeconds;
        _modeLabel.text = state == null ? "No robot"
            : stale ? "Connection lost"
            : state.Mode == "jogging" && !_jogger.Holding ? "stopping..."
            : state.Mode == "idle" ? "Ready"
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
        _safety ??= GetComponent<PendantSafety>();
        var deviceHeld = _safety != null && (_safety.EStopPressed || _safety.StoppedByOperator);
        var needsStop = NeedsStopButton(description);
        _stopButton.gameObject.SetActive(needsStop);
        // Without STOP only the emergency stop sets the latch, and releasing that clears it.
        _resetButton.gameObject.SetActive(_jogger.StopLatched && (needsStop || !deviceHeld));
        _resetButton.interactable = !deviceHeld;
        if (_safety != null)
        {
            _deviceLabel.text = _safety.StatusText(out var deviceColour).Replace("Enable: ", "");
            _deviceLabel.color = deviceColour == PendantUi.Good ? new Color(0.45f, 0.90f, 0.60f)
                : deviceColour == PendantUi.Danger ? new Color(1f, 0.55f, 0.50f)
                : PendantUi.Text;
        }
        else
        {
            _deviceLabel.text = "none";
        }

        // On a physical robot the brakes are not ours to show or work.
        _jointsButton.interactable = !physical && description != null;
        PendantUi.SetButton(_jointsButton, physical ? "See Desk" : _jogger.JointsLocked ? "Locked" : "Unlocked",
            physical || _jogger.JointsLocked ? PendantUi.ButtonColour : Blue);

        if (_jogger.StopLatched && deviceHeld)
        {
            ShowNotice(_safety.EStopPressed
                ? $"EMERGENCY STOP pressed. {PendantSafety.ReleaseHint}"
                : "Stopped by operator: release the stop device, then press Reset.", true);
        }
        else if (_jogger.StopLatched)
        {
            // Stays until Reset: the student must decide to move the robot again.
            ShowNotice($"{_stopResult ?? "STOPPED."} Press Reset to move again.", true);
        }
        else if (error)
        {
            ShowNotice((string.IsNullOrEmpty(state.Error) ? "Robot error" : $"Error: {state.Error}") +
                       (physical ? " - ask the instructor." : ""), true);
        }
        else
        {
            var recent = Time.unscaledTime - _jogger.MessageTime < MessageSeconds && !string.IsNullOrEmpty(_jogger.Message);
            ShowNotice(recent ? _jogger.Message : Running ? _runner.Message : Hint(physical), false);
        }
    }

    /// <summary>
    /// The real Desk has no STOP that is always there, so a virtual robot has none either: students learn to let go of
    /// the enabling device. It stays wherever letting go might not be enough: on a physical robot, before the robot is
    /// known, and in a lab that does not require the enabling device.
    /// </summary>
    private bool NeedsStopButton(RobotDescriptionOut description) =>
        description == null || GhostParts.IsPhysical(description) || _safety == null || !_safety.EnablingRequired;

    private void ShowNotice(string text, bool problem)
    {
        _messageLabel.text = text;
        _messageLabel.color = problem ? Color.white : Ink;
        _noticeBar.color = problem ? PendantUi.Danger : Notice;
    }

    /// <summary>What blocks motion now; without a headset the enabling device is the space bar.</summary>
    private string Hint(bool physical)
    {
        var blocker = _jogger.Blocker();
        // A person holds the lab's stop device; the tablet's STOP is a controlled stop, not an emergency stop.
        if (physical) return $"{blocker ?? "Enabled: the robot can move."} Keep the stop device in someone's hand.";
        if (blocker == null) return "Enabled: the robot can move.";
        var released = _safety != null && !_safety.EStopPressed && _safety.EnablingRequired &&
                       _safety.Enable == PendantSafety.EnableState.Released && blocker == _safety.MotionBlocker();
        return released && DesktopControls.Active
            ? "Hold Space (the enabling device) while you move the robot."
            : blocker;
    }

    private void UpdateJog(RobotDescriptionOut description, RobotStateOut state)
    {
        _jointArea.SetActive(!_cartesian);
        _cartesianArea.SetActive(_cartesian);
        _linearStepButton.gameObject.SetActive(_jogger.stepMode && _cartesian);
        _angleStepButton.gameObject.SetActive(_jogger.stepMode);
        PendantUi.SetButton(_linearStepButton, $"{_jogger.LinearStepMetres * 1000:0} mm");
        PendantUi.SetButton(_angleStepButton, $"{_jogger.AngleStepDegrees:0}°");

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

    // ================================================================ joints switch

    private void JointsPressed()
    {
        if (GhostParts.IsPhysical(_session.RobotDescription)) return;
        if (_jogger.JointsLocked)
        {
            if (EStopHolds()) return;
            Ask("Unlock the joints?\nThe robot can move after this. On the real FR3, first check that nobody is near the arm.",
                null, ("Unlock joints", Blue, () =>
                {
                    if (EStopHolds()) return; // pressed while the question was open
                    _jogger.JointsLocked = false;
                    _jogger.Say("Joints unlocked.");
                }));
            return;
        }

        _jogger.JointsLocked = true;
        StopMotion("Joints locked.");
        _jogger.Say("Joints locked: this pendant cannot move the robot now.");
    }

    /// <summary>As on the real robot, the joints stay locked while the emergency stop is pressed.</summary>
    private bool EStopHolds()
    {
        _safety ??= GetComponent<PendantSafety>();
        if (_safety == null || !_safety.EStopPressed) return false;
        _jogger.Say($"Release the emergency stop first. {PendantSafety.ReleaseHint}");
        return true;
    }

    /// <summary>
    /// The emergency stop device: a stop that also locks the joints, as the real one does with its brakes. On a
    /// physical robot the joints are worked in Desk, so there only the tablet's own stop is set.
    /// </summary>
    public void EmergencyStopPressed()
    {
        StopAll("Emergency stop pressed.");
        if (!GhostParts.IsPhysical(_session.RobotDescription)) _jogger.JointsLocked = true;
        CloseDialog();
    }

    /// <summary>The way back is Desk's: unlock the joints. A physical robot keeps the tablet's stop until Reset.</summary>
    public void EmergencyStopReleased()
    {
        if (GhostParts.IsPhysical(_session.RobotDescription))
        {
            _jogger.Say("Emergency stop released. Press Reset to move the robot again.");
            return;
        }

        _jogger.StopLatched = false;
        _stopResult = null;
        _jogger.Say("Emergency stop released. Unlock the joints to move the robot again.");
    }

    // ================================================================ poses

    private void RefreshLists()
    {
        if (!_built) return;
        RefreshPoseRows();
        RefreshTasks();
        RefreshTimeline();
    }

    private void RefreshPoseRows()
    {
        var poses = _store?.Program.poses ?? new List<PendantPose>();
        _posePage = PageOf(_posePage, poses.Count, PoseRows, _posePageLabel);
        for (var i = 0; i < PoseRows; i++)
        {
            var index = _posePage * PoseRows + i;
            var (row, name, go, add, more) = _poseRows[i];
            var exists = index < poses.Count;
            row.SetActive(exists || (i == 0 && poses.Count == 0));
            go.gameObject.SetActive(exists);
            add.gameObject.SetActive(exists);
            more.gameObject.SetActive(exists);
            name.text = exists ? poses[index].name : _store == null ? "Waiting for the robot." : "No poses saved yet.";
        }
    }

    /// <summary>Clamps a page number to what there is and writes "1 / 2".</summary>
    private static int PageOf(int page, int count, int size, TMP_Text label)
    {
        var pages = Math.Max(1, (count + size - 1) / size);
        page = Math.Clamp(page, 0, pages - 1);
        label.text = $"{page + 1} / {pages}";
        return page;
    }

    private PendantPose PoseAtRow(int row)
    {
        var index = _posePage * PoseRows + row;
        var poses = _store?.Program.poses;
        return poses != null && index < poses.Count ? poses[index] : null;
    }

    private void UpdatePoses(RobotStateOut state)
    {
        // The preview expires after 5 s or when the robot moves; the ghost goes with it.
        if (_previewPose != null && !PreviewValid(state)) HideGhost();
        for (var i = 0; i < PoseRows; i++)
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

    /// <summary>Saves where the robot is now; null (with a message) without a robot state.</summary>
    private PendantPose SavePose()
    {
        var state = _session.RobotState;
        if (_store != null && state?.Q != null)
            return _store.AddPose(state.Q, state.TcpPosition, state.TcpOrientation);
        _jogger.Say("No robot state yet.");
        return null;
    }

    private void SaveCurrentPose()
    {
        var pose = SavePose();
        if (pose == null) return;
        _posePage = (_store.Program.poses.Count - 1) / PoseRows;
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
        var stillWanted = _planningPose == pose.name && linear == _goLinear && _flow == Flow.Teach;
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
        PendantLog.Log($"Go sent: {pose.name} ({(_previewLinear ? "linear" : "joints")}), speed {_jogger.speed:0.00}; " +
                       PendantLog.Pose(_session));
        var ack = await Move(target, _jogger.speed);
        if (this == null) return;
        PendantLog.Log(ack.Ok ? $"Go answer {PendantLog.Result(ack.Result)}" : $"Go not accepted: {ack.Error}");
        if (ack.Ok && ack.Result != null && ack.Result.Status == RobotResultStatusEnum.Accepted) _goId = ack.Result.Id;
        if (!ack.Ok) _jogger.Say(ack.Error);
        else if (ack.Result?.Status == RobotResultStatusEnum.Rejected) _jogger.Say(PendantJogger.Describe(ack.Result));
        else _jogger.Say($"Moving to {pose.name}.");
    }

    /// <summary>
    /// Sends one move that letting go stops from the first moment (<see cref="StopMotion"/>), also before robot:state
    /// says that the robot moves. The caller has checked <see cref="PendantJogger.Blocker"/>.
    /// </summary>
    private async Task<SessionClient.RobotAck> Move(RobotTargetIn target, double speed)
    {
        _moving = true;
        try
        {
            return await _session.MoveRobot(target, speed);
        }
        finally
        {
            _moving = false;
            _moveSent = Time.unscaledTime;
        }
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
        if (pose == null || !Editable()) return;
        var uses = _store.UsesOf(pose);
        Ask($"{pose.name}: change the name, or delete the pose." +
            (uses > 0 ? $"\n{uses} block{(uses == 1 ? " uses" : "s use")} it and would need a new pose after deleting." : ""),
            pose.name,
            ("Rename", Blue, () =>
            {
                HideGhost();
                if (!_store.Rename(pose, _dialogInput.text)) _jogger.Say("That name is empty or already used.");
            }),
            ("Delete", PendantUi.Danger, () =>
            {
                HideGhost();
                _store.Delete(pose);
                _jogger.Say($"Deleted {pose.name}.");
            }));
    }

    private void AddPoseStepFromRow(int row)
    {
        var pose = PoseAtRow(row);
        if (pose == null) return;
        AddStep(new PendantStep { kind = _goLinear ? PendantStepKind.MoveLinear : PendantStepKind.MoveJoints, pose = pose.name },
            atEnd: true);
    }

    // ================================================================ tasks

    private void RefreshTasks()
    {
        var tasks = _store?.Program.tasks ?? new List<PendantTask>();
        _taskPage = PageOf(_taskPage, tasks.Count, TaskRows, _taskPageLabel);
        for (var i = 0; i < TaskRows; i++)
        {
            var index = _taskPage * TaskRows + i;
            _taskRows[i].gameObject.SetActive(index < tasks.Count);
            if (index < tasks.Count)
                PendantUi.SetButton(_taskRows[i], tasks[index].name, index == _store.Program.currentTask ? Picked : LibraryRow);
        }
    }

    /// <summary>Whether the task may be changed now; says why not.</summary>
    private bool Editable()
    {
        if (_store == null) return false;
        if (Running) _jogger.Say("Stop the task first.");
        else if (_flow == Flow.Run) _jogger.Say("Choose PROG to change a task.");
        else return true;
        return false;
    }

    private void OpenTask(int row)
    {
        var index = _taskPage * TaskRows + row;
        if (_store == null || index >= _store.Program.tasks.Count || index == _store.Program.currentTask) return;
        if (Running)
        {
            _jogger.Say("Stop the task first.");
            return;
        }

        _store.OpenTask(index);
        TaskChanged();
    }

    private void NewTask(bool clone)
    {
        if (!Editable()) return;
        var task = _store.AddTask(clone);
        _taskPage = _store.Program.currentTask / TaskRows;
        TaskChanged();
        _jogger.Say($"{task.name} is ready.");
    }

    /// <summary>
    /// Puts a lesson's own task on the timeline. False when that is not possible yet, or on a physical robot.
    /// </summary>
    public bool OpenLessonTask(string name, IReadOnlyList<PendantPose> poses, IEnumerable<PendantStep> steps)
    {
        if (_store == null || Running || GhostParts.IsPhysical(_session.RobotDescription)) return false;
        _store.OpenLessonTask(name, poses, steps);
        _taskPage = _store.Program.currentTask / TaskRows;
        TaskChanged();
        return true;
    }

    /// <summary>
    /// Opens an empty task for a lesson: one that is already there, so that empty tasks do not pile up, or a new one. False when that is not possible yet, or on a physical robot.</summary>
    public bool OpenEmptyTask()
    {
        if (_store == null || Running || GhostParts.IsPhysical(_session.RobotDescription)) return false;
        var empty = _store.Program.tasks.FindLastIndex(t => t.steps.Count == 0);
        if (empty >= 0) _store.OpenTask(empty);
        else _store.AddTask();
        _taskPage = _store.Program.currentTask / TaskRows;
        TaskChanged();
        return true;
    }

    private void AskRenameTask()
    {
        if (!Editable()) return;
        Ask("The new name of this task:", _store.Task.name, ("Rename", Blue, () =>
        {
            if (!_store.RenameTask(_dialogInput.text)) _jogger.Say("That name is empty or already used.");
        }));
    }

    /// <summary>Also in EXEC: only a running task cannot be deleted.</summary>
    private void AskDeleteTask()
    {
        if (_store == null) return;
        if (Running)
        {
            _jogger.Say("Stop the task first.");
            return;
        }

        Ask($"Delete {_store.Task.name} with its {_store.Steps.Count} blocks?\nThis cannot be undone. Your saved poses stay.",
            null, ("Delete", PendantUi.Danger, () =>
            {
                var name = _store.Task.name;
                _store.DeleteTask();
                ShowOpenTask();
                _jogger.Say($"Deleted {name}.");
            }), ("Delete all...", SideRow, AskDeleteEverything));
    }

    private void AskDeleteEverything() =>
        Ask($"Delete ALL {_store.Program.tasks.Count} tasks and ALL {_store.Program.poses.Count} saved poses?\n" +
            "This cannot be undone.", null, ("Delete all", PendantUi.Danger, () =>
        {
            HideGhost();
            _store.DeleteEverything();
            ShowOpenTask();
            _jogger.Say("All tasks and poses are deleted.");
        }));

    private void ShowOpenTask()
    {
        _taskPage = _store.Program.currentTask / TaskRows;
        TaskChanged();
        RefreshLists();
    }

    /// <summary>Another task is open: nothing selected, and it starts at its first block.</summary>
    private void TaskChanged()
    {
        _selectedStep = -1;
        _tilePage = 0;
        _runner.Rewind();
    }

    // ================================================================ timeline

    private PendantStep Selected =>
        _store != null && _selectedStep >= 0 && _selectedStep < _store.Steps.Count ? _store.Steps[_selectedStep] : null;

    private void RefreshTimeline()
    {
        var steps = _store?.Steps ?? new List<PendantStep>();
        _taskNameLabel.text = _store == null ? "" : _store.Task.name;
        _tilePage = PageOf(_tilePage, steps.Count, Tiles, _tilePageLabel);
        if (_selectedStep >= steps.Count) _selectedStep = steps.Count - 1;
        _emptyLabel.gameObject.SetActive(steps.Count == 0);
        for (var i = 0; i < Tiles; i++)
        {
            var index = _tilePage * Tiles + i;
            var (tile, box, icon) = _tiles[i];
            tile.gameObject.SetActive(index < steps.Count);
            if (index >= steps.Count) continue;
            var step = steps[index];
            var detail = step.NeedsPose ? "no pose yet" : step.IsMotion ? step.pose
                : step.kind == PendantStepKind.Wait ? $"{step.seconds:0.#} s" : "";
            var next = !Running && index == _runner.Current && _runner.Current > 0;
            PendantUi.SetButton(tile, $"{(next ? "> " : "")}{AppName(step.kind)}\n{detail}",
                index == _runner.Failed ? FailedTile
                : Running && index == _runner.Current ? RunningTile
                : index == _selectedStep ? Picked : Paper);
            box.color = step.NeedsPose ? LibraryRow : AppColour(step.kind);
            icon.texture = PendantIcons.For(step.kind);
        }

        var selected = Selected;
        _editBar.SetActive(selected != null && !Running);
        if (selected == null) return;
        _motionEdit.SetActive(selected.IsMotion);
        _waitEdit.SetActive(!selected.IsMotion); // also fills the row for the gripper blocks
        foreach (Transform child in _waitEdit.transform)
            if (child.TryGetComponent<Button>(out _)) child.gameObject.SetActive(selected.kind == PendantStepKind.Wait);
        _waitLabel.text = selected.kind == PendantStepKind.Wait ? $"{selected.seconds:0.#} s" : "";
        _stepPoseLabel.text = selected.NeedsPose ? "no pose yet" : selected.pose;
        PendantUi.SetButton(_motionButton, selected.kind == PendantStepKind.MoveLinear ? "by line" : "by joints");
    }

    private void TilePressed(int tile)
    {
        var index = _tilePage * Tiles + tile;
        if (_store == null || index >= _store.Steps.Count) return;
        _selectedStep = _selectedStep == index ? -1 : index;
        RefreshLists();
    }

    private void AddApp(PendantStepKind kind)
    {
        if (AddStep(new PendantStep { kind = kind }) && Selected is { NeedsPose: true })
            _jogger.Say($"{AppName(kind)} added. Jog the robot into place, then press Teach here.");
    }

    /// <summary>Adds a block after the selected one, or at the end.</summary>
    private bool AddStep(PendantStep step, bool atEnd = false)
    {
        if (!Editable()) return false;
        var steps = _store.Steps;
        var at = !atEnd && _selectedStep >= 0 && _selectedStep < steps.Count ? _selectedStep + 1 : steps.Count;
        steps.Insert(at, step);
        _selectedStep = at;
        _tilePage = at / Tiles;
        _store.Save();
        _runner.Rewind();
        _jogger.Say($"Block {at + 1}: {step.Describe()}.");
        return true;
    }

    private void MoveStep(int by)
    {
        if (!Editable() || Selected == null) return;
        var steps = _store.Steps;
        var to = _selectedStep + by;
        if (to < 0 || to >= steps.Count) return;
        (steps[_selectedStep], steps[to]) = (steps[to], steps[_selectedStep]);
        _selectedStep = to;
        _tilePage = to / Tiles;
        _store.Save();
        _runner.Rewind();
    }

    private void RemoveStep()
    {
        if (!Editable() || Selected == null) return;
        _store.Steps.RemoveAt(_selectedStep);
        _selectedStep = Math.Min(_selectedStep, _store.Steps.Count - 1);
        _store.Save();
        _runner.Rewind();
    }

    private void StartHere()
    {
        if (Selected == null || Running) return;
        _runner.StartAt(_selectedStep);
        _jogger.Say($"The task starts at block {_selectedStep + 1} next time.");
    }

    /// <summary>Saves a changed block; a failure mark on it is out of date.</summary>
    private void BlockChanged()
    {
        _store.Save();
        _runner.StartAt(_runner.Current);
    }

    private void TeachHere()
    {
        if (!Editable() || Selected is not { IsMotion: true } step) return;
        var pose = SavePose();
        if (pose == null) return;
        step.pose = pose.name;
        BlockChanged();
        _jogger.Say($"Block {_selectedStep + 1} now goes to {pose.name}, where the robot is.");
    }

    private void NextPose(int by)
    {
        if (!Editable() || Selected is not { IsMotion: true } step) return;
        // The poses of this task come first: with many saved poses, those are the ones to go back to.
        var others = _store.Steps.Where(s => s != step).Select(s => s.pose).ToHashSet();
        var poses = _store.Program.poses.OrderBy(p => others.Contains(p.name) ? 0 : 1).ToList();
        if (poses.Count == 0)
        {
            _jogger.Say("No poses saved yet: jog the robot into place, then press Teach here.");
            return;
        }

        var at = poses.FindIndex(p => p.name == step.pose);
        at = at < 0 ? (by > 0 ? 0 : poses.Count - 1) : (at + by + poses.Count) % poses.Count;
        step.pose = poses[at].name;
        BlockChanged();
    }

    private void ToggleStepMotion()
    {
        if (!Editable() || Selected is not { IsMotion: true } step) return;
        step.kind = step.kind == PendantStepKind.MoveJoints ? PendantStepKind.MoveLinear : PendantStepKind.MoveJoints;
        BlockChanged();
    }

    private void ChangeWait(double by)
    {
        if (!Editable() || Selected is not { kind: PendantStepKind.Wait } step) return;
        step.seconds = Math.Clamp(step.seconds + by, 0.5, 60);
        BlockChanged();
    }

    // ================================================================ running

    private void RunPressed()
    {
        if (Running)
        {
            _runner.Stop("Task stopped (Stop task).");
            return;
        }

        if (!CanStart(true)) return;
        var physical = GhostParts.IsPhysical(_session.RobotDescription);
        Ask((physical ? "Run this task on the PHYSICAL robot?\n" : $"Run {_store.Task.name}?\n") +
            "The robot starts moving at once. Keep the enabling device held if this lab needs it.",
            null, ("Run", Green, () => StartSequence(true, confirmed: true)));
    }

    /// <summary>Whether the task can start: nothing blocks the robot, and every block to run is taught.</summary>
    private bool CanStart(bool all)
    {
        if (_store == null || Running) return false;
        var blocker = _jogger.Blocker();
        if (blocker != null)
        {
            _jogger.Say(blocker);
            return false;
        }

        var steps = _store.Steps;
        var first = _runner.Current >= steps.Count ? 0 : _runner.Current;
        for (var i = first; i < (all ? steps.Count : Math.Min(first + 1, steps.Count)); i++)
        {
            if (!steps[i].NeedsPose) continue;
            _selectedStep = i;
            _tilePage = i / Tiles;
            RefreshLists();
            _jogger.Say($"Block {i + 1} has no pose yet: jog there and press Teach here, or choose a pose with < and >.");
            return false;
        }

        return true;
    }

    private void StartSequence(bool all, bool confirmed = false)
    {
        if (!CanStart(all)) return;
        if (!confirmed && GhostParts.IsPhysical(_session.RobotDescription) &&
            !_jogger.Confirmed(all ? "run" : "step", "Press again within 5 s to run on the PHYSICAL robot."))
            return;

        HideGhost();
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
        // and nothing moves again until the student presses Reset.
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
    /// stop what this pendant has moving, without the STOP latch (no Reset needed, like the real device).
    /// A velocity jog only loses its hold, so the driver's 200 ms deadman brings the arm to rest, as when the jog
    /// button is released. A step, Go, sequence or other move ("moving") gets robot:stop.
    /// Nothing moving: nothing is sent; new commands are refused by <see cref="PendantJogger.Blocker"/>.
    /// </summary>
    public async void StopMotion(string why)
    {
        if (_session == null || _jogger == null || _runner == null) return;
        var sequence = _runner.State != PendantSequenceRunner.RunState.Idle;
        var commanded = sequence || _moving || Time.unscaledTime - _moveSent < MoveSettles || _jogger.StepActive ||
                        _session.RobotState?.Mode == "moving";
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
    private void ResetStop()
    {
        _safety ??= GetComponent<PendantSafety>();
        if (_safety != null && (_safety.EStopPressed || _safety.StoppedByOperator))
        {
            if (!EStopHolds()) _jogger.Say("Release the stop device first.");
            return;
        }

        _jogger.StopLatched = false;
        _stopResult = null;
        _jogger.Say("Reset: the robot can be moved again.");
    }
}
