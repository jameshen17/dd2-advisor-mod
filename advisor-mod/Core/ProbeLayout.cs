using System;
using System.Reflection;
using Newtonsoft.Json.Linq;

namespace DD2Advisor
{
    internal sealed class ProbeLayout
    {
        internal readonly FieldInfo Frame, Oversized, Selecting, Actor, Machine, Selected, SelectionTurn;

        internal ProbeLayout(Type type, Type actor, Type machine)
        {
            Frame = Field(type, "currentFrame", typeof(JObject));
            Oversized = Field(type, "oversizedFrame", typeof(JObject));
            Selecting = Field(type, "selecting", typeof(bool));
            Actor = Field(type, "selectionActor", actor);
            Machine = Field(type, "machine", machine);
            Selected = Field(type, "selectedSkill", typeof(string));
            SelectionTurn = Field(type, "selectionTurn", typeof(long));
        }

        private static FieldInfo Field(Type owner, string name, Type fieldType)
        {
            var field = owner.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null || field.FieldType != fieldType)
                throw new MissingFieldException(owner.FullName, name);
            return field;
        }
    }
}
