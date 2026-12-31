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
/// FR3 lesson 4: pick and place, by finding and repairing the mistakes in ready-made tasks. Text: docs/fr3-lesson-4.md.
/// Only the first step is built so far.
/// </summary>
public static class FR3PickAndPlace
{
    public const string Id = "fr3-pick-and-place";
    private const string TaskName = "Find the mistake", Beside = "Beside", AtTheBlock = "At the block";

    // The wooden block's place on the table, in front of the robot [m].
    private const double BlockX = 0.5, BlockY = 0;

    // What the open step has seen, in c.Count.
    private const int Guessed = -2, Watched = 0, Answered = 1;

    public static Lesson Create() => new(Id, "Pick and place",
        "You found the first mistake. The next steps of this lesson are still being made.", new List<LessonStep>
        {
            WhatGoesWrong()
        });

    // The gripper points straight down with its TCP 2 cm above the robot's base plane, so the fingertips are 2 cm above
    // the table. The fingers open along Y. The driver's own planner gave the joints and accepted the movements.

    /// <summary>15 cm to the side in which the fingers open: coming from there, a finger hits the wooden block.</summary>
    private static PendantPose BesidePose => Down(Beside, BlockX, BlockY - 0.15, 0.02,
        -0.24564, 0.52338, -0.03803, -2.28169, 0.05745, 2.80424, 0.45259);

    private static PendantPose AtTheBlockPose => Down(AtTheBlock, BlockX, BlockY, 0.02,
        0, 0.4875, 0, -2.35761, 0, 2.84511, 0.7854);

    private static PendantPose Down(string name, double x, double y, double z, params double[] q) => new()
    {
        name = name, q = new List<double>(q), tcpPosition = new List<double> { x, y, z },
        tcpOrientation = new List<double> { 1, 0, 0, 0 }
    };

    private static LessonStep WhatGoesWrong() => new()
    {
        Id = "what-goes-wrong",
        Title = "What goes wrong?",
        NeedsMotion = true,
        Summary = "Watch a task fail, and find out why.",
        Text = "This task should pick up the wooden block. But it goes wrong.\n\n" +
               $"Set Speed to 20% or less, choose Test, {LessonContext.EnableHint} and keep KEEP PRESSED TO TEST pressed. " +
               "Watch the gripper closely.\n\n" +
               "Why does Grasp hold nothing?",
        Prepare = c => c.Tablet.OpenLessonTask(TaskName, new List<PendantPose> { BesidePose, AtTheBlockPose },
            new List<PendantStep>
            {
                new() { kind = PendantStepKind.GripperOpen },
                new() { kind = PendantStepKind.MoveJoints, pose = Beside },
                new() { kind = PendantStepKind.MoveLinear, pose = AtTheBlock },
                new() { kind = PendantStepKind.GripperGrasp }
            }),
        Tasks =
        {
            new LessonTask("Test the task and watch it go wrong", c => c.Count >= Watched),
            new LessonTask("Choose the reason", c => c.Flag)
        },
        Enter = ShowBlock,
        Tick = c =>
        {
            PutBackAtStart(c);
            // A student who already repaired the task has seen enough, too.
            if (c.Count < Watched && c.Run.Whole && (c.Block.Held || MissedAfterPush(c))) c.Count = Watched;
            if (c.Count >= Answered) return; // the answer stays on the card
            c.Feedback = c.Count == Watched ? "Why did it go wrong? Choose the reason."
                : LessonTasks.InTestOnly(c) ??
                  (GraspFailed(c) && !c.Run.Whole ? LessonTasks.PartOnly
                      : c.Tablet.Runner.Failed >= 0 && !GraspFailed(c)
                          ? $"Block {c.Tablet.Runner.Failed + 1} did not work. The tablet says why."
                          : c.Count == Guessed ? "First test the task, and watch what happens." : null);
        },
        Buttons =
        {
            ("Too fast", c => Answer(c, false, "Even slowly, the finger would push it.")),
            ("Wrong side", c => Answer(c, true,
                "Right: the gripper came from the side, and a finger pushed the wooden block away.")),
            ("Too little force", c => Answer(c, false, "Grasp never touched it. Look at what happens before that."))
        }
    };

    private static void Answer(LessonContext c, bool right, string text)
    {
        if (c.Count < Watched)
        {
            c.Count = Guessed;
            return;
        }

        c.Count = Answered;
        c.Flag |= right;
        c.Feedback = text;
    }

    private static void ShowBlock(LessonContext c)
    {
        c.Block = c.Visuals.AddBlock(c.Session, BlockX, BlockY);
        c.Visuals.Point(c.Block.transform, "Wooden block", true);
    }

    /// <summary>The wooden block goes back each time a task starts at its first block.</summary>
    private static void PutBackAtStart(LessonContext c)
    {
        if (c.TaskStarted && c.Tablet.Runner.Current == 0) c.Block.PutBack();
    }

    private static bool GraspFailed(LessonContext c)
    {
        var (failed, blocks) = (c.Tablet.Runner.Failed, c.Tablet.Store.Steps);
        return failed >= 0 && failed < blocks.Count && blocks[failed].kind == PendantStepKind.GripperGrasp;
    }

    private static bool MissedAfterPush(LessonContext c) => GraspFailed(c) && c.Block.Pushed;
}
