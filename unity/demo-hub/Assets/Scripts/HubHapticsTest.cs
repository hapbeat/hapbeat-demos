using UnityEngine;

namespace Hapbeat.DemoHub
{
    /// <summary>
    /// The manage screen's 触覚テスト and CONTROL `haptics_test`: a 100 Hz sine for 1 s at a fixed moderate level, streamed by the
    /// Hapbeat SDK with no target, so the SDK addresses it to this headset's device address (the package's
    /// DemoDeviceAddressApplier sets `hapbeat-device.json` on the SDK, as in every demo). With a position (CONTROL `haptics_test`
    /// `scene_id`: neck / right_wrist / left_wrist), 0.6 s to that position of the same address only, so that staff can tell the
    /// devices are worn on the right places. Haptics only: nothing is played as sound.
    /// </summary>
    public static class HubHapticsTest
    {
        public const float FrequencyHz = 100f;
        public const float DurationSeconds = 1f;
        /// <summary>The tone's length for one position: a remote plays the three one after another.</summary>
        public const float PositionDurationSeconds = 0.6f;
        /// <summary>The fixed moderate level: the SDK stream gain of a full-scale sine.</summary>
        public const float Gain = 0.5f;
        /// <summary>The SDK's stream output rate, so the tone is sent without resampling.</summary>
        public const int SampleRate = 16000;

        /// <summary>
        /// Hands mono samples to the haptics output for <paramref name="target"/> (null: the whole device address); false with the
        /// error when it did not take them.
        /// </summary>
        public delegate bool Output(float[] samples, int sampleRate, float gain, string target, out string error);

        /// <summary>
        /// The SDK target for a CONTROL `haptics_test` position: null for none (empty), else that position with the player and
        /// group left to the device address (the SDK fills them in). Null as well for an unknown value, which the receiver has
        /// already refused.
        /// </summary>
        internal static string TargetFor(string position)
        {
            switch (position)
            {
                case "neck": return "*/pos_neck";
                case "right_wrist": return "*/pos_r_wrist";
                case "left_wrist": return "*/pos_l_wrist";
                default: return null;
            }
        }

        /// <summary>The tone's length: the whole address 1 s, one position 0.6 s.</summary>
        internal static float DurationFor(string position) => TargetFor(position) == null ? DurationSeconds : PositionDurationSeconds;

        /// <summary>The tone's mono samples: a whole number of periods, so it starts and ends at zero.</summary>
        internal static float[] Samples(int sampleRate, float durationSeconds = DurationSeconds)
        {
            var count = Mathf.RoundToInt(durationSeconds * sampleRate);
            var samples = new float[count];
            for (var index = 0; index < count; index++)
                samples[index] = Mathf.Sin(2f * Mathf.PI * FrequencyHz * index / sampleRate);
            return samples;
        }

#if HAPBEAT_DEMO_HUB_HAS_SDK
        /// <summary>The Hapbeat SDK output.</summary>
        public static Output SdkOutput => StreamWithSdk;

        /// <summary>
        /// Starts the SDK's <see cref="HapbeatManager"/> unless one exists, so devices answer PING (the stream needs a
        /// PONG-backed endpoint) and the device address is applied before the first test.
        /// </summary>
        public static void StartSdk()
        {
            if (HapbeatManager.Instance != null) return;
            new GameObject("Hapbeat SDK").AddComponent<HapbeatManager>();
        }

        private static bool StreamWithSdk(float[] samples, int sampleRate, float gain, string target, out string error)
        {
            var manager = HapbeatManager.Instance;
            if (manager == null)
            {
                error = "The Hapbeat SDK is not running.";
                return false;
            }
            var clip = AudioClip.Create("Hapbeat Hub haptics test", samples.Length, 1, sampleRate, false);
            clip.SetData(samples, 0);
            // The SDK copies the samples while adding the source, so the clip is not needed afterwards.
            var playback = manager.StreamAudioClip(clip, gain, target);
            Object.Destroy(clip);
            error = playback == null ? "The Hapbeat SDK is not connected." : null;
            return playback != null;
        }
#else
        /// <summary>Null: this Hub was built without the Hapbeat SDK.</summary>
        public static Output SdkOutput => null;

        public static void StartSdk() { }
#endif
    }
}
