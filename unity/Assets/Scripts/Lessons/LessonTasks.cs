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

#endregion

/// <summary>
/// The tasks that lessons put on the tablet's timeline. The arm turns around its base from pose A to pose B, away from
/// the tablet, which stands on the robot's left; the other joints stay as the student left them.
/// </summary>
public static class LessonTasks
{
    public const string PracticeName = "Practice", ExampleName = "Example";
    private const double PracticeAngle = -50, ExampleAngle = -30; // of joint 1 in pose B [deg]

    /// <summary>What the card says when the end of a task was reached, but not from the first block.</summary>
    public const string PartOnly = "Only a part of the task ran. Press Back to the first block, and start again.";

    /// <summary>Says how to change a task while EXEC is chosen; null in PROG.</summary>
    public static string InExecution(LessonContext c) =>
        c.Tablet.InExecution ? "On the tablet, choose PROG to change a task." : null;

    /// <summary>Says how to test a task while EXEC is chosen; null in PROG.</summary>
    public static string InTestOnly(LessonContext c) =>
        c.Tablet.InExecution ? "On the tablet, choose PROG, then Test." : null;

    /// <summary>To and fro, long enough to stop it.</summary>
    public static bool OpenPractice(LessonContext c)
    {
        var steps = new List<PendantStep>();
        for (var i = 0; i < 3; i++)
        {
            steps.Add(Motion(PracticeName, "A"));
            steps.Add(Motion(PracticeName, "B"));
        }

        return Open(c, PracticeName, PracticeAngle, steps);
    }

    /// <summary>The task of the lesson "Your first task" with its first blocks (1 to 3): to A, to B, straight back to A.</summary>
    public static bool OpenExample(LessonContext c, int blocks)
    {
        var steps = new List<PendantStep>
        {
            Motion(ExampleName, "A"), Motion(ExampleName, "B"), Motion(ExampleName, "A", PendantStepKind.MoveLinear)
        };
        return Open(c, ExampleName, ExampleAngle, steps.GetRange(0, blocks));
    }

    private static PendantStep Motion(string task, string pose, PendantStepKind kind = PendantStepKind.MoveJoints) =>
        new() { kind = kind, pose = $"{task} {pose}" };

    private static bool Open(LessonContext c, string name, double angle, List<PendantStep> steps)
    {
        var state = c.State;
        if (state?.Q == null || state.Q.Count == 0 || state.TcpPosition == null || state.TcpOrientation == null) return false;
        var poses = new List<PendantPose> { Turned($"{name} A", 0), Turned($"{name} B", PendantMath.Rad(angle)) };
        return c.Tablet.OpenLessonTask(name, poses, steps);

        PendantPose Turned(string poseName, double joint1) => new()
        {
            name = poseName,
            q = new List<double>(state.Q) { [0] = joint1 },
            tcpPosition = TaskCheck.TurnPosition(state.TcpPosition, joint1 - state.Q[0]),
            tcpOrientation = TaskCheck.TurnOrientation(state.TcpOrientation, joint1 - state.Q[0])
        };
    }
}
