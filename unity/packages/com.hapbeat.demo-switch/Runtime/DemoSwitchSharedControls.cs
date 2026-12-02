using System;
using System.Collections;

namespace Hapbeat.DemoSwitch
{
    /// <summary>
    /// CONTROL `hand_style_ghost` / `hand_style_skin`: the shared hands (<see cref="DemoHands.Instance"/>). Refused without them,
    /// and `hand_style_skin` while they have only the ghost look (no Meta hand mesh). On the Hub the Hub-wide setting changes
    /// (<see cref="IDemoSwitchHubHost.TrySetHandStyle"/>, as its manage screen); elsewhere only the hands of this runtime, which
    /// the following session steps inherit (<see cref="DemoSession.LaunchNext"/>).
    /// </summary>
    internal sealed class DemoHandStyleControls : IDemoAppControls
    {
        private readonly IDemoSwitchHubHost _hub;

        public DemoHandStyleControls(IDemoSwitchHubHost hub)
        {
            _hub = hub;
        }

        public bool CanExecuteControl(string action, string sceneId)
        {
            var hands = DemoHands.Instance;
            return sceneId == string.Empty && hands != null &&
                   (action == "hand_style_ghost" || (action == "hand_style_skin" && hands.UsesMetaModel));
        }

        public IEnumerator ExecuteControl(string action, string sceneId)
        {
            if (!CanExecuteControl(action, sceneId)) throw new InvalidOperationException("No shared hands with this look.");
            var style = action == "hand_style_skin" ? DemoHandStyle.Skin : DemoHandStyle.Ghost;
            if (_hub == null) DemoHands.Instance.SetStyle(style);
            else if (!_hub.TrySetHandStyle(style, out var error)) throw new InvalidOperationException(error);
            yield break;
        }
    }

    /// <summary>CONTROL `session_retry`: the completion panel's もう一度, only while the panel offers it (the step's `retry`).</summary>
    internal sealed class DemoSessionRetryControls : IDemoAppControls
    {
        public bool CanExecuteControl(string action, string sceneId) =>
            action == "session_retry" && sceneId == string.Empty && DemoSession.IsCompletionShown &&
            DemoSession.CurrentStep != null && DemoSession.CurrentStep.Retry;

        public IEnumerator ExecuteControl(string action, string sceneId)
        {
            if (!CanExecuteControl(action, sceneId)) throw new InvalidOperationException("The completion panel does not offer もう一度.");
            DemoSession.RetryFromCompletion();
            yield break;
        }
    }

    /// <summary>CONTROL `hub_top`: the Hub's top screen; accepted on every Hub screen, including the manage screen.</summary>
    internal sealed class DemoHubTopControls : IDemoAppControls
    {
        private readonly IDemoSwitchHubHost _hub;

        public DemoHubTopControls(IDemoSwitchHubHost hub)
        {
            _hub = hub;
        }

        public bool CanExecuteControl(string action, string sceneId) => action == "hub_top" && sceneId == string.Empty && _hub != null;

        public IEnumerator ExecuteControl(string action, string sceneId)
        {
            if (!CanExecuteControl(action, sceneId)) throw new InvalidOperationException("Only the Hub has a top screen.");
            _hub.ShowTop();
            yield break;
        }
    }

    /// <summary>
    /// CONTROL `haptics_test`: the Hub's 触覚テスト (100 Hz, 1 s to this headset's device address, or 0.6 s to the one position
    /// its `scene_id` names); accepted on every Hub screen,
    /// including the manage screen. Refused without a host and by a Hub built without the Hapbeat SDK
    /// (<see cref="IDemoSwitchHubHost.HasHapticsTest"/>); READY once the tone is handed to the SDK.
    /// </summary>
    internal sealed class DemoHubHapticsTestControls : IDemoAppControls
    {
        private readonly IDemoSwitchHubHost _hub;

        public DemoHubHapticsTestControls(IDemoSwitchHubHost hub)
        {
            _hub = hub;
        }

        public bool CanExecuteControl(string action, string sceneId) =>
            action == "haptics_test" && DemoSwitchProtocol.IsControlScene(action, sceneId) && _hub != null && _hub.HasHapticsTest;

        public IEnumerator ExecuteControl(string action, string sceneId)
        {
            if (!CanExecuteControl(action, sceneId)) throw new InvalidOperationException("Only a Hub with the Hapbeat SDK plays the haptics test.");
            if (!_hub.TryPlayHapticsTest(sceneId, out var error)) throw new InvalidOperationException(error);
            yield break;
        }
    }
}
