using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace AvatarChecks.Tests
{
    /// <summary>販売アセットに依存しない Edit Mode の回帰テストです。</summary>
    public class AvatarChecksTests
    {
        /// <summary>既存の設定では Cloth の強制有効化を行いません。</summary>
        [Test]
        public void ClothIsOptIn()
        {
            Assert.That(JsonUtility.FromJson<Config>("{}").enableCloth, Is.False);
            var config = JsonUtility.FromJson<Config>("{\"enableCloth\":true}");
            Assert.That(config.enableCloth, Is.True);
        }

        /// <summary>表示中の布と、複製内にある参照先のコライダーだけを有効にします。</summary>
        [Test]
        public void EnablesOnlyClothCollidersInsideAvatar()
        {
            var root = new GameObject("Avatar");
            var outside = new GameObject("Outside");
            var mesh = new Mesh();
            try
            {
                var skirt = new GameObject("Skirt");
                skirt.transform.SetParent(root.transform);
                var renderer = skirt.AddComponent<SkinnedMeshRenderer>();
                mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
                mesh.triangles = new[] { 0, 1, 2 };
                mesh.RecalculateNormals();
                renderer.sharedMesh = mesh;
                var cloth = skirt.AddComponent<Cloth>();
                var a = root.AddComponent<SphereCollider>();
                var b = root.AddComponent<SphereCollider>();
                var capsule = root.AddComponent<CapsuleCollider>();
                var unused = root.AddComponent<CapsuleCollider>();
                var external = outside.AddComponent<CapsuleCollider>();
                cloth.enabled = false;
                a.enabled = b.enabled = capsule.enabled = unused.enabled = external.enabled = false;
                cloth.capsuleColliders = new[] { capsule, external };
                cloth.sphereColliders = new[] { new ClothSphereColliderPair(a, b) };

                renderer.enabled = false;
                Assert.That(PlayChecks.EnableCloth(root), Is.EqualTo((0, 0)));
                Assert.That(cloth.enabled, Is.False);
                renderer.enabled = true;
                Assert.That(PlayChecks.EnableCloth(root), Is.EqualTo((1, 3)));
                Assert.That(cloth.enabled && a.enabled && b.enabled && capsule.enabled, Is.True);
                Assert.That(unused.enabled || external.enabled, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(outside);
                Object.DestroyImmediate(mesh);
            }
        }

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
