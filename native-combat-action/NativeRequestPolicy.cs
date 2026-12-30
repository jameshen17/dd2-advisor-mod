using System;
using System.IO;
using Newtonsoft.Json.Linq;

internal static partial class NativeRequestPolicy
{
    internal static bool SupportsForcedSkill(string skill, int legalCount, uint target, uint actor)
    {
        if (legalCount != 1) return false;
        switch (skill)
        {
            case "repair": case "taproot_tangle_c":
                return target == actor;
            case "harvest_hunger":
            case "failure_ult_abm": case "failure_ult_abm_beast": case "failure_ult_cru": case "failure_ult_dul":
            case "failure_ult_flg": case "failure_ult_gr": case "failure_ult_hel": case "failure_ult_hwm":
            case "failure_ult_jes": case "failure_ult_lep": case "failure_ult_maa": case "failure_ult_occ":
            case "failure_ult_pd": case "failure_ult_run": case "failure_ult_ves":
                return true;
            default:
                return false;
        }
    }
    internal static void RecoverClaims(string folder)
    {
        foreach (var box in new[] { "advisor-context", "advisor-journal" })
        {
            var path = Path.Combine(folder, box + ".processing.json");
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length > 4096) continue;
                var request = JObject.Parse(File.ReadAllText(path));
                Guid id;
                if (CanRead(box, (string)request["operation"]) && Guid.TryParseExact((string)request["id"], "N", out id)
                    && request["expires_at_ms"] != null && (long)request["expires_at_ms"] <
                        (DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalMilliseconds)
                    File.Delete(path);
            }
            catch (Exception) { } // An occupied or unrecognized claim does not block new reads.
        }
    }

    internal const int Protocol = 2;

    internal static bool CanRead(string mailbox, string operation)
    {
        return (mailbox == "advisor-context" && operation == "combat_context")
            || (mailbox == "advisor-journal" && operation == "battle_journal");
    }
}
