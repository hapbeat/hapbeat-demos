#pragma once
#include "CoreMinimal.h"
#include "Subsystems/GameInstanceSubsystem.h"
#include "Tickable.h"
#include "HapbeatDemoSessionTicket.h"
#include "HapbeatDemoSwitchReceiver.h"
#include "HapbeatDemoSessionPause.h"
#include "HapbeatDemoSessionHandoff.h"
#include "HapbeatDemoSessionSubsystem.generated.h"

class AHapbeatDemoSessionUi;
class APlayerController;
class APawn;
class UActorComponent;
struct FHapbeatSessionPointerInput;

DECLARE_MULTICAST_DELEGATE_OneParam(FHapbeatDemoSessionFlag,bool);

/** Who handles a Demo Switch CONTROL action (UHapbeatDemoSessionSubsystem::RouteControl). */
enum class EHapbeatControlRoute : uint8
{
    /** FAILED/not_allowed. */
    NotAllowed,
    /** The demo's RegisterControl handler. */
    Registered,
    /** The plugin's own: haptics_* (with supports.haptics_toggle), recenter, recenter_ui_*. */
    Plugin,
    /** menu_open / menu_close without a registered handler: the shared pause panel. */
    SharedPause,
    /** restart without a registered handler: the shared pause's 最初からやり直す. */
    SharedRestart,
    /** session_next: the panels' 次へ / デモを終了 (in a session); READY once this runtime has left the foreground. */
    SessionNext,
    /** session_retry: the completion panel's もう一度 (while it offers it). */
    SessionRetry,
};

/**
 * Demo Session runtime (repos-core/hapbeat-contracts/specs/demo-session.md) and the Demo Switch receiver.
 *
 * At start it reads this APK's descriptor and the launching Intent's session ticket. A valid ticket whose
 * steps[index] is this demo enables session mode: the demo calls ShowCompletion() on its own completion
 * event, the completion panel then offers "もう一度" (OnRestartRequested) and "次へ" / "デモを終了", which
 * starts the next runtime and ends this one. Without a ticket the demo runs as before.
 *
 * Haptics ON/OFF (OnHapticsChanged) starts ON. With descriptor supports.haptics_toggle, the in-view button
 * shows while IsHapticsUiVisible() (ticket haptics_ui, or Demo Switch CONTROL haptics_ui_show/hide).
 *
 * The demo registers its CONTROL actions (restart / menu_open / menu_close / tutorial_start) with RegisterControl.
 * Without a registered handler, menu_open / menu_close open / close the shared pause and restart is the pause's
 * 最初からやり直す, when the shared pause is enabled (RouteControl). session_next / session_retry are the panels' 次へ /
 * もう一度. This plugin draws no shared hands and is not the Hub: hand_style_* and hub_top / hub_replay are refused.
 * QUERY is answered with GetSwitchState().
 *
 * 視線をリセット: the in-view button (shown while IsRecenterUiVisible(): ticket recenter_ui, or CONTROL
 * recenter_ui_show/hide) and CONTROL recenter call the demo's own start alignment (SetRecenterHandler), or else
 * turn and move the player's pawn so that the head is at the pawn's start location, facing its start yaw, with the
 * eyes TargetEyeHeightCm above it (every demo puts the eyes at the same height, whatever the wearer's height and the
 * headset's floor setting).
 *
 * Shared pause (demos without a menu of their own, [HapbeatDemoSession.Pause] in DefaultGame.ini): the left menu
 * gesture / controller menu button (FHapbeatPauseDetector) opens a panel in front of the head with 再開 /
 * 最初からやり直す / 次へ (or デモを終了; session only) / Hub に戻る, with or without a session. The demo stops its
 * game, navigation voice and haptics on OnPauseChanged. While the pause is open the posed hand meshes
 * (UPoseableMeshComponent) of the player's pawn and of actors attached to it tick even when the world is paused.
 * The per-device hapbeat-demo-input.json (FHapbeatDemoInput, read once at start) can turn the hand gesture off;
 * the menu button, the panel's 再開 and CONTROL menu_open / menu_close still work.
 *
 * Starting the next runtime (or the Hub) ends this demo only once it has gone to the background
 * (FHapbeatLaunchHandoff); a system recenter (FCoreDelegates::VRHeadsetRecenter) puts open panels back in front
 * of the head.
 *
 * After the Hapbeat SDK subsystem has initialized, the per-device address file (hapbeat-device.json in the app's
 * external files directory) is read once and its axes are set as the SDK's address override (not persisted).
 */
UCLASS()
class HAPBEATDEMOSESSION_API UHapbeatDemoSessionSubsystem : public UGameInstanceSubsystem, public FTickableGameObject
{
    GENERATED_BODY()
public:
    static UHapbeatDemoSessionSubsystem* Get(const UObject* WorldContext);

    virtual void Initialize(FSubsystemCollectionBase& Collection) override;
    virtual void Deinitialize() override;
    virtual void Tick(float DeltaTime) override;
    virtual TStatId GetStatId() const override;
    virtual ETickableTickType GetTickableTickType() const override {return IsTemplate()?ETickableTickType::Never:ETickableTickType::Always;}
    virtual bool IsTickableWhenPaused() const override {return true;}
    virtual UWorld* GetTickableGameObjectWorld() const override;

    bool HasDescriptor() const {return bHasDescriptor;}
    const FHapbeatDemoSessionDescriptor& GetDescriptor() const {return Descriptor;}
    bool IsSessionActive() const {return bSessionActive;}
    /** Effective value of an active option of this demo (ticket value or descriptor default); empty when unknown. */
    FString GetOption(const FString& Id) const {return Options.FindRef(Id);}
    int32 GetStepIndex() const {return bSessionActive?Ticket.Index:0;}
    int32 GetStepCount() const {return bSessionActive?Ticket.Steps.Num():0;}
    /**
     * How this runtime sends its haptics (specs/demo-session.md, 触覚の送り方). Only for a descriptor that lists "fire":
     * in session mode the ticket's value (omitted = "stream"), kept on the device; without a ticket the value the last
     * ticket brought. "stream" otherwise. At start a value is applied to the Hapbeat SDK (UHapbeatDelivery); without one
     * the SDK keeps its own default (stream, or -HapbeatDeliveryFire).
     */
    FString GetHapticsDelivery() const {return HapticsDelivery.Get(TEXT("stream"));}
    /**
     * The 触覚の送り方 to apply (as Unity's com.hapbeat.demo-switch DemoSession): unset unless the descriptor lists "fire";
     * then the ticket's value in session mode (bOutStore: keep it for launches without a ticket), else Stored (an
     * unreadable stored value is "stream"), unset when nothing was stored.
     */
    static TOptional<FString> ResolveHapticsDelivery(bool bDescriptorSupportsFire,bool bSessionActive,const FString& TicketValue,
        const TOptional<FString>& Stored,bool& bOutStore);

    /**
     * Session mode only: shows the completion panel (at the world's UHapbeatDemoSessionPanelAnchor, else in front
     * of the head) and pauses game input (OnGameplayPausedChanged). An open pause panel closes first.
     */
    void ShowCompletion();
    void HideCompletion();
    bool IsCompletionShown() const {return bCompletionShown;}
    /** True while the completion or the pause panel is up: the demo ignores its own game input. */
    bool IsGameplayPaused() const {return bCompletionShown||bPauseShown;}
    /** The shared pause is enabled for this project ([HapbeatDemoSession.Pause] Enabled=True). */
    bool IsPauseEnabled() const {return PauseSettings.bEnabled;}
    EHapbeatPauseGesture GetPauseGesture() const {return PauseDetector.Gesture;}
    /** Opens the pause panel (only when enabled, and not over the completion panel or while leaving). */
    void ShowPause();
    /** Closes the pause panel (再開). */
    void HidePause();
    bool IsPauseShown() const {return bPauseShown;}
    /**
     * Starts the Demo Hub without a ticket and ends this demo the same way as LaunchNextOrFinish. Only when the
     * Hub is installed (IsHubInstalled). On failure the pause panel shows an error and the demo stays.
     */
    void ReturnToHub();
    bool IsHubInstalled() const {return bHubInstalled;}
    /**
     * Starts steps[index+1] (or the finish runtime) with the next ticket (completion panel, the pause panel's
     * 次へ / デモを終了, or CONTROL session_next). Once this application has gone to the background: haptics off,
     * sounds and the 7710 listener stopped, then this task finishes, once. When the launch fails, or this application
     * is still in front after FHapbeatLaunchHandoff::TimeoutSeconds, the open panel shows an error and the demo stays.
     * Off Android nothing is launched (logged only). True when the launch started and the hand-over is waiting.
     */
    bool LaunchNextOrFinish();
    /** A launch is waiting for this application to go to the background, or this demo is ending. */
    bool IsLeaving() const {return bExiting||Handoff.IsWaiting();}

    bool IsHapticsEnabled() const {return bHapticsEnabled;}
    void SetHapticsEnabled(bool bEnabled);
    bool IsHapticsUiVisible() const {return bHapticsUiVisible;}
    void SetHapticsUiVisible(bool bVisible);
    bool IsRecenterUiVisible() const {return bRecenterUiVisible;}
    void SetRecenterUiVisible(bool bVisible);

    /**
     * Playback gain of the demo's narration (specs/demo-session.md, ナレーションの音量): the ticket's narration_volume
     * (50 outside a session) / 100 x NarrationCalibration, for narration lines normalized to -20 LUFS. Demos keep no
     * narration volume of their own.
     */
    UFUNCTION(BlueprintPure,Category="Hapbeat Demo Session")
    float GetNarrationGain() const {return NarrationGain(bSessionActive?Ticket.NarrationVolume:FHapbeatDemoSessionTicket::DefaultNarrationVolume);}
    /** NarrationVolume (0-100) / 100 x NarrationCalibration. */
    static float NarrationGain(int32 NarrationVolume) {return FMath::Clamp(NarrationVolume,0,100)/100.f*NarrationCalibration;}
    /**
     * Engine calibration: makes the same -20 LUFS line at the same narration_volume as loud on a Quest as in the Unity
     * demos (com.hapbeat.demo-switch has its own). 1.0 until measured on a device.
     */
    static constexpr float NarrationCalibration=1.f;

    /**
     * The demo's own start alignment for 視線をリセット (one per demo; the last one set wins). FacingYaw is the world yaw
     * the user faces: the head's for CONTROL recenter, the in-view buttons' heading for the button (the head is then
     * glancing down-left at it). The handler puts the head at the demo's start position facing its start direction,
     * with the eyes TargetEyeHeightCm above the demo's floor (EyeHeightOffset), and returns false when it could not.
     * Demos also align the height when the headset is first put on.
     */
    void SetRecenterHandler(const UObject* Owner,TFunction<bool(float FacingYaw)> Handler);
    void ClearRecenterHandler(const UObject* Owner);
    /**
     * 視線をリセット: the recenter handler, or without one the player's pawn turned about the head by StartYaw - FacingYaw
     * and moved so that the head is over its start location with the eyes TargetEyeHeightCm above it (RecenterPawn).
     * Open panels are put in front of the head.
     */
    bool RecenterView(float FacingYaw,const TCHAR* Source);
    /**
     * The pawn transform after the default recenter. The pawn's start location is the demo's floor (a pawn whose root
     * is its tracking origin on the floor); the eyes end TargetEyeHeightCm above it.
     */
    static FTransform RecenterPawn(const FTransform& Pawn,const FVector& Eye,float FacingYaw,const FVector& StartLocation,float StartYaw);
    /**
     * Eye height after 視线をリセット, in cm above the demo's floor: the same for every demo and wearer (the wearer's height
     * and the headset's floor setting are not used). Unity's com.hapbeat.demo-switch DemoEyeHeight has the same value.
     */
    static constexpr float TargetEyeHeightCm=165.f;
    /** The Z to add to the tracking origin (e.g. the pawn) so that eyes HeadHeight cm above the demo's floor end at TargetEyeHeightCm. */
    static float EyeHeightOffset(float HeadHeight) {return TargetEyeHeightCm-HeadHeight;}

    /**
     * Registers a Demo Switch CONTROL action handled by the demo; Handler returns false when it could not run.
     * recenter is the plugin's own (SetRecenterHandler) and is not registered here.
     */
    void RegisterControl(const FString& Action,const UObject* Owner,TFunction<bool()> Handler);
    void UnregisterControls(const UObject* Owner);
    /**
     * Demo Switch CONTROL routing: the plugin's own actions first, then a handler the demo registered (bRegistered),
     * then the shared pause (menu_open / menu_close) and restart, when the shared pause is enabled. Anything else,
     * e.g. tutorial_start without a registered handler, is not allowed.
     */
    static EHapbeatControlRoute RouteControl(const FString& Action,bool bRegistered,bool bPauseEnabled,bool bHapticsToggle);
    /**
     * What a Demo Switch STATE reports: haptics, the in-view buttons as drawn, the shared pause, the session step (-1 / 0
     * outside), the device model, whether this runs in the editor and the screen (completion while the completion panel
     * is up, else main). No hand_style: this plugin draws no shared hands.
     */
    FHapbeatDemoSwitchState GetSwitchState() const;

    /** "もう一度": restart the same step inside the demo (the panel is already closed). */
    FSimpleMulticastDelegate OnRestartRequested;
    /** Hapbeat output on/off. Off also stops loops and streams that are playing. */
    FHapbeatDemoSessionFlag OnHapticsChanged;
    /** IsGameplayPaused() changed: the completion or the pause panel opened (true) or closed (false). */
    FHapbeatDemoSessionFlag OnGameplayPausedChanged;
    /**
     * The pause panel opened (true) or closed (false): stop / resume the game's progress, the navigation voice
     * and haptics (the haptics on/off switch itself is unchanged). 最初からやり直す closes the pause, then
     * broadcasts OnRestartRequested.
     */
    FHapbeatDemoSessionFlag OnPauseChanged;
    /** The Demo Hub (the component Unity's Demo Switch settings also trust as demo_hub). */
    static const FHapbeatDemoSessionComponent& HubComponent();
    /** The Hub's demo_id, which READY names after a launch of the finish runtime (as the Unity runtimes do). */
    static const TCHAR* HubDemoId() {return TEXT("demo_hub");}

    /** The ticket LaunchNextOrFinish hands over (index + 1, current haptics_ui and recenter_ui). */
    FString MakeNextTicketJson() const;
private:
    void Load(const FString& DescriptorJson,bool bDescriptorRead,const FString& TicketJson,bool bTicketPresent);
    /** hapbeat-device.json -> UHapbeatSubsystem::SetAddressOverride(persist: false). Nothing without a file. */
    void ApplyDeviceAddress();
    /** hapbeat-demo-input.json (logged as HAPBEAT_DEMO_INPUT); the defaults without a file or when it is rejected. */
    static FHapbeatDemoInput LoadDemoInput();
    /** HapticsDelivery -> UHapbeatDelivery::SetDeliveryMode (when the SDK has it). Nothing while unset. */
    void ApplyHapticsDelivery();
    bool IsControlAllowed(const FString& Action) const;
    EHapbeatControlResult ExecuteControl(const FString& Action);
    FHapbeatSessionPointerInput ReadPointers(APlayerController* PlayerController) const;
    /** One frame of the pause gesture input; nothing while the application has no focus (system menu open). */
    FHapbeatPauseInput ReadPauseInput(APlayerController* PlayerController,const FVector& Eye) const;
    void SetPauseShown(bool bShown);
    /** The player's pawn (and attached actors): poseable meshes tick while the world is paused under the pause panel, restored after. */
    void KeepHandMeshesTicking(bool bPaused);
    /** "次へ：<title>" or "デモを終了" (session mode). */
    FString NextLabel() const;
    /** The next runtime (or the Hub) was started: wait for the background (FHapbeatLaunchHandoff). DemoId: the started demo. */
    void StartHandoff(const FString& DemoId);
    void UpdateHandoff(bool bBackgrounded,float Dt);
    /** Error line of the panel the launch came from (the pause panel when it is open, else the completion panel). */
    void ShowLaunchError(const FString& Text);
    /** FCoreDelegates::ApplicationWillDeactivateDelegate (Android: the activity is pausing; the game thread stops right after). */
    void OnApplicationDeactivated();
    /** FCoreDelegates::VRHeadsetRecenter (OpenXR XrEventDataReferenceSpaceChangePending). */
    void OnRecenter();
    /** This application is in the background: haptics off, sounds and the 7710 listener stopped, task finished (once). */
    void ExitAfterLaunch();
    AHapbeatDemoSessionUi* EnsureUi(UWorld* World);
    struct FControl
    {
        FString Action;
        TWeakObjectPtr<const UObject> Owner;
        TFunction<bool()> Handler;
    };
    TArray<FControl> Controls;
    TWeakObjectPtr<const UObject> RecenterOwner;
    TFunction<bool(float)> RecenterHandler;
    /** The player's pawn as it was first seen: the default recenter's start. */
    TWeakObjectPtr<APawn> StartPawn;
    FVector StartLocation=FVector::ZeroVector;
    float StartYaw=0;
    /** Components made to tick while paused by KeepHandMeshesTicking. */
    TArray<TWeakObjectPtr<UActorComponent>> PausedTickers;
    FHapbeatDemoSessionDescriptor Descriptor;
    FHapbeatDemoSessionTicket Ticket;
    TMap<FString,FString> Options;
    /** ResolveHapticsDelivery at Load. */
    TOptional<FString> HapticsDelivery;
    FHapbeatDemoSwitchReceiver Receiver;
    TWeakObjectPtr<AHapbeatDemoSessionUi> Ui;
    FHapbeatPauseSettings PauseSettings;
    FHapbeatPauseDetector PauseDetector;
    FHapbeatLaunchHandoff Handoff;
    /** The demo the waiting hand-over started (READY of a pending CONTROL session_next names it). */
    FString HandoffDemoId;
    FDelegateHandle DeactivateHandle, RecenterHandle;
    /** Seconds left in which open panels are put back in front of the head after a recenter (-1: none). */
    float RecenterSeconds=-1;
    bool bHasDescriptor=false, bSessionActive=false, bCompletionShown=false, bHapticsEnabled=true, bHapticsUiVisible=false, bRecenterUiVisible=false;
    bool bPauseShown=false, bHubInstalled=false;
    bool bInitialized=false, bExiting=false;
    /** The launch started with VR focus (OpenXR): losing it counts as going to the background. */
    bool bHandoffHadVRFocus=false;
};
