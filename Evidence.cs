using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace ModDiagnostics
{
    internal enum Confidence { Unknown, PatchCandidates, Reporter, ModFrame }

    internal sealed class Finding
    {
        internal readonly Confidence Confidence;
        internal readonly string Attribution;

        internal Finding(Confidence confidence, string attribution)
        {
            Confidence = confidence;
            Attribution = attribution;
        }
    }

    internal static class Evidence
    {
        private static readonly Regex Frame = new Regex(
            @"^[ \t]*(?:(?:at\s+(?:\(wrapper dynamic-method\)\s+)?(?<method>[^\s(]+))|(?<method>[\w.+'<>`]+:[\w<>`]+)(?=\()|(?<method>[\w.+'<>`/]+\.[\w<>`]+)(?=\s*\([^\r\n]*\)\s+\((?:at|in) ))(?<rest>[^\r\n]*)$",
            RegexOptions.Multiline | RegexOptions.CultureInvariant);
        private static readonly Regex Module = new Regex(@"<(?<id>[a-fA-F0-9]{32})>", RegexOptions.CultureInvariant);
        private static readonly Regex Bundle = new Regex(@"[^\\/""'\r\n]+\.nobp\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static string FirstLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "(empty log entry)";
            int end = text.IndexOf('\n');
            return text.Substring(0, Math.Min(240, end < 0 ? text.Length : end)).Trim();
        }

        internal static string BundleName(string message)
        {
            Match match = Bundle.Match(message);
            if (!match.Success) return null;
            string name = match.Value.Trim();
            return name.Length <= 150 ? name : null;
        }

        internal static Finding Attribute(string source, string stack,
            Func<string, string, string> ownerOfFrame,
            Func<string, string> ownerOfLogger,
            Func<string, IEnumerable<string>> ownersOfPatchedFrame)
        {
            var candidates = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            string reporter = ownerOfLogger(source);
            int frameIndex = 0;
            foreach (Match match in Frame.Matches(stack))
            {
                string method = match.Groups["method"].Value;
                if (method.StartsWith("UnityEngine.Debug", StringComparison.Ordinal)
                    || method.StartsWith("UnityEngine.Logger", StringComparison.Ordinal)) continue;

                string module = Module.Match(match.Groups["rest"].Value).Groups["id"].Value;
                // A generated wrapper belongs to Harmony. Its name describes the original method.
                string owner = method.Contains("DMD<") ? null : ownerOfFrame(method, module);
                if (owner != null)
                {
                    string relation = frameIndex == 0 ? "Top mod frame" : "Mod frame deeper in stack";
                    return new Finding(Confidence.ModFrame, relation + " · " + owner + " · " + method
                        + (reporter != null && reporter != owner ? "\nReported by " + reporter : ""));
                }

                if (frameIndex++ < 6)
                    foreach (string candidate in ownersOfPatchedFrame(method))
                        candidates.Add(candidate);
            }

            string patches = candidates.Count == 0 ? null : "Harmony candidates on stack · "
                + string.Join(", ", candidates.Take(8)) + (candidates.Count > 8 ? $" (+{candidates.Count - 8})" : "");
            if (reporter != null)
                return new Finding(Confidence.Reporter, "Reported by " + reporter + (patches == null ? "" : "\n" + patches));
            if (patches != null)
                return new Finding(Confidence.PatchCandidates, patches);
            return new Finding(Confidence.Unknown, "Owner unknown");
        }
    }
}
