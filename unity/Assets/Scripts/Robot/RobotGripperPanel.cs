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
using UnityEngine;

#endregion

/// <summary>
/// Gripper controls for robots that offer the "gripper" capability (robot:gripper): open, close to a
/// width, grasp an object with a force, and home (calibrate the fingers). The live twin's fingers follow
/// the robot's gripper width. On a physical robot (and in a rehearsal) every command needs a second press,
/// like Execute. The driver refuses a force above the session's limit (not_allowed).
/// </summary>
public class RobotGripperPanel : MonoBehaviour
{
    public enum Status
    {
        WaitingForRobot,
        NotOffered,
        Ready,
        Busy,
        Failed
    }

    [Tooltip("Grasp force [N]. The physical FR3's session allows at most 30 N, the least the Franka Hand is made for.")]
    [Range(1f, 30f)] public float force = 30f;

    [Tooltip("Width [m] for Move, and the object's width for Grasp when 'object width known' is ticked.")]
    [Range(0f, 0.08f)] public float width = 0.04f;

    [Tooltip("Grasp with the width above (the driver then checks the object's width); otherwise the driver's default.")]
    public bool objectWidthKnown;

    [Tooltip("On-screen panel with the gripper buttons, for testing without a VR UI.")]
    public bool showDebugPanel;

    public Status CurrentStatus { get; private set; } = Status.WaitingForRobot;
    public string Message { get; private set; } = "Waiting for the robot.";
    public event Action<Status, string> OnStatusChanged;

    /// <summary>A gripper command can be sent now (on a physical robot the first press only asks to confirm).</summary>
    public bool CanCommand => (CurrentStatus is Status.Ready or Status.Failed) && GhostParts.ExecuteBlocker(_session) == null;

    private const float ConfirmWindow = 5f; // s
    private const float ResultTimeout = 30f; // s, longer than any gripper motion
    private float _busySince;

    private SessionClient _session;
    private string _activeId;
    private bool _sending;
    private readonly List<RobotResultOut> _earlyResults = new(); // final results that came before the acknowledgement
    private RobotGripperActionEnum? _confirmAction;
    private float _confirmUntil;

    private void Start()
    {
        _session = SessionClient.Instance;
        if (_session == null)
        {
            Debug.LogWarning("RobotGripperPanel: needs a SessionClient; disabled.");
            enabled = false;
            return;
        }

        _session.OnRobotResult += HandleResult;
    }

    private void OnDestroy()
    {
        if (_session != null) _session.OnRobotResult -= HandleResult;
    }

    private void Update()
    {
        var description = _session.RobotDescription;
        if (description == null || _session.RobotState == null)
        {
            SetStatus(Status.WaitingForRobot, "Waiting for the robot.");
            return;
        }

        if (!(description.Capabilities ?? new List<string>()).Contains("gripper"))
        {
            SetStatus(Status.NotOffered, "This robot has no gripper.");
            return;
        }

        if (CurrentStatus is Status.WaitingForRobot or Status.NotOffered) SetStatus(Status.Ready, "Ready.");

        // A lost result must not leave the buttons disabled for good.
        if (CurrentStatus == Status.Busy && !_sending && Time.time - _busySince > ResultTimeout)
        {
            _activeId = null;
            SetStatus(Status.Failed, $"No result from the gripper after {ResultTimeout:F0} s. Check the robot, then try again.");
        }
    }

    // ---------------------------------------------------------------- commands

    [ContextMenu("Open")]
    public void Open() => Send(RobotGripperActionEnum.Open);

    [ContextMenu("Move to width")]
    public void MoveToWidth() => Send(RobotGripperActionEnum.Move);

    [ContextMenu("Grasp")]
    public void Grasp() => Send(RobotGripperActionEnum.Grasp);

    [ContextMenu("Home")]
    public void Home() => Send(RobotGripperActionEnum.Home);

    private async void Send(RobotGripperActionEnum action)
    {
        if (!CanCommand)
        {
            Debug.Log($"RobotGripperPanel: cannot send now ({CurrentStatus}: {Message})");
            return;
        }

        var maxWidth = (float)(_session.RobotDescription.GripperMaxWidth ?? 0.08);
        var command = new RobotGripperIn { Action = action };
        switch (action)
        {
            case RobotGripperActionEnum.Move:
                command.Width = Mathf.Clamp(width, 0, maxWidth);
                break;
            case RobotGripperActionEnum.Grasp:
                command.Force = force;
                if (objectWidthKnown) command.Width = Mathf.Clamp(width, 0, maxWidth);
                break;
        }

        // Physical robot or rehearsal: the same button again within the window sends it.
        if (GhostParts.IsPhysical(_session.RobotDescription) && (_confirmAction != action || Time.time > _confirmUntil))
        {
            _confirmAction = action;
            _confirmUntil = Time.time + ConfirmWindow;
            SetStatus(CurrentStatus, $"PHYSICAL robot: press {Label(action)} again within {ConfirmWindow:F0} s to move the gripper.");
            return;
        }

        _confirmAction = null;
        Debug.Log($"RobotGripperPanel {action}: width={command.Width?.ToString("F3") ?? "-"} force={command.Force?.ToString("F0") ?? "-"} " +
                  $"({GhostParts.SessionLabel(_session.RobotDescription)})");
        _sending = true;
        _busySince = Time.time;
        _earlyResults.Clear();
        SetStatus(Status.Busy, $"{Label(action)}...");
        var ack = await _session.GripperRobot(command);
        _sending = false;
        if (this == null) return;

        if (!ack.Ok)
        {
            SetStatus(Status.Failed, ack.Error);
            return;
        }

        var result = ack.Result;
        if (result.Status == RobotResultStatusEnum.Rejected)
        {
            SetStatus(Status.Failed, Describe(result));
            return;
        }

        _activeId = result.Id;
        var early = _earlyResults.Find(r => r.Id == result.Id);
        _earlyResults.Clear();
        if (early != null)
            HandleResult(early);
        else if (result.Status != RobotResultStatusEnum.Accepted)
            HandleResult(result); // the acknowledgement already carried the final result
    }

    /// <summary>Controlled stop of arm and gripper (robot:stop), allowed for everyone. Not an emergency stop.</summary>
    [ContextMenu("Stop")]
    public void Stop() => _session?.StopRobot("gripper panel Stop (debug panel or context menu)");

    private void HandleResult(RobotResultOut result)
    {
        if (result.Command != RobotCommandEnum.Gripper) return;
        if (_sending && _activeId == null)
        {
            _earlyResults.Add(result); // its id is not known yet: Send picks it up with the acknowledgement
            return;
        }

        if (result.Id != _activeId) return;

        _activeId = null;
        Debug.Log($"RobotGripperPanel result {result.Status} ({result.Code}): {result.Message}");
        switch (result.Status)
        {
            case RobotResultStatusEnum.Succeeded:
                SetStatus(Status.Ready, _session.RobotState?.GripperGrasped == true ? "Done: object grasped." : "Done.");
                break;
            case RobotResultStatusEnum.Preempted:
                SetStatus(Status.Ready, "Replaced by a newer command.");
                break;
            default:
                SetStatus(Status.Failed, Describe(result));
                break;
        }
    }

    // ---------------------------------------------------------------- helpers

    private static string Label(RobotGripperActionEnum action) => action switch
    {
        RobotGripperActionEnum.Open => "Open",
        RobotGripperActionEnum.Move => "Move to width",
        RobotGripperActionEnum.Grasp => "Grasp",
        _ => "Home"
    };

    private static string Describe(RobotResultOut result)
    {
        var detail = !string.IsNullOrEmpty(result.Message) ? result.Message
            : string.IsNullOrEmpty(result.Code) ? result.Status.ToString() : result.Code;
        return result.Code == "not_allowed" ? $"Not allowed in this session: {detail}" : detail;
    }

    private void SetStatus(Status status, string message)
    {
        if (status == CurrentStatus && message == Message) return;
        CurrentStatus = status;
        Message = message;
        if (status == Status.Failed) Debug.Log($"RobotGripperPanel failed: {message}");
        OnStatusChanged?.Invoke(status, message);
    }

    // ---------------------------------------------------------------- test panel

    private void OnGUI()
    {
        if (!showDebugPanel || GhostParts.HideDebugPanels(_session)) return;

        GUILayout.BeginArea(new Rect(400, 10, 320, 230), GUI.skin.box);
        var state = _session?.RobotState;
        var maxWidth = (float)(_session?.RobotDescription?.GripperMaxWidth ?? 0.08);
        GUILayout.Label("Gripper" + (state?.GripperWidth != null
            ? $": {state.GripperWidth * 1000:F1} mm open{(state.GripperGrasped == true ? ", holding an object" : "")}"
            : ""));
        GUILayout.Label($"{CurrentStatus}: {Message}");

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Width {width * 1000:F0} mm", GUILayout.Width(110));
        width = GUILayout.HorizontalSlider(width, 0f, maxWidth);
        GUILayout.EndHorizontal();
        GUILayout.BeginHorizontal();
        GUILayout.Label($"Force {force:F0} N", GUILayout.Width(110));
        force = Mathf.Round(GUILayout.HorizontalSlider(force, 1f, 30f));
        GUILayout.EndHorizontal();
        objectWidthKnown = GUILayout.Toggle(objectWidthKnown, "Grasp: object width known (use Width)");

        GUI.enabled = CanCommand;
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Open")) Open();
        if (GUILayout.Button("Move to width")) MoveToWidth();
        if (GUILayout.Button("Grasp")) Grasp();
        GUILayout.EndHorizontal();
        if (GUILayout.Button("Home (calibrate fingers)")) Home();
        GUI.enabled = true;
        if (GUILayout.Button("Stop", GUILayout.Height(26))) Stop();
        GUILayout.EndArea();
    }
}
