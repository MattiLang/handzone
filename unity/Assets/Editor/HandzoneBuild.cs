using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// Builds HANDZONe as a Windows app: menu HANDZONe → Build Desktop App (test). Uses the scenes enabled in the build
/// settings and writes to unity/Builds (git-ignored). Sets the player to a normal, resizable window, so the web login
/// can be used next to it; Alt+Enter switches to full screen and back.
/// </summary>
public static class HandzoneBuild
{
    private const string OutputFolder = "Builds/HANDZONe-desktop";

    private const string SimulatorMenu = "HANDZONe/Use XR Simulator Keys (developers)";

    /// <summary>Play mode with the XR Interaction Simulator instead of the desktop controls, to try hands and grabbing.</summary>
    [MenuItem(SimulatorMenu)]
    private static void ToggleSimulator() =>
        PlayerPrefs.SetInt(DesktopControls.SimulatorKey, 1 - PlayerPrefs.GetInt(DesktopControls.SimulatorKey, 0));

    [MenuItem(SimulatorMenu, true)]
    private static bool ShowSimulatorCheckmark()
    {
        Menu.SetChecked(SimulatorMenu, PlayerPrefs.GetInt(DesktopControls.SimulatorKey, 0) == 1);
        return !EditorApplication.isPlayingOrWillChangePlaymode;
    }

    private const string PlanningMenu = "HANDZONe/Show FR3 Planning Tools (developers)";

    /// <summary>The ghost target, the waypoint path and the test panels, for the current robot session only.</summary>
    [MenuItem(PlanningMenu)]
    private static void TogglePlanningTools()
    {
        var tools = PlanningTools.Instance;
        if (tools != null) tools.SetDeveloper(!tools.Developer);
    }

    [MenuItem(PlanningMenu, true)]
    private static bool ShowPlanningCheckmark()
    {
        var tools = EditorApplication.isPlaying ? PlanningTools.Instance : null;
        Menu.SetChecked(PlanningMenu, tools != null && tools.Developer);
        return tools != null;
    }

    [MenuItem("HANDZONe/Build Desktop App (test)")]
    public static void BuildDesktopApp()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            Debug.LogWarning("[HANDZONe build] Stop Play mode first.");
            return;
        }

        PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.resizableWindow = true;
        PlayerSettings.allowFullscreenSwitch = true;
        PlayerSettings.defaultIsNativeResolution = false;
        PlayerSettings.defaultScreenWidth = 1600;
        PlayerSettings.defaultScreenHeight = 900;

        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).ToArray(),
            locationPathName = Path.Combine(OutputFolder, "HANDZONe.exe"),
            targetGroup = BuildTargetGroup.Standalone,
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None
        });

        var summary = report.summary;
        var message = $"[HANDZONe build] {summary.result}: {summary.totalErrors} errors, " +
                      $"{summary.totalSize / (1024 * 1024)} MB, {summary.totalTime:hh\\:mm\\:ss}, {summary.outputPath}";
        if (summary.result != BuildResult.Succeeded)
        {
            Debug.LogError(message);
            return;
        }

        Debug.Log(message);
        if (!Application.isBatchMode) EditorUtility.RevealInFinder(summary.outputPath);
    }
}
