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
/// One lab a student can choose to work in: a kind of robot and its setup.
///
/// A lab names the robot model it expects (as robot:description reports it), the server
/// robots that belong to it, which main-menu choices it offers, and the prefab that holds
/// its robot, table and tools in the Session scene. Labs are data: add a lab by adding an
/// asset to the <see cref="LabCatalog"/>, not by adding code.
/// </summary>
[CreateAssetMenu(fileName = "Lab", menuName = "HANDZONe/Lab Definition")]
public class LabDefinition : ScriptableObject
{
    [Tooltip("Stable identifier, e.g. fr3 or ur. Never shown to students; never change it once used.")]
    public string id;

    [Tooltip("Name shown on the lab card, e.g. Franka Research 3 lab.")]
    public string displayName;

    [TextArea(2, 5)]
    [Tooltip("Short description shown on the lab card.")]
    public string description;

    [Tooltip("Picture shown on the lab card. Optional.")]
    public Sprite thumbnail;

    [Header("Robot")]
    [Tooltip("The model robot:description reports for this lab's robots, e.g. franka_research_3 or universal_robots_ur.")]
    public string robotModel;

    [Tooltip("Model of the simulator the server starts for each student under Virtual robot (virtual:robot), e.g. franka_research_3. Empty: Virtual robot uses the robot below, or the server's own virtual UR session.")]
    public string virtualModel;

    [Tooltip("Named server robot for Virtual robot when no Virtual model is set, e.g. a shared simulator. Empty: the server's own virtual session (the simulated UR container).")]
    public string virtualRobot;

    [Tooltip("Server robots offered under Real robot, e.g. fr3-lab. A robot is only joinable when the user has an approved booking for it.")]
    public List<string> realRobots = new();

    [Header("Main menu")]
    public bool offerVirtualRobot = true;
    public bool offerRealRobot = true;
    public bool offerTutorial;

    [Tooltip("The hands-on lessons on the Tutorial page, in order (see Lesson), e.g. fr3-know-your-robot. They run on the student's own virtual robot. Empty: the page shows the recorded UR tutorials.")]
    public List<string> lessons = new();

    public bool offerExercises;

    [Header("Scene")]
    [Tooltip("Prefab with this lab's robot, table and tools, placed in the Session scene. Empty: the robot that is part of the Session scene itself (the UR).")]
    public GameObject labPrefab;

    [Header("Safety props (training only, never safety functions)")]
    [Tooltip("Pendant motion needs the virtual enabling device in its middle position, in labs that have one " +
             "(FR3SafetyDevices), as jogging in Franka Desk needs the enabling device. On for the FR3 lab. " +
             "The virtual emergency stop works either way.")]
    public bool requireEnablingDevice;

    /// <summary>True when Virtual robot starts a simulator of <see cref="virtualModel"/> per student (virtual:robot).</summary>
    public bool UsesVirtualModel => !string.IsNullOrEmpty(virtualModel);

    /// <summary>True when the Tutorial page shows hands-on lessons instead of the recorded tutorials.</summary>
    public bool HasLessons => lessons.Count > 0 && UsesVirtualModel;

    /// <summary>True when the server's own virtual session (not a named robot) backs Virtual robot.</summary>
    public bool UsesServerVirtualSession => !UsesVirtualModel && string.IsNullOrEmpty(virtualRobot);

    /// <summary>True when this lab's robot is part of the Session scene rather than a prefab.</summary>
    public bool UsesSceneRobot => labPrefab == null;

    /// <summary>Whether a server robot belongs to this lab (as its virtual robot or one of its real robots).</summary>
    public bool HasRobot(string robotName)
    {
        if (string.IsNullOrEmpty(robotName)) return false;
        return string.Equals(virtualRobot, robotName, StringComparison.Ordinal) || realRobots.Contains(robotName);
    }

    /// <summary>Whether robot:description's model is the one this lab expects.</summary>
    public bool MatchesModel(string model) =>
        !string.IsNullOrEmpty(model) && string.Equals(robotModel, model, StringComparison.Ordinal);
}
