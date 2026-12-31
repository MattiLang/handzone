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
using System.Linq;
using UnityEngine;

#endregion

/// <summary>
/// Runs a hands-on lesson in a lab: opens the steps one by one, ticks off what the student does, and saves how far they
/// are on this computer. It sits on the lab's prefab and does nothing until the student chooses a lesson on the Tutorial
/// page, so the lab stays clean otherwise. Lessons run on simulated robots only.
/// </summary>
public class LessonRunner : MonoBehaviour
{
    /// <summary>The lesson the main menu asked for; taken by the next lab that opens.</summary>
    private static string _requested;
    private static int _requestedStep;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() // also without a domain reload on entering Play mode
    {
        _requested = null;
        Current = null;
    }

    /// <summary>The open lab's runner; null outside a lab with lessons.</summary>
    public static LessonRunner Current { get; private set; }

    /// <summary>True when a lesson can be opened on the robot the student works with now.</summary>
    public static bool Available => Current != null && Current.Ready;

    /// <summary>Asks for a lesson, opened at a step, in the next robot session.</summary>
    public static void Request(string lessonId, int step)
    {
        _requested = lessonId;
        _requestedStep = step;
    }

    private const float StandDistance = 0.75f; // the tablet, the card, the robot and the safety devices are in view [m]
    private const float LookAbove = 0.12f; // between the tablet and the card on top of it [m]

    private string _lessonId;
    private int _firstStep;
    private Lesson _lesson;
    private LessonContext _context;
    private LessonCard _card;
    private bool _hidden; // the student put the card away; "Show lesson" brings it back
    private bool _prepared; // the tablet has what the open step needs
    private bool[] _done; // the open step's tasks
    private int _step = -1; // the open step; Steps.Count is the closing page

    private void Awake()
    {
        _lessonId = _requested;
        _firstStep = _requestedStep;
        _requested = null;
        Current = this;
    }

    /// <summary>Opens a lesson step on the robot that is already there.</summary>
    public void GoTo(string lessonId, int step)
    {
        CleanUp();
        _lessonId = lessonId;
        _firstStep = step;
    }

    private bool Ready
    {
        get
        {
            var session = SessionClient.Instance;
            return session != null && session.RobotDescription != null && session.RobotState != null &&
                   !GhostParts.IsPhysical(session.RobotDescription);
        }
    }

    private void Update()
    {
        if (_context == null && !Begin()) return;
        if (_hidden || _step >= _lesson.Steps.Count) return;

        var step = _lesson.Steps[_step];
        _context.StepTime += Time.deltaTime;
        _context.Measure();
        if (!_prepared)
        {
            _prepared = step.Prepare == null || step.Prepare(_context);
            if (!_prepared) return;
        }

        step.Tick?.Invoke(_context);

        if (!StepDone) CheckTasks(step);
        for (var i = 0; i < step.Tasks.Count; i++)
        {
            _card.SetTask(i, _done[i], _done[i] ? null : step.Tasks[i].Progress?.Invoke(_context));
        }

        // What keeps the robot from moving comes first: a student who does not see it is stuck.
        _card.SetFeedback((step.NeedsMotion && !StepDone ? _context.WhyLocked : null) ?? _context.Feedback);
        _card.SetNext(StepDone ? "Next" : "Skip", StepDone);
    }

    private void LateUpdate() => _context?.Visuals.Follow();

    /// <summary>
    /// Ticks what is right now, and takes a tick away when it no longer is. Once everything is right at the same time,
    /// the step is done and stays so.
    /// </summary>
    private void CheckTasks(LessonStep step)
    {
        for (var i = 0; i < step.Tasks.Count; i++)
        {
            var task = step.Tasks[i];
            var done = _done[i] ? task.Keep == null || task.Keep(_context) : task.Met(_context);
            if (done == _done[i]) continue;
            _done[i] = done;
            PendantLog.Log($"lesson {_lesson.Id}: step {_step + 1} task {i + 1} {(done ? "done" : "no longer right")}");
        }

        if (!StepDone) return;
        _context.StepDone = true;
        LessonProgress.MarkDone(_lesson, _step);
    }

    private bool StepDone => _done.All(done => done);

    /// <summary>
    /// Starts the chosen lesson once the robot is known and the tablet is there. False: no lesson, not yet, or never on
    /// this robot.
    /// </summary>
    private bool Begin()
    {
        if (_lessonId == null || !Ready) return false;

        var tablet = GetComponentInChildren<PendantTablet>();
        var twin = GetComponentInChildren<RobotTwin>();
        if (tablet == null || twin == null)
        {
            Debug.LogWarning("LessonRunner: this lab has no tablet or no robot model.");
            _lessonId = null;
            return false;
        }

        // Made only now: the texts depend on whether the student uses a headset or a keyboard and mouse.
        _lesson = Lesson.Find(_lessonId);
        if (_lesson == null)
        {
            Debug.LogWarning($"LessonRunner: there is no lesson '{_lessonId}'.");
            _lessonId = null;
            return false;
        }

        _context = new LessonContext
        {
            Session = SessionClient.Instance,
            Tablet = tablet,
            Jogger = tablet.GetComponent<PendantJogger>(),
            Twin = twin,
            Devices = GetComponentInChildren<FR3SafetyDevices>(),
            Lights = GetComponentInChildren<FR3BaseLights>(),
            Visuals = new LessonVisuals(twin)
        };
        _card = new LessonCard(tablet, () => Open(_step - 1), Next, ShowContents, Hide);

        var view = tablet.GetComponent<PendantView>();
        if (view != null) view.StandInFront(StandDistance, LookAbove);
        Open(_firstStep);
        return true;
    }

    private void Next()
    {
        if (_step < _lesson.Steps.Count)
        {
            if (StepDone) LessonProgress.MarkDone(_lesson, _step); // also a step that is only for reading
            Open(_step + 1);
            return;
        }

        ShowContents();
    }

    private static void ShowContents() => MenuController.Instance.ChangeMenu(MenuName.Tutorial);

    /// <summary>Puts the card and the marks on the robot away, or brings them back at the same point.</summary>
    private void Hide(bool hide)
    {
        PendantLog.Log($"lesson {_lesson.Id}: {(hide ? "hidden" : "shown again")}");
        _hidden = hide;
        _context.Tally.Pause(); // movement in between is not part of the lesson
        _context.Visuals.SetVisible(!hide);
        _card.SetHidden(hide);
    }

    private void Open(int step)
    {
        _step = Mathf.Clamp(step, 0, _lesson.Steps.Count);
        LessonProgress.SaveLastStep(_lesson, _step);
        PendantLog.Log($"lesson {_lesson.Id}: step {_step + 1} of {_lesson.Steps.Count} opened");

        _context.Visuals.Clear();
        _context.Block = _context.FirstBlock = null; // they went with the visuals
        _context.Tally.Clear();
        _context.Feedback = null;
        _context.Flag = false;
        _context.StepTime = 0;
        _prepared = false;
        _context.Count = -1;
        _context.StepDone = false;
        _context.ForgetRuns();

        if (_step == _lesson.Steps.Count)
        {
            _done = new bool[0];
            _card.ShowPage("Lesson finished", _lesson.Title,
                _lesson.Closing + "\n\nPress Practise to put this card away and keep working with " +
                "the robot, or go back to the contents.",
                new List<string>(), new List<string> { "Practise", "Start again" },
                button =>
                {
                    if (button == 0) Hide(true);
                    else Open(0);
                }, true);
            _card.SetFeedback(null);
            _card.SetNext("Contents", true);
            return;
        }

        var opened = _lesson.Steps[_step];
        _done = new bool[opened.Tasks.Count];
        _card.ShowPage(StepNumber + opened.Title, $"Step {_step + 1} of {_lesson.Steps.Count}", opened.Text,
            opened.Tasks.Select(t => t.Text).ToList(), opened.Buttons.Select(b => b.label).ToList(),
            button => opened.Buttons[button].press(_context), _step > 0);
        opened.Enter?.Invoke(_context);
    }

    /// <summary>"2.5 " for step 5 of the lab's second lesson, as on the contents page; empty when the lab does not list it.</summary>
    private string StepNumber
    {
        get
        {
            var lab = GlobalClient.Instance != null ? GlobalClient.Instance.SelectedLab : null;
            var index = lab != null ? lab.lessons.IndexOf(_lesson.Id) : -1;
            return index < 0 ? "" : $"{index + 1}.{_step + 1} ";
        }
    }

    private void OnDestroy()
    {
        if (Current == this) Current = null;
        CleanUp();
    }

    private void CleanUp()
    {
        _card?.Destroy();
        _card = null;
        _context?.Visuals.Destroy();
        _context = null;
        _hidden = false;
    }
}
