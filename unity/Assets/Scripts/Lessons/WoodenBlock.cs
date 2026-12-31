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

using Schema.Socket.Robot;
using UnityEngine;

#endregion

/// <summary>
/// Shows a wooden block on the table in a lesson, and lets a simulated robot grasp it. The simulator has no objects, so
/// its own Grasp always reports that it holds nothing. When the block is between the fingers, they are therefore sent to
/// the block's width instead. Without the block there, the robot carries out the real command. See <see cref="BlockModel"/>.
/// </summary>
public sealed class WoodenBlock : MonoBehaviour
{
    private static readonly Color Wood = new(0.76f, 0.56f, 0.34f);

    private RobotTwin _twin;
    private SessionClient _session;
    private BlockModel _model;
    private Material _material;
    private bool _grasping; // a Grasp on the block is going on

    /// <param name="session">Null for a block that is only there to stand on: the gripper can push it, not grasp it.</param>
    /// <param name="x">Where it stands on the table, in the robot's base frame [m].</param>
    /// <param name="yaw">How far it is turned [rad].</param>
    /// <param name="below">A block that this one can stand on; null when there is none.</param>
    /// <param name="table">The height of the table it stands on [m].</param>
    public static WoodenBlock Create(Transform parent, RobotTwin twin, SessionClient session, double x, double y,
        double yaw = 0, WoodenBlock below = null, double table = BlockModel.TableTop)
    {
        var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cube.SetActive(false); // until it knows the robot
        Destroy(cube.GetComponent<Collider>());
        cube.name = "Wooden block";
        cube.transform.SetParent(parent, false);
        cube.transform.localScale = Vector3.one * (float)BlockModel.Size;

        var block = cube.AddComponent<WoodenBlock>();
        block._twin = twin;
        block._session = session;
        block._model = new BlockModel(x, y, yaw, below != null ? below._model : null, table);
        var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
        block._material = new Material(shader) { hideFlags = HideFlags.DontSave, color = Wood };
        cube.GetComponent<Renderer>().sharedMaterial = block._material;
        block.Show();
        cube.SetActive(true);
        return block;
    }

    public bool Held => _model.Held;
    public bool Pushed => _model.Pushed;
    public bool Fell => _model.Fell;
    public bool TakenAlong => _model.TakenAlong;
    public bool PressedDown => _model.PressedDown;
    public double TooLow => _model.TooLow;
    public double TooHigh => _model.TooHigh;
    public double Beside => _model.Beside;
    public bool LetGoTilted => _model.LetGoTilted;
    public bool PutDownWell => _model.PutDownWell;
    public bool OnTop => _model.OnTop;
    public double FromStart => _model.FromStart;

    /// <summary>Its centre, in the robot's base frame [m], and how far it is turned [rad].</summary>
    public double[] Position => _model.Position;
    public double Yaw => _model.Yaw;

    /// <summary>Puts it back where it started, as soon as the gripper is out of the way.</summary>
    public void PutBack()
    {
        if (_session != null) PendantLog.Log("wooden block: put back");
        _grasping = false;
        _model.PutBack();
    }

    private void OnEnable()
    {
        if (_session == null) return;
        _session.AdaptGripper = Adapt;
        _session.OnGripperStarted += Started;
        _session.OnRobotResult += Ended;
    }

    private void OnDisable()
    {
        if (_session != null)
        {
            if (_session.AdaptGripper == Adapt) _session.AdaptGripper = null; // unless a new block took over
            _session.OnGripperStarted -= Started;
            _session.OnRobotResult -= Ended;
        }

        PutBack(); // the robot goes on without it, e.g. while the student hides the lesson
    }

    private void OnDestroy() => Destroy(_material);

    /// <summary>What the robot has to do instead, so that the fingers stop at the block.</summary>
    private RobotGripperIn Adapt(RobotGripperIn command)
    {
        _grasping = false;
        var grasp = command.Action == RobotGripperActionEnum.Grasp;
        var closes = grasp || command.Action == RobotGripperActionEnum.Move && command.Width < BlockModel.Size;
        if (!closes || !_model.Between) return command;
        _grasping = grasp;
        _model.Close();
        PendantLog.Log($"wooden block: between the fingers, so {command.Action} stops at its width");
        return new RobotGripperIn
        {
            Action = RobotGripperActionEnum.Move, Width = BlockModel.Size, Speed = command.Speed
        };
    }

    private void Started(RobotGripperIn command)
    {
        if (command.Action == RobotGripperActionEnum.Open || command.Width > BlockModel.Size) _model.Open();
    }

    private void Ended(RobotResultOut result)
    {
        if (result.Command != RobotCommandEnum.Gripper || result.Status == RobotResultStatusEnum.Accepted) return;
        var held = _grasping && result.Status == RobotResultStatusEnum.Succeeded;
        _grasping = false;
        _model.Ended(held);
        if (held) PendantLog.Log("wooden block: held");
    }

    private void LateUpdate()
    {
        if (_twin == null || _twin.tcp == null || _twin.baseLink == null || _twin.GripperWidth is not { } width) return;
        var (pushed, heldBefore, taken, pressed) = (Pushed, Held, TakenAlong, PressedDown);
        _model.Step(new GripperPose
        {
            Tcp = RobotFrame.PositionToRobot(_twin.baseLink.InverseTransformPoint(_twin.tcp.position)),
            X = ToolAxis(1, 0, 0), Y = ToolAxis(0, 1, 0), Z = ToolAxis(0, 0, 1), Width = width
        }, Time.deltaTime);
        Show();
        if (Pushed && !pushed) PendantLog.Log("wooden block: pushed away by the gripper");
        if (heldBefore && !Held) PendantLog.Log($"wooden block: let go{(Fell ? " too high" : "")} at " +
                                                $"[{Position[0]:0.000}, {Position[1]:0.000}, {Position[2]:0.000}], " +
                                                $"{TooLow * 1000:0.0} mm too low, {TooHigh * 1000:0.0} mm too high");
        if (TakenAlong && !taken) PendantLog.Log("wooden block: taken along after it was put down");
        if (PressedDown && !pressed) PendantLog.Log("wooden block: pressed onto what is under it");
    }

    private double[] ToolAxis(double x, double y, double z) => RobotFrame.PositionToRobot(
        _twin.baseLink.InverseTransformDirection(_twin.tcp.TransformDirection(RobotFrame.ToUnity(x, y, z))));

    private void Show()
    {
        var yaw = _model.Yaw / 2;
        var turned = RobotFrame.RotationToUnity(new[] { 0, 0, System.Math.Sin(yaw), System.Math.Cos(yaw) });
        transform.SetPositionAndRotation(
            _twin.baseLink.TransformPoint(RobotFrame.PositionToUnity(_model.Position)),
            _model.Held ? _twin.tcp.rotation : _twin.baseLink.rotation * turned);
    }
}
