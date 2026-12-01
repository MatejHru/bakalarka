using System;
using System.Collections;
using UnityEngine;

/// <summary>
/// Full AI level generation pipeline for one level:
///   1. Read <see cref="LevelPlan"/> from PlayerPrefs (set by <see cref="UI.MainMenuController"/>
///      after calling Ollama).  Falls back to <see cref="FallbackPlan.For"/> if missing.
///   2. Send one SD request per asset to Stable Diffusion (A1111).
///   3. Fire <see cref="OnBundleReady"/> with the completed <see cref="LevelBundle"/>.
///
/// Image sizes are set by the selected profile and the inspector. Platform art
/// shares the terrain texture. Sprite backgrounds are removed before assembly.
///
/// Inspector:
///   sd          — StableDiffusion component
///   checkpoint  — A1111 model checkpoint name
///   enableDebugLogs — verbose Console output (debug mode)
/// </summary>
public class AiLevelPipeline : MonoBehaviour
{
    // ── Events ────────────────────────────────────────────────────────────────
    public static event Action<LevelBundle> OnBundleReady;
    public static event Action<string>      OnGenerationFailed;
    public static event Action<float, string> OnGenerationProgress;

    public event Action<int, Texture2D> BackgroundReady;
    public Texture2D PreviewBackground { get; private set; }
    public int PreviewLevel { get; private set; }
    internal Metrics.GenerationMetrics LastMetrics { get; private set; }

    [Flags]
    public enum OptionalArt
    {
        None = 0,
        Ground = 1 << 0,
        Flying = 1 << 1,
        Shooting = 1 << 2,
        Boss = 1 << 3,
        Pickup = 1 << 4
    }

    private struct SpriteBgAttempt
    {
        public readonly string Name;
        public readonly string PromptBg;
        public readonly string NegativeBg;
        public readonly Color32 KeyColor;
        public readonly int KeyThreshold;

        public SpriteBgAttempt(string name, string promptBg, string negativeBg, Color32 keyColor, int keyThreshold)
        {
            Name = name;
            PromptBg = promptBg;
            NegativeBg = negativeBg;
            KeyColor = keyColor;
            KeyThreshold = keyThreshold;
        }
    }

    // ── Inspector ─────────────────────────────────────────────────────────────
    [Header("SD Client")]
    public StableDiffusion sd;

    [Header("Checkpoint")]
    [Tooltip("A1111 checkpoint name — must match exactly what the WebUI shows.")]
    public string checkpoint = "dreamshaper_8";
    public enum ImageProfile { DreamShaper, DreamShaperLcm }
    public ImageProfile imageProfile = ImageProfile.DreamShaper;
    public string lcmCheckpoint = "DreamShaper8_LCM";
    [Range(4, 12)] public int lcmSteps = 8;
    [Range(1f, 2f)] public float lcmCfg = 1.5f;
    public string ActiveCheckpoint => imageProfile == ImageProfile.DreamShaperLcm ? lcmCheckpoint : checkpoint;

    [Header("Quality (steps per asset)")]
    [Min(1)] public int backgroundSteps = 20;
    [Min(1)] public int tileSteps       = 20;
    [Min(1)] public int spriteSteps     = 20;
    [Min(1)] public int pickupSteps     = 15;

    [Header("Sizes")]
    public int bgWidth    = 1024;
    public int bgHeight   = 512;
    public int tileWidth  = 512;
    public int tileHeight = 512;
    [Tooltip("Player/enemy texture dimensions. Stable diffusion cannot generate good images at 128px.")]
    public int playerWidth  = 512;
    public int playerHeight = 512;
    public int enemyWidth   = 512;
    public int enemyHeight  = 512;
    public int pickupSize   = 512;

    [Header("Debug Mode")]
    [Tooltip("Enable to see per-step Console output.")]
    public bool enableDebugLogs = true;

    [Header("Background Removal")]
    [SerializeField] private RembgClient rembgClient;
    [SerializeField] private bool useRembgForSpriteCleanup = true;

    // ── State ─────────────────────────────────────────────────────────────────
    private static AiLevelPipeline _owner;
    public static bool IsGenerating => _owner != null;
    private Coroutine _generation;
    private LevelBundle _activeBundle;
    private OptionalArt _activeArt;
    private bool _retainPartialBundle;
    private Texture2D _unprocessedSprite;

    private int _generationVersion = 0;
    private bool IsStaleGeneration(int version) => version != _generationVersion;

    /// <summary>
    /// Cancel local requests and prevent the abandoned scene from applying their results.
    /// </summary>
    public void CancelActiveGeneration(string reason = "Generation cancelled.")
    {
        if (_owner != this) return;
        _generationVersion++;
        if (sd != null) sd.CancelImageRequest();
        rembgClient?.CancelRequest();
        if (_generation != null)
            StopCoroutine(_generation);
        if (_unprocessedSprite != null)
            Destroy(_unprocessedSprite);
        _unprocessedSprite = null;
        if (_activeBundle?.metrics != null)
        {
            var metrics = _activeBundle.metrics;
            metrics.cancelled = true;
            metrics.errorMessage = reason;
            var attempts = metrics.imageAttempts;
            if (attempts.Count > 0 && attempts[^1].transport == "sent")
                attempts[^1].transport = "cancelled";
            UpdateBundleResults(_activeBundle, _activeArt);
        }
        if (!_retainPartialBundle && _activeBundle != null)
            Game.GameSessionState.ReleaseUnretainedTextures(_activeBundle);
        PreviewBackground = null;
        PreviewLevel = 0;
        ReleaseGeneration();
    }

    private void ReleaseGeneration()
    {
        if (_owner == this) _owner = null;
        _generation = null;
        _activeBundle = null;
    }

    // Theme set by MainMenu via PlayerPrefs
    [HideInInspector] public string theme = "forest";

    // ── PlayerPrefs keys ──────────────────────────────────────────────────────
    public const string ThemePrefKey = "AI_Theme";
    public const string PlanPrefKey  = "AI_LevelPlan";

    // ── Unity lifecycle ───────────────────────────────────────────────────────

    private void Awake()
    {
        string configuredCheckpoint = Environment.GetEnvironmentVariable("PLATFORMER_SD_CHECKPOINT");
        if (!string.IsNullOrWhiteSpace(configuredCheckpoint)) checkpoint = configuredCheckpoint;
        if (sd == null) sd = GetComponent<StableDiffusion>();
        if (sd == null) sd = FindFirstObjectByType<StableDiffusion>();
        if (rembgClient == null) rembgClient = FindFirstObjectByType<RembgClient>();

        // Read theme saved by MainMenu
        string savedTheme = PlayerPrefs.GetString(ThemePrefKey, "");
        if (!string.IsNullOrWhiteSpace(savedTheme))
            theme = savedTheme;
    }

    private void OnDisable() => CancelActiveGeneration();

    // ── Public API ────────────────────────────────────────────────────────────

    /// <summary>
    /// Start generating all level textures.
    /// Reads the <see cref="LevelPlan"/> from PlayerPrefs (set by MainMenu → Ollama).
    /// Falls back to <see cref="FallbackPlan.For"/> when no plan is available.
    /// </summary>
    public void Generate() => Generate(null);

    public void Generate(OptionalArt? placedArt) => CompleteBundle(null, null, placedArt);

    public void CompleteBundle(LevelPlan plan, LevelBundle existing, OptionalArt? placedArt)
    {
        if (IsGenerating || !isActiveAndEnabled)
        {
            Debug.LogWarning("[AiLevelPipeline] Already generating — call ignored.");
            return;
        }

        StartGeneration(plan ?? LoadPlan(), existing, placedArt, 0, true, null, null);
    }

    /// <summary>
    /// Generate a bundle from a specific pre-built plan without touching PlayerPrefs.
    /// Used for background pre-generation of the next level.
    /// </summary>
    public bool GenerateFromPlan(LevelPlan plan,
                                 Action<LevelBundle> onReady,
                                 Action<string> onFailed,
                                 int levelIndex = 0, OptionalArt? plannedArt = null, LevelBundle existing = null)
    {
        if (IsGenerating || !isActiveAndEnabled)
        {
            Debug.LogWarning("[AiLevelPipeline] Already generating — pre-generation request ignored.");
            return false;
        }

        if (plan == null || !plan.IsValid)
        {
            onFailed?.Invoke("Invalid explicit LevelPlan for GenerateFromPlan.");
            return false;
        }

        StartGeneration(plan, existing, plannedArt, levelIndex, false, onReady, onFailed);
        return true;
    }

    private void StartGeneration(LevelPlan plan, LevelBundle existing, OptionalArt? plannedArt, int levelIndex,
                                 bool fireGlobalEvents, Action<LevelBundle> onReady, Action<string> onFailed)
    {
        _owner = this;
        _retainPartialBundle = existing != null;
        _activeBundle = existing ?? new LevelBundle();
        _activeBundle.plan = plan;
        int chapter = levelIndex > 0 ? levelIndex : Game.GameSessionState.CurrentLevelIndex;
        _activeArt = plannedArt ?? (OptionalArt.Pickup | (chapter >= 5
            ? OptionalArt.Boss : OptionalArt.Ground | OptionalArt.Flying | OptionalArt.Shooting));
        _generation = StartCoroutine(GenerateCoroutine(_activeBundle, chapter, _activeArt, ++_generationVersion,
            fireGlobalEvents, onReady, onFailed));
    }

    // ── Core coroutine ────────────────────────────────────────────────────────

    private IEnumerator GenerateCoroutine(LevelBundle bundle, int levelIndex, OptionalArt art, int version,
                                          bool fireGlobalEvents, Action<LevelBundle> onReady, Action<string> onFailed)
    {
        yield return null;
        PreviewBackground = null;
        PreviewLevel = 0;
        if (fireGlobalEvents) ReportProgress(0.02f, "Preparing generation...");

        LevelPlan plan = bundle.plan;
        Log($"=== AiLevelPipeline START  theme=\"{theme}\" ===");
        Log($"Plan source: {(string.IsNullOrEmpty(plan.plannerModel) ? "Fallback" : plan.plannerModel)}");

        var previousAssets = bundle.metrics?.assets;
        var metrics = new Metrics.GenerationMetrics
        {
            theme = string.IsNullOrWhiteSpace(plan.effectiveTheme) ? theme : plan.effectiveTheme,
            levelIndex = levelIndex,
            promptVersion = plan.promptVersion,
            plannerModel = plan.plannerModel,
            imageProfile = imageProfile.ToString(),
            runSeed    = Game.GameSessionState.RunSeed,
            usedFallbackPlan = string.IsNullOrEmpty(plan.plannerModel),
            assets = previousAssets ?? new System.Collections.Generic.List<Metrics.AssetResult>(),
            backendError = sd == null ? "Stable Diffusion is not configured." : ""
        };
        bundle.metrics = metrics;
        LastMetrics = metrics;
        float _genStart = Time.realtimeSinceStartup;
        if (sd != null && !bundle.IsComplete(art))
            yield return sd.CheckReachable((ready, error) =>
            {
                metrics.backendAvailable = ready;
                metrics.backendError = error;
            }, ActiveCheckpoint);

        // ── 2. Background ──────────────────────────────────────────────────
        float _t0 = Time.realtimeSinceStartup;
        if (bundle.background == null)
        {
            Log("[1/5] Background...");
            ReportProgress(0.10f, "Generating background...");
            yield return RequestTexture(
                plan.backgroundPrompt,
                plan.backgroundNegative,
                bgWidth, bgHeight, backgroundSteps,
                tiling: false,
                tex => bundle.background = tex, metrics, "background");
            if (bundle.background != null)
                metrics.imageAttempts[^1].accepted = true;
        }
        metrics.backgroundSeconds = Time.realtimeSinceStartup - _t0;
        metrics.backgroundOk = bundle.background != null;
        Log($"      → {Info(bundle.background)}");

        if (IsStaleGeneration(version)) yield break;

        if (bundle.background != null)
        {
            PreviewLevel = metrics.levelIndex;
            PreviewBackground = bundle.background;
            BackgroundReady?.Invoke(PreviewLevel, PreviewBackground);
        }

        // ── 3. Ground tile ─────────────────────────────────────────────────
        _t0 = Time.realtimeSinceStartup;
        if (bundle.terrainTile == null)
        {
            Log("[2/4] Terrain tile...");
            ReportProgress(0.24f, "Generating terrain...");
            // tiling: false — A1111 seamless-tile mode produces diagonal stripe
            // artifacts on every theme. Unity tiles via WrapMode.Repeat instead.
            string terrainPrompt = BuildStrictTerrainPrompt(plan);
            string terrainNegative = string.IsNullOrWhiteSpace(plan.groundNegative) || plan.promptVersion == "fallback"
                ? "landscape, horizon, perspective, text, checkerboard"
                : plan.groundNegative;
            terrainNegative += ", plate, material sample sphere, isolated gemstone, object, diagonal bands";

            yield return RequestTexture(
                terrainPrompt,
                terrainNegative,
                tileWidth, tileHeight, tileSteps,
                tiling: false,
                tex => bundle.terrainTile = tex, metrics, "terrain",
                cfgScale: 6.8f);

            bool terrainAccepted = AcceptTerrain(bundle.terrainTile, metrics);
            if (!terrainAccepted && metrics.backendAvailable)
            {
                if (bundle.terrainTile != null)
                {
                    Destroy(bundle.terrainTile);
                    bundle.terrainTile = null;
                }
                metrics.terrainRetryCount++;
                string material = string.IsNullOrWhiteSpace(plan.terrainMaterial) ? "stone" : plan.terrainMaterial;
                string prompt = $"{material}, seamless-looking fine material grain, " +
                                $"{plan.terrainPalette}, orthographic macro texture, edge-to-edge surface";
                yield return RequestTexture(prompt, terrainNegative + ", composition, isolated object",
                    tileWidth, tileHeight, tileSteps, false, tex => bundle.terrainTile = tex,
                    metrics, "terrain", cfgScale: 7.5f);
                terrainAccepted = AcceptTerrain(bundle.terrainTile, metrics);
            }

            if (!terrainAccepted)
            {
                Texture2D materialSample = bundle.terrainTile;
                bundle.terrainTile = Level.LevelAssembler.BuildFallbackTerrainTile(
                    tileWidth, materialSample, Game.GameSessionState.BaseTheme, plan.terrainPalette, plan.terrainMaterial, metrics.runSeed);
                if (materialSample != null)
                    Destroy(materialSample);
                metrics.terrainFallbackUsed = true;
            }
            AI.TextureUtils.RestoreTerrainPalette(bundle.terrainTile, plan.terrainPalette);
        }
        metrics.terrainSeconds = Time.realtimeSinceStartup - _t0;
        metrics.terrainOk = bundle.terrainTile != null;
        Log($"      → {Info(bundle.terrainTile)}");

        if (IsStaleGeneration(version)) yield break;

        // ── 4. Player skin ─────────────────────────────────────────────────
        _t0 = Time.realtimeSinceStartup;
        if (bundle.playerSkin != null)
        {
            ReportProgress(0.48f, "Player skin ready.");
        }
        else if (Game.GameSessionState.TryGetLockedPlayerSkin(out var lockedPlayerSkin))
        {
            Log("[3/4] Player skin... reusing locked run character.");
            bundle.playerSkin = lockedPlayerSkin;
            metrics.playerFallbackUsed = Game.GameSessionState.LockedPlayerSkinSource == "procedural";
            ReportProgress(0.48f, "Player skin ready.");
        }
        else
        {
            Log("[3/4] Player skin...");
            ReportProgress(0.38f, "Generating player...");
            yield return RequestSpriteWithBackgroundRetries(
                label: "player",
                basePrompt: "one playable hero, full body with visible hands and feet, readable outfit, clear front light, " + plan.playerPrompt,
                baseNegative: plan.playerNegative + ", black silhouette, backlight only, underexposed, glowing eyes only",
                width: playerWidth,
                height: Mathf.Max(playerHeight, 576),
                steps: spriteSteps,
                metrics: metrics,
                onDone: tex => bundle.playerSkin = tex);

            // Final safety: never allow a null player texture in gameplay.
            if (bundle.playerSkin == null)
            {
                Log("      player: using a readable themed fallback skin.");
                bundle.playerSkin = BuildProceduralPlayerFallback(playerWidth, playerHeight, plan.terrainPalette);
                AI.TextureUtils.TryImproveHeroReadability(bundle.playerSkin);
                metrics.playerFallbackUsed = true;
                metrics.fallbackCount++;
            }

            if (bundle.playerSkin != null)
                Game.GameSessionState.StoreLockedPlayerSkin(bundle.playerSkin, metrics.playerFallbackUsed ? "procedural" : "sd");
        }
        metrics.playerSeconds = Time.realtimeSinceStartup - _t0;
        metrics.playerOk = bundle.playerSkin != null;
        metrics.playerRetryCount = Mathf.Max(0, metrics.imageAttempts.FindAll(a => a.asset == "player").Count - 1);
        Log($"      → {Info(bundle.playerSkin)}");

        if (IsStaleGeneration(version)) yield break;

        string groundPrompt = string.IsNullOrWhiteSpace(plan.enemyPrompt)
            ? $"{Game.GameSessionState.BaseTheme}, one single chunky ground monster creature, full body visible, centered, side view, stylized cartoon 2D game sprite, isolated on pure white background"
            : plan.enemyPrompt;
        string groundNegative = string.IsNullOrWhiteSpace(plan.enemyNegative)
            ? "human, person, realistic anatomy, multiple enemies, duplicates, sprite sheet, reference sheet, background, scenery, cropped, text, watermark"
            : plan.enemyNegative;

        string flyingPrompt = string.IsNullOrWhiteSpace(plan.flyingEnemyPrompt)
            ? groundPrompt + ", airborne, wings visible, clearly flying silhouette"
            : plan.flyingEnemyPrompt;
        string flyingNegative = string.IsNullOrWhiteSpace(plan.flyingEnemyNegative)
            ? groundNegative + ", no wings, grounded stance"
            : plan.flyingEnemyNegative;

        string shootingPrompt = string.IsNullOrWhiteSpace(plan.shootingEnemyPrompt)
            ? groundPrompt + ", ranged attacker, weapon visible in hands, aiming stance"
            : plan.shootingEnemyPrompt;
        string shootingNegative = string.IsNullOrWhiteSpace(plan.shootingEnemyNegative)
            ? groundNegative + ", unarmed"
            : plan.shootingEnemyNegative;

        string bossPrompt = string.IsNullOrWhiteSpace(plan.bossEnemyPrompt)
            ? groundPrompt + ", giant boss creature, imposing and terrifying silhouette"
            : plan.bossEnemyPrompt;
        string bossNegative = string.IsNullOrWhiteSpace(plan.bossEnemyNegative)
            ? groundNegative + ", tiny creature"
            : plan.bossEnemyNegative;

        // Background pre-generation has no spawned scene to inspect yet.
        if ((art & OptionalArt.Ground) != 0 && bundle.groundEnemySkin == null)
        {
            // ── 6a. Ground enemy skin ───────────────────────────────────────────
            Log("[4/4a] Ground enemy skin...");
            ReportProgress(0.52f, "Generating ground enemy...");
            _t0 = Time.realtimeSinceStartup;
            yield return RequestSpriteWithBackgroundRetries(
                label: "ground-enemy",
                basePrompt: groundPrompt,
                baseNegative: groundNegative,
                width: enemyWidth,
                height: enemyHeight,
                steps: spriteSteps,
                metrics: metrics,
                onDone: tex => bundle.groundEnemySkin = tex);
            if (bundle.groundEnemySkin == null)
            {
                bundle.groundEnemySkin = BuildProceduralEnemyFallback(enemyWidth, enemyHeight, "ground");
                metrics.groundEnemyFallbackUsed = true;
                metrics.fallbackCount++;
            }
            metrics.groundEnemySeconds = Time.realtimeSinceStartup - _t0;
            metrics.groundEnemyOk = bundle.groundEnemySkin != null;
            Log($"      → {Info(bundle.groundEnemySkin)}");

            if (IsStaleGeneration(version)) yield break;

        }

        if ((art & OptionalArt.Flying) != 0 && bundle.flyingEnemySkin == null)
        {
            // ── 6b. Flying enemy skin ───────────────────────────────────────────
            Log("[4/4b] Flying enemy skin...");
            ReportProgress(0.62f, "Generating flying enemy...");
            _t0 = Time.realtimeSinceStartup;
            yield return RequestSpriteWithBackgroundRetries(
                label: "flying-enemy",
                basePrompt: flyingPrompt,
                baseNegative: flyingNegative,
                width: enemyWidth,
                height: enemyHeight,
                steps: spriteSteps,
                metrics: metrics,
                onDone: tex => bundle.flyingEnemySkin = tex);
            if (bundle.flyingEnemySkin == null)
            {
                bundle.flyingEnemySkin = BuildProceduralEnemyFallback(enemyWidth, enemyHeight, "flying");
                metrics.flyingEnemyFallbackUsed = true;
                metrics.fallbackCount++;
            }
            metrics.flyingEnemySeconds = Time.realtimeSinceStartup - _t0;
            metrics.flyingEnemyOk = bundle.flyingEnemySkin != null;
            Log($"      → {Info(bundle.flyingEnemySkin)}");

            if (IsStaleGeneration(version)) yield break;

        }

        if ((art & OptionalArt.Shooting) != 0 && bundle.shootingEnemySkin == null)
        {
            // ── 6c. Shooting enemy skin ─────────────────────────────────────────
            Log("[4/4c] Shooting enemy skin...");
            ReportProgress(0.72f, "Generating shooting enemy...");
            _t0 = Time.realtimeSinceStartup;
            yield return RequestSpriteWithBackgroundRetries(
                label: "shooting-enemy",
                basePrompt: shootingPrompt,
                baseNegative: shootingNegative,
                width: enemyWidth,
                height: enemyHeight,
                steps: spriteSteps,
                metrics: metrics,
                onDone: tex => bundle.shootingEnemySkin = tex);
            if (bundle.shootingEnemySkin == null)
            {
                bundle.shootingEnemySkin = BuildProceduralEnemyFallback(enemyWidth, enemyHeight, "shooting");
                metrics.shootingEnemyFallbackUsed = true;
                metrics.fallbackCount++;
            }
            metrics.shootingEnemySeconds = Time.realtimeSinceStartup - _t0;
            metrics.shootingEnemyOk = bundle.shootingEnemySkin != null;
            Log($"      → {Info(bundle.shootingEnemySkin)}");

            if (IsStaleGeneration(version)) yield break;

        }

        // ── 6d. Boss enemy skin (level 5) ──────────────────────────────────
        if ((art & OptionalArt.Boss) != 0 && bundle.bossEnemySkin == null)
        {
            Log("[4/4d] Boss enemy skin...");
            ReportProgress(0.78f, "Generating boss...");
            _t0 = Time.realtimeSinceStartup;
            yield return RequestSpriteWithBackgroundRetries(
                label: "boss-enemy",
                basePrompt: bossPrompt,
                baseNegative: bossNegative,
                width: enemyWidth,
                height: enemyHeight,
                steps: Mathf.Max(spriteSteps, 20),
                metrics: metrics,
                onDone: tex => bundle.bossEnemySkin = tex);
            if (bundle.bossEnemySkin == null)
            {
                bundle.bossEnemySkin = BuildProceduralEnemyFallback(enemyWidth, enemyHeight, "shooting");
                metrics.bossFallbackUsed = true;
                metrics.fallbackCount++;
            }
            metrics.bossSeconds = Time.realtimeSinceStartup - _t0;
            metrics.bossOk = bundle.bossEnemySkin != null;
            Log($"      → {Info(bundle.bossEnemySkin)}");
        }

        if (IsStaleGeneration(version)) yield break;

        // ── 6e. Shooting projectile skin ───────────────────────────────────
        if ((art & OptionalArt.Shooting) != 0 && bundle.shootingProjectileSkin == null)
        {
            Log("[4/4e] Shooting projectile skin...");
            ReportProgress(0.80f, "Generating projectile...");
            string projectileTheme = string.IsNullOrWhiteSpace(Game.GameSessionState.BaseTheme)
                ? theme
                : Game.GameSessionState.BaseTheme;
            string projectilePrompt =
                $"small luminous energy bolt, compact solid core, crisp outline, centered 2D game icon, {plan.artDirection}, {projectileTheme}";
            string projectileNegative =
                "human, person, face, body, character, creature, weapon holder, hand, bullet casing, gun, multiple projectiles, sprite sheet, scenery, cropped, bloom, halo, lens flare, text, watermark";

            _t0 = Time.realtimeSinceStartup;
            yield return RequestSpriteWithBackgroundRetries(
                label: "shooting-projectile",
                basePrompt: projectilePrompt,
                baseNegative: projectileNegative,
                width: 256,
                height: 256,
                steps: Mathf.Max(16, pickupSteps),
                metrics: metrics,
                onDone: tex => bundle.shootingProjectileSkin = tex,
                cropMinRatio: 0.02f);

            if (bundle.shootingProjectileSkin == null)
            {
                bundle.shootingProjectileSkin = BuildProceduralProjectileFallback(128, projectileTheme);
                metrics.projectileFallbackUsed = true;
                metrics.fallbackCount++;
            }
            metrics.projectileSeconds = Time.realtimeSinceStartup - _t0;
            metrics.projectileOk = bundle.shootingProjectileSkin != null;
            Log($"      → {Info(bundle.shootingProjectileSkin)}");

            if (IsStaleGeneration(version)) yield break;

        }

        if ((art & OptionalArt.Pickup) != 0 && bundle.pickupSkin == null)
        {
            // ── Pickup skin ───────────────────────────────────────────────────
            Log("[4/4] Pickup skin...");
            ReportProgress(0.88f, "Generating pickups...");
            _t0 = Time.realtimeSinceStartup;
            yield return RequestSpriteWithBackgroundRetries(
                label: "pickup",
                basePrompt: plan.pickupPrompt,
                baseNegative: plan.pickupNegative,
                width: pickupSize,
                height: pickupSize,
                steps: pickupSteps,
                metrics: metrics,
                onDone: tex => bundle.pickupSkin = tex,
                cropMinRatio: 0.02f);

            if (bundle.pickupSkin == null && metrics.backendAvailable)
            {
                Log("      pickup: primary attempts failed, running emergency retry...");
                metrics.spriteRetryCount++;
                yield return RequestPickupEmergencyFallback(
                    normalizedTheme: Game.GameSessionState.BaseTheme,
                    steps: Mathf.Max(pickupSteps, 20),
                    metrics: metrics,
                    onDone: tex => bundle.pickupSkin = tex);
            }

            if (bundle.pickupSkin == null)
            {
                Log("      pickup: emergency retry failed, using procedural fallback icon.");
                bundle.pickupSkin = BuildProceduralPickupFallback(pickupSize);
                metrics.pickupFallbackUsed = true;
                metrics.fallbackCount++;
            }
            metrics.pickupSeconds = Time.realtimeSinceStartup - _t0;
            metrics.pickupOk = bundle.pickupSkin != null;
            Log($"      → {Info(bundle.pickupSkin)}");

        }

        if (IsStaleGeneration(version)) yield break;

        // ── Finalize metrics ────────────────────────────────────────
        metrics.totalGenerationSeconds = Time.realtimeSinceStartup - _genStart;
        UpdateBundleResults(bundle, art);

        // ── Done ───────────────────────────────────────────────────────────
        ReleaseGeneration();

        bool anySuccess = bundle.background != null ||
                  bundle.terrainTile != null ||
                  bundle.playerSkin != null ||
                  bundle.groundEnemySkin != null ||
                  bundle.flyingEnemySkin != null ||
                  bundle.shootingEnemySkin != null ||
                  bundle.bossEnemySkin != null ||
                  bundle.shootingProjectileSkin != null ||
                  bundle.pickupSkin != null;

        if (!anySuccess)
        {
            ReportProgress(1f, "Generation failed.");
            if (fireGlobalEvents) OnGenerationFailed?.Invoke(metrics.errorMessage);
            onFailed?.Invoke(metrics.errorMessage);
        }
        else
        {
            ReportProgress(1f, metrics.generationSucceeded ? "AI artwork ready." : "Level ready with substitute artwork.");
            Log("=== AiLevelPipeline DONE — bundle ready ===");
            if (fireGlobalEvents) OnBundleReady?.Invoke(bundle);
            onReady?.Invoke(bundle);
        }
    }

    private static void UpdateBundleResults(LevelBundle bundle, OptionalArt art)
    {
        var metrics = bundle.metrics;
        var previous = metrics.assets;
        metrics.assets = new System.Collections.Generic.List<Metrics.AssetResult>();
        metrics.acceptedModelAssets = 0;
        metrics.fallbackCount = 0;
        metrics.httpResponses = metrics.imageAttempts.FindAll(attempt => attempt.httpStatus > 0).Count;

        void Record(string asset, Texture2D texture, bool fallback, bool required = true)
        {
            if (!required) return;
            string source = texture == null ? "missing" : fallback ? "procedural" :
                metrics.imageAttempts.Exists(attempt => attempt.asset == asset && attempt.accepted) ? "sd" :
                previous.Find(result => result.asset == asset && result.source != "missing")?.source ??
                (asset == "player" && texture == Game.GameSessionState.LockedPlayerSkin &&
                    Game.GameSessionState.LockedPlayerSkinSource == "sd" ? "reused_sd" : "reused");
            if (source == "sd") metrics.acceptedModelAssets++;
            if (source == "procedural") metrics.fallbackCount++;
            metrics.assets.Add(new Metrics.AssetResult { asset = asset, source = source });
        }

        Record("background", bundle.background, false);
        Record("terrain", bundle.terrainTile, metrics.terrainFallbackUsed);
        Record("player", bundle.playerSkin, metrics.playerFallbackUsed);
        Record("ground-enemy", bundle.groundEnemySkin, metrics.groundEnemyFallbackUsed, (art & OptionalArt.Ground) != 0);
        Record("flying-enemy", bundle.flyingEnemySkin, metrics.flyingEnemyFallbackUsed, (art & OptionalArt.Flying) != 0);
        Record("shooting-enemy", bundle.shootingEnemySkin, metrics.shootingEnemyFallbackUsed, (art & OptionalArt.Shooting) != 0);
        Record("shooting-projectile", bundle.shootingProjectileSkin, metrics.projectileFallbackUsed, (art & OptionalArt.Shooting) != 0);
        Record("boss-enemy", bundle.bossEnemySkin, metrics.bossFallbackUsed, (art & OptionalArt.Boss) != 0);
        Record("pickup", bundle.pickupSkin, metrics.pickupFallbackUsed, (art & OptionalArt.Pickup) != 0);
        metrics.bundleComplete = bundle.IsComplete(art);
        // The scene can substitute its built-in backdrop when only the background is missing.
        metrics.bundlePlayable = bundle.terrainTile != null && bundle.playerSkin != null && bundle.Covers(art);
        metrics.generationSucceeded = !metrics.cancelled && metrics.bundleComplete &&
            metrics.assets.TrueForAll(result => result.source == "sd" || result.source == "reused_sd");
        if (!metrics.generationSucceeded && string.IsNullOrEmpty(metrics.errorMessage))
            metrics.errorMessage = !string.IsNullOrEmpty(metrics.backendError) ? metrics.backendError :
                "Some required artwork is missing or uses a procedural substitute.";
    }

    private static void ReportProgress(float value, string stage)
    {
        OnGenerationProgress?.Invoke(Mathf.Clamp01(value), stage ?? "Generating...");
    }

    // ── Plan loading ──────────────────────────────────────────────────────────

    private LevelPlan LoadPlan()
    {
        string json = PlayerPrefs.GetString(PlanPrefKey, "");
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var plan = JsonUtility.FromJson<LevelPlan>(json);
                if (plan != null && plan.IsValid)
                {
                    Log("Loaded LevelPlan from PlayerPrefs (Ollama).");
                    return plan;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[AiLevelPipeline] Could not parse stored plan: {ex.Message}");
            }
        }

        Log($"Using fallback plan for theme \"{theme}\".");
        string baseTheme = Game.GameSessionState.BaseTheme;
        int levelIndex = Game.GameSessionState.CurrentLevelIndex;
        int runSeed = Game.GameSessionState.RunSeed;

        if (string.IsNullOrWhiteSpace(baseTheme))
            baseTheme = theme;

        return FallbackPlan.For(baseTheme, levelIndex, runSeed);
    }

    // ── Single SD request ─────────────────────────────────────────────────────

    private IEnumerator RequestTexture(string prompt, string negative,
                                       int width, int height, int steps,
                                       bool tiling,
                                       Action<Texture2D> onDone,
                                       Metrics.GenerationMetrics metrics,
                                       string asset,
                                       float cfgScale = 7f)
    {
        if (!metrics.backendAvailable) yield break;
        // SD REQUIREMENT: Unity Inspector caches old values (like 128). Generating anything 
        // below 384-512 in SD creates compressed latent noise (the "chaos" you see). 
        // We MUST force a minimum of 512 here to override the Unity Editor's saved scene values.
        width  = Mathf.Max(512, RoundTo64(width));
        height = Mathf.Max(512, RoundTo64(height));
        bool fast = metrics.imageProfile == nameof(ImageProfile.DreamShaperLcm);
        steps = fast ? Mathf.Clamp(lcmSteps, 4, 12) : Mathf.Max(20, steps);
        cfgScale = fast ? Mathf.Clamp(lcmCfg, 1f, 2f) : cfgScale;
        int attemptIndex = metrics.imageAttempts.FindAll(a => a.asset == asset).Count;
        int seed = DeriveImageSeed(metrics.runSeed, metrics.levelIndex, asset, attemptIndex);

        var req = new A1111Txt2ImgRequest
        {
            prompt           = prompt,
            negative_prompt  = negative,
            width            = width,
            height           = height,
            steps            = steps,
            cfg_scale        = cfgScale,
            seed             = seed,
            sampler_name     = fast ? "LCM" : "DPM++ 2M",
            scheduler        = fast ? "Automatic" : "Karras",
            tiling           = tiling,
            do_not_save_samples = true,
            do_not_save_grid    = true,
            save_images         = false,
            override_settings   = new A1111OverrideSettings
            {
                sd_model_checkpoint = fast ? lcmCheckpoint : checkpoint
            },
            override_settings_restore_afterwards = false
        };

        var attempt = new Metrics.ImageAttempt
        {
            asset = asset, seed = seed, checkpoint = req.override_settings.sd_model_checkpoint,
            scheduler = req.scheduler, sampler = req.sampler_name, steps = steps, cfg = cfgScale,
            width = width, height = height, prompt = req.prompt, negativePrompt = req.negative_prompt
        };
        metrics.imageAttempts.Add(attempt);

        Texture2D result = null;
        float started = Time.realtimeSinceStartup;
        yield return sd.Txt2Img(req, tex => result = tex, error => attempt.rejection = error,
            info => attempt.actual = info, attempt);
        attempt.seconds = Time.realtimeSinceStartup - started;
        if (result != null && !StableDiffusion.MatchesCheckpoint(req.override_settings.sd_model_checkpoint, attempt.actual))
        {
            Destroy(result);
            result = null;
            attempt.rejection = "A1111 returned a different checkpoint.";
        }
        if (attempt.transport == "queue_busy")
        {
            metrics.backendAvailable = false;
            metrics.backendError = attempt.rejection;
        }
        if (result == null && string.IsNullOrEmpty(attempt.rejection))
            attempt.rejection = "No texture returned";
        if (!string.IsNullOrEmpty(attempt.rejection))
            Debug.LogWarning($"[AiLevelPipeline] {asset}: {attempt.rejection}");
        onDone?.Invoke(result);
    }

    private static int DeriveImageSeed(int runSeed, int level, string asset, int attempt)
    {
        return (int)(ThemeVariationComposer.Hash(asset, level, runSeed, attempt) & int.MaxValue);
    }

    private IEnumerator RequestSpriteWithBackgroundRetries(string label,
                                                           string basePrompt,
                                                           string baseNegative,
                                                           int width,
                                                           int height,
                                                           int steps,
                                                           Metrics.GenerationMetrics metrics,
                                                           Action<Texture2D> onDone,
                                                           float cropMinRatio = 0.055f)
    {
        if (!metrics.backendAvailable) yield break;
        basePrompt = StripBackgroundInstructions(basePrompt);
        baseNegative = baseNegative ?? "";
        var white = new SpriteBgAttempt("white", "plain solid white background",
            "colored backdrop, gradient, shadow", new Color32(255, 255, 255, 255), 22);
        var magenta = new SpriteBgAttempt("magenta", "flat hot magenta background",
            "white backdrop, gradient, shadow", new Color32(255, 0, 170, 255), 20);

        string subject = StripSceneContext(basePrompt);
        const string hardNegative =
            "multiple subjects, duplicates, sprite sheet, scenery, pedestal, diorama, halo, circular backdrop, badge, frame, text, watermark";
        bool icon = label == "pickup" || label == "shooting-projectile";
        bool hero = label == "player";
        string framing = icon ? "single isolated object, centered" : "isolated full body, feet visible, blank space around silhouette";

        for (int i = 0; i < 2; i++)
        {
            if (!metrics.backendAvailable) break;
            SpriteBgAttempt background = (i == 0) != hero ? white : magenta;
            if (i == 1)
            {
                string prior = metrics.imageAttempts[metrics.imageAttempts.Count - 1].rejection;
                if (prior == "tiny foreground" || prior == "blank image")
                    framing = icon ? "large centered object, fills most of canvas" : "large full-body character, head and feet visible";
                else if (prior == "background dominates mask" || prior == "opaque corners after cleanup")
                    framing = "single subject, generous empty margins";
                else if (prior == "featureless dark hero")
                    framing = "bright front-lit face and clothing, clearly visible details";
                else if (prior == "cropped portrait silhouette")
                    framing = icon ? "one complete inanimate object with space beneath it" : "head to toes, separated feet, air below the figure";
            }

            string prompt = $"{subject}, {framing}, {background.PromptBg}";
            string negative = $"{baseNegative}, {hardNegative}, {background.NegativeBg}";
            Texture2D raw = null;
            yield return RequestTexture(prompt, negative, width, height, steps, false,
                tex => raw = tex, metrics, label, cfgScale: i == 0 ? 7f : 8f);

            var attempt = metrics.imageAttempts[metrics.imageAttempts.Count - 1];
            if (i > 0)
                metrics.spriteRetryCount++;
            if (raw == null)
                continue;

            Color32 key = AI.TextureUtils.CornersMostlyNearColor(raw, background.KeyColor,
                threshold: background.KeyThreshold + 6, ratio: 0.55f)
                ? background.KeyColor : AI.TextureUtils.EstimateCornerColor(raw);
            if (AI.TextureUtils.IsMostlyNearColor(raw, key, threshold: background.KeyThreshold + 12, ratio: 0.90f))
            {
                attempt.rejection = "blank image";
                Destroy(raw);
                continue;
            }

            bool cleaned = false;
            if (useRembgForSpriteCleanup && rembgClient != null && rembgClient.IsEnabled)
            {
                Texture2D mask = null;
                _unprocessedSprite = raw;
                yield return rembgClient.RemoveBackground(raw, tex => mask = tex,
                    error => Log($"      {label}: rembg unavailable ({error}); using color key."));
                _unprocessedSprite = null;
                if (mask != null)
                {
                    if (HasUsefulAlpha(mask) && !AI.TextureUtils.HasOpaqueCorners(mask, alphaThreshold: 12))
                    {
                        Destroy(raw);
                        raw = mask;
                        cleaned = true;
                    }
                    else
                        Destroy(mask);
                }
            }
            attempt.maskMethod = cleaned ? "rembg" : "color_key";

            if (!cleaned)
            {
                AI.TextureUtils.RemoveBackgroundByColorKey(raw, key, threshold: background.KeyThreshold + 12,
                    edgeThreshold: background.KeyThreshold + 22, edgePasses: 2);
                if (AI.TextureUtils.HasOpaqueCorners(raw, alphaThreshold: 12))
                    AI.TextureUtils.RemoveResidualCornerBackground(raw, threshold: 42, edgeThreshold: 58, maxPasses: 2);
            }

            AI.TextureUtils.KeepDominantOpaqueComponent(raw);
            AI.TextureUtils.FeatherAlphaEdges(raw, radius: 1);
            MeasureSprite(raw, attempt);
            Texture2D crop = AI.TextureUtils.CropToOpaqueBounds(raw);
            if (attempt.foregroundCoverage < cropMinRatio || crop == null || crop.width < 18 || crop.height < 18)
                attempt.rejection = "tiny foreground";
            else if (attempt.foregroundCoverage > (hero ? 0.70f : 0.62f))
                attempt.rejection = "background dominates mask";
            else if (AI.TextureUtils.HasOpaqueCorners(raw, alphaThreshold: 12, cornerSize: 10, opaqueRatio: hero ? 0.065f : 0.02f))
                attempt.rejection = "opaque corners after cleanup";
            else if (label != "flying-enemy" && label != "shooting-projectile" && AI.TextureUtils.LooksLikeCroppedPortrait(crop, icon))
                attempt.rejection = "cropped portrait silhouette";
            else if (hero && !AI.TextureUtils.TryImproveHeroReadability(crop))
                attempt.rejection = "featureless dark hero";

            if (crop != raw)
                Destroy(raw);
            if (string.IsNullOrEmpty(attempt.rejection))
            {
                attempt.accepted = true;
                Log($"      {label}: attempt {i + 1} ({background.Name}) accepted, {crop.width}x{crop.height}, coverage={attempt.foregroundCoverage:P0}");
                onDone?.Invoke(crop);
                yield break;
            }

            if (crop != null)
                Destroy(crop);
            Debug.LogWarning($"[AiLevelPipeline] {label} attempt {i + 1}: {attempt.rejection}");
        }

        onDone?.Invoke(null);
    }

    private static void MeasureSprite(Texture2D texture, Metrics.ImageAttempt attempt)
    {
        Color32[] pixels = texture.GetPixels32();
        int visible = 0;
        int translucent = 0;
        foreach (Color32 pixel in pixels)
        {
            if (pixel.a < 13) continue;
            visible++;
            if (pixel.a < 243) translucent++;
        }
        attempt.foregroundCoverage = (float)visible / pixels.Length;
        attempt.translucentEdgeCoverage = visible == 0 ? 0f : (float)translucent / visible;
    }

    // ── Utilities ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Returns true if the texture has a meaningful alpha channel —
    /// some transparent pixels (background removed) and some opaque pixels (subject).
    /// Rejects fully opaque or fully transparent images.
    /// </summary>
    private static bool HasUsefulAlpha(Texture2D tex)
    {
        if (tex == null || !tex.isReadable) return false;

        Color32[] px = tex.GetPixels32();
        if (px == null || px.Length == 0) return false;

        int transparent = 0;
        int opaque      = 0;

        for (int i = 0; i < px.Length; i++)
        {
            if (px[i].a < 16)  transparent++;
            if (px[i].a > 220) opaque++;
        }

        float transparentRatio = (float)transparent / px.Length;
        float opaqueRatio      = (float)opaque      / px.Length;

        return transparentRatio > 0.05f && opaqueRatio > 0.01f;
    }

    private static int RoundTo64(int v) => Mathf.Max(64, Mathf.RoundToInt(v / 64f) * 64);

    private static bool AcceptTerrain(Texture2D texture, Metrics.GenerationMetrics metrics)
    {
        if (texture == null)
            return false;
        if (!Level.LevelAssembler.IsWeakTerrainTexture(texture))
        {
            metrics.imageAttempts[^1].accepted = true;
            return true;
        }

        metrics.imageAttempts[^1].rejection = "terrain lacks usable repeating surface detail";
        return false;
    }

    private IEnumerator RequestPickupEmergencyFallback(string normalizedTheme,
                                                       int steps,
                                                       Metrics.GenerationMetrics metrics,
                                                       Action<Texture2D> onDone)
    {
        string safeTheme = string.IsNullOrWhiteSpace(normalizedTheme) ? "fantasy" : normalizedTheme.Trim().ToLowerInvariant();
        if (!metrics.backendAvailable) yield break;
        string prompt =
            $"one single collectible item symbol (theme: {safeTheme}), centered, clean silhouette, iconic shape, " +
            "uniform pure white background, no holder, no pedestal, no frame";
        string negative =
            "multiple items, sprite sheet, reference sheet, collage, background scene, landscape, character, creature, " +
            "text, logo, watermark, frame, border, pedestal, stand";

        Texture2D raw = null;
        yield return RequestTexture(
            prompt,
            negative,
            pickupSize,
            pickupSize,
            steps,
            tiling: false,
            tex => raw = tex, metrics, "pickup",
            cfgScale: 9.0f);

        if (raw == null)
        {
            onDone?.Invoke(null);
            yield break;
        }

        AI.TextureUtils.RemoveBackgroundByColorKey(raw, new Color32(255, 255, 255, 255), threshold: 28, edgeThreshold: 44, edgePasses: 2);
        AI.TextureUtils.RemoveResidualCornerBackground(raw, threshold: 44, edgeThreshold: 60, maxPasses: 2);
        AI.TextureUtils.KeepDominantOpaqueComponent(raw);
        AI.TextureUtils.FeatherAlphaEdges(raw, radius: 1);

        Texture2D cropped = AI.TextureUtils.CropToOpaqueBounds(raw, alphaThreshold: 10, padding: 8);
        if (cropped != null &&
            AI.TextureUtils.HasOpaqueCoverage(cropped, alphaThreshold: 12, minRatio: 0.03f, minPixels: 48) &&
            !AI.TextureUtils.LooksLikeCroppedPortrait(cropped, true) &&
            !AI.TextureUtils.HasOpaqueCorners(cropped, alphaThreshold: 12, cornerSize: 8, opaqueRatio: 0.01f))
        {
            metrics.imageAttempts[^1].accepted = true;
            metrics.imageAttempts[^1].maskMethod = "color_key";
            MeasureSprite(raw, metrics.imageAttempts[metrics.imageAttempts.Count - 1]);
            if (cropped != raw)
                Destroy(raw);
            onDone?.Invoke(cropped);
            yield break;
        }

        metrics.imageAttempts[metrics.imageAttempts.Count - 1].rejection = "emergency sprite failed alpha validation";
        if (cropped != raw && cropped != null)
            Destroy(cropped);
        Destroy(raw);
        onDone?.Invoke(null);
    }

    private static Texture2D BuildProceduralPlayerFallback(int width, int height, string palette)
    {
        int w = Mathf.Clamp(width, 128, 512);
        int h = Mathf.Clamp(height, 128, 512);

        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
        tex.hideFlags = HideFlags.HideAndDontSave;
        tex.filterMode = FilterMode.Bilinear;
        tex.wrapMode = TextureWrapMode.Clamp;

        Color body = new Color(0.35f, 0.68f, 0.92f);
        Color accent = new Color(0.93f, 0.64f, 0.26f);
        if (AI.TextureUtils.TryPalette(palette, out Color a, out Color b))
        {
            body = Color.Lerp(a, new Color(1f, 0.92f, 0.64f), 0.36f);
            accent = Color.Lerp(b, new Color(1f, 0.84f, 0.50f), 0.46f);
        }
        Color32 armorLight = Color.Lerp(body, Color.white, 0.32f);
        Color32 boots = Color.Lerp(body, new Color(0.08f, 0.10f, 0.16f), 0.52f);
        Color32 visor = new Color32(252, 221, 143, 255);
        var pixels = new Color32[w * h];

        int cx = w / 2;
        int unit = Mathf.Max(8, Mathf.Min(w, h) / 11);
        int foot = Mathf.RoundToInt(h * 0.12f);
        int waist = foot + unit * 3;
        int shoulder = waist + unit * 3;
        int headY = shoulder + unit * 2;

        FillRect(pixels, w, h, cx - unit, foot, unit, unit * 4, boots);
        FillRect(pixels, w, h, cx + 2, foot + unit / 2, unit, unit * 4, boots);
        FillRect(pixels, w, h, cx - unit, foot, unit + unit / 3, unit / 2, accent);
        FillRect(pixels, w, h, cx + 2, foot + unit / 2, unit + unit / 2, unit / 2, accent);
        FillRect(pixels, w, h, cx - unit * 2, waist + unit, unit, unit * 3, boots);
        FillRect(pixels, w, h, cx + unit, waist + unit / 2, unit, unit * 2, body);
        FillRect(pixels, w, h, cx - unit, waist, unit * 2, unit * 4, body);
        FillRect(pixels, w, h, cx - unit, waist + unit, unit * 2, unit / 2, accent);
        FillRect(pixels, w, h, cx + unit / 3, waist + unit * 2, unit / 2, unit * 2, armorLight);
        FillCircle(pixels, w, h, cx, headY, unit + unit / 4, body);
        FillRect(pixels, w, h, cx - unit / 5, headY, unit + unit / 4, unit / 3, visor);

        tex.SetPixels32(pixels);
        tex.Apply(false);
        var cropped = AI.TextureUtils.CropToOpaqueBounds(tex);
        if (cropped == tex || cropped == null) return tex;
        Destroy(tex);
        return cropped;
    }

    private static Texture2D BuildProceduralPickupFallback(int size)
    {
        int s = Mathf.Clamp(size, 64, 256);
        var tex = new Texture2D(s, s, TextureFormat.RGBA32, false);
        tex.hideFlags = HideFlags.HideAndDontSave;
        tex.filterMode = FilterMode.Bilinear;
        tex.wrapMode = TextureWrapMode.Clamp;

        Color32 clear = new Color32(0, 0, 0, 0);
        Color32 fill = new Color32(255, 210, 64, 255);
        Color32 glow = new Color32(255, 240, 170, 255);
        Color32 outline = new Color32(140, 88, 12, 255);

        var px = new Color32[s * s];
        for (int i = 0; i < px.Length; i++) px[i] = clear;

        int cx = s / 2;
        int cy = s / 2;
        int r = Mathf.Max(10, Mathf.RoundToInt(s * 0.20f));

        // Diamond gem
        for (int y = 0; y < s; y++)
        {
            int dy = Mathf.Abs(y - cy);
            int half = Mathf.Max(0, r - dy);
            int x0 = Mathf.Max(0, cx - half);
            int x1 = Mathf.Min(s - 1, cx + half);
            for (int x = x0; x <= x1; x++)
                px[y * s + x] = fill;
        }

        // Inner glow
        int innerR = Mathf.Max(4, r - 4);
        for (int y = 0; y < s; y++)
        {
            int dy = Mathf.Abs(y - cy);
            int half = Mathf.Max(0, innerR - dy);
            int x0 = Mathf.Max(0, cx - half);
            int x1 = Mathf.Min(s - 1, cx + half);
            for (int x = x0; x <= x1; x++)
                px[y * s + x] = glow;
        }

        // Outline
        var outPx = new Color32[px.Length];
        System.Array.Copy(px, outPx, px.Length);
        for (int y = 1; y < s - 1; y++)
        {
            for (int x = 1; x < s - 1; x++)
            {
                int idx = y * s + x;
                if (px[idx].a > 0) continue;
                bool near = px[idx - 1].a > 0 || px[idx + 1].a > 0 || px[idx - s].a > 0 || px[idx + s].a > 0;
                if (near) outPx[idx] = outline;
            }
        }

        tex.SetPixels32(outPx);
        tex.Apply(false, false);
        return tex;
    }

    private static Texture2D BuildProceduralProjectileFallback(int size, string theme)
    {
        int s = Mathf.Clamp(size, 32, 128);
        var tex = new Texture2D(s, s, TextureFormat.RGBA32, false);
        tex.hideFlags = HideFlags.HideAndDontSave;
        tex.filterMode = FilterMode.Bilinear;
        tex.wrapMode = TextureWrapMode.Clamp;

        Color32 clear = new Color32(0, 0, 0, 0);
        Color32 core = new Color32(255, 150, 40, 255);
        Color32 rim = new Color32(255, 235, 160, 255);

        string t = string.IsNullOrWhiteSpace(theme) ? "" : theme.ToLowerInvariant();
        if (t.Contains("ice") || t.Contains("frost"))
        {
            core = new Color32(90, 180, 255, 255);
            rim = new Color32(210, 245, 255, 255);
        }
        else if (t.Contains("dark") || t.Contains("shadow"))
        {
            core = new Color32(140, 70, 220, 255);
            rim = new Color32(220, 170, 255, 255);
        }
        else if (t.Contains("nature") || t.Contains("forest"))
        {
            core = new Color32(80, 200, 100, 255);
            rim = new Color32(200, 250, 170, 255);
        }

        var px = new Color32[s * s];
        for (int i = 0; i < px.Length; i++) px[i] = clear;

        int cx = s / 2;
        int cy = s / 2;
        int rx = Mathf.RoundToInt(s * 0.28f);
        int ry = Mathf.RoundToInt(s * 0.16f);

        for (int y = 0; y < s; y++)
        {
            int dy = y - cy;
            for (int x = 0; x < s; x++)
            {
                int dx = x - cx;
                float n = (dx * dx) / (float)(rx * rx) + (dy * dy) / (float)(ry * ry);
                if (n <= 1f)
                {
                    float glow = Mathf.Clamp01(1f - n);
                    px[y * s + x] = Color32.Lerp(core, rim, glow);
                }
            }
        }

        tex.SetPixels32(px);
        tex.Apply(false, false);
        return tex;
    }

    private static void FillRect(Color32[] px, int w, int h, int x0, int y0, int rw, int rh, Color32 c)
    {
        int minX = Mathf.Clamp(x0, 0, w - 1);
        int minY = Mathf.Clamp(y0, 0, h - 1);
        int maxX = Mathf.Clamp(x0 + rw, 0, w);
        int maxY = Mathf.Clamp(y0 + rh, 0, h);
        for (int y = minY; y < maxY; y++)
            for (int x = minX; x < maxX; x++)
                px[y * w + x] = c;
    }

    private static void FillCircle(Color32[] px, int w, int h, int cx, int cy, int r, Color32 c)
    {
        int r2 = r * r;
        int minY = Mathf.Max(0, cy - r);
        int maxY = Mathf.Min(h - 1, cy + r);
        int minX = Mathf.Max(0, cx - r);
        int maxX = Mathf.Min(w - 1, cx + r);

        for (int y = minY; y <= maxY; y++)
        {
            int dy = y - cy;
            for (int x = minX; x <= maxX; x++)
            {
                int dx = x - cx;
                if (dx * dx + dy * dy <= r2)
                    px[y * w + x] = c;
            }
        }
    }

    private static string Info(Texture2D t)     => t != null ? $"{t.width}x{t.height} OK" : "NULL";
    private static string Truncate(string s, int n) => s?.Length > n ? s.Substring(0, n) + "…" : s ?? "";

    private static Texture2D BuildProceduralEnemyFallback(int width, int height, string enemyType)
    {
        var tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
        tex.hideFlags = HideFlags.HideAndDontSave;

        var fill = new Color32(80, 120, 200, 255);    // Blue base
        var accent = new Color32(255, 200, 50, 255);   // Gold accent
        
        if (enemyType == "flying")
        {
            fill = new Color32(150, 100, 200, 255);    // Purple for flying
            accent = new Color32(255, 150, 200, 255);  // Light purple accent
        }
        else if (enemyType == "shooting")
        {
            fill = new Color32(180, 80, 80, 255);      // Red for shooting
            accent = new Color32(255, 150, 100, 255);  // Orange accent
        }

        var px = new Color32[width * height];
        for (int i = 0; i < px.Length; i++)
            px[i] = new Color32(255, 255, 255, 0);    // Transparent background

        // Draw a simple creature shape (rounded rectangle body + circle head)
        int bodyW = Mathf.RoundToInt(width * 0.35f);
        int bodyH = Mathf.RoundToInt(height * 0.45f);
        int bodyX = (width - bodyW) / 2;
        int bodyY = Mathf.RoundToInt(height * 0.35f);

        FillRect(px, width, height, bodyX, bodyY, bodyW, bodyH, fill);

        // Head (circle)
        int headR = Mathf.RoundToInt(width * 0.18f);
        int headX = width / 2;
        int headY = Mathf.RoundToInt(height * 0.22f);
        FillCircle(px, width, height, headX, headY, headR, fill);

        // Eyes (accent circles)
        int eyeR = Mathf.Max(2, headR / 3);
        int eyeY = headY - headR / 4;
        int eyeX1 = headX - headR / 2;
        int eyeX2 = headX + headR / 2;
        FillCircle(px, width, height, eyeX1, eyeY, eyeR, accent);
        FillCircle(px, width, height, eyeX2, eyeY, eyeR, accent);

        tex.SetPixels32(px);
        tex.Apply(false, false);
        return tex;
    }

    // ── Terrain prompt builders ────────────────────────────────────────────────

    private string BuildStrictTerrainPrompt(LevelPlan plan)
    {
        string safeTheme = string.IsNullOrWhiteSpace(Game.GameSessionState.BaseTheme)
            ? theme
            : Game.GameSessionState.BaseTheme;

        string material = string.IsNullOrWhiteSpace(plan.terrainMaterial)
            ? "durable stone composite platform material"
            : plan.terrainMaterial.Trim();

        string palette = string.IsNullOrWhiteSpace(plan.terrainPalette)
            ? $"{safeTheme} inspired colors"
            : plan.terrainPalette.Trim();

        return $"2D platform tile material, continuous {material}, {palette}, " +
               "clear medium-scale surface detail, even front lighting, edge-to-edge repeating surface";
    }

    // ── Sprite prompt sanitizers ──────────────────────────────────────────────

    private static string StripBackgroundInstructions(string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return "";

        string p = prompt;

        string[] remove =
        {
            "isolated on pure white background",
            "pure white background",
            "white background",
            "uniform flat solid-color background",
            "flat solid-color background",
            "solid-color background",
            "transparent background",
            "plain background"
        };

        foreach (string r in remove)
            p = p.Replace(r, "", StringComparison.OrdinalIgnoreCase);

        return p.Trim().Trim(',', '.', ' ');
    }

    /// <summary>
    /// Strips location/scene-setting phrases that cause SD to render a full environment
    /// instead of an isolated character on a solid background.
    /// </summary>
    private static string StripSceneContext(string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return "";
        string p = prompt;

        string[] remove =
        {
            "with background",
            "background scene",
            "full scene",
            "with scenery",
            "scenic view",
            "panoramic",
            "portrait",
            "headshot",
            "profile picture",
            "character portrait",
            "card art",
            "trading card",
            "icon card",
            "with floor",
            "on floor",
            "standing on platform",
            "with shadow",
            "with backdrop",
        };

        foreach (string r in remove)
            p = p.Replace(r, "", StringComparison.OrdinalIgnoreCase);

        return p.Trim().Trim(',', '.', ' ');
    }

    private void Log(string msg)
    {
        if (enableDebugLogs) Debug.Log($"[AiLevelPipeline] {msg}");
    }
}
