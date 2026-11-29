using System;
using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.XR;
using UnityEngine.UI;
using UnityEngine.XR.Hands;

namespace Hapbeat.DemoSwitch
{
    /// <summary>Hand input that opens the shared pause menu. The controller's menu button always works too.</summary>
    public enum DemoPauseGesture
    {
        /// <summary>Quest's left-hand system menu gesture (palm toward the face, pinch), read from Meta Hand Tracking Aim.</summary>
        SystemMenu = 0,
        /// <summary>Left palm toward the face with thumb and index pinched, held for 2 s (T-Rex's development pause).</summary>
        PalmPinchHold = 1
    }

    /// <summary>
    /// Shared pause for demos without their own menu (settings: Pause Menu). While paused the host's
    /// gameplay is paused, its haptics are off and Unity audio is paused; the panel offers
    /// "再開", "最初からやり直す", in a session "次へ：<title>" or "デモを終了", "音と振動のタイミング" (with the Hapbeat SDK,
    /// DEC-093: the pause panel steps aside for <see cref="DemoAvTiming"/>'s panel until its 戻る), "視線をリセット" and,
    /// when the Hub is installed, "Hub に戻る". Works with or without a session. It also opens over the completion panel, which it
    /// hides until it closes: then only "閉じる", "視線をリセット" and "Hub に戻る" (the completion panel decides もう一度 / 次へ),
    /// so that a completion panel shown out of reach can still be brought in front or left.
    /// </summary>
    public static class DemoPause
    {
        private static DemoPausePanel _panel;
        private static bool _audioWasPaused;
        private static string _hubPackage;
        private static bool _enabled;

        /// <summary>Fires with true when the pause panel opens and false when it closes.</summary>
        public static event Action<bool> PausedChanged;

        public static bool IsPaused => _panel != null;

        /// <summary>This runtime hosts the shared pause (settings Pause Menu; never the Hub).</summary>
        public static bool IsEnabled => _enabled;

        /// <summary>
        /// CONTROL `menu_open` / `menu_close` / `restart` when the scene has no adapter for them: the panel's
        /// Pause / Resume and its 最初からやり直す. Only in a runtime that hosts the shared pause.
        /// </summary>
        internal static IDemoAppControls SharedControls { get; } = new DemoPauseControls();

        public const string HubFailed = "Hub を起動できませんでした";
        public const string LaunchFailed = "起動できませんでした: ";

        /// <summary>Starts the Hub; the argument receives the error of a start that did not come to the front. Replaced in tests.</summary>
        internal static Func<Action<string>, bool> HubLauncher = StartHub;

        /// <summary>Called by the bootstrap when the shared pause is on; null disables "Hub に戻る".</summary>
        internal static void Configure(string hubPackage)
        {
            _enabled = true;
            _hubPackage = string.IsNullOrWhiteSpace(hubPackage) ? null : hubPackage;
        }

        internal static bool CanReturnToHub => _hubPackage != null && DemoSession.Platform.IsPackageInstalled(_hubPackage);

        internal static DemoPausePanel Panel => _panel;

        internal static void ResetForTests(string hubPackage = null)
        {
            DemoAvTiming.ClosePanel();
            if (_panel != null) DestroyPanel();
            _hubPackage = hubPackage;
            _enabled = false;
            _audioWasPaused = false;
            HubLauncher = StartHub;
            PausedChanged = null;
        }

        /// <summary>The menu input: opens the pause, or resumes when already paused.</summary>
        public static void Toggle()
        {
            if (IsPaused) Resume();
            else Pause();
        }

        /// <summary>Opens the pause panel in front of the HMD; over a shown completion panel, hides that panel.</summary>
        public static bool Pause()
        {
            if (IsPaused) return true;
            var completion = DemoSession.IsCompletionShown;
            var host = DemoSession.CurrentHost;
            host?.SetGameplayPaused(true);
            host?.SetHapticsEnabled(false);
            _audioWasPaused = AudioListener.pause;
            AudioListener.pause = true;
            DemoSession.SetCompletionHidden(true);
            _panel = DemoPausePanel.Create(CanReturnToHub, DemoSession.IsActive && !completion ? DemoSession.Next : (DemoSessionNext?)null, completion);
            Debug.Log(completion ? "[Demo Pause] Paused over the completion panel." : "[Demo Pause] Paused.");
            PausedChanged?.Invoke(true);
            return true;
        }

        /// <summary>
        /// Closes the panel and restores haptics (the session's ON/OFF state) and audio, and gameplay unless the
        /// completion panel is shown (it comes back and keeps the gameplay paused).
        /// </summary>
        public static void Resume()
        {
            if (!IsPaused) return;
            DemoAvTiming.ClosePanel();
            DestroyPanel();
            var host = DemoSession.CurrentHost;
            host?.SetHapticsEnabled(DemoSession.HapticsEnabled);
            if (DemoSession.IsCompletionShown) DemoSession.SetCompletionHidden(false);
            else host?.SetGameplayPaused(false);
            AudioListener.pause = _audioWasPaused;
            Debug.Log("[Demo Pause] Resumed.");
            PausedChanged?.Invoke(false);
        }

        /// <summary>"音と振動のタイミング": the pause panel hides while the timing panel is open and comes back on its 戻る.</summary>
        internal static void OpenTimingFromPause()
        {
            if (_panel == null || !DemoAvTiming.IsAvailable) return;
            _panel.gameObject.SetActive(false);
            DemoAvTiming.OpenPanel(() =>
            {
                if (_panel == null) return;
                _panel.gameObject.SetActive(true);
                _panel.PlaceInFront();
                _panel.Panel.EnableInputAfter(DemoPausePanel.InputDelaySeconds);
            });
        }

        internal static void RestartFromPause()
        {
            Resume();
            DemoSession.CurrentHost?.Restart();
        }

        private static bool StartHub(Action<string> onFailed) => DemoSwitch.SwitchTo(DemoSwitchSettings.HubDemoId, onFailed);

        /// <summary>
        /// Starts the Hub. Once the Hub is in front this runtime stops haptics and sound and removes its
        /// task (<see cref="DemoAppHandoff"/>); a failure shows an error on the panel.
        /// </summary>
        internal static bool ReturnToHubFromPause()
        {
            if (HubLauncher(_ => ShowError(HubFailed))) return true;
            ShowError(HubFailed);
            return false;
        }

        /// <summary>The session's next step (or the finish runtime), like the completion panel's forward button.</summary>
        internal static bool NextFromPause()
        {
            if (DemoSession.LaunchNext(out var error, failure => ShowError(LaunchFailed + failure))) return true;
            ShowError(LaunchFailed + error);
            return false;
        }

        private static void ShowError(string message)
        {
            if (_panel != null) _panel.ShowError(message);
        }

        /// <summary>A recenter (system or 視線をリセット): the open panel goes in front of the HMD again.</summary>
        internal static void OnRecenter()
        {
            if (_panel != null) _panel.PlaceInFront();
            if (DemoAvTiming.Panel != null) DemoAvTiming.Panel.PlaceInFront();
        }

        private static void DestroyPanel()
        {
            if (Application.isPlaying) UnityEngine.Object.Destroy(_panel.gameObject);
            else UnityEngine.Object.DestroyImmediate(_panel.gameObject);
            _panel = null;
        }

        /// <summary>
        /// `menu_open` opens the panel (also over the completion panel), `menu_close` closes it (also when already
        /// closed), `restart` is 最初からやり直す and needs a registered scene host. While the completion panel is
        /// shown `restart` is refused: its もう一度 decides whether a step may be repeated.
        /// </summary>
        private sealed class DemoPauseControls : IDemoAppControls
        {
            public bool CanExecuteControl(string action, string sceneId)
            {
                if (!_enabled || sceneId != string.Empty) return false;
                switch (action)
                {
                    case "menu_open": return true;
                    case "menu_close": return true;
                    case "restart": return !DemoSession.IsCompletionShown && DemoSession.CurrentHost != null;
                    default: return false;
                }
            }

            public IEnumerator ExecuteControl(string action, string sceneId)
            {
                if (!CanExecuteControl(action, sceneId)) throw new InvalidOperationException("Unsupported pause control.");
                switch (action)
                {
                    case "menu_open":
                        if (!Pause()) throw new InvalidOperationException("The pause could not open.");
                        break;
                    case "menu_close": Resume(); break;
                    default: RestartFromPause(); break;
                }
                yield break;
            }
        }
    }

    /// <summary>
    /// Option B detector: the left palm faces the head (palm normal within 60° of the direction to the
    /// head) while thumb and index tips are pinched (closer than 1.5 cm, released past 3 cm once
    /// holding), continuously for <see cref="HoldSeconds"/>. Fires once per hold; releasing re-arms.
    /// Same thresholds as T-Rex's development pause.
    /// </summary>
    internal sealed class DemoPalmPinchHold
    {
        public const float HoldSeconds = 2f;
        public const float FacingDot = 0.5f;
        public const float PinchClose = 0.015f;
        public const float PinchRelease = 0.03f;
        private float _held;
        private bool _armed = true;

        public float Held => _held;

        /// <summary>Left hand only: forward x index side points out of the back of the hand, so the palm normal is its negative.</summary>
        public static bool PalmFacesHead(Vector3 wrist, Vector3 middleProximal, Vector3 indexProximal, Vector3 littleProximal, Vector3 palm, Vector3 head)
        {
            var normal = -Vector3.Cross(middleProximal - wrist, indexProximal - littleProximal).normalized;
            return Vector3.Dot(normal, (head - palm).normalized) > FacingDot;
        }

        public bool Update(bool facing, float pinchGap, float deltaTime)
        {
            var sign = facing && pinchGap < (_held > 0f ? PinchRelease : PinchClose);
            if (!sign)
            {
                _held = 0f;
                _armed = true;
                return false;
            }
            if (!_armed) return false;
            _held += deltaTime;
            if (_held < HoldSeconds) return false;
            _armed = false;
            _held = 0f;
            return true;
        }
    }

    /// <summary>
    /// The one place that decides "open/close the pause menu" each frame: the left controller's menu
    /// button, plus either Quest's left-hand system menu gesture (<see cref="MetaAimHand"/> aim flag
    /// <see cref="MetaAimFlags.MenuPressed"/>; needs the OpenXR feature Meta Hand Tracking Aim) or the
    /// palm-pinch hold, per <see cref="DemoPauseGesture"/>. With <see cref="HandGesture"/> off (the device's
    /// <see cref="DemoInputFile"/>) only the menu button: the panel's buttons and CONTROL still close it.
    /// </summary>
    internal sealed class DemoPauseInput : MonoBehaviour
    {
        private readonly DemoPalmPinchHold _palmPinch = new DemoPalmPinchHold();
        private bool _controllerMenuWas;
        private bool _systemMenuWas;

        public DemoPauseGesture Gesture { get; set; }

        /// <summary>False: the hand gesture is not read (<see cref="DemoInputFile.PauseGesture"/>).</summary>
        public bool HandGesture { get; set; } = true;

        private void Update()
        {
            if (Sample(Time.unscaledDeltaTime)) DemoPause.Toggle();
        }

        internal bool Sample(float deltaTime)
        {
            var controller = ControllerMenuHeld();
            var fired = controller && !_controllerMenuWas;
            _controllerMenuWas = controller;
            if (HandGesture)
            {
                if (Gesture == DemoPauseGesture.SystemMenu)
                {
                    var system = SystemMenuHeld();
                    fired |= system && !_systemMenuWas;
                    _systemMenuWas = system;
                }
                else fired |= SamplePalmPinch(deltaTime);
            }
            // Never toggle while leaving. Over the completion panel it opens too (DemoPause hides that panel meanwhile).
            return fired && !DemoAppHandoff.IsPending;
        }

        private static bool ControllerMenuHeld()
        {
            var device = XRController.leftHand;
            if (device == null || !device.added) return false;
            var menu = device.TryGetChildControl<ButtonControl>("menu") ?? device.TryGetChildControl<ButtonControl>("menuButton");
            return menu != null && menu.isPressed;
        }

        private static bool SystemMenuHeld()
        {
            var hand = MetaAimHand.left;
            if (hand == null || !hand.added) return false;
            return ((MetaAimFlags)hand.aimFlags.ReadValue() & MetaAimFlags.MenuPressed) != 0;
        }

        private bool SamplePalmPinch(float deltaTime)
        {
            var camera = Camera.main;
            if (camera == null || !DemoSessionPointers.TryGetLeftHand(out var hand)) return _palmPinch.Update(false, float.MaxValue, deltaTime);
            var space = DemoSessionPointers.TrackingSpace();
            if (!TryJoint(hand, XRHandJointID.Wrist, space, out var wrist) || !TryJoint(hand, XRHandJointID.MiddleProximal, space, out var middle) ||
                !TryJoint(hand, XRHandJointID.IndexProximal, space, out var index) || !TryJoint(hand, XRHandJointID.LittleProximal, space, out var little) ||
                !TryJoint(hand, XRHandJointID.Palm, space, out var palm) || !TryJoint(hand, XRHandJointID.ThumbTip, space, out var thumbTip) ||
                !TryJoint(hand, XRHandJointID.IndexTip, space, out var indexTip))
                return _palmPinch.Update(false, float.MaxValue, deltaTime);
            var facing = DemoPalmPinchHold.PalmFacesHead(wrist, middle, index, little, palm, camera.transform.position);
            return _palmPinch.Update(facing, Vector3.Distance(thumbTip, indexTip), deltaTime);
        }

        private static bool TryJoint(XRHand hand, XRHandJointID id, Transform space, out Vector3 position)
        {
            position = default;
            if (!hand.GetJoint(id).TryGetPose(out var pose)) return false;
            position = DemoSessionPointers.ToWorld(space, pose.position);
            return true;
        }
    }

    /// <summary>
    /// "一時停止" panel: 0.55 m in front of the HMD when opened, then fixed in place (a recenter places it in front
    /// again). Buttons: 再開 / 最初からやり直す / 次へ (or デモを終了, in a session) / 音と振動のタイミング (with the
    /// SDK) / 視線をリセット / Hub に戻る; over the completion panel: 閉じる / 視線をリセット / Hub に戻る.
    /// </summary>
    internal sealed class DemoPausePanel : MonoBehaviour
    {
        public const float InputDelaySeconds = 0.5f;
        public const float Distance = 0.55f;
        public const float Drop = 0.12f;
        private const float Width = 440f;
        /// <summary>At least one line of the font at size 34 (<see cref="DemoSessionPanel.LineHeight"/>, about 49.3).</summary>
        private const float HeadingHeight = 52f;
        private const float ButtonHeight = 68f;
        private const float ButtonGap = 14f;
        private DemoSessionPanel _panel;
        private Text _error;

        internal DemoSessionPanel Panel => _panel;
        /// <summary>"再開", or "閉じる" over the completion panel.</summary>
        internal DemoSessionButton ResumeButton { get; private set; }
        /// <summary>Null over the completion panel.</summary>
        internal DemoSessionButton RestartButton { get; private set; }
        /// <summary>"次へ：<title>" or "デモを終了"; null outside a session and over the completion panel.</summary>
        internal DemoSessionButton NextButton { get; private set; }
        /// <summary>Null without the Hapbeat SDK and over the completion panel.</summary>
        internal DemoSessionButton TimingButton { get; private set; }
        internal DemoSessionButton RecenterButton { get; private set; }
        /// <summary>Null when the Hub is not installed.</summary>
        internal DemoSessionButton HubButton { get; private set; }
        internal string ErrorText => _error.text;

        /// <param name="overCompletion">Opened over the completion panel: 閉じる / 視線をリセット / Hub に戻る only.</param>
        public static DemoPausePanel Create(bool withHub, DemoSessionNext? next, bool overCompletion = false)
        {
            if (overCompletion) next = null;
            var timing = !overCompletion && DemoAvTiming.IsAvailable;
            var buttons = (overCompletion ? 2 : 3) + (next.HasValue ? 1 : 0) + (withHub ? 1 : 0) + (timing ? 1 : 0);
            // Fixed slots: heading, buttons, and a reserved error line (no layout shift).
            var height = 28f + HeadingHeight + 18f + buttons * (ButtonHeight + ButtonGap) + 40f + 16f;
            var panel = DemoSessionPanel.Create("Hapbeat Demo Pause", new Vector2(Width, height));
            var pause = panel.gameObject.AddComponent<DemoPausePanel>();
            pause._panel = panel;
            var y = height * 0.5f - 28f - HeadingHeight * 0.5f;
            panel.AddText(new Vector2(0, y), new Vector2(Width - 40, HeadingHeight), "一時停止", 34, Color.white);
            y -= HeadingHeight * 0.5f + 18f + ButtonHeight * 0.5f;
            var size = new Vector2(Width - 60, ButtonHeight);
            pause.ResumeButton = panel.AddButton(new Vector2(0, y), size, overCompletion ? "閉じる" : "再開", 24, DemoPause.Resume);
            if (!overCompletion)
            {
                y -= ButtonHeight + ButtonGap;
                pause.RestartButton = panel.AddButton(new Vector2(0, y), size, "最初からやり直す", 24, DemoPause.RestartFromPause);
            }
            if (next.HasValue)
            {
                y -= ButtonHeight + ButtonGap;
                var label = next.Value.IsFinish ? "デモを終了" : "次へ：" + next.Value.Step.Title;
                pause.NextButton = panel.AddButton(new Vector2(0, y), size, label, 24, () => DemoPause.NextFromPause());
            }
            if (timing)
            {
                y -= ButtonHeight + ButtonGap;
                pause.TimingButton = panel.AddButton(new Vector2(0, y), size, "音と振動のタイミング", 24, DemoPause.OpenTimingFromPause);
            }
            y -= ButtonHeight + ButtonGap;
            pause.RecenterButton = panel.AddButton(new Vector2(0, y), size, "視線をリセット", 24, DemoRecenter.ResetView);
            if (withHub)
            {
                y -= ButtonHeight + ButtonGap;
                pause.HubButton = panel.AddButton(new Vector2(0, y), size, "Hub に戻る", 24, () => DemoPause.ReturnToHubFromPause());
            }
            y -= ButtonHeight * 0.5f + ButtonGap + 20f;
            pause._error = panel.AddText(new Vector2(0, y), new Vector2(Width - 40, 40), string.Empty, 17, new Color(1f, 0.55f, 0.45f));
            pause.PlaceInFront();
            panel.EnableInputAfter(InputDelaySeconds);
            return pause;
        }

        /// <summary>In front of the HMD: when opened and after a recenter.</summary>
        internal void PlaceInFront()
        {
            var camera = Camera.main;
            if (camera != null) _panel.PlaceInFront(camera.transform, Distance, Drop);
        }

        internal void ShowError(string message)
        {
            _error.text = message;
            _panel.EnableInputAfter(0.5f);
        }
    }
}
