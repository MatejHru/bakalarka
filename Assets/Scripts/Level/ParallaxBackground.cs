using UnityEngine;

namespace Level
{
    [DefaultExecutionOrder(50)]
    [RequireComponent(typeof(SpriteRenderer))]
    public class ParallaxBackground : MonoBehaviour
    {
        [Range(0f, 1f)]
        [Tooltip("Fraction of horizontal camera movement followed by the background.")]
        public float parallaxFactor = 0.9f;

        [Range(0f, 1f)]
        [Tooltip("Fraction of vertical camera movement left as parallax. Zero follows the camera.")]
        public float verticalParallax;

        [Tooltip("Fallback camera travel while no generated layout has been supplied.")]
        public float maxLevelWidth = 220f;

        public Camera targetCamera;

        [HideInInspector] public bool lockToCameraX;

        private SpriteRenderer _renderer;
        private Sprite _fittedSprite;
        private Vector2 _anchor;
        private float _travel;
        private float _aspect;
        private float _cameraSize;
        private bool _hasLayout;

        private void Awake()
        {
            _renderer = GetComponent<SpriteRenderer>();
            if (targetCamera == null) targetCamera = Camera.main;
        }

        private void Start()
        {
            if (targetCamera == null) return;
            if (!_hasLayout) _anchor = targetCamera.transform.position;
            FitToScreen();
        }

        public void SetRoute(Vector2 spawn, Vector2 exit)
        {
            _travel = Mathf.Abs(exit.x - spawn.x);
            _anchor = (spawn + exit) * 0.5f;
            _hasLayout = true;
            FitToScreen();
        }

        public void FitToScreen()
        {
            if (targetCamera == null || _renderer == null || _renderer.sprite == null) return;

            var size = _renderer.sprite.bounds.size;
            if (size.x <= 0f || size.y <= 0f) return;

            _fittedSprite = _renderer.sprite;
            _cameraSize = targetCamera.orthographicSize;
            _aspect = targetCamera.aspect;
            float cameraHeight = _cameraSize * 2f;
            float drift = lockToCameraX ? 0f : (_hasLayout ? _travel : maxLevelWidth) * (1f - parallaxFactor);
            float scale = Mathf.Max((cameraHeight * _aspect + drift + 2f) / size.x, cameraHeight * 1.10f / size.y);
            transform.localScale = new Vector3(scale, scale, 1f);
        }

        private void LateUpdate()
        {
            if (targetCamera == null || _renderer == null || _renderer.sprite == null) return;
            if (_fittedSprite != _renderer.sprite || !Mathf.Approximately(_aspect, targetCamera.aspect) ||
                !Mathf.Approximately(_cameraSize, targetCamera.orthographicSize))
                FitToScreen();

            Vector3 camera = targetCamera.transform.position;
            Bounds bounds = _renderer.bounds;
            Vector3 centerOffset = bounds.center - transform.position;
            float marginX = Mathf.Max(0f, bounds.extents.x - _cameraSize * _aspect);
            float marginY = Mathf.Max(0f, bounds.extents.y - _cameraSize);
            float desiredX = lockToCameraX ? camera.x : Mathf.Lerp(_anchor.x, camera.x, parallaxFactor);
            float desiredY = Mathf.Lerp(camera.y, _anchor.y, verticalParallax);
            transform.position = new Vector3(
                Mathf.Clamp(desiredX, camera.x - marginX, camera.x + marginX) - centerOffset.x,
                Mathf.Clamp(desiredY, camera.y - marginY, camera.y + marginY) - centerOffset.y,
                transform.position.z);
        }
    }
}
