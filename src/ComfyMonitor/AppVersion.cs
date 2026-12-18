using System.Reflection;

namespace ComfyMonitor;

/// <summary>
/// アプリの版（Issue #16）。ビルド時に InformationalVersion へ入れた値を読む。
/// リリースは -p:ReleaseVersion で固定した版、ローカルのビルドは git describe の結果（ComfyMonitor.csproj の SetVersionFromGit）。
/// </summary>
internal static class AppVersion
{
    /// <summary>InformationalVersion をそのまま（ログ用）。取れなければ "?"。</summary>
    public static string Raw { get; } = Strip(typeof(AppVersion).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    /// <summary>右クリックメニューに出す文字列（例：「Ver 1.6.0」）。</summary>
    public static string Display => MenuText(Raw);

    internal static string MenuText(string? version) => $"Ver {Strip(version)}";

    /// <summary>空なら "?"。ビルドのメタデータ（+ 以降）は付いていても落とす。</summary>
    internal static string Strip(string? version)
    {
        string v = version?.Trim() ?? "";
        int plus = v.IndexOf('+');
        if (plus >= 0)
        {
            v = v[..plus];
        }

        return v.Length == 0 ? "?" : v;
    }
}
