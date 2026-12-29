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
using System.Collections;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using PimDeWitte.UnityMainThreadDispatcher;
using Schema.Socket.Index;
using SocketIO.Serializer.NewtonsoftJson;
using SocketIOClient;
using UnityEngine;
using UnityEngine.SceneManagement;

#endregion

/// <summary>
/// The GlobalClient class manages the global client connections and interactions
/// with a web server using Socket.IO. It handles connection lifecycle events,
/// session management, and robot data reception.
/// </summary>
public class GlobalClient : MonoBehaviour
{
    /// <summary>
    /// Signature.
    /// </summary>
    private static string _signature;

    /// <summary>
    /// Status of the connection to the global server.
    /// </summary>
    public bool isConnected = false;

    /// <summary>
    /// Singleton instance of GlobalClient.
    /// </summary>
    public static GlobalClient Instance { get; private set; }

    /// <summary>
    /// URL of the web server to connect to.
    /// </summary>
    public string host;


    public int port = 3000;
    public string scheme = "http";

    public string url => new UriBuilder(scheme, host, port).Uri.ToString();

    /// <summary>
    /// Current selected session type by user. Used to determine the type of session to join.
    /// </summary>
    public SessionTypeEnum SessionType { get; private set; }

    /// <summary>
    /// Session data from the global server
    /// </summary>
    public JoinSessionOut Session { get; private set; }

    /// <summary>
    /// Latest robot data received from the server.
    /// </summary>
    public SessionsOut Sessions { get; private set; }

    /// <summary>
    /// The lab the student chose in the main menu; null until one is chosen. The main menu only offers
    /// this lab's choices, and the Session scene loads this lab when the joined robot is not in the catalog.
    /// </summary>
    public LabDefinition SelectedLab { get; private set; }

    /// <summary>Raised when <see cref="SelectedLab"/> changes.</summary>
    public event Action<LabDefinition> OnLabSelected;

    /// <summary>Chooses the lab to work in (null: none, back to the lab choice).</summary>
    public void SelectLab(LabDefinition lab)
    {
        SelectedLab = lab;
        OnLabSelected?.Invoke(lab);
    }

    private SocketIOClient.SocketIO _client;

    // Connection lifecycle events
    public event Action OnConnecting;
    public event Action OnConnected;
    public event Action OnDisconnected;
    public event Action<string> OnError;

    // Data reception events
    public event Action<SessionsOut> OnSessionsReceived;
    public event Action<string> OnSessionJoin;
    public event Action<JoinSessionOut> OnSessionJoined;
    public event Action<string> OnSessionJoinFailed;

    /// <summary>
    /// Ensures that only one instance of GlobalClient exists within the application.
    /// </summary>
    private void Awake()
    {
        if (Instance == null)
        {
            Instance = this;
            DontDestroyOnLoad(gameObject);
            if (ServerSettings.TryLoad(out var saved)) UseServer(saved);
        }
        else
        {
            Destroy(gameObject);
        }
    }

    /// <summary>
    /// Uses another server from the next login on. Not while connected: log out (or restart) first.
    /// </summary>
    /// <returns>False when still connected; nothing changes then.</returns>
    public bool UseServer(Uri address)
    {
        if (isConnected) return false;
        scheme = address.Scheme;
        host = address.Host;
        port = address.Port;
        Debug.Log($"[Server] Using {url}");
        return true;
    }

    /// <summary>
    /// Stops a login that waits for its PIN, or logs out: closes the connection and shows the login menu again
    /// (through <see cref="OnDisconnected"/>).
    /// </summary>
    public void Logout()
    {
        var client = _client;
        _client = null; // its events and retries are ignored from here on
        isConnected = false;
        Session = null;
        Sessions = null;
        SelectLab(null);
        if (client != null) _ = Close(client);
        OnDisconnected?.Invoke();
    }

    private static async Task Close(SocketIOClient.SocketIO client)
    {
        try
        {
            await client.DisconnectAsync();
            client.Dispose();
        }
        catch (Exception e)
        {
            Debug.Log($"[Server] Closing the connection: {e.Message}");
        }
    }

    /// <summary>
    /// Leaves the robot session for the main menu, still logged in. Unloading the Session scene closes its connection;
    /// the server then stops the robot if this user was controlling it, and removes a virtual robot nobody uses.
    /// </summary>
    public void LeaveSession()
    {
        if (Session == null) return;
        Debug.Log($"[Session] Leaving {Session.Robot?.Name}");
        Session = null;
        StartCoroutine(LoadSceneCoroutine("Scenes/MainMenu"));
    }

    /// <summary>
    /// Generates a secure signature to identify the authentication flow.
    /// </summary>
    /// <returns>A base64 encoded string representing the generated signature.</returns>
    private static string NewSignature()
    {
        var signature = new byte[32];

        using (var rng = RandomNumberGenerator.Create())
        {
            rng.GetBytes(signature);
        }

        _signature = Convert.ToBase64String(signature);
        return _signature;
    }

    /// <summary>
    /// Asynchronously retrieves a PIN from the server for authentication.
    /// </summary>
    /// <returns>The PIN received from the server as a string.</returns>
    internal async Task<string> GetPin()
    {
        try
        {
            using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
            {
                // Encode the data as JSON
                var jsonData = JsonConvert.SerializeObject(new
                {
                    signature = NewSignature()
                });
                var content = new StringContent(jsonData, Encoding.UTF8, "application/json");

                // Make the POST request and block until the result is returned
                var response = await client.PostAsync(url + "api/auth/pin", content);

                // Get the pin from the response
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync();
            }
        }
        catch (HttpRequestException e)
        {
            Debug.LogError($"Request error: {e.Message}");
            throw;
        }
        catch (Exception e)
        {
            Debug.LogError(e.Message);
            throw;
        }
    }

    /// <summary>
    /// Attempts to connect to the web server using the provided PIN.
    /// Registers connection, disconnection, and error handling events.
    /// </summary>
    /// <param name="pinInput">The PIN used for secure connection.</param>
    public async Task TryConnectToGlobalServer(string pin)
    {
        var client = new SocketIOClient.SocketIO(url, new SocketIOOptions
        {
            Auth = new
            {
                pin,
                signature = _signature
            }
        });

        _client = client;
        _client.Serializer = new NewtonsoftJsonSerializer(new JsonSerializerSettings
        {
            PreserveReferencesHandling = PreserveReferencesHandling.Objects
        });

        Debug.Log("Connecting to global server...");
        OnConnecting?.Invoke();

        _client.OnConnected += (_, _) =>
        {
            UnityMainThreadDispatcher.Instance().Enqueue(() =>
            {
                if (_client != client) return; // cancelled or logged out meanwhile
                isConnected = true;
                Debug.Log("Connected to global server");
                OnConnected?.Invoke();
            });
        };

        _client.OnDisconnected += (_, _) =>
        {
            UnityMainThreadDispatcher.Instance().Enqueue(() =>
            {
                if (_client != client) return;
                isConnected = false;
                Debug.Log("Disconnected from global server");
                OnDisconnected?.Invoke();
            });
        };

        _client.OnError += (_, s) =>
        {
            if (_client != client) return;

            // check if more time is needed
            if (s == "Pin not claimed")
            {
                Console.WriteLine("Pin not claimed, waiting and retrying...");
                Thread.Sleep(1000);
                if (_client == client) client.ConnectAsync();
            }
            else
            {
                UnityMainThreadDispatcher.Instance().Enqueue(() =>
                {
                    Debug.Log($@"Received error from global server: {s}");
                    OnError?.Invoke(s);
                });
            }
        };

        _client.On("sessions", response =>
        {
            UnityMainThreadDispatcher.Instance().Enqueue(() =>
            {
                var sessions = response.GetValue<SessionsOut>();
                if (sessions == null)
                {
                    Debug.LogError("Could not parse sessions.");
                    return;
                }

                Sessions = sessions;
                OnSessionsReceived?.Invoke(sessions);
                Debug.Log("Sessions received: " + sessions.Sessions.Count);
            });
        });

        await client.ConnectAsync();
    }

    /// <summary>
    /// Requests a virtual robot session from the server and join it.
    /// </summary>
    /// <param name="answered">Called with whether the server gave a session.</param>
    public void RequestVirtual(Action<bool> answered = null)
    {
        _client.EmitAsync("virtual", response =>
        {
            var success = response.GetValue<bool>();
            if (success)
            {
                Session = response.GetValue<JoinSessionOut>(1);
                UnityMainThreadDispatcher.Instance().Enqueue(() =>
                {
                    StartCoroutine(LoadSceneCoroutine("Scenes/Session"));
                    OnSessionJoined?.Invoke(Session);
                    answered?.Invoke(true);
                    Debug.Log("Virtual session created and joined." + Session.Robot.Name);
                });
            }
            else
            {
                Debug.LogWarning("Could not join virtual session.");
                UnityMainThreadDispatcher.Instance().Enqueue(() => answered?.Invoke(false));
            }
        }, SessionType);
    }

    /// <summary>The server's reason when the last <see cref="RequestVirtualRobot"/> failed; null after a success.</summary>
    public string LastVirtualRobotError { get; private set; }

    /// <summary>
    /// virtual:robot: the server starts a simulator of this model for this user alone (one per request, like the UR's
    /// 'virtual'), closed when its last participant leaves. On success <see cref="Session"/> holds its name and token.
    /// </summary>
    public async Task<bool> RequestVirtualRobot(VirtualRobotModelEnum model)
    {
        var client = _client;
        var tcs = new TaskCompletionSource<bool>();
        Action<SocketIOResponse> ack = response =>
        {
            if (_client != client) return; // logged out meanwhile
            var success = response.GetValue<bool>();
            LastVirtualRobotError = success ? null : response.GetValue<string>(1);
            if (success) Session = response.GetValue<JoinSessionOut>(1);
            UnityMainThreadDispatcher.Instance().Enqueue(() =>
            {
                if (success)
                {
                    OnSessionJoin?.Invoke(Session.Robot.Name);
                    Debug.Log("Virtual robot started: " + Session.Robot.Name);
                }
                else
                {
                    OnSessionJoinFailed?.Invoke(LastVirtualRobotError);
                    Debug.LogWarning($"Could not start a virtual {model} robot: {LastVirtualRobotError}");
                }
            });
            tcs.TrySetResult(success);
        };

        // Send a plain JSON object: this socket's serializer adds "$id" to objects and writes enums as numbers.
        var payload = Newtonsoft.Json.Linq.JObject.FromObject(new VirtualRobotIn { Model = model, Type = SessionType },
            JsonSerializer.Create(Schema.Socket.Index.Converter.Settings));
        await client.EmitAsync("virtual:robot", ack, payload);

        // The server waits up to 60 s for the simulator to start.
        var giveUp = DateTime.UtcNow.AddSeconds(75);
        while (!tcs.Task.IsCompleted && _client == client && DateTime.UtcNow < giveUp)
            await Task.WhenAny(tcs.Task, Task.Delay(250));
        if (tcs.Task.IsCompleted) return tcs.Task.Result;
        LastVirtualRobotError = "The server did not answer: the simulator did not start.";
        return false;
    }

    /// <summary>The server's reason when the last <see cref="RequestRealSession"/> failed; null after a success.</summary>
    public string LastRealSessionError { get; private set; }

    /// <summary>
    /// Requests a real robot session from the server and join it.
    /// </summary>
    /// <param name="robotName">The robot to join (e.g. fr3 or fr3-rehearsal). Null: the server picks the one robot
    /// the user has an approved session for now, and refuses when there are several.</param>
    public async Task<bool> RequestRealSession(string robotName = null)
    {
        var tcs = new TaskCompletionSource<bool>();

        Action<SocketIOResponse> ack = response =>
        {
            var success = response.GetValue<bool>();
            LastRealSessionError = success ? null : response.GetValue<string>(1);
            // Set before the task completes, so the caller can read which robot it got.
            if (success) Session = response.GetValue<JoinSessionOut>(1);
            if (success)
                UnityMainThreadDispatcher.Instance().Enqueue(() =>
                {
                    OnSessionJoin?.Invoke(Session.Robot.Name);
                    Debug.Log("Real session available: " + Session.Robot.Name);
                });
            else
                UnityMainThreadDispatcher.Instance().Enqueue(() =>
                {
                    var error = response.GetValue<string>(1);
                    OnSessionJoinFailed?.Invoke(error);
                    Debug.LogWarning($"Could not join real robot session{(robotName != null ? $" ({robotName})" : "")}: {error}");
                });
            tcs.SetResult(success);
        };

        if (string.IsNullOrEmpty(robotName)) await _client.EmitAsync("real", ack);
        else await _client.EmitAsync("real", ack, robotName);

        return await tcs.Task;
    }

    public void SetSessionType(SessionTypeOption sessionType)
    {
        Instance.SessionType = sessionType.sessionType;
    }

    /// <summary>
    /// Join a session with the provided session address.
    /// </summary>
    /// <param name="sessionAddress"></param>
    public void JoinSession(string sessionAddress)
    {
        OnSessionJoin?.Invoke(sessionAddress);
        _client.EmitAsync("join", response =>
        {
            var success = response.GetValue<bool>();
            if (success)
                UnityMainThreadDispatcher.Instance().Enqueue(() =>
                {
                    Session = response.GetValue<JoinSessionOut>(1);
                    StartCoroutine(LoadSceneCoroutine("Scenes/Session"));
                    OnSessionJoined?.Invoke(Session);
                });
            else
                Debug.LogWarning("Could not join session.");
        }, sessionAddress);
    }

    /// <summary>
    /// Loads a scene asynchronously.
    /// </summary>
    /// <param name="sceneName"></param>
    /// <returns></returns>
    private IEnumerator LoadSceneCoroutine(string sceneName)
    {
        // Start loading the scene
        var asyncLoad = SceneManager.LoadSceneAsync(sceneName, LoadSceneMode.Single);

        // Wait until the scene is fully loaded
        while (asyncLoad is { isDone: false }) yield return null;
    }

    /// <summary>
    /// Ensures proper disconnection and cleanup of the Socket.IO client upon destruction of the object.
    /// </summary>
    private async void OnDestroy()
    {
        if (_client != null)
        {
            await _client.DisconnectAsync();
            _client.Dispose();
        }
    }
}