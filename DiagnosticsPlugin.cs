using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;
using LogLevel = BepInEx.Logging.LogLevel;
using BepLogger = BepInEx.Logging.Logger;

namespace ModDiagnostics
{
    [BepInPlugin("ua.ncmod.moddiagnostics", "Mod Diagnostics", "0.2.0")]
    public sealed partial class DiagnosticsPlugin : BaseUnityPlugin, ILogListener
    {
        private const int PendingLimit = 192;
        private const int IssueLimit = 96;
        private const int PageSize = 10;

        private sealed class Sample
        {
            internal string Source;
            internal string Message;
            internal string Stack;
            internal Exception Exception;
            internal bool Warning;
            internal long Count = 1;

            internal (string, string, string) Key => (Source, Message, Exception?.GetType().FullName ?? Stack);
        }

        private sealed class Issue
        {
            internal string Source;
            internal string Title;
            internal string Message;
            internal string Stack;
            internal bool Warning;
            internal bool StackIsSample;
            internal long Count;
            internal int LastFrame;
            internal Finding Finding;
        }

        private readonly object gate = new object();
        private readonly Queue<Sample> pending = new Queue<Sample>();
        private readonly Dictionary<(string, string, string), Sample> batched = new Dictionary<(string, string, string), Sample>();
        private readonly Dictionary<(string, string, string), Issue> issues = new Dictionary<(string, string, string), Issue>();
        private long dropped;
        private long evicted;
        private long slowFrames;
        private float worstFrame;
        private float lastSlowFrame;
        private ConfigEntry<Key> hotkey;
        private ConfigEntry<Key> recordKey;
        private ConfigEntry<float> slowThreshold;
        private Ownership ownership;
        private GUIStyle wrap;
        private Issue[] ordered = Array.Empty<Issue>();
        private Issue selected;
        private int selection;
        private bool visible;
        private bool trackFrames;
        private bool onlyErrors;
        private bool profileTab = true;
        private bool startRecording;
        private readonly ModProfiler profiler = new ModProfiler();
        private float reportNoticeUntil;
        private float refreshAt;

        private void Awake()
        {
            hotkey = Config.Bind("Window", "ToggleKey", Key.F8, "Key to open and close the diagnostics panel.");
            recordKey = Config.Bind("Performance", "RecordKey", Key.F9, "Start a 15-second mod timing recording.");
            slowThreshold = Config.Bind("Performance", "SlowFrameMilliseconds", 80f,
                new ConfigDescription("Count rendered frame intervals at or above this value, including scene loads.",
                    new AcceptableValueRange<float>(20f, 2000f)));
            BepLogger.Listeners.Add(this);
            Application.logMessageReceivedThreaded += UnityLog;
        }

        private void OnDestroy()
        {
            profiler.Dispose();
            Application.logMessageReceivedThreaded -= UnityLog;
            BepLogger.Listeners.Remove(this);
        }

        void IDisposable.Dispose() { }

        void ILogListener.LogEvent(object sender, LogEventArgs e)
        {
            const LogLevel monitored = LogLevel.Fatal | LogLevel.Error | LogLevel.Warning;
            if ((e.Level & monitored) == 0 || e.Source.GetType().Name == "UnityLogSource") return;
            var exception = e.Data as Exception;
            string message = exception?.Message ?? e.Data?.ToString() ?? "";
            Capture(e.Source.SourceName, message, "", exception, e.Level == LogLevel.Warning);
        }

        private void UnityLog(string condition, string stack, LogType type)
        {
            bool performanceWarning = type == LogType.Log && condition.Contains("[PerformanceTracker] [Warn]");
            if (type == LogType.Log && !performanceWarning) return;
            Capture(performanceWarning ? "Game performance" : "Unity", condition, stack ?? "", null,
                performanceWarning || type == LogType.Warning);
        }

        private void Capture(string source, string message, string stack, Exception exception, bool warning)
        {
            var key = (source, message, exception?.GetType().FullName ?? stack);
            lock (gate)
            {
                if (batched.TryGetValue(key, out var batch))
                {
                    batch.Count++;
                    batch.Warning &= warning;
                }
                else if (pending.Count < PendingLimit)
                {
                    batch = new Sample { Source = source, Message = message, Stack = stack, Exception = exception, Warning = warning };
                    batched.Add(key, batch);
                    pending.Enqueue(batch);
                }
                else
                {
                    dropped++;
                }
            }
        }

        private void Update()
        {
            float milliseconds = Time.unscaledDeltaTime * 1000f;
            if (trackFrames && milliseconds >= slowThreshold.Value)
            {
                slowFrames++;
                lastSlowFrame = milliseconds;
                worstFrame = Mathf.Max(worstFrame, milliseconds);
            }
            trackFrames = true;

            Drain();
            var keyboard = Keyboard.current;
            if (startRecording || (keyboard != null && recordKey.Value != Key.None && keyboard[recordKey.Value].wasPressedThisFrame))
            {
                startRecording = false;
                if (!profiler.Busy && profiler.CleanupErrors == 0)
                {
                    profileTab = true;
                    visible = false;
                    spikeIndex = selectedMod = 0;
                    profiler.Start(slowThreshold.Value);
                }
            }
            bool wasBusy = profiler.Busy;
            profiler.Update();
            if (wasBusy && !profiler.Busy) reportNoticeUntil = Time.unscaledTime + 5f;
            if (keyboard != null && hotkey.Value != Key.None && keyboard[hotkey.Value].wasPressedThisFrame)
            {
                visible = !visible;
                if (visible)
                {
                    ownership = new Ownership(Harmony.GetAllPatchedMethods());
                    foreach (var issue in issues.Values) issue.Finding = null;
                    Refresh();
                }
            }
            if (!visible || profileTab) return;
            if (Time.unscaledTime >= refreshAt) Refresh();
            if (keyboard == null) return;
            if (keyboard.upArrowKey.wasPressedThisFrame) Select(selection - 1);
            if (keyboard.downArrowKey.wasPressedThisFrame) Select(selection + 1);
            if (keyboard.pageUpKey.wasPressedThisFrame) Select(selection - PageSize);
            if (keyboard.pageDownKey.wasPressedThisFrame) Select(selection + PageSize);
        }

        private void Drain()
        {
            // Bound work per rendered frame even if several plugins start logging at once.
            for (int i = 0; i < 8; i++)
            {
                Sample sample;
                lock (gate)
                {
                    if (pending.Count == 0) return;
                    sample = pending.Dequeue();
                    batched.Remove(sample.Key);
                }
                string title = sample.Exception == null ? Evidence.FirstLine(sample.Message)
                    : sample.Exception.GetType().Name + ": " + Evidence.FirstLine(sample.Message);
                string stack = sample.Exception?.StackTrace ?? sample.Stack;
                // Keep exception sites separate, even when their messages match.
                string evidence = stack.Length == 0 ? sample.Message : stack;
                var signature = (sample.Source, title, evidence);
                if (!issues.TryGetValue(signature, out var issue))
                {
                    if (issues.Count == IssueLimit)
                    {
                        var oldest = issues.Aggregate((left, right) => left.Value.LastFrame <= right.Value.LastFrame ? left : right);
                        evicted += oldest.Value.Count;
                        issues.Remove(oldest.Key);
                    }
                    issues[signature] = issue = new Issue
                    {
                        Source = sample.Source, Title = title, Message = sample.Message, Stack = stack,
                        Warning = sample.Warning, StackIsSample = sample.Exception != null
                    };
                }
                issue.Count += sample.Count;
                issue.Warning &= sample.Warning;
                issue.LastFrame = Time.frameCount;
            }
        }

        private void Refresh()
        {
            refreshAt = Time.unscaledTime + 0.5f;
            ordered = issues.Values.Where(issue => !onlyErrors || !issue.Warning)
                .OrderByDescending(issue => issue.Count).ThenByDescending(issue => issue.LastFrame).ToArray();
            int index = Array.IndexOf(ordered, selected);
            Select(index >= 0 ? index : selection);
        }

        private void Select(int index)
        {
            selection = Mathf.Clamp(index, 0, Mathf.Max(0, ordered.Length - 1));
            selected = ordered.Length == 0 ? null : ordered[selection];
            if (selected != null) Identify(selected);
        }

        private void Identify(Issue issue)
        {
            if (issue.Finding == null)
            {
                string evidence = issue.Stack.Length == 0 ? issue.Message : issue.Stack;
                issue.Finding = Evidence.Attribute(issue.Source, evidence, ownership.Frame, ownership.Logger, ownership.Patches);
            }
        }

        private void Reset()
        {
            lock (gate)
            {
                pending.Clear();
                batched.Clear();
                dropped = 0;
            }
            issues.Clear();
            evicted = 0;
            slowFrames = 0;
            worstFrame = lastSlowFrame = 0f;
            Refresh();
        }

        private void OnGUI()
        {
            if (!visible)
            {
                if (profiler.Busy && !profiler.IsMeasuring)
                    GUI.Box(new Rect(Screen.width - 290, 16, 273, 27), profiler.Status);
                else if (Time.unscaledTime < reportNoticeUntil)
                    GUI.Box(new Rect(Screen.width - 290, 16, 273, 27), $"Recording finished  ·  {hotkey.Value} to view");
                return;
            }
            wrap = wrap ?? new GUIStyle(GUI.skin.label) { wordWrap = true, richText = false };
            float width = Mathf.Min(Screen.width - 30f, 900f);
            float height = Mathf.Min(Screen.height - 30f, 660f);
            GUI.Box(new Rect(15f, 15f, width, height), GUIContent.none);
            GUI.BeginGroup(new Rect(15f, 15f, width, height));
            GUI.Label(new Rect(14, 9, width - 120, 25), "Mod Diagnostics   /   " + (profileTab ? "FPS" : "Errors"));
            if (GUI.Button(new Rect(width - 105, 8, 92, 25), "Close " + hotkey.Value)) visible = false;
            if (GUI.Button(new Rect(14, 39, 100, 27), profileTab ? "● FPS" : "FPS")) profileTab = true;
            if (GUI.Button(new Rect(120, 39, 100, 27), profileTab ? "Errors" : "● Errors"))
            {
                profileTab = false;
                Refresh();
            }
            if (profileTab) DrawProfile(width, height);
            else DrawErrors(width, height);
            GUI.EndGroup();
        }

        private void DrawErrors(float width, float height)
        {
            GUI.Label(new Rect(14, 103, width - 28, 22),
                $"Session slow frames: {slowFrames}    Last: {lastSlowFrame:0.0} ms    Worst: {worstFrame:0.0} ms");
            bool errorFilter = GUI.Toggle(new Rect(14, 74, 160, 22), onlyErrors, "Errors only");
            if (errorFilter != onlyErrors) { onlyErrors = errorFilter; Refresh(); }
            if (GUI.Button(new Rect(width - 105, 73, 92, 24), "Reset errors")) Reset();

            int rows = Mathf.Clamp((int)((height - 320f) / 25f), 3, PageSize);
            int start = selection / rows * rows;
            for (int i = 0; i < rows && start + i < ordered.Length; i++)
            {
                var issue = ordered[start + i];
                Identify(issue);
                string evidence = Evidence.FirstLine(issue.Finding.Attribution);
                string title = $"{(issue == selected ? ">" : " ")} {issue.Count}×  ·  {evidence}";
                if (issue.Finding.Confidence == Confidence.Unknown) title += $"  ·  {issue.Source}  ·  {issue.Title}";
                if (GUI.Button(new Rect(14, 130 + 25 * i, width - 28, 24), Clip(title, 116))) Select(start + i);
            }

            float footer = 133 + 25 * rows;
            if (GUI.Button(new Rect(14, footer, 40, 22), "<") && start > 0) Select(start - 1);
            if (GUI.Button(new Rect(60, footer, 40, 22), ">") && start + rows < ordered.Length) Select(start + rows);
            GUI.Label(new Rect(110, footer, width - 225, 22), $"Issues: {ordered.Length}     Older events evicted: {evicted}     Dropped: {System.Threading.Interlocked.Read(ref dropped)}");

            if (selected == null)
            {
                GUI.Label(new Rect(14, footer + 31, width - 28, 22), "No matching warnings or errors captured.");
            }
            else
            {
                string bundle = Evidence.BundleName(selected.Message);
                string detail = selected.Finding.Attribution + "\nLogger: " + selected.Source + (bundle == null ? "" : "\nBundle mentioned: " + bundle)
                    + "\n" + selected.Title + (selected.StackIsSample ? "\nStack sample for this logger and message." : "");
                GUI.Label(new Rect(14, footer + 31, width - 28, height - footer - 62), detail, wrap);
                if (GUI.Button(new Rect(width - 105, footer, 91, 22), "Copy details"))
                    GUIUtility.systemCopyBuffer = $"[{selected.Source}] {selected.Count}×\n{detail}\n\n{selected.Message}\n{selected.Stack}";
            }

            GUI.Label(new Rect(14, height - 27, width - 28, 23), "Up / Down: select    Page Up / Down: jump");
        }

        private static string Clip(string text, int limit) => text.Length <= limit ? text : text.Substring(0, limit - 1) + "…";
    }
}
