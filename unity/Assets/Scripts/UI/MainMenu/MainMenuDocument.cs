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
using UnityEngine.UIElements;

#endregion

/// <summary>
/// Manages the UI elements of the main menu, including button interactions and menu navigation.
/// The student first chooses a lab (see <see cref="LabCatalog"/>); the menu then only offers that lab's choices.
/// </summary>
public class MainMenuDocument : MonoBehaviour
{
    public UIDocument mainmenuDocument;

    [Tooltip("The labs the student can choose from. With one lab, it is chosen without asking.")]
    public LabCatalog labCatalog;

    private Label _title;
    private VisualElement _labPanel;
    private VisualElement _labList;
    private VisualElement _menuPanel;
    private Label _trainingLabel;
    private VisualElement _trainingButtons;
    private Label _statusLabel;

    private Button _tutorialButton;
    private Button _exercisesButton;
    private Button _virtualRobotButton;
    private Button _realRobotButton;
    private Button _changeLabButton;
    private Button _optionsButton;
    private Button _quitButton;
    private Button _logoutButton;
    private Button _leaveButton;
    private Button _closeButton;
    private VisualElement _sandboxLabel;
    private VisualElement _sandboxButtons;

    private bool _joining;

    /// <summary>
    /// Called when the script instance is being loaded.
    /// Initializes the main menu document.
    /// </summary>
    private void Awake()
    {
        mainmenuDocument = GetComponent<UIDocument>();
    }

    /// <summary>
    /// Called when the object becomes enabled and active.
    /// Sets up button references and event listeners.
    /// </summary>
    private void OnEnable()
    {
        var root = mainmenuDocument.rootVisualElement;
        _title = root.Q<Label>("Title");
        _labPanel = root.Q<VisualElement>("LabPanel");
        _labList = root.Q<VisualElement>("LabList");
        _menuPanel = root.Q<VisualElement>("MenuPanel");
        _trainingLabel = root.Q<Label>("Education");
        _trainingButtons = root.Q<VisualElement>("TrainingButtons");
        _statusLabel = root.Q<Label>("StatusLabel");

        _tutorialButton = root.Q<Button>("TutorialButton");
        _exercisesButton = root.Q<Button>("ExercisesButton");
        _virtualRobotButton = root.Q<Button>("VirtualRobotButton");
        _realRobotButton = root.Q<Button>("RealRobotButton");
        _changeLabButton = root.Q<Button>("ChangeLabButton");
        _optionsButton = root.Q<Button>("OptionsButton");
        _quitButton = root.Q<Button>("QuitButton");
        _logoutButton = root.Q<Button>("LogoutButton");
        _leaveButton = root.Q<Button>("LeaveButton");
        _closeButton = root.Q<Button>("CloseButton");
        _sandboxLabel = root.Q<VisualElement>("SandboxSession");
        _sandboxButtons = root.Q<VisualElement>("SandboxButtons");

        if (_tutorialButton == null || _exercisesButton == null || _virtualRobotButton == null ||
            _realRobotButton == null || _optionsButton == null || _quitButton == null ||
            _title == null || _labPanel == null || _labList == null || _menuPanel == null ||
            _trainingLabel == null || _trainingButtons == null || _statusLabel == null || _changeLabButton == null)
        {
            Debug.LogError("MainMenuDocument: One or more UI elements are not found.");
            return;
        }

        // Disable buttons, until they are implemented
        _exercisesButton.SetEnabled(false);
        _exercisesButton.focusable = false;
        _optionsButton.SetEnabled(false);
        _optionsButton.focusable = false;

        // OnEnable runs each time the menu is shown: subscribe once per showing, unsubscribe in OnDisable.
        _tutorialButton.clicked += OnTutorialButtonClicked;
        _exercisesButton.clicked += OnExercisesButtonClicked;
        _virtualRobotButton.clicked += OnVirtualRobotButtonClicked;
        _realRobotButton.clicked += OnRealRobotButtonClicked;
        _changeLabButton.clicked += OnChangeLabButtonClicked;
        _quitButton.clicked += OnQuitButtonClicked;
        _logoutButton.clicked += OnLogoutButtonClicked;
        _leaveButton.clicked += OnLeaveButtonClicked;
        _closeButton.clicked += OnCloseButtonClicked;

        Refresh();
    }

    private void OnDisable()
    {
        if (_tutorialButton == null) return;
        _tutorialButton.clicked -= OnTutorialButtonClicked;
        _exercisesButton.clicked -= OnExercisesButtonClicked;
        _virtualRobotButton.clicked -= OnVirtualRobotButtonClicked;
        _realRobotButton.clicked -= OnRealRobotButtonClicked;
        if (_changeLabButton != null) _changeLabButton.clicked -= OnChangeLabButtonClicked;
        _quitButton.clicked -= OnQuitButtonClicked;
        _logoutButton.clicked -= OnLogoutButtonClicked;
        _leaveButton.clicked -= OnLeaveButtonClicked;
        _closeButton.clicked -= OnCloseButtonClicked;
    }

    private List<LabDefinition> Labs => labCatalog != null ? labCatalog.Labs.ToList() : new List<LabDefinition>();

    /// <summary>Shows the lab choice when no lab is chosen yet, else the chosen lab's menu.</summary>
    private void Refresh()
    {
        if (_labPanel == null) return;

        var client = GlobalClient.Instance;
        var labs = Labs;
        if (client != null && client.SelectedLab == null && labs.Count == 1) client.SelectLab(labs[0]);
        var lab = client != null ? client.SelectedLab : null;

        if (labCatalog == null)
            Debug.LogWarning("MainMenuDocument: no lab catalog set; showing every choice.");

        var choosing = labCatalog != null && lab == null;
        _labPanel.style.display = choosing ? DisplayStyle.Flex : DisplayStyle.None;
        _menuPanel.style.display = choosing ? DisplayStyle.None : DisplayStyle.Flex;
        _changeLabButton.style.display = !choosing && labs.Count > 1 ? DisplayStyle.Flex : DisplayStyle.None;
        _title.text = choosing ? "Choose a lab" : lab != null ? lab.displayName : "Main Menu";
        SetStatus(null);

        // During a robot session the menu only offers to go on, its lab's lessons, to leave the robot or to quit.
        var session = client != null ? client.Session : null;
        Show(_leaveButton, session != null);
        Show(_closeButton, session != null);
        Show(_logoutButton, session == null);
        Show(_sandboxLabel, session == null);
        Show(_sandboxButtons, session == null);
        if (session != null)
        {
            _labPanel.style.display = DisplayStyle.None;
            _menuPanel.style.display = DisplayStyle.Flex;
            Show(_changeLabButton, false);
            var lessons = lab != null && lab.HasLessons && LessonRunner.Available;
            Show(_trainingLabel, lessons);
            Show(_trainingButtons, lessons);
            Show(_tutorialButton, lessons);
            Show(_exercisesButton, false);
            SetStatus($"You are working with {session.Robot?.Name}.");
            return;
        }

        if (choosing)
        {
            BuildLabList(labs);
            return;
        }

        var tutorial = lab == null || lab.offerTutorial;
        var exercises = lab == null || lab.offerExercises;
        Show(_tutorialButton, tutorial);
        Show(_exercisesButton, exercises);
        Show(_trainingLabel, tutorial || exercises);
        Show(_trainingButtons, tutorial || exercises);
        Show(_virtualRobotButton, lab == null || lab.offerVirtualRobot);
        Show(_realRobotButton, lab == null || lab.offerRealRobot);
    }

    private void BuildLabList(List<LabDefinition> labs)
    {
        _labList.Clear();
        foreach (var lab in labs)
        {
            var chosen = lab;
            var button = new Button(() => OnLabChosen(chosen)) { text = lab.displayName, tooltip = lab.description };
            button.AddToClassList("button");
            button.AddToClassList("button-secondary");
            _labList.Add(button);

            if (string.IsNullOrEmpty(lab.description)) continue;
            var description = new Label(lab.description);
            description.AddToClassList("text");
            description.style.fontSize = 24;
            description.style.whiteSpace = WhiteSpace.Normal;
            description.style.color = new Color(126 / 255f, 126 / 255f, 126 / 255f);
            description.style.marginLeft = 8;
            description.style.marginRight = 14;
            description.style.marginBottom = 14;
            _labList.Add(description);
        }
    }

    private static void Show(VisualElement element, bool visible)
    {
        element.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
    }

    private void SetStatus(string text)
    {
        _statusLabel.text = text ?? "";
        Show(_statusLabel, !string.IsNullOrEmpty(text));
    }

    private void OnLabChosen(LabDefinition lab)
    {
        GlobalClient.Instance.SelectLab(lab);
        Refresh();
    }

    private void OnChangeLabButtonClicked()
    {
        GlobalClient.Instance.SelectLab(null);
        Refresh();
    }

    private void OnLogoutButtonClicked()
    {
        GlobalClient.Instance.Logout();
    }

    private void OnLeaveButtonClicked()
    {
        MenuController.Instance.LeaveSession();
    }

    private void OnCloseButtonClicked()
    {
        MenuController.Instance.HideMenu();
    }

    /// <summary>
    /// Handles the click event for the quit button.
    /// </summary>
    private void OnQuitButtonClicked()
    {
        MenuController.Instance.QuitGame();
    }

    /// <summary>
    /// Handles the click event for the real robot button.
    /// </summary>
    private void OnRealRobotButtonClicked()
    {
        MenuController.Instance.ChangeMenu(MenuName.RealRobot);
    }

    /// <summary>
    /// Handles the click event for the virtual robot button: the session menu (join a classmate's simulator, or
    /// Create one of your own) for the UR and for labs with a Virtual model; a lab with only a named robot joins it.
    /// </summary>
    private void OnVirtualRobotButtonClicked()
    {
        var lab = GlobalClient.Instance != null ? GlobalClient.Instance.SelectedLab : null;
        // The session menu (join a classmate, or Create your own simulator), as for the UR.
        if (lab == null || lab.UsesServerVirtualSession || lab.UsesVirtualModel)
            MenuController.Instance.ChangeMenu(MenuName.VirtualRobot);
        else
            JoinLabVirtualRobot(lab);
    }

    private async void JoinLabVirtualRobot(LabDefinition lab)
    {
        if (_joining) return;
        _joining = true;
        SetStatus($"Requesting {lab.virtualRobot}...");
        var success = await GlobalClient.Instance.RequestRealSession(lab.virtualRobot);
        _joining = false;

        if (!success)
        {
            SetStatus(GlobalClient.Instance.LastRealSessionError ?? $"Could not join {lab.virtualRobot}.");
            return;
        }

        SetStatus("Joining...");
        StartCoroutine(Utility.LoadSceneCoroutine("Scenes/Session"));
        MenuController.Instance.HideMenu();
    }

    /// <summary>
    /// Handles the click event for the exercises button.
    /// </summary>
    private void OnExercisesButtonClicked()
    {
        MenuController.Instance.ChangeMenu(MenuName.Exercises);
    }

    /// <summary>
    /// Handles the click event for the tutorial button.
    /// </summary>
    private void OnTutorialButtonClicked()
    {
        MenuController.Instance.ChangeMenu(MenuName.Tutorial);
    }
}
