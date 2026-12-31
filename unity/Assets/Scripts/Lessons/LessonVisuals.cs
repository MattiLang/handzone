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
using TMPro;
using UnityEngine;

#endregion

/// <summary>
/// What a lesson shows on the robot: names, a ring around a joint, the tool center point and the X, Y and Z arrows.
/// Everything is made when it is first asked for and removed with <see cref="Clear"/>, so the lab is clean without it.
/// </summary>
public sealed class LessonVisuals
{
    private const float LabelMetresPerPixel = 0.001f;
    private const float LabelLift = 0.13f; // towards the viewer, so the arm does not hide the name [m]
    private const float ToolArrowLength = 0.16f;
    private const float BaseArrowLength = 0.4f; // out of the base, which is about 0.1 m wide on each side
    private const int RingPoints = 40;

    private static readonly Color RingColour = new(1f, 0.62f, 0.1f, 1f);
    private static readonly Color[] AxisColours = { new(0.9f, 0.2f, 0.2f), new(0.2f, 0.75f, 0.2f), new(0.25f, 0.45f, 1f) };
    private static readonly string[] AxisNames = { "X", "Y", "Z" };

    // Where along its axis each joint turns visibly, from the joint's origin [m]: the origins of J1, J3 and J5 lie
    // inside the next joint's housing.
    private static readonly float[] RingOffsets = { -0.17f, 0f, -0.12f, 0f, -0.22f, 0f, 0.05f };

    private readonly RobotTwin _twin;
    private readonly Transform _root;
    private readonly List<UrdfJoint> _joints;
    private readonly List<(Transform label, Transform anchor, Vector3 offset)> _labels = new();
    private readonly List<Material> _materials = new();
    private readonly List<Mesh> _meshes = new();
    private LineRenderer _ring;
    private Transform _ringLabel;
    private int _ringJoint = -1;
    private readonly List<(LineRenderer ring, Transform device, float radius)> _marks = new();
    private Transform _tcpBall;

    /// <summary>A dot at a point of a link, and its name beside it with a line in between.</summary>
    private sealed class Pointer
    {
        public Transform Dot, Label, Link;
        public Vector3 Local; // in the link's Unity frame
        public LineRenderer Line;
        public float Side; // from the point to the middle of the name, to the viewer's right [m]
        public float LineEnd;
    }

    private const float PointerGap = 0.1f; // from the point to the name, clear of the gripper [m]
    private readonly List<Pointer> _pointers = new();
    private readonly List<(Transform part, Transform link, Vector3 local)> _attached = new();
    private LineRenderer _path; // the part of the tool's path that is being drawn
    private readonly List<LineRenderer> _paths = new();
    private const float PathStep = 0.004f; // between two points [m]
    private static readonly Color CurveColour = new(1f, 0.55f, 0.05f, 1f), LineColour = new(0.15f, 0.45f, 1f, 1f);
    private Arrows _baseArrows, _toolArrows;

    private static readonly Color KnownColour = new(0.15f, 0.55f, 1f, 1f);
    private readonly LabTable _table;
    private bool _tableHidden;

    public LessonVisuals(RobotTwin twin)
    {
        _twin = twin;
        _root = new GameObject("Lesson visuals").transform;
        _joints = twin.GetComponentsInChildren<UrdfJoint>(true)
            .Where(j => j.IsMovable && !twin.fingerJoints.Contains(j))
            .OrderBy(j => j.jointName) // fr3_joint1 … fr3_joint7
            .ToList();
        _table = twin.GetComponentInChildren<LabTable>(true);
    }

    public int JointCount => _joints.Count;

    /// <summary>A link of the robot by its URDF name, e.g. fr3_link4; null when the model has none.</summary>
    public Transform Link(string name) =>
        _twin.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == name);

    /// <summary>Removes everything this lesson shows.</summary>
    public void Clear()
    {
        if (_root != null) // gone when the scene was closed
            foreach (Transform child in _root) Object.Destroy(child.gameObject);
        foreach (var material in _materials) Object.Destroy(material);
        _materials.Clear();
        foreach (var mesh in _meshes) Object.Destroy(mesh);
        _meshes.Clear();
        _labels.Clear();
        _marks.Clear();
        _pointers.Clear();
        _attached.Clear();
        _ring = null;
        _ringLabel = null;
        _ringJoint = -1;
        _tcpBall = null;
        _path = null;
        _paths.Clear();
        _baseArrows = null;
        _toolArrows = null;
        HideTable(false);
    }

    public void SetVisible(bool visible)
    {
        _root.gameObject.SetActive(visible);
        DrawTable(!visible || !_tableHidden); // without the lesson, the lab is complete
    }

    public void Destroy()
    {
        Clear();
        if (_root != null) Object.Destroy(_root.gameObject);
    }

    // ---------------------------------------------------------------- names

    /// <summary>A name that stays with a part and faces the viewer.</summary>
    public void Name(Transform part, string text, Vector3 offset = default)
    {
        if (part != null) _labels.Add((CreateLabel(text, 26), part, offset));
    }

    /// <summary>
    /// Points at a spot on a link, with the name to the viewer's left or right: for spots close together, whose names
    /// would cover each other.
    /// </summary>
    /// <param name="offset">From the link's origin, as <see cref="RobotFrame.ToUnity"/> gives it.</param>
    public void Point(Transform link, string text, bool right, Vector3 offset = default)
    {
        if (link == null) return;
        var dot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Object.Destroy(dot.GetComponent<Collider>());
        dot.name = "Point " + text;
        dot.transform.SetParent(_root, false);
        dot.transform.localScale = Vector3.one * 0.014f;
        var material = OnTopMaterial(RingColour);
        dot.GetComponent<Renderer>().sharedMaterial = material;

        var line = GhostParts.CreateLine(_root, "Pointer", RingColour, 0.003f);
        _materials.Add(line.sharedMaterial);
        line.sharedMaterial = material;
        line.positionCount = 2;

        var label = CreateLabel(text, 26);
        var half = ((RectTransform)label).sizeDelta.x / 2 * LabelMetresPerPixel;
        var sign = right ? 1 : -1;
        _pointers.Add(new Pointer
        {
            Dot = dot.transform, Label = label, Link = link, Local = offset, Line = line,
            Side = sign * (PointerGap + half), LineEnd = sign * PointerGap
        });
    }

    /// <summary>A see-through block that moves with a link, e.g. a longer finger. Centre and size as <see cref="RobotFrame.ToUnity"/> gives them.</summary>
    public void Attach(Transform link, Vector3 centre, Vector3 size)
    {
        if (link == null) return;
        var part = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Object.Destroy(part.GetComponent<Collider>());
        part.name = "Extra part";
        part.transform.SetParent(_root, false);
        part.transform.localScale = new Vector3(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z));
        part.GetComponent<Renderer>().sharedMaterial = NewMaterial(new Color(RingColour.r, RingColour.g, RingColour.b, 0.5f));
        _attached.Add((part.transform, link, centre));
    }

    /// <summary>
    /// A wooden block on the table, in the robot's base frame [m]. A simulated robot can grasp it; without a session, it
    /// is only there to stand on.
    /// </summary>
    public WoodenBlock AddBlock(SessionClient session, double x, double y, double yaw = 0, WoodenBlock below = null,
        double table = BlockModel.TableTop) =>
        WoodenBlock.Create(_root, _twin, session, x, y, yaw, below, table);

    /// <summary>A flat marked square on the table, with its name. In the robot's base frame [m].</summary>
    public void Square(string text, double x, double y, float size)
    {
        const float thick = 0.001f;
        var square = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Object.Destroy(square.GetComponent<Collider>());
        square.name = "Marked square";
        square.transform.SetParent(_root, false);
        square.transform.SetPositionAndRotation(
            _twin.baseLink.TransformPoint(RobotFrame.ToUnity(x, y, BlockModel.TableTop + thick)), _twin.baseLink.rotation);
        square.transform.localScale = new Vector3(size, thick, size);
        square.GetComponent<Renderer>().sharedMaterial = NewMaterial(new Color(RingColour.r, RingColour.g, RingColour.b, 0.8f));
        Point(square.transform, text, false, RobotFrame.ToUnity(-0.5, 0, 0)); // at its edge: the block stands on it
    }

    // ---------------------------------------------------------------- the table, and what the robot knows of it

    /// <summary>Hides the real table, to show only what the robot knows. It comes back when the step closes.</summary>
    public void HideTable(bool hide)
    {
        if (_tableHidden == hide) return;
        _tableHidden = hide;
        DrawTable(!hide);
    }

    private void DrawTable(bool draw)
    {
        if (_table == null) return; // also when the scene was closed
        foreach (var part in _table.GetComponentsInChildren<Renderer>(true)) part.enabled = draw;
    }

    /// <summary>
    /// The table as the robot knows it: a see-through blue surface at the height in its settings. Its edge is also
    /// visible through things that lie on the table.
    /// </summary>
    /// <param name="top">The height in the settings [m].</param>
    public void ShowKnownTable(float top = (float)BlockModel.TableTop)
    {
        if (_table == null) return;
        const float thick = 0.002f;
        Box("Known table", (_table.xMin + _table.xMax) / 2, (_table.yMin + _table.yMax) / 2,
            top + thick / 2, _table.xMax - _table.xMin, _table.yMax - _table.yMin, thick,
            NewMaterial(new Color(KnownColour.r, KnownColour.g, KnownColour.b, 0.45f)));

        var edge = GhostParts.CreateLine(_root, "Known table's edge", KnownColour, 0.006f);
        _materials.Add(edge.sharedMaterial);
        edge.sharedMaterial = OnTopMaterial(KnownColour);
        edge.loop = true;
        var corners = new[]
        {
            (_table.xMin, _table.yMin), (_table.xMax, _table.yMin), (_table.xMax, _table.yMax), (_table.xMin, _table.yMax)
        };
        edge.positionCount = corners.Length;
        for (var i = 0; i < corners.Length; i++)
            edge.SetPosition(i, _twin.baseLink.TransformPoint(
                RobotFrame.ToUnity(corners[i].Item1, corners[i].Item2, top + thick)));
    }

    /// <summary>A board that lies on the table. Returns its material, so that a step can colour it.</summary>
    public Material AddBoard(float x, float y, float size, float thick)
    {
        var material = NewMaterial(new Color(0.76f, 0.56f, 0.34f, 0.8f)); // see-through: a finger inside it has to show
        Box("Board", x, y, (float)BlockModel.TableTop + thick / 2, size, size, thick, material);
        return material;
    }

    /// <summary>
    /// Shows the real table at another place than the robot thinks: the robot stands on a thicker plate, or was moved.
    /// Only the picture changes.
    /// </summary>
    /// <param name="top">The height of the tabletop in the robot's base frame [m].</param>
    /// <param name="shift">How far the table lies further forward, along the robot's X [m].</param>
    /// <param name="seeThrough">So that the blue table shows when it lies below this one.</param>
    public void ShowOtherTable(float top, float shift = 0, bool seeThrough = false)
    {
        if (_table == null) return;
        HideTable(true);
        float midX = (_table.xMin + _table.xMax) / 2 + shift, midY = (_table.yMin + _table.yMax) / 2;
        float sizeX = _table.xMax - _table.xMin, sizeY = _table.yMax - _table.yMin;
        var dark = NewMaterial(new Color(0.25f, 0.25f, 0.27f, seeThrough ? 0.35f : 1));
        var grey = NewMaterial(new Color(0.7f, 0.7f, 0.72f, 1));
        foreach (var solid in seeThrough ? new[] { grey } : new[] { dark, grey })
        {
            solid.SetFloat("_ZWrite", 1); // drawn before the blue table
            solid.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Geometry;
        }

        Box("Other table", midX, midY, top - _table.topThickness / 2, sizeX, sizeY, _table.topThickness, dark);
        Box("Plate", 0, 0, top / 2, _table.basePlateLength, _table.basePlateWidth, -top, grey);

        // The legs stand on the same floor as before.
        float floor = _table.topZ - _table.heightAboveFloor, under = top - _table.topThickness, leg = _table.legSize;
        foreach (var x in new[] { -1, 1 })
        foreach (var y in new[] { -1, 1 })
            Box("Leg", midX + x * (sizeX - leg) / 2, midY + y * (sizeY - leg) / 2, (floor + under) / 2, leg, leg,
                under - floor, grey);
    }

    /// <summary>Red fingers at a place where the gripper could go, visible through the table.</summary>
    /// <param name="tip">The height of the fingertips in the robot's base frame [m].</param>
    public void ShowFingers(float x, float y, float tip)
    {
        const float length = 0.06f, apart = 0.048f; // from the middle, with the gripper open
        var red = OnTopMaterial(new Color(0.9f, 0.15f, 0.1f, 0.8f));
        Box("Finger", x, y - apart, tip + length / 2, 0.0175f, 0.0152f, length, red);
        Box("Finger", x, y + apart, tip + length / 2, 0.0175f, 0.0152f, length, red);
    }

    /// <summary>Colours the table: green where the gripper can reach, orange where it is too close or too far.</summary>
    /// <param name="near">From the middle of the base [m].</param>
    public void ShowReach(float near, float far)
    {
        if (_table == null) return;
        var angles = new List<float>();
        for (var i = 0; i < 120; i++) angles.Add(i * 2 * Mathf.PI / 120 - Mathf.PI);
        foreach (var x in new[] { _table.xMin, _table.xMax })
        foreach (var y in new[] { _table.yMin, _table.yMax })
            angles.Add(Mathf.Atan2(y, x)); // so that the corners are sharp
        angles.Sort();

        var no = NewMaterial(new Color(1f, 0.5f, 0.05f, 0.5f));
        var yes = NewMaterial(new Color(0.1f, 0.75f, 0.3f, 0.5f));
        Zone(angles, 0, near, no);
        Zone(angles, near, far, yes);
        Zone(angles, far, 10, no);
    }

    /// <summary>The part of the table between two distances from the middle of the base.</summary>
    private void Zone(List<float> angles, float from, float to, Material material)
    {
        var points = new List<Vector3>();
        var triangles = new List<int>();
        for (var i = 0; i < angles.Count; i++)
        {
            float x = Mathf.Cos(angles[i]), y = Mathf.Sin(angles[i]);
            var edge = Mathf.Min(ToEdge(x, _table.xMin, _table.xMax), ToEdge(y, _table.yMin, _table.yMax));
            foreach (var r in new[] { Mathf.Min(from, edge), Mathf.Min(to, edge) })
                points.Add(RobotFrame.ToUnity(x * r, y * r, BlockModel.TableTop + 0.002));
            int a = 2 * i, b = 2 * ((i + 1) % angles.Count);
            triangles.AddRange(new[] { a, a + 1, b, b, a + 1, b + 1 });
        }

        var mesh = new Mesh { hideFlags = HideFlags.DontSave };
        mesh.SetVertices(points);
        mesh.SetNormals(points.Select(_ => Vector3.up).ToList());
        mesh.SetTriangles(triangles, 0);
        _meshes.Add(mesh);
        material.SetFloat("_Cull", 0); // seen from both sides

        var zone = new GameObject("Reach");
        zone.transform.SetParent(_root, false);
        zone.transform.SetPositionAndRotation(_twin.baseLink.position, _twin.baseLink.rotation);
        zone.AddComponent<MeshFilter>().sharedMesh = mesh;
        zone.AddComponent<MeshRenderer>().sharedMaterial = material;
    }

    /// <summary>How far it is from the base to the table's edge, in a direction of which this is one part.</summary>
    private static float ToEdge(float direction, float min, float max) =>
        Mathf.Abs(direction) < 1e-5f ? float.PositiveInfinity : (direction > 0 ? max : min) / direction;

    /// <summary>A block along the robot's axes, by its centre and size in the base frame [m].</summary>
    private void Box(string name, float x, float y, float z, float sizeX, float sizeY, float sizeZ, Material material)
    {
        var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Object.Destroy(box.GetComponent<Collider>());
        box.name = name;
        box.transform.SetParent(_root, false);
        box.transform.SetPositionAndRotation(_twin.baseLink.TransformPoint(RobotFrame.ToUnity(x, y, z)),
            _twin.baseLink.rotation);
        box.transform.localScale = new Vector3(sizeY, sizeZ, sizeX); // robot x, y, z are Unity z, x, y
        box.GetComponent<Renderer>().sharedMaterial = material;
    }

    /// <summary>A ring around a device on the side table, with its name and what it is for.</summary>
    public void Mark(Transform device, string text, float radius, float labelHeight)
    {
        if (device == null) return;
        Name(device, text, Vector3.up * labelHeight);
        Circle(device, radius);
    }

    /// <summary>A level circle around a part, e.g. the space the arm can reach.</summary>
    public void Circle(Transform centre, float radius)
    {
        if (centre == null) return;
        var ring = GhostParts.CreateLine(_root, "Circle", RingColour, 0.012f);
        _materials.Add(ring.sharedMaterial);
        ring.loop = true;
        ring.positionCount = RingPoints;
        _marks.Add((ring, centre, radius));
    }

    /// <summary>Colours the rings around the devices: green while the device lets the robot move.</summary>
    public void ShowMarksActive(bool active)
    {
        foreach (var (ring, _, _) in _marks) ring.sharedMaterial.color = active ? PendantUi.Good : RingColour;
    }

    private Transform CreateLabel(string text, float fontSize)
    {
        var go = new GameObject("Label " + text, typeof(RectTransform));
        var rect = (RectTransform)go.transform;
        rect.SetParent(_root, false);
        rect.localScale = Vector3.one * LabelMetresPerPixel;
        go.AddComponent<Canvas>().renderMode = RenderMode.WorldSpace;
        go.AddComponent<UnityEngine.UI.CanvasScaler>().dynamicPixelsPerUnit = 2;
        var background = PendantUi.Image(rect, "Background", PendantUi.Background);
        background.raycastTarget = false;
        PendantUi.Stretch(background.rectTransform);
        var label = PendantUi.Label(rect, text, fontSize, -1, TextAlignmentOptions.Center);
        label.textWrappingMode = TextWrappingModes.NoWrap;
        PendantUi.Stretch(label.rectTransform);
        rect.sizeDelta = label.GetPreferredValues(text) + new Vector2(20, 10);

        // Readable in front of the robot, also when the part it names is behind it.
        background.material = OnTopMaterial(Color.white);
        var letters = label.fontMaterial; // this label's own copy
        DrawOnTop(letters);
        _materials.Add(letters);
        return rect;
    }

    // ---------------------------------------------------------------- joints

    /// <summary>Rings a joint (from 0) where it turns, with its name; -1 hides the ring.</summary>
    public void Ring(int joint)
    {
        if (joint == _ringJoint) return;
        _ringJoint = joint;
        if (_ringLabel != null) Object.Destroy(_ringLabel.gameObject);
        _ringLabel = null;
        if (joint < 0 || joint >= _joints.Count)
        {
            _ringJoint = -1;
            if (_ring != null) _ring.enabled = false;
            return;
        }

        if (_ring == null)
        {
            _ring = GhostParts.CreateLine(_root, "Joint ring", RingColour, 0.012f);
            _materials.Add(_ring.sharedMaterial);
            _ring.loop = true;
            _ring.positionCount = RingPoints;
        }

        _ring.enabled = true;
        _ringLabel = CreateLabel($"J{joint + 1}", 34);
    }

    // ---------------------------------------------------------------- the path of a task

    /// <summary>Removes the path drawn so far, for a new run.</summary>
    public void ClearPath()
    {
        foreach (var part in _paths) Object.Destroy(part.gameObject); // the materials go with the step
        _paths.Clear();
        _path = null;
    }

    /// <summary>Starts a new part of the path: blue for a straight line, orange for a joint motion.</summary>
    public void StartPath(bool straight)
    {
        _path = GhostParts.CreateLine(_root, "Path", straight ? LineColour : CurveColour, 0.008f);
        _materials.Add(_path.sharedMaterial);
        _paths.Add(_path);
    }

    /// <summary>Ends the part: the tool waits, or the task stopped.</summary>
    public void EndPath() => _path = null;

    /// <summary>Draws the path on to where the tool is now.</summary>
    public void DrawPath()
    {
        if (_path == null || _twin.tcp == null) return;
        var point = _twin.tcp.position;
        var count = _path.positionCount;
        if (count > 0 && Vector3.Distance(_path.GetPosition(count - 1), point) < PathStep) return;
        _path.positionCount = count + 1;
        _path.SetPosition(count, point);
    }

    // ---------------------------------------------------------------- tool center point and frames

    /// <summary>A ball at the tool center point.</summary>
    public void ShowTcp()
    {
        if (_tcpBall != null || _twin.tcp == null) return;
        var ball = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Object.Destroy(ball.GetComponent<Collider>());
        ball.name = "Tool center point";
        ball.transform.SetParent(_root, false);
        ball.transform.localScale = Vector3.one * 0.025f;
        ball.GetComponent<Renderer>().sharedMaterial = NewMaterial(RingColour);
        _tcpBall = ball.transform;
    }

    /// <summary>The X, Y and Z arrows of one frame, with their names and a title.</summary>
    private sealed class Arrows
    {
        public Transform Root;
        public float Length;
        public readonly List<Transform> Labels = new();
        public Transform Title;
        public UnityEngine.UI.Image TitleBackground;
    }

    /// <summary>
    /// The base frame where Franka defines it: at the centre of the robot's base, Z along the axis of the first joint.
    /// </summary>
    public void ShowBaseFrame(bool selected)
    {
        if (_twin.baseLink == null) return;
        _baseArrows ??= CreateArrows("Base frame", BaseArrowLength);
        Highlight(_baseArrows, selected);
    }

    /// <summary>The tool frame, at the tool center point; it turns with the gripper.</summary>
    public void ShowToolFrame(bool selected)
    {
        if (_twin.tcp == null) return;
        _toolArrows ??= CreateArrows("Tool frame", ToolArrowLength);
        Highlight(_toolArrows, selected);
    }

    /// <summary>The frame chosen on the tablet has a coloured title.</summary>
    private static void Highlight(Arrows arrows, bool selected) =>
        arrows.TitleBackground.color = selected ? PendantUi.Selected : PendantUi.Background;

    private Arrows CreateArrows(string title, float length)
    {
        var arrows = new Arrows { Root = new GameObject(title).transform, Length = length };
        arrows.Root.SetParent(_root, false);
        for (var i = 0; i < 3; i++)
        {
            var direction = Direction(i);
            var material = OnTopMaterial(AxisColours[i]);
            Bar(arrows.Root, direction, length / 2, new Vector3(0.007f, 0.007f, length), material);
            Bar(arrows.Root, direction, length, new Vector3(0.02f, 0.02f, 0.02f), material);
            var label = CreateLabel(AxisNames[i], 30);
            label.GetComponentInChildren<UnityEngine.UI.Image>().color = AxisColours[i];
            arrows.Labels.Add(label);
        }

        arrows.Title = CreateLabel(title, 26);
        arrows.TitleBackground = arrows.Title.GetComponentInChildren<UnityEngine.UI.Image>();
        return arrows;
    }

    /// <summary>The robot's x, y or z (0..2) in a link's Unity frame.</summary>
    private static Vector3 Direction(int axis) =>
        RobotFrame.ToUnity(axis == 0 ? 1 : 0, axis == 1 ? 1 : 0, axis == 2 ? 1 : 0);

    private static void Bar(Transform parent, Vector3 direction, float distance, Vector3 size, Material material)
    {
        var bar = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Object.Destroy(bar.GetComponent<Collider>());
        bar.transform.SetParent(parent, false);
        bar.transform.localPosition = direction * distance;
        bar.transform.localRotation = Quaternion.FromToRotation(Vector3.forward, direction);
        bar.transform.localScale = size;
        bar.GetComponent<Renderer>().sharedMaterial = material;
    }

    /// <summary>A plain colour that the robot does not hide: the base frame starts inside the base.</summary>
    private Material OnTopMaterial(Color colour)
    {
        var material = new Material(Shader.Find("UI/Default")) { hideFlags = HideFlags.DontSave, color = colour };
        DrawOnTop(material);
        _materials.Add(material);
        return material;
    }

    private static void DrawOnTop(Material material) =>
        material.SetInt("unity_GUIZTestMode", (int)UnityEngine.Rendering.CompareFunction.Always);

    private Material NewMaterial(Color colour)
    {
        var material = GhostParts.TransparentMaterial(colour);
        _materials.Add(material);
        return material;
    }

    // ---------------------------------------------------------------- following the robot

    /// <summary>Moves everything with the robot and turns the names to the viewer. Call after the robot has moved.</summary>
    public void Follow()
    {
        var viewer = Camera.main;
        if (viewer == null) return;
        var eye = viewer.transform.position;

        foreach (var (label, anchor, offset) in _labels)
            if (label != null && anchor != null)
                Place(label, anchor.position + offset, eye, LabelLift);

        if (_ring != null && _ringJoint >= 0)
        {
            var joint = _joints[_ringJoint];
            var axis = joint.transform.TransformDirection(joint.axis).normalized;
            var centre = joint.transform.position + axis * RingOffsets[Mathf.Min(_ringJoint, RingOffsets.Length - 1)];
            var side = Vector3.Cross(axis, Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            var other = Vector3.Cross(axis, side);
            for (var i = 0; i < RingPoints; i++)
            {
                var angle = i * 2 * Mathf.PI / RingPoints;
                _ring.SetPosition(i, centre + (side * Mathf.Cos(angle) + other * Mathf.Sin(angle)) * 0.1f);
            }

            Place(_ringLabel, centre + Vector3.up * 0.04f, eye, LabelLift);
        }

        foreach (var (ring, device, radius) in _marks)
        {
            if (ring == null || device == null) continue;
            for (var i = 0; i < RingPoints; i++)
            {
                var angle = i * 2 * Mathf.PI / RingPoints;
                ring.SetPosition(i, device.position + new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * radius);
            }
        }

        foreach (var (part, link, local) in _attached)
            if (part != null && link != null)
                part.SetPositionAndRotation(link.TransformPoint(local), link.rotation);

        foreach (var pointer in _pointers)
        {
            if (pointer.Dot == null || pointer.Link == null) continue;
            var point = pointer.Link.TransformPoint(pointer.Local);
            var right = viewer.transform.right;
            pointer.Dot.position = point;
            pointer.Line.SetPosition(0, point);
            pointer.Line.SetPosition(1, point + right * pointer.LineEnd);
            Place(pointer.Label, point + right * pointer.Side, eye, 0.02f);
        }

        if (_tcpBall != null) _tcpBall.position = _twin.tcp.position;

        if (_baseArrows != null) FollowFrame(_baseArrows, _twin.baseLink, eye);
        if (_toolArrows != null) FollowFrame(_toolArrows, _twin.tcp, eye);
    }

    private static void FollowFrame(Arrows arrows, Transform frame, Vector3 eye)
    {
        arrows.Root.SetPositionAndRotation(frame.position, frame.rotation);
        for (var i = 0; i < 3; i++)
            Place(arrows.Labels[i], arrows.Root.TransformPoint(Direction(i) * (arrows.Length + 0.035f)), eye, 0.02f);
        Place(arrows.Title, arrows.Root.position + Vector3.up * (arrows.Length + 0.1f), eye, 0.02f);
    }

    private static void Place(Transform label, Vector3 position, Vector3 eye, float lift)
    {
        var towards = eye - position;
        if (towards.sqrMagnitude < 1e-4f) return;
        // Never further than halfway to the viewer, however close they stand.
        label.position = position + towards.normalized * Mathf.Min(lift, towards.magnitude / 2);
        label.rotation = Quaternion.LookRotation(label.position - eye, Vector3.up);
    }
}
