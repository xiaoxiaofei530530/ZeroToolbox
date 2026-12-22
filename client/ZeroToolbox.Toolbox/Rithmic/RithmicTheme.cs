using System;
using System.Windows;
using System.Windows.Media;

namespace AtasToolbox.Views
{
    /// <summary>Design tokens of the confirmed Rithmic mockup, expressed as WPF brushes.</summary>
    internal static class RithmicTheme
    {
        public static void Apply(ResourceDictionary r, bool dark, string mode)
        {
            bool running = mode == "running";
            bool success = mode == "success";

            Color ink = C(dark ? "#EFF5FD" : "#1B3352");
            Color body = C(dark ? "#B2C4D9" : "#526985");
            Color muted = C(dark ? "#95ABC5" : "#7186A0");
            Color faint = C(dark ? "#7189A5" : "#93A6BC");
            Color accent = C(dark ? "#78C2FF" : "#2378E5");
            S(r, "RThInk", ink); S(r, "RThBody", body); S(r, "RThMuted", muted); S(r, "RThFaint", faint); S(r, "RThAccent", accent);

            if (!dark)
            {
                G(r, "RThPageBg", (0, "#FDFEFF"), (.52, "#F7FBFF"), (1, "#F3F8FE"));
                G(r, "RThGlassBg", (0, "#F2FFFFFF"), (1, "#E3F8FCFF"));
                S(r, "RThGlassBorder", "#DCE8F4");
                S(r, "RThHeadline", "#263E5B");
                S(r, "RThPathIconBg", "#EBF5FF"); S(r, "RThPathIconFg", "#318DEE");
                S(r, "RThLogCountBg", "#EEF3F9"); S(r, "RThLogCountFg", "#7186A0");
                S(r, "RThLogWellBg", "#94EEF5FD"); S(r, "RThLogWellBorder", "#D1D6E5F3");
                S(r, "RThLogTime", "#8FA2B8"); S(r, "RThLogText", "#4B617D");
                S(r, "RThBrowseBg", "#EBF5FF"); S(r, "RThBrowseBorder", "#CDE3FB"); S(r, "RThBrowseFg", "#257DE4");
                S(r, "RThTagBlueBg", "#E7F4FF"); S(r, "RThTagBlueFg", "#237FCC");
                S(r, "RThTagWarmBg", "#FFF2DA"); S(r, "RThTagWarmFg", "#D58324");
                S(r, "RThTagGreenBg", "#E3F6EF"); S(r, "RThTagGreenFg", "#15806E");
                S(r, "RThTagGrayBg", "#EEF3F9"); S(r, "RThTagGrayFg", "#748CA6");
                S(r, "RThTagRedBg", "#FFECE7"); S(r, "RThTagRedFg", "#C85340");
                G(r, "RThRecordBg", (0, "#FBFDFF"), (1, "#F4F9FF"));
                S(r, "RThRecordBorder", "#DEEAF5"); S(r, "RThRecordDivider", "#E5EEF6");
                G(r, "RThEmptyBg", (0, "#F0FFFFFF"), (1, "#EBF5FF"));
                S(r, "RThTrackBg", "#ECF5FF"); S(r, "RThTrackBorder", "#D4E6FB");
                S(r, "RThResetBg", "#FFF0ED"); S(r, "RThResetBorder", "#FFD0C4"); S(r, "RThResetFg", "#C85340");
                S(r, "RThScrimBg", "#551B3352");
                G(r, "RThConfirmOkBg", (0, "#F58B74"), (1, "#DB604D")); S(r, "RThConfirmOkBorder", "#40FFFFFF");
            }
            else
            {
                G(r, "RThPageBg", (0, "#132238"), (.52, "#0E1A2C"), (1, "#0B1524"));
                G(r, "RThGlassBg", (0, "#F016273D"), (1, "#E60F1D30"));
                S(r, "RThGlassBorder", "#8F446791");
                S(r, "RThHeadline", "#E4EEF9");
                S(r, "RThPathIconBg", "#2E2E82ED"); S(r, "RThPathIconFg", "#63BCFF");
                S(r, "RThLogCountBg", "#3D476283"); S(r, "RThLogCountFg", "#95ABC5");
                S(r, "RThLogWellBg", "#6B091423"); S(r, "RThLogWellBorder", "#852D4C70");
                S(r, "RThLogTime", "#7890AB"); S(r, "RThLogText", "#B4C5D9");
                S(r, "RThBrowseBg", "#2B2977DB"); S(r, "RThBrowseBorder", "#5C5DA0F8"); S(r, "RThBrowseFg", "#83CAFF");
                S(r, "RThTagBlueBg", "#332E85EB"); S(r, "RThTagBlueFg", "#84CEFF");
                S(r, "RThTagWarmBg", "#29E8A742"); S(r, "RThTagWarmFg", "#FFCB78");
                S(r, "RThTagGreenBg", "#332BB193"); S(r, "RThTagGreenFg", "#7CE0CF");
                S(r, "RThTagGrayBg", "#3D476283"); S(r, "RThTagGrayFg", "#9EB4CE");
                S(r, "RThTagRedBg", "#33E86656"); S(r, "RThTagRedFg", "#FF9D88");
                G(r, "RThRecordBg", (0, "#D60F1F33"), (1, "#C70C192B"));
                S(r, "RThRecordBorder", "#B8315278"); S(r, "RThRecordDivider", "#873D5B80");
                G(r, "RThEmptyBg", (0, "#C2193658"), (1, "#CC0F2238"));
                S(r, "RThTrackBg", "#172D49"); S(r, "RThTrackBorder", "#2B486D");
                S(r, "RThResetBg", "#29E86656"); S(r, "RThResetBorder", "#66FF937D"); S(r, "RThResetFg", "#FFAD9B");
                S(r, "RThScrimBg", "#8800040B");
                G(r, "RThConfirmOkBg", (0, "#F18A76"), (1, "#D8614F")); S(r, "RThConfirmOkBorder", "#33FFFFFF");
            }

            if (!dark)
            {
                if (running)
                {
                    G(r, "RThRunBg", (0, "#DFF0FF"), (1, "#EDF7FF"), (1, "#F9FDFF"));
                    S(r, "RThRunBorder", "#B9D9F9"); G(r, "RThRunIconBg", (0, "#FFFFFF"), (1, "#DFF1FF"));
                    S(r, "RThRunIconBorder", "#B9DBFA"); S(r, "RThRunIconFg", "#1A7CEA"); S(r, "RThRunValue", "#136FD5");
                    S(r, "RThRunPillBg", "#D4EAFF"); S(r, "RThRunPillFg", "#1268CD"); S(r, "RThRunDot", "#187FE4");
                    S(r, "RThRunRing", "#1A4B9DF7");
                }
                else
                {
                    G(r, "RThRunBg", (0, "#EAF4FF"), (1, "#F3F9FF"), (1, "#FAFCFF"));
                    S(r, "RThRunBorder", "#D4E6FA"); G(r, "RThRunIconBg", (0, "#FFFFFF"), (1, success ? "#E9F8FF" : "#EAF4FF"));
                    S(r, "RThRunIconBorder", "#CFE3FA"); S(r, "RThRunIconFg", "#398FE9"); S(r, "RThRunValue", "#1B3352");
                    S(r, "RThRunPillBg", success ? "#E3F6EF" : "#E5F0FC"); S(r, "RThRunPillFg", success ? "#15806E" : "#397FB9");
                    S(r, "RThRunDot", success ? "#22A88F" : "#5EAFFA"); S(r, "RThRunRing", "#134B9DF7");
                }
                S(r, "RThRunLabel", "#7186A0");
                G(r, "RThTrialBg", (0, "#FFF3DD"), (1, "#FFF9EE"), (1, "#FFFFFF")); S(r, "RThTrialBorder", "#F6E1B9");
                G(r, "RThTrialIconBg", (0, "#FFFFFF"), (1, "#FFF0D4")); S(r, "RThTrialIconBorder", "#F7DCA8");
                S(r, "RThTrialIconFg", "#E9A037"); S(r, "RThTrialValue", "#243B58"); S(r, "RThTrialLabel", "#857565"); S(r, "RThTrialRing", "#17EFA64A");
            }
            else
            {
                if (running)
                {
                    G(r, "RThRunBg", (0, "#183B65"), (1, "#132E50"), (1, "#102139")); S(r, "RThRunBorder", "#3B74A8");
                    G(r, "RThRunIconBg", (0, "#235282"), (1, "#143557")); S(r, "RThRunIconBorder", "#4787BB"); S(r, "RThRunIconFg", "#8BD4FF");
                    S(r, "RThRunValue", "#A6DBFF"); S(r, "RThRunPillBg", "#3D2488EB"); S(r, "RThRunPillFg", "#B4E3FF"); S(r, "RThRunDot", "#8DD5FF"); S(r, "RThRunRing", "#214E95F4");
                }
                else
                {
                    G(r, "RThRunBg", (0, "#142B46"), (1, "#11233B"), (1, "#0F1C30")); S(r, "RThRunBorder", "#294969");
                    G(r, "RThRunIconBg", (0, "#203F61"), (1, "#132A46")); S(r, "RThRunIconBorder", "#2D557D"); S(r, "RThRunIconFg", "#66C2FF");
                    S(r, "RThRunValue", "#EFF5FD"); S(r, "RThRunPillBg", success ? "#332BB193" : "#33237CDE"); S(r, "RThRunPillFg", success ? "#7CE0CF" : "#84CEFF"); S(r, "RThRunDot", success ? "#5BD7C2" : "#66C3FF"); S(r, "RThRunRing", "#184E95F4");
                }
                S(r, "RThRunLabel", "#95ABC5");
                G(r, "RThTrialBg", (0, "#3D3028"), (1, "#2B2930"), (1, "#202531")); S(r, "RThTrialBorder", "#57DFAE67");
                G(r, "RThTrialIconBg", (0, "#44322B"), (1, "#2C2830")); S(r, "RThTrialIconBorder", "#5EEDB86B"); S(r, "RThTrialIconFg", "#FFCB6B");
                S(r, "RThTrialValue", "#F1F4FA"); S(r, "RThTrialLabel", "#C2A78F"); S(r, "RThTrialRing", "#14F5B65E");
            }
        }

        private static Color C(string hex) { return (Color)ColorConverter.ConvertFromString(hex); }
        private static void S(ResourceDictionary r, string key, string hex) { r[key] = Frz(new SolidColorBrush(C(hex))); }
        private static void S(ResourceDictionary r, string key, Color c) { r[key] = Frz(new SolidColorBrush(c)); }
        private static void G(ResourceDictionary r, string key, params (double at, string hex)[] stops)
        {
            LinearGradientBrush b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            foreach (var s in stops) b.GradientStops.Add(new GradientStop(C(s.hex), s.at));
            r[key] = Frz(b);
        }
        private static T Frz<T>(T f) where T : Freezable { if (f.CanFreeze) f.Freeze(); return f; }
    }
}
