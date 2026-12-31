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
/// FR3 lesson 3: the gripper in a task, and what the TCP and the payload have to do with the tool. Checked against
/// Franka's Product Manual of the Franka Hand (R50010/1.2/EN: 5.1, 5.2.4, 7.2, 7.3 and 11), the FR3's Product Manual
/// (R02210/1.5.2/EN: p. 21 payload) and Operating Manual 5.10 (R02216/1.3/EN: p. 12-14). Text: docs/fr3-lesson-3.md.
/// </summary>
public static class FR3TheTool
{
    public const string Id = "fr3-the-tool";

    private const float LongerFingers = 0.05f; // than the standard ones [m]
    private const double Closed = 0.01; // the gripper is this far open at most when it holds nothing [m]

    public static Lesson Create() => new(Id, "The tool",
        "Well done, you know what the robot has to know about its tool.", new List<LessonStep>
        {
            OnTheFlange(), OpenAndClose(), Grasp(), NewTcp(), Payload(), ChooseTool()
        });

    /// <summary>The task on the timeline.</summary>
    private static TaskCheck Task(LessonContext c) => new(c.Tablet.Store.Steps, c.Tablet.Store.Find);

    private static LessonStep OnTheFlange() => new()
    {
        Id = "on-the-flange",
        Title = "What is on the flange",
        Summary = "Get to know the gripper and its fingers.",
        Text = "A robot arm can do little without a tool. The tool is mounted on the flange, and is also called the end " +
               "effector.\n\n" +
               "This robot has the Franka Hand: an electric gripper with two fingers that move together. They open up to " +
               "80 mm. The robot's working point, the TCP, lies between the fingertips.\n\n" +
               "Look at the names on the robot, then go on.",
        Enter = c =>
        {
            c.Visuals.Point(c.Visuals.Link("fr3_link8"), "Flange", false);
            c.Visuals.Point(c.Visuals.Link("fr3_hand"), "Hand", true, RobotFrame.ToUnity(0, 0, 0.04));
            c.Visuals.Point(c.Visuals.Link("fr3_leftfinger"), "Fingers", false, RobotFrame.ToUnity(0, 0.0076, 0.02));
            c.Visuals.Point(c.Twin.tcp, "TCP", true);
            c.Visuals.ShowTcp();
        }
    };

    private static LessonStep OpenAndClose() => new()
    {
        Id = "open-close",
        Title = "Open and close",
        NeedsMotion = true,
        Summary = "Use the gripper in a task.",
        Text = "The gripper is part of a task, just like a movement. An empty task is ready for you.\n\n" +
               "Add Gripper close and then Gripper open, both under APPS. Choose Test, " +
               $"{LessonContext.EnableHint} and keep KEEP PRESSED TO TEST pressed. Watch the fingers.\n\n" +
               "Never put your hand between the fingers of a real gripper, or under it. When the gripper loses power, for " +
               "example after an emergency stop, it can drop what it holds.",
        Prepare = c => c.Tablet.Store != null && (Task(c).OnlyOpensAndCloses || c.Tablet.OpenEmptyTask()),
        Tasks =
        {
            LessonTask.State("Add Gripper close and then Gripper open", c => Task(c).ClosesThenOpens),
            LessonTask.State("Test the whole task", c => c.Tested && Task(c).ClosesThenOpens, Opening)
        },
        Tick = c => c.Feedback = c.StepDone ? null
            : LessonTasks.InTestOnly(c) ??
              (c.Tablet.Runner.Failed >= 0 ? $"Block {c.Tablet.Runner.Failed + 1} did not work. The tablet says why."
                  : c.FinishedTest && !c.Run.Whole ? LessonTasks.PartOnly
                  : c.Tablet.Store.Steps.Count >= 2 && !Task(c).ClosesThenOpens
                      ? "The gripper has to close first, and then open."
                      : null)
    };

    private static string Opening(LessonContext c) =>
        c.Twin.GripperWidth is { } width ? $"{width * 1000:0} mm open" : null;

    private static LessonStep Grasp() => new()
    {
        Id = "grasp",
        Title = "Close or grasp?",
        NeedsMotion = true,
        Summary = "Find out how the robot knows that it holds something.",
        Text = "Gripper close only moves the fingers together. Grasp does more: it presses with a set force, and then " +
               "checks that there is something between the fingers.\n\n" +
               "Press + under TASKS for an empty task. Add only Grasp, and test it. There is no object here, so the robot " +
               "reports that it holds nothing, and the task stops.\n\n" +
               "That is useful: otherwise the robot would go on with an empty gripper.",
        Prepare = c => c.Tablet.Store != null,
        Tasks =
        {
            LessonTask.State("Add Grasp to an empty task", c => Task(c).OnlyGrasp),
            new LessonTask("Test it, and see what the tablet reports", HeldNothing, Opening)
        },
        Tick = c =>
        {
            if (c.TaskStarted) c.Flag = Task(c).OnlyGrasp;
            c.Feedback = c.StepDone ? "Right: there is nothing between the fingers, so the task stopped."
                : LessonTasks.InTestOnly(c) ??
                  (Task(c).OnlyBlock(PendantStepKind.GripperClose) ? "That is Gripper close. This step needs Grasp."
                      : !Task(c).Empty && !Task(c).OnlyGrasp ? "This task has other blocks. Press + under TASKS for an empty one."
                      : c.Flag && c.Tablet.Runner.Failed >= 0 && !HeldNothing(c) ? "Grasp did not work. The tablet says why."
                      : null);
        }
    };

    /// <summary>
    /// The robot carried out Grasp in this step, and ended it with the fingers together. A Grasp that never started, for
    /// example because the connection was lost, was not aborted by the robot and does not count.
    /// </summary>
    private static bool HeldNothing(LessonContext c) =>
        c.Flag && Task(c).OnlyGrasp && c.Tablet.Runner.Failed == 0 && c.Tablet.Runner.Message.Contains("aborted") &&
        c.State?.GripperWidth < Closed;

    private static LessonStep NewTcp() => new()
    {
        Id = "new-tcp",
        Title = "A new tool, a new TCP",
        Summary = "Find the TCP again after the fingers have changed.",
        Text = "The robot does not see its tool. It only knows where the TCP is because someone entered it.\n\n" +
               "Suppose the gripper gets fingers that are 5 cm longer, as shown. If you forget to change the TCP, the robot " +
               "brings the old point to the object, and the new fingertips hit the table. Where does the TCP have to be " +
               "now?\n\n" +
               "On a real robot, other fingers also need a new risk assessment before anyone uses them.",
        Tasks = { new LessonTask("Choose the new TCP: A, B or C", c => c.Flag) },
        Enter = c =>
        {
            // The fingertips of the robot model end 54.5 mm from the finger's origin and are 17.5 by 15.2 mm.
            foreach (var finger in new[] { "fr3_leftfinger", "fr3_rightfinger" })
                c.Visuals.Attach(c.Visuals.Link(finger), RobotFrame.ToUnity(0, 0.0076, 0.0545 + LongerFingers / 2),
                    RobotFrame.ToUnity(0.0175, 0.0152, LongerFingers));
            c.Visuals.Point(c.Visuals.Link("fr3_link8"), "A", false);
            c.Visuals.Point(c.Twin.tcp, "B", true);
            c.Visuals.Point(c.Twin.tcp, "C", false, RobotFrame.ToUnity(0, 0, LongerFingers));
        },
        Buttons =
        {
            ("A", c => Answer(c, false, "That is where the tool is mounted. It is only the TCP when there is no tool.")),
            ("B", c => Answer(c, false, "That was right for the short fingers.")),
            ("C", c => Answer(c, true, "Right: between the new fingertips."))
        }
    };

    private static LessonStep Payload() => new()
    {
        Id = "payload",
        Title = "What the robot carries",
        Summary = "Learn why the weight of the tool counts.",
        Text = "The robot also has to know the weight of its tool and where its centre of mass is. With wrong values, the " +
               "arm can pull to one side when you guide it by hand, and it notices a collision less well.\n\n" +
               "The FR3 carries at most 3 kg, and the tool counts. In Desk, you set all this under Settings, End effector. " +
               "For this gripper you only choose Franka Hand. When the robot picks up an object, it has to know that " +
               "weight too.\n\n" +
               "The gripper weighs about 0.7 kg. How heavy can the object be, at most?",
        Tasks = { new LessonTask("Choose the heaviest object", c => c.Flag) },
        Buttons =
        {
            ("3.7 kg", c => Answer(c, false, "The gripper does not help to carry: its weight counts too.")),
            ("3 kg", c => Answer(c, false, "That is without a tool.")),
            ("2.3 kg", c => Answer(c, true, "Right: 3 kg minus the gripper."))
        }
    };

    /// <summary>Answers a question. Once it was right, other buttons still explain, but the step stays done.</summary>
    private static void Answer(LessonContext c, bool right, string text)
    {
        c.Flag |= right;
        c.Feedback = text;
    }

    // ---------------------------------------------------------------- the challenge

    private enum Tool
    {
        Hand,
        Vacuum,
        Neither
    }

    /// <summary>An object, the right tool for it, and what the card says to each choice.</summary>
    private sealed class Item
    {
        public string Name, Hand, Vacuum, Neither;
        public Tool Right;

        public string Reply(Tool tool) => tool switch { Tool.Hand => Hand, Tool.Vacuum => Vacuum, _ => Neither };
    }

    private static readonly Item[] Items =
    {
        new()
        {
            Name = "A rough wooden block, 5 cm wide, 200 g", Right = Tool.Hand,
            Hand = "Right: it fits between the fingers.",
            Vacuum = "Suction cups leak on a rough surface.",
            Neither = "It fits between the fingers and is light enough."
        },
        new()
        {
            Name = "A glass plate of 30 by 30 cm, lying flat, 500 g", Right = Tool.Vacuum,
            Hand = "It is wider than 80 mm, and the fingers cannot get under it.",
            Vacuum = "Right: it is smooth and closed.",
            Neither = "It is smooth and light enough."
        },
        new()
        {
            Name = "A steel block, 5 cm wide, 4 kg", Right = Tool.Neither,
            Hand = "It fits, but it is too heavy for this robot.",
            Vacuum = "It is too heavy for this robot, with any tool.",
            Neither = "Right: the robot carries at most 3 kg, with its tool."
        }
    };

    private static LessonStep ChooseTool()
    {
        var step = new LessonStep
        {
            Id = "choose-tool",
            Title = "Challenge: choose the tool",
            Summary = "Choose a tool for three objects, without help.",
            Text = "A gripper with fingers is not always the best choice. A vacuum gripper holds an object with suction " +
                   "cups, and needs a smooth, closed surface.\n\n" +
                   "Which tool do you choose for each object? Look at its size, its surface and its weight. On a real " +
                   "robot, a wrong choice means that the object can fall.",
            Enter = c => c.Count = 0, // the object to choose for now
            Buttons =
            {
                ("Franka Hand", c => Choose(c, Tool.Hand)),
                ("Vacuum gripper", c => Choose(c, Tool.Vacuum)),
                ("Neither", c => Choose(c, Tool.Neither))
            }
        };
        for (var i = 0; i < Items.Length; i++)
        {
            var index = i;
            step.Tasks.Add(new LessonTask(Items[i].Name, c => c.Count > index, c => c.Count == index ? "Which tool?" : null));
        }

        return step;
    }

    private static void Choose(LessonContext c, Tool tool)
    {
        if (c.Count < 0 || c.Count >= Items.Length) return; // all chosen
        var item = Items[c.Count];
        c.Feedback = item.Reply(tool);
        if (tool == item.Right) c.Count++;
    }
}
