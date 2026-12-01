using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.Tilemaps;
using UnityEngine.UI;
using TMPro;

/// <summary>
/// Builds MainMenu.unity and Game.unity from scratch.
/// Run via menu:  PlatformerAI ► Setup All Scenes
/// </summary>
public static class PlatformerSceneSetup
{
    private const string GamePath     = "Assets/Scenes/Game.unity";
    private const string MainMenuPath = "Assets/Scenes/MainMenu.unity";
    private const int    GroundLayer  = 6;
    private const int    PlayerLayer  = 7;

    [MenuItem("PlatformerAI/\u25BA Setup All Scenes")]
    public static void SetupAll()
    {
        if (!EditorUtility.DisplayDialog("PlatformerAI Scene Setup",
            "This will OVERWRITE Game.unity and MainMenu.unity.\nProceed?",
            "Yes, create scenes", "Cancel"))
            return;

        BuildGameScene();
        BuildMainMenuScene();
        RegisterBuildSettings();
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log("[PlatformerSceneSetup] Done! Both scenes created.");
    }

    [System.Obsolete("Use SetupAll() - it already creates and wires LevelGenerator.")]
    public static void AddLevelGeneratorToScene()
    {
        Debug.LogWarning("[PlatformerSceneSetup] AddLevelGeneratorToScene is deprecated. Running SetupAll instead.");
        SetupAll();
    }

    static Tilemap FindTilemap(string goName)
    {
        foreach (var tm in Object.FindObjectsByType<Tilemap>(FindObjectsSortMode.None))
            if (tm.gameObject.name == goName) return tm;
        return null;
    }

    // ======================================================================
    //  GAME SCENE
    // ======================================================================
    static void BuildGameScene()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        // ── Camera ─────────────────────────────────────────────────────────
        var camGo = new GameObject("Main Camera");
        camGo.tag = "MainCamera";
        var cam = camGo.AddComponent<Camera>();
        cam.clearFlags       = CameraClearFlags.SolidColor;
        cam.backgroundColor  = new Color(0.08f, 0.08f, 0.12f);
        cam.orthographic     = true;
        cam.orthographicSize = 9f;
        cam.depth            = -1;
        camGo.transform.position = new Vector3(0, 3, -10);
        camGo.AddComponent<AudioListener>();
        camGo.AddComponent<UniversalAdditionalCameraData>();
        var camFollow = camGo.AddComponent<Player.CameraFollow>();

        // ── Global Light ───────────────────────────────────────────────────
        var lightGo = new GameObject("Global Light 2D");
        var l2d     = lightGo.AddComponent<Light2D>();
        l2d.lightType = Light2D.LightType.Global;
        l2d.intensity = 1f;

        // ── AI Pipeline ─────────────────────────────────────────────────────
        var aiGo = new GameObject("AiPipeline");
        var sd   = aiGo.AddComponent<StableDiffusion>();
        var pipe = aiGo.AddComponent<AiLevelPipeline>();
        SetRef(pipe, "sd", sd);

        // ── Level root ─────────────────────────────────────────────────────
        var levelRoot = new GameObject("Level");

        var bgGo = new GameObject("Background");
        bgGo.transform.SetParent(levelRoot.transform);
        bgGo.transform.position = new Vector3(0, 3, 10); // Z=10 renders behind everything
        var bgSr = bgGo.AddComponent<SpriteRenderer>();
        bgSr.sortingOrder = -100; // behind all other sprites
        // ParallaxBackground keeps the sprite full-screen and scrolls slowly
        var parallax = bgGo.AddComponent<Level.ParallaxBackground>();
        parallax.parallaxFactor   = 0.9f;   // background falls slowly behind as player traverses level
        parallax.verticalParallax = 0f;
        parallax.maxLevelWidth    = 110f;   // ~100 tiles + small margin

        var gridGo = new GameObject("Grid");
        gridGo.transform.SetParent(levelRoot.transform);
        gridGo.AddComponent<Grid>();

        var terrainGo  = MakeSolidTilemap(gridGo.transform, "Terrain_Tilemap");
        var hazardGo   = MakeHazardTilemap(gridGo.transform, "Hazard_Tilemap");

        var terrainTm  = terrainGo.GetComponent<Tilemap>();

        // Level Exit  (LevelGenerator fills the tilemap at runtime — no static terrain here)
        var exitGo        = new GameObject("LevelExit");
        exitGo.transform.SetParent(levelRoot.transform);
        exitGo.transform.position = new Vector3(13, 2, 0);
        var exitCol       = exitGo.AddComponent<BoxCollider2D>();
        exitCol.isTrigger = true;
        exitCol.size      = new Vector2(1.5f, 4f);
        var exitSr        = exitGo.AddComponent<SpriteRenderer>();
        exitSr.sprite     = MakePlaceholderSprite(new Color(0f, 1f, 0.4f, 0.5f), 48, 128, 32f);
        exitGo.AddComponent<Level.LevelExit>();

        // ── Player ─────────────────────────────────────────────────────────
        var playerGo = new GameObject("Player");
        playerGo.tag   = "Player";
        playerGo.layer = PlayerLayer;
        playerGo.transform.position = new Vector3(-8, 1.9f, 0); // y=1.9 → bottom at y=1.0 (top of ground tile)

        var playerSr = playerGo.AddComponent<SpriteRenderer>();
        playerSr.sprite       = MakePlaceholderSprite(Color.cyan, 64, 128, 64f); // 1×2 unity units
        playerSr.sortingOrder = 5;

        var playerRb = playerGo.AddComponent<Rigidbody2D>();
        playerRb.bodyType               = RigidbodyType2D.Dynamic;
        playerRb.gravityScale           = 3f;
        playerRb.freezeRotation         = true;
        playerRb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;
        playerRb.interpolation          = RigidbodyInterpolation2D.Interpolate;

        var playerCol  = playerGo.AddComponent<CapsuleCollider2D>();
        playerCol.size = new Vector2(0.9f, 1.8f); // slightly smaller than 1×2 sprite for tight-but-fair feel

        playerGo.AddComponent<Player.PlayerHealth>();

        var gcGo = new GameObject("GroundCheck");
        gcGo.transform.SetParent(playerGo.transform);
        gcGo.transform.localPosition = new Vector3(0, -0.95f, 0); // just below bottom of capsule (half=0.9)

        var pm = playerGo.AddComponent<Player.PlayerMovement2D>();
        SetRef(pm,   "groundCheck",  gcGo.transform);
        SetLayerMask(pm, "groundLayers", GroundLayer);
        SetFloat(pm, "jumpForce", 15f); // 15²/(2×29.43)≈3.8 tiles — clears 3-tile platforms

        SetRef(camFollow, "target", playerGo.transform);

        // ── Ground enemies (pool of 5 — LevelGenerator activates as many as needed) ──
        const int EnemyCount  = 5;
        var enemyParent       = new GameObject("Enemies");
        var enemySrs          = new SpriteRenderer[EnemyCount];
        var enemyTransforms   = new Transform[EnemyCount];
        for (int i = 0; i < EnemyCount; i++)
        {
            var e  = new GameObject($"Enemy{i + 1}");
            e.layer = GroundLayer;
            e.transform.SetParent(enemyParent.transform);
            // Stagger initial positions far apart so physics doesn't conflict before generator moves them
            e.transform.position = new Vector3(500f + i * 10f, -100f, 0f);
            var esr  = e.AddComponent<SpriteRenderer>();
            esr.sprite       = MakePlaceholderSprite(Color.red, 64, 128, 64f);
            esr.sortingOrder = 4;
            var erb  = e.AddComponent<Rigidbody2D>();
            erb.bodyType       = RigidbodyType2D.Dynamic;
            erb.gravityScale   = 3f;
            erb.freezeRotation = true;
            var ecol = e.AddComponent<CapsuleCollider2D>();
            ecol.size      = new Vector2(0.9f, 1.8f);
            ecol.isTrigger = true;
            e.AddComponent<Gameplay.EnemyController>();
            enemySrs[i]        = esr;
            enemyTransforms[i] = e.transform;
        }

        // ── Flying enemies (pool of 3) ───────────────────────────────────────
        const int FlyingEnemyCount = 3;
        var flyingParent           = new GameObject("FlyingEnemies");
        var flyingEnemySrs         = new SpriteRenderer[FlyingEnemyCount];
        var flyingEnemyTransforms  = new Transform[FlyingEnemyCount];
        for (int i = 0; i < FlyingEnemyCount; i++)
        {
            var e = new GameObject($"FlyingEnemy{i + 1}");
            e.layer = GroundLayer;
            e.transform.SetParent(flyingParent.transform);
            e.transform.position = new Vector3(700f + i * 10f, -100f, 0f);

            var esr = e.AddComponent<SpriteRenderer>();
            esr.sprite = MakePlaceholderSprite(new Color(1f, 0.45f, 0.2f), 64, 96, 64f);
            esr.sortingOrder = 4;

            var rb = e.AddComponent<Rigidbody2D>();
            rb.bodyType = RigidbodyType2D.Kinematic;
            rb.gravityScale = 0f;
            rb.freezeRotation = true;

            var ecol = e.AddComponent<CapsuleCollider2D>();
            ecol.size = new Vector2(0.8f, 1.4f);
            ecol.isTrigger = true;

            e.AddComponent<Gameplay.FlyingEnemyController>();
            e.SetActive(false);

            flyingEnemySrs[i] = esr;
            flyingEnemyTransforms[i] = e.transform;
        }

        // ── Shooting enemies (pool of 3) ─────────────────────────────────────
        const int ShootingEnemyCount = 3;
        var shootingParent           = new GameObject("ShootingEnemies");
        var shootingEnemySrs         = new SpriteRenderer[ShootingEnemyCount];
        var shootingEnemyTransforms  = new Transform[ShootingEnemyCount];
        for (int i = 0; i < ShootingEnemyCount; i++)
        {
            var e = new GameObject($"ShootingEnemy{i + 1}");
            e.layer = GroundLayer;
            e.transform.SetParent(shootingParent.transform);
            e.transform.position = new Vector3(900f + i * 10f, -100f, 0f);

            var esr = e.AddComponent<SpriteRenderer>();
            esr.sprite = MakePlaceholderSprite(new Color(1f, 0.2f, 0.2f), 64, 128, 64f);
            esr.sortingOrder = 4;

            var solid = e.AddComponent<CapsuleCollider2D>();
            solid.size = new Vector2(0.8f, 1.8f);
            solid.isTrigger = false;

            var trigger = e.AddComponent<CapsuleCollider2D>();
            trigger.size = new Vector2(0.8f, 1.8f);
            trigger.isTrigger = true;

            e.AddComponent<Gameplay.ShootingEnemyController>();
            e.SetActive(false);

            shootingEnemySrs[i] = esr;
            shootingEnemyTransforms[i] = e.transform;
        }

        // ── Boss enemy (level 5+) ────────────────────────────────────────────
        var bossGo = new GameObject("BossEnemy");
        bossGo.layer = GroundLayer;
        bossGo.transform.SetParent(enemyParent.transform);
        bossGo.transform.position = new Vector3(1200f, -100f, 0f);
        bossGo.transform.localScale = new Vector3(1.6f, 1.6f, 1f);

        var bossSr = bossGo.AddComponent<SpriteRenderer>();
        bossSr.sprite = MakePlaceholderSprite(new Color(0.55f, 0.05f, 0.05f), 96, 160, 64f);
        bossSr.sortingOrder = 6;

        var bossRb = bossGo.AddComponent<Rigidbody2D>();
        bossRb.bodyType = RigidbodyType2D.Dynamic;
        bossRb.gravityScale = 3f;
        bossRb.freezeRotation = true;

        var bossCol = bossGo.AddComponent<CapsuleCollider2D>();
        bossCol.size = new Vector2(0.95f, 1.9f);
        bossCol.isTrigger = true;

        bossGo.AddComponent<Gameplay.BossController>();
        bossGo.SetActive(false);

        // ── Pickups (pool of 5) ─────────────────────────────────────────────
        const int PickupCount  = 5;
        var pickupParent       = new GameObject("Pickups");
        var pickupSrs          = new SpriteRenderer[PickupCount];
        var pickupTransformArr = new Transform[PickupCount];
        for (int i = 0; i < PickupCount; i++)
        {
            var p  = new GameObject($"Pickup{i + 1}");
            p.transform.SetParent(pickupParent.transform);
            p.transform.position = new Vector3(500f + i * 10f, -100f, 0f);
            var psr  = p.AddComponent<SpriteRenderer>();
            psr.sprite       = MakePlaceholderSprite(new Color(1f, 0.85f, 0f), 64, 64, 64f);
            psr.sortingOrder = 4;
            var pcol = p.AddComponent<CircleCollider2D>();
            pcol.radius    = 0.45f;
            pcol.isTrigger = true;
            p.AddComponent<Gameplay.PickupController>();
            pickupSrs[i]          = psr;
            pickupTransformArr[i] = p.transform;
        }

        // ── LevelAssembler (wire all targets including pickups) ──────────────
        var laGo      = new GameObject("LevelAssembler");
        var assembler = laGo.AddComponent<Level.LevelAssembler>();
        SetRef(assembler, "backgroundRenderer", bgSr);
        SetRef(assembler, "terrainTilemap",     terrainTm);
        SetRef(assembler, "playerRenderer",     playerSr);
        SetRef(assembler, "enemyRenderers",  enemySrs);
        SetRef(assembler, "flyingEnemyRenderers", flyingEnemySrs);
        SetRef(assembler, "shootingEnemyRenderers", shootingEnemySrs);
        SetRef(assembler, "bossRenderer", bossSr);
        SetRef(assembler, "pickupRenderers", pickupSrs);

        // ── LevelGenerator ─────────────────────────────────────────────────
        var lgGo     = new GameObject("LevelGenerator");
        var levelGen = lgGo.AddComponent<Level.LevelGenerator>();
        SetRef(levelGen, "terrainTilemap",   terrainTm);
        SetRef(levelGen, "playerTransform",  playerGo.transform);
        SetRef(levelGen, "enemyTransforms",  enemyTransforms);
        SetRef(levelGen, "flyingEnemyTransforms", flyingEnemyTransforms);
        SetRef(levelGen, "shootingEnemyTransforms", shootingEnemyTransforms);
        SetRef(levelGen, "bossTransform", bossGo.transform);
        SetRef(levelGen, "pickupTransforms", pickupTransformArr);
        SetRef(levelGen, "exitTransform",    exitGo.transform);
        SetRef(levelGen, "platformPresets",  CreatePlatformPresets());

        // ── Controllers ────────────────────────────────────────────────────
        var ctrlGo = new GameObject("Controllers");
        var gcCtrl = ctrlGo.AddComponent<Game.GameController>();
        SetRef(gcCtrl, "pipeline",       pipe);
        SetRef(gcCtrl, "assembler",      assembler);
        SetRef(gcCtrl, "levelGenerator", levelGen);

        // ── UI Canvas ──────────────────────────────────────────────────────
        var cvs = MakeCanvas("GameUI_Canvas");

        var loadPnl = MakePanel(cvs.transform, "LoadingPanel",
            Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero,
            new Color(0f, 0f, 0f, 0.85f));
        loadPnl.SetActive(false); // GameController enables this in Start — must be false so Game view isn't black in edit mode

        var loadLbl = MakeTMPText(loadPnl.transform, "LoadingLabel",
            "Generating level textures...",
            new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            Vector2.zero, new Vector2(1000, 700));
        var loadTmp = loadLbl.GetComponent<TMP_Text>();
        loadTmp.alignment = TextAlignmentOptions.TopLeft;
        loadTmp.fontSize  = 22;
        loadTmp.textWrappingMode = TextWrappingModes.Normal;

        SetRef(gcCtrl, "loadingPanel", loadPnl);
        SetRef(gcCtrl, "loadingText",  loadLbl.GetComponent<TMP_Text>());

        var hudPanel = MakePanel(cvs.transform, "HudPanel",
            new Vector2(0, 1), new Vector2(0, 1),
            new Vector2(20, -20), new Vector2(340, 178),
            new Color(0f, 0f, 0f, 0.55f));
        hudPanel.GetComponent<RectTransform>().pivot = new Vector2(0f, 1f);

        var livesLbl = MakeTMPText(hudPanel.transform, "LivesText", "Lives: 3",
            new Vector2(0, 1), new Vector2(1, 1),
            new Vector2(14, -12), new Vector2(-14, 46));
        livesLbl.GetComponent<RectTransform>().pivot = new Vector2(0f, 1f);
        livesLbl.GetComponent<TMP_Text>().fontSize = 42;
        livesLbl.GetComponent<TMP_Text>().fontStyle = FontStyles.Bold;
        livesLbl.GetComponent<TMP_Text>().alignment = TextAlignmentOptions.Left;

        var scoreLbl = MakeTMPText(hudPanel.transform, "ScoreText", "Score: 0",
            new Vector2(0, 1), new Vector2(1, 1),
            new Vector2(14, -64), new Vector2(-14, 46));
        scoreLbl.GetComponent<RectTransform>().pivot = new Vector2(0f, 1f);
        scoreLbl.GetComponent<TMP_Text>().fontSize = 42;
        scoreLbl.GetComponent<TMP_Text>().fontStyle = FontStyles.Bold;
        scoreLbl.GetComponent<TMP_Text>().alignment = TextAlignmentOptions.Left;

        var levelLbl = MakeTMPText(hudPanel.transform, "LevelText", "Level: 1/5",
            new Vector2(0, 1), new Vector2(1, 1),
            new Vector2(14, -112), new Vector2(-14, 46));
        levelLbl.GetComponent<RectTransform>().pivot = new Vector2(0f, 1f);
        levelLbl.GetComponent<TMP_Text>().fontSize = 42;
        levelLbl.GetComponent<TMP_Text>().fontStyle = FontStyles.Bold;
        levelLbl.GetComponent<TMP_Text>().alignment = TextAlignmentOptions.Left;

        var hudCtrl = ctrlGo.AddComponent<UI.GameHudController>();
        SetRef(hudCtrl, "scoreText", scoreLbl.GetComponent<TMP_Text>());
        SetRef(hudCtrl, "livesText", livesLbl.GetComponent<TMP_Text>());
        SetRef(hudCtrl, "levelText", levelLbl.GetComponent<TMP_Text>());

        // Debug overlay (F1)
        var dbgPnl = MakePanel(cvs.transform, "DebugOverlay",
            new Vector2(1, 0), new Vector2(1, 0),
            new Vector2(-315, 10), new Vector2(305, 160),
            new Color(0f, 0f, 0f, 0.78f));
        dbgPnl.SetActive(false);

        var dbgInfo = MakeTMPText(dbgPnl.transform, "InfoText", "Debug info...",
            new Vector2(0, 1), new Vector2(1, 1),
            new Vector2(0, -8), new Vector2(0, 140));
        dbgInfo.GetComponent<TMP_Text>().fontSize  = 16;
        dbgInfo.GetComponent<TMP_Text>().alignment = TextAlignmentOptions.TopLeft;

        var dbgOverlay = ctrlGo.AddComponent<UI.DebugOverlay>();
        SetRef(dbgOverlay,  "panel",    dbgPnl);
        SetRef(dbgOverlay,  "infoText", dbgInfo.GetComponent<TMP_Text>());
        SetBool(dbgOverlay, "showOnStart", false);

        MakeEventSystem();
        EditorSceneManager.SaveScene(scene, GamePath);
        Debug.Log("[PlatformerSceneSetup] Game.unity saved.");
    }

    // ======================================================================
    //  MAIN MENU SCENE
    // ======================================================================
    static void BuildMainMenuScene()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        // ── Camera ─────────────────────────────────────────────────────────
        var camGo = new GameObject("Main Camera");
        camGo.tag = "MainCamera";
        var cam   = camGo.AddComponent<Camera>();
        cam.clearFlags      = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.05f, 0.05f, 0.1f);
        cam.orthographic    = true;
        camGo.transform.position = new Vector3(0, 0, -10);
        camGo.AddComponent<AudioListener>();
        camGo.AddComponent<UniversalAdditionalCameraData>();

        var lightGo = new GameObject("Global Light 2D");
        var l2d     = lightGo.AddComponent<Light2D>();
        l2d.lightType = Light2D.LightType.Global;
        l2d.intensity = 1f;

        // ── Canvas ─────────────────────────────────────────────────────────
        var cvs = MakeCanvas("MainMenu_Canvas");

        MakePanel(cvs.transform, "Background",
            Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero,
            new Color(0.05f, 0.05f, 0.12f, 1f));

        var title = MakeTMPText(cvs.transform, "Title", "Platformer AI",
            new Vector2(0.5f, 1), new Vector2(0.5f, 1),
            new Vector2(0, -100), new Vector2(600, 90));
        var tTxt = title.GetComponent<TMP_Text>();
        tTxt.alignment = TextAlignmentOptions.Center;
        tTxt.fontSize  = 56;
        tTxt.fontStyle = FontStyles.Bold;
        tTxt.raycastTarget = false;

        var themeLabel = MakeTMPText(cvs.transform, "ThemeLabel", "Enter theme:",
            new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0, 90), new Vector2(400, 40));
        var themeLabelTxt = themeLabel.GetComponent<TMP_Text>();
        themeLabelTxt.alignment = TextAlignmentOptions.Center;
        themeLabelTxt.raycastTarget = false;

        var inputGo = MakeInputField(cvs.transform, "ThemeInput", "e.g. volcano",
            new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0, 30), new Vector2(420, 52));

        var diffLabelGo = MakeTMPText(cvs.transform, "DifficultyLabel", "Difficulty: Normal",
            new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0, -20), new Vector2(420, 36));
        var diffLabelTxt = diffLabelGo.GetComponent<TMP_Text>();
        diffLabelTxt.alignment = TextAlignmentOptions.Center;
        diffLabelTxt.raycastTarget = false;

        var easyBtn = MakeButton(cvs.transform, "EasyButton", "Easy",
            new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(-160, -70), new Vector2(100, 44));
        var normalBtn = MakeButton(cvs.transform, "NormalButton", "Normal",
            new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0, -70), new Vector2(110, 44));
        var hardBtn = MakeButton(cvs.transform, "HardButton", "Hard",
            new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(160, -70), new Vector2(100, 44));

        var playBtn = MakeButton(cvs.transform, "PlayButton", "Play",
            new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0, -130), new Vector2(220, 54));

        var statusGo = MakeTMPText(cvs.transform, "StatusText", "",
            new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0, -300), new Vector2(980, 150));
        var statusTxt = statusGo.GetComponent<TMP_Text>();
        statusTxt.alignment = TextAlignmentOptions.Top;
        statusTxt.fontSize = 24;
        statusTxt.raycastTarget = false;

        // Loading panel (shown while Ollama is working)
        var loadPnl = MakePanel(cvs.transform, "LoadingPanel",
            Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero,
            new Color(0f, 0f, 0f, 0.7f));
        loadPnl.SetActive(false); // hidden by default

        // ── MainMenuController ─────────────────────────────────────────────
        var mmCtrlGo = new GameObject("MainMenuController");

        // OllamaClient lives on the same GO as MainMenuController
        var ollama = mmCtrlGo.AddComponent<OllamaClient>();

        var mmCtrl = mmCtrlGo.AddComponent<UI.MainMenuController>();
        SetRef(mmCtrl, "themeInput",   inputGo.GetComponent<TMP_InputField>());
        SetRef(mmCtrl, "statusLabel",  statusGo.GetComponent<TMP_Text>());
        SetRef(mmCtrl, "difficultyLabel", diffLabelGo.GetComponent<TMP_Text>());
        SetRef(mmCtrl, "easyButton", easyBtn.GetComponent<Button>());
        SetRef(mmCtrl, "normalButton", normalBtn.GetComponent<Button>());
        SetRef(mmCtrl, "hardButton", hardBtn.GetComponent<Button>());
        SetRef(mmCtrl, "loadingPanel", loadPnl);
        SetRef(mmCtrl, "ollamaClient", ollama);

        // Wire Play button → OnPlayPressed
        var playBtnComp = playBtn.GetComponent<Button>();
        UnityEditor.Events.UnityEventTools.AddVoidPersistentListener(
            playBtnComp.onClick, mmCtrl.OnPlayPressed);

        UnityEditor.Events.UnityEventTools.AddVoidPersistentListener(
            easyBtn.GetComponent<Button>().onClick, mmCtrl.OnEasyPressed);
        UnityEditor.Events.UnityEventTools.AddVoidPersistentListener(
            normalBtn.GetComponent<Button>().onClick, mmCtrl.OnNormalPressed);
        UnityEditor.Events.UnityEventTools.AddVoidPersistentListener(
            hardBtn.GetComponent<Button>().onClick, mmCtrl.OnHardPressed);

        MakeEventSystem();
        EditorSceneManager.SaveScene(scene, MainMenuPath);
        Debug.Log("[PlatformerSceneSetup] MainMenu.unity saved.");
    }

    // ======================================================================
    //  BUILD SETTINGS
    // ======================================================================
    static void RegisterBuildSettings()
    {
        EditorBuildSettings.scenes = new[]
        {
            new EditorBuildSettingsScene(MainMenuPath, true),
            new EditorBuildSettingsScene(GamePath,     true),
        };
        Debug.Log("[PlatformerSceneSetup] Build Settings: MainMenu(0), Game(1).");
    }

    // ======================================================================
    //  TILEMAP HELPERS
    // ======================================================================
    static GameObject MakeSolidTilemap(Transform parent, string name)
    {
        var go = new GameObject(name);
        go.layer = GroundLayer;
        go.transform.SetParent(parent);
        go.AddComponent<Tilemap>();
        go.AddComponent<TilemapRenderer>();
        var col = go.AddComponent<TilemapCollider2D>();
        col.compositeOperation = Collider2D.CompositeOperation.Merge;
        var rb = go.AddComponent<Rigidbody2D>();
        rb.bodyType = RigidbodyType2D.Static;
        go.AddComponent<CompositeCollider2D>();
        return go;
    }

    static GameObject MakeHazardTilemap(Transform parent, string name)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent);
        go.AddComponent<Tilemap>();
        go.AddComponent<TilemapRenderer>().sortingOrder = 1;
        go.AddComponent<TilemapCollider2D>().isTrigger  = true;
        return go;
    }

    static void FillDefaultTerrain(Tilemap terrain)
    {
        var terrainTile = MakeTile(new Color(0.4f, 0.36f, 0.3f));

        for (int x = -12; x <= 14; x += 2)
            terrain.SetTile(new Vector3Int(x, 0, 0), terrainTile);

        // 2x1 terrain blocks placed every two cells so each generated block occupies one logical tile.
        // Platforms stay reachable with the current jump tuning.
        for (int x = -6; x <= -2; x += 2) terrain.SetTile(new Vector3Int(x, 3, 0), terrainTile);
        for (int x =  2; x <=  6; x += 2) terrain.SetTile(new Vector3Int(x, 6, 0), terrainTile);
        for (int x =  8; x <= 12; x += 2) terrain.SetTile(new Vector3Int(x, 3, 0), terrainTile);
    }

    static Tile MakeTile(Color c)
    {
        var tex    = new Texture2D(64, 32, TextureFormat.RGBA32, false);
        var pixels = new Color[64 * 32];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = c;
        tex.SetPixels(pixels);
        tex.Apply();
        var sprite = Sprite.Create(tex, new Rect(0, 0, 64, 32), new Vector2(0.5f, 0.5f), 32f);
        var tile   = ScriptableObject.CreateInstance<Tile>();
        tile.sprite       = sprite;
        tile.color        = Color.white;
        tile.colliderType = Tile.ColliderType.Sprite;
        return tile;
    }

    static Sprite MakePlaceholderSprite(Color c, int pxW = 48, int pxH = 48, float ppu = 32f)
    {
        var tex    = new Texture2D(pxW, pxH, TextureFormat.RGBA32, false);
        var pixels = new Color[pxW * pxH];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = c;
        tex.SetPixels(pixels);
        tex.Apply();
        return Sprite.Create(tex, new Rect(0, 0, pxW, pxH), new Vector2(0.5f, 0.5f), ppu);
    }

    // ======================================================================
    //  UI HELPERS
    // ======================================================================
    static Canvas MakeCanvas(string name)
    {
        var go = new GameObject(name);
        var c  = go.AddComponent<Canvas>();
        c.renderMode = RenderMode.ScreenSpaceOverlay;
        var cs = go.AddComponent<CanvasScaler>();
        cs.uiScaleMode         = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        cs.referenceResolution = new Vector2(1920, 1080);
        go.AddComponent<GraphicRaycaster>();
        return c;
    }

    static GameObject MakePanel(Transform parent, string name,
        Vector2 ancMin, Vector2 ancMax, Vector2 pos, Vector2 size, Color color)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var rt = go.AddComponent<RectTransform>();
        rt.anchorMin        = ancMin;
        rt.anchorMax        = ancMax;
        rt.anchoredPosition = pos;
        rt.sizeDelta        = size;
        go.AddComponent<Image>().color = color;
        return go;
    }

    static GameObject MakeTMPText(Transform parent, string name, string text,
        Vector2 ancMin, Vector2 ancMax, Vector2 pos, Vector2 size)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var rt = go.AddComponent<RectTransform>();
        rt.anchorMin        = ancMin;
        rt.anchorMax        = ancMax;
        rt.anchoredPosition = pos;
        rt.sizeDelta        = size;
        var t = go.AddComponent<TextMeshProUGUI>();
        t.text     = text;
        t.fontSize = 18;
        t.color    = Color.white;
        return go;
    }

    static GameObject MakeButton(Transform parent, string name, string label,
        Vector2 ancMin, Vector2 ancMax, Vector2 pos, Vector2 size)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var rt = go.AddComponent<RectTransform>();
        rt.anchorMin        = ancMin;
        rt.anchorMax        = ancMax;
        rt.anchoredPosition = pos;
        rt.sizeDelta        = size;
        go.AddComponent<Image>().color = new Color(0.2f, 0.5f, 0.9f);
        go.AddComponent<Button>();

        var lGo = new GameObject("Text");
        lGo.transform.SetParent(go.transform, false);
        var lrt = lGo.AddComponent<RectTransform>();
        lrt.anchorMin = Vector2.zero;
        lrt.anchorMax = Vector2.one;
        lrt.sizeDelta = Vector2.zero;
        var txt = lGo.AddComponent<TextMeshProUGUI>();
        txt.text      = label;
        txt.fontSize  = 18;
        txt.color     = Color.white;
        txt.alignment = TextAlignmentOptions.Center;
        return go;
    }

    static GameObject MakeInputField(Transform parent, string name, string placeholder,
        Vector2 ancMin, Vector2 ancMax, Vector2 pos, Vector2 size)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var rt = go.AddComponent<RectTransform>();
        rt.anchorMin        = ancMin;
        rt.anchorMax        = ancMax;
        rt.anchoredPosition = pos;
        rt.sizeDelta        = size;
        go.AddComponent<Image>().color = new Color(0.14f, 0.14f, 0.2f);

        var area = new GameObject("Text Area");
        area.transform.SetParent(go.transform, false);
        var art = area.AddComponent<RectTransform>();
        art.anchorMin = Vector2.zero;
        art.anchorMax = Vector2.one;
        art.offsetMin = new Vector2(10, 6);
        art.offsetMax = new Vector2(-10, -6);
        area.AddComponent<RectMask2D>();

        var phGo  = new GameObject("Placeholder");
        phGo.transform.SetParent(area.transform, false);
        var prt   = phGo.AddComponent<RectTransform>();
        prt.anchorMin = Vector2.zero; prt.anchorMax = Vector2.one; prt.sizeDelta = Vector2.zero;
        var phTxt = phGo.AddComponent<TextMeshProUGUI>();
        phTxt.text      = placeholder;
        phTxt.fontSize  = 18;
        phTxt.color     = new Color(0.6f, 0.6f, 0.6f, 0.8f);
        phTxt.alignment = TextAlignmentOptions.MidlineLeft;

        var txGo  = new GameObject("Text");
        txGo.transform.SetParent(area.transform, false);
        var trt   = txGo.AddComponent<RectTransform>();
        trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one; trt.sizeDelta = Vector2.zero;
        var txTxt = txGo.AddComponent<TextMeshProUGUI>();
        txTxt.fontSize  = 18;
        txTxt.color     = Color.white;
        txTxt.alignment = TextAlignmentOptions.MidlineLeft;

        var field              = go.AddComponent<TMP_InputField>();
        field.textViewport     = art.GetComponent<RectTransform>();
        field.textComponent    = txTxt;
        field.placeholder      = phTxt;
        field.characterLimit   = 80;
        return go;
    }

    static void MakeEventSystem()
    {
        var esGo = new GameObject("EventSystem");
        esGo.AddComponent<UnityEngine.EventSystems.EventSystem>();
        esGo.AddComponent<UnityEngine.EventSystems.StandaloneInputModule>();
    }

    // ======================================================================
    //  REFLECTION HELPERS
    // ======================================================================
    static void SetRef(object target, string fieldName, object value)
    {
        var fi = target.GetType().GetField(fieldName,
            System.Reflection.BindingFlags.Public |
            System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance);
        if (fi != null)
            fi.SetValue(target, value);
        else
            Debug.LogWarning($"[PlatformerSceneSetup] Field '{fieldName}' not found on {target.GetType().Name}");
    }

    static void SetBool(object target, string fieldName, bool value) => SetRef(target, fieldName, value);

    static void SetFloat(object target, string fieldName, float value) => SetRef(target, fieldName, value);

    static void SetLayerMask(object target, string fieldName, int layer)
        => SetRef(target, fieldName, (LayerMask)(1 << layer));

    // ======================================================================
    //  PLATFORM PRESET ASSETS
    // ======================================================================
    /// <summary>
    /// Creates (or loads) the three standard platform preset ScriptableObjects:
    /// 1×1, 2×1, 3×1. Stored in Assets/Settings/PlatformPresets/.
    /// </summary>
    static Level.PlatformPreset[] CreatePlatformPresets()
    {
        const string folder = "Assets/Settings/PlatformPresets";

        if (!AssetDatabase.IsValidFolder(folder))
        {
            AssetDatabase.CreateFolder("Assets/Settings", "PlatformPresets");
        }

        return new[]
        {
            GetOrCreatePreset($"{folder}/Platform_1x1.asset", "Platform 1x1", 1,
                new[] { new Vector2Int(0, 0) }),

            GetOrCreatePreset($"{folder}/Platform_2x1.asset", "Platform 2x1", 2,
                new[] { new Vector2Int(0, 0), new Vector2Int(1, 0) }),

            GetOrCreatePreset($"{folder}/Platform_3x1.asset", "Platform 3x1", 3,
                new[] { new Vector2Int(0, 0), new Vector2Int(1, 0), new Vector2Int(2, 0) }),
        };
    }

    static Level.PlatformPreset GetOrCreatePreset(string assetPath, string presetName,
                                                   int width, Vector2Int[] tiles)
    {
        var existing = AssetDatabase.LoadAssetAtPath<Level.PlatformPreset>(assetPath);
        if (existing != null) return existing;

        var preset         = ScriptableObject.CreateInstance<Level.PlatformPreset>();
        preset.presetName  = presetName;
        preset.width       = width;
        preset.tiles       = tiles;
        AssetDatabase.CreateAsset(preset, assetPath);
        return preset;
    }
}