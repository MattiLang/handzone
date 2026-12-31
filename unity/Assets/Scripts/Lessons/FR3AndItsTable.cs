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
using UnityEngine;

#endregion

/// <summary>
/// FR3 lesson: the robot and its table. The robot has no eyes, only numbers. A blue table shows the height in its
/// settings, so that a student sees when that is not the real one. Text: docs/fr3-lesson-table.md. Only the picture changes: the simulator keeps its own table height.
/// </summary>
public static class FR3AndItsTable
{
    public const string Id = "fr3-and-its-table";
    private const string TaskName = "Down to the table", Above = "Above the table", Low = "Close to the table";

    // Where the task goes down: the same place as the wooden block in Pick and place [m].
    private const double X = 0.5, Y = 0;
    private const float BoardSize = 0.3f, BoardThick = 0.04f;
    private const double BoardTop = BlockModel.TableTop + BoardThick;

    // The robot stands on a plate of 5 cm instead of 1 cm, so the table is 4 cm lower than in its settings.
    private const double LowTable = -0.05;

    // With the gripper straight down, close to the table. Calculated with the driver's robot model, for many arm positions.
    private const float Near = 0.3f, Far = 0.8f;

    private const double InReachX = 0.45, InReachY = -0.2, CornerX = 0.75, CornerY = -0.345;

    private static readonly Color BoardHit = new(0.9f, 0.15f, 0.1f, 0.8f);

    public static Lesson Create() => new(Id, "The robot and its table",
        "Well done. A robot only knows what people told it. When the table, the plate or the robot changes, measure again " +
        "before anything moves.",
        new List<LessonStep> { WhatItKnows(), FromTheBase(), OnTheTable(), Collision(), AfterCollision(),
            ThickerPlate(), Reach(),
            WrongSetting(), Remounted(), RemountedAgain() });

    /// <summary>How high the fingertips are above the robot's base [m], with the gripper pointing down.</summary>
    private static double? Fingertips(LessonContext c) =>
        c.State?.TcpPosition is { Count: >= 3 } tcp ? tcp[2] - BlockModel.FingerPastTcp : null;

    private static LessonStep WhatItKnows() => new()
    {
        Id = "what-it-knows",
        Title = "What the robot knows",
        Summary = "Compare the lab you see with the lab the robot knows.",
        Text = "You see a table and a wooden block. The robot has no eyes: it only knows numbers that people gave it.\n\n" +
               "One of those numbers is the height of the table. The blue table shows it. Here it lies exactly on the real " +
               "one, because somebody measured this lab.\n\n" +
               "Press What it knows. What is missing?",
        Enter = c =>
        {
            c.Block = c.Visuals.AddBlock(null, X, Y);
            c.Visuals.ShowKnownTable();
        },
        Tasks =
        {
            new LessonTask("Look at what the robot knows", c => c.Count >= 0),
            new LessonTask("Look at the real lab again", c => c.Flag)
        },
        Buttons =
        {
            ("What it knows", c =>
            {
                c.Count = 0;
                Show(c, false);
                c.Feedback = "No wooden block, and no people. The robot does not know that they are there.";
            }),
            ("What you see", c =>
            {
                c.Flag |= c.Count >= 0;
                Show(c, true);
                c.Feedback = c.Flag ? "The robot can hit everything that nobody told it about." : null;
            })
        }
    };

    private static void Show(LessonContext c, bool real)
    {
        c.Visuals.HideTable(!real);
        c.Block.gameObject.SetActive(real);
    }

    private static LessonStep FromTheBase() => new()
    {
        Id = "from-the-base",
        Title = "Measured from the base",
        NeedsMotion = true,
        Summary = "Find out how the robot keeps its gripper away from the table.",
        Text = "The robot measures heights from the bottom of its base: that is Z 0. In this lab the base stands on a 1 cm " +
               "plate, so the table is at Z -10 mm. With another table or plate, this number is different.\n\n" +
               "In Jog, choose Cartesian and Base, and go down along Z until the robot refuses.\n\n" +
               "Why does it stop there?",
        Enter = c =>
        {
            c.Visuals.ShowKnownTable();
            c.Visuals.Point(c.Twin.baseLink, "Base: Z 0", false, RobotFrame.ToUnity(0.09, 0.05, 0));
            c.Visuals.Point(c.Twin.baseLink, "Table: Z -10 mm", true, RobotFrame.ToUnity(0.4, -0.2, BlockModel.TableTop));
        },
        Tasks =
        {
            new LessonTask("Go down until the robot refuses", RefusedByTable,
                c => Fingertips(c) is { } z ? $"{(z - BlockModel.TableTop) * 1000:0} mm above" : null),
            new LessonTask("Choose why it stops", c => c.Flag)
        },
        Tick = c =>
        {
            if (RefusedByTable(c)) c.Count = 0;
        },
        Buttons =
        {
            ("It feels the table", c => c.Feedback = "No: the gripper does not touch the table. Look at the space under it."),
            ("The settings", c =>
            {
                c.Flag |= c.Count >= 0;
                c.Feedback = c.Flag
                    ? "Right: it calculates that the fingertips would come closer than 1 cm to the blue table."
                    : "First go down until the robot refuses.";
            }),
            ("The arm is too short", c => c.Feedback = "No: it could reach the table easily.")
        }
    };

    /// <summary>The tablet said in this step that a jog comes too close to the table.</summary>
    private static bool RefusedByTable(LessonContext c) =>
        c.Count >= 0 || c.Jogger.Message == WorkspaceLimitText.TableLimit &&
        Time.unscaledTime - c.Jogger.MessageTime < c.StepTime;

    private static LessonStep OnTheTable()
    {
        Material board = null;
        var wood = Color.white;
        return new LessonStep
        {
            Id = "on-the-table",
            Title = "Something on the table",
            NeedsMotion = true,
            Summary = "Predict what happens when a board lies on the table, and test it.",
            Text = "Somebody put a board of 4 cm on the table. Nobody changed the robot's settings: the blue table is still " +
                   "where it was.\n\n" +
                   "The task on the tablet moves the gripper down, to 2 cm above the table. What will happen?\n\n" +
                   $"Choose first. Then set Speed to 20% or less, choose Test, {LessonContext.EnableHint} and keep KEEP " +
                   "PRESSED TO TEST pressed. Watch the fingers.",
            Prepare = c => c.Tablet.OpenLessonTask(TaskName, new List<PendantPose>
                {
                    // The driver's own planner gave the joints and accepted the movement.
                    FR3PickAndPlace.Down(Above, X, Y, 0.12, 0, 0.22207, 0, -2.40113, 0, 2.6232, 0.7854),
                    FR3PickAndPlace.Down(Low, X, Y, 0.02, 0, 0.4875, 0, -2.35761, 0, 2.84511, 0.7854)
                },
                new[]
                {
                    new PendantStep { kind = PendantStepKind.MoveJoints, pose = Above },
                    new PendantStep { kind = PendantStepKind.MoveLinear, pose = Low }
                }),
            Enter = c =>
            {
                c.Visuals.ShowKnownTable();
                board = c.Visuals.AddBoard((float)X, (float)Y, BoardSize, BoardThick);
                wood = board.color;
            },
            Tasks =
            {
                new LessonTask("Choose what will happen", c => c.Count >= 0),
                new LessonTask("Test the task and watch the fingers", c => c.Tested && c.Flag)
            },
            Tick = c =>
            {
                var hit = InBoard(c);
                board.color = hit ? BoardHit : wood;
                if (c.TaskStarted) c.Flag = false;
                c.Flag |= hit && c.Tablet.TaskRunning;
                c.Feedback = c.Tested && c.Flag && c.Count >= 0
                    ? (c.Count == 1 ? "Right" : "Not quite") + ": it hits the board. A real FR3 only stops after it feels that."
                    : LessonTasks.InTestOnly(c) ?? (c.Tablet.TaskRunning ? null
                        : c.Tested && c.Flag ? "What happened? Choose the answer."
                        : (c.FinishedTest || c.FinishedRun) && !c.Run.Whole ? LessonTasks.PartOnly
                        : c.Count >= 0 ? "Now test it." : null);
            },
            Buttons =
            {
                ("Stops above it", c => Predict(c, 0)),
                ("Hits the board", c => Predict(c, 1)),
                ("Refuses to start", c => Predict(c, 2))
            }
        };
    }

    // Operating Manual 5.10 (R02216/1.3), p. 16-17 and 25; the danger to people: Product Manual (R02210/1.5.2), p. 21-22.
    private static LessonStep Collision() => new()
    {
        Id = "collision",
        Title = "When a real robot hits something",
        Summary = "Find out what the FR3 does in a collision, and why that does not make it safe.",
        Text = "This virtual robot feels nothing. A real FR3 is a cobot, with a force sensor in each joint. When it feels more " +
               "than a set limit, it stops and shows an error. In this lab the limit is 30 N, about the weight of 3 kg.\n\n" +
               "That helps, but it is not a safety function:\n\n" +
               "- It only stops after it has hit something.\n" +
               "- It can still crush a hand, or break the object or the gripper.\n" +
               "- It works less well when the weight of the tool is not set correctly.\n\n" +
               "May you hold your hand under the gripper while the robot moves?",
        Tasks = { new LessonTask("Choose the right answer", c => c.Flag) },
        Buttons =
        {
            ("Yes, it will stop", c => c.Feedback = "No: it stops only after it has hit your hand."),
            ("Only if it is slow", c => c.Feedback = "No: a slow robot can still trap your hand."),
            ("Never", c =>
            {
                c.Flag = true;
                c.Feedback = "Right: stay out of its reach. Feeling a collision is only a last help.";
            })
        }
    };

    // Freeing a person: Product Manual (R02210/1.5.2), p. 21-26. The rest is this lab's way of working.
    private static LessonStep AfterCollision() => new()
    {
        Id = "after-collision",
        Title = "What to do after a collision",
        Summary = "Know what to do first, and what is up to the instructor.",
        Text = "Is somebody trapped, or in danger? Press the emergency stop at once and call for help. The arm does not move " +
               "back by itself, and the gripper can drop what it holds. If a life is in danger, push or pull the arm away.\n\n" +
               "Is nobody in danger? Let go of the enabling device, stay away from the robot and get the instructor.\n\n" +
               "The instructor finds the cause, checks the robot for damage, clears the error and moves the arm free. " +
               "After that, the task is first tested slowly.\n\n" +
               "The gripper hit the board. Nobody is in danger, and you let go. What do you do now?",
        Enter = FR3KnowYourRobot.MarkEmergencyStop,
        Tasks = { new LessonTask("Choose what you do now", c => c.Flag) },
        Buttons =
        {
            ("Test it again", c => c.Feedback = "No: the board is still there, so it would hit it again."),
            ("Grab the board", c => c.Feedback = "No: the arm may still press on it, and can move when it comes free."),
            ("Get the instructor", c =>
            {
                c.Flag = true;
                c.Feedback = "Right: first find out why it happened. Only then may the robot move again.";
            })
        }
    };

    private static bool OpenGraspTask(LessonContext c) =>
        c.Tablet.OpenLessonTask("Grasp the block", new List<PendantPose>
            {
                // The same poses as in Pick and place.
                FR3PickAndPlace.Down(FR3PickAndPlace.AboveTheBlock, X, Y, 0.12, 0, 0.22207, 0, -2.40113, 0, 2.6232, 0.7854),
                FR3PickAndPlace.Down(FR3PickAndPlace.AtTheBlock, X, Y, 0.02, 0, 0.4875, 0, -2.35761, 0, 2.84511, 0.7854)
            },
            new[]
            {
                new PendantStep { kind = PendantStepKind.GripperOpen },
                new PendantStep { kind = PendantStepKind.MoveJoints, pose = FR3PickAndPlace.AboveTheBlock },
                new PendantStep { kind = PendantStepKind.MoveLinear, pose = FR3PickAndPlace.AtTheBlock },
                new PendantStep { kind = PendantStepKind.GripperGrasp }
            });

    private static LessonStep ThickerPlate() => new()
    {
        Id = "thicker-plate",
        Title = "The robot stands higher",
        NeedsMotion = true,
        Summary = "Predict what happens when the robot stands on a thicker plate, and test it.",
        Text = "Somebody put the robot on a plate of 5 cm instead of 1 cm. The poses are measured from the base, so they all " +
               "moved up with it. The blue table did, too: nobody changed the settings.\n\n" +
               "The task on the tablet should grasp the wooden block. It was made with the old plate. What will happen?\n\n" +
               $"Choose first. Then set Speed to 20% or less, choose Test, {LessonContext.EnableHint} and keep KEEP " +
               "PRESSED TO TEST pressed.",
        Prepare = OpenGraspTask,
        Enter = c =>
        {
            c.Visuals.ShowOtherTable((float)LowTable);
            c.Visuals.ShowKnownTable();
            c.Block = c.Visuals.AddBlock(c.Session, X, Y, 0, null, LowTable);
            c.Visuals.Point(c.Twin.baseLink, "In the settings: Z -10 mm", true, RobotFrame.ToUnity(0.65, -0.3, BlockModel.TableTop));
            c.Visuals.Point(c.Twin.baseLink, "Real table: Z -50 mm", false, RobotFrame.ToUnity(0.3, -0.3, LowTable));
        },
        Tasks =
        {
            new LessonTask("Choose what will happen", c => c.Count >= 0),
            new LessonTask("Test the task and watch the fingers", c => c.Flag)
        },
        Tick = c =>
        {
            var missed = FR3PickAndPlace.GraspFailed(c);
            if (missed && c.Run.Whole) c.Flag = true;
            c.Feedback = c.Flag && c.Count >= 0
                ? (c.Count == 1 ? "Right" : "Not quite") + ": measure again, change the setting, and teach the poses again."
                : LessonTasks.InTestOnly(c) ?? (c.Tablet.TaskRunning ? null
                    : c.Flag ? "What happened? Choose the answer."
                    : missed ? LessonTasks.PartOnly
                    : c.Tablet.Runner.Failed >= 0 ? $"Block {c.Tablet.Runner.Failed + 1} did not work. The tablet says why."
                    : c.Count >= 0 ? "Now test it." : null);
        },
        Buttons =
        {
            ("It grasps the block", c => Predict(c, 0)),
            ("It closes above it", c => Predict(c, 1)),
            ("It hits the table", c => Predict(c, 2))
        }
    };

    private static LessonStep Reach() => new()
    {
        Id = "reach",
        Title = "How far can it reach?",
        NeedsMotion = true,
        Summary = "Find out which part of the table the gripper can reach.",
        Text = "Franka says that the FR3 reaches up to 85.5 cm. But to grasp from above, the gripper has to point straight " +
               "down. Then it reaches less far, and it cannot come very close to its own base either.\n\n" +
               "Which wooden block can the robot grasp from above? Choose, and the table shows the answer: green is in " +
               "reach, orange is too close or too far.\n\n" +
               "Then check it: in Jog, choose Cartesian and Base, and move the gripper above that block.",
        Enter = c =>
        {
            foreach (var (name, x, y) in new[] { ("A", 0.2, 0.0), ("B", InReachX, InReachY), ("C", CornerX, CornerY) })
            {
                c.Visuals.AddBlock(null, x, y);
                c.Visuals.Point(c.Twin.baseLink, name, true, RobotFrame.ToUnity(x, y, BlockModel.TableTop + BlockModel.Size));
            }
        },
        Tasks =
        {
            new LessonTask("Choose the wooden block in reach", c => c.Flag),
            new LessonTask("Move the gripper above it", c => c.Flag && FromB(c) < 0.03,
                c => c.Flag && FromB(c) is { } far ? $"{far * 100:0} cm away" : null)
        },
        Buttons =
        {
            ("Block A", c => ChooseReach(c, false, "No: that is too close. The arm cannot fold up that far.")),
            ("Block B", c => ChooseReach(c, true, "Right. Now move the gripper above block B.")),
            ("Block C", c => ChooseReach(c, false, "No: that corner is too far away with the gripper straight down."))
        }
    };

    private static void ChooseReach(LessonContext c, bool right, string answer)
    {
        if (c.Count < 0) // only now, so that it does not give the answer away
        {
            c.Count = 0;
            c.Visuals.ShowReach(Near, Far);
            c.Visuals.Point(c.Twin.baseLink, "30 cm", false, RobotFrame.ToUnity(Near, 0, BlockModel.TableTop));
            c.Visuals.Point(c.Twin.baseLink, "80 cm", false, RobotFrame.ToUnity(0.752, 0.274, BlockModel.TableTop));
        }

        c.Flag |= right;
        c.Feedback = answer;
    }

    /// <summary>How far the gripper is from the place above block B, seen from above [m].</summary>
    private static double? FromB(LessonContext c) => c.State?.TcpPosition is { Count: >= 3 } tcp
        ? Vector2.Distance(new Vector2((float)tcp[0], (float)tcp[1]), new Vector2((float)InReachX, (float)InReachY))
        : null;

    // ---------------------------------------------------------------- the challenges: find out what is wrong

    private const int OnlyHeight = 0, OnlyPoses = 1, Both = 2;
    private const string Question = "What has to be corrected before this lab is ready?";
    private const float WrongTable = -0.03f; // typed into the settings; the real table is still 1 cm below the base
    private const float Moved = 0.05f; // the robot, forward on the table

    private const string RemountedStory =
        "The robot was taken off the table for cleaning, and mounted again. Nobody touched the settings or the poses.\n\n";

    // The task works, and still this lab is not ready.
    private static LessonStep WrongSetting() => new()
    {
        Id = "challenge-setting",
        Title = "Challenge 1: a wrong number",
        NeedsMotion = true,
        Summary = "Find out what a wrong table height can cause, even when the task works.",
        Text = "The robot always stops its fingertips 1 cm above the table in its settings.\n\n" +
               "Somebody made a typing mistake there: -30 mm instead of -10 mm. So the robot thinks that the table is 2 cm " +
               "lower than it really is. Here you can see through the real table, to the blue one below it.\n\n" +
               $"Set Speed to 20% or less, choose Test, {LessonContext.EnableHint} and keep KEEP PRESSED TO TEST pressed. " +
               "The task still works, because its poses did not change.\n\n" +
               "What can go wrong when somebody moves the gripper further down?",
        Prepare = OpenGraspTask,
        Enter = c =>
        {
            c.Visuals.ShowOtherTable((float)BlockModel.TableTop, 0, true);
            c.Visuals.ShowKnownTable(WrongTable);
            c.Block = c.Visuals.AddBlock(c.Session, X, Y);
            NameKnownTable(c, WrongTable);
            c.Visuals.Point(c.Twin.baseLink, "Real table: Z -10 mm", false, RobotFrame.ToUnity(0.3, -0.3, BlockModel.TableTop));
        },
        Tasks =
        {
            new LessonTask("Test the task", c => c.Count >= 0),
            new LessonTask("Choose what can go wrong", c => c.Flag)
        },
        Tick = WaitForTest,
        Buttons =
        {
            ("Nothing, it works", c => Choose(c, false, "This task does. But how low may the gripper go now? Count from the blue table.")),
            ("It stops too early", c => Choose(c, false, "No: the robot thinks there is more space below than there really is.")),
            ("It hits the table", c =>
            {
                if (c.Count >= 0 && !c.Flag)
                {
                    const float lowest = WrongTable + 0.01f; // the robot stops its fingertips 1 cm above the blue table
                    c.Visuals.ShowFingers(0.35f, -0.15f, lowest);
                    c.Visuals.Point(c.Twin.baseLink, "The robot would allow this", false, RobotFrame.ToUnity(0.35, -0.2, lowest));
                }

                Choose(c, true, "Right: look at the red fingers. The robot would only stop 1 cm inside the real table.");
            })
        }
    };

    private static LessonStep Remounted() => Challenge("challenge-height", "Challenge 2: mounted again",
        "Find out what changed when the robot was mounted again.", RemountedStory,
        c =>
        {
            c.Visuals.ShowOtherTable((float)LowTable);
            c.Visuals.ShowKnownTable();
            c.Block = c.Visuals.AddBlock(c.Session, X, Y, 0, null, LowTable);
            NameKnownTable(c, (float)BlockModel.TableTop);
        },
        Both, "Right: the table is lower than in the settings, and every pose is too high now.",
        "Then the robot knows the height. But where do the old poses end?",
        "Then the task works. But what does the robot still think about the table?", null);

    private static LessonStep RemountedAgain() => Challenge("challenge-moved", "Challenge 3: mounted once more",
        "The same story, but another mistake.", RemountedStory,
        c =>
        {
            c.Visuals.ShowOtherTable((float)BlockModel.TableTop, -Moved);
            c.Visuals.ShowKnownTable();
            c.Block = c.Visuals.AddBlock(c.Session, X - Moved, Y);
            NameKnownTable(c, (float)BlockModel.TableTop);
        },
        OnlyPoses, "Right: the height is still correct. But the robot stands 5 cm further forward, and so do all its poses.",
        "Compare the two tables from the side. Is the height wrong?", null,
        "The poses are wrong. But compare the two tables from the side: is the height wrong, too?");

    private static void NameKnownTable(LessonContext c, float height) =>
        c.Visuals.Point(c.Twin.baseLink, $"In the settings: Z {height * 1000:0} mm", true, RobotFrame.ToUnity(0.65, -0.3, height));

    /// <summary>A lab in which something is wrong: the student tests the task, looks around, and chooses what it is.</summary>
    /// <param name="hints">What the card says to each wrong choice; null for the right one.</param>
    private static LessonStep Challenge(string id, string title, string summary, string story, Action<LessonContext> show,
        int answer, string right, params string[] hints) => new()
    {
        Id = id,
        Title = title,
        NeedsMotion = true,
        Summary = summary,
        Text = story +
               $"Set Speed to 20% or less, choose Test, {LessonContext.EnableHint} and keep KEEP PRESSED TO TEST pressed. " +
               "Then walk around the table, and compare the blue table with the real one.\n\n" + Question,
        Prepare = OpenGraspTask,
        Enter = show,
        Tasks =
        {
            new LessonTask("Test the task", c => c.Count >= 0),
            new LessonTask("Choose what has to be corrected", c => c.Flag)
        },
        Tick = WaitForTest,
        Buttons =
        {
            ("Only the height", c => Choose(c, answer == OnlyHeight, hints[OnlyHeight] ?? right)),
            ("Only the poses", c => Choose(c, answer == OnlyPoses, hints[OnlyPoses] ?? right)),
            ("Both", c => Choose(c, answer == Both, hints[Both] ?? right))
        }
    };

    /// <summary>The choice only counts after a test; this says what to do until then.</summary>
    private static void WaitForTest(LessonContext c)
    {
        FR3PickAndPlace.PutBackAtStart(c);
        var missed = FR3PickAndPlace.GraspFailed(c);
        if (c.Count >= 0) return; // the answer stays on the card
        if (c.Tested || missed && c.Run.Whole)
        {
            c.Count = 0;
            c.Feedback = missed ? "Grasp held nothing. Why?" : "The task works. But what can go wrong?";
            return;
        }

        c.Feedback = LessonTasks.InTestOnly(c) ?? (c.Tablet.TaskRunning ? null
            : missed || c.FinishedTest || c.FinishedRun ? LessonTasks.PartOnly
            : c.Tablet.Runner.Failed >= 0 ? $"Block {c.Tablet.Runner.Failed + 1} did not work. The tablet says why."
            : "First test the task. Then choose.");
    }

    private static void Choose(LessonContext c, bool right, string text)
    {
        if (c.Count < 0) return; // the card asks to test the task first
        c.Flag |= right;
        c.Feedback = text;
    }

    /// <summary>The choice can change until the test shows the answer. Who tests first can still choose.</summary>
    private static void Predict(LessonContext c, int choice)
    {
        if (c.Count < 0 || !c.Tested && !c.Flag) c.Count = choice;
    }

    private static bool InBoard(LessonContext c) =>
        c.State?.TcpPosition is { Count: >= 3 } tcp && Fingertips(c) < BoardTop &&
        Mathf.Abs((float)(tcp[0] - X)) < BoardSize / 2 && Mathf.Abs((float)(tcp[1] - Y)) < BoardSize / 2;
}
