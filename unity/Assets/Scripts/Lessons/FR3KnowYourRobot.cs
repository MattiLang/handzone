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
using UnityEngine;

#endregion

/// <summary>
/// FR3 lesson 1: working safely, the parts, the joints, the enabling device, the tool center point, the base and tool
/// frames, stopping, and the status light.
/// Checked against Franka's Operating Manual (R02216/1.3/EN: 5.1 Robotic basics, 5.3 Operating modes, 5.3.2 Jogging in
/// joint space) and Hardware Manual Arm v2.1 (R02210/1.3/EN: 4.7, 4.8, 4.10 and the glossary);
/// Product Manual (R02210/1.5.2/EN: 4.5, 4.6 and 10.8.4 safety, 8 reach and joint limits, 13.3.4 status light);
/// the base frame against libfranka's franka::Robot page (base frame O).
/// </summary>
public static class FR3KnowYourRobot
{
    public const string Id = "fr3-know-your-robot";

    private const double JointAngle = 3; // per joint [deg]
    private const double AxisDistance = 0.02; // per axis [m]
    private const double CompareDistance = 0.015; // [m]
    private const double TiltAngle = 15; // [deg]
    private const double StillTilted = 10; // [deg]
    private const float SlowSpeed = 0.2f, FastSpeed = 0.5f; // of the tablet's Speed slider
    private const float Reach = 0.855f; // without the gripper [m]
    private const float SecondsPerJoint = 1.6f;

    private static readonly string[] Axes = { "X", "Y", "Z" };

    public static Lesson Create() => new(Id, "Know your robot", "Well done, you know the basics of this robot.", new List<LessonStep>
    {
        Cobot(), BeforeYouStart(), Parts(), ThisLab(), Joints(), EnablingDevice(), MoveJoints(), ToolCenterPoint(), BaseFrame(), ToolFrame(),
        Stop(), EmergencyStop(), StatusLight()
    });

    // Product Manual (R02210/1.5.2), p. 34-37 and 51; Operating Manual 5.10 (R02216/1.3), p. 16, 27, 45 and 88.
    private static LessonStep Cobot() => new()
    {
        Id = "cobot",
        Title = "What is a cobot?",
        Summary = "Learn why people can work close to this robot, and when that is not safe.",
        Text = "The FR3 is a cobot: a collaborative robot, made to work close to people. Large industrial robots usually " +
               "stand behind a fence. A cobot is generally safer to work with:\n\n" +
               "- It is smaller and lighter: the FR3 carries at most 3 kg.\n" +
               "- It can feel contact, and stop.\n" +
               "- You can guide it by hand.\n" +
               "- Safety settings can limit, for example, its speed.\n\n" +
               "But a cobot is not always safe. That also depends on its tool, its speed, what it holds and the space " +
               "around it. So people first check the risks of each new task.\n\n" +
               "Yesterday the FR3 moved foam blocks. Today it has to move metal parts of 2 kg. Is that just as safe?",
        Tasks = { new LessonTask("Choose the best answer", c => c.Flag) },
        Buttons =
        {
            ("Yes, same robot", c => c.Feedback = "The robot is the same, but a metal part hits harder, and hurts more when it falls."),
            ("No, never", c => c.Feedback = "It can be safe, for example with a lower speed and more distance. But who decides that?"),
            ("Check risks first", c => c.Flag = Say(c, "Right: a new object is a new task. Check the risks first, then decide how to work."))
        }
    };

    private static LessonStep BeforeYouStart() => new()
    {
        Id = "safety",
        Title = "Before you start",
        Summary = "Learn the rules for working safely with a robot.",
        Text = "This robot is virtual, so nothing can go wrong here. With a real robot, also a cobot, follow these rules:\n\n" +
               "- Stay outside its reach while it moves. The orange circle shows it: 855 mm, plus the gripper.\n" +
               "- Never put your hands between the arm, the gripper and the table.\n" +
               "- Keep the space around it clear, and leave yourself room to step back.\n" +
               "- Keep watching it, with the emergency stop within reach.\n\n" +
               "The gripper holds a block and you want to take it. What do you do first?",
        Enter = c =>
        {
            var robotBase = c.Visuals.Link("fr3_link0");
            c.Visuals.Circle(robotBase, Reach);
            c.Visuals.Name(robotBase, "Reach of the arm: 855 mm", Vector3.up * 0.06f);
        },
        Tasks = { new LessonTask("Choose what you do first", c => c.Flag) },
        Buttons =
        {
            ("Grab the block", c => c.Feedback = "Not yet: the arm can still move and trap your hand."),
            ("Slow it down", c => c.Feedback = "A slow robot can still trap your hand."),
            ("Stop the robot", c => c.Flag = Say(c, "Right: first make sure that it cannot move."))
        }
    };

    private static LessonStep Parts() => new()
    {
        Id = "parts",
        Title = "The parts of the robot",
        Summary = "Get to know the base, arm, flange and gripper, and the two safety devices.",
        Text = "This is the Franka Research 3, or FR3. Look around and find the names.\n\n" +
               "The arm stands on its base and ends in the flange, where a tool is mounted: here a gripper. " +
               "You move it with this tablet.\n\n" +
               "To the right of the tablet are two safety devices. The black handle is the enabling device, the red " +
               "button on the yellow box is the emergency stop. Their cables go to the robot's base.",
        Enter = c =>
        {
            c.Visuals.Name(c.Visuals.Link("fr3_link0"), "Base", Vector3.up * 0.06f);
            c.Visuals.Name(c.Visuals.Link("fr3_link2"), "Shoulder");
            c.Visuals.Name(c.Visuals.Link("fr3_link4"), "Elbow");
            c.Visuals.Name(c.Visuals.Link("fr3_link6"), "Wrist", Vector3.up * 0.05f);
            c.Visuals.Name(c.Visuals.Link("fr3_link8"), "Flange");
            c.Visuals.Name(c.Twin.tcp, "Gripper");
            MarkEnablingDevice(c);
            MarkEmergencyStop(c);
        }
    };

    private static LessonStep ThisLab() => new()
    {
        Id = "this-lab",
        Title = "This lab is one example",
        Summary = "See what belongs to the robot, and what was chosen for this lab.",
        Text = "This virtual lab is modelled on the Human-Robot Interaction lab at Mechanical Engineering (ME), TU Delft. " +
               "Franka makes the robot, but these things were chosen for this lab:\n\n" +
               "- the table, with its size and height\n" +
               "- the 1 cm plate under the robot's base\n" +
               "- the tool on the flange: here the Franka Hand, a gripper with two fingers\n\n" +
               "Somewhere else, all of this can be different. So always ask first how the robot is set up.\n\n" +
               "You visit another lab with an FR3. What is sure to be the same?",
        Enter = c =>
        {
            c.Visuals.Point(c.Twin.baseLink, "Table: 90 x 75 cm", true, RobotFrame.ToUnity(0.6, -0.3, BlockModel.TableTop));
            c.Visuals.Point(c.Twin.baseLink, "Plate: 1 cm", false, RobotFrame.ToUnity(0.14, 0.08, BlockModel.TableTop / 2));
            c.Visuals.Name(c.Twin.tcp, "Tool: Franka Hand");
        },
        Tasks = { new LessonTask("Choose what is always the same", c => c.Flag) },
        Buttons =
        {
            ("The table", c => c.Feedback = "No: each lab has its own table, often at another height."),
            ("The tool", c => c.Feedback = "No: many different tools fit on the flange."),
            ("The seven joints", c => c.Flag = Say(c, "Right: they are part of every FR3. The rest depends on the lab."))
        }
    };

    private static void MarkEnablingDevice(LessonContext c)
    {
        if (c.Devices != null && c.Devices.EnablingDevice != null)
            c.Visuals.Mark(c.Devices.EnablingDevice.transform, "Enabling device\nHold it to let the robot move", 0.17f, 0.08f);
    }

    public static void MarkEmergencyStop(LessonContext c)
    {
        if (c.Devices != null && c.Devices.EmergencyStop != null)
            c.Visuals.Mark(c.Devices.EmergencyStop.transform, "Emergency stop\nPress it in danger", 0.085f, 0.2f);
    }

    private static LessonStep Joints() => new()
    {
        Id = "joints",
        Title = "Seven joints",
        Summary = "See the seven joints light up, and find out what the extra joint is for.",
        Text = "The FR3 has seven joints, J1 at the base to J7 at the flange. Each one turns around its own axis.\n\n" +
               "Many industrial robots have six. The extra joint lets the FR3 move its elbow while " +
               "the gripper stays in place, for example to reach around an obstacle.",
        Tasks =
        {
            new LessonTask("Watch all seven joints light up",
                c => c.StepTime >= SecondsPerJoint * c.Visuals.JointCount,
                c => $"J{LitJoint(c) + 1}")
        },
        Tick = c => c.Visuals.Ring(LitJoint(c))
    };

    private static int LitJoint(LessonContext c) =>
        Mathf.FloorToInt(c.StepTime / SecondsPerJoint) % Mathf.Max(1, c.Visuals.JointCount);

    private static LessonStep EnablingDevice() => new()
    {
        Id = "enabling-device",
        Title = "The enabling device",
        Summary = "Practise holding and letting go of the device that lets the robot move.",
        Text = "While you jog or test, the robot only moves as long as you hold the enabling device halfway. Let go, or " +
               "squeeze it hard when startled, and the robot stops. It is the black handle on the right, plugged into X4 on " +
               "the robot's base.\n\n" +
               (DesktopControls.Active
                   ? "On this computer, the Space key presses it: its ring turns green."
                   : "Pick it up and press its button halfway: its ring turns green.") +
               " On the tablet, open Jog and switch Joints to Unlocked first.",
        Enter = c =>
        {
            c.Jogger.JointsLocked = true; // so the student unlocks them, as in the real Desk
            MarkEnablingDevice(c);
            c.Visuals.Name(c.Visuals.Link("X4 plug (enabling device)"), "X4");
        },
        Tick = c => c.Visuals.ShowMarksActive(c.Enable == PendantSafety.EnableState.Enabled),
        Tasks =
        {
            LessonTask.State("Unlock the joints on the tablet", c => !c.Jogger.JointsLocked),
            new LessonTask(DesktopControls.Active ? "Hold Space" : "Hold the enabling device halfway",
                c => c.Enable == PendantSafety.EnableState.Enabled && (c.Flag = true)),
            new LessonTask("Let go again", c => c.Flag && c.Enable == PendantSafety.EnableState.Released)
        }
    };

    private static LessonStep MoveJoints() => new()
    {
        Id = "move-joints",
        Title = "Move the joints",
        NeedsMotion = true,
        Summary = "Jog single joints from the tablet, slowly and faster, and watch their limits.",
        Text = $"Open Jog and choose Joints. To move: {LessonContext.EnableHint}, then keep - or + next to a joint " +
               "pressed until it has moved a little.\n\n" +
               "No joint can turn all the way round, and J4 always stays bent. The bar on the tablet shows where a joint " +
               "is between its limits. The real FR3 can hit itself while you jog, so keep a clear view of it.\n\n" +
               "The Speed slider sets how fast it moves. Start slowly: that is safer and more precise.",
        Tasks =
        {
            new LessonTask("Move three different joints",
                c => c.Tally.JointsMoved(PendantMath.Rad(JointAngle)) >= 3,
                c => $"{c.Tally.JointsMoved(PendantMath.Rad(JointAngle))} of 3"),
            new LessonTask($"Jog slowly: Speed at {SlowSpeed * 100:0}% or less",
                c => JoggedAt(c, 0, SlowSpeed) >= JointAngle, c => SpeedProgress(c, 0, SlowSpeed)),
            new LessonTask($"Jog faster: Speed at {FastSpeed * 100:0}% or more",
                c => JoggedAt(c, FastSpeed, 1) >= JointAngle, c => SpeedProgress(c, FastSpeed, 1))
        },
        Tick = c =>
        {
            var command = c.Jogger.Commanded;
            c.Visuals.Ring(command != null && command.Value.Mode == Schema.Socket.Robot.RobotJogModeEnum.Joint
                ? command.Value.Axis
                : -1);

            // Say how far the joint is, so a student who only taps sees what is missing.
            var enough = PendantMath.Rad(JointAngle);
            var next = c.Tally.NextJoint(enough);
            c.Feedback = next < 0 || c.Tally.JointsMoved(enough) >= 3
                ? null
                : $"J{next + 1} has moved {PendantMath.Deg(c.Tally.Joint(next)):0.0} of {JointAngle:0} degrees. Keep the button pressed.";
        }
    };

    /// <summary>How far the joints were jogged with the speed set in this range [deg].</summary>
    private static double JoggedAt(LessonContext c, float from, float to) => PendantMath.Deg(c.Tally.MovedAtSpeed(from, to));

    private static string SpeedProgress(LessonContext c, float from, float to) =>
        c.Jogger.speed < from - 0.005f || c.Jogger.speed > to + 0.005f
            ? $"Now {c.Jogger.speed * 100:0}%"
            : $"{JoggedAt(c, from, to):0.0} of {JointAngle:0} degrees";

    private static LessonStep ToolCenterPoint() => new()
    {
        Id = "tcp",
        Title = "The tool center point (TCP)",
        Summary = "Find the point on the gripper that the robot brings to a position.",
        Text = "A robot does not only think in joints. For most work, you tell it where its tool has to go. The point on " +
               "the tool that it brings there is the tool center point, or TCP.\n\n" +
               "For a gripper, that is the point where it holds an object. Which letter on the robot is the TCP?",
        Tasks = { new LessonTask("Choose the TCP: A, B or C", c => c.Flag) },
        Enter = c =>
        {
            c.Visuals.Name(c.Visuals.Link("fr3_link4"), "A");
            c.Visuals.Name(c.Visuals.Link("fr3_link8"), "B");
            c.Visuals.Name(c.Twin.tcp, "C");
        },
        Buttons =
        {
            ("A", c => c.Feedback = "That is the elbow. Look closer to the tool."),
            ("B", c => c.Feedback = "That is the flange, where the tool is mounted. The TCP is on the tool itself."),
            ("C", c =>
            {
                c.Flag = true;
                c.Visuals.ShowTcp();
                c.Feedback = "Right: between the fingertips.";
            })
        }
    };

    private static LessonStep BaseFrame() => new()
    {
        Id = "base-frame",
        Title = "The base frame",
        NeedsMotion = true,
        Summary = "Move in straight lines along X, Y and Z, seen from the robot's base.",
        Text = "Straight lines need directions: X, Y and Z. The base frame sits at the centre of the robot's base and never " +
               "moves. X points forward, Y to the robot's left and Z up.\n\n" +
               "In Jog, choose Cartesian and Base frame. The TCP, the orange ball, then moves in the directions of the " +
               "arrows.\n\nIn the real Desk, Jog only moves joints. Its X, Y and Z buttons are in the window Fine Adjust Pose, " +
               "which corrects a saved pose.",
        Tasks = { AxisTask(0), AxisTask(1), AxisTask(2) },
        Enter = c => c.Visuals.ShowTcp(),
        Tick = c => c.Visuals.ShowBaseFrame(c.Jogger.frame == PendantJogger.Frame.Base)
    };

    private static LessonTask AxisTask(int axis) => new($"Move along {Axes[axis]}",
        c => c.Tally.Axis(false, axis) >= AxisDistance, c => Distance(c.Tally.Axis(false, axis), AxisDistance));

    private static LessonStep ToolFrame() => new()
    {
        Id = "tool-frame",
        Title = "The tool frame",
        NeedsMotion = true,
        Summary = "Move along the gripper's own directions, and compare them with the base frame.",
        Text = "The tool frame sits at the TCP and turns with the gripper: its Z points where the fingers point.\n\n" +
               "Tilt the gripper first, then use the same Z buttons in both frames. In the base frame it moves straight " +
               "up or down. In the tool frame it moves along its fingers, which is handy for picking something up at an " +
               "angle. The frame you use has a blue name.\n\n" +
               "The real Desk has a similar choice in Fine Adjust Pose: Base or Relative to Pose.",
        Tasks =
        {
            new LessonTask("Tilt the gripper with Rx or Ry", c => Tilt(c) >= TiltAngle,
                c => $"{Tilt(c):0} of {TiltAngle:0} degrees", c => Tilt(c) >= StillTilted),
            LessonTask.State("Move along Z in the Base frame",
                c => c.Tally.Axis(false, 2) >= CompareDistance, c => Distance(c.Tally.Axis(false, 2), CompareDistance)),
            LessonTask.State("Move along Z in the Tool frame",
                c => c.Tally.Axis(true, 2) >= CompareDistance, c => Distance(c.Tally.Axis(true, 2), CompareDistance))
        },
        Tick = c =>
        {
            c.Visuals.ShowBaseFrame(c.Jogger.frame == PendantJogger.Frame.Base);
            c.Visuals.ShowToolFrame(c.Jogger.frame == PendantJogger.Frame.Tool);
            if (Tilt(c) >= StillTilted) return;
            c.Tally.Clear(); // with the gripper straight down, both frames would look the same
        }
    };

    private static double Tilt(LessonContext c) => PendantMath.Deg(LessonTally.Tilt(c.State?.TcpOrientation));

    private static string Distance(double moved, double wanted) => $"{moved * 100:0.0} of {wanted * 100:0.#} cm";

    private static LessonStep Stop() => new()
    {
        Id = "stop",
        Title = "Stop the robot",
        NeedsMotion = true,
        Summary = "Stop a moving robot by letting go, of the enabling device and of the button on the screen.",
        Prepare = LessonTasks.OpenPractice,
        Text = "While you test a task on the FR3, you hold two things: the enabling device, and a button in Desk. Let go of " +
               "either one, and the robot stops. Jogging works the same way.\n\n" +
               $"A small task is ready on the tablet. Choose PROG, then Test. {(DesktopControls.Active ? "Hold Space" : "Press the enabling device halfway")} " +
               "and keep the blue button KEEP PRESSED TO TEST pressed: the robot turns to and fro. Then stop it in both ways.\n\n" +
               "In EXEC, a task on the real FR3 runs without holding anything. Desk has a Stop button to end it, here " +
               "called STOP TASK.",
        Tasks =
        {
            LessonTask.State("On the tablet, choose PROG, then Test", c => c.Tablet.InTest),
            new LessonTask(DesktopControls.Active
                    ? "Let go of Space while the robot moves"
                    : "Let go of the enabling device while the robot moves",
                c => c.Tablet.InTest && c.StoppedByDevice && Say(c, "Stopped by the enabling device.")),
            new LessonTask("Let go of KEEP PRESSED TO TEST while it moves",
                c => c.Tablet.InTest && c.StoppedByButton && Say(c, "Stopped by the button."))
        }
    };

    private static bool Say(LessonContext c, string feedback)
    {
        c.Feedback = feedback;
        return true;
    }

    private static LessonStep EmergencyStop() => new()
    {
        Id = "emergency-stop",
        Title = "The emergency stop",
        Summary = "Press and release the emergency stop, and unlock the joints afterwards.",
        Text = "In danger, always press the red button on the yellow box, on the right. It is plugged into X3 on the " +
               "robot's base. It brakes the arm as hard as it can and locks all joints.\n\n" +
               (DesktopControls.Active
                   ? "Click the red button to press it, and click it again to release it. "
                   : "Push the red button to press it. To release it, grab it and twist. ") +
               "The robot stays locked until you unlock the joints on the tablet, as in the real Desk. " +
               $"You can also press it while a task runs: choose EXEC, {LessonContext.EnableHint} and press RUN YOUR TASK.",
        Prepare = LessonTasks.OpenPractice,
        Enter = c =>
        {
            MarkEmergencyStop(c);
            c.Visuals.Name(c.Visuals.Link("X3 plug (emergency stop)"), "X3");
        },
        Tasks =
        {
            new LessonTask("Press the emergency stop",
                c => c.Safety != null && c.Safety.EStopPressed &&
                     (c.Flag = Say(c, "The robot is stopped and its joints are locked."))),
            new LessonTask("Release it", c => c.Flag && !c.Safety.EStopPressed && Say(c, null),
                keep: c => !c.Safety.EStopPressed),
            LessonTask.State("Unlock the joints on the tablet", // pressing the button locked them
                c => c.Flag && !c.Safety.EStopPressed && !c.Jogger.JointsLocked)
        }
    };

    private static LessonStep StatusLight() => new()
    {
        Id = "status-light",
        Title = "The status light",
        NeedsMotion = true,
        Summary = "Read the colours of the light on the base by making the robot show them.",
        Text = "The lights on both sides of the base tell you what the robot is doing. This tablet shows the same colour.\n\n" +
               "White: waiting. Yellow: the joints are locked.\n" +
               "Blue: ready to move. Green: carrying out a movement or a task.\n" +
               "Flashing blue: interrupted, waiting for you. Flashing red: an error or the emergency stop.\n\n" +
               "Now you make the colours yourself, with the practice task on the tablet.",
        Prepare = LessonTasks.OpenPractice,
        Enter = c => c.Visuals.Name(c.Visuals.Link("fr3_link0"), "Status light", Vector3.up * 0.06f),
        Tasks =
        {
            new LessonTask($"Blue: {LessonContext.EnableHint}",
                c => c.LightIs(FR3BaseLights.Light.Blue, FR3BaseLights.Pattern.Static)),
            new LessonTask("Green: test the task (PROG, Test)",
                c => c.Tablet.InTest && c.Tablet.TaskRunning && c.LightIs(FR3BaseLights.Light.Green, FR3BaseLights.Pattern.Static)),
            new LessonTask("Flashing red: press the emergency stop",
                c => c.Safety != null && c.Safety.EStopPressed &&
                     c.LightIs(FR3BaseLights.Light.Red, FR3BaseLights.Pattern.SlowFlashing) &&
                     Say(c, "Release it and unlock the joints again before you go on."))
        }
    };
}
