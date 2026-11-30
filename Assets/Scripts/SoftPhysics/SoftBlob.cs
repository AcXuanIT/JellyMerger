using UnityEngine;

namespace JellyMerger.SoftPhysics
{
    /// <summary>Một khối thạch: vòng hạt biên khép kín (ngược chiều kim đồng hồ) và dữ liệu lõi.</summary>
    public sealed class SoftBlob
    {
        public readonly int Id;
        public readonly int Level;
        public readonly int ParticleCount;
        public readonly float Radius;
        public readonly float RestArea;
        public readonly float RestEdgeLength;
        public readonly float InvParticleMass;

        public readonly Vector2[] Points;
        public readonly Vector2[] PreviousPoints;
        public readonly Vector2[] Velocities;
        public readonly Vector2[] RestShape;      // hình dạng nghỉ cục bộ

        public Vector2 Center;
        public Vector2 CenterVelocity;
        public Vector2 BoundsMin;
        public Vector2 BoundsMax;
        public float Area;                        // diện tích có dấu (âm = bị lộn ngược)
        public float MaterialAngle;               // radian
        public float Growth = 1f;                 // < 1 khi vừa merge, tiến dần về 1
        public float MergeCooldown;

        internal bool PendingMerge;
        internal float AreaLambda;
        internal readonly byte[] WallHits;

        public float TargetArea => RestArea * Growth * Growth;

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
            WallHits = new byte[ParticleCount];

            float step = Mathf.PI * 2f / ParticleCount;
            for (int i = 0; i < ParticleCount; i++)
            {
                RestShape[i] = new Vector2(Mathf.Cos(i * step), Mathf.Sin(i * step)) * radius;
                Points[i] = PreviousPoints[i] = center + RestShape[i];
                Velocities[i] = velocity;
            }

            // Diện tích và cạnh của đa giác nghỉ, để ràng buộc bằng 0 đúng ở trạng thái nghỉ
            RestArea = 0.5f * ParticleCount * radius * radius * Mathf.Sin(step);
            RestEdgeLength = 2f * radius * Mathf.Sin(step * 0.5f);
            InvParticleMass = ParticleCount / RestArea;
            Center = center;
            CenterVelocity = velocity;
            RefreshGeometry();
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
            if (dot * dot + cross * cross > 1e-10f)
                MaterialAngle = Mathf.Atan2(cross, dot);
        }
    }
}
