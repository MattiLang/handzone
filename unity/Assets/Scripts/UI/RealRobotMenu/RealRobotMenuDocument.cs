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
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.UIElements;

#endregion

/// <summary>
/// Manages the UI elements of the real robot menu document, including button interactions and session management.
/// </summary>
public class RealRobotMenuDocument : MonoBehaviour
{
    public UIDocument realRobotDocument;

    private Label _statusLabel;
    private Button _joinButton;
    private Button _backButton;
    private Button _returnButton;
    private readonly List<Button> _robotButtons = new();

    // The server's refusal when several robots have an approved session now: "... (fr3, fr3-rehearsal): choose one."
    private static readonly Regex ChooseRobot = new(@"\(([^)]*)\):\s*choose one");

    /// <summary>
    /// Called when the script instance is being loaded.
    /// Initializes the UIDocument reference.
    /// </summary>
    private void Awake()
    {
        realRobotDocument = GetComponent<UIDocument>();
    }

    /// <summary>
    /// Called when the object becomes enabled and active.
    /// Sets up button references and event listeners for UI interactions.
    /// </summary>
    private void OnEnable()
    {
        _statusLabel = realRobotDocument.rootVisualElement.Q<Label>("StatusLabel");
        _joinButton = realRobotDocument.rootVisualElement.Q<Button>("JoinButton");
        _backButton = realRobotDocument.rootVisualElement.Q<Button>("BackButton");
        _returnButton = realRobotDocument.rootVisualElement.Q<Button>("ReturnButton");

        _joinButton.clicked += OnJoinClicked;
        _backButton.clicked += OnBackClicked;
        _returnButton.clicked += OnBackClicked;
    }

    /// <summary>
    /// Called when the object becomes disabled.
    /// Unsubscribes from button click events.
    /// </summary>
    private void OnDisable()
    {
        _joinButton.clicked -= OnJoinClicked;
        _backButton.clicked -= OnBackClicked;
        _returnButton.clicked -= OnBackClicked;
    }

    /// <summary>
    /// Called before the first frame update.
    /// Subscribes to session join events.
    /// </summary>
    private void Start()
    {
        GlobalClient.Instance.OnSessionJoin += DisplayAvailability;
        GlobalClient.Instance.OnSessionJoinFailed += DisplayError;
    }

    /// <summary>
    /// Displays an error message when session joining fails.
    /// </summary>
    /// <param name="err">The error message.</param>
    private void DisplayError(string err)
    {
        if (err != null && ChooseRobot.IsMatch(err)) return; // Join shows the robot choice instead
        _statusLabel.text = err;
        Debug.LogWarning(err);
    }

    /// <summary>
    /// Displays a message indicating that a real robot is available.
    /// </summary>
    /// <param name="obj">The object representing the availability of the robot.</param>
    private void DisplayAvailability(string obj)
    {
        _statusLabel.text = "Real robot available, press Join to connect.";
    }

    private void AddRobotButton(string robotName)
    {
        var button = new Button(() => Join(robotName)) { text = $"Join {robotName}" };
        button.AddToClassList("button");
        _joinButton.parent.Insert(_joinButton.parent.IndexOf(_joinButton) + 1 + _robotButtons.Count, button);
        _robotButtons.Add(button);
    }

    private void ClearRobotButtons()
    {
        foreach (var button in _robotButtons) button.RemoveFromHierarchy();
        _robotButtons.Clear();
    }

    /// <summary>
    /// Called when the back button is clicked.
    /// Navigates back in the menu.
    /// </summary>
    private void OnBackClicked()
    {
        MenuController.Instance.GoBack();
    }

    /// <summary>
    /// Called when the join button is clicked.
    /// Requests a real session and handles the response.
    /// </summary>
    private void OnJoinClicked() => Join(null);

    /// <summary>
    /// Requests a real session (for one robot, or the server's choice when null) and loads the session scene.
    /// When the user has approved sessions for several robots, offers one button per robot.
    /// </summary>
    private async void Join(string robotName)
    {
        ClearRobotButtons();
        if (DesktopControls.RealRobotsBlocked)
        {
            _statusLabel.text = "Real robots need a headset for now. Choose Virtual Robot instead.";
            return;
        }

        _statusLabel.text = robotName == null ? "Requesting the real robot session..." : $"Requesting {robotName}...";
        var success = await GlobalClient.Instance.RequestRealSession(robotName);

        if (!success)
        {
            var error = GlobalClient.Instance.LastRealSessionError ?? "Failed to request real robot session.";
            var choice = ChooseRobot.Match(error);
            if (choice.Success)
            {
                // Only the chosen lab's robots: another lab's booking is joined from that lab.
                var lab = GlobalClient.Instance.SelectedLab;
                var names = choice.Groups[1].Value.Split(',').Select(n => n.Trim())
                    .Where(n => n.Length > 0 && (lab == null || lab.HasRobot(n))).ToList();
                if (names.Count == 0)
                {
                    _statusLabel.text = $"None of your approved sessions is for a robot in the {lab.displayName}.";
                }
                else
                {
                    _statusLabel.text = "You have approved sessions for several robots. Choose one:";
                    foreach (var name in names) AddRobotButton(name);
                }
            }
            else
            {
                _statusLabel.text = error;
            }
        }
        // The server picked a robot of another lab: that session is joined from that lab.
        else if (GlobalClient.Instance.SelectedLab is { } lab && !lab.HasRobot(GlobalClient.Instance.Session?.Robot?.Name))
        {
            _statusLabel.text = $"Your approved session is for {GlobalClient.Instance.Session?.Robot?.Name}, " +
                                $"which is not in the {lab.displayName}. Choose its lab to join it.";
        }
        // If the request was successful, load the session scene
        else
        {
            _statusLabel.text = "Joining...";
            StartCoroutine(Utility.LoadSceneCoroutine("Scenes/Session"));
            MenuController.Instance.HideMenu();
        }
    }
}