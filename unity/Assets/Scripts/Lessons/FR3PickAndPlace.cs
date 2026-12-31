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

#endregion

/// <summary>
/// FR3 lesson: pick and place, by finding and repairing the mistakes in ready-made tasks. Text: docs/fr3-lesson-4.md.
/// Every step opens with its own ready-made task, so a student can start anywhere. A pose name always means the same
/// place, because the student's own tasks may use these poses, too.
/// </summary>
public static class FR3PickAndPlace
{
    public const string Id = "fr3-pick-and-place";
    private const string TaskName = "Find the mistake", ReadyName = "Pick and place";
    public const string AboveTheBlock = "Above the block", AtTheBlock = "At the block";
    private const string Beside = "Beside", AboveTheSquare = "Above the square", AtTheSquare = "At the square", PutDown = "Put down";

    // The wooden block's place on the table, in front of the robot [m].
    private const double BlockX = 0.5, BlockY = 0;

    // The marked square, away from the tablet.
    private const double SquareX = 0.5, SquareY = -0.2, OnSquareWithin = 0.025;
    private const float SquareSize = 0.08f;

    private const double FarEnough = 0.15; // for the student's own place [m]
    private const double MostTilt = 0.26; // 15 degrees

    // What the first step has seen, in c.Count.
    private const int Guessed = -2, Watched = 0, Answered = 1;

    public static Lesson Create() => new(Id, "Pick and place",
        "Well done. You can build a pick-and-place task, and find out why one goes wrong. Your tasks stay in your list.",
        new List<LessonStep>
        {
            WhatGoesWrong(), ComeFromAbove(), ItFalls(), ItLandsHard(), ItLeavesTooSoon(), YourOwn(), Stack()
        });

    /// <summary>The task on the timeline.</summary>
    private static TaskCheck Task(LessonContext c) => new(c.Tablet.Store.Steps, c.Tablet.Store.Find);

    // ---------------------------------------------------------------- the ready-made tasks

    // The gripper points straight down with its TCP 2 cm above the robot's base plane, so the fingertips are 2 cm above
    // the table. The fingers open along Y. The driver's own planner gave the joints and accepted the movements.

    private static List<PendantPose> Poses() => new()
    {
        // 15 cm to the side in which the fingers open: coming from there, a finger hits the wooden block.
        Down(Beside, BlockX, BlockY - 0.15, 0.02, -0.24564, 0.52338, -0.03803, -2.28169, 0.05745, 2.80424, 0.45259),
        Down(AboveTheBlock, BlockX, BlockY, 0.12, 0, 0.22207, 0, -2.40113, 0, 2.6232, 0.7854),
        Down(AtTheBlock, BlockX, BlockY, 0.02, 0, 0.4875, 0, -2.35761, 0, 2.84511, 0.7854),
        Down(AboveTheSquare, SquareX, SquareY, 0.12, -0.26726, 0.30858, -0.10975, -2.26531, 0.06165, 2.57128, 0.36162),
        Down(AtTheSquare, SquareX, SquareY, 0.02, -0.32164, 0.55139, -0.05016, -2.22325, 0.07299, 2.77319, 0.35291),
        // The mistake of step 4: 8 cm too high.
        Down(PutDown, SquareX, SquareY, 0.1, -0.27724, 0.35407, -0.09833, -2.26322, 0.06774, 2.61471, 0.35731)
    };

    private static PendantStep Joint(string pose) => new() { kind = PendantStepKind.MoveJoints, pose = pose };
    private static PendantStep Line(string pose) => new() { kind = PendantStepKind.MoveLinear, pose = pose };
    private static PendantStep OpenGripper() => new() { kind = PendantStepKind.GripperOpen };
    private static PendantStep Grasp() => new() { kind = PendantStepKind.GripperGrasp };

    private static bool FromTheSide(LessonContext c) => OpenTask(c, TaskName,
        OpenGripper(), Joint(Beside), Line(AtTheBlock), Grasp());

    private static bool OpensTooEarly(LessonContext c) => OpenTask(c, TaskName,
        OpenGripper(), Joint(AboveTheBlock), Line(AtTheBlock), Grasp(), Line(AboveTheBlock),
        OpenGripper(), Joint(AboveTheSquare), Line(AtTheSquare), Line(AboveTheSquare));

    private static bool LetsGoTooHigh(LessonContext c) => OpenTask(c, TaskName,
        OpenGripper(), Joint(AboveTheBlock), Line(AtTheBlock), Grasp(), Line(AboveTheBlock),
        Joint(AboveTheSquare), Line(PutDown), OpenGripper(), Line(AboveTheSquare));

    private static bool LeavesAtAnAngle(LessonContext c) => OpenTask(c, TaskName,
        OpenGripper(), Joint(AboveTheBlock), Line(AtTheBlock), Grasp(), Line(AboveTheBlock),
        Joint(AboveTheSquare), Line(AtTheSquare), OpenGripper(), Line(AboveTheBlock));

    private static bool WithoutMistakes(LessonContext c) => OpenTask(c, ReadyName,
        OpenGripper(), Joint(AboveTheBlock), Line(AtTheBlock), Grasp(), Line(AboveTheBlock),
        Joint(AboveTheSquare), Line(AtTheSquare), OpenGripper(), Line(AboveTheSquare));

    private static bool OpenTask(LessonContext c, string name, params PendantStep[] blocks) =>
        c.Tablet.OpenLessonTask(name, Poses(), blocks);

    /// <summary>The student made this task, or a copy of a ready-made one.</summary>
    private static bool OwnTask(LessonContext c) => c.Tablet.Store.Task.name is not
        (TaskName or ReadyName or LessonTasks.PracticeName or LessonTasks.ExampleName);

    /// <summary>A pose with the gripper pointing straight down.</summary>
    public static PendantPose Down(string name, double x, double y, double z, params double[] q) => new()
    {
        name = name, q = new List<double>(q), tcpPosition = new List<double> { x, y, z },
        tcpOrientation = new List<double> { 1, 0, 0, 0 }
    };

    // ---------------------------------------------------------------- the steps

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
        Prepare = FromTheSide,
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

    private static LessonStep ComeFromAbove() => new()
    {
        Id = "from-above",
        Title = "Come from above",
        NeedsMotion = true,
        Summary = "Repair the first mistake with a new pose.",
        Text = "The gripper has to come from above, with a finger on each side of the wooden block.\n\n" +
               "Click the block that goes to Beside. In Jog, choose Cartesian and Base, move the gripper to about 10 cm " +
               "straight above the wooden block, and press Teach here. Then test again.\n\n" +
               "Each time the task starts at the first block, the wooden block is put back. On a real robot you do that " +
               "yourself, while the robot stands still.",
        Prepare = FromTheSide,
        Tasks =
        {
            LessonTask.State("Teach a pose above the wooden block", c => Task(c).ComesFromAbove(BlockX, BlockY),
                c => c.State?.TcpPosition is { Count: >= 3 } tcp
                    ? TaskCheck.WayAbove(tcp, BlockX, BlockY) ?? "press Teach here" : null),
            LessonTask.State("Test the task: the robot holds the wooden block", c => c.Tested && c.Block.Held)
        },
        Enter = ShowBlock,
        Tick = c =>
        {
            PutBackAtStart(c);
            c.Feedback = c.StepDone ? "Right: the robot holds the wooden block."
                : LessonTasks.InTestOnly(c) ?? Problem(c) ??
                  (!Task(c).GraspsAt(BlockX, BlockY)
                      ? "The task no longer goes to the wooden block before Grasp. Press Start again."
                      : null);
        },
        Buttons = { ("Start again", c => StartAgain(c, FromTheSide)) }
    };

    private static LessonStep ItFalls() => Repair("it-falls", "It falls", "Find the block that is in the wrong place.",
        "Now the task goes on: the robot should bring the wooden block to the marked square. Test it, and watch where it " +
        "goes wrong.\n\n" +
        "All the blocks you need are there, but one is in the wrong place. Click it, and move it with Earlier or " +
        "Later.\n\n" +
        "On a real robot, a falling object can hurt someone. Never put your hands or feet under it.",
        OpensTooEarly,
        LessonTask.State("Repair the order", c => Task(c).LetsGoAt(SquareX, SquareY, OnSquareWithin)),
        "Test it again: the wooden block reaches the square",
        "Right: now the gripper opens at the square.",
        "When does the gripper open?", "Gripper open has to come after At the square.");

    private static LessonStep ItLandsHard() => Repair("it-lands-hard", "It lands hard", "Find the pose that is too high.",
        "The order is right now, but the wooden block drops onto the square. In a real lab it could break, or roll off " +
        "the table.\n\n" +
        "Find the pose that is too high. Move the robot there, go straight down along Z, and teach it again.\n\n" +
        "How low is right? The wooden block stood on this table when it was grasped, so let it go at the same height.\n\n" +
        "The table's height is in this robot's settings, so the gripper cannot hit it. But the robot does not know what " +
        "it holds: the wooden block still can.",
        LetsGoTooHigh,
        LessonTask.State("Teach the pose lower", c => Task(c).LetsGoAt(SquareX, SquareY, OnSquareWithin),
            c => c.State?.TcpPosition is { Count: >= 3 } tcp
                ? TaskCheck.WayDown(tcp, SquareX, SquareY) ?? "press Teach here" : null),
        "Test it again: the wooden block is put down gently",
        "Right: the wooden block stands on the table before the gripper opens.",
        "Look at the space under the wooden block when the gripper opens.",
        "Click Put down, jog down along Z until it shows about 20 mm, and press Teach here.");

    private static LessonStep ItLeavesTooSoon() => Repair("it-leaves-too-soon", "It leaves too soon",
        "Add the movement that is missing.",
        "Almost there. The wooden block is put down well, but look at what happens after that.\n\n" +
        "One movement is missing. Click the block after which it has to come, and add it under APPS: a new block is " +
        "placed after the one you clicked. Choose a pose that you already have with < and >.",
        LeavesAtAnAngle,
        LessonTask.State("Add the missing movement",
            c => Task(c).LetsGoAt(SquareX, SquareY, OnSquareWithin) && Task(c).LeavesUpwards),
        "Test it again: the wooden block stays on the square",
        "Right: straight up first, until the fingers are clear.",
        "Which way does the gripper leave?", "Click Gripper open, add a Cart motion, and choose Above the square.");

    /// <summary>A step with one mistake: watch it, repair it, and test it again.</summary>
    private static LessonStep Repair(string id, string title, string summary, string text, Func<LessonContext, bool> open,
        LessonTask repair, string test, string praise, params string[] hints) => new()
    {
        Id = id,
        Title = title,
        NeedsMotion = true,
        Summary = summary,
        Text = text,
        Prepare = open,
        Tasks =
        {
            // Also ticked by a student who repairs it first: then there is nothing left to see.
            new LessonTask("Test the task and watch it go wrong",
                c => c.Run.Whole && (c.FinishedTest || c.Block.Fell || c.Block.TakenAlong)),
            repair,
            new LessonTask(test, c => c.Tested && OnSquare(c), null, c => c.Tested)
        },
        Enter = c =>
        {
            ShowBlock(c);
            c.Visuals.Square("Square", SquareX, SquareY, SquareSize);
        },
        Tick = c =>
        {
            PutBackAtStart(c);
            if (c.TaskStarted) c.Flag = false; // the hint was read
            c.Feedback = c.StepDone ? praise
                : LessonTasks.InTestOnly(c) ?? (c.Flag ? hints[c.Count] : null) ?? Problem(c) ??
                  (c.FinishedTest && c.Block.PutDownWell && !OnSquare(c) ? "The wooden block is not on the square." : null);
        },
        Buttons =
        {
            ("Hint", c =>
            {
                c.Count = c.Flag || c.Count < 0 ? Math.Min(c.Count + 1, hints.Length - 1) : c.Count;
                c.Flag = true;
            }),
            ("Start again", c => StartAgain(c, open))
        }
    };

    private static LessonStep YourOwn() => new()
    {
        Id = "your-own",
        Title = "Now your own",
        NeedsMotion = true,
        Summary = "Build your own task, and choose where the wooden block goes.",
        Text = "Now build a task yourself. Bring the wooden block to a place you choose, at least 15 cm from the start.\n\n" +
               "Use a Joint motion to go somewhere, and a Cart motion to go straight down or up. Every motion needs a pose: " +
               "press Teach here, or choose a saved pose with < and >. Under Teach, press ... to give a pose a clear name.\n\n" +
               "Grasp ends when the gripper is done, so it needs no Wait after it. A short Wait before it lets the arm come " +
               "to rest first.\n\n" +
               "Test slowly, then run it in EXEC. On a real FR3, everyone must be outside the safeguarded area first, and " +
               "the robot has to know the weight of what it holds.",
        Prepare = c => c.Tablet.Store != null &&
                       (OwnTask(c) && (Task(c).Empty || Task(c).Has(PendantStepKind.GripperGrasp)) ||
                        c.Tablet.OpenEmptyTask()),
        Tasks =
        {
            new LessonTask("Test your task: the wooden block stands somewhere else", c => c.Tested && Moved(c),
                c => Task(c).WithoutPose is > 0 and var block ? $"block {block}: no pose"
                    : c.FinishedTest && c.Block.PutDownWell ? $"{c.Block.FromStart * 100:0} cm away" : null, c => c.Tested),
            new LessonTask("Run it in EXEC to the end", c => c.Ran && Moved(c), null, c => c.Ran)
        },
        Enter = ShowBlock,
        Tick = c =>
        {
            PutBackAtStart(c);
            if ((c.Tested || c.Ran) && Moved(c)) c.Placed = new[] { c.Block.Position[0], c.Block.Position[1], c.Block.Yaw };
            c.Feedback = c.StepDone ? "Well done: this is your own pick-and-place task."
                : (c.Tested ? null : LessonTasks.InTestOnly(c)) ?? Problem(c) ??
                  ((c.FinishedTest || c.FinishedRun) && c.Block.PutDownWell && !Moved(c)
                      ? "The wooden block has to go at least 15 cm away from the start."
                      : null);
        }
    };

    private static LessonStep Stack() => new()
    {
        Id = "stack",
        Title = "Challenge: stack them",
        NeedsMotion = true,
        Summary = "Put a second wooden block on the first, without help.",
        Text = "The first wooden block stays where you put it, and there is a new one at the start. Put it on top of the " +
               "first one.\n\n" +
               "The robot does not know how high the first one is. You can work out the right height, because your task always " +
               "grasps the wooden block at the same point. Let go within 3 mm of that height, above the middle.\n\n" +
               "What if you do not know where an object is held? Then a robot can move down slowly until it feels contact, " +
               "or measure with a camera. This tablet has no block for that.\n\n" +
               "Make a copy of your task with Clone, so that you keep the old one. No help this time.",
        // The first wooden block stands where this task puts it, also for a student who starts here.
        Prepare = c => c.Tablet.Store != null && (c.Placed != null && OwnTask(c) || WithoutMistakes(c)),
        Tasks =
        {
            new LessonTask("Test it: the second wooden block stands on the first", c => c.Tested && Stacked(c), null,
                c => c.Tested),
            new LessonTask("Run it in EXEC to the end", c => c.Ran && Stacked(c), null, c => c.Ran)
        },
        Enter = c =>
        {
            if (c.Placed != null && !OwnTask(c)) c.Placed = null; // the ready-made task is opened, for the square
            var place = c.Placed ?? new[] { SquareX, SquareY, 0 };
            c.FirstBlock = c.Visuals.AddBlock(null, place[0], place[1], place[2]);
            c.Block = c.Visuals.AddBlock(c.Session, BlockX, BlockY, 0, c.FirstBlock);
            c.Visuals.Point(c.Block.transform, "Second block", true);
            c.Visuals.Point(c.FirstBlock.transform, "First block", false);
        },
        Tick = c =>
        {
            PutBackAtStart(c);
            c.Feedback = c.StepDone ? "Well done. The gripper held both the same way, so it lets go one block higher: 5 cm."
                : (c.Tested ? null : LessonTasks.InTestOnly(c)) ??
                  (c.Block.PressedDown ? $"The gripper went {TooLow(c)} mm too low. On a real robot, that would be a collision." : null) ??
                  WrongStack(c) ?? Problem(c) ??
                  ((c.FinishedTest || c.FinishedRun) && !Stacked(c)
                      ? "The second wooden block does not stand on the first one."
                      : null);
        }
    };

    private const double Stays = 0.005; // the first wooden block may move this much [m]

    private static bool Stacked(LessonContext c) => c.Block.OnTop && c.FirstBlock.FromStart <= Stays;

    /// <summary>Why the second wooden block does not count as stacked, in millimetres; null when nothing is wrong yet.</summary>
    private static string WrongStack(LessonContext c)
    {
        if (c.Tablet.TaskRunning) return null;
        if (c.FirstBlock.FromStart > Stays) return "The gripper moved the first wooden block. It has to stay where it was.";
        if (c.Block.Beside > BlockModel.Middle)
            return $"It was let go {Millimetres(c.Block.Beside)} mm from the middle of the first one. Up to 10 mm is fine.";
        return c.Block.TooHigh > BlockModel.Exact
            ? $"It was let go {Millimetres(c.Block.TooHigh)} mm too high, and fell. Up to 3 mm is fine."
            : null;
    }

    // ---------------------------------------------------------------- what happened to the wooden block

    private static void ShowBlock(LessonContext c)
    {
        c.Block = c.Visuals.AddBlock(c.Session, BlockX, BlockY);
        c.Visuals.Point(c.Block.transform, "Wooden block", true);
    }

    /// <summary>The wooden blocks go back each time a task starts at its first block.</summary>
    public static void PutBackAtStart(LessonContext c)
    {
        if (!c.TaskStarted || c.Tablet.Runner.Current != 0) return;
        c.Block.PutBack();
        if (c.FirstBlock != null) c.FirstBlock.PutBack();
    }

    /// <summary>Puts the step's ready-made task back on the timeline. Not while it runs.</summary>
    private static void StartAgain(LessonContext c, Func<LessonContext, bool> open)
    {
        if (!open(c)) return;
        c.Block.PutBack();
        c.Flag = false;
    }

    private static bool OnSquare(LessonContext c) => c.Block.PutDownWell &&
        TaskCheck.Distance(c.Block.Position, new[] { SquareX, SquareY, c.Block.Position[2] }) <= OnSquareWithin;

    private static bool Moved(LessonContext c) => c.Block.PutDownWell && c.Block.FromStart >= FarEnough;

    /// <summary>What went wrong in the last run, or is about to; null when there is nothing to say.</summary>
    private static string Problem(LessonContext c)
    {
        if (c.Tablet.TaskRunning) return null; // watch the robot
        if (c.State?.TcpOrientation is { Count: 4 } o && TaskCheck.Tilt(o) > MostTilt)
            return "The gripper does not point straight down. Turn it back with Rx and Ry.";
        if (Task(c).Has(PendantStepKind.GripperClose) && !Task(c).Has(PendantStepKind.GripperGrasp))
            return "Gripper close does not check whether it holds something. Use Grasp.";
        if (Task(c).WithoutPose is > 0 and var block)
            return $"Block {block} has no pose yet. Click it, then press Teach here or choose a pose with < and >.";
        if (GraspFailed(c))
            return c.Block.Pushed ? "The gripper pushed the wooden block away. Come from straight above."
                : "Grasp held nothing: the wooden block was not between the fingers.";
        if (c.Tablet.Runner.Failed >= 0)
            return $"Block {c.Tablet.Runner.Failed + 1} did not work. The tablet says why.";
        if (c.Block.Fell) return $"The wooden block fell {Millimetres(c.Block.TooHigh)} mm when the gripper opened.";
        if (c.Block.LetGoTilted) return "The gripper let go at an angle. It has to point straight down.";
        if (c.Block.TakenAlong) return "The gripper took the wooden block along when it left.";
        if (c.Block.PressedDown) return $"The gripper went {TooLow(c)} mm too low, and pushed the wooden block into the table.";
        return (c.FinishedTest || c.FinishedRun) && !c.Run.Whole ? LessonTasks.PartOnly : null;
    }

    /// <summary>In whole millimetres.</summary>
    private static int TooLow(LessonContext c) => Millimetres(c.Block.TooLow);

    /// <summary>Rounded up, so that a value just over a limit does not read as the limit itself.</summary>
    private static int Millimetres(double metres) => (int)Math.Ceiling(metres * 1000 - 0.05);

    public static bool GraspFailed(LessonContext c)
    {
        var (failed, blocks) = (c.Tablet.Runner.Failed, c.Tablet.Store.Steps);
        return failed >= 0 && failed < blocks.Count && blocks[failed].kind == PendantStepKind.GripperGrasp;
    }

    private static bool MissedAfterPush(LessonContext c) => GraspFailed(c) && c.Block.Pushed;
}
