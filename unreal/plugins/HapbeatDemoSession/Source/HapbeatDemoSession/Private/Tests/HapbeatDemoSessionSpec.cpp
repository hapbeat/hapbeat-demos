#if WITH_DEV_AUTOMATION_TESTS
#include "Misc/AutomationTest.h"
#include "Misc/ScopeExit.h"
#include "Engine/World.h"
#include "Dom/JsonObject.h"
#include "Serialization/JsonReader.h"
#include "Serialization/JsonSerializer.h"
#include "HapbeatDemoSessionTicket.h"
#include "HapbeatDemoSwitchProtocol.h"
#include "HapbeatDemoSwitchReceiver.h"
#include "HapbeatDemoSessionUi.h"
#include "Components/WidgetComponent.h"
#include "HapbeatDemoSessionPanelAnchor.h"
#include "HapbeatDemoSessionPause.h"
#include "HapbeatDemoSessionHandoff.h"
#include "HapbeatDemoSessionSubsystem.h"
#include "HeadMountedDisplayTypes.h"
#include "GameFramework/Actor.h"
#include "HapbeatDemoSessionDeviceAddress.h"
#include "HapbeatConfig.h"
#include "HapbeatSubsystem.h"
#include "Engine/GameInstance.h"

namespace HapbeatDemoSessionSpecData
{
    // repos-core/hapbeat-contracts/fixtures/sample-demo-session.json (contracts 042d295).
    const TCHAR* Volley=TEXT(R"({"version":1,"demo_id":"volley","title":{"ja":"バレーボール","en":"Volleyball"},"minutes":3,"supports":{"haptics_toggle":true},
 "options":[{"id":"scene","label":{"ja":"モード","en":"Mode"},"default":"block","values":[{"value":"block","label":{"ja":"ブロック","en":"Block"}},{"value":"receive","label":{"ja":"レシーブ","en":"Receive"}}]},
  {"id":"points","label":{"ja":"点数","en":"Points"},"default":"7","when":{"scene":["block"]},"values":[{"value":"3","label":{"ja":"3点先取"}},{"value":"5","label":{"ja":"5点先取"}},{"value":"7","label":{"ja":"7点先取"}}]},
  {"id":"balls","label":{"ja":"球数","en":"Balls"},"default":"10","when":{"scene":["receive"]},"values":[{"value":"10","label":{"ja":"10球"}},{"value":"20","label":{"ja":"20球"}}]}]})");
    const TCHAR* Trex=TEXT(R"({"version":1,"demo_id":"trex-encounter","title":{"ja":"T-Rex エンカウンター","en":"T-Rex Encounter"},"minutes":3,"supports":{"haptics_toggle":true},"options":[]})");
    const TCHAR* Ticket=TEXT(R"({"version":1,"session_id":"0f3a9c2e7b1d4a56","index":1,"haptics_ui":false,
 "steps":[{"demo_id":"volley","title":"バレー ブロック 3点","package":"jp.hapbeat.volley","activity":"com.unity3d.player.UnityPlayerGameActivity","options":{"scene":"block","points":"3"},"retry":true},
  {"demo_id":"trex-encounter","title":"T-Rex","package":"com.hapbeat.trexencounter","activity":"com.epicgames.unreal.GameActivity","options":{},"retry":false}],
 "finish":{"package":"jp.hapbeat.demohub","activity":"com.unity3d.player.UnityPlayerGameActivity"}})");
    FString With(const FString& From,const FString& To) {return FString(Ticket).Replace(*From,*To);}
    /** World point of a widget pixel on a panel placed at At (+X toward the user), Depth cm in front of its face. */
    FVector PanelPoint(const FTransform& At,const FVector2D& Size,const FVector2D& Pixel,float Depth)
    {
        const float Cm=AHapbeatDemoSessionUi::PanelCmPerPixel;
        return At.GetLocation()+At.GetRotation().RotateVector(FVector(Depth,-(Pixel.X-Size.X*.5f)*Cm,-(Pixel.Y-Size.Y*.5f)*Cm));
    }
    TArray<uint8> Bytes(const FString& Json) {const FTCHARToUTF8 U(*Json);return TArray<uint8>(reinterpret_cast<const uint8*>(U.Get()),U.Length());}
    TSharedPtr<FJsonObject> Object(const FString& Json) {TSharedPtr<FJsonObject> O;FJsonSerializer::Deserialize(TJsonReaderFactory<>::Create(Json),O);return O;}
}

BEGIN_DEFINE_SPEC(FHapbeatDemoSessionSpec,"HapbeatDemoSession",EAutomationTestFlags::EditorContext|EAutomationTestFlags::EngineFilter)
END_DEFINE_SPEC(FHapbeatDemoSessionSpec)

void FHapbeatDemoSessionSpec::Define()
{
    using namespace HapbeatDemoSessionSpecData;
    Describe(TEXT("Ticket"),[this]()
    {
        It(TEXT("accepts the contract fixture for the step it names"),[this]()
        {
            FHapbeatDemoSessionTicket T;FString Error;
            TestTrue(TEXT("accepted for trex-encounter"),HapbeatDemoSession::AcceptTicket(Ticket,TEXT("trex-encounter"),T,Error));
            TestEqual(TEXT("index"),T.Index,1);TestEqual(TEXT("steps"),T.Steps.Num(),2);
            TestFalse(TEXT("retry"),T.Steps[1].bRetry);
            TestEqual(TEXT("options of step 0 kept in order"),T.Steps[0].Options.Num(),2);
        });
        It(TEXT("rejects a ticket whose step is another demo"),[this]()
        {
            FHapbeatDemoSessionTicket T;FString Error;
            TestFalse(TEXT("volley is not steps[1]"),HapbeatDemoSession::AcceptTicket(Ticket,TEXT("volley"),T,Error));
            TestFalse(TEXT("unknown demo"),HapbeatDemoSession::AcceptTicket(Ticket,TEXT("safety-mill"),T,Error));
        });
        It(TEXT("hands the last step over to finish with index + 1 and the current haptics_ui"),[this]()
        {
            FHapbeatDemoSessionTicket T;FString Error;
            TestTrue(TEXT("accepted"),HapbeatDemoSession::AcceptTicket(Ticket,TEXT("trex-encounter"),T,Error));
            TestFalse(TEXT("last step"),T.HasNextStep());
            TestEqual(TEXT("next target is finish"),T.NextTarget().Package,FString(TEXT("jp.hapbeat.demohub")));
            const FString Json=T.MakeNext(true,false).ToJson();
            FHapbeatDemoSessionTicket Next;
            TestTrue(TEXT("next ticket is schema-valid"),FHapbeatDemoSessionTicket::Parse(Json,Next,Error));
            TestEqual(TEXT("index advanced"),Next.Index,2);
            TestTrue(TEXT("haptics_ui carried"),Next.bHapticsUi);
            TestEqual(TEXT("session kept"),Next.SessionId,T.SessionId);
            TestEqual(TEXT("steps kept"),Next.Steps.Num(),2);
            TestEqual(TEXT("options kept"),Next.Steps[0].Options[1].Value,FString(TEXT("3")));
            TestEqual(TEXT("title kept"),Next.Steps[0].Title,T.Steps[0].Title);
            TestFalse(TEXT("index == len(steps) is only for the finish runtime"),HapbeatDemoSession::AcceptTicket(Json,TEXT("trex-encounter"),Next,Error));
        });
        It(TEXT("targets the next step from a middle step"),[this]()
        {
            FHapbeatDemoSessionTicket T;FString Error;
            TestTrue(TEXT("accepted"),HapbeatDemoSession::AcceptTicket(With(TEXT("\"index\":1"),TEXT("\"index\":0")),TEXT("volley"),T,Error));
            TestTrue(TEXT("has next"),T.HasNextStep());
            TestEqual(TEXT("next package"),T.NextTarget().Package,FString(TEXT("com.hapbeat.trexencounter")));
            FHapbeatDemoSessionTicket Next;
            TestTrue(TEXT("next parses"),FHapbeatDemoSessionTicket::Parse(T.MakeNext(false,false).ToJson(),Next,Error));
            TestTrue(TEXT("next is accepted by the next demo"),HapbeatDemoSession::AcceptTicket(T.MakeNext(false,false).ToJson(),TEXT("trex-encounter"),Next,Error));
            TestFalse(TEXT("haptics_ui false"),Next.bHapticsUi);
            TestFalse(TEXT("recenter_ui omitted = false"),Next.bRecenterUi);
            TestFalse(TEXT("recenter_ui false is not written"),T.MakeNext(false,false).ToJson().Contains(TEXT("recenter_ui")));
        });
        It(TEXT("reads the optional recenter_ui and hand_style and hands them on"),[this]()
        {
            FHapbeatDemoSessionTicket T;FString Error;
            const FString Json=With(TEXT("\"haptics_ui\":false,"),TEXT("\"haptics_ui\":false,\"hand_style\":\"skin\",\"recenter_ui\":true,"));
            TestTrue(TEXT("accepted"),HapbeatDemoSession::AcceptTicket(Json,TEXT("trex-encounter"),T,Error));
            TestTrue(TEXT("recenter_ui"),T.bRecenterUi);TestEqual(TEXT("hand_style"),T.HandStyle,FString(TEXT("skin")));
            FHapbeatDemoSessionTicket Next;
            TestTrue(TEXT("next parses"),FHapbeatDemoSessionTicket::Parse(T.MakeNext(false,true).ToJson(),Next,Error));
            TestTrue(TEXT("recenter_ui carried"),Next.bRecenterUi);TestEqual(TEXT("hand_style kept"),Next.HandStyle,FString(TEXT("skin")));
            TestTrue(TEXT("hidden on the way"),FHapbeatDemoSessionTicket::Parse(T.MakeNext(false,false).ToJson(),Next,Error)&&!Next.bRecenterUi);
            TestFalse(TEXT("recenter_ui must be a boolean"),FHapbeatDemoSessionTicket::Parse(With(TEXT("\"haptics_ui\":false,"),TEXT("\"haptics_ui\":false,\"recenter_ui\":1,")),T,Error));
            TestFalse(TEXT("hand_style ghost or skin"),FHapbeatDemoSessionTicket::Parse(With(TEXT("\"haptics_ui\":false,"),TEXT("\"haptics_ui\":false,\"hand_style\":\"robot\",")),T,Error));
        });
        It(TEXT("reads narration_volume, hands it on and writes it only when not the default"),[this]()
        {
            FHapbeatDemoSessionTicket T;FString Error;
            TestTrue(TEXT("without it"),FHapbeatDemoSessionTicket::Parse(Ticket,T,Error));
            TestEqual(TEXT("default 50"),T.NarrationVolume,50);
            TestFalse(TEXT("the default is not written"),T.MakeNext(false,false).ToJson().Contains(TEXT("narration_volume")));
            TestTrue(TEXT("with 80"),FHapbeatDemoSessionTicket::Parse(With(TEXT("\"haptics_ui\":false,"),TEXT("\"haptics_ui\":false,\"narration_volume\":80,")),T,Error));
            TestEqual(TEXT("80"),T.NarrationVolume,80);
            FHapbeatDemoSessionTicket Next;
            TestTrue(TEXT("next parses"),FHapbeatDemoSessionTicket::Parse(T.MakeNext(false,false).ToJson(),Next,Error));
            TestEqual(TEXT("carried over"),Next.NarrationVolume,80);
            TestTrue(TEXT("0 is silence, still valid"),FHapbeatDemoSessionTicket::Parse(With(TEXT("\"haptics_ui\":false,"),TEXT("\"haptics_ui\":false,\"narration_volume\":0,")),T,Error)&&T.NarrationVolume==0);
            for(const TCHAR* Bad:{TEXT("55"),TEXT("110"),TEXT("-10"),TEXT("50.0001"),TEXT("\"50\""),TEXT("true")})
                TestFalse(FString::Printf(TEXT("narration_volume %s"),Bad),FHapbeatDemoSessionTicket::Parse(With(TEXT("\"haptics_ui\":false,"),FString::Printf(TEXT("\"haptics_ui\":false,\"narration_volume\":%s,"),Bad)),T,Error));
            TestEqual(TEXT("gain 50"),UHapbeatDemoSessionSubsystem::NarrationGain(50),.5f*UHapbeatDemoSessionSubsystem::NarrationCalibration);
            TestEqual(TEXT("gain 100"),UHapbeatDemoSessionSubsystem::NarrationGain(100),UHapbeatDemoSessionSubsystem::NarrationCalibration);
            TestEqual(TEXT("gain 0"),UHapbeatDemoSessionSubsystem::NarrationGain(0),0.f);
        });
        It(TEXT("reads haptics_delivery, hands it on and writes it only as fire"),[this]()
        {
            FHapbeatDemoSessionTicket T;FString Error;
            TestTrue(TEXT("without it"),FHapbeatDemoSessionTicket::Parse(Ticket,T,Error));
            TestEqual(TEXT("default stream"),T.HapticsDelivery,FString(TEXT("stream")));
            TestTrue(TEXT("with stream"),FHapbeatDemoSessionTicket::Parse(With(TEXT("\"haptics_ui\":false,"),TEXT("\"haptics_ui\":false,\"haptics_delivery\":\"stream\",")),T,Error));
            TestFalse(TEXT("stream is not written"),T.MakeNext(false,false).ToJson().Contains(TEXT("haptics_delivery")));
            TestTrue(TEXT("with fire"),FHapbeatDemoSessionTicket::Parse(With(TEXT("\"haptics_ui\":false,"),TEXT("\"haptics_ui\":false,\"haptics_delivery\":\"fire\",")),T,Error));
            FHapbeatDemoSessionTicket Next;
            TestTrue(TEXT("next parses"),FHapbeatDemoSessionTicket::Parse(T.MakeNext(false,false).ToJson(),Next,Error));
            TestEqual(TEXT("fire carried over"),Next.HapticsDelivery,FString(TEXT("fire")));
            for(const TCHAR* Bad:{TEXT("\"Fire\""),TEXT("\"clip\""),TEXT("1"),TEXT("true")})
                TestFalse(FString::Printf(TEXT("haptics_delivery %s"),Bad),FHapbeatDemoSessionTicket::Parse(With(TEXT("\"haptics_ui\":false,"),FString::Printf(TEXT("\"haptics_ui\":false,\"haptics_delivery\":%s,"),Bad)),T,Error));
        });
        It(TEXT("rejects tickets that break the schema"),[this]()
        {
            const TArray<FString> Bad={
                TEXT("not json"),TEXT("[]"),
                With(TEXT("\"version\":1,"),TEXT("\"version\":2,")),
                With(TEXT("\"version\":1,"),TEXT("")),
                With(TEXT("\"version\":1,"),TEXT("\"version\":1,\"extra\":true,")),
                With(TEXT("0f3a9c2e7b1d4a56"),TEXT("0F3A9C2E7B1D4A56")),
                With(TEXT("0f3a9c2e7b1d4a56"),TEXT("0f3a9c2e7b1d4a5")),
                With(TEXT("\"index\":1"),TEXT("\"index\":33")),
                With(TEXT("\"index\":1"),TEXT("\"index\":-1")),
                With(TEXT("\"index\":1"),TEXT("\"index\":0.5")),
                With(TEXT("\"index\":1"),TEXT("\"index\":\"1\"")),
                With(TEXT("\"haptics_ui\":false"),TEXT("\"haptics_ui\":0")),
                With(TEXT("jp.hapbeat.volley"),TEXT("volley")),
                With(TEXT("jp.hapbeat.volley"),TEXT("jp..volley")),
                With(TEXT("jp.hapbeat.volley"),TEXT("jp.hapbeat.1volley")),
                With(TEXT("\"points\":\"3\""),TEXT("\"points\":\"Three\"")),
                With(TEXT("\"points\":\"3\""),TEXT("\"points\":3")),
                With(TEXT("\"retry\":true"),TEXT("\"retry\":\"yes\"")),
                With(TEXT("\"title\":\"T-Rex\""),TEXT("\"title\":\"\"")),
                With(TEXT("\"title\":\"T-Rex\""),FString::Printf(TEXT("\"title\":\"%s\""),*FString::ChrN(41,TEXT('a')))),
                With(TEXT("\"retry\":false}"),TEXT("\"retry\":false,\"note\":\"x\"}")),
                With(TEXT("\"finish\":{\"package\":\"jp.hapbeat.demohub\","),TEXT("\"finish\":{")),
                With(TEXT("\"steps\":["),TEXT("\"steps\":[],\"x\":[")),
            };
            for(int32 I=0;I<Bad.Num();++I) {
                FHapbeatDemoSessionTicket T;FString Error;
                TestFalse(FString::Printf(TEXT("bad ticket %d rejected"),I),FHapbeatDemoSessionTicket::Parse(Bad[I],T,Error));
            }
            FHapbeatDemoSessionTicket T;FString Error;
            TestTrue(TEXT("40-character title accepted"),FHapbeatDemoSessionTicket::Parse(With(TEXT("\"title\":\"T-Rex\""),FString::Printf(TEXT("\"title\":\"%s\""),*FString::ChrN(40,TEXT('あ')))),T,Error));
            const FString Padded=FString(Ticket).Replace(TEXT("{\"version\""),*(TEXT("{")+FString::ChrN(16384,TEXT(' '))+TEXT("\"version\"")));
            TestFalse(TEXT("over 16384 bytes rejected"),FHapbeatDemoSessionTicket::Parse(Padded,T,Error));
            const FString Small=FString(Ticket).Replace(TEXT("{\"version\""),*(TEXT("{")+FString::ChrN(1000,TEXT(' '))+TEXT("\"version\"")));
            TestTrue(TEXT("whitespace under the limit accepted"),FHapbeatDemoSessionTicket::Parse(Small,T,Error));
        });
    });
    Describe(TEXT("DeviceAddress"),[this]()
    {
        It(TEXT("parses what install-demos.ps1 writes"),[this]()
        {
            FHapbeatDeviceAddress A;FString Error;
            TestTrue(TEXT("player and group"),FHapbeatDeviceAddress::Parse(TEXT(R"({"version":1,"player":2,"group":7})"),A,Error));
            TestEqual(TEXT("player"),A.Player,2);TestEqual(TEXT("group"),A.Group,7);
            TestTrue(TEXT("bounds and -1"),FHapbeatDeviceAddress::Parse(TEXT(R"({"group":99,"player":-1,"version":1})"),A,Error));
            TestEqual(TEXT("player unchanged"),A.Player,FHapbeatDeviceAddress::Unchanged);TestEqual(TEXT("group 99"),A.Group,99);
            TestTrue(TEXT("both -1"),FHapbeatDeviceAddress::Parse(TEXT(R"({"version":1,"player":-1,"group":-1})"),A,Error));
            TestTrue(TEXT("1"),FHapbeatDeviceAddress::Parse(TEXT(R"({"version":1,"player":1,"group":1})"),A,Error));
        });
        It(TEXT("rejects anything outside the schema and keeps the output untouched"),[this]()
        {
            const TCHAR* Bad[]={
                TEXT(""),TEXT("not json"),TEXT("[1,2]"),TEXT(R"({"version":1,"player":2})"),TEXT(R"({"version":1,"group":2})"),
                TEXT(R"({"player":2,"group":2})"),TEXT(R"({"version":2,"player":2,"group":2})"),TEXT(R"({"version":"1","player":2,"group":2})"),
                TEXT(R"({"version":1,"player":0,"group":2})"),TEXT(R"({"version":1,"player":100,"group":2})"),TEXT(R"({"version":1,"player":2,"group":-2})"),
                TEXT(R"({"version":1,"player":2.5,"group":2})"),TEXT(R"({"version":1,"player":"2","group":2})"),TEXT(R"({"version":1,"player":null,"group":2})"),
                TEXT(R"({"version":1,"player":2,"group":2,"extra":1})"),TEXT(R"({"version":1,"player":2,"group":1e9})")};
            for(const TCHAR* Json:Bad) {
                FHapbeatDeviceAddress A;A.Player=5;A.Group=6;FString Error;
                TestFalse(FString::Printf(TEXT("rejects %s"),Json),FHapbeatDeviceAddress::Parse(Json,A,Error));
                TestTrue(FString::Printf(TEXT("untouched by %s"),Json),A.Player==5&&A.Group==6);
            }
            FHapbeatDeviceAddress A;FString Error;
            const FString Padded=FString(TEXT(R"({"version":1,"player":2,"group":2)"))+FString::ChrN(1024,' ')+TEXT("}");
            TestFalse(TEXT("over 1024 bytes"),FHapbeatDeviceAddress::Parse(Padded,A,Error));
        });
        It(TEXT("leaves a -1 axis at the SDK's current override and sets the other"),[this]()
        {
            const UHapbeatConfig* Config=GetDefault<UHapbeatConfig>();
            if(UHapbeatSubsystem::NormalizeAddressOverride(Config->ForcedOverridePlayer)>=1||UHapbeatSubsystem::NormalizeAddressOverride(Config->ForcedOverrideGroup)>=1) {
                AddInfo(TEXT("this project pins an address axis; the SDK keeps it, nothing to check here"));return;
            }
            UHapbeatSubsystem* Hapbeat=NewObject<UHapbeatSubsystem>(NewObject<UGameInstance>());
            Hapbeat->SetAddressOverride(3,5,false);
            FHapbeatDeviceAddress A;FString Error;
            TestTrue(TEXT("parsed"),FHapbeatDeviceAddress::Parse(TEXT(R"({"version":1,"player":-1,"group":2})"),A,Error));
            Hapbeat->SetAddressOverride(FHapbeatDeviceAddress::ResolveAxis(A.Player,Hapbeat->GetOverridePlayer()),FHapbeatDeviceAddress::ResolveAxis(A.Group,Hapbeat->GetOverrideGroup()),false);
            TestEqual(TEXT("player kept"),Hapbeat->GetOverridePlayer(),3);TestEqual(TEXT("group set"),Hapbeat->GetOverrideGroup(),2);
            TestTrue(TEXT("parsed"),FHapbeatDeviceAddress::Parse(TEXT(R"({"version":1,"player":-1,"group":-1})"),A,Error));
            Hapbeat->SetAddressOverride(FHapbeatDeviceAddress::ResolveAxis(A.Player,Hapbeat->GetOverridePlayer()),FHapbeatDeviceAddress::ResolveAxis(A.Group,Hapbeat->GetOverrideGroup()),false);
            TestEqual(TEXT("both kept: player"),Hapbeat->GetOverridePlayer(),3);TestEqual(TEXT("both kept: group"),Hapbeat->GetOverrideGroup(),2);
            // Why ResolveAxis exists: -1 handed to the SDK directly clears that axis.
            Hapbeat->SetAddressOverride(UHapbeatSubsystem::AddressOverrideDisabled,2,false);
            TestEqual(TEXT("-1 clears the axis in the SDK"),Hapbeat->GetOverridePlayer(),int32(UHapbeatSubsystem::AddressOverrideDisabled));
            TestEqual(TEXT("ResolveAxis keeps a value"),FHapbeatDeviceAddress::ResolveAxis(7,3),7);
        });
    });
    Describe(TEXT("Descriptor"),[this]()
    {
        It(TEXT("parses the contract fixtures"),[this]()
        {
            FHapbeatDemoSessionDescriptor D;FString Error;
            TestTrue(TEXT("trex"),FHapbeatDemoSessionDescriptor::Parse(Trex,D,Error));
            TestEqual(TEXT("trex id"),D.DemoId,FString(TEXT("trex-encounter")));TestTrue(TEXT("toggle"),D.bHapticsToggle);
            TestTrue(TEXT("volley"),FHapbeatDemoSessionDescriptor::Parse(Volley,D,Error));
            TestEqual(TEXT("volley options"),D.Options.Num(),3);
            TestEqual(TEXT("when"),D.Options[1].WhenOption,FString(TEXT("scene")));
            TestFalse(TEXT("no haptics_delivery key"),D.AcceptsHapticsDelivery());
        });
        It(TEXT("reads haptics_delivery"),[this]()
        {
            FHapbeatDemoSessionDescriptor D;FString Error;
            const FString With=FString(Trex).Replace(TEXT("\"minutes\""),TEXT("\"haptics_delivery\":[\"stream\"],\"minutes\""));
            TestTrue(TEXT("stream only"),FHapbeatDemoSessionDescriptor::Parse(With,D,Error));
            TestTrue(TEXT("accepts the field"),D.AcceptsHapticsDelivery());TestFalse(TEXT("no fire"),D.SupportsFireDelivery());
            TestTrue(TEXT("fire"),FHapbeatDemoSessionDescriptor::Parse(With.Replace(TEXT("[\"stream\"]"),TEXT("[\"stream\",\"fire\"]")),D,Error)&&D.SupportsFireDelivery());
            for(const TCHAR* Bad:{TEXT("[]"),TEXT("[\"clip\"]"),TEXT("[\"fire\",\"fire\"]"),TEXT("\"fire\""),TEXT("[1]")})
                TestFalse(FString::Printf(TEXT("haptics_delivery %s"),Bad),FHapbeatDemoSessionDescriptor::Parse(With.Replace(TEXT("[\"stream\"]"),Bad),D,Error));
        });
        It(TEXT("keeps and applies haptics_delivery only for a descriptor with fire"),[this]()
        {
            const auto Resolve=[](bool bFire,bool bSession,const TCHAR* TicketValue,TOptional<FString> Stored,bool& bStore)
                {return UHapbeatDemoSessionSubsystem::ResolveHapticsDelivery(bFire,bSession,TicketValue,Stored,bStore);};
            bool bStore=true;
            TestFalse(TEXT("no fire in the descriptor: nothing applied"),Resolve(false,true,TEXT("fire"),FString(TEXT("fire")),bStore).IsSet());
            TestFalse(TEXT("... nor kept"),bStore);
            TestEqual(TEXT("session: the ticket's fire"),Resolve(true,true,TEXT("fire"),{},bStore).Get(TEXT("")),FString(TEXT("fire")));
            TestTrue(TEXT("... kept"),bStore);
            TestEqual(TEXT("session without the field: back to stream"),Resolve(true,true,TEXT("stream"),FString(TEXT("fire")),bStore).Get(TEXT("")),FString(TEXT("stream")));
            TestTrue(TEXT("... kept"),bStore);
            TestEqual(TEXT("no ticket: the stored value"),Resolve(true,false,TEXT("stream"),FString(TEXT("fire")),bStore).Get(TEXT("")),FString(TEXT("fire")));
            TestFalse(TEXT("... not rewritten"),bStore);
            TestFalse(TEXT("no ticket, nothing stored: the SDK default holds"),Resolve(true,false,TEXT("stream"),{},bStore).IsSet());
            TestEqual(TEXT("an unreadable stored value is stream"),Resolve(true,false,TEXT("stream"),FString(TEXT("Fire")),bStore).Get(TEXT("")),FString(TEXT("stream")));
        });
        It(TEXT("rejects invalid descriptors"),[this]()
        {
            FHapbeatDemoSessionDescriptor D;FString Error;
            TestFalse(TEXT("bad demo_id"),FHapbeatDemoSessionDescriptor::Parse(FString(Trex).Replace(TEXT("trex-encounter"),TEXT("T-Rex")),D,Error));
            TestFalse(TEXT("unknown field"),FHapbeatDemoSessionDescriptor::Parse(FString(Trex).Replace(TEXT("\"minutes\""),TEXT("\"package\":\"a.b\",\"minutes\"")),D,Error));
            TestFalse(TEXT("missing supports"),FHapbeatDemoSessionDescriptor::Parse(FString(Trex).Replace(TEXT("\"supports\":{\"haptics_toggle\":true},"),TEXT("")),D,Error));
            TestFalse(TEXT("minutes 0"),FHapbeatDemoSessionDescriptor::Parse(FString(Trex).Replace(TEXT("\"minutes\":3"),TEXT("\"minutes\":0")),D,Error));
        });
    });
    Describe(TEXT("Options"),[this]()
    {
        auto Resolve=[](TArray<TPair<FString,FString>> Requested,TArray<FString>& Warnings)
        {
            FHapbeatDemoSessionDescriptor D;FString Error;
            FHapbeatDemoSessionDescriptor::Parse(Volley,D,Error);
            return HapbeatDemoSession::ResolveOptions(D,Requested,&Warnings);
        };
        It(TEXT("keeps valid values of active options"),[this,Resolve]()
        {
            TArray<FString> W;const auto R=Resolve({{TEXT("scene"),TEXT("block")},{TEXT("points"),TEXT("3")}},W);
            TestEqual(TEXT("two active"),R.Num(),2);TestEqual(TEXT("points"),R.FindRef(TEXT("points")),FString(TEXT("3")));
            TestEqual(TEXT("no warnings"),W.Num(),0);
        });
        It(TEXT("replaces unknown values with the default and warns"),[this,Resolve]()
        {
            TArray<FString> W;const auto R=Resolve({{TEXT("scene"),TEXT("block")},{TEXT("points"),TEXT("9")}},W);
            TestEqual(TEXT("default points"),R.FindRef(TEXT("points")),FString(TEXT("7")));TestEqual(TEXT("one warning"),W.Num(),1);
        });
        It(TEXT("follows when and ignores unknown or inactive options"),[this,Resolve]()
        {
            TArray<FString> W;const auto R=Resolve({{TEXT("scene"),TEXT("receive")},{TEXT("points"),TEXT("3")},{TEXT("speed"),TEXT("fast")}},W);
            TestFalse(TEXT("points inactive"),R.Contains(TEXT("points")));
            TestEqual(TEXT("balls default"),R.FindRef(TEXT("balls")),FString(TEXT("10")));
            TestEqual(TEXT("inactive + missing + unknown warnings"),W.Num(),3);
            TArray<FString> W2;const auto R2=Resolve({{TEXT("scene"),TEXT("dance")}},W2);
            TestEqual(TEXT("unknown scene -> default block"),R2.FindRef(TEXT("scene")),FString(TEXT("block")));
            TestEqual(TEXT("block's points default"),R2.FindRef(TEXT("points")),FString(TEXT("7")));
        });
    });
    Describe(TEXT("DemoSwitchProtocol"),[this]()
    {
        const FString Secret=TEXT("unit-test-secret");
        // HMAC-SHA256(key "unit-test-secret") of the canonical COMMAND bytes (computed with Python's hmac).
        const FString HapticsOn=TEXT(R"({"version":1,"type":"CONTROL","controller_id":"m5-main","seq":43,"demo_id":"trex-encounter","action":"haptics_on","scene_id":"","auth":"841bb222d35a7ae01a34f98f48f805bccad510b80a7ea7207a4124b04a23ce6c"})");
        const FString Switch=TEXT(R"({"version":1,"type":"SWITCH","controller_id":"m5-main","seq":42,"demo_id":"gloveball","auth":"8b807970128a39666df7154645092486b43e9880c311baadf354fe69cc904327"})");
        It(TEXT("authenticates signed CONTROL and SWITCH"),[this,Secret,HapticsOn,Switch]()
        {
            FHapbeatDemoSwitchMessage M;
            TestTrue(TEXT("CONTROL parses"),HapbeatDemoSwitchProtocol::Parse(Bytes(HapticsOn),M));
            TestEqual(TEXT("action"),M.Action,FString(TEXT("haptics_on")));TestEqual(TEXT("seq"),M.Sequence,int64(43));
            TestTrue(TEXT("CONTROL signature"),HapbeatDemoSwitchProtocol::Authenticate(M,Secret,false));
            TestFalse(TEXT("wrong key"),HapbeatDemoSwitchProtocol::Authenticate(M,TEXT("other"),false));
            TestFalse(TEXT("signed packet in unsigned mode"),HapbeatDemoSwitchProtocol::Authenticate(M,FString(),true));
            M.Action=TEXT("haptics_off");
            TestFalse(TEXT("action is signed"),HapbeatDemoSwitchProtocol::Authenticate(M,Secret,false));
            TestTrue(TEXT("SWITCH parses"),HapbeatDemoSwitchProtocol::Parse(Bytes(Switch),M));
            TestTrue(TEXT("SWITCH signature"),HapbeatDemoSwitchProtocol::Authenticate(M,Secret,false));
        });
        It(TEXT("accepts unsigned only when allowed"),[this]()
        {
            FHapbeatDemoSwitchMessage M;
            TestTrue(TEXT("DISCOVER parses"),HapbeatDemoSwitchProtocol::Parse(Bytes(TEXT(R"({"version":1,"type":"DISCOVER","controller_id":"m5-main","nonce":"0123456789abcdef"})")),M));
            TestTrue(TEXT("isolated unsigned"),HapbeatDemoSwitchProtocol::Authenticate(M,FString(),true));
            TestFalse(TEXT("unsigned not allowed"),HapbeatDemoSwitchProtocol::Authenticate(M,FString(),false));
            TestFalse(TEXT("secret set, no auth"),HapbeatDemoSwitchProtocol::Authenticate(M,TEXT("k"),true));
        });
        It(TEXT("rejects malformed packets"),[this,HapticsOn]()
        {
            const TArray<FString> Bad={
                HapticsOn.Replace(TEXT(",\"auth\""),TEXT(",\"extra\":1,\"auth\"")),
                HapticsOn.Replace(TEXT(",\"auth\""),TEXT(",\"seq\":44,\"auth\"")),
                HapticsOn.Replace(TEXT("\"version\":1"),TEXT("\"version\":1.0")),
                HapticsOn.Replace(TEXT("\"scene_id\":\"\""),TEXT("\"scene_id\":\"block\"")),
                HapticsOn.Replace(TEXT("\"scene_id\":\"\""),TEXT("\"scene_id\":null")),
                HapticsOn.Replace(TEXT("\"seq\":43"),TEXT("\"seq\":0")),
                HapticsOn.Replace(TEXT("m5-main"),TEXT("M5")),
                HapticsOn+TEXT("{}"),
                FString::ChrN(1025,TEXT('x')),
            };
            for(int32 I=0;I<Bad.Num();++I) {FHapbeatDemoSwitchMessage M;TestFalse(FString::Printf(TEXT("malformed %d"),I),HapbeatDemoSwitchProtocol::Parse(Bytes(Bad[I]),M));}
        });
        It(TEXT("answers with the current demo"),[this,Secret,HapticsOn]()
        {
            FHapbeatDemoSwitchMessage M;HapbeatDemoSwitchProtocol::Parse(Bytes(HapticsOn),M);
            const TSharedPtr<FJsonObject> Ready=Object(HapbeatDemoSwitchProtocol::Status(M,TEXT("trex-encounter"),TEXT("READY"),TEXT("ok"),Secret));
            TestTrue(TEXT("status json"),Ready.IsValid());
            if(!Ready.IsValid()) return;
            TestEqual(TEXT("current_demo_id"),Ready->GetStringField(TEXT("current_demo_id")),FString(TEXT("trex-encounter")));
            TestEqual(TEXT("signed status"),Ready->GetStringField(TEXT("auth")).Len(),64);
            const TSharedPtr<FJsonObject> Unsigned=Object(HapbeatDemoSwitchProtocol::Status(M,TEXT("safety-mill"),TEXT("FAILED"),TEXT("not_allowed"),FString()));
            TestTrue(TEXT("unsigned status has no auth"),Unsigned.IsValid()&&!Unsigned->HasField(TEXT("auth")));
            const TSharedPtr<FJsonObject> Refused=Object(HapbeatDemoSwitchProtocol::Status(M,TEXT("safety-mill"),TEXT("FAILED"),TEXT("not_allowed"),FString(),TEXT("not in foreground")));
            TestTrue(TEXT("status message"),Refused.IsValid()&&Refused->GetStringField(TEXT("message"))==TEXT("not in foreground"));
        });
        // QUERY / STATE (contracts feaf799 fixtures unsigned_query / unsigned_state). Vectors: HMAC-SHA256 with key
        // "unit-test-secret" (Python's hmac) over these canonical strings:
        //   QUERY: "HAPBEAT-DEMO-SWITCH/1\nQUERY\nversion=1:1\ntype=5:QUERY\ncontroller_id=12:remote-pixel\nnonce=16:0123456789abcdef\n"
        //   STATE: "HAPBEAT-DEMO-SWITCH/1\nSTATE\nversion=1:1\ntype=5:STATE\ncontroller_id=12:remote-pixel\nnonce=16:0123456789abcdef\n
        //           current_demo_id=8:handdemo\nforeground=4:true\nhaptics_on=4:true\nhaptics_ui=5:false\nrecenter_ui=5:false\npaused=5:false\nstep_index=1:1\nstep_count=1:3\n"
        //   STATE outside a session, not foreground: "...current_demo_id=11:safety-mill\nforeground=5:false\nhaptics_on=5:false\nhaptics_ui=4:true\nrecenter_ui=4:true\npaused=4:true\n
        //           step_index=2:-1\nstep_count=1:0\n" (same header and first four fields)
        const FString Query=TEXT(R"({"version":1,"type":"QUERY","controller_id":"remote-pixel","nonce":"0123456789abcdef"})");
        It(TEXT("authenticates QUERY and rejects malformed ones"),[this,Secret,Query]()
        {
            FHapbeatDemoSwitchMessage M;
            TestTrue(TEXT("QUERY parses"),HapbeatDemoSwitchProtocol::Parse(Bytes(Query),M));
            TestEqual(TEXT("nonce"),M.Nonce,FString(TEXT("0123456789abcdef")));
            TestTrue(TEXT("isolated unsigned"),HapbeatDemoSwitchProtocol::Authenticate(M,FString(),true));
            TestFalse(TEXT("secret set, no auth"),HapbeatDemoSwitchProtocol::Authenticate(M,Secret,false));
            const FString Signed=Query.Replace(TEXT("\"}"),TEXT("\",\"auth\":\"78a864c5ba7793ab04e1f174e3d9e39a6452498bb6131e141f8007757d3ced30\"}"));
            TestTrue(TEXT("signed QUERY parses"),HapbeatDemoSwitchProtocol::Parse(Bytes(Signed),M));
            TestTrue(TEXT("QUERY signature"),HapbeatDemoSwitchProtocol::Authenticate(M,Secret,false));
            M.Nonce=TEXT("0123456789abcdee");
            TestFalse(TEXT("nonce is signed"),HapbeatDemoSwitchProtocol::Authenticate(M,Secret,false));
            const TArray<FString> Bad={
                Query.Replace(TEXT("\"}"),TEXT("\",\"seq\":1}")),
                Query.Replace(TEXT("\"}"),TEXT("\",\"demo_id\":\"handdemo\"}")),
                Query.Replace(TEXT("0123456789abcdef"),TEXT("0123456789ABCDEF")),
                Query.Replace(TEXT("\"nonce\":\"0123456789abcdef\""),TEXT("\"nonce\":1")),
                Query.Replace(TEXT(",\"nonce\":\"0123456789abcdef\""),TEXT("")),
                Query.Replace(TEXT("QUERY"),TEXT("STATE")),
            };
            for(int32 I=0;I<Bad.Num();++I) {FHapbeatDemoSwitchMessage B;TestFalse(FString::Printf(TEXT("malformed QUERY %d"),I),HapbeatDemoSwitchProtocol::Parse(Bytes(Bad[I]),B));}
        });
        It(TEXT("answers QUERY with STATE"),[this,Secret,Query]()
        {
            FHapbeatDemoSwitchMessage M;HapbeatDemoSwitchProtocol::Parse(Bytes(Query),M);
            FHapbeatDemoSwitchState S;S.bHapticsOn=true;S.StepIndex=1;S.StepCount=3;
            TestEqual(TEXT("unsigned STATE = fixture"),HapbeatDemoSwitchProtocol::State(M,TEXT("handdemo"),S,FString()),
                FString(TEXT(R"({"version":1,"type":"STATE","controller_id":"remote-pixel","nonce":"0123456789abcdef","current_demo_id":"handdemo","foreground":true,"haptics_on":true,"haptics_ui":false,"recenter_ui":false,"paused":false,"step_index":1,"step_count":3})")));
            const TSharedPtr<FJsonObject> Signed=Object(HapbeatDemoSwitchProtocol::State(M,TEXT("handdemo"),S,Secret));
            TestTrue(TEXT("signed STATE"),Signed.IsValid()&&Signed->GetStringField(TEXT("auth"))==TEXT("2a0883597008915dd0bd27d89c36a3d852d3071e26ed0eb6580074a9de47a171"));
            FHapbeatDemoSwitchState Out;Out.bForeground=false;Out.bHapticsOn=false;Out.bHapticsUi=Out.bRecenterUi=Out.bPaused=true;
            const FString Outside=HapbeatDemoSwitchProtocol::State(M,TEXT("safety-mill"),Out,Secret);
            TestTrue(TEXT("not foreground, outside a session: -1 / 0"),Outside.Contains(TEXT(R"("current_demo_id":"safety-mill","foreground":false,"haptics_on":false,)"))
                &&Outside.Contains(TEXT(R"("paused":true,"step_index":-1,"step_count":0,"auth":"b1cb2a833111fba63bf84b73a729dbd5b3d8bd1e3a6d6ab20b4e33683a7befdf")")));
        });
        // The optional STATE fields and the new CONTROL actions (contracts 59b81f8 fixtures unsigned_state_extended /
        // unsigned_state_partial / unsigned_control_hand_style; HMAC with key "test-secret", the vectors every
        // implementation shares: subrepo-devs/demos/instructions/instructions-remote-hub-parity-202610081900.md §1).
        const FString ExtendedVector=TEXT("4722f50769469f635991a711f24fe04dd847136b02d1e6a2e241840d48b85cf1");
        const FString PartialVector=TEXT("c1529021a52273598596f8cefde5c5da6d58ee912bee05219f29c4e1569b1a74");
        const FString HandStyleVector=TEXT("19428bbb3df765bcb2606f517c3a41328574b5acd23537c306768ea4478eee80");
        // Python's hmac over "...seq=2:49\ndemo_id=14:trex-encounter\naction=12:session_next\nscene_id=0:\n".
        const FString NextVector=TEXT("cf2375e7f6bf0cfc53fa570358aa586a258283cb7073c744c399a19be1937ca4");
        It(TEXT("adds the optional STATE fields in order, each signed only when present"),[this,Query,ExtendedVector,PartialVector]()
        {
            const FString Key=TEXT("test-secret");
            FHapbeatDemoSwitchMessage M;HapbeatDemoSwitchProtocol::Parse(Bytes(Query),M);
            FHapbeatDemoSwitchState S;S.bHapticsOn=true;S.StepIndex=1;S.StepCount=3;
            S.DeviceModel=TEXT("Oculus Quest 3");S.bEditor=false;S.Screen=TEXT("main");S.HandStyle=TEXT("ghost");
            const FString Extended=TEXT(R"({"version":1,"type":"STATE","controller_id":"remote-pixel","nonce":"0123456789abcdef","current_demo_id":"handdemo","foreground":true,"haptics_on":true,"haptics_ui":false,"recenter_ui":false,"paused":false,"step_index":1,"step_count":3,"device_model":"Oculus Quest 3","editor":false,"screen":"main","hand_style":"ghost")");
            TestEqual(TEXT("unsigned extended STATE = fixture"),HapbeatDemoSwitchProtocol::State(M,TEXT("handdemo"),S,FString()),Extended+TEXT("}"));
            const FString SignedExtended=HapbeatDemoSwitchProtocol::State(M,TEXT("handdemo"),S,Key);
            const TSharedPtr<FJsonObject> E1=Object(SignedExtended);
            TestTrue(TEXT("extended STATE vector"),SignedExtended.StartsWith(Extended+TEXT(","))&&E1.IsValid()&&E1->GetStringField(TEXT("auth"))==ExtendedVector);
            FHapbeatDemoSwitchState P;P.bHapticsOn=true;P.StepIndex=1;P.StepCount=3;P.Screen=TEXT("completion");
            const FString Partial=TEXT(R"({"version":1,"type":"STATE","controller_id":"remote-pixel","nonce":"0123456789abcdef","current_demo_id":"handdemo","foreground":true,"haptics_on":true,"haptics_ui":false,"recenter_ui":false,"paused":false,"step_index":1,"step_count":3,"screen":"completion")");
            TestEqual(TEXT("unsigned partial STATE = fixture"),HapbeatDemoSwitchProtocol::State(M,TEXT("handdemo"),P,FString()),Partial+TEXT("}"));
            const FString SignedPartial=HapbeatDemoSwitchProtocol::State(M,TEXT("handdemo"),P,Key);
            const TSharedPtr<FJsonObject> P1=Object(SignedPartial);
            TestTrue(TEXT("partial STATE vector"),SignedPartial.StartsWith(Partial+TEXT(","))&&P1.IsValid()&&P1->GetStringField(TEXT("auth"))==PartialVector);
            FHapbeatDemoSwitchState E;E.bEditor=true;
            TestTrue(TEXT("editor true"),HapbeatDemoSwitchProtocol::State(M,TEXT("handdemo"),E,FString()).EndsWith(TEXT(R"("step_count":0,"editor":true})")));
        });
        It(TEXT("authenticates the new CONTROL actions"),[this,HandStyleVector,NextVector]()
        {
            const FString Key=TEXT("test-secret");
            // The signed packet is the fixture with its vector appended as the last field.
            auto Signed=[](const FString& Json,const FString& Vector){return Json.LeftChop(1)+TEXT(",\"auth\":\"")+Vector+TEXT("\"}");};
            const FString HandStyle=TEXT(R"({"version":1,"type":"CONTROL","controller_id":"remote-pixel","seq":48,"demo_id":"handdemo","action":"hand_style_skin","scene_id":""})");
            FHapbeatDemoSwitchMessage M;
            TestTrue(TEXT("hand_style_skin parses"),HapbeatDemoSwitchProtocol::Parse(Bytes(Signed(HandStyle,HandStyleVector)),M));
            TestEqual(TEXT("action"),M.Action,FString(TEXT("hand_style_skin")));
            TestTrue(TEXT("hand_style_skin vector"),HapbeatDemoSwitchProtocol::Authenticate(M,Key,false));
            const FString Next=Signed(TEXT(R"({"version":1,"type":"CONTROL","controller_id":"remote-pixel","seq":49,"demo_id":"trex-encounter","action":"session_next","scene_id":""})"),NextVector);
            TestTrue(TEXT("session_next parses"),HapbeatDemoSwitchProtocol::Parse(Bytes(Next),M));
            TestTrue(TEXT("session_next signature"),HapbeatDemoSwitchProtocol::Authenticate(M,Key,false));
            FHapbeatDemoSwitchMessage B;
            TestFalse(TEXT("session_next takes no scene_id"),HapbeatDemoSwitchProtocol::Parse(Bytes(Next.Replace(TEXT("\"scene_id\":\"\""),TEXT("\"scene_id\":\"block\""))),B));
        });
        It(TEXT("normalizes the device model"),[this]()
        {
            using HapbeatDemoSwitchProtocol::NormalizeDeviceModel;
            TestEqual(TEXT("as is"),NormalizeDeviceModel(TEXT("Oculus Quest 3")),FString(TEXT("Oculus Quest 3")));
            TestEqual(TEXT("control characters removed"),NormalizeDeviceModel(FString(TEXT("Quest\t3\n"))+TCHAR(0x7F)+TCHAR(0x85)),FString(TEXT("Quest3")));
            TestEqual(TEXT("empty: left out"),NormalizeDeviceModel(TEXT("\r\n")),FString());
            TestEqual(TEXT("64 code points"),NormalizeDeviceModel(FString::ChrN(70,TEXT('a'))),FString::ChrN(64,TEXT('a')));
            // U+1F600 is one code point (a UTF-16 surrogate pair): 63 + 1 = 64, the pair is not split.
            const FString Pair=FString::ChrN(1,TCHAR(0xD83D))+FString::ChrN(1,TCHAR(0xDE00));
            TestEqual(TEXT("surrogate pair"),NormalizeDeviceModel(FString::ChrN(63,TEXT('a'))+Pair+TEXT("b")),FString::ChrN(63,TEXT('a'))+Pair);
        });
    });
    Describe(TEXT("BindRetry"),[this]()
    {
        It(TEXT("keeps retrying about once a second in front and warns once after 5 s"),[this]()
        {
            FHapbeatBindRetry R;
            TestTrue(TEXT("first attempt at once"),R.ShouldTry(true,0));
            int32 Warnings=0,Tries=0;
            for(double T=0;T<=30;T+=0.25) if(R.ShouldTry(true,T)) {++Tries;if(R.Failed(T)) {++Warnings;TestEqual(TEXT("warned at 5 s"),T,5.0);}}
            TestEqual(TEXT("one try a second for 30 s, never giving up"),Tries,31);
            TestEqual(TEXT("one warning"),Warnings,1);
            TestFalse(TEXT("not before the interval"),R.ShouldTry(true,30.5));
            R.Bound();
            TestFalse(TEXT("bound: fresh"),R.HasFailed());
        });
        It(TEXT("pauses out of front and restarts the waiting time when back"),[this]()
        {
            FHapbeatBindRetry R;
            TestTrue(TEXT("the first attempt also out of front"),R.ShouldTry(false,0));
            TestFalse(TEXT("failed at 0"),R.Failed(0));
            TestFalse(TEXT("no retry out of front"),R.ShouldTry(false,3));
            R.SetForeground(false);
            R.SetForeground(true);
            TestTrue(TEXT("retry in front again"),R.ShouldTry(true,10));
            TestFalse(TEXT("10 s since the first failure, but only time in front counts"),R.Failed(10));
            TestFalse(TEXT("14 s"),R.Failed(14));
            TestTrue(TEXT("5 s in front"),R.Failed(15));
            TestFalse(TEXT("once"),R.Failed(30));
        });
    });
    Describe(TEXT("ControlRoute"),[this]()
    {
        auto Route=[](const TCHAR* Action,bool bRegistered,bool bPause,bool bToggle){return UHapbeatDemoSessionSubsystem::RouteControl(Action,bRegistered,bPause,bToggle);};
        It(TEXT("menu and restart fall back to the shared pause only when no handler is registered"),[this,Route]()
        {
            TestTrue(TEXT("menu_open: shared pause"),Route(TEXT("menu_open"),false,true,false)==EHapbeatControlRoute::SharedPause);
            TestTrue(TEXT("menu_close: shared pause"),Route(TEXT("menu_close"),false,true,false)==EHapbeatControlRoute::SharedPause);
            TestTrue(TEXT("restart: shared restart"),Route(TEXT("restart"),false,true,false)==EHapbeatControlRoute::SharedRestart);
            TestTrue(TEXT("menu_open: the demo's own menu"),Route(TEXT("menu_open"),true,true,false)==EHapbeatControlRoute::Registered);
            TestTrue(TEXT("restart: the demo's own restart"),Route(TEXT("restart"),true,true,false)==EHapbeatControlRoute::Registered);
            TestTrue(TEXT("menu_open without pause or handler"),Route(TEXT("menu_open"),false,false,false)==EHapbeatControlRoute::NotAllowed);
            TestTrue(TEXT("restart without pause or handler"),Route(TEXT("restart"),false,false,false)==EHapbeatControlRoute::NotAllowed);
            TestTrue(TEXT("scene has no shared handler"),Route(TEXT("scene"),false,true,true)==EHapbeatControlRoute::NotAllowed);
        });
        It(TEXT("tutorial_start needs a registered handler; haptics and recenter are the plugin's"),[this,Route]()
        {
            TestTrue(TEXT("tutorial_start registered"),Route(TEXT("tutorial_start"),true,true,true)==EHapbeatControlRoute::Registered);
            TestTrue(TEXT("tutorial_start without one"),Route(TEXT("tutorial_start"),false,true,true)==EHapbeatControlRoute::NotAllowed);
            TestTrue(TEXT("haptics_on with the toggle"),Route(TEXT("haptics_on"),false,false,true)==EHapbeatControlRoute::Plugin);
            TestTrue(TEXT("haptics_on without the toggle"),Route(TEXT("haptics_on"),true,true,false)==EHapbeatControlRoute::NotAllowed);
            TestTrue(TEXT("recenter"),Route(TEXT("recenter"),true,false,false)==EHapbeatControlRoute::Plugin);
            TestTrue(TEXT("recenter_ui_show"),Route(TEXT("recenter_ui_show"),false,false,false)==EHapbeatControlRoute::Plugin);
        });
        It(TEXT("session_next / session_retry are the panels'; hand_style_* and hub_* are refused"),[this,Route]()
        {
            TestTrue(TEXT("session_next"),Route(TEXT("session_next"),true,false,false)==EHapbeatControlRoute::SessionNext);
            TestTrue(TEXT("session_retry"),Route(TEXT("session_retry"),true,true,true)==EHapbeatControlRoute::SessionRetry);
            for(const TCHAR* Action:{TEXT("hand_style_ghost"),TEXT("hand_style_skin"),TEXT("hub_top"),TEXT("hub_replay")})
                TestTrue(FString::Printf(TEXT("%s refused, registered or not"),Action),
                    Route(Action,true,true,true)==EHapbeatControlRoute::NotAllowed&&Route(Action,false,true,true)==EHapbeatControlRoute::NotAllowed);
        });
    });
    Describe(TEXT("Press"),[this]()
    {
        // A 200 x 100 px panel at 0.1 cm/px facing +X; one button in the middle (pixels 50..150 x 25..75).
        const FTransform Plane(FQuat::Identity,FVector::ZeroVector);
        const FVector2D Size(200,100);
        const TArray<FBox2D> Buttons={FBox2D(FVector2D(50,25),FVector2D(150,75))};
        auto Finger=[](float Depth,float Right=0){FHapbeatSessionPointerInput In;In.bFinger[1]=true;In.Finger[1]=FVector(Depth,-Right,0);return In;};
        It(TEXT("presses once per poke and needs a fresh approach"),[this,Plane,Size,Buttons,Finger]()
        {
            FHapbeatSessionPressTracker P;
            TestEqual(TEXT("approach arms"),P.Update(Plane,.1f,Size,Buttons,Finger(8),true),int32(INDEX_NONE));
            TestEqual(TEXT("push presses"),P.Update(Plane,.1f,Size,Buttons,Finger(0),true),0);
            TestEqual(TEXT("holding does not repeat"),P.Update(Plane,.1f,Size,Buttons,Finger(-1),true),int32(INDEX_NONE));
            P.Update(Plane,.1f,Size,Buttons,Finger(8),true);
            TestEqual(TEXT("second poke"),P.Update(Plane,.1f,Size,Buttons,Finger(.5f),true),0);
            TestEqual(TEXT("started inside: no press"),P.Update(Plane,.1f,Size,Buttons,Finger(0),true),int32(INDEX_NONE));
            P.Update(Plane,.1f,Size,Buttons,Finger(8,30),true);
            TestEqual(TEXT("beside the button"),P.Update(Plane,.1f,Size,Buttons,Finger(0,30),true),int32(INDEX_NONE));
        });
        It(TEXT("ignores pokes while not accepting"),[this,Plane,Size,Buttons,Finger]()
        {
            FHapbeatSessionPressTracker P;
            P.Update(Plane,.1f,Size,Buttons,Finger(8),false);
            TestEqual(TEXT("disabled"),P.Update(Plane,.1f,Size,Buttons,Finger(0),false),int32(INDEX_NONE));
            TestEqual(TEXT("enabled mid-push: still needs an approach"),P.Update(Plane,.1f,Size,Buttons,Finger(0),true),int32(INDEX_NONE));
            P.Update(Plane,.1f,Size,Buttons,Finger(8),true);
            TestEqual(TEXT("then presses"),P.Update(Plane,.1f,Size,Buttons,Finger(0),true),0);
        });
        It(TEXT("presses with a controller ray on the trigger's rising edge"),[this,Plane,Size,Buttons]()
        {
            FHapbeatSessionPressTracker P;
            FHapbeatSessionPointerInput In;In.bRay[0]=true;In.RayOrigin[0]=FVector(40,0,0);In.RayDirection[0]=FVector(-1,0,0);
            float Hit[2]={150,150};int32 Hover=INDEX_NONE;
            TestEqual(TEXT("aiming only"),P.Update(Plane,.1f,Size,Buttons,In,true,&Hover,Hit),int32(INDEX_NONE));
            TestEqual(TEXT("hover"),Hover,0);TestTrue(TEXT("ray stops at the panel"),FMath::IsNearlyEqual(Hit[0],40.f));
            In.bTrigger[0]=true;
            TestEqual(TEXT("trigger presses"),P.Update(Plane,.1f,Size,Buttons,In,true),0);
            TestEqual(TEXT("held trigger does not repeat"),P.Update(Plane,.1f,Size,Buttons,In,true),int32(INDEX_NONE));
            In.bTrigger[0]=false;P.Update(Plane,.1f,Size,Buttons,In,true);
            In.RayDirection[0]=FVector(-1,.5f,0).GetSafeNormal();In.bTrigger[0]=true;
            TestEqual(TEXT("off the button"),P.Update(Plane,.1f,Size,Buttons,In,true),int32(INDEX_NONE));
            In.bTrigger[0]=false;P.Update(Plane,.1f,Size,Buttons,In,true);
            In.RayOrigin[0]=FVector(-40,0,0);In.RayDirection[0]=FVector(1,0,0);In.bTrigger[0]=true;
            TestEqual(TEXT("from behind"),P.Update(Plane,.1f,Size,Buttons,In,true),int32(INDEX_NONE));
        });
    });
    Describe(TEXT("CompletionPanel"),[this]()
    {
        It(TEXT("stacks the buttons like the Unity panels"),[this]()
        {
            // DemoSessionCompletionPanel / DemoPausePanel in millimetres, x 2 px.
            const FHapbeatSessionPanelLayout C=AHapbeatDemoSessionUi::CompletionLayout(2);
            TestTrue(TEXT("completion size"),C.Size.Equals(FVector2D(880,2*(194+2*82))));
            TestTrue(TEXT("first button"),C.Buttons[0].Min.Equals(FVector2D(60,252))&&C.Buttons[0].Max.Equals(FVector2D(820,388)));
            TestTrue(TEXT("second button under it"),FMath::IsNearlyEqual(C.Buttons[1].Min.Y,252+164.f));
            TestTrue(TEXT("error line 14 mm under the last button"),FMath::IsNearlyEqual(C.Error.Min.Y,C.Buttons[1].Max.Y+28.f));
            const FHapbeatSessionPanelLayout P=AHapbeatDemoSessionUi::PauseLayout(4);
            TestTrue(TEXT("pause size"),P.Size.Equals(FVector2D(880,2*(148+4*82))));
            TestTrue(TEXT("pause first button"),FMath::IsNearlyEqual(P.Buttons[0].Min.Y,184.f));
            for(int32 I=1;I<4;++I) TestTrue(TEXT("same column"),FMath::IsNearlyEqual(P.Buttons[I].Min.X,P.Buttons[0].Min.X)&&FMath::IsNearlyEqual(P.Buttons[I].Min.Y,P.Buttons[I-1].Max.Y+28.f));
        });
        It(TEXT("ignores the buttons for the first second, then retries / goes next"),[this]()
        {
            UWorld* World=UWorld::CreateWorld(EWorldType::EditorPreview,false);
            ON_SCOPE_EXIT { World->DestroyWorld(false); };
            AHapbeatDemoSessionUi* Ui=World->SpawnActor<AHapbeatDemoSessionUi>();
            if(!TestNotNull(TEXT("ui"),Ui)) return;
            FHapbeatSessionCompletionView View;View.StepNumber=1;View.StepCount=2;View.bRetry=true;View.NextLabel=TEXT("次へ：T-Rex");
            const FVector Eye(0,0,160);
            const FTransform At=AHapbeatDemoSessionUi::PlacePanel(Eye,FRotator::ZeroRotator);
            Ui->ShowCompletion(View,At);
            const FHapbeatSessionPanelLayout L=AHapbeatDemoSessionUi::CompletionLayout(2);
            auto Poke=[&](int32 Button,float Depth,float Dt)
            {
                FHapbeatSessionPointerInput In;In.bFinger[1]=true;In.Finger[1]=PanelPoint(At,L.Size,L.Buttons[Button].GetCenter(),Depth);
                return Ui->Step(In,Eye,FRotator::ZeroRotator,Dt);
            };
            Poke(0,8,.3f);
            const auto Early=Poke(0,0,.3f);
            TestFalse(TEXT("no retry within 1 s"),Early.bRetry);TestFalse(TEXT("not accepting yet"),Ui->IsCompletionAccepting());
            Poke(0,8,.5f);
            TestTrue(TEXT("accepting after 1 s"),Ui->IsCompletionAccepting());
            TestTrue(TEXT("retry (top)"),Poke(0,0,.1f).bRetry);
            Poke(1,8,.1f);
            const auto Next=Poke(1,0,.1f);
            TestTrue(TEXT("next (below)"),Next.bNext);TestFalse(TEXT("only next"),Next.bRetry);
            Ui->HideCompletion();
            TestFalse(TEXT("hidden"),Ui->IsCompletionShown());
        });
    });
    Describe(TEXT("PanelPlacement"),[this]()
    {
        const FVector Eye(0,0,160);
        It(TEXT("puts the panel 55 cm ahead and 12 cm below the eye without an anchor"),[this,Eye]()
        {
            const FTransform T=AHapbeatDemoSessionUi::PlacePanel(Eye,FRotator(-40,90,0));
            TestTrue(TEXT("head yaw only"),T.GetLocation().Equals(FVector(0,55,148),.01f));
            TestTrue(TEXT("faces the eye"),FVector::DotProduct(T.GetRotation().GetAxisX(),(Eye-T.GetLocation()).GetSafeNormal())>.999f);
        });
        It(TEXT("uses the anchor's location, turned toward the eye, or its own rotation never facing away"),[this,Eye]()
        {
            UWorld* World=UWorld::CreateWorld(EWorldType::EditorPreview,false);
            ON_SCOPE_EXIT { World->DestroyWorld(false); };
            TestNull(TEXT("no anchor yet"),UHapbeatDemoSessionPanelAnchor::Find(World));
            AActor* Owner=World->SpawnActor<AActor>();
            if(!TestNotNull(TEXT("owner"),Owner)) return;
            auto* Anchor=NewObject<UHapbeatDemoSessionPanelAnchor>(Owner);
            Owner->SetRootComponent(Anchor);Anchor->RegisterComponent();
            Anchor->SetWorldLocationAndRotation(FVector(100,30,120),FRotator(0,40,0));
            TestTrue(TEXT("found"),UHapbeatDemoSessionPanelAnchor::Find(World)==Anchor);
            FTransform T=AHapbeatDemoSessionUi::PlacePanel(Eye,FRotator::ZeroRotator,Anchor);
            TestTrue(TEXT("at the anchor"),T.GetLocation().Equals(FVector(100,30,120),.01f));
            const FVector Flat=(Eye-T.GetLocation()).GetSafeNormal2D();
            TestTrue(TEXT("yaw toward the eye"),FVector::DotProduct(T.GetRotation().GetAxisX(),Flat)>.999f);
            TestTrue(TEXT("upright"),FMath::IsNearlyZero(T.GetRotation().GetAxisX().Z,1e-4f));
            Anchor->bUseRotation=true;
            Anchor->SetWorldRotation(FRotator(0,170,0)); // +X toward the eye (which is at -X)
            T=AHapbeatDemoSessionUi::PlacePanel(Eye,FRotator::ZeroRotator,Anchor);
            TestTrue(TEXT("anchor rotation kept"),T.GetRotation().Equals(Anchor->GetComponentQuat(),1e-4f));
            Anchor->SetWorldRotation(FRotator(0,-10,0)); // +X away from the eye
            T=AHapbeatDemoSessionUi::PlacePanel(Eye,FRotator::ZeroRotator,Anchor);
            TestTrue(TEXT("turned round to face the eye"),FVector::DotProduct(T.GetRotation().GetAxisX(),Eye-T.GetLocation())>0);
            TestTrue(TEXT("still upright"),FMath::IsNearlyZero(T.GetRotation().GetAxisZ().Z-1.f,1e-4f));
        });
    });
    Describe(TEXT("Pause"),[this]()
    {
        // Left hand 40 cm in front of the eye (+X), palm toward the eye: wrist below the fingers, thumb side (+Y)
        // ... built so that -cross(middle - wrist, index - little) points back at the eye.
        auto Hand=[](float PinchCm,bool bPalmToEye)
        {
            FHapbeatPauseInput In;In.Eye=FVector(0,0,160);In.bLeftHand=true;
            In.LeftHand.Init(FVector(40,0,150),EHandKeypointCount);
            const float S=bPalmToEye?1.f:-1.f;
            auto Set=[&](EHandKeypoint K,const FVector& P){In.LeftHand[int32(K)]=P;};
            Set(EHandKeypoint::Palm,FVector(40,0,150));
            Set(EHandKeypoint::Wrist,FVector(40,0,142));
            Set(EHandKeypoint::MiddleProximal,FVector(40,0,155));
            Set(EHandKeypoint::IndexProximal,FVector(40,-3*S,155));
            Set(EHandKeypoint::LittleProximal,FVector(40,3*S,154));
            Set(EHandKeypoint::ThumbTip,FVector(36,-4*S,152));
            Set(EHandKeypoint::IndexTip,FVector(36,-4*S,152+PinchCm));
            return In;
        };
        It(TEXT("detects the palm-facing pinch only with the palm toward the eye"),[this,Hand]()
        {
            const FHapbeatPauseInput Toward=Hand(.5f,true), Away=Hand(.5f,false), Open=Hand(5.f,true);
            TestTrue(TEXT("palm to the eye, pinched"),FHapbeatPauseDetector::IsPalmPinch(Toward.LeftHand,Toward.Eye,1.5f));
            TestFalse(TEXT("back of the hand to the eye"),FHapbeatPauseDetector::IsPalmPinch(Away.LeftHand,Away.Eye,1.5f));
            TestFalse(TEXT("not pinched"),FHapbeatPauseDetector::IsPalmPinch(Open.LeftHand,Open.Eye,1.5f));
        });
        It(TEXT("SystemMenu fires on the menu button's rising edge"),[this,Hand]()
        {
            FHapbeatPauseDetector D;
            FHapbeatPauseInput In=Hand(5.f,true);
            for(int32 I=0;I<10;++I) TestFalse(TEXT("an open hand does nothing"),D.Update(In,.1f));
            In.bMenuButton=true;
            TestTrue(TEXT("press"),D.Update(In,.1f));
            TestFalse(TEXT("held"),D.Update(In,.1f));
            In.bMenuButton=false;D.Update(In,.1f);
            In.bMenuButton=true;
            TestTrue(TEXT("second press"),D.Update(In,.1f));
            FHapbeatPauseInput NoHand;NoHand.bMenuButton=true;
            D.Update(FHapbeatPauseInput(),.1f);
            TestTrue(TEXT("without a tracked hand"),D.Update(NoHand,.1f));
        });
        It(TEXT("SystemMenu fires after a short hold of the palm-facing pinch, once until it is let go"),[this,Hand]()
        {
            constexpr float T=.0625f;
            // 1/16 s steps (exact in float): 4 of them stay under the default 0.3 s, the 5th passes it.
            FHapbeatPauseDetector D;
            TestEqual(TEXT("default hold"),D.HoldSeconds,FHapbeatPauseSettings::SystemMenuHoldSeconds);
            const FHapbeatPauseInput Pinch=Hand(.5f,true), Loose=Hand(2.5f,true), Open=Hand(5.f,true), Away=Hand(.5f,false);
            bool Fired=false;
            for(int32 I=0;I<4;++I) Fired|=D.Update(I<2?Pinch:Loose,T); // starts at <= 1.5 cm, holds up to 3 cm
            TestFalse(TEXT("not before 0.3 s"),Fired);
            TestTrue(TEXT("past 0.3 s"),D.Update(Pinch,T));
            for(int32 I=0;I<40;++I) TestFalse(TEXT("still held: once only"),D.Update(I%2?Pinch:Loose,T));
            D.Update(Open,T);
            for(int32 I=0;I<4;++I) TestFalse(TEXT("second hold, not yet"),D.Update(Pinch,T));
            TestTrue(TEXT("again after a release (closes the pause)"),D.Update(Pinch,T));
            D.Update(Open,T);
            for(int32 I=0;I<3;++I) D.Update(Pinch,T);
            D.Update(Away,T);
            for(int32 I=0;I<4;++I) TestFalse(TEXT("turning the palm away restarts the count"),D.Update(Pinch,T));
            TestTrue(TEXT("after a full hold"),D.Update(Pinch,T));
            D.Update(Open,T);
            for(int32 I=0;I<20;++I) TestFalse(TEXT("the back of the hand never fires"),D.Update(Away,T));
            FHapbeatPauseDetector Slow;Slow.HoldSeconds=.5f;
            bool SlowFired=false;
            for(int32 I=0;I<7;++I) SlowFired|=Slow.Update(Pinch,T);
            TestFalse(TEXT("HoldSeconds is the setting"),SlowFired);
            TestTrue(TEXT("at 0.5 s (8 steps)"),Slow.Update(Pinch,T));
        });
        It(TEXT("SystemMenu: the runtime's hand menu flag fires at once and is the same gesture as the hold"),[this,Hand]()
        {
            constexpr float T=.0625f;
            FHapbeatPauseDetector D;
            FHapbeatPauseInput Flag=Hand(.5f,true);Flag.bHandMenu=true;
            const FHapbeatPauseInput Pinch=Hand(.5f,true), Open=Hand(5.f,true);
            TestTrue(TEXT("flag fires at once"),D.Update(Flag,T));
            for(int32 I=0;I<20;++I) TestFalse(TEXT("the pinch held after it does not fire again"),D.Update(Pinch,T));
            D.Update(Open,T);
            for(int32 I=0;I<4;++I) D.Update(Pinch,T);
            TestTrue(TEXT("hold fires first"),D.Update(Pinch,T));
            TestFalse(TEXT("a flag later in the same gesture does nothing"),D.Update(Flag,T));
            D.Update(Open,T);
            FHapbeatPauseInput FlagNoJoints;FlagNoJoints.bHandMenu=true;
            TestTrue(TEXT("flag without joints"),D.Update(FlagNoJoints,T));
            TestFalse(TEXT("flag held"),D.Update(FlagNoJoints,T));
            D.Update(FHapbeatPauseInput(),T);
            TestTrue(TEXT("flag again after a release"),D.Update(FlagNoJoints,T));
            FHapbeatPauseDetector B;B.Gesture=EHapbeatPauseGesture::PalmPinchHold;B.HoldSeconds=FHapbeatPauseSettings::PalmPinchHoldSeconds;
            TestFalse(TEXT("B ignores the flag"),B.Update(FlagNoJoints,T));
        });
        It(TEXT("PalmPinchHold fires after 2 s of the gesture and needs a release before the next"),[this,Hand]()
        {
            // 0.125 s steps: 16 of them are exactly HoldSeconds.
            FHapbeatPauseDetector D;D.Gesture=EHapbeatPauseGesture::PalmPinchHold;D.HoldSeconds=FHapbeatPauseSettings::PalmPinchHoldSeconds;
            const FHapbeatPauseInput Pinch=Hand(.5f,true), Loose=Hand(2.5f,true), Open=Hand(5.f,true), Away=Hand(.5f,false);
            bool Fired=false;
            for(int32 I=0;I<15;++I) Fired|=D.Update(I<2?Pinch:Loose,.125f); // starts at <= 1.5 cm, holds up to 3 cm
            TestFalse(TEXT("not before 2 s"),Fired);
            TestTrue(TEXT("at 2 s"),D.Update(Pinch,.125f));
            for(int32 I=0;I<30;++I) TestFalse(TEXT("still held: once only"),D.Update(Pinch,.125f));
            D.Update(Open,.125f);
            for(int32 I=0;I<15;++I) D.Update(Pinch,.125f);
            TestTrue(TEXT("again after a release"),D.Update(Pinch,.125f));
            D.Update(Open,.125f);
            for(int32 I=0;I<8;++I) D.Update(Pinch,.125f);
            D.Update(Away,.125f);
            for(int32 I=0;I<15;++I) TestFalse(TEXT("turning the palm away restarts the count"),D.Update(Pinch,.125f));
            FHapbeatPauseInput Button=Open;Button.bMenuButton=true;
            TestTrue(TEXT("the controller button works in B too"),D.Update(Button,.125f));
        });
        It(TEXT("Reset waits for a release"),[this,Hand]()
        {
            FHapbeatPauseDetector D;D.Gesture=EHapbeatPauseGesture::PalmPinchHold;D.HoldSeconds=FHapbeatPauseSettings::PalmPinchHoldSeconds;
            const FHapbeatPauseInput Pinch=Hand(.5f,true), Open=Hand(5.f,true);
            for(int32 I=0;I<8;++I) D.Update(Pinch,.125f);
            D.Reset();
            for(int32 I=0;I<30;++I) TestFalse(TEXT("held through the reset"),D.Update(Pinch,.125f));
            D.Update(Open,.125f);
            for(int32 I=0;I<15;++I) D.Update(Pinch,.125f);
            TestTrue(TEXT("after a release"),D.Update(Pinch,.125f));
        });
        It(TEXT("parses the Gesture setting"),[this]()
        {
            EHapbeatPauseGesture G=EHapbeatPauseGesture::SystemMenu;
            TestTrue(TEXT("B"),FHapbeatPauseSettings::ParseGesture(TEXT("palmpinchhold"),G));
            TestTrue(TEXT("B parsed"),G==EHapbeatPauseGesture::PalmPinchHold);
            TestFalse(TEXT("unknown"),FHapbeatPauseSettings::ParseGesture(TEXT("Hold"),G));
            TestTrue(TEXT("unknown leaves it"),G==EHapbeatPauseGesture::PalmPinchHold);
            TestTrue(TEXT("A"),FHapbeatPauseSettings::ParseGesture(TEXT("SystemMenu"),G));
            TestTrue(TEXT("A parsed"),G==EHapbeatPauseGesture::SystemMenu);
        });
        It(TEXT("without the hand gesture only the menu button fires"),[this,Hand]()
        {
            FHapbeatPauseDetector D;D.bHandGesture=false;
            FHapbeatPauseInput Flag=Hand(.5f,true);Flag.bHandMenu=true;
            for(int32 I=0;I<40;++I) TestFalse(TEXT("the menu flag and the held pinch do nothing"),D.Update(Flag,.125f));
            FHapbeatPauseInput Button=Flag;Button.bMenuButton=true;
            TestTrue(TEXT("the controller button still works"),D.Update(Button,.125f));
            FHapbeatPauseDetector B;B.Gesture=EHapbeatPauseGesture::PalmPinchHold;B.HoldSeconds=FHapbeatPauseSettings::PalmPinchHoldSeconds;B.bHandGesture=false;
            for(int32 I=0;I<40;++I) TestFalse(TEXT("B: the held pinch does nothing"),B.Update(Hand(.5f,true),.125f));
        });
        It(TEXT("parses hapbeat-demo-input.json and keeps the gesture on otherwise"),[this]()
        {
            FHapbeatDemoInput Input;FString Error;
            TestTrue(TEXT("default on"),Input.bPauseGesture);
            TestTrue(TEXT("false"),FHapbeatDemoInput::Parse(TEXT("{\"version\":1,\"pause_gesture\":false}\n"),Input,Error));
            TestFalse(TEXT("false parsed"),Input.bPauseGesture);
            TestTrue(TEXT("true, any order"),FHapbeatDemoInput::Parse(TEXT(R"({"pause_gesture":true,"version":1})"),Input,Error));
            TestTrue(TEXT("true parsed"),Input.bPauseGesture);
            const TCHAR* Bad[]={
                TEXT(""),TEXT("not json"),TEXT("[1,2]"),TEXT(R"({"version":1})"),TEXT(R"({"pause_gesture":false})"),
                TEXT(R"({"version":2,"pause_gesture":false})"),TEXT(R"({"version":"1","pause_gesture":false})"),
                TEXT(R"({"version":1,"pause_gesture":0})"),TEXT(R"({"version":1,"pause_gesture":"false"})"),TEXT(R"({"version":1,"pause_gesture":null})"),
                TEXT(R"({"version":1,"pause_gesture":false,"extra":1})")};
            for(const TCHAR* Json:Bad) {
                FHapbeatDemoInput Kept;
                TestFalse(FString::Printf(TEXT("rejects %s"),Json),FHapbeatDemoInput::Parse(Json,Kept,Error));
                TestTrue(FString::Printf(TEXT("gesture kept on by %s"),Json),Kept.bPauseGesture);
            }
            const FString Padded=FString(TEXT(R"({"version":1,"pause_gesture":false)"))+FString::ChrN(1024,' ')+TEXT("}");
            FHapbeatDemoInput Kept;
            TestFalse(TEXT("over 1024 bytes"),FHapbeatDemoInput::Parse(Padded,Kept,Error));
        });
        It(TEXT("pause panel: resume / restart, and Hub only when installed"),[this]()
        {
            UWorld* World=UWorld::CreateWorld(EWorldType::EditorPreview,false);
            ON_SCOPE_EXIT { World->DestroyWorld(false); };
            AHapbeatDemoSessionUi* Ui=World->SpawnActor<AHapbeatDemoSessionUi>();
            if(!TestNotNull(TEXT("ui"),Ui)) return;
            const FVector Eye(0,0,160);
            const FTransform At=AHapbeatDemoSessionUi::PlacePanel(Eye,FRotator::ZeroRotator);
            int32 Count=0;
            auto Press=[&](int32 Button)
            {
                const FHapbeatSessionPanelLayout L=AHapbeatDemoSessionUi::PauseLayout(Count);
                FHapbeatSessionPointerInput In;In.bFinger[1]=true;In.Finger[1]=PanelPoint(At,L.Size,L.Buttons[Button].GetCenter(),8);
                Ui->Step(In,Eye,FRotator::ZeroRotator,.1f);
                In.Finger[1]=PanelPoint(At,L.Size,L.Buttons[Button].GetCenter(),0);
                return Ui->Step(In,Eye,FRotator::ZeroRotator,.1f);
            };
            auto Wait=[&](){FHapbeatSessionPointerInput None;for(int32 I=0;I<11;++I) Ui->Step(None,Eye,FRotator::ZeroRotator,.1f);};
            // Top to bottom: 再開 / 最初からやり直す / Hub に戻る.
            Count=3;Ui->ShowPause(true,FString(),At);
            TestTrue(TEXT("shown"),Ui->IsPauseShown());
            TestFalse(TEXT("not within 1 s"),Press(0).bResume);
            Wait();
            TestTrue(TEXT("accepting"),Ui->IsPauseAccepting());
            TestTrue(TEXT("resume"),Press(0).bResume);
            TestTrue(TEXT("restart"),Press(1).bRestart);
            const auto Hub=Press(2);
            TestTrue(TEXT("hub"),Hub.bHub);TestFalse(TEXT("only hub"),Hub.bResume||Hub.bRestart||Hub.bNext||Hub.bRetry);
            Ui->HidePause();
            TestFalse(TEXT("hidden"),Ui->IsPauseShown());
            // Without the Hub: 再開 / 最初からやり直す only; nothing where the third button was.
            Count=2;Ui->ShowPause(false,FString(),At);Wait();
            TestTrue(TEXT("resume (no hub)"),Press(0).bResume);
            TestTrue(TEXT("restart (no hub)"),Press(1).bRestart);
            const FHapbeatSessionPanelLayout Three=AHapbeatDemoSessionUi::PauseLayout(3);
            FHapbeatSessionPointerInput In;In.bFinger[1]=true;In.Finger[1]=PanelPoint(At,AHapbeatDemoSessionUi::PauseLayout(2).Size,Three.Buttons[2].GetCenter(),8);
            Ui->Step(In,Eye,FRotator::ZeroRotator,.1f);In.Finger[1].X-=8;
            const auto None=Ui->Step(In,Eye,FRotator::ZeroRotator,.1f);
            TestFalse(TEXT("no hub button"),None.bHub||None.bResume||None.bRestart||None.bPauseNext);
            Ui->HidePause();
            // Session with the Hub: 再開 / 最初からやり直す / 次へ / Hub に戻る.
            Count=4;Ui->ShowPause(true,TEXT("次へ：T-Rex"),At);Wait();
            TestTrue(TEXT("resume (4)"),Press(0).bResume);
            TestTrue(TEXT("restart (4)"),Press(1).bRestart);
            const auto Next=Press(2);
            TestTrue(TEXT("next (4)"),Next.bPauseNext);TestFalse(TEXT("only next"),Next.bNext||Next.bHub||Next.bResume||Next.bRestart);
            TestTrue(TEXT("hub (4)"),Press(3).bHub);
            Ui->HidePause();
            // Session without the Hub (last step: デモを終了).
            Count=3;Ui->ShowPause(false,TEXT("デモを終了"),At);Wait();
            TestTrue(TEXT("resume (3)"),Press(0).bResume);
            TestTrue(TEXT("restart (3)"),Press(1).bRestart);
            const auto Finish=Press(2);
            TestTrue(TEXT("finish (3)"),Finish.bPauseNext);TestFalse(TEXT("no hub (3)"),Finish.bHub);
        });
        It(TEXT("a recenter moves the open panel in front of the head without restarting its input delay"),[this]()
        {
            UWorld* World=UWorld::CreateWorld(EWorldType::EditorPreview,false);
            ON_SCOPE_EXIT { World->DestroyWorld(false); };
            AHapbeatDemoSessionUi* Ui=World->SpawnActor<AHapbeatDemoSessionUi>();
            if(!TestNotNull(TEXT("ui"),Ui)) return;
            const FVector Eye(0,0,160);
            Ui->ShowPause(false,FString(),AHapbeatDemoSessionUi::PlacePanel(Eye,FRotator::ZeroRotator));
            FHapbeatSessionPointerInput None;
            for(int32 I=0;I<11;++I) Ui->Step(None,Eye,FRotator::ZeroRotator,.1f);
            TestTrue(TEXT("accepting"),Ui->IsPauseAccepting());
            // After the recenter the user faces +Y (the panel had ended up behind / beside them).
            const FTransform At=AHapbeatDemoSessionUi::PlacePanel(Eye,FRotator(0,90,0));
            Ui->Reposition(At);
            TestTrue(TEXT("still accepting"),Ui->IsPauseAccepting());
            TestTrue(TEXT("in front of the new facing"),At.GetLocation().Equals(FVector(0,55,148),.01f));
            const FHapbeatSessionPanelLayout L=AHapbeatDemoSessionUi::PauseLayout(2);
            FHapbeatSessionPointerInput In;In.bFinger[1]=true;In.Finger[1]=PanelPoint(At,L.Size,L.Buttons[0].GetCenter(),8);Ui->Step(In,Eye,FRotator(0,90,0),.1f);
            In.Finger[1]=PanelPoint(At,L.Size,L.Buttons[0].GetCenter(),0);
            TestTrue(TEXT("pressed at the new place"),Ui->Step(In,Eye,FRotator(0,90,0),.1f).bResume);
            Ui->HidePause();
            Ui->Reposition(AHapbeatDemoSessionUi::PlacePanel(Eye,FRotator::ZeroRotator));
            TestFalse(TEXT("a closed panel stays closed"),Ui->IsPauseShown());
        });
    });
    Describe(TEXT("Recenter"),[this]()
    {
        It(TEXT("the default recenter puts the head over the pawn's start, facing its start yaw, with the eyes 165 cm above it"),[this]()
        {
            // Pawn at (100, 0, 0) turned 90 deg; the head 30 cm in front of it (+Y) and 150 cm up, looking 20 deg further.
            // The start (the floor) is at Z 20.
            const FTransform Pawn(FRotator(0,90,0),FVector(100,0,0));
            const FVector Eye(100,30,150);
            const FTransform T=UHapbeatDemoSessionSubsystem::RecenterPawn(Pawn,Eye,110,FVector(0,0,20),0);
            const FVector NewEye=T.TransformPosition(Pawn.InverseTransformPosition(Eye));
            TestTrue(TEXT("head over the start"),FVector2D(NewEye).IsNearlyZero(.01f));
            TestTrue(TEXT("eyes 165 cm above the start"),FMath::IsNearlyEqual(NewEye.Z,20.f+UHapbeatDemoSessionSubsystem::TargetEyeHeightCm,.01f));
            TestTrue(TEXT("the pawn moved by the eye height offset"),FMath::IsNearlyEqual(T.GetLocation().Z,Pawn.GetLocation().Z+35.f,.01f));
            TestEqual(TEXT("target 165 cm"),UHapbeatDemoSessionSubsystem::TargetEyeHeightCm,165.f);
            TestEqual(TEXT("a 180 cm eye goes down 15 cm"),UHapbeatDemoSessionSubsystem::EyeHeightOffset(180),-15.f);
            TestEqual(TEXT("a seated 120 cm eye goes up 45 cm"),UHapbeatDemoSessionSubsystem::EyeHeightOffset(120),45.f);
            const float NewFacing=T.GetRotation().Rotator().Yaw+(110-90);
            TestTrue(TEXT("facing the start yaw"),FMath::IsNearlyZero(FRotator::NormalizeAxis(NewFacing),.01f));
        });
        It(TEXT("the 視線をリセット button presses like the haptics button and sits where Unity puts it"),[this]()
        {
            UWorld* World=UWorld::CreateWorld(EWorldType::EditorPreview,false);
            ON_SCOPE_EXIT { World->DestroyWorld(false); };
            AHapbeatDemoSessionUi* Ui=World->SpawnActor<AHapbeatDemoSessionUi>();
            if(!TestNotNull(TEXT("ui"),Ui)) return;
            const FVector Eye(0,0,160);
            Ui->SetRecenterButton(true);
            Ui->SetHapticsButton(true,true);
            FHapbeatSessionPointerInput None;
            // Unity DemoSessionCornerButtons: 45 cm away, 30 deg down; 視線をリセット 19.5 deg and haptics 5 deg left
            // of the heading, 88 x 64 mm plates about 10 mm apart (side by side, level, not overlapping), facing the eye.
            const FVector Centre=AHapbeatDemoSessionUi::InViewButtonLocation(Eye,40,true);
            const FVector Haptics=AHapbeatDemoSessionUi::InViewButtonLocation(Eye,40,false);
            TestTrue(TEXT("reset at -19.5 deg"),Centre.Equals(Eye+FRotator(-30,40-19.5f,0).Vector()*45.f,.01f));
            TestTrue(TEXT("haptics at -5 deg"),Haptics.Equals(Eye+FRotator(-30,40-5,0).Vector()*45.f,.01f));
            const float Gap=FVector::Dist(Centre,Haptics)*10.f-88.f;
            TestTrue(TEXT("about 10 mm apart, level"),Gap>9.f&&Gap<11.f&&FMath::IsNearlyEqual(Centre.Z,Haptics.Z,.01f));
            TestTrue(TEXT("reset on the left"),FVector::DotProduct(Haptics-Centre,FRotator(0,40,0).Quaternion().GetRightVector())>0);
            // Placed at once from the head's heading; the head's pitch is ignored.
            Ui->Step(None,Eye,FRotator(-50,40,0),.1f);
            TArray<UWidgetComponent*> Widgets;Ui->GetComponents(Widgets);
            auto Find=[&Widgets](const TCHAR* Name){for(UWidgetComponent* W:Widgets) if(W->GetName()==Name) return W;return (UWidgetComponent*)nullptr;};
            UWidgetComponent* ResetWidget=Find(TEXT("RecenterButton"));UWidgetComponent* HapticsWidget=Find(TEXT("HapticsButton"));
            if(!TestNotNull(TEXT("widgets"),ResetWidget)||!TestNotNull(TEXT("haptics widget"),HapticsWidget)) return;
            TestTrue(TEXT("reset placed"),ResetWidget->GetComponentLocation().Equals(Centre,.01f));
            TestTrue(TEXT("haptics placed"),HapticsWidget->GetComponentLocation().Equals(Haptics,.01f));
            TestTrue(TEXT("facing the eye"),ResetWidget->GetForwardVector().Equals((Eye-Centre).GetSafeNormal(),.001f));
            TestTrue(TEXT("88 x 64 mm"),ResetWidget->GetDrawSize().Equals(FVector2D(176,128))&&HapticsWidget->GetDrawSize().Equals(FVector2D(176,128)));
            // Hiding one keeps the other where it is.
            Ui->SetHapticsButton(false,true);Ui->Step(None,Eye,FRotator(0,40,0),.1f);
            TestTrue(TEXT("reset stays"),ResetWidget->GetComponentLocation().Equals(Centre,.01f));
            // Then it follows a head turn slowly (1 - e^(-2.5 dt) of the way per frame), not at once.
            Ui->Step(None,Eye,FRotator(0,80,0),.1f);
            const FVector Turned=AHapbeatDemoSessionUi::InViewButtonLocation(Eye,80,true);
            TestTrue(TEXT("follows slowly"),ResetWidget->GetComponentLocation().Equals(FMath::Lerp(Centre,Turned,1.f-FMath::Exp(-.25f)),.01f));
            Ui->SetRecenterButton(false);Ui->SetRecenterButton(true);Ui->Step(None,Eye,FRotator(0,40,0),.1f);
            // Looking down at the button (same heading) keeps it still.
            const FTransform At((Eye-Centre).Rotation(),Centre);
            const FVector2D Plate(176,128);
            FHapbeatSessionPointerInput In;In.bFinger[0]=true;In.Finger[0]=PanelPoint(At,Plate,Plate*.5f,8);
            TestFalse(TEXT("approach"),Ui->Step(In,Eye,FRotator(-30,40,0),.1f).bRecenter);
            In.Finger[0]=PanelPoint(At,Plate,Plate*.5f,0);
            const auto E=Ui->Step(In,Eye,FRotator(-30,40,0),.1f);
            TestTrue(TEXT("pressed"),E.bRecenter);TestFalse(TEXT("not haptics"),E.bToggleHaptics);
            Ui->SetRecenterButton(false);
            In.Finger[0]=PanelPoint(At,Plate,Plate*.5f,8);Ui->Step(In,Eye,FRotator(-30,40,0),.1f);
            In.Finger[0]=PanelPoint(At,Plate,Plate*.5f,0);
            TestFalse(TEXT("hidden: nothing"),Ui->Step(In,Eye,FRotator(-30,40,0),.1f).bRecenter);
        });
    });
    Describe(TEXT("Handoff"),[this]()
    {
        It(TEXT("ends once after the application goes to the background"),[this]()
        {
            using EStep=FHapbeatLaunchHandoff::EStep;
            FHapbeatLaunchHandoff H;
            TestTrue(TEXT("idle: nothing"),H.Update(true,.1f)==EStep::None);
            H.Start();
            TestTrue(TEXT("waiting"),H.IsWaiting());
            TestTrue(TEXT("still in front"),H.Update(false,1.f)==EStep::None);
            TestTrue(TEXT("focus lost: exit"),H.Update(true,.1f)==EStep::Exit);
            TestTrue(TEXT("done"),H.IsDone());
            TestTrue(TEXT("not a second time"),H.Update(true,.1f)==EStep::None);
            H.Start();
            TestFalse(TEXT("no restart after exit"),H.IsWaiting());
            TestTrue(TEXT("still nothing"),H.Update(true,10.f)==EStep::None);
        });
        It(TEXT("fails after 5 s in front and does not end the demo"),[this]()
        {
            using EStep=FHapbeatLaunchHandoff::EStep;
            FHapbeatLaunchHandoff H;
            H.Start();
            int32 Exits=0,Fails=0;
            for(int32 I=0;I<49;++I) {const EStep S=H.Update(false,.1f);Exits+=S==EStep::Exit;Fails+=S==EStep::Failed;}
            TestEqual(TEXT("nothing within 4.9 s"),Exits+Fails,0);
            TestTrue(TEXT("failed at 5 s"),H.Update(false,.15f)==EStep::Failed);
            TestFalse(TEXT("no longer waiting"),H.IsWaiting());TestFalse(TEXT("not done"),H.IsDone());
            TestTrue(TEXT("a late focus loss ends nothing"),H.Update(true,.1f)==EStep::None);
            H.Start();
            TestTrue(TEXT("can be tried again"),H.IsWaiting());
            TestTrue(TEXT("then exits"),H.Update(true,.1f)==EStep::Exit);
        });
    });
}
#endif
