using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Hapbeat.DemoSwitch
{
    /// <summary>What the completion panel's forward button does.</summary>
    public readonly struct DemoSessionNext
    {
        public DemoSessionNext(DemoSessionStep step)
        {
            Step = step;
        }

        /// <summary>Null when the next launch is the finish runtime ("デモを終了").</summary>
        public DemoSessionStep Step { get; }
        public bool IsFinish => Step == null;
    }

    /// <summary>
    /// Demo Session runtime state (hapbeat-contracts specs/demo-session.md). Session mode is entered
    /// only from a valid ticket read at cold start and is never persisted.
    /// </summary>
    public static class DemoSession
    {
        public const string TicketExtra = "com.hapbeat.demo_session.ticket";

        private static IDemoSessionPlatform _platform = new SafeDemoSessionPlatform();
        private static IDemoDeviceOptionStore _deviceOptionStore = new PlayerPrefsDemoDeviceOptionStore();
        private static string _currentDemoId = string.Empty;
        private static Dictionary<string, string> _options = new Dictionary<string, string>(StringComparer.Ordinal);
        private static IDemoSessionHost _host;
        private static DemoSessionCompletionPanel _completion;

        public static event Action CompletionShown;
        public static event Action Closed;
        public static event Action<bool> HapticsEnabledChanged;
        public static event Action<bool> HapticsUiVisibleChanged;
        public static event Action<bool> RecenterUiVisibleChanged;
        /// <summary>Raised when <see cref="HapticsDelivery"/> gets a value (also the same value again after a new ticket).</summary>
        public static event Action<DemoHapticsDelivery> HapticsDeliveryChanged;

        /// <summary>Running a step (`index < len(steps)`) of a valid ticket for this demo.</summary>
        public static bool IsActive { get; private set; }
        /// <summary>Active ticket, or the all-complete ticket received by the finish runtime.</summary>
        public static DemoSessionTicket Ticket { get; private set; }
        public static bool IsFinishedSession => Ticket != null && Ticket.IsFinished;
        public static DemoSessionStep CurrentStep => IsActive ? Ticket.Steps[Ticket.Index] : null;
        /// <summary>This APK's descriptor, or null when absent/invalid/for another demo ID.</summary>
        public static DemoSessionDescriptor Descriptor { get; private set; }
        public static bool SupportsHapticsToggle => Descriptor != null && Descriptor.SupportsHapticsToggle;
        /// <summary>
        /// In session mode the step's active options. Outside it (no ticket: Quest's app list, Demo Switch `SWITCH`) the active
        /// `scope: device` options, each the value the last ticket brought (kept on this headset), else the descriptor default.
        /// </summary>
        public static IReadOnlyDictionary<string, string> Options => _options;
        public static bool HapticsEnabled { get; private set; } = true;
        public static bool HapticsUiVisible { get; private set; }
        /// <summary>The in-view 視線をリセット button is shown (ticket `recenter_ui`, CONTROL `recenter_ui_show` / `recenter_ui_hide`).</summary>
        public static bool RecenterUiVisible { get; private set; }
        public static bool IsCompletionShown => _completion != null;
        /// <summary>
        /// How this runtime sends its haptics (contracts demo-session.md 触覚の送り方), for a descriptor that declares `fire` only:
        /// in session mode the ticket's `haptics_delivery` (omitted = stream), kept on this headset; without a ticket the value the
        /// last ticket brought. Null when the descriptor does not declare `fire` or nothing was kept yet (the SDK's own default holds).
        /// </summary>
        public static DemoHapticsDelivery? HapticsDelivery { get; private set; }

        public static DemoSessionNext Next
        {
            get
            {
                if (!IsActive) throw new InvalidOperationException("Demo Session is not active.");
                var next = Ticket.Index + 1;
                return new DemoSessionNext(next < Ticket.Steps.Count ? Ticket.Steps[next] : null);
            }
        }

        /// <summary>
        /// Reads a String extra of the Intent that started (or, for a `singleTask` activity, last re-delivered to)
        /// this activity and removes it, so it is acted on once. False outside an Android player or when absent.
        /// </summary>
        public static bool TryTakeLaunchExtra(string name, out string value) => _platform.TryTakeStringExtra(name, out value);

        public static string GetOption(string id) => id != null && _options.TryGetValue(id, out var value) ? value : null;

        internal static IDemoAppControls HapticsControls { get; } = new DemoSessionHapticsControls();
        internal static IDemoAppControls RecenterControls { get; } = new DemoSessionRecenterControls();
        internal static IDemoAppControls TutorialControls { get; } = new DemoSessionTutorialControls();
        internal static string CurrentDemoId => _currentDemoId;
        internal static IDemoSessionPlatform Platform => _platform;

        /// <summary>Called once by the Demo Switch bootstrap after its receiver started.</summary>
        internal static void Initialize(string currentDemoId, IDemoSessionPlatform platform)
        {
            _platform = platform ?? new SafeDemoSessionPlatform();
            _currentDemoId = currentDemoId ?? string.Empty;
            Descriptor = LoadOwnDescriptor(_platform, _currentDemoId);
            if (_platform.TryTakeStringExtra(TicketExtra, out var json) && !TryBegin(json, _currentDemoId, Descriptor, out var error))
                Debug.LogWarning("[Demo Session] Ticket ignored; starting normally. " + error);
            if (!IsActive && Descriptor != null)
            {
                _options = LoadDeviceOptions(Descriptor, _deviceOptionStore);
                SetHapticsDelivery(LoadHapticsDelivery(Descriptor, _deviceOptionStore));
            }
        }

        private static DemoSessionDescriptor LoadOwnDescriptor(IDemoSessionPlatform platform, string currentDemoId)
        {
            if (currentDemoId == DemoSwitchSettings.HubDemoId) return null; // The Hub has no descriptor.
            if (!platform.TryReadOwnAsset(DemoSessionDescriptor.FileName, out var text, out var error))
            {
                Debug.Log("[Demo Session] No descriptor in this application: " + error);
                return null;
            }
            if (!DemoSessionDescriptor.TryParse(text, out var descriptor, out error))
            {
                Debug.LogWarning("[Demo Session] Invalid " + DemoSessionDescriptor.FileName + ": " + error);
                return null;
            }
            if (descriptor.DemoId != currentDemoId)
            {
                Debug.LogWarning("[Demo Session] Descriptor demo_id '" + descriptor.DemoId + "' does not match current demo '" + currentDemoId + "'.");
                return null;
            }
            return descriptor;
        }

        /// <summary>Validates and enters session mode. Internal entry for tests and the bootstrap.</summary>
        internal static bool TryBegin(string json, string currentDemoId, DemoSessionDescriptor descriptor, out string error)
        {
            if (!DemoSessionTicket.TryParse(json, out var ticket, out error)) return false;
            if (ticket.IsFinished)
            {
                if (currentDemoId != DemoSwitchSettings.HubDemoId)
                {
                    error = "A completed ticket is accepted only by the finish runtime.";
                    return false;
                }
                Ticket = ticket;
                IsActive = false;
                HapticsUiVisible = ticket.HapticsUi;
                RecenterUiVisible = ticket.RecenterUi;
                DemoNarration.NotifyIfChanged();
                return true;
            }
            var step = ticket.Steps[ticket.Index];
            if (step.DemoId != currentDemoId)
            {
                error = "steps[index].demo_id '" + step.DemoId + "' does not match current demo '" + currentDemoId + "'.";
                return false;
            }

            var warnings = new List<string>();
            DemoHapticsDelivery? delivery = null;
            if (descriptor != null)
            {
                _options = descriptor.Normalize(step.Options, warnings);
                StoreDeviceOptions(descriptor, step.Options, _deviceOptionStore);
                if (descriptor.SupportsFireDelivery)
                {
                    delivery = ticket.HapticsDelivery;
                    StoreHapticsDelivery(descriptor, ticket.HapticsDelivery, _deviceOptionStore);
                }
                else if (ticket.HapticsDelivery == DemoHapticsDelivery.Fire && !descriptor.AcceptsHapticsDelivery)
                    warnings.Add("haptics_delivery fire ignored: the descriptor has no haptics_delivery.");
                // A `["stream"]` descriptor takes the validated value and keeps streaming (contracts demo-session.md 触覚の送り方).
            }
            else
            {
                _options = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var pair in step.Options) _options[pair.Key] = pair.Value;
                warnings.Add("No descriptor; options are applied unchecked.");
            }
            foreach (var warning in warnings) Debug.LogWarning("[Demo Session] " + warning);
            Ticket = ticket;
            IsActive = true;
            HapticsEnabled = true;
            HapticsUiVisible = ticket.HapticsUi;
            RecenterUiVisible = ticket.RecenterUi;
            DemoNarration.NotifyIfChanged();
            SetHapticsDelivery(delivery);
            Debug.Log("[Demo Session] Step " + (ticket.Index + 1) + " / " + ticket.Steps.Count + " (" + step.DemoId + ") session " + ticket.SessionId);
            return true;
        }

        /// <param name="deviceOptions">The `scope: device` store; null is an empty memory store (tests never touch PlayerPrefs).</param>
        internal static void ResetForTests(IDemoSessionPlatform platform = null, string currentDemoId = "", DemoSessionDescriptor descriptor = null,
            IDemoDeviceOptionStore deviceOptions = null)
        {
            CloseCompletion(false);
            DemoPause.ResetForTests();
            DemoAppHandoff.ResetForTests();
            _platform = platform ?? new SafeDemoSessionPlatform();
            _deviceOptionStore = deviceOptions ?? new MemoryDemoDeviceOptionStore();
            _currentDemoId = currentDemoId;
            Descriptor = descriptor;
            Ticket = null;
            IsActive = false;
            _options = new Dictionary<string, string>(StringComparer.Ordinal);
            _host = null;
            HapticsEnabled = true;
            HapticsUiVisible = false;
            RecenterUiVisible = false;
            HapticsDelivery = null;
            HapticsDeliveryChanged = null;
            CompletionShown = null;
            Closed = null;
            HapticsEnabledChanged = null;
            HapticsUiVisibleChanged = null;
            RecenterUiVisibleChanged = null;
            DemoRecenter.ResetForTests();
            DemoEyeHeight.ResetForTests();
            DemoNarration.ResetForTests();
        }

        /// <summary>
        /// The active `scope: device` options of <paramref name="descriptor"/> for a launch without a ticket: the stored value
        /// when it is still one of the option's values, else the default (with a warning when a stored value no longer is).
        /// `when` is resolved with the other options' defaults.
        /// </summary>
        internal static Dictionary<string, string> LoadDeviceOptions(DemoSessionDescriptor descriptor, IDemoDeviceOptionStore store)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var option in descriptor.Options)
            {
                values[option.Id] = option.Default;
                if (!option.IsDevice || !store.TryGet(descriptor.DemoId, option.Id, out var stored)) continue;
                if (option.HasValue(stored)) values[option.Id] = stored;
                else Debug.LogWarning("[Demo Session] Stored device option " + option.Id + "=" + stored + " is not one of its values; using the default " + option.Default + ".");
            }
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var option in descriptor.Options)
                if (option.IsDevice && descriptor.IsActive(option, values)) result[option.Id] = values[option.Id];
            return result;
        }

        /// <summary>Keeps the `scope: device` values a ticket brought (valid ones only); session options are never kept.</summary>
        internal static void StoreDeviceOptions(DemoSessionDescriptor descriptor, IReadOnlyDictionary<string, string> received, IDemoDeviceOptionStore store)
        {
            foreach (var option in descriptor.Options)
                if (option.IsDevice && received.TryGetValue(option.Id, out var value) && option.HasValue(value))
                    store.Set(descriptor.DemoId, option.Id, value);
        }

        /// <summary>
        /// The kept `haptics_delivery` of a descriptor that declares `fire` (null for one that does not, or when nothing is kept);
        /// an unreadable stored value is stream, with a warning.
        /// </summary>
        internal static DemoHapticsDelivery? LoadHapticsDelivery(DemoSessionDescriptor descriptor, IDemoDeviceOptionStore store)
        {
            if (!descriptor.SupportsFireDelivery || !store.TryGet(descriptor.DemoId, HapticsDeliveryStoreId, out var stored)) return null;
            if (DemoHapticsDeliveries.TryParse(stored, out var delivery)) return delivery;
            Debug.LogWarning("[Demo Session] Stored haptics_delivery " + stored + " is invalid; using stream.");
            return DemoHapticsDelivery.Stream;
        }

        /// <summary>Keeps the ticket's `haptics_delivery` (stream when omitted) for a descriptor that declares `fire`.</summary>
        internal static void StoreHapticsDelivery(DemoSessionDescriptor descriptor, DemoHapticsDelivery delivery, IDemoDeviceOptionStore store)
        {
            if (descriptor.SupportsFireDelivery) store.Set(descriptor.DemoId, HapticsDeliveryStoreId, DemoHapticsDeliveries.ToValue(delivery));
        }

        /// <summary>The store slot of `haptics_delivery`; `@` cannot start an option ID, so it never meets a descriptor option.</summary>
        internal const string HapticsDeliveryStoreId = "@haptics_delivery";

        private static void SetHapticsDelivery(DemoHapticsDelivery? delivery)
        {
            HapticsDelivery = delivery;
            if (delivery.HasValue) HapticsDeliveryChanged?.Invoke(delivery.Value);
        }

        public static void RegisterHost(IDemoSessionHost host)
        {
            if (host == null) return;
            if (_host != null && !ReferenceEquals(_host, host) && !(_host is UnityEngine.Object o && o == null))
                Debug.LogWarning("[Demo Session] A second session host replaced the previous one.");
            _host = host;
            if (IsActive) host.ApplyOptions(_options);
            host.SetHapticsEnabled(HapticsEnabled);
        }

        public static void UnregisterHost(IDemoSessionHost host)
        {
            if (ReferenceEquals(_host, host)) _host = null;
        }

        private static IDemoSessionHost Host => _host is UnityEngine.Object o && o == null ? null : _host;

        /// <summary>The registered scene host, or null (also used by <see cref="DemoPause"/>).</summary>
        internal static IDemoSessionHost CurrentHost => Host;

        public static void SetHapticsEnabled(bool enabled)
        {
            HapticsEnabled = enabled;
            // While paused the host stays silent; DemoPause.Resume applies this state.
            if (!DemoPause.IsPaused) Host?.SetHapticsEnabled(enabled);
            HapticsEnabledChanged?.Invoke(enabled);
        }

        public static void SetHapticsUiVisible(bool visible)
        {
            if (HapticsUiVisible == visible) return;
            HapticsUiVisible = visible;
            HapticsUiVisibleChanged?.Invoke(visible);
        }

        public static void SetRecenterUiVisible(bool visible)
        {
            if (RecenterUiVisible == visible) return;
            RecenterUiVisible = visible;
            RecenterUiVisibleChanged?.Invoke(visible);
        }

        /// <summary>Shows the completion panel (scene anchor, else in front of the user). Session mode only; closes a shown pause first.</summary>
        public static bool ShowCompletion()
        {
            if (!IsActive)
            {
                Debug.Log("[Demo Session] ShowCompletion ignored outside session mode.");
                return false;
            }
            if (_completion != null) return true;
            DemoPause.Resume();
            _completion = DemoSessionCompletionPanel.Create(Ticket, Next, (Host as IDemoSessionCompletionActions)?.CompletionActions);
            Host?.SetGameplayPaused(true);
            CompletionShown?.Invoke();
            return true;
        }

        /// <summary>
        /// The app restarted play itself while the completion panel was shown (for example the participant picked
        /// another mode from an in-app menu): close the panel and resume, as もう一度 would, without a host restart.
        /// </summary>
        public static void DismissCompletion() => CloseCompletion();

        internal static void CloseCompletion(bool notify = true)
        {
            if (_completion == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(_completion.gameObject);
            else UnityEngine.Object.DestroyImmediate(_completion.gameObject);
            _completion = null;
            if (!notify) return;
            Host?.SetGameplayPaused(false);
            Closed?.Invoke();
        }

        /// <summary>A recenter: the shown completion panel goes in front of the HMD again (also while hidden by the pause).</summary>
        internal static void OnRecenter()
        {
            if (_completion != null) _completion.PlaceInFront();
        }

        /// <summary>The shared pause opened over the completion panel hides it until the pause closes (<see cref="DemoPause"/>).</summary>
        internal static void SetCompletionHidden(bool hidden)
        {
            if (_completion != null) _completion.SetHidden(hidden);
        }

        internal static void RetryFromCompletion()
        {
            DemoPause.Resume();
            CloseCompletion();
            Host?.Restart();
        }

        /// <summary>One of the demo's own completion buttons (<see cref="IDemoSessionCompletionActions"/>): close the panel, then run it.</summary>
        internal static void RunCompletionAction(DemoSessionCompletionAction action)
        {
            DemoPause.Resume();
            CloseCompletion();
            action.Run?.Invoke();
        }

        /// <summary>
        /// Launches the next step, or the finish runtime after the last step. <paramref name="onFailed"/>
        /// receives the error when the started application does not come to the front (see <see cref="LaunchTicket"/>).
        /// </summary>
        public static bool LaunchNext(out string error, Action<string> onFailed = null)
        {
            if (!IsActive) { error = "Demo Session is not active."; return false; }
            return LaunchTicket(CarryOver(Ticket.WithIndex(Ticket.Index + 1, HapticsUiVisible)), out error, onFailed);
        }

        /// <summary>Launches the finish runtime with the all-complete ticket.</summary>
        public static bool LaunchFinish(out string error, Action<string> onFailed = null)
        {
            if (Ticket == null) { error = "No Demo Session ticket."; return false; }
            return LaunchTicket(CarryOver(Ticket.WithIndex(Ticket.Steps.Count, HapticsUiVisible)), out error, onFailed);
        }

        /// <summary>
        /// The in-run state the following steps inherit: the 視線をリセット button and, when this runtime draws the shared
        /// hands (<see cref="DemoHands.Instance"/>), their current look (changed by CONTROL `hand_style_*`), like `haptics_ui`.
        /// `narration_volume` is carried over unchanged by <see cref="DemoSessionTicket.WithIndex"/>.
        /// </summary>
        private static DemoSessionTicket CarryOver(DemoSessionTicket ticket)
        {
            ticket = ticket.WithRecenterUi(RecenterUiVisible);
            var hands = DemoHands.Instance;
            return hands != null ? ticket.WithHandStyle(hands.Style) : ticket;
        }

        /// <summary>
        /// Starts the component named by <paramref name="ticket"/>'s index with that ticket attached. Once
        /// this runtime has gone to the background it stops its haptics, sound and 7710 listener and removes
        /// its task, exactly once. When it is still in front after <see cref="DemoAppHandoff.TimeoutSeconds"/>,
        /// it keeps running and <paramref name="onFailed"/> receives the error (null: only logged).
        /// </summary>
        public static bool LaunchTicket(DemoSessionTicket ticket, out string error, Action<string> onFailed = null)
        {
            if (DemoAppHandoff.IsPending || DemoAppHandoff.IsFinished) { error = "A launch is already in progress."; return false; }
            var json = ticket.ToJson();
            if (!DemoSessionTicket.TryParse(json, out _, out error)) return false;
            var finish = ticket.IsFinished;
            var package = finish ? ticket.Finish.PackageName : ticket.Steps[ticket.Index].PackageName;
            var activity = finish ? ticket.Finish.ActivityName : ticket.Steps[ticket.Index].ActivityName;
            var nextDemoId = finish ? DemoSwitchSettings.HubDemoId : ticket.Steps[ticket.Index].DemoId;
            if (!_platform.TryLaunch(package, activity, json, out error))
            {
                Debug.LogError("[Demo Session] Launch failed: " + error);
                return false;
            }
            DemoAppHandoff.Begin(nextDemoId, onFailed, Time.realtimeSinceStartup);
            return true;
        }

        internal static bool ApplyHapticsAction(string action)
        {
            switch (action)
            {
                case "haptics_on": SetHapticsEnabled(true); return true;
                case "haptics_off": SetHapticsEnabled(false); return true;
                case "haptics_ui_show": SetHapticsUiVisible(true); return true;
                case "haptics_ui_hide": SetHapticsUiVisible(false); return true;
                default: return false;
            }
        }

        internal static bool ApplyRecenterAction(string action)
        {
            switch (action)
            {
                case "recenter": DemoRecenter.ResetView(); return true;
                case "recenter_ui_show": SetRecenterUiVisible(true); return true;
                case "recenter_ui_hide": SetRecenterUiVisible(false); return true;
                default: return false;
            }
        }

        /// <summary>CONTROL adapter for `haptics_*`; it bypasses the scene's IDemoAppControls.</summary>
        private sealed class DemoSessionHapticsControls : IDemoAppControls
        {
            public bool CanExecuteControl(string action, string sceneId) =>
                SupportsHapticsToggle && sceneId == string.Empty && DemoSwitchProtocol.IsHapticsAction(action);

            public IEnumerator ExecuteControl(string action, string sceneId)
            {
                if (!CanExecuteControl(action, sceneId) || !ApplyHapticsAction(action))
                    throw new InvalidOperationException("Unsupported haptics control.");
                yield break;
            }
        }

        /// <summary>
        /// CONTROL adapter for `tutorial_start`: the registered host's <see cref="IDemoSessionTutorial"/>. Closes the
        /// shared pause and the completion panel first, like the pause's 最初からやり直す and the panel's もう一度.
        /// </summary>
        private sealed class DemoSessionTutorialControls : IDemoAppControls
        {
            public bool CanExecuteControl(string action, string sceneId) =>
                action == "tutorial_start" && sceneId == string.Empty && Host is IDemoSessionTutorial;

            public IEnumerator ExecuteControl(string action, string sceneId)
            {
                if (!CanExecuteControl(action, sceneId)) throw new InvalidOperationException("No tutorial in this demo.");
                var tutorial = (IDemoSessionTutorial)Host;
                DemoPause.Resume();
                CloseCompletion();
                tutorial.StartTutorial();
                yield break;
            }
        }

        /// <summary>
        /// CONTROL adapter for `recenter`, `recenter_ui_show` and `recenter_ui_hide`, accepted by every runtime
        /// with this package (no descriptor or scene adapter needed); it bypasses the scene's IDemoAppControls.
        /// </summary>
        private sealed class DemoSessionRecenterControls : IDemoAppControls
        {
            public bool CanExecuteControl(string action, string sceneId) =>
                sceneId == string.Empty && DemoSwitchProtocol.IsRecenterAction(action);

            public IEnumerator ExecuteControl(string action, string sceneId)
            {
                if (!CanExecuteControl(action, sceneId) || !ApplyRecenterAction(action))
                    throw new InvalidOperationException("Unsupported recenter control.");
                yield break;
            }
        }
    }

    /// <summary>Where a runtime keeps its `scope: device` option values between launches.</summary>
    internal interface IDemoDeviceOptionStore
    {
        bool TryGet(string demoId, string optionId, out string value);
        void Set(string demoId, string optionId, string value);
    }

    /// <summary>PlayerPrefs (the application's own storage), one key per demo and option.</summary>
    internal sealed class PlayerPrefsDemoDeviceOptionStore : IDemoDeviceOptionStore
    {
        /// <summary>`/` cannot appear in a demo or option ID, so the key is unambiguous.</summary>
        public static string Key(string demoId, string optionId) => "hapbeat.demo_session.device_option/" + demoId + "/" + optionId;

        public bool TryGet(string demoId, string optionId, out string value)
        {
            var key = Key(demoId, optionId);
            value = PlayerPrefs.HasKey(key) ? PlayerPrefs.GetString(key) : null;
            return value != null;
        }

        public void Set(string demoId, string optionId, string value)
        {
            var key = Key(demoId, optionId);
            if (PlayerPrefs.HasKey(key) && PlayerPrefs.GetString(key) == value) return;
            PlayerPrefs.SetString(key, value);
            PlayerPrefs.Save();
        }
    }

    internal sealed class MemoryDemoDeviceOptionStore : IDemoDeviceOptionStore
    {
        private readonly Dictionary<string, string> _values = new Dictionary<string, string>(StringComparer.Ordinal);

        public bool TryGet(string demoId, string optionId, out string value) =>
            _values.TryGetValue(PlayerPrefsDemoDeviceOptionStore.Key(demoId, optionId), out value);

        public void Set(string demoId, string optionId, string value) => _values[PlayerPrefsDemoDeviceOptionStore.Key(demoId, optionId)] = value;
    }
}
