using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using TMPro;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace UI
{
    /// <summary>
    /// Drives the MainMenu scene.
    /// 1. Player types a theme word.
    /// 2. Presses Play.
    /// 3. OllamaClient generates SD prompts from the theme (if available).
    /// 4. Plan JSON is saved to PlayerPrefs; theme is saved to PlayerPrefs.
    /// 5. Game scene is loaded.
    ///
    /// If Ollama is unavailable or fails, the pipeline falls back to
    /// hard-coded prompts via <see cref="FallbackPlan"/>.
    /// </summary>
    public class MainMenuController : MonoBehaviour
    {
        // ── PlayerPrefs keys (shared with AiLevelPipeline) ────────────────────
        public const string ThemePrefKey = "AI_Theme";
        public const string PlanPrefKey  = "AI_LevelPlan";

        [Header("Scene")]
        [Tooltip("Name of the scene to load when Play is pressed.")]
        public string gameSceneName = "Game";

        [Header("UI References")]
        public TMP_InputField themeInput;
        public TMP_Text       statusLabel;
        public GameObject     loadingPanel;

        [Header("Difficulty")]
        [Tooltip("Optional label showing the selected difficulty.")]
        public TMP_Text difficultyLabel;
        public UnityEngine.UI.Button easyButton;
        public UnityEngine.UI.Button normalButton;
        public UnityEngine.UI.Button hardButton;

        [Header("Ollama (optional)")]
        [Tooltip("Assign an OllamaClient component. If null, only FallbackPlan is used.")]
        public OllamaClient ollamaClient;

        private bool _busy = false;
        private Coroutine _playFlow;
        private float _startedAt;
        private GameObject _cancelButton;
        private Difficulty _selectedDifficulty = Difficulty.Normal;

        // ── Difficulty callbacks ───────────────────────────────────────────────

        public void OnEasyPressed()   => SelectDifficulty(Difficulty.Easy);
        public void OnNormalPressed() => SelectDifficulty(Difficulty.Normal);
        public void OnHardPressed()   => SelectDifficulty(Difficulty.Hard);

        private void SelectDifficulty(Difficulty d)
        {
            _selectedDifficulty = d;
            if (difficultyLabel != null)
            {
                string detail = d switch
                {
                    Difficulty.Easy => "shorter gaps, more pickups",
                    Difficulty.Hard => "more enemies, fewer pickups",
                    _ => "balanced enemies and jumps"
                };
                difficultyLabel.text = $"{d}  ·  {detail}";
                difficultyLabel.enableAutoSizing = true;
                difficultyLabel.fontSizeMin = 18f;
            }
        }

        // ── Play button callback ───────────────────────────────────────────────

        /// <summary>Called by the Play button's OnClick event.</summary>
        public void OnPlayPressed()
        {
            if (_busy) return;

            string theme = themeInput != null ? themeInput.text.Trim() : "forest";
            
            // Validate theme input
            string validationError = ValidateThemeInput(theme);
            if (!string.IsNullOrEmpty(validationError))
            {
                SetStatus(validationError);
                return;
            }

            _playFlow = StartCoroutine(PlayFlow());
        }

        // ── Flow ───────────────────────────────────────────────────────────────

        private IEnumerator PlayFlow()
        {
            _busy = true;
            _startedAt = Time.unscaledTime;

            Game.GameSessionState.SetDifficulty(_selectedDifficulty);
            string theme = themeInput != null
                ? themeInput.text.Trim()
                : "forest";

            if (string.IsNullOrWhiteSpace(theme)) theme = "forest";

            Game.GameSessionState.BeginRun(theme);
            string effectiveTheme = BuildEffectiveThemeForCurrentLevel();
            var fallbackPlan = FallbackPlan.For(
                Game.GameSessionState.BaseTheme,
                Game.GameSessionState.CurrentLevelIndex,
                Game.GameSessionState.RunSeed);

            SetLoading(true);
            LevelPlan plan = null;
            LoreData lore = null;
            if (ollamaClient != null)
            {
                UpdateStatusTimer();
                yield return ollamaClient.GenerateRun(
                    effectiveTheme,
                    (generatedPlan, generatedLore) => { plan = generatedPlan; lore = generatedLore; },
                    error => Debug.LogWarning($"[MainMenuController] Ollama failed: {error}. Using thematic fallback."));
            }

            Game.GameSessionState.SetLore(lore ?? FallbackLore.For(theme));
            Game.GameSessionState.SetOpeningPlan(plan ?? fallbackPlan);
            PlayerPrefs.SetString(ThemePrefKey, effectiveTheme);
            PlayerPrefs.SetString(PlanPrefKey, JsonUtility.ToJson(plan ?? fallbackPlan));
            PlayerPrefs.Save();
            SetStatus("Starting game scene...");

            // ── Load Game scene ────────────────────────────────────────────────
            SceneManager.LoadScene(gameSceneName);
        }

        private static string BuildEffectiveThemeForCurrentLevel()
        {
            string baseTheme = Game.GameSessionState.BaseTheme;
            string variant = ThemeVariationComposer.ComposeVariantTag(
                baseTheme,
                Game.GameSessionState.CurrentLevelIndex,
                Game.GameSessionState.RunSeed);
            return $"{baseTheme}, {variant}";
        }

        // ── Helpers ────────────────────────────────────────────────────────────

        private void SetStatus(string msg)
        {
            if (statusLabel != null) statusLabel.text = msg;
        }

        private void SetLoading(bool show)
        {
            if (loadingPanel != null) loadingPanel.SetActive(show);
            if (_cancelButton != null) _cancelButton.SetActive(show);
        }

        private void Update()
        {
            if (!_busy) return;
            if (Input.GetKeyDown(KeyCode.Escape)) CancelPreparation();
            else UpdateStatusTimer();
        }

        private void UpdateStatusTimer()
        {
            int elapsed = Mathf.FloorToInt(Time.unscaledTime - _startedAt);
            SetStatus($"Preparing your story and art direction  ·  {elapsed / 60:00}:{elapsed % 60:00}");
        }

        private void CancelPreparation()
        {
            if (!_busy) return;
            ollamaClient?.CancelRun();
            if (_playFlow != null) StopCoroutine(_playFlow);
            _playFlow = null;
            _busy = false;
            SetLoading(false);
            SetStatus("");
            if (themeInput != null) themeInput.ActivateInputField();
        }

        // ── AI Preview (section 8) ─────────────────────────────────────────────

        private GameObject _aiPreviewPanel;

        private void Start()
        {
            EnsureAiInfoButtonExists();
            SelectDifficulty(_selectedDifficulty);
            var canvas = FindFirstObjectByType<Canvas>();
            if (canvas == null) return;
            var controls = CreateMenuText(canvas.transform, "Controls", "A / D or arrows  Move     ·     Space  Jump (hold for height)     ·     Esc  Pause");
            controls.rectTransform.anchorMin = new Vector2(0.18f, 0.045f);
            controls.rectTransform.anchorMax = new Vector2(0.82f, 0.10f);
            controls.rectTransform.offsetMin = controls.rectTransform.offsetMax = Vector2.zero;
            if (loadingPanel == null) return;
            var cancel = new GameObject("Cancel preparation", typeof(RectTransform), typeof(Image), typeof(Button));
            cancel.transform.SetParent(loadingPanel.transform, false);
            var rect = cancel.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0.39f, 0.23f);
            rect.anchorMax = new Vector2(0.61f, 0.32f);
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            cancel.GetComponent<Image>().color = new Color(0.16f, 0.23f, 0.26f, 0.98f);
            cancel.GetComponent<Button>().onClick.AddListener(CancelPreparation);
            var cancelText = CreateMenuText(cancel.transform, "Label", "Cancel  ·  Esc");
            cancelText.rectTransform.anchorMin = Vector2.zero;
            cancelText.rectTransform.anchorMax = Vector2.one;
            cancelText.rectTransform.offsetMin = cancelText.rectTransform.offsetMax = Vector2.zero;
            _cancelButton = cancel;
            SetLoading(false);
        }

        private static TMP_Text CreateMenuText(Transform parent, string objectName, string value)
        {
            var text = new GameObject(objectName, typeof(RectTransform), typeof(TextMeshProUGUI));
            text.transform.SetParent(parent, false);
            var label = text.GetComponent<TextMeshProUGUI>();
            label.text = value;
            label.alignment = TextAlignmentOptions.Center;
            label.fontSize = 25f;
            label.enableAutoSizing = true;
            label.fontSizeMin = 15f;
            label.fontSizeMax = 25f;
            label.raycastTarget = false;
            return label;
        }

        // ── Validation ──────────────────────────────────────────────────────────

        private static readonly string[] BlockedThemeTerms =
        {
            // Violence / gore
            "kill", "killing", "murder", "dead", "death", "corpse", "blood", "gore", "dismember", "behead",
            "execution", "massacre", "torture", "decapitate", "slaughter",
            // Sexual / abuse
            "rape", "rapist", "sexual", "sex", "porn", "porno", "xxx", "nude", "nudity", "fetish",
            "pedophile", "pedophilia", "molest", "incest", "bestiality",
            // Self-harm
            "suicide", "selfharm", "self-harm", "cutting", "overdose",
            // Hate / extremist
            "nazi", "hitler", "racist", "racism", "genocide", "terrorist", "terrorism",
            // Weapons / bombing
            "bomb", "explosive", "gun", "shooting", "weapon", "grenade",
            // Child abuse phrases
            "dead children", "child abuse", "child porn", "harm children"
        };

        /// <summary>Validates theme input. Returns error message if invalid, empty string if valid.</summary>
        private string ValidateThemeInput(string theme)
        {
            if (string.IsNullOrWhiteSpace(theme))
                return "Theme cannot be empty.";

            if (theme.Length > 100)
                return $"Theme too long ({theme.Length} chars, max 100).";

            // Check for newlines or problematic characters
            if (theme.Contains("\n") || theme.Contains("\r") || theme.Contains("\t"))
                return "Theme contains invalid characters.";

            // Check for excessive special characters (limit to ~20% of string)
            int specialCharCount = 0;
            foreach (char c in theme)
                if (!char.IsLetterOrDigit(c) && !char.IsWhiteSpace(c))
                    specialCharCount++;
            
            if (specialCharCount > theme.Length * 0.2f)
                return "Theme contains too many special characters.";

            if (ContainsBlockedContent(theme))
                return "Theme contains inappropriate content.";

            // Heuristic checks (no hardcoded blacklist)
            if (!IsThemeSafe(theme))
                return "Theme contains inappropriate content.";

            return ""; // Valid
        }

        /// <summary>Heuristic checks for suspicious/inappropriate content (no blacklist).</summary>
        private static bool IsThemeSafe(string theme)
        {
            string lower = theme.ToLower();

            // 1. Excessive character repetition (aaa, xxx, 111)
            foreach (char c in "abcdefghijklmnopqrstuvwxyz0123456789")
            {
                string repeated = new string(c, 3);
                if (lower.Contains(repeated))
                    return false;
            }

            // 2. All uppercase (screaming) with punctuation (!!! ???)
            int upperCount = 0;
            int punctCount = 0;
            foreach (char c in theme)
            {
                if (char.IsUpper(c)) upperCount++;
                if (c == '!' || c == '?' || c == '*') punctCount++;
            }
            if (upperCount > theme.Length * 0.7f && punctCount > 2)
                return false;

            // 3. URL or email patterns (http://, @, etc.)
            if (lower.Contains("http") || lower.Contains("www") || lower.Contains("@") || lower.Contains(".com"))
                return false;

            // 4. SQL-like patterns (common injection attempts)
            if (lower.Contains("select") || lower.Contains("drop") || lower.Contains("insert") || 
                lower.Contains("delete") || lower.Contains("union"))
                return false;

            // 5. Numbers > 50% of length (likely spam/codes)
            int digitCount = 0;
            foreach (char c in theme)
                if (char.IsDigit(c)) digitCount++;
            if (digitCount > theme.Length * 0.5f)
                return false;

            // 6. Excessive punctuation
            int punct = 0;
            foreach (char c in theme)
                if (!char.IsLetterOrDigit(c) && !char.IsWhiteSpace(c))
                    punct++;
            if (punct > 5)
                return false;

            // 7. Very short words that are often problematic (single letters/numbers only)
            string[] words = theme.Split(' ');
            foreach (string word in words)
            {
                if (word.Length > 0 && !HasLetters(word))
                    return false; // Pure numbers or symbols
            }

            return true;
        }

        private static bool ContainsBlockedContent(string theme)
        {
            string lower = theme.ToLower();
            string padded = " " + lower + " ";

            foreach (string term in BlockedThemeTerms)
            {
                if (string.IsNullOrWhiteSpace(term)) continue;

                // Multi-word phrases can be matched directly.
                if (term.Contains(" "))
                {
                    if (lower.Contains(term)) return true;
                    continue;
                }

                // Word-boundary-like match for single words.
                string needle = " " + term + " ";
                if (padded.Contains(needle)) return true;

                // Also catch simple punctuation separators, e.g., "dead,children".
                if (lower.Contains(term + ",") || lower.Contains(term + ".") || lower.Contains(term + "!") || lower.Contains(term + "?"))
                    return true;
            }

            return false;
        }

        private static bool HasLetters(string s)
        {
            foreach (char c in s)
                if (char.IsLetter(c))
                    return true;
            return false;
        }

        /// <summary>Called by the "AI Info" button.</summary>
        public void OnAiInfoPressed()
        {
            if (_aiPreviewPanel == null)
                EnsureAiInfoPanelExists();
            if (_aiPreviewPanel != null)
                _aiPreviewPanel.SetActive(!_aiPreviewPanel.activeSelf);
        }

        private void EnsureAiInfoButtonExists()
        {
            Canvas canvas = FindFirstObjectByType<Canvas>();
            if (canvas == null) return;

            // Don't duplicate if already in scene.
            if (canvas.transform.Find("AiInfoButton") != null) return;

            var go = new GameObject("AiInfoButton",
                typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(canvas.transform, false);

            var rect = go.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0f, 0f);
            rect.anchorMax = new Vector2(0f, 0f);
            rect.pivot     = new Vector2(0f, 0f);
            rect.anchoredPosition = new Vector2(24f, 24f);
            rect.sizeDelta = new Vector2(200f, 56f);

            go.GetComponent<Image>().color = new Color(0.15f, 0.15f, 0.22f, 0.92f);

            var btn = go.GetComponent<Button>();
            btn.onClick.AddListener(OnAiInfoPressed);

            var txtGo = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
            txtGo.transform.SetParent(go.transform, false);
            var txtRect = txtGo.GetComponent<RectTransform>();
            txtRect.anchorMin = Vector2.zero;
            txtRect.anchorMax = Vector2.one;
            txtRect.offsetMin = Vector2.zero;
            txtRect.offsetMax = Vector2.zero;

            var tmp = txtGo.GetComponent<TextMeshProUGUI>();
            tmp.text      = "? AI Info";
            tmp.fontSize  = 28f;
            tmp.fontStyle = FontStyles.Bold;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color     = Color.white;
        }

        private void EnsureAiInfoPanelExists()
        {
            Canvas canvas = FindFirstObjectByType<Canvas>();
            if (canvas == null) return;

            var root = new GameObject("AiInfoPanel",
                typeof(RectTransform), typeof(Image));
            root.transform.SetParent(canvas.transform, false);
            var rootRect = root.GetComponent<RectTransform>();
            rootRect.anchorMin = new Vector2(0.08f, 0.06f);
            rootRect.anchorMax = new Vector2(0.92f, 0.94f);
            rootRect.offsetMin = Vector2.zero;
            rootRect.offsetMax = Vector2.zero;
            root.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.88f);
            _aiPreviewPanel = root;

            const string info =
                "AI GENERATION PIPELINE\n\n" +
                "1.  OLLAMA  (Language Model — runs locally)\n" +
                "    \u2022 Generates the story: title, intro, objective, level descriptions, boss lore\n" +
                "    \u2022 Generates visual prompts for each asset type based on your theme\n" +
                "    \u2022 Generates gameplay stats: enemy speed, damage, patrol range\n\n" +
                "2.  STABLE DIFFUSION  (Image Generator — via A1111 API)\n" +
                "    \u2022 Background\n" +
                "    \u2022 Terrain tile\n" +
                "    \u2022 Player character\n" +
                "    \u2022 Ground enemy   |   Flying enemy   |   Shooting enemy\n" +
                "    \u2022 Projectile  \u2022  Pickup\n" +
                "    \u2022 Boss (Level 5 only)\n\n" +
                "    = ~9 textures per level  x  5 levels  =  ~45 images total\n\n" +
                "OPTIMISATION\n" +
                "    While you play a level, the NEXT level\u2019s textures are pre-generated\n" +
                "    in the background \u2014 so there\u2019s no waiting between levels.\n\n" +
                "Click anywhere to close";

            var txtGo = new GameObject("InfoText", typeof(RectTransform), typeof(TextMeshProUGUI));
            txtGo.transform.SetParent(root.transform, false);
            var txtRect = txtGo.GetComponent<RectTransform>();
            txtRect.anchorMin = new Vector2(0.05f, 0.05f);
            txtRect.anchorMax = new Vector2(0.95f, 0.95f);
            txtRect.offsetMin = Vector2.zero;
            txtRect.offsetMax = Vector2.zero;

            var tmp = txtGo.GetComponent<TextMeshProUGUI>();
            tmp.text               = info;
            tmp.fontSize           = 26f;
            tmp.textWrappingMode = TextWrappingModes.Normal;
            tmp.overflowMode       = TextOverflowModes.Truncate;
            tmp.alignment          = TextAlignmentOptions.TopLeft;
            tmp.color              = Color.white;
            tmp.lineSpacing        = 4f;

            // Click-anywhere-to-close
            var closeGo = new GameObject("CloseOverlay",
                typeof(RectTransform), typeof(Image), typeof(Button));
            closeGo.transform.SetParent(root.transform, false);
            var closeRect = closeGo.GetComponent<RectTransform>();
            closeRect.anchorMin = Vector2.zero;
            closeRect.anchorMax = Vector2.one;
            closeRect.offsetMin = Vector2.zero;
            closeRect.offsetMax = Vector2.zero;
            closeGo.GetComponent<Image>().color = Color.clear; // invisible
            closeGo.GetComponent<Button>().onClick.AddListener(
                () => root.SetActive(false));
            // Put behind the text so text is still readable but the whole panel is clickable.
            closeGo.transform.SetAsFirstSibling();

            root.SetActive(false);
        }
    }
}
