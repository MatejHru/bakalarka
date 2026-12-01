using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace UI
{
    /// <summary>
    /// Displays persistent run stats (score and lives) in the game HUD.
    /// </summary>
    public sealed class GameHudController : MonoBehaviour
    {
        [SerializeField] private TMP_Text scoreText;
        [SerializeField] private TMP_Text livesText;
        [SerializeField] private TMP_Text levelText;
        private readonly Image[] _hearts = new Image[Game.GameSessionState.MaxLives];
        private static Sprite _fullHeart;
        private static Sprite _emptyHeart;

        public void BindTexts(TMP_Text score, TMP_Text lives, TMP_Text level)
        {
            scoreText = score;
            livesText = lives;
            levelText = level;
            RefreshAll();
        }

        private void OnEnable()
        {
            Game.GameSessionState.EnsureInitialized();
            Game.GameSessionState.ScoreChanged += OnScoreChanged;
            Game.GameSessionState.LivesChanged += OnLivesChanged;
            Game.GameSessionState.LevelChanged += OnLevelChanged;

            RefreshAll();
        }

        private void OnDisable()
        {
            Game.GameSessionState.ScoreChanged -= OnScoreChanged;
            Game.GameSessionState.LivesChanged -= OnLivesChanged;
            Game.GameSessionState.LevelChanged -= OnLevelChanged;
        }

        private void OnScoreChanged(int score)
        {
            if (scoreText != null) scoreText.text = $"Score: {score}";
        }

        private void OnLivesChanged(int lives)
        {
            if (livesText == null) return;
            livesText.text = "Lives";
            livesText.fontSize = 28f;
            if (_fullHeart == null) _fullHeart = CreateHeartSprite(true);
            if (_emptyHeart == null) _emptyHeart = CreateHeartSprite(false);
            for (int i = 0; i < _hearts.Length; i++)
            {
                if (_hearts[i] == null)
                {
                    var icon = new GameObject($"Life {i + 1}", typeof(RectTransform), typeof(Image));
                    icon.transform.SetParent(livesText.transform, false);
                    var rect = icon.GetComponent<RectTransform>();
                    rect.anchorMin = rect.anchorMax = new Vector2(0f, 0.5f);
                    rect.anchoredPosition = new Vector2(90f + i * 35f, 0f);
                    rect.sizeDelta = new Vector2(32f, 32f);
                    _hearts[i] = icon.GetComponent<Image>();
                    _hearts[i].raycastTarget = false;
                }
                _hearts[i].sprite = i < lives ? _fullHeart : _emptyHeart;
                _hearts[i].color = i < lives ? new Color(1f, 0.44f, 0.46f) : new Color(1f, 0.86f, 0.87f, 0.8f);
            }
        }

        private static Sprite CreateHeartSprite(bool filled)
        {
            const int size = 48;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = (x - (size - 1) * 0.5f) * 2.65f / size;
                float v = (y - (size - 1) * 0.54f) * 2.65f / size;
                bool inside = IsHeart(u, v);
                bool interior = IsHeart(u + 0.15f, v) && IsHeart(u - 0.15f, v)
                    && IsHeart(u, v + 0.15f) && IsHeart(u, v - 0.15f);
                if (inside && (filled || !interior)) pixels[y * size + x] = Color.white;
            }
            texture.SetPixels32(pixels);
            texture.Apply(false);
            return Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
        }

        private static bool IsHeart(float x, float y)
        {
            float distance = x * x + y * y - 1f;
            return distance * distance * distance <= x * x * y * y * y;
        }

        private void OnLevelChanged(int level)
        {
            if (levelText != null) levelText.text = $"Level: {level}/{Game.GameSessionState.MaxLevelIndex}";
        }

        private void RefreshAll()
        {
            OnScoreChanged(Game.GameSessionState.Score);
            OnLivesChanged(Game.GameSessionState.Lives);
            OnLevelChanged(Game.GameSessionState.CurrentLevelIndex);
        }
    }
}
