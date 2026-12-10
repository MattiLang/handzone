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
using Schema.Socket.Robot;
using UnityEngine;

#endregion

/// <summary>
/// Puts the joined session's lab into the Session scene.
///
/// The lab comes from the robot the session was joined on (GlobalClient.Session.Robot.Name),
/// looked up in the <see cref="LabCatalog"/>, else from the lab chosen in the main menu
/// (GlobalClient.SelectedLab). A lab with a prefab is placed at the anchor and
/// the scene's own robot (the UR and its props, listed in <see cref="sceneRobotObjects"/>) is
/// switched off. A lab without a prefab keeps the scene's robot. When neither gives a lab
/// (e.g. joined by address), the lab is chosen once robot:description gives the model.
/// When robot:description reports a different model than the lab expects, that is logged as an
/// error and raised as <see cref="OnModelMismatch"/>: the wrong twin must never look right.
/// </summary>
[DefaultExecutionOrder(-100)] // Before the scene's robots wake up, so the UR is off before it starts.
public class LabLoader : MonoBehaviour
{
    [Tooltip("The labs that can be loaded.")]
    public LabCatalog catalog;

    [Tooltip("Where a lab prefab is placed. Empty: this object's transform.")]
    public Transform anchor;

    [Tooltip("The scene's own robot and its props (the UR lab): switched off when a lab brings its own prefab.")]
    public List<GameObject> sceneRobotObjects = new();

    /// <summary>The lab in use; null until it is known.</summary>
    public LabDefinition CurrentLab { get; private set; }

    /// <summary>The placed lab prefab instance; null for a lab that uses the scene's robot.</summary>
    public GameObject LabInstance { get; private set; }

    /// <summary>Raised once the lab is known and in place.</summary>
    public event Action<LabDefinition> OnLabLoaded;

    /// <summary>Raised when robot:description reports another model than the lab expects (lab, reported model).</summary>
    public event Action<LabDefinition, string> OnModelMismatch;

    public static LabLoader Instance { get; private set; }

    private SessionClient _session;

    private void Awake()
    {
        Instance = this;
        if (catalog == null)
        {
            Debug.LogError("LabLoader: no LabCatalog set; the scene stays as it is.", this);
            return;
        }

        var client = GlobalClient.Instance;
        var robotName = client != null ? client.Session?.Robot?.Name : null;
        // The robot decides; the lab chosen in the menu covers robots the catalog does not name
        // (e.g. the server's own virtual UR sessions, whose names are generated).
        var lab = catalog.FindByRobot(robotName) ?? (client != null ? client.SelectedLab : null);
        if (lab != null) Load(lab);
        else Debug.Log($"LabLoader: robot '{robotName}' is not in the lab catalog; waiting for robot:description.");
    }

    private void Start()
    {
        _session = SessionClient.Instance;
        if (_session == null) return;
        _session.OnRobotDescription += HandleDescription;
        if (_session.RobotDescription != null) HandleDescription(_session.RobotDescription);
    }

    private void OnDestroy()
    {
        if (_session != null) _session.OnRobotDescription -= HandleDescription;
        if (Instance == this) Instance = null;
    }

    private void HandleDescription(RobotDescriptionOut description)
    {
        if (catalog == null || description == null) return;

        if (CurrentLab == null)
        {
            var lab = catalog.FindByModel(description.Model);
            if (lab != null) Load(lab);
            else Debug.LogWarning($"LabLoader: no lab for robot model '{description.Model}'; the scene stays as it is.");
            return;
        }

        if (!CurrentLab.MatchesModel(description.Model))
        {
            Debug.LogError($"LabLoader: lab '{CurrentLab.id}' expects model '{CurrentLab.robotModel}' " +
                           $"but the robot reports '{description.Model}'. Check the lab catalog.", this);
            OnModelMismatch?.Invoke(CurrentLab, description.Model);
        }
    }

    private void Load(LabDefinition lab)
    {
        CurrentLab = lab;

        if (!lab.UsesSceneRobot)
        {
            foreach (var go in sceneRobotObjects)
                if (go != null) go.SetActive(false);

            var parent = anchor != null ? anchor : transform;
            LabInstance = Instantiate(lab.labPrefab, parent, false);
            LabInstance.name = lab.labPrefab.name;
        }

        Debug.Log($"LabLoader: loaded lab '{lab.id}' ({lab.displayName}).");
        OnLabLoaded?.Invoke(lab);
    }
}
