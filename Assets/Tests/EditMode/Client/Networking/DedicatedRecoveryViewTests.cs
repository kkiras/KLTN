using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using TMPro;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace KLTN.Client.Tests.Networking
{
    public sealed class DedicatedRecoveryViewTests
    {
        // The Unity client lives in Assembly-CSharp, which a test asmdef cannot reference.
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        [UnityTest]
        public IEnumerator MissingServerDeadlineAndConfirmedDrawUseTheExistingGameScene()
        {
            var original = SceneManager.GetActiveScene();
            var scene = EditorSceneManager.OpenScene("Assets/Scenes/GameScene.unity", OpenSceneMode.Additive);
            SceneManager.SetActiveScene(scene);
            var root = new GameObject("Offline recovery fixture");
            try
            {
                var controllerType = Type.GetType("MatchConnectionController, Assembly-CSharp", true);
                var overlayType = Type.GetType("KLTN.Game.Presentation.MatchConnectionOverlay, Assembly-CSharp", true);
                var controller = root.AddComponent(controllerType);
                controllerType.GetField("overlay", Private).SetValue(controller, root.AddComponent(overlayType));
                controllerType.GetField("dedicatedMatchId", Private).SetValue(controller, "offline-fixture");
                var wait = (IEnumerator)controllerType.GetMethod("WaitForDedicatedServer", Private)
                    .Invoke(controller, null);
                Assert.That(wait.MoveNext(), Is.True);
                Assert.That(root.GetComponentsInChildren<TMP_Text>().Any(t => t.text == "Đang chờ phản hồi từ máy chủ"));
                Assert.That(root.GetComponentsInChildren<Button>(), Is.Empty);
                double started = UnityEditor.EditorApplication.timeSinceStartup;
                while (wait.MoveNext())
                {
                    Assert.That(UnityEditor.EditorApplication.timeSinceStartup - started, Is.LessThan(20));
                    yield return null;
                }
                Assert.That(UnityEditor.EditorApplication.timeSinceStartup - started, Is.GreaterThan(14));
                Assert.That(root.GetComponentsInChildren<Button>().Length, Is.EqualTo(2));
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(scene));

                controllerType.GetMethod("ShowRecoveryResult", Private).Invoke(controller, new object[] { "server_failure_draw" });
                Assert.That(root.GetComponentsInChildren<TMP_Text>().Any(t =>
                    t.text == "Không thể kết nối tới máy chủ. Trận đã kết thúc với kết quả Hòa."));
                var confirm = root.GetComponentsInChildren<Button>().Single();
                Assert.That(confirm.GetComponentInChildren<TMP_Text>().text, Is.EqualTo("Xác nhận"));
                var banner = scene.GetRootGameObjects().SelectMany(go => go.GetComponentsInChildren<MonoBehaviour>(true))
                    .Single(c => c != null && c.GetType().Name == "MatchResultBannerView");
                var layout = banner.GetType().GetField("drawLayout", Private).GetValue(banner);
                var drawRoot = (GameObject)layout.GetType().GetField("root").GetValue(layout);
                Assert.That(drawRoot.activeInHierarchy, Is.False);
                confirm.onClick.Invoke();
                Assert.That(drawRoot.activeInHierarchy, Is.True);
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(scene));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                SceneManager.SetActiveScene(original);
                EditorSceneManager.CloseScene(scene, true);
            }
        }
    }
}
