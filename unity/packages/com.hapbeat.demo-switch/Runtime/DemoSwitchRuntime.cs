using System;
using System.Collections;
using System.Net;
using System.Text;
using UnityEngine;

namespace Hapbeat.DemoSwitch
{
    /// <summary>
    /// Keeps UDP 7710 bound while the process lives (contracts: Transport and lifecycle). Out of the foreground
    /// (<see cref="OnApplicationFocus"/> false or <see cref="OnApplicationPause"/> true) it still answers DISCOVER
    /// and QUERY (STATE `foreground: false`) but refuses SWITCH / CONTROL; only a hand-over stops the listener.
    /// </summary>
    internal sealed class DemoSwitchRuntime : MonoBehaviour
    {
        /// <summary>
        /// A failed bind (e.g. the previous application's socket, or a demo left running in the background) is retried every
        /// 1 s while in the foreground, without a limit; after 5 s unbound it logs a warning once.
        /// </summary>
        internal const float BindRetryIntervalSeconds = 1f;
        internal const float BindWaitingWarningSeconds = 5f;
        internal const string NotForegroundMessage = "not in foreground";
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private DemoSwitchSettings _settings;
        private DemoSwitchUdpTransport _transport;
        private DemoSwitchSequenceGuard _sequenceGuard;
        private IDemoSwitchLaunchAdapter _launcher;
        private readonly DemoSwitchMulticastLock _multicastLock = new DemoSwitchMulticastLock();
        private bool _foreground = true;
        private bool _listenerStarted;
        private Coroutine _bindRetry;
        private Coroutine _control;
        private DemoSwitchLaunchContext? _pendingLaunchContext;
        private float _nextDropLogTime;
        private bool _controlBusy;

        public static DemoSwitchRuntime Instance { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Bootstrap()
        {
            var settings = Resources.Load<DemoSwitchSettings>(DemoSwitchSettings.ResourceName);
            if (settings == null) return;
            var host = new GameObject("Hapbeat Demo Switch");
            DontDestroyOnLoad(host);
            var runtime = host.AddComponent<DemoSwitchRuntime>();
            runtime.Initialize(settings);
        }

        private void Initialize(DemoSwitchSettings settings)
        {
            if (Instance != null) { Destroy(gameObject); return; }
            Instance = this;
            _settings = settings;
            _transport = new DemoSwitchUdpTransport();
            _sequenceGuard = new DemoSwitchSequenceGuard(new PlayerPrefsSequenceStore());
            _launcher = DemoSwitchLaunchAdapter.Create();
            StartReceiver();
            DemoSession.Initialize(settings.CurrentDemoId, DemoSessionPlatform.Create());
            DemoEyeHeight.Configure(settings.EyeHeight);
            gameObject.AddComponent<DemoSessionHapticsButton>();
            gameObject.AddComponent<DemoSessionRecenterButton>();
            gameObject.AddComponent<DemoRecenterWatch>();
            if (settings.Hands) gameObject.AddComponent<DemoHands>().SetStyle(DemoHands.ResolveStyle(DemoSession.Ticket, settings.HandStyle));
            if (settings.PauseMenu && settings.CurrentDemoId != DemoSwitchSettings.HubDemoId)
            {
                DemoPause.Configure(settings.TryResolveTarget(DemoSwitchSettings.HubDemoId, out var hub) ? hub.PackageName : null);
                var input = gameObject.AddComponent<DemoPauseInput>();
                input.Gesture = settings.PauseGesture;
                input.HandGesture = DemoInputFile.LoadForThisDevice().PauseGesture;
            }
        }

        /// <summary>The started application is in front (<see cref="DemoAppHandoff"/>): release 7710 and run the usual switch cleanup.</summary>
        internal void StopForHandoff(string nextDemoId)
        {
            StopListener();
            DemoSwitch.NotifyBeforeSwitch(nextDemoId);
        }

        /// <summary>
        /// Starts an allowlisted application; this one finishes once it has gone to the background
        /// (<see cref="DemoAppHandoff"/>). <paramref name="onFailed"/> receives the error when it is still in front after the timeout.
        /// </summary>
        public bool SwitchLocal(string demoId, Action<string> onFailed = null)
        {
            if (_controlBusy || DemoAppHandoff.IsPending || DemoAppHandoff.IsFinished) return false;
            if (!_settings.TryResolveTarget(demoId, out var target))
            {
                Debug.LogError("[Demo Switch] Demo ID is not in the local allowlist: " + demoId);
                return false;
            }

            if (!_launcher.TryLaunch(target, null, out var error))
            {
                Debug.LogError("[Demo Switch] " + error);
                return false;
            }
            DemoAppHandoff.Begin(demoId, onFailed, Time.realtimeSinceStartup);
            return true;
        }

        private void Update()
        {
            if (_transport == null) return;
            DemoSwitchFrameDrain.Drain(_transport.Inbox, 8, Handle);
            if (Time.realtimeSinceStartup >= _nextDropLogTime)
            {
                var dropped = _transport.Inbox.TakeDroppedCount();
                if (dropped > 0)
                    Debug.LogWarning("[Demo Switch] Dropped " + dropped + " UDP datagrams because the 64-message inbox was full.");
                _nextDropLogTime = Time.realtimeSinceStartup + 5f;
            }
        }

        private void Handle(DemoSwitchDatagram datagram)
        {
            string json;
            try
            {
                json = StrictUtf8.GetString(datagram.Payload);
            }
            catch (DecoderFallbackException)
            {
                Debug.LogWarning("[Demo Switch] Rejected payload: invalid UTF-8.");
                return;
            }

            if (DemoSwitchProtocol.TryGetMessageType(json, out var messageType) && messageType == "DISCOVER")
            {
                HandleDiscover(json, datagram.Source);
                return;
            }
            if (messageType == "QUERY")
            {
                HandleQuery(json, datagram.Source);
                return;
            }
            if (IsHubMessage(messageType))
            {
                // Only the Hub registers a host; every other runtime drops these without a reply.
                var host = DemoSwitchHub.Host;
                if (host == null) Debug.LogWarning("[Demo Switch] Rejected " + messageType + ": this runtime is not the Hub.");
                else if (messageType == "PRESET_GET") HandlePresetGet(json, datagram.Source, host);
                else if (messageType == "HUB_SETTINGS_GET") HandleHubSettingsGet(json, datagram.Source, host);
                else if (messageType == "HUB_SETTINGS_SET") HandleHubSettingsSet(json, datagram.Source, host);
                else if (messageType == "HUB_START") HandleHubStart(json, datagram.Source, host);
                else if (messageType == "DEMO_SETTINGS_GET") HandleDemoSettingsGet(json, datagram.Source, host);
                else if (messageType == "DEMO_SETTINGS_SET") HandleDemoSettingsSet(json, datagram.Source, host);
                else HandlePresetCommand(json, datagram.Source, host);
                return;
            }

            var parsed = DemoSwitchProtocol.ParseCommand(json);
            if (!parsed.Success)
            {
                Debug.LogWarning("[Demo Switch] Rejected payload: " + parsed.ErrorCode);
                return;
            }

            var command = parsed.Command;
            if (!string.IsNullOrEmpty(_settings.SharedSecret) && !DemoSwitchProtocol.Authenticate(command, _settings.SharedSecret))
            {
                SendFailure(datagram.Source, command, "invalid_auth", "Command authentication failed.");
                return;
            }
            if (string.IsNullOrEmpty(_settings.SharedSecret) && !_settings.AllowUnsignedOnIsolatedLan)
            {
                SendFailure(datagram.Source, command, "unsigned_disabled", "Unsigned command mode is disabled.");
                return;
            }
            if (!_foreground)
            {
                SendFailure(datagram.Source, command, "not_allowed", NotForegroundMessage);
                return;
            }
            if (_controlBusy || DemoAppHandoff.IsPending || DemoAppHandoff.IsFinished)
            {
                SendFailure(datagram.Source, command, "not_allowed", "An operation is in progress.");
                return;
            }
            if (command.IsControl)
            {
                HandleControl(command, datagram.Source);
                return;
            }
            if (!_settings.TryResolveTarget(command.DemoId, out var target))
            {
                SendFailure(datagram.Source, command, "not_allowed", "demo_id is not in the local allowlist.");
                return;
            }
            if (!_sequenceGuard.TryAccept(command.ControllerId, command.Sequence))
            {
                SendFailure(datagram.Source, command, "replay", "seq was already accepted or is older.");
                return;
            }

            SendStatus(datagram.Source, new DemoSwitchStatus("ACK", command.ControllerId, command.Sequence,
                command.DemoId, _settings.CurrentDemoId, "ok", string.Empty));
            var context = new DemoSwitchLaunchContext(command.ControllerId, command.Sequence, command.DemoId,
                datagram.Source.Address.ToString(), datagram.Source.Port);
            var source = datagram.Source;
            if (_launcher.TryLaunch(target, context, out var error))
            {
                // The listener and BeforeSwitch stop once this application is in the background; still in front: FAILED.
                DemoAppHandoff.Begin(command.DemoId, failure => SendFailure(source, command, "launch_failed", failure), Time.realtimeSinceStartup);
                return;
            }

            SendStatus(datagram.Source, new DemoSwitchStatus("FAILED", command.ControllerId, command.Sequence,
                command.DemoId, _settings.CurrentDemoId, "launch_failed", error));
        }

        private void HandleDiscover(string json, IPEndPoint source)
        {
            var result = DemoSwitchDiscoveryHandler.Handle(json, _settings.CurrentDemoId, _settings.SharedSecret,
                _settings.AllowUnsignedOnIsolatedLan);
            if (!result.ShouldReply)
            {
                Debug.LogWarning("[Demo Switch] Rejected DISCOVER payload: " + result.ErrorCode);
                return;
            }

            try
            {
                _transport.Send(result.ResponseJson, source);
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[Demo Switch] HERE send failed: " + exception.Message);
            }
        }

        private void HandleQuery(string json, IPEndPoint source)
        {
            var result = DemoSwitchQueryHandler.Handle(json, query => BuildState(query, _settings.CurrentDemoId, _foreground, DemoSwitchHub.Host), _settings.SharedSecret,
                _settings.AllowUnsignedOnIsolatedLan);
            if (!result.ShouldReply)
            {
                Debug.LogWarning("[Demo Switch] Rejected QUERY payload: " + result.ErrorCode);
                return;
            }

            try
            {
                _transport.Send(result.ResponseJson, source);
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[Demo Switch] STATE send failed: " + exception.Message);
            }
        }

        /// <summary>
        /// STATE values: whether this runtime is in the foreground, haptics output (<see cref="DemoSession.HapticsEnabled"/>),
        /// whether the haptics button is shown (the descriptor supports the toggle and haptics UI is on), the 視線をリセット
        /// button, the shared pause or a scene's <see cref="IDemoAppMenuState"/>, and the active session's step (-1 / 0 outside a session).
        /// Optional fields: the OS device model, whether this runs in the Editor, the screen (the Hub's own screen from
        /// <paramref name="hub"/>, otherwise the completion panel or main) and the shared hands' look when this runtime draws them.
        /// </summary>
        internal static DemoSwitchState BuildState(DemoSwitchQuery query, string currentDemoId, bool foreground, IDemoSwitchHubHost hub = null)
        {
            var ticket = DemoSession.IsActive ? DemoSession.Ticket : null;
            var screen = hub != null ? hub.CurrentScreen
                : DemoSession.IsCompletionShown ? DemoSwitchScreens.Completion : DemoSwitchScreens.Main;
            var hands = DemoHands.Instance;
            return new DemoSwitchState(query.ControllerId, query.Nonce, currentDemoId, foreground, DemoSession.HapticsEnabled,
                DemoSession.SupportsHapticsToggle && DemoSession.HapticsUiVisible, DemoSession.RecenterUiVisible,
                DemoPause.IsPaused || IsAppMenuOpen(), ticket != null ? ticket.Index : -1, ticket != null ? ticket.Steps.Count : 0,
                DemoSwitchProtocol.NormalizeDeviceModel(SystemInfo.deviceModel), Application.isEditor, screen,
                hands != null ? hands.Style : (DemoHandStyle?)null);
        }

        private static bool IsAppMenuOpen()
        {
            foreach (var behaviour in FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
                if (behaviour.isActiveAndEnabled && behaviour is IDemoAppMenuState menu && menu.IsMenuOpen) return true;
            return false;
        }

        private static readonly IDemoAppControls SessionRetryControls = new DemoSessionRetryControls();

        /// <summary>
        /// The adapter for a CONTROL action. haptics_*, recenter / recenter_ui_*, tutorial_start, hand_style_*,
        /// session_retry, hub_top and haptics_test belong to the shared Demo Session layer (hand_style_*, hub_top and haptics_test use the Hub's
        /// <paramref name="hub"/> when there is one). Other actions go to the scene's adapter when it accepts them; otherwise
        /// menu_open, menu_close and restart fall back to the shared pause (<see cref="DemoPause.SharedControls"/>, which accepts
        /// them only where the shared pause is on). The caller rejects the action when the result cannot execute it.
        /// session_next / hub_replay are not adapters (<see cref="HandleLaunchControl"/>).
        /// </summary>
        internal static IDemoAppControls ResolveControls(string action, string sceneId, IDemoAppControls sceneControls, IDemoSwitchHubHost hub = null)
        {
            if (DemoSwitchProtocol.IsHapticsAction(action)) return DemoSession.HapticsControls;
            if (DemoSwitchProtocol.IsRecenterAction(action)) return DemoSession.RecenterControls;
            if (action == "tutorial_start") return DemoSession.TutorialControls;
            if (DemoSwitchProtocol.IsHandStyleAction(action)) return new DemoHandStyleControls(hub);
            if (action == "session_retry") return SessionRetryControls;
            if (action == "hub_top") return new DemoHubTopControls(hub);
            if (action == "haptics_test") return new DemoHubHapticsTestControls(hub);
            if (sceneControls != null && sceneControls.CanExecuteControl(action, sceneId)) return sceneControls;
            return DemoSwitchProtocol.IsSharedPauseAction(action) ? DemoPause.SharedControls : sceneControls;
        }

        private static bool IsSharedLayerAction(string action) => DemoSwitchProtocol.IsHapticsAction(action)
            || DemoSwitchProtocol.IsRecenterAction(action) || action == "tutorial_start" || DemoSwitchProtocol.IsHandStyleAction(action)
            || action == "session_retry" || action == "hub_top" || action == "haptics_test";

        private static bool IsHubMessage(string type) => type == "PRESET_GET" || type == "PRESET_SET" || type == "PRESET_START"
            || type == "HUB_SETTINGS_GET" || type == "HUB_SETTINGS_SET" || type == "HUB_START"
            || type == "DEMO_SETTINGS_GET" || type == "DEMO_SETTINGS_SET";

        private void HandleControl(DemoSwitchCommand command, IPEndPoint source)
        {
            if (DemoSwitchProtocol.IsLaunchAction(command.Action)) { HandleLaunchControl(command, source, DemoSwitchHub.Host); return; }
            IDemoAppControls sceneControls = null;
            if (!IsSharedLayerAction(command.Action))
                foreach (var behaviour in FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None))
                {
                    if (!behaviour.isActiveAndEnabled || !(behaviour is IDemoAppControls candidate)) continue;
                    if (sceneControls != null) { SendFailure(source,command,"not_allowed","Multiple app control adapters."); return; }
                    sceneControls = candidate;
                }
            var adapter = ResolveControls(command.Action, command.SceneId, sceneControls, DemoSwitchHub.Host);
            if (command.DemoId != _settings.CurrentDemoId || adapter == null
                || !adapter.CanExecuteControl(command.Action,command.SceneId))
            { SendFailure(source,command,"not_allowed","Current demo or action is not supported."); return; }
            if (!_sequenceGuard.TryAccept(command.ControllerId,command.Sequence))
            { SendFailure(source,command,"replay","seq was already accepted or is older."); return; }
            _controlBusy = true;
            SendStatus(source,new DemoSwitchStatus("ACK",command.ControllerId,command.Sequence,command.DemoId,_settings.CurrentDemoId,"ok",""));
            _control = StartCoroutine(ExecuteControl(adapter,command,source));
        }

        private IEnumerator ExecuteControl(IDemoAppControls adapter, DemoSwitchCommand command, IPEndPoint source)
        {
            IEnumerator operation = null;
            string error = null;
            try { operation = adapter.ExecuteControl(command.Action,command.SceneId); }
            catch (Exception exception) { error = exception.GetType().Name; }
            bool complete = false;
            while (error == null && !complete)
            {
                object next = null;
                try { complete = operation == null || !operation.MoveNext(); if (!complete) next = operation.Current; }
                catch (Exception exception) { error = exception.GetType().Name; }
                if (!complete && error == null) yield return next;
                if (!_foreground) { error = "Application left foreground."; break; }
            }
            try { (operation as IDisposable)?.Dispose(); }
            catch (Exception exception) { error = exception.GetType().Name; }
            // Give newly loaded scene components a frame to initialize before READY.
            yield return null;
            _controlBusy = false;
            if (!_foreground) yield break;
            if (error != null) SendFailure(source,command,"launch_failed",error);
            else SendStatus(source,new DemoSwitchStatus("READY",command.ControllerId,command.Sequence,command.DemoId,_settings.CurrentDemoId,"ok",""));
        }

        /// <summary>
        /// CONTROL `session_next` (a runtime in a Demo Session: closes the pause and the completion panel, then launches the next
        /// step or the finish runtime) and `hub_replay` (the Hub's finish screen: the finished plan again). They end like
        /// PRESET_START: ACK, then READY naming the launched demo once this runtime has left the foreground, or FAILED/launch_failed.
        /// </summary>
        private void HandleLaunchControl(DemoSwitchCommand command, IPEndPoint source, IDemoSwitchHubHost hub)
        {
            var next = command.Action == "session_next";
            var allowed = next ? hub == null && DemoSession.IsActive : hub != null && hub.CurrentScreen == DemoSwitchScreens.Completion;
            if (command.DemoId != _settings.CurrentDemoId || command.SceneId != string.Empty || !allowed)
            { SendFailure(source, command, "not_allowed", "Current demo or action is not supported."); return; }
            if (!_sequenceGuard.TryAccept(command.ControllerId, command.Sequence))
            { SendFailure(source, command, "replay", "seq was already accepted or is older."); return; }

            SendStatus(source, new DemoSwitchStatus("ACK", command.ControllerId, command.Sequence, command.DemoId, _settings.CurrentDemoId, "ok", ""));
            Action<string> onFailed = failure => SendFailure(source, command, "launch_failed", failure);
            string error;
            bool started;
            if (next)
            {
                DemoPause.Resume();
                DemoSession.CloseCompletion();
                started = DemoSession.LaunchNext(out error, onFailed);
            }
            else started = hub.TryReplay(onFailed, out error);
            if (!started) { SendFailure(source, command, "launch_failed", error); return; }
            // READY names the started demo once this runtime has left the foreground, before it stops 7710 and finishes.
            if (!DemoAppHandoff.NotifyWhenLeft(launched => SendStatus(source, new DemoSwitchStatus("READY", command.ControllerId,
                    command.Sequence, command.DemoId, launched, "ok", ""))))
                SendFailure(source, command, "launch_failed", "The start did not begin a hand-over.");
        }

        private void HandlePresetGet(string json, IPEndPoint source, IDemoSwitchHubHost host)
        {
            DiscoveryHandleResult result;
            try
            {
                result = DemoSwitchPresetGetHandler.Handle(json, host.ReadPreset, _settings.SharedSecret, _settings.AllowUnsignedOnIsolatedLan);
            }
            catch (Exception exception) when (exception is ArgumentException || exception is InvalidOperationException)
            {
                Debug.LogWarning("[Demo Switch] PRESET could not be built: " + exception.Message);
                return;
            }
            if (!result.ShouldReply)
            {
                Debug.LogWarning("[Demo Switch] Rejected PRESET_GET payload: " + result.ErrorCode);
                return;
            }

            try
            {
                _transport.Send(result.ResponseJson, source);
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[Demo Switch] PRESET send failed: " + exception.Message);
            }
        }

        /// <summary>
        /// PRESET_SET / PRESET_START with the CONTROL rules: authentication, foreground, one operation at a time, current
        /// demo, then validation (refused without executing), persistent sequence and ACK. The Hub also refuses them while
        /// its manage screen is open.
        /// </summary>
        private void HandlePresetCommand(string json, IPEndPoint source, IDemoSwitchHubHost host)
        {
            var parsed = DemoSwitchProtocol.ParsePresetCommand(json);
            if (!parsed.Success)
            {
                Debug.LogWarning("[Demo Switch] Rejected preset payload: " + parsed.ErrorMessage);
                return;
            }

            var command = parsed.Command;
            if (RefuseHubCommand(source, command.ControllerId, command.Sequence, command.DemoId,
                    string.IsNullOrEmpty(_settings.SharedSecret) || DemoSwitchProtocol.Authenticate(command, _settings.SharedSecret), host))
                return;

            if (command.IsStart)
            {
                if (!host.HasInstalledStep(command.Preset))
                { SendFailure(source, command, "not_allowed", "The preset has no installed step."); return; }
            }
            else
            {
                var check = host.CheckSteps(command.Steps, out var offending);
                if (check == DemoSwitchPresetCheck.NotInstalled) { SendFailure(source, command, "not_allowed", offending); return; }
                if (check == DemoSwitchPresetCheck.UnknownOption) { SendFailure(source, command, "invalid_payload", offending); return; }
            }
            if (!_sequenceGuard.TryAccept(command.ControllerId, command.Sequence))
            { SendFailure(source, command, "replay", "seq was already accepted or is older."); return; }

            SendStatus(source, new DemoSwitchStatus("ACK", command.ControllerId, command.Sequence, command.DemoId, _settings.CurrentDemoId, "ok", ""));
            if (!command.IsStart)
            {
                if (host.TryStorePreset(command.Preset, command.Name, command.Visible, command.Steps, out var storeError))
                    SendStatus(source, new DemoSwitchStatus("READY", command.ControllerId, command.Sequence, command.DemoId, _settings.CurrentDemoId, "ok", ""));
                else SendFailure(source, command, "launch_failed", storeError);
                return;
            }

            if (!host.TryStartPreset(command.Preset, failure => SendFailure(source, command, "launch_failed", failure), out var error))
            {
                SendFailure(source, command, "launch_failed", error);
                return;
            }
            // READY names the started demo once the Hub has left the foreground, before it stops 7710 and finishes.
            if (!DemoAppHandoff.NotifyWhenLeft(next => SendStatus(source, new DemoSwitchStatus("READY", command.ControllerId,
                    command.Sequence, command.DemoId, next, "ok", ""))))
                SendFailure(source, command, "launch_failed", "The start did not begin a hand-over.");
        }

        private void HandleHubSettingsGet(string json, IPEndPoint source, IDemoSwitchHubHost host)
        {
            DiscoveryHandleResult result;
            try
            {
                result = DemoSwitchHubSettingsGetHandler.Handle(json, host.ReadSettings, _settings.SharedSecret, _settings.AllowUnsignedOnIsolatedLan);
            }
            catch (Exception exception) when (exception is ArgumentException || exception is InvalidOperationException)
            {
                Debug.LogWarning("[Demo Switch] HUB_SETTINGS could not be built: " + exception.Message);
                return;
            }
            if (!result.ShouldReply)
            {
                Debug.LogWarning("[Demo Switch] Rejected HUB_SETTINGS_GET payload: " + result.ErrorCode);
                return;
            }

            try
            {
                _transport.Send(result.ResponseJson, source);
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[Demo Switch] HUB_SETTINGS send failed: " + exception.Message);
            }
        }

        /// <summary>
        /// HUB_SETTINGS_SET with the PRESET_SET rules: refused while the manage screen is open; every listed demo must be
        /// installed (else FAILED/not_allowed naming it, nothing stored); after ACK the Hub stores and applies the settings.
        /// </summary>
        private void HandleHubSettingsSet(string json, IPEndPoint source, IDemoSwitchHubHost host)
        {
            var parsed = DemoSwitchProtocol.ParseHubSettingsSet(json);
            if (!parsed.Success)
            {
                Debug.LogWarning("[Demo Switch] Rejected HUB_SETTINGS_SET payload: " + parsed.ErrorMessage);
                return;
            }

            var command = parsed.Command;
            if (RefuseHubCommand(source, command.ControllerId, command.Sequence, command.DemoId,
                    string.IsNullOrEmpty(_settings.SharedSecret) || DemoSwitchProtocol.Authenticate(command, _settings.SharedSecret), host))
                return;
            if (host.CheckVisibleDemos(command.VisibleDemos, out var offending) != DemoSwitchPresetCheck.Ok)
            { SendFailure(source, command.ControllerId, command.Sequence, command.DemoId, "not_allowed", offending); return; }
            if (!_sequenceGuard.TryAccept(command.ControllerId, command.Sequence))
            { SendFailure(source, command.ControllerId, command.Sequence, command.DemoId, "replay", "seq was already accepted or is older."); return; }

            SendStatus(source, new DemoSwitchStatus("ACK", command.ControllerId, command.Sequence, command.DemoId, _settings.CurrentDemoId, "ok", ""));
            if (host.TryStoreSettings(command.HapticsUi, command.RecenterUi, command.HandStyle, command.NarrationVolume, command.StaffWaiting,
                    command.HapticsDelivery, command.VisibleDemos, out var error))
                SendStatus(source, new DemoSwitchStatus("READY", command.ControllerId, command.Sequence, command.DemoId, _settings.CurrentDemoId, "ok", ""));
            else SendFailure(source, command.ControllerId, command.Sequence, command.DemoId, "launch_failed", error);
        }

        private void HandleDemoSettingsGet(string json, IPEndPoint source, IDemoSwitchHubHost host)
        {
            DiscoveryHandleResult result;
            try
            {
                result = DemoSwitchDemoSettingsGetHandler.Handle(json, host.ReadDemoSettings, _settings.SharedSecret, _settings.AllowUnsignedOnIsolatedLan);
            }
            catch (Exception exception) when (exception is ArgumentException || exception is InvalidOperationException)
            {
                Debug.LogWarning("[Demo Switch] DEMO_SETTINGS could not be built: " + exception.Message);
                return;
            }
            if (!result.ShouldReply)
            {
                Debug.LogWarning("[Demo Switch] Rejected DEMO_SETTINGS_GET payload: " + result.ErrorCode);
                return;
            }

            try
            {
                _transport.Send(result.ResponseJson, source);
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[Demo Switch] DEMO_SETTINGS send failed: " + exception.Message);
            }
        }

        /// <summary>
        /// DEMO_SETTINGS_SET with the HUB_SETTINGS_SET rules: refused while the manage screen is open; a target that is not
        /// installed is FAILED/not_allowed, an unknown option or value FAILED/invalid_payload (nothing stored); after ACK the Hub
        /// stores the given options.
        /// </summary>
        private void HandleDemoSettingsSet(string json, IPEndPoint source, IDemoSwitchHubHost host)
        {
            var parsed = DemoSwitchProtocol.ParseDemoSettingsSet(json);
            if (!parsed.Success)
            {
                Debug.LogWarning("[Demo Switch] Rejected DEMO_SETTINGS_SET payload: " + parsed.ErrorMessage);
                return;
            }

            var command = parsed.Command;
            if (RefuseHubCommand(source, command.ControllerId, command.Sequence, command.DemoId,
                    string.IsNullOrEmpty(_settings.SharedSecret) || DemoSwitchProtocol.Authenticate(command, _settings.SharedSecret), host))
                return;
            var check = host.CheckDemoSettings(command.Target, command.Settings, out var offending);
            if (check != DemoSwitchPresetCheck.Ok)
            {
                SendFailure(source, command.ControllerId, command.Sequence, command.DemoId,
                    check == DemoSwitchPresetCheck.UnknownOption ? "invalid_payload" : "not_allowed", offending);
                return;
            }
            if (!_sequenceGuard.TryAccept(command.ControllerId, command.Sequence))
            { SendFailure(source, command.ControllerId, command.Sequence, command.DemoId, "replay", "seq was already accepted or is older."); return; }

            SendStatus(source, new DemoSwitchStatus("ACK", command.ControllerId, command.Sequence, command.DemoId, _settings.CurrentDemoId, "ok", ""));
            if (host.TryStoreDemoSettings(command.Target, command.Settings, out var error))
                SendStatus(source, new DemoSwitchStatus("READY", command.ControllerId, command.Sequence, command.DemoId, _settings.CurrentDemoId, "ok", ""));
            else SendFailure(source, command.ControllerId, command.Sequence, command.DemoId, "launch_failed", error);
        }

        /// <summary>
        /// HUB_START with the PRESET_SET validation and the PRESET_START ending: READY names the first demo once the Hub has
        /// left the foreground, or FAILED/launch_failed.
        /// </summary>
        private void HandleHubStart(string json, IPEndPoint source, IDemoSwitchHubHost host)
        {
            var parsed = DemoSwitchProtocol.ParseHubStart(json);
            if (!parsed.Success)
            {
                Debug.LogWarning("[Demo Switch] Rejected HUB_START payload: " + parsed.ErrorMessage);
                return;
            }

            var command = parsed.Command;
            if (RefuseHubCommand(source, command.ControllerId, command.Sequence, command.DemoId,
                    string.IsNullOrEmpty(_settings.SharedSecret) || DemoSwitchProtocol.Authenticate(command, _settings.SharedSecret), host))
                return;
            var check = host.CheckSteps(command.Steps, out var offending);
            if (check != DemoSwitchPresetCheck.Ok)
            {
                SendFailure(source, command.ControllerId, command.Sequence, command.DemoId,
                    check == DemoSwitchPresetCheck.UnknownOption ? "invalid_payload" : "not_allowed", offending);
                return;
            }
            if (!_sequenceGuard.TryAccept(command.ControllerId, command.Sequence))
            { SendFailure(source, command.ControllerId, command.Sequence, command.DemoId, "replay", "seq was already accepted or is older."); return; }

            SendStatus(source, new DemoSwitchStatus("ACK", command.ControllerId, command.Sequence, command.DemoId, _settings.CurrentDemoId, "ok", ""));
            if (!host.TryStartSteps(command.Steps,
                    failure => SendFailure(source, command.ControllerId, command.Sequence, command.DemoId, "launch_failed", failure), out var error))
            {
                SendFailure(source, command.ControllerId, command.Sequence, command.DemoId, "launch_failed", error);
                return;
            }
            if (!DemoAppHandoff.NotifyWhenLeft(next => SendStatus(source, new DemoSwitchStatus("READY", command.ControllerId,
                    command.Sequence, command.DemoId, next, "ok", ""))))
                SendFailure(source, command.ControllerId, command.Sequence, command.DemoId, "launch_failed", "The start did not begin a hand-over.");
        }

        /// <summary>
        /// The checks every Hub command (PRESET_SET / PRESET_START / HUB_SETTINGS_SET / DEMO_SETTINGS_SET / HUB_START) passes before its own
        /// validation: authentication, unsigned mode, foreground, one operation at a time, the manage screen, current demo.
        /// True when a FAILED was sent.
        /// </summary>
        private bool RefuseHubCommand(IPEndPoint source, string controllerId, long sequence, string demoId, bool authenticated, IDemoSwitchHubHost host)
        {
            string code = null, message = null;
            if (!authenticated) { code = "invalid_auth"; message = "Command authentication failed."; }
            else if (string.IsNullOrEmpty(_settings.SharedSecret) && !_settings.AllowUnsignedOnIsolatedLan)
            { code = "unsigned_disabled"; message = "Unsigned command mode is disabled."; }
            else if (!_foreground) { code = "not_allowed"; message = NotForegroundMessage; }
            else if (_controlBusy || DemoAppHandoff.IsPending || DemoAppHandoff.IsFinished) { code = "not_allowed"; message = "An operation is in progress."; }
            else if (host.IsBusy) { code = "not_allowed"; message = "The Hub's manage screen is open."; }
            else if (demoId != _settings.CurrentDemoId) { code = "not_allowed"; message = "Current demo is not the Hub."; }
            if (code == null) return false;
            SendFailure(source, controllerId, sequence, demoId, code, message);
            return true;
        }

        private void SendFailure(IPEndPoint endpoint, DemoSwitchPresetCommand command, string code, string message) =>
            SendFailure(endpoint, command.ControllerId, command.Sequence, command.DemoId, code, message);

        private void SendFailure(IPEndPoint endpoint, string controllerId, long sequence, string demoId, string code, string message) =>
            SendStatus(endpoint, new DemoSwitchStatus("FAILED", controllerId, sequence, demoId, _settings.CurrentDemoId, code, message));

        private void SendFailure(IPEndPoint endpoint, DemoSwitchCommand command, string code, string message) =>
            SendStatus(endpoint, new DemoSwitchStatus("FAILED", command.ControllerId, command.Sequence,
                command.DemoId, _settings.CurrentDemoId, code, message));

        private bool SendStatus(IPEndPoint endpoint, DemoSwitchStatus status)
        {
            try
            {
                _transport.Send(DemoSwitchProtocol.SerializeStatus(status, _settings.SharedSecret), endpoint);
                return true;
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[Demo Switch] Status send failed: " + exception.Message);
                return false;
            }
        }

        /// <summary>
        /// Reads a launch context (at start, and a new Intent each time this application comes to the front) and binds
        /// 7710 unless it is bound. A failed bind is retried while in the foreground (<see cref="RetryBind"/>): a launch
        /// context gets FAILED/listener_failed once 5 s have passed unbound, and READY when the bind succeeds later.
        /// Nothing starts again after a hand-over.
        /// </summary>
        private void StartReceiver()
        {
            if (DemoAppHandoff.IsFinished) return;
            CaptureLaunchContext();
            if (_listenerStarted) { ReportReady(); return; }
            if (_bindRetry != null) return;
            if (!TryValidateReceiver(out var error))
            {
                ReportListenerFailure(error);
                return;
            }
            error = TryBind();
            if (error == null) { OnListenerStarted(); return; }
            Debug.LogWarning("[Demo Switch] Could not bind UDP " + _settings.Port + " (" + error + "); retrying every " +
                BindRetryIntervalSeconds + " s while in the foreground.");
            _bindRetry = StartCoroutine(RetryBind(TryBind, () => _foreground, OnBindWaiting, OnBindRetryFinished));
        }

        /// <summary>
        /// Calls <paramref name="bind"/> (null = bound, otherwise the error) every <see cref="BindRetryIntervalSeconds"/>
        /// while <paramref name="foreground"/> is true, without a limit. <paramref name="onWaiting"/> gets the error once,
        /// when <see cref="BindWaitingWarningSeconds"/> have passed unbound. <paramref name="onFinished"/> gets null and the
        /// number of retries when bound, or the last error when it stopped because the application left the foreground.
        /// </summary>
        internal static IEnumerator RetryBind(Func<string> bind, Func<bool> foreground, Action<string> onWaiting,
            Action<string, int> onFinished)
        {
            string error = null;
            var retries = 0;
            var waited = 0f;
            var warned = false;
            while (foreground())
            {
                yield return new WaitForSecondsRealtime(BindRetryIntervalSeconds);
                if (!foreground()) break;
                retries++;
                error = bind();
                if (error == null) { onFinished(null, retries); yield break; }
                waited += BindRetryIntervalSeconds;
                if (!warned && waited >= BindWaitingWarningSeconds)
                {
                    warned = true;
                    onWaiting(error);
                }
            }
            onFinished(error ?? "Application left foreground.", retries);
        }

        private void OnBindWaiting(string error)
        {
            Debug.LogWarning("[Demo Switch] Waiting for UDP " + _settings.Port + ": still not bound after " +
                BindWaitingWarningSeconds + " s (" + error + "). Another application may hold the port; retrying while in the foreground.");
            ReportListenerFailure(error);
        }

        private void OnBindRetryFinished(string error, int retries)
        {
            _bindRetry = null;
            if (error == null)
            {
                Debug.Log("[Demo Switch] Bound UDP " + _settings.Port + " after " + retries + " retries.");
                OnListenerStarted();
                return;
            }
            Debug.Log("[Demo Switch] Bind retry paused out of the foreground after " + retries + " retries; it resumes in the foreground.");
        }

        private void StopBindRetry()
        {
            if (_bindRetry == null) return;
            StopCoroutine(_bindRetry);
            _bindRetry = null;
        }

        private void OnListenerStarted()
        {
            _listenerStarted = true;
            _multicastLock.Acquire();
            ReportReady();
        }

        private void CaptureLaunchContext()
        {
            if (_launcher == null || !_launcher.TryReadLaunchContext(out var context)) return;
            _pendingLaunchContext = context;
            _sequenceGuard.AdvanceTo(context.ControllerId, context.Sequence);
            DemoSwitch.NotifyLaunchContextDetected();
        }

        private void ReportReady()
        {
            if (!_listenerStarted || !_pendingLaunchContext.HasValue) return;
            var context = _pendingLaunchContext.Value;
            if (SendStatus(context.ControllerEndpoint,
                    new DemoSwitchStatus("READY", context.ControllerId, context.Sequence, context.DemoId,
                        _settings.CurrentDemoId, "ok", string.Empty)))
                _pendingLaunchContext = null;
        }

        private void ReportListenerFailure(string error)
        {
            if (!_pendingLaunchContext.HasValue) return;
            var context = _pendingLaunchContext.Value;
            SendStatus(context.ControllerEndpoint,
                new DemoSwitchStatus("FAILED", context.ControllerId, context.Sequence, context.DemoId,
                    DemoSwitchProtocol.IsIdentifier(_settings.CurrentDemoId) ? _settings.CurrentDemoId : context.DemoId,
                    "listener_failed", error));
        }

        private bool TryValidateReceiver(out string error)
        {
            error = null;
            if (_settings == null) { error = "Settings were not loaded."; return false; }
            if (!_settings.ReceiverEnabled) { error = "Receiver is disabled in settings."; return false; }
            if (!DemoSwitchProtocol.IsIdentifier(_settings.CurrentDemoId))
            {
                Debug.LogError("[Demo Switch] Receiver disabled because Current Demo ID is invalid.");
                error = "Current Demo ID is invalid.";
                return false;
            }
            if (string.IsNullOrEmpty(_settings.SharedSecret))
            {
                if (!_settings.AllowUnsignedOnIsolatedLan)
                {
                    Debug.LogWarning("[Demo Switch] Receiver disabled: set a shared secret or explicitly enable isolated-LAN unsigned mode.");
                    error = "Set a shared secret or explicitly enable isolated-LAN unsigned mode.";
                    return false;
                }
                Debug.LogWarning("[Demo Switch] Unsigned mode is enabled. Use only on an isolated demo LAN.");
            }
            return true;
        }

        /// <summary>Null when 7710 is bound, otherwise the socket error.</summary>
        private string TryBind()
        {
            try
            {
                _transport.Start(_settings.Port);
                return null;
            }
            catch (Exception exception)
            {
                return exception.Message;
            }
        }

        /// <summary>Hand-over or teardown: stops a bind retry, releases 7710 and the multicast lock.</summary>
        private void StopListener()
        {
            StopBindRetry();
            _multicastLock.Release();
            if (!_listenerStarted) return;
            _transport.Stop();
            _listenerStarted = false;
        }

        // Focus and pause set the foreground state; a bound listener keeps running (DISCOVER / QUERY are answered),
        // an unbound one stops retrying out of the foreground and starts again in front.
        private void OnApplicationFocus(bool hasFocus)
        {
            _foreground = hasFocus;
            if (hasFocus) StartReceiver();
            else StopBindRetry();
        }

        private void OnApplicationPause(bool paused)
        {
            _foreground = !paused;
            if (paused)
            {
                StopBindRetry();
                if (_control != null) StopCoroutine(_control);
                _control = null;
                _controlBusy = false;
            }
            else StartReceiver();
        }

        private void OnDestroy()
        {
            StopListener();
            _transport?.Dispose();
            if (Instance == this) Instance = null;
        }
    }
}
