using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Hapbeat.DemoSwitch;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Hapbeat.DemoHub.Tests
{
    public sealed class HubLauncherTests
    {
        IReadOnlyList<DemoSessionCatalogEntry> _catalog;
        DemoSessionDescriptor _volley, _boxing, _trex;
        string _directory;

        [SetUp]
        public void SetUp()
        {
            _catalog = HubCatalog.EditorDummy();
            _volley = _catalog.Single(e => e.Descriptor.DemoId == "volley").Descriptor;
            _boxing = _catalog.Single(e => e.Descriptor.DemoId == "boxing").Descriptor;
            _trex = _catalog.Single(e => e.Descriptor.DemoId == "trex-encounter").Descriptor;
            _directory = Path.Combine(Path.GetTempPath(), "hapbeat-hub-tests-" + System.Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
        }

        // hapbeat-contracts fixtures/sample-demo-session.json descriptor_fire.
        const string FireDescriptor = @"{""version"":1,""demo_id"":""fps"",""title"":{""ja"":""FPS"",""en"":""FPS""},""minutes"":3,""supports"":{""haptics_toggle"":true},""haptics_delivery"":[""stream"",""fire""],""options"":[]}";

        // An Unreal demo whose plugin accepts the field but always streams (fixture descriptor_stream_only, another ID).
        const string StreamOnlyDescriptor = @"{""version"":1,""demo_id"":""safety-mill"",""title"":{""ja"":""Safety Mill""},""supports"":{""haptics_toggle"":true},""haptics_delivery"":[""stream""],""options"":[]}";

        List<DemoSessionCatalogEntry> CatalogWithFire(out DemoSessionDescriptor fps) => CatalogWithFire(out fps, out _);

        List<DemoSessionCatalogEntry> CatalogWithFire(out DemoSessionDescriptor fps, out DemoSessionDescriptor streamOnly)
        {
            Assert.That(DemoSessionDescriptor.TryParse(FireDescriptor, out fps, out var error), Is.True, error);
            Assert.That(DemoSessionDescriptor.TryParse(StreamOnlyDescriptor, out streamOnly, out error), Is.True, error);
            return new List<DemoSessionCatalogEntry>(_catalog)
            {
                new DemoSessionCatalogEntry(fps, "jp.hapbeat.fps", "com.unity3d.player.UnityPlayerGameActivity", "FPS"),
                new DemoSessionCatalogEntry(streamOnly, "com.hapbeat.safetymill", "com.epicgames.unreal.GameActivity", "Safety Mill"),
            };
        }

        [Test]
        public void HapticsDeliveryIsSavedAndStreamByDefault()
        {
            var settings = new HubSettings();
            Assert.That(settings.HapticsDelivery, Is.EqualTo(DemoHapticsDelivery.Stream));
            settings.HapticsDelivery = DemoHapticsDelivery.Fire;
            Assert.That(HubSettings.TryFromJson(settings.ToJson(), out var loaded), Is.True);
            Assert.That(loaded.HapticsDelivery, Is.EqualTo(DemoHapticsDelivery.Fire));
            foreach (var old in new[] { "{\"version\":1}", "{\"version\":1,\"haptics_delivery\":\"clip\"}", "{\"version\":1,\"haptics_delivery\":1}" })
            {
                Assert.That(HubSettings.TryFromJson(old, out loaded), Is.True, old);
                Assert.That(loaded.HapticsDelivery, Is.EqualTo(DemoHapticsDelivery.Stream), old);
            }
        }

        [Test]
        public void FireIsWrittenOnlyWhenEveryStepDeclaresIt()
        {
            var catalog = CatalogWithFire(out var fps, out var streamOnly);
            var finish = new DemoSessionComponent("jp.hapbeat.demohub", "com.unity3d.player.UnityPlayerGameActivity");
            DemoSessionTicket Build(HubPlan plan, DemoHapticsDelivery delivery) => plan.BuildTicket(catalog, finish, DemoSessionTicket.NewSessionId(), false,
                DemoHandStyle.Ghost, false, null, new HubDemoSettings(), delivery);

            var single = HubPlan.Single(fps, new HubDemoSettings());
            Assert.That(Build(single, DemoHapticsDelivery.Fire).ToJson(), Does.Contain("\"haptics_delivery\":\"fire\""));
            Assert.That(Build(single, DemoHapticsDelivery.Stream).ToJson(), Does.Not.Contain("haptics_delivery"), "stream is never written.");

            // The Unreal demo (no haptics_delivery in its descriptor) never receives it, alone or in a plan with a fire demo.
            Assert.That(Build(HubPlan.Single(_trex, new HubDemoSettings()), DemoHapticsDelivery.Fire).ToJson(), Does.Not.Contain("haptics_delivery"));
            var mixed = new HubPlan();
            mixed.Add(fps);
            mixed.Add(_trex);
            LogAssert.Expect(LogType.Warning, new Regex("have no haptics_delivery: trex-encounter"));
            var ticket = Build(mixed, DemoHapticsDelivery.Fire);
            Assert.That(ticket.HapticsDelivery, Is.EqualTo(DemoHapticsDelivery.Stream));
            Assert.That(ticket.ToJson(), Does.Not.Contain("haptics_delivery"));

            // An Unreal demo with the key (["stream"]) accepts the field: a mixed plan with a fire demo carries fire.
            var accepted = new HubPlan();
            accepted.Add(streamOnly);
            accepted.Add(fps);
            Assert.That(Build(accepted, DemoHapticsDelivery.Fire).HapticsDelivery, Is.EqualTo(DemoHapticsDelivery.Fire));
            // Only stream-only demos: nothing uses fire, so it is not written.
            Assert.That(Build(HubPlan.Single(streamOnly, new HubDemoSettings()), DemoHapticsDelivery.Fire).ToJson(), Does.Not.Contain("haptics_delivery"));
            Assert.That(DemoSessionTicket.TryParse(Build(single, DemoHapticsDelivery.Fire).ToJson(), out var parsed, out var error), Is.True, error);
            Assert.That(parsed.HapticsDelivery, Is.EqualTo(DemoHapticsDelivery.Fire));

            // The start extra and HUB_START take the Hub's setting too.
            var settings = new HubSettings { HapticsDelivery = DemoHapticsDelivery.Fire };
            Assert.That(HubStartRequest.TryParse("{\"version\":1,\"demo_id\":\"fps\"}", out var request, out error), Is.True, error);
            var presets = new[] { new HubPlan(), new HubPlan(), new HubPlan() };
            Assert.That(request.BuildTicket(presets, catalog, finish, DemoSessionTicket.NewSessionId(), settings, new HubDemoSettings(), out error).HapticsDelivery,
                Is.EqualTo(DemoHapticsDelivery.Fire), error);
        }

        [Test]
        public void TopShowsOnlyVisibleInstalledItems()
        {
            var presets = new[] { new HubPlan(), new HubPlan(), new HubPlan() };
            presets[0].Add(_volley);
            presets[1].Steps.Add(new HubPlanStep("not-installed", null, true));
            presets[2].Add(_trex);
            var settings = new HubSettings();
            var empty = HubTopItems.Decide(settings, presets, _catalog);
            Assert.That(empty.IsEmpty, Is.True, "Nothing is shown until the operator chooses.");

            settings.VisiblePresets.UnionWith(new[] { 1, 2 });
            settings.VisibleDemos.UnionWith(new[] { "trex-encounter", "volley", "not-installed" });
            var items = HubTopItems.Decide(settings, presets, _catalog);
            Assert.That(items.Presets, Is.EqualTo(new[] { 1 }), "Preset 2 has no installed step; preset 3 is hidden.");
            Assert.That(items.Demos.Select(e => e.Descriptor.DemoId), Is.EqualTo(new[] { "volley", "trex-encounter" }), "Installed only, catalog order.");
            Assert.That(items.IsEmpty, Is.False);

            settings.VisiblePresets.Clear();
            settings.VisibleDemos.Clear();
            settings.VisibleDemos.Add("not-installed");
            Assert.That(HubTopItems.Decide(settings, presets, _catalog).IsEmpty, Is.True);
        }

        [Test]
        public void TileStartsAOneStepSessionWithDescriptorDefaults()
        {
            var finish = new DemoSessionComponent(HubIdentity.PackageName, HubIdentity.ActivityName);
            var ticket = HubPlan.Single(_volley, new HubDemoSettings()).BuildTicket(_catalog, finish, DemoSessionTicket.NewSessionId(), true, DemoHandStyle.Ghost, false, null, new HubDemoSettings());
            Assert.That(DemoSessionTicket.TryParse(ticket.ToJson(), out var parsed, out var error), Is.True, error);
            Assert.That(parsed.Index, Is.Zero);
            Assert.That(parsed.HapticsUi, Is.True);
            Assert.That(parsed.Steps.Count, Is.EqualTo(1));
            Assert.That(parsed.Steps[0].DemoId, Is.EqualTo("volley"));
            Assert.That(parsed.Steps[0].Options, Is.EquivalentTo(new Dictionary<string, string> { ["scene"] = "block", ["tutorial"] = "on", ["points"] = "4" }), "Descriptor defaults, active only.");
            Assert.That(parsed.Steps[0].Retry, Is.False);
            Assert.That(parsed.Finish.PackageName, Is.EqualTo(HubIdentity.PackageName));
            Assert.That(parsed.Finish.ActivityName, Is.EqualTo(HubIdentity.ActivityName));
            Assert.That(parsed.Steps[0].Title, Is.EqualTo("バレーボール スパイク＋ブロック あり 4点先取"));
            Assert.That(parsed.HandStyle, Is.EqualTo(DemoHandStyle.Ghost));
            Assert.That(parsed.RecenterUi, Is.False);
            var shown = HubPlan.Single(_volley, new HubDemoSettings()).BuildTicket(_catalog, finish, DemoSessionTicket.NewSessionId(), false, DemoHandStyle.Ghost, true, null, new HubDemoSettings());
            Assert.That(DemoSessionTicket.TryParse(shown.ToJson(), out parsed, out error), Is.True, error);
            Assert.That(parsed.RecenterUi, Is.True);
        }

        [Test]
        public void FinishedTileReturnsToTopAndFinishedPlanShowsFinishScreen()
        {
            var finish = new DemoSessionComponent(HubIdentity.PackageName, HubIdentity.ActivityName);
            var single = HubPlan.Single(_boxing, new HubDemoSettings()).BuildTicket(_catalog, finish, DemoSessionTicket.NewSessionId(), false, DemoHandStyle.Ghost, false, null, new HubDemoSettings());
            var plan = new HubPlan();
            plan.Add(_volley);
            plan.Add(_boxing);
            var multi = plan.BuildTicket(_catalog, finish, DemoSessionTicket.NewSessionId(), false, DemoHandStyle.Ghost, false, null, new HubDemoSettings());
            Assert.That(DemoHubController.InitialScreen(null), Is.EqualTo(DemoHubController.HubScreen.Top));
            Assert.That(DemoHubController.InitialScreen(single.WithIndex(1, false)), Is.EqualTo(DemoHubController.HubScreen.Top));
            Assert.That(DemoHubController.InitialScreen(multi.WithIndex(2, false)), Is.EqualTo(DemoHubController.HubScreen.Finished));
            Assert.That(DemoHubController.InitialScreen(multi), Is.EqualTo(DemoHubController.HubScreen.Top), "Not finished.");
        }

        [Test]
        public void LongPressFiresOnceAfterOneSecond()
        {
            var hold = new HubHoldGesture();
            Assert.That(hold.Update(false, 0f), Is.False);
            Assert.That(hold.Update(true, 10f), Is.False);
            Assert.That(hold.Update(true, 10.95f), Is.False);
            Assert.That(hold.Progress, Is.EqualTo(0.95f).Within(1e-4));
            Assert.That(hold.Update(true, 11f), Is.True);
            Assert.That(hold.Update(true, 12f), Is.False, "Once per press.");
            Assert.That(hold.Update(false, 12.1f), Is.False);
            Assert.That(hold.Progress, Is.Zero);
            Assert.That(hold.Update(true, 14f), Is.False);
            Assert.That(hold.Update(false, 14.5f), Is.False, "Released early.");
            Assert.That(hold.Update(true, 16f), Is.False);
            Assert.That(hold.Update(true, 17f), Is.True);
            Assert.That(DemoHubController.HoldLabel(0f), Is.EqualTo(HubText.Manage));
            Assert.That(DemoHubController.HoldLabel(0.4f), Is.EqualTo("■■□□□"));
            Assert.That(DemoHubController.HoldLabel(1f), Is.EqualTo("■■■■■"));
        }

        [Test]
        public void SettingsRoundTripAndLegacyPlanMovesToPresetOne()
        {
            var legacy = new HubPlan();
            legacy.Add(_trex);
            var store = new HubPlanStore(_directory);
            Assert.That(store.Save(legacy, HubPlanStore.LegacyLastSlot), Is.True);
            var first = store.LoadSettings();
            Assert.That(first.VisiblePresets, Is.EquivalentTo(new[] { 1 }), "The migrated plan is shown.");
            Assert.That(store.LoadPreset(1).Steps.Single().DemoId, Is.EqualTo("trex-encounter"));
            Assert.That(store.Exists(HubPlanStore.LegacyLastSlot), Is.False);
            Assert.That(first.HapticsUi || first.StaffWaiting || first.RecenterUi || first.VisibleDemos.Count > 0, Is.False, "Defaults are off.");
            Assert.That(first.HandStyle, Is.EqualTo(DemoHandStyle.Ghost), "Ghost hands by default.");
            Assert.That(first.NarrationVolume, Is.EqualTo(50), "Narration volume 50 by default.");

            first.VisiblePresets.Add(3);
            first.VisibleDemos.Add("volley");
            first.HapticsUi = true;
            first.StaffWaiting = true;
            first.RecenterUi = true;
            first.HandStyle = DemoHandStyle.Skin;
            first.NarrationVolume = 80;
            Assert.That(store.SaveSettings(first), Is.True);
            // A later legacy file is not migrated again.
            store.Save(new HubPlan(), HubPlanStore.LegacyLastSlot);
            var loaded = store.LoadSettings();
            Assert.That(loaded.VisiblePresets, Is.EquivalentTo(new[] { 1, 3 }));
            Assert.That(loaded.VisibleDemos, Is.EquivalentTo(new[] { "volley" }));
            Assert.That(loaded.HapticsUi && loaded.StaffWaiting && loaded.RecenterUi, Is.True);
            Assert.That(loaded.HandStyle, Is.EqualTo(DemoHandStyle.Skin));
            Assert.That(loaded.NarrationVolume, Is.EqualTo(80));
            Assert.That(HubSettings.TryFromJson("{\"version\":1,\"hand_style\":\"glove\"}", out var unknown), Is.True);
            Assert.That(unknown.HandStyle, Is.EqualTo(DemoHandStyle.Ghost), "Unknown look: the default.");
            Assert.That(unknown.NarrationVolume, Is.EqualTo(50), "A file from before the narration volume: 50.");
            foreach (var bad in new[] { "55", "110", "-10", "\"60\"", "60.5" })
            {
                Assert.That(HubSettings.TryFromJson("{\"version\":1,\"narration_volume\":" + bad + "}", out var invalid), Is.True, bad);
                Assert.That(invalid.NarrationVolume, Is.EqualTo(50), bad);
            }
            Assert.That(store.LoadPreset(1).Steps.Count, Is.EqualTo(1));

            var fresh = new HubPlanStore(Path.Combine(_directory, "fresh"));
            Assert.That(fresh.LoadSettings().VisiblePresets, Is.Empty, "No legacy plan: nothing shown.");
            Assert.That(HubSettings.TryFromJson("{\"version\":2}", out _), Is.False);
        }

        [Test]
        public void PanelIsPlacedOnceAndMovesOnlyOnRecenter()
        {
            var go = new GameObject("hub test");
            var head = new GameObject("head", typeof(Camera)) { tag = "MainCamera" }.transform;
            try
            {
                var controller = go.AddComponent<DemoHubController>();
                controller.Initialize(_catalog, new HubPlanStore(_directory));
                controller.Show(DemoHubController.HubScreen.Top);
                var panel = controller.Panel.transform;

                head.SetPositionAndRotation(new Vector3(0, 1.6f, 0), Quaternion.Euler(-30, 0, 0));
                controller.TickPlacement(head, false);
                Assert.That(controller.Placed, Is.False, "Before tracking: provisional.");
                head.SetPositionAndRotation(new Vector3(0.2f, 1.5f, 0), Quaternion.Euler(-30, 40, 0));
                controller.TickPlacement(head, true);
                Assert.That(controller.Placed, Is.True);
                var expected = HubPanelPlacement.Target(head.position, head.forward, head.up);
                Assert.That(Vector3.Distance(panel.position, expected.position), Is.LessThan(1e-4f));
                Assert.That(panel.position.y, Is.EqualTo(1.5f - HubPanelPlacement.Drop).Within(1e-4f), "Pitch ignored: below eye height.");
                Assert.That(Vector3.ProjectOnPlane(panel.position - head.position, Vector3.up).magnitude, Is.EqualTo(HubPanelPlacement.Distance).Within(1e-4f));

                // Turning, walking and switching screens never move it.
                head.SetPositionAndRotation(new Vector3(-0.5f, 1.2f, 0.3f), Quaternion.Euler(10, -120, 0));
                controller.TickPlacement(head, true);
                controller.Show(DemoHubController.HubScreen.Manage);
                controller.Show(DemoHubController.HubScreen.Finished);
                controller.Show(DemoHubController.HubScreen.Top);
                Assert.That(Vector3.Distance(panel.position, expected.position), Is.LessThan(1e-4f));
                Assert.That(Quaternion.Angle(panel.rotation, expected.rotation), Is.LessThan(0.01f));

                // 視線をリセット (the package's button, DemoRecenter.Recentered) places the panel in front again.
                typeof(DemoHubController).GetMethod("Recenter", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(controller, null);
                var main = Camera.main.transform; // The test head, or an open scene's own main camera.
                Assert.That(Vector3.Distance(panel.position, HubPanelPlacement.Target(main.position, main.forward, main.up).position), Is.LessThan(1e-4f));
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(head.gameObject);
            }
        }

        /// <summary>Text boxes truncate vertically: each must hold its explicit lines at its font size (best-fit labels at their smallest size).</summary>
        static void AssertTextsFitTheirLines(DemoHubController controller, string what)
        {
            var panel = controller.Panel;
            var texts = panel.GetComponentsInChildren<UnityEngine.UI.Text>(true);
            Assert.That(texts, Is.Not.Empty, what);
            foreach (var text in texts)
            {
                var size = text.resizeTextForBestFit ? text.resizeTextMinSize : text.fontSize;
                var lines = Mathf.Max(1, text.text.Split('\n').Length);
                Assert.That(text.rectTransform.rect.height, Is.GreaterThanOrEqualTo(lines * panel.LineHeight(size)),
                    what + ": \"" + text.text + "\" (size " + size + ", " + lines + " line(s))");
            }
        }

        [Test]
        public void EveryHubTextBoxIsAtLeastItsLinesTall()
        {
            var go = new GameObject("hub test");
            try
            {
                var controller = go.AddComponent<DemoHubController>();
                controller.Initialize(_catalog, new HubPlanStore(_directory));
                controller.Show(DemoHubController.HubScreen.Top);
                AssertTextsFitTheirLines(controller, "top, nothing to show");

                controller.Preset(1).Add(_volley);
                controller.Settings.VisiblePresets.Add(1);
                controller.Settings.VisibleDemos.UnionWith(new[] { "volley", "boxing", "trex-encounter" });
                controller.Show(DemoHubController.HubScreen.Top);
                AssertTextsFitTheirLines(controller, "top");

                controller.Settings.StaffWaiting = true;
                controller.Show(DemoHubController.HubScreen.Top);
                AssertTextsFitTheirLines(controller, "staff waiting");
                controller.Settings.StaffWaiting = false;

                controller.Show(DemoHubController.HubScreen.Manage);
                controller.SelectTab(1);
                AssertTextsFitTheirLines(controller, "manage, empty plan");
                controller.SelectTab(0);
                AssertTextsFitTheirLines(controller, "manage, step hint");
                controller.SelectStep(0);
                AssertTextsFitTheirLines(controller, "manage, step editor");
                controller.SelectTab(DemoHubController.TilesTab);
                AssertTextsFitTheirLines(controller, "manage, tiles");

                controller.Show(DemoHubController.HubScreen.Finished);
                AssertTextsFitTheirLines(controller, "finished");
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void ManageScreenShowsAll32StepsWithoutPages()
        {
            var go = new GameObject("hub test");
            try
            {
                var controller = go.AddComponent<DemoHubController>();
                controller.Initialize(_catalog, new HubPlanStore(_directory));
                controller.Show(DemoHubController.HubScreen.Manage);
                for (var i = 0; i < HubPlan.MaxSteps; i++) controller.EditedPlan.Add(i % 2 == 0 ? _volley : _trex);
                controller.SelectStep(0);
                Assert.That(controller.GridRows, Is.EqualTo(DemoHubController.RowsPerColumn), "Two columns of 16.");
                var size = controller.Panel.Size;

                var buttons = Buttons(controller);
                for (var i = 1; i <= HubPlan.MaxSteps; i++)
                    Assert.That(buttons.Count(b => b.Label.StartsWith(i + ". ")), Is.EqualTo(1), "Row " + i);
                Assert.That(buttons.Count(b => b.Label == HubText.Grip), Is.EqualTo(HubPlan.MaxSteps));
                Assert.That(buttons.Count(b => b.Label == HubText.Up), Is.EqualTo(HubPlan.MaxSteps));
                Assert.That(buttons.Count(b => b.Label == HubText.Down), Is.EqualTo(HubPlan.MaxSteps));
                Assert.That(buttons.Count(b => b.Label == HubText.Remove), Is.EqualTo(HubPlan.MaxSteps));
                Assert.That(buttons.Count(b => b.Label.StartsWith("モード：")), Is.EqualTo(1), "Options of the selected step.");
                AssertInsideWithoutOverlap(controller);

                controller.SelectTab(DemoHubController.TilesTab);
                Assert.That(controller.Panel.Size.x, Is.EqualTo(size.x), "Same width on every tab.");
                Assert.That(controller.GridRows, Is.EqualTo(_catalog.Count), "Tiles: one row per installed demo.");
                AssertInsideWithoutOverlap(controller);
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void ManageHeightFollowsTheLongerColumnAndKeepsTheTopInPlace()
        {
            var go = new GameObject("hub test");
            try
            {
                var controller = go.AddComponent<DemoHubController>();
                controller.Initialize(_catalog, new HubPlanStore(_directory));
                controller.Show(DemoHubController.HubScreen.Manage);
                Assert.That(controller.GridRows, Is.EqualTo(3), "Catalog 3 rows (and the step hint).");
                var catalogPosition = Buttons(controller).First(b => b.Label == "バレーボール").Rect.anchoredPosition;
                Vector3 TopLeft() => controller.Panel.transform.TransformPoint(new Vector3(-controller.Panel.Size.x * 0.5f, controller.Panel.Size.y * 0.5f, 0));
                var topLeft = TopLeft();
                var height = controller.Panel.Size.y;
                for (var i = 0; i < 10; i++) Press(Buttons(controller).First(b => b.Label == "バレーボール"));
                Assert.That(controller.EditedPlan.Steps.Count, Is.EqualTo(10));
                Assert.That(controller.GridRows, Is.EqualTo(10), "Plan 10 rows.");
                Assert.That(controller.Panel.Size.y - height, Is.EqualTo(7 * 43f).Within(1e-3f), "Seven more rows of 40 mm + 3 mm gap.");
                Assert.That(Vector3.Distance(TopLeft(), topLeft), Is.LessThan(1e-5f), "Tabs and catalog stay where they were.");
                Assert.That(Buttons(controller).First(b => b.Label == "バレーボール").Rect.anchoredPosition - new Vector2(-controller.Panel.Size.x * 0.5f, controller.Panel.Size.y * 0.5f),
                    Is.EqualTo(catalogPosition - new Vector2(-controller.Panel.Size.x * 0.5f, height * 0.5f)));
                AssertInsideWithoutOverlap(controller);

                controller.SelectTab(1);
                Assert.That(controller.GridRows, Is.EqualTo(3), "Each preset tab fits its own plan.");
                controller.SelectTab(0);
                controller.SelectStep(9);
                Assert.That(controller.GridRows, Is.EqualTo(10));

                // Nothing between the grid and the footer, then 手の見た目, 触覚テスト and 完了 side by side.
                var buttons = Buttons(controller);
                var lastRow = buttons.Where(b => b.Label.StartsWith("10. ")).Single();
                var hand = buttons.Single(b => b.Label == HubText.HandStyleGhost);
                var test = buttons.Single(b => b.Label == HubText.HapticsTest);
                var done = buttons.Single(b => b.Label == HubText.Done);
                Assert.That(Bottom(lastRow) - Top(hand), Is.LessThan(10f), "No empty rows above the footer.");
                Assert.That(Left(test) - Right(hand), Is.EqualTo(8f).Within(1e-3f));
                Assert.That(Left(done) - Right(test), Is.EqualTo(8f).Within(1e-3f));
                Assert.That(controller.Panel.Size.x * 0.5f - Right(done), Is.LessThan(40f), "No wide blank on the right of the footer.");
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void HapticsTestHandsTheToneToTheOutputAndShowsTheAddress()
        {
            var go = new GameObject("hub test");
            try
            {
                var controller = go.AddComponent<DemoHubController>();
                float[] samples = null;
                int rate = 0, calls = 0;
                float gain = 0f;
                string failure = null, target = "unset";
                // Never the SDK: nothing is sent to a device.
                controller.HapticsOutput = (float[] s, int r, float g, string t, out string error) =>
                {
                    calls++;
                    samples = s;
                    rate = r;
                    gain = g;
                    target = t;
                    error = failure;
                    return failure == null;
                };
                controller.Initialize(_catalog, new HubPlanStore(_directory));
                controller.Show(DemoHubController.HubScreen.Manage);
                var size = controller.Panel.Size;

                Press(Buttons(controller).Single(b => b.Label == HubText.HapticsTest));
                Assert.That(calls, Is.EqualTo(1));
                Assert.That(rate, Is.EqualTo(16000));
                Assert.That(gain, Is.EqualTo(0.5f), "Fixed moderate level.");
                Assert.That(samples.Length, Is.EqualTo(16000), "1 s.");
                Assert.That(target, Is.Null, "The whole device address.");
                Assert.That(samples[0], Is.EqualTo(0f).Within(1e-6f));
                Assert.That(samples[40], Is.EqualTo(1f).Within(1e-4f), "100 Hz: the first peak a quarter period (2.5 ms) in.");
                Assert.That(samples[120], Is.EqualTo(-1f).Within(1e-4f));
                Assert.That(samples.Max(), Is.EqualTo(1f).Within(1e-4f));
                Assert.That(controller.Screen, Is.EqualTo(DemoHubController.HubScreen.Manage), "The screen stays.");
                Assert.That(Texts(controller), Has.Member("触覚テスト: プレイヤー 指定なし / グループ 指定なし へ 100 Hz・1 秒"));
                Assert.That(controller.Panel.Size, Is.EqualTo(size), "The status line never moves the footer.");
                AssertInsideWithoutOverlap(controller);
                Assert.That(DemoHubController.HapticsTestLine(new DemoDeviceAddress(3, 7)), Is.EqualTo("触覚テスト: プレイヤー 3 / グループ 7 へ 100 Hz・1 秒"));

                // CONTROL haptics_test with a position: 0.6 s to that position of the address only.
                foreach (var (position, expected, label) in new[]
                         { ("neck", "*/pos_neck", "首"), ("right_wrist", "*/pos_r_wrist", "右手首"), ("left_wrist", "*/pos_l_wrist", "左手首") })
                {
                    Assert.That(controller.TryPlayHapticsTest(position, out _), Is.True, position);
                    Assert.That(target, Is.EqualTo(expected));
                    Assert.That(samples.Length, Is.EqualTo(9600), "0.6 s.");
                    Assert.That(samples[0], Is.EqualTo(0f).Within(1e-6f));
                    Assert.That(Texts(controller), Has.Member("触覚テスト: " + label + "（プレイヤー 指定なし / グループ 指定なし）へ 100 Hz・0.6 秒"));
                }
                Assert.That(controller.Panel.Size, Is.EqualTo(size), "The status line never moves the footer.");
                AssertInsideWithoutOverlap(controller);
                calls = 1;

                // CONTROL haptics_test on the top screen.
                controller.Show(DemoHubController.HubScreen.Top);
                failure = "The Hapbeat SDK is not connected.";
                Assert.That(controller.TryPlayHapticsTest(string.Empty, out var error), Is.False);
                Assert.That(error, Is.EqualTo(failure));
                Assert.That(Texts(controller), Has.Member(HubText.HapticsTestFailed + failure));
                Assert.That(controller.Screen, Is.EqualTo(DemoHubController.HubScreen.Top));

                // A Hub built without the SDK: refused, and the button cannot be pressed.
                controller.HapticsOutput = null;
                Assert.That(controller.HasHapticsTest, Is.False);
                Assert.That(controller.TryPlayHapticsTest(string.Empty, out error), Is.False);
                Assert.That(error, Is.Not.Empty);
                controller.Show(DemoHubController.HubScreen.Manage);
                Assert.That(Buttons(controller).Single(b => b.Label == HubText.HapticsTest).Interactable, Is.False);
                Assert.That(calls, Is.EqualTo(2));
            }
            finally { Object.DestroyImmediate(go); }
        }

        static float Top(DemoSessionButton b) => b.Rect.anchoredPosition.y + b.Rect.sizeDelta.y * 0.5f;
        static float Bottom(DemoSessionButton b) => b.Rect.anchoredPosition.y - b.Rect.sizeDelta.y * 0.5f;
        static float Left(DemoSessionButton b) => b.Rect.anchoredPosition.x - b.Rect.sizeDelta.x * 0.5f;
        static float Right(DemoSessionButton b) => b.Rect.anchoredPosition.x + b.Rect.sizeDelta.x * 0.5f;

        static void SetHold(DemoSessionButton button, bool held, bool captured, Vector2 point)
        {
            var type = typeof(DemoSessionButton);
            type.GetProperty(nameof(DemoSessionButton.Held)).SetValue(button, held);
            type.GetProperty(nameof(DemoSessionButton.Captured)).SetValue(button, captured);
            type.GetProperty(nameof(DemoSessionButton.CapturePoint)).SetValue(button, point);
        }

        [Test]
        public void LongPressedGripDragsTheRowToTheInsertionLine()
        {
            var go = new GameObject("hub test");
            try
            {
                var controller = go.AddComponent<DemoHubController>();
                controller.Initialize(_catalog, new HubPlanStore(_directory));
                controller.Show(DemoHubController.HubScreen.Manage);
                controller.EditedPlan.Add(_volley);
                controller.EditedPlan.Add(_boxing);
                controller.EditedPlan.Add(_trex);
                controller.SelectStep(0);
                var grip = controller.Grips[0];
                var start = grip.Rect.anchoredPosition;
                SetHold(grip, true, true, start);
                controller.UpdateDrag(10f);
                controller.UpdateDrag(10f + DemoHubController.DragHoldSeconds - 0.05f);
                Assert.That(controller.DragFrom, Is.EqualTo(-1), "Not before the long press.");
                controller.UpdateDrag(10f + DemoHubController.DragHoldSeconds + 0.01f);
                Assert.That(controller.DragFrom, Is.Zero);

                // Finger slides down past the last row (off the grip: no longer Held, still Captured).
                var below = new Vector2(start.x + 30f, controller.Grips[2].Rect.anchoredPosition.y - 25f);
                SetHold(grip, false, true, below);
                controller.UpdateDrag(11f);
                Assert.That(controller.DropSlot, Is.EqualTo(3), "After the last step.");
                var line = controller.Panel.GetComponentsInChildren<UnityEngine.UI.Image>().Single(i => i.gameObject.name == "Rect");
                Assert.That(line.gameObject.activeSelf, Is.True, "Insertion line shown.");
                Assert.That(line.rectTransform.anchoredPosition.y, Is.LessThan(Bottom(controller.Grips[2])).And.GreaterThan(Bottom(controller.Grips[2]) - 5f));

                SetHold(grip, false, false, below);
                controller.UpdateDrag(11.1f);
                Assert.That(controller.EditedPlan.Steps.Select(s => s.DemoId), Is.EqualTo(new[] { "boxing", "trex-encounter", "volley" }), "Inserted, not swapped.");
                Assert.That(controller.SelectedStep, Is.EqualTo(2), "The selection follows.");
                Assert.That(Buttons(controller).Single(b => b.Label.StartsWith("3. ")).IsFlashing, Is.True);

                // Upward, between rows 1 and 2.
                grip = controller.Grips[2];
                SetHold(grip, true, true, grip.Rect.anchoredPosition);
                controller.UpdateDrag(20f);
                controller.UpdateDrag(21f);
                var between = new Vector2(grip.Rect.anchoredPosition.x, (Bottom(controller.Grips[0]) + Top(controller.Grips[1])) * 0.5f);
                SetHold(grip, false, true, between);
                controller.UpdateDrag(21.1f);
                Assert.That(controller.DropSlot, Is.EqualTo(1));
                SetHold(grip, false, false, between);
                controller.UpdateDrag(21.2f);
                Assert.That(controller.EditedPlan.Steps.Select(s => s.DemoId), Is.EqualTo(new[] { "boxing", "volley", "trex-encounter" }));
                Assert.That(controller.SelectedStep, Is.EqualTo(1));

                // Released where it was: nothing changes.
                grip = controller.Grips[0];
                SetHold(grip, true, true, grip.Rect.anchoredPosition);
                controller.UpdateDrag(30f);
                controller.UpdateDrag(31f);
                SetHold(grip, false, false, grip.Rect.anchoredPosition);
                controller.UpdateDrag(31.1f);
                Assert.That(controller.EditedPlan.Steps.Select(s => s.DemoId), Is.EqualTo(new[] { "boxing", "volley", "trex-encounter" }));
                Assert.That(controller.DragFrom, Is.EqualTo(-1));
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void ManyDemosFitWithoutPages()
        {
            var catalog = new List<DemoSessionCatalogEntry>();
            for (var i = 0; i < 20; i++)
            {
                var json = "{\"version\":1,\"demo_id\":\"demo-" + i + "\",\"title\":{\"ja\":\"デモ " + i + "\"},\"minutes\":2,\"supports\":{\"haptics_toggle\":false},\"options\":[]}";
                Assert.That(DemoSessionDescriptor.TryParse(json, out var descriptor, out var error), Is.True, error);
                catalog.Add(new DemoSessionCatalogEntry(descriptor, "jp.hapbeat.demo" + i, "com.unity3d.player.UnityPlayerGameActivity", "Demo " + i));
            }
            var go = new GameObject("hub test");
            try
            {
                var controller = go.AddComponent<DemoHubController>();
                controller.Initialize(catalog, new HubPlanStore(_directory));
                foreach (var entry in catalog) controller.Settings.VisibleDemos.Add(entry.Descriptor.DemoId);
                controller.Settings.VisiblePresets.Add(1);
                controller.Preset(1).Add(catalog[0].Descriptor);
                controller.Show(DemoHubController.HubScreen.Top);
                Assert.That(Buttons(controller).Count(b => b.Label.StartsWith("デモ ")), Is.EqualTo(catalog.Count), "Every tile at once.");
                AssertInsideWithoutOverlap(controller);

                controller.Show(DemoHubController.HubScreen.Manage);
                Assert.That(Buttons(controller).Count(b => b.Label.StartsWith("デモ ")), Is.EqualTo(catalog.Count), "Whole catalog.");
                AssertInsideWithoutOverlap(controller);
                controller.SelectTab(DemoHubController.TilesTab);
                Assert.That(Buttons(controller).Count(b => b.Label == HubText.TileOn), Is.EqualTo(catalog.Count));
                AssertInsideWithoutOverlap(controller);
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void MovingARowKeepsItSelectedAndFlashesIt()
        {
            var go = new GameObject("hub test");
            try
            {
                var controller = go.AddComponent<DemoHubController>();
                controller.Initialize(_catalog, new HubPlanStore(_directory));
                controller.Show(DemoHubController.HubScreen.Manage);
                controller.EditedPlan.Add(_volley);
                controller.EditedPlan.Add(_boxing);
                controller.EditedPlan.Add(_trex);
                controller.SelectStep(2);
                controller.Move(2, 1);
                Assert.That(controller.EditedPlan.Steps.Select(s => s.DemoId), Is.EqualTo(new[] { "volley", "trex-encounter", "boxing" }));
                Assert.That(controller.SelectedStep, Is.EqualTo(1), "The selection follows the moved step.");
                var moved = Buttons(controller).Single(b => b.Label.StartsWith("2. "));
                Assert.That(moved.Label, Is.EqualTo("2. T-Rex エンカウンター"));
                Assert.That(moved.IsFlashing && moved.Highlighted, Is.True);
                Assert.That(Buttons(controller).Single(b => b.Label.StartsWith("3. ")).IsFlashing, Is.False);
                controller.RemoveStep(0);
                Assert.That(controller.SelectedStep, Is.Zero);
                Assert.That(controller.EditedPlan.Steps.Count, Is.EqualTo(2));
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void HandStyleChoiceIsSavedAndSentInTickets()
        {
            var go = new GameObject("hub test");
            try
            {
                var store = new HubPlanStore(_directory);
                var controller = go.AddComponent<DemoHubController>();
                controller.Initialize(_catalog, store);
                controller.Show(DemoHubController.HubScreen.Manage);
                var toggle = Buttons(controller).Single(b => b.Label == HubText.HandStyleGhost);
                var width = toggle.Rect.sizeDelta.x;
                Press(toggle);
                Assert.That(controller.Settings.HandStyle, Is.EqualTo(DemoHandStyle.Skin));
                var skin = Buttons(controller).Single(b => b.Label == HubText.HandStyleSkin);
                Assert.That(skin.Rect.sizeDelta.x, Is.EqualTo(width), "Fixed width: no layout shift.");
                Assert.That(store.LoadSettings().HandStyle, Is.EqualTo(DemoHandStyle.Skin), "Saved at once.");

                var finish = new DemoSessionComponent(HubIdentity.PackageName, HubIdentity.ActivityName);
                var ticket = HubPlan.Single(_trex, new HubDemoSettings()).BuildTicket(_catalog, finish, DemoSessionTicket.NewSessionId(), false, controller.Settings.HandStyle, false, null, new HubDemoSettings());
                Assert.That(ticket.ToJson(), Does.Contain("\"hand_style\":\"skin\""));
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void NarrationVolumeIsSteppedSavedWarnedAndSentOnlyWhenNotTheDefault()
        {
            var go = new GameObject("hub test");
            try
            {
                var store = new HubPlanStore(_directory);
                var controller = go.AddComponent<DemoHubController>();
                controller.Initialize(_catalog, store);
                controller.Show(DemoHubController.HubScreen.Manage);
                var size = controller.Panel.Size;
                Assert.That(Texts(controller), Has.Member("ナレーション音量：50%"));
                Assert.That(Texts(controller), Has.No.Member(HubText.NarrationVolumeNote), "No note at the default.");
                var hand = Buttons(controller).Single(b => b.Label == HubText.HandStyleGhost);
                var up = Buttons(controller).Single(b => b.Label == HubText.NarrationUp);
                Assert.That(up.Rect.anchoredPosition.y, Is.LessThan(hand.Rect.anchoredPosition.y), "Below the footer row.");
                var upPosition = up.Rect.anchoredPosition;
                AssertInsideWithoutOverlap(controller);

                Press(up);
                Assert.That(controller.Settings.NarrationVolume, Is.EqualTo(60));
                Assert.That(store.LoadSettings().NarrationVolume, Is.EqualTo(60), "Saved at once.");
                Assert.That(Texts(controller), Has.Member("ナレーション音量：60%"));
                Assert.That(Texts(controller), Has.Member(HubText.NarrationVolumeNote), "Warned while not 50.");
                Assert.That(controller.Panel.Size, Is.EqualTo(size), "The note line is reserved: no layout shift.");
                Assert.That(Buttons(controller).Single(b => b.Label == HubText.NarrationUp).Rect.anchoredPosition, Is.EqualTo(upPosition));
                AssertInsideWithoutOverlap(controller);

                var finish = new DemoSessionComponent(HubIdentity.PackageName, HubIdentity.ActivityName);
                var ticket = HubPlan.Single(_trex, new HubDemoSettings()).BuildTicket(_catalog, finish, DemoSessionTicket.NewSessionId(), false, DemoHandStyle.Ghost, false,
                    controller.Settings.TicketNarrationVolume, new HubDemoSettings());
                Assert.That(ticket.ToJson(), Does.Contain("\"narration_volume\":60"));

                for (var i = 0; i < 10; i++) Press(Buttons(controller).Single(b => b.Label == HubText.NarrationDown));
                Assert.That(controller.Settings.NarrationVolume, Is.EqualTo(0), "Stops at 0.");
                Assert.That(Buttons(controller).Single(b => b.Label == HubText.NarrationDown).Interactable, Is.False);
                for (var i = 0; i < 12; i++) Press(Buttons(controller).Single(b => b.Label == HubText.NarrationUp));
                Assert.That(controller.Settings.NarrationVolume, Is.EqualTo(100), "Stops at 100.");
                Assert.That(Buttons(controller).Single(b => b.Label == HubText.NarrationUp).Interactable, Is.False);
                for (var i = 0; i < 5; i++) Press(Buttons(controller).Single(b => b.Label == HubText.NarrationDown));
                Assert.That(controller.Settings.NarrationVolume, Is.EqualTo(50));
                Assert.That(Texts(controller), Has.No.Member(HubText.NarrationVolumeNote));
                Assert.That(controller.Settings.TicketNarrationVolume, Is.Null, "50 is omitted: demos older than the narration volume accept the ticket.");
                ticket = HubPlan.Single(_trex, new HubDemoSettings()).BuildTicket(_catalog, finish, DemoSessionTicket.NewSessionId(), false, DemoHandStyle.Ghost, false,
                    controller.Settings.TicketNarrationVolume, new HubDemoSettings());
                Assert.That(ticket.ToJson(), Does.Not.Contain("narration_volume"));

                controller.SelectTab(DemoHubController.TilesTab);
                Assert.That(controller.Panel.Size.x, Is.EqualTo(size.x), "Same width on every tab.");
                AssertInsideWithoutOverlap(controller);
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void RecenterButtonChoiceShowsTheHubsButtonAndIsSentInTickets()
        {
            var go = new GameObject("hub test");
            try
            {
                DemoSession.SetRecenterUiVisible(false);
                var store = new HubPlanStore(_directory);
                var controller = go.AddComponent<DemoHubController>();
                controller.Initialize(_catalog, store);
                Assert.That(DemoSession.RecenterUiVisible, Is.False, "Hidden by default.");
                controller.Show(DemoHubController.HubScreen.Manage);
                var toggle = Buttons(controller).Single(b => b.Label == HubText.RecenterUiOff);
                var width = toggle.Rect.sizeDelta.x;
                Press(toggle);
                Assert.That(controller.Settings.RecenterUi, Is.True);
                Assert.That(DemoSession.RecenterUiVisible, Is.True, "The Hub's own button follows the choice.");
                var shown = Buttons(controller).Single(b => b.Label == HubText.RecenterUiOn);
                Assert.That(shown.Rect.sizeDelta.x, Is.EqualTo(width), "Fixed width: no layout shift.");
                Assert.That(shown.Highlighted, Is.True);
                Assert.That(store.LoadSettings().RecenterUi, Is.True, "Saved at once.");
                AssertInsideWithoutOverlap(controller);

                DemoSession.SetRecenterUiVisible(false);
                var again = new GameObject("hub test 2");
                try
                {
                    again.AddComponent<DemoHubController>().Initialize(_catalog, store);
                    Assert.That(DemoSession.RecenterUiVisible, Is.True, "Applied from the saved settings at start.");
                }
                finally { Object.DestroyImmediate(again); }
            }
            finally
            {
                Object.DestroyImmediate(go);
                DemoSession.SetRecenterUiVisible(false);
            }
        }

        static IReadOnlyList<DemoSessionButton> Buttons(DemoHubController controller) => controller.Panel.Buttons;

        /// <summary>The panel's own press path (internal to the package), as a poke or trigger would call it.</summary>
        static void Press(DemoSessionButton button) =>
            typeof(DemoSessionButton).GetMethod("Press", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(button, null);

        /// <summary>Every button lies inside the panel, none overlap, and each is at least 40 mm tall (pokable).</summary>
        static void AssertInsideWithoutOverlap(DemoHubController controller)
        {
            var half = controller.Panel.Size * 0.5f;
            var rects = Buttons(controller).Select(b => (b.Label, rect: new Rect(b.Rect.anchoredPosition - b.Rect.sizeDelta * 0.5f, b.Rect.sizeDelta))).ToList();
            foreach (var (label, rect) in rects)
            {
                Assert.That(rect.xMin >= -half.x && rect.xMax <= half.x && rect.yMin >= -half.y && rect.yMax <= half.y, Is.True, label + " inside the panel " + rect);
                Assert.That(rect.height, Is.GreaterThanOrEqualTo(DemoHubController.RowHeight - 1e-3f), label + " pokable height");
            }
            for (var a = 0; a < rects.Count; a++)
                for (var b = a + 1; b < rects.Count; b++)
                    Assert.That(rects[a].rect.Overlaps(rects[b].rect), Is.False, rects[a].Label + " overlaps " + rects[b].Label);
        }

        [Test]
        public void ControllerScreensBuildAndStartFailsSafelyInTheEditor()
        {
            var go = new GameObject("hub test");
            try
            {
                var controller = go.AddComponent<DemoHubController>();
                controller.Initialize(_catalog, new HubPlanStore(_directory));
                controller.Show(DemoHubController.HubScreen.Top);
                Assert.That(Texts(controller), Has.Member(HubText.NothingToShow));
                Assert.That(controller.ManageButton, Is.Not.Null);

                controller.Show(DemoHubController.HubScreen.Manage);
                controller.EditedPlan.Add(_volley);
                controller.Settings.VisiblePresets.Add(1);
                controller.Settings.VisibleDemos.Add("boxing");
                controller.SelectTab(DemoHubController.TilesTab);
                Assert.That(Texts(controller), Has.Member(HubText.TilesHeading));
                controller.SelectTab(0);
                controller.Show(DemoHubController.HubScreen.Finished);
                controller.Show(DemoHubController.HubScreen.Top);
                Assert.That(Texts(controller).Any(t => t.StartsWith(HubText.Preset + " 1")), Is.True);
                Assert.That(Texts(controller).Any(t => t.StartsWith("ボクシング")), Is.True, "Tiles use the descriptor title.");

                LogAssert.Expect(LogType.Warning, new Regex("Application launch is supported only"));
                LogAssert.Expect(LogType.Error, new Regex(@"\[Demo Session\] Launch failed"));
                controller.StartDemo(_catalog.Single(e => e.Descriptor.DemoId == "boxing"));
                Assert.That(controller.Screen, Is.EqualTo(DemoHubController.HubScreen.Top));
                Assert.That(Texts(controller).Any(t => t.StartsWith(HubText.LaunchFailed)), Is.True);

                controller.Settings.StaffWaiting = true;
                controller.Show(DemoHubController.HubScreen.Top);
                Assert.That(Texts(controller), Has.Member(HubText.StaffWaitingNote));
                Assert.That(Texts(controller).Any(t => t.StartsWith(HubText.Preset)), Is.False, "Staff waiting hides the launcher.");
                Assert.That(controller.ManageButton, Is.Not.Null);
            }
            finally { Object.DestroyImmediate(go); }
        }

        [TestCase("{\"version\":1,\"preset\":1}", 1, null)]
        [TestCase("{\"version\":1,\"preset\":3}", 3, null)]
        [TestCase("{\"version\":1,\"demo_id\":\"handdemo\",\"options\":{\"tutorial\":\"on\"}}", 0, "handdemo")]
        [TestCase("{\"version\":1,\"demo_id\":\"volley\"}", 0, "volley")]
        public void ExternalStartAcceptsAPresetOrOneDemo(string json, int preset, string demoId)
        {
            Assert.That(HubStartRequest.TryParse(json, out var request, out var error), Is.True, error);
            Assert.That(request.Preset, Is.EqualTo(preset));
            Assert.That(request.DemoId, Is.EqualTo(demoId));
        }

        [TestCase("")]
        [TestCase("not json")]
        [TestCase("[]")]
        [TestCase("{\"version\":2,\"preset\":1}")]
        [TestCase("{\"version\":1}")]
        [TestCase("{\"version\":1,\"preset\":0}")]
        [TestCase("{\"version\":1,\"preset\":4}")]
        [TestCase("{\"version\":1,\"preset\":\"1\"}")]
        [TestCase("{\"version\":1,\"preset\":1,\"demo_id\":\"volley\"}")]
        [TestCase("{\"version\":1,\"preset\":1,\"options\":{}}")]
        [TestCase("{\"version\":1,\"demo_id\":\"Volley\"}")]
        [TestCase("{\"version\":1,\"demo_id\":\"volley\",\"package\":\"evil.app\"}")]
        [TestCase("{\"version\":1,\"demo_id\":\"volley\",\"options\":{\"points\":3}}")]
        [TestCase("{\"version\":1,\"demo_id\":\"volley\",\"demo_id\":\"boxing\"}")]
        [TestCase("{\"version\":1,\"preset\":1} {}")]
        [TestCase("{\"version\":1,\"steps\":[]}")]
        [TestCase("{\"version\":1,\"steps\":null}")]
        [TestCase("{\"version\":1,\"steps\":{\"demo_id\":\"volley\"}}")]
        [TestCase("{\"version\":1,\"steps\":[\"volley\"]}")]
        [TestCase("{\"version\":1,\"steps\":[{\"options\":{}}]}")]
        [TestCase("{\"version\":1,\"steps\":[{\"demo_id\":\"Volley\"}]}")]
        [TestCase("{\"version\":1,\"steps\":[{\"demo_id\":\"volley\",\"title\":\"x\"}]}")]
        [TestCase("{\"version\":1,\"steps\":[{\"demo_id\":\"volley\",\"retry\":\"false\"}]}")]
        [TestCase("{\"version\":1,\"steps\":[{\"demo_id\":\"volley\",\"options\":{\"points\":3}}]}")]
        [TestCase("{\"version\":1,\"steps\":[{\"demo_id\":\"volley\",\"options\":[]}]}")]
        [TestCase("{\"version\":1,\"steps\":[{\"demo_id\":\"volley\",\"demo_id\":\"boxing\"}]}")]
        [TestCase("{\"version\":1,\"steps\":[{\"demo_id\":\"volley\"}],\"options\":{}}")]
        [TestCase("{\"version\":1,\"steps\":[{\"demo_id\":\"volley\"}],\"finish\":\"jp.hapbeat.demohub\"}")]
        [TestCase("{\"version\":1,\"steps\":[{\"demo_id\":\"volley\"}],\"preset\":1}")]
        [TestCase("{\"version\":1,\"steps\":[{\"demo_id\":\"volley\"}],\"demo_id\":\"volley\"}")]
        [TestCase("{\"version\":1,\"steps\":[{\"demo_id\":\"volley\"}],\"preset\":1,\"demo_id\":\"volley\"}")]
        public void ExternalStartRejectsInvalidRequests(string json)
        {
            Assert.That(HubStartRequest.TryParse(json, out var request, out var error), Is.False);
            Assert.That(request, Is.Null);
            Assert.That(error, Is.Not.Empty);
        }

        [Test]
        public void ExternalStartRejectsOver4096Bytes()
        {
            var json = "{\"version\":1,\"demo_id\":\"volley\",\"options\":{\"scene\":\"" + new string('x', HubStartRequest.MaxBytes) + "\"}}";
            Assert.That(HubStartRequest.TryParse(json, out _, out _), Is.False);
        }

        [Test]
        public void ExternalStartAcceptsAnExternalPlan()
        {
            Assert.That(HubStartRequest.TryParse("{\"version\":1,\"steps\":[{\"demo_id\":\"volley\",\"options\":{\"scene\":\"receive\"}},{\"demo_id\":\"trex-encounter\",\"retry\":true}]}",
                out var request, out var error), Is.True, error);
            Assert.That(request.Preset, Is.Zero);
            Assert.That(request.DemoId, Is.Null);
            Assert.That(request.Steps.Select(s => s.DemoId), Is.EqualTo(new[] { "volley", "trex-encounter" }));
            Assert.That(request.Steps[0].Options, Is.EquivalentTo(new Dictionary<string, string> { ["scene"] = "receive" }));
            Assert.That(request.Steps[0].Retry, Is.False, "retry defaults to false.");
            Assert.That(request.Steps[1].Options, Is.Empty);
            Assert.That(request.Steps[1].Retry, Is.True);
        }

        [Test]
        public void ExternalPlanAllowsAtMost32Steps()
        {
            string Plan(int count) => "{\"version\":1,\"steps\":[" + string.Join(",", Enumerable.Repeat("{\"demo_id\":\"volley\"}", count)) + "]}";
            Assert.That(HubStartRequest.TryParse(Plan(HubPlan.MaxSteps), out var request, out var error), Is.True, error);
            Assert.That(request.Steps.Count, Is.EqualTo(32));
            Assert.That(HubStartRequest.TryParse(Plan(HubPlan.MaxSteps + 1), out request, out error), Is.False);
            Assert.That(request, Is.Null);
            Assert.That(error, Is.Not.Empty);
        }

        [Test]
        public void ExternalPlanErrorsNameTheStep()
        {
            Assert.That(HubStartRequest.TryParse("{\"version\":1,\"steps\":[{\"demo_id\":\"volley\"},{\"demo_id\":\"boxing\",\"retry\":1}]}", out _, out var error), Is.False);
            Assert.That(error, Does.StartWith(string.Format(HubText.StartStep, 2)));
            Assert.That(HubStartRequest.TryParse("{\"version\":1,\"steps\":[{\"demo_id\":\"volley\",\"package\":\"evil.app\"}]}", out _, out error), Is.False);
            Assert.That(error, Does.StartWith(string.Format(HubText.StartStep, 1)));
        }

        [Test]
        public void ExternalPlanBuildsTheTicketAndLeavesPresetsAlone()
        {
            var finish = new DemoSessionComponent(HubIdentity.PackageName, HubIdentity.ActivityName);
            var settings = new HubSettings { HapticsUi = true, RecenterUi = false, HandStyle = DemoHandStyle.Skin };
            var store = new HubPlanStore(_directory);
            var presets = new[] { new HubPlan(), new HubPlan(), new HubPlan() };
            presets[0].Add(_boxing);
            store.Save(presets[0], HubPlanStore.PresetSlot(1));
            var saved = File.ReadAllText(Path.Combine(_directory, HubPlanStore.PresetSlot(1) + ".json"));

            Assert.That(HubStartRequest.TryParse("{\"version\":1,\"steps\":[{\"demo_id\":\"volley\",\"options\":{\"scene\":\"receive\",\"speed\":\"fast\"}},"
                + "{\"demo_id\":\"trex-encounter\",\"retry\":true},{\"demo_id\":\"volley\"}]}", out var request, out var error), Is.True, error);
            LogAssert.Expect(LogType.Warning, new Regex("speed=fast"));
            var ticket = request.BuildTicket(presets, _catalog, finish, DemoSessionTicket.NewSessionId(), settings, new HubDemoSettings(), out error);
            Assert.That(ticket, Is.Not.Null, error);
            Assert.That(DemoSessionTicket.TryParse(ticket.ToJson(), out var parsed, out error), Is.True, error);
            Assert.That(parsed.Index, Is.Zero);
            Assert.That(parsed.Steps.Select(s => s.DemoId), Is.EqualTo(new[] { "volley", "trex-encounter", "volley" }));
            Assert.That(parsed.Steps[0].Options, Is.EquivalentTo(new Dictionary<string, string> { ["scene"] = "receive", ["tutorial"] = "on", ["points"] = "4" }),
                "Given value kept, unknown option dropped, defaults for the rest, active options only.");
            Assert.That(parsed.Steps[2].Options, Is.EquivalentTo(new Dictionary<string, string> { ["scene"] = "block", ["tutorial"] = "on", ["points"] = "4" }));
            Assert.That(parsed.Steps.Select(s => s.Retry), Is.EqualTo(new[] { false, true, false }));
            Assert.That(parsed.Finish.PackageName, Is.EqualTo(HubIdentity.PackageName));
            Assert.That(parsed.HapticsUi, Is.True);
            Assert.That(parsed.RecenterUi, Is.False);
            Assert.That(parsed.HandStyle, Is.EqualTo(DemoHandStyle.Skin));
            Assert.That(presets[0].Steps.Select(s => s.DemoId), Is.EqualTo(new[] { "boxing" }), "The external plan is not a preset.");
            Assert.That(presets[1].Steps, Is.Empty);
            Assert.That(File.ReadAllText(Path.Combine(_directory, HubPlanStore.PresetSlot(1) + ".json")), Is.EqualTo(saved));
            Assert.That(Directory.GetFiles(_directory).Length, Is.EqualTo(1), "Nothing else is saved.");
        }

        [Test]
        public void ExternalPlanWithAnUninstalledStepStartsNothing()
        {
            var finish = new DemoSessionComponent(HubIdentity.PackageName, HubIdentity.ActivityName);
            var presets = new[] { new HubPlan(), new HubPlan(), new HubPlan() };
            Assert.That(HubStartRequest.TryParse("{\"version\":1,\"steps\":[{\"demo_id\":\"volley\"},{\"demo_id\":\"handdemo\"},{\"demo_id\":\"boxing\"}]}",
                out var request, out var error), Is.True, error);
            Assert.That(request.BuildTicket(presets, _catalog, finish, DemoSessionTicket.NewSessionId(), new HubSettings(), new HubDemoSettings(), out error), Is.Null);
            Assert.That(error, Is.EqualTo(string.Format(HubText.StartStep, 2) + HubText.StartNotInstalled + "handdemo"));
        }

        [Test]
        public void ExternalStartBuildsTheTicketWithManageSettings()
        {
            var finish = new DemoSessionComponent(HubIdentity.PackageName, HubIdentity.ActivityName);
            var settings = new HubSettings { HapticsUi = true, RecenterUi = true, HandStyle = DemoHandStyle.Skin, NarrationVolume = 30 };
            var presets = new[] { new HubPlan(), new HubPlan(), new HubPlan() };
            presets[0].Add(_volley);
            presets[0].Add(_trex);
            presets[1].Steps.Add(new HubPlanStep("not-installed", null, true));

            Assert.That(HubStartRequest.TryParse("{\"version\":1,\"preset\":1}", out var request, out var error), Is.True, error);
            var ticket = request.BuildTicket(presets, _catalog, finish, DemoSessionTicket.NewSessionId(), settings, new HubDemoSettings(), out error);
            Assert.That(ticket, Is.Not.Null, error);
            Assert.That(ticket.Steps.Select(s => s.DemoId), Is.EqualTo(new[] { "volley", "trex-encounter" }));
            Assert.That(ticket.HapticsUi && ticket.RecenterUi, Is.True);
            Assert.That(ticket.HandStyle, Is.EqualTo(DemoHandStyle.Skin));
            Assert.That(ticket.NarrationVolume, Is.EqualTo(30), "The manage screen's narration volume.");

            Assert.That(HubStartRequest.TryParse("{\"version\":1,\"preset\":2}", out request, out _), Is.True);
            Assert.That(request.BuildTicket(presets, _catalog, finish, DemoSessionTicket.NewSessionId(), settings, new HubDemoSettings(), out error), Is.Null);
            Assert.That(error, Is.EqualTo(string.Format(HubText.StartPresetEmpty, 2)));

            Assert.That(HubStartRequest.TryParse("{\"version\":1,\"demo_id\":\"handdemo\"}", out request, out _), Is.True);
            Assert.That(request.BuildTicket(presets, _catalog, finish, DemoSessionTicket.NewSessionId(), settings, new HubDemoSettings(), out error), Is.Null);
            Assert.That(error, Is.EqualTo(HubText.StartNotInstalled + "handdemo"));

            Assert.That(HubStartRequest.TryParse("{\"version\":1,\"demo_id\":\"volley\",\"options\":{\"scene\":\"match\",\"points\":\"99\",\"tutorial\":\"on\",\"speed\":\"fast\"}}", out request, out _), Is.True);
            LogAssert.Expect(LogType.Warning, new Regex("points=99"));
            LogAssert.Expect(LogType.Warning, new Regex("speed=fast"));
            ticket = request.BuildTicket(presets, _catalog, finish, DemoSessionTicket.NewSessionId(), settings, new HubDemoSettings(), out error);
            Assert.That(DemoSessionTicket.TryParse(ticket.ToJson(), out var parsed, out error), Is.True, error);
            Assert.That(parsed.Steps.Count, Is.EqualTo(1));
            Assert.That(parsed.Steps[0].Options, Is.EquivalentTo(new Dictionary<string, string> { ["scene"] = "match", ["points"] = "4" }),
                "Given value kept, unknown value and option replaced by the defaults, inactive options left out.");
            Assert.That(parsed.Steps[0].Retry, Is.False);
            Assert.That(parsed.Finish.PackageName, Is.EqualTo(HubIdentity.PackageName));
            Assert.That(parsed.HapticsUi, Is.True);
            Assert.That(parsed.RecenterUi, Is.True);
            Assert.That(parsed.HandStyle, Is.EqualTo(DemoHandStyle.Skin));
        }

        [Test]
        public void RejectedOrFailedExternalStartOpensTheTopWithTheReason()
        {
            var go = new GameObject("hub test");
            try
            {
                var controller = go.AddComponent<DemoHubController>();
                controller.Initialize(_catalog, new HubPlanStore(_directory));
                LogAssert.Expect(LogType.Warning, new Regex("External start rejected"));
                controller.StartExternal("{\"version\":1,\"demo_id\":\"handdemo\"}");
                Assert.That(controller.Screen, Is.EqualTo(DemoHubController.HubScreen.Top));
                Assert.That(Texts(controller), Has.Member(HubText.StartRejected + HubText.StartNotInstalled + "handdemo"));

                LogAssert.Expect(LogType.Warning, new Regex("External start rejected"));
                controller.StartExternal("{\"version\":1,\"steps\":[{\"demo_id\":\"volley\"},{\"demo_id\":\"handdemo\"}]}");
                Assert.That(controller.Screen, Is.EqualTo(DemoHubController.HubScreen.Top));
                Assert.That(Texts(controller), Has.Member(HubText.StartRejected + string.Format(HubText.StartStep, 2) + HubText.StartNotInstalled + "handdemo"));

                controller.Show(DemoHubController.HubScreen.Manage);
                LogAssert.Expect(LogType.Warning, new Regex("External start rejected"));
                controller.StartExternal("{\"version\":1,\"preset\":9}");
                Assert.That(controller.Screen, Is.EqualTo(DemoHubController.HubScreen.Top));
                Assert.That(Texts(controller).Any(t => t.StartsWith(HubText.StartRejected)), Is.True);

                // Accepted, but the Editor cannot start applications: the top screen shows the launch error.
                Object.DestroyImmediate(go);
                go = new GameObject("hub test");
                controller = go.AddComponent<DemoHubController>();
                controller.Initialize(_catalog, new HubPlanStore(_directory));
                LogAssert.Expect(LogType.Warning, new Regex("Application launch is supported only"));
                LogAssert.Expect(LogType.Error, new Regex(@"\[Demo Session\] Launch failed"));
                controller.StartExternal("{\"version\":1,\"demo_id\":\"boxing\"}");
                Assert.That(controller.Panel, Is.Not.Null);
                Assert.That(controller.Screen, Is.EqualTo(DemoHubController.HubScreen.Top));
                Assert.That(Texts(controller).Any(t => t.StartsWith(HubText.LaunchFailed)), Is.True);
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void RemotePresetIsStoredWithNameVisibilityAndRevision()
        {
            var go = new GameObject("hub test");
            try
            {
                var store = new HubPlanStore(_directory);
                var controller = go.AddComponent<DemoHubController>();
                controller.Initialize(_catalog, store);
                controller.Show(DemoHubController.HubScreen.Top);
                Assert.That(controller.IsBusy, Is.False);
                Assert.That(controller.HasInstalledStep(2), Is.False);

                var steps = new[]
                {
                    new DemoSwitchPresetStep("volley", new Dictionary<string, string> { ["scene"] = "receive" }, false),
                    new DemoSwitchPresetStep("handdemo", null, true)
                };
                Assert.That(controller.TryStorePreset(2, "展示 A", true, steps, out var error), Is.True, error);
                Assert.That(controller.Preset(2).Name, Is.EqualTo("展示 A"));
                Assert.That(controller.Preset(2).Revision, Is.EqualTo(1));
                Assert.That(controller.HasInstalledStep(2), Is.True);
                Assert.That(store.LoadSettings().VisiblePresets, Has.Member(2), "visible is the saved top-screen choice.");
                Assert.That(store.LoadPreset(2).Name, Is.EqualTo("展示 A"));
                Assert.That(Texts(controller), Has.Member("プリセット 2：展示 A\nバレーボール レシーブ あり 4点先取"), "The top screen is refreshed.");

                var read = controller.ReadPreset(2);
                Assert.That(read.Visible, Is.True);
                Assert.That(read.Revision, Is.EqualTo(1));
                Assert.That(read.Steps.Select(s => s.DemoId), Is.EqualTo(new[] { "volley", "handdemo" }), "Uninstalled steps are kept.");
                Assert.That(read.Steps[0].Options["scene"], Is.EqualTo("receive"));
                Assert.That(read.Steps[0].Retry, Is.False);

                // The Hub's own editor keeps the name and increases the revision too.
                controller.Show(DemoHubController.HubScreen.Manage);
                Assert.That(controller.IsBusy, Is.True);
                controller.SelectTab(1);
                controller.RemoveStep(1);
                Assert.That(controller.Preset(2).Revision, Is.EqualTo(2));
                Assert.That(store.LoadPreset(2).Name, Is.EqualTo("展示 A"));
                Assert.That(store.LoadPreset(2).Revision, Is.EqualTo(2));

                Assert.That(controller.TryStorePreset(2, "", false, new DemoSwitchPresetStep[0], out error), Is.True, error);
                Assert.That(controller.Preset(2).Steps, Is.Empty, "An empty list clears the preset.");
                Assert.That(controller.Preset(2).Revision, Is.EqualTo(3));
                Assert.That(store.LoadSettings().VisiblePresets, Has.No.Member(2));
                controller.Show(DemoHubController.HubScreen.Top);
                Assert.That(controller.PresetLabel(1), Does.StartWith(HubText.Preset + " 1\n"), "Without a name the label is unchanged.");
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void RemotePresetStartUsesTheTopScreenStartAndFailsSafelyInTheEditor()
        {
            var go = new GameObject("hub test");
            try
            {
                var controller = go.AddComponent<DemoHubController>();
                controller.Initialize(_catalog, new HubPlanStore(_directory));
                controller.Show(DemoHubController.HubScreen.Top);
                Assert.That(controller.TryStorePreset(1, "", true, new[] { new DemoSwitchPresetStep("boxing", null, true) }, out var error), Is.True, error);
                LogAssert.Expect(LogType.Warning, new Regex("Application launch is supported only"));
                LogAssert.Expect(LogType.Error, new Regex(@"\[Demo Session\] Launch failed"));
                string failed = null;
                Assert.That(controller.TryStartPreset(1, e => failed = e, out error), Is.False);
                Assert.That(error, Is.Not.Empty);
                Assert.That(failed, Is.Null, "A start that fails at once is returned, not reported later.");
                Assert.That(Texts(controller).Any(t => t.StartsWith(HubText.LaunchFailed)), Is.True);
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void RemoteReadsTheSettingsTilesAndScreen()
        {
            var go = new GameObject("hub test");
            try
            {
                var store = new HubPlanStore(_directory);
                var controller = go.AddComponent<DemoHubController>();
                controller.Initialize(_catalog, store);
                controller.Settings.VisibleDemos.Add("boxing");
                controller.Show(DemoHubController.HubScreen.Top);
                Assert.That(controller.CurrentScreen, Is.EqualTo(DemoSwitchScreens.Main));

                var read = controller.ReadSettings();
                Assert.That(read.Revision, Is.EqualTo(controller.Settings.Revision));
                Assert.That(read.Player, Is.EqualTo(DemoDeviceAddress.Unspecified), "No address file read: -1.");
                Assert.That(read.Group, Is.EqualTo(DemoDeviceAddress.Unspecified));
                Assert.That(read.Demos.Select(d => d.DemoId), Is.EqualTo(new[] { "volley", "boxing", "trex-encounter" }), "Catalog order.");
                Assert.That(read.Demos.Select(d => d.Title), Is.EqualTo(new[] { "バレーボール", "ボクシング", "T-Rex エンカウンター" }), "The display names.");
                Assert.That(read.Demos.Select(d => d.Visible), Is.EqualTo(new[] { false, true, false }));

                controller.Show(DemoHubController.HubScreen.Manage);
                Assert.That(controller.CurrentScreen, Is.EqualTo(DemoSwitchScreens.Manage));
                controller.Show(DemoHubController.HubScreen.Finished);
                Assert.That(controller.CurrentScreen, Is.EqualTo(DemoSwitchScreens.Completion));
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void RemoteTitleIsTheDisplayNameOrTheDemoId()
        {
            var descriptor = _volley;
            Assert.That(DemoHubController.RemoteTitle(new DemoSessionCatalogEntry(descriptor, "p", "a", "Volley")), Is.EqualTo("バレーボール"), "The descriptor title wins over the label.");
            Assert.That(DemoHubController.RemoteTitle(new DemoSessionCatalogEntry(descriptor, "p", "a", "Bad\u0007Name")), Is.EqualTo("バレーボール"), "A bad label is not used.");
            Assert.That(DemoHubController.RemoteTitle(new DemoSessionCatalogEntry(descriptor, "p", "a")), Is.EqualTo("バレーボール"), "No label: the descriptor title.");
            // Without a title the label is the display name, and it still follows the HUB_SETTINGS title rules.
            var untitled = HubPlanTests.WithTitle(descriptor, "");
            Assert.That(DemoHubController.RemoteTitle(new DemoSessionCatalogEntry(untitled, "p", "a", "Volley")), Is.EqualTo("Volley"), "No title: the label.");
            Assert.That(DemoHubController.RemoteTitle(new DemoSessionCatalogEntry(untitled, "p", "a", new string('長', 45))), Is.EqualTo(new string('長', 40)), "Cut to 40.");
            Assert.That(DemoHubController.RemoteTitle(new DemoSessionCatalogEntry(untitled, "p", "a", "Bad\u0007Name")), Is.EqualTo("volley"), "Control character.");
            Assert.That(DemoHubController.RemoteTitle(new DemoSessionCatalogEntry(untitled, "p", "a")), Is.EqualTo("volley"), "No title and no label: the demo ID.");
        }

        [Test]
        public void RemoteSettingsAreStoredAppliedAndKeepUninstalledTiles()
        {
            var go = new GameObject("hub test");
            try
            {
                DemoSession.SetRecenterUiVisible(false);
                var store = new HubPlanStore(_directory);
                var controller = go.AddComponent<DemoHubController>();
                controller.Initialize(_catalog, store);
                controller.Settings.VisibleDemos.UnionWith(new[] { "volley", "not-installed" });
                controller.Show(DemoHubController.HubScreen.Top);
                var revision = controller.Settings.Revision;

                Assert.That(controller.CheckVisibleDemos(new[] { "boxing", "fps" }, out var offending), Is.EqualTo(DemoSwitchPresetCheck.NotInstalled));
                Assert.That(offending, Is.EqualTo("fps"));
                Assert.That(controller.CheckVisibleDemos(new[] { "boxing" }, out offending), Is.EqualTo(DemoSwitchPresetCheck.Ok));

                Assert.That(controller.TryStoreSettings(true, true, DemoHandStyle.Skin, 70, false, DemoHapticsDelivery.Fire, new[] { "boxing" }, out var error), Is.True, error);
                Assert.That(controller.Settings.VisibleDemos, Is.EquivalentTo(new[] { "boxing", "not-installed" }), "Installed tiles as sent; others kept.");
                Assert.That(controller.Settings.Revision, Is.EqualTo(revision + 1));
                Assert.That(DemoSession.RecenterUiVisible, Is.True, "The Hub's own button follows at once.");
                var saved = store.LoadSettings();
                Assert.That(saved.HapticsUi && saved.RecenterUi, Is.True);
                Assert.That(saved.HandStyle, Is.EqualTo(DemoHandStyle.Skin));
                Assert.That(saved.NarrationVolume, Is.EqualTo(70));
                Assert.That(controller.ReadSettings().NarrationVolume, Is.EqualTo(70));
                Assert.That(saved.HapticsDelivery, Is.EqualTo(DemoHapticsDelivery.Fire));
                Assert.That(controller.ReadSettings().HapticsDelivery, Is.EqualTo(DemoHapticsDelivery.Fire));
                Assert.That(saved.Revision, Is.EqualTo(revision + 1));
                Assert.That(Buttons(controller).Select(b => b.Label), Has.Member("ボクシング"), "The top screen shows the new tile.");

                Assert.That(controller.TryStoreSettings(false, false, DemoHandStyle.Ghost, 50, true, null, new string[0], out error), Is.True, error);
                Assert.That(store.LoadSettings().HapticsDelivery, Is.EqualTo(DemoHapticsDelivery.Fire), "A controller that does not send it keeps the Hub's value.");
                Assert.That(Texts(controller), Has.Member(HubText.StaffWaitingNote), "The staff waiting screen is shown at once.");
                Assert.That(controller.Settings.VisibleDemos, Is.EquivalentTo(new[] { "not-installed" }));

                Assert.That(controller.TrySetHandStyle(DemoHandStyle.Skin, out error), Is.True, error);
                Assert.That(store.LoadSettings().HandStyle, Is.EqualTo(DemoHandStyle.Skin));
                Assert.That(controller.ReadSettings().Revision, Is.EqualTo(revision + 3));

                // The manage screen's own toggles and a preset's visible also increase it.
                controller.Show(DemoHubController.HubScreen.Manage);
                Press(Buttons(controller).Single(b => b.Label == HubText.HapticsUiOff));
                Assert.That(store.LoadSettings().Revision, Is.EqualTo(revision + 4));
                Assert.That(controller.TryStorePreset(1, "", true, new DemoSwitchPresetStep[0], out error), Is.True, error);
                Assert.That(store.LoadSettings().Revision, Is.EqualTo(revision + 5));

                controller.ShowTop();
                Assert.That(controller.Screen, Is.EqualTo(DemoHubController.HubScreen.Top), "hub_top closes the manage screen.");
            }
            finally
            {
                Object.DestroyImmediate(go);
                DemoSession.SetRecenterUiVisible(false);
            }
        }

        [Test]
        public void RemoteStartAndReplayUseTheTopScreenStartAndFailSafelyInTheEditor()
        {
            var go = new GameObject("hub test");
            try
            {
                var controller = go.AddComponent<DemoHubController>();
                controller.Initialize(_catalog, new HubPlanStore(_directory));
                controller.Show(DemoHubController.HubScreen.Top);
                Assert.That(controller.TryReplay(null, out var error), Is.False, "No finished session.");

                LogAssert.Expect(LogType.Warning, new Regex("Application launch is supported only"));
                LogAssert.Expect(LogType.Error, new Regex(@"\[Demo Session\] Launch failed"));
                string failed = null;
                var steps = new[] { new DemoSwitchPresetStep("volley", new Dictionary<string, string> { ["scene"] = "receive" }, false) };
                Assert.That(controller.TryStartSteps(steps, e => failed = e, out error), Is.False);
                Assert.That(error, Is.Not.Empty);
                Assert.That(failed, Is.Null, "A start that fails at once is returned, not reported later.");
                Assert.That(Texts(controller).Any(t => t.StartsWith(HubText.LaunchFailed)), Is.True);
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void HubStartStepsBuildTheSameTicketAsTheStartExtra()
        {
            var finish = new DemoSessionComponent(HubIdentity.PackageName, HubIdentity.ActivityName);
            var settings = new HubSettings { HapticsUi = true, HandStyle = DemoHandStyle.Skin };
            var presets = new[] { new HubPlan(), new HubPlan(), new HubPlan() };
            var steps = new[] { new DemoSwitchPresetStep("volley", new Dictionary<string, string> { ["scene"] = "receive" }, true), new DemoSwitchPresetStep("boxing", null, false) };
            var fromSteps = HubStartRequest.FromSteps(steps).BuildTicket(presets, _catalog, finish, "0f3a9c2e7b1d4a56", settings, new HubDemoSettings(), out var error);
            Assert.That(fromSteps, Is.Not.Null, error);
            Assert.That(HubStartRequest.TryParse("{\"version\":1,\"steps\":[{\"demo_id\":\"volley\",\"options\":{\"scene\":\"receive\"},\"retry\":true},{\"demo_id\":\"boxing\"}]}",
                out var request, out error), Is.True, error);
            var fromExtra = request.BuildTicket(presets, _catalog, finish, "0f3a9c2e7b1d4a56", settings, new HubDemoSettings(), out error);
            Assert.That(fromSteps.ToJson(), Is.EqualTo(fromExtra.ToJson()));
        }

        [Test]
        public void SettingsRevisionIsSavedAndLoaded()
        {
            var store = new HubPlanStore(_directory);
            var settings = new HubSettings();
            Assert.That(store.SaveSettings(settings), Is.True);
            Assert.That(store.SaveSettings(settings), Is.True);
            Assert.That(settings.Revision, Is.EqualTo(2));
            Assert.That(store.LoadSettings().Revision, Is.EqualTo(2));
            Assert.That(HubSettings.TryFromJson("{\"version\":1}", out var old), Is.True);
            Assert.That(old.Revision, Is.Zero, "A file from before the revision.");
        }

        // ------------------------------------------------ per-demo settings (contracts demo-session.md "デモごとの設定")

        static HubDemoSettings BoxingAt(string round, string hapticsDb)
        {
            var demoSettings = new HubDemoSettings();
            demoSettings.Set("boxing", new Dictionary<string, string> { ["round"] = round, ["haptics_db"] = hapticsDb });
            return demoSettings;
        }

        static IReadOnlyDictionary<string, string> OptionsOf(DemoSessionTicket ticket, int index = 0)
        {
            Assert.That(DemoSessionTicket.TryParse(ticket.ToJson(), out var parsed, out var error), Is.True, error);
            return parsed.Steps[index].Options;
        }

        [Test]
        public void TilesAndSingleDemoStartsUseThePerDemoSettings()
        {
            var finish = new DemoSessionComponent(HubIdentity.PackageName, HubIdentity.ActivityName);
            var demoSettings = BoxingAt("30", "6");
            var tile = HubPlan.Single(_boxing, demoSettings).BuildTicket(_catalog, finish, DemoSessionTicket.NewSessionId(), false, DemoHandStyle.Ghost, false, null, demoSettings);
            Assert.That(OptionsOf(tile), Is.EquivalentTo(new Dictionary<string, string> { ["round"] = "30", ["haptics_db"] = "6" }));
            Assert.That(tile.Steps[0].Title, Is.EqualTo("ボクシング 30秒"), "The title shows session options only.");

            var presets = new[] { new HubPlan(), new HubPlan(), new HubPlan() };
            Assert.That(HubStartRequest.TryParse("{\"version\":1,\"demo_id\":\"boxing\",\"options\":{\"round\":\"55\"}}", out var request, out var error), Is.True, error);
            var external = request.BuildTicket(presets, _catalog, finish, DemoSessionTicket.NewSessionId(), new HubSettings(), demoSettings, out error);
            Assert.That(OptionsOf(external), Is.EquivalentTo(new Dictionary<string, string> { ["round"] = "55", ["haptics_db"] = "6" }),
                "A given session option wins; the device option is the per-demo one.");

            Assert.That(HubStartRequest.TryParse("{\"version\":1,\"steps\":[{\"demo_id\":\"boxing\",\"options\":{\"haptics_db\":\"0\"}}]}", out request, out error), Is.True, error);
            LogAssert.Expect(LogType.Warning, new Regex("haptics_db is this headset's per-demo setting"));
            var plan = request.BuildTicket(presets, _catalog, finish, DemoSessionTicket.NewSessionId(), new HubSettings(), demoSettings, out error);
            Assert.That(OptionsOf(plan), Is.EquivalentTo(new Dictionary<string, string> { ["round"] = "55", ["haptics_db"] = "6" }),
                "A step's device option is ignored with a warning; its missing session option is the descriptor default.");
        }

        [Test]
        public void APresetsOmittedOptionIsTheDefaultWhileATileUsesThePerDemoSettings()
        {
            var finish = new DemoSessionComponent(HubIdentity.PackageName, HubIdentity.ActivityName);
            var demoSettings = BoxingAt("30", "9");
            var preset = new HubPlan();
            preset.Steps.Add(new HubPlanStep("boxing", null, true));
            var fromPreset = preset.BuildTicket(_catalog, finish, DemoSessionTicket.NewSessionId(), false, DemoHandStyle.Ghost, false, null, demoSettings);
            Assert.That(OptionsOf(fromPreset), Is.EquivalentTo(new Dictionary<string, string> { ["round"] = "55", ["haptics_db"] = "9" }),
                "A preset starts as its editor shows it: the omitted round is the descriptor default.");
            Assert.That(fromPreset.Steps[0].Title, Is.EqualTo(HubPlan.Title(preset.Steps[0], _catalog.Single(e => e.Descriptor.DemoId == "boxing"))),
                "The editor's title and the launch agree.");
            var tile = HubPlan.Single(_boxing, demoSettings).BuildTicket(_catalog, finish, DemoSessionTicket.NewSessionId(), false, DemoHandStyle.Ghost, false, null, demoSettings);
            Assert.That(OptionsOf(tile), Is.EquivalentTo(new Dictionary<string, string> { ["round"] = "30", ["haptics_db"] = "9" }), "A tile uses the per-demo settings.");

            var presets = new[] { preset, new HubPlan(), new HubPlan() };
            Assert.That(HubStartRequest.TryParse("{\"version\":1,\"demo_id\":\"boxing\"}", out var request, out var error), Is.True, error);
            Assert.That(OptionsOf(request.BuildTicket(presets, _catalog, finish, DemoSessionTicket.NewSessionId(), new HubSettings(), demoSettings, out error)),
                Is.EquivalentTo(new Dictionary<string, string> { ["round"] = "30", ["haptics_db"] = "9" }), "demo_id without options: the per-demo settings.");
            Assert.That(HubStartRequest.TryParse("{\"version\":1,\"preset\":1}", out request, out error), Is.True, error);
            Assert.That(OptionsOf(request.BuildTicket(presets, _catalog, finish, DemoSessionTicket.NewSessionId(), new HubSettings(), demoSettings, out error)),
                Is.EquivalentTo(new Dictionary<string, string> { ["round"] = "55", ["haptics_db"] = "9" }), "preset start: the step and the defaults.");
        }

        [Test]
        public void AnOlderPresetsDeviceOptionIsDroppedWhenLoaded()
        {
            var store = new HubPlanStore(_directory);
            var old = new HubPlan();
            old.Steps.Add(new HubPlanStep("boxing", new Dictionary<string, string> { ["round"] = "30", ["haptics_db"] = "0" }, true));
            store.Save(old, HubPlanStore.PresetSlot(1));
            var go = new GameObject("hub test");
            try
            {
                var controller = go.AddComponent<DemoHubController>();
                LogAssert.Expect(LogType.Warning, new Regex("Preset 1: boxing haptics_db=0 is a per-demo setting"));
                controller.Initialize(_catalog, store);
                Assert.That(controller.ReadPreset(1).Steps.Single().Options, Is.EquivalentTo(new Dictionary<string, string> { ["round"] = "30" }),
                    "PRESET never carries it.");
                Assert.That(controller.ReadDemoSettings("boxing").Settings["haptics_db"], Is.EqualTo("3"), "The value is not moved to the per-demo settings.");
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void TheHubIdIsMadeOnceAndKept()
        {
            var store = new HubPlanStore(_directory);
            var first = store.LoadSettings();
            Assert.That(DemoSwitchHub.IsHubId(first.HubId), Is.True);
            Assert.That(store.LoadSettings().HubId, Is.EqualTo(first.HubId), "Stored with the settings.");
            Assert.That(store.SaveSettings(first), Is.True);
            Assert.That(store.LoadSettings().HubId, Is.EqualTo(first.HubId));
            File.WriteAllText(Path.Combine(_directory, HubPlanStore.SettingsSlot + ".json"), "{\"version\":1}");
            var old = store.LoadSettings();
            Assert.That(DemoSwitchHub.IsHubId(old.HubId), Is.True, "A file from before the hub_id gets one.");
            Assert.That(store.LoadSettings().HubId, Is.EqualTo(old.HubId));
            var go = new GameObject("hub test");
            try
            {
                var controller = go.AddComponent<DemoHubController>();
                controller.Initialize(_catalog, store);
                Assert.That(controller.ReadDemoSettings("boxing").HubId, Is.EqualTo(old.HubId));
                Assert.That(controller.ReadDemoSettings("handdemo").HubId, Is.EqualTo(old.HubId));
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void AFailedSecondFileLeavesBothFilesAndMemoryAsTheyWere()
        {
            var store = new HubPlanStore(_directory);
            var go = new GameObject("hub test");
            try
            {
                var controller = go.AddComponent<DemoHubController>();
                controller.Initialize(_catalog, store);
                Assert.That(controller.TryStoreDemoSettings("boxing", new Dictionary<string, string> { ["haptics_db"] = "15" }, out var error), Is.True, error);
                var demoFile = Path.Combine(_directory, HubPlanStore.DemoSettingsSlot + ".json");
                var settingsFile = Path.Combine(_directory, HubPlanStore.SettingsSlot + ".json");
                var demoText = File.ReadAllText(demoFile);
                var settingsText = File.ReadAllText(settingsFile);
                var revision = controller.Settings.Revision;

                // The second file (hub-settings.json) cannot be written: a directory where its temporary file goes.
                Directory.CreateDirectory(settingsFile + ".tmp");
                LogAssert.Expect(LogType.Warning, new Regex("Could not save 'demo-settings' and 'hub-settings'"));
                Assert.That(controller.TryStoreDemoSettings("boxing", new Dictionary<string, string> { ["haptics_db"] = "9" }, out error), Is.False);
                Assert.That(File.ReadAllText(demoFile), Is.EqualTo(demoText), "demo-settings.json unchanged.");
                Assert.That(File.ReadAllText(settingsFile), Is.EqualTo(settingsText), "hub-settings.json unchanged.");
                Assert.That(File.Exists(demoFile + ".tmp"), Is.False, "No temporary file left.");
                Assert.That(controller.Settings.Revision, Is.EqualTo(revision), "The revision kept.");
                Assert.That(controller.ReadDemoSettings("boxing").Settings["haptics_db"], Is.EqualTo("15"), "Memory kept the stored value.");

                Directory.Delete(settingsFile + ".tmp");
                Assert.That(controller.TryStoreDemoSettings("boxing", new Dictionary<string, string> { ["haptics_db"] = "9" }, out error), Is.True, error);
                Assert.That(store.LoadDemoSettings().Values(_boxing)["haptics_db"], Is.EqualTo("9"));
                Assert.That(store.LoadSettings().Revision, Is.EqualTo(revision + 1));
                Assert.That(Directory.GetFiles(_directory, "*.bak"), Is.Empty);
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void PresetsNeverHoldDeviceOptionsAndUseThePerDemoValue()
        {
            var plan = new HubPlan();
            plan.Add(_boxing);
            Assert.That(plan.Steps[0].Options, Is.EquivalentTo(new Dictionary<string, string> { ["round"] = "55" }), "Add leaves the device option out.");
            Assert.That(HubPlan.VisibleOptions(plan.Steps[0], _boxing).Select(o => o.Id), Is.EqualTo(new[] { "round" }), "No chip for a device option.");
            Assert.That(plan.CycleOption(0, _boxing, "haptics_db"), Is.False);

            LogAssert.Expect(LogType.Warning, new Regex("PRESET_SET: per-demo settings of boxing"));
            var written = HubPlan.FromPreset("A", new[] { new DemoSwitchPresetStep("boxing", new Dictionary<string, string> { ["round"] = "30", ["haptics_db"] = "0" }, true),
                new DemoSwitchPresetStep("handdemo", new Dictionary<string, string> { ["haptics_db"] = "0" }, true) }, _catalog);
            Assert.That(written.Steps[0].Options, Is.EquivalentTo(new Dictionary<string, string> { ["round"] = "30" }), "PRESET_SET drops device options.");
            Assert.That(written.Steps[1].Options, Is.EquivalentTo(new Dictionary<string, string> { ["haptics_db"] = "0" }), "A demo that is not installed keeps what was sent.");

            var finish = new DemoSessionComponent(HubIdentity.PackageName, HubIdentity.ActivityName);
            var ticket = written.BuildTicket(_catalog, finish, DemoSessionTicket.NewSessionId(), false, DemoHandStyle.Ghost, false, null, BoxingAt("55", "9"));
            Assert.That(OptionsOf(ticket), Is.EquivalentTo(new Dictionary<string, string> { ["round"] = "30", ["haptics_db"] = "9" }), "The preset's session value, the per-demo device value.");

            // A preset saved before haptics_db became a device option.
            var legacy = new HubPlan();
            legacy.Steps.Add(new HubPlanStep("boxing", new Dictionary<string, string> { ["round"] = "55", ["haptics_db"] = "0" }, true));
            LogAssert.Expect(LogType.Warning, new Regex("haptics_db is this headset's per-demo setting"));
            ticket = legacy.BuildTicket(_catalog, finish, DemoSessionTicket.NewSessionId(), false, DemoHandStyle.Ghost, false, null, BoxingAt("30", "15"));
            Assert.That(OptionsOf(ticket), Is.EquivalentTo(new Dictionary<string, string> { ["round"] = "55", ["haptics_db"] = "15" }));
        }

        [Test]
        public void PerDemoSettingsAreStoredWithTheSharedRevisionAndInvalidValuesFallBack()
        {
            var store = new HubPlanStore(_directory);
            var settings = store.LoadSettings();
            var revision = settings.Revision;
            var demoSettings = store.LoadDemoSettings();
            Assert.That(demoSettings.Values(_boxing), Is.EquivalentTo(new Dictionary<string, string> { ["round"] = "55", ["haptics_db"] = "3" }), "Descriptor defaults at first.");
            demoSettings.Set("boxing", new Dictionary<string, string> { ["haptics_db"] = "6" });
            demoSettings.Set("handdemo", new Dictionary<string, string> { ["tutorial"] = "off" });
            Assert.That(store.SaveDemoSettings(demoSettings, settings), Is.True);
            Assert.That(settings.Revision, Is.EqualTo(revision + 1), "The HUB_SETTINGS revision counts per-demo saves too.");
            Assert.That(store.LoadSettings().Revision, Is.EqualTo(revision + 1));
            Assert.That(File.Exists(Path.Combine(_directory, HubPlanStore.DemoSettingsSlot + ".json")), Is.True, "Next to hub-settings.json.");

            var loaded = store.LoadDemoSettings();
            Assert.That(loaded.Values(_boxing), Is.EquivalentTo(new Dictionary<string, string> { ["round"] = "55", ["haptics_db"] = "6" }));

            loaded.Set("boxing", new Dictionary<string, string> { ["haptics_db"] = "99", ["speed"] = "fast" });
            LogAssert.Expect(LogType.Warning, new Regex("haptics_db=99.*the default 3"));
            LogAssert.Expect(LogType.Warning, new Regex("speed=fast.*dropped"));
            loaded.Check(_catalog);
            Assert.That(loaded.Values(_boxing)["haptics_db"], Is.EqualTo("3"), "An invalid value is the default again.");
            Assert.That(HubDemoSettings.TryFromJson(loaded.ToJson(), out var again), Is.True);
            Assert.That(again.ToJson(), Does.Contain("\"handdemo\""), "Values of demos that are not installed are kept.");

            var blocked = new HubPlanStore(Path.Combine(_directory, "hub-settings.json"));
            Assert.That(blocked.SaveDemoSettings(loaded, settings), Is.False);
            Assert.That(settings.Revision, Is.EqualTo(revision + 1));
            Assert.That(HubDemoSettings.TryFromJson("{\"version\":2,\"demos\":{}}", out _), Is.False);
        }

        [Test]
        public void AStoredTrimFromBeforeTheThreeDecibelStepsIsTheDefaultAgainWithAWarning()
        {
            var store = new HubPlanStore(_directory);
            Directory.CreateDirectory(_directory);
            File.WriteAllText(Path.Combine(_directory, HubPlanStore.DemoSettingsSlot + ".json"),
                "{\"version\":1,\"demos\":{\"boxing\":{\"haptics_db\":\"2\",\"round\":\"30\"}}}");
            var go = new GameObject("hub test");
            try
            {
                var controller = go.AddComponent<DemoHubController>();
                LogAssert.Expect(LogType.Warning, new Regex("saved setting haptics_db=2 is not in its descriptor; the default 3 is used"));
                controller.Initialize(_catalog, store);
                Assert.That(controller.ReadDemoSettings("boxing").Settings, Is.EquivalentTo(new Dictionary<string, string> { ["round"] = "30", ["haptics_db"] = "3" }));
                var finish = new DemoSessionComponent(HubIdentity.PackageName, HubIdentity.ActivityName);
                var ticket = HubPlan.Single(_boxing, controller.DemoSettings).BuildTicket(_catalog, finish, DemoSessionTicket.NewSessionId(), false,
                    DemoHandStyle.Ghost, false, null, controller.DemoSettings);
                Assert.That(OptionsOf(ticket)["haptics_db"], Is.EqualTo("3"), "Launched at the default.");
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void DemoSettingsMessagesReadCheckAndStore()
        {
            var go = new GameObject("hub test");
            try
            {
                var store = new HubPlanStore(_directory);
                var controller = go.AddComponent<DemoHubController>();
                controller.Initialize(_catalog, store);
                var read = controller.ReadDemoSettings("boxing");
                Assert.That(read.Installed, Is.True);
                Assert.That(read.Settings, Is.EquivalentTo(new Dictionary<string, string> { ["round"] = "55", ["haptics_db"] = "3" }), "Every option, both scopes.");
                var volley = controller.ReadDemoSettings("volley");
                Assert.That(volley.Settings.Keys, Is.EquivalentTo(new[] { "scene", "tutorial", "points" }), "Inactive options too.");
                var missing = controller.ReadDemoSettings("handdemo");
                Assert.That(missing.Installed, Is.False);
                Assert.That(missing.Settings, Is.Empty);

                Assert.That(controller.CheckDemoSettings("handdemo", new Dictionary<string, string> { ["tutorial"] = "on" }, out var offending), Is.EqualTo(DemoSwitchPresetCheck.NotInstalled));
                Assert.That(offending, Is.EqualTo("handdemo"));
                Assert.That(controller.CheckDemoSettings("boxing", new Dictionary<string, string> { ["round"] = "30", ["haptics_db"] = "-2" }, out offending), Is.EqualTo(DemoSwitchPresetCheck.UnknownOption));
                Assert.That(offending, Is.EqualTo("haptics_db"));
                Assert.That(controller.CheckDemoSettings("boxing", new Dictionary<string, string> { ["speed"] = "fast" }, out offending), Is.EqualTo(DemoSwitchPresetCheck.UnknownOption));
                Assert.That(offending, Is.EqualTo("speed"));
                Assert.That(controller.CheckDemoSettings("boxing", new Dictionary<string, string> { ["haptics_db"] = "15" }, out offending), Is.EqualTo(DemoSwitchPresetCheck.Ok));

                var revision = controller.Settings.Revision;
                Assert.That(controller.TryStoreDemoSettings("boxing", new Dictionary<string, string> { ["haptics_db"] = "15" }, out var error), Is.True, error);
                Assert.That(controller.ReadDemoSettings("boxing").Settings["haptics_db"], Is.EqualTo("15"));
                Assert.That(controller.ReadDemoSettings("boxing").Settings["round"], Is.EqualTo("55"), "Only the given option changes.");
                Assert.That(controller.ReadDemoSettings("boxing").Revision, Is.EqualTo(revision + 1));
                Assert.That(controller.ReadSettings().Revision, Is.EqualTo(revision + 1), "The same counter as HUB_SETTINGS.");
                Assert.That(store.LoadDemoSettings().Values(_boxing)["haptics_db"], Is.EqualTo("15"), "Saved.");

                // The finished plan again uses the current device value.
                var finish = new DemoSessionComponent(HubIdentity.PackageName, HubIdentity.ActivityName);
                var old = HubPlan.Single(_boxing, BoxingAt("30", "12")).BuildTicket(_catalog, finish, DemoSessionTicket.NewSessionId(), false, DemoHandStyle.Ghost, false, null, BoxingAt("30", "12"));
                Assert.That(OptionsOf(controller.WithDeviceSettings(old)), Is.EquivalentTo(new Dictionary<string, string> { ["round"] = "30", ["haptics_db"] = "15" }));
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void TilesTabEditsThePerDemoSettingsAndSavesAtOnce()
        {
            var go = new GameObject("hub test");
            try
            {
                var store = new HubPlanStore(_directory);
                var controller = go.AddComponent<DemoHubController>();
                controller.Initialize(_catalog, store);
                controller.Show(DemoHubController.HubScreen.Manage);
                controller.SelectTab(DemoHubController.TilesTab);
                Assert.That(Texts(controller), Has.Member(HubText.DemoSettingsHint));
                var width = controller.Panel.Size.x;
                AssertInsideWithoutOverlap(controller);

                Press(Buttons(controller).Single(b => b.Label == "ボクシング"));
                Assert.That(controller.SelectedDemo, Is.EqualTo(_catalog.ToList().FindIndex(e => e.Descriptor.DemoId == "boxing")));
                Assert.That(Texts(controller), Has.Member(HubText.DeviceSettings), "Device options are marked.");
                var round = Buttons(controller).Single(b => b.Label == "ラウンド：55秒");
                var trim = Buttons(controller).Single(b => b.Label == "触覚の強さ：-3 dB");
                var heading = controller.Panel.GetComponentsInChildren<UnityEngine.UI.Text>().Single(t => t.text == HubText.DeviceSettings);
                Assert.That(round.Rect.anchoredPosition.y, Is.GreaterThan(heading.rectTransform.anchoredPosition.y), "Session options first.");
                Assert.That(trim.Rect.anchoredPosition.y, Is.LessThan(heading.rectTransform.anchoredPosition.y), "Device options under their heading.");
                Assert.That(controller.Panel.Size.x, Is.EqualTo(width), "Selecting a demo keeps the width.");
                AssertInsideWithoutOverlap(controller);
                AssertTextsFitTheirLines(controller, "manage, demo settings");

                var revision = controller.Settings.Revision;
                Press(trim);
                Assert.That(Buttons(controller).Single(b => b.Label.StartsWith("触覚の強さ")).Label, Is.EqualTo("触覚の強さ：-6 dB"));
                Assert.That(store.LoadDemoSettings().Values(_boxing)["haptics_db"], Is.EqualTo("6"), "Saved at once.");
                Assert.That(store.LoadSettings().Revision, Is.EqualTo(revision + 1));

                Press(Buttons(controller).Single(b => b.Label == "バレーボール"));
                Assert.That(Texts(controller), Has.No.Member(HubText.DeviceSettings), "Volley has no device option.");
                Assert.That(Buttons(controller).Count(b => b.Label.StartsWith("モード：")), Is.EqualTo(1));
                AssertInsideWithoutOverlap(controller);
                Press(Buttons(controller).Single(b => b.Label == "T-Rex エンカウンター"));
                Assert.That(Texts(controller), Has.Member(HubText.NoOptions));
                AssertTextsFitTheirLines(controller, "manage, no options");
                Press(Buttons(controller).Single(b => b.Label == "T-Rex エンカウンター"));
                Assert.That(controller.SelectedDemo, Is.EqualTo(-1), "Pressed again: deselected.");
            }
            finally { Object.DestroyImmediate(go); }
        }

        static List<string> Texts(DemoHubController controller) =>
            controller.Panel.GetComponentsInChildren<UnityEngine.UI.Text>().Select(t => t.text).ToList();
    }
}
