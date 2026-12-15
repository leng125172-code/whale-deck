using System.Text.RegularExpressions;

namespace WhaleDeck.Agent.Services;

internal static partial class NginxCatalogTemplate
{
    internal const string Id = "nginx-rootless";

    internal static bool Selected(IReadOnlyDictionary<string, string> parameters)
    {
        if (parameters.GetValueOrDefault("templateId") != Id) return false;
        Validate(parameters.GetValueOrDefault("image"), parameters.GetValueOrDefault("templateVersion"));
        return true;
    }

    internal static void Validate(string? image, string? version)
    {
        if (version != "1" || image is null || !OfficialImage().IsMatch(image))
            throw new InvalidOperationException("Nginx 模板仅支持官方 nginx 镜像。其他镜像请用自定义安装。");
        ManagedActionExecutor.ValidateImage(image);
    }

    // The official image runs workers as uid 101. Start the master with the same uid so it never needs chown.
    internal const string Compose = """
            user: "101:101"
            read_only: true
            tmpfs:
              - "/var/cache/nginx:rw,nosuid,nodev,noexec,size=32m,uid=101,gid=101,mode=0700"
              - "/run:rw,nosuid,nodev,noexec,size=1m,uid=101,gid=101,mode=0700"
        """ + "\n";

    [GeneratedRegex(@"\A(?:docker\.io/)?(?:library/)?nginx(?::[A-Za-z0-9_][A-Za-z0-9_.-]{0,127})?(?:@sha256:[a-f0-9]{64})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex OfficialImage();
}
