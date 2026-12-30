using System;
using DD2ProbeContract;
using Newtonsoft.Json.Linq;

namespace DD2CombatProbe
{
    internal static class ProbeFrame
    {
        internal static JObject Stamp(JObject data, string kind, string gameVersion, string fingerprint,
            string stream, string battle, long sequence, long captured, string selected, JObject action)
        {
            var frame = data ?? new JObject();
            frame["version"] = 1;
            frame["plugin_version"] = ProbeVersion.Value;
            frame["game_version"] = gameVersion;
            frame["assembly_sha256"] = fingerprint;
            frame["stream"] = stream;
            frame["battle"] = battle;
            frame["kind"] = kind;
            frame["seq"] = sequence;
            frame["captured_at_ms"] = captured;
            frame["selected_skill"] = selected;
            frame["last_action"] = action?.DeepClone();
            return frame;
        }

        internal static JObject Heartbeat(JObject frame, string selected, long now, JObject risk, long wireSequence)
        {
            var copy = (JObject)frame.DeepClone();
            copy["selected_skill"] = selected;
            copy["wire_seq"] = wireSequence;
            copy["heartbeat_at_ms"] = Math.Max((long)copy["captured_at_ms"], now);
            if (risk != null) copy["coach_risk"] = risk;
            return copy;
        }

        internal static JObject WithAction(JObject frame, JObject action)
        {
            var copy = (JObject)frame.DeepClone();
            copy["last_action"] = action.DeepClone();
            return copy;
        }

        internal static JObject Action(long turn, uint actor, string skill, uint target, string battle,
            long generation, long step, int round, int index) => new JObject
        {
            ["turn_seq"] = turn,
            ["actor"] = actor,
            ["skill"] = skill,
            ["target"] = target,
            ["battle"] = battle,
            ["action_generation"] = generation,
            ["action_step"] = step,
            ["round"] = round,
            ["turn"] = index
        };
    }
}
