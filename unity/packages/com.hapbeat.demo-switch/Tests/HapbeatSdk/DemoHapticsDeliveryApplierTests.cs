using System.Reflection;
using NUnit.Framework;

namespace Hapbeat.DemoSwitch.Tests
{
    /// <summary>
    /// Sets `Hapbeat.HapbeatDelivery.Mode` by reflection. Only the static mode changes: nothing is created or sent.
    /// </summary>
    public sealed class DemoHapticsDeliveryApplierTests
    {
        static Assembly Sdk => typeof(HapbeatManager).Assembly;

        static PropertyInfo Mode => Sdk.GetType(DemoHapticsDeliveryApplier.DeliveryTypeName)?.GetProperty("Mode", BindingFlags.Public | BindingFlags.Static);

        [TearDown]
        public void TearDown()
        {
            if (Mode != null) DemoHapticsDeliveryApplier.TryApply(Sdk, DemoHapticsDelivery.Stream, out _);
        }

        [Test]
        public void SetsTheSdkMode()
        {
            if (Mode == null) Assert.Ignore("This Hapbeat SDK has no HapbeatDelivery.");
            Assert.That(DemoHapticsDeliveryApplier.TryApply(Sdk, DemoHapticsDelivery.Fire, out var error), Is.True, error);
            Assert.That(Mode.GetValue(null).ToString(), Is.EqualTo("Fire"));
            Assert.That(DemoHapticsDeliveryApplier.TryApply(Sdk, DemoHapticsDelivery.Stream, out error), Is.True, error);
            Assert.That(Mode.GetValue(null).ToString(), Is.EqualTo("Stream"));
        }

        [Test]
        public void AnSdkWithoutHapbeatDeliveryIsReported()
        {
            Assert.That(DemoHapticsDeliveryApplier.TryApply(typeof(DemoSession).Assembly, DemoHapticsDelivery.Fire, out var error), Is.False);
            Assert.That(error, Does.Contain("HapbeatDelivery"));
            Assert.That(DemoHapticsDeliveryApplier.TryApply(null, DemoHapticsDelivery.Fire, out _), Is.False);
        }
    }
}
