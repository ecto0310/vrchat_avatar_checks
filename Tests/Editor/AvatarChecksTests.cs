using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace AvatarChecks.Tests
{
    /// <summary>販売アセットに依存しない Edit Mode の回帰テストです。</summary>
    public class AvatarChecksTests
    {
        /// <summary>検査用のシーンをパッケージから読み込めることを確認します。</summary>
        [Test]
        public void CheckSceneIsAvailable()
        {
            const string path = "Packages/jp.ecto0310.avatar-checks/Editor/Checks.unity";
            Assert.That(AssetDatabase.LoadAssetAtPath<SceneAsset>(path), Is.Not.Null);
        }

        /// <summary>複数回指定された Prefab がパス順に一度だけ検査されることを確認します。</summary>
        [Test]
        public void PathsAreUniqueAndSorted()
        {
            const string first = "Assets/A.prefab";
            const string last = "Assets/Z.prefab";
            var config = new Config { inputs = new[] { last, first, last } };
            Assert.That(Runner.Paths(config), Is.EqualTo(new[] { first, last }));
        }

        /// <summary>判定対象がない場合は交差ゼロと区別します。</summary>
        [Test]
        public void MissingGeometryHasNoResult()
        {
            Assert.That(new Intersections(1.6f).Count(), Is.EqualTo(-1));
        }

        /// <summary>衣装の移動を反映し、同じ素体の面を二重に数えないことを確認します。</summary>
        /// <param name="offset">衣装の上方向への移動量。</param>
        /// <param name="expected">交差した素体の面数。</param>
        [TestCase(2f, 0)]
        [TestCase(0f, 1)]
        public void CountsDistinctBodyFacesInWorldSpace(float offset, int expected)
        {
            var root = new GameObject("Test");
            var mesh = new Mesh();
            var material = new Material(Shader.Find("Standard"));
            try
            {
                var scan = new Intersections(1.6f);
                var skin = new Regex("^Skin$");
                var clothes = new Regex("^Cloth$");
                var materials = new[] { material };

                material.name = "Skin";
                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
                mesh.triangles = new[] { 0, 1, 2 };
                scan.Add(mesh, root.transform, materials, skin, clothes);

                material.name = "Cloth";
                mesh.vertices = new[]
                {
                    new Vector3(0.2f, 0.2f, -0.1f),
                    new Vector3(0.2f, 0.2f, 0.1f),
                    new Vector3(0.5f, 0.2f, 0.1f),
                };
                root.transform.position = Vector3.up * offset;
                scan.Add(mesh, root.transform, materials, skin, clothes);
                scan.Add(mesh, root.transform, materials, skin, clothes);

                Assert.That(scan.Count(), Is.EqualTo(expected));
            }
            finally
            {
                Object.DestroyImmediate(material);
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(root);
            }
        }
    }
}
