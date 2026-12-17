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
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Filtering;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Haptics;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

#endregion

/// <summary>
/// A grabbable training prop on a cable from the robot's base (the FR3's emergency stop and enabling device).
/// No physics: the cable is a drawn curve, recomputed each frame; a device that is let go drops straight down onto
/// the table or the floor (computed from the lab table's measurements, so it never pushes the robot twin or the
/// pendant) and never floats where it was let go. Beyond the cable's length the device is pulled from the hand.
/// The device is built inactive by its creator, which calls <see cref="Init"/> and then activates it.
/// </summary>
public abstract class TetheredDevice : MonoBehaviour
{
    [Tooltip("Cable length from the anchor on the base [m].")]
    public float cableLength = 3f;

    [Tooltip("From this distance the holding hand gets a haptic warning [m].")]
    public float warnDistance = 2.8f;

    [Tooltip("Height of the device's origin above the surface it rests on [m].")]
    public float restHeight = 0.03f;

    [Tooltip("Cable width [m].")]
    public float cableWidth = 0.007f;

    public Color cableColour = new(0.05f, 0.05f, 0.06f);

    /// <summary>The cable's connector on the robot base (follows the robot).</summary>
    public Transform Anchor { get; private set; }

    /// <summary>Where the cable leaves the device.</summary>
    protected Transform CableExit { get; set; }

    protected XRGrabInteractable Grab { get; private set; }

    /// <summary>The interactor holding the device, or null.</summary>
    public IXRSelectInteractor Holder => Grab != null && Grab.isSelected ? Grab.firstInteractorSelecting : null;

    protected LabSurfaces Surfaces { get; private set; }

    private const int CablePoints = 20;
    private const float RegrabBlockSeconds = 1f;
    private LineRenderer _cable;
    private bool _falling;
    private Vector3 _velocity;
    private float _nextWarn;
    private float _blockedUntil;
    private bool _pulledAway;
    private Vector3 _homePosition;
    private Quaternion _homeRotation;

    /// <summary>Builds the shape (colliders included) under this inactive object; returns the grab colliders.</summary>
    protected abstract Collider[] BuildShape();

    /// <summary>The device was let go: by the hand, or pulled away by the cable (<paramref name="pulled"/>).</summary>
    protected virtual void OnLetGo(bool pulled) { }

    protected virtual void OnGrabbed(IXRSelectInteractor interactor) { }

    /// <summary>The device's rotation when it lies on a surface, keeping its heading.</summary>
    protected virtual Quaternion RestRotation(Quaternion current) =>
        Quaternion.Euler(0, current.eulerAngles.y, 0);

    public void Init(Transform anchor, LabSurfaces surfaces)
    {
        Anchor = anchor;
        Surfaces = surfaces;
        _homePosition = transform.localPosition;
        _homeRotation = transform.localRotation;

        var colliders = BuildShape();
        var body = gameObject.AddComponent<Rigidbody>();
        body.isKinematic = true;
        body.useGravity = false;

        // The object is still inactive, so the interactable registers these colliders only when it is activated.
        Grab = gameObject.AddComponent<XRGrabInteractable>();
        Grab.colliders.Clear();
        Grab.colliders.AddRange(colliders);
        Grab.movementType = XRBaseInteractable.MovementType.Instantaneous;
        Grab.throwOnDetach = false;
        // While put in a hand by AttachTo, no other hand can take it: that would leave the first hand's manual
        // select on, and it would then pick up whatever it touches.
        Grab.selectFilters.Add(new XRSelectFilterDelegate((interactor, _) =>
            Time.unscaledTime >= _blockedUntil && (_attachedTo == null || interactor == (IXRSelectInteractor)_attachedTo)));
        Grab.selectEntered.AddListener(args =>
        {
            _falling = false;
            _pulledAway = false;
            PendantLog.Log($"{name} grabbed by {args.interactorObject?.transform.name} " +
                           $"({(args.interactorObject as XRBaseInteractor)?.handedness})" +
                           (_attachedTo != null ? ", put in the hand by Pendant view" : ""));
            OnGrabbed(args.interactorObject);
        });
        Grab.selectExited.AddListener(args =>
        {
            PendantLog.Log($"{name} let go by {args.interactorObject?.transform.name}" +
                           (args.isCanceled ? " (cancelled: the hand was disabled)" : "") +
                           (_pulledAway ? " (cable pull)" : "") +
                           (_attachedTo != null && args.interactorObject == (IXRSelectInteractor)_attachedTo
                               ? ", was put in the hand by Pendant view" : ""));
            if (_attachedTo != null && args.interactorObject == (IXRSelectInteractor)_attachedTo) _attachedTo = null;
            if (Grab.isSelected) return; // passed to the other hand
            var pulled = _pulledAway;
            _pulledAway = false;
            StartFall();
            OnLetGo(pulled);
        });

        BuildCable();
    }

    private XRBaseInteractor _attachedTo;

    /// <summary>The hand <see cref="AttachTo"/> put the device in, while it holds it; else null.</summary>
    public XRBaseInteractor AttachedTo => _attachedTo;

    /// <summary>
    /// Puts the device in <paramref name="hand"/> as if grabbed, through XRI's manual interaction (the same select as a
    /// real grab: the same events, cable and logs), so it stays in the hand without holding the grip. Only when no hand
    /// holds it. Undo with <see cref="Detach"/>. Being held never presses anything.
    /// </summary>
    public bool AttachTo(XRBaseInteractor hand)
    {
        if (Grab == null || hand == null || Holder != null || _attachedTo != null) return false;
        _attachedTo = hand; // before the select, so the filter lets this hand in
        hand.StartManualInteraction((IXRSelectInteractable)Grab);
        if (Holder == (IXRSelectInteractor)hand) return true;
        _attachedTo = null;
        return false;
    }

    /// <summary>Lets go of a device put in a hand by <see cref="AttachTo"/>: the normal let-go (it drops).</summary>
    public void Detach()
    {
        var hand = _attachedTo;
        if (hand == null) return;
        // Ending the manual select exits the selection once; the selectExited listener clears _attachedTo.
        if (hand.isPerformingManualInteraction && hand.IsSelecting((IXRSelectInteractable)Grab)) hand.EndManualInteraction();
        _attachedTo = null;
    }

    /// <summary>Puts the device back where it started (its holder).</summary>
    [ContextMenu("Return to holder")]
    public void ReturnHome()
    {
        if (Holder != null) return;
        _falling = false;
        transform.localPosition = _homePosition;
        transform.localRotation = _homeRotation;
    }

    protected virtual void Update()
    {
        if (Anchor == null) return;
        var holder = Holder;
        if (holder != null) CheckCable(holder);
        else if (_falling) Fall();
    }

    private void LateUpdate() => DrawCable();

    // ---------------------------------------------------------------- cable limit

    private void CheckCable(IXRSelectInteractor holder)
    {
        var distance = Vector3.Distance(Anchor.position, CableExit.position);
        if (distance > cableLength)
        {
            // Pulled from the hand: the same as letting go (for the enabling device: released, so the robot stops).
            _pulledAway = true;
            _blockedUntil = Time.unscaledTime + RegrabBlockSeconds; // the grip is still closed: no instant re-grab
            Haptic(holder, 1f, 0.3f);
            // A device put in the hand by AttachTo: end the manual select, which exits it (once).
            if (_attachedTo != null && holder == (IXRSelectInteractor)_attachedTo) Detach();
            else Grab.interactionManager.SelectExit(holder, (IXRSelectInteractable)Grab);
            return;
        }

        if (distance > warnDistance && Time.unscaledTime >= _nextWarn)
        {
            var strength = Mathf.InverseLerp(warnDistance, cableLength, distance);
            Haptic(holder, Mathf.Lerp(0.2f, 0.7f, strength), 0.05f);
            _nextWarn = Time.unscaledTime + Mathf.Lerp(0.35f, 0.1f, strength);
        }
    }

    // ---------------------------------------------------------------- dropping

    private void StartFall()
    {
        _falling = true;
        _velocity = Vector3.zero;
        // A device let go farther out than the cable reaches hangs from the cable: bring it back within reach.
        if (Anchor == null) return;
        var offset = transform.position - Anchor.position;
        var reach = cableLength * 0.95f;
        if (offset.magnitude > reach) transform.position = Anchor.position + offset.normalized * reach;
    }

    private void Fall()
    {
        var dt = Mathf.Min(Time.deltaTime, 0.05f);
        _velocity += Physics.gravity * dt;
        var position = transform.position + _velocity * dt;
        var surface = (Surfaces?.SurfaceHeight(position) ?? position.y - 10f) + restHeight;
        if (position.y <= surface)
        {
            position.y = surface;
            _falling = false;
            transform.rotation = RestRotation(transform.rotation);
        }

        transform.position = position;
    }

    // ---------------------------------------------------------------- the cable

    private void BuildCable()
    {
        var cable = new GameObject("Cable");
        // Not a child of the device: its points are in world space and it must not be grabbed with it.
        cable.transform.SetParent(transform.parent, false);
        _cable = cable.AddComponent<LineRenderer>();
        _cable.useWorldSpace = true;
        _cable.positionCount = CablePoints;
        _cable.widthMultiplier = cableWidth;
        _cable.numCapVertices = 2;
        _cable.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        _cable.receiveShadows = false;
        _cable.sharedMaterial = DeviceParts.Unlit(cableColour);
    }

    private void OnDestroy()
    {
        if (_cable != null) Destroy(_cable.gameObject);
    }

    private readonly System.Collections.Generic.List<Vector3> _route = new();

    /// <summary>
    /// The cable along its route (<see cref="LabSurfaces.Route"/>): off the robot table, under the tables along the
    /// floor and up onto the device, never through a table. Without surfaces: a sagging curve (see below).
    /// </summary>
    private void DrawCable()
    {
        if (_cable == null || Anchor == null || CableExit == null) return;
        if (Surfaces != null)
        {
            // Out of the plug along its axis (the anchor's forward), bending down onto the surface below it, then
            // the routed path from there.
            var r = cableWidth / 2;
            var plug = Anchor.position;
            var lead = plug + Anchor.forward * 0.03f;
            var down = plug + Anchor.forward * 0.055f;
            down.y = Surfaces.SurfaceHeight(down) + r;
            var bend = Vector3.Lerp(lead, down, 0.5f) + Anchor.forward * 0.01f;
            Surfaces.Route(down, CableExit.position, r, _route);
            _route.InsertRange(0, new[] { plug, lead, bend });
            _cable.positionCount = _route.Count;
            for (var i = 0; i < _route.Count; i++) _cable.SetPosition(i, _route[i]);
            return;
        }

        DrawSaggingCable();
    }

    /// <summary>
    /// A sagging quadratic Bezier from the anchor to the device: the slack (cable length minus span) sets the sag,
    /// as for a cable folded at its middle (sag = sqrt(L² - d²) / 2).
    /// </summary>
    private void DrawSaggingCable()
    {
        _cable.positionCount = CablePoints;
        var a = Anchor.position;
        var b = CableExit.position;
        var span = Vector3.Distance(a, b);
        var sag = Mathf.Sqrt(Mathf.Max(0, cableLength * cableLength - span * span)) / 2;
        var control = (a + b) / 2 + Vector3.down * (2 * sag); // a quadratic Bezier's middle sags half its control offset
        var floor = Surfaces != null ? Surfaces.FloorHeight + cableWidth / 2 : float.MinValue;
        for (var i = 0; i < CablePoints; i++)
        {
            var t = i / (float)(CablePoints - 1);
            var u = 1 - t;
            var p = u * u * a + 2 * u * t * control + t * t * b;
            if (p.y < floor) p.y = floor;
            _cable.SetPosition(i, p);
        }
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>A haptic pulse on the controller of an interactor (XRI 3: its HapticImpulsePlayer).</summary>
    protected static void Haptic(IXRInteractor interactor, float amplitude, float duration)
    {
        if (interactor == null) return;
        var t = interactor.transform;
        var player = t.GetComponentInParent<HapticImpulsePlayer>();
        if (player == null && t.parent != null) player = t.parent.GetComponentInChildren<HapticImpulsePlayer>();
        if (player != null) player.SendHapticImpulse(amplitude, duration);
    }
}

/// <summary>
/// The surfaces a dropped device lands on: table tops (the lab table from its measurements, <see cref="LabTable"/>,
/// and any added with <see cref="AddTop"/>) and the floor, all in the robot base frame. Without a lab table the
/// floor is assumed 0.765 m below the robot base.
/// </summary>
public class LabSurfaces
{
    private readonly Transform _base;
    private readonly System.Collections.Generic.List<(float xMin, float xMax, float yMin, float yMax, float z)> _tops = new();
    private const float DefaultFloorZ = -0.765f;

    public LabSurfaces(Transform robotBase, LabTable table)
    {
        _base = robotBase;
        FloorZ = table != null ? table.topZ - table.heightAboveFloor : DefaultFloorZ;
        if (table != null) AddTop(table.xMin, table.xMax, table.yMin, table.yMax, table.topZ);
    }

    /// <summary>Floor height in the robot base frame [m].</summary>
    public float FloorZ { get; }

    /// <summary>Adds a horizontal table top (robot base frame, m).</summary>
    public void AddTop(float xMin, float xMax, float yMin, float yMax, float z) => _tops.Add((xMin, xMax, yMin, yMax, z));

    /// <summary>World height of the floor.</summary>
    public float FloorHeight => _base.TransformPoint(RobotFrame.ToUnity(0, 0, FloorZ)).y;

    /// <summary>World height of the surface under a world point: the highest table top below it, else the floor.</summary>
    public float SurfaceHeight(Vector3 world)
    {
        var p = RobotFrame.PositionToRobot(_base.InverseTransformPoint(world));
        var z = FloorZ;
        foreach (var top in _tops)
            if (p[0] >= top.xMin && p[0] <= top.xMax && p[1] >= top.yMin && p[1] <= top.yMax &&
                p[2] >= top.z - 0.02f && top.z > z)
                z = top.z;
        return _base.TransformPoint(RobotFrame.ToUnity(p[0], p[1], z)).y;
    }

    // ---------------------------------------------------------------- cable route

    /// <summary>
    /// The path of a cable from its connector to a device (world points), lying on things rather than through them:
    /// across the table top it starts on to that table's nearest edge, over the edge down to the floor, along the floor
    /// (under the tables), and up the edge of the table the device is on (nearest the device) and over that edge;
    /// for a device that is on no table, straight up from the floor below it. The last span, to the device, sags
    /// and lies on the surface under it. <paramref name="radius"/> keeps the cable on surfaces, not in them.
    /// </summary>
    public void Route(Vector3 anchorWorld, Vector3 deviceWorld, float radius, System.Collections.Generic.List<Vector3> points)
    {
        points.Clear();
        var a = Robot(anchorWorld);
        var d = Robot(deviceWorld);
        var floor = FloorZ + radius;
        points.Add(anchorWorld);

        var from = TopUnder(a);
        if (from >= 0)
        {
            var top = _tops[from];
            var (edge, outward) = NearestEdge(top, a);
            points.Add(World(edge, top.z + radius));
            points.Add(World(edge + outward * 0.02f, top.z - 0.02f)); // over the edge
            points.Add(World(edge + outward * 0.03f, floor));
        }
        else
        {
            points.Add(World(new Vector2(a.x, a.y), floor));
        }

        Vector3 spanStart;
        var to = TopUnder(d);
        if (to >= 0)
        {
            var top = _tops[to];
            var (edge, outward) = NearestEdge(top, d);
            var outside = edge + outward * 0.015f;
            points.Add(World(outside, floor));
            points.Add(World(outside, top.z + radius)); // up the table's side
            spanStart = World(edge - outward * 0.02f, top.z + radius); // over the edge onto the top
        }
        else
        {
            spanStart = World(new Vector2(d.x, d.y), floor);
        }

        points.Add(spanStart);

        // The last span sags a little (more when the device is held up) and lies on whatever is under it.
        const int samples = 12;
        var length = Vector3.Distance(spanStart, deviceWorld);
        var control = (spanStart + deviceWorld) / 2 + Vector3.down * (0.3f * length);
        for (var i = 1; i < samples; i++)
        {
            var t = i / (float)samples;
            var u = 1 - t;
            var p = u * u * spanStart + 2 * u * t * control + t * t * deviceWorld;
            var surface = SurfaceHeight(p) + radius;
            if (p.y < surface) p.y = surface;
            points.Add(p);
        }

        points.Add(deviceWorld);
    }

    private Vector3 Robot(Vector3 world)
    {
        var p = RobotFrame.PositionToRobot(_base.InverseTransformPoint(world));
        return new Vector3((float)p[0], (float)p[1], (float)p[2]);
    }

    private Vector3 World(Vector2 xy, float z) => _base.TransformPoint(RobotFrame.ToUnity(xy.x, xy.y, z));

    /// <summary>The top whose area contains the point and that it rests on or is above, highest first; -1 if none.</summary>
    private int TopUnder(Vector3 p)
    {
        var best = -1;
        for (var i = 0; i < _tops.Count; i++)
        {
            var t = _tops[i];
            if (p.x < t.xMin || p.x > t.xMax || p.y < t.yMin || p.y > t.yMax || p.z < t.z - 0.05f) continue;
            if (best < 0 || t.z > _tops[best].z) best = i;
        }

        return best;
    }

    /// <summary>The point on a top's nearest edge to a point (robot x, y) and that edge's outward direction.</summary>
    private static (Vector2 edge, Vector2 outward) NearestEdge((float xMin, float xMax, float yMin, float yMax, float z) t,
        Vector3 p)
    {
        const float inset = 0.03f; // keep off the corners
        var x = Mathf.Clamp(p.x, t.xMin + inset, t.xMax - inset);
        var y = Mathf.Clamp(p.y, t.yMin + inset, t.yMax - inset);
        var options = new[]
        {
            (p.x - t.xMin, new Vector2(t.xMin, y), Vector2.left),
            (t.xMax - p.x, new Vector2(t.xMax, y), Vector2.right),
            (p.y - t.yMin, new Vector2(x, t.yMin), Vector2.down),
            (t.yMax - p.y, new Vector2(x, t.yMax), Vector2.up)
        };
        var best = options[0];
        foreach (var option in options)
            if (option.Item1 < best.Item1)
                best = option;
        return (best.Item2, best.Item3);
    }
}

/// <summary>Small building blocks for the props' placeholder shapes.</summary>
public static class DeviceParts
{
    /// <summary>A primitive part without a collider (the device decides its colliders).</summary>
    public static GameObject Part(PrimitiveType type, Transform parent, string name, Vector3 position, Vector3 scale,
        Color colour, Quaternion? rotation = null)
    {
        var go = GameObject.CreatePrimitive(type);
        go.name = name;
        // Immediately: the interactables collect their colliders when the device is activated, later this frame.
        Object.DestroyImmediate(go.GetComponent<Collider>());
        go.layer = parent.gameObject.layer;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localRotation = rotation ?? Quaternion.identity;
        go.transform.localScale = scale;
        go.GetComponent<Renderer>().sharedMaterial = Lit(colour);
        return go;
    }

    public static Material Lit(Color colour)
    {
        var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        return new Material(shader) { color = colour };
    }

    public static Material Unlit(Color colour)
    {
        var shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
        return new Material(shader) { color = colour };
    }

    public static BoxCollider Box(GameObject owner, Vector3 centre, Vector3 size)
    {
        var box = owner.AddComponent<BoxCollider>();
        box.center = centre;
        box.size = size;
        return box;
    }
}
