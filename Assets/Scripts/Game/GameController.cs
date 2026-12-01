using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using TMPro;
using Level;
using Player;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace Game
{
    /// <summary>
    /// Central controller for the Game scene.
    /// </summary>
    public class GameController : MonoBehaviour
    {
        [Header("References")]
        [Tooltip("AiLevelPipeline that generates textures. Must be on a GameObject in this scene.")]
        public AiLevelPipeline pipeline;

        [Tooltip("LevelAssembler that applies textures to the tilemap. Must be on a GameObject in this scene.")]
        public LevelAssembler assembler;

        [Tooltip("LevelGenerator that builds the procedural geometry before AI textures arrive.")]
        public LevelGenerator levelGenerator;

        [Header("Ollama (optional — richer variety for every level)")]
        [Tooltip("Assign an OllamaClient so each level gets a uniquely generated plan while you play.\n" +
                 "Auto-found in the scene if not assigned. Leave null to use FallbackPlan only.")]
        public OllamaClient ollamaClient;

        [Header("Loading UI")]
        [Tooltip("Root GameObject of the loading / transition panel.")]
        public GameObject loadingPanel;

        [Tooltip("Text label inside the loading panel.")]
        public TMPro.TMP_Text loadingText;

        [Tooltip("Optional progress bar for generation status. Auto-created if null.")]
        public Slider loadingProgressBar;

        [Tooltip("Optional text near the progress bar.")]
        public TMP_Text loadingProgressText;

        [Header("Boss UI")]
        [Tooltip("Optional boss HP bar (created automatically if null).")]
        public Slider bossHealthBar;

        [Tooltip("Optional boss HP label.")]
        public TMP_Text bossHealthLabel;

        [Header("Settings")]
        [Tooltip("Seconds to wait before respawning after player death.")]
        [Min(0f)] public float respawnDelay = 1.2f;

        [Tooltip("Max seconds to wait for generation before giving up and showing the level with placeholders.")]
        [Min(10f)] public float generationTimeout = 40f;

        [Tooltip("Maximum time spent on the outgoing scene waiting for a chapter's background work.")]
        [Min(0f)] public float chapterTransitionWait = 6f;
        [Tooltip("Time allowed to finish remaining artwork after a chapter transition.")]
        [Min(0.5f)] public float chapterArtworkWait = 15f;

        [Tooltip("If player Y goes below this threshold, it's treated as a fall death.")]
        public float fallDeathY = -10f;

        [Tooltip("Short invulnerability after respawn so the player is not hit instantly.")]
        [Min(0f)] public float respawnInvincibilitySeconds = 1f;

        // Enemy controllers tick only when the gameplay scene accepts movement.
        public static bool ActorsFrozen { get; private set; }

        private bool _levelActive;
        private bool _generationDone;
        private bool _respawning;

        private LevelLayout _layout;
        private Transform _playerTransform;
        private PlayerHealth _playerHealth;
        private enum Preparation { Idle, Planning, Drawing, Complete, Failed, Cancelled }
        private Preparation _nextPreparation;
        private Coroutine _nextPlanRoutine;
        private LevelBundle _nextCandidate;
        private int _nextCandidateLevel;
        private bool _loadingStyleApplied;
        private int _storyLevel;
        private TMP_Text _loadingStoryTitle;
        private RawImage _loadingPreview;
        private bool _startInputQueued;
        private bool _waitingForChapter;
        private GameObject _chapterActions;
        private string _artNotice;
        private bool _bossDefeated;
        private bool _bossEncounterStarted;
        private bool _finished;
        private Gameplay.BossController _boss;
        private TMP_Text _levelProgressLabel;
        private GameObject _cancelLoadingButton;
        private float _loadingStarted;
        private int _loadingPercent;
        private int _lastLoadingSecond = -1;
        private string _loadingStage = "";
        private bool _transitioningToNextLevel;

        // ── Polish features
        private bool        _paused;
        private GameObject  _pausePanel;
        private Slider      _levelProgressBar;
        private int         _lastRoutePercent = -1;
        private int         _prevHudHealth = 99;

        private void Awake()
        {
            if (FindFirstObjectByType<AiGenerationTestRunner>() is { isActiveAndEnabled: true, autoRunOnStart: true })
            {
                enabled = false;
                return;
            }
            ActorsFrozen = true;
            if (pipeline == null) pipeline = FindFirstObjectByType<AiLevelPipeline>();
            if (assembler == null) assembler = FindFirstObjectByType<LevelAssembler>();
            if (levelGenerator == null) levelGenerator = FindFirstObjectByType<LevelGenerator>();
            if (ollamaClient == null) ollamaClient = FindFirstObjectByType<OllamaClient>();

            if (pipeline == null) Debug.LogError("[GameController] AiLevelPipeline not found!");
            if (assembler == null) Debug.LogError("[GameController] LevelAssembler not found!");
            if (levelGenerator == null) Debug.LogWarning("[GameController] LevelGenerator not found.");

            GameAudio.Attach(this);
            if (Camera.main != null && Camera.main.orthographic)
                Camera.main.orthographicSize = 7.6f;

            GameSessionState.EnsureInitialized();
            int level = GameSessionState.CurrentLevelIndex;
            var storedBundle = GameSessionState.GetChapterBundle(level);
            var plan = storedBundle?.plan ?? (level == 1 ? GameSessionState.OpeningPlan : null);
            if (level == 1 && plan == null)
            {
                string json = PlayerPrefs.GetString(AiLevelPipeline.PlanPrefKey, "");
                if (!string.IsNullOrWhiteSpace(json))
                {
                    try { plan = JsonUtility.FromJson<LevelPlan>(json); }
                    catch (System.ArgumentException) { }
                }
            }
            if (plan == null || !plan.IsValid)
                plan = FallbackPlan.For(GameSessionState.BaseTheme, level, GameSessionState.RunSeed);
            if (level == 1) GameSessionState.SetOpeningPlan(plan);

            var effectivePlan = JsonUtility.FromJson<LevelPlan>(JsonUtility.ToJson(plan));
            DifficultyMultiplier.Apply(effectivePlan, GameSessionState.CurrentDifficulty);
            GameSessionState.SetCurrentLevelPlan(effectivePlan);
            if (levelGenerator != null)
            {
                levelGenerator.enemyType = effectivePlan.enemyType;
                levelGenerator.routeStyle = effectivePlan.routeStyle;
                DifficultyMultiplier.ApplyToGenerator(levelGenerator, GameSessionState.CurrentDifficulty);
                _layout = levelGenerator.Generate(storedBundle?.preparedLayout);
                assembler?.RebuildColliders();
                if (assembler != null && assembler.backgroundRenderer != null)
                    assembler.backgroundRenderer.GetComponent<ParallaxBackground>()?.SetRoute(_layout.playerSpawn, _layout.exitPosition);
            }
            _bossDefeated = level < GameSessionState.MaxLevelIndex;
            ApplyLevelPlanStats(effectivePlan);
        }

        private void ApplyLevelPlanStats(LevelPlan plan)
        {
            foreach (var actor in FindObjectsByType<Gameplay.EnemyController>(FindObjectsSortMode.None))
                actor.ApplyStats(plan.enemySpeed, plan.enemyPatrolRange, plan.enemyDamage);
            foreach (var actor in FindObjectsByType<Gameplay.FlyingEnemyController>(FindObjectsSortMode.None))
                actor.ApplyStats(plan.enemySpeed, plan.enemyPatrolRange, plan.enemyDamage);
            foreach (var actor in FindObjectsByType<Gameplay.ShootingEnemyController>(FindObjectsSortMode.None))
                actor.ApplyStats(plan.enemySpeed, plan.enemyPatrolRange, plan.enemyDamage);
            foreach (var actor in FindObjectsByType<Gameplay.PickupController>(FindObjectsSortMode.None))
                actor.ApplyStats(plan.pickupHealAmount, plan.pickupScoreValue);
            foreach (var actor in FindObjectsByType<Gameplay.BossController>(FindObjectsSortMode.None))
                actor.Configure(GameSessionState.CurrentLore?.bossName ?? "Boss", hp: 5,
                    speed: Mathf.Max(2.2f, plan.enemySpeed * 1.25f),
                    patrol: Mathf.Max(6f, plan.enemyPatrolRange * 1.7f),
                    damage: Mathf.Clamp(plan.enemyDamage, 1, 2));
        }

        private void Start()
        {
            _transitioningToNextLevel = false;
            GameSessionState.EnsureInitialized();
            PatchExistingHudPivots(); // fix old scenes created before pivot fix
            EnsureHudExists();
            EnsureBossUiExists();
            EnsureLoadingUiExtras();
            EnsurePauseUiExists();
            EnsureLevelProgressBarExists();

            AiLevelPipeline.OnBundleReady += OnBundleReady;
            AiLevelPipeline.OnGenerationFailed += OnGenerationFailed;
            AiLevelPipeline.OnGenerationProgress += OnGenerationProgress;
            if (pipeline != null) pipeline.BackgroundReady += OnBackgroundReady;
            LevelExit.PlayerReachedExit += OnExitReached;
            Gameplay.BossController.BossSpawned += OnBossSpawned;
            Gameplay.BossController.BossHealthChanged += OnBossHealthChanged;
            Gameplay.BossController.BossDefeated += OnBossDefeated;

            _playerHealth = FindFirstObjectByType<PlayerHealth>();
            if (_playerHealth != null)
            {
                _playerHealth.PlayerDied   += OnPlayerDied;
                _playerHealth.HealthChanged += OnPlayerHealthChanged;
                _prevHudHealth = _playerHealth.CurrentHealth;
            }

            var player = GameObject.FindWithTag("Player");
            if (player != null) _playerTransform = player.transform;

            SetBossUiVisible(false);
            _boss = FindFirstObjectByType<Gameplay.BossController>();
            if (_levelProgressBar != null && _boss != null)
                _levelProgressBar.gameObject.SetActive(false);

            if (GameSessionState.CurrentLore?.IsValid != true)
                GameSessionState.SetLore(FallbackLore.For(GameSessionState.BaseTheme));
            SetGenerationLoading(GameSessionState.CurrentLevelIndex);
            SetGameplayFrozen(true);

            AiLevelPipeline.OptionalArt? placedArt = levelGenerator != null && _layout != null
                ? levelGenerator.GetPlacedArt() : null;
            int level = GameSessionState.CurrentLevelIndex;
            GameSessionState.TryConsumePendingBundle(level, out var pendingBundle);
            pendingBundle ??= GameSessionState.GetChapterBundle(level);
            if (pendingBundle != null)
            {
                assembler?.ApplyBundle(pendingBundle);
                if (pendingBundle.background != null)
                    OnBackgroundReady(level, pendingBundle.background);
                if (pendingBundle.IsComplete(placedArt.GetValueOrDefault()) ||
                    pendingBundle.metrics is { bundlePlayable: true, backendAvailable: false, cancelled: false })
                {
                    Debug.Log($"[GameController] Applying cached bundle for level {level}.");
                    _generationDone = true;
                    SetArtNotice(pendingBundle);
                    SetProgress(1f, "Ready.");
                    StartCoroutine(ShowLevelBannerThenStart());
                    return;
                }
                Debug.Log($"[GameController] Completing cached level {level}: {pendingBundle.DescribeMissing(placedArt.GetValueOrDefault())}.");
            }

            if (pipeline != null)
            {
                _startInputQueued = false;
                SetProgress(0f, "Preparing generation...");
                var artPlan = pendingBundle?.plan ?? (level == 1 ? GameSessionState.OpeningPlan
                    : FallbackPlan.For(GameSessionState.BaseTheme, level, GameSessionState.RunSeed));
                pendingBundle ??= new LevelBundle { plan = artPlan, preparedLayout = _layout };
                GameSessionState.RememberChapter(level, pendingBundle);
                pipeline.CompleteBundle(artPlan, pendingBundle, placedArt);
                StartCoroutine(GenerationWatchdog());
            }
            else
            {
                SetLoading(false, "");
                SetGameplayFrozen(false);
                _levelActive = true;
                _generationDone = true;
            }
        }

        private void Update()
        {
            if (_finished) return;
            if (_storyLevel != 0 && loadingProgressText != null)
                RefreshLoadingStage();
            bool escape = Input.GetKeyDown(KeyCode.Escape);
            if ((_storyLevel != 0 || _waitingForChapter) && escape)
            {
                LeaveWorld();
                return;
            }

            if (_levelActive && !_bossEncounterStarted && _boss != null && _playerTransform != null
                && Mathf.Abs(_boss.transform.position.x - _playerTransform.position.x) <= 16f)
            {
                _bossEncounterStarted = true;
                SyncBossUiFromScene();
                GameAudio.Play(GameSound.Encounter);
            }

            // Pause toggle (Escape) — allowed while the level is active.
            if (escape && !_respawning && _generationDone)
                TryTogglePause();

            if (_waitingForChapter && IsContinuePressed())
                _startInputQueued = true;

            // Level progress bar
            if (_levelActive && _playerTransform != null && _levelProgressBar != null && _layout != null)
            {
                float range = _layout.exitPosition.x - _layout.playerSpawn.x;
                if (range > 0.1f)
                {
                    float progress = Mathf.Clamp01((_playerTransform.position.x - _layout.playerSpawn.x) / range);
                    _levelProgressBar.value = progress;
                    if (_levelProgressLabel != null)
                    {
                        int percent = Mathf.RoundToInt(progress * 100f);
                        if (_lastRoutePercent != percent)
                        {
                            _lastRoutePercent = percent;
                            _levelProgressLabel.SetText("Route to exit  {0:0}%", percent);
                        }
                    }
                }
            }

            if (!_levelActive || _respawning || _playerTransform == null) return;
            if (_playerTransform.position.y >= fallDeathY) return;

            HandleFallOutOfMap();
        }

        private void TryTogglePause()
        {
            if (!_paused && !_levelActive) return; // can't enter pause during loading
            _paused = !_paused;
            Time.timeScale = _paused ? 0f : 1f;
            if (_pausePanel != null) _pausePanel.SetActive(_paused);
        }

        private void OnPlayerHealthChanged(int newHealth)
        {
            if (newHealth < _prevHudHealth)
            {
                GameAudio.Play(GameSound.Hit);
                if (Camera.main != null)
                    Camera.main.GetComponent<CameraFollow>()?.PlayHitShake();
            }
            _prevHudHealth = newHealth;
        }

        private void OnDestroy()
        {
            StopNextLevelPreparation(false);
            ActorsFrozen = false;
            Time.timeScale = 1f; // safety reset if destroyed while paused
            AiLevelPipeline.OnBundleReady -= OnBundleReady;
            AiLevelPipeline.OnGenerationFailed -= OnGenerationFailed;
            AiLevelPipeline.OnGenerationProgress -= OnGenerationProgress;
            if (pipeline != null) pipeline.BackgroundReady -= OnBackgroundReady;
            LevelExit.PlayerReachedExit -= OnExitReached;
            Gameplay.BossController.BossSpawned -= OnBossSpawned;
            Gameplay.BossController.BossHealthChanged -= OnBossHealthChanged;
            Gameplay.BossController.BossDefeated -= OnBossDefeated;

            if (_playerHealth != null)
            {
                _playerHealth.PlayerDied    -= OnPlayerDied;
                _playerHealth.HealthChanged -= OnPlayerHealthChanged;
            }
        }

        private void OnBundleReady(LevelBundle bundle)
        {
            if (_generationDone)
            {
                Debug.LogWarning("[GameController] OnBundleReady called but generation already marked done — ignoring duplicate.");
                return;
            }
            bundle.preparedLayout = _layout;
            GameSessionState.RememberChapter(GameSessionState.CurrentLevelIndex, bundle);
            Debug.Log("[GameController] Bundle received, applying to scene.");
            assembler?.ApplyBundle(bundle);
            _generationDone = true;
            SetArtNotice(bundle);
            StartCoroutine(ShowLevelBannerThenStart());
        }

        private void SetArtNotice(LevelBundle bundle)
        {
            _artNotice = bundle.metrics?.generationSucceeded == false
                ? "Some artwork uses local substitutes." : null;
        }

        private void OnGenerationProgress(float value, string stage)
        {
            if (_storyLevel != 0) SetProgress(value, stage);
        }

        private void OnBackgroundReady(int level, Texture2D texture)
        {
            if (_storyLevel != level || _loadingPreview == null || texture == null) return;
            _loadingPreview.texture = texture;
            var aspect = _loadingPreview.GetComponent<AspectRatioFitter>();
            aspect.aspectRatio = (float)texture.width / texture.height;
            _loadingPreview.gameObject.SetActive(true);
        }

        private void OnBossSpawned(string bossName, int currentHp, int maxHp)
        {
            if (GameSessionState.CurrentLevelIndex < 5) return;
            _bossDefeated = false;
            SetBossHealth(currentHp, maxHp, bossName);
        }

        private void OnBossHealthChanged(int currentHp, int maxHp)
        {
            if (GameSessionState.CurrentLevelIndex < 5) return;
            SetBossHealth(currentHp, maxHp, null);
        }

        private void OnBossDefeated()
        {
            if (GameSessionState.CurrentLevelIndex < 5) return;
            _bossDefeated = true;
            SetBossUiVisible(false);
            if (!_levelActive) return;

            _levelActive = false;
            ShowWinScreen();
        }

        private IEnumerator ShowLevelBannerThenStart()
        {
            var lore = GameSessionState.CurrentLore;
            int lvl  = GameSessionState.CurrentLevelIndex;

            string bannerMsg;

            if (lvl >= 5 && lore != null && !string.IsNullOrWhiteSpace(lore.bossName))
            {
                bannerMsg = $"BOSS FIGHT\n\n{lore.GetObjective(lvl)}";
            }
            else
            {
                string flavor = lore != null ? lore.GetLevelFlavor(lvl) : "";
                if (lvl == 1 && !string.IsNullOrWhiteSpace(lore?.intro))
                    flavor = lore.intro;
                bannerMsg = string.IsNullOrWhiteSpace(flavor)
                    ? $"Level {lvl} / {GameSessionState.MaxLevelIndex}\n\n{lore?.GetObjective(lvl)}"
                    : $"Level {lvl} / {GameSessionState.MaxLevelIndex}\n\n{flavor}\n\n{lore.GetObjective(lvl)}";
            }

            if (!string.IsNullOrEmpty(_artNotice))
                bannerMsg += "\n\n" + _artNotice;
            SetLoading(true, bannerMsg);
            _startInputQueued = false;
            _waitingForChapter = true;
            ShowChapterActions();
            yield return new WaitUntil(() => _startInputQueued);
            _startInputQueued = false;
            _waitingForChapter = false;

            SetLoading(false, "");
            SetGameplayFrozen(false);
            _levelActive = true;
            StartNextLevelPreGeneration();
        }

        private void ShowChapterActions()
        {
            if (loadingPanel == null) return;
            if (_chapterActions == null)
            {
                _chapterActions = new GameObject("Chapter actions", typeof(RectTransform));
                _chapterActions.transform.SetParent(loadingPanel.transform, false);
                var rect = (RectTransform)_chapterActions.transform;
                rect.anchorMin = new Vector2(0.20f, 0.045f);
                rect.anchorMax = new Vector2(0.80f, 0.155f);
                rect.offsetMin = rect.offsetMax = Vector2.zero;
                CreateOverlayButton(_chapterActions.transform, "Continue", Vector2.zero,
                    new Vector2(0.52f, 1f), "Continue  ·  Enter").onClick.AddListener(() => _startInputQueued = true);
                CreateOverlayButton(_chapterActions.transform, "Back", new Vector2(0.54f, 0f),
                    Vector2.one, "Main Menu  ·  Esc").onClick.AddListener(LeaveWorld);
            }
            _chapterActions.SetActive(true);
        }

        private static bool IsContinuePressed()
        {
            bool pressed = Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter);
#if ENABLE_INPUT_SYSTEM
            pressed |= Gamepad.current?.buttonSouth.wasPressedThisFrame == true;
#endif
            return pressed;
        }

        private void OnGenerationFailed(string error)
        {
            Debug.LogError($"[GameController] Generation failed: {error}");
            if (_generationDone) return;
            _artNotice = "AI artwork was unavailable. The level uses local placeholders.";
            _generationDone = true;
            StartCoroutine(ShowLevelBannerThenStart());
        }

        private void OnExitReached()
        {
            if (!_levelActive || _transitioningToNextLevel) return;
            _levelActive = false;
            
            // Check if this was the final boss level (level 5)
            if (GameSessionState.CurrentLevelIndex >= 5)
            {
                if (!_bossDefeated)
                {
                    Debug.Log("[GameController] Exit blocked: boss still alive.");
                    _levelActive = true;
                    FindFirstObjectByType<LevelExit>()?.ResetTrigger();
                    StartCoroutine(ShowBossLockedHint());
                    return;
                }

                Debug.Log("[GameController] Boss defeated! Game complete!");
                ShowWinScreen();
                return;
            }
            
            GameSessionState.AdvanceLevel();
            StartCoroutine(TransitionToNextLevelCoroutine());
        }

        private IEnumerator TransitionToNextLevelCoroutine()
        {
            _transitioningToNextLevel = true;
            _paused = false;
            Time.timeScale = 1f;
            int targetLevel = GameSessionState.CurrentLevelIndex;

            SetGameplayFrozen(true);
            SetGenerationLoading(targetLevel);
            SetProgress(0f, "Preparing the next level...");

            float deadline = Time.realtimeSinceStartup + chapterTransitionWait;
            while ((_nextPreparation is Preparation.Planning or Preparation.Drawing) &&
                Time.realtimeSinceStartup < deadline)
                yield return null;
            StopNextLevelPreparation(true);

            Debug.Log("[GameController] Exit reached, loading next level scene.");
            SceneManager.LoadScene(SceneManager.GetActiveScene().name);
        }

        private void ShowWinScreen()
        {
            FinishGameplay();
            GameAudio.Play(GameSound.Victory);
            int finalScore = GameSessionState.Score;
            bool newRecord = SaveHighScore(finalScore);
            int highScore = PlayerPrefs.GetInt("HighScore", 0);

            var lore = GameSessionState.CurrentLore;
            string title    = lore != null && !string.IsNullOrWhiteSpace(lore.title) ? lore.title : "Victory";
            string bossLine = lore != null && !string.IsNullOrWhiteSpace(lore.bossName)
                ? $"{lore.bossName} has been defeated!\n\n"
                : "The boss has been defeated!\n\n";
            string hsLine   = newRecord ? "\n\nNew High Score!" : $"\n\nHigh Score: {highScore}";

            string msg = $"VICTORY!\n\n{title}\n\n{bossLine}Final Score: {finalScore}{hsLine}";

            if (loadingProgressBar != null) loadingProgressBar.gameObject.SetActive(false);
            if (loadingProgressText != null) loadingProgressText.gameObject.SetActive(false);

            SetLoading(true, msg);
            CreateEndScreenButtons();
        }

        private void ShowGameOverScreen()
        {
            FinishGameplay();
            int finalScore = GameSessionState.Score;
            SaveHighScore(finalScore);
            int highScore  = PlayerPrefs.GetInt("HighScore", 0);

            var lore = GameSessionState.CurrentLore;
            string loreLine = lore != null && !string.IsNullOrWhiteSpace(lore.title)
                ? $"\"{ lore.title }\"\n\n"
                : "";
            string hsLine = $"\n\nHigh Score: {highScore}";

            string msg = $"GAME OVER\n\n{loreLine}Final Score: {finalScore}\n\nYou were defeated...{hsLine}";

            if (loadingProgressBar != null) loadingProgressBar.gameObject.SetActive(false);
            if (loadingProgressText != null) loadingProgressText.gameObject.SetActive(false);

            SetLoading(true, msg);
            CreateEndScreenButtons();
        }

        private void FinishGameplay()
        {
            _finished = true;
            _levelActive = false;
            _startInputQueued = false;
            SetGameplayFrozen(true);
            pipeline?.CancelActiveGeneration();
            StopAllCoroutines();
            SetBossUiVisible(false);
        }

        private static bool SaveHighScore(int score)
        {
            if (score <= PlayerPrefs.GetInt("HighScore", 0)) return false;
            PlayerPrefs.SetInt("HighScore", score);
            PlayerPrefs.Save();
            return true;
        }

        private void CreateEndScreenButtons()
        {
            if (loadingPanel == null) return;

            var existing = loadingPanel.transform.Find("EndScreenButtons");
            if (existing != null) Destroy(existing.gameObject);

            var root = new GameObject("EndScreenButtons", typeof(RectTransform));
            root.transform.SetParent(loadingPanel.transform, false);
            var rootRect = root.GetComponent<RectTransform>();
            rootRect.anchorMin = new Vector2(0.20f, 0.04f);
            rootRect.anchorMax = new Vector2(0.80f, 0.16f);
            rootRect.offsetMin = Vector2.zero;
            rootRect.offsetMax = Vector2.zero;

            string leftLabel = "Replay World";
            var leftBtn = CreateOverlayButton(root.transform, "LeftBtn",
                new Vector2(0f, 0f), new Vector2(0.46f, 1f), leftLabel);
            leftBtn.onClick.AddListener(() =>
            {
                GameSessionState.ReplayWorld();
                SceneManager.LoadScene(SceneManager.GetActiveScene().name);
            });

            var rightBtn = CreateOverlayButton(root.transform, "RightBtn",
                new Vector2(0.54f, 0f), new Vector2(1f, 1f), "New World");
            rightBtn.onClick.AddListener(() =>
            {
                GameSessionState.ResetRun();
                SceneManager.LoadScene("MainMenu");
            });
        }

        private static UnityEngine.UI.Button CreateOverlayButton(
            Transform parent, string objName,
            Vector2 anchorMin, Vector2 anchorMax, string label)
        {
            var go = new GameObject(objName,
                typeof(RectTransform), typeof(Image), typeof(UnityEngine.UI.Button));
            go.transform.SetParent(parent, false);

            var rect = go.GetComponent<RectTransform>();
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.offsetMin = new Vector2(6f, 0f);
            rect.offsetMax = new Vector2(-6f, 0f);

            var img = go.GetComponent<Image>();
            img.color = new Color(0.18f, 0.18f, 0.24f, 0.95f);

            var btn = go.GetComponent<UnityEngine.UI.Button>();
            var colors = btn.colors;
            colors.normalColor    = Color.white;
            colors.highlightedColor = new Color(0.75f, 0.75f, 1.00f, 1f);
            colors.pressedColor   = new Color(0.45f, 0.45f, 0.65f, 1f);
            btn.colors = colors;

            var txtGo = new GameObject("Text",
                typeof(RectTransform), typeof(TextMeshProUGUI));
            txtGo.transform.SetParent(go.transform, false);
            var txtRect = txtGo.GetComponent<RectTransform>();
            txtRect.anchorMin = Vector2.zero;
            txtRect.anchorMax = Vector2.one;
            txtRect.offsetMin = Vector2.zero;
            txtRect.offsetMax = Vector2.zero;

            var tmp = txtGo.GetComponent<TextMeshProUGUI>();
            tmp.text      = label;
            tmp.fontSize  = 34f;
            tmp.fontStyle = FontStyles.Bold;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color     = Color.white;

            return btn;
        }

        private void StartNextLevelPreGeneration()
        {
            int targetLevel = GameSessionState.CurrentLevelIndex + 1;
            if (_nextPreparation != Preparation.Idle || pipeline == null || targetLevel > GameSessionState.MaxLevelIndex
                || GameSessionState.GetChapterBundle(targetLevel) != null) return;
            _nextPreparation = Preparation.Planning;
            _nextCandidateLevel = targetLevel;
            string baseTheme = string.IsNullOrWhiteSpace(GameSessionState.BaseTheme) ? "forest" : GameSessionState.BaseTheme;
            _nextPlanRoutine = StartCoroutine(PreGenCoroutine(targetLevel, baseTheme));
        }

        /// <summary>
        /// Background coroutine that optionally calls Ollama for a unique next-level plan,
        /// then feeds that plan to the AI pipeline so every level has tailored prompts.
        /// </summary>
        private IEnumerator PreGenCoroutine(int targetLevel, string baseTheme)
        {
            yield return null;
            LevelPlan plan = null;

            // Ask Ollama for a theme-specific plan while the player is still playing.
            if (ollamaClient != null)
            {
                string variantTag     = ThemeVariationComposer.ComposeVariantTag(baseTheme, targetLevel, GameSessionState.RunSeed);
                string effectiveTheme = $"{baseTheme}, {variantTag}";
                Debug.Log($"[GameController] Pre-gen: asking Ollama for level {targetLevel} plan (theme: \"{effectiveTheme}\").");

                yield return ollamaClient.GeneratePlan(
                    effectiveTheme,
                    p => plan = p,
                    e => Debug.LogWarning($"[GameController] Ollama pre-gen level {targetLevel} failed: {e}. Using FallbackPlan."),
                    targetLevel);
            }

            // Fall back to template-based prompts if Ollama is unavailable or returned an invalid plan.
            if (plan == null || !plan.IsValid)
                plan = FallbackPlan.For(baseTheme, targetLevel, GameSessionState.RunSeed);

            if (pipeline == null)
            {
                _nextPreparation = Preparation.Failed;
                yield break;
            }

            LevelLayout prepared = levelGenerator != null
                ? levelGenerator.PrepareLayout(targetLevel, plan.enemyType, plan.routeStyle) : null;
            _nextCandidate = new LevelBundle { plan = plan, preparedLayout = prepared };
            _nextPreparation = Preparation.Drawing;
            bool started = pipeline.GenerateFromPlan(
                plan,
                bundle =>
                {
                    _nextPreparation = Preparation.Complete;
                    _nextCandidate = null;
                    GameSessionState.StorePendingBundle(targetLevel, bundle);
                    Debug.Log($"[GameController] Pre-generation finished for level {targetLevel}.");
                },
                error =>
                {
                    _nextPreparation = Preparation.Failed;
                    Debug.LogWarning($"[GameController] Pre-generation failed for level {targetLevel}: {error}");
                },
                targetLevel,
                prepared?.requiredArt, _nextCandidate);

            if (!started)
            {
                _nextPreparation = Preparation.Failed;
                Debug.LogWarning($"[GameController] Pre-generation skipped for level {targetLevel} (pipeline busy).");
            }
        }

        private void StopNextLevelPreparation(bool keepPartial)
        {
            if (_nextPreparation == Preparation.Planning)
            {
                ollamaClient?.CancelRun();
                if (_nextPlanRoutine != null) StopCoroutine(_nextPlanRoutine);
                _nextPreparation = Preparation.Cancelled;
            }
            else if (_nextPreparation == Preparation.Drawing)
            {
                pipeline?.CancelActiveGeneration("Continuing the unfinished chapter in its scene.");
                _nextPreparation = Preparation.Cancelled;
            }

            if (_nextCandidate == null) return;
            if (keepPartial)
                GameSessionState.StorePendingBundle(_nextCandidateLevel, _nextCandidate);
            else
                GameSessionState.ReleaseUnretainedTextures(_nextCandidate);
            _nextCandidate = null;
        }

        private void OnPlayerDied()
        {
            if (GameSessionState.Lives > 0) return;

            _levelActive = false;
            Debug.Log("[GameController] Player out of lives — showing Game Over screen.");
            ShowGameOverScreen();
        }

        private void HandleFallOutOfMap()
        {
            if (_playerHealth == null)
                _playerHealth = FindFirstObjectByType<PlayerHealth>();

            if (_playerHealth != null)
                _playerHealth.TakeDamage(1, ignoreInvincibility: true);

            // Use CurrentHealth (not GameSessionState.Lives) because OnPlayerDied() calls
            // ResetRun() which sets Lives back to MaxLives before control returns here.
            // If CurrentHealth is 0 the PlayerHealth.PlayerDied event already fired and
            // GameController.OnPlayerDied() has handled the death (reset + reload).
            if (_playerHealth != null && _playerHealth.CurrentHealth > 0)
                StartCoroutine(RespawnToStartCoroutine());
        }

        private IEnumerator RespawnToStartCoroutine()
        {
            if (_respawning) yield break;
            _respawning = true;

            // Teleport the player to spawn immediately so they are not frozen
            // at the fall position (which looked like a 3-second lock-up).
            Vector2 spawn = _layout != null ? _layout.playerSpawn : new Vector2(1.5f, 2f);

            if (_playerTransform == null)
            {
                var player = GameObject.FindWithTag("Player");
                if (player != null) _playerTransform = player.transform;
            }

            if (_playerTransform != null)
            {
                _playerTransform.position = new Vector3(spawn.x, spawn.y, _playerTransform.position.z);
                var rb = _playerTransform.GetComponent<Rigidbody2D>();
                if (rb != null)
                {
                    rb.linearVelocity = Vector2.zero;
                    rb.angularVelocity = 0f;
                }
            }

            // Brief freeze AFTER teleport — just long enough to feel intentional.
            SetGameplayFrozen(true);
            yield return new WaitForSeconds(Mathf.Min(respawnDelay, 0.4f));
            SetGameplayFrozen(false);

            _playerHealth?.SetInvincibleFor(respawnInvincibilitySeconds);
            _respawning = false;
        }

        private float GetEffectiveGenerationTimeout()
        {
            float timeout = Mathf.Max(10f, generationTimeout);

            // Rembg postprocessing adds per-sprite HTTP calls. Give generation
            // more headroom so we do not force placeholder visuals too early.
            var rembg = FindFirstObjectByType<RembgClient>();
            if (rembg != null && rembg.IsEnabled)
                timeout = Mathf.Max(timeout, 90f);

            return timeout;
        }

        private IEnumerator GenerationWatchdog()
        {
            float timeout = GetEffectiveGenerationTimeout();
            if (GameSessionState.CurrentLevelIndex > 1)
                timeout = Mathf.Min(timeout, chapterArtworkWait);
            yield return new WaitForSecondsRealtime(timeout);
            if (!_generationDone)
            {
                Debug.LogWarning($"[GameController] Generation timed out after {timeout:F1}s, forcing level start with placeholder visuals.");
                pipeline?.CancelActiveGeneration("Foreground generation timed out.");
                var partial = GameSessionState.GetChapterBundle(GameSessionState.CurrentLevelIndex);
                if (partial != null) assembler?.ApplyBundle(partial);
                OnGenerationFailed("Foreground generation timed out.");
            }
        }

        private void SetLoading(bool active, string msg)
        {
            _storyLevel = 0;
            if (loadingPanel != null)
            {
                if (active)
                {
                    loadingPanel.transform.SetAsLastSibling();
                    EnsureReadableLoadingOverlayStyle();
                }
                loadingPanel.SetActive(active);
            }

            if (_loadingStoryTitle != null) _loadingStoryTitle.gameObject.SetActive(false);
            if (_loadingPreview != null)
            {
                _loadingPreview.gameObject.SetActive(false);
                _loadingPreview.texture = null;
            }
            if (loadingText != null)
            {
                SetLoadingTextBounds(loadingText.rectTransform, 0.18f, 0.82f);
                loadingText.text = msg;
            }
            if (loadingProgressBar != null) loadingProgressBar.gameObject.SetActive(false);
            if (loadingProgressText != null) loadingProgressText.gameObject.SetActive(false);
            if (_cancelLoadingButton != null) _cancelLoadingButton.SetActive(false);
            if (_chapterActions != null) _chapterActions.SetActive(false);
        }

        private void SetGenerationLoading(int level)
        {
            var lore = GameSessionState.CurrentLore;
            string objective = lore.GetObjective(level);
            string chapter = lore.GetLevelFlavor(level);
            string body = $"{chapter}\n\n{objective}";
            if (level >= 5 && !string.IsNullOrWhiteSpace(lore.bossDesc))
                body += $"\n\n{lore.bossDesc}";
            SetLoading(true, body);
            _storyLevel = level;
            _loadingStarted = Time.unscaledTime;

            if (_loadingStoryTitle != null)
            {
                _loadingStoryTitle.text = level == 1 ? lore.title : $"Chapter {level}  ·  {lore.title}";
                _loadingStoryTitle.gameObject.SetActive(true);
            }
            if (loadingText != null) SetLoadingTextBounds(loadingText.rectTransform, 0.22f, 0.70f);
            if (loadingProgressBar != null) loadingProgressBar.gameObject.SetActive(true);
            if (loadingProgressText != null) loadingProgressText.gameObject.SetActive(true);
            if (loadingPanel != null && _cancelLoadingButton == null)
            {
                var button = CreateOverlayButton(loadingPanel.transform, "Cancel generation",
                    new Vector2(0.39f, 0.016f), new Vector2(0.61f, 0.061f), "Cancel  ·  Esc");
                button.onClick.AddListener(LeaveWorld);
                _cancelLoadingButton = button.gameObject;
            }
            if (_cancelLoadingButton != null) _cancelLoadingButton.SetActive(true);
            if (pipeline != null && pipeline.PreviewLevel == level)
                OnBackgroundReady(level, pipeline.PreviewBackground);
        }

        private void LeaveWorld()
        {
            StopNextLevelPreparation(false);
            pipeline?.CancelActiveGeneration();
            GameSessionState.ResetRun();
            SceneManager.LoadScene("MainMenu");
        }

        private static void SetLoadingTextBounds(RectTransform rect, float bottom, float top)
        {
            rect.anchorMin = new Vector2(0.13f, bottom);
            rect.anchorMax = new Vector2(0.87f, top);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }

        private void SetProgress(float value, string msg)
        {
            if (loadingProgressBar != null)
                loadingProgressBar.value = Mathf.Clamp01(value);
            _loadingPercent = Mathf.RoundToInt(Mathf.Clamp01(value) * 100f);
            _loadingStage = msg;
            _lastLoadingSecond = -1;
            RefreshLoadingStage();
        }

        private void RefreshLoadingStage()
        {
            if (loadingProgressText == null) return;
            int seconds = Mathf.FloorToInt(Time.unscaledTime - _loadingStarted);
            if (seconds == _lastLoadingSecond) return;
            _lastLoadingSecond = seconds;
            loadingProgressText.text =
                $"{_loadingPercent}%  ·  {_loadingStage}  ·  {seconds / 60:00}:{seconds % 60:00}";
        }

        private void EnsureLoadingUiExtras()
        {
            if (loadingPanel == null) return;
            var panelRect = loadingPanel.GetComponent<RectTransform>();
            if (panelRect == null) return;

            if (loadingProgressBar == null)
            {
                var sliderGo = new GameObject("LoadingProgressBar", typeof(RectTransform), typeof(Slider));
                sliderGo.transform.SetParent(loadingPanel.transform, false);

                var bgGo = new GameObject("Background", typeof(RectTransform), typeof(Image));
                bgGo.transform.SetParent(sliderGo.transform, false);
                var fillAreaGo = new GameObject("Fill Area", typeof(RectTransform));
                fillAreaGo.transform.SetParent(sliderGo.transform, false);
                var fillGo = new GameObject("Fill", typeof(RectTransform), typeof(Image));
                fillGo.transform.SetParent(fillAreaGo.transform, false);

                var bgRect = bgGo.GetComponent<RectTransform>();
                bgRect.anchorMin = Vector2.zero;
                bgRect.anchorMax = Vector2.one;
                bgRect.offsetMin = Vector2.zero;
                bgRect.offsetMax = Vector2.zero;

                var fillAreaRect = fillAreaGo.GetComponent<RectTransform>();
                fillAreaRect.anchorMin = Vector2.zero;
                fillAreaRect.anchorMax = Vector2.one;
                fillAreaRect.offsetMin = new Vector2(4f, 4f);
                fillAreaRect.offsetMax = new Vector2(-4f, -4f);

                var fillRect = fillGo.GetComponent<RectTransform>();
                fillRect.anchorMin = Vector2.zero;
                fillRect.anchorMax = Vector2.one;
                fillRect.offsetMin = Vector2.zero;
                fillRect.offsetMax = Vector2.zero;

                var bgImg = bgGo.GetComponent<Image>();
                bgImg.color = new Color(1f, 1f, 1f, 0.20f);
                var fillImg = fillGo.GetComponent<Image>();
                fillImg.color = new Color(0.22f, 0.88f, 0.62f, 0.95f);

                var slider = sliderGo.GetComponent<Slider>();
                slider.fillRect = fillRect;
                slider.targetGraphic = fillImg;
                slider.direction = Slider.Direction.LeftToRight;
                slider.minValue = 0f;
                slider.maxValue = 1f;
                slider.value = 0f;
                loadingProgressBar = slider;
            }

            var sliderRect = loadingProgressBar.GetComponent<RectTransform>();
            sliderRect.anchorMin = new Vector2(0.18f, 0.075f);
            sliderRect.anchorMax = new Vector2(0.82f, 0.089f);
            sliderRect.offsetMin = Vector2.zero;
            sliderRect.offsetMax = Vector2.zero;

            if (loadingProgressText == null)
            {
                var txtGo = new GameObject("LoadingProgressText", typeof(RectTransform), typeof(TextMeshProUGUI));
                txtGo.transform.SetParent(loadingPanel.transform, false);
                loadingProgressText = txtGo.GetComponent<TextMeshProUGUI>();
            }

            var txtRect = loadingProgressText.GetComponent<RectTransform>();
            txtRect.anchorMin = new Vector2(0.18f, 0.12f);
            txtRect.anchorMax = new Vector2(0.82f, 0.17f);
            txtRect.offsetMin = Vector2.zero;
            txtRect.offsetMax = Vector2.zero;

            StyleLoadingText(loadingProgressText, 18f, 27f);
            loadingProgressText.color = new Color(0.73f, 0.90f, 0.86f, 1f);
            SetProgress(0f, "Preparing generation...");
        }

        private void EnsureReadableLoadingOverlayStyle()
        {
            if (_loadingStyleApplied) return;

            if (loadingPanel != null)
            {
                var panelRect = loadingPanel.GetComponent<RectTransform>();
                if (panelRect != null)
                {
                    panelRect.anchorMin = Vector2.zero;
                    panelRect.anchorMax = Vector2.one;
                    panelRect.offsetMin = Vector2.zero;
                    panelRect.offsetMax = Vector2.zero;
                }

                var panelImage = loadingPanel.GetComponent<Image>();
                if (panelImage != null)
                    panelImage.color = new Color(0f, 0f, 0f, 0.82f);
            }

            if (loadingText == null)
            {
                var body = new GameObject("LoadingStory", typeof(RectTransform), typeof(TextMeshProUGUI));
                body.transform.SetParent(loadingPanel.transform, false);
                loadingText = body.GetComponent<TextMeshProUGUI>();
            }
            StyleLoadingText(loadingText, 20f, 41f);
            loadingText.lineSpacing = 6f;
            loadingText.gameObject.SetActive(true);

            var title = new GameObject("LoadingStoryTitle", typeof(RectTransform), typeof(TextMeshProUGUI));
            title.transform.SetParent(loadingPanel.transform, false);
            _loadingStoryTitle = title.GetComponent<TextMeshProUGUI>();
            StyleLoadingText(_loadingStoryTitle, 28f, 65f);
            _loadingStoryTitle.fontStyle = FontStyles.Bold;
            SetLoadingTextBounds(_loadingStoryTitle.rectTransform, 0.72f, 0.88f);

            var preview = new GameObject("LoadingPreview", typeof(RectTransform), typeof(RawImage), typeof(AspectRatioFitter));
            preview.transform.SetParent(loadingPanel.transform, false);
            preview.transform.SetAsFirstSibling();
            _loadingPreview = preview.GetComponent<RawImage>();
            _loadingPreview.raycastTarget = false;
            _loadingPreview.color = new Color(0.29f, 0.33f, 0.37f, 1f);
            preview.GetComponent<AspectRatioFitter>().aspectMode = AspectRatioFitter.AspectMode.EnvelopeParent;

            _loadingStyleApplied = true;
        }

        private static void StyleLoadingText(TMP_Text text, float minimum, float maximum)
        {
            if (text.font == null)
                text.font = TMP_Settings.defaultFontAsset ?? Resources.Load<TMP_FontAsset>("Fonts & Materials/LiberationSans SDF");
            text.alignment = TextAlignmentOptions.Center;
            text.enableAutoSizing = true;
            text.fontSizeMin = minimum;
            text.fontSizeMax = maximum;
            text.fontSize = maximum;
            text.textWrappingMode = TextWrappingModes.Normal;
            text.overflowMode = TextOverflowModes.Overflow;
            text.richText = false;
            text.raycastTarget = false;
            text.color = Color.white;
        }

        private void SetGameplayFrozen(bool frozen)
        {
            ActorsFrozen = frozen;
            var playerMovement = FindFirstObjectByType<PlayerMovement2D>();
            if (playerMovement != null) playerMovement.enabled = !frozen;

            var rigidbodies = FindObjectsByType<Rigidbody2D>(FindObjectsSortMode.None);
            foreach (var rb in rigidbodies)
            {
                if (rb == null || rb.bodyType != RigidbodyType2D.Dynamic) continue;
                rb.linearVelocity = Vector2.zero;
                rb.angularVelocity = 0f;
                rb.simulated = !frozen;
            }
        }

        /// <summary>
        /// Patches scenes built before the HUD pivot fix: sets pivot=(0,1) on HudPanel
        /// and its TMP children so the panel appears in the top-left corner correctly.
        /// </summary>
        private static void PatchExistingHudPivots()
        {
            var hudPanelGo = GameObject.Find("HudPanel");
            if (hudPanelGo == null) return;

            var rt = hudPanelGo.GetComponent<RectTransform>();
            if (rt != null && rt.pivot != new Vector2(0f, 1f))
                rt.pivot = new Vector2(0f, 1f);

            foreach (RectTransform child in hudPanelGo.transform)
            {
                if (child.pivot != new Vector2(0f, 1f))
                    child.pivot = new Vector2(0f, 1f);
            }
        }

        private void EnsureHudExists()
        {
            if (FindFirstObjectByType<UI.GameHudController>() != null) return;

            Canvas canvas = FindFirstObjectByType<Canvas>();
            if (canvas == null)
            {
                var canvasGo = new GameObject("GameUI_Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
                canvas = canvasGo.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;

                var scaler = canvasGo.GetComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920, 1080);
            }

            var panelGo = new GameObject("HudPanel", typeof(RectTransform), typeof(Image));
            panelGo.transform.SetParent(canvas.transform, false);
            var panelRect = panelGo.GetComponent<RectTransform>();
            panelRect.anchorMin = new Vector2(0f, 1f);
            panelRect.anchorMax = new Vector2(0f, 1f);
            panelRect.pivot = new Vector2(0f, 1f);
            panelRect.anchoredPosition = new Vector2(20f, -20f);
            panelRect.sizeDelta = new Vector2(340f, 178f);
            panelGo.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.55f);

            var livesText = CreateHudText(panelGo.transform, "LivesText", new Vector2(14f, -12f), "Lives: 3");
            var scoreText = CreateHudText(panelGo.transform, "ScoreText", new Vector2(14f, -64f), "Score: 0");
            var levelText = CreateHudText(panelGo.transform, "LevelText", new Vector2(14f, -112f), "Level: 1/5");

            var hud = panelGo.AddComponent<UI.GameHudController>();
            hud.BindTexts(scoreText, livesText, levelText);
        }

        private void EnsureBossUiExists()
        {
            Canvas canvas = FindFirstObjectByType<Canvas>();
            if (canvas == null) return;

            if (bossHealthBar == null)
            {
                var root = new GameObject("BossHealthRoot", typeof(RectTransform));
                root.transform.SetParent(canvas.transform, false);

                var barGo = new GameObject("BossHealthBar", typeof(RectTransform), typeof(Slider));
                barGo.transform.SetParent(root.transform, false);

                var bgGo = new GameObject("Background", typeof(RectTransform), typeof(Image));
                bgGo.transform.SetParent(barGo.transform, false);
                var fillAreaGo = new GameObject("Fill Area", typeof(RectTransform));
                fillAreaGo.transform.SetParent(barGo.transform, false);
                var fillGo = new GameObject("Fill", typeof(RectTransform), typeof(Image));
                fillGo.transform.SetParent(fillAreaGo.transform, false);

                var bgRect = bgGo.GetComponent<RectTransform>();
                bgRect.anchorMin = Vector2.zero;
                bgRect.anchorMax = Vector2.one;
                bgRect.offsetMin = Vector2.zero;
                bgRect.offsetMax = Vector2.zero;

                var areaRect = fillAreaGo.GetComponent<RectTransform>();
                areaRect.anchorMin = Vector2.zero;
                areaRect.anchorMax = Vector2.one;
                areaRect.offsetMin = new Vector2(4f, 4f);
                areaRect.offsetMax = new Vector2(-4f, -4f);

                var fillRect = fillGo.GetComponent<RectTransform>();
                fillRect.anchorMin = Vector2.zero;
                fillRect.anchorMax = Vector2.one;
                fillRect.offsetMin = Vector2.zero;
                fillRect.offsetMax = Vector2.zero;

                var bg = bgGo.GetComponent<Image>();
                bg.color = new Color(0f, 0f, 0f, 0.65f);
                var fill = fillGo.GetComponent<Image>();
                fill.color = new Color(0.84f, 0.14f, 0.14f, 0.95f);

                var slider = barGo.GetComponent<Slider>();
                slider.fillRect = fillRect;
                slider.targetGraphic = fill;
                slider.direction = Slider.Direction.LeftToRight;
                slider.minValue = 0f;
                slider.maxValue = 1f;
                slider.value = 1f;
                bossHealthBar = slider;

                var labelGo = new GameObject("BossHealthLabel", typeof(RectTransform), typeof(TextMeshProUGUI));
                labelGo.transform.SetParent(root.transform, false);
                bossHealthLabel = labelGo.GetComponent<TextMeshProUGUI>();

                var rootRect = root.GetComponent<RectTransform>();
                rootRect.anchorMin = new Vector2(0.22f, 0.92f);
                rootRect.anchorMax = new Vector2(0.78f, 0.995f);
                rootRect.offsetMin = Vector2.zero;
                rootRect.offsetMax = Vector2.zero;

                var barRect = bossHealthBar.GetComponent<RectTransform>();
                barRect.anchorMin = new Vector2(0f, 0f);
                barRect.anchorMax = new Vector2(1f, 0.62f);
                barRect.offsetMin = Vector2.zero;
                barRect.offsetMax = Vector2.zero;

                var labelRect = bossHealthLabel.GetComponent<RectTransform>();
                labelRect.anchorMin = new Vector2(0f, 0.62f);
                labelRect.anchorMax = new Vector2(1f, 1f);
                labelRect.offsetMin = Vector2.zero;
                labelRect.offsetMax = Vector2.zero;
            }

            if (bossHealthLabel != null)
            {
                bossHealthLabel.alignment = TextAlignmentOptions.Center;
                bossHealthLabel.enableAutoSizing = false;
                bossHealthLabel.fontSize = 26f;
                bossHealthLabel.color = Color.white;
            }

            SetBossUiVisible(false);
        }

        private void SyncBossUiFromScene()
        {
            var boss = FindFirstObjectByType<Gameplay.BossController>();
            if (boss == null || !boss.isActiveAndEnabled)
            {
                SetBossUiVisible(false);
                return;
            }

            string name = GameSessionState.CurrentLore != null && !string.IsNullOrWhiteSpace(GameSessionState.CurrentLore.bossName)
                ? GameSessionState.CurrentLore.bossName
                : "Boss";
            SetBossUiVisible(true);
            SetBossHealth(boss.CurrentHp, boss.MaxHp, name);
        }

        private void SetBossHealth(int current, int max, string bossName)
        {
            int m = Mathf.Max(1, max);
            int c = Mathf.Clamp(current, 0, m);

            if (bossHealthBar != null)
                bossHealthBar.value = (float)c / m;

            if (bossHealthLabel != null)
            {
                string title = string.IsNullOrWhiteSpace(bossName) && GameSessionState.CurrentLore != null
                    ? GameSessionState.CurrentLore.bossName
                    : bossName;
                if (string.IsNullOrWhiteSpace(title)) title = "Boss";
                bossHealthLabel.text = $"{title}  HP {c}/{m}";
            }
        }

        private void SetBossUiVisible(bool visible)
        {
            if (bossHealthBar != null) bossHealthBar.transform.parent.gameObject.SetActive(visible);
            if (bossHealthLabel != null) bossHealthLabel.gameObject.SetActive(visible);
        }

        private IEnumerator ShowBossLockedHint()
        {
            SetLoading(true, "Boss still lives!\n\nDefeat the boss first.\n\nPress any key to continue");
            yield return new WaitUntil(() => Input.anyKeyDown || Input.GetMouseButtonDown(0));
            SetLoading(false, "");
        }

        private static TextMeshProUGUI CreateHudText(Transform parent, string objectName, Vector2 anchoredPos, string text)
        {
            var go = new GameObject(objectName, typeof(RectTransform), typeof(TextMeshProUGUI));
            go.transform.SetParent(parent, false);

            var rect = go.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = anchoredPos;
            rect.sizeDelta = new Vector2(-14f, 46f);

            var tmp = go.GetComponent<TextMeshProUGUI>();
            tmp.text = text;
            tmp.fontSize = 42;
            tmp.fontStyle = FontStyles.Bold;
            tmp.alignment = TextAlignmentOptions.Left;
            tmp.color = Color.white;
            return tmp;
        }

        private void EnsurePauseUiExists()
        {
            Canvas canvas = FindFirstObjectByType<Canvas>();
            if (canvas == null) return;

            var root = new GameObject("PausePanel",
                typeof(RectTransform), typeof(UnityEngine.UI.Image));
            root.transform.SetParent(canvas.transform, false);
            var rootRect = root.GetComponent<RectTransform>();
            rootRect.anchorMin = Vector2.zero;
            rootRect.anchorMax = Vector2.one;
            rootRect.offsetMin = Vector2.zero;
            rootRect.offsetMax = Vector2.zero;
            root.GetComponent<UnityEngine.UI.Image>().color = new Color(0f, 0f, 0f, 0.72f);
            root.SetActive(false);
            _pausePanel = root;

            var titleGo = new GameObject("PauseTitle",
                typeof(RectTransform), typeof(TextMeshProUGUI));
            titleGo.transform.SetParent(root.transform, false);
            var titleRect = titleGo.GetComponent<RectTransform>();
            titleRect.anchorMin = new Vector2(0.3f, 0.60f);
            titleRect.anchorMax = new Vector2(0.7f, 0.74f);
            titleRect.offsetMin = Vector2.zero;
            titleRect.offsetMax = Vector2.zero;
            var titleTmp = titleGo.GetComponent<TextMeshProUGUI>();
            titleTmp.text      = "PAUSED";
            titleTmp.fontSize  = 60f;
            titleTmp.fontStyle = FontStyles.Bold;
            titleTmp.alignment = TextAlignmentOptions.Center;
            titleTmp.color     = Color.white;

            var resumeBtn = CreateOverlayButton(root.transform, "ResumeBtn",
                new Vector2(0.3f, 0.43f), new Vector2(0.7f, 0.56f), "Resume");
            resumeBtn.onClick.AddListener(() => TryTogglePause());

            var soundBtn = CreateOverlayButton(root.transform, "SoundBtn",
                new Vector2(0.3f, 0.28f), new Vector2(0.7f, 0.41f), GameAudio.Muted ? "Sound: off" : "Sound: on");
            soundBtn.onClick.AddListener(() =>
            {
                GameAudio.Muted = !GameAudio.Muted;
                soundBtn.GetComponentInChildren<TMP_Text>().text = GameAudio.Muted ? "Sound: off" : "Sound: on";
            });
            var menuBtn = CreateOverlayButton(root.transform, "MenuBtn",
                new Vector2(0.3f, 0.13f), new Vector2(0.7f, 0.26f), "Main Menu");
            menuBtn.onClick.AddListener(() =>
            {
                Time.timeScale = 1f;
                GameSessionState.ResetRun();
                UnityEngine.SceneManagement.SceneManager.LoadScene("MainMenu");
            });
        }

        private void EnsureLevelProgressBarExists()
        {
            Canvas canvas = FindFirstObjectByType<Canvas>();
            if (canvas == null) return;

            var sliderGo = new GameObject("LevelProgressBar",
                typeof(RectTransform), typeof(Slider));
            sliderGo.transform.SetParent(canvas.transform, false);

            var bgGo       = new GameObject("Background",  typeof(RectTransform), typeof(UnityEngine.UI.Image));
            var fillAreaGo = new GameObject("Fill Area",   typeof(RectTransform));
            var fillGo     = new GameObject("Fill",        typeof(RectTransform), typeof(UnityEngine.UI.Image));
            bgGo.transform.SetParent(sliderGo.transform, false);
            fillAreaGo.transform.SetParent(sliderGo.transform, false);
            fillGo.transform.SetParent(fillAreaGo.transform, false);

            void StretchRect(RectTransform rt)
            {
                rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
                rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
            }
            StretchRect(bgGo.GetComponent<RectTransform>());
            StretchRect(fillAreaGo.GetComponent<RectTransform>());
            StretchRect(fillGo.GetComponent<RectTransform>());

            bgGo.GetComponent<UnityEngine.UI.Image>().color   = new Color(0f,    0f,    0f,    0.42f);
            fillGo.GetComponent<UnityEngine.UI.Image>().color = new Color(0.28f, 0.82f, 0.34f, 0.88f);

            var slider = sliderGo.GetComponent<Slider>();
            slider.fillRect      = fillGo.GetComponent<RectTransform>();
            slider.targetGraphic = fillGo.GetComponent<UnityEngine.UI.Image>();
            slider.direction     = Slider.Direction.LeftToRight;
            slider.minValue      = 0f;
            slider.maxValue      = 1f;
            slider.value         = 0f;
            slider.interactable  = false;
            _levelProgressBar    = slider;

            var sliderRect = sliderGo.GetComponent<RectTransform>();
            sliderRect.anchorMin = new Vector2(0.34f, 0.984f);
            sliderRect.anchorMax = new Vector2(0.66f, 0.994f);
            sliderRect.offsetMin = Vector2.zero;
            sliderRect.offsetMax = Vector2.zero;

            var label = new GameObject("Progress label", typeof(RectTransform), typeof(TextMeshProUGUI));
            label.transform.SetParent(sliderGo.transform, false);
            var labelRect = label.GetComponent<RectTransform>();
            labelRect.anchorMin = new Vector2(0f, 0f);
            labelRect.anchorMax = new Vector2(1f, 0f);
            labelRect.offsetMin = new Vector2(0f, -32f);
            labelRect.offsetMax = Vector2.zero;
            _levelProgressLabel = label.GetComponent<TextMeshProUGUI>();
            _levelProgressLabel.text = "Route to exit  0%";
            _levelProgressLabel.fontSize = 23f;
            _levelProgressLabel.alignment = TextAlignmentOptions.Center;
            _levelProgressLabel.raycastTarget = false;
        }
    }
}
