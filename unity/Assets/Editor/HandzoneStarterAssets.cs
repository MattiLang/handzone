using UnityEditor;
using UnityEditor.PackageManager.UI;
using UnityEngine;

// Wait for the asset database to be ready before importing sample prefabs and scripts.
internal sealed class HandzoneStarterAssets : AssetPostprocessor
{
    static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved,
        string[] movedFrom, bool didDomainReload)
    {
        if (!didDomainReload) return;

        foreach (var sample in Sample.FindByPackage("com.unity.xr.interaction.toolkit", string.Empty))
        {
            if (sample.displayName != "Starter Assets") continue;
            if (sample.isImported) return;

            if (sample.Import())
            {
                Debug.Log("HANDZONe imported XR Interaction Toolkit Starter Assets.");
                return;
            }
            break;
        }

        Debug.LogError("HANDZONe could not import Starter Assets. Open Package Manager > " +
            "XR Interaction Toolkit > Samples and import Starter Assets.");
    }
}
