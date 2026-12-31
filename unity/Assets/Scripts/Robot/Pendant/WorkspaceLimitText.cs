using System.Text.RegularExpressions;

/// <summary>
/// Turns a driver's workspace-limit reason ("Jog would leave the allowed workspace: TCP x &lt;= box max violated by 0 mm.")
/// into a plain line with a suggestion for the pendant's status bar. Client-side text only.
/// Base frame: +x away from the robot, +y the robot's left, +z up.
/// </summary>
public static class WorkspaceLimitText
{
    public const string TableLimit = "Too close to the table. Try Base +Z (up).";

    private static readonly Regex AboveTable = new(@"\babove table\b", RegexOptions.IgnoreCase);

    /// <summary>
    /// The plain text for a reason that names a known workspace limit, or null when it names none.
    /// <paramref name="isJog"/> picks "jog" or "move" in the wording.
    /// </summary>
    public static string Explain(string reason, bool isJog = true)
    {
        if (string.IsNullOrEmpty(reason)) return null;
        if (reason.Contains("TCP x <= box max"))
            return $"At the far limit: {(isJog ? "this jog moves" : "this move takes")} the gripper further out. " +
                   "Try Base -X (back) or Base +Z (up).";
        if (reason.Contains("TCP x >= box min")) return "Too close to the robot base. Try Base +X.";
        if (reason.Contains("TCP y >= box min")) return "At the right-side limit. Try Base +Y.";
        if (reason.Contains("TCP y <= box max")) return "At the left-side limit. Try Base -Y.";
        if (reason.Contains("TCP z <= box max")) return "At the height limit. Try Base -Z.";
        if (reason.Contains("TCP z >= box min") || AboveTable.IsMatch(reason))
            return TableLimit;
        return null;
    }
}
