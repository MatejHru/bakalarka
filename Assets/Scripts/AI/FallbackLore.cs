/// <summary>
/// Generic fallback lore used when Ollama is unavailable or returns invalid JSON.
/// Always produces coherent narrative derived purely from the theme word — no
/// hardcoded theme presets.
/// </summary>
public static class FallbackLore
{
    public static LoreData For(string theme)
    {
        string t = string.IsNullOrWhiteSpace(theme) ? "mystery" : theme.Trim().ToLowerInvariant();
        string T = char.ToUpper(t[0]) + t.Substring(1); // Capitalised

        return new LoreData
        {
            title = $"The {T} Chronicles",
            intro = $"The paths through {t} lead from the borderlands to the guardian's domain.",
            goal = $"Reach the exits and defeat the {T} Warden by landing on it from above.",
            levelFlavors = new[]
            {
                "Borderlands. Follow the first path beyond the ruined outposts.",
                $"Fracture Field. The {t} landscape opens into broken platforms and distant ledges.",
                "Inner Veins. The main path crosses the quiet centre of the realm.",
                "Citadel Approach. The guardian's domain comes into view.",
                $"Throne Core. The {T} Warden waits in the arena."
            },
            bossName = $"The {T} Warden",
            bossDesc = $"A towering armored guardian with bright markings shaped by the {t} setting."
        };
    }
}
