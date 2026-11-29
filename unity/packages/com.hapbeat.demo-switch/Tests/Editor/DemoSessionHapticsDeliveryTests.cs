using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Hapbeat.DemoSwitch.Tests
{
    /// <summary>
    /// `haptics_delivery` (contracts demo-session.md 触覚の送り方): a descriptor that declares `fire` keeps the ticket's value
    /// (stream when omitted) and uses it when it starts without a ticket. Only `fire` is ever written into a ticket.
    /// </summary>
    public sealed class DemoSessionHapticsDeliveryTests
    {
        // hapbeat-contracts fixtures/sample-demo-session.json descriptor_fire.
        const string FireDescriptor = @"{""version"":1,""demo_id"":""fps"",""title"":{""ja"":""FPS"",""en"":""FPS""},""minutes"":3,""supports"":{""haptics_toggle"":true},""haptics_delivery"":[""stream"",""fire""],""options"":[]}";
        const string StreamOnlyDescriptor = @"{""version"":1,""demo_id"":""fps"",""title"":{""ja"":""FPS""},""supports"":{""haptics_toggle"":true},""haptics_delivery"":[""stream""],""options"":[]}";
        const string StreamDescriptor = @"{""version"":1,""demo_id"":""fps"",""title"":{""ja"":""FPS""},""supports"":{""haptics_toggle"":true},""options"":[]}";

        static string Ticket(string delivery = null) => @"{""version"":1,""session_id"":""7c21d0e94f3a8b65"",""index"":0,""haptics_ui"":false,""steps"":[" +
            @"{""demo_id"":""fps"",""title"":""FPS"",""package"":""jp.hapbeat.fps"",""activity"":""com.unity3d.player.UnityPlayerGameActivity"",""options"":{},""retry"":false}]," +
            @"""finish"":{""package"":""jp.hapbeat.demohub"",""activity"":""com.unity3d.player.UnityPlayerGameActivity""}" +
            (delivery == null ? "" : @",""haptics_delivery"":""" + delivery + @"""") + "}";

        sealed class LaunchPlatform : IDemoSessionPlatform
        {
            public string Extra;
            public string Descriptor = FireDescriptor;
            public bool TryTakeStringExtra(string name, out string value)
            {
                value = name == DemoSession.TicketExtra ? Extra : null;
                Extra = null;
                return value != null;
            }
            public bool TryLaunch(string packageName, string activityName, string ticketJson, out string error) { error = "none"; return false; }
            public void FinishTask() { }
            public bool TryReadOwnAsset(string name, out string text, out string error)
            {
                text = Descriptor;
                error = text == null ? "none" : null;
                return text != null;
            }
            public bool TryGetOwnComponent(out DemoSessionComponent component) { component = null; return false; }
            public IReadOnlyList<DemoSessionLauncherActivity> ListLauncherActivities() => new DemoSessionLauncherActivity[0];
            public bool TryReadPackageAsset(string packageName, string name, out string text, out string error) { text = null; error = "none"; return false; }
            public bool IsPackageInstalled(string packageName) => false;
        }

        MemoryDemoDeviceOptionStore _store;
        LaunchPlatform _platform;
        List<DemoHapticsDelivery> _changes;

        [SetUp]
        public void SetUp()
        {
            _store = new MemoryDemoDeviceOptionStore();
            _platform = new LaunchPlatform();
            _changes = new List<DemoHapticsDelivery>();
        }

        [TearDown]
        public void TearDown() => DemoSession.ResetForTests();

        /// <summary>A cold start: the bootstrap reads the descriptor and the ticket (null: none) like a launch.</summary>
        void Launch(string ticket)
        {
            DemoSession.ResetForTests(_platform, deviceOptions: _store);
            DemoSession.HapticsDeliveryChanged += _changes.Add;
            _platform.Extra = ticket;
            DemoSession.Initialize("fps", _platform);
        }

        [Test]
        public void DescriptorDeclaresFire()
        {
            Assert.That(DemoSessionDescriptor.TryParse(FireDescriptor, out var descriptor, out var error), Is.True, error);
            Assert.That(descriptor.SupportsFireDelivery, Is.True);
            Assert.That(descriptor.AcceptsHapticsDelivery, Is.True);
            Assert.That(DemoSessionDescriptor.TryParse(StreamDescriptor, out descriptor, out error), Is.True, error);
            Assert.That(descriptor.SupportsFireDelivery, Is.False);
            Assert.That(descriptor.AcceptsHapticsDelivery, Is.False, "No key: a runtime that rejects the field.");
            Assert.That(DemoSessionDescriptor.TryParse(StreamOnlyDescriptor, out descriptor, out error), Is.True, error);
            Assert.That(descriptor.SupportsFireDelivery, Is.False);
            Assert.That(descriptor.AcceptsHapticsDelivery, Is.True, "[\"stream\"]: accepts the field, always streams.");
            foreach (var bad in new[] { "[]", @"[""clip""]", @"[""fire"",""fire""]", @"""fire""", "[1]", "null" })
                Assert.That(DemoSessionDescriptor.TryParse(FireDescriptor.Replace(@"[""stream"",""fire""]", bad), out _, out _), Is.False, bad);
        }

        [Test]
        public void TicketReadsAndWritesOnlyFire()
        {
            Assert.That(DemoSessionTicket.TryParse(Ticket(), out var ticket, out var error), Is.True, error);
            Assert.That(ticket.HapticsDelivery, Is.EqualTo(DemoHapticsDelivery.Stream));
            Assert.That(DemoSessionTicket.TryParse(Ticket("stream"), out ticket, out error), Is.True, error);
            Assert.That(ticket.HapticsDelivery, Is.EqualTo(DemoHapticsDelivery.Stream));
            Assert.That(ticket.ToJson(), Does.Not.Contain("haptics_delivery"), "stream is never written (an older runtime rejects the field).");
            Assert.That(DemoSessionTicket.TryParse(Ticket("fire"), out ticket, out error), Is.True, error);
            Assert.That(ticket.HapticsDelivery, Is.EqualTo(DemoHapticsDelivery.Fire));
            Assert.That(ticket.ToJson(), Does.Contain(@"""haptics_delivery"":""fire"""));
            Assert.That(ticket.WithIndex(1, true).WithRecenterUi(true).WithHandStyle(DemoHandStyle.Skin).WithNarrationVolume(60).WithSession("0123456789abcdef").HapticsDelivery,
                Is.EqualTo(DemoHapticsDelivery.Fire), "Carried over to the next step.");
            Assert.That(ticket.WithHapticsDelivery(DemoHapticsDelivery.Stream).ToJson(), Does.Not.Contain("haptics_delivery"));
            foreach (var bad in new[] { "Fire", "clip", "" })
                Assert.That(DemoSessionTicket.TryParse(Ticket(bad), out _, out _), Is.False, bad);
            Assert.That(DemoSessionTicket.TryParse(Ticket().Replace("}}", @"},""haptics_delivery"":true}"), out _, out _), Is.False);
        }

        [Test]
        public void WithoutAnyTicketNothingIsApplied()
        {
            Launch(null);
            Assert.That(DemoSession.HapticsDelivery, Is.Null, "The SDK's own default holds.");
            Assert.That(_changes, Is.Empty);
        }

        [Test]
        public void AFireTicketIsKeptAndAStreamTicketTurnsItBack()
        {
            Launch(Ticket("fire"));
            Assert.That(DemoSession.IsActive, Is.True);
            Assert.That(DemoSession.HapticsDelivery, Is.EqualTo(DemoHapticsDelivery.Fire));
            Assert.That(_changes, Is.EqualTo(new[] { DemoHapticsDelivery.Fire }));

            _changes.Clear();
            Launch(null);
            Assert.That(DemoSession.IsActive, Is.False);
            Assert.That(DemoSession.HapticsDelivery, Is.EqualTo(DemoHapticsDelivery.Fire), "A launch without a ticket uses the kept value.");
            Assert.That(_changes, Is.EqualTo(new[] { DemoHapticsDelivery.Fire }));

            Launch(Ticket());
            Assert.That(DemoSession.HapticsDelivery, Is.EqualTo(DemoHapticsDelivery.Stream), "Omitted in the ticket: back to stream.");
            Launch(null);
            Assert.That(DemoSession.HapticsDelivery, Is.EqualTo(DemoHapticsDelivery.Stream));
        }

        [Test]
        public void ADemoThatDoesNotDeclareFireIgnoresIt()
        {
            _platform.Descriptor = StreamDescriptor;
            LogAssert.Expect(LogType.Warning, new Regex("haptics_delivery fire ignored"));
            Launch(Ticket("fire"));
            Assert.That(DemoSession.IsActive, Is.True);
            Assert.That(DemoSession.HapticsDelivery, Is.Null);
            Assert.That(_store.TryGet("fps", DemoSession.HapticsDeliveryStoreId, out _), Is.False);
            Assert.That(_changes, Is.Empty);
        }

        [Test]
        public void AStreamOnlyDemoAcceptsFireAndKeepsStreaming()
        {
            _platform.Descriptor = StreamOnlyDescriptor;
            Launch(Ticket("fire"));
            Assert.That(DemoSession.IsActive, Is.True, "The ticket is accepted.");
            Assert.That(DemoSession.HapticsDelivery, Is.Null, "Nothing is applied or kept.");
            Assert.That(_store.TryGet("fps", DemoSession.HapticsDeliveryStoreId, out _), Is.False);
            Assert.That(_changes, Is.Empty);
        }

        [Test]
        public void AnInvalidStoredValueIsStream()
        {
            _store.Set("fps", DemoSession.HapticsDeliveryStoreId, "clip");
            LogAssert.Expect(LogType.Warning, new Regex("Stored haptics_delivery clip is invalid"));
            Launch(null);
            Assert.That(DemoSession.HapticsDelivery, Is.EqualTo(DemoHapticsDelivery.Stream));
        }

        [Test]
        public void TheStoreSlotIsNoOptionId() => Assert.That(DemoSwitchProtocol.IsIdentifier(DemoSession.HapticsDeliveryStoreId), Is.False);
    }
}
