namespace Kerkenez.Converter.Core.Install;

public static class SemVerComparer
{
    public static int Compare(string? left, string? right)
    {
        var parsedLeft = Parse(left);
        var parsedRight = Parse(right);

        var cmp = parsedLeft.Major.CompareTo(parsedRight.Major);
        if (cmp != 0) return cmp;

        cmp = parsedLeft.Minor.CompareTo(parsedRight.Minor);
        if (cmp != 0) return cmp;

        cmp = parsedLeft.Patch.CompareTo(parsedRight.Patch);
        if (cmp != 0) return cmp;

        var leftPre = parsedLeft.Prerelease;
        var rightPre = parsedRight.Prerelease;

        if (string.IsNullOrEmpty(leftPre) && string.IsNullOrEmpty(rightPre)) return 0;
        if (string.IsNullOrEmpty(leftPre)) return 1;  // stable > prerelease
        if (string.IsNullOrEmpty(rightPre)) return -1;

        var lp = leftPre.Split('.');
        var rp = rightPre.Split('.');
        var len = Math.Min(lp.Length, rp.Length);

        for (var i = 0; i < len; i++)
        {
            var lNum = int.TryParse(lp[i], out var li);
            var rNum = int.TryParse(rp[i], out var ri);

            if (lNum && rNum)
            {
                cmp = li.CompareTo(ri);
            }
            else if (lNum != rNum)
            {
                cmp = lNum ? -1 : 1; // numeric identifiers have lower precedence
            }
            else
            {
                cmp = string.CompareOrdinal(lp[i], rp[i]);
            }

            if (cmp != 0) return cmp;
        }

        return lp.Length.CompareTo(rp.Length);
    }

    private static (int Major, int Minor, int Patch, string? Prerelease) Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return (0, 0, 0, null);
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        var plusIdx = trimmed.IndexOf('+');
        if (plusIdx >= 0) trimmed = trimmed[..plusIdx];

        string? prerelease = null;
        var dashIdx = trimmed.IndexOf('-');
        if (dashIdx >= 0)
        {
            prerelease = trimmed[(dashIdx + 1)..];
            trimmed = trimmed[..dashIdx];
        }

        var parts = trimmed.Split('.');
        var major = parts.Length > 0 && int.TryParse(parts[0], out var m) ? m : 0;
        var minor = parts.Length > 1 && int.TryParse(parts[1], out var n) ? n : 0;
        var patch = parts.Length > 2 && int.TryParse(parts[2], out var p) ? p : 0;

        return (major, minor, patch, prerelease);
    }
}
