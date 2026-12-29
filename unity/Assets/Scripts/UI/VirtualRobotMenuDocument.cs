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
using Schema.Socket.Index;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Button = UnityEngine.UIElements.Button;

#endregion

public class VirtualRobotMenuDocument : MonoBehaviour
{
    public UIDocument virtualRobotDocument;

    private ScrollView _sessionsGroupScrollView;
    private Label _statusLabel;
    private Button _joinButton;
    private Button _createButton;
    private Button _backButton;
    private Button _returnButton;
    private List<VisualElement> _sessionButtons = new();
    private string _selectionSessionAddress;
    private bool _creating;

    private void Awake()
    {
        virtualRobotDocument = GetComponent<UIDocument>();
    }

    private void OnEnable()
    {
        _sessionsGroupScrollView = virtualRobotDocument.rootVisualElement.Q<ScrollView>("SessionsGroupScrollView");
        _statusLabel = virtualRobotDocument.rootVisualElement.Q<Label>("ShortDescription");
        if (!_creating) ShowStatus(null);
        _joinButton = virtualRobotDocument.rootVisualElement.Q<Button>("JoinButton");
        _createButton = virtualRobotDocument.rootVisualElement.Q<Button>("CreateButton");
        _returnButton = virtualRobotDocument.rootVisualElement.Q<Button>("ReturnButton");
        _backButton = virtualRobotDocument.rootVisualElement.Q<Button>("BackButton");

        _joinButton.SetEnabled(false);
        _joinButton.focusable = false;

        _joinButton.clicked += OnJoinClicked;
        _createButton.clicked += OnCreateClicked;
        _backButton.clicked += OnBackClicked;
        _returnButton.clicked += OnBackClicked;

        if (GlobalClient.Instance?.Sessions != null) UpdateMenu(GlobalClient.Instance.Sessions);
    }

    /// <summary>
    /// Called when the object becomes disabled.
    /// Unsubscribes from button click events.
    /// </summary>
    private void OnDisable()
    {
        _joinButton.clicked -= OnJoinClicked;
        _createButton.clicked -= OnCreateClicked;
        _backButton.clicked -= OnBackClicked;
        _returnButton.clicked -= OnBackClicked;
    }

    private void Start()
    {
        GlobalClient.Instance.OnSessionsReceived += UpdateMenu;


        if (GlobalClient.Instance?.Sessions != null) UpdateMenu(GlobalClient.Instance.Sessions);
    }

    private void OnCreateClicked()
    {
        var lab = GlobalClient.Instance.SelectedLab;
        if (lab != null && lab.UsesVirtualModel)
        {
            CreateLabSimulator(lab);
            return;
        }

        ShowStatus("Starting your simulator...");
        GlobalClient.Instance.RequestVirtual(success =>
        {
            if (success) MenuController.Instance.HideMenu();
            else ShowStatus($"{ServerName} cannot give you a virtual robot now.");
        });
    }

    private static string ServerName =>
        GlobalClient.Instance != null ? ServerSettings.DisplayName(GlobalClient.Instance.url) : "The server";

    /// <summary>Shows a message, or without one what this menu does and on which server.</summary>
    private void ShowStatus(string message)
    {
        if (_statusLabel != null)
            _statusLabel.text = message ?? $"Create or join any available session on: {ServerName}";
    }

    /// <summary>A simulator starts in a few seconds; a server without them never answers.</summary>
    private System.Collections.IEnumerator WarnWhenSlow()
    {
        yield return new WaitForSecondsRealtime(10f);
        if (_creating)
            ShowStatus($"No answer yet. {ServerName} may not offer this robot. Go back, choose Log out and pick another server.");
    }

    /// <summary>Starts this student's own simulator of the lab's model (virtual:robot, about 4 s), then joins it.</summary>
    private async void CreateLabSimulator(LabDefinition lab)
    {
        if (_creating) return;
        if (lab.virtualModel != "franka_research_3")
        {
            Debug.LogWarning($"VirtualRobotMenu: no simulator for model '{lab.virtualModel}'.");
            return;
        }

        _creating = true;
        var createText = _createButton.text;
        _createButton.text = "Starting...";
        ShowStatus($"Starting your simulator on: {ServerName}");
        var warning = StartCoroutine(WarnWhenSlow());
        _createButton.SetEnabled(false);
        var success = await GlobalClient.Instance.RequestVirtualRobot(VirtualRobotModelEnum.FrankaResearch3);
        _creating = false;
        if (this == null) return;
        if (warning != null) StopCoroutine(warning);
        _createButton.SetEnabled(true);
        if (!success)
        {
            _createButton.text = createText;
            Debug.LogWarning($"VirtualRobotMenu: {GlobalClient.Instance.LastVirtualRobotError}");
            ShowStatus($"{ServerName}: {GlobalClient.Instance.LastVirtualRobotError}");
            return;
        }

        _createButton.text = createText;
        StartCoroutine(Utility.LoadSceneCoroutine("Scenes/Session"));
        MenuController.Instance.HideMenu();
    }

    /// <summary>
    /// Sessions of the selected lab's robot only: FR3 sessions in the FR3 lab, UR sessions in the UR lab.
    /// A session without a model is a UR session from a server that does not send one.
    /// </summary>
    private static bool BelongsToSelectedLab(RobotSession session)
    {
        var lab = GlobalClient.Instance != null ? GlobalClient.Instance.SelectedLab : null;
        if (lab == null) return true;
        return string.IsNullOrEmpty(session.Model) ? lab.UsesServerVirtualSession : lab.MatchesModel(session.Model);
    }

    private void UpdateMenu(SessionsOut receivedSessions)
    {
        _sessionsGroupScrollView.Clear();
        _sessionButtons.Clear();

        foreach (var receivedSession in receivedSessions.Sessions)
        {
            if (!BelongsToSelectedLab(receivedSession)) continue;
            var sessionButtonInstance = Resources.Load<VisualTreeAsset>("VirtualRobotMenu/SessionButton").CloneTree();

            sessionButtonInstance.Q<Label>("SessionName").text = receivedSession.Name;

            var joinedPlayersGroup = sessionButtonInstance.Q<VisualElement>("JoinedPlayersGroup");
            if (receivedSession.Users != null)
                foreach (var user in receivedSession.Users)
                {
                    var playerItem = Resources.Load<VisualTreeAsset>("VirtualRobotMenu/JoinedPlayerItem").CloneTree();

                    playerItem.Q<Label>("PlayerLabel").text = user;
                    joinedPlayersGroup.Add(playerItem);
                }

            sessionButtonInstance.RegisterCallback<ClickEvent>(evt => SetSelectedSession(receivedSession.Name));
            _sessionsGroupScrollView.contentContainer.Add(sessionButtonInstance);
            _sessionButtons.Add(sessionButtonInstance);
        }
    }

    private void OnBackClicked()
    {
        MenuController.Instance.GoBack();
    }

    private void OnJoinClicked()
    {
        if (GlobalClient.Instance.Session != null) return;

        GlobalClient.Instance.JoinSession(_selectionSessionAddress);
        MenuController.Instance.HideMenu();
    }

    private void SetSelectedSession(string selectedSessionAddress)
    {
        _joinButton.SetEnabled(true);

        foreach (var sessionButton in _sessionButtons) sessionButton.RemoveFromClassList("selected-button");

        _selectionSessionAddress = selectedSessionAddress;

        var selectedButton =
            _sessionButtons.Find(button => button.Q<Label>("SessionName").text == selectedSessionAddress);
        selectedButton?.AddToClassList("selected-button");
    }
}