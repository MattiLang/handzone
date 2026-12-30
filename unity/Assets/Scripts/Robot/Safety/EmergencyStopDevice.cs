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
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

#endregion

/// <summary>
/// Virtual emergency stop: a yellow housing with a red mushroom, free-standing and grabbable, on a cable to the
/// robot's X3 connector. TRAINING PROP, never a safety function: pressing it is the pendant's STOP and sets the
/// STOP latch (<see cref="PendantSafety.SetEStop"/>).
/// <list type="bullet">
/// <item>Press: poke the mushroom with a hand, select it (ray or grab) while it is up, or pull the trigger while
/// holding the housing. It latches down.</item>
/// <item>Release: select the pressed mushroom and twist the hand about the mushroom's axis by
/// <see cref="releaseTwistDegrees"/>. It springs up; the joints stay locked until they are unlocked on the pendant.</item>
/// </list>
/// </summary>
public class EmergencyStopDevice : TetheredDevice
{
    [Tooltip("Twist of the hand about the mushroom's axis that releases it [°].")]
    [Range(10f, 90f)] public float releaseTwistDegrees = 35f;

    [Tooltip("How far the mushroom goes down when pressed [m].")]
    public float pressTravel = 0.008f;

    public bool Pressed { get; private set; }

    private PendantSafety _safety;
    private Transform _mushroom;
    private Vector3 _mushroomUp;
    private XRSimpleInteractable _mushroomInteractable;
    private Collider _mushroomCollider;

    // the twist in progress: who holds the pressed mushroom and how their hand was turned at the start
    private IXRSelectInteractor _twister;
    private Quaternion _twistStart;

    public void Connect(PendantSafety safety) => _safety = safety;

    protected override Collider[] BuildShape()
    {
        // Origin at the housing's centre; the mushroom points along local +y.
        var yellow = new Color(0.98f, 0.80f, 0.05f);
        var red = new Color(0.80f, 0.05f, 0.04f);
        var housingSize = new Vector3(0.075f, 0.075f, 0.075f);
        DeviceParts.Part(PrimitiveType.Cube, transform, "Housing", Vector3.zero, housingSize, yellow);
        DeviceParts.Part(PrimitiveType.Cylinder, transform, "Collar",
            new Vector3(0, housingSize.y / 2 + 0.004f, 0), new Vector3(0.03f, 0.004f, 0.03f), Color.black);

        // The mushroom is its own interactable with its own collider (not one of the housing's grab colliders).
        var mushroom = new GameObject("Mushroom");
        mushroom.layer = gameObject.layer;
        mushroom.transform.SetParent(transform, false);
        _mushroomUp = new Vector3(0, housingSize.y / 2 + 0.018f, 0);
        mushroom.transform.localPosition = _mushroomUp;
        DeviceParts.Part(PrimitiveType.Cylinder, mushroom.transform, "Cap", Vector3.zero,
            new Vector3(0.045f, 0.009f, 0.045f), red);
        DeviceParts.Part(PrimitiveType.Cylinder, mushroom.transform, "Stem", new Vector3(0, -0.01f, 0),
            new Vector3(0.022f, 0.008f, 0.022f), red);
        _mushroomCollider = DeviceParts.Box(mushroom, new Vector3(0, -0.004f, 0), new Vector3(0.05f, 0.024f, 0.05f));
        mushroom.AddComponent<EmergencyStopPoke>().device = this;
        _mushroom = mushroom.transform;

        _mushroomInteractable = mushroom.AddComponent<XRSimpleInteractable>();
        _mushroomInteractable.selectEntered.AddListener(args => MushroomSelected(args.interactorObject));
        _mushroomInteractable.selectExited.AddListener(args =>
        {
            if (args.interactorObject == _twister) _twister = null;
        });

        var exit = new GameObject("Cable exit").transform;
        exit.SetParent(transform, false);
        exit.localPosition = new Vector3(0, -housingSize.y / 2 + 0.01f, -housingSize.z / 2);
        CableExit = exit;

        restHeight = housingSize.y / 2;
        return new Collider[] { DeviceParts.Box(gameObject, Vector3.zero, housingSize) };
    }

    private void Start()
    {
        // The trigger while holding the housing presses the mushroom.
        Grab.activated.AddListener(_ => Press("trigger while holding the housing"));
    }

    protected override void Update()
    {
        base.Update();
        if (DesktopControls.Clicked(_mushroomCollider)) // no hand to push or twist it
        {
            if (Pressed) Release();
            else Press("mouse");
        }

        if (_twister == null || !Pressed) return;

        // The hand's turn since the twist began, about the mushroom's axis (swing-twist decomposition).
        var hand = _twister.GetAttachTransform(_mushroomInteractable).rotation;
        var delta = hand * Quaternion.Inverse(_twistStart);
        var axis = _mushroom.up;
        var along = Vector3.Dot(new Vector3(delta.x, delta.y, delta.z), axis);
        var twist = 2f * Mathf.Atan2(Mathf.Abs(along), Mathf.Abs(delta.w)) * Mathf.Rad2Deg;
        if (twist >= releaseTwistDegrees) Release();
    }

    private void MushroomSelected(IXRSelectInteractor interactor)
    {
        if (!Pressed)
        {
            // Selecting a mushroom that is up presses it; the same selection cannot also release it.
            Press($"selected by {interactor.transform.name}");
            return;
        }

        _twister = interactor;
        _twistStart = interactor.GetAttachTransform(_mushroomInteractable).rotation;
    }

    /// <summary>A hand touched the mushroom (poke).</summary>
    internal void Poked(Collider other)
    {
        if (Pressed) return;
        var interactor = other.GetComponentInParent<IXRInteractor>();
        if (interactor == null) return;
        // The hand that carries the housing does not press it by accident.
        if (Holder != null && ReferenceEquals(interactor, Holder)) return;
        Press($"poked by {other.name}");
    }

    [ContextMenu("Press")]
    public void Press() => Press("context menu or trigger while holding");

    public void Press(string how)
    {
        if (Pressed) return;
        Pressed = true;
        _mushroom.localPosition = _mushroomUp - new Vector3(0, pressTravel, 0);
        Haptic(Holder, 0.8f, 0.1f);
        PendantLog.Log($"virtual e-stop PRESSED ({how})");
        if (_safety != null) _safety.SetEStop(true);
    }

    /// <summary>The mushroom springs up. The joints must still be unlocked before the robot moves.</summary>
    [ContextMenu("Release (twist)")]
    public void Release()
    {
        if (!Pressed) return;
        Pressed = false;
        _twister = null;
        _mushroom.localPosition = _mushroomUp;
        Haptic(Holder, 0.4f, 0.05f);
        PendantLog.Log("virtual e-stop released (twisted)");
        if (_safety != null) _safety.SetEStop(false);
    }
}

/// <summary>Reports a hand touching the e-stop's mushroom to its device.</summary>
public class EmergencyStopPoke : MonoBehaviour
{
    public EmergencyStopDevice device;

    private void OnTriggerEnter(Collider other)
    {
        if (device != null) device.Poked(other);
    }
}
