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
using Schema.Socket.Robot;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.UIElements;
using UnityEngine.XR;
using UnityEngine.XR.Interaction.Toolkit.Inputs;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Simulation;
using Cursor = UnityEngine.Cursor;
using Space = UnityEngine.Space;

#endregion

/// <summary>
/// Keyboard and mouse for people without a headset. Creates itself in every scene with an XR rig and does nothing while
/// a headset is active.
/// <list type="bullet">
/// <item>W A S D: walk (Shift: faster). Right mouse button held, or the arrow keys: look around.</item>
/// <item>Left click: menus, the FR3 tablet (both through Unity's UI) and the UR screen (VNCXRRaycaster).</item>
/// <item>Space held: the enabling device's middle position. Letting go, leaving the window or opening the menu releases
/// it, which stops the motion. Only for simulated robots: a key is no enabling device for a physical one.</item>
/// </list>
/// Replaces the XR Interaction Simulator, which developers can switch back on in the Editor (HANDZONe menu).
/// </summary>
public class DesktopControls : MonoBehaviour
{
    /// <summary>PlayerPrefs key; 1: keep the XR Interaction Simulator and leave these controls off.</summary>
    public const string SimulatorKey = "handzone.xrSimulator";

    private const float EyeHeight = 1.36f; // m above the rig's floor: its own camera height, which the menus are placed for
    private const float WalkSpeed = 1.5f; // m/s
    private const float MouseDegrees = 0.12f; // per pixel
    private const float KeyDegrees = 70f; // per second
    private const float MaxPitch = 80f;

    private static DesktopControls _instance;

    private XROrigin _origin;
    private Camera _camera;
    private CharacterController _body;
    private TrackedPoseDriver _headPose;
    private float _pitch;
    private bool _showHelp = true;
    private float _nextSimulatorCheck;
    private GUIStyle _helpStyle;

    /// <summary>Whether keyboard and mouse drive the user now.</summary>
    public static bool Active => _instance != null && _instance._origin != null;

    /// <summary>The server runs on this PC, where the "real" UR is the simulator in Docker.</summary>
    private static bool LocalServer =>
        GlobalClient.Instance != null && GlobalClient.Instance.host is "127.0.0.1" or "localhost";

    /// <summary>The server says that the robot in this session is a simulated one. Unknown counts as physical.</summary>
    private static bool RobotIsSimulated
    {
        get
        {
            var description = SessionClient.Instance != null ? SessionClient.Instance.RobotDescription : null;
            return description != null && description.SessionKind == RobotSessionKindEnum.Simulated &&
                   description.Rehearsal != true;
        }
    }

    /// <summary>Real robots are not offered without a headset, except the simulated UR of a server on this PC.</summary>
    public static bool RealRobotsBlocked => Active && !LocalServer;

    /// <summary>Whether mouse clicks may operate the UR's screen.</summary>
    public static bool MayUseRobotScreen =>
        Active && Application.isFocused && !MenuController.AnyMenuOpen && (RobotIsSimulated || LocalServer);

    /// <summary>Whether the enabling key is held for a simulated robot.</summary>
    public static bool EnablingHeld =>
        Active && Application.isFocused && Keyboard.current != null && Keyboard.current.spaceKey.isPressed &&
        !MenuController.AnyMenuOpen && RobotIsSimulated && !_instance.Typing();

    private const float ClickReach = 3f; // m
    private static readonly List<RaycastResult> UnderMouse = new();

    /// <summary>
    /// Whether the mouse clicked on this part of a simulated robot's equipment in this frame. A tablet or lesson card
    /// in front of it gets the click instead.
    /// </summary>
    public static bool Clicked(Collider target)
    {
        var mouse = Mouse.current;
        if (!Active || mouse == null || !mouse.leftButton.wasPressedThisFrame || target == null) return false;
        if (!Application.isFocused || MenuController.AnyMenuOpen || !RobotIsSimulated) return false;
        var position = mouse.position.ReadValue();
        if (!target.Raycast(_instance._camera.ScreenPointToRay(position), out _, ClickReach)) return false;
        if (EventSystem.current == null) return true;
        EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = position }, UnderMouse);
        return !UnderMouse.Exists(hit => hit.module is UnityEngine.UI.GraphicRaycaster);
    }

    /// <summary>Looks straight ahead, or down by an angle, e.g. when the user is placed in front of the tablet.</summary>
    public static void LookLevel(float down = 0)
    {
        if (!Active) return;
        _instance._pitch = Mathf.Clamp(down, -MaxPitch, MaxPitch);
        _instance.PlaceHead();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Create()
    {
        _instance = null; // also without a domain reload on entering Play mode
        if (Application.isEditor && PlayerPrefs.GetInt(SimulatorKey, 0) == 1) return;
        var go = new GameObject("Desktop controls");
        DontDestroyOnLoad(go);
        _instance = go.AddComponent<DesktopControls>();
    }

    private void Update()
    {
        if (XRSettings.isDeviceActive)
        {
            Unbind();
            return;
        }

        RemoveSimulator();
        if (_origin == null && !Bind()) return;

        var keyboard = Keyboard.current;
        if (keyboard != null && keyboard.f1Key.wasPressedThisFrame) _showHelp = !_showHelp;
        Look(keyboard);
        // The pendant view (and only that, without hands to hold the tablet) keeps the user in place.
        if (keyboard != null && PendantView.HidingCount == 0) Walk(keyboard);
        PlaceHead();
    }

    private bool Bind()
    {
        var origin = FindFirstObjectByType<XROrigin>();
        if (origin == null || origin.Camera == null) return false;
        _origin = origin;
        _camera = origin.Camera;
        _body = origin.GetComponentInChildren<CharacterController>();
        _pitch = 0;

        // Nothing tracks the head or the hands: the head is ours, the hands would only lie on the floor.
        _headPose = _camera.GetComponent<TrackedPoseDriver>();
        if (_headPose != null) _headPose.enabled = false;
        _camera.transform.localRotation = Quaternion.identity;
        var modality = origin.GetComponentInChildren<XRInputModalityManager>();
        if (modality != null)
            foreach (var hand in new[]
                         { modality.leftController, modality.rightController, modality.leftHand, modality.rightHand })
                if (hand != null)
                    hand.SetActive(false);

        PlaceHead();
        return true;
    }

    private void Unbind()
    {
        if (_origin == null) return;
        if (_headPose != null) _headPose.enabled = true; // XRInputModalityManager brings the hands back
        if (EventSystem.current != null) EventSystem.current.sendNavigationEvents = true;
        _origin = null;
    }

    private void RemoveSimulator()
    {
        if (Time.unscaledTime < _nextSimulatorCheck) return;
        _nextSimulatorCheck = Time.unscaledTime + 1f;
        // W A S D would also move the selection in the menus, up to and into a text field.
        if (EventSystem.current != null) EventSystem.current.sendNavigationEvents = false;
        var simulator = FindFirstObjectByType<XRInteractionSimulator>();
        if (simulator == null) return;
        simulator.gameObject.SetActive(false); // removes its simulated devices
        Destroy(simulator.gameObject);
    }

    private void Look(Keyboard keyboard)
    {
        var turn = Vector2.zero;
        var mouse = Mouse.current;
        var looking = mouse != null && mouse.rightButton.isPressed && Application.isFocused;
        if (looking) turn = mouse.delta.ReadValue() * MouseDegrees;
        var lockState = looking ? CursorLockMode.Confined : CursorLockMode.None;
        if (Cursor.lockState != lockState) Cursor.lockState = lockState;

        if (keyboard != null)
        {
            var keys = new Vector2(Axis(keyboard.rightArrowKey, keyboard.leftArrowKey),
                Axis(keyboard.upArrowKey, keyboard.downArrowKey));
            if (keys != Vector2.zero && !Typing()) turn += keys * (KeyDegrees * Time.unscaledDeltaTime);
        }

        if (turn == Vector2.zero) return;
        _origin.Origin.transform.Rotate(0, turn.x, 0, Space.World);
        _pitch = Mathf.Clamp(_pitch - turn.y, -MaxPitch, MaxPitch);
    }

    private void Walk(Keyboard keyboard)
    {
        var keys = new Vector3(Axis(keyboard.dKey, keyboard.aKey), 0, Axis(keyboard.wKey, keyboard.sKey));
        if (keys == Vector3.zero || Typing()) return;
        var yaw = Quaternion.Euler(0, _camera.transform.eulerAngles.y, 0);
        var speed = keyboard.shiftKey.isPressed ? 2 * WalkSpeed : WalkSpeed;
        var step = yaw * keys.normalized * (speed * Time.deltaTime);
        if (_body != null && _body.enabled && _body.gameObject.activeInHierarchy) _body.Move(step); // stops at walls
        else _origin.Origin.transform.position += step;
    }

    /// <summary>The eyes stay above the rig's origin, so turning the rig turns the user on the spot.</summary>
    private void PlaceHead()
    {
        var rig = _origin.Origin.transform;
        _camera.transform.SetPositionAndRotation(rig.position + Vector3.up * EyeHeight,
            Quaternion.Euler(_pitch, rig.eulerAngles.y, 0));
    }

    private static float Axis(UnityEngine.InputSystem.Controls.ButtonControl plus,
        UnityEngine.InputSystem.Controls.ButtonControl minus) =>
        (plus.isPressed ? 1f : 0f) - (minus.isPressed ? 1f : 0f);

    /// <summary>Whether the keys go to a text field, on a tablet or in a menu.</summary>
    private bool Typing()
    {
        var selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
        if (selected != null && selected.TryGetComponent<TMP_InputField>(out var input) && input.isFocused) return true;
        foreach (var document in FindObjectsByType<UIDocument>(FindObjectsSortMode.None))
            if (document.rootVisualElement?.focusController?.focusedElement is VisualElement focused &&
                (focused is TextField || focused.GetFirstAncestorOfType<TextField>() != null))
                return true;
        return false;
    }

    private void OnGUI()
    {
        if (_origin == null || !_showHelp || Event.current.type != EventType.Repaint) return;
        _helpStyle ??= new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleCenter, richText = false };
        _helpStyle.fontSize = Mathf.Max(12, Screen.height / 55);
        _helpStyle.normal.textColor = Color.white;

        var parts = new List<string> { "WASD: walk", "Right mouse: look", "Left click: use" };
        if (SessionClient.Instance != null)
        {
            var lab = LabLoader.Instance != null ? LabLoader.Instance.CurrentLab : null;
            if (lab != null && lab.requireEnablingDevice)
                parts.Add(!RobotIsSimulated ? "Real robot: view only without a headset"
                    : EnablingHeld ? "ENABLED: let go of Space to stop" : "Hold Space: enable the robot");
            else if (!RobotIsSimulated && !LocalServer)
                parts.Add("Real robot: view only without a headset");
            parts.Add("Esc: menu");
        }

        parts.Add("F1: hide this");
        var content = new GUIContent(string.Join("   |   ", parts));
        var size = _helpStyle.CalcSize(content) + new Vector2(20, 8);
        _helpStyle.Draw(new Rect((Screen.width - size.x) / 2, Screen.height - size.y - 6, size.x, size.y), content,
            false, false, false, false);
    }
}
