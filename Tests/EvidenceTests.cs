using System;
using ModDiagnostics;

internal static class EvidenceTests
{
    private const string VwsModule = "6a72bb3b40404b0aa7e9e581d5d9c1bc";

    private static void Main()
    {
        var vws = Classify("NuclearOption-VWS", "  at NuclearOptionVWS.Plugin.ObserveUnitBearingFromMapIcon (Unit unit, System.Boolean IsLocked) [0x00040] in <" + VwsModule + ">:0");
        Check(vws.Confidence == Confidence.ModFrame && vws.Attribution.Contains("NuclearOption-VWS 1.3.5"), "VWS stack identifies its assembly");

        var reporter = Classify("Blueprinter", "  at System.IO.FileStream.Read (System.Byte[] buffer)");
        Check(reporter.Confidence == Confidence.Reporter && reporter.Attribution == "Reported by Blueprinter 2.1.2", "logger identifies reporter only");
        Check(Evidence.BundleName("Could not load \"F:\\mods\\AGR75Sledgepin.nobp\"") == "AGR75Sledgepin.nobp", "bundle name stays available as evidence");

        var ship = Classify("Unity", "  at ShipPart.ApplyDamage (System.Single netBlastDamage)\n"
            + "  at (wrapper dynamic-method) UnitPart.DMD<UnitPart::TakeDamage>(UnitPart,single)\n"
            + "  at Shockwave.Update ()");
        Check(ship.Confidence == Confidence.PatchCandidates
            && ship.Attribution.Contains("Harmony candidates")
            && ship.Attribution.Contains("Trainer") && ship.Attribution.Contains("Hydra"),
            "wrapped damage stack lists candidates instead of accusing one");

        var unityFrame = Classify("Unity", "UnityEngine.DebugLogHandler:Internal_LogException()\nExample.Capture:Run()");
        Check(unityFrame.Confidence == Confidence.ModFrame && unityFrame.Attribution.StartsWith("Top mod frame"), "Unity colon frame syntax");
        var clientEffects = Classify("Unity", "KropClientEffects.AudioFilters.Tick () (at <b7757df7a606482ea848c2bed952e416>:0)\nKropClientEffects.RuntimeDriver.LateUpdate () (at <b7757df7a606482ea848c2bed952e416>:0)");
        Check(clientEffects.Confidence == Confidence.ModFrame && clientEffects.Attribution.Contains("Client Effects"),
            "Unity exception frames without an at prefix resolve their assembly");

        var reflection = Classify("HarmonyX", "AccessTools.Field: Could not find field for type Ship and name lastDamagedBy");
        Check(reflection.Confidence == Confidence.Unknown, "reflection warning lacks evidence of the calling mod");

        var mesh = Classify("Unity", "CollisionMeshData couldn't be created. Mesh name \"Aryx_PropAttacker1_Propdisc2\"");
        Check(mesh.Confidence == Confidence.Unknown, "a mesh name is not a mod stack");
        TestProfile();
        Console.WriteLine("PASS: log attribution, frame percentiles, per-spike rankings and nested timing");
    }

    private static void TestProfile()
    {
        var report = new ProfileReport(new[] { "Overall load", "Spike only" });
        for (int i = 0; i < 19; i++) report.AddFrame(10d, new[] { 3d, 0d });
        report.AddFrame(120d, new[] { 2d, 30d }, new[] { "Update", "Tick" }, new[] { 1d, 24d });
        report.SkipFrame();
        report.Finish();
        Check(report.Frames == 20 && report.SkippedFrames == 1 && report.Elapsed == 310d
            && report.SlowFrames == 1 && report.FrameP95 == 10d, "frame totals and p95 exclude skipped frames");
        Check(report.Mods[0].Total == 59d && report.Mods[1].SlowTotal == 30d, "average and spike owners can differ");
        Check(report.Worst.Count == 8 && report.Worst[0].Owners[0].Name == "Spike only"
            && report.Worst[0].Measured == 32d, "worst frame keeps its direct contributors");
        Check(report.FrameMedian == 10d && report.FrameP99 == 120d && report.Worst[0].Outside == 88d,
            "tail frame time and unattributed time");
        Check(report.Worst[0].Owners[0].Method == "Tick" && report.Worst[0].Owners[0].MethodMilliseconds == 24d,
            "the method comes from the selected frame");
        Check(report.ExcessOnSlowFrames(report.Mods[0]) == -1d && report.ExcessOnSlowFrames(report.Mods[1]) == 30d,
            "steady load and spike growth are distinct");
        Check(ProfileReport.ExclusiveTicks(50, 15) == 35 && ProfileReport.ExclusiveTicks(10, 20) == 0, "nested time is deducted");
        report.Mods[0].AddMethod("First", 3, 9d);
        report.Mods[0].AddMethod("Heaviest", 2, 12d);
        report.Mods[0].AddMethod("Third", 4, 10d);
        Check(report.Mods[0].Calls == 9 && report.Mods[0].HeaviestMethod == "Heaviest", "method totals and call counts");
    }

    private static Finding Classify(string source, string stack)
    {
        return Evidence.Attribute(source, stack,
            (method, id) => id == VwsModule ? "NuclearOption-VWS 1.3.5" : method == "Example.Capture:Run" ? "Example"
                : id == "b7757df7a606482ea848c2bed952e416" ? "Client Effects" : null,
            logger => logger == "Blueprinter" ? "Blueprinter 2.1.2" : null,
            method => method.Contains("DMD<UnitPart::TakeDamage>") ? new[] { "Trainer", "Hydra" } : Array.Empty<string>());
    }

    private static void Check(bool condition, string scenario)
    {
        if (!condition) throw new InvalidOperationException(scenario);
    }
}
