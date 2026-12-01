using System.Collections.Generic;
using UnityEngine;

namespace JellyMerger.SoftPhysics
{
    /// <summary>Dựng mesh cho một khối thạch: làm mượt biên, tô ear clipping, viền chọn và số cấp độ.</summary>
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public sealed class SoftBlobView : MonoBehaviour
    {
        private const float EdgePadding = 0.012f;   // nới phần tô, chừa lại khe tối mảnh giữa các khối
        private const float LabelSize = 0.034f;     // cỡ chữ số tối đa
        private static readonly Color LabelColor = new Color(0.13f, 0.17f, 0.22f);
        private const float OutlineWidth = 0.085f;
        private const float LabelSpin = 720f;       // số quay 2 vòng khi merge
        private const float FlashRise = 0.1f;       // phần đầu hiệu ứng: chuyển sang trắng
        private const float FlashHold = 0.35f;      // giữ trắng tới mốc này rồi trở về màu

        /// <summary>Vẽ thêm viền trắng phía trong mép khối (khối đang được chọn).</summary>
        public bool Outline { get; set; }

        private Mesh _mesh;
        private Transform _label;
        private TextMesh _text;

        private readonly List<Vector2> _contour = new List<Vector2>(128);
        private readonly List<Vector3> _vertices = new List<Vector3>(512);
        private readonly List<Color> _colors = new List<Color>(512);
        private readonly List<int> _triangles = new List<int>(1024);
        private readonly List<int> _remaining = new List<int>(128);

        private Color _fill;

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

            // Màu đỉnh không được Unity tự đổi sang Linear
            _fill = QualitySettings.activeColorSpace == ColorSpace.Linear ? color.linear : color;

            var labelObject = new GameObject("Label");
            _label = labelObject.transform;
            _label.SetParent(transform, false);
            _text = labelObject.AddComponent<TextMesh>();
            _text.font = font;
            _text.text = (1 << level).ToString();
            _text.fontSize = 96;
            _text.fontStyle = FontStyle.Normal;
            _text.anchor = TextAnchor.MiddleCenter;
            _text.alignment = TextAlignment.Center;
            _text.color = QualitySettings.activeColorSpace == ColorSpace.Linear ? LabelColor.linear : LabelColor;
            var labelRenderer = labelObject.GetComponent<MeshRenderer>();
            labelRenderer.sharedMaterial = font.material;
            labelRenderer.sortingOrder = sortingOrder + 1;
        }

        public void Render(SoftBlob blob)
        {
            BuildContour(blob.Points);
            _vertices.Clear();
            _colors.Clear();
            _triangles.Clear();
            float progress = blob.MergeProgress;
            Color fill = blob.IsMerging ? Color.Lerp(_fill, Color.white, Flash(progress)) : _fill;
            AddFill(fill);
            AddBand(0f, EdgePadding, fill);
            // Viền chọn nằm gọn bên trong mép khối nên không đè lên khối bên cạnh
            if (Outline) AddBand(OutlineWidth - EdgePadding, EdgePadding, Color.white);

            _mesh.Clear();
            _mesh.SetVertices(_vertices);
            _mesh.SetColors(_colors);
            _mesh.SetTriangles(_triangles, 0);

            UpdateLabel(blob);
            _label.localRotation = Quaternion.Euler(0f, 0f, -LabelSpin * Mathf.SmoothStep(0f, 1f, progress));
        }

        // Độ trắng theo tiến độ hiệu ứng merge
        private static float Flash(float progress)
        {
            if (progress < FlashRise) return progress / FlashRise;
            return 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(FlashHold, 1f, progress));
        }

        // Chữ số đứng thẳng (trừ lúc merge), cỡ gần như đồng đều, chỉ thu nhỏ khi khối quá bé
        private void UpdateLabel(SoftBlob blob)
        {
            float inner = float.MaxValue;
            for (int i = 0; i < _contour.Count; i++)
                inner = Mathf.Min(inner, Vector2.Distance(blob.Center, _contour[i]));

            float digits = Mathf.Max(1f, _text.text.Length * 0.65f);
            _text.characterSize = Mathf.Min(LabelSize, inner * 0.13f / digits);
            _label.localPosition = new Vector3(blob.Center.x, blob.Center.y, -0.01f);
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

        private void AddFill(Color color)
        {
            int n = _contour.Count;
            _remaining.Clear();
            for (int i = 0; i < n; i++)
            {
                _vertices.Add(_contour[i]);
                _colors.Add(color);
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

        // Dải nằm từ (biên - inner) tới (biên + outer) theo pháp tuyến ngoài
        private void AddBand(float inner, float outer, Color color)
        {
            int n = _contour.Count;
            int start = _vertices.Count;
            for (int i = 0; i < n; i++)
            {
                Vector2 tangent = (_contour[(i + 1) % n] - _contour[(i + n - 1) % n]).normalized;
                var normal = new Vector2(tangent.y, -tangent.x);
                _vertices.Add(_contour[i] - normal * inner);
                _vertices.Add(_contour[i] + normal * outer);
                _colors.Add(color);
                _colors.Add(color);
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
