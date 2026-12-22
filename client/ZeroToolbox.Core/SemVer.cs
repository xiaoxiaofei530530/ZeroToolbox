using System.Text.RegularExpressions;

namespace ZeroToolbox.Core;

public sealed class SemVer : IComparable<SemVer>
{
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public string[] PreRelease { get; }
    public string Text { get; }

    private static readonly Regex Pattern = new(
        @"^(?<major>0|[1-9]\d*)\.(?<minor>0|[1-9]\d*)\.(?<patch>0|[1-9]\d*)(?:-(?<pre>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private SemVer(int major, int minor, int patch, string? pre, string text)
    {
        Major = major; Minor = minor; Patch = patch; Text = text;
        PreRelease = string.IsNullOrEmpty(pre) ? [] : pre.Split('.');
    }

    public static bool TryParse(string? value, out SemVer result)
    {
        result = null!;
        if (value is null || value.Length > 64) return false;
        var m = Pattern.Match(value);
        if (!m.Success) return false;
        if (!int.TryParse(m.Groups["major"].Value, out var a) ||
            !int.TryParse(m.Groups["minor"].Value, out var b) ||
            !int.TryParse(m.Groups["patch"].Value, out var c)) return false;
        result = new SemVer(a, b, c, m.Groups["pre"].Success ? m.Groups["pre"].Value : null, value);
        return true;
    }

    public static SemVer Parse(string value) =>
        TryParse(value, out var v) ? v : throw new FormatException("非法版本号：" + value);

    public int CompareTo(SemVer? other)
    {
        if (other is null) return 1;
        var n = Major.CompareTo(other.Major);
        if (n == 0) n = Minor.CompareTo(other.Minor);
        if (n == 0) n = Patch.CompareTo(other.Patch);
        if (n != 0) return n;
        if (PreRelease.Length == 0 || other.PreRelease.Length == 0)
            return other.PreRelease.Length == PreRelease.Length ? 0 : PreRelease.Length == 0 ? 1 : -1;
        for (var i = 0; i < Math.Min(PreRelease.Length, other.PreRelease.Length); i++)
        {
            var leftNumeric = int.TryParse(PreRelease[i], out var li);
            var rightNumeric = int.TryParse(other.PreRelease[i], out var ri);
            n = leftNumeric && rightNumeric ? li.CompareTo(ri)
                : leftNumeric ? -1 : rightNumeric ? 1 : string.CompareOrdinal(PreRelease[i], other.PreRelease[i]);
            if (n != 0) return Math.Sign(n);
        }
        return PreRelease.Length.CompareTo(other.PreRelease.Length);
    }

    public override string ToString() => Text;
}
