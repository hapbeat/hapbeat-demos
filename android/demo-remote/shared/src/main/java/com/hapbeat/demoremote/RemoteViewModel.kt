package com.hapbeat.demoremote

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.hapbeat.demoremote.adb.AdbConnectResult
import com.hapbeat.demoremote.adb.AdbRetryPolicy
import com.hapbeat.demoremote.adb.BoundaryState
import com.hapbeat.demoremote.adb.DemoInputFile
import com.hapbeat.demoremote.adb.DemoInputSummary
import com.hapbeat.demoremote.adb.DeviceAddress
import com.hapbeat.demoremote.adb.DeviceAddressFile
import com.hapbeat.demoremote.adb.DeviceAddressSummary
import com.hapbeat.demoremote.adb.QuestAdb
import com.hapbeat.demoremote.adb.QuestBoundary
import com.hapbeat.demoremote.adb.UsbAdbException
import com.hapbeat.demoremote.adb.UsbLink
import com.hapbeat.demoremote.adb.UsbProgress
import com.hapbeat.demoremote.adb.UsbTexts
import com.hapbeat.demoremote.adb.UsbWifiAdbResult
import com.hapbeat.demoremote.data.DemoSettingsEntry
import com.hapbeat.demoremote.data.DemoSettingsStore
import com.hapbeat.demoremote.data.HubDemo
import com.hapbeat.demoremote.data.HubPreset
import com.hapbeat.demoremote.data.HubPresetSlot
import com.hapbeat.demoremote.data.HubPresets
import com.hapbeat.demoremote.data.HubSettingsAccess
import com.hapbeat.demoremote.data.HubSettingsRead
import com.hapbeat.demoremote.data.HubSettingsSnapshot
import com.hapbeat.demoremote.data.MirrorSettings
import com.hapbeat.demoremote.data.PresetStep
import com.hapbeat.demoremote.data.PresetRead
import com.hapbeat.demoremote.data.PresetTransfer
import com.hapbeat.demoremote.data.RemoteLogFile
import com.hapbeat.demoremote.data.SettingsStore
import com.hapbeat.demoremote.data.TransferResult
import com.hapbeat.demoremote.data.UnwrittenDemoSettings
import com.hapbeat.demoremote.data.UnwrittenPreset
import com.hapbeat.demoremote.data.UnwrittenPresets
import com.hapbeat.demoremote.mirror.MirrorRelayMode
import com.hapbeat.demoremote.mirror.MirrorRoute
import com.hapbeat.demoremote.mirror.MirrorSession
import com.hapbeat.demoremote.mirror.RelayRole
import com.hapbeat.demoremote.mirror.VideoSink
import com.hapbeat.demoremote.net.AdbPortScanner
import com.hapbeat.demoremote.net.DemoSwitchSocket
import com.hapbeat.demoremote.net.LocalIpv4
import com.hapbeat.demoremote.net.QuestWake
import com.hapbeat.demoremote.protocol.AuthConfig
import com.hapbeat.demoremote.protocol.DemoSwitchMessage
import com.hapbeat.demoremote.protocol.DemoSwitchProtocol
import com.hapbeat.demoremote.protocol.SequenceReservation
import com.hapbeat.demoremote.protocol.SequenceReserver
import dadb.AdbKeyPair
import dadb.Dadb
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import java.io.File
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

enum class AdbState { DISCONNECTED, CONNECTING, AUTH_WAIT, CONNECTED }

/**
 * What a DEMO_SETTINGS_GET of the open settings screen found: none finished yet, no answer, the demo is not installed on
 * the Hub, installed but the Hub keeps no per-demo settings for it (`installed` true, empty `settings`), or read.
 */
enum class DemoSettingsRead { NONE, NO_ANSWER, NOT_INSTALLED, NO_SETTINGS, READ }

data class QuestState(
    val ip: String,
    val label: String,
    val model: String = "",
    val lastDemoId: String = "",
    val lastSeenAtMs: Long = 0,
    /** null = not probed yet in this foreground session. */
    val respondedLastRound: Boolean? = null,
    /** The round before [respondedLastRound] (seen = either of the two, see [QuestVisibility]); null = not probed. */
    val respondedPrevRound: Boolean? = null,
    val adb: AdbState = AdbState.DISCONNECTED,
    /** TCP 5555 answered in the last subnet scan (Wi-Fi adb on); null = not scanned yet. */
    val adbPortOpen: Boolean? = null,
    /** ro.serialno; tells the same headset on a new IP (DHCP) and keeps its HMD #n in this run. */
    val serial: String = "",
    /** Haptics state from the last READY haptics_on/off in the current foreground demo; null = unknown. */
    val hapticsOn: Boolean? = null,
    /** Last STATE reply (QUERY); null when the receiver does not support QUERY or the demo changed. */
    val remoteState: DemoSwitchMessage.State? = null,
    val battery: Int? = null,
    /** Boundary from `getprop debug.oculus.guardian_pause` ([QuestBoundary]); UNKNOWN until read over adb. */
    val boundary: BoundaryState = BoundaryState.UNKNOWN,
    /** Installed packages from `pm list packages`; null until adb has connected. */
    val installed: Set<String>? = null,
    /** The installed demos' `hapbeat-device.json` read over adb ([DeviceAddressFile]); null until read. */
    val address: DeviceAddressSummary? = null,
    /** The shared-pause demos' `hapbeat-demo-input.json` read over adb ([DemoInputFile]); null until read. */
    val demoInput: DemoInputSummary? = null,
    /** Read-only state from adb (developer mode, adb, build, uptime); "" until adb has connected. */
    val info: String = "",
    /** STATE `device_model` last reported; null until a STATE carried it. */
    val deviceModel: String? = null,
    /** STATE `editor` last reported (true: a development editor, not a headset); null until a STATE carried it. */
    val editor: Boolean? = null,
    /** When a Demo Switch answer added the entry (elapsedRealtime); 0 = added otherwise (adb scan, USB). */
    val addedAtMs: Long = 0,
)

enum class LogState { SENT, ACK, READY, FAILED, NO_RESPONSE, INFO, ERROR }

/** Button of the selected HMD's Demo Switch diagnosis area ([RemoteViewModel.portStatus]). */
enum class PortAction { NONE, STOP_BACKGROUND, RESTART_FRONT }

data class LogEntry(
    val id: Long,
    val time: String,
    val target: String,
    val content: String,
    val seq: Long?,
    val state: LogState,
    val detail: String = "",
)

/** [listener] gets ACK and the terminal state (READY / FAILED / NO_RESPONSE / ERROR) with its detail text. */
private class PendingCommand(
    val seq: Long, val demoId: String, val ip: String, val logId: Long, val action: String, var terminal: Boolean = false,
    val listener: ((LogState, String) -> Unit)? = null,
)

/** Last result of a retried Wi-Fi adb connect; [answered]: at least one try got an answer (not HostUnreachable). */
private data class RetriedConnect(val result: AdbConnectResult, val answered: Boolean)

/**
 * The app's state and logic, shared by the Android and the desktop build. [scope] is the main-thread scope all of it runs
 * in (Android: `scope` of a thin holder); [close] ends it.
 */
class RemoteViewModel(val platform: RemotePlatform, private val scope: CoroutineScope) {
    private val settings = SettingsStore(platform.settings, platform.controllerIdPrefix, platform.defaultMirrorSettings)
    private val reserver = SequenceReserver(settings)
    private val keyPair: AdbKeyPair by lazy { platform.loadAdbKeyPair() }
    private val socket = DemoSwitchSocket(scope) { source, payload ->
        scope.launch(Dispatchers.Main) { onPayload(source, payload) }
    }
    private val logFile = RemoteLogFile(File(platform.dataDir, RemoteLogFile.FILE_NAME))

    // ---- observable state ----
    var controllerId by mutableStateOf(settings.controllerId); private set
    var authConfig by mutableStateOf(settings.authConfig); private set
    var authChosen by mutableStateOf(settings.authChosen); private set
    /** Headsets seen now (see [QuestVisibility]). Memory only: one asleep or on another network is not listed. */
    val quests = mutableStateListOf<QuestState>()
    /** Starts empty; the Quest chosen last time is selected again once it is seen ([selectRememberedIfSeen]). */
    var selectedIp by mutableStateOf<String?>(null); private set
    val logs = mutableStateListOf<LogEntry>()
    /**
     * The Hub's presets 1..3 last read from each headset (key: IP; entry n-1 = preset n, null = not read). The Hub
     * keeps them, so they differ per HMD; the last read stays shown while the Hub is not in front.
     */
    val hubPresets = mutableStateMapOf<String, List<HubPresetSlot?>>()
    var hubPresetReading by mutableStateOf(false); private set
    /** Fixed line under the preset heading: when the presets were read, or why reading failed. */
    var hubPresetStatus by mutableStateOf(""); private set
    /** Progress / result of the editor's PRESET_SET (text, state); null before saving. */
    var presetSaveStatus by mutableStateOf<Pair<String, LogState>?>(null); private set
    var presetSaving by mutableStateOf(false); private set
    /** Presets read from a QR / link and waiting for the user's confirmation (or the reason they were refused). */
    var pendingImport by mutableStateOf<TransferResult?>(null); private set
    /** Fixed line of the import dialog: write progress / failure (text, isError). */
    var importStatus by mutableStateOf("" to false); private set
    var importRunning by mutableStateOf(false); private set
    /**
     * Presets imported from a QR / link and not written to a Hub yet, with their chosen slot. Kept in the settings, so
     * they survive closing the app; removed once written or deleted.
     */
    val unwrittenPresets = mutableStateListOf<UnwrittenPreset>()
    /** Fixed line of the unwritten presets: write progress / result (text, isError). */
    var unwrittenStatus by mutableStateOf("" to false); private set
    /** Id of the unwritten preset being written, or null. */
    var unwrittenWriting by mutableStateOf<Long?>(null); private set
    /** Fixed-area notice (text, isError). */
    var notice by mutableStateOf("" to false); private set
    var adbMessage by mutableStateOf(""); private set
    /** Red for a failure the user asked for; automatic connects that fail read as gray "waiting". */
    var adbMessageError by mutableStateOf(false); private set
    var mirrorSettings by mutableStateOf(settings.mirrorSettings); private set
    var mirrorEnabled by mutableStateOf(settings.mirrorEnabled); private set
    var mirrorVideoSize by mutableStateOf<Pair<Int, Int>?>(null); private set
    var mirrorStatus by mutableStateOf(""); private set
    /** One line under the mirror's heading: where the video comes from, or goes on to. */
    var mirrorRouteText by mutableStateOf(""); private set
    var keepScreenOn by mutableStateOf(settings.keepScreenOn); private set
    /** List responders that run inside a development editor (STATE `editor`) too; off by default. */
    var showEditors by mutableStateOf(settings.showEditors); private set
    /** Pause the boundary on every adb connect ([QuestBoundary]); on by default. */
    var pauseBoundaryOnConnect by mutableStateOf(settings.pauseBoundaryOnConnect); private set
    var discovering by mutableStateOf(false); private set
    var scanningAdb by mutableStateOf(false); private set
    /** The last Wi-Fi adb connect to the selected Quest failed because port 5555 is closed (USB re-enable helps). */
    var wifiAdbOff by mutableStateOf(false); private set
    var usbDialogOpen by mutableStateOf(false); private set
    var usbAdbRunning by mutableStateOf(false); private set
    /** USB re-enable progress / result (text, isError), shown in a fixed area of the dialog. */
    var usbAdbStatus by mutableStateOf("" to false); private set
    /** The phone's side of the USB link, refreshed while the app is in the foreground. */
    var usbLink by mutableStateOf(UsbLink.NONE); private set
    /** A USB run has started since the dialog was opened ("始める" vs "もう一度試す"). */
    var usbAttempted by mutableStateOf(false); private set
    /** Diagnostics line 1: the phone's Wi-Fi address and gateway. */
    var wifiDiag by mutableStateOf(platform.networkMissingText); private set
    /** Diagnostics line 2: last discovery round and 5555 scan. */
    var discoveryDiag by mutableStateOf("探索 --:--:--　／ 5555 走査 --:--:--"); private set
    /** Quest Wi-Fi as read over USB ("ip/prefix SSID"), shown after the phone's Wi-Fi on diagnostics line 1; "" before. */
    var usbQuestDiag by mutableStateOf(""); private set
    /** USB devices the phone sees (VID:PID / interfaces) in the last USB run: one small line in the dialog. */
    var usbDeviceDetail by mutableStateOf(""); private set
    /** Result of the last log copy / clear in settings. */
    var logToolStatus by mutableStateOf(""); private set
    /**
     * The Hub-wide settings last read from each headset (key: IP). Like the presets they live on the Hub and stay shown
     * while the Hub is not in front.
     */
    val hubSettings = mutableStateMapOf<String, HubSettingsSnapshot>()
    var hubSettingsReading by mutableStateOf(false); private set
    /** Fixed line of the Hub settings screen: when the settings were read, or why reading failed. */
    var hubSettingsStatus by mutableStateOf(""); private set
    /** Progress / result of the Hub settings screen's HUB_SETTINGS_SET (text, state); null before saving. */
    var hubSettingsSaveStatus by mutableStateOf<Pair<String, LogState>?>(null); private set
    var hubSettingsSaving by mutableStateOf(false); private set
    /** Progress / result of the Hub settings screen's 触覚テスト (text, state); null before sending. */
    var hubHapticsTestStatus by mutableStateOf<Pair<String, LogState>?>(null); private set
    /** 「書き込む」 of the device address is running on the selected HMD. */
    var deviceAddressWriting by mutableStateOf(false); private set
    /** Progress / result of the last device address write on the selected HMD (text, state); null before writing. */
    var deviceAddressStatus by mutableStateOf<Pair<String, LogState>?>(null); private set
    /** The left-hand menu gesture switch ([DemoInputFile]) is being written to the selected HMD. */
    var demoInputWriting by mutableStateOf(false); private set
    /** Progress / result of the last left-hand menu gesture write on the selected HMD (text, state); null before writing. */
    var demoInputStatus by mutableStateOf<Pair<String, LogState>?>(null); private set
    /**
     * The phone's copy of each Hub's per-demo settings (demo-session.md「デモごとの設定」, keyed by its `hub_id`), with the changes
     * saved while the Hub was not in front (unwritten). Kept in the settings, so they survive closing the app ([DemoSettingsStore]).
     */
    var demoSettingsBook by mutableStateOf(DemoSettingsStore.decode(settings.demoSettings)); private set
    var demoSettingsReading by mutableStateOf(false); private set
    /** What the last read of the open settings screen found ([DemoSettingsRead.NONE] while none finished). */
    var demoSettingsRead by mutableStateOf(DemoSettingsRead.NONE); private set
    /** When the open settings screen's demo was last read ("HH:mm:ss"; "" before). */
    var demoSettingsReadTime by mutableStateOf(""); private set
    /** The settings screen's own result line next to its buttons (text, state); cleared when the screen opens. */
    var demoScreenStatus by mutableStateOf<Pair<String, LogState>?>(null); private set
    /** The デモ tab's result line of the unwritten list (text, state). */
    var demoTabStatus by mutableStateOf<Pair<String, LogState>?>(null); private set
    var demoSettingsSaving by mutableStateOf(false); private set
    /** Each headset's `hub_id` (key: IP) as its Hub last reported it in DEMO_SETTINGS. Memory only: the copies are keyed by it. */
    val hubIds = mutableStateMapOf<String, String>()
    /** A one-demo start is running (it may switch to the Hub and wait for it first). */
    var sessionStarting by mutableStateOf(false); private set
    /** A user-started Wi-Fi adb connect to this IP gets no answer: the "Quest may be asleep" dialog is up. */
    var sleepHintIp by mutableStateOf<String?>(null); private set
    /**
     * Fixed area under the selected HMD's status: why its known demo in front (adb) does not answer Demo Switch, or the
     * progress of [stopBackgroundDemos] / [restartFrontApp] (text, isError); "" when there is nothing to say.
     */
    var portStatus by mutableStateOf("" to false); private set
    /** The button offered beside [portStatus]. */
    var portAction by mutableStateOf(PortAction.NONE); private set
    var portActionRunning by mutableStateOf(false); private set
    /** The boundary toggle (「境界: 有効／無効」) is running on the selected HMD. */
    var boundaryRunning by mutableStateOf(false); private set

    val selectedQuest: QuestState? get() = quests.firstOrNull { it.ip == selectedIp }

    /** HMD list entries shown (see [QuestVisibility.isListed]). */
    val listedQuests: List<QuestState> get() = quests.filter { QuestVisibility.isListed(it, showEditors, selectedIp, platform.monotonicMs()) }

    /** Hub-wide settings last read from the selected HMD, or null. */
    val selectedHubSettings: HubSettingsSnapshot? get() = selectedIp?.let { hubSettings[it] }

    /** Demos installed on the selected HMD's Hub (from HUB_SETTINGS), or null while unknown. */
    val selectedHubDemos: List<HubDemo>? get() = selectedHubSettings?.demos

    /** The selected HMD's `hub_id`, once its Hub answered a DEMO_SETTINGS_GET in this run; null before. */
    val selectedHubId: String? get() = selectedIp?.let { hubIds[it] }

    /** The phone's copy of [demoId]'s per-demo settings on the selected HMD's Hub, or null (Hub not known or never read). */
    fun demoSettingsEntry(demoId: String): DemoSettingsEntry? = selectedHubId?.let { DemoSettingsStore.entry(demoSettingsBook, it, demoId) }

    /** The selected HMD's haptics delivery as a setting (Hub's, or MORPH's own in front); "未取得" until read. */
    /** The setting's name and its coloured value ([HubSettingsAccess.deliveryStatusParts]). */
    val deliveryStatusParts: List<StatusPart>
        get() = HubSettingsAccess.deliveryStatusParts(
            selectedQuest?.lastDemoId, selectedHubSettings, demoSettingsEntry(DemoCatalog.MORPH_ID)?.hub,
        )

    /** Per-demo changes saved on the phone for the selected HMD's Hub that it does not have yet. */
    val selectedUnwrittenDemoSettings: List<UnwrittenDemoSettings>
        get() = selectedHubId?.let { DemoSettingsStore.unwritten(demoSettingsBook, it) } ?: emptyList()

    /** Presets 1..3 last read from the selected HMD (null entries: not read). */
    val selectedHubPresets: List<HubPresetSlot?> get() = selectedIp?.let { hubPresets[it] } ?: List(HubPresets.NUMBERS.size) { null }

    /**
     * Why Hub presets cannot be written or started now, or null: the selected HMD's last STATE has the Hub
     * (demo_hub) in the foreground. Reading needs only the Hub running (PRESET_GET is answered in the background too).
     */
    val hubPresetBlockReason: String?
        get() {
            demoSwitchBlockReason?.let { return it }
            val quest = selectedQuest ?: return null
            return HubPresets.hubFrontProblem(quest.remoteState, quest.lastDemoId, selectedHubDemos)
        }

    // ---- internal state (main thread only) ----
    private var foreground = false
    private var discoveryLoop: Job? = null
    private var rescanLoop: Job? = null
    private val activeNonces = mutableMapOf<String, (String, DemoSwitchMessage.Here) -> Unit>()
    /** QUERY nonce -> Quest IP it was sent to. */
    private val queryNonces = mutableMapOf<String, String>()
    /** QUERY nonce -> reader waiting for that STATE ([fetchState]). */
    private val stateWaiters = mutableMapOf<String, CompletableDeferred<DemoSwitchMessage.State>>()
    /** PRESET_GET nonce -> (Quest IP it was sent to, waiting reader). */
    private val presetRequests = mutableMapOf<String, Pair<String, CompletableDeferred<DemoSwitchMessage.Preset>>>()
    /** HUB_SETTINGS_GET nonce -> (Quest IP it was sent to, waiting reader). */
    private val hubSettingsRequests = mutableMapOf<String, Pair<String, CompletableDeferred<DemoSwitchMessage.HubSettings>>>()
    /** DEMO_SETTINGS_GET nonce -> (Quest IP it was sent to, waiting reader). */
    private val demoSettingsRequests = mutableMapOf<String, Pair<String, CompletableDeferred<DemoSwitchMessage.DemoSettings>>>()
    private var demoSettingsJob: Job? = null
    private var hubReadJob: Job? = null
    private var hubSettingsJob: Job? = null
    /** Responders asked once for their STATE in this foreground session (device_model / editor for the list). */
    private val describedIps = mutableSetOf<String>()
    /** The selected HMD whose Hub-in-front period has already been read; null while the Hub is not in front. */
    private var hubFrontIp: String? = null
    private val pending = mutableMapOf<Long, PendingCommand>()
    private var nextLogId = 1L
    private val adbConnections = mutableMapOf<String, QuestAdb>()
    private var adbJob: Job? = null
    private var batteryJob: Job? = null
    private var keepaliveJob: Job? = null
    /** Makes the video output of a mirror session; null while there is none (Android: until the SurfaceView exists). */
    private var mirrorSinkFactory: (() -> VideoSink)? = platform.mirrorSinkFactory
    private var mirrorRetryJob: Job? = null
    private var mirrorSession: MirrorSession? = null
    private val timeFormat = SimpleDateFormat("HH:mm:ss", Locale.US)
    private val fileTimeFormat = SimpleDateFormat("yyyy-MM-dd HH:mm:ss", Locale.US)
    /** Hosts with Wi-Fi adb that turned out not to be a Quest. Memory only: DHCP may later give the IP to a Quest. */
    private val ignoredAdbHosts = mutableSetOf<String>()
    private var lastDiscovery = ""
    private var firstRoundsLogged = 0
    private var lastScan = ""
    /** A scan was asked for while one was running (e.g. Wi-Fi changed mid-scan): run once more right after it. */
    private var adbRescanRequested = false
    private var noticeClearJob: Job? = null
    private var lastUsbSuccessAtMs = 0L
    private var lastUsbSuccessIp: String? = null
    private var usbCloseJob: Job? = null
    /** The dialog was already brought up for the current peripheral-side connection (once per cable). */
    private var peripheralPrompted = false
    /** Hosts already tried for the remembered serial (key not trusted, another serial): not offered the key again. Memory only; "再探索" clears it. */
    private val followTriedHosts = mutableSetOf<String>()
    /** The selected Quest's last adb failure was an automatic connect ("接続待ち"): reconnect when its 5555 opens. */
    private var autoAdbFailedIp: String? = null
    /** HMD #n given to each serial in this run, so a headset that leaves and comes back keeps its number. */
    private val serialLabels = mutableMapOf<String, String>()
    /**
     * The selected HMD already diagnosed in its current period without a Demo Switch answer ([maybeDiagnosePort]): once
     * per period. A new period starts when it answers, on "再探索", a new selection, an adb connect or an adb start.
     */
    private var portDiagnosedIp: String? = null
    /** The known demo in front found by the last diagnosis (the target of the diagnosis area's buttons). */
    private var portFront: DemoApp? = null

    // ---- lifecycle ----------------------------------------------------------------------

    init {
        platform.network.start {
            scope.launch(Dispatchers.Main) {
                refreshWifiDiag()
                if (foreground) {
                    reopenSocket()
                    scanAdbHosts()
                }
            }
        }
        unwrittenPresets.addAll(UnwrittenPresets.decode(settings.unwrittenPresets))
    }

    private fun reopenSocket() {
        socket.close()
        try {
            socket.open()
        } catch (e: java.net.SocketException) {
            setNotice("UDP ソケットを開けません: ${e.message}", true)
        }
    }

    fun onForeground() {
        foreground = true
        firstRoundsLogged = 0
        reopenSocket()
        describedIps.clear()
        quests.indices.forEach { quests[it] = quests[it].copy(respondedLastRound = null, respondedPrevRound = null) }
        discoveryLoop?.cancel()
        discoveryLoop = scope.launch {
            while (isActive) {
                runDiscoveryRound()
                selectedQuest?.takeIf { it.respondedLastRound == true }?.let { queryState(it.ip) }
                delay(DISCOVERY_INTERVAL_MS)
            }
        }
        startBatteryPolling()
        startKeepalive()
        scanAdbHosts()
        // Rescan while the selected Quest has no adb: it may come back on a new IP or after waking.
        rescanLoop?.cancel()
        rescanLoop = scope.launch {
            while (isActive) {
                delay(ADB_RESCAN_INTERVAL_MS)
                if (selectedQuest?.adb != AdbState.CONNECTED) scanAdbHosts()
            }
        }
        if (selectedQuest?.adb == AdbState.DISCONNECTED) connectAdb(manual = false)
        updateMirror()
        // A phone left on the peripheral side never gets ATTACHED: watch the USB link while visible.
        startUsbWatch()
        onUsbLink(refreshUsbLink(), changed = false)
    }

    fun onBackground() {
        foreground = false
        discoveryLoop?.cancel()
        discoveryLoop = null
        rescanLoop?.cancel()
        rescanLoop = null
        batteryJob?.cancel()
        keepaliveJob?.cancel()
        socket.close()
        activeNonces.clear()
        stopMirror()
        stopUsbWatch()
    }

    /** The end of the app: Android's `onCleared`, or the desktop window closing. */
    fun close() {
        stopMirror()
        socket.close()
        adbConnections.values.forEach { it.close() }
        platform.network.stop()
        stopUsbWatch()
    }

    // ---- authentication / controller ----------------------------------------------------

    fun setSecret(secret: String) {
        if (secret.isEmpty()) return
        settings.setSecret(secret)
        refreshAuth()
    }

    fun clearSecret() {
        settings.clearSecret()
        refreshAuth()
    }

    fun setAllowUnsigned(allow: Boolean) {
        if (authConfig.hasSecret) return
        settings.setAllowUnsigned(allow)
        refreshAuth()
    }

    private fun refreshAuth() {
        authConfig = settings.authConfig
        authChosen = settings.authChosen
    }

    fun regenerateControllerId() {
        if (!settings.regenerateControllerId()) {
            setNotice("controller_id を保存できませんでした", true)
            return
        }
        controllerId = settings.controllerId
        pending.clear()
    }

    /** Reason Demo Switch buttons are disabled, or null when sending is possible. */
    val demoSwitchBlockReason: String?
        get() = when {
            !authConfig.canSend -> "認証が未設定です（設定で shared secret か「隔離 LAN で署名なし」を選択）"
            selectedQuest == null -> "Quest を一覧から選択してください"
            else -> null
        }

    // ---- Quest list ----------------------------------------------------------------------

    fun selectQuest(ip: String) {
        if (selectedIp == ip) return
        changeSelection(ip)
        setAdbMessage("")
        wifiAdbOff = false
        if (selectedQuest?.adb == AdbState.DISCONNECTED && foreground) connectAdb(manual = false)
        updateMirror()
        // A fresh STATE tells whether the Hub is in front (then its presets are read).
        if (foreground) queryState(ip)
    }

    /** Points the selection at [ip] (null: none) and remembers it for the next launch by serial, else IP. */
    private fun changeSelection(ip: String?) {
        stopMirror()
        selectedIp = ip
        mirrorVideoSize = null
        if (ip != null) settings.rememberSelection(quests.firstOrNull { it.ip == ip }?.serial ?: "", ip)
        hubReadJob?.cancel()
        hubSettingsJob?.cancel()
        hubPresetStatus = ""
        hubSettingsStatus = ""
        deviceAddressStatus = null
        demoInputStatus = null
        hubFrontIp = null
        resetPortDiagnosis(force = true)
        followHubFront()
    }

    /** Added by hand: listed like a found one, and dropped the same way once it is not seen. */
    fun addQuest(ip: String, label: String): Boolean {
        val trimmed = ip.trim()
        if (!DemoSwitchProtocol.isUnicastIpv4(trimmed)) return false
        if (quests.any { it.ip == trimmed }) return true
        quests.add(QuestState(trimmed, label.ifBlank { nextLabel() }))
        selectRememberedIfSeen()
        return true
    }

    fun renameQuest(ip: String, label: String) {
        updateQuest(ip) { it.copy(label = label) }
        quests.firstOrNull { it.ip == ip }?.serial?.takeIf { it.isNotEmpty() }?.let { serialLabels[it] = label }
    }

    /** Removed by the user: if it was selected, it is not selected again on the next launch either. */
    fun removeQuest(ip: String) {
        if (selectedIp == ip) settings.forgetSelection()
        dropQuest(ip)
    }

    /** Takes [ip] off the list (and the selection, if it was selected); the remembered selection stays. */
    private fun dropQuest(ip: String) {
        if (selectedIp == ip) {
            changeSelection(null)
            updateMirror()
        }
        adbConnections.remove(ip)?.close()
        quests.removeAll { it.ip == ip }
    }

    /** Drops every entry that is no longer seen ([QuestVisibility.isVisible]), the selected one included. */
    private fun pruneUnseen() {
        quests.filter { !QuestVisibility.isVisible(it) }.forEach {
            fileLog("${it.label} ${it.ip} が見えなくなったため一覧から外しました")
            dropQuest(it.ip)
        }
    }

    /** Nothing selected and the Quest chosen last time is listed: select it. */
    private fun selectRememberedIfSeen() {
        if (selectedIp != null) return
        val serial = settings.rememberedSerial
        val ip = settings.rememberedIp
        quests.firstOrNull { QuestVisibility.matchesRemembered(it, serial, ip) }?.let { selectQuest(it.ip) }
    }

    private fun updateQuest(ip: String, block: (QuestState) -> QuestState) {
        val i = quests.indexOfFirst { it.ip == ip }
        if (i >= 0) quests[i] = block(quests[i])
    }

    private fun unconfirmedLabel(ip: String) = QuestVisibility.unconfirmedLabel(ip)

    /**
     * "HMD #n" with the smallest n neither listed nor held by a known serial in this run ("Quest n" would read like a
     * model name).
     */
    private fun nextLabel(): String {
        val used = (quests.map { it.label } + serialLabels.values)
            .mapNotNull { Regex("^HMD #(\\d+)$").find(it)?.groupValues?.get(1)?.toInt() }.toSet()
        return "HMD #" + generateSequence(1) { it + 1 }.first { it !in used }
    }

    /** A new foreground demo starts with its own haptics state, so the remembered one no longer applies. */
    private fun withForegroundDemo(quest: QuestState, demoId: String): QuestState =
        quest.copy(lastDemoId = demoId, lastSeenAtMs = System.currentTimeMillis(),
            hapticsOn = if (demoId == quest.lastDemoId) quest.hapticsOn else null,
            remoteState = quest.remoteState?.takeIf { it.currentDemoId == demoId })

    /**
     * adb identified [ip] as a Quest with [serial] ("" when unreadable). It gets the HMD #n this serial had earlier in
     * this run (an unconfirmed entry gets a new number); an entry of the same headset still listed on an older IP is
     * dropped and its selection moves to [ip]. The remembered selection switches from IP to serial, and the remembered
     * headset is selected when nothing is.
     */
    private fun adoptSerial(ip: String, serial: String) {
        val entry = quests.firstOrNull { it.ip == ip } ?: return
        val stale = if (serial.isEmpty()) null else quests.firstOrNull { it.serial == serial && it.ip != ip }
        val label = serialLabels[serial].takeIf { serial.isNotEmpty() }
            ?: if (QuestVisibility.isAutoLabel(entry.label, ip, entry.deviceModel)) nextLabel() else entry.label
        updateQuest(ip) { it.copy(serial = serial, label = label) }
        if (serial.isNotEmpty()) serialLabels[serial] = label
        if (stale != null) {
            val wasSelected = selectedIp == stale.ip
            dropQuest(stale.ip)
            if (wasSelected) changeSelection(ip)
            addLog(label, "IP が変わったため ${stale.ip} → $ip に更新しました", null, LogState.INFO)
        }
        if (selectedIp == ip) settings.rememberSelection(serial, ip) else selectRememberedIfSeen()
    }

    // ---- discovery -------------------------------------------------------------------------

    fun rediscover() {
        followTriedHosts.clear()
        resetPortDiagnosis()
        scope.launch { runDiscoveryRound() }
        scanAdbHosts()
    }

    /**
     * Lists hosts with Wi-Fi adb open, so a Quest on its home screen (no Demo Switch receiver to
     * answer DISCOVER) can still be selected for "Hub を開く" and the mirror. TCP connect only.
     */
    private fun scanAdbHosts() {
        if (scanningAdb) {
            adbRescanRequested = true
            return
        }
        scanningAdb = true
        scope.launch {
            try {
                // Without Wi-Fi there is no subnet to scan (never the mobile network).
                val local = refreshWifiDiag() ?: return@launch
                val hosts = AdbPortScanner.subnetHosts(local.address.address, local.prefixLength)
                val found = AdbPortScanner.scan(hosts).toMutableSet()
                // A listed Quest that looked closed gets a slower second try (just woken, busy Wi-Fi).
                val listed = quests.filter { it.ip !in found && it.ip in hosts }.map { it.ip }
                if (listed.isNotEmpty()) found += AdbPortScanner.scan(listed, AdbPortScanner.SAVED_RETRY_TIMEOUT_MS)
                val open = found.filter { it !in ignoredAdbHosts }.toSet()
                lastScan = "5555 走査 ${timeFormat.format(Date())} ${open.size} 台"
                updateDiscoveryDiag()
                logFirstRounds(lastScan)
                // Port 5555 alone does not prove a Quest (a phone left in `adb tcpip` answers too): such a host is
                // shown as unconfirmed until adb reports its model.
                open.filter { ip -> quests.none { it.ip == ip } }.forEach { ip ->
                    quests.add(QuestState(ip, unconfirmedLabel(ip)))
                }
                val wasOpen = selectedQuest?.adbPortOpen
                quests.indices.forEach { quests[it] = quests[it].copy(adbPortOpen = quests[it].ip in open) }
                pruneUnseen()
                selectRememberedIfSeen()
                findRememberedQuest(open)
                // "接続待ち" after an automatic failure: connect again once the selected Quest's 5555 opens (woke up, back on Wi-Fi).
                val target = selectedQuest
                if (foreground && target != null && target.ip == autoAdbFailedIp && target.ip in open && wasOpen != true &&
                    target.adb == AdbState.DISCONNECTED) connectAdb(manual = false)
            } finally {
                scanningAdb = false
                if (adbRescanRequested) {
                    adbRescanRequested = false
                    scanAdbHosts()
                }
            }
        }
    }

    /**
     * Broadcast (Wi-Fi only) + unicast to known Quests, 700 ms window. Broadcast and unicast use their own
     * nonce so the diagnostics can tell which path was answered.
     */
    private suspend fun runDiscoveryRound() {
        val config = authConfig
        if (!config.canSend || !socket.isOpen || discovering) return
        discovering = true
        // The last result becomes the previous one before this round (an answer during the window sets the last at once).
        quests.indices.forEach { quests[it] = quests[it].copy(respondedPrevRound = quests[it].respondedLastRound) }
        val broadcastNonce = DemoSwitchProtocol.newNonce()
        val unicastNonce = DemoSwitchProtocol.newNonce()
        // finally: a cancel during the window (onBackground) must not leave `discovering` stuck.
        try {
            val responders = mutableSetOf<String>()
            val broadcastResponders = mutableSetOf<String>()
            activeNonces[broadcastNonce] = { source, here ->
                responders += source
                broadcastResponders += source
                onHere(source, here)
            }
            activeNonces[unicastNonce] = { source, here ->
                responders += source
                onHere(source, here)
            }
            var sent = 0
            var failed = 0
            val local = refreshWifiDiag()
            if (local != null) {
                val broadcast = DemoSwitchSocket.subnetBroadcast(local.address.address, local.prefixLength) ?: DemoSwitchSocket.LIMITED_BROADCAST
                if (socket.send(broadcast, DemoSwitchProtocol.buildDiscover(controllerId, broadcastNonce, config))) sent++ else failed++
            }
            val unicast = DemoSwitchProtocol.buildDiscover(controllerId, unicastNonce, config)
            quests.map { it.ip }.forEach { if (socket.send(it, unicast)) sent++ else failed++ }
            delay(DISCOVERY_WINDOW_MS)
            lastDiscovery = "探索 ${timeFormat.format(Date())} 送信 $sent" + (if (failed > 0) "（失敗 $failed）" else "") +
                "・応答 ${responders.size}（bcast ${broadcastResponders.size}）"
            updateDiscoveryDiag()
            logFirstRounds(lastDiscovery)
            quests.indices.forEach {
                val q = quests[it]
                // No answer in two rounds in a row: whatever was in front before is no longer known (home screen, asleep,
                // other app). One missed round (a HERE later than the window, or lost) keeps it: forgetting it there made
                // the Hub read as "not running" for a whole round although it was in front.
                quests[it] = when {
                    q.ip in responders -> q.copy(respondedLastRound = true)
                    q.respondedPrevRound == false -> q.copy(respondedLastRound = false, lastDemoId = "", remoteState = null)
                    else -> q.copy(respondedLastRound = false)
                }
            }
            pruneUnseen()
            selectRememberedIfSeen()
            followHubFront()
            // No answer in two rounds in a row from the selected HMD: find out why when a known demo is in front (adb).
            selectedQuest?.takeIf { it.respondedLastRound == false && it.respondedPrevRound == false }?.let { maybeDiagnosePort(it.ip) }
        } finally {
            activeNonces.remove(broadcastNonce)
            activeNonces.remove(unicastNonce)
            discovering = false
        }
    }

    /** The log file shows that discovery runs: the first discovery round and 5555 scan after each start. */
    private fun logFirstRounds(line: String) {
        if (firstRoundsLogged < 2) {
            firstRoundsLogged++
            fileLog(line)
        }
    }

    private fun updateDiscoveryDiag() {
        discoveryDiag = "${lastDiscovery.ifEmpty { "探索 --:--:--" }}　／ ${lastScan.ifEmpty { "5555 走査 --:--:--" }}"
    }

    /** Refreshes diagnostics line 1 and returns the phone's Wi-Fi IPv4 (null without Wi-Fi). */
    private suspend fun refreshWifiDiag(): LocalIpv4? {
        val (local, gateway) = withContext(Dispatchers.IO) {
            platform.network.localIpv4() to platform.network.gatewayIpv4()
        }
        wifiDiag = if (local == null) platform.networkMissingText
        else "${platform.networkLabel} ${local.address.hostAddress}/${local.prefixLength}" + (gateway?.let { "（GW $it）" } ?: "")
        return local
    }

    private fun onHere(source: String, here: DemoSwitchMessage.Here) {
        if (quests.none { it.ip == source }) {
            // A Demo Switch answer alone does not prove a headset (a PC running a demo in the Unity editor answers
            // too): it stays "未確認" until adb reports a Quest model.
            quests.add(QuestState(source, unconfirmedLabel(source), addedAtMs = platform.monotonicMs()))
        }
        updateQuest(source) { withForegroundDemo(it, here.currentDemoId).copy(respondedLastRound = true) }
        if (source == selectedIp) onSelectedAnswered()
        // Once per responder: its STATE tells the device model and whether it is an editor (the selected one is asked anyway).
        if (describedIps.add(source)) queryState(source)
    }

    /**
     * Nothing is selected and the Quest chosen last time is known by serial (it may be back on a new IP from DHCP):
     * try the unidentified hosts with Wi-Fi adb open and select the one with that serial. A headset that already
     * trusts this phone answers at once; others time out quickly and are left alone (not tried again until "再探索").
     */
    private suspend fun findRememberedQuest(open: Set<String>) {
        val serial = settings.rememberedSerial
        if (selectedIp != null || serial.isEmpty()) return
        val keys = withContext(Dispatchers.IO) { keyPair }
        for (ip in open) {
            val entry = quests.firstOrNull { it.ip == ip }
            if (entry != null && (entry.serial.isNotEmpty() || entry.adb != AdbState.DISCONNECTED)) continue
            // Once per host: the periodic rescan must not show another headset's USB debugging dialog every 30 s.
            if (!followTriedHosts.add(ip)) continue
            val adb = QuestAdb(ip, keys)
            if (adb.connect(onAuthWaiting = {}, authWaitMs = FOLLOW_AUTH_WAIT_MS) != AdbConnectResult.Connected) continue
            val found = runCatching { adb.shell("getprop ro.serialno").output.trim() }.getOrDefault("")
            // Also give up when the host left the list during the connect.
            if (found != serial || quests.none { it.ip == ip }) { adb.close(); continue }
            adbConnections.remove(ip)?.close()
            adbConnections[ip] = adb
            updateQuest(ip) { it.copy(adb = AdbState.CONNECTED) }
            adoptSerial(ip, found)
            setAdbMessage("")
            refreshAdbInfo(ip)
            updateMirror()
            return
        }
    }

    // ---- receive -----------------------------------------------------------------------------

    private fun onPayload(source: String, payload: ByteArray) {
        val message = DemoSwitchProtocol.parse(payload) ?: return
        val config = authConfig
        when (message) {
            is DemoSwitchMessage.Here -> {
                if (!DemoSwitchProtocol.acceptHere(message, source, controllerId, activeNonces.keys, config)) return
                activeNonces[message.nonce]?.invoke(source, message)
            }
            is DemoSwitchMessage.State -> {
                if (!DemoSwitchProtocol.acceptState(message, source, controllerId, { queryNonces[it] }, config)) return
                queryNonces.remove(message.nonce)
                updateQuest(source) { q ->
                    // An automatic label follows the reported model ("Quest 3 · .37"); adb / user labels stay.
                    val label = if (message.deviceModel != null && QuestVisibility.isAutoLabel(q.label, q.ip, q.deviceModel)) {
                        QuestVisibility.modelLabel(message.deviceModel, q.ip)
                    } else q.label
                    withForegroundDemo(q, message.currentDemoId).copy(
                        remoteState = message, hapticsOn = message.hapticsOn, label = label,
                        deviceModel = message.deviceModel ?: q.deviceModel, editor = message.editor ?: q.editor,
                    )
                }
                if (source == selectedIp) onSelectedAnswered()
                followHubFront()
                stateWaiters.remove(message.nonce)?.complete(message)
            }
            is DemoSwitchMessage.Preset -> {
                if (!DemoSwitchProtocol.acceptPreset(message, source, controllerId, { presetRequests[it]?.first }, config)) return
                presetRequests.remove(message.nonce)?.second?.complete(message)
            }
            is DemoSwitchMessage.HubSettings -> {
                if (!DemoSwitchProtocol.acceptHubSettings(message, source, controllerId, { hubSettingsRequests[it]?.first }, config)) return
                hubSettingsRequests.remove(message.nonce)?.second?.complete(message)
            }
            is DemoSwitchMessage.DemoSettings -> {
                if (!DemoSwitchProtocol.acceptDemoSettings(message, source, controllerId, { demoSettingsRequests[it]?.first }, config)) return
                demoSettingsRequests.remove(message.nonce)?.second?.complete(message)
            }
            is DemoSwitchMessage.Status -> {
                val ok = DemoSwitchProtocol.acceptStatus(message, source, controllerId, { seq, demoId ->
                    pending[seq]?.takeIf { it.demoId == demoId }?.ip
                }, config)
                if (ok) onStatus(message)
            }
            else -> Unit // controllers ignore commands / discovery requests
        }
    }

    private fun onStatus(status: DemoSwitchMessage.Status) {
        val command = pending[status.seq] ?: return
        if (command.terminal) return
        when (status.type) {
            "ACK" -> {
                updateLog(command.logId) { it.copy(state = LogState.ACK) }
                command.listener?.invoke(LogState.ACK, "")
            }
            "READY" -> {
                command.terminal = true
                updateLog(command.logId) { it.copy(state = LogState.READY) }
                queryState(command.ip)
                updateQuest(command.ip) {
                    val q = withForegroundDemo(it, status.currentDemoId)
                    when (command.action) {
                        "haptics_on" -> q.copy(hapticsOn = true)
                        "haptics_off" -> q.copy(hapticsOn = false)
                        else -> q
                    }
                }
                followHubFront()
                // On the Hub, hand_style_* changes the Hub-wide setting: the settings shown are stale.
                if (command.action.startsWith("hand_style_") && status.demoId == DemoCatalog.HUB_ID &&
                    command.ip == selectedIp && hubSettings.containsKey(command.ip)) readHubSettings()
                command.listener?.invoke(LogState.READY, "")
            }
            "FAILED" -> {
                command.terminal = true
                val notForeground = status.message == DemoSwitchProtocol.NOT_IN_FOREGROUND_MESSAGE
                val hubWrite = command.action in HUB_COMMAND_ACTIONS
                val detail = when {
                    command.action == ACTION_DEMO_SETTINGS_SET -> HubPresets.demoSettingsFailureText(status.code, status.message, hubSettings[command.ip]?.demos)
                    hubWrite -> HubPresets.failureText(status.code, status.message, hubSettings[command.ip]?.demos)
                    notForeground -> NOT_FOREGROUND_TEXT
                    status.message.isEmpty() -> status.code
                    else -> "${status.code}: ${status.message}"
                }
                updateLog(command.logId) { it.copy(state = LogState.FAILED, detail = detail) }
                // Refresh the "非前面" display (and the Hub's screen: its manage screen refuses writes).
                if (notForeground || (hubWrite && status.code == "not_allowed")) queryState(command.ip)
                command.listener?.invoke(LogState.FAILED, detail)
            }
        }
    }

    /** Asks [ip] for its state (QUERY -> STATE). Receivers without QUERY simply do not answer. */
    private fun queryState(ip: String) {
        val config = authConfig
        if (!config.canSend || !socket.isOpen) return
        val nonce = DemoSwitchProtocol.newNonce()
        queryNonces[nonce] = ip
        scope.launch {
            socket.send(ip, DemoSwitchProtocol.buildQuery(controllerId, nonce, config))
            delay(QUERY_TIMEOUT_MS)
            queryNonces.remove(nonce)
        }
    }

    /** Asks the selected HMD for a fresh STATE now (opening the Hub settings or an import), so its reasons are current. */
    fun refreshHubState() {
        val ip = selectedIp ?: return
        if (!foreground) return
        scope.launch { fetchState(ip) }
    }

    /**
     * QUERY to [ip], up to [STATE_ATTEMPTS] times, waiting [STATE_WAIT_MS] each; the STATE is applied to the list like
     * any other. Null when none came.
     */
    private suspend fun fetchState(ip: String): DemoSwitchMessage.State? {
        repeat(STATE_ATTEMPTS) {
            val config = authConfig
            if (!config.canSend || !socket.isOpen) return null
            val nonce = DemoSwitchProtocol.newNonce()
            val result = CompletableDeferred<DemoSwitchMessage.State>()
            queryNonces[nonce] = ip
            stateWaiters[nonce] = result
            try {
                if (!socket.send(ip, DemoSwitchProtocol.buildQuery(controllerId, nonce, config))) return null
                withTimeoutOrNull(STATE_WAIT_MS) { result.await() }?.let { return it }
            } finally {
                queryNonces.remove(nonce)
                stateWaiters.remove(nonce)
            }
        }
        return null
    }

    /**
     * Right before a Hub write or start: a fresh STATE of [quest] (not the one cached from the last discovery round),
     * and without one a DISCOVER, each tried several times. Null when the Hub is in front and takes it; otherwise the
     * reason (the Hub does not answer / another demo is in front / the Hub answers DISCOVER but not QUERY / not in
     * front / manage screen open).
     */
    private suspend fun checkHubFront(quest: QuestState): String? {
        val state = fetchState(quest.ip)
        if (state != null) return HubPresets.hubFrontProblem(state, state.currentDemoId, hubSettings[quest.ip]?.demos)
        var current: String? = null
        for (attempt in 1..PROBE_ATTEMPTS) {
            current = probeForegroundDemo(quest.ip, authConfig)
            if (current != null) break
        }
        fileLog("Hub の確認: ${quest.ip} から STATE なし、HERE ${current ?: "なし"}")
        if (current == null) maybeDiagnosePort(quest.ip)
        return HubPresets.hubFrontProblem(null, current ?: "", hubSettings[quest.ip]?.demos)
    }

    // ---- send ----------------------------------------------------------------------------------

    fun sendSwitch(demoId: String) {
        val quest = selectedQuest ?: return
        val config = authConfig
        if (!config.canSend) return
        val content = "切替 → ${DemoCatalog.labelFor(demoId)}"
        if (refusedNotForeground(quest.ip, quest.label, content)) return
        scope.launch {
            val seq = reserveSeq() ?: return@launch
            val payload = DemoSwitchProtocol.buildSwitch(controllerId, seq, demoId, config)
            send(quest, seq, demoId, content, payload, SWITCH_TIMEOUT_MS, "")
        }
    }

    /**
     * Confirms the foreground demo with a unicast DISCOVER first (spec), then sends CONTROL to it. [listener] receives
     * the result as the log shows it, also when the CONTROL is not sent.
     */
    fun sendControl(control: ControlAction, listener: ((LogState, String) -> Unit)? = null) {
        val quest = selectedQuest ?: return
        val config = authConfig
        if (!config.canSend) return
        scope.launch {
            val refused = { reason: String ->
                addLog(quest.label, control.label, null, LogState.ERROR, reason)
                listener?.invoke(LogState.ERROR, reason)
            }
            val current = probeForegroundDemo(quest.ip, config)
            if (current == null) {
                refused("応答なし（デモが起動していない／スリープ／届いていない）")
                maybeDiagnosePort(quest.ip)
                return@launch
            }
            // A demo answers DISCOVER even when it is not in the foreground, but then refuses CONTROL.
            if (refusedNotForeground(quest.ip, quest.label, control.label)) {
                listener?.invoke(LogState.ERROR, NOT_FOREGROUND_TEXT)
                return@launch
            }
            if (control.demoId != null && current != control.demoId) {
                refused("前面アプリが ${DemoCatalog.labelFor(control.demoId)} ではありません（${DemoCatalog.labelFor(current)}）")
                return@launch
            }
            val seq = reserveSeq()
            if (seq == null) {
                listener?.invoke(LogState.ERROR, "sequence を確保できなかったため送信を中止しました")
                return@launch
            }
            val payload = DemoSwitchProtocol.buildControl(controllerId, seq, current, control.action, control.sceneId, config)
            val timeout = if (control.action in ControlCatalog.LAUNCHING_ACTIONS) SWITCH_TIMEOUT_MS else CONTROL_TIMEOUT_MS
            send(quest, seq, current, "${control.label}（${DemoCatalog.labelFor(current)}）", payload, timeout, control.action, listener)
        }
    }

    /** Clears the Hub settings screen's last 触覚テスト result (opening the screen). */
    fun clearHubHapticsTestStatus() {
        hubHapticsTestStatus = null
    }

    /**
     * The Hub settings screen's 触覚テスト: CONTROL `haptics_test` to the selected HMD's Hub (it plays 100 Hz for 1 s to its
     * Hapbeat address). The result shows on that screen and in the log; no confirmation (a staff operation).
     */
    fun sendHubHapticsTest() {
        if (selectedQuest == null || !authConfig.canSend) return
        hubHapticsTestStatus = "送信中…" to LogState.SENT
        sendControl(ControlCatalog.hubHapticsTest) { state, detail ->
            hubHapticsTestStatus = when (state) {
                LogState.ACK -> "Hub が受け付けました…" to state
                LogState.READY -> "Hub が触覚を送りました（100 Hz・1 秒、この HMD の宛先へ）" to state
                else -> detail to state
            }
        }
    }

    /**
     * The last STATE from [ip] says its demo is not in the foreground (menu, pause, boundary setup), where
     * SWITCH / CONTROL are refused: logs why instead of sending, and asks for a fresh STATE.
     */
    private fun refusedNotForeground(ip: String, label: String, content: String): Boolean {
        if (quests.firstOrNull { it.ip == ip }?.remoteState?.foreground != false) return false
        addLog(label, content, null, LogState.ERROR, NOT_FOREGROUND_TEXT)
        queryState(ip)
        return true
    }

    private suspend fun probeForegroundDemo(ip: String, config: AuthConfig): String? {
        if (!socket.isOpen) return null
        val nonce = DemoSwitchProtocol.newNonce()
        val result = CompletableDeferred<String>()
        activeNonces[nonce] = { source, here ->
            if (source == ip) {
                onHere(source, here)
                result.complete(here.currentDemoId)
            }
        }
        try {
            if (!socket.send(ip, DemoSwitchProtocol.buildDiscover(controllerId, nonce, config))) return null
            return withTimeoutOrNull(DISCOVERY_WINDOW_MS) { result.await() }
        } finally {
            activeNonces.remove(nonce)
        }
    }

    private suspend fun reserveSeq(): Long? {
        return when (val r = withContext(Dispatchers.IO) { reserver.reserve() }) {
            is SequenceReservation.Reserved -> r.seq
            SequenceReservation.Exhausted -> { setNotice("sequence が上限に達しました。設定で ID を作り直してください", true); null }
            SequenceReservation.PersistFailed -> { setNotice("sequence を保存できなかったため送信を中止しました", true); null }
        }
    }

    private suspend fun send(
        quest: QuestState, seq: Long, demoId: String, content: String, payload: String, timeoutMs: Long, action: String,
        listener: ((LogState, String) -> Unit)? = null,
    ) {
        val logId = addLog(quest.label, content, seq, LogState.SENT)
        val command = PendingCommand(seq, demoId, quest.ip, logId, action, listener = listener)
        pending[seq] = command
        if (!socket.send(quest.ip, payload)) {
            pending.remove(seq)
            updateLog(logId) { it.copy(state = LogState.ERROR, detail = "UDP 送信に失敗しました") }
            listener?.invoke(LogState.ERROR, "UDP 送信に失敗しました")
            return
        }
        scope.launch {
            delay(timeoutMs)
            if (!command.terminal) {
                command.terminal = true
                updateLog(logId) { it.copy(state = LogState.NO_RESPONSE, detail = "応答なし") }
                listener?.invoke(LogState.NO_RESPONSE, "応答なし")
            }
            pending.remove(seq)
        }
    }

    // ---- log -----------------------------------------------------------------------------------

    private fun addLog(target: String, content: String, seq: Long?, state: LogState, detail: String = ""): Long {
        val id = nextLogId++
        val entry = LogEntry(id, timeFormat.format(Date()), target, content, seq, state, detail)
        logs.add(0, entry)
        while (logs.size > MAX_LOGS) logs.removeAt(logs.lastIndex)
        fileLog(logLine(entry))
        return id
    }

    private fun updateLog(id: Long, block: (LogEntry) -> LogEntry) {
        val i = logs.indexOfFirst { it.id == id }
        if (i >= 0) {
            logs[i] = block(logs[i])
            fileLog(logLine(logs[i]))
        }
    }

    private fun logLine(entry: LogEntry): String =
        "[${entry.state}] ${entry.target} ${entry.content}${entry.seq?.let { " #$it" } ?: ""}${if (entry.detail.isEmpty()) "" else " / ${entry.detail}"}"

    /** One line to filesDir/remote-log.txt only (diagnostic steps that would crowd the on-screen log). */
    private fun fileLog(line: String) {
        logFile.append("${fileTimeFormat.format(Date())} $line")
    }

    fun copyLog() {
        scope.launch {
            val text = withContext(Dispatchers.IO) { logFile.read() }
            platform.copyToClipboard("Demo Remote log", text)
            logToolStatus = "コピーしました（${text.lines().count { it.isNotEmpty() }} 行）"
        }
    }

    fun clearLog() {
        logFile.clear()
        logs.clear()
        logToolStatus = "ログを消去しました"
    }

    /** The notice clears itself after [NOTICE_CLEAR_MS] so an old message does not stay on screen; the file log keeps it. */
    private fun setNotice(text: String, error: Boolean) {
        notice = text to error
        noticeClearJob?.cancel()
        if (text.isEmpty()) return
        fileLog("通知: $text")
        noticeClearJob = scope.launch {
            delay(NOTICE_CLEAR_MS)
            notice = "" to false
        }
    }

    // ---- adb -------------------------------------------------------------------------------------

    /**
     * [manual] false: the automatic connect on open / select / reconnect, whose failure reads as gray "waiting" and which
     * never brings up the "Quest may be asleep" dialog.
     */
    fun connectAdb(manual: Boolean = true) {
        val ip = selectedIp ?: return
        adbJob?.cancel()
        adbJob = scope.launch {
            handleAdbResult(ip, connectWithRetry(ip, retryPortClosed = false, sleepHint = manual).result, manual)
        }
    }

    /**
     * Wi-Fi adb connect to [ip] that rides out a Quest whose Wi-Fi is in power save: wakes it with a few UDP packets before
     * every try and retries "no answer" with growing gaps for about 30 s ([AdbRetryPolicy]). PortClosed ends it at once
     * unless [retryPortClosed] (right after `adb tcpip`). [sleepHint]: a user-started connect, which brings up the
     * "Quest may be asleep" dialog once when tries get no answer; it closes when this connect ends. [firstDelayMs] is
     * waited before the first try. The tries go to the file log as one summary line. Leaves the state CONNECTING for the
     * caller (DISCONNECTED on cancel).
     */
    private suspend fun connectWithRetry(ip: String, retryPortClosed: Boolean, sleepHint: Boolean, firstDelayMs: Long = 0): RetriedConnect {
        val results = mutableListOf<AdbConnectResult>()
        var unanswered = 0
        var hinted = false
        updateQuest(ip) { it.copy(adb = AdbState.CONNECTING) }
        try {
            if (firstDelayMs > 0) delay(firstDelayMs)
            val startedAt = platform.monotonicMs()
            return coroutineScope {
                // Elapsed seconds so a slow connect reads as progress, not a hang.
                val ticker = launch {
                    while (isActive) {
                        val s = (platform.monotonicMs() - startedAt) / 1000
                        if (ip == selectedIp && quests.firstOrNull { it.ip == ip }?.adb == AdbState.CONNECTING) {
                            setAdbMessage(AdbRetryPolicy.connectingText(s, sleepSuspect = unanswered > 0))
                        }
                        delay(1_000)
                    }
                }
                try {
                    while (true) {
                        wakeQuest(ip)
                        val result = attemptAdb(ip)
                        results += result
                        if (result == AdbConnectResult.HostUnreachable) unanswered++
                        if (sleepHint && !hinted && AdbRetryPolicy.showSleepHint(unanswered)) {
                            hinted = true
                            sleepHintIp = ip
                        }
                        val elapsed = platform.monotonicMs() - startedAt
                        val wait = AdbRetryPolicy.nextDelayMs(results.size, elapsed, result, retryPortClosed) ?: break
                        delay(wait)
                    }
                    val seconds = (platform.monotonicMs() - startedAt) / 1000
                    fileLog("Wi-Fi adb $ip: ${results.joinToString(", ")}（${results.size} 回・$seconds 秒）")
                    RetriedConnect(results.last(), answered = unanswered < results.size)
                } finally {
                    ticker.cancel()
                }
            }
        } catch (e: kotlinx.coroutines.CancellationException) {
            updateQuest(ip) { it.copy(adb = AdbState.DISCONNECTED) }
            if (ip == selectedIp) setAdbMessage("adb 接続を中止しました")
            throw e
        } finally {
            if (sleepHintIp == ip) sleepHintIp = null
        }
    }

    /** One Wi-Fi adb connect to [ip]; leaves the state CONNECTING (or AUTH_WAIT) for the caller. */
    private suspend fun attemptAdb(ip: String): AdbConnectResult {
        val keys = withContext(Dispatchers.IO) { keyPair } // first use generates RSA-2048
        val adb = adbConnections.getOrPut(ip) { QuestAdb(ip, keys) }
        updateQuest(ip) { it.copy(adb = AdbState.CONNECTING) }
        return adb.connect(onAuthWaiting = {
            // Called on this coroutine (main thread), so a later cancel cannot be overtaken by it.
            updateQuest(ip) { it.copy(adb = AdbState.AUTH_WAIT) }
            if (ip == selectedIp) setAdbMessage("ヘッドセット内で「このコンピューターから常に許可」にチェックして許可してください（最大 30 秒）")
        })
    }

    /** A few UDP packets to [ip] before an adb connect, so a Quest with its Wi-Fi in power save answers ([QuestWake]). */
    private suspend fun wakeQuest(ip: String) {
        val payload = wakePayload() ?: return
        QuestWake.wake(ip, payload)
    }

    /**
     * A unicast DISCOVER for [QuestWake] (sent from its own socket, so an answer is never read); null while Demo Switch
     * authentication is not set up, when nothing is sent.
     */
    private fun wakePayload(): ByteArray? {
        val config = authConfig
        if (!config.canSend) return null
        return DemoSwitchProtocol.buildDiscover(controllerId, DemoSwitchProtocol.newNonce(), config).toByteArray(Charsets.UTF_8)
    }

    /** "閉じる" on the "Quest may be asleep" dialog; the connect keeps trying. */
    fun dismissSleepHint() {
        sleepHintIp = null
    }

    private suspend fun handleAdbResult(ip: String, result: AdbConnectResult, manual: Boolean) {
        val label = quests.firstOrNull { it.ip == ip }?.label ?: ip
        if (ip == selectedIp) {
            when (result) {
                AdbConnectResult.PortClosed -> wifiAdbOff = true
                AdbConnectResult.HostUnreachable -> Unit // says nothing about Wi-Fi adb itself
                else -> wifiAdbOff = false
            }
        }
        if (result != AdbConnectResult.Connected) {
            addLog(label, "adb 接続 $ip${if (manual) "" else "（自動）"}", null, if (manual) LogState.ERROR else LogState.INFO, result.toString())
        }
        when (result) {
            AdbConnectResult.Connected -> {
                if (autoAdbFailedIp == ip) autoAdbFailedIp = null
                if (ip == selectedIp) resetPortDiagnosis()
                updateQuest(ip) { it.copy(adb = AdbState.CONNECTED) }
                setAdbMessage("")
                refreshAdbInfo(ip)
                updateMirror()
            }
            // Short enough for the three-line area beside the button; README has the details.
            AdbConnectResult.PortClosed -> adbFailed(ip, manual,
                "Quest の Wi-Fi adb が切れています（再起動後など）。USB ケーブルでつなぐと戻ります")
            AdbConnectResult.HostUnreachable -> adbFailed(ip, manual,
                "Quest（$ip）に届きません（スリープ／別の Wi-Fi／端末間通信の遮断）")
            AdbConnectResult.AuthTimeout -> adbFailed(ip, manual, "adb の許可が得られませんでした。ヘッドセット内の許可ダイアログを確認して再接続してください")
            AdbConnectResult.Rejected -> adbFailed(ip, manual, "adb の接続が拒否されました。ヘッドセット内で許可してから再接続してください")
            is AdbConnectResult.Failed -> adbFailed(ip, manual, "adb 接続に失敗しました（${result.reason}）")
        }
    }

    fun cancelAdbConnect() {
        adbJob?.cancel()
    }

    /** Manual failures are red; automatic ones read as gray "waiting" with the same guidance. */
    private fun adbFailed(ip: String, manual: Boolean, message: String) {
        updateQuest(ip) { it.copy(adb = AdbState.DISCONNECTED) }
        if (ip == selectedIp) {
            autoAdbFailedIp = if (manual) null else ip
            setAdbMessage(if (manual) message else "接続待ち: $message", error = manual)
        }
    }

    private fun setAdbMessage(text: String, error: Boolean = false) {
        adbMessage = text
        adbMessageError = error
    }

    private fun adbLost(ip: String) {
        // Already handled: another shell on the same connection failed too, or a connect has replaced it.
        if (quests.firstOrNull { it.ip == ip }?.adb != AdbState.CONNECTED) return
        adbConnections[ip]?.close()
        updateQuest(ip) { it.copy(adb = AdbState.DISCONNECTED, battery = null, boundary = BoundaryState.UNKNOWN, address = null) }
        if (ip == selectedIp) {
            stopMirror()
            setAdbMessage("adb 接続が切れました。再接続しています…")
            if (foreground) reconnectAfterLoss(ip)
        }
    }

    /**
     * Reconnects the lost connection to the selected [ip]: the first round always runs; while the tries get no answer and
     * Demo Switch still sees the headset (it answered one of the last two discovery rounds), further rounds follow with
     * growing gaps ([AdbRetryPolicy.reconnectDelayMs]). Logged on screen once at the start and once at the end; no dialog.
     */
    private fun reconnectAfterLoss(ip: String) {
        adbJob?.cancel()
        val label = quests.firstOrNull { it.ip == ip }?.label ?: ip
        addLog(label, "adb 切断 $ip", null, LogState.INFO, "自動で再接続します")
        adbJob = scope.launch {
            var round = 0
            var result: AdbConnectResult = AdbConnectResult.HostUnreachable
            while (true) {
                round++
                result = connectWithRetry(ip, retryPortClosed = false, sleepHint = false).result
                if (result != AdbConnectResult.HostUnreachable) break
                val q = quests.firstOrNull { it.ip == ip }
                val seen = q != null && (q.respondedLastRound == true || q.respondedPrevRound == true)
                if (!seen || ip != selectedIp || !foreground) break
                updateQuest(ip) { it.copy(adb = AdbState.DISCONNECTED) }
                val wait = AdbRetryPolicy.reconnectDelayMs(round)
                setAdbMessage("接続待ち: Quest（$ip）に届きません。${wait / 1000} 秒後にもう一度つなぎます（$round 回目）")
                delay(wait)
            }
            fileLog("$label $ip adb 自動再接続: $round 回目で $result")
            if (result == AdbConnectResult.Connected) addLog(label, "adb 再接続 $ip", null, LogState.READY)
            handleAdbResult(ip, result, manual = false)
        }
    }

    /** Runs [command] on [ip]; I/O failure marks the connection lost. */
    private suspend fun adbShell(ip: String, command: String): dadb.AdbShellResponse? {
        val adb = adbConnections[ip] ?: return null
        return try {
            adb.shell(command)
        } catch (e: kotlinx.coroutines.CancellationException) {
            throw e
        } catch (_: Exception) {
            adbLost(ip)
            null
        }
    }

    /** A shell command on the control connection; null when adb is not connected or was lost by it. */
    suspend fun questShell(ip: String, command: String): dadb.AdbShellResponse? = adbShell(ip, command)

    /** A new adb connection of its own to [ip], for work that must not hold up the control one. Blocking; the caller closes it. */
    fun openAdbConnection(ip: String): Dadb = Dadb.create(ip, QuestAdb.PORT, keyPair, QuestAdb.CONNECT_TIMEOUT_MS, 0)

    /** The selected Quest's installed packages and address files, read again after something was installed. */
    fun refreshInstalledPackages() {
        val ip = selectedIp ?: return
        scope.launch {
            val packages = adbShell(ip, "pm list packages")?.output?.let { QuestAdb.parsePackages(it) } ?: return@launch
            updateQuest(ip) { it.copy(installed = packages) }
            refreshDeviceAddress(ip)
            refreshDemoInput(ip)
        }
    }

    private suspend fun refreshAdbInfo(ip: String) {
        val model = adbShell(ip, "getprop ro.product.model")?.output?.let { QuestAdb.parseModel(it) } ?: return
        if (!QuestAdb.isQuestModel(model)) {
            // Not a headset: drop it and skip it in later scans.
            addLog(ip, "$model は Quest ではないため一覧から外しました", null, LogState.INFO)
            ignoredAdbHosts += ip
            removeQuest(ip)
            return
        }
        val serial = adbShell(ip, "getprop ro.serialno")?.output?.trim() ?: return
        adoptSerial(ip, serial)
        val packages = adbShell(ip, "pm list packages")?.output?.let { QuestAdb.parsePackages(it) } ?: return
        val battery = adbShell(ip, "dumpsys battery")?.output?.let { QuestAdb.parseBatteryLevel(it) }
        updateQuest(ip) { it.copy(model = model, installed = packages, battery = battery) }
        // Every connect (manual, automatic, reconnect, after USB): the property may not survive a reboot.
        if (settings.pauseBoundaryOnConnect) pauseBoundaryOnConnect(ip)
        refreshBoundary(ip)
        refreshDeviceAddress(ip)
        refreshDemoInput(ip)
        // Read-only state for the diagnosis (uptime tells a reboot apart from a Wi-Fi problem).
        val developer = adbShell(ip, "settings get global development_settings_enabled")?.output ?: return
        val adbEnabled = adbShell(ip, "settings get global adb_enabled")?.output ?: return
        val build = adbShell(ip, "getprop ro.build.display.id")?.output ?: return
        val uptime = adbShell(ip, "cat /proc/uptime")?.output?.let { QuestAdb.parseUptimeSeconds(it) }
        val info = QuestAdb.describeState(developer, adbEnabled, build, uptime)
        updateQuest(ip) { it.copy(info = info) }
        fileLog("${quests.firstOrNull { it.ip == ip }?.label ?: ip} $ip 状態: $info")
    }

    /** `setprop debug.oculus.guardian_pause 1` right after an adb connect; only a failure goes to the on-screen log. */
    private suspend fun pauseBoundaryOnConnect(ip: String) {
        val response = adbShell(ip, QuestBoundary.setCommand(paused = true)) ?: return
        val label = quests.firstOrNull { it.ip == ip }?.label ?: ip
        if (response.exitCode != 0) {
            addLog(label, "境界を無効化（接続時）", null, LogState.ERROR, "exit ${response.exitCode}")
        } else {
            fileLog("$label $ip 境界を無効にしました（接続時）")
        }
    }

    /** Reads the boundary state into the Quest entry; UNKNOWN when the shell fails. */
    private suspend fun refreshBoundary(ip: String): BoundaryState {
        val state = QuestBoundary.parse(adbShell(ip, QuestBoundary.GET_COMMAND)?.output)
        updateQuest(ip) { it.copy(boundary = state) }
        return state
    }

    /** Why the boundary toggle cannot be pressed, or null (it needs adb to the selected HMD). */
    val boundaryBlockReason: String?
        get() {
            val quest = selectedQuest ?: return "Quest を一覧から選択してください"
            return if (quest.adb == AdbState.CONNECTED) null else "adb 接続中だけ使えます（HMD の状態欄の「adb 接続」でつないでください）"
        }

    /** Pauses ([paused]) or restores the selected HMD's boundary at once (no dialog), then reads it back for the log. */
    fun setBoundaryPaused(paused: Boolean) {
        val quest = selectedQuest ?: return
        if (boundaryRunning || quest.adb != AdbState.CONNECTED) return
        val ip = quest.ip
        boundaryRunning = true
        scope.launch {
            try {
                val content = if (paused) "境界を無効化" else "境界を有効化"
                val logId = addLog(quest.label, "$content（adb）", null, LogState.SENT)
                val response = adbShell(ip, QuestBoundary.setCommand(paused))
                if (response == null) {
                    updateLog(logId) { it.copy(state = LogState.ERROR, detail = "adb 接続が切れました") }
                    return@launch
                }
                val state = refreshBoundary(ip)
                val expected = if (paused) BoundaryState.PAUSED else BoundaryState.ACTIVE
                val ok = response.exitCode == 0 && state == expected
                updateLog(logId) {
                    it.copy(state = if (ok) LogState.READY else LogState.FAILED, detail = "exit ${response.exitCode} / 境界: ${QuestBoundary.label(state)}")
                }
            } finally {
                boundaryRunning = false
            }
        }
    }

    // ---- device address (hapbeat-device.json) ----------------------------------------------------------

    /** Why the device address cannot be written to the selected HMD, or null (adb and at least one known demo). */
    val deviceAddressBlockReason: String?
        get() {
            val quest = selectedQuest ?: return "Quest を一覧から選択してください"
            if (quest.adb != AdbState.CONNECTED) return "adb 接続中だけ使えます（HMD の状態欄の「adb 接続」でつないでください）"
            val installed = quest.installed ?: return "インストール済みのアプリを確認中です"
            return if (DeviceAddressFile.targets(installed).isEmpty()) "この HMD に既知のデモが入っていません" else null
        }

    /** Reads the selected HMD's address and input files again (the Hub settings screen opens). */
    fun readDeviceAddress() {
        val quest = selectedQuest ?: return
        if (quest.adb != AdbState.CONNECTED) return
        scope.launch {
            refreshDeviceAddress(quest.ip)
            refreshDemoInput(quest.ip)
        }
    }

    /** `cat` of every installed known demo's file into the Quest entry; stops (keeps the old value) when adb is lost. */
    private suspend fun refreshDeviceAddress(ip: String) {
        val installed = quests.firstOrNull { it.ip == ip }?.installed ?: return
        val reads = DeviceAddressFile.targets(installed).map { app ->
            val response = adbShell(ip, DeviceAddressFile.readCommand(app.packageName)) ?: return
            app.packageName to DeviceAddressFile.parse(response.exitCode, response.allOutput)
        }
        updateQuest(ip) { it.copy(address = DeviceAddressFile.summarize(reads)) }
    }

    /**
     * Writes [address] to every installed known demo (Hub included) of the selected HMD, as install-demos.ps1 does:
     * `mkdir -p`, write, then `cat` to check. No dialog. Each demo reads it at its next start.
     */
    fun writeDeviceAddress(address: DeviceAddress) {
        val quest = selectedQuest ?: return
        if (deviceAddressWriting || deviceAddressBlockReason != null) return
        if (!DeviceAddressFile.isValid(address.player) || !DeviceAddressFile.isValid(address.group)) return
        val ip = quest.ip
        val targets = DeviceAddressFile.targets(quest.installed.orEmpty())
        deviceAddressWriting = true
        deviceAddressStatus = "書き込み中…" to LogState.SENT
        scope.launch {
            try {
                val content = "Hapbeat 宛先 プレイヤー ${DeviceAddressFile.axisText(address.player)}・グループ ${DeviceAddressFile.axisText(address.group)}"
                val logId = addLog(quest.label, "$content（adb）", null, LogState.SENT)
                val failed = mutableListOf<String>()
                for (app in targets) {
                    val ok = writeAddressFile(ip, app.packageName, address)
                    if (ok == null) {
                        updateLog(logId) { it.copy(state = LogState.ERROR, detail = "adb 接続が切れました") }
                        if (ip == selectedIp) deviceAddressStatus = "adb 接続が切れました" to LogState.ERROR
                        return@launch
                    }
                    if (!ok) failed += app.label
                }
                val result = DeviceAddressFile.resultText(targets.size - failed.size, failed)
                val state = if (failed.isEmpty()) LogState.READY else LogState.FAILED
                updateLog(logId) { it.copy(state = state, detail = result) }
                refreshDeviceAddress(ip)
                if (ip == selectedIp) deviceAddressStatus = result to state
            } finally {
                deviceAddressWriting = false
            }
        }
    }

    /** One demo's file: true when the read-back holds [address], false otherwise, null when adb was lost. */
    private suspend fun writeAddressFile(ip: String, packageName: String, address: DeviceAddress): Boolean? {
        val mkdir = adbShell(ip, DeviceAddressFile.mkdirCommand(packageName)) ?: return null
        val write = adbShell(ip, DeviceAddressFile.writeCommand(packageName, address)) ?: return null
        val check = adbShell(ip, DeviceAddressFile.readCommand(packageName)) ?: return null
        val read = DeviceAddressFile.parse(check.exitCode, check.allOutput)
        val ok = mkdir.exitCode == 0 && write.exitCode == 0 && DeviceAddressFile.verified(address, read)
        if (!ok) fileLog("$ip $packageName 宛先の書き込み失敗: mkdir ${mkdir.exitCode} / 書き込み ${write.exitCode} / ${check.allOutput.trim().take(120)}")
        return ok
    }

    // ---- left-hand menu gesture (hapbeat-demo-input.json) --------------------------------------------------

    /** Why the gesture switch cannot be written to the selected HMD, or null (adb and at least one demo with the shared pause). */
    val demoInputBlockReason: String?
        get() {
            val quest = selectedQuest ?: return "Quest を一覧から選択してください"
            if (quest.adb != AdbState.CONNECTED) return "adb 接続中だけ使えます（HMD の状態欄の「adb 接続」でつないでください）"
            val installed = quest.installed ?: return "インストール済みのアプリを確認中です"
            return if (DemoInputFile.targets(installed).isEmpty()) "この HMD に共通の一時停止を持つデモが入っていません" else null
        }

    /** `cat` of every installed shared-pause demo's file into the Quest entry; stops (keeps the old value) when adb is lost. */
    private suspend fun refreshDemoInput(ip: String) {
        val installed = quests.firstOrNull { it.ip == ip }?.installed ?: return
        val reads = DemoInputFile.targets(installed).map { app ->
            val response = adbShell(ip, DemoInputFile.readCommand(app.packageName)) ?: return
            app.packageName to DemoInputFile.parse(response.exitCode, response.allOutput)
        }
        updateQuest(ip) { it.copy(demoInput = DemoInputFile.summarize(reads)) }
    }

    /**
     * Writes [pauseGesture] to every installed demo with the shared pause (not the Hub, not MORPH) of the selected HMD:
     * `mkdir -p`, write, then `cat` to check, like the device address. No dialog. Each demo reads it at its next start.
     */
    fun writeDemoInput(pauseGesture: Boolean) {
        val quest = selectedQuest ?: return
        if (demoInputWriting || demoInputBlockReason != null) return
        val ip = quest.ip
        val targets = DemoInputFile.targets(quest.installed.orEmpty())
        demoInputWriting = true
        demoInputStatus = "書き込み中…" to LogState.SENT
        scope.launch {
            try {
                val logId = addLog(quest.label, "左手のメニュー操作 ${if (pauseGesture) "有効" else "無効"}（adb）", null, LogState.SENT)
                val failed = mutableListOf<String>()
                for (app in targets) {
                    val ok = writeDemoInputFile(ip, app.packageName, pauseGesture)
                    if (ok == null) {
                        updateLog(logId) { it.copy(state = LogState.ERROR, detail = "adb 接続が切れました") }
                        if (ip == selectedIp) demoInputStatus = "adb 接続が切れました" to LogState.ERROR
                        return@launch
                    }
                    if (!ok) failed += app.label
                }
                val result = DeviceAddressFile.resultText(targets.size - failed.size, failed)
                val state = if (failed.isEmpty()) LogState.READY else LogState.FAILED
                updateLog(logId) { it.copy(state = state, detail = result) }
                refreshDemoInput(ip)
                if (ip == selectedIp) demoInputStatus = result to state
            } finally {
                demoInputWriting = false
            }
        }
    }

    /** One demo's file: true when the read-back holds [pauseGesture], false otherwise, null when adb was lost. */
    private suspend fun writeDemoInputFile(ip: String, packageName: String, pauseGesture: Boolean): Boolean? {
        val mkdir = adbShell(ip, DemoInputFile.mkdirCommand(packageName)) ?: return null
        val write = adbShell(ip, DemoInputFile.writeCommand(packageName, pauseGesture)) ?: return null
        val check = adbShell(ip, DemoInputFile.readCommand(packageName)) ?: return null
        val read = DemoInputFile.parse(check.exitCode, check.allOutput)
        val ok = mkdir.exitCode == 0 && write.exitCode == 0 && DemoInputFile.verified(pauseGesture, read)
        if (!ok) fileLog("$ip $packageName 左手のメニュー操作の書き込み失敗: mkdir ${mkdir.exitCode} / 書き込み ${write.exitCode} / ${check.allOutput.trim().take(120)}")
        return ok
    }

    /** Keeps connected Quests' Wi-Fi awake with a short shell command; a failure marks the connection lost ([adbShell]). */
    private fun startKeepalive() {
        keepaliveJob?.cancel()
        keepaliveJob = scope.launch {
            while (isActive) {
                delay(KEEPALIVE_INTERVAL_MS)
                quests.filter { it.adb == AdbState.CONNECTED }.map { it.ip }.forEach { adbShell(it, "true") }
            }
        }
    }

    private fun startBatteryPolling() {
        batteryJob?.cancel()
        batteryJob = scope.launch {
            while (isActive) {
                delay(BATTERY_INTERVAL_MS)
                quests.filter { it.adb == AdbState.CONNECTED }.map { it.ip }.forEach { ip ->
                    val level = adbShell(ip, "dumpsys battery")?.output?.let { QuestAdb.parseBatteryLevel(it) }
                    if (level != null) updateQuest(ip) { it.copy(battery = level) }
                    refreshBoundary(ip)
                }
            }
        }
    }

    /**
     * Why 「起動」 of the デモ tab cannot start [app] on the selected HMD, or null. It works over Demo Switch while a demo
     * answers (the Hub directly, another demo through a SWITCH to the Hub), or over adb for a demo of this app's table.
     */
    fun sessionStartBlockReason(app: DemoApp): String? {
        val quest = selectedQuest ?: return "Quest を一覧から選択してください"
        val hubDemos = selectedHubDemos
        if (hubDemos != null && hubDemos.none { it.demoId == app.demoId }) return "${app.label} は HMD の Hub に入っていません"
        val hubInstalled = quest.installed?.contains(DemoCatalog.hub.packageName) != false
        val byAdb = quest.adb == AdbState.CONNECTED && hubInstalled && app.packageName.isNotEmpty() &&
            quest.installed?.contains(app.packageName) == true
        val byDemoSwitch = authConfig.canSend && quest.lastDemoId.isNotEmpty()
        return if (byAdb || byDemoSwitch) null else "デモ（Hub など）が起動していません。adb 接続後か、Hub を開いてから使えます"
    }

    /**
     * Starts a one-demo Demo Session: [demoId] with descriptor [options] (missing keys = the Hub's per-demo settings, which
     * also decide every `scope: device` option).
     * The Hub in front gets HUB_START (no adb). With another demo in front, adb starts it through the Hub's start extra
     * when it can; otherwise a SWITCH brings the Hub to the front first (its STATE is awaited up to 10 s), then HUB_START.
     */
    fun startSession(demoId: String, options: Map<String, String> = emptyMap()) {
        val quest = selectedQuest ?: return
        if (sessionStarting) return
        val hubDemos = selectedHubDemos
        val summary = DemoCatalog.optionSummary(demoId, options)
        val title = DemoCatalog.labelFor(demoId, hubDemos) + if (summary.isEmpty()) "" else "（$summary）"
        val step = PresetStep(demoId, DemoCatalog.applicableOptions(demoId, options))
        HubPresets.stepsProblem(listOf(step), hubDemos)?.let {
            setNotice("「$title」を開始できません: $it", true)
            return
        }
        val known = DemoCatalog.sessionApps.firstOrNull { it.demoId == demoId }
        val adbCommand = known?.takeIf { quest.adb == AdbState.CONNECTED && quest.installed?.contains(it.packageName) == true }
            ?.let { runCatching { DemoCatalog.hubSessionCommand(demoId, options) }.getOrNull() }
        val config = authConfig
        sessionStarting = true
        scope.launch {
            try {
                val current = if (config.canSend) probeForegroundDemo(quest.ip, config) else null
                when {
                    current == DemoCatalog.HUB_ID -> {
                        if (refusedNotForeground(quest.ip, quest.label, "開始 $title")) return@launch
                        sendHubStart(quest, step, title)
                    }
                    adbCommand != null -> startThroughHub(title, adbCommand)
                    current != null -> {
                        if (refusedNotForeground(quest.ip, quest.label, "開始 $title")) return@launch
                        if (switchToHub(quest, config)) sendHubStart(quest, step, title)
                    }
                    else -> addLog(quest.label, "開始 $title", null, LogState.ERROR,
                        "応答なし（デモが起動していない／スリープ／届いていない）。adb 接続か「Hub を開く」の後に使えます")
                }
            } finally {
                sessionStarting = false
            }
        }
    }

    /**
     * SWITCH to the Hub, then waits until the selected HMD's STATE shows the Hub in front (asked every second, at most
     * [HUB_FRONT_WAIT_MS]). False (logged) when the switch fails or the Hub does not come to the front in time.
     */
    private suspend fun switchToHub(quest: QuestState, config: AuthConfig): Boolean {
        val seq = reserveSeq() ?: return false
        var switchFailed = false
        send(quest, seq, DemoCatalog.HUB_ID, "切替 → ${DemoCatalog.hub.label}（デモを始めるため）",
            DemoSwitchProtocol.buildSwitch(controllerId, seq, DemoCatalog.HUB_ID, config), SWITCH_TIMEOUT_MS, "") { state, _ ->
            if (state != LogState.ACK && state != LogState.READY) switchFailed = true
        }
        val inFront = withTimeoutOrNull(HUB_FRONT_WAIT_MS) {
            var front = false
            while (!front && !switchFailed) {
                val state = quests.firstOrNull { it.ip == quest.ip }?.remoteState
                front = state?.currentDemoId == DemoCatalog.HUB_ID && state.foreground
                if (!front) {
                    queryState(quest.ip)
                    delay(HUB_FRONT_POLL_MS)
                }
            }
            front
        }
        if (inFront == true) return true
        if (inFront == null) addLog(quest.label, "Hub を待つ", null, LogState.NO_RESPONSE, "10 秒以内に Hub が前面になりませんでした")
        return false
    }

    /** HUB_START of one [step] to [quest]'s Hub; READY once the demo has the foreground. */
    private suspend fun sendHubStart(quest: QuestState, step: PresetStep, title: String) {
        val config = authConfig
        val seq = reserveSeq() ?: return
        val payload = DemoSwitchProtocol.buildHubStart(controllerId, seq, HubPresets.normalize(listOf(step)), config)
        if (payload.toByteArray(Charsets.UTF_8).size > DemoSwitchProtocol.MAX_PAYLOAD_BYTES) {
            addLog(quest.label, "開始 $title", null, LogState.ERROR, "大きすぎて送れません")
            return
        }
        send(quest, seq, DemoCatalog.HUB_ID, "開始 $title（Hub）", payload, SWITCH_TIMEOUT_MS, ACTION_HUB_START)
    }

    // ---- Hub presets 1..3 (Demo Switch PRESET_GET / PRESET_SET / PRESET_START) ----

    /**
     * Reads the presets once per period in which the selected HMD has the Hub in front (STATE `demo_hub`):
     * on selecting the HMD and when the Hub comes to the front.
     */
    private fun followHubFront() {
        val quest = selectedQuest
        if (quest?.remoteState?.currentDemoId != DemoCatalog.HUB_ID) {
            hubFrontIp = null
            return
        }
        if (hubFrontIp == quest.ip) return
        hubFrontIp = quest.ip
        readHubPresets(HubPresets.NUMBERS)
        readHubSettings()
        learnHubId(quest.ip)
    }

    /**
     * The Hub's `hub_id` (DEMO_SETTINGS answers it for any target, also one that is not a demo) once per run, so the デモ tab
     * shows that Hub's unwritten changes before a settings screen is opened.
     */
    private fun learnHubId(ip: String) {
        if (hubIds.containsKey(ip)) return
        scope.launch { fetchDemoSettings(ip, DemoCatalog.HUB_ID)?.let { hubIds[ip] = it.hubId } }
    }

    /** "再読込". */
    fun reloadHubPresets() {
        if (selectedQuest == null) return
        readHubPresets(HubPresets.NUMBERS)
        readHubSettings()
    }

    /** Reads [numbers] from the selected HMD's Hub one after another (a new read replaces a running one). */
    private fun readHubPresets(numbers: List<Int>) {
        val ip = selectedIp ?: return
        hubReadJob?.cancel()
        hubReadJob = scope.launch {
            val job = coroutineContext[Job]
            hubPresetReading = true
            hubPresetStatus = "読み込み中…"
            try {
                for (number in numbers) {
                    when (val result = HubPresets.read(number) { from -> fetchPresetPage(ip, number, from) }) {
                        is PresetRead.Read -> {
                            val slots = (hubPresets[ip] ?: List(HubPresets.NUMBERS.size) { null }).toMutableList()
                            slots[number - 1] = result.slot
                            hubPresets[ip] = slots
                        }
                        PresetRead.NoResponse -> {
                            hubPresetStatus = "Hub がプリセットの読み込みに応答しません（「再読込」を押してください）"
                            fileLog("プリセット $number の読み込み: 応答なし ($ip)")
                            return@launch
                        }
                        PresetRead.Inconsistent -> {
                            hubPresetStatus = "プリセット $number を読めませんでした（「再読込」を押してください）"
                            fileLog("プリセット $number の読み込み: 内容が揃いません ($ip)")
                            return@launch
                        }
                    }
                }
                hubPresetStatus = "読み込み ${timeFormat.format(Date())}"
            } finally {
                if (hubReadJob === job) hubPresetReading = false
            }
        }
    }

    /** One PRESET_GET to [ip] and its PRESET (one retry: UDP may drop either datagram); null when none came. */
    private suspend fun fetchPresetPage(ip: String, number: Int, from: Int): DemoSwitchMessage.Preset? {
        repeat(PRESET_GET_ATTEMPTS) {
            val config = authConfig
            if (!config.canSend || !socket.isOpen) return null
            val nonce = DemoSwitchProtocol.newNonce()
            val result = CompletableDeferred<DemoSwitchMessage.Preset>()
            presetRequests[nonce] = ip to result
            try {
                if (!socket.send(ip, DemoSwitchProtocol.buildPresetGet(controllerId, nonce, number, from, config))) return null
                withTimeoutOrNull(PRESET_GET_TIMEOUT_MS) { result.await() }?.let { return it }
            } finally {
                presetRequests.remove(nonce)
            }
        }
        return null
    }

    // ---- Hub-wide settings (Demo Switch HUB_SETTINGS_GET / HUB_SETTINGS_SET) ----

    /**
     * Reads the selected HMD's Hub-wide settings (a new read replaces a running one). Read with the presets when the
     * Hub comes to the front, after saving and on "再読込".
     */
    fun readHubSettings() {
        val ip = selectedIp ?: return
        hubSettingsJob?.cancel()
        hubSettingsJob = scope.launch {
            val job = coroutineContext[Job]
            hubSettingsReading = true
            hubSettingsStatus = "読み込み中…"
            try {
                when (val result = HubSettingsAccess.read { from -> fetchHubSettingsPage(ip, from) }) {
                    is HubSettingsRead.Read -> {
                        hubSettings[ip] = result.settings
                        hubSettingsStatus = "読み込み ${timeFormat.format(Date())}"
                    }
                    HubSettingsRead.NoResponse -> {
                        hubSettingsStatus = "Hub が応答しません（Hub が起動していないか、Hub の版が古い）"
                        fileLog("Hub の設定の読み込み: 応答なし ($ip)")
                    }
                    HubSettingsRead.Inconsistent -> {
                        hubSettingsStatus = "Hub の設定を読めませんでした（「再読込」を押してください）"
                        fileLog("Hub の設定の読み込み: 内容が揃いません ($ip)")
                    }
                }
            } finally {
                if (hubSettingsJob === job) hubSettingsReading = false
            }
        }
    }

    /** One HUB_SETTINGS_GET to [ip] and its HUB_SETTINGS (one retry, as for presets); null when none came. */
    private suspend fun fetchHubSettingsPage(ip: String, from: Int): DemoSwitchMessage.HubSettings? {
        repeat(PRESET_GET_ATTEMPTS) {
            val config = authConfig
            if (!config.canSend || !socket.isOpen) return null
            val nonce = DemoSwitchProtocol.newNonce()
            val result = CompletableDeferred<DemoSwitchMessage.HubSettings>()
            hubSettingsRequests[nonce] = ip to result
            try {
                if (!socket.send(ip, DemoSwitchProtocol.buildHubSettingsGet(controllerId, nonce, from, config))) return null
                withTimeoutOrNull(PRESET_GET_TIMEOUT_MS) { result.await() }?.let { return it }
            } finally {
                hubSettingsRequests.remove(nonce)
            }
        }
        return null
    }

    /** Clears the Hub settings screen's last save result (opening the screen). */
    fun clearHubSettingsSaveStatus() {
        hubSettingsSaveStatus = null
    }

    /**
     * The Hub settings screen's 保存: HUB_SETTINGS_SET with all values and the tiles of [settings] to the selected
     * HMD's Hub (checked like PRESET_SET, foreground confirmed with a DISCOVER). After READY the settings are read
     * again; "保存しました" only when the Hub holds every value sent ([confirmHubSettings]).
     */
    fun saveHubSettings(settings: HubSettingsSnapshot) {
        val quest = selectedQuest ?: return
        if (hubSettingsSaving) return
        hubSettingsSaving = true
        hubSettingsSaveStatus = "送信中…" to LogState.SENT
        scope.launch {
            try {
                val (text, state) = writeHubSettings(quest, settings)
                hubSettingsSaveStatus = if (state == LogState.READY) confirmHubSettings(quest, settings) else text to state
            } finally {
                hubSettingsSaving = false
            }
        }
    }

    /** Reads [quest]'s Hub settings after a READY and compares them with [sent]; the result line of the save. */
    private suspend fun confirmHubSettings(quest: QuestState, sent: HubSettingsSnapshot): Pair<String, LogState> {
        hubSettingsSaveStatus = "Hub が保存しました。読み直して確かめています…" to LogState.ACK
        hubSettingsJob?.cancel()
        val result = HubSettingsAccess.read { from -> fetchHubSettingsPage(quest.ip, from) }
        if (result !is HubSettingsRead.Read) {
            addLog(quest.label, "Hub の設定の確認", null, LogState.NO_RESPONSE, "読み直せませんでした")
            return "Hub は保存を返しましたが、読み直せませんでした（「再読込」で確かめてください）" to LogState.NO_RESPONSE
        }
        hubSettings[quest.ip] = result.settings
        if (selectedIp == quest.ip) hubSettingsStatus = "読み込み ${timeFormat.format(Date())}"
        val differ = HubSettingsAccess.mismatch(sent, result.settings)
        if (differ.isNotEmpty()) {
            val reason = "Hub の値が保存した値と違います（${differ.joinToString("・")}）"
            addLog(quest.label, "Hub の設定の確認", null, LogState.FAILED, reason)
            return reason to LogState.FAILED
        }
        return "保存しました（Hub で確認済み ${timeFormat.format(Date())}）" to LogState.READY
    }

    private suspend fun writeHubSettings(quest: QuestState, settings: HubSettingsSnapshot): Pair<String, LogState> {
        val config = authConfig
        val content = "Hub の設定を保存"
        val refused = { reason: String -> addLog(quest.label, content, null, LogState.ERROR, reason); reason to LogState.ERROR }
        if (!config.canSend) return refused("認証が未設定です")
        HubSettingsAccess.problem(controllerId, settings)?.let { return refused(it) }
        checkHubFront(quest)?.let { return refused(it) }
        val seq = reserveSeq() ?: return "sequence を確保できなかったため送信を中止しました" to LogState.ERROR
        val payload = DemoSwitchProtocol.buildHubSettingsSet(
            controllerId, seq, settings.hapticsUi, settings.recenterUi, settings.handStyle, settings.narrationVolume,
            settings.staffWaiting, HubSettingsAccess.visibleDemos(settings.demos), config, settings.hapticsDelivery,
        )
        if (payload.toByteArray(Charsets.UTF_8).size > DemoSwitchProtocol.MAX_PAYLOAD_BYTES) return refused("大きすぎて送れません")
        val done = CompletableDeferred<Pair<String, LogState>>()
        send(quest, seq, DemoCatalog.HUB_ID, content, payload, CONTROL_TIMEOUT_MS, ACTION_HUB_SETTINGS_SET) { result, detail ->
            when (result) {
                LogState.ACK -> hubSettingsSaveStatus = "Hub が受け付けました。保存中…" to LogState.ACK
                LogState.READY -> done.complete("保存しました" to LogState.READY)
                else -> done.complete(detail to result)
            }
        }
        return done.await()
    }

    // ---- per-demo settings (Demo Switch DEMO_SETTINGS_GET / DEMO_SETTINGS_SET) ----

    /** Opening a demo's settings screen: its result line and read state start empty. */
    fun openDemoSettings() {
        if (!demoSettingsSaving) demoScreenStatus = null
        demoSettingsRead = DemoSettingsRead.NONE
        demoSettingsReadTime = ""
    }

    /**
     * Reads [demoId]'s per-demo settings from the selected HMD's Hub (answered while the Hub runs, also when it is not in
     * front). The reply's `hub_id` names the Hub; its copy on the phone takes the Hub's values, unwritten changes stay.
     */
    fun readDemoSettings(demoId: String) {
        val quest = selectedQuest ?: return
        demoSettingsJob?.cancel()
        demoSettingsJob = scope.launch {
            val job = coroutineContext[Job]
            demoSettingsReading = true
            try {
                val reply = fetchDemoSettings(quest.ip, demoId)
                if (reply == null) {
                    demoSettingsRead = DemoSettingsRead.NO_ANSWER
                    fileLog("デモの設定の読み込み: 応答なし (${quest.ip} $demoId)")
                    return@launch
                }
                hubIds[quest.ip] = reply.hubId
                demoSettingsRead = when {
                    !reply.installed -> DemoSettingsRead.NOT_INSTALLED
                    reply.settings.isEmpty() -> DemoSettingsRead.NO_SETTINGS
                    else -> {
                        updateDemoSettings { DemoSettingsStore.onRead(it, reply.hubId, demoId, reply.settings) }
                        DemoSettingsRead.READ
                    }
                }
                demoSettingsReadTime = timeFormat.format(Date())
            } finally {
                if (demoSettingsJob === job) demoSettingsReading = false
            }
        }
    }

    /** One DEMO_SETTINGS_GET to [ip] and its DEMO_SETTINGS (retried like a preset page); null when none came. */
    private suspend fun fetchDemoSettings(ip: String, demoId: String): DemoSwitchMessage.DemoSettings? {
        repeat(PRESET_GET_ATTEMPTS) {
            val config = authConfig
            if (!config.canSend || !socket.isOpen) return null
            val nonce = DemoSwitchProtocol.newNonce()
            val result = CompletableDeferred<DemoSwitchMessage.DemoSettings>()
            demoSettingsRequests[nonce] = ip to result
            try {
                if (!socket.send(ip, DemoSwitchProtocol.buildDemoSettingsGet(controllerId, nonce, demoId, config))) return null
                withTimeoutOrNull(PRESET_GET_TIMEOUT_MS) { result.await() }?.takeIf { it.target == demoId }?.let { return it }
            } finally {
                demoSettingsRequests.remove(nonce)
            }
        }
        return null
    }

    private fun updateDemoSettings(block: (Map<String, Map<String, DemoSettingsEntry>>) -> Map<String, Map<String, DemoSettingsEntry>>) {
        demoSettingsBook = block(demoSettingsBook)
        settings.demoSettings = DemoSettingsStore.encode(demoSettingsBook)
    }

    /**
     * 保存 on the settings screen: [changed] (only the options the user changed) joins [demoId]'s unwritten change for the
     * selected HMD's Hub (it survives closing the app), then is written (DEMO_SETTINGS_SET) when the Hub is in front;
     * otherwise it stays 未書き込み until the user writes it. Needs that Hub's settings read at least once (its `hub_id`).
     */
    fun saveDemoSettings(demoId: String, changed: Map<String, String>) {
        val hubId = selectedHubId ?: return
        if (demoSettingsSaving || DemoSettingsStore.entry(demoSettingsBook, hubId, demoId) == null) return
        updateDemoSettings { DemoSettingsStore.save(it, hubId, demoId, changed) }
        writeDemoSettings(demoId, onScreen = true)
    }

    /**
     * Writes [demoId]'s unwritten change for the selected HMD's Hub (DEMO_SETTINGS_SET with only those options). The result
     * goes to the settings screen's line ([onScreen]) or the デモ tab's; [then] runs after READY.
     */
    fun writeDemoSettings(demoId: String, onScreen: Boolean, then: (() -> Unit)? = null) {
        val quest = selectedQuest ?: return
        val hubId = selectedHubId ?: return
        if (demoSettingsSaving) return
        val show = { status: Pair<String, LogState> -> if (onScreen) demoScreenStatus = status else demoTabStatus = status }
        val changes = DemoSettingsStore.entry(demoSettingsBook, hubId, demoId)?.unwritten.orEmpty()
        if (changes.isEmpty()) {
            show("Hub と同じ内容です" to LogState.READY)
            then?.invoke()
            return
        }
        demoSettingsSaving = true
        show("送信中…" to LogState.SENT)
        scope.launch {
            try {
                val (text, state) = sendDemoSettings(quest, demoId, changes) { show(it) }
                if (state == LogState.READY && hubIds[quest.ip] == hubId) {
                    updateDemoSettings { DemoSettingsStore.onWritten(it, hubId, demoId, changes) }
                    show("Hub に保存しました" to state)
                    if (selectedIp == quest.ip && onScreen) readDemoSettings(demoId)
                    then?.invoke()
                } else {
                    show((if (then != null) "起動しませんでした（設定を Hub に書き込めません）: $text" else "未書き込み（${DEVICE_WORD}に保存）: $text") to state)
                }
            } finally {
                demoSettingsSaving = false
            }
        }
    }

    /**
     * 「起動」 on the settings screen (and a long press on the デモ tab, [onScreen] false): an unwritten change of [demoId] is
     * written first (DEMO_SETTINGS_SET); only after READY the demo starts through the Hub with its saved settings
     * ([startSession]). A failed write starts nothing and says why on that screen's result line.
     */
    fun startDemo(demoId: String, onScreen: Boolean = true) {
        if (sessionStarting || demoSettingsSaving) return
        if (demoSettingsEntry(demoId)?.unwritten.orEmpty().isEmpty()) {
            startSession(demoId)
            return
        }
        writeDemoSettings(demoId, onScreen) { startSession(demoId) }
    }

    private suspend fun sendDemoSettings(
        quest: QuestState, demoId: String, changes: Map<String, String>, onAck: (Pair<String, LogState>) -> Unit,
    ): Pair<String, LogState> {
        val config = authConfig
        val content = "${DemoCatalog.labelFor(demoId, hubSettings[quest.ip]?.demos)} の設定を保存"
        val refused = { reason: String -> addLog(quest.label, content, null, LogState.ERROR, reason); reason to LogState.ERROR }
        if (!config.canSend) return refused("認証が未設定です")
        if (changes.size > DemoSwitchProtocol.MAX_DEMO_SETTINGS) return refused("一度に送れる設定は ${DemoSwitchProtocol.MAX_DEMO_SETTINGS} 個までです")
        checkHubFront(quest)?.let { return refused(it) }
        val seq = reserveSeq() ?: return "sequence を確保できなかったため送信を中止しました" to LogState.ERROR
        val payload = DemoSwitchProtocol.buildDemoSettingsSet(controllerId, seq, demoId, changes, config)
        if (payload.toByteArray(Charsets.UTF_8).size > DemoSwitchProtocol.MAX_PAYLOAD_BYTES) return refused("大きすぎて送れません")
        val done = CompletableDeferred<Pair<String, LogState>>()
        send(quest, seq, DemoCatalog.HUB_ID, content, payload, CONTROL_TIMEOUT_MS, ACTION_DEMO_SETTINGS_SET) { result, detail ->
            when (result) {
                LogState.ACK -> onAck("Hub が受け付けました。保存中…" to LogState.ACK)
                LogState.READY -> done.complete("保存しました" to LogState.READY)
                else -> done.complete(detail to result)
            }
        }
        return done.await()
    }

    /** Clears the editor's last save result (opening the editor). */
    fun clearPresetSaveStatus() {
        presetSaveStatus = null
    }

    /** The editor's 保存: PRESET_SET to the selected HMD's Hub, then reads the slot again after READY. */
    fun saveHubPreset(number: Int, preset: HubPreset) {
        val quest = selectedQuest ?: return
        if (presetSaving) return
        presetSaving = true
        presetSaveStatus = "送信中…" to LogState.SENT
        scope.launch {
            try {
                val (text, state) = writeHubPreset(quest, number, preset) { presetSaveStatus = "Hub が受け付けました。保存中…" to LogState.ACK }
                presetSaveStatus = text to state
                if (state == LogState.READY && selectedIp == quest.ip) readHubPresets(listOf(number))
            } finally {
                presetSaving = false
            }
        }
    }

    /**
     * Writes [preset] into slot [number] of [quest]'s Hub (PRESET_SET) and waits for READY / FAILED / no answer.
     * Checked first (allow list, option tables, count, name, 1024 bytes); then the Hub in front is confirmed with a
     * fresh STATE ([checkHubFront]). Returns the result text and state for the caller's own display.
     */
    private suspend fun writeHubPreset(quest: QuestState, number: Int, preset: HubPreset, onAck: () -> Unit): Pair<String, LogState> {
        val config = authConfig
        val content = "プリセット $number を保存"
        val refused = { reason: String -> addLog(quest.label, content, null, LogState.ERROR, reason); reason to LogState.ERROR }
        if (!config.canSend) return refused("認証が未設定です")
        HubPresets.problem(controllerId, number, preset, hubSettings[quest.ip]?.demos)?.let { return refused(it) }
        checkHubFront(quest)?.let { return refused(it) }
        val seq = reserveSeq() ?: return "sequence を確保できなかったため送信を中止しました" to LogState.ERROR
        val payload = DemoSwitchProtocol.buildPresetSet(
            controllerId, seq, number, preset.name, preset.visible, HubPresets.normalize(preset.steps), config,
        )
        // problem() already checked the worst case; this is the payload actually sent.
        if (payload.toByteArray(Charsets.UTF_8).size > DemoSwitchProtocol.MAX_PAYLOAD_BYTES) return refused("大きすぎて送れません")
        val done = CompletableDeferred<Pair<String, LogState>>()
        send(quest, seq, DemoCatalog.HUB_ID, content, payload, CONTROL_TIMEOUT_MS, ACTION_PRESET_SET) { state, detail ->
            when (state) {
                LogState.ACK -> onAck()
                LogState.READY -> done.complete("保存しました" to LogState.READY)
                else -> done.complete(detail to state)
            }
        }
        return done.await()
    }

    /** PRESET_START: the Hub starts a session from slot [number] (no adb). READY updates the foreground display. */
    fun startHubPreset(number: Int) {
        val quest = selectedQuest ?: return
        val config = authConfig
        if (!config.canSend) return
        val content = "Hub のプリセット $number を開始"
        scope.launch {
            checkHubFront(quest)?.let {
                addLog(quest.label, content, null, LogState.ERROR, it)
                return@launch
            }
            val seq = reserveSeq() ?: return@launch
            send(quest, seq, DemoCatalog.HUB_ID, content, DemoSwitchProtocol.buildPresetStart(controllerId, seq, number, config),
                SWITCH_TIMEOUT_MS, ACTION_PRESET_START)
        }
    }

    // ---- preset transfer (QR / link from the web showcase) ----

    /** Text read by the in-app QR scanner. Only the showcase link is accepted. */
    fun importFromQr(text: String) {
        val token = PresetTransfer.tokenFromQr(text)
        pendingImport = if (token == null) TransferResult.Rejected("プリセットの QR ではありません") else PresetTransfer.decodeToken(token)
        logImport("QR")
    }

    /** Indices of the pending import already written to the Hub (not kept again by [keepImportForLater]). */
    private val importWritten = mutableSetOf<Int>()

    /** `hapbeat-remote://preset?d=...` opened from the browser. Other URIs are ignored. */
    fun importFromLink(uri: String) {
        val token = PresetTransfer.tokenFromLink(uri) ?: return
        pendingImport = PresetTransfer.decodeToken(token)
        logImport("リンク")
    }

    fun onQrCameraDenied() {
        setNotice("カメラが許可されていないため QR を読めません", true)
    }

    /**
     * The user approved: writes imported preset i into Hub slot [targets][i] with PRESET_SET, one after another
     * (the Hub takes one operation at a time). Nothing is started. Each write checks the Hub with a fresh STATE first;
     * a failure keeps the dialog open with the reason, where the rest can be kept for later ([keepImportForLater]).
     */
    fun confirmImport(targets: List<Int>) {
        val imported = (pendingImport as? TransferResult.Accepted)?.presets ?: return
        if (importRunning) return
        if (targets.size != imported.size || targets.toSet().size != targets.size || targets.any { it !in HubPresets.NUMBERS }) return
        val quest = selectedQuest ?: return
        if (demoSwitchBlockReason != null) return
        importRunning = true
        scope.launch {
            try {
                imported.forEachIndexed { i, preset ->
                    if (i in importWritten) return@forEachIndexed
                    val number = targets[i]
                    importStatus = "プリセット $number に書き込み中…（${i + 1}/${imported.size}）" to false
                    // Shown on the Hub's top screen: the transfer format has no visibility of its own.
                    val (text, state) = writeHubPreset(quest, number, HubPreset(preset.name, visible = true, preset.steps)) {}
                    if (state != LogState.READY) {
                        importStatus = "プリセット $number に書き込めませんでした: $text" to true
                        if (selectedIp == quest.ip) readHubPresets(targets.take(i + 1))
                        return@launch
                    }
                    importWritten += i
                }
                pendingImport = null
                importWritten.clear()
                importStatus = "" to false
                setNotice("Hub のプリセットに ${imported.size} 件書き込みました", false)
                if (selectedIp == quest.ip) readHubPresets(targets)
            } finally {
                importRunning = false
            }
        }
    }

    fun dismissImport() {
        if (importRunning) return
        pendingImport = null
        importWritten.clear()
        importStatus = "" to false
    }

    /**
     * The Hub is not in front or does not answer: keeps the imported presets not written yet on the phone as unwritten,
     * each with its chosen slot (written later from the session tab). Closes the dialog.
     */
    fun keepImportForLater(targets: List<Int>) {
        val imported = (pendingImport as? TransferResult.Accepted)?.presets ?: return
        if (importRunning) return
        if (targets.size != imported.size || targets.toSet().size != targets.size || targets.any { it !in HubPresets.NUMBERS }) return
        val keep = imported.indices.filter { it !in importWritten }
        val updated = UnwrittenPresets.add(unwrittenPresets, keep.map { imported[it] }, keep.map { targets[it] })
        unwrittenPresets.clear()
        unwrittenPresets.addAll(updated)
        saveUnwritten()
        pendingImport = null
        importWritten.clear()
        importStatus = "" to false
        setNotice("未書き込みのプリセットとして${DEVICE_WORD}に ${keep.size} 件保存しました（起動タブから Hub に書き込めます）", false)
        fileLog("取り込み: ${keep.size} 件を未書き込みとして保存")
    }

    private fun saveUnwritten() {
        settings.unwrittenPresets = UnwrittenPresets.encode(unwrittenPresets)
    }

    /** Changes the Hub slot an unwritten preset goes into. */
    fun setUnwrittenSlot(id: Long, slot: Int) {
        if (slot !in HubPresets.NUMBERS || unwrittenWriting == id) return
        val i = unwrittenPresets.indexOfFirst { it.id == id }
        if (i < 0) return
        unwrittenPresets[i] = unwrittenPresets[i].copy(slot = slot)
        saveUnwritten()
    }

    fun deleteUnwritten(id: Long) {
        if (unwrittenWriting == id) return
        if (unwrittenPresets.removeAll { it.id == id }) {
            saveUnwritten()
            unwrittenStatus = "" to false
        }
    }

    /**
     * 「Hub へ書き込み」: PRESET_SET of the unwritten preset [id] into its slot of the selected HMD's Hub (`visible` true,
     * like an import). Removed from the phone once written; kept with the reason otherwise.
     */
    fun writeUnwritten(id: Long) {
        val item = unwrittenPresets.firstOrNull { it.id == id } ?: return
        val quest = selectedQuest ?: return
        if (unwrittenWriting != null || importRunning || demoSwitchBlockReason != null) return
        unwrittenWriting = id
        unwrittenStatus = "「${item.preset.name}」をプリセット ${item.slot} に書き込み中…" to false
        scope.launch {
            try {
                val (text, state) = writeHubPreset(quest, item.slot, HubPreset(item.preset.name, visible = true, item.preset.steps)) {}
                if (state == LogState.READY) {
                    unwrittenPresets.removeAll { it.id == id }
                    saveUnwritten()
                    unwrittenStatus = "「${item.preset.name}」をプリセット ${item.slot} に書き込みました" to false
                    if (selectedIp == quest.ip) readHubPresets(listOf(item.slot))
                } else {
                    unwrittenStatus = "プリセット ${item.slot} に書き込めませんでした: $text" to true
                }
            } finally {
                unwrittenWriting = null
            }
        }
    }

    private fun logImport(source: String) {
        importWritten.clear()
        importStatus = "" to false
        refreshHubState()
        when (val result = pendingImport) {
            is TransferResult.Accepted -> fileLog("取り込み（$source）: ${result.presets.size} 件を確認待ち")
            is TransferResult.Rejected -> fileLog("取り込み（$source）: 拒否 ${result.message}")
            null -> Unit
        }
    }

    private fun startThroughHub(title: String, command: String) {
        val quest = selectedQuest ?: return
        if (quest.adb != AdbState.CONNECTED) return
        resetPortDiagnosis()
        scope.launch {
            val logId = addLog(quest.label, "開始 $title（Hub 経由）", null, LogState.SENT)
            val response = adbShell(quest.ip, DemoCatalog.stopOtherDemosCommand(DemoCatalog.HUB_PACKAGE) + command)
            if (response == null) {
                updateLog(logId) { it.copy(state = LogState.ERROR, detail = "adb 接続が切れました") }
                return@launch
            }
            val summary = response.allOutput.lineSequence().map { it.trim() }.filter { it.isNotEmpty() }.lastOrNull()?.take(120) ?: ""
            val ok = response.exitCode == 0 && !summary.startsWith("Error")
            updateLog(logId) {
                it.copy(state = if (ok) LogState.READY else LogState.FAILED, detail = "exit ${response.exitCode}${if (summary.isEmpty()) "" else " / $summary"}")
            }
            if (ok) {
                delay(LAUNCH_REDISCOVER_DELAY_MS)
                runDiscoveryRound()
            }
        }
    }

    /**
     * 「ハブを開く」: over adb when connected (it also stops the other demos, freeing UDP 7710); without adb a SWITCH to the
     * Hub asks the demo in front to hand over (Demo Switch only).
     */
    fun openHub() {
        val quest = selectedQuest ?: return
        if (quest.adb == AdbState.CONNECTED && quest.installed?.contains(DemoCatalog.HUB_PACKAGE) != false) launchApp(DemoCatalog.hub)
        else sendSwitch(DemoCatalog.HUB_ID)
    }

    /** Why 「ハブを開く」 cannot be used now, or null: adb, else a demo in front that answers Demo Switch. */
    val openHubBlockReason: String?
        get() {
            val quest = selectedQuest ?: return "宛先の Quest を選んでください"
            if (quest.adb == AdbState.CONNECTED && quest.installed?.contains(DemoCatalog.HUB_PACKAGE) != false) return null
            demoSwitchBlockReason?.let { return it }
            return if (quest.lastDemoId.isEmpty()) "adb 未接続で、デモも応答しません" else null
        }

    /** Starts [app] through adb (fixed package table only). */
    fun launchApp(app: DemoApp) {
        val quest = selectedQuest ?: return
        if (quest.adb != AdbState.CONNECTED) return
        resetPortDiagnosis()
        scope.launch {
            val logId = addLog(quest.label, "起動 ${app.label}（adb）", null, LogState.SENT)
            val response = adbShell(quest.ip, DemoCatalog.stopOtherDemosCommand(app.packageName) + DemoCatalog.launchCommand(app))
            if (response == null) {
                updateLog(logId) { it.copy(state = LogState.ERROR, detail = "adb 接続が切れました") }
                return@launch
            }
            val summary = response.allOutput.lineSequence().map { it.trim() }.filter { it.isNotEmpty() }.lastOrNull()?.take(120) ?: ""
            val ok = response.exitCode == 0
            updateLog(logId) {
                it.copy(state = if (ok) LogState.READY else LogState.FAILED, detail = "exit ${response.exitCode}${if (summary.isEmpty()) "" else " / $summary"}")
            }
            if (ok) {
                delay(LAUNCH_REDISCOVER_DELAY_MS)
                runDiscoveryRound()
            }
        }
    }

    // ---- Demo Switch does not answer: adb diagnosis (demo-switch-control.md「Transport and lifecycle」) ----

    /**
     * Diagnoses the selected [ip] once per period without a Demo Switch answer ([portDiagnosedIp]), when adb is
     * connected. Only reads (dumpsys / pidof / logcat); nothing is stopped without the user's button.
     */
    private fun maybeDiagnosePort(ip: String) {
        if (!foreground || ip != selectedIp || portDiagnosedIp == ip || portActionRunning) return
        if (selectedQuest?.adb != AdbState.CONNECTED) return
        portDiagnosedIp = ip
        scope.launch { diagnosePort(ip) }
    }

    /**
     * The front app (topResumedActivity) is a known demo (Hub included) that does not answer: lists the other known demos
     * still running and reads the front app's last Demo Switch log lines, then shows the cause ([PortDiagnosis.classify]).
     */
    private suspend fun diagnosePort(ip: String) {
        val label = quests.firstOrNull { it.ip == ip }?.label ?: ip
        val top = adbShell(ip, PortDiagnosis.TOP_ACTIVITY_COMMAND)?.output ?: return
        val front = PortDiagnosis.frontDemo(top)
        if (front == null) {
            fileLog("$label $ip Demo Switch 応答なし: 前面は既知のデモではありません（${top.trim().take(160)}）")
            return
        }
        if (portDiagnosedIp != ip) return
        portStatus = "${front.label} が Demo Switch に応答しません。原因を調べています…" to false
        val running = adbShell(ip, PortDiagnosis.runningOthersCommand(front.packageName))?.output
            ?.let { PortDiagnosis.parseRunning(it, front.packageName) }
        val log = adbShell(ip, PortDiagnosis.logCommand(front.packageName))?.output
        // It answered, or another HMD was selected, in the meantime: nothing to show.
        if (portDiagnosedIp != ip || ip != selectedIp) return
        if (running == null || log == null) {
            portStatus = "" to false
            return
        }
        val lines = PortDiagnosis.relevantLines(log)
        val cause = PortDiagnosis.classify(lines, running)
        portFront = front
        portStatus = "${front.label} が応答しません: ${PortDiagnosis.text(cause)}" to true
        portAction = if (cause is PortCause.BackgroundDemo) PortAction.STOP_BACKGROUND else PortAction.NONE
        fileLog("$label $ip Demo Switch 診断: 前面 ${front.packageName}、裏 ${running.joinToString(" ") { it.packageName }.ifEmpty { "なし" }}" +
            "、ログ ${lines.takeLast(PortDiagnosis.TAIL_LINES).joinToString(" | ").ifEmpty { "なし" }}")
    }

    /** The selected HMD answered Demo Switch: the diagnosis no longer applies (a running button keeps its own text). */
    private fun onSelectedAnswered() {
        if (portDiagnosedIp != null || portStatus.first.isNotEmpty()) resetPortDiagnosis()
    }

    /** Starts a new diagnosis period; [force] also while a button runs (another HMD selected). */
    private fun resetPortDiagnosis(force: Boolean = false) {
        if (portActionRunning && !force) return
        portDiagnosedIp = null
        portFront = null
        portStatus = "" to false
        portAction = PortAction.NONE
    }

    /**
     * 「裏のデモを止める」: force-stops every known demo except the one in front, then waits a few seconds for Demo Switch.
     * The receiver retries its bind while in front, so no restart is needed; when no answer comes (a receiver that gave
     * up its retry), 「前面のアプリを再起動」 is offered.
     */
    fun stopBackgroundDemos() {
        val front = portFront ?: return
        runPortAction("裏のデモを止める", DemoCatalog.stopOtherDemosCommand(front.packageName), front,
            "裏のデモを止めました。${front.label} の応答を待っています…", PORT_STOP_WAIT_MS,
            "${front.label} の応答が戻りません（受信側の版が古く、ポートの再試行を止めている可能性）。前面のアプリを再起動してください")
    }

    /** 「前面のアプリを再起動」: force-stops the demo in front (and the other demos) and starts it again (the Hub: the Hub). */
    fun restartFrontApp() {
        restartApp(portFront ?: return)
    }

    /**
     * 「前面のアプリを再起動」 without a diagnosis (after writing the device address): finds the known demo in front over adb,
     * then runs the same restart. The progress shows in [portStatus].
     */
    fun restartFrontAppByAdb() {
        val quest = selectedQuest ?: return
        if (portActionRunning || quest.adb != AdbState.CONNECTED) return
        val ip = quest.ip
        scope.launch {
            val top = adbShell(ip, PortDiagnosis.TOP_ACTIVITY_COMMAND)?.output ?: return@launch
            if (ip != selectedIp) return@launch
            val front = PortDiagnosis.frontDemo(top)
            if (front == null) {
                portStatus = "前面は既知のデモではありません" to false
                return@launch
            }
            restartApp(front)
        }
    }

    private fun restartApp(front: DemoApp) {
        runPortAction("${front.label} を再起動", DemoCatalog.restartCommand(front), front,
            "${front.label} を再起動しました。応答を待っています…", PORT_RESTART_WAIT_MS,
            "再起動しても ${front.label} が応答しません")
    }

    private fun runPortAction(content: String, command: String, front: DemoApp, waiting: String, waitMs: Long, noAnswer: String) {
        val quest = selectedQuest ?: return
        if (portActionRunning || quest.adb != AdbState.CONNECTED) return
        val ip = quest.ip
        portActionRunning = true
        portStatus = "$content…" to false
        scope.launch {
            try {
                val logId = addLog(quest.label, "$content（adb）", null, LogState.SENT)
                val response = adbShell(ip, command)
                if (response == null) {
                    updateLog(logId) { it.copy(state = LogState.ERROR, detail = "adb 接続が切れました") }
                    if (ip == selectedIp) portStatus = "adb 接続が切れました" to true
                    return@launch
                }
                val summary = response.allOutput.lineSequence().map { it.trim() }.filter { it.isNotEmpty() }.lastOrNull()?.take(120) ?: ""
                val ok = response.exitCode == 0
                updateLog(logId) {
                    it.copy(state = if (ok) LogState.READY else LogState.FAILED, detail = "exit ${response.exitCode}${if (summary.isEmpty()) "" else " / $summary"}")
                }
                if (ip == selectedIp) portStatus = waiting to false
                val answered = waitForDemoSwitch(ip, waitMs)
                if (ip != selectedIp) return@launch
                if (answered != null) {
                    portDiagnosedIp = null
                    portFront = null
                    portAction = PortAction.NONE
                    portStatus = "${DemoCatalog.labelFor(answered)} が応答しました" to false
                    addLog(quest.label, "Demo Switch の応答が戻りました（${DemoCatalog.labelFor(answered)}）", null, LogState.INFO)
                    // A restarted Hub has read its device address file again: its HUB_SETTINGS player / group may have changed.
                    if (answered == DemoCatalog.HUB_ID) readHubSettings()
                } else {
                    portStatus = noAnswer to true
                    portAction = PortAction.RESTART_FRONT
                    addLog(quest.label, "$content の後", null, LogState.NO_RESPONSE, "${front.label} が Demo Switch に応答しません")
                }
            } finally {
                portActionRunning = false
            }
        }
    }

    /** A unicast DISCOVER to [ip] every [PORT_POLL_MS] for at most [waitMs]; the demo ID that answered, or null. */
    private suspend fun waitForDemoSwitch(ip: String, waitMs: Long): String? {
        val deadline = platform.monotonicMs() + waitMs
        while (platform.monotonicMs() < deadline) {
            val config = authConfig
            if (!config.canSend) return null
            probeForegroundDemo(ip, config)?.let { return it }
            delay(PORT_POLL_MS)
        }
        return null
    }

    // ---- Wi-Fi adb over USB -------------------------------------------------------------------------

    /** From the main screen / settings: starts at once when a Quest is already plugged in, else says what to do. */
    fun openUsbDialog() {
        showUsbDialog()
        if (usbAdbRunning) return
        val link = usbLink
        if (link == UsbLink.HOST_QUEST && !usbAutoStartBlocked()) enableWifiAdbOverUsb() else usbAdbStatus = usbIdleStatus(link)
    }

    private fun showUsbDialog() {
        usbCloseJob?.cancel()
        usbDialogOpen = true
        refreshUsbLink()
    }

    fun closeUsbDialog() {
        usbCloseJob?.cancel()
        usbDialogOpen = false
        usbAttempted = false
        usbDeviceDetail = ""
    }

    /** Status area before a run: the fix for a peripheral-side phone / USB debugging off, or how it starts. */
    private fun usbIdleStatus(link: UsbLink): Pair<String, Boolean> = platform.usb.idleStatus(link)

    /** Running, under 20 s since the last success, or that success's Wi-Fi connection is up. */
    private fun usbAutoStartBlocked(): Boolean {
        val sinceSuccess = System.currentTimeMillis() - lastUsbSuccessAtMs
        val connectedAfterSuccess = lastUsbSuccessIp?.let { ip -> quests.firstOrNull { it.ip == ip }?.adb == AdbState.CONNECTED } == true
        return usbAdbRunning || sinceSuccess < USB_REATTACH_IGNORE_MS || connectedAfterSuccess
    }

    /**
     * The USB link was read again (watch / foreground). A phone on the peripheral side gets no ATTACHED, so the
     * dialog is brought up once per such connection with the fix; while it is open, a [changed] link to a
     * problem state shows its fix. Nothing is touched during a run or while "完了" is on screen.
     */
    private fun onUsbLink(link: UsbLink, changed: Boolean) {
        if (link != UsbLink.PERIPHERAL) peripheralPrompted = false
        if (!foreground || usbAdbRunning || usbCloseJob?.isActive == true) return
        // Only when a USB recovery is expected (the Quest refused Wi-Fi adb): a phone charging from a PC is also on
        // the peripheral side and must not get this dialog.
        if (link == UsbLink.PERIPHERAL && !peripheralPrompted && wifiAdbOff) {
            peripheralPrompted = true
            fileLog("USB: ${DEVICE_WORD}が周辺機器側のためダイアログを表示")
            showUsbDialog()
            usbAdbStatus = usbIdleStatus(link)
        } else if (usbDialogOpen && changed && (link == UsbLink.PERIPHERAL || link == UsbLink.HOST_NO_ADB)) {
            usbAdbStatus = usbIdleStatus(link)
        }
    }

    /**
     * A Quest (ADB interface) was plugged in: the activity intent, or the watch while the dialog is open.
     * Starts at once unless a run is going, the last success is under 20 s old (tcpip restarts adbd, which
     * re-enumerates and sends ATTACHED again) or its Wi-Fi connection is up.
     */
    fun onUsbDeviceAttached() {
        if (usbAutoStartBlocked()) {
            fileLog("USB: Quest の接続を検出（自動開始なし: 実行中=$usbAdbRunning 成功から ${(System.currentTimeMillis() - lastUsbSuccessAtMs) / 1000} 秒）")
            refreshUsbLink()
            return
        }
        showUsbDialog()
        enableWifiAdbOverUsb()
    }

    /** Reads what the platform tells about the USB link. */
    private fun refreshUsbLink(): UsbLink {
        val link = platform.usb.readLink()
        if (link != usbLink) fileLog("USB の状態: ${platform.usb.statusText(link)}")
        usbLink = link
        return link
    }

    /**
     * Follows USB / power changes while the app is in the foreground: keeps the USB status line current and
     * catches a phone on the peripheral side, which never receives ATTACHED.
     */
    private fun startUsbWatch() {
        platform.usb.startWatch { attached ->
            val previous = usbLink
            val link = refreshUsbLink()
            if (attached && link == UsbLink.HOST_QUEST) onUsbDeviceAttached()
            else onUsbLink(link, changed = link != previous)
        }
    }

    private fun stopUsbWatch() = platform.usb.stopWatch()

    /** The USB dialog's wording on this platform. */
    val usbTexts: UsbTexts get() = platform.usb.texts

    /** The USB dialog's status line on this platform. */
    val usbStatusText: String get() = platform.usb.statusText(usbLink)

    /**
     * Runs `adb tcpip 5555` on a directly connected Quest (skipped when already on; how depends on the platform),
     * checks that its Wi-Fi IP is on this device's subnet, then connects over Wi-Fi adb with retries.
     */
    fun enableWifiAdbOverUsb() {
        if (usbAdbRunning) return
        usbAdbRunning = true
        usbAttempted = true
        usbCloseJob?.cancel()
        scope.launch {
            try {
                val link = refreshUsbLink()
                val result = platform.usb.enableWifiAdb(link, object : UsbProgress {
                    override fun status(text: String) {
                        scope.launch(Dispatchers.Main.immediate) { if (usbAdbRunning) usbAdbStatus = text to false }
                    }
                    override fun deviceDetail(text: String) {
                        scope.launch(Dispatchers.Main.immediate) { usbDeviceDetail = text }
                    }
                    override fun log(line: String) {
                        scope.launch(Dispatchers.Main.immediate) { fileLog("USB: $line") }
                    }
                })
                onUsbWifiAdbEnabled(result)
            } catch (e: UsbAdbException) {
                usbAdbStatus = (e.message ?: "") to true
                addLog("USB", "Quest と USB でつなぐ", null, LogState.ERROR, e.message ?: "")
            } finally {
                usbAdbRunning = false
            }
        }
    }

    private fun onUsbWifiAdbEnabled(result: UsbWifiAdbResult) {
        val ip = result.ip
        lastUsbSuccessAtMs = System.currentTimeMillis()
        lastUsbSuccessIp = ip
        addLog("USB", "USB で Wi-Fi adb を有効化 $ip", null, LogState.READY,
            "${result.ip}/${result.prefixLength} SSID ${result.ssid.ifEmpty { "不明" }}${if (result.alreadyEnabled) "・すでに有効（tcpip 省略）" else ""}")
        val ssid = result.ssid.ifEmpty { "SSID 不明" }
        usbQuestDiag = "USB: Quest $ip/${result.prefixLength} $ssid"
        // Wi-Fi adb cannot work across networks: say so instead of timing out on the Wi-Fi connect.
        val local = platform.network.localIpv4()
        val mismatch = when {
            // Here the phone is the one to fix, not the Quest.
            local == null -> "${DEVICE_WORD}が Wi-Fi に繋がっていません。${DEVICE_WORD}を Quest と同じ Wi-Fi（$ssid）に繋いでください"
            !DemoSwitchSocket.inSubnet(ip, local.address.address, local.prefixLength) ->
                "Quest は別のネットワークにいます（Quest $ip $ssid / $DEVICE_WORD ${local.address.hostAddress}/${local.prefixLength}）。Quest の Wi-Fi を確認してください"
            else -> null
        }
        if (mismatch != null) {
            val text = mismatch
            usbAdbStatus = text to true
            addLog("USB", "Wi-Fi 接続を中止", null, LogState.ERROR, text)
            return
        }
        if (quests.none { it.ip == ip }) quests.add(QuestState(ip, nextLabel()))
        if (selectedIp != ip) changeSelection(ip)
        // Same headset seen before on another IP (e.g. the venue's DHCP): its HMD #n carries over and the old entry goes.
        if (result.serial.isNotEmpty()) adoptSerial(ip, result.serial)
        wifiAdbOff = false
        usbAdbStatus = "完了。ケーブルを外してください（Quest $ip/${result.prefixLength} $ssid）" to false
        // Keep the dialog up long enough to read the result.
        usbCloseJob = scope.launch {
            delay(USB_DONE_CLOSE_MS)
            closeUsbDialog()
        }
        connectAfterUsb(ip)
    }

    /**
     * Wi-Fi adb connect after the USB step: PortClosed right after tcpip means adbd is not listening yet, so it is retried
     * like "no answer" ([connectWithRetry]), starting [USB_WIFI_FIRST_DELAY_MS] after the step.
     */
    private fun connectAfterUsb(ip: String) {
        // Any old Wi-Fi connection to this IP died with the adbd restart.
        adbJob?.cancel()
        adbConnections.remove(ip)?.close()
        updateQuest(ip) { it.copy(adb = AdbState.CONNECTING) }
        setAdbMessage("Wi-Fi adb を有効にしました。接続します…")
        adbJob = scope.launch {
            val (result, answered) = connectWithRetry(ip, retryPortClosed = true, sleepHint = true, firstDelayMs = USB_WIFI_FIRST_DELAY_MS)
            if (!answered) {
                // USB worked, so Wi-Fi adb is on: the problem is the path, not the headset. No "USB で有効化" here.
                addLog(quests.firstOrNull { it.ip == ip }?.label ?: ip, "adb 接続 $ip", null, LogState.ERROR, result.toString())
                if (ip == selectedIp) wifiAdbOff = false
                adbFailed(ip, manual = true, "USB での有効化は成功しました。${DEVICE_WORD}から Quest に届きません（同じ Wi-Fi か、ルーターの端末間通信の遮断を確認）")
            } else {
                handleAdbResult(ip, result, manual = true)
            }
        }
    }

    // ---- mirror ------------------------------------------------------------------------------------

    fun changeMirrorEnabled(enabled: Boolean) {
        mirrorEnabled = enabled
        settings.mirrorEnabled = enabled
        mirrorRetryJob?.cancel()
        if (!enabled) stopMirror()
        updateMirror()
    }

    fun updateMirrorSettings(value: MirrorSettings) {
        mirrorSettings = value
        settings.mirrorSettings = value
        if (mirrorSession != null) {
            stopMirror()
            updateMirror()
        }
    }

    /** The video output exists now (Android: the SurfaceView's surface was created). */
    fun onMirrorSinkAvailable(factory: () -> VideoSink) {
        mirrorSinkFactory = factory
        updateMirror()
    }

    /** Called from SurfaceHolder.Callback.surfaceDestroyed: the decoder must stop before returning. */
    fun onMirrorSinkDestroyed() {
        stopMirror()
        mirrorSinkFactory = null
    }

    private fun updateMirror() {
        if (mirrorSession != null) return
        if (!mirrorEnabled) { mirrorStatus = "ミラー停止中"; return }
        if (!foreground) return
        val ip = selectedIp ?: run { mirrorStatus = "Quest を選択してください"; return }
        val sinkFactory = mirrorSinkFactory ?: return
        if (adbConnections[ip]?.dadb == null || selectedQuest?.adb != AdbState.CONNECTED) { mirrorStatus = "adb 接続後に表示します"; return }
        mirrorStatus = "ミラー開始中…"
        var session: MirrorSession? = null
        val wake = wakePayload()
        val relayRole = when (platform.mirrorRelayMode) {
            MirrorRelayMode.JOIN -> RelayRole.Join
            MirrorRelayMode.HOST -> RelayRole.Host(ip) { Dadb.create(ip, QuestAdb.PORT, keyPair, QuestAdb.CONNECT_TIMEOUT_MS, RELAY_NOTE_READ_TIMEOUT_MS) }
        }
        session = MirrorSession({
            // The mirror's own adb connection gets the same wake-up as the control one.
            wake?.let { QuestWake.wakeBlocking(ip, it) }
            Dadb.create(ip, QuestAdb.PORT, keyPair, QuestAdb.CONNECT_TIMEOUT_MS, 0)
        },
            { platform.openAsset("scrcpy-server.jar") }, mirrorSettings, sinkFactory(),
            object : MirrorSession.Listener {
                override fun onVideoSize(width: Int, height: Int) {
                    scope.launch(Dispatchers.Main) {
                        if (mirrorSession === session) { mirrorVideoSize = width to height; mirrorStatus = "" }
                    }
                }

                override fun onError(message: String) {
                    scope.launch(Dispatchers.Main) {
                        if (mirrorSession !== session) return@launch
                        mirrorStatus = "ミラーエラー: $message"
                        stopMirror()
                        scheduleMirrorRetry()
                    }
                }

                override fun onRoute(route: MirrorRoute) {
                    if (platform.mirrorRelayMode != MirrorRelayMode.JOIN) return
                    scope.launch(Dispatchers.Main) {
                        if (mirrorSession === session) mirrorRouteText = mirrorRouteLabel(route)
                    }
                }

                override fun onRelayClients(count: Int?) {
                    scope.launch(Dispatchers.Main) {
                        if (mirrorSession === session) mirrorRouteText = relayClientsLabel(count)
                    }
                }
            }, relayRole)
        mirrorSession = session
        session!!.start()
    }

    private fun stopMirror() {
        mirrorSession?.stop()
        mirrorSession = null
        mirrorRouteText = ""
    }

    private fun mirrorRouteLabel(route: MirrorRoute) = when (route) {
        MirrorRoute.VIA_PC -> "PC 経由で受信中"
        MirrorRoute.DIRECT -> "Quest から直接受信中"
        MirrorRoute.DIRECT_PC_UNREACHABLE -> "PC に届かないため直接受信中（Quest の負荷増）"
        MirrorRoute.DIRECT_PC_TOO_HEAVY -> "PC の画質を再生できず直接受信中（Quest の負荷増）"
    }

    private fun relayClientsLabel(count: Int?) = when (count) {
        null -> "スマホへの中継を開始できません"
        0 -> "スマホへの中継: 接続なし"
        else -> "スマホへ中継中（$count 台）"
    }

    fun retryMirror() {
        mirrorRetryJob?.cancel()
        stopMirror()
        updateMirror()
    }

    /** Where the platform retries by itself ([RemotePlatform.mirrorRetryMs]): again until it runs or the mirror is turned off. */
    private fun scheduleMirrorRetry() {
        val interval = platform.mirrorRetryMs ?: return
        mirrorRetryJob?.cancel()
        mirrorRetryJob = scope.launch {
            delay(interval)
            if (mirrorEnabled && mirrorSession == null) updateMirror()
        }
    }

    // ---- display ---------------------------------------------------------------------------------

    fun setKeepScreenOnSetting(value: Boolean) {
        keepScreenOn = value
        settings.keepScreenOn = value
    }

    fun setShowEditorsSetting(value: Boolean) {
        showEditors = value
        settings.showEditors = value
    }

    fun setPauseBoundaryOnConnectSetting(value: Boolean) {
        pauseBoundaryOnConnect = value
        settings.pauseBoundaryOnConnect = value
    }

    private companion object {
        const val DISCOVERY_INTERVAL_MS = 5_000L
        const val DISCOVERY_WINDOW_MS = 700L
        const val CONTROL_TIMEOUT_MS = 5_000L
        const val SWITCH_TIMEOUT_MS = 20_000L
        const val BATTERY_INTERVAL_MS = 30_000L
        /** Shell keepalive while adb is connected: keeps the Quest's Wi-Fi out of power save. */
        const val KEEPALIVE_INTERVAL_MS = 20_000L
        const val RELAY_NOTE_READ_TIMEOUT_MS = 5_000
        const val LAUNCH_REDISCOVER_DELAY_MS = 3_000L
        const val MAX_LOGS = 20
        const val FOLLOW_AUTH_WAIT_MS = 3_000L
        const val QUERY_TIMEOUT_MS = 1_500L
        /** A fresh STATE before a Hub write ([fetchState]): wait per QUERY, and how many QUERYs. */
        const val STATE_WAIT_MS = 1_200L
        const val STATE_ATTEMPTS = 3
        /** DISCOVERs when no STATE came ([checkHubFront]). */
        const val PROBE_ATTEMPTS = 3
        const val PRESET_GET_TIMEOUT_MS = 1_500L
        const val PRESET_GET_ATTEMPTS = 3
        const val ACTION_PRESET_SET = "preset_set"
        const val ACTION_PRESET_START = "preset_start"
        const val ACTION_HUB_SETTINGS_SET = "hub_settings_set"
        const val ACTION_HUB_START = "hub_start"
        const val ACTION_DEMO_SETTINGS_SET = "demo_settings_set"
        /** Hub-only commands whose FAILED is worded by [HubPresets.failureText]. */
        val HUB_COMMAND_ACTIONS = setOf(ACTION_PRESET_SET, ACTION_PRESET_START, ACTION_HUB_SETTINGS_SET, ACTION_HUB_START, ACTION_DEMO_SETTINGS_SET)
        /** A one-demo start (デモタブの「起動」) after a SWITCH to the Hub: how long to wait for its STATE, and how often to ask. */
        const val HUB_FRONT_WAIT_MS = 10_000L
        const val HUB_FRONT_POLL_MS = 1_000L
        const val ADB_RESCAN_INTERVAL_MS = 30_000L
        /** After 「裏のデモを止める」 (the receiver retries its bind every second) / 「前面のアプリを再起動」 (app start). */
        const val PORT_STOP_WAIT_MS = 6_000L
        const val PORT_RESTART_WAIT_MS = 20_000L
        const val PORT_POLL_MS = 1_000L
        /** tcpip restarts adbd, which re-enumerates on USB and sends ATTACHED again. */
        const val USB_REATTACH_IGNORE_MS = 20_000L
        const val USB_WIFI_FIRST_DELAY_MS = 1_500L
        const val USB_DONE_CLOSE_MS = 3_000L
        const val NOTICE_CLEAR_MS = 15_000L
        const val NOT_FOREGROUND_TEXT = "Quest のデモが前面にありません（HMD 内でメニューや一時停止を閉じてください）"
    }
}
