using System.Collections.Generic;
using UnityEngine;

namespace JellyMerger.SoftPhysics
{
    /// <summary>Điều khiển: thả thạch bằng chuột, lắc bình, chơi lại.</summary>
    public sealed class SoftMergeGame : MonoBehaviour
    {
        [SerializeField] private JellyPhysicsParams physics = new JellyPhysicsParams();
        [SerializeField, Range(1, 5)] private int maxSpawnLevel = 3;
        [SerializeField] private float dropCooldown = 0.45f;
        [SerializeField] private int maxBodies = 40;
        [SerializeField] private float spawnY = 4.6f;
        [SerializeField] private float shakeStrength = 1f;
        [SerializeField] private Color[] levelColors =
        {
            new Color(0.35f, 0.78f, 1.00f), new Color(0.45f, 0.85f, 0.45f), new Color(1.00f, 0.75f, 0.25f),
            new Color(1.00f, 0.48f, 0.38f), new Color(0.90f, 0.40f, 0.72f), new Color(0.62f, 0.48f, 0.95f),
            new Color(0.25f, 0.75f, 0.70f), new Color(0.95f, 0.35f, 0.45f), new Color(0.40f, 0.50f, 0.90f),
            new Color(0.95f, 0.85f, 0.20f)
        };

        private SoftPhysicsWorld _world;
        private Camera _camera;
        private Material _material;
        private Font _font;
        private readonly Dictionary<int, SoftBlobView> _views = new Dictionary<int, SoftBlobView>();
        private readonly HashSet<int> _alive = new HashSet<int>();
        private readonly List<int> _dead = new List<int>();

        private SoftBlob _preview;
        private SoftBlobView _previewView;
        private float _cooldown;
        private float _aimX;

        public SoftPhysicsWorld World => _world;

        private void Awake()
        {
            _world = new SoftPhysicsWorld(physics);
            _material = new Material(Shader.Find("Sprites/Default"));
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            _camera = Camera.main;
            _camera.orthographic = true;
            _camera.transform.position = new Vector3(0f, 0f, -10f);
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = new Color(0.12f, 0.13f, 0.19f);
            FitCamera();
            BuildVessel();
            CreatePreview();
        }

        private void Update()
        {
            FitCamera();
            _cooldown -= Time.deltaTime;

            if (Input.GetKeyDown(KeyCode.R)) Restart();
            if (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.S)) _world.Shake(shakeStrength);

            float limit = _world.Width * 0.5f - _preview.Radius - physics.SkinThickness;
            _aimX = Mathf.Clamp(_camera.ScreenToWorldPoint(Input.mousePosition).x, -limit, limit);

            if (Input.GetMouseButtonDown(0)) TryDrop(_aimX);

            _world.Step(Time.deltaTime);
            SyncViews();
            RenderPreview();
        }

        public bool TryDrop(float x)
        {
            if (_cooldown > 0f || _world.Bodies.Count >= maxBodies) return false;
            _world.Spawn(_preview.Level, new Vector2(x, spawnY), new Vector2(0f, -2f));
            _cooldown = dropCooldown;
            CreatePreview();
            return true;
        }

        public void Restart()
        {
            _world.Clear();
            _cooldown = 0f;
        }

        private void CreatePreview()
        {
            int level = Random.Range(1, maxSpawnLevel + 1);
            _preview = new SoftBlob(0, level, _world.RadiusForLevel(level), Vector2.zero, Vector2.zero,
                SoftPhysicsWorld.ParticlesForLevel(level));
            if (_previewView != null) Destroy(_previewView.gameObject);
            Color color = ColorFor(level);
            color.a = 0.45f;
            _previewView = SoftBlobView.Create(transform, _material, _font, level, color, 30000);
        }

        private void RenderPreview()
        {
            _previewView.gameObject.SetActive(_cooldown <= 0f);
            if (_cooldown > 0f) return;
            _preview.Center = new Vector2(_aimX, spawnY);
            for (int i = 0; i < _preview.ParticleCount; i++)
                _preview.Points[i] = _preview.Center + _preview.RestShape[i];
            _previewView.Render(_preview, 0f);
        }

        private void SyncViews()
        {
            _alive.Clear();
            foreach (var blob in _world.Bodies)
            {
                _alive.Add(blob.Id);
                if (!_views.TryGetValue(blob.Id, out var view))
                {
                    view = SoftBlobView.Create(transform, _material, _font, blob.Level, ColorFor(blob.Level),
                        (blob.Id % 14000) * 2);
                    _views.Add(blob.Id, view);
                }
                view.Render(blob, Time.deltaTime);
            }

            _dead.Clear();
            foreach (var id in _views.Keys)
                if (!_alive.Contains(id)) _dead.Add(id);
            foreach (var id in _dead)
            {
                Destroy(_views[id].gameObject);
                _views.Remove(id);
            }
        }

        private Color ColorFor(int level) => levelColors[(level - 1) % levelColors.Length];

        private void FitCamera()
        {
            float widthNeeded = (_world.Width * 0.5f + 0.4f) / Mathf.Max(0.1f, _camera.aspect);
            _camera.orthographicSize = Mathf.Max(5.8f, widthNeeded);
        }

        private void BuildVessel()
        {
            var line = new GameObject("Vessel").AddComponent<LineRenderer>();
            line.transform.SetParent(transform, false);
            line.sharedMaterial = _material;
            line.useWorldSpace = false;
            line.widthMultiplier = 0.1f;
            line.numCornerVertices = 4;
            line.numCapVertices = 4;
            var vesselColor = new Color(0.75f, 0.8f, 0.95f);
            if (QualitySettings.activeColorSpace == ColorSpace.Linear) vesselColor = vesselColor.linear;
            line.startColor = line.endColor = vesselColor;

            float x = _world.Width * 0.5f + 0.05f;
            float y = _world.FloorY - 0.05f;
            float bevel = _world.CornerBevel;
            var points = new[]
            {
                new Vector3(-x, spawnY - 0.6f), new Vector3(-x, y + bevel), new Vector3(-x + bevel, y),
                new Vector3(x - bevel, y), new Vector3(x, y + bevel), new Vector3(x, spawnY - 0.6f)
            };
            line.positionCount = points.Length;
            line.SetPositions(points);
        }

        private void OnGUI()
        {
            GUI.Label(new Rect(10, 8, 420, 24), "Chuột trái: thả thạch   |   Space / S: lắc   |   R: chơi lại");
            GUI.Label(new Rect(10, 28, 420, 24), $"Số khối: {_world.Bodies.Count}/{maxBodies}");
        }

        private void OnDestroy()
        {
            if (_material != null) Destroy(_material);
        }
    }
}
