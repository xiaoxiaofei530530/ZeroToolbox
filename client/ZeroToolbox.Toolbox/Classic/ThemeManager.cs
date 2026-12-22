using System;
using System.Windows;
using System.Windows.Media;

namespace AtasToolbox.Classic
{
    /// <summary>
    /// 晴空桌面 · 浮岛 Bento 调色板。几何与字体始终由 MainWindow.xaml 决定；
    /// 本类只更新颜色、渐变与状态语义，不改动任何尺寸、位置或文案。
    /// </summary>
    public static class ThemeManager
    {
        private static SolidColorBrush S(string hex)
        {
            SolidColorBrush brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }

        private static LinearGradientBrush G(double x1, double y1, double x2, double y2, params (double Stop, string Hex)[] entries)
        {
            LinearGradientBrush brush = new LinearGradientBrush { StartPoint = new Point(x1, y1), EndPoint = new Point(x2, y2) };
            foreach ((double Stop, string Hex) entry in entries)
                brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(entry.Hex), entry.Stop));
            brush.Freeze();
            return brush;
        }

        private static void P(ResourceDictionary r, string key, Brush value) { r[key] = value; }

        public static void Apply(ResourceDictionary r, bool dark, RuntimePhase run, PathPhase path, LoginPhase login)
        {
            ApplyBase(r, dark);
            ApplyPath(r, dark, path);
            ApplyRun(r, dark, run);
            ApplyLogin(r, dark, login);
            ApplyModal(r, dark);
        }

        private static void ApplyBase(ResourceDictionary r, bool dark)
        {
            string ink = dark ? "#EFF5FD" : "#1B3352";
            string body = dark ? "#B2C4D9" : "#526985";
            string muted = dark ? "#95ABC5" : "#7186A0";
            string faint = dark ? "#7189A5" : "#93A6BC";
            string accent = dark ? "#78C2FF" : "#2378E5";
            P(r, "WindowShadowColor", S(dark ? "#00040B" : "#315C92"));
            P(r, "WindowBgBrush", dark
                ? G(0, 0, 1, 1, (0, "#132238"), (.52, "#0E1A2C"), (1, "#0B1524"))
                : G(0, 0, 1, 1, (0, "#FDFEFF"), (.52, "#F7FBFF"), (1, "#F3F8FE")));
            P(r, "WindowBorderBrush", S(dark ? "#AD4D6F99" : "#DBBDD2E9"));
            P(r, "InkFg", S(ink));
            P(r, "BodyFg", S(body));
            P(r, "MutedFg", S(muted));
            P(r, "FaintFg", S(faint));
            P(r, "AccentFg", S(accent));
            P(r, "SoftLineBrush", S(dark ? "#8F3B577A" : "#FFEAF1F8"));
            P(r, "StrongLineBrush", S(dark ? "#B85377A4" : "#FFD3E1F0"));

            // 标题栏：晴空桌面同一品牌标识，默认浅色只移动主题指示片。
            P(r, "TitleBarBg", S(dark ? "#BD0C1727" : "#B8FFFFFF"));
            P(r, "TitleBarBorder", S(dark ? "#BD374F77" : "#D9D6E3F3"));
            P(r, "TitleNameFg", S(ink));
            P(r, "TitleSep", S(dark ? "#B85377A4" : "#FFD3E1F0"));
            P(r, "TitleEnFg", S(faint));
            P(r, "BrandTileBg", G(0, 0, 1, 1, (0, "#57ABFF"), (.48, "#2A8AF5"), (1, "#1C75E8")));
            P(r, "BrandInk", S("#FFFFFF"));
            P(r, "BrandInner", S("#2C8AF2"));
            P(r, "BrandSun", S("#FFE2A4"));
            P(r, "ThemeTrackBg", S(dark ? "#FF172D49" : "#FFECF5FF"));
            P(r, "ThemeTrackBorder", S(dark ? "#FF2B486D" : "#FFD4E6FB"));
            P(r, "ThemeThumbBg", dark ? G(0, 1, 1, 0, (0, "#2C557D"), (1, "#1D3C5E")) : (Brush)S("#FFFFFFFF"));
            P(r, "ThemeThumbBorder", S(dark ? "#473E84B0" : "#85D0DEEA"));
            P(r, "ThemeLightFg", S(dark ? "#7289A4" : "#2683EC"));
            P(r, "ThemeSunFg", S(dark ? "#D7A26C" : "#F5A431"));
            P(r, "ThemeDarkFg", S(dark ? "#E4F2FF" : "#8598AE"));
            P(r, "ThemeMoonFg", S(dark ? "#7CCBFF" : "#8598AE"));
            P(r, "VersionBg", S(dark ? "#FF172D49" : "#FFECF5FF"));
            P(r, "VersionBorder", S(dark ? "#FF2B486D" : "#FFD4E6FB"));
            P(r, "VersionFg", S(accent));
            P(r, "VersionDot", S(dark ? "#66C3FF" : "#54AEFF"));
            P(r, "TitleControlFg", S(dark ? "#8FA6C2" : "#788DA6"));
            P(r, "TitleControlHoverBg", S(dark ? "#262D465F" : "#FFEAF2FB"));
            P(r, "TitleCloseBg", S(dark ? "#26E86656" : "#FFFFF0ED"));
            P(r, "TitleCloseFg", S(dark ? "#FF9280" : "#E96E59"));
            P(r, "TitleCloseHoverBg", S(dark ? "#40F47F6B" : "#FFFFE3DC"));

            // 大启动岛：延续方案 2 的天空蓝渐变与底部托边。
            P(r, "HeroBgBrush", dark
                ? G(0, 0, 1, 1, (0, "#3DA5FF"), (.49, "#2185F1"), (1, "#1564D0"))
                : G(0, 0, 1, 1, (0, "#48A9FF"), (.49, "#248BF4"), (1, "#156CD9")));
            P(r, "HeroBorderBrush", S(dark ? "#38D6ECFF" : "#36FFFFFF"));
            P(r, "HeroLipBrush", S(dark ? "#FF104D9F" : "#FF1763C7"));
            P(r, "HeroTitleFg", S(dark ? "#F8FBFF" : "#FFFFFF"));
            P(r, "HeroBodyFg", S(dark ? "#F5F0F7FF" : "#F5FFFFFF"));
            P(r, "HeroHintFg", S(dark ? "#CCEEF7FF" : "#C4EDF7FF"));
            P(r, "HeroKickerFg", S("#C2F0F8FF"));
            P(r, "HeroDotBase", S("#FFE6A2"));
            P(r, "HeroEmblemBg", G(0, 0, 1, 1, (0, "#48FFFFFF"), (1, "#1BFFFFFF")));
            P(r, "HeroEmblemBorder", S("#57FFFFFF"));
            P(r, "HeroOrbitStroke", S("#20FFFFFF"));
            P(r, "HeroOrbitSoftStroke", S("#16FFFFFF"));
            P(r, "HeroCloudFill", S("#11FFFFFF"));

            // 回滚与提醒：柔珊瑚 + 暖琥珀，暗色去饱和而不霓虹。
            P(r, "RollbackBgBrush", dark
                ? G(0, 0, 1, 1, (0, "#362932"), (.60, "#282731"), (1, "#202632"))
                : G(0, 0, 1, 1, (0, "#FFF7F3"), (.60, "#FFF1EC"), (1, "#FFF8F5")));
            P(r, "RollbackBorderBrush", S(dark ? "#ADFF937D" : "#FFFFB6A5"));
            P(r, "RollbackLipBrush", S(dark ? "#9C6F3E3D" : "#FFFADFD6"));
            P(r, "RollbackFg", S(dark ? "#FF9D88" : "#E85E48"));
            P(r, "RollbackHintFg", S(dark ? "#D59080" : "#C97866"));
            P(r, "RollbackIconBg", dark
                ? G(0, 0, 1, 1, (0, "#47363A"), (1, "#2F2D38"))
                : G(0, 0, 1, 1, (0, "#FFFFFF"), (1, "#FFE9E1")));
            P(r, "RollbackIconBorder", S(dark ? "#4CFFAC94" : "#FFFFD3C5"));
            P(r, "RollbackIconFg", S(dark ? "#FFA08B" : "#F57A65"));
            P(r, "RollbackRingStroke", S(dark ? "#16FF9D88" : "#12FF9D84"));

            P(r, "WarnBgBrush", dark
                ? G(0, 0, 1, 1, (0, "#322921"), (.58, "#29282A"), (1, "#1F2631"))
                : G(0, 0, 1, 1, (0, "#FFF5DF"), (.58, "#FFFAEC"), (1, "#FFFDF6")));
            P(r, "WarnBorderBrush", S(dark ? "#5CE9B166" : "#FFF4DBAA"));
            P(r, "NoticeStrongFg", S(dark ? "#FFB866" : "#CF7319"));
            P(r, "NoticeBodyFg", S(dark ? "#CDBBA4" : "#937650"));
            P(r, "NoticeMutedFg", S(dark ? "#B49A7D" : "#AD8B55"));
            P(r, "WarnIconBg", dark
                ? G(0, 0, 1, 1, (0, "#403023"), (1, "#2B272A"))
                : G(0, 0, 1, 1, (0, "#FFF5DF"), (1, "#FFEBC5")));
            P(r, "WarnIconBorder", S(dark ? "#5CF0B166" : "#FFF6D79B"));
            P(r, "WarnIconFg", S(dark ? "#FFBD65" : "#E2982C"));
            P(r, "WarnRingStroke", S(dark ? "#14FFCB75" : "#13FFCB75"));

            // 白玻璃与凹入路径栏。
            P(r, "GlassBgBrush", dark
                ? G(0, 0, 1, 1, (0, "#F2172941"), (1, "#E80F1E32"))
                : G(0, 0, 1, 1, (0, "#F5FFFFFF"), (1, "#E6F7FBFF")));
            P(r, "GlassBorderBrush", S(dark ? "#944C6E97" : "#FFD7E5F4"));
            P(r, "PathIconBg", S(dark ? "#2E2E82ED" : "#FFEBF5FF"));
            P(r, "PathIconFg", S(dark ? "#63BCFF" : "#318DEE"));
            P(r, "PathFieldBg", S(dark ? "#FF0E1E32" : "#FFF8FBFF"));
            P(r, "PathFieldBorder", S(dark ? "#FF2A4768" : "#FFD6E4F3"));
            P(r, "PathFieldIcon", S(dark ? "#6DBBFF" : "#2C83EC"));
            P(r, "PathValueFg", S(dark ? "#D9E8F8" : "#263F5D"));
            P(r, "PathPlaceholderFg", S(dark ? "#95ABC5" : "#7186A0"));
            P(r, "PathEditBg", S(dark ? "#A612263E" : "#B3FFFFFF"));
            P(r, "PathEditBorder", S(dark ? "#FF315275" : "#FFD6E3F1"));
            P(r, "PathEditFg", S(dark ? "#A7C1DF" : "#526F90"));
            P(r, "PathEditHoverBg", S(dark ? "#FF1A3655" : "#FFFFFFFF"));
            P(r, "PathBrowseBg", S(dark ? "#2B2977DB" : "#FFEBF5FF"));
            P(r, "PathBrowseBorder", S(dark ? "#545DA0F8" : "#FFCDE3FB"));
            P(r, "PathBrowseFg", S(dark ? "#83CAFF" : "#257DE4"));
            P(r, "PathBrowseHoverBg", S(dark ? "#402F8DEE" : "#FFE0F0FF"));
            P(r, "SwitchTrackBg", dark
                ? G(0, 0, 1, 1, (0, "#47A7FF"), (1, "#2385EF"))
                : G(0, 0, 1, 1, (0, "#43A2FF"), (1, "#1D7DEA")));
            P(r, "SwitchTrackOffBg", S(dark ? "#FF31465F" : "#FFD6E2EF"));
            P(r, "SwitchTrackBorder", S(dark ? "#663D6A99" : "#40FFFFFF"));
            P(r, "SwitchKnobBg", S(dark ? "#FFF7FCFF" : "#FFFFFFFF"));
            P(r, "SwitchDot", S(dark ? "#66C3FF" : "#3D9AFA"));

            // 最近动态：玻璃底、语义色胶囊、等宽时间列。
            P(r, "LogBgBrush", dark
                ? G(0, 0, 1, 1, (0, "#F015263B"), (1, "#E60F1D2F"))
                : G(0, 0, 1, 1, (0, "#EBFFFFFF"), (1, "#E0F7FBFF")));
            P(r, "LogBorderBrush", S(dark ? "#8F446791" : "#FFDCE8F4"));
            P(r, "LogHeadlineFg", S(dark ? "#E4EEF9" : "#263E5B"));
            P(r, "LogDividerBrush", S(dark ? "#A63D5B80" : "#FFE5EEF6"));
            P(r, "LogRowFg", S(dark ? "#B4C5D9" : "#4B617D"));
            P(r, "LogTimeFg", S(dark ? "#7890AB" : "#8FA2B8"));
            P(r, "LogWaitFg", S(dark ? "#7890AB" : "#8FA2B8"));
            P(r, "LogCountBg", S(dark ? "#3D476283" : "#FFEEF3F9"));
            P(r, "LogCountFg", S(muted));
            P(r, "LogRuleDecor", S(dark ? "#115499EF" : "#0C5499EF"));
            P(r, "TagReadyBg", S(dark ? "#3D476283" : "#FFEEF3F9"));
            P(r, "TagReadyFg", S(dark ? "#9EB4CE" : "#748CA6"));
            P(r, "TagNoteBg", S(dark ? "#29E8A742" : "#FFFFF2DA"));
            P(r, "TagNoteFg", S(dark ? "#FFCB78" : "#D58324"));
            P(r, "TagStartBg", S(dark ? "#332E85EB" : "#FFE7F4FF"));
            P(r, "TagStartFg", S(dark ? "#6FC3FF" : "#237FCC"));
            P(r, "TagSuccessBg", S(dark ? "#332BB193" : "#FFE3F6EF"));
            P(r, "TagSuccessFg", S(dark ? "#7CE0CF" : "#15806E"));
            P(r, "TagErrorBg", S(dark ? "#33E86656" : "#FFFFECE7"));
            P(r, "TagErrorFg", S(dark ? "#FF9D88" : "#C85340"));
            P(r, "TagRollbackBg", S(dark ? "#26F09D78" : "#FFFFF0E8"));
            P(r, "TagRollbackFg", S(dark ? "#FFB193" : "#BD6745"));
        }

        private static void ApplyPath(ResourceDictionary r, bool dark, PathPhase phase)
        {
            string bg, border, fg;
            switch (phase)
            {
                case PathPhase.AutoSuccess:
                    bg = dark ? "#FF172D49" : "#FFECF5FF";
                    border = dark ? "#FF2B486D" : "#FFD4E6FB";
                    fg = dark ? "#78C2FF" : "#2378E5";
                    break;
                case PathPhase.AutoFailed:
                case PathPhase.ManualInvalid:
                    bg = dark ? "#33E86656" : "#FFFFF0ED";
                    border = dark ? "#80FF937D" : "#FFFFD0C4";
                    fg = dark ? "#FFA391" : "#C95440";
                    break;
                case PathPhase.ManualSpecified:
                    bg = dark ? "#33E8A742" : "#FFFFF4DD";
                    border = dark ? "#66F0B65E" : "#FFF6D89D";
                    fg = dark ? "#FFD17F" : "#AD6E17";
                    break;
                default:
                    bg = dark ? "#3D476283" : "#FFEEF3F9";
                    border = dark ? "#FF315275" : "#FFD6E3F1";
                    fg = dark ? "#A7C1DF" : "#526F90";
                    break;
            }
            P(r, "PathBadgeBg", S(bg));
            P(r, "PathBadgeBorder", S(border));
            P(r, "PathBadgeFg", S(fg));
            // Status is carried by both a distinct glyph/label and a restrained field edge cue.
            string fieldBorder;
            switch (phase)
            {
                case PathPhase.AutoSuccess: fieldBorder = dark ? "#FF315A85" : "#FFC6DDFA"; break;
                case PathPhase.AutoFailed:
                case PathPhase.ManualInvalid: fieldBorder = dark ? "#B8F28D7D" : "#FFF2B7AA"; break;
                case PathPhase.ManualSpecified: fieldBorder = dark ? "#8CD7A456" : "#FFE9C784"; break;
                default: fieldBorder = dark ? "#FF2A4768" : "#FFD6E4F3"; break;
            }
            P(r, "PathFieldBorder", S(fieldBorder));
        }

        private static void ApplyRun(ResourceDictionary r, bool dark, RuntimePhase phase)
        {
            string bg0, bg1, bg2, border, icon0, icon1, iconBorder, iconFg, value, pillBg, pillFg, dot;
            switch (phase)
            {
                case RuntimePhase.Starting:
                    bg0 = dark ? "#183B65" : "#DFF0FF"; bg1 = dark ? "#132E50" : "#EDF7FF"; bg2 = dark ? "#102139" : "#F9FDFF";
                    border = dark ? "#3B74A8" : "#B9D9F9";
                    icon0 = dark ? "#235282" : "#FFFFFF"; icon1 = dark ? "#143557" : "#DFF1FF";
                    iconBorder = dark ? "#4787BB" : "#B9DBFA"; iconFg = dark ? "#8BD4FF" : "#1A7CEA";
                    value = dark ? "#A6DBFF" : "#136FD5";
                    pillBg = dark ? "#3D2488EB" : "#FFD4EAFF"; pillFg = dark ? "#B4E3FF" : "#1268CD"; dot = dark ? "#8DD5FF" : "#187FE4";
                    break;
                case RuntimePhase.Success:
                    bg0 = dark ? "#173457" : "#E7F3FF"; bg1 = dark ? "#132A46" : "#F0F8FF"; bg2 = dark ? "#102137" : "#FFFFFF";
                    border = dark ? "#FF2C5077" : "#FFCFE3FB";
                    icon0 = dark ? "#1F456A" : "#FFFFFF"; icon1 = dark ? "#153251" : "#E7F4FF";
                    iconBorder = dark ? "#3B6B98" : "#C7E3FC"; iconFg = dark ? "#70CBFF" : "#2388F2";
                    value = dark ? "#EFF5FD" : "#1B3352";
                    pillBg = dark ? "#382E85E8" : "#FFE4F1FF"; pillFg = dark ? "#84CEFF" : "#247BDD"; dot = dark ? "#66C3FF" : "#3D9AFA";
                    break;
                case RuntimePhase.WaitingLogin:
                    // The application is up, but nobody has completed a manual login yet.
                    // Keep the calm sky-blue "available" palette rather than green success.
                    bg0 = dark ? "#142B46" : "#EAF4FF"; bg1 = dark ? "#11233B" : "#F3F9FF"; bg2 = dark ? "#0F1C30" : "#FAFCFF";
                    border = dark ? "#FF294969" : "#FFD4E6FA";
                    icon0 = dark ? "#203F61" : "#FFFFFF"; icon1 = dark ? "#132A46" : "#EAF4FF";
                    iconBorder = dark ? "#FF2D557D" : "#FFCFE3FA"; iconFg = dark ? "#66C2FF" : "#398FE9";
                    value = dark ? "#EFF5FD" : "#1B3352";
                    pillBg = dark ? "#33237CDE" : "#FFE5F0FC"; pillFg = dark ? "#84CEFF" : "#397FB9"; dot = dark ? "#66C3FF" : "#5EAFFA";
                    break;
                case RuntimePhase.Failed:
                    bg0 = dark ? "#3B2D32" : "#FFF0EC"; bg1 = dark ? "#302932" : "#FFF7F3"; bg2 = dark ? "#242731" : "#FFFFFF";
                    border = dark ? "#FF935F58" : "#FFF6BBAF";
                    icon0 = dark ? "#4A3540" : "#FFFFFF"; icon1 = dark ? "#35282E" : "#FFE4DC";
                    iconBorder = dark ? "#9CFF9D88" : "#FFD3C4"; iconFg = dark ? "#FFA08B" : "#D55D49";
                    value = dark ? "#FFAD9B" : "#BD4D3C";
                    pillBg = dark ? "#33E86656" : "#FFFFE1D9"; pillFg = dark ? "#FFAD9B" : "#B94A39"; dot = dark ? "#FF9D88" : "#DD624F";
                    break;
                default:
                    bg0 = dark ? "#142B46" : "#EAF4FF"; bg1 = dark ? "#11233B" : "#F3F9FF"; bg2 = dark ? "#0F1C30" : "#FAFCFF";
                    border = dark ? "#FF294969" : "#FFD4E6FA";
                    icon0 = dark ? "#203F61" : "#FFFFFF"; icon1 = dark ? "#132A46" : "#EAF4FF";
                    iconBorder = dark ? "#FF2D557D" : "#FFCFE3FA"; iconFg = dark ? "#66C2FF" : "#398FE9";
                    value = dark ? "#EFF5FD" : "#1B3352";
                    pillBg = dark ? "#33237CDE" : "#FFE5F0FC"; pillFg = dark ? "#84CEFF" : "#397FB9"; dot = dark ? "#66C3FF" : "#5EAFFA";
                    break;
            }
            P(r, "RunIslandBg", G(0, 0, 1, 1, (0, bg0), (.55, bg1), (1, bg2)));
            P(r, "RunIslandBorder", S(border));
            P(r, "RunIconBg", G(0, 0, 1, 1, (0, icon0), (1, icon1)));
            P(r, "RunIconBorder", S(iconBorder));
            P(r, "RunIconFg", S(iconFg));
            P(r, "RunValueFg", S(value));
            P(r, "RunPillBg", S(pillBg));
            P(r, "RunPillFg", S(pillFg));
            P(r, "RunPillDotBg", S(dot));
            P(r, "RunRingStroke", S(phase == RuntimePhase.Failed ? (dark ? "#18FF937D" : "#12E38A73") : (dark ? "#154E95F4" : "#144B9DF7")));
            P(r, "RunLabelFg", S(dark ? "#95ABC5" : "#7186A0"));
        }

        private static void ApplyLogin(ResourceDictionary r, bool dark, LoginPhase phase)
        {
            string bg0, bg1, bg2, border, icon0, icon1, iconBorder, iconFg, value;
            if (phase == LoginPhase.WaitingUser || phase == LoginPhase.Authenticating || phase == LoginPhase.Authenticated)
            {
                bg0 = dark ? "#46331F" : "#FFEBC8"; bg1 = dark ? "#332B2A" : "#FFF5DE"; bg2 = dark ? "#24242F" : "#FFFFFF";
                border = dark ? "#A3F1B45A" : "#FFEFC477";
                icon0 = dark ? "#5A422A" : "#FFFFFF"; icon1 = dark ? "#382D26" : "#FFE4AF";
                iconBorder = dark ? "#A3FFD28A" : "#FFF2BD68"; iconFg = dark ? "#FFE0A6" : "#D98214";
                value = dark ? "#FFF1D2" : "#744309";
            }
            else
            {
                bg0 = dark ? "#3D3028" : "#FFF3DD"; bg1 = dark ? "#2B2930" : "#FFF9EE"; bg2 = dark ? "#202531" : "#FFFFFF";
                border = dark ? "#57DFAE67" : "#FFF6E1B9";
                icon0 = dark ? "#44322B" : "#FFFFFF"; icon1 = dark ? "#2C2830" : "#FFF0D4";
                iconBorder = dark ? "#5EEDB86B" : "#FFF7DCA8"; iconFg = dark ? "#FFCB6B" : "#E9A037";
                value = dark ? "#F1F4FA" : "#243B58";
            }
            P(r, "LoginIslandBg", G(0, 0, 1, 1, (0, bg0), (.55, bg1), (1, bg2)));
            P(r, "LoginIslandBorder", S(border));
            P(r, "LoginIconBg", G(0, 0, 1, 1, (0, icon0), (1, icon1)));
            P(r, "LoginIconBorder", S(iconBorder));
            P(r, "LoginIconFg", S(iconFg));
            P(r, "LoginValueFg", S(value));
            P(r, "LoginRingStroke", S(dark ? "#14F5B65E" : "#11EFA64A"));
            P(r, "LoginLabelFg", S(dark ? "#95ABC5" : "#7186A0"));

            bool hot = phase == LoginPhase.WaitingUser || phase == LoginPhase.Authenticating || phase == LoginPhase.Authenticated;
            P(r, "TierLiveBg", S(dark ? (hot ? "#522479D5" : "#3D2A78DC") : (hot ? "#D6ECFF" : "#E6F2FF")));
            P(r, "TierLiveBorder", S(dark ? "#807CBEF8" : "#FFCDE2FB"));
            P(r, "TierLiveFg", S(dark ? (hot ? "#C0E6FF" : "#83CAFF") : (hot ? "#155DAF" : "#3E8ADE")));
            P(r, "TierUltraBg", S(dark ? (hot ? "#40E8A63D" : "#2DE2A13A") : (hot ? "#FFE9B8" : "#FFF2D8")));
            P(r, "TierUltraBorder", S(dark ? "#80F1B95F" : "#FFF7DFA7"));
            P(r, "TierUltraFg", S(dark ? "#FFE1A6" : "#A96C0C"));
        }

        private static void ApplyModal(ResourceDictionary r, bool dark)
        {
            P(r, "ModalScrim", S(dark ? "#B3060D19" : "#99314A68"));
            P(r, "ModalBgBrush", dark
                ? G(0, 0, 1, 1, (0, "#172A43"), (1, "#0F1E33"))
                : G(0, 0, 1, 1, (0, "#FFFFFF"), (1, "#F7FBFF")));
            P(r, "ModalBorderBrush", S(dark ? "#995A7DA6" : "#FFD7E5F4"));
            P(r, "ModalTitleFg", S(dark ? "#EFF5FD" : "#1B3352"));
            P(r, "ModalBodyFg", S(dark ? "#B8CAE0" : "#526985"));
            P(r, "ModalHintBg", S(dark ? "#FF2D2929" : "#FFFFF8EA"));
            P(r, "ModalHintBorder", S(dark ? "#66EAB77A" : "#FFF2DBA9"));
            P(r, "ModalHintFg", S(dark ? "#E8D2AD" : "#866337"));
            P(r, "ModalIconBg", S(dark ? "#FF3C2F27" : "#FFFFF1D4"));
            P(r, "ModalIconBorder", S(dark ? "#73F0B860" : "#FFF5D998"));
            P(r, "ModalIconFg", S(dark ? "#FFC372" : "#D68924"));
            P(r, "ModalCancelBg", S(dark ? "#FF1B314D" : "#FFF5F8FC"));
            P(r, "ModalCancelBorder", S(dark ? "#FF355579" : "#FFD6E3F1"));
            P(r, "ModalCancelFg", S(dark ? "#C6D8EB" : "#405D80"));
            P(r, "ModalCancelHoverBg", S(dark ? "#FF25405F" : "#FFEAF3FF"));
            P(r, "ModalConfirmBg", dark
                ? G(0, 0, 1, 1, (0, "#FFA38F"), (1, "#F27B65"))
                : G(0, 0, 1, 1, (0, "#EE7B64"), (1, "#DB5841")));
            P(r, "ModalConfirmFg", S(dark ? "#28191A" : "#FFFFFF"));
            P(r, "ModalConfirmHoverBg", dark
                ? G(0, 0, 1, 1, (0, "#FFB19F"), (1, "#FA8B75"))
                : G(0, 0, 1, 1, (0, "#F4866F"), (1, "#E3654D")));
        }
    }
}
