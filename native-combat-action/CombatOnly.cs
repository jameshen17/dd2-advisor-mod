using Newtonsoft.Json.Linq;

public sealed partial class NativeCombatAction
{
    public bool AdvisorExclusive { get { return true; } }

    private bool HasSubmissionPermit(bool advisor)
    {
        return advisor && HasAdvisorLease();
    }

    private static bool SceneMatches(JObject request)
    {
        // The advisor identifies a battle by lease, scene, stream and turn.
        return request["expected_state"] == null;
    }
}
