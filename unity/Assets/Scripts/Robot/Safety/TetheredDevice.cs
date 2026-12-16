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
        Grab.selectFilters.Add(new XRSelectFilterDelegate((_, _) => Time.unscaledTime >= _blockedUntil));
        Grab.selectEntered.AddListener(args =>
        {
            _falling = false;
            _pulledAway = false;
            OnGrabbed(args.interactorObject);
        });
        Grab.selectExited.AddListener(_ =>
        {
            if (Grab.isSelected) return; // passed to the other hand
            var pulled = _pulledAway;
            _pulledAway = false;
            StartFall();
            OnLetGo(pulled);
        });

        BuildCable();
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
            Grab.interactionManager.SelectExit(holder, (IXRSelectInteractable)Grab);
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

    /// <summary>
    /// A sagging quadratic Bezier from the anchor to the device: the slack (cable length minus span) sets the sag,
    /// as for a cable folded at its middle (sag = sqrt(L² - d²) / 2). Points below the floor lie on the floor.
    /// </summary>
    private void DrawCable()
    {
        if (_cable == null || Anchor == null || CableExit == null) return;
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
