using System;

namespace DD2Advisor
{
    internal static partial class UiStyle
    {
        internal const int ReferenceWidth = 1920, ReferenceHeight = 1080;
        internal const int Margin = 28, LeftTop = 124, RightTop = 140, Bottom = 10;
        internal const int Card = 460, Gap = 8, Strip = 1340;
        internal const int SettingsWidth = 660, SettingsHeight = 564;
        internal const string Version = DD2ProbeContract.ProbeVersion.Value;
        internal const int MarkLayer = 28000, PanelLayer = 28001, SettingsLayer = 28002;
        internal const int MainText = 20, ReasonText = 15, Body = 14, Title = 13, Small = 12;
        internal const int WaitMs = 150, DisconnectMs = 1000, ClosedMs = 2500, FadeMs = 120;
        internal const int AvoidMs = 200, SaveDelay = 250, SavedMs = 2000;
        internal static readonly uint[] Normal = {
            0xe60b0a0c, 0xff7a6236, 0xffd9a94a, 0xffece3cf, 0xffaaa08c,
            0xff93c47d, 0xffe6ae45, 0xffe8705a, 0xff7fa3dc
        };
        internal static readonly uint[] Contrast = {
            0xf7000000, 0xffffd669, 0xffffd669, 0xffffffff, 0xffdcd5c6,
            0xffa9f08a, 0xffffcb52, 0xffff9583, 0xffa9c8ff
        };
    }

    internal enum Ink { Background, Border, Gold, Cream, Muted, Good, Mid, Bad, Blue }
}
