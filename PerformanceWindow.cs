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

        private void DrawProfile(float width, float height)
        {
            heading = heading ?? new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold };
            if (profiler.Busy)
            {
                GUI.Label(new Rect(14, 82, width - 136, 24), profiler.Status, heading);
                if (GUI.Button(new Rect(width - 105, 80, 92, 26), "Stop")) profiler.Stop();
                GUI.Label(new Rect(14, 119, width - 28, 55),
                    "Keep playing through the stutter. Close this window to record without the overlay.", wrap);
                return;
            }

            if (profiler.CleanupErrors == 0 && GUI.Button(new Rect(14, 77, 185, 28), $"Record 15 s  ·  {recordKey.Value}"))
                startRecording = true;
            if (profiler.CleanupErrors > 0)
                GUI.Label(new Rect(14, 78, width - 28, 24), "Some timing hooks could not be removed. Restart before recording again.");

            var report = profiler.Report;
            if (!profiler.HasReport || report == null || report.Frames == 0)
            {
                GUI.Label(new Rect(14, 119, width - 28, 73), profiler.HasReport
                    ? profiler.Error ?? "No frames were recorded. Let the recording run while the mission is active."
                    : profiler.Error ??
                    "Start recording once the mission has loaded. The overlay closes while recording. Open it again after 15 seconds to see which measured mods were active in the worst frames.", wrap);
                return;
            }

            if (displayedReport != report)
            {
                displayedReport = report;
                rankedMods = report.Mods.Where(mod => mod.Calls > 0).OrderByDescending(mod => mod.Total).ToArray();
                modPage = 0;
                worstFramesTab = true;
            }

            if (GUI.Button(new Rect(width - 105, 77, 92, 28), "Copy report"))
                GUIUtility.systemCopyBuffer = FormatReport(report);
            GUI.Label(new Rect(14, 115, width - 28, 25),
                $"{report.AverageFps:0.0} FPS avg    ·    P95 {report.FrameP95:0.0} ms    ·    {report.SlowFrames} slow frames    ·    {report.Frames} total", heading);
            GUI.Label(new Rect(14, 143, width - 28, 24),
                profiler.Error ?? $"{profiler.MeasuredHooks}/{profiler.HookCount} installed hooks observed    ·    {profiler.FailedHooks} could not be installed");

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
            var spike = report.Worst[spikeIndex];
            if (GUI.Button(new Rect(14, 215, 44, 24), "<") && spikeIndex > 0) spikeIndex--;
            if (GUI.Button(new Rect(64, 215, 44, 24), ">") && spikeIndex + 1 < report.Worst.Count) spikeIndex++;
            GUI.Label(new Rect(122, 216, width - 140, 25),
                $"Frame {spikeIndex + 1} / {report.Worst.Count}    ·    {spike.Frame:0.0} ms total", heading);
            double outside = Math.Max(0d, spike.Frame - spike.Measured);
            GUI.Label(new Rect(14, 249, width - 28, 25),
                $"Measured mod time: {spike.Measured:0.00} ms    ·    Outside measured hooks: {outside:0.00} ms");

            if (spike.Owners.Length == 0 || spike.Measured < 0.05d)
            {
                GUI.Label(new Rect(14, 288, width - 28, 55),
                    "No meaningful time was measured in the monitored mod code on this frame. The delay is outside the current coverage.", wrap);
                return;
            }
            GUI.Label(new Rect(14, 281, width - 28, 24), "Mod time on this frame", heading);
            for (int index = 0; index < spike.Owners.Length; index++)
            {
                var owner = spike.Owners[index];
                float y = 309 + index * 28;
                GUI.Box(new Rect(14, y, width - 28, 25), GUIContent.none);
                GUI.Label(new Rect(23, y + 1, width - 155, 23), Clip(owner.Name, 65));
                GUI.Label(new Rect(width - 110, y + 1, 90, 23), $"{owner.Milliseconds:0.00} ms");
            }
        }

        private void DrawModRanking(ProfileReport report, float width, float height)
        {
            if (rankedMods.Length == 0)
            {
                GUI.Label(new Rect(14, 225, width - 28, 55), "None of the installed timing hooks ran during this recording.", wrap);
                return;
            }

            float numbers = width - 280;
            GUI.Label(new Rect(18, 219, numbers - 20, 24), "Mod", heading);
            GUI.Label(new Rect(numbers, 219, 92, 24), "Avg ms / frame", heading);
            GUI.Label(new Rect(numbers + 95, 219, 82, 24), "Peak ms", heading);
            GUI.Label(new Rect(numbers + 178, 219, 100, 24), "Slow frame ms*", heading);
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
                GUI.Label(new Rect(numbers + 178, y, 95, 25), mod.SlowTotal.ToString("0.00"));
            }
            float footer = 250 + rows * 27;
            if (GUI.Button(new Rect(14, footer, 44, 23), "<") && modPage > 0) selectedMod = --modPage * rows;
            if (GUI.Button(new Rect(64, footer, 44, 23), ">") && start + rows < rankedMods.Length) selectedMod = ++modPage * rows;
            GUI.Label(new Rect(122, footer, width - 144, 23), "* Total CPU time in frames above the slow-frame threshold.");
            var selectedRow = rankedMods[Mathf.Clamp(selectedMod, 0, rankedMods.Length - 1)];
            GUI.Label(new Rect(14, footer + 29, width - 28, 54),
                $"{selectedRow.Name}  ·  {selectedRow.Calls:N0} calls\nHeaviest measured method: {selectedRow.HeaviestMethod ?? "—"}", wrap);
        }

        private string FormatReport(ProfileReport report)
        {
            var text = new StringBuilder();
            text.AppendLine($"Mod Diagnostics · {report.AverageFps:0.0} FPS average · P95 {report.FrameP95:0.0} ms · {report.SlowFrames}/{report.Frames} slow frames");
            text.AppendLine($"Observed hooks: {profiler.MeasuredHooks}/{profiler.HookCount}. Failed: {profiler.FailedHooks}. Cleanup errors: {profiler.CleanupErrors}.");
            foreach (var spike in report.Worst)
            {
                text.AppendLine($"Frame {spike.Frame:0.00} ms · measured {spike.Measured:0.00} ms · outside hooks {Math.Max(0d, spike.Frame - spike.Measured):0.00} ms");
                foreach (var owner in spike.Owners)
                    text.AppendLine($"  {owner.Name}: {owner.Milliseconds:0.00} ms");
            }
            foreach (var mod in rankedMods)
                text.AppendLine($"{mod.Name}: {mod.Total / report.Frames:0.000} ms/frame, peak {mod.Peak:0.00} ms, slow frames total {mod.SlowTotal:0.00} ms, {mod.Calls} calls, top {mod.HeaviestMethod}");
            return text.ToString();
        }
    }
}
