using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Hapbeat.DemoSwitch.Tests
{
    public sealed class DemoInputFileTests
    {
        string _directory;

        [SetUp]
        public void SetUp()
        {
            _directory = Path.Combine(Path.GetTempPath(), "hapbeat-demo-input-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
        }

        [TearDown]
        public void TearDown()
        {
            DemoInputFile.PathOverride = null;
            Directory.Delete(_directory, true);
        }

        string Write(string text)
        {
            var path = Path.Combine(_directory, DemoInputFile.FileName);
            File.WriteAllText(path, text);
            return path;
        }

        [Test]
        public void ParsesPauseGesture()
        {
            Assert.IsTrue(DemoInputFile.TryParse(@"{""version"":1,""pause_gesture"":false}", out var off, out var error), error);
            Assert.IsFalse(off.PauseGesture);
            Assert.IsTrue(DemoInputFile.TryParse(@"{""pause_gesture"":true,""version"":1}", out var on, out error), error);
            Assert.IsTrue(on.PauseGesture);
        }

        [TestCase("")]
        [TestCase("[]")]
        [TestCase("not json")]
        [TestCase(@"{""version"":2,""pause_gesture"":false}")]
        [TestCase(@"{""version"":1}")]
        [TestCase(@"{""pause_gesture"":false}")]
        [TestCase(@"{""version"":1,""pause_gesture"":false,""extra"":0}")]
        [TestCase(@"{""version"":1,""pause_gesture"":0}")]
        [TestCase(@"{""version"":1,""pause_gesture"":""false""}")]
        [TestCase(@"{""version"":1,""pause_gesture"":null}")]
        [TestCase(@"{""version"":1,""pause_gesture"":false,""pause_gesture"":true}")]
        [TestCase(@"{""version"":1,""pause_gesture"":false} {}")]
        public void RejectsInvalid(string json)
        {
            Assert.IsFalse(DemoInputFile.TryParse(json, out var input, out var error));
            Assert.IsNull(input);
            Assert.IsNotEmpty(error);
        }

        [Test]
        public void MissingFileKeepsTheGesture()
        {
            DemoInputFile.PathOverride = Path.Combine(_directory, DemoInputFile.FileName);
            LogAssert.Expect(LogType.Log, "HAPBEAT_DEMO_INPUT pause_gesture=true source=(none)");
            var input = DemoInputFile.LoadForThisDevice();
            Assert.IsTrue(input.PauseGesture);
            Assert.IsNull(input.Source);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void InvalidFileWarnsAndKeepsTheGesture()
        {
            DemoInputFile.PathOverride = Write(@"{""version"":2,""pause_gesture"":false}");
            LogAssert.Expect(LogType.Warning, new Regex(@"\[Demo Input\] Ignored .*version"));
            LogAssert.Expect(LogType.Log, "HAPBEAT_DEMO_INPUT pause_gesture=true source=(none)");
            Assert.IsTrue(DemoInputFile.LoadForThisDevice().PauseGesture);
        }

        [Test]
        public void OversizedFileWarnsAndKeepsTheGesture()
        {
            var json = @"{""version"":1,""pause_gesture"":false}";
            DemoInputFile.PathOverride = Write(json + new string(' ', DemoInputFile.MaxBytes - json.Length + 1));
            LogAssert.Expect(LogType.Warning, new Regex(@"\[Demo Input\] Ignored .*1024"));
            Assert.IsTrue(DemoInputFile.LoadForThisDevice().PauseGesture);
        }

        [Test]
        public void InvalidUtf8FileWarns()
        {
            var path = Path.Combine(_directory, DemoInputFile.FileName);
            File.WriteAllBytes(path, new byte[] { 0x7b, 0xff, 0x7d });
            DemoInputFile.PathOverride = path;
            LogAssert.Expect(LogType.Warning, new Regex(@"\[Demo Input\] Ignored"));
            Assert.IsTrue(DemoInputFile.LoadForThisDevice().PauseGesture);
        }

        [Test]
        public void LoadsFileWithBomAndRecordsSource()
        {
            var path = Path.Combine(_directory, DemoInputFile.FileName);
            // The remote writes one line and a newline.
            File.WriteAllText(path, "{\"version\":1,\"pause_gesture\":false}\n", new System.Text.UTF8Encoding(true));
            DemoInputFile.PathOverride = path;
            LogAssert.Expect(LogType.Log, "HAPBEAT_DEMO_INPUT pause_gesture=false source=" + path);
            var input = DemoInputFile.LoadForThisDevice();
            Assert.IsFalse(input.PauseGesture);
            Assert.AreEqual(path, input.Source);
        }

        [Test]
        public void EditorReadsNothingWithoutEnvironmentVariable()
        {
            if (!string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable(DemoInputFile.PathEnvironmentVariable)))
                Assert.Ignore(DemoInputFile.PathEnvironmentVariable + " is set in this environment.");
            Assert.IsNull(DemoInputFile.ResolvePath());
            Assert.IsTrue(DemoInputFile.LoadForThisDevice().PauseGesture);
        }

        [Test]
        public void PauseInputWithoutHandGestureNeverFires()
        {
            var go = new GameObject("pause input");
            try
            {
                var input = go.AddComponent<DemoPauseInput>();
                Assert.IsTrue(input.HandGesture, "On unless the device's file turns it off.");
                input.HandGesture = false;
                for (var frame = 0; frame < 30; frame++) Assert.That(input.Sample(0.1f), Is.False);
                input.Gesture = DemoPauseGesture.PalmPinchHold;
                for (var frame = 0; frame < 30; frame++) Assert.That(input.Sample(0.1f), Is.False);
            }
            finally { Object.DestroyImmediate(go); }
        }
    }
}
