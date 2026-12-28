using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

/// <summary>
/// Stops an export for the Flutter app while a testing switch is still ticked in a scene that ships.
///
/// <c>isDebugMode</c> gives every player 1,000,000 Noor Coins and ignores the balance Flutter sends;
/// nothing about the export looks wrong when it is on. Development builds and plain test APKs are not
/// checked, so the switches stay usable for testing.
/// </summary>
public class ReleaseFlagGuard : IPreprocessBuildWithReport
{
    // Before the Addressables hook, which uploads content.
    public int callbackOrder => -20000;

    /// <summary>Serialized line in the scene file → what it does to players.</summary>
    private static readonly Dictionary<string, string> TestingFlags = new()
    {
        ["  isDebugMode: 1"] = "JannahGardenManager 'Is Debug Mode' is on (1,000,000 coins, Flutter's balance is ignored)",
        ["  isDebug: 1"] = "NoorCoinManager 'Is Debug' is on (starts from a fixed balance)",
        ["  enableAdTestMode: 1"] = "AdServiceBootstrap 'Enable Ad Test Mode' is on (ad debug logging)",
        ["  allowDummyDataInBuilds: 1"] = "FellowshipVisualizationManager 'Allow Dummy Data In Builds' is on (invented people)",
    };

    public static List<string> FindProblems()
    {
        var problems = new List<string>();
        foreach (EditorBuildSettingsScene scene in EditorBuildSettings.scenes.Where(s => s.enabled))
        {
            var lines = new HashSet<string>(File.ReadLines(scene.path));
            problems.AddRange(TestingFlags.Where(flag => lines.Contains(flag.Key))
                .Select(flag => $"{Path.GetFileNameWithoutExtension(scene.path)}: {flag.Value}"));
        }
        return problems;
    }

    public void OnPreprocessBuild(BuildReport report)
    {
        bool forFlutter = report.summary.platform == BuildTarget.iOS
            || (report.summary.platform == BuildTarget.Android && EditorUserBuildSettings.exportAsGoogleAndroidProject);
        if (!forFlutter || (report.summary.options & BuildOptions.Development) != 0) return;

        List<string> problems = FindProblems();
        if (problems.Count > 0)
            throw new BuildFailedException("[ReleaseFlagGuard] Testing switches are still on:\n  " + string.Join("\n  ", problems));
    }
}
