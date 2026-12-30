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

using UnityEngine;

#endregion

/// <summary>
/// Switches the planning tools of a lab: the ghost target, the waypoint path and their test panels. They are off by
/// default, so a student sees the robot and its own pendant, as in the UR lab. A lesson shows the tools it needs with
/// <see cref="Show"/>. In Play mode, HANDZONe → Show FR3 Planning Tools (developers) shows all of them with the panels,
/// until the robot session ends: every new session starts clean.
/// </summary>
public class PlanningTools : MonoBehaviour
{
    public RobotGhostTarget ghostTarget;
    public RobotPosePath posePath;
    public RobotGripperPanel gripperPanel;

    /// <summary>The tools of the loaded lab; null when it has none.</summary>
    public static PlanningTools Instance { get; private set; }

    /// <summary>Everything is shown, with the test panels; set from the Editor menu only and never saved.</summary>
    public bool Developer { get; private set; }

    private bool _target, _path;

    private void Awake()
    {
        Instance = this;
        Apply();
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    /// <summary>
    /// Shows the tools a lesson needs, without the test panels. Waypoints are placed at the ghost target, so a path
    /// always comes with the target.
    /// </summary>
    public void Show(bool target, bool path)
    {
        _target = target || path;
        _path = path;
        Apply();
    }

    public void SetDeveloper(bool on)
    {
        Developer = on;
        Apply();
    }

    /// <summary>Applies the lesson's choice, or everything while the developer switch is on.</summary>
    private void Apply()
    {
        var developer = Developer;
        if (ghostTarget != null)
        {
            ghostTarget.showDebugPanel = developer;
            ghostTarget.enabled = developer || _target;
        }

        if (posePath != null)
        {
            posePath.showDebugPanel = developer;
            posePath.enabled = developer || _path;
        }

        if (gripperPanel != null)
        {
            gripperPanel.showDebugPanel = developer;
            gripperPanel.enabled = developer;
        }
    }
}
