using System;
using System.Collections.Generic;
using UnityEngine;

namespace JellyMerger.SoftPhysics
{
    [Serializable]
    public class JellyPhysicsParams
    {
        [Header("Bước mô phỏng")]
        [Min(0.002f)] public float FixedDelta = 1f / 120f;
        [Range(1, 16)] public int ContactIterations = 4;
        [Range(1, 16)] public int MaxSubstepsPerFrame = 8;

        [Header("Ngoại lực")]
        public float Gravity = -18f;
        [Range(0f, 5f)] public float LinearDamping = 0.8f;

        [Header("Chất thạch")]
        [Range(0f, 600f)] public float SkinStiffness = 340f;    // shape matching
        [Range(0f, 30f)] public float SkinDamping = 7f;         // tắt rung bề mặt
        [Min(0f)] public float AreaCompliance = 0.000005f;      // 0 = giữ diện tích cứng tuyệt đối
        [Range(0f, 1f)] public float EdgeStiffness = 0.2f;
        [Range(0.3f, 1.5f)] public float MaxDeformation = 0.5f;          // độ lệch tối đa so với dáng nghỉ (theo bán kính)
        [Range(0f, 1f)] public float DeformationStiffness = 0.2f;

        [Header("Va chạm")]
        [Range(0f, 1f)] public float WallRestitution = 0.25f;
        [Range(0f, 20f)] public float FloorFriction = 5f;
        [Range(0.005f, 0.1f)] public float SkinThickness = 0.025f;
        public float MaxSpeed = 25f;

        [Header("Merge và ngủ")]
        [Range(0.2f, 2f)] public float MergeEffectDuration = 0.9f;   // trong lúc này khối không merge tiếp
        [Range(0f, 0.4f)] public float MergeWobble = 0.22f;          // biên độ rung sau merge
        public float MergeGrowSpeed = 1.6f;
        public float SleepSpeed = 0.05f;
        public float SleepDelay = 1f;
    }

    /// <summary>Bộ mô phỏng soft-body 2D, không dùng Rigidbody2D / Collider2D.</summary>
    public sealed class SoftPhysicsWorld
    {
        public readonly List<SoftBlob> Bodies = new List<SoftBlob>();
        public readonly JellyPhysicsParams Params;

        // Kích thước bình
        public float Width = 5.4f;
        public float FloorY = -4.6f;
        public float CeilingY = 6f;
        public float CornerRadius = 0.9f;     // bán kính bo hai góc đáy

        // Cấp độ
        public float BaseRadius = 0.32f;
        public float RadiusGrowth = 1.22f;
        public int MaxLevel = 10;

        /// <summary>Gia tốc ngang kéo mọi khối về giữa, ép chúng sát nhau (dùng cho hàng chờ).</summary>
        public float CenterPull;

        /// <summary>Tỉ lệ ngang/dọc mà các khối trong thế giới này hướng tới (1 = tròn).</summary>
        public float RestAspect = 1f;
        public float MorphSpeed = 4f;

        /// <summary>Không cho các khối chồng lên nhau, giữ thành một hàng ngang.</summary>
        public bool SingleRow;

        /// <summary>Cả thế giới ngủ khi mọi khối đứng yên, tránh khối ngủ lơ lửng khi mất điểm tựa.</summary>
        public bool IsSleeping { get; private set; }
        /// <summary>Tham số: hai khối cũ và khối mới.</summary>
        public event Action<SoftBlob, SoftBlob, SoftBlob> Merged;

        private readonly List<(SoftBlob a, SoftBlob b)> _merges = new List<(SoftBlob, SoftBlob)>();
        // Cặp cùng cấp đã chạm nhau nhưng còn phải đợi hiệu ứng merge chạy xong
        private readonly List<(SoftBlob a, SoftBlob b)> _waiting = new List<(SoftBlob, SoftBlob)>();
        private Vector2[] _gradients = new Vector2[64];
        private float _accumulator;
        private float _quietTime;
        private static int _nextId = 1;   // dùng chung để Id không trùng giữa các thế giới

        public SoftPhysicsWorld(JellyPhysicsParams parameters = null)
        {
            Params = parameters ?? new JellyPhysicsParams();
        }

        public float RadiusForLevel(int level) => BaseRadius * Mathf.Pow(RadiusGrowth, level - 1);

        public static int ParticlesForLevel(int level) => Mathf.Clamp(18 + level * 2, 20, 36);

        public SoftBlob Spawn(int level, Vector2 position, Vector2 velocity)
        {
            level = Mathf.Clamp(level, 1, MaxLevel);
            var blob = new SoftBlob(_nextId++, level, RadiusForLevel(level), position, velocity, ParticlesForLevel(level));
            if (RestAspect > 1f)
            {
                blob.LockUpright = true;
                blob.SetAspect(RestAspect);
                blob.ResetToRestShape();
            }
            Bodies.Add(blob);
            Wake();
            return blob;
        }

        public void Remove(SoftBlob blob)
        {
            if (Bodies.Remove(blob)) Wake();
        }

        /// <summary>Nhận một khối từ thế giới khác, giữ nguyên hình dạng và đặt vận tốc mới.</summary>
        public void Adopt(SoftBlob blob, Vector2 velocity)
        {
            blob.IsEntering = false;
            blob.LockUpright = RestAspect > 1f;
            blob.PendingMerge = false;
            for (int i = 0; i < blob.ParticleCount; i++)
            {
                blob.PreviousPoints[i] = blob.Points[i];
                blob.Velocities[i] = velocity;
            }
            blob.CenterVelocity = velocity;
            Bodies.Add(blob);
            Wake();
        }

        public void Clear()
        {
            Bodies.Clear();
            _merges.Clear();
            _waiting.Clear();
            _accumulator = 0f;
            Wake();
        }

        public void Wake()
        {
            IsSleeping = false;
            _quietTime = 0f;
        }

        public void Shake(float strength)
        {
            foreach (var b in Bodies)
            {
                var impulse = new Vector2(
                    -b.Center.x * 0.4f + UnityEngine.Random.Range(-1.5f, 1.5f),
                    UnityEngine.Random.Range(4f, 7f)) * strength;
                for (int i = 0; i < b.ParticleCount; i++) b.Velocities[i] += impulse;
            }
            Wake();
        }

        public void Step(float deltaTime)
        {
            if (IsSleeping) return;
            float dt = Params.FixedDelta;
            _accumulator = Mathf.Min(_accumulator + deltaTime, dt * Params.MaxSubstepsPerFrame);
            while (_accumulator >= dt)
            {
                Substep(dt);
                _accumulator -= dt;
            }
        }

        private void Substep(float dt)
        {
            foreach (var b in Bodies) Integrate(b, dt);

            for (int iteration = 0; iteration < Params.ContactIterations; iteration++)
            {
                foreach (var b in Bodies)
                {
                    SolveEdges(b);
                    SolveArea(b, dt);
                    LimitDeformation(b);
                }
                for (int i = 0; i < Bodies.Count; i++)
                    for (int j = i + 1; j < Bodies.Count; j++)
                        SolvePair(Bodies[i], Bodies[j], iteration == 0);
                if (SingleRow) SolveRow();
                else HoldWaitingPairs();   // hàng chờ đã có lực ép giữ các khối sát nhau
                // Thành bình giải sau cùng để không bị va chạm khác đẩy xuyên ra ngoài
                foreach (var b in Bodies) SolveWalls(b);
            }

            bool quiet = true;
            foreach (var b in Bodies) quiet &= UpdateVelocities(b, dt);

            if (_merges.Count > 0)
            {
                ProcessMerges();
                quiet = false;
            }

            _quietTime = quiet ? _quietTime + dt : 0f;
            if (_quietTime >= Params.SleepDelay) IsSleeping = true;
        }

        private void Integrate(SoftBlob b, float dt)
        {
            b.AdvanceMergeEffect(dt);
            b.Growth = Mathf.MoveTowards(b.Growth, 1f, Params.MergeGrowSpeed * dt);
            b.AreaLambda = 0f;
            // Đổi dần dáng nghỉ, ví dụ viên dẹt trong hàng chờ nở tròn lại khi xuống bình
            if (b.Aspect != RestAspect)
                b.SetAspect(Mathf.MoveTowards(b.Aspect, RestAspect, MorphSpeed * dt));
            b.RefreshGeometry();

            int n = b.ParticleCount;
            // Tách chuyển động cứng (tịnh tiến + xoay) để chỉ tắt dần phần biến dạng
            Vector2 mean = Vector2.zero;
            for (int i = 0; i < n; i++) mean += b.Velocities[i];
            mean /= n;
            float angular = 0f, inertia = 0f;
            for (int i = 0; i < n; i++)
            {
                Vector2 r = b.Points[i] - b.Center;
                angular += Cross(r, b.Velocities[i] - mean);
                inertia += r.sqrMagnitude;
            }
            float omega = inertia > 1e-8f ? angular / inertia : 0f;

            float skinBlend = 1f - Mathf.Exp(-Params.SkinDamping * dt);
            float airDamping = Mathf.Exp(-Params.LinearDamping * dt);
            float cos = Mathf.Cos(b.MaterialAngle), sin = Mathf.Sin(b.MaterialAngle);
            // Lực gom về giữa, giảm dần khi tới gần tâm để không rung
            float pull = -Mathf.Clamp(b.Center.x / 0.3f, -1f, 1f) * CenterPull;

            for (int i = 0; i < n; i++)
            {
                Vector2 r = b.Points[i] - b.Center;
                Vector2 rigid = mean + new Vector2(-r.y, r.x) * omega;
                Vector2 v = Vector2.Lerp(b.Velocities[i], rigid, skinBlend);

                Vector2 s = b.RestShape[i] * b.Growth;
                Vector2 goal = b.Center + b.Wobble(new Vector2(s.x * cos - s.y * sin, s.x * sin + s.y * cos));
                v += (goal - b.Points[i]) * (Params.SkinStiffness * dt);
                v.x += pull * dt;
                v.y += Params.Gravity * dt;
                v *= airDamping;

                b.Velocities[i] = v;
                b.PreviousPoints[i] = b.Points[i];
                b.Points[i] += v * dt;
                b.WallHits[i] = 0;
            }
            b.RefreshGeometry();
        }

        private void SolveEdges(SoftBlob b)
        {
            int n = b.ParticleCount;
            bool merging = b.IsMerging;
            float cos = Mathf.Cos(b.MaterialAngle), sin = Mathf.Sin(b.MaterialAngle);
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                float target = b.RestEdges[i] * b.Growth;
                if (merging)
                {
                    // Cạnh cũng co giãn theo nhịp rung, nếu không sẽ triệt tiêu dao động
                    Vector2 e = b.RestShape[j] - b.RestShape[i];
                    target = b.Wobble(new Vector2(e.x * cos - e.y * sin, e.x * sin + e.y * cos)).magnitude * b.Growth;
                }
                Vector2 d = b.Points[j] - b.Points[i];
                float length = d.magnitude;
                if (length < 1e-6f) continue;
                Vector2 correction = d * (0.5f * Params.EdgeStiffness * (length - target) / length);
                b.Points[i] += correction;
                b.Points[j] -= correction;
            }
        }

        // Ràng buộc diện tích XPBD: bị ép theo trục này thì phình theo trục kia
        private void SolveArea(SoftBlob b, float dt)
        {
            int n = b.ParticleCount;
            if (_gradients.Length < n) _gradients = new Vector2[n];

            Vector2 origin = b.Points[0];
            float area = 0f, denominator = 0f;
            for (int i = 0; i < n; i++)
            {
                Vector2 prev = b.Points[(i + n - 1) % n];
                Vector2 next = b.Points[(i + 1) % n];
                var g = new Vector2(next.y - prev.y, prev.x - next.x) * 0.5f;
                _gradients[i] = g;
                denominator += g.sqrMagnitude;
                area += 0.5f * Cross(b.Points[i] - origin, next - origin);
            }

            float alpha = Params.AreaCompliance / (dt * dt);
            if (denominator + alpha < 1e-8f) return;
            float deltaLambda = (-(area - b.TargetArea) - alpha * b.AreaLambda) / (denominator + alpha);
            b.AreaLambda += deltaLambda;
            for (int i = 0; i < n; i++) b.Points[i] += _gradients[i] * deltaLambda;
        }

        // Chặn biến dạng quá mức, tránh khối bị thắt eo rồi mắc kẹt giữa các khối khác
        private void LimitDeformation(SoftBlob b)
        {
            if (b.Growth < 1f || b.Growth > 1f) return;   // khối vừa merge được tự do đổi dáng

            int n = b.ParticleCount;
            if (_gradients.Length < n) _gradients = new Vector2[n];

            Vector2 center = Vector2.zero;
            for (int i = 0; i < n; i++) center += b.Points[i];
            center /= n;

            float limit = b.Radius * Params.MaxDeformation;
            float cos = Mathf.Cos(b.MaterialAngle), sin = Mathf.Sin(b.MaterialAngle);
            Vector2 total = Vector2.zero;
            bool exceeded = false;
            for (int i = 0; i < n; i++)
            {
                Vector2 s = b.RestShape[i];
                Vector2 goal = center + b.Wobble(new Vector2(s.x * cos - s.y * sin, s.x * sin + s.y * cos));
                Vector2 offset = goal - b.Points[i];
                float distance = offset.magnitude;
                Vector2 correction = Vector2.zero;
                if (distance > limit)
                {
                    correction = offset * ((distance - limit) / distance * Params.DeformationStiffness);
                    exceeded = true;
                }
                _gradients[i] = correction;
                total += correction;
            }
            if (!exceeded) return;

            // Trừ trung bình để ràng buộc không tự đẩy cả khối đi
            total /= n;
            for (int i = 0; i < n; i++) b.Points[i] += _gradients[i] - total;
        }

        private void SolveWalls(SoftBlob b)
        {
            float skin = Params.SkinThickness;
            float halfWidth = Width * 0.5f - skin;
            float floor = FloorY + skin;
            float ceiling = CeilingY - skin;
            float corner = Mathf.Max(0f, CornerRadius - skin);
            float cornerX = halfWidth - corner;
            float cornerY = floor + corner;

            for (int i = 0; i < b.ParticleCount; i++)
            {
                Vector2 p = b.Points[i];
                if (!b.IsEntering)
                {
                    if (p.x < -halfWidth) { p.x = -halfWidth; b.WallHits[i] |= 2; }
                    if (p.x > halfWidth) { p.x = halfWidth; b.WallHits[i] |= 2; }
                }
                if (p.y < floor) { p.y = floor; b.WallHits[i] |= 1; }
                if (p.y > ceiling) p.y = ceiling;

                // Góc đáy bo tròn
                float ax = Mathf.Abs(p.x);
                if (!b.IsEntering && ax > cornerX && p.y < cornerY)
                {
                    float dx = ax - cornerX, dy = p.y - cornerY;
                    float distanceSq = dx * dx + dy * dy;
                    if (distanceSq > corner * corner)
                    {
                        float k = corner / Mathf.Sqrt(distanceSq);
                        p.x = Mathf.Sign(p.x) * (cornerX + dx * k);
                        p.y = cornerY + dy * k;
                        b.WallHits[i] |= 1;
                    }
                }
                b.Points[i] = p;
            }
        }

        // Hai tâm gần nhau quá theo phương ngang (một khối đang trèo lên khối kia) thì đẩy ngang ra
        private void SolveRow()
        {
            for (int i = 0; i < Bodies.Count; i++)
                for (int j = i + 1; j < Bodies.Count; j++)
                {
                    SoftBlob a = Bodies[i], b = Bodies[j];
                    // RestShape[0] là điểm ngoài cùng bên phải: nửa chiều dài của dáng nghỉ
                    float minimum = (a.RestShape[0].x * a.Growth + b.RestShape[0].x * b.Growth) * 0.8f;
                    float dx = b.Center.x - a.Center.x;
                    float deficit = minimum - Mathf.Abs(dx);
                    if (deficit <= 0f) continue;

                    float shift = (dx >= 0f ? 0.5f : -0.5f) * deficit * 0.08f;
                    Translate(a, new Vector2(-shift, 0f));
                    Translate(b, new Vector2(shift, 0f));
                }
        }

        private static void Translate(SoftBlob blob, Vector2 offset)
        {
            for (int i = 0; i < blob.ParticleCount; i++) blob.Points[i] += offset;
            blob.Center += offset;
            blob.BoundsMin += offset;
            blob.BoundsMax += offset;
        }

        // Va chạm đỉnh - cạnh giữa hai khối
        private void SolvePair(SoftBlob a, SoftBlob b, bool firstIteration)
        {
            float thickness = Params.SkinThickness * 2f;
            float reach = thickness * 1.3f;
            if (a.BoundsMax.x + reach < b.BoundsMin.x || a.BoundsMin.x - reach > b.BoundsMax.x ||
                a.BoundsMax.y + reach < b.BoundsMin.y || a.BoundsMin.y - reach > b.BoundsMax.y)
                return;

            bool touching = SolveVertices(a, b, thickness, reach);
            touching |= SolveVertices(b, a, thickness, reach);
            if (!firstIteration || !touching) return;

            // Khối bị ép lọt tâm vào trong khối kia: tách hai khối ra
            if (Contains(b.Points, a.Center) || Contains(a.Points, b.Center))
            {
                Vector2 direction = a.Center - b.Center;
                direction = direction.sqrMagnitude > 1e-8f ? direction.normalized : Vector2.up;
                float shareA = a.InvParticleMass / (a.InvParticleMass + b.InvParticleMass);
                for (int i = 0; i < a.ParticleCount; i++) a.Points[i] += direction * (thickness * shareA);
                for (int i = 0; i < b.ParticleCount; i++) b.Points[i] -= direction * (thickness * (1f - shareA));
            }

            if (a.Level != b.Level || a.Level >= MaxLevel || a.PendingMerge || b.PendingMerge) return;
            if (a.IsMerging || b.IsMerging)
            {
                if (!_waiting.Contains((a, b)) && !_waiting.Contains((b, a))) _waiting.Add((a, b));
                return;
            }
            a.PendingMerge = b.PendingMerge = true;
            _merges.Add((a, b));
        }

        // Không cho cặp đang đợi merge nảy văng khỏi nhau, để hết hiệu ứng là merge được ngay
        private void HoldWaitingPairs()
        {
            for (int i = _waiting.Count - 1; i >= 0; i--)
            {
                var (a, b) = _waiting[i];
                Vector2 d = b.Center - a.Center;
                float distance = d.magnitude;
                float hold = a.Radius + b.Radius;
                // Một trong hai đã rời đi (merge với khối khác) hoặc bị hất ra quá xa
                if (!Bodies.Contains(a) || !Bodies.Contains(b) || distance > hold * 1.8f)
                {
                    _waiting.RemoveAt(i);
                    continue;
                }
                if (distance <= hold) continue;

                Vector2 shift = d * ((distance - hold) / distance * 0.08f);
                float shareA = a.InvParticleMass / (a.InvParticleMass + b.InvParticleMass);
                Translate(a, shift * shareA);
                Translate(b, shift * (shareA - 1f));
            }
        }

        private static bool SolveVertices(SoftBlob a, SoftBlob b, float thickness, float reach)
        {
            bool touching = false;
            int n = b.ParticleCount;

            for (int i = 0; i < a.ParticleCount; i++)
            {
                Vector2 p = a.Points[i];
                if (p.x + reach < b.BoundsMin.x || p.x - reach > b.BoundsMax.x ||
                    p.y + reach < b.BoundsMin.y || p.y - reach > b.BoundsMax.y)
                    continue;

                // Bước 1: điểm nằm trong hay ngoài đa giác (viết bằng float vì đây là vòng lặp nóng)
                float px = p.x, py = p.y;
                bool inside = false;
                Vector2[] polygon = b.Points;
                Vector2 v0 = polygon[n - 1];
                for (int e = 0; e < n; e++)
                {
                    Vector2 v1 = polygon[e];
                    if ((v0.y > py) != (v1.y > py) &&
                        px < (v1.x - v0.x) * (py - v0.y) / (v1.y - v0.y) + v0.x)
                        inside = !inside;
                    v0 = v1;
                }

                // Bước 2: cạnh gần nhất, loại sớm các cạnh ở xa
                float limit = inside ? float.MaxValue : reach;
                float best = inside ? float.MaxValue : reach * reach;
                float bestT = 0f;
                int bestEdge = -1;
                v0 = polygon[0];
                for (int e = 0; e < n; e++)
                {
                    Vector2 start = v0;
                    Vector2 v1 = polygon[e + 1 == n ? 0 : e + 1];
                    v0 = v1;
                    float x0 = start.x - px, y0 = start.y - py;
                    float x1 = v1.x - px, y1 = v1.y - py;
                    if ((x0 > limit && x1 > limit) || (x0 < -limit && x1 < -limit) ||
                        (y0 > limit && y1 > limit) || (y0 < -limit && y1 < -limit))
                        continue;

                    float sx = x1 - x0, sy = y1 - y0;
                    float lengthSq = sx * sx + sy * sy;
                    float t = lengthSq > 1e-10f ? -(x0 * sx + y0 * sy) / lengthSq : 0f;
                    t = t < 0f ? 0f : t > 1f ? 1f : t;
                    float qx = x0 + sx * t, qy = y0 + sy * t;
                    float distanceSq = qx * qx + qy * qy;
                    if (distanceSq < best)
                    {
                        best = distanceSq;
                        bestEdge = e;
                        bestT = t;
                        if (inside) limit = Mathf.Sqrt(distanceSq);
                    }
                }
                if (bestEdge < 0) continue;
                Vector2 from = polygon[bestEdge];
                Vector2 closest = from + (polygon[(bestEdge + 1) % n] - from) * bestT;

                float distance = Mathf.Sqrt(best);
                touching = true;
                if (!inside && distance >= thickness) continue;

                int next = (bestEdge + 1) % n;
                Vector2 normal;
                if (distance > 1e-5f)
                {
                    normal = (inside ? closest - p : p - closest) / distance;
                }
                else
                {
                    Vector2 edge = (b.Points[next] - b.Points[bestEdge]).normalized;
                    normal = new Vector2(edge.y, -edge.x);
                }
                float depth = inside ? thickness + distance : thickness - distance;

                // Phân bổ phản lực theo khối lượng và hệ số nội suy t trên cạnh
                float wa = a.InvParticleMass, wb = b.InvParticleMass;
                float u = 1f - bestT;
                float lambda = depth / (wa + wb * (u * u + bestT * bestT));
                a.Points[i] += normal * (wa * lambda);
                b.Points[bestEdge] -= normal * (wb * u * lambda);
                b.Points[next] -= normal * (wb * bestT * lambda);
            }
            return touching;
        }

        /// <returns>true nếu khối gần như đứng yên.</returns>
        private bool UpdateVelocities(SoftBlob b, float dt)
        {
            float invDt = 1f / dt;
            float friction = Mathf.Exp(-Params.FloorFriction * dt);
            Vector2 sum = Vector2.zero;
            float speedSq = 0f;

            for (int i = 0; i < b.ParticleCount; i++)
            {
                Vector2 predicted = b.Velocities[i];
                Vector2 v = (b.Points[i] - b.PreviousPoints[i]) * invDt;
                if ((b.WallHits[i] & 1) != 0)
                {
                    v.x *= friction;
                    if (predicted.y < -1f) v.y = Mathf.Max(v.y, -predicted.y * Params.WallRestitution);
                }
                if ((b.WallHits[i] & 2) != 0 && predicted.x * Mathf.Sign(b.Points[i].x) > 1f)
                    v.x = -predicted.x * Params.WallRestitution;

                v = Vector2.ClampMagnitude(v, Params.MaxSpeed);
                b.Velocities[i] = v;
                sum += v;
                speedSq += v.sqrMagnitude;
            }

            b.CenterVelocity = sum / b.ParticleCount;
            b.RefreshGeometry();

            // Vòng biên bị sụp hoặc lộn ngược: dựng lại hình nghỉ
            if (b.Area < b.TargetArea * 0.2f) b.ResetToRestShape();

            if (b.IsEntering && b.BoundsMin.x >= -Width * 0.5f && b.BoundsMax.x <= Width * 0.5f)
                b.IsEntering = false;

            return !b.IsEntering && !b.IsMerging && speedSq / b.ParticleCount < Params.SleepSpeed * Params.SleepSpeed
                   && Mathf.Approximately(b.Growth, 1f);
        }

        private void ProcessMerges()
        {
            foreach (var (a, b) in _merges)
            {
                var merged = CreateMerged(a, b);
                Bodies.Remove(a);
                Bodies.Remove(b);
                Bodies.Add(merged);
                Merged?.Invoke(a, b, merged);
            }
            _merges.Clear();
        }

        // Nối biên hai khối cũ thành biên khối mới, sau đó để khối tự "phồng" về dáng tròn
        private SoftBlob CreateMerged(SoftBlob a, SoftBlob b)
        {
            int level = a.Level + 1;
            Vector2 center = (a.Center + b.Center) * 0.5f;
            Vector2 velocity = (a.CenterVelocity + b.CenterVelocity) * 0.5f;
            var merged = new SoftBlob(_nextId++, level, RadiusForLevel(level), center, velocity, ParticlesForLevel(level));

            int n = merged.ParticleCount;
            var radii = new float[n];
            var directions = new Vector2[n];
            for (int i = 0; i < n; i++)
            {
                directions[i] = merged.RestShape[i].normalized;
                radii[i] = Mathf.Max(a.Radius * 0.55f,
                    Mathf.Max(RayDistance(center, directions[i], a.Points), RayDistance(center, directions[i], b.Points)));
            }
            for (int pass = 0; pass < 2; pass++)
            {
                var copy = (float[])radii.Clone();
                for (int i = 0; i < n; i++)
                    radii[i] = 0.25f * copy[(i + n - 1) % n] + 0.5f * copy[i] + 0.25f * copy[(i + 1) % n];
            }
            for (int i = 0; i < n; i++)
                merged.Points[i] = merged.PreviousPoints[i] = center + directions[i] * radii[i];

            merged.RefreshGeometry();
            merged.Growth = Mathf.Clamp(Mathf.Sqrt(Mathf.Abs(merged.Area) / merged.RestArea), 0.6f, 1.25f);
            merged.StartMergeEffect(Params.MergeEffectDuration, Params.MergeWobble, b.Center - a.Center);
            if (RestAspect > 1f)
            {
                merged.LockUpright = true;
                merged.SetAspect(RestAspect);
            }
            merged.IsEntering = a.IsEntering || b.IsEntering;
            return merged;
        }

        private static float RayDistance(Vector2 origin, Vector2 direction, Vector2[] polygon)
        {
            float farthest = 0f;
            for (int i = 0; i < polygon.Length; i++)
            {
                Vector2 v0 = polygon[i];
                Vector2 edge = polygon[(i + 1) % polygon.Length] - v0;
                float denominator = Cross(direction, edge);
                if (Mathf.Abs(denominator) < 1e-8f) continue;
                Vector2 w = v0 - origin;
                float t = Cross(w, edge) / denominator;
                float s = Cross(w, direction) / denominator;
                if (t > farthest && s >= 0f && s <= 1f) farthest = t;
            }
            return farthest;
        }

        public static bool Contains(Vector2[] polygon, Vector2 p)
        {
            bool inside = false;
            for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
            {
                Vector2 a = polygon[i], b = polygon[j];
                if ((a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x)
                    inside = !inside;
            }
            return inside;
        }

        private static float Cross(Vector2 u, Vector2 v) => u.x * v.y - u.y * v.x;
    }
}
