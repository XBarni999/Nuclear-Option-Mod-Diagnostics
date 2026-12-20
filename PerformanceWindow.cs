using System;
using System.Linq;
using System.Text;
using UnityEngine;

namespace ModDiagnostics
{
    public sealed partial class DiagnosticsPlugin
    {
        private int spikeIndex;
        private int selectedMod;
        private int modPage;
        private bool worstFramesTab;
        private ProfileReport displayedReport;
        private ProfileReport.Mod[] rankedMods = Array.Empty<ProfileReport.Mod>();
        private GUIStyle heading;
        private bool rankBySpike;

        private void DrawProfile(float width, float height)
        {
            heading = heading ?? new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold };
            if (scanVisible)
            {
                DrawScan(width, height);
                return;
            }
            if (GUI.Button(new Rect(245, 77, 205, 28), scanInProgress
                ? "Open running scan" : $"Scan all mods  ·  {recordKey.Value}"))
            {
                if (scanInProgress) scanVisible = true;
                else
                {
                    RequestScan();
                    if (scanInProgress && Time.timeScale > 0f) visible = false;
                }
            }
            if (profiler.Busy && !profiler.HasReport)
            {
                GUI.Label(new Rect(14, 82, width - 136, 24), profiler.Status, heading);
                if (GUI.Button(new Rect(width - 105, 80, 92, 26), "Stop")) profiler.Stop();
                GUI.Label(new Rect(14, 119, width - 28, 55),
                    "Keep playing through the stutter. Close this window to record without the overlay.", wrap);
                return;
            }

            if (!scanInProgress && !profiler.Busy && Time.timeScale > 0f && profiler.CleanupErrors == 0
                && GUI.Button(new Rect(14, 77, 205, 28), "Record frames only"))
                startRecording = true;
            if (profiler.Busy && profiler.HasReport)
                GUI.Label(new Rect(14, 78, width - 135, 24), Time.timeScale <= 0f ? "Report ready · hook cleanup resumes with the game" : profiler.Status);
            else if (Time.timeScale <= 0f)
                GUI.Label(new Rect(14, 78, width - 135, 24), "Resume gameplay to start a recording");
            if (profiler.CleanupErrors > 0)
                GUI.Label(new Rect(14, 78, width - 28, 24), "Some timing hooks could not be removed. Restart before recording again.");

            var report = profiler.Report;
            if (!profiler.HasReport || report == null || report.Frames == 0)
            {
                GUI.Label(new Rect(14, 119, width - 28, 73), profiler.HasReport
                    ? profiler.Error ?? "No frames were recorded. Let the recording run while the mission is active."
                    : profiler.Error ??
                    "Record frames during the mission to measure stutter without mod hooks. To measure code inside one mod, open Mods, select it, and choose Profile this plugin.", wrap);
                return;
            }

            if (displayedReport != report)
            {
                displayedReport = report;
                RankMods(report);
                modPage = 0;
                worstFramesTab = true;
            }

            if (GUI.Button(new Rect(width - 105, 77, 92, 28), "Copy report"))
                GUIUtility.systemCopyBuffer = FormatReport(report);
            GUI.Label(new Rect(14, 115, width - 28, 25),
                $"{report.AverageFps:0.0} avg FPS    ·    Median {report.FrameMedian:0.0} ms    ·    P95 {report.FrameP95:0.0} ms    ·    P99 {report.FrameP99:0.0} ms", heading);
            GUI.Label(new Rect(14, 143, width - 28, 24),
                profiler.Error ?? $"{report.SlowFrames}/{report.Frames} slow frames ≥ {report.SlowThreshold:0} ms  ·  "
                + (profiler.TargetName == null ? "Frame-only recording" : $"{profiler.TargetName} · {profiler.MeasuredHooks}/{profiler.HookCount} hooks observed"));

            if (GUI.Button(new Rect(14, 178, 140, 26), worstFramesTab ? "● Worst frames" : "Worst frames")) worstFramesTab = true;
            if (GUI.Button(new Rect(161, 178, 140, 26), worstFramesTab ? "Overall load" : "● Overall load")) worstFramesTab = false;

            if (worstFramesTab) DrawWorstFrame(report, width);
            else DrawModRanking(report, width, height);
            GUI.Label(new Rect(14, height - 47, width - 28, 40),
                "Measured: managed callbacks and Harmony hooks on the main thread. GPU, native code outside those calls and unmeasured mods can also cause slow frames.", wrap);
        }

        private void DrawWorstFrame(ProfileReport report, float width)
        {
            spikeIndex = Mathf.Clamp(spikeIndex, 0, report.Worst.Count - 1);
            if (GUI.Button(new Rect(14, 215, 44, 24), "<") && spikeIndex > 0) spikeIndex--;
            if (GUI.Button(new Rect(64, 215, 44, 24), ">") && spikeIndex + 1 < report.Worst.Count) spikeIndex++;
            var spike = report.Worst[spikeIndex];
            GUI.Label(new Rect(122, 216, width - 140, 25),
                $"Frame {spikeIndex + 1} / {report.Worst.Count}    ·    {spike.Frame:0.0} ms total    ·    {spike.AtSeconds:0.0} s into recording", heading);
            GUI.Label(new Rect(14, 249, width - 28, 25),
                $"Measured mod time: {spike.Measured:0.00} ms    ·    Outside measured hooks: {spike.Outside:0.00} ms");
            Paint(new Rect(14, 275, width - 28, 6), new Color32(63, 75, 90, 255));
            Paint(new Rect(14, 275, (width - 28) * Mathf.Clamp01((float)(spike.Measured / spike.Frame)), 6), new Color32(77, 200, 187, 255));

            if (spike.Owners.Length == 0 || spike.Measured < 0.05d)
            {
                GUI.Label(new Rect(14, 288, width - 28, 55),
                    profiler.TargetName == null
                        ? "This recording used no mod hooks. To test a candidate, open Mods and choose Profile this plugin."
                        : "No meaningful time was measured in this plugin's monitored code on this frame.", wrap);
                return;
            }
            var first = spike.Owners[0];
            string verdict = spike.Outside > spike.Measured
                ? "Most of this frame is outside the measured code. Top measured contributor: "
                : "Largest measured contributor: ";
            GUI.Label(new Rect(14, 291, width - 28, 32),
                verdict + $"{first.Name} ({first.Milliseconds / spike.Frame:P0} of the frame).", wrap);
            for (int index = 0; index < Math.Min(5, spike.Owners.Length); index++)
            {
                var owner = spike.Owners[index];
                float y = 326 + index * 51;
                Paint(new Rect(14, y, width - 28, 47), index % 2 == 0 ? new Color32(32, 44, 59, 255) : new Color32(25, 35, 47, 255));
                GUI.Label(new Rect(23, y + 1, width - 155, 23), Clip(owner.Name, 65));
                GUI.Label(new Rect(width - 142, y + 1, 125, 23), $"{owner.Milliseconds:0.00} ms · {owner.Milliseconds / spike.Frame:P0}");
                if (owner.Method != null)
                    GUI.Label(new Rect(23, y + 23, width - 50, 22), Clip($"{owner.Method}   ({owner.MethodMilliseconds:0.00} ms)", 125));
            }
        }

        private void DrawModRanking(ProfileReport report, float width, float height)
        {
            if (rankedMods.Length == 0)
            {
                GUI.Label(new Rect(14, 225, width - 28, 55), "None of the installed timing hooks ran during this recording.", wrap);
                return;
            }

            if (GUI.Button(new Rect(width - 219, 178, 205, 26),
                rankBySpike ? "Sort: rise on slow frames" : "Sort: average load"))
            {
                rankBySpike = !rankBySpike;
                RankMods(report);
                selectedMod = modPage = 0;
            }
            float numbers = width - 280;
            GUI.Label(new Rect(18, 219, numbers - 20, 24), "Mod", heading);
            GUI.Label(new Rect(numbers, 219, 92, 24), "Avg ms / frame", heading);
            GUI.Label(new Rect(numbers + 95, 219, 82, 24), "Peak ms", heading);
            GUI.Label(new Rect(numbers + 178, 219, 100, 24), "Slow rise (ms)", heading);
            int rows = Mathf.Clamp((int)((height - 390) / 27), 3, 8);
            modPage = Mathf.Clamp(modPage, 0, (rankedMods.Length - 1) / rows);
            int start = modPage * rows;
            for (int index = start; index < Math.Min(start + rows, rankedMods.Length); index++)
            {
                var mod = rankedMods[index];
                float y = 247 + (index - start) * 27;
                if (GUI.Button(new Rect(14, y, numbers - 19, 25), Clip((selectedMod == index ? "> " : "") + mod.Name, 57))) selectedMod = index;
                GUI.Label(new Rect(numbers, y, 90, 25), (mod.Total / report.Frames).ToString("0.000"));
                GUI.Label(new Rect(numbers + 95, y, 80, 25), mod.Peak.ToString("0.00"));
                GUI.Label(new Rect(numbers + 178, y, 95, 25), report.SlowFrames == 0 || report.SlowFrames == report.Frames
                    ? "—" : report.ExcessOnSlowFrames(mod).ToString("+0.00;-0.00;0.00"));
            }
            float footer = 250 + rows * 27;
            if (GUI.Button(new Rect(14, footer, 44, 23), "<") && modPage > 0) selectedMod = --modPage * rows;
            if (GUI.Button(new Rect(64, footer, 44, 23), ">") && start + rows < rankedMods.Length) selectedMod = ++modPage * rows;
            GUI.Label(new Rect(122, footer, width - 144, 23), "Slow rise = avg time on slow frames minus avg time on other frames.");
            var selectedRow = rankedMods[Mathf.Clamp(selectedMod, 0, rankedMods.Length - 1)];
            GUI.Label(new Rect(14, footer + 29, width - 28, 54),
                $"{selectedRow.Name}  ·  {selectedRow.Calls:N0} calls\nHeaviest measured method: {selectedRow.HeaviestMethod ?? "—"}", wrap);
        }

        private void RankMods(ProfileReport report)
        {
            rankedMods = report.Mods.Where(mod => mod.Calls > 0)
                .OrderByDescending(mod => rankBySpike ? report.ExcessOnSlowFrames(mod) : mod.Total)
                .ThenByDescending(mod => mod.Total).ToArray();
        }

        private string FormatReport(ProfileReport report)
        {
            var text = new StringBuilder();
            text.AppendLine(RuntimeVersion);
            text.AppendLine($"Mod Diagnostics · {report.AverageFps:0.0} FPS average · median {report.FrameMedian:0.0} ms · P95 {report.FrameP95:0.0} ms · P99 {report.FrameP99:0.0} ms");
            text.AppendLine($"{report.Elapsed / 1000d:0.0} s measured · {report.SlowFrames}/{report.Frames} frames ≥ {report.SlowThreshold:0} ms · {report.SkippedFrames} focus intervals skipped");
            text.AppendLine($"Observed hooks: {profiler.MeasuredHooks}/{profiler.HookCount}. Failed: {profiler.FailedHooks}. Cleanup errors: {profiler.CleanupErrors}.");
            foreach (var spike in report.Worst)
            {
                text.AppendLine($"Frame at {spike.AtSeconds:0.0} s: {spike.Frame:0.00} ms · measured {spike.Measured:0.00} ms · outside hooks {spike.Outside:0.00} ms");
                foreach (var owner in spike.Owners)
                    text.AppendLine($"  {owner.Name}: {owner.Milliseconds:0.00} ms · {owner.Method ?? "method unavailable"} ({owner.MethodMilliseconds:0.00} ms)");
            }
            foreach (var mod in rankedMods)
            {
                string rise = report.SlowFrames == 0 || report.SlowFrames == report.Frames
                    ? "n/a" : $"{report.ExcessOnSlowFrames(mod):+0.00;-0.00;0.00} ms";
                text.AppendLine($"{mod.Name}: {mod.Total / report.Frames:0.000} ms/frame, peak {mod.Peak:0.00} ms, slow rise {rise}, active on {mod.SlowFramesActive}/{report.SlowFrames} slow frames, {mod.Calls} calls, top {mod.HeaviestMethod}");
            }
            return text.ToString();
        }
    }
}
