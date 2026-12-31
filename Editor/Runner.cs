using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using nadena.dev.ndmf;
using nadena.dev.ndmf.platform;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace AvatarChecks
{
    /// <summary>頭部に追従すべき装飾を名前と個数で指定します。</summary>
    [Serializable]
    internal class Rule
    {
        /// <summary>Prefab と装飾の名前に照合する正規表現です。</summary>
        public string prefab,
            descendant;

        /// <summary>一致する装飾の期待数です。</summary>
        public int count;
    }

    /// <summary>Edit Mode と Play Mode が共有するプロジェクト設定です。</summary>
    [Serializable]
    internal class Config
    {
        /// <summary>検査する Prefab またはフォルダーのパスです。</summary>
        public string[] inputs;

        /// <summary>検査する倍率の一覧です。</summary>
        public float[] scales = { 1f };

        /// <summary>Play Mode で表示中の衣装の Cloth と参照先のコライダーを有効にします。</summary>
        public bool enableCloth;

        /// <summary>素体と衣装のマテリアル名に照合する正規表現です。</summary>
        public string skin,
            clothes;

        /// <summary>頭部装飾の追従条件です。</summary>
        public Rule[] headAttachments = Array.Empty<Rule>();
    }

    /// <summary>Edit Mode で Prefab の複製をビルドし、倍率ごとに姿勢と衣装を検査します。</summary>
    public static class Runner
    {
        internal const string Settings = "ProjectSettings/jp.ecto0310.avatar-checks.json";
        internal const string Menu = "Tools/Avatar Checks/";
        internal const string Clips =
            "Packages/com.vrchat.avatars/Samples/AV3 Demo Assets/Animation/ProxyAnim/proxy_";
        internal static readonly string[] Poses =
        {
            "rest",
            "walk_forward",
            "run_forward",
            "crouch_still",
            "sit",
        };

        /// <summary>Edit Mode の検査キューが有効な間は true です。</summary>
        internal static bool Busy => jobs != null;
        static Queue<Action> jobs;
        static string folder;
        static int failures;

        /// <summary>設定に登録されたすべての Prefab の検査を開始します。</summary>
        [MenuItem(Menu + "Run project checks")]
        public static void Run()
        {
            var config = JsonUtility.FromJson<Config>(File.ReadAllText(Settings));
            Start(config, Paths(config));
        }

        /// <summary>フォルダー内を再帰検索し、重複するパスを除きます。</summary>
        /// <param name="config">プロジェクトの検査設定。</param>
        /// <returns>パス順に並んだ Prefab の一覧。</returns>
        internal static IEnumerable<string> Paths(Config config) =>
            config
                .inputs.SelectMany(p =>
                    AssetDatabase.IsValidFolder(p)
                        ? AssetDatabase
                            .FindAssets("t:Prefab", new[] { p })
                            .Select(AssetDatabase.GUIDToAssetPath)
                        : new[] { p }
                )
                .Distinct()
                .OrderBy(p => p);

        /// <summary>選択中の Prefab を検査します。設定がなければ既定値を使います。</summary>
        [MenuItem(Menu + "Check selected prefab")]
        static void Selected()
        {
            var path = AssetDatabase.GetAssetPath(Selection.activeObject);
            if (!path.EndsWith(".prefab"))
                throw new ArgumentException("Select a humanoid prefab in Project.");
            Start(
                File.Exists(Settings)
                    ? JsonUtility.FromJson<Config>(File.ReadAllText(Settings))
                    : new Config(),
                new[] { path }
            );
        }

        /// <summary>検査対象と倍率を検証し、組み合わせごとに処理を予約します。</summary>
        /// <param name="config">プロジェクトの検査設定。</param>
        /// <param name="paths">対象のアセットパス。</param>
        static void Start(Config config, IEnumerable<string> paths)
        {
            if (jobs != null || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Run in Edit Mode with no other check active.");
            var inputs = paths.ToArray();
            if (
                inputs.Length == 0
                || config.scales.Length == 0
                || config.scales.Any(x => !(x > 0 && x < 100))
            )
                throw new ArgumentException("Provide prefabs and positive scales below 100.");
            folder = "Logs/AvatarChecks/" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            Directory.CreateDirectory(folder);
            File.WriteAllText(
                folder + "/report.tsv",
                "Prefab\tScale\tPose\tBody triangles intersecting clothing\n"
            );
            failures = 0;
            jobs = new Queue<Action>();
            foreach (var path in inputs)
            foreach (float scale in config.scales)
                jobs.Enqueue(() => Check(config, path, scale));
            EditorApplication.update += Step;
        }

        /// <summary>実行中の検査が終わった時点で残りのキューを破棄します。</summary>
        [MenuItem(Menu + "Stop after current check")]
        static void Cancel()
        {
            if (jobs == null)
                return;
            Finish("Cancelled");
        }

        /// <summary>更新イベントを解除し、終了状態とレポートを保存します。</summary>
        /// <param name="status">完了、中断またはキャンセルを表す文字列。</param>
        static void Finish(string status)
        {
            EditorApplication.update -= Step;
            jobs = null;
            File.AppendAllText(folder + "/status.txt", $"{status}, failures: {failures}\n");
            Gallery.Write(folder);
            Debug.Log($"Avatar Checks: {folder}, {failures} failed");
        }

        /// <summary>エディターの更新ごとにキューを1件処理します。</summary>
        static void Step()
        {
            if (jobs.Count > 0 && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                jobs.Dequeue()();
                return;
            }
            Finish(jobs.Count > 0 ? "Interrupted" : "Finished");
        }

        /// <summary>1つの倍率で検査し、失敗時もメッシュとプレビューシーンを破棄します。</summary>
        /// <param name="config">プロジェクトの検査設定。</param>
        /// <param name="path">Prefab のアセットパス。</param>
        /// <param name="scale">元のルートスケールに掛ける倍率。</param>
        static void Check(Config config, string path, float scale)
        {
            string label =
                path + "\t" + scale.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var scene = EditorSceneManager.NewPreviewScene();
            var snapshots = new Dictionary<SkinnedMeshRenderer, Mesh>();
            try
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (!prefab)
                    throw new FileNotFoundException(path);
                var root = BuildPreview(prefab, scene, scale);
                var animator = ValidateAvatar(root, config);
                PrepareSnapshots(root, scene, snapshots);
                var height = EstimateHeight(animator);
                if (!(height > 0))
                    throw new Exception("Invalid height");
                var camera = CameraFor(scene, height);
                var skin = new Regex(config.skin ?? "(?!)");
                var clothes = new Regex(config.clothes ?? "(?!)");
                string prefix =
                    folder
                    + "/"
                    + prefab.name
                    + "-"
                    + AssetDatabase.AssetPathToGUID(path).Substring(0, 6)
                    + "-"
                    + scale.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var leg = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
                var rest = leg.localRotation;
                foreach (var pose in Poses)
                {
                    ApplyPose(root, pose, leg, rest);
                    int hits = ScanPose(snapshots, height, skin, clothes);
                    File.AppendAllText(folder + "/report.tsv", $"{label}\t{pose}\t{hits}\n");
                    Capture(camera, prefix + "-" + pose + ".png");
                }
                File.AppendAllText(folder + "/status.txt", label + "\tOK\n");
            }
            catch (Exception ex)
            {
                failures++;
                File.AppendAllText(folder + "/status.txt", label + "\tFAIL " + ex + "\n");
                Debug.LogException(ex);
            }
            finally
            {
                foreach (var mesh in snapshots.Values)
                    Object.DestroyImmediate(mesh);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        /// <summary>複製した Prefab を指定倍率に変更してから NDMF でビルドします。</summary>
        /// <param name="prefab">複製元の Prefab。</param>
        /// <param name="scene">検査用プレビューシーン。</param>
        /// <param name="scale">元のルートスケールに掛ける倍率。</param>
        /// <returns>プレビューシーンに生成したルート。</returns>
        static GameObject BuildPreview(GameObject prefab, Scene scene, float scale)
        {
            var root = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            if (root.GetComponentsInChildren<Component>(true).Any(c => !c))
                throw new Exception("Missing script");
            PrefabUtility.UnpackPrefabInstance(
                root,
                PrefabUnpackMode.Completely,
                InteractionMode.AutomatedAction
            );
            root.transform.localScale *= scale;
            var context = AvatarProcessor.ProcessAvatar(root, AmbientPlatform.DefaultPlatform);
            if (!context.Successful)
                throw new Exception("NDMF build failed. See NDMF Console.");
            return root;
        }

        /// <summary>Humanoid と頭部装飾の構成を確認します。</summary>
        /// <param name="root">ビルド済みの検査用アバター。</param>
        /// <param name="config">プロジェクトの検査設定。</param>
        /// <returns>検査に使う Animator。</returns>
        static Animator ValidateAvatar(GameObject root, Config config)
        {
            var animator = root.GetComponent<Animator>();
            if (!animator || !animator.isHuman)
                throw new Exception("Humanoid Animator required");
            CheckHead(animator, config.headAttachments ?? Array.Empty<Rule>());
            return animator;
        }

        /// <summary>前フレームの描画を避けるため、交差検査と撮影で共有するメッシュを用意します。</summary>
        /// <param name="root">ビルド済みの検査用アバター。</param>
        /// <param name="scene">検査用プレビューシーン。</param>
        /// <param name="snapshots">生成したメッシュの格納先。呼び出し元が破棄します。</param>
        static void PrepareSnapshots(
            GameObject root,
            Scene scene,
            Dictionary<SkinnedMeshRenderer, Mesh> snapshots
        )
        {
            var renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            if (
                renderers.Length == 0
                || renderers.Any(m => !m.sharedMesh || m.sharedMaterials.Any(a => !a))
            )
                throw new Exception("Missing skinned mesh or material");
            foreach (
                var renderer in renderers.Where(m => m.enabled && m.gameObject.activeInHierarchy)
            )
            {
                var copy = new GameObject("Pose snapshot");
                SceneManager.MoveGameObjectToScene(copy, scene);
                copy.transform.SetParent(renderer.transform, false);
                var mesh = new Mesh();
                snapshots.Add(renderer, mesh);
                copy.AddComponent<MeshFilter>().sharedMesh = mesh;
                copy.AddComponent<MeshRenderer>().sharedMaterials = renderer.sharedMaterials;
                renderer.forceRenderingOff = true;
            }
        }

        /// <summary>ルートから頭までの距離を使って身長を見積もります。</summary>
        /// <param name="animator">検査する Humanoid の Animator。</param>
        /// <returns>ワールド座標での推定身長。</returns>
        internal static float EstimateHeight(Animator animator)
        {
            var head = animator.GetBoneTransform(HumanBodyBones.Head);
            return Vector3.Distance(animator.transform.position, head.position) * 1.32f;
        }

        /// <summary>静止時以外はクリップの20%地点を適用し、脚の回転を確認します。</summary>
        /// <param name="root">ビルド済みの検査用アバター。</param>
        /// <param name="pose">姿勢名。</param>
        /// <param name="leg">左太もものボーン。</param>
        /// <param name="rest">静止時のローカル回転。</param>
        static void ApplyPose(GameObject root, string pose, Transform leg, Quaternion rest)
        {
            if (pose == "rest")
                return;
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(Clips + pose + ".anim");
            if (!clip || !clip.humanMotion)
                throw new Exception("Missing humanoid clip: " + pose);
            clip.SampleAnimation(root, clip.length * .2f);
            if (Quaternion.Angle(rest, leg.localRotation) < .1f)
                throw new Exception("No leg movement: " + pose);
        }

        /// <summary>現在の姿勢をメッシュに焼き込み、素体と衣装の交差を調べます。</summary>
        /// <param name="snapshots">レンダラーと撮影用メッシュの対応。</param>
        /// <param name="height">アバターの推定身長。</param>
        /// <param name="skin">素体のマテリアル名の条件。</param>
        /// <param name="clothes">衣装のマテリアル名の条件。</param>
        /// <returns>交差した素体の三角形数。対象がなければ -1。</returns>
        static int ScanPose(
            Dictionary<SkinnedMeshRenderer, Mesh> snapshots,
            float height,
            Regex skin,
            Regex clothes
        )
        {
            var scan = new Intersections(height);
            foreach (var pair in snapshots)
            {
                var renderer = pair.Key;
                var mesh = pair.Value;
                renderer.BakeMesh(mesh, true);
                mesh.RecalculateBounds();
                scan.Add(mesh, renderer.transform, renderer.sharedMaterials, skin, clothes);
            }
            return scan.Count();
        }

        /// <summary>頭部装飾の数、親子関係、頭の回転に対する相対位置を検証します。</summary>
        /// <param name="animator">検査する Humanoid の Animator。</param>
        /// <param name="rules">適用候補の装飾ルール。</param>
        internal static void CheckHead(Animator animator, Rule[] rules)
        {
            var head = animator.GetBoneTransform(HumanBodyBones.Head);
            foreach (var rule in rules.Where(r => Regex.IsMatch(animator.name, r.prefab)))
            {
                var matches = animator
                    .GetComponentsInChildren<Transform>(true)
                    .Where(t => Regex.IsMatch(t.name, rule.descendant))
                    .ToArray();
                if (matches.Length != rule.count || matches.Any(t => !t.IsChildOf(head)))
                    throw new Exception("Unexpected head attachment: " + rule.descendant);
                var before = matches.Select(t => head.InverseTransformPoint(t.position)).ToArray();
                var rotation = head.localRotation;
                head.localRotation *= Quaternion.Euler(15, 55, 0);
                bool moved = matches
                    .Where(
                        (t, i) =>
                            Vector3.Distance(before[i], head.InverseTransformPoint(t.position))
                            > .0001f
                    )
                    .Any();
                head.localRotation = rotation;
                if (moved)
                    throw new Exception("Head attachment moved: " + rule.descendant);
            }
        }

        /// <summary>指定シーンに身長に合わせた正投影カメラと照明を作成します。</summary>
        /// <param name="scene">カメラを配置するシーン。</param>
        /// <param name="height">アバターの推定身長。</param>
        /// <returns>照明を子に持つ検査用カメラ。</returns>
        internal static Camera CameraFor(Scene scene, float height)
        {
            var obj = new GameObject("Check camera");
            SceneManager.MoveGameObjectToScene(obj, scene);
            var camera = obj.AddComponent<Camera>();
            camera.scene = scene;
            camera.orthographic = true;
            camera.orthographicSize = height * .73f;
            camera.transform.position = new Vector3(.75f, .4f, 2f) * height;
            camera.transform.LookAt(Vector3.up * (.4f * height));
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(.35f, .4f, .5f);
            var light = new GameObject("Key light");
            SceneManager.MoveGameObjectToScene(light, scene);
            light.AddComponent<Light>().type = LightType.Directional;
            light.transform.rotation = Quaternion.Euler(35, 150, 0);
            light.transform.SetParent(camera.transform, true);
            return camera;
        }

        /// <summary>現在の姿勢を PNG に保存し、描画先を元に戻します。</summary>
        /// <param name="camera">検査用カメラ。</param>
        /// <param name="path">PNG の保存先。</param>
        internal static void Capture(Camera camera, string path)
        {
            const int size = 640;
            var rt = RenderTexture.GetTemporary(size, size, 24);
            var previous = RenderTexture.active;
            var tex = new Texture2D(size, size, TextureFormat.RGB24, false);
            try
            {
                camera.targetTexture = rt;
                camera.Render();
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                tex.Apply();
                File.WriteAllBytes(path, tex.EncodeToPNG());
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(rt);
                Object.DestroyImmediate(tex);
            }
        }
    }
}
