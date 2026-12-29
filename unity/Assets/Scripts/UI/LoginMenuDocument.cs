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
using UnityEngine;
using UnityEngine.UIElements;

#endregion

/// <summary>
/// Manages the UI elements of the login menu, including button interactions and PIN handling.
/// </summary>
public class LoginMenuDocument : MonoBehaviour
{
    public UIDocument loginMenuDocument;

    private Button _loginButton;
    private Button _openLoginPageButton;
    private Button _optionsButton;
    private Button _quitButton;
    private Label _pinLabel;
    private VisualElement _pinDescription;

    private Label _description;
    private VisualElement _pinBox;
    private VisualElement _loginButtons;
    private VisualElement _serverPanel;
    private VisualElement _serverList;
    private Button _serverButton;
    private Button _cancelLoginButton;
    private Button _useServerButton;
    private Button _serverBackButton;
    private TextField _serverField;
    private Label _serverError;

    /// <summary>
    /// Called when the script instance is being loaded.
    /// Initializes the UIDocument reference.
    /// </summary>
    private void Awake()
    {
        loginMenuDocument.GetComponent<UIDocument>();
    }

    /// <summary>
    /// Called when the object becomes enabled and active.
    /// Sets up button references and event listeners for UI interactions.
    /// </summary>
    private void OnEnable()
    {
        _loginButton = loginMenuDocument.rootVisualElement.Q<Button>("LoginButton");
        _openLoginPageButton = loginMenuDocument.rootVisualElement.Q<Button>("OpenLoginPageButton");
        _optionsButton = loginMenuDocument.rootVisualElement.Q<Button>("OptionsButton");
        _quitButton = loginMenuDocument.rootVisualElement.Q<Button>("QuitButton");
        _pinLabel = loginMenuDocument.rootVisualElement.Q<Label>("PinLabel");
        _pinDescription = loginMenuDocument.rootVisualElement.Q<VisualElement>("PinDescription");

        _loginButton.clicked += OnLoginButtonClicked;
        _openLoginPageButton.clicked += OnOpenLoginPageButtonClicked;
        _openLoginPageButton.style.display = DisplayStyle.None;
        _quitButton.clicked += OnQuitButtonClicked;
        _pinLabel.text = "";
        _pinDescription.style.display = DisplayStyle.None;

        var root = loginMenuDocument.rootVisualElement;
        _description = root.Q<Label>("SectionDescription");
        _pinBox = root.Q<VisualElement>("PinBox");
        _loginButtons = root.Q<VisualElement>("LoginButtons");
        _serverPanel = root.Q<VisualElement>("ServerPanel");
        _serverList = root.Q<VisualElement>("ServerList");
        _serverButton = root.Q<Button>("ServerButton");
        _cancelLoginButton = root.Q<Button>("CancelLoginButton");
        _useServerButton = root.Q<Button>("UseServerButton");
        _serverBackButton = root.Q<Button>("ServerBackButton");
        _serverField = root.Q<TextField>("ServerField");
        _serverError = root.Q<Label>("ServerError");

        _serverButton.clicked += OnServerButtonClicked;
        _cancelLoginButton.clicked += OnCancelLoginButtonClicked;
        _useServerButton.clicked += OnUseServerButtonClicked;
        _serverBackButton.clicked += ShowLogin;
        BuildServerList();
        ShowLogin();
        ResetLogin();
    }

    private void ResetLogin()
    {
        _pinLabel.text = "";
        Show(_pinDescription, false);
        Show(_openLoginPageButton, false);
        Show(_cancelLoginButton, false);
        Show(_loginButton, true);
        _loginButton.SetEnabled(true);
        Show(_serverButton, true);
    }

    /// <summary>
    /// Drops the PIN and goes back to the start, for example to choose another server.
    /// </summary>
    private void OnCancelLoginButtonClicked()
    {
        GlobalClient.Instance.Logout();
        ResetLogin();
    }

    private static void Show(VisualElement element, bool visible) =>
        element.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;

    private void BuildServerList()
    {
        _serverList.Clear();
        foreach (var known in ServerSettings.Known)
        {
            var address = known.Address;
            var button = new Button(() => ChooseServer(address)) { text = known.Name };
            button.AddToClassList("button");
            button.AddToClassList("button-secondary");
            button.style.fontSize = 22;
            button.style.paddingTop = button.style.paddingBottom = 8;
            button.style.marginTop = button.style.marginBottom = 4;
            _serverList.Add(button);
        }
    }

    private void ShowLogin()
    {
        _description.text = "Login to use the application";
        _serverButton.text = GlobalClient.Instance != null
            ? "Server: " + ServerSettings.DisplayName(GlobalClient.Instance.url)
            : "Server";
        Show(_pinBox, true);
        Show(_loginButtons, true);
        Show(_serverPanel, false);
    }

    private void OnServerButtonClicked()
    {
        _description.text = "Choose a server";
        _serverField.value = "";
        Show(_serverError, false);
        Show(_pinBox, false);
        Show(_loginButtons, false);
        Show(_serverPanel, true);
    }

    private void OnUseServerButtonClicked() => ChooseServer(_serverField.value);

    /// <summary>
    /// Uses the given server from now on and remembers it on this PC.
    /// </summary>
    private void ChooseServer(string text)
    {
        if (!ServerSettings.TryParse(text, out var address))
        {
            ShowServerError("That is not a server address. Example: 192.168.0.11:3000");
            return;
        }

        if (!GlobalClient.Instance.UseServer(address))
        {
            ShowServerError("Still connected. Restart HANDZONe to change the server.");
            return;
        }

        ServerSettings.Save(address);
        _pinLabel.text = "";
        ShowLogin();
    }

    private void ShowServerError(string message)
    {
        _serverError.text = message;
        Show(_serverError, true);
    }

    /// <summary>
    /// Handles the login button click event.
    /// Retrieves the PIN and attempts to connect to the global server.
    /// </summary>
    private async void OnLoginButtonClicked()
    {
        _pinLabel.text = "Logging in...";
        _loginButton.SetEnabled(false);
        Show(_serverButton, false); // a login in progress stays with its server

        string pin = null;
        try
        {
            pin = await GlobalClient.Instance.GetPin();
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"No PIN from {GlobalClient.Instance.url}: {ex.Message}");
        }

        _loginButton.SetEnabled(true);
        if (string.IsNullOrEmpty(pin))
        {
            _pinLabel.text = $"Could not reach {ServerSettings.DisplayName(GlobalClient.Instance.url)}.";
            Show(_serverButton, true);
            return;
        }

        _pinLabel.text = "Pin: " + pin;
        _pinDescription.style.display = DisplayStyle.Flex;
        _openLoginPageButton.style.display = DisplayStyle.Flex;
        Show(_loginButton, false);
        Show(_cancelLoginButton, true);

        try
        {
            await GlobalClient.Instance.TryConnectToGlobalServer(pin);
        }
        catch (Exception ex)
        {
            if (_pinLabel.text != "Pin: " + pin) return; // cancelled meanwhile
            Debug.LogError($"An error occurred: {ex.Message}");
            _pinLabel.text = $"An error occurred: {ex.Message}";
        }
    }

    /// <summary>
    /// Opens the server's web page, where the user signs in and enters the PIN, in the default browser.
    /// </summary>
    private void OnOpenLoginPageButtonClicked()
    {
        var page = new UriBuilder(GlobalClient.Instance.url);
        // The web login returns to localhost, so it must also start there and not at 127.0.0.1.
        if (page.Host == "127.0.0.1") page.Host = "localhost";
        Application.OpenURL(page.Uri.ToString());
    }

    /// <summary>
    /// Handles the quit button click event.
    /// Exits the game.
    /// </summary>
    private void OnQuitButtonClicked()
    {
        MenuController.Instance.QuitGame();
    }

    /// <summary>
    /// Called when the object becomes disabled.
    /// Unsubscribes from button click events.
    /// </summary>
    private void OnDisable()
    {
        _loginButton.clicked -= OnLoginButtonClicked;
        _openLoginPageButton.clicked -= OnOpenLoginPageButtonClicked;
        _serverButton.clicked -= OnServerButtonClicked;
        _cancelLoginButton.clicked -= OnCancelLoginButtonClicked;
        _useServerButton.clicked -= OnUseServerButtonClicked;
        _serverBackButton.clicked -= ShowLogin;
        _quitButton.clicked -= OnQuitButtonClicked;
        _pinLabel.text = "";
    }
}