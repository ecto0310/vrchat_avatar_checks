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

    /// <summary>Edit Mode のプロジェクト設定です。</summary>
    [Serializable]
    internal class Config
    {
        /// <summary>検査する Prefab またはフォルダーのパスです。</summary>
        public string[] inputs;

        /// <summary>頭部装飾の追従条件です。</summary>
        public Rule[] headAttachments = Array.Empty<Rule>();
    }

    /// <summary>Edit Mode で Prefab の複製をビルドし、アバターの構成を検査します。</summary>
    public static class Runner
    {
        internal const string Settings = "ProjectSettings/jp.ecto0310.avatar-checks.json";
        internal const string Menu = "Tools/Avatar Checks/";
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

        /// <summary>対象の Prefab ごとに検査を予約します。</summary>
        /// <param name="config">プロジェクトの検査設定。</param>
        /// <param name="paths">対象のアセットパス。</param>
        static void Start(Config config, IEnumerable<string> paths)
        {
            if (jobs != null || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Run in Edit Mode with no other check active.");
            var inputs = paths.ToArray();
            if (inputs.Length == 0)
                throw new ArgumentException("Provide at least one prefab.");
            folder = "Logs/AvatarChecks/" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            Directory.CreateDirectory(folder);
            failures = 0;
            jobs = new Queue<Action>();
            foreach (var path in inputs)
                jobs.Enqueue(() => Check(config, path));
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

        /// <summary>更新イベントを解除し、終了状態を保存します。</summary>
        /// <param name="status">完了、中断またはキャンセルを表す文字列。</param>
        static void Finish(string status)
        {
            EditorApplication.update -= Step;
            jobs = null;
            File.AppendAllText(folder + "/status.txt", $"{status}, failures: {failures}\n");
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

        /// <summary>Prefab を検査し、失敗時もプレビューシーンを破棄します。</summary>
        /// <param name="config">プロジェクトの検査設定。</param>
        /// <param name="path">Prefab のアセットパス。</param>
        static void Check(Config config, string path)
        {
            string label = path;
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (!prefab)
                    throw new FileNotFoundException(path);
                var root = BuildPreview(prefab, scene);
                ValidateAvatar(root, config);
                var renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                if (
                    renderers.Length == 0
                    || renderers.Any(m => !m.sharedMesh || m.sharedMaterials.Any(a => !a))
                )
                    throw new Exception("Missing skinned mesh or material");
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
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        /// <summary>複製した Prefab をNDMF でビルドします。</summary>
        /// <param name="prefab">複製元の Prefab。</param>
        /// <param name="scene">検査用プレビューシーン。</param>
        /// <returns>プレビューシーンに生成したルート。</returns>
        static GameObject BuildPreview(GameObject prefab, Scene scene)
        {
            var root = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            if (root.GetComponentsInChildren<Component>(true).Any(c => !c))
                throw new Exception("Missing script");
            PrefabUtility.UnpackPrefabInstance(
                root,
                PrefabUnpackMode.Completely,
                InteractionMode.AutomatedAction
            );
            var context = AvatarProcessor.ProcessAvatar(root, AmbientPlatform.DefaultPlatform);
            if (!context.Successful)
                throw new Exception("NDMF build failed. See NDMF Console.");
            return root;
        }

        /// <summary>Humanoid と頭部装飾の構成を確認します。</summary>
        /// <param name="root">ビルド済みの検査用アバター。</param>
        /// <param name="config">プロジェクトの検査設定。</param>
        static void ValidateAvatar(GameObject root, Config config)
        {
            var animator = root.GetComponent<Animator>();
            if (!animator || !animator.isHuman)
                throw new Exception("Humanoid Animator required");
            CheckHead(animator, config.headAttachments ?? Array.Empty<Rule>());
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
    }
}
