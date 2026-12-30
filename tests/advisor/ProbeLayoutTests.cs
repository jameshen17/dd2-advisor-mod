using System;
using System.Reflection;
using Newtonsoft.Json.Linq;

namespace DD2Advisor
{
    internal static partial class Tests
    {
        private sealed class OldProbe { }
        private sealed class FakeActor { }
        private sealed class FakeMachine { }

        private sealed class CurrentProbe
        {
#pragma warning disable 0169
            private JObject currentFrame, oversizedFrame;
            private bool selecting;
            private FakeActor selectionActor;
            private FakeMachine machine;
            private string selectedSkill;
            private long selectionTurn;
#pragma warning restore 0169
        }

        static partial void AdditionalTests(string fixtures)
        {
            var binding = new ProbeLayout(typeof(CurrentProbe), typeof(FakeActor), typeof(FakeMachine));
            Check(binding.Frame.FieldType == typeof(JObject) && binding.SelectionTurn.FieldType == typeof(long),
                "expected installed probe layout");
            bool oldRejected = false;
            try { new ProbeLayout(typeof(OldProbe), typeof(FakeActor), typeof(FakeMachine)); }
            catch (MissingFieldException) { oldRejected = true; }
            Check(oldRejected, "old layout");
            LaterTests(fixtures);
        }

        static partial void LaterTests(string fixtures);
    }
}
