using System.Collections.Generic;
using UnityEngine;

namespace JellyMerger.SoftPhysics
{
    /// <summary>Điều khiển: chọn thạch trong hàng chờ, kéo để ngắm, thả để bắn.</summary>
    public sealed class SoftMergeGame : MonoBehaviour
    {
        [SerializeField] private JellyPhysicsParams physics = new JellyPhysicsParams();

        [Header("Hàng chờ")]
        [SerializeField] private JellyPhysicsParams queuePhysics = new JellyPhysicsParams { SkinStiffness = 240f, Gravity = -7f };
        [SerializeField, Range(3, 4)] private int queueSize = 4;
        [SerializeField, Range(1, 5)] private int maxSpawnLevel = 3;
        [SerializeField, Range(2, 5)] private int maxQueueLevel = 4;
        [SerializeField] private float queueFloorY = 4.2f;
        [SerializeField] private float queueHeight = 0.85f;
        [SerializeField, Range(1f, 3f)] private float queueAspect = 2.6f;   // độ dẹt ngang của khối chờ
        [SerializeField] private float queueSqueeze = 7f;      // lực ép các khối lại thành hàng ngang
        [SerializeField] private float enterSpeed = 7f;
        [SerializeField] private float spawnInterval = 0.35f;

        [Header("Bắn")]
        [SerializeField] private float minShotSpeed = 6f;
        [SerializeField] private float maxShotSpeed = 20f;
        [SerializeField] private float minDragDistance = 0.25f;
        [SerializeField] private float maxDragDistance = 2.5f;
        [SerializeField, Range(0f, 45f)] private float minDownAngle = 8f;
        [SerializeField] private float shotCooldown = 0.35f;

        [Header("Khác")]
        [SerializeField] private int maxBodies = 40;
        [SerializeField] private float shakeStrength = 1f;
        [SerializeField] private bool showHelp;
        [SerializeField] private Color[] levelColors =
        {
            new Color32(142, 220, 208, 255),   // 2    ngọc
            new Color32(255, 200, 120, 255),   // 4    cam
            new Color32(170, 180, 248, 255),   // 8    tím xanh
            new Color32(200, 220, 120, 255),   // 16   vàng chanh
            new Color32(245, 143, 207, 255),   // 32   hồng
            new Color32(120, 200, 245, 255),   // 64   xanh dương
            new Color32(240, 154, 128, 255),   // 128  cá hồi
            new Color32(168, 224, 168, 255),   // 256  xanh lá
            new Color32(198, 160, 240, 255),   // 512  tím
            new Color32(248, 220, 110, 255)    // 1024 vàng
        };

        private SoftPhysicsWorld _world;     // bình chơi
        private SoftPhysicsWorld _queue;     // hàng chờ
        private Camera _camera;
        private Material _material;
        private Font _font;
        private readonly Dictionary<int, SoftBlobView> _views = new Dictionary<int, SoftBlobView>();
        private readonly HashSet<int> _alive = new HashSet<int>();
        private readonly List<int> _dead = new List<int>();

        private LineRenderer _arrowShaft;
        private LineRenderer _arrowHead;
        private SoftBlob _selected;
        private bool _dragging;
        private bool _nextFromLeft = true;
        private Vector2 _pressPosition;
        private Vector2 _drag;
        private float _cooldown;
        private float _spawnTimer;

        public SoftPhysicsWorld World => _world;
        public SoftPhysicsWorld Queue => _queue;
        public SoftBlob Selected => _selected;

        /// <summary>Đang giữ chuột và đã kéo ra một hướng bắn hợp lệ.</summary>
        public bool IsAiming => _dragging && _selected != null && TryGetShot(_drag, out _);

        private void Awake()
        {
            _world = new SoftPhysicsWorld(physics) { CeilingY = queueFloorY + queueHeight + 0.1f };
            _queue = new SoftPhysicsWorld(queuePhysics)
            {
                Width = _world.Width,
                FloorY = queueFloorY,
                CeilingY = queueFloorY + queueHeight,
                CornerRadius = 0f,
                RestAspect = queueAspect,
                MaxLevel = maxQueueLevel,
                CenterPull = queueSqueeze,
                SingleRow = true
            };
            _queue.Merged += OnQueueMerged;

            _material = new Material(Shader.Find("Sprites/Default"));
            _font = Font.CreateDynamicFontFromOSFont(new[] { "Bahnschrift", "Roboto", "Arial" }, 96);
            _camera = Camera.main;
            _camera.orthographic = true;
            _camera.transform.position = new Vector3(0f, 0.45f, -10f);
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = Color.black;
            FitCamera();
            BuildVessel();
            BuildArrow();
        }

        private void Update()
        {
            FitCamera();
            _cooldown -= Time.deltaTime;

            if (Input.GetKeyDown(KeyCode.R)) Restart();
            if (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.S)) _world.Shake(shakeStrength);

            HandlePointer(_camera.ScreenToWorldPoint(Input.mousePosition));
            Simulate(Time.deltaTime);
            SyncViews();
            UpdateArrow();
        }

        /// <summary>Một bước của cả bình chơi lẫn hàng chờ.</summary>
        public void Simulate(float deltaTime)
        {
            RefillQueue(deltaTime);
            _queue.Step(deltaTime);
            _world.Step(deltaTime);
        }

        // Khối mới trượt vào từ hai bên cho đến khi hàng chờ đủ số lượng
        private void RefillQueue(float deltaTime)
        {
            _spawnTimer -= deltaTime;
            if (_spawnTimer > 0f || _queue.Bodies.Count >= queueSize) return;

            // Ưu tiên bên đang ít khối hơn, bằng nhau thì luân phiên
            int balance = 0;
            foreach (var blob in _queue.Bodies) balance += blob.Center.x < 0f ? -1 : 1;
            bool fromLeft = balance > 0 || (balance == 0 && _nextFromLeft);

            int level = Random.Range(1, Mathf.Min(maxSpawnLevel, maxQueueLevel) + 1);
            float radius = _queue.RadiusForLevel(level);
            float side = fromLeft ? -1f : 1f;
            // Viên dẹt rộng hơn và thấp hơn khối tròn cùng cấp
            var position = new Vector2(side * (_queue.Width * 0.5f + radius * 1.4f), queueFloorY + radius * 0.66f + 0.03f);

            SoftBlob spawned = _queue.Spawn(level, position, new Vector2(-side * enterSpeed, 0f));
            spawned.IsEntering = true;
            _nextFromLeft = !fromLeft;
            _spawnTimer = spawnInterval;
        }

        private void OnQueueMerged(SoftBlob a, SoftBlob b, SoftBlob merged)
        {
            // Khối đang chọn vừa merge thì chọn tiếp khối kết quả
            if (_selected == a || _selected == b) _selected = merged;
        }

        // Cảm ứng cũng đi qua đây vì Unity giả lập chuột trái bằng ngón tay đầu tiên
        private void HandlePointer(Vector2 pointer)
        {
            if (Input.GetMouseButtonDown(0)) BeginAim(pointer);
            if (!_dragging) return;

            UpdateAim(pointer);
            if (Input.GetMouseButtonDown(1) || Input.GetKeyDown(KeyCode.Escape)) CancelAim();
            else if (Input.GetMouseButtonUp(0)) ReleaseAim();
        }

        /// <summary>Nhấn xuống ở bất kỳ đâu: nhắm khối chờ gần điểm nhấn nhất.</summary>
        public void BeginAim(Vector2 pointer)
        {
            _dragging = true;
            _pressPosition = pointer;
            _drag = Vector2.zero;
            _selected = NearestQueueBlob(pointer);
        }

        public void UpdateAim(Vector2 pointer)
        {
            if (_dragging) _drag = pointer - _pressPosition;
        }

        /// <summary>Thả chuột: bắn nếu đã kéo ra hướng hợp lệ, ngược lại bỏ qua.</summary>
        public bool ReleaseAim()
        {
            bool shot = _dragging && TryShoot(_drag);
            CancelAim();
            return shot;
        }

        public void CancelAim()
        {
            _dragging = false;
            _selected = null;
        }

        /// <summary>Khối chờ (đã trượt vào xong) có mép gần điểm này nhất.</summary>
        public SoftBlob NearestQueueBlob(Vector2 point)
        {
            SoftBlob nearest = null;
            float best = float.MaxValue;
            foreach (var blob in _queue.Bodies)
            {
                if (blob.IsEntering) continue;
                if (SoftPhysicsWorld.Contains(blob.Points, point)) return blob;

                foreach (var particle in blob.Points)
                {
                    float distance = (particle - point).sqrMagnitude;
                    if (distance < best) { best = distance; nearest = blob; }
                }
            }
            return nearest;
        }

        /// <summary>Đổi đoạn kéo chuột thành vận tốc bắn. false nếu kéo quá ngắn hoặc không hướng xuống.</summary>
        public bool TryGetShot(Vector2 drag, out Vector2 velocity)
        {
            velocity = Vector2.zero;
            float length = drag.magnitude;
            if (length < minDragDistance) return false;

            Vector2 direction = drag / length;
            if (direction.y > -Mathf.Sin(minDownAngle * Mathf.Deg2Rad)) return false;

            velocity = direction * Mathf.Lerp(minShotSpeed, maxShotSpeed, Power(length));
            return true;
        }

        private bool CanShoot =>
            _selected != null && !_selected.IsEntering && _cooldown <= 0f && _world.Bodies.Count < maxBodies;

        /// <summary>Chuyển khối đang chọn từ hàng chờ xuống bình với hướng đã kéo.</summary>
        public bool TryShoot(Vector2 drag)
        {
            if (!CanShoot || !TryGetShot(drag, out Vector2 velocity)) return false;

            SoftBlob blob = _selected;
            _queue.Remove(blob);
            _world.Adopt(blob, velocity);
            _selected = null;
            _cooldown = shotCooldown;
            _spawnTimer = Mathf.Max(_spawnTimer, spawnInterval);
            return true;
        }

        public void Restart()
        {
            _world.Clear();
            _queue.Clear();
            CancelAim();
            _cooldown = 0f;
            _spawnTimer = 0f;
        }

        private float Power(float dragLength) => Mathf.InverseLerp(minDragDistance, maxDragDistance, dragLength);

        private void BuildArrow()
        {
            _arrowShaft = CreateLine("Arrow Shaft", 31000);
            _arrowShaft.startWidth = _arrowShaft.endWidth = 0.11f;
            _arrowShaft.numCapVertices = 4;

            _arrowHead = CreateLine("Arrow Head", 31001);
            _arrowHead.startWidth = 0.42f;
            _arrowHead.endWidth = 0f;

            _arrowShaft.enabled = _arrowHead.enabled = false;
        }

        private LineRenderer CreateLine(string lineName, int sortingOrder)
        {
            var line = new GameObject(lineName).AddComponent<LineRenderer>();
            line.transform.SetParent(transform, false);
            line.sharedMaterial = _material;
            line.useWorldSpace = true;
            line.positionCount = 2;
            line.sortingOrder = sortingOrder;
            return line;
        }

        private void UpdateArrow()
        {
            float length = _drag.magnitude;
            bool visible = _dragging && _selected != null && length >= minDragDistance;
            _arrowShaft.enabled = _arrowHead.enabled = visible;
            if (!visible) return;

            bool valid = CanShoot && TryGetShot(_drag, out _);
            // Đỏ mờ: chưa bắn được, thả chuột sẽ hủy
            Color color = valid ? Color.white : VertexColor(new Color(1f, 0.3f, 0.3f, 0.6f));
            _arrowShaft.startColor = _arrowShaft.endColor = color;
            _arrowHead.startColor = _arrowHead.endColor = color;

            Vector2 direction = _drag / length;
            Vector2 start = _selected.Center + direction * (_selected.Radius + 0.18f);
            Vector2 neck = start + direction * Mathf.Lerp(0.35f, 2f, Power(length));
            _arrowShaft.SetPosition(0, start);
            _arrowShaft.SetPosition(1, neck);
            _arrowHead.SetPosition(0, neck);
            _arrowHead.SetPosition(1, neck + direction * 0.36f);
        }

        // Khối chuyển từ hàng chờ xuống bình giữ nguyên Id nên giữ nguyên view
        private void SyncViews()
        {
            _alive.Clear();
            RenderBodies(_world);
            RenderBodies(_queue);

            _dead.Clear();
            foreach (var id in _views.Keys)
                if (!_alive.Contains(id)) _dead.Add(id);
            foreach (var id in _dead)
            {
                _views[id].gameObject.SetActive(false);
                Destroy(_views[id].gameObject);
                _views.Remove(id);
            }
        }

        private void RenderBodies(SoftPhysicsWorld world)
        {
            foreach (var blob in world.Bodies)
            {
                _alive.Add(blob.Id);
                if (!_views.TryGetValue(blob.Id, out var view))
                {
                    view = SoftBlobView.Create(transform, _material, _font, blob.Level, ColorFor(blob.Level),
                        (blob.Id % 14000) * 2);
                    _views.Add(blob.Id, view);
                }
                view.Outline = blob == _selected && IsAiming;   // viền trắng chỉ hiện khi đang ngắm
                view.Render(blob);
            }
        }

        private Color ColorFor(int level) => levelColors[(level - 1) % levelColors.Length];

        private static Color VertexColor(Color color) =>
            QualitySettings.activeColorSpace == ColorSpace.Linear ? color.linear : color;

        private void FitCamera()
        {
            float widthNeeded = (_world.Width * 0.5f + 0.4f) / Mathf.Max(0.1f, _camera.aspect);
            _camera.orthographicSize = Mathf.Max(5.8f, widthNeeded);
        }

        // Bình thủy tinh: đáy bo tròn, vai thu vào và cổ có nắp
        private void BuildVessel()
        {
            const float wall = 0.1f;               // khoảng cách từ biên vật lý tới tâm nét vẽ
            float side = _world.Width * 0.5f + wall;
            float bottom = _world.FloorY - wall;
            float shoulder = _world.CeilingY - 0.15f;
            float neck = side - 0.45f;
            float rim = shoulder + 0.75f;

            var right = new List<Vector3>
            {
                new Vector3(neck + 0.08f, rim),
                new Vector3(neck, rim - 0.09f)
            };

            // Vai bình: đường Bezier từ chân cổ xuống thành bên
            var p0 = new Vector3(neck, shoulder + 0.5f);
            var p1 = new Vector3(neck, shoulder + 0.2f);
            var p2 = new Vector3(side, shoulder + 0.35f);
            var p3 = new Vector3(side, shoulder);
            for (int i = 0; i <= 12; i++)
            {
                float t = i / 12f, u = 1f - t;
                right.Add(u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3);
            }

            // Góc đáy cùng tâm với góc bo của vật lý
            float radius = _world.CornerRadius + wall;
            var corner = new Vector3(side - radius, bottom + radius);
            for (int i = 0; i <= 12; i++)
            {
                float angle = -Mathf.PI * 0.5f * i / 12f;
                right.Add(corner + new Vector3(Mathf.Cos(angle), Mathf.Sin(angle)) * radius);
            }

            var outline = new List<Vector3>(right);
            for (int i = right.Count - 1; i >= 0; i--)
                outline.Add(new Vector3(-right[i].x, right[i].y));

            Vector3[] points = outline.ToArray();
            DrawLoop("Vessel Glass", 0.18f, new Color32(56, 92, 100, 255), 0, points);
            DrawLoop("Vessel Highlight", 0.045f, new Color32(132, 172, 178, 255), 1, points);
        }

        private void DrawLoop(string lineName, float width, Color color, int sortingOrder, Vector3[] points)
        {
            var line = CreateLine(lineName, sortingOrder);
            line.widthMultiplier = width;
            line.numCornerVertices = 6;
            line.loop = true;
            line.startColor = line.endColor = VertexColor(color);
            line.positionCount = points.Length;
            line.SetPositions(points);
        }

        private void OnGUI()
        {
            if (!showHelp && !Input.GetKey(KeyCode.H)) return;   // giữ H để xem hướng dẫn

            float y = Screen.height - 66f;
            GUI.Label(new Rect(10, y, 600, 22), "Nhấn ở bất kỳ đâu để chọn thạch gần nhất  |  Kéo để ngắm, thả để bắn");
            GUI.Label(new Rect(10, y + 20, 600, 22), "Chuột phải / Esc: hủy  |  Space / S: lắc  |  R: chơi lại");
            GUI.Label(new Rect(10, y + 40, 600, 22), $"Số khối: {_world.Bodies.Count}/{maxBodies}");
        }

        private void OnDestroy()
        {
            if (_material != null) Destroy(_material);
            if (_font != null) Destroy(_font);
        }
    }
}
