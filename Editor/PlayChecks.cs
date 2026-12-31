using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using nadena.dev.ndmf;
using nadena.dev.ndmf.platform;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace AvatarChecks
{
    /// <summary>専用シーンで Play Mode を開始し、実行中の倍率変更と衣装の追従を検査します。</summary>
    [InitializeOnLoad]
    public static class PlayChecks
    {
        const string Key = "AvatarChecks.Play";
        const string ScenePath = "Packages/jp.ecto0310.avatar-checks/Editor/Checks.unity";
        static IEnumerator task;
        static string folder;
        static int failures;

        static readonly HumanBodyBones[] Limbs =
        {
            HumanBodyBones.LeftHand,
            HumanBodyBones.RightHand,
            HumanBodyBones.LeftFoot,
            HumanBodyBones.RightFoot,
        };

        /// <summary>ドメインの再読み込み後も再生状態の遷移を受け取れるようにします。</summary>
        static PlayChecks() => EditorApplication.playModeStateChanged += State;

        /// <summary>設定に登録したすべての Prefab を Play Mode で検査します。</summary>
        [MenuItem(Runner.Menu + "Play Mode/Run project checks")]
        public static void Run() => Begin("");

        /// <summary>Project ウィンドウで選択した Prefab だけを検査します。</summary>
        [MenuItem(Runner.Menu + "Play Mode/Check selected prefab")]
        static void Selected() =>
            Begin(
                AssetDatabase.GetAssetPath(Selection.activeObject) is string p
                && p.EndsWith(".prefab")
                    ? p
                    : throw new ArgumentException("Select a prefab.")
            );

        /// <summary>設定と現在の開始シーンを退避し、検査用シーンで再生を開始します。</summary>
        /// <param name="prefab">対象のアセットパス。空の場合は設定の inputs を使います。</param>
        public static void Begin(string prefab)
        {
            if (
                Runner.Busy
                || EditorApplication.isPlayingOrWillChangePlaymode
                || EditorApplication.isCompiling
            )
                throw new InvalidOperationException("Start in Edit Mode when idle.");
            var config = JsonUtility.FromJson<Config>(File.ReadAllText(Runner.Settings));
            if (!string.IsNullOrEmpty(prefab))
                config.inputs = new[] { prefab };
            if (
                !Runner.Paths(config).Any()
                || string.IsNullOrWhiteSpace(config.clothes)
                || config.scales.Length == 0
                || config.scales.Any(x => !(x > 0 && x < 100))
            )
                throw new ArgumentException("Configure prefab paths, clothes and scales.");
            var scene = AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath);
            if (!scene)
                throw new FileNotFoundException(ScenePath);
            SessionState.SetString(
                Key + ".previous",
                AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene)
            );
            SessionState.SetString(Key, JsonUtility.ToJson(config));
            EditorSceneManager.playModeStartScene = scene;
            EditorApplication.EnterPlaymode();
        }

        /// <summary>再生開始時に検査を登録し、終了や中断時に元の開始シーンを復元します。</summary>
        /// <param name="change">Unity から通知された再生状態。</param>
        static void State(PlayModeStateChange change)
        {
            var json = SessionState.GetString(Key, "");
            if (json.Length == 0)
                return;
            if (change == PlayModeStateChange.EnteredPlayMode)
            {
                if (SceneManager.GetActiveScene().path != ScenePath)
                {
                    Debug.LogError("Expected Avatar Checks scene.");
                    EditorApplication.ExitPlaymode();
                    return;
                }
                task = RunAll(JsonUtility.FromJson<Config>(json));
                EditorApplication.update += Tick;
            }
            if (
                change == PlayModeStateChange.ExitingPlayMode
                || change == PlayModeStateChange.EnteredEditMode
            )
            {
                EditorApplication.update -= Tick;
                (task as IDisposable)?.Dispose();
                task = null;
                var previous = SessionState.GetString(Key + ".previous", "");
                EditorSceneManager.playModeStartScene =
                    previous == "" ? null : AssetDatabase.LoadAssetAtPath<SceneAsset>(previous);
                SessionState.EraseString(Key);
                SessionState.EraseString(Key + ".previous");
            }
        }

        /// <summary>一時停止中を除き検査を1ステップ進め、完走または例外時に再生を終了します。</summary>
        static void Tick()
        {
            // Unity may dispatch one final queued update after a manual stop.
            if (task == null || EditorApplication.isPaused)
                return;
            try
            {
                if (task.MoveNext())
                    return;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
            EditorApplication.update -= Tick;
            EditorApplication.ExitPlaymode();
        }

        /// <summary>Prefab ごとにアバターを生成し、全倍率の検査後に結果を保存します。</summary>
        /// <param name="config">プロジェクトの検査設定。</param>
        /// <returns>次のエディター更新まで待つための列挙子。</returns>
        static IEnumerator RunAll(Config config)
        {
            folder = "Logs/AvatarChecks/" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            Directory.CreateDirectory(folder);
            File.WriteAllText(
                folder + "/report.tsv",
                "Prefab\tScale\tPose\tMoving clothing vertices (%)\n"
            );
            File.WriteAllText(folder + "/status.txt", "Play Mode\n");
            failures = 0;
            yield return null;
            foreach (var path in Runner.Paths(config))
            {
                var root = BuildAvatar(path);
                if (!root)
                    continue;
                try
                {
                    foreach (var frame in CheckScales(root, config, path))
                        yield return frame;
                }
                finally
                {
                    Object.Destroy(root);
                }
                yield return null;
            }
            File.AppendAllText(folder + "/status.txt", $"Finished, failures: {failures}\n");
            Gallery.Write(folder);
            Debug.Log($"Play Mode checks: {folder}, {failures} failed");
        }

        /// <summary>Prefab を複製して NDMF を適用し、失敗した場合は複製を破棄して記録します。</summary>
        /// <param name="path">対象 Prefab のアセットパス。</param>
        /// <returns>検査用ルート。ビルド失敗時は null。</returns>
        static GameObject BuildAvatar(string path)
        {
            GameObject root = null;
            try
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (!prefab)
                    throw new FileNotFoundException(path);
                root = Object.Instantiate(prefab);
                root.name = prefab.name;
                if (
                    !AvatarProcessor.ProcessAvatar(root, AmbientPlatform.DefaultPlatform).Successful
                )
                    throw new Exception("NDMF build failed");
                return root;
            }
            catch (Exception e)
            {
                if (root)
                    Object.Destroy(root);
                failures++;
                File.AppendAllText(folder + "/status.txt", path + "\tbuild\tFAIL " + e + "\n");
                return null;
            }
        }

        /// <summary>同じアバターのボーンを初期姿勢に戻しながら倍率を順番に切り替えます。</summary>
        /// <param name="root">検査用にビルドしたアバター。</param>
        /// <param name="config">プロジェクトの検査設定。</param>
        /// <param name="path">対象 Prefab のアセットパス。</param>
        /// <returns>各倍率の検査を進めるための待機列。</returns>
        static IEnumerable<object> CheckScales(GameObject root, Config config, string path)
        {
            var original = root.transform.localScale;
            var bones = root.GetComponentsInChildren<Transform>(true)
                .Select(t => (t, t.localPosition, t.localRotation))
                .ToArray();
            foreach (var scale in config.scales)
            {
                foreach (var bone in bones)
                {
                    if (!bone.t)
                        continue;
                    bone.t.SetLocalPositionAndRotation(bone.localPosition, bone.localRotation);
                }
                root.transform.localScale = original * scale;
                var label =
                    path + "\t" + scale.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var check = Check(config, root, path, scale, label);
                foreach (var frame in RunCheck(check, label))
                    yield return frame;
                yield return null;
            }
        }

        /// <summary>1倍率分の検査を進め、例外をその倍率の失敗として記録します。</summary>
        /// <param name="check">終了時または中断時に破棄する検査処理。</param>
        /// <param name="label">Prefab パスと倍率からなる結果行の識別子。</param>
        /// <returns>検査が要求したフレーム待機の列。</returns>
        static IEnumerable<object> RunCheck(IEnumerator check, string label)
        {
            Exception error = null;
            using (check as IDisposable)
            {
                while (true)
                {
                    try
                    {
                        if (!check.MoveNext())
                            break;
                    }
                    catch (Exception e)
                    {
                        error = e;
                        break;
                    }
                    yield return null;
                }
            }
            if (error != null)
                failures++;
            File.AppendAllText(
                folder + "/status.txt",
                label + (error == null ? "\tOK" : "\tFAIL " + error) + "\n"
            );
        }

        /// <summary>既存の制御を外して Animator を初期化し、頭部装飾を検査します。</summary>
        /// <param name="root">検査用にビルドしたアバター。</param>
        /// <param name="config">プロジェクトの検査設定。</param>
        /// <returns>姿勢の再生に使う Humanoid の Animator。</returns>
        static Animator PrepareAnimator(GameObject root, Config config)
        {
            var animator = root.GetComponent<Animator>();
            if (!animator || !animator.isHuman)
                throw new Exception("Humanoid required");
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.applyRootMotion = false;
            animator.runtimeAnimatorController = null;
            animator.Rebind();
            Runner.CheckHead(animator, config.headAttachments ?? Array.Empty<Rule>());
            return animator;
        }

        /// <summary>検査用の複製内で表示中の Cloth と、その衝突判定に使う部品を有効にします。</summary>
        internal static (int cloths, int colliders) EnableCloth(GameObject root)
        {
            var colliders = new HashSet<Collider>();
            int count = 0;
            void Enable(Collider collider)
            {
                if (
                    !collider
                    || !collider.transform.IsChildOf(root.transform)
                    || !collider.gameObject.activeInHierarchy
                    || !colliders.Add(collider)
                )
                    return;
                collider.enabled = true;
            }

            foreach (var cloth in root.GetComponentsInChildren<Cloth>())
            {
                if (
                    !cloth.TryGetComponent<SkinnedMeshRenderer>(out var renderer)
                    || !renderer.enabled
                )
                    continue;
                foreach (var capsule in cloth.capsuleColliders)
                    Enable(capsule);
                foreach (var pair in cloth.sphereColliders)
                {
                    Enable(pair.first);
                    Enable(pair.second);
                }
                cloth.enabled = true;
                count++;
            }
            return (count, colliders.Count);
        }

        /// <summary>静止時を基準に各姿勢を評価し、中断時も再生グラフとカメラを破棄します。</summary>
        /// <param name="config">プロジェクトの検査設定。</param>
        /// <param name="root">検査用にビルドしたアバター。</param>
        /// <param name="path">対象 Prefab のアセットパス。</param>
        /// <param name="scale">撮影ファイル名に含める現在の倍率。</param>
        /// <param name="label">Prefab パスと倍率からなる結果行の識別子。</param>
        /// <returns>次のエディター更新まで待つための列挙子。</returns>
        static IEnumerator Check(
            Config config,
            GameObject root,
            string path,
            float scale,
            string label
        )
        {
            Camera camera = null;
            var graph = PlayableGraph.Create("Avatar Checks");
            try
            {
                var animator = PrepareAnimator(root, config);
                if (config.enableCloth)
                {
                    var (cloths, colliders) = EnableCloth(root);
                    File.AppendAllText(
                        folder + "/status.txt",
                        $"Cloth\t{label}\tCloth {cloths} / Collider {colliders}\n"
                    );
                }
                var mixer = AnimationMixerPlayable.Create(graph, Runner.Poses.Length);
                AnimationPlayableOutput.Create(graph, "Pose", animator).SetSourcePlayable(mixer);
                int slot = 0;
                var leg = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
                var rest = leg.localRotation;
                var height = Runner.EstimateHeight(animator);
                camera = Runner.CameraFor(root.scene, height);
                Vector3[] origins = null;
                var regex = new Regex(config.clothes);
                var prefix =
                    folder
                    + "/"
                    + root.name
                    + "-"
                    + AssetDatabase.AssetPathToGUID(path).Substring(0, 6)
                    + "-"
                    + scale.ToString(System.Globalization.CultureInfo.InvariantCulture);
                Vector3[] baseline = null;
                var errors = new List<string>();
                foreach (var pose in Runner.Poses)
                {
                    if (pose != "rest")
                    {
                        foreach (var frame in Transition(graph, mixer, slot, pose))
                            yield return frame;
                        slot++;
                    }
                    foreach (var frame in Settle())
                        yield return frame;
                    if (pose != "rest" && Quaternion.Angle(rest, leg.localRotation) < .1f)
                        errors.Add(pose + " leg did not move");
                    var vertices = Clothing(root, regex);
                    if (vertices.Length == 0)
                        throw new Exception("No clothing matched");
                    baseline ??= vertices;
                    var positions = Limbs
                        .Select(b => animator.GetBoneTransform(b).position)
                        .ToArray();
                    origins ??= positions;
                    CheckLimbs(pose, height, origins, positions, baseline, vertices, errors);
                    var moved = MovingPercentage(baseline, vertices, height);
                    if (pose != "rest" && moved < 10)
                        errors.Add(pose + " clothing stationary");
                    Runner.Capture(camera, prefix + "-" + pose + ".png");
                    File.AppendAllText(
                        folder + "/report.tsv",
                        label
                            + "\t"
                            + pose
                            + "\t"
                            + moved.ToString(
                                "F1",
                                System.Globalization.CultureInfo.InvariantCulture
                            )
                            + "\n"
                    );
                }
                if (errors.Count > 0)
                    throw new Exception(string.Join(", ", errors));
            }
            finally
            {
                if (graph.IsValid())
                    graph.Destroy();
                if (camera)
                    Object.Destroy(camera.gameObject);
            }
        }

        /// <summary>コライダーの急な移動を避けるため、0.4秒かけて次の姿勢へ移ります。</summary>
        /// <param name="graph">姿勢を再生するグラフ。</param>
        /// <param name="mixer">直前の姿勢と混合するミキサー。</param>
        /// <param name="slot">次のクリップを接続する入力番号。</param>
        /// <param name="pose">姿勢名。</param>
        /// <returns>クリップの20%地点に到達するまでの待機列。</returns>
        static IEnumerable<object> Transition(
            PlayableGraph graph,
            AnimationMixerPlayable mixer,
            int slot,
            string pose
        )
        {
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(Runner.Clips + pose + ".anim");
            if (!clip || !clip.humanMotion)
                throw new Exception("Missing pose " + pose);
            var player = AnimationClipPlayable.Create(graph, clip);
            player.SetApplyFootIK(false);
            player.SetApplyPlayableIK(false);
            mixer.ConnectInput(slot, player, 0);
            graph.Play();
            var start = Time.unscaledTime;
            while (Time.unscaledTime - start < .4f)
            {
                float weight = Mathf.SmoothStep(0, 1, (Time.unscaledTime - start) / .4f);
                if (slot > 0)
                    mixer.SetInputWeight(slot - 1, 1 - weight);
                mixer.SetInputWeight(slot, weight);
                player.SetTime(clip.length * .2 * weight);
                player.SetSpeed(0);
                yield return null;
            }
            if (slot > 0)
                mixer.SetInputWeight(slot - 1, 0);
            mixer.SetInputWeight(slot, 1);
            player.SetTime(clip.length * .2);
            player.SetSpeed(0);
        }

        /// <summary>姿勢遷移後の揺れが落ち着くまで待機します。</summary>
        /// <returns>12フレームと0.75秒の両方を満たすまでの待機列。</returns>
        static IEnumerable<object> Settle()
        {
            var frame = Time.frameCount;
            var settle = Time.unscaledTime + .75f;
            while (Time.frameCount < frame + 12 || Time.unscaledTime < settle)
                yield return null;
        }

        /// <summary>足の異常な浮きと、手首・足首の近くで衣装が取り残される現象を検出します。</summary>
        /// <param name="pose">姿勢名。</param>
        /// <param name="height">アバターの推定身長。</param>
        /// <param name="origins">静止時の両手・両足の座標。</param>
        /// <param name="positions">同じ順序で並べた現在の関節座標。</param>
        /// <param name="baseline">静止時の衣装頂点のワールド座標。</param>
        /// <param name="vertices">現在の姿勢での衣装頂点のワールド座標。</param>
        /// <param name="errors">検出した問題を追加する一覧。</param>
        static void CheckLimbs(
            string pose,
            float height,
            Vector3[] origins,
            Vector3[] positions,
            Vector3[] baseline,
            Vector3[] vertices,
            List<string> errors
        )
        {
            if (
                (pose == "walk_forward" || pose == "run_forward")
                && Mathf.Min(positions[2].y, positions[3].y)
                    > Mathf.Min(origins[2].y, origins[3].y) + height * .2f
            )
                errors.Add(pose + " both feet abnormally high; check IK");
            if (baseline.Length != vertices.Length)
                throw new Exception("Clothing topology changed");
            for (int j = 0; j < Limbs.Length; j++)
            {
                var distance = Vector3.Distance(origins[j], positions[j]);
                if (distance < height * .10f)
                    continue;
                var near = Enumerable
                    .Range(0, vertices.Length)
                    .Where(i => Vector3.Distance(baseline[i], origins[j]) < height * .055f)
                    .ToArray();
                if (near.Length < 16)
                    continue;
                var stuck = near.Count(i =>
                    Vector3.Distance(vertices[i], baseline[i]) < distance * .25f
                );
                if (stuck >= near.Length * .80f)
                    errors.Add(pose + " detached near " + Limbs[j]);
            }
        }

        /// <summary>静止時と現在の同じ頂点を比較します。</summary>
        /// <param name="baseline">静止時の衣装頂点のワールド座標。</param>
        /// <param name="vertices">現在の姿勢での衣装頂点のワールド座標。</param>
        /// <param name="height">アバターの推定身長。</param>
        /// <returns>推定身長の2%を超えて動いた頂点の割合（%）。</returns>
        static float MovingPercentage(Vector3[] baseline, Vector3[] vertices, float height)
        {
            return Enumerable
                    .Range(0, vertices.Length)
                    .Count(i => Vector3.Distance(vertices[i], baseline[i]) > height * .02f)
                * 100f
                / vertices.Length;
        }

        /// <summary>表示中のスキンメッシュを焼き込み、対象マテリアルの頂点を集めます。</summary>
        /// <param name="root">検査用にビルドしたアバター。</param>
        /// <param name="pattern">衣装のマテリアル名に照合する正規表現。</param>
        /// <returns>レンダラーごとに頂点番号の重複を除いたワールド座標の配列。</returns>
        static Vector3[] Clothing(GameObject root, Regex pattern)
        {
            var result = new List<Vector3>();
            var mesh = new Mesh();
            try
            {
                foreach (var r in root.GetComponentsInChildren<SkinnedMeshRenderer>())
                {
                    if (!r.enabled)
                        continue;
                    var materials = r.sharedMaterials;
                    r.BakeMesh(mesh, true);
                    var vertices = mesh.vertices;
                    var matrix = r.transform.localToWorldMatrix;
                    var indices = Enumerable
                        .Range(0, Math.Min(mesh.subMeshCount, materials.Length))
                        .Where(i => materials[i] && pattern.IsMatch(materials[i].name))
                        .SelectMany(i => mesh.GetTriangles(i))
                        .Distinct();
                    foreach (var index in indices)
                        result.Add(matrix.MultiplyPoint3x4(vertices[index]));
                }
                return result.ToArray();
            }
            finally
            {
                Object.Destroy(mesh);
            }
        }
    }
}
