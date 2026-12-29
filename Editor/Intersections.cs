using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

namespace AvatarChecks
{
    /// <summary>ワールド座標の格子で候補を絞り、衣装と交差する素体の三角形を重複なく数えます。</summary>
    internal sealed class Intersections
    {
        /// <summary>三角形の頂点と軸平行の境界ボックスを保持します。</summary>
        readonly struct Face
        {
            /// <summary>ワールド座標の3頂点です。</summary>
            public readonly Vector3 A,
                B,
                C;

            /// <summary>3頂点を含む境界ボックスです。</summary>
            public readonly Bounds Box;

            /// <summary>3頂点から三角形と境界ボックスを作成します。</summary>
            /// <param name="a">第1頂点。</param>
            /// <param name="b">第2頂点。</param>
            /// <param name="c">第3頂点。</param>
            public Face(Vector3 a, Vector3 b, Vector3 c)
            {
                A = a;
                B = b;
                C = c;
                var box = new Bounds(a, Vector3.zero);
                box.Encapsulate(b);
                box.Encapsulate(c);
                Box = box;
            }

            /// <summary>線分と三角形の交差を判定します。同一平面上の接触と線分端点は除きます。</summary>
            /// <param name="from">線分の始点。</param>
            /// <param name="to">線分の終点。</param>
            /// <returns>線分の途中で三角形を横切る場合は true。</returns>
            bool Cross(Vector3 from, Vector3 to)
            {
                var d = to - from;
                var e = B - A;
                var f = C - A;
                var h = Vector3.Cross(d, f);
                float det = Vector3.Dot(e, h);
                if (Mathf.Abs(det) < 1e-12f)
                    return false;
                var s = from - A;
                float u = Vector3.Dot(s, h) / det;
                if (u < 0 || u > 1)
                    return false;
                var q = Vector3.Cross(s, e);
                float v = Vector3.Dot(d, q) / det;
                if (v < 0 || u + v > 1)
                    return false;
                float t = Vector3.Dot(f, q) / det;
                return t > 0 && t < 1;
            }

            /// <summary>相手の三辺をこの三角形に対して調べます。</summary>
            /// <param name="other">辺を調べる三角形。</param>
            /// <returns>いずれかの辺が交差する場合は true。</returns>
            bool Edges(Face other) =>
                Cross(other.A, other.B) || Cross(other.B, other.C) || Cross(other.C, other.A);

            /// <summary>境界ボックスで絞り込み、両方向から辺の交差を検査します。</summary>
            /// <param name="other">比較する三角形。</param>
            /// <returns>いずれかの方向で交差がある場合は true。</returns>
            public bool Hits(Face other) =>
                Box.Intersects(other.Box) && (Edges(other) || other.Edges(this));
        }

        readonly List<Face> body = new();
        readonly Dictionary<Vector3Int, List<Face>> grid = new();
        readonly float cellSize;

        /// <summary>アバターの大きさに合わせて格子の間隔を決めます。</summary>
        /// <param name="height">推定身長。</param>
        public Intersections(float height) => cellSize = Mathf.Max(.005f, height / 80);

        /// <summary>境界ボックスと重なる格子を列挙します。</summary>
        /// <param name="bounds">対象の境界ボックス。</param>
        /// <returns>候補となる格子のインデックス。</returns>
        IEnumerable<Vector3Int> Cells(Bounds bounds)
        {
            var min = Vector3Int.FloorToInt(bounds.min / cellSize);
            var max = Vector3Int.FloorToInt(bounds.max / cellSize);
            if ((max - min).sqrMagnitude > 40000)
                throw new System.Exception("Abnormal triangle size");
            for (int x = min.x; x <= max.x; x++)
            for (int y = min.y; y <= max.y; y++)
            for (int z = min.z; z <= max.z; z++)
                yield return new Vector3Int(x, y, z);
        }

        /// <summary>マテリアル名で三角形を分類します。両方に一致する場合は素体を優先します。</summary>
        /// <param name="mesh">現在の姿勢を焼き込んだメッシュ。</param>
        /// <param name="transform">メッシュを持つレンダラーの Transform。</param>
        /// <param name="materials">サブメッシュ順に並んだマテリアル。</param>
        /// <param name="skin">素体の名前に照合する条件。</param>
        /// <param name="clothes">衣装の名前に照合する条件。</param>
        public void Add(
            Mesh mesh,
            Transform transform,
            Material[] materials,
            Regex skin,
            Regex clothes
        )
        {
            var vertices = WorldVertices(mesh, transform);
            for (int sub = 0; sub < mesh.subMeshCount && sub < materials.Length; sub++)
            {
                string name = materials[sub].name;
                bool isBody = skin.IsMatch(name);
                if (!isBody && !clothes.IsMatch(name))
                    continue;
                if (mesh.GetTopology(sub) != MeshTopology.Triangles)
                    continue;
                var indices = mesh.GetTriangles(sub);
                for (int j = 0; j < indices.Length; j += 3)
                {
                    var face = new Face(
                        vertices[indices[j]],
                        vertices[indices[j + 1]],
                        vertices[indices[j + 2]]
                    );
                    if (isBody)
                        body.Add(face);
                    else
                        IndexClothing(face);
                }
            }
        }

        /// <summary>元のメッシュを変更せずに頂点を変換します。</summary>
        /// <param name="mesh">現在の姿勢を焼き込んだメッシュ。</param>
        /// <param name="transform">メッシュを持つレンダラーの Transform。</param>
        /// <returns>ワールド座標に変換した頂点配列。</returns>
        static Vector3[] WorldVertices(Mesh mesh, Transform transform)
        {
            var vertices = mesh.vertices;
            var matrix = transform.localToWorldMatrix;
            for (int i = 0; i < vertices.Length; i++)
                vertices[i] = matrix.MultiplyPoint3x4(vertices[i]);
            return vertices;
        }

        /// <summary>衣装の三角形を境界ボックスと重なる格子に登録します。</summary>
        /// <param name="face">衣装側の三角形。</param>
        void IndexClothing(Face face)
        {
            foreach (var key in Cells(face.Box))
            {
                if (!grid.TryGetValue(key, out var faces))
                    grid[key] = faces = new List<Face>();
                faces.Add(face);
            }
        }

        /// <summary>素体と同じ格子に登録された衣装の三角形を検査します。</summary>
        /// <param name="face">素体側の三角形。</param>
        /// <returns>1つ以上の交差が見つかった場合は true。</returns>
        bool Hit(Face face)
        {
            foreach (var cell in Cells(face.Box))
                if (grid.TryGetValue(cell, out var faces))
                    foreach (var other in faces)
                        if (face.Hits(other))
                            return true;
            return false;
        }

        /// <summary>衣装に交差した素体側の三角形を集計します。</summary>
        /// <returns>交差した三角形の数。素体または衣装が未登録なら -1。</returns>
        public int Count() => body.Count == 0 || grid.Count == 0 ? -1 : body.FindAll(Hit).Count;
    }
}
