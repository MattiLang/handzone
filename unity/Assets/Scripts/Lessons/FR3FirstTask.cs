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
/// FR3 lesson 2: the student builds, tests, changes and runs a small task on the tablet. In the order of the real Desk:
/// add a block, move the robot, teach the pose. Checked against Franka's Operating Manual 5.10 (R02216/1.3/EN: 5.3.3
/// Execution, 5.5 Creating a Task, 5.8 Pose teaching, 5.12 Guiding and testing). Text: docs/fr3-lesson-2.md.
/// </summary>
public static class FR3FirstTask
{
    public const string Id = "fr3-first-task";

    private const double Apart = 0.1; // between the first two poses [m]
    private const float SlowSpeed = 0.2f; // of the tablet's Speed slider
    private const float SlowLimit = SlowSpeed + 0.005f; // the slider shows whole percents

    public static Lesson Create() => new(Id, "Your first task",
        "Well done, you built your first task. You can keep it: it stays in your list.", new List<LessonStep>
        {
            NewTask(), FirstPose(), SecondPose(), StraightBack(), Test(), Change(), Run(), Challenge()
        });

    /// <summary>The task on the timeline.</summary>
    private static TaskCheck Task(LessonContext c) => new(c.Tablet.Store.Steps, c.Tablet.Store.Find);

    private static bool Sample(LessonContext c) =>
        c.Tablet.Store.Task.name is LessonTasks.PracticeName or LessonTasks.ExampleName;

    private static LessonStep NewTask() => new()
    {
        Id = "new-task",
        Title = "Start a new task",
        Summary = "Learn what a task is, and make an empty one.",
        Text = "A robot does its work as a task: a row of blocks that it carries out from left to right. In Desk, the " +
               "blocks are called apps, and the row is the timeline.\n\n" +
               "At the bottom left of the tablet you see TASKS. Press + to make a new, empty task.\n\n" +
               "Your tasks stay on this tablet. With Rename you give the open task a clear name, and with Delete you remove " +
               "one that you no longer need.",
        Prepare = c => c.Tablet.Store != null && (c.Count = c.Tablet.Store.Program.tasks.Count) > 0,
        Tasks = { new LessonTask("Make a new task", c => c.Tablet.Store.Program.tasks.Count > c.Count && Task(c).Empty) },
        Tick = c =>
        {
            c.Count = Mathf.Min(c.Count, c.Tablet.Store.Program.tasks.Count); // deleting one does not hide the next
            c.Feedback = LessonTasks.InExecution(c);
        }
    };

    private static LessonStep FirstPose() => new()
    {
        Id = "first-pose",
        Title = "Teach the first pose",
        NeedsMotion = true,
        Summary = "Add a movement to the task, and teach it where to go.",
        Text = "Press Joint motion under APPS. A block appears on the timeline, but it does not know where to go yet.\n\n" +
               "Choose Jog and move the robot to a place you like, with the gripper clear of the table. Then press Teach " +
               "here: the block remembers this pose.\n\n" +
               "A pose is more than a point. It is also the direction in which the gripper points.",
        Prepare = c => c.Tablet.Store != null && (!Sample(c) || c.Tablet.OpenEmptyTask()),
        Tasks =
        {
            LessonTask.State("Add a Joint motion block", c => Task(c).JointMotions >= 1),
            LessonTask.State("Press Teach here", c => Task(c).First != null)
        },
        Tick = c => c.Feedback = LessonTasks.InExecution(c)
    };

    private static LessonStep SecondPose() => new()
    {
        Id = "second-pose",
        Title = "Teach a second pose",
        NeedsMotion = true,
        Summary = "Add a second movement, to a pose further away.",
        Text = "Add another Joint motion block. Move the robot at least 10 cm away from the first pose, and press " +
               "Teach here again. The further apart, the better you will see how the robot moves.\n\n" +
               "In Jog, Cartesian is handy for this: move along Y in the Base frame.\n\n" +
               "The tablet calls your poses Pose 1, Pose 2 and so on. A clear name is easier to find: under Teach, press ... " +
               "beside a pose to rename it.\n\n" +
               "On the real FR3 you often move the arm by hand to teach a pose. That is not possible with a virtual robot.",
        Prepare = c => Ready(c, task => task.First != null, 1),
        Tasks =
        {
            LessonTask.State("Add a second Joint motion block", c => Task(c).JointMotions >= 2),
            LessonTask.State("Teach a pose at least 10 cm away", c => Second(c) >= Apart && Task(c).Second != null,
                c => Task(c).First == null ? null : $"{Mathf.Min((float)Second(c), 9.99f) * 100:0} of {Apart * 100:0} cm")
        },
        Tick = c => c.Feedback = LessonTasks.InExecution(c) ?? Emptied(c) ??
                                 (Task(c).Second != null && Second(c) < Apart
                                     ? "Too close to the first pose. Move further away and press Teach here again."
                                     : null)
    };

    /// <summary>From the first pose to the second one, or to where the robot is while there is none [m].</summary>
    private static double Second(LessonContext c)
    {
        var task = Task(c);
        return TaskCheck.Distance(task.First?.tcpPosition, task.Second != null ? task.Second.tcpPosition : c.State?.TcpPosition);
    }

    private static LessonStep StraightBack() => new()
    {
        Id = "straight-back",
        Title = "Back in a straight line",
        Summary = "Learn the difference between a joint motion and a straight line.",
        Text = "A Joint motion turns all joints at once. That is the easiest way for the robot, but the gripper follows a " +
               "curve. A Cart motion moves the gripper in a straight line.\n\n" +
               "Use a Joint motion to go somewhere through free space, and a Cart motion where the path matters, such as " +
               "straight down to an object.\n\n" +
               "Add a Cart motion block at the end. It has to go back to your first pose: choose it with < and >.",
        Prepare = c => Ready(c, task => task.First != null && task.Second != null, 2),
        Tasks =
        {
            LessonTask.State("Add a Cart motion block", c => Task(c).HasLine),
            LessonTask.State("Choose your first pose", c => Task(c).LineBack, c => Task(c).First?.name)
        },
        Tick = c => c.Feedback = LessonTasks.InExecution(c) ?? Emptied(c) ??
                                 (Task(c).HasLine && !Task(c).LineBack && Task(c).First != null
                                     ? $"Your first pose is called {Task(c).First.name}. The Cart motion has to be the last block."
                                     : null)
    };

    private static LessonStep Test() => new()
    {
        Id = "test",
        Title = "Test your task",
        NeedsMotion = true,
        Summary = "Test the task slowly, and see the path of the gripper.",
        Text = "Always test a new task slowly, while you can stop it by letting go. Set Speed to 20% or less.\n\n" +
               $"Choose Test, {LessonContext.EnableHint} and keep KEEP PRESSED TO TEST pressed until the task is finished. " +
               "Look at the line that the gripper draws: orange for the Joint motion, blue for the Cart motion.\n\n" +
               "Does the robot do something you did not expect? Let go, and it stops. Then click the block on the timeline, " +
               "jog the robot to a better place and press Teach here.",
        Prepare = c => Ready(c, task => task.Complete, 3),
        Tasks =
        {
            LessonTask.State($"Set Speed to {SlowSpeed * 100:0}% or less", Slow, c => $"Now {c.Jogger.speed * 100:0}%"),
            LessonTask.State("Test the whole task", c => c.Tested && c.TestedSpeed <= SlowLimit && Testable(c))
        },
        Tick = c => FollowTask(c, LessonTasks.InTestOnly(c) ??
                                  (!Testable(c)
                                      ? "This task needs two Joint motions and a Cart motion, each with a pose."
                                      : c.FinishedTest && c.TestedSpeed > SlowLimit
                                          ? $"You tested at {c.TestedSpeed * 100:0}%. Set Speed to {SlowSpeed * 100:0}% or less and test again."
                                          : null))
    };

    /// <summary>All movements are there. A pose may have been taught again, so the line may end somewhere else.</summary>
    private static bool Testable(LessonContext c)
    {
        var task = Task(c);
        return task.Taught && task.HasLine && task.JointMotions >= 2;
    }

    private static bool Slow(LessonContext c) => c.Jogger.speed <= SlowLimit;

    private static LessonStep Change() => new()
    {
        Id = "change",
        Title = "Change your task",
        NeedsMotion = true,
        Summary = "Put a Wait block between two movements, and test again.",
        Text = "A task is easy to change. Add a Wait block, for example to let the arm come to rest before the gripper " +
               "closes. Then use Earlier to put it between two movements.\n\n" +
               "After every change, test the task again.",
        Prepare = c => Ready(c, task => task.Complete, 3),
        Tasks =
        {
            LessonTask.State("Put a Wait block between two movements", c => Task(c).WaitBetween),
            LessonTask.State("Test the task again", c => c.Tested && Task(c).WaitBetween)
        },
        Tick = c => FollowTask(c, LessonTasks.InTestOnly(c))
    };

    private static LessonStep Run() => new()
    {
        Id = "run",
        Title = "Run it",
        NeedsMotion = true,
        Summary = "Run the task in EXEC, and learn what is different on the real robot.",
        Text = "In EXEC the robot works on its own. On the real FR3 you no longer hold the enabling device, so everyone " +
               "must be outside the safeguarded area first. Our tablet still asks you to hold it.\n\n" +
               $"Choose EXEC, {LessonContext.EnableHint} and press RUN YOUR TASK. To end the task early, press STOP TASK.",
        Prepare = c => Ready(c, task => task.Complete, 3),
        Tasks =
        {
            LessonTask.State("Choose EXEC", c => c.Tablet.InExecution),
            LessonTask.State("Run the task to the end", c => c.Ran && Task(c).Taught)
        },
        Tick = c => FollowTask(c, null)
    };

    private static LessonStep Challenge() => new()
    {
        Id = "challenge",
        Title = "Challenge",
        NeedsMotion = true,
        Summary = "Build, test and run a task of your own, without help.",
        Text = "Now without help. Make a new task with at least three different poses, one Cart motion and one Wait. Test " +
               "it, and then run it in EXEC.",
        Prepare = c => c.Tablet.Store != null,
        Tasks =
        {
            LessonTask.State("Build the task", Built, c => Task(c).ChallengeMissing),
            LessonTask.State("Test it", c => c.Tested && Built(c)),
            LessonTask.State("Run it to the end", c => c.Ran && Built(c))
        },
        Tick = c => FollowTask(c, Built(c) ? null : LessonTasks.InExecution(c))
    };

    private static bool Built(LessonContext c) => Task(c).ChallengeMissing == null;

    // ---------------------------------------------------------------- shared

    /// <summary>Keeps the student's own task when it is far enough for the step, else opens the example.</summary>
    private static bool Ready(LessonContext c, System.Func<TaskCheck, bool> enough, int exampleBlocks) =>
        c.Tablet.Store != null &&
        ((enough(Task(c)) && c.Tablet.Store.Task.name != LessonTasks.PracticeName) || LessonTasks.OpenExample(c, exampleBlocks));

    private static string Emptied(LessonContext c) =>
        Task(c).Empty ? "This task is empty. Open yours under TASKS, or go back to step 1." : null;

    /// <summary>Draws the path of the gripper while the task runs, and says why a run failed or does not count.</summary>
    /// <param name="advice">What the step itself wants to say; null for nothing.</param>
    private static void FollowTask(LessonContext c, string advice)
    {
        var runner = c.Tablet.Runner;
        var blocks = c.Tablet.Store.Steps;
        if (c.TaskStarted)
        {
            if (runner.Current == 0) c.Visuals.ClearPath();
            c.Count = -1;
        }

        if (!c.Tablet.TaskRunning || runner.Current >= blocks.Count)
        {
            c.Visuals.EndPath();
        }
        else
        {
            if (c.Count != runner.Current)
            {
                c.Count = runner.Current;
                if (blocks[c.Count].IsMotion) c.Visuals.StartPath(blocks[c.Count].kind == PendantStepKind.MoveLinear);
                else c.Visuals.EndPath();
            }

            c.Visuals.DrawPath();
        }

        var failed = runner.Failed >= 0 && runner.Failed < blocks.Count ? blocks[runner.Failed] : null;
        c.Feedback = c.StepDone ? null
            : failed != null
                ? failed.kind == PendantStepKind.MoveLinear
                    ? "The robot could not finish this straight line. Choose poses closer together."
                    : $"Block {runner.Failed + 1} did not work. The tablet says why."
                : Emptied(c) ??
                  ((c.FinishedTest || c.FinishedRun) && !c.Run.Whole
                      ? LessonTasks.PartOnly
                      : advice);
    }
}
