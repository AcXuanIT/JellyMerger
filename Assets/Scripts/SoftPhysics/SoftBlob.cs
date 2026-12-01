using UnityEngine;

namespace JellyMerger.SoftPhysics
{
    /// <summary>Một khối thạch: vòng hạt biên khép kín (ngược chiều kim đồng hồ) và dữ liệu lõi.</summary>
    public sealed class SoftBlob
    {
        private const int CurveSamples = 128;
        private static readonly Vector2[] Curve = new Vector2[CurveSamples + 1];
        private static readonly float[] CurveLength = new float[CurveSamples + 1];

        public readonly int Id;
        public readonly int Level;
        public readonly int ParticleCount;
        public readonly float Radius;
        public readonly float RestArea;
        public readonly float InvParticleMass;

        public readonly Vector2[] Points;
        public readonly Vector2[] PreviousPoints;
        public readonly Vector2[] Velocities;
        public readonly Vector2[] RestShape;      // hình dạng nghỉ cục bộ
        public readonly float[] RestEdges;        // chiều dài nghỉ của cạnh i -> i+1

        public Vector2 Center;
        public Vector2 CenterVelocity;
        public Vector2 BoundsMin;
        public Vector2 BoundsMax;
        public float Area;                        // diện tích có dấu (âm = bị lộn ngược)
        public float MaterialAngle;               // radian
        public float Growth = 1f;                 // < 1 khi vừa merge, tiến dần về 1
        public bool IsEntering;                   // đang trượt vào từ ngoài, chưa bị thành bên chặn
        public bool LockUpright;                  // giữ hình nghỉ nằm ngang, không xoay

        internal bool PendingMerge;
        internal float AreaLambda;
        internal readonly byte[] WallHits;

        /// <summary>Tỉ lệ ngang/dọc của hình nghỉ. 1 = tròn, lớn hơn 1 = viên dẹt nằm ngang.</summary>
        public float Aspect { get; private set; } = 1f;

        public float TargetArea => RestArea * Growth * Growth;

        private const float WobbleCycles = 3f;     // số nhịp rung trong một hiệu ứng merge
        private float _mergeTime;
        private float _mergeDuration;
        private float _wobbleAmplitude;
        private float _stretch = 1f;               // hệ số giãn theo trục merge, 1 = không rung
        private Vector2 _mergeAxis = Vector2.right;

        /// <summary>Đang chạy hiệu ứng merge, chưa được merge tiếp.</summary>
        public bool IsMerging => _mergeTime < _mergeDuration;

        /// <summary>Tiến độ hiệu ứng merge, 0 đến 1 (1 = đã xong hoặc không có).</summary>
        public float MergeProgress => IsMerging ? _mergeTime / _mergeDuration : 1f;

        public void StartMergeEffect(float duration, float wobbleAmplitude, Vector2 axis)
        {
            _mergeTime = 0f;
            _mergeDuration = duration;
            _wobbleAmplitude = wobbleAmplitude;
            _mergeAxis = axis.sqrMagnitude > 1e-8f ? axis.normalized : Vector2.right;
            _stretch = 1f;
        }

        internal void AdvanceMergeEffect(float dt)
        {
            if (!IsMerging) return;
            _mergeTime = Mathf.Min(_mergeTime + dt, _mergeDuration);
            float progress = MergeProgress;
            float fade = (1f - progress) * (1f - progress);
            // Biên mới đang kéo dài theo trục merge nên nhịp đầu co lại theo trục đó
            _stretch = 1f - _wobbleAmplitude * fade * Mathf.Sin(progress * WobbleCycles * Mathf.PI * 2f);
        }

        /// <summary>Co giãn một vector theo nhịp rung, giữ nguyên diện tích.</summary>
        internal Vector2 Wobble(Vector2 v)
        {
            if (_stretch == 1f) return v;
            float along = Vector2.Dot(v, _mergeAxis);
            Vector2 side = v - _mergeAxis * along;
            return _mergeAxis * (along * _stretch) + side / _stretch;
        }

        public SoftBlob(int id, int level, float radius, Vector2 center, Vector2 velocity, int particleCount)
        {
            Id = id;
            Level = level;
            Radius = radius;
            ParticleCount = Mathf.Max(12, particleCount);

            Points = new Vector2[ParticleCount];
            PreviousPoints = new Vector2[ParticleCount];
            Velocities = new Vector2[ParticleCount];
            RestShape = new Vector2[ParticleCount];
            RestEdges = new float[ParticleCount];
            WallHits = new byte[ParticleCount];

            float step = Mathf.PI * 2f / ParticleCount;
            // Diện tích của đa giác nghỉ, để ràng buộc bằng 0 đúng ở trạng thái nghỉ
            RestArea = 0.5f * ParticleCount * radius * radius * Mathf.Sin(step);
            InvParticleMass = ParticleCount / RestArea;

            for (int i = 0; i < ParticleCount; i++)
            {
                RestShape[i] = new Vector2(Mathf.Cos(i * step), Mathf.Sin(i * step)) * radius;
                Points[i] = PreviousPoints[i] = center + RestShape[i];
                Velocities[i] = velocity;
            }
            RefreshRestEdges();

            Center = center;
            CenterVelocity = velocity;
            RefreshGeometry();
        }

        /// <summary>Đổi hình nghỉ sang siêu elip có tỉ lệ cho trước, giữ nguyên diện tích.</summary>
        public void SetAspect(float aspect)
        {
            aspect = Mathf.Max(1f, aspect);
            if (aspect == Aspect) return;
            Aspect = aspect;

            // Càng dẹt thì hai cạnh trên dưới càng phẳng
            float exponent = 2f / Mathf.Lerp(2f, 3.2f, aspect - 1f);
            for (int i = 0; i <= CurveSamples; i++)
            {
                float angle = i * Mathf.PI * 2f / CurveSamples;
                float c = Mathf.Cos(angle), s = Mathf.Sin(angle);
                Curve[i] = new Vector2(
                    aspect * Mathf.Sign(c) * Mathf.Pow(Mathf.Abs(c), exponent),
                    Mathf.Sign(s) * Mathf.Pow(Mathf.Abs(s), exponent));
                CurveLength[i] = i == 0 ? 0f : CurveLength[i - 1] + Vector2.Distance(Curve[i - 1], Curve[i]);
            }

            // Rải hạt cách đều theo chiều dài đường cong
            int segment = 1;
            for (int i = 0; i < ParticleCount; i++)
            {
                float distance = CurveLength[CurveSamples] * i / ParticleCount;
                while (segment < CurveSamples && CurveLength[segment] < distance) segment++;
                float span = CurveLength[segment] - CurveLength[segment - 1];
                float t = span > 1e-6f ? (distance - CurveLength[segment - 1]) / span : 0f;
                RestShape[i] = Vector2.Lerp(Curve[segment - 1], Curve[segment], t);
            }

            float area = 0f;
            for (int i = 0; i < ParticleCount; i++)
            {
                Vector2 a = RestShape[i], b = RestShape[(i + 1) % ParticleCount];
                area += 0.5f * (a.x * b.y - b.x * a.y);
            }
            float scale = Mathf.Sqrt(RestArea / area);
            for (int i = 0; i < ParticleCount; i++) RestShape[i] *= scale;
            RefreshRestEdges();
        }

        private void RefreshRestEdges()
        {
            for (int i = 0; i < ParticleCount; i++)
                RestEdges[i] = Vector2.Distance(RestShape[i], RestShape[(i + 1) % ParticleCount]);
        }

        public void ResetToRestShape()
        {
            for (int i = 0; i < ParticleCount; i++)
                Points[i] = PreviousPoints[i] = Center + RestShape[i] * Growth;
            MaterialAngle = 0f;
            RefreshGeometry();
        }

        public void RefreshGeometry()
        {
            Vector2 sum = Vector2.zero;
            Vector2 min = Points[0], max = Points[0];
            for (int i = 0; i < ParticleCount; i++)
            {
                Vector2 p = Points[i];
                sum += p;
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
            Center = sum / ParticleCount;
            BoundsMin = min;
            BoundsMax = max;

            // Diện tích (tính tương đối so với tâm để giảm sai số) + góc shape matching 2D
            float area2 = 0f, dot = 0f, cross = 0f;
            for (int i = 0; i < ParticleCount; i++)
            {
                Vector2 r = Points[i] - Center;
                Vector2 n = Points[(i + 1) % ParticleCount] - Center;
                Vector2 s = RestShape[i];
                area2 += r.x * n.y - n.x * r.y;
                dot += s.x * r.x + s.y * r.y;
                cross += s.x * r.y - s.y * r.x;
            }
            Area = area2 * 0.5f;
            if (LockUpright)
                MaterialAngle = 0f;
            else if (dot * dot + cross * cross > 1e-10f)
                MaterialAngle = Mathf.Atan2(cross, dot);
        }
    }
}
