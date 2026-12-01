using System;
using UnityEngine;

// ── Narrative data produced by Ollama for the current run ─────────────────────

/// <summary>
/// AI-generated story/narrative for one run.
/// Produced by <see cref="OllamaClient.GenerateRun"/> (or built by <see cref="FallbackLore"/>).
/// Stored in <see cref="Game.GameSessionState.CurrentLore"/> for the duration of the run.
/// </summary>
[Serializable]
public class LoreData
{
    public string   title       = "";
    public string   intro       = "";
    public string   goal        = "";
    public string[] levelFlavors = new string[5];
    public string   bossName    = "";
    public string   bossDesc    = "";

    /// <summary>True when the introduction, chapter descriptions and guardian are present.</summary>
    public bool IsValid =>
        !string.IsNullOrWhiteSpace(title) &&
        !string.IsNullOrWhiteSpace(intro) &&
        !string.IsNullOrWhiteSpace(goal) &&
        !string.IsNullOrWhiteSpace(bossName) &&
        !string.IsNullOrWhiteSpace(bossDesc) &&
        levelFlavors?.Length == Game.GameSessionState.MaxLevelIndex &&
        Array.TrueForAll(levelFlavors, description => !string.IsNullOrWhiteSpace(description));

    /// <summary>Returns the flavor text for a given 1-based level index (clamps to array bounds).</summary>
    public string GetLevelFlavor(int levelIndex)
    {
        if (levelFlavors == null || levelFlavors.Length == 0) return "";
        int idx = Mathf.Clamp(levelIndex - 1, 0, levelFlavors.Length - 1);
        return levelFlavors[idx] ?? "";
    }

    public string GetObjective(int levelIndex)
    {
        if (levelIndex >= Game.GameSessionState.MaxLevelIndex)
            return $"Defeat {(string.IsNullOrWhiteSpace(bossName) ? "the guardian" : bossName)} by landing on it from above.";
        return "Reach the exit on the right. Pickups award points.";
    }
}
