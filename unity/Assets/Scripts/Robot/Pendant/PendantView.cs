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
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Simulation;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Locomotion;

#endregion

/// <summary>
/// "Pendant view": one press puts the user at the pendant as if seated at a desk. The tablet stays where it is (on the
/// side table, next to the emergency stop); the user's eyes go square in front of its screen at reading distance,
/// facing the robot (yaw only), so the screen is read straight on and the arm is seen beside and behind it. The user
/// can look and turn but not walk or teleport until leaving. The keyboard simulator's help and the screen-space debug
/// panels are hidden, and the enabling device is put in a hand (not pressed). Leaving puts everything back.
/// Client-side only: entering or leaving never sends a robot command; a held jog is released the normal way first.
/// </summary>
public class PendantView : MonoBehaviour
{
    [Tooltip("Distance from the screen's centre to the eyes, along the screen's normal [m].")]
    public float viewDistance = 0.5f;

    [Tooltip("The same without a headset: closer, so the screen's text is sharp on a normal monitor [m].")]
    public float desktopViewDistance = 0.42f;

    [Tooltip("The user's eyes stay at least this far from the robot base, horizontally [m] (the FR3 reaches ~0.86 m).")]
    public float minDistanceFromBase = 1.0f;

    [Tooltip("The hand that gets the enabling device with a headset (the non-dominant hand). In the XR Device " +
             "Simulator it goes in the hand the trigger key acts on: the right one (Shift + key for the left).")]
    public InteractorHandedness enablingHand = InteractorHandedness.Left;

    public bool Active { get; private set; }

    /// <summary>
    /// How many pendants are in Pendant view or held now: the screen-space debug panels are hidden meanwhile
    /// (<see cref="GhostParts.HideDebugPanels"/>), so the tablet and the robot are what the student sees.
    /// </summary>
    public static int HidingCount { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetCount() => HidingCount = 0; // also without a domain reload on entering Play mode

    private bool _hiding;

    private PendantTablet _tablet;
    private PendantJogger _jogger;
    private XRGrabInteractable _tabletGrab;
    private Transform _home; // the tablet's parent, for its home pose
    private Vector3 _homePosition;
    private Quaternion _homeRotation;

    // what entering changed, to put back
    private XROrigin _origin;
    private Vector3 _originPosition;
    private Quaternion _originRotation;
    private readonly List<Canvas> _hiddenCanvases = new();
    private readonly List<LocomotionProvider> _lockedProviders = new();
    private XRInteractionSimulator _lockedSimulator;
    private Vector3 _simulatorTranslateSpeed;
    private TetheredDevice _attachedDevice;
    private InteractorHandedness _deviceHand;

    private void Start()
    {
        _tablet = GetComponent<PendantTablet>();
        _jogger = GetComponent<PendantJogger>();
        _tabletGrab = GetComponent<XRGrabInteractable>();
        _home = transform.parent;
        _homePosition = transform.localPosition;
        _homeRotation = transform.localRotation;

        // The simulator's help is also hidden while the tablet is in a hand, so its text is not in the way.
        if (_tabletGrab != null)
        {
            _tabletGrab.selectEntered.AddListener(_ => UpdateSimulatorHelp());
            _tabletGrab.selectExited.AddListener(_ => UpdateSimulatorHelp());
        }
    }

    private void OnDisable()
    {
        if (Active) Exit("tablet hidden");
        ShowSimulatorHelp();
        SetHiding(false);
    }

    private void SetHiding(bool hide)
    {
        if (hide == _hiding) return;
        _hiding = hide;
        HidingCount += hide ? 1 : -1;
    }

    public void Toggle()
    {
        if (Active) Exit("View pressed");
        else Enter();
    }

    /// <summary>
    /// Puts the user on their feet in front of the tablet, looking at the point <paramref name="above"/> metres over
    /// its centre. Unlike Pendant view they can walk away. Nothing happens while Pendant view is on.
    /// </summary>
    public void StandInFront(float distance, float above)
    {
        var origin = FindFirstObjectByType<XROrigin>();
        if (Active || origin == null || origin.Camera == null) return;

        ScreenPose(out var position, out var rotation);
        var facing = Flat(rotation * Vector3.forward).normalized;
        if (facing == Vector3.zero) return;

        var eye = position - facing * distance;
        DesktopControls.LookLevel();
        eye.y = origin.Camera.transform.position.y; // the feet stay on the floor
        origin.MatchOriginUpCameraForward(Vector3.up, facing);
        origin.MoveCameraToWorldLocation(eye);
        DesktopControls.LookLevel(Mathf.Atan2(eye.y - position.y - above, distance) * Mathf.Rad2Deg);
        PendantLog.Log($"placed in front of the tablet: {distance:0.00} m away, eyes " +
                       $"{eye.y - position.y:0.00} m above its centre");
    }

    /// <summary>The tablet where it is now; its home pose while it is in a hand.</summary>
    private void ScreenPose(out Vector3 position, out Quaternion rotation)
    {
        var held = _tabletGrab != null && _tabletGrab.isSelected && _home != null;
        position = held ? _home.TransformPoint(_homePosition) : transform.position;
        rotation = held ? _home.rotation * _homeRotation : transform.rotation;
    }

    // ---------------------------------------------------------------- entering

    private void Enter()
    {
        _origin = FindFirstObjectByType<XROrigin>();
        var camera = _origin != null ? _origin.Camera : null;
        if (camera == null)
        {
            _jogger?.Say("Pendant view needs the XR rig; none found.");
            return;
        }

        _jogger?.ReleaseAll("pendant view entered");

        ScreenPose(out var screenPosition, out var screenRotation);
        var robotBase = _tablet != null && _tablet.twin != null ? _tablet.twin.baseLink : null;

        // The screen is read looking along its +z: the eyes go back along it, square to the screen.
        var normal = screenRotation * Vector3.back;
        var eye = screenPosition + normal * (DesktopControls.Active ? desktopViewDistance : viewDistance);
        var facing = Flat(-normal);
        if (facing.sqrMagnitude < 1e-6f && robotBase != null) facing = Flat(robotBase.position - screenPosition);
        if (facing.sqrMagnitude < 1e-6f) facing = Flat(camera.transform.forward);
        facing.Normalize();

        // Never within the robot's reach: push the eyes straight out from the base if needed.
        var pushed = false;
        if (robotBase != null)
        {
            var fromBase = Flat(eye - robotBase.position);
            if (fromBase.magnitude < minDistanceFromBase)
            {
                var flat = Flat(robotBase.position) + (fromBase == Vector3.zero ? -facing : fromBase.normalized) *
                    minDistanceFromBase;
                eye = new Vector3(flat.x, eye.y, flat.z);
                pushed = true;
            }
        }

        // Move the rig, not the head inside it: yaw only, then the camera onto the spot (height included, as when
        // seated at a desk; with a headset the user may also sit down).
        _originPosition = _origin.Origin.transform.position;
        _originRotation = _origin.Origin.transform.rotation;
        DesktopControls.LookLevel();
        _origin.MatchOriginUpCameraForward(Vector3.up, facing);
        _origin.MoveCameraToWorldLocation(eye);

        Active = true;
        LockMovement();
        UpdateSimulatorHelp();

        var floorY = FloorY(robotBase);
        PendantLog.Log($"pendant view on: eyes at {RobotFramePoint(robotBase, eye)} (robot frame), " +
                       $"{eye.y - floorY:0.00} m above the floor, {Vector3.Distance(eye, screenPosition):0.00} m from the " +
                       $"screen{(pushed ? " (pushed out of the robot's reach)" : "")}, " +
                       $"{(UnityEngine.XR.XRSettings.isDeviceActive ? "headset" : "simulator")}, " +
                       $"movement locked ({_lockedProviders.Count} providers{(_lockedSimulator != null ? ", simulator moves" : "")}), " +
                       $"simulator help hidden {_hiddenCanvases.Count}");
        _jogger?.Say("Pendant view: look around, no walking. Press View again to leave.");
        _attaching = StartCoroutine(AttachEnablingDeviceSoon());
    }

    /// <summary>
    /// No walking or teleporting while seated at the pendant: the rig's locomotion is switched off except turning, and
    /// in the XR Device Simulator its keyboard moves are set to zero (looking around stays). With a headset, the head
    /// still moves with the user's real head.
    /// </summary>
    private void LockMovement()
    {
        _lockedProviders.Clear();
        foreach (var provider in FindObjectsByType<LocomotionProvider>(FindObjectsSortMode.None))
        {
            if (!provider.enabled || provider.GetType().Name.Contains("Turn")) continue;
            provider.enabled = false;
            _lockedProviders.Add(provider);
        }

        _lockedSimulator = FindFirstObjectByType<XRInteractionSimulator>();
        if (_lockedSimulator == null) return;
        _simulatorTranslateSpeed = new Vector3(_lockedSimulator.translateXSpeed, _lockedSimulator.translateYSpeed,
            _lockedSimulator.translateZSpeed);
        _lockedSimulator.translateXSpeed = 0;
        _lockedSimulator.translateYSpeed = 0;
        _lockedSimulator.translateZSpeed = 0;
    }

    private void UnlockMovement()
    {
        foreach (var provider in _lockedProviders)
            if (provider != null)
                provider.enabled = true;
        _lockedProviders.Clear();

        if (_lockedSimulator != null)
        {
            _lockedSimulator.translateXSpeed = _simulatorTranslateSpeed.x;
            _lockedSimulator.translateYSpeed = _simulatorTranslateSpeed.y;
            _lockedSimulator.translateZSpeed = _simulatorTranslateSpeed.z;
        }

        _lockedSimulator = null;
    }

    private Coroutine _attaching;
    private const int AttachTries = 3;
    private const float AttachDelay = 0.25f; // after the View click, so the hand is no longer pressing the button
    private const float AttachCheck = 0.3f; // the device must still be in the hand this long after

    /// <summary>
    /// Puts the enabling device in the hand a moment after the View click, and checks it stays there: right after a UI
    /// click the hand can drop it again within the same frame (seen in the simulator), so up to a few tries.
    /// </summary>
    private System.Collections.IEnumerator AttachEnablingDeviceSoon()
    {
        if (DesktopControls.Active)
        {
            _jogger?.Say("Pendant view: hold Space to enable, then hold a jog button. Press View again to leave.");
            yield break;
        }

        for (var attempt = 1; attempt <= AttachTries && Active; attempt++)
        {
            yield return new WaitForSecondsRealtime(AttachDelay);
            if (!Active) yield break;
            var device = AttachEnablingDevice(out var why);
            if (device == null)
            {
                PendantLog.Log($"pendant view: enabling device not attached ({why})");
                yield break;
            }

            yield return new WaitForSecondsRealtime(AttachCheck);
            if (!Active) yield break;
            if (device.AttachedTo != null)
            {
                var cable = device.Anchor != null
                    ? $"{Vector3.Distance(device.Anchor.position, device.transform.position):0.00} m straight to X4"
                    : "n/a";
                PendantLog.Log($"pendant view: enabling device in the {_deviceHand.ToString().ToLower()} hand " +
                               $"(try {attempt}), cable {cable}");
                _jogger?.Say($"Pendant view: enabling device in your {_deviceHand.ToString().ToLower()} hand " +
                             "(not pressed). Press View again to leave.");
                yield break;
            }

            _attachedDevice = null;
            PendantLog.Log($"pendant view: the enabling device left the hand right away (try {attempt})");
        }

        if (Active) PendantLog.Log("pendant view: enabling device not attached, gave up");
    }

    private float FloorY(Transform robotBase)
    {
        var table = _home != null ? _home.GetComponentInChildren<LabTable>(true) : null;
        if (table != null && robotBase != null)
            return robotBase.TransformPoint(RobotFrame.ToUnity(0, 0, table.topZ - table.heightAboveFloor)).y;
        return _origin.Origin.transform.position.y;
    }

    /// <summary>The simulator's help and the debug panels are hidden while Pendant view is on or the tablet is in a hand.</summary>
    private void UpdateSimulatorHelp()
    {
        var hide = Active || (_tabletGrab != null && _tabletGrab.isSelected);
        SetHiding(hide);
        if (hide) HideSimulatorHelp();
        else ShowSimulatorHelp();
    }

    private void ShowSimulatorHelp()
    {
        foreach (var canvas in _hiddenCanvases)
            if (canvas != null)
                canvas.enabled = true;
        _hiddenCanvases.Clear();
    }

    private void HideSimulatorHelp()
    {
        if (_hiddenCanvases.Count > 0) return; // already hidden
        var simulator = FindFirstObjectByType<XRInteractionSimulator>();
        if (simulator == null) return;
        foreach (var canvas in simulator.GetComponentsInChildren<Canvas>())
        {
            if (!canvas.enabled) continue;
            canvas.enabled = false;
            _hiddenCanvases.Add(canvas);
        }
    }

    private TetheredDevice AttachEnablingDevice(out string why)
    {
        why = null;
        _attachedDevice = null;
        var devices = _home != null ? _home.GetComponentInChildren<FR3SafetyDevices>(true) : null;
        var device = devices != null ? devices.EnablingDevice : null;
        if (device == null)
        {
            why = "no enabling device in this lab";
            return null;
        }

        if (device.Holder != null)
        {
            why = "already in a hand";
            return null;
        }

        _deviceHand = DeviceHand();
        var hand = FindHand(_deviceHand);
        if (hand == null || !device.AttachTo(hand))
        {
            why = $"could not put it in the {_deviceHand.ToString().ToLower()} hand" + (hand == null ? " (no hand found)" : "");
            return null;
        }

        _attachedDevice = device;
        return device;
    }

    /// <summary>
    /// With a headset: <see cref="enablingHand"/>. In the XR Interaction Simulator the trigger key acts on the right
    /// controller unless Shift ("Left Device Actions") is held, so the device goes in the right hand there, where the
    /// trigger key can press it.
    /// </summary>
    private InteractorHandedness DeviceHand()
    {
        if (UnityEngine.XR.XRSettings.isDeviceActive) return enablingHand;
        var simulator = FindFirstObjectByType<XRInteractionSimulator>();
        return simulator != null && simulator.isActiveAndEnabled ? InteractorHandedness.Right : enablingHand;
    }

    /// <summary>The rig's grabbing interactor of a hand: near-far first, then direct, then any other.</summary>
    private XRBaseInteractor FindHand(InteractorHandedness handedness)
    {
        XRBaseInteractor best = null;
        var bestRank = int.MaxValue;
        foreach (var interactor in _origin.GetComponentsInChildren<XRBaseInputInteractor>())
        {
            if (interactor.handedness != handedness || !interactor.isActiveAndEnabled) continue;
            var rank = interactor is NearFarInteractor ? 0 : interactor is XRDirectInteractor ? 1 : 2;
            if (rank < bestRank)
            {
                best = interactor;
                bestRank = rank;
            }
        }

        return best;
    }

    // ---------------------------------------------------------------- leaving

    private void Exit(string why)
    {
        Active = false;
        if (_attaching != null) StopCoroutine(_attaching);
        _attaching = null;
        _jogger?.ReleaseAll("pendant view left");

        var deviceBack = false;
        if (_attachedDevice != null)
        {
            // Only a device Pendant view put in the hand, and still in it: the normal let-go, then back on the table.
            if (_attachedDevice.AttachedTo != null)
            {
                _attachedDevice.Detach();
                _attachedDevice.ReturnHome();
                deviceBack = true;
            }

            _attachedDevice = null;
        }

        UnlockMovement();
        if (_origin != null) _origin.Origin.transform.SetPositionAndRotation(_originPosition, _originRotation);

        UpdateSimulatorHelp(); // back unless the tablet is still in a hand

        PendantLog.Log($"pendant view off ({why}): rig put back, movement unlocked, enabling device " +
                       (deviceBack ? "returned to the side table" : "left as it was"));
        if (isActiveAndEnabled) _jogger?.Say("Pendant view off.");
    }

    // ---------------------------------------------------------------- helpers

    private static Vector3 Flat(Vector3 v) => new(v.x, 0, v.z);

    private static string RobotFramePoint(Transform robotBase, Vector3 world)
    {
        if (robotBase == null) return $"world {world}";
        var local = robotBase.InverseTransformPoint(world); // Unity (x, y, z) = robot (-y, z, x)
        return $"({local.z:0.00}, {-local.x:0.00}, {local.y:0.00})";
    }
}
