using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using UnityEngine;

namespace Hapbeat.DemoSwitch
{
    /// <summary>
    /// Per-device input file `hapbeat-demo-input.json` (hapbeat-contracts specs/demo-session.md, "端末ごとの入力の設定"),
    /// next to `hapbeat-device.json`. Written by the Android remote over adb; read once at start by a runtime that hosts
    /// the shared pause. A missing, unreadable or invalid file keeps the hand gesture on.
    /// </summary>
    public sealed class DemoInputFile
    {
        public const string FileName = "hapbeat-demo-input.json";
        public const int MaxBytes = 1024;
        /// <summary>Editor only: absolute path of a file to read instead of none.</summary>
        public const string PathEnvironmentVariable = "HAPBEAT_DEMO_INPUT_FILE";
        public const string LogTag = "HAPBEAT_DEMO_INPUT";

        public DemoInputFile(bool pauseGesture, string source = null)
        {
            PauseGesture = pauseGesture;
            Source = source;
        }

        /// <summary>Without a (valid) file: the hand gesture opens the shared pause, as before.</summary>
        public static DemoInputFile Default { get; } = new DemoInputFile(true);

        /// <summary>False: the hand gesture does not open or close the shared pause (the ≡ button and CONTROL still do).</summary>
        public bool PauseGesture { get; }
        /// <summary>Path the value was read from, or null for <see cref="Default"/> and parsed text.</summary>
        public string Source { get; }

        /// <summary>Test entry: replaces the platform path (Editor and players).</summary>
        internal static string PathOverride { get; set; }

        /// <summary>
        /// File read on this runtime: `Application.persistentDataPath` (Android `getExternalFilesDir(null)`)
        /// in players; in the Editor only <see cref="PathEnvironmentVariable"/>, otherwise null (nothing to read).
        /// </summary>
        public static string ResolvePath()
        {
            if (!string.IsNullOrEmpty(PathOverride)) return PathOverride;
#if UNITY_EDITOR
            var path = Environment.GetEnvironmentVariable(PathEnvironmentVariable);
            return string.IsNullOrEmpty(path) ? null : path;
#else
            return Path.Combine(Application.persistentDataPath, FileName);
#endif
        }

        /// <summary>
        /// Reads this device's file; <see cref="Default"/> when there is none or it is invalid (a warning is logged).
        /// Logs the result as one <see cref="FormatLog"/> line.
        /// </summary>
        public static DemoInputFile LoadForThisDevice()
        {
            var path = ResolvePath();
            var input = Default;
            if (path != null)
            {
                if (TryLoad(path, out var loaded, out var error)) input = loaded;
                else if (error != null) Debug.LogWarning("[Demo Input] Ignored " + path + ": " + error);
            }
            Debug.Log(FormatLog(input.PauseGesture, input.Source));
            return input;
        }

        /// <summary>False with a null <paramref name="error"/> when the file does not exist.</summary>
        internal static bool TryLoad(string path, out DemoInputFile input, out string error)
        {
            input = null;
            string text;
            try
            {
                if (!File.Exists(path)) { error = null; return false; }
                if (new FileInfo(path).Length > MaxBytes) { error = "File exceeds " + MaxBytes + " bytes."; return false; }
                text = File.ReadAllText(path, new UTF8Encoding(false, true));
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is DecoderFallbackException)
            {
                error = exception.Message;
                return false;
            }
            if (!TryParse(text, out var parsed, out error)) return false;
            input = new DemoInputFile(parsed.PauseGesture, path);
            return true;
        }

        /// <summary>Schema-equivalent validation (`demo-input.schema.json`) plus the 1024-byte limit.</summary>
        public static bool TryParse(string json, out DemoInputFile input, out string error)
        {
            input = null;
            if (string.IsNullOrEmpty(json)) { error = "JSON is empty."; return false; }
            if (Encoding.UTF8.GetByteCount(json) > MaxBytes) { error = "JSON exceeds " + MaxBytes + " bytes."; return false; }
            try
            {
                var root = DemoSwitchProtocol.ParseStrictObject(json);
                if (!DemoSessionJson.OnlyFields(root, "version", "pause_gesture")) { error = "Unknown field."; return false; }
                if (!DemoSessionJson.TryVersion(root)) { error = "version must be 1."; return false; }
                if (!DemoSessionJson.TryBool(root, "pause_gesture", out var pauseGesture)) { error = "pause_gesture must be true or false."; return false; }
                input = new DemoInputFile(pauseGesture);
                error = null;
                return true;
            }
            catch (Exception exception) when (exception is JsonException || exception is FormatException || exception is InvalidCastException || exception is OverflowException)
            {
                error = exception.Message;
                return false;
            }
        }

        /// <summary>`HAPBEAT_DEMO_INPUT pause_gesture=&lt;true|false&gt; source=&lt;path|(none)&gt;`.</summary>
        public static string FormatLog(bool pauseGesture, string source) =>
            LogTag + " pause_gesture=" + (pauseGesture ? "true" : "false") + " source=" + (source ?? "(none)");
    }
}
