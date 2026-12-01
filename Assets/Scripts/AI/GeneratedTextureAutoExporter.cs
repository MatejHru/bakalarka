using System;
using System.IO;
using System.Text;
using UnityEngine;

/// <summary>
/// Automatically exports generated textures when AiLevelPipeline finishes a normal run.
///
/// Useful during regular gameplay/manual testing.
/// Exports under the project in the editor and Application.persistentDataPath in a player.
/// </summary>
public class GeneratedTextureAutoExporter : MonoBehaviour
{
    [Header("Export")]
    public bool exportEnabled;
    public string exportRootFolderName = "GeneratedTestOutputs";
    public string manualFolderName = "manual_exports";

    private void OnEnable()
    {
        AiLevelPipeline.OnBundleReady += OnBundleReady;
    }

    private void OnDisable()
    {
        AiLevelPipeline.OnBundleReady -= OnBundleReady;
    }

    private void OnBundleReady(LevelBundle bundle)
    {
        if (!exportEnabled || bundle == null) return;

        string root = GetExportRootPath(exportRootFolderName);
        string theme = string.IsNullOrWhiteSpace(Game.GameSessionState.BaseTheme)
            ? "theme"
            : Game.GameSessionState.BaseTheme;

        string folderName = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")
            + "__L" + Game.GameSessionState.CurrentLevelIndex
            + "__seed_" + Game.GameSessionState.RunSeed
            + "__" + Sanitize(theme);

        string outputDir = Path.Combine(root, manualFolderName, folderName);
        try
        {
            Directory.CreateDirectory(outputDir);
            if (bundle.metrics != null)
                File.WriteAllText(Path.Combine(outputDir, "metrics.json"), JsonUtility.ToJson(bundle.metrics, true), Encoding.UTF8);
            if (bundle.plan != null)
                File.WriteAllText(Path.Combine(outputDir, "plan.json"), JsonUtility.ToJson(bundle.plan, true), Encoding.UTF8);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Debug.LogWarning($"[GeneratedTextureAutoExporter] Could not prepare the export: {error.Message}");
            return;
        }

        Save(bundle.background, Path.Combine(outputDir, "background.png"));
        Save(bundle.terrainTile, Path.Combine(outputDir, "terrain_tile.png"));
        Save(bundle.playerSkin, Path.Combine(outputDir, "player.png"));
        Save(bundle.groundEnemySkin, Path.Combine(outputDir, "enemy_ground.png"));
        Save(bundle.flyingEnemySkin, Path.Combine(outputDir, "enemy_flying.png"));
        Save(bundle.shootingEnemySkin, Path.Combine(outputDir, "enemy_shooting.png"));
        Save(bundle.bossEnemySkin, Path.Combine(outputDir, "enemy_boss.png"));
        Save(bundle.shootingProjectileSkin, Path.Combine(outputDir, "projectile.png"));
        Save(bundle.pickupSkin, Path.Combine(outputDir, "pickup.png"));

        Debug.Log("[GeneratedTextureAutoExporter] Exported textures: " + outputDir);
    }

    internal static string GetExportRootPath(string folderName)
    {
        string root = Application.isEditor
            ? Directory.GetParent(Application.dataPath)?.FullName ?? Application.dataPath
            : Application.persistentDataPath;
        return Path.Combine(root, string.IsNullOrWhiteSpace(folderName) ? "GeneratedTestOutputs" : folderName.Trim());
    }

    private static void Save(Texture2D tex, string path)
    {
        if (tex == null) return;

        try
        {
            byte[] png = tex.EncodeToPNG();
            if (png != null && png.Length > 0)
                File.WriteAllBytes(path, png);
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[GeneratedTextureAutoExporter] Failed to save " + path + ": " + ex.Message);
        }
    }

    private static string Sanitize(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "theme";

        char[] invalid = Path.GetInvalidFileNameChars();
        char[] chars = value.ToCharArray();

        for (int i = 0; i < chars.Length; i++)
        {
            bool bad = false;
            for (int j = 0; j < invalid.Length; j++)
            {
                if (chars[i] == invalid[j])
                {
                    bad = true;
                    break;
                }
            }

            if (bad || char.IsWhiteSpace(chars[i]))
                chars[i] = '_';
        }

        return new string(chars);
    }
}
