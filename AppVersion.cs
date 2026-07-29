using System.IO;
using System.Reflection;

namespace IMVUpIDResolver;

internal static class AppVersion
{
    public const string ReleasesApiUrl =
        "https://api.github.com/repos/BadCharmVU/IMVU-pID-Resolver/releases/latest";

    public const string ReleasesPageUrl =
        "https://github.com/BadCharmVU/IMVU-pID-Resolver/releases/latest";

    public static bool IsDevBuild
    {
        get
        {
            try
            {
                string dir = (AppContext.BaseDirectory ?? "").Replace('/', '\\').TrimEnd('\\');
                if (string.IsNullOrEmpty(dir))
                    return true;

                if (dir.Contains(@"\Programs\IMVU pID RESOLVER", StringComparison.OrdinalIgnoreCase) ||
                    dir.Contains(@"\Programs\IMVUpIDResolver", StringComparison.OrdinalIgnoreCase))
                    return false;
                if (dir.Contains(@"\Program Files", StringComparison.OrdinalIgnoreCase) &&
                    dir.Contains("IMVUpIDResolver", StringComparison.OrdinalIgnoreCase))
                    return false;

                if (dir.Contains(@"\bin\Release\", StringComparison.OrdinalIgnoreCase) ||
                    dir.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase))
                    return true;

                if (dir.Contains(@"\publish", StringComparison.OrdinalIgnoreCase))
                    return true;

                return true;
            }
            catch
            {
                return true;
            }
        }
    }

    public static Version Current
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v ?? new Version(0, 3, 2);
        }
    }

    public static string FormatLabel(Version? v)
    {
        if (v == null) return "v?";
        if (v.Build > 0)
            return $"v{v.Major}.{v.Minor}.{v.Build}";
        return $"v{v.Major}.{v.Minor}";
    }

    public static string ShortLabel => FormatLabel(Current);

    public static string WindowTitle =>
        IsDevBuild ? $"IMVU pID RESOLVER {ShortLabel} (dev)" : $"IMVU pID RESOLVER {ShortLabel}";
}
