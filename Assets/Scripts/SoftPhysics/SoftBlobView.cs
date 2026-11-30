using System.Collections.Generic;
using UnityEngine;

namespace JellyMerger.SoftPhysics
{
    /// <summary>Dựng mesh cho một khối thạch: làm mượt biên, tô ear clipping, viền và số cấp độ.</summary>
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public sealed class SoftBlobView : MonoBehaviour
    {
        private const float StrokeInner = 0.045f;
        private const float StrokeOuter = 0.025f;

        private Mesh _mesh;
        private Transform _label;
        private TextMesh _text;
        private float _angle;
        private float _angleVelocity;
        private bool _hasAngle;

        private readonly List<Vector2> _contour = new List<Vector2>(128);
        private readonly List<Vector3> _vertices = new List<Vector3>(512);
        private readonly List<Color> _colors = new List<Color>(512);
        private readonly List<int> _triangles = new List<int>(1024);
        private readonly List<int> _remaining = new List<int>(128);

        private Color _fill;
        private Color _stroke;

        public static SoftBlobView Create(Transform parent, Material material, Font font, int level, Color color, int sortingOrder)
        {
            var go = new GameObject($"Blob L{level}");
            go.transform.SetParent(parent, false);
            var view = go.AddComponent<SoftBlobView>();
            view.Setup(material, font, level, color, sortingOrder);
            return view;
        }

        private void Setup(Material material, Font font, int level, Color color, int sortingOrder)
        {
            _mesh = new Mesh { name = "JellyBlobMesh" };
            _mesh.MarkDynamic();
            GetComponent<MeshFilter>().sharedMesh = _mesh;

            var meshRenderer = GetComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = material;
            meshRenderer.sortingOrder = sortingOrder;

            Color stroke = Color.Lerp(color, Color.black, 0.28f);
            stroke.a = color.a;
            // Màu đỉnh không được Unity tự đổi sang Linear
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            _fill = linear ? color.linear : color;
            _stroke = linear ? stroke.linear : stroke;

            var labelObject = new GameObject("Label");
            _label = labelObject.transform;
            _label.SetParent(transform, false);
            _text = labelObject.AddComponent<TextMesh>();
            _text.font = font;
            _text.text = (1 << level).ToString();
            _text.fontSize = 96;
            _text.fontStyle = FontStyle.Bold;
            _text.anchor = TextAnchor.MiddleCenter;
            _text.alignment = TextAlignment.Center;
            _text.color = new Color(1f, 1f, 1f, color.a);
            var labelRenderer = labelObject.GetComponent<MeshRenderer>();
            labelRenderer.sharedMaterial = font.material;
            labelRenderer.sortingOrder = sortingOrder + 1;
        }

        public void Render(SoftBlob blob, float deltaTime)
        {
            BuildContour(blob.Points);
            _vertices.Clear();
            _colors.Clear();
            _triangles.Clear();
            AddFill();
            AddStroke();

            _mesh.Clear();
            _mesh.SetVertices(_vertices);
            _mesh.SetColors(_colors);
            _mesh.SetTriangles(_triangles, 0);

            UpdateLabel(blob, deltaTime);
        }

        private void UpdateLabel(SoftBlob blob, float deltaTime)
        {
            // Khoảng cách ngắn nhất từ tâm tới biên quyết định cỡ chữ
            float inner = float.MaxValue;
            for (int i = 0; i < _contour.Count; i++)
                inner = Mathf.Min(inner, Vector2.Distance(blob.Center, _contour[i]));

            // Số nhiều chữ số thì thu nhỏ lại
            float digits = Mathf.Max(1f, _text.text.Length * 0.65f);
            _text.characterSize = inner * 0.11f / digits;

            float target = blob.MaterialAngle * Mathf.Rad2Deg;
            if (!_hasAngle || deltaTime <= 0f) { _angle = target; _hasAngle = true; }
            else _angle = Mathf.SmoothDampAngle(_angle, target, ref _angleVelocity, 0.12f, Mathf.Infinity, deltaTime);

            _label.localPosition = new Vector3(blob.Center.x, blob.Center.y, -0.01f);
            _label.localRotation = Quaternion.Euler(0f, 0f, _angle);
        }

        // Chaikin 1 lần
        private void BuildContour(Vector2[] points)
        {
            _contour.Clear();
            for (int i = 0; i < points.Length; i++)
            {
                Vector2 a = points[i];
                Vector2 b = points[(i + 1) % points.Length];
                _contour.Add(Vector2.Lerp(a, b, 0.25f));
                _contour.Add(Vector2.Lerp(a, b, 0.75f));
            }
        }

        private void AddFill()
        {
            int n = _contour.Count;
            _remaining.Clear();
            for (int i = 0; i < n; i++)
            {
                _vertices.Add(_contour[i]);
                _colors.Add(_fill);
                _remaining.Add(i);
            }

            while (_remaining.Count > 3)
            {
                int m = _remaining.Count;
                bool found = false;
                for (int i = 0; i < m && !found; i++)
                {
                    int i0 = _remaining[(i + m - 1) % m], i1 = _remaining[i], i2 = _remaining[(i + 1) % m];
                    Vector2 a = _contour[i0], b = _contour[i1], c = _contour[i2];
                    if (Cross(b - a, c - a) <= 0f) continue;

                    bool empty = true;
                    for (int k = 0; k < m && empty; k++)
                    {
                        int ik = _remaining[k];
                        if (ik != i0 && ik != i1 && ik != i2 && InTriangle(_contour[ik], a, b, c)) empty = false;
                    }
                    if (!empty) continue;

                    AddTriangle(i0, i1, i2);
                    _remaining.RemoveAt(i);
                    found = true;
                }
                // Đa giác suy biến: cắt bừa một đỉnh để không bị thủng mesh
                if (!found)
                {
                    AddTriangle(_remaining[m - 1], _remaining[0], _remaining[1]);
                    _remaining.RemoveAt(0);
                }
            }
            if (_remaining.Count == 3) AddTriangle(_remaining[0], _remaining[1], _remaining[2]);
        }

        private void AddStroke()
        {
            int n = _contour.Count;
            int start = _vertices.Count;
            for (int i = 0; i < n; i++)
            {
                Vector2 tangent = (_contour[(i + 1) % n] - _contour[(i + n - 1) % n]).normalized;
                var normal = new Vector2(tangent.y, -tangent.x);
                _vertices.Add(_contour[i] - normal * StrokeInner);
                _vertices.Add(_contour[i] + normal * StrokeOuter);
                _colors.Add(_stroke);
                _colors.Add(_stroke);
            }
            for (int i = 0; i < n; i++)
            {
                int a = start + i * 2, c = start + (i + 1) % n * 2;
                AddTriangle(a, c, a + 1);
                AddTriangle(a + 1, c, c + 1);
            }
        }

        private void AddTriangle(int a, int b, int c)
        {
            _triangles.Add(a);
            _triangles.Add(b);
            _triangles.Add(c);
        }

        private void OnDestroy()
        {
            if (_mesh != null) Destroy(_mesh);
        }

        private static float Cross(Vector2 u, Vector2 v) => u.x * v.y - u.y * v.x;

        private static bool InTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c) =>
            Cross(b - a, p - a) >= 0f && Cross(c - b, p - b) >= 0f && Cross(a - c, p - c) >= 0f;
    }
}
