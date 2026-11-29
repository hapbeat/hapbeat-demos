#include "HapbeatDemoSessionPause.h"
#include "HapbeatDemoSessionLog.h"
#include "HeadMountedDisplayTypes.h"
#include "Misc/ConfigCacheIni.h"
#include "Dom/JsonObject.h"
#include "Serialization/JsonReader.h"
#include "Serialization/JsonSerializer.h"

// Names are unique within the module: unity builds merge this file with the other parsers.
namespace
{
    // T-Rex development pause (TrexXRInteraction ProcessDebugPause): palm within 60 deg of the eye direction,
    // pinch closes at 1.5 cm and stays closed up to 3 cm (until the shape is let go, also after it has fired).
    constexpr float FacingDot=.5f, PinchStart=1.5f, PinchKeep=3.f;
    bool RejectDemoInput(FString& Error,const TCHAR* What) {Error=What;return false;}
}

bool FHapbeatDemoInput::Parse(const FString& Json,FHapbeatDemoInput& Out,FString& Error)
{
    if(FTCHARToUTF8(*Json).Length()>MaxJsonBytes) return RejectDemoInput(Error,TEXT("larger than 1024 bytes"));
    TSharedPtr<FJsonObject> O;
    if(!FJsonSerializer::Deserialize(TJsonReaderFactory<>::Create(Json),O)||!O.IsValid()) return RejectDemoInput(Error,TEXT("not a JSON object"));
    for(const auto& Pair:O->Values)
        if(Pair.Key!=TEXT("version")&&Pair.Key!=TEXT("pause_gesture")) return RejectDemoInput(Error,TEXT("unknown field"));
    const TSharedPtr<FJsonValue>* Version=O->Values.Find(TEXT("version"));
    if(!Version||!Version->IsValid()||(*Version)->Type!=EJson::Number||(*Version)->AsNumber()!=1) return RejectDemoInput(Error,TEXT("version"));
    const TSharedPtr<FJsonValue>* Gesture=O->Values.Find(TEXT("pause_gesture"));
    if(!Gesture||!Gesture->IsValid()||(*Gesture)->Type!=EJson::Boolean) return RejectDemoInput(Error,TEXT("pause_gesture"));
    Out.bPauseGesture=(*Gesture)->AsBool();
    return true;
}

bool FHapbeatPauseSettings::ParseGesture(const FString& Text,EHapbeatPauseGesture& Out)
{
    if(Text.Equals(TEXT("SystemMenu"),ESearchCase::IgnoreCase)) {Out=EHapbeatPauseGesture::SystemMenu;return true;}
    if(Text.Equals(TEXT("PalmPinchHold"),ESearchCase::IgnoreCase)) {Out=EHapbeatPauseGesture::PalmPinchHold;return true;}
    return false;
}

FHapbeatPauseSettings FHapbeatPauseSettings::Load()
{
    FHapbeatPauseSettings S;
    if(!GConfig) return S;
    GConfig->GetBool(TEXT("HapbeatDemoSession.Pause"),TEXT("Enabled"),S.bEnabled,GGameIni);
    FString Gesture;
    if(GConfig->GetString(TEXT("HapbeatDemoSession.Pause"),TEXT("Gesture"),Gesture,GGameIni)&&!ParseGesture(Gesture,S.Gesture))
        UE_LOG(LogHapbeatDemoSession,Warning,TEXT("DEMO_SESSION_PAUSE unknown Gesture=%s (SystemMenu is used)"),*Gesture);
    S.HoldSeconds=S.Gesture==EHapbeatPauseGesture::SystemMenu?SystemMenuHoldSeconds:PalmPinchHoldSeconds;
    float Hold=0;
    if(GConfig->GetFloat(TEXT("HapbeatDemoSession.Pause"),TEXT("HoldSeconds"),Hold,GGameIni)) {
        if(Hold>0) S.HoldSeconds=Hold;
        else UE_LOG(LogHapbeatDemoSession,Warning,TEXT("DEMO_SESSION_PAUSE HoldSeconds=%g ignored (%g is used)"),Hold,S.HoldSeconds);
    }
    return S;
}

bool FHapbeatPauseInput::SetLeftHand(const FXRHandTrackingState& S)
{
    bLeftHand=S.bValid&&S.TrackingStatus==ETrackingStatus::Tracked&&S.HandKeyLocations.Num()==EHandKeypointCount;
    LeftHand=bLeftHand?S.HandKeyLocations:TArray<FVector>();
    return bLeftHand;
}

bool FHapbeatPauseDetector::IsPalmPinch(TConstArrayView<FVector> K,const FVector& Eye,float PinchCm)
{
    if(K.Num()!=EHandKeypointCount) return false;
    auto At=[&](EHandKeypoint Joint){return K[int32(Joint)];};
    // Left hand: forward x index-side points out of the back of the hand, so the palm normal is its negative.
    const FVector Palm=-FVector::CrossProduct(At(EHandKeypoint::MiddleProximal)-At(EHandKeypoint::Wrist),
        At(EHandKeypoint::IndexProximal)-At(EHandKeypoint::LittleProximal)).GetSafeNormal();
    const bool bFacing=FVector::DotProduct(Palm,(Eye-At(EHandKeypoint::Palm)).GetSafeNormal())>FacingDot;
    return bFacing&&FVector::Distance(At(EHandKeypoint::ThumbTip),At(EHandKeypoint::IndexTip))<PinchCm;
}

bool FHapbeatPauseDetector::Update(const FHapbeatPauseInput& In,float Dt)
{
    const bool bPressed=In.bMenuButton&&!bMenuDown;
    bMenuDown=In.bMenuButton;
    if(!bHandGesture) return bPressed;
    const bool bHandMenu=Gesture==EHapbeatPauseGesture::SystemMenu&&In.bHandMenu;
    const bool bHandPressed=bHandMenu&&!bHandMenuDown;
    bHandMenuDown=bHandMenu;
    bPinching=In.bLeftHand&&IsPalmPinch(In.LeftHand,In.Eye,bPinching?PinchKeep:PinchStart);
    if(!bPinching) Hold=0;
    // The held shape and the runtime's menu flag are one gesture: it is over when both are off.
    if(!bPinching&&!bHandMenu) {bArmed=true;return bPressed;}
    if(!bArmed) return bPressed;
    if(bPinching) Hold+=Dt;
    if(bHandPressed||Hold>=HoldSeconds) {Hold=0;bArmed=false;return true;}
    return bPressed;
}

void FHapbeatPauseDetector::Reset()
{
    // A button still held or a pinch still made does not fire again until it is released.
    bArmed=false;Hold=0;
}
