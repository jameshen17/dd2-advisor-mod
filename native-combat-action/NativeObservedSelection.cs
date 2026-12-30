using System;
using System.Linq;
using Newtonsoft.Json.Linq;

internal sealed class NativeObservedSelection
{
    private readonly JObject capture;
    internal bool Observed { get; private set; }
    internal JObject Submission;
    internal bool Manual { get; private set; }

    internal NativeObservedSelection(JObject capture) { this.capture = capture; }

    internal static NativeObservedSelection Restore(JObject applied, JObject pending)
    {
        var input = applied.Annotation<Tuple<JObject, JObject>>();
        return new NativeObservedSelection(input == null ? null : input.Item1) { Submission = pending };
    }

    // Receipt polling and the probe postfix can see the same execution. Attribute it
    // exactly once while the submission for this original selection is still available.
    internal JObject Observe(JObject applied, out JObject automatic)
    {
        automatic = null;
        if (Observed) return null;
        var result = Match(capture, applied, null);
        if (result == null) return null;
        Observed = true;
        var input = applied.Annotation<Tuple<JObject, JObject>>();
        if (input != null && Match(input.Item1, applied, null) != null)
        {
            if (input.Item2 == null) Manual = true;
            else if (ReferenceEquals(input.Item2, Submission) && MatchesSubmission(Submission, applied))
                automatic = Submission;
        }
        return result;
    }

    internal static JObject Match(JObject captured, JObject action, JObject previous)
    {
        if (captured == null || action == null || JToken.DeepEquals(action, previous)
            || (action["battle"] != null && !SameGeneration(captured, action))
            || (string)captured["kind"] != "state" || captured["battle"] == null
            || (long?)action["turn_seq"] == null || (long?)action["turn_seq"] != (long?)captured["seq"]
            || (uint?)action["actor"] == null || (uint?)action["actor"] != (uint?)captured["actor"]
            || (uint?)action["target"] == null || string.IsNullOrEmpty((string)action["skill"]))
            return null;
        var skill = (string)action["skill"];
        if (skill == "pass" && (uint?)action["target"] == 0 && captured["legal"] is JArray)
        {
            var variants = ((JArray)captured["legal"]).Where(row =>
                (string)row["action"] == "pass" && (bool?)row["forced"] == false &&
                row["targets"] is JArray && ((JArray)row["targets"]).Any(id => (uint?)id == (uint?)action["actor"]))
                .Select(row => (string)row["skill"]).Where(name => !String.IsNullOrEmpty(name)).Distinct().ToArray();
            if (variants.Length == 1) skill = variants[0];
        }
        return new JObject {
            { "type", "observed_selection" }, { "battle", captured["battle"] },
            { "turn_seq", action["turn_seq"] }, { "round", captured["round"] },
            { "actor", action["actor"] }, { "skill", skill }, { "target", action["target"] }
        };
    }

    private static bool SameGeneration(JObject captured, JObject action)
    {
        return String.Equals((string)captured["battle"], (string)action["battle"], StringComparison.Ordinal)
            && (long?)captured["action_generation"] != null
            && (long?)captured["action_generation"] == (long?)action["action_generation"]
            && (long?)captured["action_step"] != null
            && (long?)captured["action_step"] == (long?)action["action_step"];
    }

    internal static bool MatchesSubmission(JObject submitted, JObject action)
    {
        if (submitted == null || action == null || !SameGeneration(submitted, action) ||
            (long?)submitted["turn_seq"] == null || (long?)submitted["turn_seq"] != (long?)action["turn_seq"] ||
            (uint?)submitted["actor"] == null || (uint?)submitted["actor"] != (uint?)action["actor"]) return false;
        var pass = (string)submitted["action"] == "pass";
        var target = (uint?)action["target"];
        var skill = (string)action["skill"];
        return target.HasValue && !String.IsNullOrEmpty(skill) &&
            target == (pass ? 0u : (uint?)submitted["target"]) &&
            (skill == (string)submitted["skill"] || (pass && skill == "pass"));
    }
}
